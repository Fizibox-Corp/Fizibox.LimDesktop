using NAudio.Wave;

namespace Lim.Desktop.Voice;

public sealed class VoiceCaptureService : IDisposable
{
    public const int SampleRateHz = 16000;
    private const float SpeechEnergyThreshold = 0.025f;
    private static readonly TimeSpan SilenceCutoff = TimeSpan.FromMilliseconds(900);

    private readonly object _gate = new();
    private WaveInEvent? _waveIn;
    private MemoryStream? _segmentBuffer;
    private bool _inSpeech;
    private DateTimeOffset _lastVoiceAt;

    public bool IsListening { get; private set; }

    public event Action<float>? AudioLevelChanged;
    public event Action<byte[]>? SpeechSegmentCaptured;

    public void Start()
    {
        lock (_gate)
        {
            if (IsListening)
            {
                return;
            }

            _segmentBuffer = new MemoryStream();
            _inSpeech = false;
            _waveIn = new WaveInEvent
            {
                WaveFormat = new WaveFormat(SampleRateHz, 16, 1),
                BufferMilliseconds = 100
            };
            _waveIn.DataAvailable += OnDataAvailable;
            _waveIn.StartRecording();
            IsListening = true;
        }
    }

    public void Stop()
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
                _waveIn.DataAvailable -= OnDataAvailable;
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

            _segmentBuffer?.Dispose();
            _segmentBuffer = null;
            _inSpeech = false;
        }
    }

    private void OnDataAvailable(object? sender, WaveInEventArgs e)
    {
        if (e.BytesRecorded <= 0)
        {
            return;
        }

        float rms = ComputeRmsPcm16(e.Buffer, e.BytesRecorded);
        AudioLevelChanged?.Invoke(rms);

        byte[]? completed = null;
        lock (_gate)
        {
            if (_segmentBuffer is null)
            {
                return;
            }

            DateTimeOffset now = DateTimeOffset.UtcNow;
            if (rms >= SpeechEnergyThreshold)
            {
                _inSpeech = true;
                _lastVoiceAt = now;
                _segmentBuffer.Write(e.Buffer, 0, e.BytesRecorded);
            }
            else if (_inSpeech)
            {
                _segmentBuffer.Write(e.Buffer, 0, e.BytesRecorded);
                if (now - _lastVoiceAt >= SilenceCutoff)
                {
                    completed = _segmentBuffer.ToArray();
                    _segmentBuffer.SetLength(0);
                    _inSpeech = false;
                }
            }
        }

        if (completed is { Length: > 0 })
        {
            SpeechSegmentCaptured?.Invoke(completed);
        }
    }

    public static float ComputeRmsPcm16(byte[] buffer, int bytesRecorded)
    {
        int samples = bytesRecorded / 2;
        if (samples <= 0)
        {
            return 0f;
        }

        double sumSq = 0;
        for (int i = 0; i + 1 < bytesRecorded; i += 2)
        {
            short s = (short)(buffer[i] | (buffer[i + 1] << 8));
            double norm = s / 32768.0;
            sumSq += norm * norm;
        }

        return (float)Math.Sqrt(sumSq / samples);
    }

    public void Dispose() => Stop();
}
