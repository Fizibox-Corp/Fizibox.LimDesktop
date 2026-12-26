using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Lim.Desktop.Core.Ai;
using Lim.Desktop.Core.Config;
using Lim.Desktop.Core.Security;

namespace Lim.Desktop.Providers.Byom;

public sealed class ByomAiProvider : IAiProvider, IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    private static readonly TimeSpan SseFirstChunkTimeout = TimeSpan.FromSeconds(120);
    private static readonly TimeSpan SseInterChunkTimeout = TimeSpan.FromSeconds(45);

    private readonly ByomProfile _profile;
    private readonly ISecretStore _secrets;
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;

    public string ProviderId => $"byom:{_profile.Id}";
    public string DisplayName => _profile.Name;
    public AiProviderCapabilities Capabilities { get; }

    public static string ApiKeySecretName(string profileId) => $"byom.{profileId}.api_key";
    public static string ApiKeyOriginSecretName(string profileId) => $"byom.{profileId}.api_key_origin";

    public ByomAiProvider(ByomProfile profile, ISecretStore secrets, HttpClient? httpClient = null)
    {
        _profile = profile;
        _secrets = secrets;
        _ownsHttp = httpClient is null;
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromMinutes(3) };
        bool supportsTools = profile.Kind is not (ByomProviderKind.Anthropic or ByomProviderKind.Gemini);
        Capabilities = new AiProviderCapabilities(
            SupportsStreaming: true,
            SupportsVision: true,
            SupportsLocalTools: supportsTools,
            SupportsCloudHistory: false,
            SupportsServerPolicy: false);
    }

    public static string ValidateAndNormalizeEndpoint(string? endpoint)
    {
        if (string.IsNullOrWhiteSpace(endpoint))
        {
            throw new InvalidOperationException("Chưa cấu hình Endpoint cho profile AI.");
        }

        if (!Uri.TryCreate(endpoint.Trim(), UriKind.Absolute, out Uri? uri))
        {
            throw new InvalidOperationException("Endpoint không hợp lệ.");
        }

        bool isHttps = uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase);
        bool isLoopbackHttp = uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase) && uri.IsLoopback;
        if (!isHttps && !isLoopbackHttp)
        {
            throw new InvalidOperationException("Endpoint AI bắt buộc dùng HTTPS (chỉ cho phép HTTP với localhost/loopback).");
        }

        return uri.AbsoluteUri.TrimEnd('/');
    }

    public static string GetEndpointOrigin(string validEndpoint) =>
        new Uri(validEndpoint).GetLeftPart(UriPartial.Authority).ToLowerInvariant();

    public IAsyncEnumerable<AiStreamEvent> StreamAsync(AiChatRequest request, CancellationToken ct = default)
    {
        return _profile.Kind switch
        {
            ByomProviderKind.Anthropic => StreamAnthropicAsync(request, ct),
            ByomProviderKind.Gemini => StreamGeminiAsync(request, ct),
            _ => StreamOpenAiCompatibleAsync(request, ct)
        };
    }

    public async Task<IReadOnlyList<AiModelInfo>> ListModelsAsync(CancellationToken ct = default)
    {
        if (_profile.Kind is ByomProviderKind.OpenAiCompatible or ByomProviderKind.Ollama)
        {
            try
            {
                string url = ValidateAndNormalizeEndpoint(_profile.Endpoint) + "/models";
                using HttpRequestMessage req = new(HttpMethod.Get, url);
                AttachOpenAiAuth(req);
                using HttpResponseMessage resp = await _http.SendAsync(req, ct);
                if (resp.IsSuccessStatusCode)
                {
                    using JsonDocument doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
                    if (doc.RootElement.TryGetProperty("data", out JsonElement arr) && arr.ValueKind == JsonValueKind.Array)
                    {
                        List<AiModelInfo> models = [];
                        foreach (JsonElement item in arr.EnumerateArray())
                        {
                            string? id = item.TryGetProperty("id", out JsonElement idEl) ? idEl.GetString() : null;
                            if (!string.IsNullOrWhiteSpace(id))
                            {
                                models.Add(new AiModelInfo(id, id, ProviderId, SupportsVision: true, SupportsTools: true));
                            }
                        }
                        if (models.Count > 0)
                        {
                            return models;
                        }
                    }
                }
            }
            catch
            {
                // Fall back to configured model ID below.
            }
        }

        return [new AiModelInfo(_profile.ModelId, _profile.ModelId, ProviderId, SupportsVision: true, SupportsTools: true)];
    }

    public async Task<AiHealthStatus> CheckHealthAsync(CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(_profile.Endpoint))
        {
            return new AiHealthStatus(false, "Chưa cấu hình Endpoint cho profile BYOM.");
        }

        if (_profile.RequiresApiKey && string.IsNullOrWhiteSpace(GetApiKey()))
        {
            return new AiHealthStatus(false, "Thiếu API Key cho profile " + _profile.Name);
        }

        try
        {
            IReadOnlyList<AiModelInfo> models = await ListModelsAsync(ct);
            return new AiHealthStatus(true, $"Sẵn sàng ({_profile.Name})", $"Model: {_profile.ModelId} ({models.Count} model)");
        }
        catch (Exception ex)
        {
            return new AiHealthStatus(false, $"Không kết nối được {_profile.Name}", ex.Message);
        }
    }

    private async IAsyncEnumerable<AiStreamEvent> StreamOpenAiCompatibleAsync(
        AiChatRequest request,
        [EnumeratorCancellation] CancellationToken ct)
    {
        string url = BuildOpenAiChatUrl();
        object[] messages = request.Messages.Select(BuildOpenAiMessage).ToArray();
        object[]? tools = request.Tools is { Count: > 0 }
            ? request.Tools.Select(t => (object)new
            {
                type = "function",
                function = new
                {
                    name = t.Name,
                    description = t.Description,
                    parameters = t.ParametersSchema
                }
            }).ToArray()
            : null;

        object payload = new
        {
            model = string.IsNullOrWhiteSpace(request.ModelId) ? _profile.ModelId : request.ModelId,
            messages,
            tools,
            stream = true,
            temperature = request.Temperature
        };

        using HttpRequestMessage req = new(HttpMethod.Post, url)
        {
            Content = JsonContent.Create(payload, options: JsonOptions)
        };
        AttachOpenAiAuth(req);

        using HttpResponseMessage resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!resp.IsSuccessStatusCode)
        {
            string err = await resp.Content.ReadAsStringAsync(ct);
            yield return new AiStreamEvent(AiStreamEventKind.Error, ErrorCode: ((int)resp.StatusCode).ToString(), ErrorMessage: string.IsNullOrWhiteSpace(err) ? $"HTTP {(int)resp.StatusCode}" : err);
            yield break;
        }

        await using Stream stream = await resp.Content.ReadAsStreamAsync(ct);
        using StreamReader reader = new(stream, Encoding.UTF8);

        Dictionary<int, (string Id, string Name, StringBuilder Args)> pendingToolCalls = new();
        bool sawDone = false;
        bool receivedAnyLine = false;
        string? finishReason = null;

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            TimeSpan timeout = receivedAnyLine ? SseInterChunkTimeout : SseFirstChunkTimeout;
            string? line = await ReadLineWithIdleTimeoutAsync(reader, timeout, ct);
            if (line is null)
            {
                break;
            }
            receivedAnyLine = true;

            if (!line.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string data = line["data:".Length..].Trim();
            if (data == "[DONE]")
            {
                sawDone = true;
                break;
            }

            var (contentDelta, reasoningDelta, chunkFinish) = ExtractOpenAiDelta(data, pendingToolCalls);
            if (!string.IsNullOrEmpty(chunkFinish))
            {
                finishReason = chunkFinish;
            }

            if (!string.IsNullOrEmpty(reasoningDelta))
            {
                yield return new AiStreamEvent(AiStreamEventKind.ThinkingDelta, Text: reasoningDelta);
            }

            if (!string.IsNullOrEmpty(contentDelta))
            {
                yield return new AiStreamEvent(AiStreamEventKind.TextDelta, Text: contentDelta);
            }
        }

        ct.ThrowIfCancellationRequested();

        bool streamCompletedCleanly = sawDone || finishReason is "stop" or "tool_calls" or "length";
        if (!streamCompletedCleanly)
        {
            yield return new AiStreamEvent(
                AiStreamEventKind.Error,
                ErrorCode: "stream_truncated",
                ErrorMessage: "Luồng phản hồi bị cắt ngang trước khi hoàn tất.");
            yield break;
        }

        foreach (var kv in pendingToolCalls.OrderBy(k => k.Key))
        {
            string id = string.IsNullOrWhiteSpace(kv.Value.Id) ? $"call_{kv.Key}" : kv.Value.Id;
            string name = kv.Value.Name;
            string argsJson = kv.Value.Args.Length == 0 ? "{}" : kv.Value.Args.ToString();
            if (!string.IsNullOrWhiteSpace(name))
            {
                if (!IsValidJsonObject(argsJson))
                {
                    yield return new AiStreamEvent(
                        AiStreamEventKind.Error,
                        ErrorCode: "invalid_tool_arguments",
                        ErrorMessage: $"Tham số JSON cho công cụ '{name}' bị cắt cụt hoặc không hợp lệ.");
                    yield break;
                }

                yield return new AiStreamEvent(AiStreamEventKind.ToolCall, ToolCall: new AiToolCall(id, name, argsJson));
            }
        }

        yield return new AiStreamEvent(AiStreamEventKind.Completed, ConversationId: request.ConversationId);
    }

    private async IAsyncEnumerable<AiStreamEvent> StreamAnthropicAsync(
        AiChatRequest request,
        [EnumeratorCancellation] CancellationToken ct)
    {
        string url = ValidateAndNormalizeEndpoint(_profile.Endpoint) + "/messages";
        string? systemPrompt = string.Join("\n\n", request.Messages.Where(m => m.Role == AiRole.System).Select(m => m.Content));
        var messages = request.Messages
            .Where(m => m.Role != AiRole.System)
            .Select(m => new
            {
                role = m.Role == AiRole.Assistant ? "assistant" : "user",
                content = m.Content
            }).ToArray();

        object payload = new
        {
            model = string.IsNullOrWhiteSpace(request.ModelId) ? _profile.ModelId : request.ModelId,
            max_tokens = request.MaxTokens ?? 4096,
            system = string.IsNullOrWhiteSpace(systemPrompt) ? null : systemPrompt,
            messages,
            stream = true
        };

        using HttpRequestMessage req = new(HttpMethod.Post, url)
        {
            Content = JsonContent.Create(payload, options: JsonOptions)
        };
        string? apiKey = GetApiKey();
        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            req.Headers.TryAddWithoutValidation("x-api-key", apiKey);
        }
        req.Headers.TryAddWithoutValidation("anthropic-version", "2023-06-01");

        using HttpResponseMessage resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!resp.IsSuccessStatusCode)
        {
            string err = await resp.Content.ReadAsStringAsync(ct);
            yield return new AiStreamEvent(AiStreamEventKind.Error, ErrorCode: ((int)resp.StatusCode).ToString(), ErrorMessage: err);
            yield break;
        }

        await using Stream stream = await resp.Content.ReadAsStreamAsync(ct);
        using StreamReader reader = new(stream, Encoding.UTF8);

        bool receivedAnyAnthropic = false;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            TimeSpan timeout = receivedAnyAnthropic ? SseInterChunkTimeout : SseFirstChunkTimeout;
            string? line = await ReadLineWithIdleTimeoutAsync(reader, timeout, ct);
            if (line is null)
            {
                break;
            }
            receivedAnyAnthropic = true;

            if (!line.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string data = line["data:".Length..].Trim();
            string? delta = ExtractAnthropicDelta(data);
            if (!string.IsNullOrEmpty(delta))
            {
                yield return new AiStreamEvent(AiStreamEventKind.TextDelta, Text: delta);
            }
        }

        ct.ThrowIfCancellationRequested();
        yield return new AiStreamEvent(AiStreamEventKind.Completed, ConversationId: request.ConversationId);
    }

    private async IAsyncEnumerable<AiStreamEvent> StreamGeminiAsync(
        AiChatRequest request,
        [EnumeratorCancellation] CancellationToken ct)
    {
        string model = string.IsNullOrWhiteSpace(request.ModelId) ? _profile.ModelId : request.ModelId;
        string? apiKey = GetApiKey();
        string baseEndpoint = ValidateAndNormalizeEndpoint(_profile.Endpoint);
        string url = $"{baseEndpoint}/models/{Uri.EscapeDataString(model)}:streamGenerateContent?alt=sse";

        string systemPrompt = string.Join("\n\n", request.Messages.Where(m => m.Role == AiRole.System).Select(m => m.Content));
        var contents = request.Messages
            .Where(m => m.Role != AiRole.System)
            .Select(m => new
            {
                role = m.Role == AiRole.Assistant ? "model" : "user",
                parts = new[] { new { text = m.Content } }
            }).ToArray();

        object payload = string.IsNullOrWhiteSpace(systemPrompt)
            ? new { contents }
            : new
            {
                systemInstruction = new { parts = new[] { new { text = systemPrompt } } },
                contents
            };

        using HttpRequestMessage req = new(HttpMethod.Post, url)
        {
            Content = JsonContent.Create(payload, options: JsonOptions)
        };
        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            req.Headers.TryAddWithoutValidation("x-goog-api-key", apiKey);
        }

        using HttpResponseMessage resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!resp.IsSuccessStatusCode)
        {
            string err = await resp.Content.ReadAsStringAsync(ct);
            yield return new AiStreamEvent(AiStreamEventKind.Error, ErrorCode: ((int)resp.StatusCode).ToString(), ErrorMessage: err);
            yield break;
        }

        await using Stream stream = await resp.Content.ReadAsStreamAsync(ct);
        using StreamReader reader = new(stream, Encoding.UTF8);

        bool receivedAnyGemini = false;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            TimeSpan timeout = receivedAnyGemini ? SseInterChunkTimeout : SseFirstChunkTimeout;
            string? line = await ReadLineWithIdleTimeoutAsync(reader, timeout, ct);
            if (line is null)
            {
                break;
            }
            receivedAnyGemini = true;

            if (!line.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string data = line["data:".Length..].Trim();
            string? delta = ExtractGeminiDelta(data);
            if (!string.IsNullOrEmpty(delta))
            {
                yield return new AiStreamEvent(AiStreamEventKind.TextDelta, Text: delta);
            }
        }

        ct.ThrowIfCancellationRequested();
        yield return new AiStreamEvent(AiStreamEventKind.Completed, ConversationId: request.ConversationId);
    }

    private static object BuildOpenAiMessage(AiChatMessage m)
    {
        if (m.Role == AiRole.Tool)
        {
            return new
            {
                role = "tool",
                tool_call_id = m.ToolCallId ?? "call_0",
                content = m.Content
            };
        }

        if (m.Role == AiRole.Assistant && m.ToolCalls is { Count: > 0 })
        {
            return new
            {
                role = "assistant",
                content = string.IsNullOrEmpty(m.Content) ? (string?)null : m.Content,
                tool_calls = m.ToolCalls.Select(tc => new
                {
                    id = tc.Id,
                    type = "function",
                    function = new { name = tc.Name, arguments = tc.ArgumentsJson }
                }).ToArray()
            };
        }

        string role = m.Role switch
        {
            AiRole.System => "system",
            AiRole.Assistant => "assistant",
            _ => "user"
        };

        if (m.ImagePaths is not { Count: > 0 })
        {
            return new { role, content = m.Content };
        }

        List<object> parts = [];
        if (!string.IsNullOrWhiteSpace(m.Content))
        {
            parts.Add(new { type = "text", text = m.Content });
        }

        foreach (string imgPath in m.ImagePaths)
        {
            if (!File.Exists(imgPath))
            {
                continue;
            }

            string ext = Path.GetExtension(imgPath).ToLowerInvariant();
            string mime = ext switch
            {
                ".jpg" or ".jpeg" => "image/jpeg",
                ".webp" => "image/webp",
                ".gif" => "image/gif",
                _ => "image/png"
            };

            string b64 = Convert.ToBase64String(File.ReadAllBytes(imgPath));
            parts.Add(new
            {
                type = "image_url",
                image_url = new { url = $"data:{mime};base64,{b64}" }
            });
        }

        return new { role, content = parts };
    }

    private string BuildOpenAiChatUrl()
    {
        string endpoint = ValidateAndNormalizeEndpoint(_profile.Endpoint);
        if (_profile.Kind == ByomProviderKind.AzureOpenAi)
        {
            string dep = Uri.EscapeDataString(_profile.AzureDeployment ?? _profile.ModelId);
            string ver = Uri.EscapeDataString(_profile.AzureApiVersion ?? "2024-10-21");
            return $"{endpoint}/openai/deployments/{dep}/chat/completions?api-version={ver}";
        }

        return endpoint + "/chat/completions";
    }

    private void AttachOpenAiAuth(HttpRequestMessage req)
    {
        string? apiKey = GetApiKey();
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return;
        }

        if (_profile.Kind == ByomProviderKind.AzureOpenAi)
        {
            req.Headers.TryAddWithoutValidation("api-key", apiKey);
        }
        else
        {
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        }
    }

    private string? GetApiKey()
    {
        string? key = _secrets.Get(ApiKeySecretName(_profile.Id));
        if (string.IsNullOrWhiteSpace(key))
        {
            return null;
        }

        string currentOrigin = GetEndpointOrigin(ValidateAndNormalizeEndpoint(_profile.Endpoint));
        string? boundOrigin = _secrets.Get(ApiKeyOriginSecretName(_profile.Id));
        // Require explicit origin binding so legacy/unbound keys cannot be sent to a different host
        if (string.IsNullOrWhiteSpace(boundOrigin) ||
            !string.Equals(boundOrigin, currentOrigin, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return key;
    }

    private static (string? Content, string? Reasoning, string? FinishReason) ExtractOpenAiDelta(
        string json,
        Dictionary<int, (string Id, string Name, StringBuilder Args)> pendingToolCalls)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("choices", out JsonElement choices) &&
                choices.ValueKind == JsonValueKind.Array &&
                choices.GetArrayLength() > 0)
            {
                JsonElement firstChoice = choices[0];
                string? finishReason = firstChoice.TryGetProperty("finish_reason", out JsonElement fr) && fr.ValueKind == JsonValueKind.String
                    ? fr.GetString()
                    : null;

                if (firstChoice.TryGetProperty("delta", out JsonElement delta))
                {
                    if (delta.TryGetProperty("tool_calls", out JsonElement tcArr) && tcArr.ValueKind == JsonValueKind.Array)
                    {
                        foreach (JsonElement item in tcArr.EnumerateArray())
                        {
                            int idx = item.TryGetProperty("index", out JsonElement idxEl) && idxEl.TryGetInt32(out int parsedIdx) ? parsedIdx : 0;
                            if (!pendingToolCalls.TryGetValue(idx, out var acc))
                            {
                                acc = (string.Empty, string.Empty, new StringBuilder());
                            }

                            if (item.TryGetProperty("id", out JsonElement idEl) && idEl.ValueKind == JsonValueKind.String)
                            {
                                acc.Id = idEl.GetString() ?? acc.Id;
                            }

                            if (item.TryGetProperty("function", out JsonElement fn) && fn.ValueKind == JsonValueKind.Object)
                            {
                                if (fn.TryGetProperty("name", out JsonElement nameEl) && nameEl.ValueKind == JsonValueKind.String)
                                {
                                    acc.Name += nameEl.GetString();
                                }
                                if (fn.TryGetProperty("arguments", out JsonElement argsEl) && argsEl.ValueKind == JsonValueKind.String)
                                {
                                    acc.Args.Append(argsEl.GetString());
                                }
                            }

                            pendingToolCalls[idx] = acc;
                        }
                    }

                    string? content = delta.TryGetProperty("content", out JsonElement c) && c.ValueKind == JsonValueKind.String
                        ? c.GetString()
                        : null;
                    string? reasoning = delta.TryGetProperty("reasoning_content", out JsonElement r) && r.ValueKind == JsonValueKind.String
                        ? r.GetString()
                        : null;
                    return (content, reasoning, finishReason);
                }

                return (null, null, finishReason);
            }
        }
        catch
        {
        }
        return (null, null, null);
    }

    private static bool IsValidJsonObject(string json)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            return doc.RootElement.ValueKind == JsonValueKind.Object;
        }
        catch
        {
            return false;
        }
    }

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

    private static string? ExtractAnthropicDelta(string json)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("type", out JsonElement type) &&
                type.GetString() == "content_block_delta" &&
                doc.RootElement.TryGetProperty("delta", out JsonElement delta) &&
                delta.TryGetProperty("text", out JsonElement text))
            {
                return text.GetString();
            }
        }
        catch
        {
        }
        return null;
    }

    private static string? ExtractGeminiDelta(string json)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("candidates", out JsonElement cands) &&
                cands.ValueKind == JsonValueKind.Array &&
                cands.GetArrayLength() > 0 &&
                cands[0].TryGetProperty("content", out JsonElement content) &&
                content.TryGetProperty("parts", out JsonElement parts) &&
                parts.ValueKind == JsonValueKind.Array &&
                parts.GetArrayLength() > 0 &&
                parts[0].TryGetProperty("text", out JsonElement text))
            {
                return text.GetString();
            }
        }
        catch
        {
        }
        return null;
    }

    public void Dispose()
    {
        if (_ownsHttp)
        {
            _http.Dispose();
        }
    }
}
