using System.Drawing;
using System.Text.Json;
using Lim.Desktop.Core.Config;
using Lim.Desktop.Core.Storage;
using Lim.Desktop.Tools.ComputerUse;
using Lim.Desktop.Tools.Execution;
using Lim.Desktop.Tools.Policy;
using Lim.Desktop.Tools.Sandbox;
using Lim.Desktop.Tools.Security;
using Xunit;

namespace Lim.Desktop.Core.Tests;

public sealed class FreefallFeaturesTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "lim-ff-tests-" + Guid.NewGuid().ToString("N"));

    public FreefallFeaturesTests()
    {
        Directory.CreateDirectory(_tempRoot);
    }

    [Fact]
    public async Task LocalToolExecutor_DryRunAndGuideModesHighlightWithoutClicking()
    {
        string ws = Path.Combine(_tempRoot, "ws");
        PathSandbox sandbox = new(ws);
        ToolPolicyEngine policy = new(new EmptyPolicyReader());
        ActiveToolRegistry active = new();
        LocalToolExecutor executor = new(sandbox, policy, active, new StubConsent(), new StubAudit());

        bool highlighted = false;
        string capturedLabel = string.Empty;

        using JsonDocument clickDoc = JsonDocument.Parse("""{"x":320,"y":240}""");
        ToolExecutionResult dryRes = await executor.ExecuteAsync(
            "computer.click",
            clickDoc.RootElement,
            new ToolExecutionContext(
                new Dictionary<string, bool>(),
                ComputerUseMode: ComputerUseMode.DryRun,
                HighlightTarget: (_, _, _, _, label) =>
                {
                    highlighted = true;
                    capturedLabel = label;
                }));

        Assert.True(dryRes.Succeeded);
        Assert.True(highlighted);
        Assert.Contains("Dry-run", capturedLabel);
        Assert.Contains("không tự bấm chuột", dryRes.Output);

        using JsonDocument typeDoc = JsonDocument.Parse("""{"text":"Xin chào"}""");
        ToolExecutionResult guideRes = await executor.ExecuteAsync(
            "computer.type",
            typeDoc.RootElement,
            new ToolExecutionContext(
                new Dictionary<string, bool>(),
                ComputerUseMode: ComputerUseMode.Guide));

        Assert.True(guideRes.Succeeded);
        Assert.Contains("Guide", guideRes.Output);
        Assert.Contains("chưa gõ thật", guideRes.Output);
    }

    [Fact]
    public void DesktopAutomationEngine_DetectsUserPointerYieldAndChangeGatedScreenHash()
    {
        Assert.False(DesktopAutomationEngine.HasUserMovedPointerAway(null, 500, 500));
        Assert.False(DesktopAutomationEngine.HasUserMovedPointerAway((500, 500), 510, 505));
        Assert.True(DesktopAutomationEngine.HasUserMovedPointerAway((500, 500), 600, 500));

        using Bitmap bmp1 = new(64, 36);
        using (Graphics g = Graphics.FromImage(bmp1)) g.Clear(Color.White);
        using Bitmap bmp2 = new(64, 36);
        using (Graphics g = Graphics.FromImage(bmp2)) g.Clear(Color.White);
        using Bitmap bmp3 = new(64, 36);
        using (Graphics g = Graphics.FromImage(bmp3)) g.Clear(Color.Purple);

        ulong h1 = DesktopAutomationEngine.ComputeFastImageHash(bmp1);
        ulong h2 = DesktopAutomationEngine.ComputeFastImageHash(bmp2);
        ulong h3 = DesktopAutomationEngine.ComputeFastImageHash(bmp3);
        Assert.Equal(h1, h2);
        Assert.NotEqual(h1, h3);
    }

    private sealed class EmptyPolicyReader : IEnterprisePolicyReader
    {
        public EnterpriseToolPolicy Read() => new();
    }

    private sealed class StubConsent : IUserConsentVerifier
    {
        public Task<bool> IsAvailableAsync(CancellationToken ct = default) => Task.FromResult(true);
        public Task<ConsentVerificationResult> VerifyAsync(nint ownerHwnd, string promptMessage, CancellationToken ct = default) =>
            Task.FromResult(new ConsentVerificationResult(true));
    }

    private sealed class StubAudit : ILocalAuditLogger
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
