using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;
using Lim.Desktop.Core.Config;

namespace Lim.Desktop.Voice;

public sealed record VoiceModelProgress(double Percent, string StatusMessage);

public sealed class VoiceModelManager
{
    public const string VietAsrZipformerUrl =
        "https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/sherpa-onnx-zipformer-vi-int8-2025-04-20.tar.bz2";

    public const string EnglishWhisperTinyUrl =
        "https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/sherpa-onnx-whisper-tiny.en.tar.bz2";

    public const string SileroVadUrl =
        "https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/silero_vad.onnx";

    public const string SpeakerCampPlusUrl =
        "https://github.com/k2-fsa/sherpa-onnx/releases/download/speaker-recongition-models/3dspeaker_speech_campplus_sv_zh-cn_16k-common.onnx";

    public const string Supertonic3BaseUrl =
        "https://huggingface.co/Supertone/supertonic-3/resolve/main/";

    public const string VietAsrFolderName = "sherpa-onnx-zipformer-vi-int8-2025-04-20";
    public const string EnglishWhisperFolderName = "sherpa-onnx-whisper-tiny.en";
    public const string SileroVadFileName = "silero_vad.onnx";
    public const string SpeakerModelFileName = "3dspeaker_speech_campplus_sv_zh-cn_16k-common.onnx";
    public const string SupertonicFolderName = "supertonic-3";

    public string ModelsRoot { get; }
    public string VietAsrDirectory => Path.Combine(ModelsRoot, VietAsrFolderName);
    public string EnglishWhisperDirectory => Path.Combine(ModelsRoot, EnglishWhisperFolderName);
    public string SileroVadPath => Path.Combine(ModelsRoot, SileroVadFileName);
    public string SpeakerModelPath => Path.Combine(ModelsRoot, SpeakerModelFileName);
    public string SupertonicDirectory => Path.Combine(ModelsRoot, SupertonicFolderName);

    public string? EncoderPath => FindOnnx(VietAsrDirectory, "encoder*.onnx");
    public string? DecoderPath => FindOnnx(VietAsrDirectory, "decoder*.onnx");
    public string? JoinerPath => FindOnnx(VietAsrDirectory, "joiner*.onnx");
    public string TokensPath => Path.Combine(VietAsrDirectory, "tokens.txt");

    public string? EnglishEncoderPath => FindOnnx(EnglishWhisperDirectory, "*encoder*.onnx");
    public string? EnglishDecoderPath => FindOnnx(EnglishWhisperDirectory, "*decoder*.onnx");
    public string? EnglishTokensPath => FindFile(EnglishWhisperDirectory, "*tokens.txt");

    public bool HasEnglishSttModel =>
        EnglishEncoderPath is not null &&
        EnglishDecoderPath is not null &&
        EnglishTokensPath is not null &&
        File.Exists(EnglishTokensPath);

    public string SupertonicDurationPredictorPath => Path.Combine(SupertonicDirectory, "duration_predictor.onnx");
    public string SupertonicTextEncoderPath => Path.Combine(SupertonicDirectory, "text_encoder.onnx");
    public string SupertonicVectorEstimatorPath => Path.Combine(SupertonicDirectory, "vector_estimator.onnx");
    public string SupertonicVocoderPath => Path.Combine(SupertonicDirectory, "vocoder.onnx");
    public string SupertonicTtsJsonPath => Path.Combine(SupertonicDirectory, "tts.json");
    public string SupertonicUnicodeIndexerJsonPath => Path.Combine(SupertonicDirectory, "unicode_indexer.json");
    public string SupertonicUnicodeIndexerPath => Path.Combine(SupertonicDirectory, "unicode_indexer.bin");
    public string SupertonicVoiceStyleJsonPath => Path.Combine(SupertonicDirectory, "F1.json");
    public string SupertonicVoiceStylePath => Path.Combine(SupertonicDirectory, "voice.bin");

