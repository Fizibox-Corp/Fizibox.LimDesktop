using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Lim.Desktop.App.Services;

public sealed class DoubleEscapeDetector
{
    private readonly TimeSpan _window;
    private DateTimeOffset _lastEscAt = DateTimeOffset.MinValue;

    public DoubleEscapeDetector(TimeSpan? window = null)
    {
        _window = window ?? TimeSpan.FromMilliseconds(600);
    }

    public bool RecordEscape(DateTimeOffset now)
    {
        if (now - _lastEscAt <= _window)
        {
            _lastEscAt = DateTimeOffset.MinValue;
            return true;
        }

        _lastEscAt = now;
        return false;
    }
}

public sealed class GlobalHotkeyService : IDisposable
{
    public const int HotkeyQuickAssist = 0x5101;     // Ctrl + Alt + Q
    public const int HotkeyRegionCapture = 0x5102;   // Ctrl + Alt + S
    public const int HotkeySubtitleOverlay = 0x5103; // Ctrl + Alt + M
    public const int HotkeyTalk = 0x5104;            // Ctrl + Alt + Space

    private const int WmHotkey = 0x0312;
    private const int WhKeyboardLl = 13;
    private const int WmKeyDown = 0x0100;
    private const int VkEscape = 0x1B;
    private const uint ModAlt = 0x0001;
    private const uint ModControl = 0x0002;
    private const uint VkM = 0x4D;
    private const uint VkQ = 0x51;
    private const uint VkS = 0x53;
    private const uint VkSpace = 0x20;

    private delegate nint LowLevelKeyboardProc(int nCode, nint wParam, nint lParam);

    [DllImport("user32.dll")]
    private static extern bool RegisterHotKey(nint hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(nint hWnd, int id);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, nint hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnhookWindowsHookEx(nint hhk);

    [DllImport("user32.dll")]
    private static extern nint CallNextHookEx(nint hhk, int nCode, nint wParam, nint lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint GetModuleHandle(string? lpModuleName);

    private readonly DoubleEscapeDetector _escDetector = new();
    private LowLevelKeyboardProc? _escHookProc;
    private nint _escHookHandle;
    private HwndSource? _source;
    private nint _hwnd;
    private bool _disposed;

    public event Action? QuickAssistPressed;
    public event Action? RegionCapturePressed;
    public event Action? SubtitleOverlayPressed;
    public event Action? TalkShortcutPressed;
    public event Action? EmergencyStopPressed;

    public void Attach(Window ownerWindow)
    {
        WindowInteropHelper helper = new(ownerWindow);
        _hwnd = helper.EnsureHandle();
        _source = HwndSource.FromHwnd(_hwnd);
        _source?.AddHook(WndProc);

        RegisterHotKey(_hwnd, HotkeyQuickAssist, ModControl | ModAlt, VkQ);
        RegisterHotKey(_hwnd, HotkeyRegionCapture, ModControl | ModAlt, VkS);
        RegisterHotKey(_hwnd, HotkeySubtitleOverlay, ModControl | ModAlt, VkM);
        RegisterHotKey(_hwnd, HotkeyTalk, ModControl | ModAlt, VkSpace);

        // Minimal Esc-only hook for global double-Esc emergency stop (never inspects or logs any other key)
        _escHookProc = EscapeOnlyHookCallback;
        using Process curProc = Process.GetCurrentProcess();
        using ProcessModule? curMod = curProc.MainModule;
        _escHookHandle = SetWindowsHookEx(WhKeyboardLl, _escHookProc, GetModuleHandle(curMod?.ModuleName), 0);
    }

    private nint EscapeOnlyHookCallback(int nCode, nint wParam, nint lParam)
    {
        if (nCode >= 0 && wParam == WmKeyDown)
        {
            int vkCode = Marshal.ReadInt32(lParam);
            if (vkCode == VkEscape && _escDetector.RecordEscape(DateTimeOffset.UtcNow))
            {
                System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => EmergencyStopPressed?.Invoke());
            }
        }

        return CallNextHookEx(_escHookHandle, nCode, wParam, lParam);
    }

    private nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == WmHotkey)
        {
            int id = wParam.ToInt32();
            if (id == HotkeyQuickAssist)
            {
                QuickAssistPressed?.Invoke();
                handled = true;
            }
            else if (id == HotkeyRegionCapture)
            {
                RegionCapturePressed?.Invoke();
                handled = true;
            }
            else if (id == HotkeySubtitleOverlay)
            {
                SubtitleOverlayPressed?.Invoke();
                handled = true;
            }
            else if (id == HotkeyTalk)
            {
                TalkShortcutPressed?.Invoke();
                handled = true;
            }
        }

        return nint.Zero;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_escHookHandle != 0)
        {
            UnhookWindowsHookEx(_escHookHandle);
            _escHookHandle = 0;
        }

        if (_hwnd != 0)
        {
            UnregisterHotKey(_hwnd, HotkeyQuickAssist);
            UnregisterHotKey(_hwnd, HotkeyRegionCapture);
            UnregisterHotKey(_hwnd, HotkeySubtitleOverlay);
            UnregisterHotKey(_hwnd, HotkeyTalk);
        }

        _source?.RemoveHook(WndProc);
    }
}
