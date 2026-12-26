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

            IReadOnlyList<string>? allowedDirs = ReadStringList(key, "AllowedDirectories");
            return new EnterpriseToolPolicy(
                DisableAllRiskyTools: ReadBool(key, "DisableAllRiskyTools"),
                DisableShellExec: ReadBool(key, "DisableShellExec"),
                DisableNetworkScan: ReadBool(key, "DisableNetworkScan"),
                DisableSecurityRemediate: ReadBool(key, "DisableSecurityRemediate"),
                DisableVoiceprint: ReadBool(key, "DisableVoiceprint"),
                DisableByomMode: ReadBool(key, "DisableByomMode"),
                AllowedDirectoriesOverride: allowedDirs is { Count: > 0 } ? allowedDirs : null);
        }
        catch
        {
            // Fail-closed: if enterprise policy cannot be read safely, disable all risky tools and BYOM.
            return new EnterpriseToolPolicy(
                DisableAllRiskyTools: true,
                DisableShellExec: true,
                DisableNetworkScan: true,
                DisableSecurityRemediate: true,
                DisableVoiceprint: true,
                DisableByomMode: true);
        }
    }

    private static IReadOnlyList<string>? ReadStringList(RegistryKey key, string valueName)
    {
        object? raw = key.GetValue(valueName);
        if (raw is string[] arr)
        {
            List<string> list = arr.Select(s => s?.Trim() ?? string.Empty).Where(s => s.Length > 0).ToList();
            return list.Count > 0 ? list : null;
        }

        if (raw is string single && !string.IsNullOrWhiteSpace(single))
        {
            List<string> list = single.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            return list.Count > 0 ? list : null;
        }

        return null;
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
