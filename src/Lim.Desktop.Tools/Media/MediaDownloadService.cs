using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Lim.Desktop.Core.Config;
using Microsoft.Data.Sqlite;

namespace Lim.Desktop.Tools.Media;

public enum MediaDownloadPreset
{
    BestMp4,
    Mp41080p,
    Mp4720p,
    AudioMp3
}

public sealed record MediaDownloadResult(bool Succeeded, string? FilePath, string Message, bool SkippedDuplicate = false);

public sealed record SrtSubtitleCue(TimeSpan Start, TimeSpan End, string Text);

public sealed class DownloadArchiveStore
{
    private readonly string _connectionString;

    public DownloadArchiveStore(string? dbPath = null)
    {
        string path = dbPath ?? Path.Combine(AppPaths.DataRoot, "downloads-archive.db");
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared
        }.ToString();
    }

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        await using SqliteConnection conn = new(_connectionString);
        await conn.OpenAsync(ct);
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = """
            PRAGMA journal_mode = WAL;
            CREATE TABLE IF NOT EXISTS downloaded_urls (
                url TEXT PRIMARY KEY,
                preset TEXT NOT NULL,
                file_path TEXT NOT NULL,
                downloaded_at_utc TEXT NOT NULL
            );
            """;
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<string?> TryGetExistingFileAsync(string normalizedUrl, MediaDownloadPreset preset, CancellationToken ct = default)
    {
        await using SqliteConnection conn = new(_connectionString);
        await conn.OpenAsync(ct);
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT file_path FROM downloaded_urls WHERE url = $url AND preset = $preset;";
        cmd.Parameters.AddWithValue("$url", normalizedUrl);
        cmd.Parameters.AddWithValue("$preset", preset.ToString());
        object? res = await cmd.ExecuteScalarAsync(ct);
        return res as string;
    }

    public async Task RecordDownloadedAsync(string normalizedUrl, MediaDownloadPreset preset, string filePath, CancellationToken ct = default)
    {
        await using SqliteConnection conn = new(_connectionString);
        await conn.OpenAsync(ct);
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT OR REPLACE INTO downloaded_urls (url, preset, file_path, downloaded_at_utc)
            VALUES ($url, $preset, $path, $at);
            """;
        cmd.Parameters.AddWithValue("$url", normalizedUrl);
        cmd.Parameters.AddWithValue("$preset", preset.ToString());
        cmd.Parameters.AddWithValue("$path", filePath);
        cmd.Parameters.AddWithValue("$at", DateTimeOffset.UtcNow.ToString("O"));
        await cmd.ExecuteNonQueryAsync(ct);
    }
}

public sealed class MediaDownloadService
{
    private const string YtDlpReleaseUrl = "https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp.exe";
    private const string YtDlpChecksumsUrl = "https://github.com/yt-dlp/yt-dlp/releases/latest/download/SHA2-256SUMS";

    private static readonly HashSet<string> DirectFileExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mkv", ".mov", ".webm", ".mp3", ".m4a", ".wav", ".flac",
        ".pdf", ".zip", ".7z", ".rar", ".png", ".jpg", ".jpeg", ".webp",
        ".docx", ".xlsx", ".pptx", ".csv", ".txt"
    };

    private static readonly ConcurrentDictionary<string, SemaphoreSlim> HostGates = new(StringComparer.OrdinalIgnoreCase);

    private readonly string _toolsDir;
    private readonly string _downloadsDir;
    private readonly DownloadArchiveStore _archive;

    public string DownloadsDirectory => _downloadsDir;

    public MediaDownloadService(string? workspaceRoot = null, string? toolsDir = null, DownloadArchiveStore? archiveStore = null)
    {
        string ws = workspaceRoot ?? AppPaths.WorkspaceDirectory;
        _downloadsDir = Path.Combine(ws, "downloads");
        _toolsDir = toolsDir ?? Path.Combine(AppPaths.DataRoot, "tools");
        _archive = archiveStore ?? new DownloadArchiveStore();
    }

    public static bool IsDirectFileUrl(string normalizedUrl)
    {
        if (!Uri.TryCreate(normalizedUrl, UriKind.Absolute, out Uri? uri))
        {
            return false;
        }

        string ext = Path.GetExtension(uri.AbsolutePath);
        return !string.IsNullOrEmpty(ext) && DirectFileExtensions.Contains(ext);
    }

    public static string ResolveSourceSubfolder(string normalizedUrl, MediaDownloadPreset preset)
    {
        if (preset == MediaDownloadPreset.AudioMp3)
        {
            return "Audio";
        }

        if (IsDirectFileUrl(normalizedUrl))
        {
            return "Files";
        }

        if (!Uri.TryCreate(normalizedUrl, UriKind.Absolute, out Uri? uri))
        {
            return "Other";
        }

        string host = uri.Host.ToLowerInvariant();
        if (host.Contains("youtube.com") || host.Contains("youtu.be")) return "YouTube";
        if (host.Contains("tiktok.com")) return "TikTok";
        if (host.Contains("facebook.com") || host.Contains("fb.watch")) return "Facebook";
        if (host.Contains("instagram.com")) return "Instagram";
        if (host.Contains("x.com") || host.Contains("twitter.com")) return "X";
        return "Other";
    }

    public static (bool Valid, string? NormalizedUrl, string? Error) ValidateMediaUrl(string? rawUrl)
    {
        string trimmed = (rawUrl ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            return (false, null, "Thiếu đường dẫn video/audio cần tải.");
        }

        if (trimmed.StartsWith('-'))
        {
            return (false, null, "Đường dẫn không hợp lệ (không được bắt đầu bằng '-').");
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? uri))
        {
            return (false, null, "Đường dẫn URL không hợp lệ.");
        }

        if (!uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase) &&
            !uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase))
        {
            return (false, null, $"Chỉ hỗ trợ liên kết http/https (không chấp nhận '{uri.Scheme}:').");
        }

        return (true, uri.AbsoluteUri, null);
    }

    public static MediaDownloadPreset ParsePreset(string? raw) => (raw ?? string.Empty).Trim().ToLowerInvariant() switch
    {
        "1080" or "1080p" or "mp4_1080p" => MediaDownloadPreset.Mp41080p,
        "720" or "720p" or "mp4_720p" => MediaDownloadPreset.Mp4720p,
        "mp3" or "audio" or "audio_mp3" => MediaDownloadPreset.AudioMp3,
        _ => MediaDownloadPreset.BestMp4
    };

    public static IReadOnlyList<string> BuildArguments(string validatedUrl, MediaDownloadPreset preset, string outputDir, bool hasFfmpeg)
    {
        string template = Path.Combine(outputDir, "%(title).90s [%(id)s].%(ext)s");
        List<string> args =
        [
            "--no-playlist",
            "--no-warnings",
            "--newline",
            "--restrict-filenames",
            "--print", "after_move:filepath",
            "--progress",
            "-o", template
        ];

        switch (preset)
        {
            case MediaDownloadPreset.AudioMp3:
                args.Add("-f");
                args.Add("bestaudio/best");
                if (hasFfmpeg)
                {
                    args.Add("-x");
                    args.Add("--audio-format");
                    args.Add("mp3");
                    args.Add("--audio-quality");
                    args.Add("0");
                }
                break;

            case MediaDownloadPreset.Mp41080p:
                args.Add("-f");
                args.Add(hasFfmpeg
                    ? "bestvideo[height<=1080][ext=mp4]+bestaudio[ext=m4a]/best[height<=1080][ext=mp4]/best[height<=1080]"
                    : "best[height<=1080][ext=mp4]/best[height<=1080]");
                if (hasFfmpeg)
                {
                    args.Add("--merge-output-format");
                    args.Add("mp4");
                }
                break;

            case MediaDownloadPreset.Mp4720p:
                args.Add("-f");
                args.Add(hasFfmpeg
                    ? "bestvideo[height<=720][ext=mp4]+bestaudio[ext=m4a]/best[height<=720][ext=mp4]/best[height<=720]"
                    : "best[height<=720][ext=mp4]/best[height<=720]");
                if (hasFfmpeg)
                {
                    args.Add("--merge-output-format");
                    args.Add("mp4");
                }
                break;

            default:
                args.Add("-f");
                args.Add(hasFfmpeg
                    ? "bestvideo[ext=mp4]+bestaudio[ext=m4a]/best[ext=mp4]/best"
                    : "best[ext=mp4]/best");
                if (hasFfmpeg)
                {
                    args.Add("--merge-output-format");
                    args.Add("mp4");
                }
                break;
        }

        // End-of-options sentinel prevents any URL string from ever being interpreted as a CLI flag
        args.Add("--");
        args.Add(validatedUrl);
        return args;
    }

    public async Task<MediaDownloadResult> DownloadAsync(
        string rawUrl,
        MediaDownloadPreset preset,
        Action<string>? onProgress = null,
        CancellationToken ct = default)
    {
        var (valid, normalizedUrl, error) = ValidateMediaUrl(rawUrl);
        if (!valid || string.IsNullOrEmpty(normalizedUrl))
        {
            return new MediaDownloadResult(false, null, error ?? "URL không hợp lệ.");
        }

        var (hostAllowed, hostError) = await ValidateRemoteHostAsync(new Uri(normalizedUrl), ct);
        if (!hostAllowed)
        {
            return new MediaDownloadResult(false, null, hostError ?? "Địa chỉ máy chủ không được phép tải.");
        }

        await _archive.InitializeAsync(ct);
        string? existingFile = await _archive.TryGetExistingFileAsync(normalizedUrl, preset, ct);
        if (!string.IsNullOrEmpty(existingFile) && File.Exists(existingFile))
        {
            return new MediaDownloadResult(true, existingFile, $"Đã tải trước đó (bỏ qua trùng): {Path.GetFileName(existingFile)}", SkippedDuplicate: true);
        }

        string subFolder = ResolveSourceSubfolder(normalizedUrl, preset);
        string targetDir = Path.Combine(_downloadsDir, subFolder);
        Directory.CreateDirectory(targetDir);

        string hostKey = new Uri(normalizedUrl).Host.ToLowerInvariant();
        SemaphoreSlim hostGate = HostGates.GetOrAdd(hostKey, _ => new SemaphoreSlim(1, 1));
        await hostGate.WaitAsync(ct);
        try
        {
            if (IsDirectFileUrl(normalizedUrl))
            {
                MediaDownloadResult directRes = await DownloadDirectFileWithResumeAsync(normalizedUrl, targetDir, onProgress, ct);
                if (directRes.Succeeded && !string.IsNullOrEmpty(directRes.FilePath))
                {
                    await _archive.RecordDownloadedAsync(normalizedUrl, preset, directRes.FilePath, ct);
                }
                return directRes;
            }

            string ytDlpPath = await EnsureYtDlpAsync(onProgress, ct);
            bool hasFfmpeg = IsCommandOnPath("ffmpeg.exe");
            IReadOnlyList<string> args = BuildArguments(normalizedUrl, preset, targetDir, hasFfmpeg);

            ProcessStartInfo psi = new()
            {
                FileName = ytDlpPath,
                WorkingDirectory = targetDir,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            foreach (string a in args)
            {
                psi.ArgumentList.Add(a);
            }

            onProgress?.Invoke($"Đang tải ({subFolder})…");
            using Process? proc = Process.Start(psi);
            if (proc is null)
            {
                return new MediaDownloadResult(false, null, "Không khởi chạy được yt-dlp.");
            }

            string? lastPrintedFilePath = null;
            StringBuilder stderr = new();

            Task readOut = Task.Run(async () =>
            {
                while (await proc.StandardOutput.ReadLineAsync(ct) is { } line)
                {
                    string trimmed = line.Trim();
                    if (trimmed.StartsWith("[download]", StringComparison.OrdinalIgnoreCase))
                    {
                        onProgress?.Invoke(trimmed);
                    }
                    else if (!string.IsNullOrWhiteSpace(trimmed) && File.Exists(trimmed))
                    {
                        lastPrintedFilePath = trimmed;
                    }
                }
            }, ct);

            Task readErr = Task.Run(async () =>
            {
                while (await proc.StandardError.ReadLineAsync(ct) is { } line)
                {
                    if (stderr.Length < 4000)
                    {
                        stderr.AppendLine(line);
                    }
                }
            }, ct);

            try
            {
                await proc.WaitForExitAsync(ct);
                await Task.WhenAll(readOut, readErr);
            }
            catch (OperationCanceledException)
            {
                try
                {
                    proc.Kill(entireProcessTree: true);
                }
                catch
                {
                }
                return new MediaDownloadResult(false, null, "Đã dừng tải theo yêu cầu.");
            }

            if (proc.ExitCode != 0)
            {
                string errMsg = stderr.ToString().Trim();
                return new MediaDownloadResult(false, null, string.IsNullOrWhiteSpace(errMsg) ? $"yt-dlp thoát với mã {proc.ExitCode}." : errMsg);
            }

            if (!string.IsNullOrEmpty(lastPrintedFilePath) && File.Exists(lastPrintedFilePath))
            {
                await _archive.RecordDownloadedAsync(normalizedUrl, preset, lastPrintedFilePath, ct);
                double mb = new FileInfo(lastPrintedFilePath).Length / (1024.0 * 1024.0);
                return new MediaDownloadResult(true, lastPrintedFilePath, $"Đã tải ({subFolder} · {mb:F1} MB): {Path.GetFileName(lastPrintedFilePath)}");
            }

            return new MediaDownloadResult(true, targetDir, $"Đã tải xong vào thư mục: {targetDir}");
        }
        finally
        {
            hostGate.Release();
        }
    }

    public const long MaxDirectDownloadBytes = 2L * 1024 * 1024 * 1024; // 2 GB cap

    public static async Task<(bool Allowed, string? Error)> ValidateRemoteHostAsync(Uri uri, CancellationToken ct = default)
    {
        string host = uri.Host;
        if (string.IsNullOrWhiteSpace(host) ||
            host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".local", StringComparison.OrdinalIgnoreCase))
        {
            return (false, "Không cho phép tải từ localhost hoặc tên miền nội bộ (.local).");
        }

        if (IPAddress.TryParse(host, out IPAddress? literalIp))
        {
            return IsBlockedIpAddress(literalIp)
                ? (false, "Không cho phép tải từ địa chỉ IP nội bộ hoặc loopback.")
                : (true, null);
        }

        try
        {
            IPAddress[] addresses = await Dns.GetHostAddressesAsync(host, ct);
            if (addresses.Length == 0)
            {
                return (false, "Không phân giải được tên miền đích.");
            }

            foreach (IPAddress ip in addresses)
            {
                if (IsBlockedIpAddress(ip))
                {
                    return (false, "Tên miền đích phân giải sang địa chỉ IP nội bộ/loopback nên bị chặn.");
                }
            }
            return (true, null);
        }
        catch (Exception ex)
        {
            return (false, $"Không kiểm tra được tên miền đích: {ex.Message}");
        }
    }

    public static bool IsBlockedIpAddress(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6)
        {
            ip = ip.MapToIPv4();
        }

        if (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any))
        {
            return true;
        }

        byte[] b = ip.GetAddressBytes();
        if (ip.AddressFamily == AddressFamily.InterNetwork && b.Length == 4)
        {
            // 0.0.0.0/8, 10.0.0.0/8, 100.64.0.0/10 (CGNAT), 127.0.0.0/8, 169.254.0.0/16 (link-local), 172.16.0.0/12, 192.168.0.0/16
            if (b[0] == 0 || b[0] == 10 || b[0] == 127) return true;
            if (b[0] == 169 && b[1] == 254) return true;
            if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) return true;
            if (b[0] == 192 && b[1] == 168) return true;
            if (b[0] == 100 && b[1] >= 64 && b[1] <= 127) return true;
            return false;
        }

        if (ip.AddressFamily == AddressFamily.InterNetworkV6 && b.Length == 16)
        {
            if (ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6Multicast) return true;
            if ((b[0] & 0xFE) == 0xFC) return true; // fc00::/7 ULA
            return false;
        }

        return false;
    }

    public static string ChooseUniqueFilePath(string targetDir, string fileName)
    {
        string baseName = Path.GetFileNameWithoutExtension(fileName);
        string ext = Path.GetExtension(fileName);
        string candidate = Path.Combine(targetDir, fileName);
        int counter = 2;
        while (File.Exists(candidate))
        {
            candidate = Path.Combine(targetDir, $"{baseName} ({counter}){ext}");
            counter++;
        }
        return candidate;
    }

    private static async Task<MediaDownloadResult> DownloadDirectFileWithResumeAsync(
        string normalizedUrl,
        string targetDir,
        Action<string>? onProgress,
        CancellationToken ct)
    {
        Uri uri = new(normalizedUrl);
        string rawName = Path.GetFileName(Uri.UnescapeDataString(uri.AbsolutePath));
        string safeName = string.Concat(rawName.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
        if (string.IsNullOrWhiteSpace(safeName))
        {
            safeName = $"file-{DateTime.UtcNow:yyyyMMdd-HHmmss}.bin";
        }

        // Isolate .part and .etag files per exact URL hash so concurrent/same-named downloads never collide
        string urlHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalizedUrl))).ToLowerInvariant()[..16];
        string partPath = Path.Combine(targetDir, $".limdl-{urlHash}.part");
        string etagPath = Path.Combine(targetDir, $".limdl-{urlHash}.etag");

        using HttpClient http = new(new HttpClientHandler { AllowAutoRedirect = true }) { Timeout = TimeSpan.FromMinutes(15) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("FiziboxLimDesktop/1.0");

        for (int attempt = 0; attempt < 2; attempt++)
        {
            long existingBytes = File.Exists(partPath) ? new FileInfo(partPath).Length : 0;
            string? savedValidator = File.Exists(etagPath) ? (await File.ReadAllTextAsync(etagPath, ct)).Trim() : null;

            using HttpRequestMessage req = new(HttpMethod.Get, uri);
            if (existingBytes > 0 && !string.IsNullOrWhiteSpace(savedValidator))
            {
                req.Headers.Range = new RangeHeaderValue(existingBytes, null);
                if (EntityTagHeaderValue.TryParse(savedValidator, out EntityTagHeaderValue? etagVal))
                {
                    req.Headers.IfRange = new RangeConditionHeaderValue(etagVal);
                }
                else if (DateTimeOffset.TryParse(savedValidator, out DateTimeOffset lastModVal))
                {
                    req.Headers.IfRange = new RangeConditionHeaderValue(lastModVal);
                }
            }

            using HttpResponseMessage resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            if (resp.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
            {
                // Discard stale partial file and retry cleanly from byte 0
                if (File.Exists(partPath)) File.Delete(partPath);
                if (File.Exists(etagPath)) File.Delete(etagPath);
                continue;
            }

            resp.EnsureSuccessStatusCode();
            bool isResume = resp.StatusCode == HttpStatusCode.PartialContent && existingBytes > 0;
            long contentLength = resp.Content.Headers.ContentLength ?? 0;
            long totalBytes = contentLength + (isResume ? existingBytes : 0);
            if (totalBytes > MaxDirectDownloadBytes)
            {
                return new MediaDownloadResult(false, null, $"Tệp vượt quá giới hạn dung lượng tối đa ({MaxDirectDownloadBytes / (1024L * 1024 * 1024)} GB).");
            }

            string? respValidator = resp.Headers.ETag?.ToString() ?? resp.Content.Headers.LastModified?.ToString("R");
            if (!string.IsNullOrWhiteSpace(respValidator))
            {
                await File.WriteAllTextAsync(etagPath, respValidator, ct);
            }

            await using (FileStream fs = new(partPath, isResume ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None))
            await using (Stream net = await resp.Content.ReadAsStreamAsync(ct))
            {
                byte[] buf = new byte[64 * 1024];
                long written = isResume ? existingBytes : 0;
                int read;
                DateTime lastReport = DateTime.MinValue;
                while ((read = await net.ReadAsync(buf, ct)) > 0)
                {
                    written += read;
                    if (written > MaxDirectDownloadBytes)
                    {
                        fs.Close();
                        if (File.Exists(partPath)) File.Delete(partPath);
                        if (File.Exists(etagPath)) File.Delete(etagPath);
                        return new MediaDownloadResult(false, null, $"Tệp vượt quá giới hạn dung lượng tối đa ({MaxDirectDownloadBytes / (1024L * 1024 * 1024)} GB).");
                    }

                    await fs.WriteAsync(buf.AsMemory(0, read), ct);
                    if ((DateTime.UtcNow - lastReport).TotalMilliseconds >= 350)
                    {
                        lastReport = DateTime.UtcNow;
                        string pct = totalBytes > 0 ? $" ({written * 100.0 / totalBytes:F0}%)" : string.Empty;
                        onProgress?.Invoke($"Đang tải trực tiếp{pct} · {written / (1024.0 * 1024.0):F1} MB");
                    }
                }
            }

            string finalPath = ChooseUniqueFilePath(targetDir, safeName);
            File.Move(partPath, finalPath, overwrite: false);
            if (File.Exists(etagPath)) File.Delete(etagPath);

            double finalMb = new FileInfo(finalPath).Length / (1024.0 * 1024.0);
            return new MediaDownloadResult(true, finalPath, $"Đã tải trực tiếp ({finalMb:F1} MB): {Path.GetFileName(finalPath)}");
        }

        return new MediaDownloadResult(false, null, "Không thể tải tệp trực tiếp sau khi thử lại.");
    }

    private async Task<string> EnsureYtDlpAsync(Action<string>? onProgress, CancellationToken ct)
    {
        if (IsCommandOnPath("yt-dlp.exe"))
        {
            return "yt-dlp.exe";
        }

        string localExe = Path.Combine(_toolsDir, "yt-dlp.exe");
        if (File.Exists(localExe))
        {
            return localExe;
        }

        Directory.CreateDirectory(_toolsDir);
        onProgress?.Invoke("Đang tải công cụ yt-dlp chính chủ từ GitHub (chỉ 1 lần đầu)…");

        using HttpClient http = new() { Timeout = TimeSpan.FromMinutes(3) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("FiziboxLimDesktop/1.0");

        string sumsText = await http.GetStringAsync(YtDlpChecksumsUrl, ct);
        string? expectedSha = ParseExpectedSha256(sumsText, "yt-dlp.exe");
        if (string.IsNullOrWhiteSpace(expectedSha))
        {
            throw new InvalidOperationException("Không tìm thấy mã kiểm tra SHA-256 cho yt-dlp.exe trên trang phát hành chính chủ.");
        }

        string tempPath = localExe + ".download.tmp";
        try
        {
            using HttpResponseMessage resp = await http.GetAsync(YtDlpReleaseUrl, HttpCompletionOption.ResponseHeadersRead, ct);
            resp.EnsureSuccessStatusCode();
            await using (FileStream fs = new(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                await resp.Content.CopyToAsync(fs, ct);
            }

            await using (FileStream verifyFs = new(tempPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                byte[] digest = await SHA256.HashDataAsync(verifyFs, ct);
                string actualSha = Convert.ToHexString(digest).ToLowerInvariant();
                if (!string.Equals(actualSha, expectedSha, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException("Mã SHA-256 của yt-dlp.exe không khớp với bản phát hành chính chủ.");
                }
            }

            File.Move(tempPath, localExe, overwrite: true);
            return localExe;
        }
        catch
        {
            try
            {
                if (File.Exists(tempPath)) File.Delete(tempPath);
            }
            catch
            {
            }
            throw;
        }
    }

    public static string FormatSrtTimestamp(TimeSpan ts)
    {
        if (ts < TimeSpan.Zero)
        {
            ts = TimeSpan.Zero;
        }

        int totalHours = (int)ts.TotalHours;
        return $"{totalHours:00}:{ts.Minutes:00}:{ts.Seconds:00},{ts.Milliseconds:000}";
    }

    public static string BuildSrtContent(IReadOnlyList<SrtSubtitleCue> cues)
    {
        StringBuilder sb = new();
        for (int i = 0; i < cues.Count; i++)
        {
            SrtSubtitleCue cue = cues[i];
            if (string.IsNullOrWhiteSpace(cue.Text))
            {
                continue;
            }

            sb.AppendLine((i + 1).ToString());
            sb.AppendLine($"{FormatSrtTimestamp(cue.Start)} --> {FormatSrtTimestamp(cue.End)}");
            sb.AppendLine(cue.Text.Trim());
            sb.AppendLine();
        }
        return sb.ToString();
    }

    public static async Task<MediaDownloadResult> ExtractAudioToWav16kAsync(string inputMediaPath, string outputWavPath, CancellationToken ct = default)
    {
        if (!File.Exists(inputMediaPath))
        {
            return new MediaDownloadResult(false, null, "Không tìm thấy tệp video/âm thanh nguồn.");
        }

        if (!IsCommandOnPath("ffmpeg.exe"))
        {
            return new MediaDownloadResult(false, null, "Cần có ffmpeg.exe trên PATH để trích âm thanh và lồng tiếng video.");
        }

        ProcessStartInfo psi = new()
        {
            FileName = "ffmpeg.exe",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true
        };
        psi.ArgumentList.Add("-y");
        psi.ArgumentList.Add("-i");
        psi.ArgumentList.Add(inputMediaPath);
        psi.ArgumentList.Add("-vn");
        psi.ArgumentList.Add("-ar");
        psi.ArgumentList.Add("16000");
        psi.ArgumentList.Add("-ac");
        psi.ArgumentList.Add("1");
        psi.ArgumentList.Add("-f");
        psi.ArgumentList.Add("wav");
        psi.ArgumentList.Add(outputWavPath);

        using Process? proc = Process.Start(psi);
        if (proc is null)
        {
            return new MediaDownloadResult(false, null, "Không khởi chạy được ffmpeg.");
        }

        string err = await proc.StandardError.ReadToEndAsync(ct);
        await proc.WaitForExitAsync(ct);
        return proc.ExitCode == 0 && File.Exists(outputWavPath)
            ? new MediaDownloadResult(true, outputWavPath, "Đã trích xuất âm thanh 16kHz.")
            : new MediaDownloadResult(false, null, string.IsNullOrWhiteSpace(err) ? $"ffmpeg lỗi mã {proc.ExitCode}." : err.Trim());
    }

    public static async Task<MediaDownloadResult> MixDubbedAudioIntoVideoAsync(
        string videoPath,
        string dubbedAudioPath,
        string outputVideoPath,
        CancellationToken ct = default)
    {
        if (!File.Exists(videoPath) || !File.Exists(dubbedAudioPath))
        {
            return new MediaDownloadResult(false, null, "Thiếu tệp video nguồn hoặc tệp giọng thuyết minh.");
        }

        if (!IsCommandOnPath("ffmpeg.exe"))
        {
            return new MediaDownloadResult(false, null, "Cần có ffmpeg.exe trên PATH để ghép giọng lồng tiếng vào video.");
        }

        ProcessStartInfo psi = new()
        {
            FileName = "ffmpeg.exe",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true
        };
        psi.ArgumentList.Add("-y");
        psi.ArgumentList.Add("-i");
        psi.ArgumentList.Add(videoPath);
        psi.ArgumentList.Add("-i");
        psi.ArgumentList.Add(dubbedAudioPath);
        psi.ArgumentList.Add("-filter_complex");
        psi.ArgumentList.Add("[0:a]volume=0.18[orig];[1:a]volume=1.0[dub];[orig][dub]amix=inputs=2:duration=first:dropout_transition=2[aout]");
        psi.ArgumentList.Add("-map");
        psi.ArgumentList.Add("0:v");
        psi.ArgumentList.Add("-map");
        psi.ArgumentList.Add("[aout]");
        psi.ArgumentList.Add("-c:v");
        psi.ArgumentList.Add("copy");
        psi.ArgumentList.Add("-c:a");
        psi.ArgumentList.Add("aac");
        psi.ArgumentList.Add("-b:a");
        psi.ArgumentList.Add("192k");
        psi.ArgumentList.Add(outputVideoPath);

        using Process? proc = Process.Start(psi);
        if (proc is null)
        {
            return new MediaDownloadResult(false, null, "Không khởi chạy được ffmpeg.");
        }

        string err = await proc.StandardError.ReadToEndAsync(ct);
        await proc.WaitForExitAsync(ct);
        return proc.ExitCode == 0 && File.Exists(outputVideoPath)
            ? new MediaDownloadResult(true, outputVideoPath, $"Đã xuất video lồng tiếng Việt: {outputVideoPath}")
            : new MediaDownloadResult(false, null, string.IsNullOrWhiteSpace(err) ? $"ffmpeg lỗi mã {proc.ExitCode}." : err.Trim());
    }

    public static string? ParseExpectedSha256(string sha256SumsContent, string targetFileName)
    {
        foreach (string line in sha256SumsContent.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            string[] parts = line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2 &&
                parts[0].Length == 64 &&
                string.Equals(parts[^1].TrimStart('*'), targetFileName, StringComparison.OrdinalIgnoreCase))
            {
                return parts[0].ToLowerInvariant();
            }
        }
        return null;
    }

    private static bool IsCommandOnPath(string exeName)
    {
        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathEnv))
        {
            return false;
        }

        foreach (string dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                if (File.Exists(Path.Combine(dir.Trim(), exeName)))
                {
                    return true;
                }
            }
            catch
            {
            }
        }

        return false;
    }
}
