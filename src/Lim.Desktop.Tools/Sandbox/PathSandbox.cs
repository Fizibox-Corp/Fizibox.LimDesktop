using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace Lim.Desktop.Tools.Sandbox;

public sealed record SandboxCheckResult(bool Allowed, string? NormalizedPath, string? Reason);

public sealed partial class PathSandbox
{
    private const uint FileNameNormalized = 0x0;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetLongPathName(string lpszShortPath, StringBuilder lpszLongPath, uint cchBuffer);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandle(SafeFileHandle hFile, StringBuilder lpszFilePath, uint cchFilePath, uint dwFlags);

    private readonly List<string> _allowedRoots;
    private readonly object _gate = new();

    public string WorkspaceRoot { get; }
    public bool IsEnterpriseLocked { get; private set; }

    public PathSandbox(string workspaceRoot, IEnumerable<string>? additionalAllowedDirectories = null)
    {
        WorkspaceRoot = NormalizeDirectory(workspaceRoot);
        Directory.CreateDirectory(WorkspaceRoot);

        _allowedRoots = [WorkspaceRoot];
        if (additionalAllowedDirectories is not null)
        {
            foreach (string dir in additionalAllowedDirectories)
            {
                TryAddAllowedDirectory(dir, out _);
            }
        }
    }

    public void ApplyEnterpriseOverride(IReadOnlyList<string>? allowedDirectoriesOverride)
    {
        if (allowedDirectoriesOverride is null)
        {
            return;
        }

        lock (_gate)
        {
            IsEnterpriseLocked = true;
            _allowedRoots.Clear();
            _allowedRoots.Add(WorkspaceRoot);
            foreach (string dir in allowedDirectoriesOverride)
            {
                if (ValidateDirectoryGrant(dir) is null)
                {
                    string normalized = NormalizeDirectory(dir);
                    if (!_allowedRoots.Any(r => r.Equals(normalized, StringComparison.OrdinalIgnoreCase)))
                    {
                        _allowedRoots.Add(normalized);
                    }
                }
            }
        }
    }

