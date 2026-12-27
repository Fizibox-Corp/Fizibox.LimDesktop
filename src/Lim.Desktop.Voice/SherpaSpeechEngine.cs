using NAudio.Wave;
using SherpaOnnx;

namespace Lim.Desktop.Voice;

public sealed record VoiceCommandEvent(string Transcript, string CommandText, double? SpeakerSimilarity, bool SpeakerVerified);

public sealed class SherpaSpeechEngine : IDisposable
{
    private const int SampleRate = 16000;
    private const int PreRollSamples = SampleRate * 400 / 1000; // 400ms pre-roll so leading words ("Chụp", "Mở") are never clipped

    private readonly VoiceModelManager _models;
    private readonly VoiceprintStore _voiceprintStore;
    private readonly WakeWordDetector _wakeDetector;
    private readonly object _gate = new();
    private readonly Queue<float> _preRollRing = new(PreRollSamples + 2048);

    private OfflineRecognizer? _recognizer;
    private VoiceActivityDetector? _vad;
    private SpeakerEmbeddingExtractor? _speakerExtractor;
    private WaveInEvent? _waveIn;
    private bool _wasSpeechDetected;
    private float[]? _pendingPreRoll;
    private DateTimeOffset _awaitingCommandUntil = DateTimeOffset.MinValue;
    private bool _disposed;

    public bool IsListening { get; private set; }
    public bool RequireOwnerVoiceprint { get; set; }
    public double SpeakerThreshold { get; set; } = 0.55;
    public string RecognitionLanguage { get; private set; } = "vi";

