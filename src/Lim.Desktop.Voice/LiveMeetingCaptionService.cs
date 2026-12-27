using System.Threading.Channels;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using SherpaOnnx;

namespace Lim.Desktop.Voice;

public sealed class LiveMeetingCaptionService : IDisposable
{
    private const int TargetSampleRate = 16000;

    private readonly VoiceModelManager _models;
    private readonly object _gate = new();
    private readonly object _recognizerGate = new();
    private readonly Channel<(long Gen, string Speaker, float[] Samples)> _decodeChannel =
        Channel.CreateBounded<(long, string, float[])>(new BoundedChannelOptions(32)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false
        });
    private readonly CancellationTokenSource _workerCts = new();
    private readonly Task _decodeWorker;

    private WasapiLoopbackCapture? _loopback;
    private WaveInEvent? _mic;
    private OfflineRecognizer? _recognizer;
    private VoiceActivityDetector? _loopbackVad;
    private VoiceActivityDetector? _micVad;
    private DateTimeOffset _lastLoopbackVoiceAt = DateTimeOffset.MinValue;
    private long _generation;
    private bool _disposed;

    public bool IsCapturing { get; private set; }

    public event Action<string, string>? SegmentTranscribed;
    public event Action<string>? StatusChanged;

    public LiveMeetingCaptionService(VoiceModelManager? models = null)
    {
        _models = models ?? new VoiceModelManager();
        _decodeWorker = Task.Run(() => DecodeLoopAsync(_workerCts.Token));
    }

    public void Start()
    {
        lock (_gate)
        {
            if (IsCapturing)
            {
                return;
            }

            if (!_models.HasVietnameseSttModel || !_models.HasVadModel)
            {
                throw new InvalidOperationException("Chưa cài đủ VietASR 68M và Silero VAD để nghe âm thanh họp.");
            }

            EnsureModelsLoadedUnsafe();
            _loopbackVad!.Clear();
            _micVad!.Clear();
            Interlocked.Increment(ref _generation);

            _loopback = new WasapiLoopbackCapture();
            _loopback.DataAvailable += OnLoopbackData;
            _loopback.StartRecording();

            try
            {
                _mic = new WaveInEvent
                {
                    WaveFormat = new WaveFormat(TargetSampleRate, 16, 1),
                    BufferMilliseconds = 64
                };
                _mic.DataAvailable += OnMicData;
                _mic.StartRecording();
            }
            catch
            {
                _mic?.Dispose();
                _mic = null;
            }

            IsCapturing = true;
            StatusChanged?.Invoke(_mic is not null
                ? Lim.Desktop.Core.Config.AppLanguage.T(
                    "Đang nghe 2 kênh: Audio máy (Đối phương) + Micro (Bạn · chống vọng)…",
                    "Listening 2 channels: System Audio (Other) + Mic (You · echo gated)…")
                : Lim.Desktop.Core.Config.AppLanguage.T(
                    "Đang nghe Audio máy (Đối phương) — không tìm thấy Micro.",
                    "Listening to System Audio (Other) — microphone not found."));
        }
    }

    public void Stop()
    {
        WasapiLoopbackCapture? loopback;
        WaveInEvent? mic;

        lock (_gate)
        {
            if (!IsCapturing)
            {
                return;
            }

            IsCapturing = false;
            Interlocked.Increment(ref _generation);
            loopback = _loopback;
            _loopback = null;
            mic = _mic;
            _mic = null;
            _loopbackVad?.Clear();
            _micVad?.Clear();
        }

        // Stop and Dispose audio devices OUTSIDE _gate to prevent deadlock with capture thread callbacks
        if (loopback is not null)
        {
            loopback.DataAvailable -= OnLoopbackData;
            try
            {
                loopback.StopRecording();
            }
            catch
            {
            }
            try
            {
                loopback.Dispose();
            }
            catch
            {
            }
        }

        if (mic is not null)
        {
            mic.DataAvailable -= OnMicData;
            try
            {
                mic.StopRecording();
            }
            catch
            {
            }
            try
            {
                mic.Dispose();
            }
            catch
            {
            }
        }

        StatusChanged?.Invoke(Lim.Desktop.Core.Config.AppLanguage.T("Đã dừng nghe họp.", "Stopped meeting captions."));
    }

    private void OnLoopbackData(object? sender, WaveInEventArgs e)
    {
        WasapiLoopbackCapture? loopback = _loopback;
        if (e.BytesRecorded <= 0 || loopback is null || !IsCapturing)
        {
            return;
        }

        float[] mono16k = ConvertToMono16k(e.Buffer, e.BytesRecorded, loopback.WaveFormat);
        if (mono16k.Length == 0)
        {
            return;
        }

        ProcessChannel(mono16k, isLoopback: true, speakerLabel: "Đối phương");
    }

    private void OnMicData(object? sender, WaveInEventArgs e)
    {
        if (e.BytesRecorded <= 0 || !IsCapturing)
        {
            return;
        }

        // Acoustic Echo Gate: ignore microphone echo while system loopback audio is actively speaking
        if (DateTimeOffset.UtcNow - _lastLoopbackVoiceAt < TimeSpan.FromMilliseconds(450))
        {
            return;
        }

        float[] mono16k = SherpaSpeechEngine.Pcm16ToFloat(e.Buffer, e.BytesRecorded);
        ProcessChannel(mono16k, isLoopback: false, speakerLabel: "Bạn");
    }

    private void ProcessChannel(float[] mono16k, bool isLoopback, string speakerLabel)
    {
        List<float[]> segments = [];
        lock (_gate)
        {
            VoiceActivityDetector? vad = isLoopback ? _loopbackVad : _micVad;
            if (vad is null || !IsCapturing)
            {
                return;
            }

            vad.AcceptWaveform(mono16k);
            if (isLoopback && vad.IsSpeechDetected())
            {
                _lastLoopbackVoiceAt = DateTimeOffset.UtcNow;
            }

            while (!vad.IsEmpty())
            {
                SpeechSegment seg = vad.Front();
                vad.Pop();
                if (seg.Samples is { Length: > 0 })
                {
                    segments.Add(seg.Samples);
                }
            }
        }

        if (segments.Count == 0)
        {
            return;
        }

        long gen = Interlocked.Read(ref _generation);
        foreach (float[] seg in segments)
        {
            _decodeChannel.Writer.TryWrite((gen, speakerLabel, seg));
        }
    }

    private async Task DecodeLoopAsync(CancellationToken ct)
    {
        try
        {
            await foreach ((long gen, string speaker, float[] samples) in _decodeChannel.Reader.ReadAllAsync(ct))
            {
                if (gen != Interlocked.Read(ref _generation) || !IsCapturing)
                {
                    continue;
                }

                string text;
                lock (_recognizerGate)
                {
                    if (_disposed || _recognizer is null || gen != Interlocked.Read(ref _generation) || !IsCapturing)
                    {
                        continue;
                    }

                    try
                    {
                        using OfflineStream stream = _recognizer.CreateStream();
                        stream.AcceptWaveform(TargetSampleRate, samples);
                        _recognizer.Decode(stream);
                        text = stream.Result.Text?.Trim() ?? string.Empty;
                    }
                    catch
                    {
                        continue;
                    }
                }

                // Re-check generation after decode so captions arriving after Stop() are never emitted
                if (gen == Interlocked.Read(ref _generation) && IsCapturing && !string.IsNullOrWhiteSpace(text))
                {
                    SegmentTranscribed?.Invoke(speaker, text);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    public static float[] ConvertToMono16k(byte[] buffer, int bytesRecorded, WaveFormat sourceFormat)
    {
        using MemoryStream ms = new(buffer, 0, bytesRecorded, writable: false);
        using RawSourceWaveStream raw = new(ms, sourceFormat);
        ISampleProvider provider = raw.ToSampleProvider();

        if (sourceFormat.Channels == 2)
        {
            provider = new StereoToMonoSampleProvider(provider);
        }
        else if (sourceFormat.Channels > 2)
        {
            provider = new MultiplexingSampleProvider([provider], 1);
        }

        if (sourceFormat.SampleRate != TargetSampleRate)
        {
            provider = new WdlResamplingSampleProvider(provider, TargetSampleRate);
        }

        List<float> output = [];
        float[] chunk = new float[2048];
        int read;
        while ((read = provider.Read(chunk, 0, chunk.Length)) > 0)
        {
            for (int i = 0; i < read; i++)
            {
                output.Add(chunk[i]);
            }
        }

        return [.. output];
    }

    private void EnsureModelsLoadedUnsafe()
    {
        if (_recognizer is null)
        {
            OfflineRecognizerConfig recCfg = new();
            recCfg.FeatConfig.SampleRate = TargetSampleRate;
            recCfg.FeatConfig.FeatureDim = 80;
            recCfg.ModelConfig.Transducer.Encoder = _models.EncoderPath!;
            recCfg.ModelConfig.Transducer.Decoder = _models.DecoderPath!;
            recCfg.ModelConfig.Transducer.Joiner = _models.JoinerPath!;
            recCfg.ModelConfig.Tokens = _models.TokensPath;
            recCfg.ModelConfig.NumThreads = Math.Clamp(Environment.ProcessorCount / 2, 2, 4);
            recCfg.ModelConfig.Debug = 0;
            recCfg.DecodingMethod = "greedy_search";
            _recognizer = new OfflineRecognizer(recCfg);
        }

        if (_loopbackVad is null)
        {
            VadModelConfig vadCfg = CreateVadConfig();
            _loopbackVad = new VoiceActivityDetector(vadCfg, 30.0f);
        }

        if (_micVad is null)
        {
            VadModelConfig vadCfg = CreateVadConfig();
            _micVad = new VoiceActivityDetector(vadCfg, 30.0f);
        }
    }

    private VadModelConfig CreateVadConfig()
    {
        VadModelConfig vadCfg = new();
        vadCfg.SileroVad.Model = _models.SileroVadPath;
        vadCfg.SileroVad.Threshold = 0.30f;
        vadCfg.SileroVad.MinSilenceDuration = 0.55f;
        vadCfg.SileroVad.MinSpeechDuration = 0.20f;
        vadCfg.SileroVad.WindowSize = 512;
        vadCfg.SampleRate = TargetSampleRate;
        vadCfg.NumThreads = 1;
        vadCfg.Debug = 0;
        return vadCfg;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Stop();
        _decodeChannel.Writer.TryComplete();
        _workerCts.Cancel();
        try
        {
            // Wait until the decode worker finishes completely before disposing native sherpa-onnx handles
            _decodeWorker.Wait();
        }
        catch
        {
        }
        _workerCts.Dispose();
        lock (_gate)
        {
            _loopbackVad?.Dispose();
            _micVad?.Dispose();
            _loopbackVad = null;
            _micVad = null;
        }
        lock (_recognizerGate)
        {
            _recognizer?.Dispose();
            _recognizer = null;
        }
    }
}
