using Lim.Desktop.Core.Security;
using Lim.Desktop.Voice;
using Xunit;

namespace Lim.Desktop.Core.Tests;

public sealed class VoiceAndProductivityTests : IDisposable
{
    private readonly string _tempRoot;

    public VoiceAndProductivityTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "LimDesktopVoiceTests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
    }

    [Fact]
    public void WakeWordDetector_MatchesVietnameseDiacriticsInsensitively()
    {
        WakeWordDetector detector = new("lim ơi");

        WakeWordMatch hit = detector.Match("Xin chào, LIM ƠI mở báo cáo tháng");
        Assert.True(hit.Matched);
        Assert.Equal("mo bao cao thang", hit.RemainderCommand);

        // Tightened phonetic variants (common unrelated names like "linh ơi", "lâm ơi" must NOT trigger wake-word)
        Assert.False(detector.Match("linh ơi hôm nay trời đẹp").Matched);
        Assert.True(detector.Match("liêm ơi").Matched);
        Assert.False(detector.Match("lâm ơi kiểm tra hệ thống").Matched);
        Assert.True(detector.Match("alo lim mở lịch họp").Matched);

        WakeWordMatch miss = detector.Match("Hôm nay trời đẹp quá");
        Assert.False(miss.Matched);
    }

    [Fact]
    public void VoiceprintStore_SavesEncryptedEmbeddingAndVerifiesCosineSimilarity()
    {
        DpapiSecretStore secrets = new(Path.Combine(_tempRoot, "voice.dpapi"));
        VoiceprintStore store = new(secrets);

        Assert.False(store.IsEnrolled);
        store.SaveEmbedding([1.0f, 0.5f, 0.2f, 0.1f]);
        Assert.True(store.IsEnrolled);

        var (okSame, simSame) = store.Verify([0.98f, 0.52f, 0.19f, 0.11f]);
        Assert.True(okSame);
        Assert.True(simSame > 0.99);

        var (okDiff, _) = store.Verify([-1.0f, 0.1f, -0.5f, 0.8f]);
        Assert.False(okDiff);
    }

    [Fact]
    public void VoiceCaptureService_ComputesPcm16RmsAccurately()
    {
        byte[] silence = new byte[320];
        Assert.Equal(0f, VoiceCaptureService.ComputeRmsPcm16(silence, silence.Length));

        byte[] loud = new byte[4];
        short sample = 16384; // 0.5 full scale
        loud[0] = (byte)(sample & 0xFF);
        loud[1] = (byte)((sample >> 8) & 0xFF);
        loud[2] = loud[0];
        loud[3] = loud[1];

        float rms = VoiceCaptureService.ComputeRmsPcm16(loud, loud.Length);
        Assert.InRange(rms, 0.49f, 0.51f);
    }

    [Fact]
    public void SherpaSpeechEngine_ConvertsPcm16ToNormalizedFloats()
    {
        byte[] pcm = new byte[4];
        short s0 = 16384;   // +0.5
        short s1 = -16384;  // -0.5
        pcm[0] = (byte)(s0 & 0xFF);
        pcm[1] = (byte)((s0 >> 8) & 0xFF);
        pcm[2] = (byte)(s1 & 0xFF);
        pcm[3] = (byte)((s1 >> 8) & 0xFF);

        float[] floats = SherpaSpeechEngine.Pcm16ToFloat(pcm, pcm.Length);
        Assert.Equal(2, floats.Length);
        Assert.InRange(floats[0], 0.49f, 0.51f);
        Assert.InRange(floats[1], -0.51f, -0.49f);
    }

    [Fact]
    public void TextToSpeechService_NormalizesWindowsPathsUnitsAndEnglishTerms()
    {
        string raw = "- **Đã lưu** 👍 tại `C:\\Users\\alice\\AppData\\Local\\LimDesktop\\workspace\\captures\\screen-20261226.png` (269KB) → mở [File Explorer](https://example.com) ✅";
        string spoken = TextToSpeechService.StripMarkdownForSpeech(raw);

        Assert.DoesNotContain(@"C:\Users", spoken);
        Assert.DoesNotContain("👍", spoken);
        Assert.DoesNotContain("✅", spoken);
        Assert.DoesNotContain("**", spoken);
        Assert.DoesNotContain("→", spoken);
        Assert.Contains("tệp ảnh trong thư mục ảnh chụp", spoken, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("269 ki lô bai", spoken);
        Assert.Contains("trình quản lý tệp", spoken);
    }

    [Fact]
    public void LiveMeetingCaptionService_ResamplesStereo48kToMono16k()
    {
        NAudio.Wave.WaveFormat srcFmt = NAudio.Wave.WaveFormat.CreateIeeeFloatWaveFormat(48000, 2);
        int frames = 4800; // 100ms at 48kHz stereo
        byte[] buf = new byte[frames * 2 * 4];
        float[] mono16k = LiveMeetingCaptionService.ConvertToMono16k(buf, buf.Length, srcFmt);

        Assert.InRange(mono16k.Length, 1500, 1700); // ~1600 samples for 100ms at 16kHz mono
    }

    [Fact]
    public void VoiceModelManager_ExtractZipSafely_RejectsZipSlip()
    {
        string evilZip = Path.Combine(_tempRoot, "evil-model.zip");
        using (System.IO.Compression.ZipArchive z = System.IO.Compression.ZipFile.Open(evilZip, System.IO.Compression.ZipArchiveMode.Create))
        {
            System.IO.Compression.ZipArchiveEntry e = z.CreateEntry("../escape.bin");
            using StreamWriter sw = new(e.Open());
            sw.Write("bad");
        }

        string dest = Path.Combine(_tempRoot, "models");
        Directory.CreateDirectory(dest);
        Assert.Throws<InvalidDataException>(() => VoiceModelManager.ExtractZipSafely(evilZip, dest));
    }

    [Fact]
    public void TextToSpeechService_StripsCjkEmojisListDotsAndExpandsVietnameseShorthand()
    {
        string sample = """
            Ok tao tạo danh sách việc hôm nay cho mày 📝Xong rồi mày ✅ Đây là danh sách hôm nay:
            📋 VIỆC HÔM NAY:
            1. 💼 Đi làm / kiếm tiền — ưu tiên số 1, tập trung 💪
            💡 Logic: kiếm tiền trước → lo肚子 sau → tình cảm cuối ngày处理 luôn 😏
            Hay set remind cho việc nào không (vd "nhắc tao ăn cơm lúc 12h")? 🚀
            """;

        string clean = TextToSpeechService.StripMarkdownForSpeech(sample);
        Assert.DoesNotContain("肚子", clean);
        Assert.DoesNotContain("处理", clean);
        Assert.DoesNotContain("📝", clean);
        Assert.DoesNotContain("→", clean);
        Assert.DoesNotContain("1.", clean);
        Assert.Contains("12 giờ", clean);
        Assert.Contains("ví dụ", clean);

        string timeSample = "Tôi sẽ nhắc bạn vào lúc 14:11 (một tiếng nữa) và đặt lịch (.ics) hoặc nhập .ics lúc 09:00.";
        string cleanTime = TextToSpeechService.StripMarkdownForSpeech(timeSample);
        Assert.Contains("14 giờ 11", cleanTime);
        Assert.Contains("09 giờ", cleanTime);
        Assert.Contains("tệp lịch", cleanTime);
        Assert.DoesNotContain("ics", cleanTime, StringComparison.OrdinalIgnoreCase);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch
        {
        }
    }
}