    public void SetRecognitionLanguage(string language)
    {
        string normalized = string.Equals(language, "en", StringComparison.OrdinalIgnoreCase) ? "en" : "vi";
        lock (_gate)
        {
            if (string.Equals(RecognitionLanguage, normalized, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
            RecognitionLanguage = normalized;
            _recognizer?.Dispose();
            _recognizer = null;
            if (IsListening)
            {
                EnsureModelsLoadedUnsafe();
            }
        }
    }

    public string WakePhrase
    {
        get => _wakeDetector.WakePhrase;
        set => _wakeDetector.WakePhrase = value;
    }

    public event Action<float>? AudioLevelChanged;
    public event Action<string>? PartialTranscriptChanged;
    public event Action? WakeWordTriggered;
    public event Action<VoiceCommandEvent>? CommandRecognized;
    public event Action<string>? StatusChanged;

    public SherpaSpeechEngine(VoiceModelManager models, VoiceprintStore voiceprintStore, string wakePhrase = "lim ơi")
    {
        _models = models;
        _voiceprintStore = voiceprintStore;
        _wakeDetector = new WakeWordDetector(wakePhrase);
    }

    public void StartListening()
    {
        lock (_gate)
        {
            if (IsListening)
            {
                return;
            }

            EnsureModelsLoadedUnsafe();
            _vad?.Clear();

            _waveIn = new WaveInEvent
            {
                WaveFormat = new WaveFormat(SampleRate, 16, 1),
                BufferMilliseconds = 64
            };
            _waveIn.DataAvailable += OnAudioData;
            _waveIn.StartRecording();
            IsListening = true;
            StatusChanged?.Invoke(Lim.Desktop.Core.Config.AppLanguage.T(
                $"Đang lắng nghe \"{WakePhrase}\" (VietASR + Silero VAD)…",
                $"Listening for \"{WakePhrase}\" (Offline STT + Silero VAD)…"));
        }
    }

    public void ListenForCommandNow(int seconds = 10)
    {
        if (!IsListening)
        {
            StartListening();
        }

        _awaitingCommandUntil = DateTimeOffset.UtcNow.AddSeconds(Math.Clamp(seconds, 4, 20));
        StatusChanged?.Invoke(Lim.Desktop.Core.Config.AppLanguage.T(
            $"Đang nghe câu lệnh trực tiếp ({seconds} giây) — bạn cứ nói đi…",
            $"Listening for direct command ({seconds}s) — go ahead…"));
        WakeWordTriggered?.Invoke();
    }

    public void StopListening()
    {
        lock (_gate)
        {
            if (!IsListening)
            {
                return;
            }

            IsListening = false;
            if (_waveIn is not null)
            {
                _waveIn.DataAvailable -= OnAudioData;
                try
                {
                    _waveIn.StopRecording();
                }
                catch
                {
                }
                _waveIn.Dispose();
                _waveIn = null;
            }

            _vad?.Clear();
            StatusChanged?.Invoke(Lim.Desktop.Core.Config.AppLanguage.T("Đã dừng lắng nghe micro.", "Stopped microphone listening."));
        }
    }

    public async Task<(bool Succeeded, string Message)> EnrollOwnerAsync(int durationSeconds = 4, CancellationToken ct = default)
    {
        bool wasListening = IsListening;
        if (wasListening)
        {
            StopListening();
        }

        try
        {
            lock (_gate)
            {
                EnsureModelsLoadedUnsafe();
                if (_speakerExtractor is null)
                {
                    return (false, "Chưa có mô hình dấu vân tay giọng chủ (3D-Speaker CampPlus).");
                }
            }

            List<float> recorded = [];
            using WaveInEvent mic = new()
            {
                WaveFormat = new WaveFormat(SampleRate, 16, 1),
                BufferMilliseconds = 64
            };

            mic.DataAvailable += (_, e) =>
            {
                if (e.BytesRecorded <= 0)
                {
                    return;
                }

                float[] chunk = Pcm16ToFloat(e.Buffer, e.BytesRecorded);
                lock (recorded)
                {
                    recorded.AddRange(chunk);
                }
                AudioLevelChanged?.Invoke(VoiceCaptureService.ComputeRmsPcm16(e.Buffer, e.BytesRecorded));
            };

            StatusChanged?.Invoke($"Đang ghi mẫu giọng chủ trong {durationSeconds} giây — hãy nói rõ: \"Lim ơi, đây là giọng nói của tôi\"…");
            mic.StartRecording();
            await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(durationSeconds, 2, 10)), ct);
            mic.StopRecording();

            float[] samples;
            lock (recorded)
            {
                samples = [.. recorded];
            }

            if (samples.Length < SampleRate)
            {
                return (false, "Âm thanh thu được quá ngắn. Vui lòng thử lại.");
            }

            float[]? embedding;
            string heardText;
            lock (_gate)
            {
                embedding = ExtractSpeakerEmbeddingUnsafe(samples);
                heardText = TranscribeUnsafe(samples);
            }

            if (embedding is null || embedding.Length == 0)
            {
                return (false, "Không trích xuất được đặc trưng giọng nói. Hãy nói to, rõ hơn.");
            }

            _voiceprintStore.SaveEmbedding(embedding);
            StatusChanged?.Invoke("Đã đăng ký dấu vân tay giọng chủ thành công (3D-Speaker, mã hoá DPAPI).");
            return (true, string.IsNullOrWhiteSpace(heardText)
                ? $"Đã lưu dấu vân tay giọng chủ ({embedding.Length} chiều, mã hoá DPAPI)."
                : $"Đã lưu dấu vân tay giọng chủ ({embedding.Length} chiều). VietASR nghe được: \"{heardText}\".");
        }
        catch (OperationCanceledException)
        {
            return (false, "Đã huỷ đăng ký giọng chủ.");
        }
        catch (Exception ex)
        {
            return (false, $"Lỗi đăng ký giọng chủ: {ex.Message}");
        }
        finally
        {
            if (wasListening)
            {
                StartListening();
            }
        }
    }

