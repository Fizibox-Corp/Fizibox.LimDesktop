using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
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
    private const string TokenOriginKey = "luna.token_origin";
    private const string TokenTypeKey = "luna.token_type";
    private const string DpopPrivateKeySecret = "luna.dpop_private_key";
    private static readonly TimeSpan SseFirstChunkTimeout = TimeSpan.FromSeconds(120);
    private static readonly TimeSpan SseInterChunkTimeout = TimeSpan.FromSeconds(45);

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

    public bool HasSession
    {
        get
        {
            if (string.IsNullOrWhiteSpace(_secrets.Get(RefreshTokenKey)))
            {
                return false;
            }

            if (!TryGetCurrentOrigin(out string currentOrigin))
            {
                return false;
            }

            string? boundOrigin = _secrets.Get(TokenOriginKey);
            // Treat legacy sessions without a recorded origin as mismatched and clear them
            if (string.IsNullOrWhiteSpace(boundOrigin) ||
                !string.Equals(boundOrigin, currentOrigin, StringComparison.OrdinalIgnoreCase))
            {
                ClearSession();
                return false;
            }

            return true;
        }
    }

    public LunaMobileV1Provider(
        LunaConnectionConfig config,
        ISecretStore secrets,
        string? appVersion = null,
        HttpClient? httpClient = null)
    {
        _config = config;
        _secrets = secrets;
        _appVersion = string.IsNullOrWhiteSpace(appVersion) ? AppVersionInfo.Current : appVersion;
        _ownsHttp = httpClient is null;
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(120) };
    }

    public static string ValidateAndNormalizeBaseUrl(string? baseUrl)
    {
        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            throw new InvalidOperationException("Chưa cấu hình BaseUrl của máy chủ Luna.");
        }

        if (!Uri.TryCreate(baseUrl.Trim(), UriKind.Absolute, out Uri? uri))
        {
            throw new InvalidOperationException("BaseUrl của máy chủ Luna không hợp lệ.");
        }

        bool isHttps = uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase);
        bool isLoopbackHttp = uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase) && uri.IsLoopback;
        if (!isHttps && !isLoopbackHttp)
        {
            throw new InvalidOperationException("Máy chủ Luna bắt buộc sử dụng HTTPS (chỉ cho phép HTTP với localhost/loopback).");
        }

        return uri.AbsoluteUri.TrimEnd('/');
    }

    public static string GetOrigin(string validBaseUrl)
    {
        Uri uri = new(validBaseUrl);
        return uri.GetLeftPart(UriPartial.Authority).ToLowerInvariant();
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
                LunaApiException problem = await ReadProblemExceptionAsync(resp, ct);
                if (!string.IsNullOrWhiteSpace(problem.ErrorCode) &&
                    problem.ErrorCode.StartsWith("dpop_", StringComparison.OrdinalIgnoreCase))
                {
                    // Clock skew or DPoP mismatch — preserve session and prompt user to check system clock
                    throw new LunaApiException(
                        401,
                        problem.ErrorCode,
                        $"Xác thực DPoP bị từ chối ({problem.ErrorCode}). Vui lòng kiểm tra đồng hồ ngày/giờ trên Windows có bị lệch không.");
                }

                ClearSession();
                throw problem;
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

        bool receivedAnyLine = false;
        while (!ct.IsCancellationRequested)
        {
            TimeSpan timeout = receivedAnyLine ? SseInterChunkTimeout : SseFirstChunkTimeout;
            string? line = await ReadLineWithIdleTimeoutAsync(reader, timeout, ct);
            if (line is null)
            {
                break;
            }
            receivedAnyLine = true;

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
        EnsureSessionOriginMatchesOrClear();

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
        string normalized = ValidateAndNormalizeBaseUrl(_config.BaseUrl);
        string origin = GetOrigin(normalized);
        string scheme = string.Equals(session.TokenType, "Bearer", StringComparison.OrdinalIgnoreCase) ? "Bearer" : "DPoP";
        _secrets.SetMany(new Dictionary<string, string?>
        {
            [AccessTokenKey] = session.AccessToken,
            [RefreshTokenKey] = session.RefreshToken,
            [AccessExpiresAtKey] = DateTimeOffset.UtcNow.AddSeconds(session.AccessExpiresIn).ToString("O"),
            [TokenOriginKey] = origin,
            [TokenTypeKey] = scheme
        });
    }

    private void ClearSession()
    {
        _secrets.SetMany(new Dictionary<string, string?>
        {
            [AccessTokenKey] = null,
            [RefreshTokenKey] = null,
            [AccessExpiresAtKey] = null,
            [TokenOriginKey] = null,
            [TokenTypeKey] = null
        });
    }

    private void EnsureSessionOriginMatchesOrClear()
    {
        string normalized = ValidateAndNormalizeBaseUrl(_config.BaseUrl);
        string currentOrigin = GetOrigin(normalized);
        string? boundOrigin = _secrets.Get(TokenOriginKey);
        if (string.IsNullOrWhiteSpace(boundOrigin) ||
            !string.Equals(boundOrigin, currentOrigin, StringComparison.OrdinalIgnoreCase))
        {
            ClearSession();
        }
    }

    private bool TryGetCurrentOrigin(out string origin)
    {
        try
        {
            string normalized = ValidateAndNormalizeBaseUrl(_config.BaseUrl);
            origin = GetOrigin(normalized);
            return true;
        }
        catch
        {
            origin = string.Empty;
            return false;
        }
    }

    private HttpRequestMessage CreateRequest(HttpMethod method, string relativePath, object? body, bool includeAuth, string? bearer = null)
    {
        string normalizedBase = ValidateAndNormalizeBaseUrl(_config.BaseUrl);
        if (includeAuth)
        {
            EnsureSessionOriginMatchesOrClear();
        }

        string url = normalizedBase + relativePath;
        HttpRequestMessage req = new(method, url);
        req.Headers.TryAddWithoutValidation("X-Luna-App", $"lim-desktop/{_appVersion}");
        req.Headers.AcceptLanguage.ParseAdd(string.IsNullOrWhiteSpace(_config.Language) ? "vi" : _config.Language);

        // Attach RFC 9449 DPoP proof (ES256 P-256) for auth/token endpoints and authenticated calls
        string dpopProof = CreateDpopProof(method.Method, url, includeAuth ? bearer : null);
        req.Headers.TryAddWithoutValidation("DPoP", dpopProof);

        if (includeAuth && !string.IsNullOrWhiteSpace(bearer))
        {
            string scheme = string.Equals(_secrets.Get(TokenTypeKey), "Bearer", StringComparison.OrdinalIgnoreCase)
                ? "Bearer"
                : "DPoP";
            req.Headers.Authorization = new AuthenticationHeaderValue(scheme, bearer);
        }

        if (body is not null)
        {
            req.Content = JsonContent.Create(body, options: JsonOptions);
        }

        return req;
    }

    private string CreateDpopProof(string httpMethod, string fullUrl, string? accessToken)
    {
        using ECDsa ecdsa = LoadOrCreateDpopKey();
        ECParameters pub = ecdsa.ExportParameters(includePrivateParameters: false);

        Uri uri = new(fullUrl);
        string htu = uri.GetLeftPart(UriPartial.Path);

        object headerObj = new
        {
            typ = "dpop+jwt",
            alg = "ES256",
            jwk = new
            {
                kty = "EC",
                crv = "P-256",
                x = Base64UrlEncode(pub.Q.X!),
                y = Base64UrlEncode(pub.Q.Y!)
            }
        };

        Dictionary<string, object> payloadObj = new()
        {
            ["htm"] = httpMethod.ToUpperInvariant(),
            ["htu"] = htu,
            ["iat"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            ["jti"] = Guid.NewGuid().ToString("N")
        };

        if (!string.IsNullOrEmpty(accessToken))
        {
            byte[] athHash = SHA256.HashData(Encoding.UTF8.GetBytes(accessToken));
            payloadObj["ath"] = Base64UrlEncode(athHash);
        }

        string headerB64 = Base64UrlEncode(JsonSerializer.SerializeToUtf8Bytes(headerObj));
        string payloadB64 = Base64UrlEncode(JsonSerializer.SerializeToUtf8Bytes(payloadObj));
        string signingInput = $"{headerB64}.{payloadB64}";
        byte[] sig = ecdsa.SignData(Encoding.UTF8.GetBytes(signingInput), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return $"{signingInput}.{Base64UrlEncode(sig)}";
    }

    private ECDsa LoadOrCreateDpopKey()
    {
        string? stored = _secrets.Get(DpopPrivateKeySecret);
        if (!string.IsNullOrWhiteSpace(stored))
        {
            try
            {
                ECDsa existing = ECDsa.Create();
                existing.ImportPkcs8PrivateKey(Convert.FromBase64String(stored), out _);
                return existing;
            }
            catch
            {
            }
        }

        ECDsa created = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        byte[] pkcs8 = created.ExportPkcs8PrivateKey();
        try
        {
            _secrets.Set(DpopPrivateKeySecret, Convert.ToBase64String(pkcs8));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(pkcs8);
        }

        return created;
    }

    private static string Base64UrlEncode(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static async Task<string?> ReadLineWithIdleTimeoutAsync(StreamReader reader, TimeSpan idleTimeout, CancellationToken ct)
    {
        using CancellationTokenSource idleCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        idleCts.CancelAfter(idleTimeout);
        try
        {
            return await reader.ReadLineAsync(idleCts.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException($"Luồng SSE không nhận được dữ liệu quá {(int)idleTimeout.TotalSeconds} giây.");
        }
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