    public bool HasVietnameseSttModel =>
        EncoderPath is not null &&
        DecoderPath is not null &&
        JoinerPath is not null &&
        File.Exists(TokensPath);

    public bool HasVadModel => File.Exists(SileroVadPath);
    public bool HasSpeakerModel => File.Exists(SpeakerModelPath);
    public bool HasVietnameseTtsModel =>
        File.Exists(SupertonicDurationPredictorPath) &&
        File.Exists(SupertonicTextEncoderPath) &&
        File.Exists(SupertonicVectorEstimatorPath) &&
        File.Exists(SupertonicVocoderPath) &&
        File.Exists(SupertonicTtsJsonPath) &&
        (File.Exists(SupertonicUnicodeIndexerPath) || File.Exists(SupertonicUnicodeIndexerJsonPath)) &&
        (File.Exists(SupertonicVoiceStylePath) || File.Exists(SupertonicVoiceStyleJsonPath));
    public bool AreAllModelsInstalled => HasVietnameseSttModel && HasVadModel && HasSpeakerModel && HasVietnameseTtsModel;

    public VoiceModelManager(string? modelsRoot = null)
    {
        ModelsRoot = modelsRoot ?? Path.Combine(AppPaths.DataRoot, "models", "sherpa-voice");
    }

    public async Task DownloadMissingModelsAsync(
        IProgress<VoiceModelProgress>? progress = null,
        CancellationToken ct = default)
    {
        Directory.CreateDirectory(ModelsRoot);
        using HttpClient http = new() { Timeout = TimeSpan.FromMinutes(15) };

        // 1. VietASR Zipformer 68M int8 (~57 MB)
        if (!HasVietnameseSttModel)
        {
            string archivePath = Path.Combine(ModelsRoot, VietAsrFolderName + ".tar.bz2");
            await DownloadFileAsync(http, VietAsrZipformerUrl, archivePath, "VietASR Zipformer 68M (~57 MB)", 0, 60, progress, ct);
            progress?.Report(new VoiceModelProgress(62, AppLanguage.T("Đang giải nén VietASR Zipformer 68M…", "Extracting VietASR Zipformer 68M…")));
            await ExtractTarBz2Async(archivePath, ModelsRoot, ct);
            TryDelete(archivePath);
        }

        // 2. Silero VAD (~0.6 MB)
        if (!HasVadModel)
        {
            await DownloadFileAsync(http, SileroVadUrl, SileroVadPath, "Silero VAD (~0.6 MB)", 65, 72, progress, ct);
        }

        // 3. 3D-Speaker CampPlus (~27 MB)
        if (!HasSpeakerModel)
        {
            await DownloadFileAsync(http, SpeakerCampPlusUrl, SpeakerModelPath, "3D-Speaker CampPlus (~27 MB)", 65, 78, progress, ct);
        }

        // 4. Supertonic 3 ONNX Multilingual TTS (Vietnamese + English 44.1 kHz)
        if (!HasVietnameseTtsModel)
        {
            Directory.CreateDirectory(SupertonicDirectory);
            (string Remote, string Local, string Label)[] stFiles =
            [
                ("onnx/duration_predictor.onnx", SupertonicDurationPredictorPath, "Supertonic 3 · Duration"),
                ("onnx/text_encoder.onnx", SupertonicTextEncoderPath, "Supertonic 3 · TextEncoder"),
                ("onnx/vector_estimator.onnx", SupertonicVectorEstimatorPath, "Supertonic 3 · VectorEstimator"),
                ("onnx/vocoder.onnx", SupertonicVocoderPath, "Supertonic 3 · Vocoder"),
                ("onnx/tts.json", SupertonicTtsJsonPath, "Supertonic 3 · Config"),
                ("onnx/unicode_indexer.json", SupertonicUnicodeIndexerJsonPath, "Supertonic 3 · Indexer"),
                ("voice_styles/F1.json", SupertonicVoiceStyleJsonPath, "Supertonic 3 · Voice F1")
            ];

            for (int i = 0; i < stFiles.Length; i++)
            {
                if (File.Exists(stFiles[i].Local))
                {
                    continue;
                }
                double s = 78.0 + (21.0 * i / stFiles.Length);
                double e = 78.0 + (21.0 * (i + 1) / stFiles.Length);
                await DownloadFileAsync(http, Supertonic3BaseUrl + stFiles[i].Remote, stFiles[i].Local, stFiles[i].Label, s, e, progress, ct);
            }
        }

        EnsureSupertonicBinaries();
        progress?.Report(new VoiceModelProgress(100, AppLanguage.T(
            "Đã cài đặt đầy đủ VietASR 68M + Silero VAD + 3D-Speaker + Supertonic 3 TTS.",
            "Installed VietASR 68M + Silero VAD + 3D-Speaker + Supertonic 3 TTS.")));
    }