    private void EnsureModelsLoadedUnsafe()
    {
        if (!_models.HasVietnameseSttModel || !_models.HasVadModel)
        {
            throw new InvalidOperationException("Chưa tải đủ VietASR Zipformer 68M và Silero VAD. Hãy bấm \"Tải mô hình giọng nói\" trước.");
        }

        if (_recognizer is null)
        {
            OfflineRecognizerConfig recCfg = new();
            recCfg.FeatConfig.SampleRate = SampleRate;
            recCfg.FeatConfig.FeatureDim = 80;
            recCfg.ModelConfig.NumThreads = Math.Clamp(Environment.ProcessorCount / 2, 2, 4);
            recCfg.ModelConfig.Debug = 0;
            recCfg.DecodingMethod = "greedy_search";

            if (string.Equals(RecognitionLanguage, "en", StringComparison.OrdinalIgnoreCase) && _models.HasEnglishSttModel)
            {
                recCfg.ModelConfig.Whisper.Encoder = _models.EnglishEncoderPath!;
                recCfg.ModelConfig.Whisper.Decoder = _models.EnglishDecoderPath!;
                recCfg.ModelConfig.Whisper.Language = "en";
                recCfg.ModelConfig.Whisper.Task = "transcribe";
                recCfg.ModelConfig.Tokens = _models.EnglishTokensPath!;
            }
            else
            {
                recCfg.ModelConfig.Transducer.Encoder = _models.EncoderPath!;
                recCfg.ModelConfig.Transducer.Decoder = _models.DecoderPath!;
                recCfg.ModelConfig.Transducer.Joiner = _models.JoinerPath!;
                recCfg.ModelConfig.Tokens = _models.TokensPath;
            }

            _recognizer = new OfflineRecognizer(recCfg);
        }

        if (_vad is null)
        {
            VadModelConfig vadCfg = new();
            vadCfg.SileroVad.Model = _models.SileroVadPath;
            vadCfg.SileroVad.Threshold = 0.25f;
            vadCfg.SileroVad.MinSilenceDuration = 0.55f;
            vadCfg.SileroVad.MinSpeechDuration = 0.12f;
            vadCfg.SileroVad.WindowSize = 512;
            vadCfg.SampleRate = SampleRate;
            vadCfg.NumThreads = 1;
            vadCfg.Debug = 0;
            _vad = new VoiceActivityDetector(vadCfg, 30.0f);
        }

        if (_speakerExtractor is null && _models.HasSpeakerModel)
        {
            SpeakerEmbeddingExtractorConfig spkCfg = new()
            {
                Model = _models.SpeakerModelPath,
                NumThreads = 2,
                Debug = 0
            };
            _speakerExtractor = new SpeakerEmbeddingExtractor(spkCfg);
        }
    }

    private void OnAudioData(object? sender, WaveInEventArgs e)
    {
        if (e.BytesRecorded <= 0)
        {
            return;
        }

        AudioLevelChanged?.Invoke(VoiceCaptureService.ComputeRmsPcm16(e.Buffer, e.BytesRecorded));
        float[] samples = Pcm16ToFloat(e.Buffer, e.BytesRecorded);

        List<float[]> completedSegments = [];
        lock (_gate)
        {
            if (_vad is null || !IsListening)
            {
                return;
            }

            _vad.AcceptWaveform(samples);
            bool isSpeechNow = _vad.IsSpeechDetected();
            if (!_wasSpeechDetected && isSpeechNow)
            {
                _pendingPreRoll = _preRollRing.ToArray();
            }
            _wasSpeechDetected = isSpeechNow;

            if (!isSpeechNow)
            {
                foreach (float s in samples)
                {
                    _preRollRing.Enqueue(s);
                }
                while (_preRollRing.Count > PreRollSamples)
                {
                    _preRollRing.Dequeue();
                }
            }

            while (!_vad.IsEmpty())
            {
                SpeechSegment seg = _vad.Front();
                _vad.Pop();
                if (seg.Samples is { Length: > 0 })
                {
                    float[] combined = PrependPreRoll(_pendingPreRoll, seg.Samples);
                    _pendingPreRoll = null;
                    completedSegments.Add(combined);
                }
            }
        }

        foreach (float[] segSamples in completedSegments)
        {
            ProcessSpeechSegment(segSamples);
        }
    }

