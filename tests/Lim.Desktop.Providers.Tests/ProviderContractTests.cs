using System.Net;
using System.Text;
using Lim.Desktop.Core.Ai;
using Lim.Desktop.Core.Config;
using Lim.Desktop.Core.Security;
using Lim.Desktop.Providers.Byom;
using Lim.Desktop.Providers.Luna;
using Xunit;

namespace Lim.Desktop.Providers.Tests;

public sealed class ProviderContractTests
{
    [Fact]
    public async Task LunaMobileV1Provider_PairAndStreamChat_MatchesMobileV1Contract()
    {
        InMemorySecretStore secrets = new();
        List<HttpRequestMessage> captured = [];
        List<string> bodies = [];

        FakeHandler handler = new(async req =>
        {
            captured.Add(req);
            bodies.Add(req.Content is null ? "" : await req.Content.ReadAsStringAsync());

            if (req.RequestUri!.AbsolutePath == "/api/mobile/v1/pair")
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""
                        {"accessToken":"jwt-abc","accessExpiresIn":1800,"refreshToken":"ref-xyz","refreshExpiresAt":"2027-01-25T00:00:00Z","tokenType":"DPoP"}
                        """, Encoding.UTF8, "application/json")
                };
            }

            if (req.RequestUri.AbsolutePath == "/api/mobile/v1/chat/stream")
            {
                string sse = ": heartbeat\n\nevent: delta\ndata: {\"text\":\"Xin \"}\n\nevent: delta\ndata: {\"text\":\"chào!\"}\n\nevent: done\ndata: {\"conversationId\":\"conv-1\",\"messageId\":\"msg-1\"}\n\n";
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(sse, Encoding.UTF8, "text/event-stream")
                };
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using HttpClient http = new(handler);
        LunaConnectionConfig cfg = new()
        {
            BaseUrl = "https://luna.example.com",
            DeviceId = Guid.Parse("11111111-2222-3333-4444-555555555555"),
            DeviceName = "WIN-TEST"
        };

        using LunaMobileV1Provider provider = new(cfg, secrets, "0.1.0", http);
        LunaAuthSession session = await provider.PairAsync("ABCD2345");
        Assert.Equal("jwt-abc", session.AccessToken);
        Assert.Contains("\"platform\":\"windows\"", bodies[0]);
        Assert.True(captured[0].Headers.Contains("X-Luna-App"));

        List<AiStreamEvent> events = [];
        await foreach (AiStreamEvent e in provider.StreamAsync(new AiChatRequest(null, "luna-copilot", [new AiChatMessage(AiRole.User, "Hello")])))
        {
            events.Add(e);
        }

        Assert.True(captured[1].Headers.Contains("Idempotency-Key"));
        Assert.Equal("DPoP", captured[1].Headers.Authorization?.Scheme);
        Assert.True(captured[1].Headers.Contains("DPoP"));
        string dpopJwt = captured[1].Headers.GetValues("DPoP").First();
        Assert.Equal(3, dpopJwt.Split('.').Length);
        Assert.Equal("Xin chào!", string.Concat(events.Where(e => e.Kind == AiStreamEventKind.TextDelta).Select(e => e.Text)));
        Assert.Contains(events, e => e.Kind == AiStreamEventKind.Completed && e.ConversationId == "conv-1");
    }

    [Fact]
    public void LunaMobileV1Provider_RejectsHttpAndClearsSessionWhenBaseUrlOriginChanges()
    {
        InMemorySecretStore secrets = new();
        secrets.Set("luna.access_token", "tok-1");
        secrets.Set("luna.refresh_token", "ref-1");
        secrets.Set("luna.token_origin", "https://luna-a.example.com");

        Assert.Throws<InvalidOperationException>(() => LunaMobileV1Provider.ValidateAndNormalizeBaseUrl("http://luna.example.com"));
        Assert.Equal("http://localhost:5000", LunaMobileV1Provider.ValidateAndNormalizeBaseUrl("http://localhost:5000/"));

        LunaConnectionConfig changedOriginCfg = new()
        {
            BaseUrl = "https://luna-b.example.com",
            TenantSlug = "demo"
        };
        using LunaMobileV1Provider provider = new(changedOriginCfg, secrets);
        Assert.False(provider.HasSession);
        Assert.Null(secrets.Get("luna.access_token"));
        Assert.Null(secrets.Get("luna.refresh_token"));
    }

    [Fact]
    public async Task ByomAiProvider_GeminiUsesHeaderAndSystemInstruction_AndOpenAiTruncatedStreamReturnsError()
    {
        InMemorySecretStore secrets = new();
        secrets.Set(ByomAiProvider.ApiKeySecretName("p-gem"), "gem-secret-key");
        secrets.Set(ByomAiProvider.ApiKeyOriginSecretName("p-gem"), "https://generativelanguage.googleapis.com");

        HttpRequestMessage? geminiReq = null;
        string? geminiBody = null;

        FakeHandler handler = new(async req =>
        {
            if (req.RequestUri!.AbsolutePath.Contains("streamGenerateContent"))
            {
                geminiReq = req;
                geminiBody = await req.Content!.ReadAsStringAsync();
                string sse = "data: {\"candidates\":[{\"content\":{\"parts\":[{\"text\":\"OK\"}]}}]}\n\n";
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(sse, Encoding.UTF8, "text/event-stream")
                };
            }

            if (req.RequestUri.AbsolutePath.EndsWith("/chat/completions"))
            {
                // Truncated SSE stream without [DONE] or finish_reason
                string truncated = "data: {\"choices\":[{\"delta\":{\"tool_calls\":[{\"index\":0,\"id\":\"c1\",\"function\":{\"name\":\"file_read\",\"arguments\":\"{\\\"path\\\":\\\"a\"}}]}}]}\n\n";
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(truncated, Encoding.UTF8, "text/event-stream")
                };
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using HttpClient http = new(handler);
        Assert.Throws<InvalidOperationException>(() => ByomAiProvider.ValidateAndNormalizeEndpoint("http://api.example.com/v1"));

        ByomProfile geminiProfile = new()
        {
            Id = "p-gem",
            Name = "Gemini",
            Kind = ByomProviderKind.Gemini,
            Endpoint = "https://generativelanguage.googleapis.com/v1beta",
            ModelId = "gemini-2.0-flash",
            RequiresApiKey = true
        };
        using ByomAiProvider gemini = new(geminiProfile, secrets, http);
        Assert.False(gemini.Capabilities.SupportsLocalTools);

        await foreach (AiStreamEvent _ in gemini.StreamAsync(new AiChatRequest("g1", "gemini-2.0-flash", [
            new AiChatMessage(AiRole.System, "Be concise"),
            new AiChatMessage(AiRole.User, "Hi")
        ])))
        {
        }

        Assert.NotNull(geminiReq);
        Assert.DoesNotContain("key=", geminiReq!.RequestUri!.Query, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("gem-secret-key", geminiReq.Headers.GetValues("x-goog-api-key").First());
        Assert.Contains("systemInstruction", geminiBody ?? "");

        ByomProfile oaiProfile = new()
        {
            Id = "p-oai",
            Name = "OpenAI",
            Kind = ByomProviderKind.OpenAiCompatible,
            Endpoint = "https://api.openai.com/v1",
            ModelId = "gpt-4o-mini"
        };
        using ByomAiProvider oai = new(oaiProfile, secrets, http);
        List<AiStreamEvent> oaiEvents = [];
        await foreach (AiStreamEvent e in oai.StreamAsync(new AiChatRequest("o1", "gpt-4o-mini", [new AiChatMessage(AiRole.User, "Hi")])))
        {
            oaiEvents.Add(e);
        }

        Assert.Contains(oaiEvents, e => e.Kind == AiStreamEventKind.Error && e.ErrorCode == "stream_truncated");
        Assert.DoesNotContain(oaiEvents, e => e.Kind == AiStreamEventKind.ToolCall);
    }

    [Fact]
    public async Task LunaMobileV1Provider_UploadFileAsync_ReturnsAttachmentId()
    {
        InMemorySecretStore secrets = new();
        secrets.Set("luna.access_token", "jwt-valid");
        secrets.Set("luna.access_expires_at", DateTimeOffset.UtcNow.AddMinutes(20).ToString("O"));
        secrets.Set("luna.token_origin", "https://luna.example.com");

        FakeHandler handler = new(req =>
        {
            if (req.RequestUri!.AbsolutePath == "/api/mobile/v1/uploads" && req.Method == HttpMethod.Post)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"id":"att-999"}""", Encoding.UTF8, "application/json")
                });
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });

        string tmpFile = Path.Combine(Path.GetTempPath(), "lim-upload-test-" + Guid.NewGuid().ToString("N") + ".txt");
        await File.WriteAllTextAsync(tmpFile, "hello upload");
        try
        {
            using HttpClient http = new(handler);
            LunaConnectionConfig cfg = new() { BaseUrl = "https://luna.example.com" };
            using LunaMobileV1Provider provider = new(cfg, secrets, "0.1.0", http);

            string id = await provider.UploadFileAsync(tmpFile);
            Assert.Equal("att-999", id);
        }
        finally
        {
            File.Delete(tmpFile);
        }
    }

    [Fact]
    public async Task ByomAiProvider_OpenAiAndAnthropic_StreamsDeltasCorrectly()
    {
        InMemorySecretStore secrets = new();
        secrets.Set(ByomAiProvider.ApiKeySecretName("p-openai"), "sk-test");
        secrets.Set(ByomAiProvider.ApiKeyOriginSecretName("p-openai"), "https://api.openai.com");
        secrets.Set(ByomAiProvider.ApiKeyOriginSecretName("p-claude"), "https://api.anthropic.com");
        secrets.Set(ByomAiProvider.ApiKeySecretName("p-claude"), "sk-ant-test");

        FakeHandler handler = new(req =>
        {
            if (req.RequestUri!.AbsolutePath.EndsWith("/chat/completions", StringComparison.Ordinal))
            {
                string sse = "data: {\"choices\":[{\"delta\":{\"content\":\"Hello \"}}]}\n\ndata: {\"choices\":[{\"delta\":{\"content\":\"Lim\"}}]}\n\ndata: [DONE]\n\n";
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(sse, Encoding.UTF8, "text/event-stream")
                });
            }

            if (req.RequestUri.AbsolutePath.EndsWith("/messages", StringComparison.Ordinal))
            {
                string sse = "event: content_block_delta\ndata: {\"type\":\"content_block_delta\",\"delta\":{\"type\":\"text_delta\",\"text\":\"Chào từ Claude\"}}\n\n";
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(sse, Encoding.UTF8, "text/event-stream")
                });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });

        using HttpClient http = new(handler);

        ByomProfile openAiProfile = new()
        {
            Id = "p-openai",
            Name = "OpenAI",
            Kind = ByomProviderKind.OpenAiCompatible,
            Endpoint = "https://api.openai.com/v1",
            ModelId = "gpt-4o-mini",
            RequiresApiKey = true
        };
        using ByomAiProvider openAi = new(openAiProfile, secrets, http);
        List<string?> chunks1 = [];
        await foreach (AiStreamEvent e in openAi.StreamAsync(new AiChatRequest("c1", "gpt-4o-mini", [new AiChatMessage(AiRole.User, "Hi")])))
        {
            if (e.Kind == AiStreamEventKind.TextDelta)
            {
                chunks1.Add(e.Text);
            }
        }
        Assert.Equal("Hello Lim", string.Concat(chunks1));

        ByomProfile claudeProfile = new()
        {
            Id = "p-claude",
            Name = "Claude",
            Kind = ByomProviderKind.Anthropic,
            Endpoint = "https://api.anthropic.com/v1",
            ModelId = "claude-3-5-sonnet-latest",
            RequiresApiKey = true
        };
        using ByomAiProvider claude = new(claudeProfile, secrets, http);
        List<string?> chunks2 = [];
        await foreach (AiStreamEvent e in claude.StreamAsync(new AiChatRequest("c2", "claude-3-5-sonnet-latest", [new AiChatMessage(AiRole.User, "Hi")])))
        {
            if (e.Kind == AiStreamEventKind.TextDelta)
            {
                chunks2.Add(e.Text);
            }
        }
        Assert.Equal("Chào từ Claude", string.Concat(chunks2));
    }

    private sealed class InMemorySecretStore : ISecretStore
    {
        private readonly Dictionary<string, string> _map = new(StringComparer.Ordinal);
        public string? Get(string key) => _map.TryGetValue(key, out string? v) ? v : null;
        public void Set(string key, string value) => _map[key] = value;
        public void Remove(string key) => _map.Remove(key);
    }

    private sealed class FakeHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            responder(request);
    }
}
