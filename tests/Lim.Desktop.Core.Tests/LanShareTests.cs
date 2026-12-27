using System.Net;
using Lim.Desktop.Tools.LanShare;
using Xunit;

namespace Lim.Desktop.Core.Tests;

public sealed class LanShareTests
{
    [Fact]
    public async Task EndToEndTlsTransfer_VerifiesSha256EnforcesPinAndAvoidsOverwrite()
    {
        string senderWs = Path.Combine(Path.GetTempPath(), $"lim-lan-send-{Guid.NewGuid():N}");
        string receiverWs = Path.Combine(Path.GetTempPath(), $"lim-lan-recv-{Guid.NewGuid():N}");
        Directory.CreateDirectory(senderWs);
        Directory.CreateDirectory(receiverWs);

        string sampleFile = Path.Combine(senderWs, "BaoCao_Quy4.txt");
        await File.WriteAllTextAsync(sampleFile, "Nội dung báo cáo quý 4 Fizibox Lim LAN Share!");

        try
        {
            using LimLanShareService receiver = new(receiverWs, "May-Nhan") { Pin = "246810" };
            using LimLanShareService sender = new(senderWs, "May-Gui");

            List<ReceivedLanFile> receivedEvents = [];
            receiver.FileReceived += rec => receivedEvents.Add(rec);
            receiver.ConfirmIncomingTransferAsync = _ => Task.FromResult(true);

            // Bind ephemeral port (0) with multicast disabled for isolated deterministic test
            receiver.Start(preferredPort: 0, enableMulticast: false);
            Assert.True(receiver.IsRunning);
            Assert.True(receiver.ListeningPort > 0);

            LanPeerInfo? peer = await sender.ProbePeerAsync("127.0.0.1", receiver.ListeningPort);
            Assert.NotNull(peer);
            Assert.Equal("May-Nhan", peer!.Alias);
            Assert.Equal(receiver.Fingerprint, peer.Fingerprint);
            Assert.True(peer.PinRequired);

            // Wrong PIN must be rejected
            var (wrongPinOk, _) = await sender.SendFilesAsync(peer, [sampleFile], pin: "000000");
            Assert.False(wrongPinOk);

            // Correct PIN succeeds, verifies SHA-256, and writes NTFS Mark-of-the-Web Zone.Identifier
            var (ok1, _) = await sender.SendFilesAsync(peer, [sampleFile], pin: "246810");
            Assert.True(ok1);
            Assert.Single(receivedEvents);
            Assert.Equal("Nội dung báo cáo quý 4 Fizibox Lim LAN Share!", await File.ReadAllTextAsync(receivedEvents[0].FilePath));
            string zoneText = await File.ReadAllTextAsync(receivedEvents[0].FilePath + ":Zone.Identifier");
            Assert.Contains("ZoneId=3", zoneText);

            // Sending same filename again must NOT overwrite
            var (ok2, _) = await sender.SendFilesAsync(peer, [sampleFile], pin: "246810");
            Assert.True(ok2);
            Assert.Equal(2, receivedEvents.Count);
            Assert.NotEqual(receivedEvents[0].FilePath, receivedEvents[1].FilePath);
            Assert.EndsWith("BaoCao_Quy4 (2).txt", receivedEvents[1].FilePath);

            // User rejection returns failure
            receiver.ConfirmIncomingTransferAsync = _ => Task.FromResult(false);
            var (rejectedOk, _) = await sender.SendFilesAsync(peer, [sampleFile], pin: "246810");
            Assert.False(rejectedOk);
        }
        finally
        {
            if (Directory.Exists(senderWs)) Directory.Delete(senderWs, recursive: true);
            if (Directory.Exists(receiverWs)) Directory.Delete(receiverWs, recursive: true);
        }
    }

    [Theory]
    [InlineData(@"..\..\Windows\System32\evil.exe", "evil.exe")]
    [InlineData("CON.txt", "_CON.txt")]
    [InlineData("hoadon\u202Efdp.exe", "hoadonfdp.exe")]
    [InlineData("bao cao 2026.pdf", "bao cao 2026.pdf")]
    public void SanitizeFileName_PreventsTraversalReservedNamesAndBidiSpoofing(string input, string expected)
    {
        Assert.Equal(expected, LimLanShareService.SanitizeFileName(input));
        Assert.True(LimLanShareService.SanitizeFileName(new string('a', 300) + ".pdf").Length <= 255);
        Assert.DoesNotContain('\u202E', LimLanShareService.SanitizeAlias("KeToan\u202EAdmin"));
    }

