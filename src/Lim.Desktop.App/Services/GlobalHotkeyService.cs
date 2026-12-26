using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Lim.Desktop.App.Services;

public sealed class GlobalHotkeyService : IDisposable
{
    public const int HotkeyQuickAssist = 0x5101;    // Ctrl + Alt + Q
    public const int HotkeyRegionCapture = 0x5102;  // Ctrl + Alt + S
    public const int HotkeySubtitleOverlay = 0x5103; // Ctrl + Alt + M

    private const int WmHotkey = 0x0312;
    private const uint ModAlt = 0x0001;
    private const uint ModControl = 0x0002;
    private const uint VkM = 0x4D;
    private const uint VkQ = 0x51;
    private const uint VkS = 0x53;

    [DllImport("user32.dll")]
    private static extern bool RegisterHotKey(nint hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(nint hWnd, int id);

    private HwndSource? _source;
    private nint _hwnd;
    private bool _disposed;

    public event Action? QuickAssistPressed;
    public event Action? RegionCapturePressed;
    public event Action? SubtitleOverlayPressed;

    public void Attach(Window ownerWindow)
    {
        WindowInteropHelper helper = new(ownerWindow);
        _hwnd = helper.EnsureHandle();
        _source = HwndSource.FromHwnd(_hwnd);
        _source?.AddHook(WndProc);

        RegisterHotKey(_hwnd, HotkeyQuickAssist, ModControl | ModAlt, VkQ);
        RegisterHotKey(_hwnd, HotkeyRegionCapture, ModControl | ModAlt, VkS);
        RegisterHotKey(_hwnd, HotkeySubtitleOverlay, ModControl | ModAlt, VkM);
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
        if (_hwnd != 0)
        {
            UnregisterHotKey(_hwnd, HotkeyQuickAssist);
            UnregisterHotKey(_hwnd, HotkeyRegionCapture);
            UnregisterHotKey(_hwnd, HotkeySubtitleOverlay);
        }

        _source?.RemoveHook(WndProc);
    }
}
