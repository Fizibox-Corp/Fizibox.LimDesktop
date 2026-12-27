using Lim.Desktop.Core.Ai;
using Lim.Desktop.Core.Security;
using Lim.Desktop.Core.Storage;
using Lim.Desktop.Tools.Catalog;
using Lim.Desktop.Tools.Policy;
using Lim.Desktop.Tools.Sandbox;
using Xunit;

namespace Lim.Desktop.Core.Tests;

public sealed class CoreAndSecurityTests : IDisposable
{
    private readonly string _tempRoot;

    public CoreAndSecurityTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "LimDesktopTests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
    }

    [Fact]
    public void DpapiSecretStore_EncryptsAndRoundTripsSecret()
    {
        string path = Path.Combine(_tempRoot, "secrets.dpapi");
        DpapiSecretStore store = new(path);

        store.Set("byom.openai.api_key", "sk-test-secret-value-12345");
        Assert.Equal("sk-test-secret-value-12345", store.Get("byom.openai.api_key"));

        string rawText = File.ReadAllText(path);
        Assert.DoesNotContain("sk-test-secret-value-12345", rawText, StringComparison.Ordinal);

        store.Remove("byom.openai.api_key");
        Assert.Null(store.Get("byom.openai.api_key"));
    }

    [Fact]
    public async Task SqliteConversationStore_PersistsConversationsAndMessages()
    {
        string dbPath = Path.Combine(_tempRoot, "conv.db");
        SqliteConversationStore store = new(dbPath);
        await store.InitializeAsync();

        ConversationRecord conv = await store.CreateConversationAsync("Test Chat", "byom:ollama", "qwen2.5:7b");
        await store.AppendMessageAsync(conv.Id, new AiChatMessage(AiRole.User, "Xin chào Lim"));
        await store.AppendMessageAsync(conv.Id, new AiChatMessage(AiRole.Assistant, "Chào bạn!"));

        IReadOnlyList<AiChatMessage> msgs = await store.GetMessagesAsync(conv.Id);
        Assert.Equal(2, msgs.Count);
        Assert.Equal("Xin chào Lim", msgs[0].Content);
        Assert.Equal("Chào bạn!", msgs[1].Content);

        await store.SetArchivedAsync(conv.Id, true);
        Assert.Empty(await store.ListConversationsAsync(includeArchived: false));
        Assert.Single(await store.ListConversationsAsync(includeArchived: true));
    }

    [Fact]
    public void PathSandbox_AllowsWorkspace_AndBlocksTraversalAndSensitivePaths()
    {
        string workspace = Path.Combine(_tempRoot, "workspace");
        PathSandbox sandbox = new(workspace);

        SandboxCheckResult ok = sandbox.CheckPath("notes/hello.txt");
        Assert.True(ok.Allowed);

        SandboxCheckResult traversal = sandbox.CheckPath(@"..\..\outside.txt");
        Assert.False(traversal.Allowed);

        Assert.NotNull(PathSandbox.ValidateDirectoryGrant(@"C:\"));
        Assert.NotNull(PathSandbox.ValidateDirectoryGrant(Environment.GetFolderPath(Environment.SpecialFolder.Windows)));
        Assert.NotNull(PathSandbox.ValidateDirectoryGrant(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)));
        Assert.NotNull(PathSandbox.ValidateDirectoryGrant(Path.Combine(_tempRoot, ".ssh")));
        Assert.NotNull(PathSandbox.ValidateDirectoryGrant(Path.Combine(_tempRoot, "AppData", "Roaming", "Microsoft", "Credentials")));
    }

    [Fact]
    public void ToolPolicyEngine_EnforcesHardDeny_RiskyOptIn_AndEnterpriseGpo()
    {
        Assert.Equal(33, LimToolCatalog.All.Count);

        StubPolicyReader gpo = new(new EnterpriseToolPolicy());
        ToolPolicyEngine engine = new(gpo);
        Dictionary<string, bool> userEnabled = new();

        // Hard-denied is always blocked
        Assert.Equal(ToolDecisionOutcome.Denied, engine.Evaluate("denied.disable_av", userEnabled).Outcome);

        // Risky tool is OFF by default
        Assert.Equal(ToolDecisionOutcome.Denied, engine.Evaluate("network.scan", userEnabled).Outcome);

        // When user explicitly enables risky tool, it requires Passkey + visible indicator
        userEnabled["network.scan"] = true;
        ToolPolicyDecision riskyEnabled = engine.Evaluate("network.scan", userEnabled);
        Assert.Equal(ToolDecisionOutcome.RequirePasskey, riskyEnabled.Outcome);
        Assert.True(riskyEnabled.RequiresVisibleIndicator);

        // Session lock blocks non-lock-safe tools
        Assert.Equal(ToolDecisionOutcome.Denied, engine.Evaluate("network.scan", userEnabled, isSessionLocked: true).Outcome);

        // Enterprise GPO overrides user opt-in
        gpo.Current = new EnterpriseToolPolicy(DisableNetworkScan: true);
        ToolPolicyDecision gpoBlocked = engine.Evaluate("network.scan", userEnabled);
        Assert.Equal(ToolDecisionOutcome.Denied, gpoBlocked.Outcome);
        Assert.True(gpoBlocked.LockedByEnterprisePolicy);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch
        {
        }
    }

    private sealed class StubPolicyReader(EnterpriseToolPolicy initial) : IEnterprisePolicyReader
    {
        public EnterpriseToolPolicy Current { get; set; } = initial;
        public EnterpriseToolPolicy Read() => Current;
    }
}
