using System.Security.AccessControl;
using System.Security.Principal;

namespace Lim.Desktop.Updater;

public static class SafeDirectoryGuard
{
    private static readonly HashSet<string> ReservedDeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
        "CONIN$", "CONOUT$"
    };

    public static void EnsureNoReparsePointInParents(string targetDirectory)
    {
        string full = Path.GetFullPath(targetDirectory).TrimEnd('\\', '/');
        string? current = full;

        while (!string.IsNullOrEmpty(current))
        {
            if (Directory.Exists(current) || File.Exists(current))
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                {
                    throw new UnauthorizedAccessException($"Đường dẫn '{current}' là junction/symlink (ReparsePoint) — không an toàn cho cập nhật.");
                }
            }

            string? parent = Path.GetDirectoryName(current);
            if (string.Equals(parent, current, StringComparison.OrdinalIgnoreCase))
            {
                break;
            }

            current = parent;
        }
    }

    public static void EnsureLockedDirectory(string targetDirectory)
    {
        string full = Path.GetFullPath(targetDirectory).TrimEnd('\\', '/');
        EnsureNoReparsePointInParents(full);

        DirectoryInfo info = Directory.CreateDirectory(full);
        if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new UnauthorizedAccessException($"Thư mục cập nhật '{full}' là ReparsePoint.");
        }

        DirectorySecurity acl = new();
        acl.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);

        using WindowsIdentity currentUser = WindowsIdentity.GetCurrent();
        if (currentUser.User is not null)
        {
            acl.AddAccessRule(new FileSystemAccessRule(
                currentUser.User,
                FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Allow));
        }

        acl.AddAccessRule(new FileSystemAccessRule(
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None,
            AccessControlType.Allow));

        acl.AddAccessRule(new FileSystemAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None,
            AccessControlType.Allow));

        info.SetAccessControl(acl);
    }

    public static bool IsSafeRelativeEntryPath(string relativeEntryPath, out string? reason)
    {
        reason = null;
        if (string.IsNullOrWhiteSpace(relativeEntryPath))
        {
            reason = "Đường dẫn mục giải nén trống.";
            return false;
        }

        string normalized = relativeEntryPath.Replace('\\', '/');
        if (normalized.StartsWith('/') || Path.IsPathRooted(normalized) || normalized.Contains(':'))
        {
            reason = "Đường dẫn tuyệt đối không được phép trong gói cập nhật.";
            return false;
        }

        foreach (string segment in normalized.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment is "." or "..")
            {
                reason = "Phát hiện path traversal ('..') trong gói cập nhật.";
                return false;
            }

            string baseName = Path.GetFileNameWithoutExtension(segment);
            if (ReservedDeviceNames.Contains(segment) || ReservedDeviceNames.Contains(baseName))
            {
                reason = $"Tên tệp '{segment}' trùng tên thiết bị Windows bị cấm.";
                return false;
            }
        }

        return true;
    }
}
