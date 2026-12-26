using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Lim.Desktop.Core.Ai;
using Lim.Desktop.Core.Config;
using Lim.Desktop.Core.Security;

namespace Lim.Desktop.Providers.Luna;

public sealed class LunaMobileV1Provider : IAiProvider, IDisposable
{
    private const string AccessTokenKey = "luna.access_token";
    private const string RefreshTokenKey = "luna.refresh_token";
    private const string AccessExpiresAtKey = "luna.access_expires_at";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly LunaConnectionConfig _config;
    private readonly ISecretStore _secrets;
    private readonly string _appVersion;
    private readonly SemaphoreSlim _refreshLock = new(1, 1);

    public string ProviderId => "luna";
    public string DisplayName => "Luna Copilot";
    public AiProviderCapabilities Capabilities { get; } = new(
        SupportsStreaming: true,
        SupportsVision: true,
        SupportsLocalTools: false,
        SupportsCloudHistory: true,
        SupportsServerPolicy: true);

    public bool HasSession => !string.IsNullOrWhiteSpace(_secrets.Get(RefreshTokenKey));

    public LunaMobileV1Provider(
        LunaConnectionConfig config,
        ISecretStore secrets,
        string appVersion = "0.1.0",
        HttpClient? httpClient = null)
    {
        _config = config;
        _secrets = secrets;
        _appVersion = appVersion;
        _ownsHttp = httpClient is null;
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(120) };
    }

    public async Task<LunaAuthSession> PairAsync(string pairingCode, CancellationToken ct = default)
    {
        object body = new
        {
            code = pairingCode.Trim().ToUpperInvariant(),
            deviceId = _config.DeviceId,
            deviceName = _config.DeviceName,
            platform = "windows",
            appVersion = _appVersion
        };

        using HttpRequestMessage req = CreateRequest(HttpMethod.Post, "/api/mobile/v1/pair", body, includeAuth: false);
        using HttpResponseMessage resp = await _http.SendAsync(req, ct);
        LunaAuthSession session = await ReadJsonOrThrowAsync<LunaAuthSession>(resp, ct);
        SaveSession(session);
        return session;
    }

    public async Task RequestOtpAsync(string tenantSlug, string email, CancellationToken ct = default)
    {
        string slug = Uri.EscapeDataString(tenantSlug.Trim());
        using HttpRequestMessage req = CreateRequest(
            HttpMethod.Post,
            $"/api/mobile/v1/auth/{slug}/request-otp",
            new { email = email.Trim() },
            includeAuth: false);

        using HttpResponseMessage resp = await _http.SendAsync(req, ct);
        if (!resp.IsSuccessStatusCode)
        {
            throw await ReadProblemExceptionAsync(resp, ct);
        }
    }

    public async Task<LunaAuthSession> VerifyOtpAsync(string tenantSlug, string email, string code, CancellationToken ct = default)
    {
        string slug = Uri.EscapeDataString(tenantSlug.Trim());
        object body = new
        {
            email = email.Trim(),
            code = code.Trim(),
            deviceId = _config.DeviceId,
            deviceName = _config.DeviceName,
            platform = "windows",
            appVersion = _appVersion
        };

        using HttpRequestMessage req = CreateRequest(HttpMethod.Post, $"/api/mobile/v1/auth/{slug}/verify", body, includeAuth: false);
        using HttpResponseMessage resp = await _http.SendAsync(req, ct);
        LunaAuthSession session = await ReadJsonOrThrowAsync<LunaAuthSession>(resp, ct);
        SaveSession(session);
        return session;
    }

    public async Task<LunaAuthSession> RefreshAsync(CancellationToken ct = default)
    {
        await _refreshLock.WaitAsync(ct);
        try
        {
            string? refreshToken = _secrets.Get(RefreshTokenKey);
            if (string.IsNullOrWhiteSpace(refreshToken))
            {
                throw new LunaApiException(401, "missing_refresh_token", "Chưa đăng nhập Luna Copilot.");
            }

            object body = new
            {
                refreshToken,
                deviceId = _config.DeviceId
            };

            using HttpRequestMessage req = CreateRequest(HttpMethod.Post, "/api/mobile/v1/auth/refresh", body, includeAuth: false);
            using HttpResponseMessage resp = await _http.SendAsync(req, ct);
            if (resp.StatusCode == HttpStatusCode.Unauthorized)
            {
                ClearSession();
            }

            LunaAuthSession session = await ReadJsonOrThrowAsync<LunaAuthSession>(resp, ct);
            SaveSession(session);
            return session;
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    public async Task LogoutAsync(CancellationToken ct = default)
    {
        try
        {
            string? accessToken = _secrets.Get(AccessTokenKey);
            if (!string.IsNullOrWhiteSpace(accessToken))
            {
                using HttpRequestMessage req = CreateRequest(HttpMethod.Post, "/api/mobile/v1/auth/logout", new { deviceId = _config.DeviceId }, includeAuth: true, accessToken);
                using HttpResponseMessage _ = await _http.SendAsync(req, ct);
            }
        }
        catch
        {
            // Always clear local credentials even if the network call fails.
        }
        finally
        {
            ClearSession();
        }
    }

    public async Task<LunaMeSummary> GetMeAsync(CancellationToken ct = default)
    {
        string token = await GetValidAccessTokenAsync(ct);
        using HttpRequestMessage req = CreateRequest(HttpMethod.Get, "/api/mobile/v1/me", null, includeAuth: true, token);
        using HttpResponseMessage resp = await _http.SendAsync(req, ct);
        if (!resp.IsSuccessStatusCode)
        {
            throw await ReadProblemExceptionAsync(resp, ct);
        }

        using JsonDocument doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        JsonElement root = doc.RootElement;
        string tenantSlug = root.TryGetProperty("tenant", out JsonElement t) && t.TryGetProperty("slug", out JsonElement ts) ? ts.GetString() ?? "" : "";
        string tenantName = root.TryGetProperty("tenant", out t) && t.TryGetProperty("name", out JsonElement tn) ? tn.GetString() ?? "" : "";
        string memberName = root.TryGetProperty("member", out JsonElement m) && m.TryGetProperty("name", out JsonElement mn) ? mn.GetString() ?? "" : "";
        string memberEmail = root.TryGetProperty("member", out m) && m.TryGetProperty("email", out JsonElement me) ? me.GetString() ?? "" : "";
        string? minAppVersion = root.TryGetProperty("minAppVersion", out JsonElement mav) ? mav.GetString() : null;

        List<string> modules = [];
        if (root.TryGetProperty("modules", out JsonElement mods) && mods.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in mods.EnumerateArray())
            {
                string? name = item.ValueKind == JsonValueKind.String ? item.GetString() : null;
                if (!string.IsNullOrWhiteSpace(name))
                {
                    modules.Add(name);
                }
            }
        }

        return new LunaMeSummary(tenantSlug, tenantName, memberName, memberEmail, minAppVersion, modules);
    }

    public async Task<string> UploadFileAsync(string filePath, CancellationToken ct = default)
    {
        if (!File.Exists(filePath))
        {
            throw new FileNotFoundException("Tệp đính kèm không tồn tại.", filePath);
        }

        string token = await GetValidAccessTokenAsync(ct);
        using MultipartFormDataContent form = new();
        await using FileStream fs = File.OpenRead(filePath);
        using StreamContent fileContent = new(fs);
        form.Add(fileContent, "file", Path.GetFileName(filePath));

        using HttpRequestMessage req = CreateRequest(HttpMethod.Post, "/api/mobile/v1/uploads", null, includeAuth: true, token);
        req.Content = form;

        using HttpResponseMessage resp = await _http.SendAsync(req, ct);
        if (!resp.IsSuccessStatusCode)
        {
            throw await ReadProblemExceptionAsync(resp, ct);
        }

        using JsonDocument doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        JsonElement root = doc.RootElement;
        string? id = root.TryGetProperty("id", out JsonElement idEl) ? idEl.GetString()
            : root.TryGetProperty("attachmentId", out JsonElement aidEl) ? aidEl.GetString()
            : null;

        return !string.IsNullOrWhiteSpace(id)
            ? id
            : throw new LunaApiException((int)resp.StatusCode, "invalid_upload_response", "Máy chủ không trả về mã tệp đính kèm.");
    }

    public async IAsyncEnumerable<AiStreamEvent> StreamAsync(
        AiChatRequest request,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        AiChatMessage? lastUser = request.Messages.LastOrDefault(m => m.Role == AiRole.User);
        if (lastUser is null || string.IsNullOrWhiteSpace(lastUser.Content))
        {
            yield return new AiStreamEvent(AiStreamEventKind.Error, ErrorCode: "empty_message", ErrorMessage: "Nội dung tin nhắn trống.");
            yield break;
        }

        string token = await GetValidAccessTokenAsync(ct);
        object payload = new
        {
            conversationId = string.IsNullOrWhiteSpace(request.ConversationId) ? null : request.ConversationId,
            message = lastUser.Content,
            language = _config.Language,
            attachmentIds = request.AttachmentIds is { Count: > 0 } ? request.AttachmentIds : null
        };

        using HttpRequestMessage req = CreateRequest(HttpMethod.Post, "/api/mobile/v1/chat/stream", payload, includeAuth: true, token);
        req.Headers.Accept.Clear();
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        req.Headers.TryAddWithoutValidation("Idempotency-Key", request.IdempotencyKey ?? Guid.NewGuid().ToString("N"));

        using HttpResponseMessage resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!resp.IsSuccessStatusCode)
        {
            LunaApiException ex = await ReadProblemExceptionAsync(resp, ct);
            yield return new AiStreamEvent(AiStreamEventKind.Error, ErrorCode: ex.ErrorCode, ErrorMessage: ex.Message);
            yield break;
        }

        await using Stream stream = await resp.Content.ReadAsStreamAsync(ct);
        using StreamReader reader = new(stream, Encoding.UTF8);

        string? currentEvent = null;
        StringBuilder dataBuilder = new();

        while (!ct.IsCancellationRequested)
        {
            string? line = await reader.ReadLineAsync(ct);
            if (line is null)
            {
                break;
            }

            if (line.StartsWith(':'))
            {
                continue; // 15s SSE heartbeat
            }

            if (line.Length == 0)
            {
                if (dataBuilder.Length > 0)
                {
                    AiStreamEvent? evt = ParseSseEvent(currentEvent, dataBuilder.ToString());
                    currentEvent = null;
                    dataBuilder.Clear();
                    if (evt is not null)
                    {
                        yield return evt;
                        if (evt.Kind is AiStreamEventKind.Completed or AiStreamEventKind.Error)
                        {
                            yield break;
                        }
                    }
                }
                continue;
            }

            if (line.StartsWith("event:", StringComparison.OrdinalIgnoreCase))
            {
                currentEvent = line["event:".Length..].Trim();
            }
            else if (line.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                if (dataBuilder.Length > 0)
                {
                    dataBuilder.Append('\n');
                }
                dataBuilder.Append(line["data:".Length..].TrimStart());
            }
        }

        if (dataBuilder.Length > 0)
        {
            AiStreamEvent? tail = ParseSseEvent(currentEvent, dataBuilder.ToString());
            if (tail is not null)
            {
                yield return tail;
            }
        }
    }

    public Task<IReadOnlyList<AiModelInfo>> ListModelsAsync(CancellationToken ct = default)
    {
        IReadOnlyList<AiModelInfo> list =
        [
            new AiModelInfo("luna-copilot", "Luna Copilot (Mặc định)", ProviderId, SupportsVision: true, SupportsTools: false)
        ];
        return Task.FromResult(list);
    }

    public async Task<AiHealthStatus> CheckHealthAsync(CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(_config.BaseUrl))
        {
            return new AiHealthStatus(false, "Chưa cấu hình địa chỉ máy chủ Luna.");
        }

        if (!HasSession)
        {
            return new AiHealthStatus(false, "Chưa đăng nhập Luna Copilot.");
        }

        try
        {
            LunaMeSummary me = await GetMeAsync(ct);
            return new AiHealthStatus(true, $"Đã kết nối {me.TenantName}", $"{me.MemberName} ({me.MemberEmail})");
        }
        catch (Exception ex)
        {
            return new AiHealthStatus(false, "Không kết nối được Luna Copilot", ex.Message);
        }
    }

    private static AiStreamEvent? ParseSseEvent(string? eventName, string jsonData)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(jsonData);
            JsonElement root = doc.RootElement;
            return eventName?.ToLowerInvariant() switch
            {
                "delta" => new AiStreamEvent(
                    AiStreamEventKind.TextDelta,
                    Text: root.TryGetProperty("text", out JsonElement t) ? t.GetString() : null),
                "done" => new AiStreamEvent(
                    AiStreamEventKind.Completed,
                    ConversationId: root.TryGetProperty("conversationId", out JsonElement cid) ? cid.GetString() : null),
                "error" => new AiStreamEvent(
                    AiStreamEventKind.Error,
                    ErrorCode: root.TryGetProperty("code", out JsonElement code) ? code.GetString() : "stream_error",
                    ErrorMessage: root.TryGetProperty("detail", out JsonElement det) ? det.GetString() : "Lỗi luồng phản hồi."),
                _ => null
            };
        }
        catch
        {
            return null;
        }
    }

    private async Task<string> GetValidAccessTokenAsync(CancellationToken ct)
    {
        string? token = _secrets.Get(AccessTokenKey);
        string? expiresRaw = _secrets.Get(AccessExpiresAtKey);
        if (!string.IsNullOrWhiteSpace(token) &&
            DateTimeOffset.TryParse(expiresRaw, out DateTimeOffset expiresAt) &&
            expiresAt > DateTimeOffset.UtcNow.AddSeconds(60))
        {
            return token;
        }

        LunaAuthSession refreshed = await RefreshAsync(ct);
        return refreshed.AccessToken;
    }

    private void SaveSession(LunaAuthSession session)
    {
        _secrets.Set(AccessTokenKey, session.AccessToken);
        _secrets.Set(RefreshTokenKey, session.RefreshToken);
        _secrets.Set(AccessExpiresAtKey, DateTimeOffset.UtcNow.AddSeconds(session.AccessExpiresIn).ToString("O"));
    }

    private void ClearSession()
    {
        _secrets.Remove(AccessTokenKey);
        _secrets.Remove(RefreshTokenKey);
        _secrets.Remove(AccessExpiresAtKey);
    }

    private HttpRequestMessage CreateRequest(HttpMethod method, string relativePath, object? body, bool includeAuth, string? bearer = null)
    {
        if (string.IsNullOrWhiteSpace(_config.BaseUrl))
        {
            throw new InvalidOperationException("Chưa cấu hình BaseUrl của máy chủ Luna.");
        }

        string url = _config.BaseUrl.TrimEnd('/') + relativePath;
        HttpRequestMessage req = new(method, url);
        req.Headers.TryAddWithoutValidation("X-Luna-App", $"lim-desktop/{_appVersion}");
        req.Headers.AcceptLanguage.ParseAdd(string.IsNullOrWhiteSpace(_config.Language) ? "vi" : _config.Language);

        if (includeAuth && !string.IsNullOrWhiteSpace(bearer))
        {
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        }

        if (body is not null)
        {
            req.Content = JsonContent.Create(body, options: JsonOptions);
        }

        return req;
    }

    private static async Task<T> ReadJsonOrThrowAsync<T>(HttpResponseMessage resp, CancellationToken ct)
    {
        if (!resp.IsSuccessStatusCode)
        {
            throw await ReadProblemExceptionAsync(resp, ct);
        }

        T? result = await resp.Content.ReadFromJsonAsync<T>(JsonOptions, ct);
        return result ?? throw new LunaApiException((int)resp.StatusCode, "invalid_payload", "Phản hồi máy chủ rỗng.");
    }

    private static async Task<LunaApiException> ReadProblemExceptionAsync(HttpResponseMessage resp, CancellationToken ct)
    {
        string raw = await resp.Content.ReadAsStringAsync(ct);
        try
        {
            LunaProblemDetails? problem = JsonSerializer.Deserialize<LunaProblemDetails>(raw, JsonOptions);
            if (problem is not null)
            {
                string msg = !string.IsNullOrWhiteSpace(problem.Detail)
                    ? problem.Detail
                    : problem.Title ?? $"Lỗi HTTP {(int)resp.StatusCode}";
                return new LunaApiException((int)resp.StatusCode, problem.Code, msg);
            }
        }
        catch
        {
        }

        return new LunaApiException((int)resp.StatusCode, null, $"Máy chủ trả lỗi HTTP {(int)resp.StatusCode}.");
    }

    public void Dispose()
    {
        _refreshLock.Dispose();
        if (_ownsHttp)
        {
            _http.Dispose();
        }
    }
}