    public SandboxCheckResult ValidateOpenedFileHandle(SafeFileHandle handle)
    {
        if (handle is null || handle.IsInvalid)
        {
            return new SandboxCheckResult(false, null, "File handle không hợp lệ.");
        }

        StringBuilder sb = new(1024);
        uint len = GetFinalPathNameByHandle(handle, sb, (uint)sb.Capacity, FileNameNormalized);
        if (len == 0)
        {
            return new SandboxCheckResult(false, null, "Không thể xác minh đường dẫn thực của file handle.");
        }

        if (len >= sb.Capacity)
        {
            sb = new StringBuilder((int)len + 2);
            len = GetFinalPathNameByHandle(handle, sb, (uint)sb.Capacity, FileNameNormalized);
            if (len == 0)
            {
                return new SandboxCheckResult(false, null, "Không thể xác minh đường dẫn thực của file handle.");
            }
        }

        string finalPath = sb.ToString();
        if (finalPath.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
        {
            return new SandboxCheckResult(false, null, "Handle trỏ tới đường dẫn mạng UNC không được phép.");
        }

        if (finalPath.StartsWith(@"\\?\", StringComparison.Ordinal))
        {
            finalPath = finalPath[4..];
        }

        return CheckPath(finalPath);
    }

    public bool IsAllowedRoot(string normalizedPath)
    {
        string trimmed = normalizedPath.TrimEnd('\\', '/');
        lock (_gate)
        {
            return _allowedRoots.Any(root => root.Equals(trimmed, StringComparison.OrdinalIgnoreCase));
        }
    }

    public bool TryAddAllowedDirectory(string directoryPath, out string? rejectionReason)
    {
        if (IsEnterpriseLocked)
        {
            rejectionReason = "Danh sách thư mục được phép đang bị khoá bởi chính sách doanh nghiệp (GPO).";
            return false;
        }

        rejectionReason = ValidateDirectoryGrant(directoryPath);
        if (rejectionReason is not null)
        {
            return false;
        }

        string normalized = NormalizeDirectory(directoryPath);
        lock (_gate)
        {
            if (!_allowedRoots.Any(r => r.Equals(normalized, StringComparison.OrdinalIgnoreCase)))
            {
                _allowedRoots.Add(normalized);
            }
        }

        return true;
    }

    public SandboxCheckResult CheckPath(string inputPath)
    {
        if (string.IsNullOrWhiteSpace(inputPath))
        {
            return new SandboxCheckResult(false, null, "Đường dẫn trống.");
        }

        string trimmed = inputPath.Trim().Trim('"');
        if (HasDangerousPathSyntax(trimmed, out string? syntaxReason))
        {
            return new SandboxCheckResult(false, null, syntaxReason);
        }

        string candidate;
        try
        {
            candidate = Path.IsPathRooted(trimmed)
                ? Path.GetFullPath(trimmed)
                : Path.GetFullPath(Path.Combine(WorkspaceRoot, trimmed));
            candidate = ResolveLongPath(candidate);
        }
        catch
        {
            return new SandboxCheckResult(false, null, "Đường dẫn không hợp lệ.");
        }

        if (ShortName83Regex().IsMatch(candidate))
        {
            return new SandboxCheckResult(false, null, "Không chấp nhận đường dẫn dạng tên ngắn 8.3.");
        }

        if (ContainsBlockedSegment(candidate))
        {
            return new SandboxCheckResult(false, null, "Đường dẫn thuộc vùng khoá/chứng thực bị cấm.");
        }

        if (HasReparsePointInChain(candidate))
        {
            return new SandboxCheckResult(false, null, "Đường dẫn đi qua junction/symlink không được phép.");
        }

        lock (_gate)
        {
            bool inside = _allowedRoots.Any(root =>
                candidate.Equals(root, StringComparison.OrdinalIgnoreCase) ||
                candidate.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));

            return inside
                ? new SandboxCheckResult(true, candidate, null)
                : new SandboxCheckResult(false, null, $"Đường dẫn nằm ngoài phạm vi thư mục được cấp phép: {candidate}");
        }
    }

    public static string? ValidateDirectoryGrant(string directoryPath)
    {
        if (string.IsNullOrWhiteSpace(directoryPath))
        {
            return "Đường dẫn thư mục trống.";
        }

        string trimmed = directoryPath.Trim().Trim('"');
        if (HasDangerousPathSyntax(trimmed, out string? syntaxReason))
        {
            return syntaxReason;
        }

        string fullWithRoot;
        string full;
        try
        {
            fullWithRoot = ResolveLongPath(Path.GetFullPath(trimmed));
            full = fullWithRoot.TrimEnd('\\', '/');
        }
        catch
        {
            return "Đường dẫn không hợp lệ.";
        }

        if (ShortName83Regex().IsMatch(fullWithRoot))
        {
            return "Không cấp thư mục theo đường dẫn tên ngắn 8.3.";
        }

        string? root = Path.GetPathRoot(fullWithRoot);
        if (string.IsNullOrEmpty(root) ||
            fullWithRoot.TrimEnd('\\', '/').Equals(root.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
        {
            return "Không cấp cả ổ đĩa gốc — hãy chọn thư mục con cụ thể.";
        }

        if (IsInsideSpecialFolder(full, Environment.SpecialFolder.Windows) ||
            IsInsideSpecialFolder(full, Environment.SpecialFolder.ProgramFiles) ||
            IsInsideSpecialFolder(full, Environment.SpecialFolder.ProgramFilesX86))
        {
            return "Không cấp thư mục hệ thống hoặc thư mục chương trình cho AI.";
        }

        string userProfile = NormalizeDirectory(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        if (!string.IsNullOrEmpty(userProfile))
        {
            // Block user profile itself AND any ancestor of userProfile (e.g. C:\Users)
            if (full.Equals(userProfile, StringComparison.OrdinalIgnoreCase) ||
                userProfile.StartsWith(full + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                return "Không cấp thư mục người dùng hoặc thư mục cha (ví dụ C:\\Users) — hãy chọn thư mục con cụ thể.";
            }

            string appDataRoot = Path.Combine(userProfile, "AppData");
            string localAppData = NormalizeDirectory(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
            string roamingAppData = NormalizeDirectory(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));
            if (full.Equals(appDataRoot, StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrEmpty(localAppData) && full.Equals(localAppData, StringComparison.OrdinalIgnoreCase)) ||
                (!string.IsNullOrEmpty(roamingAppData) && full.Equals(roamingAppData, StringComparison.OrdinalIgnoreCase)))
            {
                return "Không cấp trực tiếp thư mục AppData — hãy chọn thư mục con an toàn.";
            }
        }

        if (ContainsBlockedSegment(full))
        {
            return "Không cấp thư mục chứa khoá hoặc chứng thực (.ssh, .aws, .gnupg, Credentials/Protect/Crypto/Vault).";
        }

        if (HasReparsePointInChain(full))
        {
            return "Không cấp thư mục là junction/symlink.";
        }

        return null;
    }

    private static bool HasDangerousPathSyntax(string trimmed, out string? reason)
    {
        // Reject bare drive-relative syntax like "C:" or "C:foo" (not "C:\...")
        if (trimmed.Length >= 2 && char.IsLetter(trimmed[0]) && trimmed[1] == ':' &&
            (trimmed.Length == 2 || (trimmed[2] != '\\' && trimmed[2] != '/')))
        {
            reason = "Đường dẫn ổ đĩa tương đối (ví dụ 'C:') không được phép — phải dùng đường dẫn đầy đủ.";
            return true;
        }

        // Reject UNC (\\server\share) and Windows device/extended prefixes (\\?\, \\.\)
        if (trimmed.StartsWith(@"\\", StringComparison.Ordinal) || trimmed.StartsWith("//", StringComparison.Ordinal))
        {
            reason = "Không chấp nhận đường dẫn mạng UNC hoặc tiền tố thiết bị (\\\\?\\, \\\\.\\).";
            return true;
        }

        // Reject NTFS Alternate Data Streams (any colon after drive letter index 1)
        int searchStart = trimmed.Length >= 2 && char.IsLetter(trimmed[0]) && trimmed[1] == ':' ? 2 : 0;
        if (trimmed.IndexOf(':', searchStart) >= 0)
        {
            reason = "Không chấp nhận NTFS Alternate Data Stream (ký tự ':' trong tên tệp).";
            return true;
        }

        if (ShortName83Regex().IsMatch(trimmed))
        {
            reason = "Không chấp nhận đường dẫn dạng tên ngắn 8.3.";
            return true;
        }

        reason = null;
        return false;
    }

    private static string ResolveLongPath(string fullPath)
    {
        try
        {
            StringBuilder sb = new(1024);
            uint len = GetLongPathName(fullPath, sb, (uint)sb.Capacity);
            if (len > 0 && len < sb.Capacity)
            {
                return sb.ToString();
            }

            if (len >= sb.Capacity)
            {
                sb = new StringBuilder((int)len + 2);
                len = GetLongPathName(fullPath, sb, (uint)sb.Capacity);
                if (len > 0 && len < sb.Capacity)
                {
                    return sb.ToString();
                }
            }
        }
        catch
        {
        }

        return fullPath;
    }

    private static bool IsInsideSpecialFolder(string fullPath, Environment.SpecialFolder folder)
    {
        string special = Environment.GetFolderPath(folder);
        if (string.IsNullOrEmpty(special))
        {
            return false;
        }

        string norm = NormalizeDirectory(special);
        return fullPath.Equals(norm, StringComparison.OrdinalIgnoreCase) ||
               fullPath.StartsWith(norm + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private static bool ContainsBlockedSegment(string fullPath) =>
        SensitiveSegmentRegex().IsMatch(fullPath);

    private static bool HasReparsePointInChain(string fullPath)
    {
        try
        {
            string? current = fullPath;
            while (!string.IsNullOrEmpty(current))
            {
                if (File.Exists(current) || Directory.Exists(current))
                {
                    FileAttributes attrs = File.GetAttributes(current);
                    if ((attrs & FileAttributes.ReparsePoint) != 0)
                    {
                        return true;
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
        catch
        {
            return true;
        }

        return false;
    }

    private static string NormalizeDirectory(string path)
    {
        string full = ResolveLongPath(Path.GetFullPath(path.Trim().Trim('"')));
        string? root = Path.GetPathRoot(full);
        if (!string.IsNullOrEmpty(root) && full.Equals(root, StringComparison.OrdinalIgnoreCase))
        {
            return full;
        }

        return full.TrimEnd('\\', '/');
    }

    [GeneratedRegex(@"\\(\.ssh|\.aws|\.gnupg)(\\|$)|\\AppData\\(Roaming|Local)\\Microsoft\\(Credentials|Protect|Crypto|Vault)(\\|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SensitiveSegmentRegex();

    [GeneratedRegex(@"(^|[\\/])[^\\/]*~\d+(\.[^\\/]*)?([\\/]|$)", RegexOptions.CultureInvariant)]
    private static partial Regex ShortName83Regex();
}
