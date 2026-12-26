using System.Text.RegularExpressions;

namespace Lim.Desktop.Tools.Sandbox;

public sealed record SandboxCheckResult(bool Allowed, string? NormalizedPath, string? Reason);

public sealed partial class PathSandbox
{
    private readonly List<string> _allowedRoots;
    private readonly object _gate = new();

    public string WorkspaceRoot { get; }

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

    public bool TryAddAllowedDirectory(string directoryPath, out string? rejectionReason)
    {
        rejectionReason = ValidateDirectoryGrant(directoryPath);
        if (rejectionReason is not null)
        {
            return false;
        }

        string normalized = NormalizeDirectory(directoryPath);
        lock (_gate)
        {
            if (!_allowedRoots.Contains(normalized, StringComparer.OrdinalIgnoreCase))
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

        string candidate;
        try
        {
            string trimmed = inputPath.Trim().Trim('"');
            candidate = Path.IsPathRooted(trimmed)
                ? Path.GetFullPath(trimmed)
                : Path.GetFullPath(Path.Combine(WorkspaceRoot, trimmed));
        }
        catch
        {
            return new SandboxCheckResult(false, null, "Đường dẫn không hợp lệ.");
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

        string full;
        try
        {
            full = NormalizeDirectory(directoryPath);
        }
        catch
        {
            return "Đường dẫn không hợp lệ.";
        }

        string? root = Path.GetPathRoot(full);
        if (!string.IsNullOrEmpty(root) && NormalizeDirectory(root).Equals(full, StringComparison.OrdinalIgnoreCase))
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
        if (!string.IsNullOrEmpty(userProfile) && full.Equals(userProfile, StringComparison.OrdinalIgnoreCase))
        {
            return "Không cấp toàn bộ thư mục người dùng — hãy chọn thư mục con cụ thể.";
        }

        if (ContainsBlockedSegment(full))
        {
            return "Không cấp thư mục chứa khoá hoặc chứng thực (.ssh, .aws, .gnupg, Credentials/Protect/Crypto).";
        }

        if (HasReparsePointInChain(full))
        {
            return "Không cấp thư mục là junction/symlink.";
        }

        return null;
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

    private static string NormalizeDirectory(string path) =>
        Path.GetFullPath(path.Trim().Trim('"')).TrimEnd('\\', '/');

    [GeneratedRegex(@"\\(\.ssh|\.aws|\.gnupg)(\\|$)|\\AppData\\Roaming\\Microsoft\\(Credentials|Protect|Crypto)(\\|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SensitiveSegmentRegex();
}
