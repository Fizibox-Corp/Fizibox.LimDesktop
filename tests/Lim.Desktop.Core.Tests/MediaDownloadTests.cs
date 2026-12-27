using Lim.Desktop.Tools.Catalog;
using Lim.Desktop.Tools.Media;
using Xunit;

namespace Lim.Desktop.Core.Tests;

public sealed class MediaDownloadTests
{
    [Theory]
    [InlineData("")]
    [InlineData("--exec=calc")]
    [InlineData("file:///C:/Windows/win.ini")]
    [InlineData(@"\\attacker\share\video.mp4")]
    [InlineData("javascript:alert(1)")]
    public void ValidateMediaUrl_RejectsUnsafeOrFlagInputs(string raw)
    {
        var (valid, _, _) = MediaDownloadService.ValidateMediaUrl(raw);
        Assert.False(valid);
    }

    [Theory]
    [InlineData("https://youtu.be/dQw4w9WgXcQ")]
    [InlineData("https://www.tiktok.com/@user/video/123456")]
    public void ValidateMediaUrl_AcceptsHttpsLinksAndPlacesSentinelBeforeUrl(string raw)
    {
        var (valid, normalized, _) = MediaDownloadService.ValidateMediaUrl(raw);
        Assert.True(valid);
        Assert.NotNull(normalized);

        IReadOnlyList<string> mp3Args = MediaDownloadService.BuildArguments(normalized!, MediaDownloadPreset.AudioMp3, @"C:\Temp", hasFfmpeg: true);
        int sentinelIdx = mp3Args.ToList().IndexOf("--");
        Assert.True(sentinelIdx >= 0);
        Assert.Equal(normalized, mp3Args[sentinelIdx + 1]);
        Assert.Contains("--audio-format", mp3Args);
        Assert.Contains("mp3", mp3Args);

        ToolDescriptor? desc = LimToolCatalog.Find("media.download");
        Assert.NotNull(desc);
        Assert.Equal(ToolPermissionLevel.Ask, desc!.DefaultPermission);
    }

    [Fact]
    public void ParseExpectedSha256_ExtractsMatchingHash()
    {
        string expected = new('a', 64);
        string sums = $"{new string('b', 64)}  yt-dlp_linux\n{expected}  yt-dlp.exe\n";
        Assert.Equal(expected, MediaDownloadService.ParseExpectedSha256(sums, "yt-dlp.exe"));
        Assert.Null(MediaDownloadService.ParseExpectedSha256(sums, "missing.exe"));
    }

    [Fact]
    public void BuildSrtContent_FormatsStandardSrtTimestampsAndCues()
    {
        List<SrtSubtitleCue> cues =
        [
            new(TimeSpan.FromMilliseconds(1500), TimeSpan.FromMilliseconds(4250), "Xin chào Fizibox"),
            new(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(9), "Phụ đề tiếng Việt tự động")
        ];

        string srt = MediaDownloadService.BuildSrtContent(cues);
        Assert.Contains("00:00:01,500 --> 00:00:04,250", srt);
        Assert.Contains("Xin chào Fizibox", srt);
        Assert.Contains("00:00:05,000 --> 00:00:09,000", srt);
    }

    [Theory]
    [InlineData("https://example.com/report.pdf", true)]
    [InlineData("https://cdn.example.com/archive/bundle.zip", true)]
    [InlineData("https://youtu.be/dQw4w9WgXcQ", false)]
    [InlineData("https://www.tiktok.com/@user/video/123456", false)]
    public void IsDirectFileUrl_DetectsDirectFilesOnly(string url, bool expected)
    {
        Assert.Equal(expected, MediaDownloadService.IsDirectFileUrl(url));
    }

    [Theory]
    [InlineData("https://youtu.be/abc", MediaDownloadPreset.BestMp4, "YouTube")]
    [InlineData("https://www.tiktok.com/@u/video/1", MediaDownloadPreset.BestMp4, "TikTok")]
    [InlineData("https://youtu.be/abc", MediaDownloadPreset.AudioMp3, "Audio")]
    [InlineData("https://example.com/doc.pdf", MediaDownloadPreset.BestMp4, "Files")]
    public void ResolveSourceSubfolder_RoutesByHostAndPreset(string url, MediaDownloadPreset preset, string expected)
    {
        Assert.Equal(expected, MediaDownloadService.ResolveSourceSubfolder(url, preset));
    }

    [Fact]
    public async Task DownloadArchiveStore_RecordsAndDetectsDuplicatesByUrlAndPreset()
    {
        string tempDb = Path.Combine(Path.GetTempPath(), $"lim-dl-archive-{Guid.NewGuid():N}.db");
        try
        {
            DownloadArchiveStore store = new(tempDb);
            await store.InitializeAsync();

            Assert.Null(await store.TryGetExistingFileAsync("https://youtu.be/abc", MediaDownloadPreset.BestMp4));

            await store.RecordDownloadedAsync("https://youtu.be/abc", MediaDownloadPreset.BestMp4, @"C:\Downloads\YouTube\abc.mp4");
            Assert.Equal(@"C:\Downloads\YouTube\abc.mp4", await store.TryGetExistingFileAsync("https://youtu.be/abc", MediaDownloadPreset.BestMp4));
            Assert.Null(await store.TryGetExistingFileAsync("https://youtu.be/abc", MediaDownloadPreset.AudioMp3));
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (File.Exists(tempDb)) File.Delete(tempDb);
        }
    }
}
