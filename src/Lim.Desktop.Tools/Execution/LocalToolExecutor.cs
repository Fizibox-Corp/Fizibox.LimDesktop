using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Lim.Desktop.Core.Storage;
using Lim.Desktop.Tools.Catalog;
using Lim.Desktop.Tools.ComputerUse;
using Lim.Desktop.Tools.Policy;
using Lim.Desktop.Tools.Sandbox;
using Lim.Desktop.Tools.Security;

namespace Lim.Desktop.Tools.Execution;

public sealed record ToolExecutionResult(bool Succeeded, string Output, string? Error = null);

public sealed record ToolExecutionContext(
    IReadOnlyDictionary<string, bool> EnabledRiskyTools,
    bool IsSessionLocked = false,
    nint OwnerHwnd = 0,
    Func<ToolDescriptor, string, Task<bool>>? ConfirmAsync = null);

public sealed class LocalToolExecutor
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShFileOpStruct
    {
        public nint hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        public int fAnyOperationsAborted;
        public nint hNameMappings;
        public string? lpszProgressTitle;
    }

    private const uint FoDelete = 3;
    private const ushort FofSilent = 0x0004;
    private const ushort FofNoConfirmation = 0x0010;
    private const ushort FofAllowUndo = 0x0040;

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref ShFileOpStruct fileOp);

    private readonly PathSandbox _sandbox;
    private readonly ToolPolicyEngine _policyEngine;
    private readonly ActiveToolRegistry _activeTools;
    private readonly IUserConsentVerifier _consentVerifier;
    private readonly ILocalAuditLogger _audit;
    private readonly DesktopAutomationEngine _desktop = new();

    public LocalToolExecutor(
        PathSandbox sandbox,
        ToolPolicyEngine policyEngine,
        ActiveToolRegistry activeTools,
        IUserConsentVerifier consentVerifier,
        ILocalAuditLogger audit)
    {
        _sandbox = sandbox;
        _policyEngine = policyEngine;
        _activeTools = activeTools;
        _consentVerifier = consentVerifier;
        _audit = audit;
    }

    public async Task<ToolExecutionResult> ExecuteAsync(
        string toolId,
        JsonElement arguments,
        ToolExecutionContext context,
        CancellationToken ct = default)
    {
        ToolPolicyDecision decision = _policyEngine.Evaluate(toolId, context.EnabledRiskyTools, context.IsSessionLocked);
        ToolDescriptor? descriptor = LimToolCatalog.Find(toolId);

        if (decision.Outcome == ToolDecisionOutcome.Denied || descriptor is null)
        {
            _audit.Record("tool", toolId, "denied", decision.Reason);
            return new ToolExecutionResult(false, string.Empty, decision.Reason);
        }

        if (decision.Outcome == ToolDecisionOutcome.RequireConfirmation)
        {
            if (context.ConfirmAsync is null)
            {
                _audit.Record("tool", toolId, "denied", "Thiếu bước xác nhận người dùng.");
                return new ToolExecutionResult(false, string.Empty, "Công cụ yêu cầu người dùng xác nhận trực tiếp.");
            }

            bool confirmed = await context.ConfirmAsync(descriptor, FormatArgumentsPreview(arguments));
            if (!confirmed)
            {
                _audit.Record("tool", toolId, "canceled", "Người dùng từ chối xác nhận.");
                return new ToolExecutionResult(false, string.Empty, "Người dùng đã từ chối thực thi công cụ.");
            }
        }
        else if (decision.Outcome == ToolDecisionOutcome.RequirePasskey)
        {
            ConsentVerificationResult consent = await _consentVerifier.VerifyAsync(
                context.OwnerHwnd,
                $"Lim Desktop yêu cầu xác thực Windows Hello để chạy: {descriptor.DisplayNameVi}",
                ct);

            if (!consent.Verified)
            {
                string msg = consent.ErrorMessage ?? "Xác thực Windows Hello không thành công.";
                _audit.Record("tool", toolId, "passkey_failed", msg);
                return new ToolExecutionResult(false, string.Empty, msg);
            }
        }

        using IDisposable runScope = _activeTools.Register(
            descriptor.Id,
            descriptor.AllowWhileLocked,
            descriptor.RequiresVisibleIndicator,
            ct,
            out CancellationTokenSource linkedCts);

        try
        {
            ToolExecutionResult result = descriptor.Id.ToLowerInvariant() switch
            {
                "file.read" => ExecuteFileRead(arguments),
                "file.write" => ExecuteFileWrite(arguments),
                "file.delete" => ExecuteFileDelete(arguments),
                "file.upload" => ExecuteFileUploadCheck(arguments),
                "shell.exec" => await ExecuteShellAsync(arguments, linkedCts.Token),
                "shell.python" => await ExecutePythonAsync(arguments, linkedCts.Token),
                "app.launch" => ExecuteAppLaunch(arguments),
                "network.ports" => ExecuteListListeningPorts(),
                "network.scan" => await ExecuteLocalNetworkScanAsync(arguments, linkedCts.Token),
                "system.resources" => ExecuteSystemResources(),
                "system.kill_process" => ExecuteKillProcess(arguments),
                "security.status" => await ExecuteSecurityStatusAsync(linkedCts.Token),
                "security.remediate" => await ExecuteSecurityRemediateAsync(arguments, linkedCts.Token),
                "device.screenshot" => await Task.Run(ExecuteScreenshot, linkedCts.Token),
                "computer.observe" => await Task.Run(() => ExecuteComputerObserve(arguments), linkedCts.Token),
                "computer.focus_window" => await Task.Run(() => ExecuteComputerFocus(arguments), linkedCts.Token),
                "computer.click" => await Task.Run(() => ExecuteComputerClick(arguments), linkedCts.Token),
                "computer.type" => await Task.Run(() => ExecuteComputerType(arguments), linkedCts.Token),
                "computer.hotkey" => await Task.Run(() => ExecuteComputerHotkey(arguments), linkedCts.Token),
                "computer.scroll" => await Task.Run(() => ExecuteComputerScroll(arguments), linkedCts.Token),
                _ => new ToolExecutionResult(false, string.Empty, $"Công cụ '{descriptor.Id}' được xử lý ở lớp giao diện/đa phương tiện.")
            };

            _audit.Record("tool", descriptor.Id, result.Succeeded ? "succeeded" : "failed", result.Error);
            return result;
        }
        catch (OperationCanceledException)
        {
            _audit.Record("tool", descriptor.Id, "canceled", "Đã dừng theo yêu cầu hoặc khoá màn hình.");
            return new ToolExecutionResult(false, string.Empty, "Tác vụ đã bị dừng.");
        }
        catch (Exception ex)
        {
            _audit.Record("tool", descriptor.Id, "error", ex.Message);
            return new ToolExecutionResult(false, string.Empty, ex.Message);
        }
    }

    private ToolExecutionResult ExecuteFileRead(JsonElement args)
    {
        string pathArg = ReadString(args, "path");
        if (string.IsNullOrWhiteSpace(pathArg))
        {
            pathArg = _sandbox.WorkspaceRoot;
        }

        SandboxCheckResult check = _sandbox.CheckPath(pathArg);
        if (!check.Allowed || check.NormalizedPath is null)
        {
            return new ToolExecutionResult(false, string.Empty, check.Reason);
        }

        string fullPath = check.NormalizedPath;
        if (Directory.Exists(fullPath))
        {
            StringBuilder sb = new();
            foreach (string dir in Directory.EnumerateDirectories(fullPath).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
            {
                sb.AppendLine($"[DIR] {Path.GetFileName(dir)}");
            }
            foreach (string file in Directory.EnumerateFiles(fullPath).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                FileInfo fi = new(file);
                sb.AppendLine($"{fi.Name}\t{fi.Length} B\t{fi.LastWriteTime:yyyy-MM-dd HH:mm}");
            }
            return new ToolExecutionResult(true, sb.ToString());
        }

        if (!File.Exists(fullPath))
        {
            return new ToolExecutionResult(false, string.Empty, "Tệp hoặc thư mục không tồn tại.");
        }

        const long maxBytes = 512 * 1024;
        if (new FileInfo(fullPath).Length > maxBytes)
        {
            return new ToolExecutionResult(false, string.Empty, "Tệp lớn hơn 512 KB — vui lòng đọc từng phần.");
        }

        return new ToolExecutionResult(true, File.ReadAllText(fullPath));
    }

    private ToolExecutionResult ExecuteFileWrite(JsonElement args)
    {
        string pathArg = ReadString(args, "path");
        string content = ReadString(args, "content");
        SandboxCheckResult check = _sandbox.CheckPath(pathArg);
        if (!check.Allowed || check.NormalizedPath is null)
        {
            return new ToolExecutionResult(false, string.Empty, check.Reason);
        }

        string fullPath = check.NormalizedPath;
        string? dir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        if (File.Exists(fullPath))
        {
            try
            {
                File.Copy(fullPath, fullPath + ".lim-bak", overwrite: true);
            }
            catch
            {
            }
        }

        File.WriteAllText(fullPath, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return new ToolExecutionResult(true, $"Đã ghi tệp: {fullPath}");
    }

    private ToolExecutionResult ExecuteFileDelete(JsonElement args)
    {
        string pathArg = ReadString(args, "path");
        SandboxCheckResult check = _sandbox.CheckPath(pathArg);
        if (!check.Allowed || check.NormalizedPath is null)
        {
            return new ToolExecutionResult(false, string.Empty, check.Reason);
        }

        string fullPath = check.NormalizedPath;
        if (!File.Exists(fullPath) && !Directory.Exists(fullPath))
        {
            return new ToolExecutionResult(false, string.Empty, "Không tìm thấy tệp hoặc thư mục cần xoá.");
        }

        ShFileOpStruct op = new()
        {
            wFunc = FoDelete,
            pFrom = fullPath + "\0\0",
            fFlags = FofSilent | FofNoConfirmation | FofAllowUndo
        };

        int rc = SHFileOperation(ref op);
        return rc == 0
            ? new ToolExecutionResult(true, $"Đã đưa vào Thùng rác: {fullPath}")
            : new ToolExecutionResult(false, string.Empty, $"SHFileOperation trả mã lỗi {rc}.");
    }

    private ToolExecutionResult ExecuteFileUploadCheck(JsonElement args)
    {
        string pathArg = ReadString(args, "path");
        long maxMb = ReadInt(args, "maxMb", 25);
        SandboxCheckResult check = _sandbox.CheckPath(pathArg);
        if (!check.Allowed || check.NormalizedPath is null)
        {
            return new ToolExecutionResult(false, string.Empty, check.Reason);
        }

        if (!File.Exists(check.NormalizedPath))
        {
            return new ToolExecutionResult(false, string.Empty, "Tệp không tồn tại.");
        }

        long len = new FileInfo(check.NormalizedPath).Length;
        if (len > maxMb * 1024L * 1024L)
        {
            return new ToolExecutionResult(false, string.Empty, $"Tệp vượt giới hạn {maxMb} MB.");
        }

        return new ToolExecutionResult(true, check.NormalizedPath);
    }

    private async Task<ToolExecutionResult> ExecuteShellAsync(JsonElement args, CancellationToken ct)
    {
        string command = ReadString(args, "command");
        if (string.IsNullOrWhiteSpace(command))
        {
            return new ToolExecutionResult(false, string.Empty, "Thiếu nội dung lệnh.");
        }

        bool usePowerShell = ReadBool(args, "powershell", false);
        int timeoutSec = Math.Clamp(ReadInt(args, "timeoutSec", 60), 5, 300);

        return await RunProcessAsync(
            fileName: usePowerShell ? "powershell.exe" : "cmd.exe",
            arguments: usePowerShell
                ? $"-NoProfile -NonInteractive -Command \"{command.Replace("\"", "\\\"")}\""
                : $"/c {command}",
            timeoutSec: timeoutSec,
            ct: ct);
    }

    private async Task<ToolExecutionResult> ExecutePythonAsync(JsonElement args, CancellationToken ct)
    {
        string code = ReadString(args, "code");
        if (string.IsNullOrWhiteSpace(code))
        {
            return new ToolExecutionResult(false, string.Empty, "Thiếu mã Python.");
        }

        int timeoutSec = Math.Clamp(ReadInt(args, "timeoutSec", 60), 5, 300);
        string scriptsDir = Path.Combine(_sandbox.WorkspaceRoot, "scripts");
        Directory.CreateDirectory(scriptsDir);

        string scriptPath = Path.Combine(scriptsDir, $"lim-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.py");
        await File.WriteAllTextAsync(scriptPath, code, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), ct);

        return await RunProcessAsync(
            fileName: "cmd.exe",
            arguments: $"/c set \"PYTHONIOENCODING=utf-8\" && (where python >nul 2>nul && python \"{scriptPath}\" || py -3 \"{scriptPath}\")",
            timeoutSec: timeoutSec,
            ct: ct);
    }

    private static ToolExecutionResult ExecuteAppLaunch(JsonElement args)
    {
        string rawTarget = ReadString(args, "target").Trim();
        if (string.IsNullOrWhiteSpace(rawTarget))
        {
            return new ToolExecutionResult(false, string.Empty, "Thiếu ứng dụng hoặc URL cần mở.");
        }

        string target = rawTarget.ToLowerInvariant() switch
        {
            "calculator" or "calc" or "máy tính" or "may tinh" => "calc.exe",
            "notepad" or "ghi chú" or "ghi chu" => "notepad.exe",
            "paint" or "mspaint" => "mspaint.exe",
            "explorer" or "file explorer" => "explorer.exe",
            "chrome" or "google chrome" => "chrome.exe",
            "edge" or "microsoft edge" => "msedge.exe",
            "cmd" or "command prompt" => "cmd.exe",
            _ => rawTarget
        };

        ProcessStartInfo psi = new(target) { UseShellExecute = true };
        Process.Start(psi);
        Thread.Sleep(600);
        return new ToolExecutionResult(true, $"Đã mở ứng dụng: {target}");
    }

    private static ToolExecutionResult ExecuteListListeningPorts()
    {
        IPEndPoint[] endpoints = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners();
        StringBuilder sb = new();
        sb.AppendLine("Địa chỉ\tCổng");
        foreach (IPEndPoint ep in endpoints.OrderBy(e => e.Port))
        {
            sb.AppendLine($"{ep.Address}\t{ep.Port}");
        }
        return new ToolExecutionResult(true, sb.ToString());
    }

    private static async Task<ToolExecutionResult> ExecuteLocalNetworkScanAsync(JsonElement args, CancellationToken ct)
    {
        string subnetPrefix = ReadString(args, "subnetPrefix");
        if (string.IsNullOrWhiteSpace(subnetPrefix))
        {
            IPAddress? localIpv4 = NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .SelectMany(n => n.GetIPProperties().UnicastAddresses)
                .Select(a => a.Address)
                .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);

            if (localIpv4 is null)
            {
                return new ToolExecutionResult(false, string.Empty, "Không tìm thấy địa chỉ IPv4 nội bộ.");
            }

            string[] parts = localIpv4.ToString().Split('.');
            subnetPrefix = $"{parts[0]}.{parts[1]}.{parts[2]}";
        }

        List<string> alive = [];
        using SemaphoreSlim throttler = new(32, 32);
        List<Task> tasks = [];

        for (int host = 1; host <= 254; host++)
        {
            string ip = $"{subnetPrefix}.{host}";
            tasks.Add(Task.Run(async () =>
            {
                await throttler.WaitAsync(ct);
                try
                {
                    using Ping ping = new();
                    PingReply reply = await ping.SendPingAsync(ip, 250);
                    if (reply.Status == IPStatus.Success)
                    {
                        lock (alive)
                        {
                            alive.Add($"{ip} ({reply.RoundtripTime} ms)");
                        }
                    }
                }
                catch
                {
                }
                finally
                {
                    throttler.Release();
                }
            }, ct));
        }

        await Task.WhenAll(tasks);
        alive.Sort(StringComparer.Ordinal);
        return new ToolExecutionResult(true, $"Phát hiện {alive.Count} thiết bị trong {subnetPrefix}.0/24:\n" + string.Join('\n', alive));
    }

    private static ToolExecutionResult ExecuteSystemResources()
    {
        StringBuilder sb = new();
        sb.AppendLine($"Máy: {Environment.MachineName} · CPU logic: {Environment.ProcessorCount}");

        foreach (DriveInfo drive in DriveInfo.GetDrives().Where(d => d.IsReady))
        {
            double freeGb = drive.AvailableFreeSpace / (1024.0 * 1024 * 1024);
            double totalGb = drive.TotalSize / (1024.0 * 1024 * 1024);
            sb.AppendLine($"Ổ {drive.Name}: còn {freeGb:F1} / {totalGb:F1} GB");
        }

        sb.AppendLine("\nTop 8 tiến trình theo bộ nhớ:");
        var topProcs = Process.GetProcesses()
            .Select(p =>
            {
                try
                {
                    return (Name: p.ProcessName, Pid: p.Id, MemMb: p.WorkingSet64 / (1024.0 * 1024.0));
                }
                catch
                {
                    return (Name: p.ProcessName, Pid: p.Id, MemMb: 0.0);
                }
                finally
                {
                    p.Dispose();
                }
            })
            .OrderByDescending(x => x.MemMb)
            .Take(8);

        foreach (var proc in topProcs)
        {
            sb.AppendLine($"  {proc.Name} (PID {proc.Pid}) — {proc.MemMb:F0} MB");
        }

        return new ToolExecutionResult(true, sb.ToString());
    }

    private static ToolExecutionResult ExecuteKillProcess(JsonElement args)
    {
        int pid = ReadInt(args, "pid", -1);
        if (pid <= 4 || pid == Environment.ProcessId)
        {
            return new ToolExecutionResult(false, string.Empty, "Không được phép đóng tiến trình hệ thống hoặc chính Lim Desktop.");
        }

        using Process p = Process.GetProcessById(pid);
        string name = p.ProcessName;
        p.Kill(entireProcessTree: true);
        return new ToolExecutionResult(true, $"Đã đóng tiến trình {name} (PID {pid}).");
    }

    private Task<ToolExecutionResult> ExecuteSecurityStatusAsync(CancellationToken ct)
    {
        const string ps = "Get-NetFirewallProfile | Select-Object Name,Enabled | Format-Table -AutoSize; " +
                          "Get-MpComputerStatus | Select-Object AntivirusEnabled,RealTimeProtectionEnabled | Format-List";
        return RunProcessAsync("powershell.exe", $"-NoProfile -NonInteractive -Command \"{ps}\"", 30, ct);
    }

    private Task<ToolExecutionResult> ExecuteSecurityRemediateAsync(JsonElement args, CancellationToken ct)
    {
        string action = ReadString(args, "action").ToLowerInvariant();
        string ps = action == "enable_firewall"
            ? "Set-NetFirewallProfile -Profile Domain,Public,Private -Enabled True"
            : "Start-MpScan -ScanType QuickScan";
        return RunProcessAsync("powershell.exe", $"-NoProfile -NonInteractive -Command \"{ps}\"", 120, ct);
    }

    private ToolExecutionResult ExecuteScreenshot()
    {
        string capturesDir = Path.Combine(_sandbox.WorkspaceRoot, "captures");
        Directory.CreateDirectory(capturesDir);
        string path = Path.Combine(capturesDir, $"screen-{DateTime.UtcNow:yyyyMMdd-HHmmss}.png");

        Rectangle bounds = System.Windows.Forms.Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1280, 720);
        using Bitmap bmp = new(bounds.Width, bounds.Height);
        using Graphics g = Graphics.FromImage(bmp);
        g.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size);
        bmp.Save(path, ImageFormat.Png);

        return new ToolExecutionResult(true, path);
    }

    private ToolExecutionResult ExecuteComputerObserve(JsonElement args)
    {
        bool annotate = ReadBool(args, "annotateScreenshot", false);
        string? outDir = annotate ? Path.Combine(_sandbox.WorkspaceRoot, "captures") : null;
        DesktopObservation obs = _desktop.Observe(outDir);
        return new ToolExecutionResult(true, _desktop.FormatObservationForAi(obs));
    }

    private ToolExecutionResult ExecuteComputerFocus(JsonElement args)
    {
        var (ok, msg) = _desktop.FocusWindow(ReadString(args, "title"));
        return new ToolExecutionResult(ok, ok ? msg : string.Empty, ok ? null : msg);
    }

    private ToolExecutionResult ExecuteComputerClick(JsonElement args)
    {
        int? id = args.TryGetProperty("elementId", out JsonElement idEl) && idEl.TryGetInt32(out int parsedId) ? parsedId : null;
        int? x = args.TryGetProperty("x", out JsonElement xEl) && xEl.TryGetInt32(out int parsedX) ? parsedX : null;
        int? y = args.TryGetProperty("y", out JsonElement yEl) && yEl.TryGetInt32(out int parsedY) ? parsedY : null;
        string btn = ReadString(args, "button");
        bool dbl = ReadBool(args, "doubleClick", false);
        var (ok, msg) = _desktop.Click(id, x, y, string.IsNullOrEmpty(btn) ? "left" : btn, dbl);
        return new ToolExecutionResult(ok, ok ? msg : string.Empty, ok ? null : msg);
    }

    private ToolExecutionResult ExecuteComputerType(JsonElement args)
    {
        var (ok, msg) = _desktop.TypeText(ReadString(args, "text"), ReadBool(args, "pressEnter", false));
        return new ToolExecutionResult(ok, ok ? msg : string.Empty, ok ? null : msg);
    }

    private ToolExecutionResult ExecuteComputerHotkey(JsonElement args)
    {
        int repeat = ReadInt(args, "repeat", 1);
        int delayMs = ReadInt(args, "delayMs", 300);
        var (ok, msg) = _desktop.PressHotkey(ReadString(args, "keys"), repeat, delayMs);
        return new ToolExecutionResult(ok, ok ? msg : string.Empty, ok ? null : msg);
    }

    private ToolExecutionResult ExecuteComputerScroll(JsonElement args)
    {
        int delta = ReadInt(args, "delta", -360);
        int repeat = ReadInt(args, "repeat", 1);
        int delayMs = ReadInt(args, "delayMs", 500);
        int? x = args.TryGetProperty("x", out JsonElement xEl) && xEl.TryGetInt32(out int parsedX) ? parsedX : null;
        int? y = args.TryGetProperty("y", out JsonElement yEl) && yEl.TryGetInt32(out int parsedY) ? parsedY : null;
        var (ok, msg) = _desktop.Scroll(delta, x, y, repeat, delayMs);
        return new ToolExecutionResult(ok, ok ? msg : string.Empty, ok ? null : msg);
    }

    private async Task<ToolExecutionResult> RunProcessAsync(string fileName, string arguments, int timeoutSec, CancellationToken ct)
    {
        string workDir = Path.Combine(_sandbox.WorkspaceRoot, "files");
        Directory.CreateDirectory(workDir);

        ProcessStartInfo psi = new()
        {
            FileName = fileName,
            Arguments = arguments,
            WorkingDirectory = workDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        using Process? proc = Process.Start(psi);
        if (proc is null)
        {
            return new ToolExecutionResult(false, string.Empty, $"Không khởi chạy được {fileName}.");
        }

        using CancellationTokenSource timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(timeoutSec));

        Task<string> stdOutTask = proc.StandardOutput.ReadToEndAsync(timeoutCts.Token);
        Task<string> stdErrTask = proc.StandardError.ReadToEndAsync(timeoutCts.Token);

        try
        {
            await proc.WaitForExitAsync(timeoutCts.Token);
        }
        catch (OperationCanceledException)
        {
            try
            {
                proc.Kill(entireProcessTree: true);
            }
            catch
            {
            }

            string reason = ct.IsCancellationRequested
                ? "Đã dừng tiến trình theo yêu cầu (Kill Switch / khoá màn hình)."
                : $"Lệnh vượt quá giới hạn {timeoutSec} giây và đã bị dừng.";
            return new ToolExecutionResult(false, string.Empty, reason);
        }

        string stdout = await stdOutTask;
        string stderr = await stdErrTask;
        string combined = string.IsNullOrWhiteSpace(stderr) ? stdout : $"{stdout}\n[stderr]\n{stderr}";
        return new ToolExecutionResult(proc.ExitCode == 0, $"[exit {proc.ExitCode}]\n{combined}");
    }

    private static string ReadString(JsonElement args, string key) =>
        args.ValueKind == JsonValueKind.Object && args.TryGetProperty(key, out JsonElement v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() ?? string.Empty
            : string.Empty;

    private static bool ReadBool(JsonElement args, string key, bool fallback) =>
        args.ValueKind == JsonValueKind.Object && args.TryGetProperty(key, out JsonElement v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? v.GetBoolean()
            : fallback;

    private static int ReadInt(JsonElement args, string key, int fallback) =>
        args.ValueKind == JsonValueKind.Object && args.TryGetProperty(key, out JsonElement v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int val)
            ? val
            : fallback;

    private static string FormatArgumentsPreview(JsonElement args)
    {
        string raw = args.ValueKind == JsonValueKind.Undefined ? "{}" : args.GetRawText();
        return raw.Length > 280 ? raw[..280] + "…" : raw;
    }
}
