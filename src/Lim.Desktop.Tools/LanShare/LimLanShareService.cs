using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Web;

namespace Lim.Desktop.Tools.LanShare;

public sealed record LanPeerInfo(
    string Fingerprint,
    string Alias,
    string IpAddress,
    int Port,
    bool PinRequired,
    DateTimeOffset LastSeenUtc);

public sealed record LanFileMetadata(
    string FileId,
    string FileName,
    long SizeBytes,
    string Sha256);

public sealed record IncomingTransferRequest(
    string SenderAlias,
    string SenderIp,
    IReadOnlyList<LanFileMetadata> Files,
    long TotalBytes);

public sealed record ReceivedLanFile(
    string FilePath,
    string FileName,
    long SizeBytes,
    string SenderAlias,
    DateTimeOffset ReceivedAtUtc);

public sealed class LimLanShareService : IDisposable
{
    public const string DefaultMulticastAddress = "239.255.77.88";
    public const int DefaultPort = 53318;
    public const long MaxSingleFileBytes = 2L * 1024 * 1024 * 1024;   // 2 GB
    public const long MaxSessionTotalBytes = 5L * 1024 * 1024 * 1024; // 5 GB
    private const int MaxFilesPerSession = 200;
    private const int MaxJsonBodyBytes = 512 * 1024;

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private static readonly HashSet<string> ReservedWindowsNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    private readonly string _receivedRoot;
    private readonly X509Certificate2 _serverCert;
    private readonly ConcurrentDictionary<string, LanPeerInfo> _peers = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, ActiveReceiveSession> _sessions = new(StringComparer.Ordinal);
    private readonly object _stateLock = new();

    private TcpListener? _tcpListener;
    private UdpClient? _multicastUdp;
    private CancellationTokenSource? _runCts;
    private bool _disposed;

    public string Fingerprint { get; }
    public string Alias { get; set; }
    public string Pin { get; set; } = string.Empty;
    public int ListeningPort { get; private set; }
    public bool IsRunning { get; private set; }
    public string ReceivedDirectory => _receivedRoot;

    public Func<IncomingTransferRequest, Task<bool>>? ConfirmIncomingTransferAsync { get; set; }
    public event Action<LanPeerInfo>? PeerDiscovered;
    public event Action<ReceivedLanFile>? FileReceived;
    public event Action<string>? StatusChanged;

    public LimLanShareService(string workspaceRoot, string? alias = null)
    {
        _receivedRoot = Path.Combine(workspaceRoot, "received");
        Directory.CreateDirectory(_receivedRoot);
        Alias = string.IsNullOrWhiteSpace(alias) ? Environment.MachineName : alias.Trim();
        (_serverCert, Fingerprint) = CreateEphemeralTlsCertificate(Alias);
    }

    public IReadOnlyList<LanPeerInfo> GetDiscoveredPeers() =>
        _peers.Values
            .Where(p => (DateTimeOffset.UtcNow - p.LastSeenUtc).TotalMinutes < 10)
            .OrderBy(p => p.Alias, StringComparer.OrdinalIgnoreCase)
            .ToList();

    public void Start(int preferredPort = DefaultPort, bool enableMulticast = true)
    {
        lock (_stateLock)
        {
            if (IsRunning)
            {
                return;
            }

            _runCts = new CancellationTokenSource();
            CancellationToken ct = _runCts.Token;

            _tcpListener = StartTcpListenerWithFallback(preferredPort, out int boundPort);
            ListeningPort = boundPort;
            IsRunning = true;

            _ = Task.Run(() => AcceptLoopAsync(_tcpListener, ct), ct);

            if (enableMulticast)
            {
                StartMulticastDiscovery(ct);
            }

            StatusChanged?.Invoke($"Đang lắng nghe HTTPS LAN tại {GetPrimaryLocalIpv4()}:{ListeningPort}");
        }
    }

    public void Stop()
    {
        lock (_stateLock)
        {
            if (!IsRunning)
            {
                return;
            }

            IsRunning = false;
            try { _runCts?.Cancel(); } catch { }
            try { _tcpListener?.Stop(); } catch { }
            try { _multicastUdp?.Close(); } catch { }
            try { _multicastUdp?.Dispose(); } catch { }
            _tcpListener = null;
            _multicastUdp = null;
            _runCts?.Dispose();
            _runCts = null;
            _sessions.Clear();
            StatusChanged?.Invoke("Đã tắt chia sẻ LAN (đã đóng cổng mạng).");
        }
    }