    public async Task DownloadEnglishSttModelAsync(
        IProgress<VoiceModelProgress>? progress = null,
        CancellationToken ct = default)
    {
        Directory.CreateDirectory(ModelsRoot);
        if (HasEnglishSttModel)
        {
            progress?.Report(new VoiceModelProgress(100, AppLanguage.T("Whisper Tiny EN đã được cài đặt.", "Whisper Tiny EN is already installed.")));
            return;
        }

        using HttpClient http = new() { Timeout = TimeSpan.FromMinutes(15) };
        string archivePath = Path.Combine(ModelsRoot, EnglishWhisperFolderName + ".tar.bz2");
        await DownloadFileAsync(http, EnglishWhisperTinyUrl, archivePath, "Whisper Tiny EN (~112 MB)", 0, 85, progress, ct);
        progress?.Report(new VoiceModelProgress(88, AppLanguage.T("Đang giải nén Whisper Tiny EN…", "Extracting Whisper Tiny EN…")));
        await ExtractTarBz2Async(archivePath, ModelsRoot, ct);
        TryDelete(archivePath);
        progress?.Report(new VoiceModelProgress(100, AppLanguage.T("Đã cài đặt Whisper Tiny EN.", "Whisper Tiny EN installed.")));
    }

    private static string? FindFile(string directory, string pattern)
    {
        if (!Directory.Exists(directory))
        {
            return null;
        }
        return Directory.GetFiles(directory, pattern).FirstOrDefault();
    }