    [Fact]
    public async Task SecurityGuards_EnforcePinLockoutConcurrentDialog429AndHandshakeTimeout()
    {
        string senderWs = Path.Combine(Path.GetTempPath(), $"lim-lan-sec-s-{Guid.NewGuid():N}");
        string receiverWs = Path.Combine(Path.GetTempPath(), $"lim-lan-sec-r-{Guid.NewGuid():N}");
        Directory.CreateDirectory(senderWs);
        Directory.CreateDirectory(receiverWs);
        string sampleFile = Path.Combine(senderWs, "macro.docm");
        await File.WriteAllTextAsync(sampleFile, "test");

        try
        {
            using LimLanShareService receiver = new(receiverWs, "May-BaoMat")
            {
                Pin = "987654",
                HandshakeAndHeaderTimeout = TimeSpan.FromMilliseconds(500)
            };
            using LimLanShareService sender = new(senderWs, "May-Gui");

            // Hold confirmation open so a second concurrent /prepare returns 429
            TaskCompletionSource<bool> holdConfirm = new(TaskCreationOptions.RunContinuationsAsynchronously);
            bool sawDangerousFlag = false;
            receiver.ConfirmIncomingTransferAsync = req =>
            {
                sawDangerousFlag = req.HasDangerousExtensions;
                return holdConfirm.Task;
            };

            receiver.Start(preferredPort: 0, enableMulticast: false);
            LanPeerInfo? peer = await sender.ProbePeerAsync("127.0.0.1", receiver.ListeningPort);
            Assert.NotNull(peer);

            // 1) Concurrent /prepare while first is awaiting confirmation → 429
            Task<(bool Succeeded, string Message)> firstSend = sender.SendFilesAsync(peer!, [sampleFile], pin: "987654");
            await Task.Delay(250);
            var (secondOk, secondMsg) = await sender.SendFilesAsync(peer!, [sampleFile], pin: "987654");
            Assert.False(secondOk);
            Assert.Contains("bận", secondMsg, StringComparison.OrdinalIgnoreCase);
            holdConfirm.TrySetResult(false);
            await firstSend;
            Assert.True(sawDangerousFlag);

            // 2) 5 consecutive wrong PIN attempts → IP locked out (429 even with correct PIN afterward)
            for (int i = 0; i < LimLanShareService.MaxPinFailuresPerIp; i++)
            {
                var (badOk, _) = await sender.SendFilesAsync(peer!, [sampleFile], pin: "111111");
                Assert.False(badOk);
            }
            var (lockedOk, lockedMsg) = await sender.SendFilesAsync(peer!, [sampleFile], pin: "987654");
            Assert.False(lockedOk);
            Assert.Contains("tạm khóa", lockedMsg, StringComparison.OrdinalIgnoreCase);

            // 3) Slowloris idle TCP connection without TLS handshake is dropped promptly by HandshakeAndHeaderTimeout
            using System.Net.Sockets.TcpClient idleTcp = new();
            await idleTcp.ConnectAsync("127.0.0.1", receiver.ListeningPort);
            byte[] probeBuf = new byte[1];
            int n = await idleTcp.GetStream().ReadAsync(probeBuf).AsTask().WaitAsync(TimeSpan.FromSeconds(4));
            Assert.Equal(0, n);
        }
        finally
        {
            if (Directory.Exists(senderWs)) Directory.Delete(senderWs, recursive: true);
            if (Directory.Exists(receiverWs)) Directory.Delete(receiverWs, recursive: true);
        }
    }

    [Theory]
    [InlineData("192.168.1.50", true)]
    [InlineData("10.0.0.8", true)]
    [InlineData("127.0.0.1", true)]
    [InlineData("8.8.8.8", false)]
    public void IsAllowedLanOrLoopback_AllowsOnlyPrivateLanAndLoopback(string ip, bool expected)
    {
        Assert.Equal(expected, LimLanShareService.IsAllowedLanOrLoopback(IPAddress.Parse(ip)));
    }
}
