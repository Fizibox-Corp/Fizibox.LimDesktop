using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Lim.Desktop.Core.Config;
using Lim.Desktop.Core.Productivity;
using Lim.Desktop.Core.Storage;
using Lim.Desktop.Tools.Catalog;
using Lim.Desktop.Tools.ComputerUse;
using Lim.Desktop.Tools.Media;
using Lim.Desktop.Tools.Policy;
using Lim.Desktop.Tools.Sandbox;
using Lim.Desktop.Tools.Security;

namespace Lim.Desktop.Tools.Execution;

public sealed record ToolExecutionResult(bool Succeeded, string Output, string? Error = null);

public sealed record ToolExecutionContext(
    IReadOnlyDictionary<string, bool> EnabledRiskyTools,
    bool IsSessionLocked = false,
    nint OwnerHwnd = 0,
    Func<ToolDescriptor, string, Task<bool>>? ConfirmAsync = null,
    bool AllowAutoComputerUse = false,
    ComputerUseMode ComputerUseMode = ComputerUseMode.Ask,
    Action<int, int, int, int, string>? HighlightTarget = null);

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
    private const ushort FofNoErrorUi = 0x0400;
    private const ushort FofWantNukeWarning = 0x4000;

    private static readonly Dictionary<string, string> AllowedAppAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["calculator"] = "calc.exe",
        ["calc"] = "calc.exe",
        ["calc.exe"] = "calc.exe",
        ["máy tính"] = "calc.exe",
        ["may tinh"] = "calc.exe",
        ["notepad"] = "notepad.exe",
        ["notepad.exe"] = "notepad.exe",
        ["ghi chú"] = "notepad.exe",
        ["ghi chu"] = "notepad.exe",
        ["paint"] = "mspaint.exe",
        ["mspaint"] = "mspaint.exe",
        ["mspaint.exe"] = "mspaint.exe",
        ["explorer"] = "explorer.exe",
        ["explorer.exe"] = "explorer.exe",
        ["file explorer"] = "explorer.exe",
        ["snippingtool"] = "snippingtool.exe",
        ["chrome"] = "chrome.exe",
        ["google chrome"] = "chrome.exe",
        ["edge"] = "msedge.exe",
        ["microsoft edge"] = "msedge.exe",
        ["msedge"] = "msedge.exe",
        ["firefox"] = "firefox.exe",
        ["word"] = "winword.exe",
        ["winword"] = "winword.exe",
        ["excel"] = "excel.exe",
        ["powerpoint"] = "powerpnt.exe",
        ["powerpnt"] = "powerpnt.exe"
    };

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref ShFileOpStruct fileOp);

    private readonly PathSandbox _sandbox;
    private readonly ToolPolicyEngine _policyEngine;
    private readonly ActiveToolRegistry _activeTools;
    private readonly IUserConsentVerifier _consentVerifier;
    private readonly ILocalAuditLogger _audit;
    private readonly Func<bool>? _isSessionLockedProvider;
    private readonly SqliteProductivityStore? _productivityStore;
    private readonly DesktopAutomationEngine _desktop = new();

    public LocalToolExecutor(
        PathSandbox sandbox,
        ToolPolicyEngine policyEngine,
        ActiveToolRegistry activeTools,
        IUserConsentVerifier consentVerifier,
        ILocalAuditLogger audit,
        Func<bool>? isSessionLockedProvider = null,
        SqliteProductivityStore? productivityStore = null)
    {
        _sandbox = sandbox;
        _policyEngine = policyEngine;
        _activeTools = activeTools;
        _consentVerifier = consentVerifier;
        _audit = audit;
        _isSessionLockedProvider = isSessionLockedProvider;
        _productivityStore = productivityStore;
    }

    public async Task<ToolExecutionResult> ExecuteAsync(
        string toolId,
        JsonElement arguments,
        ToolExecutionContext context,
        CancellationToken ct = default)
    {
        if (HasDuplicateObjectKeys(arguments))
        {
            _audit.Record("tool", toolId, "denied", "Từ chối tham số JSON có khóa trùng lặp.");
            return new ToolExecutionResult(false, string.Empty, "Tham số JSON chứa khóa trùng lặp không hợp lệ.");
        }

        bool isLocked = context.IsSessionLocked || (_isSessionLockedProvider?.Invoke() == true);
        ToolPolicyDecision decision = _policyEngine.Evaluate(toolId, context.EnabledRiskyTools, isLocked);
        ToolDescriptor? descriptor = LimToolCatalog.Find(toolId);
        string auditArgs = BuildAuditArgsSummary(toolId, arguments);

        if (decision.Outcome == ToolDecisionOutcome.Denied || descriptor is null)
        {
            _audit.Record("tool", toolId, "denied", $"{decision.Reason} | args={auditArgs}");
            return new ToolExecutionResult(false, string.Empty, decision.Reason);
        }

        // Pre-flight argument validation (N1, N2, N5) BEFORE confirmation/Hello
        if (TryValidateBeforeConsent(descriptor, arguments, out string? preflightError, out bool forceAsk))
        {
            _audit.Record("tool", toolId, "denied", $"{preflightError} | args={auditArgs}");
            return new ToolExecutionResult(false, string.Empty, preflightError);
        }

        ToolDecisionOutcome effectiveOutcome = forceAsk && decision.Outcome == ToolDecisionOutcome.AllowAuto
            ? ToolDecisionOutcome.RequireConfirmation
            : decision.Outcome;

        bool isComputerInputTool = descriptor.Id.Equals("computer.click", StringComparison.OrdinalIgnoreCase)
            || descriptor.Id.Equals("computer.type", StringComparison.OrdinalIgnoreCase)
            || descriptor.Id.Equals("computer.hotkey", StringComparison.OrdinalIgnoreCase);

        bool isDryOrGuide = context.ComputerUseMode is ComputerUseMode.DryRun or ComputerUseMode.Guide;
        if (isDryOrGuide && (isComputerInputTool || descriptor.Id.Equals("computer.scroll", StringComparison.OrdinalIgnoreCase)))
        {
            ToolExecutionResult simResult = ExecuteComputerDryOrGuide(descriptor.Id, arguments, context);
            _audit.Record("tool", descriptor.Id, context.ComputerUseMode == ComputerUseMode.Guide ? "guide" : "dry_run", $"{simResult.Output} | args={auditArgs}");
            return simResult;
        }

        // Opt-in Auto Computer Use: keep computer.hotkey at Ask (prevents Win+R / shell escape),
        // and fall back to Ask whenever the foreground window is a shell, Run dialog, UAC, or elevated/password prompt.
        bool autoModeRequested = context.AllowAutoComputerUse || context.ComputerUseMode == ComputerUseMode.Auto;
        bool isAutoEligibleComputerTool = descriptor.Id.Equals("computer.click", StringComparison.OrdinalIgnoreCase)
            || descriptor.Id.Equals("computer.type", StringComparison.OrdinalIgnoreCase);
        if (effectiveOutcome == ToolDecisionOutcome.RequireConfirmation &&
            isAutoEligibleComputerTool &&
            autoModeRequested &&
            !_policyEngine.IsRiskyLockedByEnterprisePolicy() &&
            !_desktop.IsSensitiveForegroundWindow(out _))
        {
            effectiveOutcome = ToolDecisionOutcome.AllowAuto;
        }

        string detailedPreview = BuildDetailedPreview(descriptor, arguments);

        if (effectiveOutcome == ToolDecisionOutcome.RequireConfirmation)
        {
            if (context.ConfirmAsync is null)
            {
                _audit.Record("tool", toolId, "denied", $"Thiếu bước xác nhận người dùng. | args={auditArgs}");
                return new ToolExecutionResult(false, string.Empty, "Công cụ yêu cầu người dùng xác nhận trực tiếp.");
            }

            bool confirmed = await context.ConfirmAsync(descriptor, detailedPreview);
            if (!confirmed)
            {
                _audit.Record("tool", toolId, "canceled", $"Người dùng từ chối xác nhận. | args={auditArgs}");
                return new ToolExecutionResult(false, string.Empty, "Người dùng đã từ chối thực thi công cụ.");
            }
        }
        else if (effectiveOutcome == ToolDecisionOutcome.RequirePasskey)
        {
            if (context.ConfirmAsync is not null)
            {
                bool reviewed = await context.ConfirmAsync(descriptor, detailedPreview);
                if (!reviewed)
                {
                    _audit.Record("tool", toolId, "canceled", $"Người dùng từ chối trước bước Windows Hello. | args={auditArgs}");
                    return new ToolExecutionResult(false, string.Empty, "Người dùng đã hủy trước khi xác thực Windows Hello.");
                }
            }

            ConsentVerificationResult consent = await _consentVerifier.VerifyAsync(
                context.OwnerHwnd,
                $"Fizibox Lim Desktop xác thực Windows Hello cho [{descriptor.DisplayNameVi}]:\n{detailedPreview}",
                ct);

            if (!consent.Verified)
            {
                string msg = consent.ErrorMessage ?? "Xác thực Windows Hello không thành công.";
                _audit.Record("tool", toolId, "passkey_failed", $"{msg} | args={auditArgs}");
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
                "computer.type" => await Task.Run(() => ExecuteComputerType(arguments, linkedCts.Token), linkedCts.Token),
                "computer.hotkey" => await Task.Run(() => ExecuteComputerHotkey(arguments, linkedCts.Token), linkedCts.Token),
                "computer.scroll" => await Task.Run(() => ExecuteComputerScroll(arguments, linkedCts.Token), linkedCts.Token),
                "todo.list" => await ExecuteTodoListAsync(arguments, linkedCts.Token),
                "todo.add" => await ExecuteTodoAddAsync(arguments, linkedCts.Token),
                "todo.complete" => await ExecuteTodoCompleteAsync(arguments, linkedCts.Token),
                "calendar.today" => await ExecuteCalendarUpcomingAsync(arguments, linkedCts.Token),
                "media.download" => await ExecuteMediaDownloadAsync(arguments, linkedCts.Token),
                "docs.search" => await ExecuteDocsSearchAsync(arguments, linkedCts.Token),
                _ => new ToolExecutionResult(false, string.Empty, $"Công cụ '{descriptor.Id}' được xử lý ở lớp giao diện/đa phương tiện.")
            };

            string exitInfo = ExtractExitCodeTag(result.Output);
            _audit.Record(
                "tool",
                descriptor.Id,
                result.Succeeded ? "succeeded" : "failed",
                $"{(result.Error ?? "ok")}{exitInfo} | args={auditArgs}");
            return result;
        }
        catch (OperationCanceledException)
        {
            _audit.Record("tool", descriptor.Id, "canceled", $"Đã dừng theo yêu cầu hoặc khoá màn hình. | args={auditArgs}");
            return new ToolExecutionResult(false, string.Empty, "Tác vụ đã bị dừng.");
        }
        catch (Exception ex)
        {
            _audit.Record("tool", descriptor.Id, "error", $"{ex.Message} | args={auditArgs}");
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
        using FileStream fs = new(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        SandboxCheckResult handleCheck = _sandbox.ValidateOpenedFileHandle(fs.SafeFileHandle);
        if (!handleCheck.Allowed)
        {
            return new ToolExecutionResult(false, string.Empty, handleCheck.Reason ?? "Handle tệp nằm ngoài phạm vi cho phép.");
        }

        if (fs.Length > maxBytes)
        {
            return new ToolExecutionResult(false, string.Empty, "Tệp lớn hơn 512 KB — vui lòng đọc từng phần.");
        }

        using StreamReader reader = new(fs, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return new ToolExecutionResult(true, reader.ReadToEnd());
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

        bool existedBefore = File.Exists(fullPath);
        if (existedBefore)
        {
            using FileStream existingCheck = new(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            SandboxCheckResult existingHandle = _sandbox.ValidateOpenedFileHandle(existingCheck.SafeFileHandle);
            if (!existingHandle.Allowed)
            {
                return new ToolExecutionResult(false, string.Empty, existingHandle.Reason ?? "Handle tệp đích nằm ngoài phạm vi cho phép.");
            }

            try
            {
                File.Copy(fullPath, fullPath + ".lim-bak", overwrite: true);
            }
            catch
            {
            }
        }

        // Open without truncating first so a swapped junction/target outside sandbox is never truncated before handle check
        bool writeRejected = false;
        string? writeRejectReason = null;
        using (FileStream writeStream = new(fullPath, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None))
        {
            SandboxCheckResult writeHandle = _sandbox.ValidateOpenedFileHandle(writeStream.SafeFileHandle);
            if (!writeHandle.Allowed)
            {
                writeRejected = true;
                writeRejectReason = writeHandle.Reason ?? "Handle tệp ghi nằm ngoài phạm vi cho phép.";
            }
            else
            {
                writeStream.SetLength(0);
                byte[] payloadBytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(content);
                writeStream.Write(payloadBytes, 0, payloadBytes.Length);
                writeStream.Flush();
            }
        }

        if (writeRejected)
        {
            if (!existedBefore)
            {
                try
                {
                    File.Delete(fullPath);
                }
                catch
                {
                }
            }

            return new ToolExecutionResult(false, string.Empty, writeRejectReason);
        }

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
        if (_sandbox.IsAllowedRoot(fullPath))
        {
            return new ToolExecutionResult(false, string.Empty, "Không được phép xoá thư mục gốc đã cấp phép.");
        }

        if (!File.Exists(fullPath) && !Directory.Exists(fullPath))
        {
            return new ToolExecutionResult(false, string.Empty, "Không tìm thấy tệp hoặc thư mục cần xoá.");
        }

        if (File.Exists(fullPath))
        {
            using FileStream delCheck = new(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            SandboxCheckResult delHandle = _sandbox.ValidateOpenedFileHandle(delCheck.SafeFileHandle);
            if (!delHandle.Allowed)
            {
                return new ToolExecutionResult(false, string.Empty, delHandle.Reason ?? "Handle tệp cần xoá nằm ngoài phạm vi cho phép.");
            }
        }

        ShFileOpStruct op = new()
        {
            wFunc = FoDelete,
            pFrom = fullPath + "\0\0",
            // FOF_WANTNUKEWARNING ensures Windows refuses silent permanent deletion if Recycle Bin cannot accept it
            fFlags = FofSilent | FofNoConfirmation | FofAllowUndo | FofNoErrorUi | FofWantNukeWarning
        };

        int rc = SHFileOperation(ref op);
        if (rc != 0 || op.fAnyOperationsAborted != 0)
        {
            return new ToolExecutionResult(false, string.Empty, $"Không thể đưa vào Thùng rác (mã {rc}, aborted={op.fAnyOperationsAborted}). Đã hủy để tránh xoá vĩnh viễn.");
        }

        return new ToolExecutionResult(true, $"Đã đưa vào Thùng rác: {fullPath}");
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

        using FileStream uploadFs = new(check.NormalizedPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        SandboxCheckResult uploadHandle = _sandbox.ValidateOpenedFileHandle(uploadFs.SafeFileHandle);
        if (!uploadHandle.Allowed)
        {
            return new ToolExecutionResult(false, string.Empty, uploadHandle.Reason ?? "Handle tệp tải lên nằm ngoài phạm vi cho phép.");
        }

        long len = uploadFs.Length;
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

    public static (bool Allowed, string? ResolvedTarget, string? RejectionReason) ValidateAppLaunchTarget(string rawTarget)
    {
        string trimmed = (rawTarget ?? string.Empty).Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            return (false, null, "Thiếu ứng dụng hoặc URL cần mở.");
        }

        // Explicitly route shells to shell.exec policy
        string lower = trimmed.ToLowerInvariant();
        if (lower is "cmd" or "cmd.exe" or "command prompt" or "powershell" or "powershell.exe" or "pwsh" or "pwsh.exe" or "wt" or "wt.exe" or "terminal" or "windows terminal")
        {
            return (false, null, "Không cho phép mở shell (cmd/PowerShell/Terminal) qua app.launch — hãy dùng công cụ shell.exec (yêu cầu Windows Hello & tuân thủ GPO).");
        }

        // Reject UNC paths and Windows device paths
        if (trimmed.StartsWith(@"\\", StringComparison.Ordinal) || trimmed.StartsWith("//", StringComparison.Ordinal))
        {
            return (false, null, "Không cho phép mở đường dẫn mạng UNC qua app.launch.");
        }

        // Allow fixed allowlist of safe desktop app aliases
        if (AllowedAppAliases.TryGetValue(trimmed, out string? safeExe))
        {
            return (true, safeExe, null);
        }

        // Allow only http:// or https:// web URLs
        if (Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? uri))
        {
            if (uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase) ||
                uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase))
            {
                return (true, uri.AbsoluteUri, null);
            }

            return (false, null, $"Giao thức '{uri.Scheme}:' không được phép trong app.launch (chỉ chấp nhận http/https hoặc bí danh ứng dụng an toàn).");
        }

        return (false, null, $"'{trimmed}' không nằm trong danh sách ứng dụng an toàn của app.launch (không cho phép chạy tệp script/đường dẫn tùy ý).");
    }

    private static ToolExecutionResult ExecuteAppLaunch(JsonElement args)
    {
        string rawTarget = ReadString(args, "target").Trim();
        var (allowed, resolvedTarget, reason) = ValidateAppLaunchTarget(rawTarget);
        if (!allowed || string.IsNullOrEmpty(resolvedTarget))
        {
            return new ToolExecutionResult(false, string.Empty, reason ?? "Mục tiêu không hợp lệ.");
        }

        ProcessStartInfo psi = new(resolvedTarget) { UseShellExecute = true };
        Process.Start(psi);
        Thread.Sleep(600);
        return new ToolExecutionResult(true, $"Đã mở: {resolvedTarget}");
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
        HashSet<string> localSubnets = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Select(a => a.Address)
            .Where(a => a.AddressFamily == AddressFamily.InterNetwork)
            .Select(a =>
            {
                byte[] b = a.GetAddressBytes();
                return $"{b[0]}.{b[1]}.{b[2]}";
            })
            .ToHashSet(StringComparer.Ordinal);

        if (localSubnets.Count == 0)
        {
            return new ToolExecutionResult(false, string.Empty, "Không tìm thấy card mạng IPv4 nội bộ đang hoạt động.");
        }

        string subnetPrefix = ReadString(args, "subnetPrefix").Trim();
        if (string.IsNullOrWhiteSpace(subnetPrefix))
        {
            subnetPrefix = localSubnets.First();
        }
        else if (!localSubnets.Contains(subnetPrefix))
        {
            return new ToolExecutionResult(
                false,
                string.Empty,
                $"Dải mạng '{subnetPrefix}.0/24' không thuộc bất kỳ card mạng cục bộ nào (chỉ cho phép: {string.Join(", ", localSubnets.Select(s => s + ".0/24"))}).");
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

    private ToolExecutionResult ExecuteComputerDryOrGuide(string toolId, JsonElement args, ToolExecutionContext context)
    {
        string modeTag = context.ComputerUseMode == ComputerUseMode.Guide ? "Hướng dẫn (Guide)" : "Chạy thử (Dry-run)";
        if (toolId.Equals("computer.click", StringComparison.OrdinalIgnoreCase))
        {
            if (args.TryGetProperty("elementId", out JsonElement idEl) && idEl.ValueKind == JsonValueKind.Number && idEl.TryGetInt32(out int id) &&
                _desktop.TryGetElementBounds(id, out Rectangle bounds, out string desc))
            {
                context.HighlightTarget?.Invoke(bounds.X, bounds.Y, bounds.Width, bounds.Height, $"{modeTag}: Bấm vào {desc}");
                return new ToolExecutionResult(true, $"[{modeTag}] Đã đánh dấu vị trí {desc} trên màn hình — không tự bấm chuột.");
            }

            int x = ReadInt(args, "x", 0);
            int y = ReadInt(args, "y", 0);
            context.HighlightTarget?.Invoke(Math.Max(0, x - 36), Math.Max(0, y - 24), 72, 48, $"{modeTag}: Bấm tại ({x}, {y})");
            return new ToolExecutionResult(true, $"[{modeTag}] Đã đánh dấu vị trí ({x}, {y}) trên màn hình — không tự bấm chuột.");
        }

        if (toolId.Equals("computer.type", StringComparison.OrdinalIgnoreCase))
        {
            string text = ReadString(args, "text");
            return new ToolExecutionResult(true, $"[{modeTag}] Sẽ gõ nội dung ({text.Length} ký tự): \"{text}\" — chưa gõ thật.");
        }

        if (toolId.Equals("computer.hotkey", StringComparison.OrdinalIgnoreCase))
        {
            string keys = ReadString(args, "keys");
            return new ToolExecutionResult(true, $"[{modeTag}] Sẽ nhấn tổ hợp phím '{keys}' — chưa gửi phím thật.");
        }

        int delta = ReadInt(args, "delta", -360);
        return new ToolExecutionResult(true, $"[{modeTag}] Sẽ cuộn chuột (delta={delta}) — chưa cuộn thật.");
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

    private ToolExecutionResult ExecuteComputerType(JsonElement args, CancellationToken ct)
    {
        var (ok, msg) = _desktop.TypeText(ReadString(args, "text"), ReadBool(args, "pressEnter", false), ct);
        return new ToolExecutionResult(ok, ok ? msg : string.Empty, ok ? null : msg);
    }

    private ToolExecutionResult ExecuteComputerHotkey(JsonElement args, CancellationToken ct)
    {
        int repeat = ReadInt(args, "repeat", 1);
        int delayMs = ReadInt(args, "delayMs", 300);
        var (ok, msg) = _desktop.PressHotkey(ReadString(args, "keys"), repeat, delayMs, ct);
        return new ToolExecutionResult(ok, ok ? msg : string.Empty, ok ? null : msg);
    }

    private async Task<ToolExecutionResult> ExecuteTodoListAsync(JsonElement args, CancellationToken ct)
    {
        if (_productivityStore is null)
        {
            return new ToolExecutionResult(false, string.Empty, "Kho việc cần làm chưa được khởi tạo.");
        }

        bool includeCompleted = ReadBool(args, "includeCompleted", false);
        IReadOnlyList<TodoTaskItem> tasks = await _productivityStore.ListTasksAsync(includeCompleted, ct);
        if (tasks.Count == 0)
        {
            return new ToolExecutionResult(true, "Hiện chưa có việc cần làm hay nhắc hẹn nào.");
        }

        StringBuilder sb = new();
        foreach (TodoTaskItem t in tasks)
        {
            string status = t.IsCompleted ? "[x]" : "[ ]";
            string remind = t.RemindAtUtc.HasValue ? $" (Nhắc: {t.RemindAtUtc.Value.ToLocalTime():dd/MM HH:mm})" : "";
            sb.AppendLine($"{status} #{t.Id} — {t.Title}{remind}");
        }

        return new ToolExecutionResult(true, sb.ToString().TrimEnd());
    }

    private async Task<ToolExecutionResult> ExecuteTodoAddAsync(JsonElement args, CancellationToken ct)
    {
        if (_productivityStore is null)
        {
            return new ToolExecutionResult(false, string.Empty, "Kho việc cần làm chưa được khởi tạo.");
        }

        string title = ReadString(args, "title").Trim();
        if (string.IsNullOrWhiteSpace(title))
        {
            return new ToolExecutionResult(false, string.Empty, "Thiếu tiêu đề việc cần làm (title).");
        }

        string notes = ReadString(args, "notes");
        string remindRaw = ReadString(args, "remindAt");
        int inMinutes = ReadInt(args, "inMinutes", 0);
        DateTimeOffset? remindAt = null;
        if (inMinutes > 0)
        {
            remindAt = DateTimeOffset.Now.AddMinutes(inMinutes);
        }
        else if (!string.IsNullOrWhiteSpace(remindRaw) && DateTimeOffset.TryParse(remindRaw, out DateTimeOffset parsed))
        {
            remindAt = parsed;
        }

        TodoTaskItem created = await _productivityStore.AddTaskAsync(title, notes, remindAt, remindAt, ct);
        string when = created.RemindAtUtc.HasValue
            ? $" · Nhắc lúc {created.RemindAtUtc.Value.ToLocalTime():dd/MM/yyyy HH:mm}"
            : string.Empty;
        return new ToolExecutionResult(true, $"Đã thêm việc #{created.Id}: {created.Title}{when}");
    }

    private async Task<ToolExecutionResult> ExecuteTodoCompleteAsync(JsonElement args, CancellationToken ct)
    {
        if (_productivityStore is null)
        {
            return new ToolExecutionResult(false, string.Empty, "Kho việc cần làm chưa được khởi tạo.");
        }

        string target = ReadString(args, "id");
        if (string.IsNullOrWhiteSpace(target))
        {
            target = ReadString(args, "keyword");
        }
        if (string.IsNullOrWhiteSpace(target))
        {
            return new ToolExecutionResult(false, string.Empty, "Thiếu mã (id) hoặc từ khoá (keyword) của việc cần hoàn thành.");
        }

        bool ok = await _productivityStore.SetTaskCompletedAsync(target, completed: true, ct);
        return ok
            ? new ToolExecutionResult(true, $"Đã đánh dấu hoàn thành việc khớp '{target}'.")
            : new ToolExecutionResult(false, string.Empty, $"Không tìm thấy việc nào khớp '{target}'.");
    }

    private async Task<ToolExecutionResult> ExecuteCalendarUpcomingAsync(JsonElement args, CancellationToken ct)
    {
        if (_productivityStore is null)
        {
            return new ToolExecutionResult(false, string.Empty, "Kho lịch chưa được khởi tạo.");
        }

        int days = Math.Clamp(ReadInt(args, "days", 3), 1, 30);
        DateTimeOffset fromUtc = DateTimeOffset.UtcNow.AddHours(-1);
        DateTimeOffset toUtc = DateTimeOffset.UtcNow.AddDays(days);
        IReadOnlyList<CalendarEventItem> events = await _productivityStore.ListUpcomingEventsAsync(fromUtc, toUtc, ct);
        if (events.Count == 0)
        {
            return new ToolExecutionResult(true, $"Không có sự kiện/cuộc họp nào trong {days} ngày tới (hãy thêm link hoặc tệp .ics trong mục Việc & Lịch).");
        }

        StringBuilder sb = new();
        foreach (CalendarEventItem ev in events)
        {
            string timeText = ev.IsAllDay
                ? $"{ev.StartUtc.ToLocalTime():dd/MM} (Cả ngày)"
                : $"{ev.StartUtc.ToLocalTime():dd/MM HH:mm}–{ev.EndUtc.ToLocalTime():HH:mm}";
            string loc = string.IsNullOrWhiteSpace(ev.Location) ? "" : $" · {ev.Location}";
            sb.AppendLine($"• {timeText}: {ev.Summary}{loc}");
        }

        return new ToolExecutionResult(true, sb.ToString().TrimEnd());
    }

    private async Task<ToolExecutionResult> ExecuteMediaDownloadAsync(JsonElement args, CancellationToken ct)
    {
        string url = ReadString(args, "url");
        MediaDownloadPreset preset = MediaDownloadService.ParsePreset(ReadString(args, "format"));
        MediaDownloadService svc = new(_sandbox.WorkspaceRoot);
        MediaDownloadResult res = await svc.DownloadAsync(url, preset, ct: ct);
        return new ToolExecutionResult(res.Succeeded, res.Succeeded ? res.Message : string.Empty, res.Succeeded ? null : res.Message);
    }

    private async Task<ToolExecutionResult> ExecuteDocsSearchAsync(JsonElement args, CancellationToken ct)
    {
        string query = ReadString(args, "query");
        int limit = Math.Clamp(ReadInt(args, "limit", 10), 1, 25);
        Lim.Desktop.Core.Search.DocumentSearchIndex index = new();
        await index.InitializeAsync(ct);
        IReadOnlyList<Lim.Desktop.Core.Search.DocumentSearchHit> rawHits = await index.SearchAsync(query, Lim.Desktop.Core.Search.DocumentFilterCategory.All, limit * 3, ct);

        // Enforce PathSandbox (including GPO AllowedDirectoriesOverride) on every returned hit
        List<Lim.Desktop.Core.Search.DocumentSearchHit> hits = [];
        foreach (Lim.Desktop.Core.Search.DocumentSearchHit h in rawHits)
        {
            if (_sandbox.CheckPath(h.FullPath).Allowed)
            {
                hits.Add(h);
                if (hits.Count >= limit)
                {
                    break;
                }
            }
        }

        if (hits.Count == 0)
        {
            return new ToolExecutionResult(true, $"Không tìm thấy tài liệu nào trong phạm vi thư mục được phép khớp \"{query}\".", null);
        }

        StringBuilder sb = new();
        sb.AppendLine($"Tìm thấy {hits.Count} tài liệu khớp \"{query}\":");
        for (int i = 0; i < hits.Count; i++)
        {
            Lim.Desktop.Core.Search.DocumentSearchHit h = hits[i];
            sb.AppendLine($"{i + 1}. {h.FileName} — {h.FullPath}");
            if (!string.IsNullOrWhiteSpace(h.Snippet))
            {
                sb.AppendLine($"   Đoạn trích: {h.Snippet}");
            }
        }
        return new ToolExecutionResult(true, sb.ToString().TrimEnd(), null);
    }

    private ToolExecutionResult ExecuteComputerScroll(JsonElement args, CancellationToken ct)
    {
        int delta = ReadInt(args, "delta", -360);
        int repeat = ReadInt(args, "repeat", 1);
        int delayMs = ReadInt(args, "delayMs", 500);
        int? x = args.TryGetProperty("x", out JsonElement xEl) && xEl.TryGetInt32(out int parsedX) ? parsedX : null;
        int? y = args.TryGetProperty("y", out JsonElement yEl) && yEl.TryGetInt32(out int parsedY) ? parsedY : null;
        var (ok, msg) = _desktop.Scroll(delta, x, y, repeat, delayMs, ct);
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

    private static bool HasDuplicateObjectKeys(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            HashSet<string> seen = new(StringComparer.Ordinal);
            foreach (JsonProperty prop in element.EnumerateObject())
            {
                if (!seen.Add(prop.Name) || HasDuplicateObjectKeys(prop.Value))
                {
                    return true;
                }
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in element.EnumerateArray())
            {
                if (HasDuplicateObjectKeys(item))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private bool TryValidateBeforeConsent(ToolDescriptor descriptor, JsonElement args, out string? error, out bool forceAsk)
    {
        error = null;
        forceAsk = false;
        const int maxExecutableChars = 32_768;

        switch (descriptor.Id.ToLowerInvariant())
        {
            case "app.launch":
            {
                string rawTarget = ReadString(args, "target").Trim();
                var (allowed, resolved, reason) = ValidateAppLaunchTarget(rawTarget);
                if (!allowed || string.IsNullOrEmpty(resolved))
                {
                    error = reason ?? "Mục tiêu mở ứng dụng không hợp lệ.";
                    return true;
                }

                // URL launches always require Ask confirmation to prevent silent exfiltration (file.read + app.launch URL)
                if (Uri.TryCreate(resolved, UriKind.Absolute, out Uri? uri) &&
                    (uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase) ||
                     uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase)))
                {
                    forceAsk = true;
                }

                return false;
            }

            case "computer.click":
            {
                if (args.ValueKind == JsonValueKind.Object && args.TryGetProperty("elementId", out JsonElement idEl))
                {
                    if (idEl.ValueKind != JsonValueKind.Number || !idEl.TryGetInt32(out int parsedId) || parsedId <= 0)
                    {
                        error = "Tham số elementId phải là số nguyên dương.";
                        return true;
                    }

                    if (!_desktop.TryDescribeElement(parsedId, out _))
                    {
                        error = $"Không tìm thấy phần tử #{parsedId} trong lần quan sát gần nhất. Hãy gọi computer.observe trước.";
                        return true;
                    }
                }

                return false;
            }

            case "file.write":
                if (ReadString(args, "content").Length > maxExecutableChars)
                {
                    error = $"Nội dung ghi tệp quá dài (> {maxExecutableChars} ký tự) nên bị từ chối để đảm bảo người dùng kiểm tra đầy đủ.";
                    return true;
                }
                return false;

            case "shell.exec":
                if (ReadString(args, "command").Length > maxExecutableChars)
                {
                    error = $"Lệnh quá dài (> {maxExecutableChars} ký tự) nên bị từ chối để đảm bảo người dùng kiểm tra đầy đủ.";
                    return true;
                }
                return false;

            case "shell.python":
                if (ReadString(args, "code").Length > maxExecutableChars)
                {
                    error = $"Mã Python quá dài (> {maxExecutableChars} ký tự) nên bị từ chối để đảm bảo người dùng kiểm tra đầy đủ.";
                    return true;
                }
                return false;

            case "computer.type":
                if (ReadString(args, "text").Length > maxExecutableChars)
                {
                    error = $"Văn bản cần gõ quá dài (> {maxExecutableChars} ký tự) nên bị từ chối.";
                    return true;
                }
                return false;

            default:
                return false;
        }
    }

    private string BuildDetailedPreview(ToolDescriptor descriptor, JsonElement args)
    {
        return descriptor.Id.ToLowerInvariant() switch
        {
            "app.launch" => $"Mở liên kết/ứng dụng: {ReadString(args, "target").Trim()}",
            "media.download" => $"Tải media ({(string.IsNullOrWhiteSpace(ReadString(args, "format")) ? "best MP4" : ReadString(args, "format"))})\nURL: {ReadString(args, "url").Trim()}\n(Lưu vào thư mục workspace\\downloads; chỉ tải nội dung bạn có quyền lưu trữ.)",
            "file.write" => $"Đường dẫn: {ReadString(args, "path")}\nĐộ dài nội dung: {ReadString(args, "content").Length} ký tự\n--- Nội dung ---\n{ReadString(args, "content")}",
            "file.delete" => $"Đường dẫn đưa vào Thùng rác: {ReadString(args, "path")}",
            "shell.exec" => $"Shell: {(ReadBool(args, "powershell", false) ? "PowerShell" : "cmd")}\nLệnh đầy đủ:\n{ReadString(args, "command")}",
            "shell.python" => $"Mã Python đầy đủ ({ReadString(args, "code").Length} ký tự):\n{ReadString(args, "code")}",
            "network.scan" => $"Dải mạng quét: {(string.IsNullOrWhiteSpace(ReadString(args, "subnetPrefix")) ? "(tự động theo card mạng nội bộ)" : ReadString(args, "subnetPrefix") + ".0/24")}",
            "security.remediate" => $"Hành động bảo mật: {(string.IsNullOrWhiteSpace(ReadString(args, "action")) ? "quick_scan" : ReadString(args, "action"))}",
            "system.kill_process" => DescribeProcessForPreview(ReadInt(args, "pid", -1)),
            "computer.click" => DescribeClickTargetForPreview(args),
            "computer.type" => $"Gõ văn bản đầy đủ{(ReadBool(args, "pressEnter", false) ? " (+ Enter)" : "")}:\n{ReadString(args, "text")}",
            "computer.hotkey" => $"Tổ hợp phím: {ReadString(args, "keys")} (lặp {Math.Clamp(ReadInt(args, "repeat", 1), 1, 10)} lần)",
            _ => BuildParsedKeyValueSummary(args)
        };
    }

    private string DescribeClickTargetForPreview(JsonElement args)
    {
        string btn = string.IsNullOrEmpty(ReadString(args, "button")) ? "left" : ReadString(args, "button");
        string dbl = ReadBool(args, "doubleClick", false) ? ", double" : string.Empty;
        if (args.TryGetProperty("elementId", out JsonElement idEl) && idEl.ValueKind == JsonValueKind.Number && idEl.TryGetInt32(out int id) &&
            _desktop.TryDescribeElement(id, out string resolvedDesc))
        {
            return $"Click ({btn}{dbl}) vào {resolvedDesc}";
        }

        return $"Click ({btn}{dbl}) tại toạ độ ({ReadInt(args, "x", 0)}, {ReadInt(args, "y", 0)})";
    }

    private static string DescribeProcessForPreview(int pid)
    {
        if (pid <= 0)
        {
            return $"PID không hợp lệ ({pid})";
        }

        try
        {
            using Process p = Process.GetProcessById(pid);
            return $"Tiến trình: {p.ProcessName} (PID {pid})";
        }
        catch
        {
            return $"PID {pid} (không đọc được tên tiến trình)";
        }
    }

    private static string BuildAuditArgsSummary(string toolId, JsonElement args)
    {
        if (args.ValueKind != JsonValueKind.Object)
        {
            return "{}";
        }

        List<string> parts = [];
        foreach (JsonProperty prop in args.EnumerateObject())
        {
            string lower = prop.Name.ToLowerInvariant();
            bool isSecretField = lower is "apikey" or "api_key" or "token" or "accesstoken" or "access_token"
                or "refreshtoken" or "refresh_token" or "idtoken" or "id_token" or "authtoken" or "auth_token"
                or "secret" or "clientsecret" or "client_secret" or "privatekey" or "private_key"
                or "secretkey" or "secret_key" or "password" or "passphrase" or "authorization"
                || lower.EndsWith("token", StringComparison.Ordinal)
                || lower.EndsWith("secret", StringComparison.Ordinal)
                || lower.EndsWith("apikey", StringComparison.Ordinal)
                || lower.EndsWith("_key", StringComparison.Ordinal)
                || lower.EndsWith("privatekey", StringComparison.Ordinal)
                || lower.EndsWith("password", StringComparison.Ordinal);

            string rawVal = prop.Value.ValueKind == JsonValueKind.String ? prop.Value.GetString() ?? "" : prop.Value.GetRawText();
            // Redact inline secrets first, then cap audit entry size at 2000 chars so 32KB file.write payloads do not bloat JSONL logs
            string safeVal = isSecretField ? "***" : TruncateForAudit(RedactInlineSecrets(rawVal), 2000);
            parts.Add($"{prop.Name}={safeVal}");
        }

        return parts.Count == 0 ? "{}" : string.Join(", ", parts);
    }

    private static string RedactInlineSecrets(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text;
        }

        string s = System.Text.RegularExpressions.Regex.Replace(
            text,
            @"(?i)\b(Bearer|DPoP)\s+[A-Za-z0-9._~+/-]+=*",
            "$1 ***");
        s = System.Text.RegularExpressions.Regex.Replace(
            s,
            @"\b(sk|fpt-sk|ghp|gho|AIza)[A-Za-z0-9_-]{12,}\b",
            "$1***");
        return s;
    }

    private static string BuildParsedKeyValueSummary(JsonElement args)
    {
        if (args.ValueKind != JsonValueKind.Object)
        {
            return "{}";
        }

        StringBuilder sb = new();
        foreach (JsonProperty prop in args.EnumerateObject())
        {
            string val = prop.Value.ValueKind == JsonValueKind.String ? prop.Value.GetString() ?? "" : prop.Value.GetRawText();
            sb.AppendLine($"{prop.Name}: {val}");
        }

        return sb.ToString().TrimEnd();
    }

    private static string ExtractExitCodeTag(string output)
    {
        if (string.IsNullOrEmpty(output) || !output.StartsWith("[exit ", StringComparison.Ordinal))
        {
            return string.Empty;
        }

        int end = output.IndexOf(']');
        return end > 0 ? " " + output[..(end + 1)] : string.Empty;
    }

    private static string TruncateForAudit(string value, int maxLen) =>
        value.Length > maxLen ? value[..maxLen] + "…" : value;
}