    public void EnsureSupertonicBinaries()
    {
        if (!File.Exists(SupertonicUnicodeIndexerPath) && File.Exists(SupertonicUnicodeIndexerJsonPath))
        {
            int[] ints = JsonSerializer.Deserialize<int[]>(File.ReadAllText(SupertonicUnicodeIndexerJsonPath)) ?? [];
            using BinaryWriter bw = new(File.Create(SupertonicUnicodeIndexerPath));
            foreach (int v in ints)
            {
                bw.Write(v);
            }
        }

        if (!File.Exists(SupertonicVoiceStylePath) && File.Exists(SupertonicVoiceStyleJsonPath))
        {
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(SupertonicVoiceStyleJsonPath));
            JsonElement root = doc.RootElement;
            long[] ttlDims = ReadLongArray(root.GetProperty("style_ttl").GetProperty("dims"));
            long[] dpDims = ReadLongArray(root.GetProperty("style_dp").GetProperty("dims"));
            List<float> ttlData = [];
            List<float> dpData = [];
            FlattenFloats(root.GetProperty("style_ttl").GetProperty("data"), ttlData);
            FlattenFloats(root.GetProperty("style_dp").GetProperty("data"), dpData);

            using BinaryWriter bw = new(File.Create(SupertonicVoiceStylePath));
            for (int i = 0; i < 3; i++) bw.Write(ttlDims[i]);
            for (int i = 0; i < 3; i++) bw.Write(dpDims[i]);
            foreach (float f in ttlData) bw.Write(f);
            foreach (float f in dpData) bw.Write(f);
        }
    }

    private static long[] ReadLongArray(JsonElement arr) =>
        arr.EnumerateArray().Select(e => e.GetInt64()).ToArray();

    private static void FlattenFloats(JsonElement el, List<float> target)
    {
        if (el.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in el.EnumerateArray())
            {
                FlattenFloats(item, target);
            }
        }
        else if (el.ValueKind == JsonValueKind.Number)
        {
            target.Add(el.GetSingle());
        }
    }

    private static async Task DownloadFileAsync(
        HttpClient http,
        string url,
        string destPath,
        string label,
        double startPct,
        double endPct,
        IProgress<VoiceModelProgress>? progress,
        CancellationToken ct)
    {
        string tempPath = destPath + ".tmp";
        progress?.Report(new VoiceModelProgress(startPct, AppLanguage.T($"Đang tải {label}…", $"Downloading {label}…")));

        using HttpResponseMessage resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();
        long total = resp.Content.Headers.ContentLength ?? -1L;

        await using (Stream net = await resp.Content.ReadAsStreamAsync(ct))
        await using (FileStream fs = File.Create(tempPath))
        {
            byte[] buffer = new byte[65536];
            long readTotal = 0;
            int read;
            while ((read = await net.ReadAsync(buffer, ct)) > 0)
            {
                await fs.WriteAsync(buffer.AsMemory(0, read), ct);
                readTotal += read;
                if (total > 0)
                {
                    double pct = startPct + (double)readTotal / total * (endPct - startPct);
                    progress?.Report(new VoiceModelProgress(pct, AppLanguage.T(
                        $"Đang tải {label}: {readTotal / (1024.0 * 1024.0):F1} / {total / (1024.0 * 1024.0):F1} MB",
                        $"Downloading {label}: {readTotal / (1024.0 * 1024.0):F1} / {total / (1024.0 * 1024.0):F1} MB")));
                }
            }
        }

        File.Move(tempPath, destPath, overwrite: true);
    }

    private static async Task ExtractTarBz2Async(string archivePath, string destinationRoot, CancellationToken ct)
    {
        ProcessStartInfo psi = new()
        {
            FileName = "tar.exe",
            Arguments = $"-xjf \"{archivePath}\" -C \"{destinationRoot}\"",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true
        };

        using Process? proc = Process.Start(psi);
        if (proc is null)
        {
            throw new InvalidOperationException("Không khởi chạy được tar.exe để giải nén mô hình.");
        }

        string stderr = await proc.StandardError.ReadToEndAsync(ct);
        await proc.WaitForExitAsync(ct);
        if (proc.ExitCode != 0)
        {
            throw new InvalidOperationException($"Giải nén tar.bz2 thất bại (exit {proc.ExitCode}): {stderr}");
        }
    }

    public static void ExtractZipSafely(string zipPath, string destinationRoot)
    {
        string fullRoot = Path.GetFullPath(destinationRoot).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        using ZipArchive archive = ZipFile.OpenRead(zipPath);
        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name) && entry.FullName.EndsWith('/'))
            {
                continue;
            }

            string target = Path.GetFullPath(Path.Combine(fullRoot, entry.FullName.Replace('/', Path.DirectorySeparatorChar)));
            if (!target.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException($"Phát hiện ZipSlip trong gói model: {entry.FullName}");
            }

            string? dir = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            entry.ExtractToFile(target, overwrite: true);
        }
    }

    private static string? FindOnnx(string dir, string pattern) =>
        Directory.Exists(dir)
            ? Directory.EnumerateFiles(dir, pattern).OrderBy(f => f.Contains("int8", StringComparison.OrdinalIgnoreCase) ? 0 : 1).FirstOrDefault()
            : null;

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
        }
    }
}
