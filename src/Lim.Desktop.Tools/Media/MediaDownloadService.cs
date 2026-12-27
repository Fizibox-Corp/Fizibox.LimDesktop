using System.Diagnostics;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using Lim.Desktop.Core.Config;

namespace Lim.Desktop.Tools.Media;

public enum MediaDownloadPreset
{
    BestMp4,
    Mp41080p,
    Mp4720p,
    AudioMp3
}

public sealed record MediaDownloadResult(bool Succeeded, string? FilePath, string Message);

public sealed record SrtSubtitleCue(TimeSpan Start, TimeSpan End, string Text);

public sealed class MediaDownloadService
{
    private const string YtDlpReleaseUrl = "https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp.exe";
    private const string YtDlpChecksumsUrl = "https://github.com/yt-dlp/yt-dlp/releases/latest/download/SHA2-256SUMS";

    private readonly string _toolsDir;
    private readonly string _downloadsDir;

    public string DownloadsDirectory => _downloadsDir;

    public MediaDownloadService(string? workspaceRoot = null, string? toolsDir = null)
    {
        string ws = workspaceRoot ?? AppPaths.WorkspaceDirectory;
        _downloadsDir = Path.Combine(ws, "downloads");
        _toolsDir = toolsDir ?? Path.Combine(AppPaths.DataRoot, "tools");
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

        Directory.CreateDirectory(_downloadsDir);
        string ytDlpPath = await EnsureYtDlpAsync(onProgress, ct);
        bool hasFfmpeg = IsCommandOnPath("ffmpeg.exe");
        IReadOnlyList<string> args = BuildArguments(normalizedUrl, preset, _downloadsDir, hasFfmpeg);

        ProcessStartInfo psi = new()
        {
            FileName = ytDlpPath,
            WorkingDirectory = _downloadsDir,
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

        onProgress?.Invoke("Đang phân tích và tải media…");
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
            return new MediaDownloadResult(false, null, "Đã dừng tải media theo yêu cầu.");
        }

        if (proc.ExitCode != 0)
        {
            string errMsg = stderr.ToString().Trim();
            return new MediaDownloadResult(false, null, string.IsNullOrWhiteSpace(errMsg) ? $"yt-dlp thoát với mã {proc.ExitCode}." : errMsg);
        }

        if (!string.IsNullOrEmpty(lastPrintedFilePath) && File.Exists(lastPrintedFilePath))
        {
            double mb = new FileInfo(lastPrintedFilePath).Length / (1024.0 * 1024.0);
            return new MediaDownloadResult(true, lastPrintedFilePath, $"Đã tải xong ({mb:F1} MB): {lastPrintedFilePath}");
        }

        return new MediaDownloadResult(true, _downloadsDir, $"Đã tải xong vào thư mục: {_downloadsDir}");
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
