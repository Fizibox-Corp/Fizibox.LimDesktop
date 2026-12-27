using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Speech.Synthesis;
using System.Text.RegularExpressions;
using NAudio.Wave;
using SherpaOnnx;

namespace Lim.Desktop.Voice;

public sealed partial class TextToSpeechService : IDisposable
{
    private sealed record SynthesizedClip(byte[] Bytes, bool IsWavContainer, int PcmSampleRate);

    private readonly VoiceModelManager _models;
    private readonly SpeechSynthesizer _sapiSynth = new();
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(15) };
    private readonly object _gate = new();
    private readonly ConcurrentQueue<string> _sentenceQueue = new();
    private readonly ConcurrentQueue<SynthesizedClip> _readyClips = new();
    private OfflineTts? _sherpaTts;
    private WaveOutEvent? _waveOut;
    private CancellationTokenSource? _playCts;
    private Task? _synthWorker;
    private Task? _playWorker;
    private bool _disposed;

    public string? ApiEndpoint { get; set; }
    public string? ApiModel { get; set; }
    public string? ApiVoice { get; set; }
    public Func<string?>? ApiKeyProvider { get; set; }

    public bool IsSpeaking { get; private set; }

    public TextToSpeechService(VoiceModelManager? models = null)
    {
        _models = models ?? new VoiceModelManager();
        try
        {
            _sapiSynth.SetOutputToDefaultAudioDevice();
            InstalledVoice? viVoice = _sapiSynth.GetInstalledVoices()
                .FirstOrDefault(v => v.Enabled && v.VoiceInfo.Culture.Name.StartsWith("vi", StringComparison.OrdinalIgnoreCase));
            if (viVoice is not null)
            {
                _sapiSynth.SelectVoice(viVoice.VoiceInfo.Name);
            }
        }
        catch
        {
            // Audio output device may be absent in headless/test environments.
        }
    }

    public void WarmUpInBackground()
    {
        if (!_models.HasVietnameseTtsModel || _disposed)
        {
            return;
        }

        _ = Task.Run(() =>
        {
            try
            {
                _ = GetOrCreateSherpaTts();
            }
            catch
            {
            }
        });
    }

    public void EnqueueSentence(string sentence)
    {
        if (string.IsNullOrWhiteSpace(sentence) || _disposed)
        {
            return;
        }

        string clean = StripMarkdownForSpeech(sentence);
        if (string.IsNullOrWhiteSpace(clean))
        {
            return;
        }

        bool hasApi = !string.IsNullOrWhiteSpace(ApiEndpoint);
        if (!hasApi && !_models.HasVietnameseTtsModel)
        {
            // Queue onto Windows SAPI without canceling previous sentences
            try
            {
                IsSpeaking = true;
                _sapiSynth.SpeakAsync(clean);
            }
            catch
            {
                IsSpeaking = false;
            }
            return;
        }

        _sentenceQueue.Enqueue(clean);
        EnsureWorkersRunning();
    }

    public void SpeakAsync(string text)
    {
        if (string.IsNullOrWhiteSpace(text) || _disposed)
        {
            return;
        }

        string clean = StripMarkdownForSpeech(text);
        if (string.IsNullOrWhiteSpace(clean))
        {
            return;
        }

        Stop();

        if (!string.IsNullOrWhiteSpace(ApiEndpoint) || _models.HasVietnameseTtsModel)
        {
            _sentenceQueue.Enqueue(clean);
            EnsureWorkersRunning();
            return;
        }

        try
        {
            IsSpeaking = true;
            _sapiSynth.SpeakAsyncCancelAll();
            _sapiSynth.SpeakAsync(clean);
        }
        catch
        {
            IsSpeaking = false;
        }
    }

    private void EnsureWorkersRunning()
    {
        lock (_gate)
        {
            bool ctsDead = _playCts is null || _playCts.IsCancellationRequested;
            bool synthDone = _synthWorker is null || _synthWorker.IsCompleted;
            bool playDone = _playWorker is null || _playWorker.IsCompleted;

            if (!ctsDead && !synthDone && !playDone)
            {
                return;
            }

            if (ctsDead)
            {
                _playCts?.Dispose();
                _playCts = new CancellationTokenSource();
                synthDone = true;
                playDone = true;
            }

            CancellationToken ct = _playCts!.Token;
            if (synthDone)
            {
                _synthWorker = Task.Run(() => SynthesizeLoopAsync(ct), ct);
            }
            if (playDone)
            {
                _playWorker = Task.Run(() => PlayLoop(ct), ct);
            }
        }
    }

    private async Task SynthesizeLoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested && _sentenceQueue.TryDequeue(out string? sentence))
            {
                if (string.IsNullOrWhiteSpace(sentence))
                {
                    continue;
                }

                SynthesizedClip? clip = await TrySynthesizeViaApiAsync(sentence, ct);
                if (clip is null && !ct.IsCancellationRequested && _models.HasVietnameseTtsModel)
                {
                    clip = SynthesizeViaSupertonic(sentence);
                }

                if (clip is not null && !ct.IsCancellationRequested)
                {
                    _readyClips.Enqueue(clip);
                }
            }
        }
        catch
        {
        }
    }

    private async Task<SynthesizedClip?> TrySynthesizeViaApiAsync(string text, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(ApiEndpoint))
        {
            return null;
        }

        try
        {
            using HttpRequestMessage req = new(HttpMethod.Post, ApiEndpoint)
            {
                Content = JsonContent.Create(new
                {
                    model = string.IsNullOrWhiteSpace(ApiModel) ? "tts-1" : ApiModel,
                    input = text,
                    voice = string.IsNullOrWhiteSpace(ApiVoice) ? "fci_phuongan" : ApiVoice
                })
            };

            string? key = ApiKeyProvider?.Invoke();
            if (!string.IsNullOrWhiteSpace(key))
            {
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            }

            using HttpResponseMessage resp = await _http.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode)
            {
                return null;
            }

            byte[] bytes = await resp.Content.ReadAsByteArrayAsync(ct);
            return bytes.Length > 44 ? new SynthesizedClip(bytes, IsWavContainer: true, PcmSampleRate: 0) : null;
        }
        catch
        {
            return null;
        }
    }

    private SynthesizedClip? SynthesizeViaSupertonic(string sentence)
    {
        try
        {
            OfflineTts tts = GetOrCreateSherpaTts();
            OfflineTtsGenerationConfig genCfg = new()
            {
                Speed = 1.05f,
                Sid = 0,
                NumSteps = 5,
                SilenceScale = 0.2f
            };
            genCfg.Extra["lang"] = DetectSpokenLanguage(sentence);

            OfflineTtsGeneratedAudio audio = tts.GenerateWithConfig(sentence, genCfg, null);
            if (audio.Samples is not { Length: > 0 })
            {
                return null;
            }

            return new SynthesizedClip(FloatToPcm16(audio.Samples), IsWavContainer: false, PcmSampleRate: audio.SampleRate);
        }
        catch
        {
            return null;
        }
    }

    private static string DetectSpokenLanguage(string text)
    {
        int asciiLetters = 0;
        foreach (char c in text)
        {
            if (c > 127 && char.IsLetter(c))
            {
                return "vi";
            }
            if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z'))
            {
                asciiLetters++;
            }
        }
        return asciiLetters >= 3 ? "en" : "vi";
    }

    private void PlayLoop(CancellationToken ct)
    {
        try
        {
            IsSpeaking = true;
            while (!ct.IsCancellationRequested)
            {
                if (_readyClips.TryDequeue(out SynthesizedClip? clip))
                {
                    PlayClipBlocking(clip, ct);
                    continue;
                }

                bool synthRunning;
                lock (_gate)
                {
                    synthRunning = _synthWorker is { IsCompleted: false };
                }

                if (!synthRunning && _sentenceQueue.IsEmpty && _readyClips.IsEmpty)
                {
                    break;
                }

                Thread.Sleep(25);
            }
        }
        catch
        {
        }
        finally
        {
            lock (_gate)
            {
                _waveOut = null;
            }
            IsSpeaking = false;
        }
    }

    private void PlayClipBlocking(SynthesizedClip clip, CancellationToken ct)
    {
        using MemoryStream ms = new(clip.Bytes);
        using WaveStream waveStream = clip.IsWavContainer
            ? new WaveFileReader(ms)
            : new RawSourceWaveStream(ms, new WaveFormat(clip.PcmSampleRate, 16, 1));
        using WaveOutEvent output = new();
        using ManualResetEventSlim done = new(false);

        output.PlaybackStopped += (_, _) => done.Set();
        lock (_gate)
        {
            _waveOut = output;
        }

        output.Init(waveStream);
        output.Play();

        while (!done.Wait(40))
        {
            if (ct.IsCancellationRequested)
            {
                output.Stop();
                break;
            }
        }
    }

    private OfflineTts GetOrCreateSherpaTts()
    {
        lock (_gate)
        {
            if (_sherpaTts is not null)
            {
                return _sherpaTts;
            }

            _models.EnsureSupertonicBinaries();
            OfflineTtsConfig cfg = new();
            cfg.Model.Supertonic.DurationPredictor = _models.SupertonicDurationPredictorPath;
            cfg.Model.Supertonic.TextEncoder = _models.SupertonicTextEncoderPath;
            cfg.Model.Supertonic.VectorEstimator = _models.SupertonicVectorEstimatorPath;
            cfg.Model.Supertonic.Vocoder = _models.SupertonicVocoderPath;
            cfg.Model.Supertonic.TtsJson = _models.SupertonicTtsJsonPath;
            cfg.Model.Supertonic.UnicodeIndexer = _models.SupertonicUnicodeIndexerPath;
            cfg.Model.Supertonic.VoiceStyle = _models.SupertonicVoiceStylePath;
            cfg.Model.NumThreads = Math.Clamp(Environment.ProcessorCount / 2, 2, 4);
            cfg.Model.Debug = 0;
            _sherpaTts = new OfflineTts(cfg);
            return _sherpaTts;
        }
    }

    private static byte[] FloatToPcm16(float[] samples)
    {
        byte[] bytes = new byte[samples.Length * 2];
        for (int i = 0; i < samples.Length; i++)
        {
            float clamped = Math.Clamp(samples[i], -1.0f, 1.0f);
            short val = (short)(clamped * 32767.0f);
            bytes[i * 2] = (byte)(val & 0xFF);
            bytes[i * 2 + 1] = (byte)((val >> 8) & 0xFF);
        }
        return bytes;
    }

    public static string StripMarkdownForSpeech(string markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown))
        {
            return string.Empty;
        }

        bool isEnglish = DetectSpokenLanguage(markdown) == "en";
        string s = markdown.Replace('\u2019', '\'').Replace('\u2018', '\'');
        s = CodeBlockRegex().Replace(s, isEnglish ? " code block " : " đoạn mã ");
        s = MarkdownLinkRegex().Replace(s, "$1");
        s = UrlRegex().Replace(s, isEnglish ? " web link " : " đường dẫn trang web ");
        s = WindowsPathRegex().Replace(s, match =>
        {
            string raw = match.Value.Trim('`', '"', '\'', '(', ')', ',', '.');
            string leaf = Path.GetFileName(raw);
            string? parent = Path.GetFileName(Path.GetDirectoryName(raw));
            if (isEnglish)
            {
                return string.IsNullOrWhiteSpace(leaf) ? " folder " : $" {leaf} ";
            }
            if (!string.IsNullOrWhiteSpace(leaf) && leaf.Contains('.'))
            {
                string ext = Path.GetExtension(leaf).ToLowerInvariant();
                string kind = ext is ".png" or ".jpg" or ".jpeg" or ".webp" ? "tệp ảnh" : "tệp";
                return string.IsNullOrWhiteSpace(parent) ? $" {kind} " : $" {kind} trong thư mục {parent} ";
            }

            return string.IsNullOrWhiteSpace(leaf) ? " thư mục " : $" thư mục {leaf} ";
        });

        if (isEnglish)
        {
            s = s.Replace("%", " percent ");
        }
        else
        {
            s = SizeUnitRegex().Replace(s, m =>
            {
                string unit = m.Groups[2].Value.ToUpperInvariant() switch
                {
                    "KB" => "ki lô bai",
                    "MB" => "mê ga bai",
                    "GB" => "ghi ga bai",
                    "TB" => "tê ra bai",
                    _ => "bai"
                };
                return $"{m.Groups[1].Value} {unit}";
            });
            s = s.Replace("%", " phần trăm ");

            foreach (var (pattern, replacement) in TechTermsVi)
            {
                s = Regex.Replace(s, pattern, replacement, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            }

            s = ClockTimeRegex().Replace(s, m =>
                m.Groups[2].Value == "00" ? $"{m.Groups[1].Value} giờ" : $"{m.Groups[1].Value} giờ {m.Groups[2].Value}");

            s = IcsParenRegex().Replace(s, " ");
            s = IcsExtRegex().Replace(s, " tệp lịch ");

            s = ViHourShorthandRegex().Replace(s, "$1 giờ");
            s = ViMinuteShorthandRegex().Replace(s, "$1 phút");
            s = ViExampleShorthandRegex().Replace(s, "ví dụ");
        }

        // Turn em-dash, en-dash, arrows, pipes, slashes into soft natural comma pauses before stripping symbols
        s = PauseSymbolsRegex().Replace(s, ", ");

        // Turn line breaks between headings / list items into soft comma pauses so speech flows naturally
        string[] lines = s.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        List<string> cleanedLines = [];
        foreach (string rawLine in lines)
        {
            // Prevent numbered list markers ("1. ", "2. ") from causing a hard sentence stop
            string noListDot = NumberedListPrefixRegex().Replace(rawLine, "$1, ");
            string line = NonVietnameseSpeechCharsRegex().Replace(noListDot, " ");
            line = MultiWhitespaceRegex().Replace(line, " ").Trim(' ', '-', ',', ';');
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            cleanedLines.Add(line);
        }

        System.Text.StringBuilder joined = new();
        for (int i = 0; i < cleanedLines.Count; i++)
        {
            string seg = cleanedLines[i];
            if (joined.Length > 0)
            {
                char prevLast = joined[^1];
                if (prevLast is not ('.' or '!' or '?' or ',' or ';' or ':'))
                {
                    joined.Append(", ");
                }
                else
                {
                    joined.Append(' ');
                }
            }
            joined.Append(seg);
        }

        s = joined.ToString();
        s = SpaceBeforePunctuationRegex().Replace(s, "$1");
        s = MultiPunctuationRegex().Replace(s, "$1 ");
        s = MultiWhitespaceRegex().Replace(s, " ").Trim(' ', ',', ';');

        // Never cut mid-word if the utterance exceeds the max length
        const int maxSpeechChars = 900;
        if (s.Length > maxSpeechChars)
        {
            int cut = s.LastIndexOfAny(['.', '!', '?', ',', ' '], maxSpeechChars);
            s = (cut > 200 ? s[..cut] : s[..maxSpeechChars]).TrimEnd(' ', ',', ';', ':');
        }

        return s;
    }

    private static readonly (string Pattern, string Replacement)[] TechTermsVi =
    [
        (@"\bFile\s+Explorer\b", "trình quản lý tệp"),
        (@"\bWindows\b", "Uyn đô"),
        (@"\bDesktop\b", "màn hình chính"),
        (@"\bScreenshot\b", "ảnh chụp màn hình"),
        (@"\bCaptures\b", "ảnh chụp"),
        (@"\bWorkspace\b", "không gian làm việc"),
        (@"\bFolder\b", "thư mục"),
        (@"\bCPU\b", "xê pê u"),
        (@"\bGPU\b", "gê pê u"),
        (@"\bAPI\b", "ây pi ai"),
        (@"\bPDF\b", "pê đê ép"),
        (@"\bJSON\b", "dây sơn"),
        (@"\bAI\b", "ây ai"),
        (@"\bOK\b", "ô kê"),
        (@"\bWi-?Fi\b", "oai phai")
    ];

    [GeneratedRegex(@"```[\s\S]*?```", RegexOptions.CultureInvariant)]
    private static partial Regex CodeBlockRegex();

    [GeneratedRegex(@"\[([^\]]+)\]\([^)]+\)", RegexOptions.CultureInvariant)]
    private static partial Regex MarkdownLinkRegex();

    [GeneratedRegex(@"https?://\S+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UrlRegex();

    [GeneratedRegex(@"[A-Za-z]:\\[^\s`""'()<>|]+", RegexOptions.CultureInvariant)]
    private static partial Regex WindowsPathRegex();

    [GeneratedRegex(@"(\d+(?:[.,]\d+)?)\s*(KB|MB|GB|TB)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SizeUnitRegex();

    // Keep only Basic Latin, Latin-1/Extended-A/B/Additional (Vietnamese diacritics), ASCII digits, whitespace, and natural speech punctuation.
    // Strips CJK/Chinese characters, emojis, arrows, and decorative symbols that make Vietnamese TTS stutter.
    [GeneratedRegex(@"[^A-Za-z0-9\u00C0-\u024F\u1E00-\u1EFF\s,\.!?;:']", RegexOptions.CultureInvariant)]
    private static partial Regex NonVietnameseSpeechCharsRegex();

    [GeneratedRegex(@"^\s*(\d{1,2})\.\s+", RegexOptions.CultureInvariant)]
    private static partial Regex NumberedListPrefixRegex();

    [GeneratedRegex(@"\s*[—–→|]\s*|\s+/\s+", RegexOptions.CultureInvariant)]
    private static partial Regex PauseSymbolsRegex();

    [GeneratedRegex(@"\b([01]?\d|2[0-3]):([0-5]\d)\b", RegexOptions.CultureInvariant)]
    private static partial Regex ClockTimeRegex();

    [GeneratedRegex(@"\(\s*\.?ics\s*\)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex IcsParenRegex();

    [GeneratedRegex(@"(?<!\w)\.ics\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex IcsExtRegex();

    [GeneratedRegex(@"\b(\d{1,2})h\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ViHourShorthandRegex();

    [GeneratedRegex(@"\b(\d{1,3})p\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ViMinuteShorthandRegex();

    [GeneratedRegex(@"\bvd\b\.?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ViExampleShorthandRegex();

    [GeneratedRegex(@"\s+([,\.!?;:])", RegexOptions.CultureInvariant)]
    private static partial Regex SpaceBeforePunctuationRegex();

    [GeneratedRegex(@"([,\.!?;:])+", RegexOptions.CultureInvariant)]
    private static partial Regex MultiPunctuationRegex();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex MultiWhitespaceRegex();

    public void Stop()
    {
        if (_disposed)
        {
            return;
        }

        while (_sentenceQueue.TryDequeue(out _))
        {
        }
        while (_readyClips.TryDequeue(out _))
        {
        }

        lock (_gate)
        {
            try
            {
                _playCts?.Cancel();
                _playCts?.Dispose();
                _playCts = null;
                _waveOut?.Stop();
            }
            catch
            {
            }
        }

        try
        {
            _sapiSynth.SpeakAsyncCancelAll();
        }
        catch
        {
        }

        IsSpeaking = false;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Stop();
        lock (_gate)
        {
            _sherpaTts?.Dispose();
            _sherpaTts = null;
        }
        _sapiSynth.Dispose();
        _http.Dispose();
    }
}