    public async Task AnnouncePresenceAsync(CancellationToken ct = default)
    {
        if (!IsRunning)
        {
            return;
        }

        try
        {
            using UdpClient sender = new();
            sender.EnableBroadcast = true;
            MulticastAnnouncement msg = new(
                "lim-share-v1",
                Fingerprint,
                Alias,
                ListeningPort,
                !string.IsNullOrWhiteSpace(Pin),
                Announce: true);
            byte[] data = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(msg, JsonOpts));
            await sender.SendAsync(data, new IPEndPoint(IPAddress.Parse(DefaultMulticastAddress), DefaultPort), ct);
        }
        catch
        {
        }
    }

    public async Task<LanPeerInfo?> ProbePeerAsync(string ipAddress, int port = DefaultPort, CancellationToken ct = default)
    {
        if (!IPAddress.TryParse(ipAddress.Trim(), out IPAddress? parsedIp) || !IsAllowedLanOrLoopback(parsedIp))
        {
            throw new InvalidOperationException("Chỉ cho phép kết nối tới địa chỉ IP trong mạng LAN nội bộ.");
        }

        string? observedCertFingerprint = null;
        using HttpClient client = CreatePinnedHttpClient(expectedFingerprint: null, fp => observedCertFingerprint = fp);
        HelloPayload payload = new(Fingerprint, Alias, ListeningPort, !string.IsNullOrWhiteSpace(Pin));
        using StringContent content = new(JsonSerializer.Serialize(payload, JsonOpts), Encoding.UTF8, "application/json");
        using HttpResponseMessage resp = await client.PostAsync($"https://{parsedIp}:{port}/api/lim-share/v1/hello", content, ct);
        resp.EnsureSuccessStatusCode();

        string json = await resp.Content.ReadAsStringAsync(ct);
        HelloPayload? remote = JsonSerializer.Deserialize<HelloPayload>(json, JsonOpts);
        if (remote is null || string.IsNullOrWhiteSpace(observedCertFingerprint))
        {
            return null;
        }

        // Bind peer identity to the actual TLS certificate SHA-256 observed on the wire
        if (!string.Equals(remote.Fingerprint, observedCertFingerprint, StringComparison.OrdinalIgnoreCase))
        {
            throw new AuthenticationException("Chứng chỉ TLS của máy đích không khớp với mã định danh công bố.");
        }

        if (string.Equals(observedCertFingerprint, Fingerprint, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        LanPeerInfo peer = new(
            observedCertFingerprint,
            string.IsNullOrWhiteSpace(remote.Alias) ? parsedIp.ToString() : remote.Alias.Trim(),
            parsedIp.ToString(),
            port,
            remote.PinRequired,
            DateTimeOffset.UtcNow);

        _peers[peer.Fingerprint] = peer;
        PeerDiscovered?.Invoke(peer);
        return peer;
    }

    public async Task<(bool Succeeded, string Message)> SendFilesAsync(
        LanPeerInfo peer,
        IReadOnlyList<string> filePaths,
        string? pin = null,
        Action<string>? onProgress = null,
        CancellationToken ct = default)
    {
        if (filePaths.Count == 0)
        {
            return (false, "Chưa chọn tệp nào để gửi.");
        }

        if (!IPAddress.TryParse(peer.IpAddress, out IPAddress? peerIp) || !IsAllowedLanOrLoopback(peerIp))
        {
            return (false, "Địa chỉ IP đích không nằm trong mạng LAN hợp lệ.");
        }

        List<(string Path, LanFileMetadata Meta)> filesToSend = [];
        long totalBytes = 0;

        for (int i = 0; i < filePaths.Count; i++)
        {
            string fullPath = filePaths[i];
            if (!File.Exists(fullPath))
            {
                return (false, $"Không tìm thấy tệp: {fullPath}");
            }

            FileInfo fi = new(fullPath);
            if (fi.Length > MaxSingleFileBytes)
            {
                return (false, $"Tệp \"{fi.Name}\" vượt giới hạn tối đa {MaxSingleFileBytes / (1024L * 1024 * 1024)} GB.");
            }
            totalBytes += fi.Length;
            if (totalBytes > MaxSessionTotalBytes)
            {
                return (false, $"Tổng dung lượng gửi vượt giới hạn tối đa {MaxSessionTotalBytes / (1024L * 1024 * 1024)} GB.");
            }

            onProgress?.Invoke($"Đang tính SHA-256 ({i + 1}/{filePaths.Count}): {fi.Name}…");
            string sha256 = await ComputeFileSha256Async(fullPath, ct);
            filesToSend.Add((fullPath, new LanFileMetadata($"f{i + 1}", fi.Name, fi.Length, sha256)));
        }

        // Strictly pin TLS server certificate SHA-256 to peer.Fingerprint
        using HttpClient client = CreatePinnedHttpClient(expectedFingerprint: peer.Fingerprint, null);
        string baseUrl = $"https://{peer.IpAddress}:{peer.Port}";
        string pinQuery = string.IsNullOrWhiteSpace(pin) ? string.Empty : $"?pin={Uri.EscapeDataString(pin.Trim())}";

        PrepareRequest prepReq = new(
            new HelloPayload(Fingerprint, Alias, ListeningPort, !string.IsNullOrWhiteSpace(Pin)),
            filesToSend.Select(x => x.Meta).ToList());

        onProgress?.Invoke($"Đang chờ {peer.Alias} xác nhận nhận {filesToSend.Count} tệp…");
        using StringContent prepContent = new(JsonSerializer.Serialize(prepReq, JsonOpts), Encoding.UTF8, "application/json");
        using HttpResponseMessage prepResp = await client.PostAsync($"{baseUrl}/api/lim-share/v1/prepare{pinQuery}", prepContent, ct);

        if (prepResp.StatusCode == HttpStatusCode.Unauthorized)
        {
            return (false, "Mã PIN không đúng hoặc máy nhận yêu cầu mã PIN.");
        }
        if (prepResp.StatusCode == HttpStatusCode.Forbidden)
        {
            return (false, $"{peer.Alias} đã từ chối nhận tệp.");
        }
        if (!prepResp.IsSuccessStatusCode)
        {
            string err = await prepResp.Content.ReadAsStringAsync(ct);
            return (false, $"Máy nhận trả lỗi {(int)prepResp.StatusCode}: {err}");
        }

        string prepJson = await prepResp.Content.ReadAsStringAsync(ct);
        PrepareResponse? prepData = JsonSerializer.Deserialize<PrepareResponse>(prepJson, JsonOpts);
        if (prepData is null || string.IsNullOrWhiteSpace(prepData.SessionId) || prepData.FileTokens is null)
        {
            return (false, "Phản hồi khởi tạo phiên từ máy nhận không hợp lệ.");
        }

        int sent = 0;
        try
        {
            foreach (var (fullPath, meta) in filesToSend)
            {
                ct.ThrowIfCancellationRequested();
                if (!prepData.FileTokens.TryGetValue(meta.FileId, out string? token) || string.IsNullOrWhiteSpace(token))
                {
                    continue;
                }

                onProgress?.Invoke($"Đang gửi ({sent + 1}/{filesToSend.Count}): {meta.FileName}…");
                await using FileStream fs = new(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                using StreamContent streamContent = new(fs, 64 * 1024);
                streamContent.Headers.ContentLength = meta.SizeBytes;

                string uploadUrl = $"{baseUrl}/api/lim-share/v1/upload?sessionId={Uri.EscapeDataString(prepData.SessionId)}&fileId={Uri.EscapeDataString(meta.FileId)}&token={Uri.EscapeDataString(token)}";
                using HttpResponseMessage upResp = await client.PostAsync(uploadUrl, streamContent, ct);
                if (!upResp.IsSuccessStatusCode)
                {
                    string err = await upResp.Content.ReadAsStringAsync(ct);
                    return (false, $"Lỗi khi gửi \"{meta.FileName}\" ({(int)upResp.StatusCode}): {err}");
                }
                sent++;
            }

            return (true, $"Đã gửi thành công {sent} tệp tới {peer.Alias}.");
        }
        catch (OperationCanceledException)
        {
            try
            {
                await client.PostAsync($"{baseUrl}/api/lim-share/v1/cancel?sessionId={Uri.EscapeDataString(prepData.SessionId)}", null, CancellationToken.None);
            }
            catch
            {
            }
            return (false, "Đã hủy gửi tệp theo yêu cầu.");
        }
    }

    public static string SanitizeFileName(string rawFileName)
    {
        string nameOnly = Path.GetFileName(rawFileName.Replace('\\', '/'));
        if (string.IsNullOrWhiteSpace(nameOnly))
        {
            return $"received-{DateTime.UtcNow:yyyyMMdd-HHmmss}.bin";
        }

        char[] invalid = Path.GetInvalidFileNameChars();
        string cleaned = string.Concat(nameOnly.Select(c => invalid.Contains(c) || char.IsControl(c) ? '_' : c)).Trim(' ', '.');
        if (string.IsNullOrWhiteSpace(cleaned))
        {
            cleaned = $"received-{DateTime.UtcNow:yyyyMMdd-HHmmss}.bin";
        }

        string baseName = Path.GetFileNameWithoutExtension(cleaned);
        if (ReservedWindowsNames.Contains(baseName))
        {
            cleaned = "_" + cleaned;
        }

        return cleaned;
    }

    public static string ChooseUniqueFilePath(string targetDir, string sanitizedFileName)
    {
        string baseName = Path.GetFileNameWithoutExtension(sanitizedFileName);
        string ext = Path.GetExtension(sanitizedFileName);
        string candidate = Path.Combine(targetDir, sanitizedFileName);
        int counter = 2;
        while (File.Exists(candidate))
        {
            candidate = Path.Combine(targetDir, $"{baseName} ({counter}){ext}");
            counter++;
        }
        return candidate;
    }

    public static bool IsAllowedLanOrLoopback(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6)
        {
            ip = ip.MapToIPv4();
        }

        if (IPAddress.IsLoopback(ip))
        {
            return true;
        }

        byte[] b = ip.GetAddressBytes();
        if (ip.AddressFamily == AddressFamily.InterNetwork && b.Length == 4)
        {
            if (b[0] == 10) return true;
            if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) return true;
            if (b[0] == 192 && b[1] == 168) return true;
            if (b[0] == 169 && b[1] == 254) return true;
            return false;
        }

        if (ip.AddressFamily == AddressFamily.InterNetworkV6 && b.Length == 16)
        {
            return ip.IsIPv6LinkLocal || (b[0] & 0xFE) == 0xFC;
        }

        return false;
    }

    public static string GetPrimaryLocalIpv4()
    {
        try
        {
            foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up ||
                    ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                {
                    continue;
                }

                foreach (UnicastIPAddressInformation addr in ni.GetIPProperties().UnicastAddresses)
                {
                    if (addr.Address.AddressFamily == AddressFamily.InterNetwork &&
                        !IPAddress.IsLoopback(addr.Address) &&
                        IsAllowedLanOrLoopback(addr.Address))
                    {
                        return addr.Address.ToString();
                    }
                }
            }
        }
        catch
        {
        }
        return "127.0.0.1";
    }

    private static TcpListener StartTcpListenerWithFallback(int preferredPort, out int boundPort)
    {
        try
        {
            TcpListener listener = new(IPAddress.Any, preferredPort);
            listener.Start();
            boundPort = ((IPEndPoint)listener.LocalEndpoint).Port;
            return listener;
        }
        catch (SocketException)
        {
            TcpListener fallback = new(IPAddress.Any, 0);
            fallback.Start();
            boundPort = ((IPEndPoint)fallback.LocalEndpoint).Port;
            return fallback;
        }
    }

    private void StartMulticastDiscovery(CancellationToken ct)
    {
        try
        {
            UdpClient udp = new();
            udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            udp.Client.Bind(new IPEndPoint(IPAddress.Any, DefaultPort));
            udp.JoinMulticastGroup(IPAddress.Parse(DefaultMulticastAddress));
            _multicastUdp = udp;

            _ = Task.Run(() => MulticastListenLoopAsync(udp, ct), ct);
            _ = AnnouncePresenceAsync(ct);
        }
        catch
        {
            // Multicast may be blocked on some corporate networks; manual IP probe still works.
        }
    }

    private async Task MulticastListenLoopAsync(UdpClient udp, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                UdpReceiveResult result = await udp.ReceiveAsync(ct);
                if (!IsAllowedLanOrLoopback(result.RemoteEndPoint.Address))
                {
                    continue;
                }

                string text = Encoding.UTF8.GetString(result.Buffer);
                MulticastAnnouncement? msg = JsonSerializer.Deserialize<MulticastAnnouncement>(text, JsonOpts);
                if (msg is null ||
                    !string.Equals(msg.Magic, "lim-share-v1", StringComparison.Ordinal) ||
                    string.IsNullOrWhiteSpace(msg.Fingerprint) ||
                    string.Equals(msg.Fingerprint, Fingerprint, StringComparison.OrdinalIgnoreCase) ||
                    msg.Port is <= 0 or > 65535)
                {
                    continue;
                }

                LanPeerInfo peer = new(
                    msg.Fingerprint,
                    string.IsNullOrWhiteSpace(msg.Alias) ? result.RemoteEndPoint.Address.ToString() : msg.Alias.Trim(),
                    result.RemoteEndPoint.Address.ToString(),
                    msg.Port,
                    msg.PinRequired,
                    DateTimeOffset.UtcNow);

                _peers[peer.Fingerprint] = peer;
                PeerDiscovered?.Invoke(peer);

                if (msg.Announce)
                {
                    MulticastAnnouncement reply = new("lim-share-v1", Fingerprint, Alias, ListeningPort, !string.IsNullOrWhiteSpace(Pin), Announce: false);
                    byte[] replyBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(reply, JsonOpts));
                    await udp.SendAsync(replyBytes, new IPEndPoint(IPAddress.Parse(DefaultMulticastAddress), DefaultPort), ct);
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
            }
        }
    }

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                TcpClient client = await listener.AcceptTcpClientAsync(ct);
                _ = Task.Run(() => HandleClientAsync(client, ct), ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch
            {
            }
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        {
            IPAddress remoteIp = (client.Client.RemoteEndPoint as IPEndPoint)?.Address ?? IPAddress.None;
            if (!IsAllowedLanOrLoopback(remoteIp))
            {
                return;
            }

            client.ReceiveTimeout = 60_000;
            client.SendTimeout = 60_000;

            await using SslStream ssl = new(client.GetStream(), leaveInnerStreamOpen: false);
            try
            {
                await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                {
                    ServerCertificate = _serverCert,
                    ClientCertificateRequired = false,
                    EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                    CertificateRevocationCheckMode = X509RevocationMode.NoCheck
                }, ct);

                HttpHead? head = await ReadHttpHeaderAsync(ssl, ct);
                if (head is null)
                {
                    return;
                }

                string path = head.PathOnly;
                var query = HttpUtility.ParseQueryString(head.QueryString);

                if (head.Method.Equals("POST", StringComparison.OrdinalIgnoreCase) &&
                    path.Equals("/api/lim-share/v1/hello", StringComparison.OrdinalIgnoreCase))
                {
                    byte[] body = await ReadBoundedBodyAsync(ssl, head.Leftover, head.ContentLength, MaxJsonBodyBytes, ct);
                    HelloPayload? remote = JsonSerializer.Deserialize<HelloPayload>(body, JsonOpts);
                    if (remote is not null && !string.IsNullOrWhiteSpace(remote.Fingerprint) &&
                        !string.Equals(remote.Fingerprint, Fingerprint, StringComparison.OrdinalIgnoreCase))
                    {
                        LanPeerInfo peer = new(remote.Fingerprint, remote.Alias, remoteIp.ToString(), remote.Port > 0 ? remote.Port : DefaultPort, remote.PinRequired, DateTimeOffset.UtcNow);
                        _peers[peer.Fingerprint] = peer;
                        PeerDiscovered?.Invoke(peer);
                    }

                    HelloPayload mine = new(Fingerprint, Alias, ListeningPort, !string.IsNullOrWhiteSpace(Pin));
                    await WriteJsonResponseAsync(ssl, 200, "OK", mine, ct);
                    return;
                }

                if (head.Method.Equals("POST", StringComparison.OrdinalIgnoreCase) &&
                    path.Equals("/api/lim-share/v1/prepare", StringComparison.OrdinalIgnoreCase))
                {
                    await HandlePrepareAsync(ssl, head, query["pin"], remoteIp, ct);
                    return;
                }

                if (head.Method.Equals("POST", StringComparison.OrdinalIgnoreCase) &&
                    path.Equals("/api/lim-share/v1/upload", StringComparison.OrdinalIgnoreCase))
                {
                    await HandleUploadAsync(ssl, head, query["sessionId"], query["fileId"], query["token"], remoteIp, ct);
                    return;
                }

                if (head.Method.Equals("POST", StringComparison.OrdinalIgnoreCase) &&
                    path.Equals("/api/lim-share/v1/cancel", StringComparison.OrdinalIgnoreCase))
                {
                    string? sid = query["sessionId"];
                    if (!string.IsNullOrWhiteSpace(sid) && _sessions.TryRemove(sid, out ActiveReceiveSession? sess))
                    {
                        sess.CleanupPartFiles();
                    }
                    await WriteTextResponseAsync(ssl, 200, "OK", "canceled", ct);
                    return;
                }

                await WriteTextResponseAsync(ssl, 404, "Not Found", "not found", ct);
            }
            catch
            {
            }
        }
    }

    private async Task HandlePrepareAsync(SslStream ssl, HttpHead head, string? suppliedPin, IPAddress remoteIp, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(Pin))
        {
            byte[] expected = Encoding.UTF8.GetBytes(Pin.Trim());
            byte[] actual = Encoding.UTF8.GetBytes((suppliedPin ?? string.Empty).Trim());
            if (expected.Length != actual.Length || !CryptographicOperations.FixedTimeEquals(expected, actual))
            {
                await WriteTextResponseAsync(ssl, 401, "Unauthorized", "invalid pin", ct);
                return;
            }
        }

        byte[] body = await ReadBoundedBodyAsync(ssl, head.Leftover, head.ContentLength, MaxJsonBodyBytes, ct);
        PrepareRequest? req = JsonSerializer.Deserialize<PrepareRequest>(body, JsonOpts);
        if (req is null || req.Files is null || req.Files.Count == 0 || req.Files.Count > MaxFilesPerSession)
        {
            await WriteTextResponseAsync(ssl, 400, "Bad Request", "invalid file list", ct);
            return;
        }

        long totalBytes = 0;
        foreach (LanFileMetadata f in req.Files)
        {
            if (string.IsNullOrWhiteSpace(f.FileId) || f.SizeBytes < 0 || f.SizeBytes > MaxSingleFileBytes)
            {
                await WriteTextResponseAsync(ssl, 400, "Bad Request", "invalid file metadata or exceeds 2 GB", ct);
                return;
            }
            totalBytes += f.SizeBytes;
        }

        if (totalBytes > MaxSessionTotalBytes)
        {
            await WriteTextResponseAsync(ssl, 400, "Bad Request", "session exceeds 5 GB limit", ct);
            return;
        }

        string senderAlias = string.IsNullOrWhiteSpace(req.Sender?.Alias) ? remoteIp.ToString() : req.Sender.Alias.Trim();
        IncomingTransferRequest confirmReq = new(senderAlias, remoteIp.ToString(), req.Files, totalBytes);

        // Fail closed: require explicit user confirmation callback
        if (ConfirmIncomingTransferAsync is null)
        {
            await WriteTextResponseAsync(ssl, 403, "Forbidden", "receiver confirmation unavailable", ct);
            return;
        }

        bool accepted = await ConfirmIncomingTransferAsync(confirmReq);
        if (!accepted)
        {
            await WriteTextResponseAsync(ssl, 403, "Forbidden", "rejected by user", ct);
            return;
        }

        string sessionId = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        Dictionary<string, string> tokens = new(StringComparer.Ordinal);
        Dictionary<string, LanFileMetadata> metaMap = new(StringComparer.Ordinal);
        foreach (LanFileMetadata f in req.Files)
        {
            tokens[f.FileId] = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
            metaMap[f.FileId] = f;
        }

        _sessions[sessionId] = new ActiveReceiveSession(
            sessionId,
            remoteIp.ToString(),
            senderAlias,
            tokens,
            metaMap,
            DateTimeOffset.UtcNow.AddMinutes(10));

        await WriteJsonResponseAsync(ssl, 200, "OK", new PrepareResponse(sessionId, tokens), ct);
    }

    private async Task HandleUploadAsync(
        SslStream ssl,
        HttpHead head,
        string? sessionId,
        string? fileId,
        string? token,
        IPAddress remoteIp,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(sessionId) || string.IsNullOrWhiteSpace(fileId) || string.IsNullOrWhiteSpace(token))
        {
            await WriteTextResponseAsync(ssl, 400, "Bad Request", "missing parameters", ct);
            return;
        }

        if (!_sessions.TryGetValue(sessionId, out ActiveReceiveSession? session) ||
            DateTimeOffset.UtcNow > session.ExpiresAtUtc ||
            !string.Equals(session.RemoteIp, remoteIp.ToString(), StringComparison.Ordinal))
        {
            await WriteTextResponseAsync(ssl, 403, "Forbidden", "invalid session or source IP", ct);
            return;
        }

        if (!session.FileTokens.TryGetValue(fileId, out string? expectedToken) ||
            !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expectedToken), Encoding.UTF8.GetBytes(token)) ||
            !session.Files.TryGetValue(fileId, out LanFileMetadata? meta))
        {
            await WriteTextResponseAsync(ssl, 403, "Forbidden", "invalid file token", ct);
            return;
        }

        if (head.ContentLength < 0 || head.ContentLength > MaxSingleFileBytes || head.ContentLength != meta.SizeBytes)
        {
            await WriteTextResponseAsync(ssl, 400, "Bad Request", "content-length mismatch", ct);
            return;
        }

        string safeSenderDir = SanitizeFileName(session.SenderAlias);
        string targetDir = Path.Combine(_receivedRoot, safeSenderDir);
        Directory.CreateDirectory(targetDir);

        string safeFileName = SanitizeFileName(meta.FileName);
        string partPath = Path.Combine(targetDir, $".limrecv-{sessionId}-{SanitizeFileName(fileId)}.part");
        session.TrackPartFile(partPath);

        using IncrementalHash hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long received = 0;

        await using (FileStream fs = new(partPath, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            if (head.Leftover.Length > 0)
            {
                int take = (int)Math.Min(head.Leftover.Length, meta.SizeBytes);
                await fs.WriteAsync(head.Leftover.AsMemory(0, take), ct);
                hasher.AppendData(head.Leftover, 0, take);
                received += take;
            }

            byte[] buf = new byte[64 * 1024];
            while (received < meta.SizeBytes)
            {
                int toRead = (int)Math.Min(buf.Length, meta.SizeBytes - received);
                int n = await ssl.ReadAsync(buf.AsMemory(0, toRead), ct);
                if (n <= 0)
                {
                    break;
                }
                await fs.WriteAsync(buf.AsMemory(0, n), ct);
                hasher.AppendData(buf, 0, n);
                received += n;
            }
        }

        if (received != meta.SizeBytes)
        {
            if (File.Exists(partPath)) File.Delete(partPath);
            await WriteTextResponseAsync(ssl, 400, "Bad Request", "incomplete upload", ct);
            return;
        }

        string actualSha = Convert.ToHexString(hasher.GetHashAndReset()).ToLowerInvariant();
        if (!string.IsNullOrWhiteSpace(meta.Sha256) &&
            !string.Equals(actualSha, meta.Sha256.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            if (File.Exists(partPath)) File.Delete(partPath);
            await WriteTextResponseAsync(ssl, 422, "Unprocessable Entity", "sha256 mismatch", ct);
            return;
        }

        string finalPath = ChooseUniqueFilePath(targetDir, safeFileName);
        File.Move(partPath, finalPath, overwrite: false);
        session.FileTokens.TryRemove(fileId, out _);

        ReceivedLanFile record = new(finalPath, Path.GetFileName(finalPath), received, session.SenderAlias, DateTimeOffset.UtcNow);
        FileReceived?.Invoke(record);
        StatusChanged?.Invoke($"Đã nhận tệp từ {session.SenderAlias}: {record.FileName}");

        if (session.FileTokens.IsEmpty)
        {
            _sessions.TryRemove(sessionId, out _);
        }

        await WriteTextResponseAsync(ssl, 200, "OK", "ok", ct);
    }

    private static HttpClient CreatePinnedHttpClient(string? expectedFingerprint, Action<string>? onObservedFingerprint)
    {
        HttpClientHandler handler = new()
        {
            ServerCertificateCustomValidationCallback = (_, cert, _, _) =>
            {
                if (cert is null)
                {
                    return false;
                }

                string actualFp = Convert.ToHexString(SHA256.HashData(cert.GetRawCertData())).ToLowerInvariant();
                onObservedFingerprint?.Invoke(actualFp);
                if (string.IsNullOrWhiteSpace(expectedFingerprint))
                {
                    return true;
                }
                return string.Equals(actualFp, expectedFingerprint, StringComparison.OrdinalIgnoreCase);
            }
        };
        return new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(10) };
    }

    private static (X509Certificate2 Cert, string Fingerprint) CreateEphemeralTlsCertificate(string alias)
    {
        using ECDsa ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string safeCn = new string(alias.Where(c => char.IsLetterOrDigit(c) || c == '-' || c == '_').ToArray());
        if (string.IsNullOrWhiteSpace(safeCn))
        {
            safeCn = "FiziboxLim";
        }

        CertificateRequest req = new($"CN={safeCn}", ecdsa, HashAlgorithmName.SHA256);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, false));
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));

        using X509Certificate2 temp = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(30));
        // Re-import PFX so Windows SChannel can access the ephemeral private key cleanly
        byte[] pfx = temp.Export(X509ContentType.Pfx);
        X509Certificate2 usable = X509CertificateLoader.LoadPkcs12(pfx, null, X509KeyStorageFlags.UserKeySet | X509KeyStorageFlags.Exportable);
        string fp = Convert.ToHexString(SHA256.HashData(usable.RawData)).ToLowerInvariant();
        return (usable, fp);
    }

    private static async Task<string> ComputeFileSha256Async(string filePath, CancellationToken ct)
    {
        await using FileStream fs = new(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        byte[] hash = await SHA256.HashDataAsync(fs, ct);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static async Task<HttpHead?> ReadHttpHeaderAsync(Stream stream, CancellationToken ct)
    {
        using MemoryStream ms = new();
        byte[] buf = new byte[4096];
        int headerEnd = -1;

        while (ms.Length < 16384)
        {
            int n = await stream.ReadAsync(buf, ct);
            if (n <= 0)
            {
                return null;
            }
            ms.Write(buf, 0, n);
            byte[] arr = ms.ToArray();
            headerEnd = FindHeaderTerminator(arr);
            if (headerEnd >= 0)
            {
                string headerText = Encoding.ASCII.GetString(arr, 0, headerEnd);
                string[] lines = headerText.Split("\r\n", StringSplitOptions.None);
                if (lines.Length == 0) return null;
                string[] reqParts = lines[0].Split(' ');
                if (reqParts.Length < 2) return null;

                string method = reqParts[0];
                string rawTarget = reqParts[1];
                int qIdx = rawTarget.IndexOf('?');
                string pathOnly = qIdx >= 0 ? rawTarget[..qIdx] : rawTarget;
                string queryStr = qIdx >= 0 ? rawTarget[(qIdx + 1)..] : string.Empty;

                long contentLength = 0;
                for (int i = 1; i < lines.Length; i++)
                {
                    int colon = lines[i].IndexOf(':');
                    if (colon <= 0) continue;
                    string k = lines[i][..colon].Trim();
                    string v = lines[i][(colon + 1)..].Trim();
                    if (k.Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
                    {
                        _ = long.TryParse(v, out contentLength);
                    }
                }

                int bodyStart = headerEnd + 4;
                byte[] leftover = bodyStart < arr.Length ? arr[bodyStart..] : [];
                return new HttpHead(method, pathOnly, queryStr, contentLength, leftover);
            }
        }
        return null;
    }

    private static int FindHeaderTerminator(byte[] data)
    {
        for (int i = 0; i <= data.Length - 4; i++)
        {
            if (data[i] == '\r' && data[i + 1] == '\n' && data[i + 2] == '\r' && data[i + 3] == '\n')
            {
                return i;
            }
        }
        return -1;
    }

    private static async Task<byte[]> ReadBoundedBodyAsync(Stream stream, byte[] leftover, long contentLength, int maxBytes, CancellationToken ct)
    {
        if (contentLength < 0 || contentLength > maxBytes)
        {
            throw new InvalidOperationException("Request body exceeds limit.");
        }

        byte[] result = new byte[contentLength];
        int filled = 0;
        if (leftover.Length > 0)
        {
            int take = (int)Math.Min(leftover.Length, contentLength);
            Buffer.BlockCopy(leftover, 0, result, 0, take);
            filled += take;
        }

        while (filled < contentLength)
        {
            int n = await stream.ReadAsync(result.AsMemory(filled, (int)contentLength - filled), ct);
            if (n <= 0) break;
            filled += n;
        }

        return result;
    }

    private static Task WriteJsonResponseAsync<T>(Stream stream, int statusCode, string reason, T payload, CancellationToken ct)
    {
        byte[] body = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload, JsonOpts));
        return WriteRawResponseAsync(stream, statusCode, reason, "application/json; charset=utf-8", body, ct);
    }

    private static Task WriteTextResponseAsync(Stream stream, int statusCode, string reason, string text, CancellationToken ct)
    {
        byte[] body = Encoding.UTF8.GetBytes(text);
        return WriteRawResponseAsync(stream, statusCode, reason, "text/plain; charset=utf-8", body, ct);
    }

    private static async Task WriteRawResponseAsync(Stream stream, int statusCode, string reason, string contentType, byte[] body, CancellationToken ct)
    {
        string header = $"HTTP/1.1 {statusCode} {reason}\r\nContent-Type: {contentType}\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n";
        byte[] headerBytes = Encoding.ASCII.GetBytes(header);
        await stream.WriteAsync(headerBytes, ct);
        if (body.Length > 0)
        {
            await stream.WriteAsync(body, ct);
        }
        await stream.FlushAsync(ct);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
        _serverCert.Dispose();
    }

    private sealed record HttpHead(string Method, string PathOnly, string QueryString, long ContentLength, byte[] Leftover);
    private sealed record MulticastAnnouncement(string Magic, string Fingerprint, string Alias, int Port, bool PinRequired, bool Announce);
    private sealed record HelloPayload(string Fingerprint, string Alias, int Port, bool PinRequired);
    private sealed record PrepareRequest(HelloPayload Sender, List<LanFileMetadata> Files);
    private sealed record PrepareResponse(string SessionId, Dictionary<string, string> FileTokens);

    private sealed class ActiveReceiveSession
    {
        public string SessionId { get; }
        public string RemoteIp { get; }
        public string SenderAlias { get; }
        public ConcurrentDictionary<string, string> FileTokens { get; }
        public Dictionary<string, LanFileMetadata> Files { get; }
        public DateTimeOffset ExpiresAtUtc { get; }
        private readonly ConcurrentBag<string> _partFiles = [];

        public ActiveReceiveSession(
            string sessionId,
            string remoteIp,
            string senderAlias,
            Dictionary<string, string> tokens,
            Dictionary<string, LanFileMetadata> files,
            DateTimeOffset expiresAtUtc)
        {
            SessionId = sessionId;
            RemoteIp = remoteIp;
            SenderAlias = senderAlias;
            FileTokens = new ConcurrentDictionary<string, string>(tokens, StringComparer.Ordinal);
            Files = files;
            ExpiresAtUtc = expiresAtUtc;
        }

        public void TrackPartFile(string path) => _partFiles.Add(path);

        public void CleanupPartFiles()
        {
            foreach (string p in _partFiles)
            {
                try { if (File.Exists(p)) File.Delete(p); } catch { }
            }
        }
    }
}
