using System.Text.Json;
using Lim.Desktop.Core.Storage;
using Lim.Desktop.Tools.Execution;
using Lim.Desktop.Tools.Policy;
using Lim.Desktop.Tools.Sandbox;
using Lim.Desktop.Tools.Security;
using Xunit;

namespace Lim.Desktop.Core.Tests;

public sealed class ToolExecutionTests : IDisposable
{
    private readonly string _tempRoot;

    public ToolExecutionTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "LimDesktopExecTests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
    }

    [Fact]
    public async Task LocalToolExecutor_FileWriteRead_CreatesBackupAndEnforcesSandbox()
    {
        string workspace = Path.Combine(_tempRoot, "ws");
        string logs = Path.Combine(_tempRoot, "logs");
        PathSandbox sandbox = new(workspace);
        ToolPolicyEngine policy = new(new StubPolicyReader(new EnterpriseToolPolicy()));
        ActiveToolRegistry active = new();
        StubConsentVerifier hello = new(verified: true);
        JsonlAuditLogger audit = new(logs);

        LocalToolExecutor exec = new(sandbox, policy, active, hello, audit);
        ToolExecutionContext ctx = new(
            EnabledRiskyTools: new Dictionary<string, bool>(),
            ConfirmAsync: (_, _) => Task.FromResult(true));

        // Write v1
        using JsonDocument w1 = JsonDocument.Parse("""{"path":"demo.txt","content":"version-1"}""");
        ToolExecutionResult r1 = await exec.ExecuteAsync("file.write", w1.RootElement, ctx);
        Assert.True(r1.Succeeded);

        // Overwrite v2 -> creates .lim-bak with version-1
        using JsonDocument w2 = JsonDocument.Parse("""{"path":"demo.txt","content":"version-2"}""");
        ToolExecutionResult r2 = await exec.ExecuteAsync("file.write", w2.RootElement, ctx);
        Assert.True(r2.Succeeded);
        Assert.Equal("version-1", File.ReadAllText(Path.Combine(workspace, "demo.txt.lim-bak")));

        // Read back v2
        using JsonDocument rd = JsonDocument.Parse("""{"path":"demo.txt"}""");
        ToolExecutionResult r3 = await exec.ExecuteAsync("file.read", rd.RootElement, ctx);
        Assert.True(r3.Succeeded);
        Assert.Equal("version-2", r3.Output);

        // Block path outside sandbox
        using JsonDocument bad = JsonDocument.Parse("""{"path":"..\\..\\escape.txt","content":"nope"}""");
        ToolExecutionResult r4 = await exec.ExecuteAsync("file.write", bad.RootElement, ctx);
        Assert.False(r4.Succeeded);
    }

    [Fact]
    public async Task LocalToolExecutor_RiskyShell_RequiresOptInAndWindowsHello()
    {
        string workspace = Path.Combine(_tempRoot, "ws2");
        string logs = Path.Combine(_tempRoot, "logs2");
        PathSandbox sandbox = new(workspace);
        ToolPolicyEngine policy = new(new StubPolicyReader(new EnterpriseToolPolicy()));
        ActiveToolRegistry active = new();
        StubConsentVerifier hello = new(verified: false);
        JsonlAuditLogger audit = new(logs);

        LocalToolExecutor exec = new(sandbox, policy, active, hello, audit);
        using JsonDocument cmdArgs = JsonDocument.Parse("""{"command":"echo lim-ok"}""");

        // 1. Denied when not opted-in
        ToolExecutionResult denied = await exec.ExecuteAsync("shell.exec", cmdArgs.RootElement, new ToolExecutionContext(new Dictionary<string, bool>()));
        Assert.False(denied.Succeeded);

        // 2. Opted-in, but Windows Hello fails -> denied
        Dictionary<string, bool> enabled = new() { ["shell.exec"] = true };
        ToolExecutionResult helloFail = await exec.ExecuteAsync("shell.exec", cmdArgs.RootElement, new ToolExecutionContext(enabled));
        Assert.False(helloFail.Succeeded);

        // 3. Opted-in + Windows Hello verified -> succeeds
        hello.Verified = true;
        ToolExecutionResult ok = await exec.ExecuteAsync("shell.exec", cmdArgs.RootElement, new ToolExecutionContext(enabled));
        Assert.True(ok.Succeeded);
        Assert.Contains("lim-ok", ok.Output);
    }

    [Fact]
    public async Task LocalToolExecutor_SystemResourcesAndPorts_RunAutoAndWriteAudit()
    {
        string workspace = Path.Combine(_tempRoot, "ws3");
        string logs = Path.Combine(_tempRoot, "logs3");
        LocalToolExecutor exec = new(
            new PathSandbox(workspace),
            new ToolPolicyEngine(new StubPolicyReader(new EnterpriseToolPolicy())),
            new ActiveToolRegistry(),
            new StubConsentVerifier(true),
            new JsonlAuditLogger(logs));

        using JsonDocument empty = JsonDocument.Parse("{}");
        ToolExecutionContext ctx = new(new Dictionary<string, bool>());

        ToolExecutionResult sys = await exec.ExecuteAsync("system.resources", empty.RootElement, ctx);
        Assert.True(sys.Succeeded);
        Assert.Contains(Environment.MachineName, sys.Output);

        ToolExecutionResult ports = await exec.ExecuteAsync("network.ports", empty.RootElement, ctx);
        Assert.True(ports.Succeeded);

        string[] auditFiles = Directory.GetFiles(logs, "audit-*.jsonl");
        Assert.Single(auditFiles);
        string content = File.ReadAllText(auditFiles[0]);
        Assert.Contains("system.resources", content);
        Assert.Contains("network.ports", content);
    }

    [Fact]
    public void ActiveToolRegistry_CancelNonLockSafe_OnlyCancelsRiskyRuns()
    {
        ActiveToolRegistry registry = new();
        using IDisposable h1 = registry.Register("file.read", allowWhileLocked: true, requiresVisibleIndicator: false, CancellationToken.None, out CancellationTokenSource cts1);
        using IDisposable h2 = registry.Register("network.scan", allowWhileLocked: false, requiresVisibleIndicator: true, CancellationToken.None, out CancellationTokenSource cts2);

        Assert.Equal(2, registry.ActiveCount);
        Assert.True(registry.HasVisibleIndicatorActive);

        int canceled = registry.CancelNonLockSafe();
        Assert.Equal(1, canceled);
        Assert.False(cts1.IsCancellationRequested);
        Assert.True(cts2.IsCancellationRequested);
    }

    [Fact]
    public void DesktopAutomationEngine_ParsesHotkeysAndObservesWindows()
    {
        Assert.True(Lim.Desktop.Tools.ComputerUse.DesktopAutomationEngine.TryParseHotkey("Ctrl+Shift+S", out List<ushort> vks));
        Assert.Equal(3, vks.Count);
        Assert.False(Lim.Desktop.Tools.ComputerUse.DesktopAutomationEngine.TryParseHotkey("InvalidKeyName", out _));

        Lim.Desktop.Tools.ComputerUse.DesktopAutomationEngine engine = new();
        Lim.Desktop.Tools.ComputerUse.DesktopObservation obs = engine.Observe();
        Assert.NotNull(obs.OpenWindows);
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

    private sealed class StubPolicyReader(EnterpriseToolPolicy policy) : IEnterprisePolicyReader
    {
        public EnterpriseToolPolicy Read() => policy;
    }

    private sealed class StubConsentVerifier(bool verified) : IUserConsentVerifier
    {
        public bool Verified { get; set; } = verified;
        public Task<bool> IsAvailableAsync(CancellationToken ct = default) => Task.FromResult(true);
        public Task<ConsentVerificationResult> VerifyAsync(nint ownerHwnd, string promptMessage, CancellationToken ct = default) =>
            Task.FromResult(new ConsentVerificationResult(Verified, Verified ? null : "Stub rejected"));
    }
}
