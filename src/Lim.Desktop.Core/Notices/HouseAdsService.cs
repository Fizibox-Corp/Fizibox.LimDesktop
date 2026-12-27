using System.Collections.Concurrent;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Lim.Desktop.Core.Notices;

public sealed class HouseAdAction
{
    [JsonPropertyName("label")]
    public string Label { get; set; } = string.Empty;

    [JsonPropertyName("kind")]
    public string Kind { get; set; } = "link";

    [JsonPropertyName("url")]
    public string? Url { get; set; }

    [JsonPropertyName("style")]
    public string? Style { get; set; }
}

public sealed class HouseAdItem
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("title")]
    public string Title { get; set; } = string.Empty;

    [JsonPropertyName("text")]
    public string Text { get; set; } = string.Empty;

    [JsonPropertyName("link")]
    public string? Link { get; set; }

    [JsonPropertyName("image_url")]
    public string? ImageUrl { get; set; }

    [JsonPropertyName("tier")]
    public string? Tier { get; set; }

    [JsonPropertyName("kind")]
    public string Kind { get; set; } = "ad";

    [JsonPropertyName("severity")]
    public string Severity { get; set; } = "info";

    [JsonPropertyName("actions")]
    public List<HouseAdAction>? Actions { get; set; }

    [JsonPropertyName("starts_at")]
    public string? StartsAt { get; set; }

    [JsonPropertyName("ends_at")]
    public string? EndsAt { get; set; }

    [JsonPropertyName("dismissible")]
    public bool Dismissible { get; set; } = true;

    [JsonPropertyName("title_en")]
    public string? TitleEn { get; set; }

    [JsonPropertyName("text_en")]
    public string? TextEn { get; set; }
}

public sealed class HouseAdsPayload
{
    [JsonPropertyName("rotate_s")]
    public int RotateSeconds { get; set; } = 20;

    [JsonPropertyName("lang")]
    public string Lang { get; set; } = "vi";

    [JsonPropertyName("ads")]
    public List<HouseAdItem>? Ads { get; set; }
}

public sealed record HouseAdsFetchResult(
    int RotateSeconds,
    IReadOnlyList<HouseAdItem> Ads,
    IReadOnlyList<HouseAdItem> Notices);

public sealed class HouseAdsService : IDisposable
{
    public const string DefaultBaseUrl = "https://luna.fizibox.com";
    public const string PlacementId = "lim-desktop";
    public const int MaxImageBytes = 512 * 1024; // 512 KB cap
    public const int MaxNoticeActions = 4;

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly HttpClient _http;
    private readonly bool _ownsClient;
    private readonly ConcurrentDictionary<string, byte> _trackedImpressions = new(StringComparer.OrdinalIgnoreCase);

    public HouseAdsService(HttpMessageHandler? handler = null)
    {
        if (handler is not null)
        {
            _http = new HttpClient(handler, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(8) };
            _ownsClient = true;
        }
        else
        {
            HttpClientHandler defaultHandler = new() { UseCookies = false };
            _http = new HttpClient(defaultHandler, disposeHandler: true) { Timeout = TimeSpan.FromSeconds(8) };
            _ownsClient = true;
        }
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("FiziboxLimDesktop/1.0");
    }

    public static string ResolveBaseUrl(string? configuredLunaBaseUrl, string? configuredHouseAdsBaseUrl)
    {
        string? candidate = !string.IsNullOrWhiteSpace(configuredLunaBaseUrl)
            ? configuredLunaBaseUrl
            : configuredHouseAdsBaseUrl;

        if (!string.IsNullOrWhiteSpace(candidate) &&
            Uri.TryCreate(candidate.Trim(), UriKind.Absolute, out Uri? uri) &&
            uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase))
        {
            return uri.GetLeftPart(UriPartial.Authority).TrimEnd('/');
        }

