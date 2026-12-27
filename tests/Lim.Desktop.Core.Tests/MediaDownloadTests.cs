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
}