    private void ProcessSpeechSegment(float[] segSamples)
    {
        string text;
        float[]? embedding = null;

        lock (_gate)
        {
            if (_recognizer is null || !IsListening)
            {
                return;
            }

            text = TranscribeUnsafe(segSamples);
            if (!string.IsNullOrWhiteSpace(text) && RequireOwnerVoiceprint && _voiceprintStore.IsEnrolled && _speakerExtractor is not null)
            {
                embedding = ExtractSpeakerEmbeddingUnsafe(segSamples);
            }
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        PartialTranscriptChanged?.Invoke($"Vừa nghe: \"{text}\"");

        bool awaitingFollowUp = DateTimeOffset.UtcNow <= _awaitingCommandUntil;
        WakeWordMatch wake = _wakeDetector.Match(text);
        if (!wake.Matched && !awaitingFollowUp)
        {
            return;
        }

        double? sim = null;
        bool speakerOk = true;
        if (RequireOwnerVoiceprint && _voiceprintStore.IsEnrolled)
        {
            // Fail-closed: require verified owner embedding whenever owner voiceprint enforcement is active
            if (_speakerExtractor is null)
            {
                StatusChanged?.Invoke("Từ chối lệnh giọng nói: thiếu mô hình nhận diện giọng chủ (3D-Speaker CampPlus).");
                return;
            }

            if (embedding is not { Length: > 0 })
            {
                StatusChanged?.Invoke("Từ chối lệnh giọng nói: đoạn nói quá ngắn để xác thực giọng chủ.");
                return;
            }

            var (verified, score) = _voiceprintStore.Verify(embedding, SpeakerThreshold);
            sim = score;
            speakerOk = verified;
        }

        if (!speakerOk)
        {
            StatusChanged?.Invoke($"Bỏ qua vì không khớp giọng chủ (độ khớp {(sim ?? 0):P0} < {SpeakerThreshold:P0}).");
            return;
        }

        if (wake.Matched && string.IsNullOrWhiteSpace(wake.RemainderCommand))
        {
            _awaitingCommandUntil = DateTimeOffset.UtcNow.AddSeconds(8);
            StatusChanged?.Invoke($"Đã nghe thấy \"{WakePhrase}\"! Hãy nói câu lệnh của bạn (trong 8 giây)…");
            WakeWordTriggered?.Invoke();
            return;
        }

        _awaitingCommandUntil = DateTimeOffset.MinValue;
        string commandText = wake.Matched ? wake.RemainderCommand : text;
        CommandRecognized?.Invoke(new VoiceCommandEvent(text, commandText, sim, speakerOk));
    }

    private string TranscribeUnsafe(float[] samples)
    {
        if (_recognizer is null)
        {
            return string.Empty;
        }

        using OfflineStream stream = _recognizer.CreateStream();
        stream.AcceptWaveform(SampleRate, samples);
        _recognizer.Decode(stream);
        return stream.Result.Text?.Trim() ?? string.Empty;
    }

    private float[]? ExtractSpeakerEmbeddingUnsafe(float[] samples)
    {
        if (_speakerExtractor is null)
        {
            return null;
        }

        using OnlineStream stream = _speakerExtractor.CreateStream();
        stream.AcceptWaveform(SampleRate, samples);
        stream.InputFinished();
        return _speakerExtractor.IsReady(stream) ? _speakerExtractor.Compute(stream) : null;
    }

    public static float[] PrependPreRoll(float[]? preRoll, float[] segment)
    {
        if (preRoll is not { Length: > 0 })
        {
            return segment;
        }

        float[] result = new float[preRoll.Length + segment.Length];
        Array.Copy(preRoll, 0, result, 0, preRoll.Length);
        Array.Copy(segment, 0, result, preRoll.Length, segment.Length);
        return result;
    }

    public static float[] Pcm16ToFloat(byte[] buffer, int bytesRecorded)
    {
        int count = bytesRecorded / 2;
        float[] samples = new float[count];
        for (int i = 0; i < count; i++)
        {
            short s = (short)(buffer[i * 2] | (buffer[i * 2 + 1] << 8));
            samples[i] = s / 32768.0f;
        }
        return samples;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        StopListening();
        lock (_gate)
        {
            _vad?.Dispose();
            _recognizer?.Dispose();
            _speakerExtractor?.Dispose();
            _vad = null;
            _recognizer = null;
            _speakerExtractor = null;
        }
    }
}
