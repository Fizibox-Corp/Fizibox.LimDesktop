using Lim.Desktop.Tools.Catalog;

namespace Lim.Desktop.Tools.Policy;

public enum ToolDecisionOutcome
{
    AllowAuto,
    RequireConfirmation,
    RequirePasskey,
    Denied
}

public sealed record ToolPolicyDecision(
    ToolDecisionOutcome Outcome,
    string Reason,
    bool LockedByEnterprisePolicy = false,
    bool RequiresVisibleIndicator = false);

public sealed class ToolPolicyEngine
{
    private readonly IEnterprisePolicyReader _policyReader;

    public ToolPolicyEngine(IEnterprisePolicyReader policyReader)
    {
        _policyReader = policyReader;
    }

    public bool IsRiskyLockedByEnterprisePolicy() => _policyReader.Read().DisableAllRiskyTools;

    public ToolPolicyDecision Evaluate(
        string toolId,
        IReadOnlyDictionary<string, bool> userEnabledRiskyTools,
        bool isSessionLocked = false)
    {
        ToolDescriptor? tool = LimToolCatalog.Find(toolId);
        if (tool is null)
        {
            return new ToolPolicyDecision(ToolDecisionOutcome.Denied, $"Công cụ '{toolId}' không có trong danh mục được phép.");
        }

        if (tool.RiskTier == ToolRiskTier.HardDenied || tool.DefaultPermission == ToolPermissionLevel.Denied)
        {
            return new ToolPolicyDecision(ToolDecisionOutcome.Denied, $"Công cụ '{tool.Id}' bị cấm cứng theo chính sách an toàn.");
        }

        if (isSessionLocked && !tool.AllowWhileLocked)
        {
            return new ToolPolicyDecision(ToolDecisionOutcome.Denied, $"Công cụ '{tool.Id}' không được phép chạy khi màn hình đang khoá.");
        }

        EnterpriseToolPolicy gpo = _policyReader.Read();
        if (IsBlockedByEnterprisePolicy(tool, gpo))
        {
            return new ToolPolicyDecision(
                ToolDecisionOutcome.Denied,
                $"Công cụ '{tool.Id}' bị khoá bởi chính sách tổ chức (Registry/GPO).",
                LockedByEnterprisePolicy: true);
        }

        if (tool.RiskTier == ToolRiskTier.Risky)
        {
            bool explicitlyEnabled = userEnabledRiskyTools.TryGetValue(tool.Id, out bool enabled) && enabled;
            if (!explicitlyEnabled)
            {
                return new ToolPolicyDecision(
                    ToolDecisionOutcome.Denied,
                    $"Công cụ rủi ro '{tool.Id}' đang tắt mặc định. Bật thủ công qua Windows Hello trong Cài đặt để sử dụng.");
            }
        }

        return tool.DefaultPermission switch
        {
            ToolPermissionLevel.Auto => new ToolPolicyDecision(
                ToolDecisionOutcome.AllowAuto,
                "Được phép chạy tự động.",
                RequiresVisibleIndicator: tool.RequiresVisibleIndicator),
            ToolPermissionLevel.Ask => new ToolPolicyDecision(
                ToolDecisionOutcome.RequireConfirmation,
                "Cần người dùng xác nhận trước khi chạy.",
                RequiresVisibleIndicator: tool.RequiresVisibleIndicator),
            ToolPermissionLevel.Passkey => new ToolPolicyDecision(
                ToolDecisionOutcome.RequirePasskey,
                "Cần xác thực Windows Hello / Passkey.",
                RequiresVisibleIndicator: tool.RequiresVisibleIndicator),
            _ => new ToolPolicyDecision(ToolDecisionOutcome.Denied, "Bị từ chối.")
        };
    }

    private static bool IsBlockedByEnterprisePolicy(ToolDescriptor tool, EnterpriseToolPolicy gpo)
    {
        if (tool.RiskTier == ToolRiskTier.Risky && gpo.DisableAllRiskyTools)
        {
            return true;
        }

        return tool.Id.ToLowerInvariant() switch
        {
            "shell.exec" or "shell.python" => gpo.DisableShellExec,
            "network.scan" => gpo.DisableNetworkScan,
            "security.remediate" => gpo.DisableSecurityRemediate,
            "voice.voiceprint" => gpo.DisableVoiceprint,
            _ => false
        };
    }
}