        return DefaultBaseUrl;
    }

    public static bool IsSafeExternalUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out Uri? uri))
        {
            return false;
        }

        return uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase)
            || uri.Scheme.Equals("mailto", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsSafeImageUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out Uri? uri))
        {
            return false;
        }

        return uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase);
    }

    public async Task<HouseAdsFetchResult> FetchAsync(
        string baseUrl,
        bool showFiziboxNews,
        bool showServiceNotices,
        bool isProTier,
        string lang,
        string? tenantSlugIfSignedIn,
        ISet<string>? dismissedNoticeIds = null,
        DateTimeOffset? nowUtc = null,
        CancellationToken ct = default)
    {
        // Privacy guarantee: when both toggles are off, make zero network requests.
        if (!showFiziboxNews && !showServiceNotices)
        {
            return new HouseAdsFetchResult(20, [], []);
        }

        string safeBase = ResolveBaseUrl(baseUrl, DefaultBaseUrl);
        string tier = isProTier ? "pro" : "free";
        string normLang = string.Equals(lang, "en", StringComparison.OrdinalIgnoreCase) ? "en" : "vi";

        string url = $"{safeBase}/house-ads?placement={PlacementId}&tier={tier}&lang={normLang}";
        if (!showFiziboxNews && showServiceNotices)
        {
            // Never request kind=ad when user disabled Fizibox News
            url += "&kind=notice";
        }
        if (!string.IsNullOrWhiteSpace(tenantSlugIfSignedIn))
        {
            url += $"&tenant={Uri.EscapeDataString(tenantSlugIfSignedIn.Trim())}";
        }

        try
        {
            using HttpRequestMessage req = new(HttpMethod.Get, url);
            using HttpResponseMessage resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!resp.IsSuccessStatusCode)
            {
                return new HouseAdsFetchResult(20, [], []);
            }

            string json = await resp.Content.ReadAsStringAsync(ct);
            return ParseAndFilterPayload(json, showFiziboxNews, showServiceNotices, normLang, dismissedNoticeIds, nowUtc ?? DateTimeOffset.UtcNow);
        }
        catch
        {
            // Fail silently: never show toast or warning on 404/timeout/corrupt JSON
            return new HouseAdsFetchResult(20, [], []);
        }
    }

    public static HouseAdsFetchResult ParseAndFilterPayload(
        string json,
        bool showFiziboxNews,
        bool showServiceNotices,
        string lang,
        ISet<string>? dismissedNoticeIds = null,
        DateTimeOffset? nowUtc = null)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new HouseAdsFetchResult(20, [], []);
        }

        HouseAdsPayload? payload;
        try
        {
            payload = JsonSerializer.Deserialize<HouseAdsPayload>(json, JsonOpts);
        }
        catch
        {
            return new HouseAdsFetchResult(20, [], []);
        }

        if (payload?.Ads is null || payload.Ads.Count == 0)
        {
            return new HouseAdsFetchResult(Math.Clamp(payload?.RotateSeconds ?? 20, 5, 300), [], []);
        }

        DateTimeOffset now = nowUtc ?? DateTimeOffset.UtcNow;
        bool useEn = string.Equals(lang, "en", StringComparison.OrdinalIgnoreCase);

        List<HouseAdItem> ads = [];
        List<HouseAdItem> notices = [];

        foreach (HouseAdItem raw in payload.Ads)
        {
            if (raw is null || string.IsNullOrWhiteSpace(raw.Id))
            {
                continue;
            }

            if (!IsWithinSchedule(raw.StartsAt, raw.EndsAt, now))
            {
                continue;
            }

            string kind = string.IsNullOrWhiteSpace(raw.Kind) ? "ad" : raw.Kind.Trim().ToLowerInvariant();
            string title = (useEn && !string.IsNullOrWhiteSpace(raw.TitleEn)) ? raw.TitleEn.Trim() : (raw.Title ?? string.Empty).Trim();
            string text = (useEn && !string.IsNullOrWhiteSpace(raw.TextEn)) ? raw.TextEn.Trim() : (raw.Text ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(title) && string.IsNullOrWhiteSpace(text))
            {
                continue;
            }

            string? safeLink = IsSafeExternalUrl(raw.Link) ? raw.Link!.Trim() : null;
            string? safeImg = IsSafeImageUrl(raw.ImageUrl) ? raw.ImageUrl!.Trim() : null;

            List<HouseAdAction> safeActions = [];
            if (raw.Actions is not null)
            {
                foreach (HouseAdAction act in raw.Actions)
                {
                    if (safeActions.Count >= MaxNoticeActions)
                    {
                        break;
                    }
                    if (act is null || string.IsNullOrWhiteSpace(act.Label))
                    {
                        continue;
                    }

                    string actKind = (act.Kind ?? "link").Trim().ToLowerInvariant();
                    if (actKind == "ack")
                    {
                        safeActions.Add(new HouseAdAction { Label = act.Label.Trim(), Kind = "ack", Style = act.Style });
                    }
                    else if (actKind == "link" && IsSafeExternalUrl(act.Url))
                    {
                        safeActions.Add(new HouseAdAction { Label = act.Label.Trim(), Kind = "link", Url = act.Url!.Trim(), Style = act.Style });
                    }
                }
            }

            HouseAdItem sanitized = new()
            {
                Id = raw.Id.Trim(),
                Title = title,
                Text = text,
                Link = safeLink,
                ImageUrl = safeImg,
                Tier = raw.Tier,
                Kind = kind,
                Severity = NormalizeSeverity(raw.Severity),
                Actions = safeActions,
                StartsAt = raw.StartsAt,
                EndsAt = raw.EndsAt,
                Dismissible = raw.Dismissible
            };

            if (kind == "notice")
            {
                if (!showServiceNotices)
                {
                    continue;
                }
                if (dismissedNoticeIds is not null && dismissedNoticeIds.Contains(sanitized.Id))
                {
                    continue;
                }
                // When Fizibox News is off, still show critical severity=danger notices while Service Notices is on
                if (!showFiziboxNews && !sanitized.Severity.Equals("danger", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                notices.Add(sanitized);
            }
            else if (kind == "ad" && showFiziboxNews)
            {
                ads.Add(sanitized);
            }
        }

        int rotateSec = Math.Clamp(payload.RotateSeconds <= 0 ? 20 : payload.RotateSeconds, 5, 300);
        return new HouseAdsFetchResult(rotateSec, ads, notices);
    }

    public async Task<byte[]?> DownloadImageBytesAsync(string? imageUrl, CancellationToken ct = default)
    {
        if (!IsSafeImageUrl(imageUrl))
        {
            return null;
        }

        try
        {
            using HttpRequestMessage req = new(HttpMethod.Get, imageUrl!.Trim());
            using HttpResponseMessage resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!resp.IsSuccessStatusCode)
            {
                return null;
            }

            if (resp.Content.Headers.ContentLength is > MaxImageBytes)
            {
                return null;
            }

            await using Stream s = await resp.Content.ReadAsStreamAsync(ct);
            using MemoryStream ms = new();
            byte[] buf = new byte[16 * 1024];
            int read;
            while ((read = await s.ReadAsync(buf, ct)) > 0)
            {
                if (ms.Length + read > MaxImageBytes)
                {
                    return null;
                }
                ms.Write(buf, 0, read);
            }
            return ms.ToArray();
        }
        catch
        {
            return null;
        }
    }

    public Task TrackImpressionOnceAsync(string baseUrl, string itemId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(itemId) || !_trackedImpressions.TryAdd(itemId.Trim(), 0))
        {
            return Task.CompletedTask;
        }

        return TrackEventAsync(baseUrl, itemId, "imp", ct);
    }

    public async Task TrackEventAsync(string baseUrl, string itemId, string ev, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(itemId) || string.IsNullOrWhiteSpace(ev))
        {
            return;
        }

        string safeBase = ResolveBaseUrl(baseUrl, DefaultBaseUrl);
        string url = $"{safeBase}/house-ads/track?id={Uri.EscapeDataString(itemId.Trim())}&ev={Uri.EscapeDataString(ev.Trim())}";
        try
        {
            using CancellationTokenSource timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(5));
            using HttpRequestMessage req = new(HttpMethod.Get, url);
            using HttpResponseMessage _ = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token);
        }
        catch
        {
            // Fire-and-forget: swallow errors silently
        }
    }

    private static bool IsWithinSchedule(string? startsAt, string? endsAt, DateTimeOffset now)
    {
        if (!string.IsNullOrWhiteSpace(startsAt) && DateTimeOffset.TryParse(startsAt, out DateTimeOffset s) && now < s)
        {
            return false;
        }
        if (!string.IsNullOrWhiteSpace(endsAt) && DateTimeOffset.TryParse(endsAt, out DateTimeOffset e) && now > e)
        {
            return false;
        }
        return true;
    }

    private static string NormalizeSeverity(string? severity) =>
        (severity ?? "info").Trim().ToLowerInvariant() switch
        {
            "success" => "success",
            "warning" => "warning",
            "danger" => "danger",
            _ => "info"
        };

    public void Dispose()
    {
        if (_ownsClient)
        {
            _http.Dispose();
        }
    }
}
