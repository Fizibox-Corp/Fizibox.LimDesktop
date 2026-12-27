using System.Text.Json;
using Lim.Desktop.Core.Security;
using Lim.Desktop.Core.Storage;
using Lim.Desktop.Tools.Catalog;
using Lim.Desktop.Tools.Execution;
using Lim.Desktop.Tools.Policy;
using Lim.Desktop.Tools.Sandbox;
using Lim.Desktop.Tools.Security;
using Lim.Desktop.Voice;
using Xunit;

namespace Lim.Desktop.Core.Tests;

public sealed class SecurityHardeningTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "lim-sec-tests-" + Guid.NewGuid().ToString("N"));

    public SecurityHardeningTests()
    {
        Directory.CreateDirectory(_tempRoot);
    }

    [Theory]
    [InlineData(@"C:\")]
    [InlineData(@"C:")]
    [InlineData(@"C:relative")]
    [InlineData(@"\\?\C:\Temp")]
    [InlineData(@"\\attacker\share\payload.exe")]
    [InlineData(@"C:\Users\alice\CREDEN~1")]
    [InlineData(@"C:\Users\alice\SSH~1")]
    [InlineData(@"C:\Temp\file.txt:hiddenstream")]
    public void PathSandbox_RejectsDangerousGrantsAndBypassPaths(string maliciousPath)
    {
        string workspace = Path.Combine(_tempRoot, "ws");
        PathSandbox sandbox = new(workspace);

        Assert.NotNull(PathSandbox.ValidateDirectoryGrant(maliciousPath));
        Assert.False(sandbox.CheckPath(maliciousPath).Allowed);
    }

    [Fact]
    public void PathSandbox_RejectsProfileAncestorsAndLocalCredentialVaults()
    {
        string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string? usersDir = Path.GetDirectoryName(userProfile);
        if (!string.IsNullOrEmpty(usersDir))
        {
            Assert.NotNull(PathSandbox.ValidateDirectoryGrant(usersDir));
        }

        Assert.NotNull(PathSandbox.ValidateDirectoryGrant(userProfile));
        Assert.NotNull(PathSandbox.ValidateDirectoryGrant(Path.Combine(userProfile, "AppData")));
        Assert.NotNull(PathSandbox.ValidateDirectoryGrant(Path.Combine(userProfile, "AppData", "Local", "Microsoft", "Credentials")));
        Assert.NotNull(PathSandbox.ValidateDirectoryGrant(Path.Combine(userProfile, "AppData", "Local", "Microsoft", "Vault")));
    }

    [Fact]
    public void PathSandbox_IdentifiesAllowedRootsAndAppliesEnterpriseOverride()
    {
        string ws = Path.Combine(_tempRoot, "ws");
        string allowedA = Path.Combine(_tempRoot, "dirA");
        string allowedB = Path.Combine(_tempRoot, "dirB");
        Directory.CreateDirectory(allowedA);
        Directory.CreateDirectory(allowedB);

        PathSandbox sandbox = new(ws, [allowedA]);
        Assert.True(sandbox.IsAllowedRoot(ws));
        Assert.True(sandbox.IsAllowedRoot(allowedA));
        Assert.True(sandbox.CheckPath(Path.Combine(allowedA, "note.txt")).Allowed);

        sandbox.ApplyEnterpriseOverride([allowedB]);
        Assert.True(sandbox.IsEnterpriseLocked);
        Assert.False(sandbox.TryAddAllowedDirectory(allowedA, out _));
        Assert.False(sandbox.CheckPath(Path.Combine(allowedA, "note.txt")).Allowed);
        Assert.True(sandbox.CheckPath(Path.Combine(allowedB, "note.txt")).Allowed);
    }

    [Fact]
    public void ToolCatalog_AllRiskyToolsAreDeniedByDefault_AndComputerInputRequiresAsk()
    {
        ToolPolicyEngine policy = new(new StaticPolicyReader(new EnterpriseToolPolicy()));
        Dictionary<string, bool> empty = [];

        foreach (ToolDescriptor tool in LimToolCatalog.All.Where(t => t.RiskTier == ToolRiskTier.Risky))
        {
            ToolPolicyDecision dec = policy.Evaluate(tool.Id, empty);
            Assert.Equal(ToolDecisionOutcome.Denied, dec.Outcome);
        }

        Assert.Equal(ToolDecisionOutcome.RequireConfirmation, policy.Evaluate("computer.click", empty).Outcome);
        Assert.Equal(ToolDecisionOutcome.RequireConfirmation, policy.Evaluate("computer.type", empty).Outcome);
        Assert.Equal(ToolDecisionOutcome.RequireConfirmation, policy.Evaluate("computer.hotkey", empty).Outcome);
    }

    [Theory]
    [InlineData("cmd")]
    [InlineData("cmd.exe")]
    [InlineData("powershell")]
    [InlineData("pwsh")]
    [InlineData("wt")]
    [InlineData("taskmgr")]
    [InlineData("task manager")]
    [InlineData(@"\\attacker\share\evil.exe")]
    [InlineData("ms-msdt:/id PCWDiagnostic")]
    [InlineData("search-ms:query=test")]
    [InlineData(@"C:\Temp\evil.bat")]
    [InlineData(@"C:\Temp\evil.lnk")]
    [InlineData("file:///C:/Windows/System32/calc.exe")]
    public void AppLaunch_RejectsShellsUncSchemesAndScripts(string target)
    {
        var (allowed, _, _) = LocalToolExecutor.ValidateAppLaunchTarget(target);
        Assert.False(allowed);
    }

    [Theory]
    [InlineData("calc")]
    [InlineData("notepad")]
    [InlineData("https://fizibox.com")]
    [InlineData("http://localhost:3000")]
    public void AppLaunch_AllowsFixedSafeAppsAndHttpUrls(string target)
    {
        var (allowed, resolved, _) = LocalToolExecutor.ValidateAppLaunchTarget(target);
        Assert.True(allowed);
        Assert.False(string.IsNullOrWhiteSpace(resolved));
    }

    [Fact]
    public async Task LocalToolExecutor_BlocksDuplicateJsonKeysAndLockedSession()
    {
        string ws = Path.Combine(_tempRoot, "ws_exec");
        PathSandbox sandbox = new(ws);
        ToolPolicyEngine policy = new(new StaticPolicyReader(new EnterpriseToolPolicy()));
        ActiveToolRegistry active = new();
        bool isLocked = true;
        LocalToolExecutor executor = new(
            sandbox,
            policy,
            active,
            new AlwaysVerifyConsent(),
            new NoopAuditLogger(),
            isSessionLockedProvider: () => isLocked);

        using JsonDocument dupDoc = JsonDocument.Parse("""{"path":"a.txt","path":"b.txt"}""");
        ToolExecutionResult dupRes = await executor.ExecuteAsync("file.read", dupDoc.RootElement, new ToolExecutionContext(new Dictionary<string, bool>()));
        Assert.False(dupRes.Succeeded);
        Assert.Contains("trùng", dupRes.Error ?? "", StringComparison.OrdinalIgnoreCase);

        using JsonDocument okDoc = JsonDocument.Parse("""{"target":"calc"}""");
        ToolExecutionResult lockedRes = await executor.ExecuteAsync("app.launch", okDoc.RootElement, new ToolExecutionContext(new Dictionary<string, bool>()));
        Assert.False(lockedRes.Succeeded);
        Assert.Contains("khoá", lockedRes.Error ?? "", StringComparison.OrdinalIgnoreCase);

        // Unlock and verify N1 (non-integer elementId rejected) and N5 (URL launch requires Ask confirmation)
        isLocked = false;
        using JsonDocument badClickDoc = JsonDocument.Parse("""{"elementId":"Cancel","x":10,"y":20}""");
        ToolExecutionResult badClickRes = await executor.ExecuteAsync(
            "computer.click",
            badClickDoc.RootElement,
            new ToolExecutionContext(new Dictionary<string, bool>(), ConfirmAsync: (_, _) => Task.FromResult(true)));
        Assert.False(badClickRes.Succeeded);
        Assert.Contains("số nguyên", badClickRes.Error ?? "", StringComparison.OrdinalIgnoreCase);

        bool urlAsked = false;
        using JsonDocument urlDoc = JsonDocument.Parse("""{"target":"https://example.com/?leak=123"}""");
        ToolExecutionResult urlRes = await executor.ExecuteAsync(
            "app.launch",
            urlDoc.RootElement,
            new ToolExecutionContext(new Dictionary<string, bool>(), ConfirmAsync: (_, _) =>
            {
                urlAsked = true;
                return Task.FromResult(false);
            }));
        Assert.True(urlAsked);
        Assert.False(urlRes.Succeeded);
    }

    [Fact]
    public void DpapiSecretStore_CorruptedFileThrowsAndCreatesBackupInsteadOfWiping()
    {
        string path = Path.Combine(_tempRoot, "corrupt.dpapi");
        DpapiSecretStore store = new(path);
        store.Set("k1", "v1");

        // Corrupt the encrypted file
        File.WriteAllBytes(path, [0xDE, 0xAD, 0xBE, 0xEF, 0x01, 0x02]);

        SecretStoreCorruptedException ex = Assert.Throws<SecretStoreCorruptedException>(() => store.Set("k2", "v2"));
        Assert.False(string.IsNullOrWhiteSpace(ex.BackupPath));
        Assert.True(File.Exists(ex.BackupPath!));
        Assert.True(store.IsStoreCorrupted());

        string resetBackup = store.ResetCorruptedStore();
        Assert.True(File.Exists(resetBackup));
        Assert.False(store.IsStoreCorrupted());

        // Healthy store must refuse ResetCorruptedStore()
        store.Set("k3", "v3");
        Assert.Throws<InvalidOperationException>(() => store.ResetCorruptedStore());
    }

    [Fact]
    public async Task LocalToolExecutor_RejectsOversizedFileWritePayload()
    {
        string ws = Path.Combine(_tempRoot, "ws_write_limit");
        PathSandbox sandbox = new(ws);
        ToolPolicyEngine policy = new(new StaticPolicyReader(new EnterpriseToolPolicy()));
        ActiveToolRegistry active = new();
        LocalToolExecutor executor = new(sandbox, policy, active, new AlwaysVerifyConsent(), new NoopAuditLogger());

        string bigContent = new('A', 40_000);
        string json = JsonSerializer.Serialize(new { path = "big.txt", content = bigContent });
        using JsonDocument doc = JsonDocument.Parse(json);
        ToolExecutionResult res = await executor.ExecuteAsync(
            "file.write",
            doc.RootElement,
            new ToolExecutionContext(new Dictionary<string, bool>(), ConfirmAsync: (_, _) => Task.FromResult(true)));

        Assert.False(res.Succeeded);
        Assert.Contains("32768", res.Error ?? "");
    }

    [Fact]
    public async Task LocalToolExecutor_AutoComputerUseOptInRespectsGpoAndValidation()
    {
        string ws = Path.Combine(_tempRoot, "ws_auto_cu");
        PathSandbox sandbox = new(ws);
        ActiveToolRegistry active = new();

        // When GPO DisableAllRiskyTools=true, AllowAutoComputerUse must NOT bypass confirmation
        ToolPolicyEngine gpoPolicy = new(new StaticPolicyReader(new EnterpriseToolPolicy(DisableAllRiskyTools: true)));
        LocalToolExecutor gpoExec = new(sandbox, gpoPolicy, active, new AlwaysVerifyConsent(), new NoopAuditLogger());
        bool askedUnderGpo = false;
        using JsonDocument typeDoc = JsonDocument.Parse("""{"text":"hello"}""");
        ToolExecutionResult gpoRes = await gpoExec.ExecuteAsync(
            "computer.type",
            typeDoc.RootElement,
            new ToolExecutionContext(
                new Dictionary<string, bool>(),
                ConfirmAsync: (_, _) => { askedUnderGpo = true; return Task.FromResult(false); },
                AllowAutoComputerUse: true));
        Assert.True(askedUnderGpo);
        Assert.False(gpoRes.Succeeded);

        // Even with AllowAutoComputerUse=true, pre-flight invalid elementId is still rejected
        ToolPolicyEngine openPolicy = new(new StaticPolicyReader(new EnterpriseToolPolicy()));
        LocalToolExecutor openExec = new(sandbox, openPolicy, active, new AlwaysVerifyConsent(), new NoopAuditLogger());
        using JsonDocument badClick = JsonDocument.Parse("""{"elementId":"Cancel","x":5,"y":5}""");
        ToolExecutionResult badRes = await openExec.ExecuteAsync(
            "computer.click",
            badClick.RootElement,
            new ToolExecutionContext(new Dictionary<string, bool>(), AllowAutoComputerUse: true));
        Assert.False(badRes.Succeeded);
        Assert.Contains("số nguyên", badRes.Error ?? "", StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("xem phim ơi hay lắm", false)]
    [InlineData("con chim ơi bay đi", false)]
    [InlineData("Kim ơi đi ăn cơm", false)]
    [InlineData("Lim ơi mở máy tính", true)]
    [InlineData("ơi lim ơi giúp mình", true)]
    public void WakeWordDetector_MatchesWholeWordBoundariesOnly(string transcript, bool expectedMatch)
    {
        WakeWordDetector detector = new("lim ơi");
        WakeWordMatch match = detector.Match(transcript);
        Assert.Equal(expectedMatch, match.Matched);
    }

    private sealed class StaticPolicyReader(EnterpriseToolPolicy policy) : IEnterprisePolicyReader
    {
        public EnterpriseToolPolicy Read() => policy;
    }

    private sealed class AlwaysVerifyConsent : IUserConsentVerifier
    {
        public Task<bool> IsAvailableAsync(CancellationToken ct = default) => Task.FromResult(true);

        public Task<ConsentVerificationResult> VerifyAsync(nint ownerHwnd, string promptMessage, CancellationToken ct = default) =>
            Task.FromResult(new ConsentVerificationResult(true));
    }

    private sealed class NoopAuditLogger : ILocalAuditLogger
    {
        public void Record(string category, string action, string outcome, string? detail = null) { }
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
}
