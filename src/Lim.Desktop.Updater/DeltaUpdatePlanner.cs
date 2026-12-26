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
    string? Reason = null);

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

            if (CompareVersions(latest, currentVersion) <= 0)
            {
                return new UpdatePlan(UpdatePlanKind.UpToDate, latest, []);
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
                return new UpdatePlan(UpdatePlanKind.DeltaChain, latest, chain);
            }

            if (root.TryGetProperty("full", out JsonElement fullEl))
            {
                UpdatePackageArtifact? fullArt = ParseArtifact(fullEl, requireFrom: false, defaultVersion: latest);
                if (fullArt is not null)
                {
                    return new UpdatePlan(UpdatePlanKind.FullPackage, latest, [fullArt]);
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

        await using FileStream stream = File.OpenRead(filePath);
        byte[] hash = await SHA256.HashDataAsync(stream, ct);
        string actual = Convert.ToHexString(hash).ToLowerInvariant();
        return string.Equals(actual, expectedSha256.Trim().ToLowerInvariant(), StringComparison.Ordinal);
    }

    public static void ExtractZipSafely(string zipPath, string destinationDirectory)
    {
        SafeDirectoryGuard.EnsureLockedDirectory(destinationDirectory);
        string fullDest = Path.GetFullPath(destinationDirectory).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;

        using ZipArchive archive = ZipFile.OpenRead(zipPath);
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
        if (Version.TryParse(a, out Version? va) && Version.TryParse(b, out Version? vb))
        {
            return va.CompareTo(vb);
        }

        long la = long.TryParse((a ?? "0").Replace(".", ""), out long pa) ? pa : 0;
        long lb = long.TryParse((b ?? "0").Replace(".", ""), out long pb) ? pb : 0;
        return la.CompareTo(lb);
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
            foreach (UpdatePackageArtifact edge in deltas.Where(d => string.Equals(d.FromVersion, current, StringComparison.OrdinalIgnoreCase)))
            {
                if (!visited.Add(edge.Version))
                {
                    continue;
                }

                List<UpdatePackageArtifact> nextPath = [.. path, edge];
                if (string.Equals(edge.Version, targetVersion, StringComparison.OrdinalIgnoreCase))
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
            (requireFrom && string.IsNullOrWhiteSpace(from)) ||
            string.IsNullOrWhiteSpace(file) ||
            !IsValidSha256(sha) ||
            size < 0)
        {
            return null;
        }

        return new UpdatePackageArtifact(ver, from, file, sha!.ToLowerInvariant(), size);
    }

    private static string? ReadString(JsonElement obj, string prop) =>
        obj.TryGetProperty(prop, out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    [GeneratedRegex("^[0-9a-fA-F]{64}$", RegexOptions.CultureInvariant)]
    private static partial Regex Sha256Regex();
}
