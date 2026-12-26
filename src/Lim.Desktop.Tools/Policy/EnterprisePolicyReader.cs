using Microsoft.Win32;

namespace Lim.Desktop.Tools.Policy;

public sealed record EnterpriseToolPolicy(
    bool DisableAllRiskyTools = false,
    bool DisableShellExec = false,
    bool DisableNetworkScan = false,
    bool DisableSecurityRemediate = false,
    bool DisableVoiceprint = false,
    bool DisableByomMode = false,
    IReadOnlyList<string>? AllowedDirectoriesOverride = null);

public interface IEnterprisePolicyReader
{
    EnterpriseToolPolicy Read();
}

public sealed class RegistryEnterprisePolicyReader : IEnterprisePolicyReader
{
    public const string PolicySubKeyPath = @"SOFTWARE\Policies\Fizibox\LimDesktop\Tools";

    public EnterpriseToolPolicy Read()
    {
        try
        {
            using RegistryKey? key = Registry.LocalMachine.OpenSubKey(PolicySubKeyPath, writable: false);
            if (key is null)
            {
                return new EnterpriseToolPolicy();
            }

            string[]? allowedDirs = key.GetValue("AllowedDirectories") as string[];
            return new EnterpriseToolPolicy(
                DisableAllRiskyTools: ReadBool(key, "DisableAllRiskyTools"),
                DisableShellExec: ReadBool(key, "DisableShellExec"),
                DisableNetworkScan: ReadBool(key, "DisableNetworkScan"),
                DisableSecurityRemediate: ReadBool(key, "DisableSecurityRemediate"),
                DisableVoiceprint: ReadBool(key, "DisableVoiceprint"),
                DisableByomMode: ReadBool(key, "DisableByomMode"),
                AllowedDirectoriesOverride: allowedDirs is { Length: > 0 } ? allowedDirs : null);
        }
        catch
        {
            // Fail-closed: if enterprise policy cannot be read safely, disable all risky tools.
            return new EnterpriseToolPolicy(
                DisableAllRiskyTools: true,
                DisableShellExec: true,
                DisableNetworkScan: true,
                DisableSecurityRemediate: true,
                DisableVoiceprint: true);
        }
    }

    private static bool ReadBool(RegistryKey key, string valueName)
    {
        object? raw = key.GetValue(valueName);
        return raw switch
        {
            int i => i != 0,
            long l => l != 0,
            string s => s.Trim().Equals("1", StringComparison.OrdinalIgnoreCase)
                        || s.Trim().Equals("true", StringComparison.OrdinalIgnoreCase)
                        || s.Trim().Equals("yes", StringComparison.OrdinalIgnoreCase),
            _ => false
        };
    }
}
