using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Lim.Desktop.Updater;

public enum UpdatePlanKind
{
    UpToDate,
    DeltaChain,
    FullPackage,
    InvalidCatalog
}

public sealed record UpdatePackageArtifact(
    string Version,
    string? FromVersion,
    string FileName,
    string Sha256,
    long SizeBytes);

public sealed record UpdatePlan(
    UpdatePlanKind Kind,
    string? TargetVersion,
    IReadOnlyList<UpdatePackageArtifact> Steps,
    string? Reason = null,
    string? BaseUrl = null);

public static partial class DeltaUpdatePlanner
{
    public static UpdatePlan PlanFromCatalogJson(string catalogJson, string currentVersion)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(catalogJson);
        }
        catch
        {
            return new UpdatePlan(UpdatePlanKind.InvalidCatalog, null, [], "catalog-v2 không phải JSON hợp lệ.");
        }

        using (doc)
        {
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return new UpdatePlan(UpdatePlanKind.InvalidCatalog, null, [], "catalog-v2 phải là đối tượng JSON.");
            }

            string latest = ReadString(root, "latest") ?? string.Empty;
            if (string.IsNullOrWhiteSpace(latest))
            {
                return new UpdatePlan(UpdatePlanKind.InvalidCatalog, null, [], "Thiếu trường 'latest'.");
            }

            string? baseUrl = ReadString(root, "baseUrl");
            if (!string.IsNullOrWhiteSpace(baseUrl))
            {
                if (!Uri.TryCreate(baseUrl.Trim(), UriKind.Absolute, out Uri? baseUri) ||
                    !(baseUri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase) ||
                      (baseUri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase) && baseUri.IsLoopback)))
                {
                    return new UpdatePlan(UpdatePlanKind.InvalidCatalog, null, [], "Trường 'baseUrl' trong catalog bắt buộc dùng HTTPS.");
                }

                baseUrl = baseUri.AbsoluteUri.TrimEnd('/');
            }

            if (CompareVersions(latest, currentVersion) <= 0)
            {
                return new UpdatePlan(UpdatePlanKind.UpToDate, latest, [], BaseUrl: baseUrl);
            }

            List<UpdatePackageArtifact> deltas = [];
            if (root.TryGetProperty("deltas", out JsonElement deltasEl) && deltasEl.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in deltasEl.EnumerateArray())
                {
                    UpdatePackageArtifact? art = ParseArtifact(item, requireFrom: true);
                    if (art is not null)
                    {
                        deltas.Add(art);
                    }
                }
            }

            // BFS shortest delta chain from currentVersion -> latest
            IReadOnlyList<UpdatePackageArtifact>? chain = FindShortestDeltaChain(deltas, currentVersion, latest);
            if (chain is { Count: > 0 })
            {
                return new UpdatePlan(UpdatePlanKind.DeltaChain, latest, chain, BaseUrl: baseUrl);
            }

            if (root.TryGetProperty("full", out JsonElement fullEl))
            {
                UpdatePackageArtifact? fullArt = ParseArtifact(fullEl, requireFrom: false, defaultVersion: latest);
                if (fullArt is not null &&
                    CompareVersions(fullArt.Version, latest) == 0 &&
                    CompareVersions(fullArt.Version, currentVersion) > 0)
                {
                    return new UpdatePlan(UpdatePlanKind.FullPackage, latest, [fullArt], BaseUrl: baseUrl);
                }
            }

            return new UpdatePlan(UpdatePlanKind.InvalidCatalog, latest, [], "Không tìm thấy chuỗi delta hoặc gói full hợp lệ.");
        }
    }

    public static async Task<bool> VerifyFileSha256Async(string filePath, string expectedSha256, CancellationToken ct = default)
    {
        if (!IsValidSha256(expectedSha256) || !File.Exists(filePath))
        {
            return false;
        }

        await using FileStream stream = new(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        return await VerifyStreamSha256Async(stream, expectedSha256, ct);
    }

    public static async Task VerifyAndExtractZipSafelyAsync(
        string zipPath,
        string expectedSha256,
        string destinationDirectory,
        CancellationToken ct = default)
    {
        if (!IsValidSha256(expectedSha256))
        {
            throw new InvalidDataException("Mã SHA-256 kỳ vọng không hợp lệ.");
        }

        SafeDirectoryGuard.EnsureLockedDirectory(destinationDirectory);

        // Hash and extract from the exact same write-locked file handle to prevent TOCTOU swaps
        await using FileStream stream = new(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        bool ok = await VerifyStreamSha256Async(stream, expectedSha256, ct);
        if (!ok)
        {
            throw new InvalidDataException("SHA-256 của gói cập nhật không khớp.");
        }

        stream.Position = 0;
        ExtractZipStreamSafely(stream, destinationDirectory);
    }

    public static void ExtractZipSafely(string zipPath, string destinationDirectory)
    {
        SafeDirectoryGuard.EnsureLockedDirectory(destinationDirectory);
        using FileStream stream = new(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        ExtractZipStreamSafely(stream, destinationDirectory);
    }

    private static async Task<bool> VerifyStreamSha256Async(Stream stream, string expectedSha256, CancellationToken ct)
    {
        stream.Position = 0;
        byte[] hash = await SHA256.HashDataAsync(stream, ct);
        string actual = Convert.ToHexString(hash).ToLowerInvariant();
        return string.Equals(actual, expectedSha256.Trim().ToLowerInvariant(), StringComparison.Ordinal);
    }

    private static void ExtractZipStreamSafely(Stream zipStream, string destinationDirectory)
    {
        string fullDest = Path.GetFullPath(destinationDirectory).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;

        using ZipArchive archive = new(zipStream, ZipArchiveMode.Read, leaveOpen: true);
        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name) && entry.FullName.EndsWith('/'))
            {
                continue;
            }

            if (!SafeDirectoryGuard.IsSafeRelativeEntryPath(entry.FullName, out string? reason))
            {
                throw new InvalidDataException($"Mục zip không an toàn '{entry.FullName}': {reason}");
            }

            string targetPath = Path.GetFullPath(Path.Combine(fullDest, entry.FullName.Replace('/', Path.DirectorySeparatorChar)));
            if (!targetPath.StartsWith(fullDest, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException($"Phát hiện ZipSlip: '{entry.FullName}' thoát ra ngoài thư mục đích.");
            }

            string? parentDir = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrEmpty(parentDir))
            {
                Directory.CreateDirectory(parentDir);
            }

            entry.ExtractToFile(targetPath, overwrite: true);
        }
    }

    public static int CompareVersions(string a, string b)
    {
        if (TryParseSemVer(a, out SemVer va) && TryParseSemVer(b, out SemVer vb))
        {
            return va.CompareTo(vb);
        }

        return string.Compare(a?.Trim(), b?.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsSafeArtifactFileName(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return false;
        }

        string trimmed = fileName.Trim();
        if (trimmed is "." or ".." ||
            trimmed.Contains('/') ||
            trimmed.Contains('\\') ||
            trimmed.Contains(':') ||
            trimmed.Contains("..", StringComparison.Ordinal))
        {
            return false;
        }

        return SafeArtifactNameRegex().IsMatch(trimmed);
    }

    public static bool IsValidSha256(string? sha) =>
        sha is not null && Sha256Regex().IsMatch(sha.Trim());

    private static IReadOnlyList<UpdatePackageArtifact>? FindShortestDeltaChain(
        List<UpdatePackageArtifact> deltas,
        string startVersion,
        string targetVersion)
    {
        Queue<(string Version, List<UpdatePackageArtifact> Path)> queue = new();
        HashSet<string> visited = new(StringComparer.OrdinalIgnoreCase) { startVersion };
        queue.Enqueue((startVersion, []));

        while (queue.Count > 0)
        {
            (string current, List<UpdatePackageArtifact> path) = queue.Dequeue();
            foreach (UpdatePackageArtifact edge in deltas.Where(d =>
                         string.Equals(d.FromVersion, current, StringComparison.OrdinalIgnoreCase) &&
                         CompareVersions(d.Version, current) > 0 &&
                         CompareVersions(d.Version, targetVersion) <= 0))
            {
                if (!visited.Add(edge.Version))
                {
                    continue;
                }

                List<UpdatePackageArtifact> nextPath = [.. path, edge];
                if (CompareVersions(edge.Version, targetVersion) == 0)
                {
                    return nextPath;
                }

                if (nextPath.Count < 10)
                {
                    queue.Enqueue((edge.Version, nextPath));
                }
            }
        }

        return null;
    }

    private static UpdatePackageArtifact? ParseArtifact(JsonElement el, bool requireFrom, string? defaultVersion = null)
    {
        if (el.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        string? ver = ReadString(el, "version") ?? defaultVersion;
        string? from = ReadString(el, "from");
        string? file = ReadString(el, "file");
        string? sha = ReadString(el, "sha256");
        long size = el.TryGetProperty("size", out JsonElement sEl) && sEl.TryGetInt64(out long s) ? s : -1;

        if (string.IsNullOrWhiteSpace(ver) ||
            !TryParseSemVer(ver, out _) ||
            (requireFrom && (string.IsNullOrWhiteSpace(from) || !TryParseSemVer(from, out _))) ||
            !IsSafeArtifactFileName(file) ||
            !IsValidSha256(sha) ||
            size < 0)
        {
            return null;
        }

        return new UpdatePackageArtifact(ver, from, file!.Trim(), sha!.ToLowerInvariant(), size);
    }

    private static bool TryParseSemVer(string? input, out SemVer semVer)
    {
        semVer = default;
        if (string.IsNullOrWhiteSpace(input))
        {
            return false;
        }

        Match m = SemVerRegex().Match(input.Trim());
        if (!m.Success)
        {
            return false;
        }

        int major = int.Parse(m.Groups[1].Value);
        int minor = int.Parse(m.Groups[2].Value);
        int patch = m.Groups[3].Success ? int.Parse(m.Groups[3].Value) : 0;
        int revision = m.Groups[4].Success ? int.Parse(m.Groups[4].Value) : 0;
        string pre = m.Groups[5].Success ? m.Groups[5].Value : string.Empty;
        semVer = new SemVer(major, minor, patch, revision, pre);
        return true;
    }

    private readonly record struct SemVer(int Major, int Minor, int Patch, int Revision, string Prerelease) : IComparable<SemVer>
    {
        public int CompareTo(SemVer other)
        {
            int c = Major.CompareTo(other.Major);
            if (c != 0) return c;
            c = Minor.CompareTo(other.Minor);
            if (c != 0) return c;
            c = Patch.CompareTo(other.Patch);
            if (c != 0) return c;
            c = Revision.CompareTo(other.Revision);
            if (c != 0) return c;

            bool thisPre = !string.IsNullOrEmpty(Prerelease);
            bool otherPre = !string.IsNullOrEmpty(other.Prerelease);
            if (!thisPre && !otherPre) return 0;
            if (!thisPre) return 1;  // 1.0.0 > 1.0.0-beta
            if (!otherPre) return -1;

            string[] aParts = Prerelease.Split('.');
            string[] bParts = other.Prerelease.Split('.');
            int len = Math.Min(aParts.Length, bParts.Length);
            for (int i = 0; i < len; i++)
            {
                bool aNum = long.TryParse(aParts[i], out long ai);
                bool bNum = long.TryParse(bParts[i], out long bi);
                if (aNum && bNum)
                {
                    c = ai.CompareTo(bi);
                }
                else if (aNum != bNum)
                {
                    c = aNum ? -1 : 1;
                }
                else
                {
                    c = string.Compare(aParts[i], bParts[i], StringComparison.OrdinalIgnoreCase);
                }

                if (c != 0) return c;
            }

            return aParts.Length.CompareTo(bParts.Length);
        }
    }

    private static string? ReadString(JsonElement obj, string prop) =>
        obj.TryGetProperty(prop, out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    [GeneratedRegex("^[0-9a-fA-F]{64}$", RegexOptions.CultureInvariant)]
    private static partial Regex Sha256Regex();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._-]{0,127}$", RegexOptions.CultureInvariant)]
    private static partial Regex SafeArtifactNameRegex();

    [GeneratedRegex(@"^v?(\d+)\.(\d+)(?:\.(\d+))?(?:\.(\d+))?(?:-([0-9A-Za-z.-]+))?(?:\+[0-9A-Za-z.-]+)?$", RegexOptions.CultureInvariant)]
    private static partial Regex SemVerRegex();
}
