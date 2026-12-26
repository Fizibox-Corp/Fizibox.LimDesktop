using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Lim.Desktop.App.Services;

public sealed class DoubleCopyDetector
{
    private readonly TimeSpan _window;
    private string? _lastText;
    private DateTimeOffset _lastAt = DateTimeOffset.MinValue;

    public DoubleCopyDetector(TimeSpan? window = null)
    {
        _window = window ?? TimeSpan.FromMilliseconds(1200);
    }

    public bool RecordCopy(string text, DateTimeOffset now)
    {
        string trimmed = text.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed.Length > 12000)
        {
            return false;
        }

        bool isDouble = string.Equals(_lastText, trimmed, StringComparison.Ordinal) &&
                        (now - _lastAt) <= _window;

        if (isDouble)
        {
            _lastText = null;
            _lastAt = DateTimeOffset.MinValue;
            return true;
        }

        _lastText = trimmed;
        _lastAt = now;
        return false;
    }
}

public sealed class ClipboardWatchService : IDisposable
{
    private const int WmClipboardUpdate = 0x031D;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool AddClipboardFormatListener(nint hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RemoveClipboardFormatListener(nint hwnd);

    [DllImport("user32.dll")]
    public static extern nint GetForegroundWindow();

    private readonly DoubleCopyDetector _detector = new();
    private HwndSource? _source;
    private nint _hwnd;
    private DateTimeOffset _suppressUntil = DateTimeOffset.MinValue;
    private bool _disposed;

    public bool IsEnabled { get; set; } = true;

    public event Action<string, nint>? DoubleCopyDetected;

    public void Attach(Window ownerWindow)
    {
        WindowInteropHelper helper = new(ownerWindow);
        _hwnd = helper.EnsureHandle();
        _source = HwndSource.FromHwnd(_hwnd);
        _source?.AddHook(WndProc);
        AddClipboardFormatListener(_hwnd);
    }

    public void SuppressBriefly(int milliseconds = 800)
    {
        _suppressUntil = DateTimeOffset.UtcNow.AddMilliseconds(milliseconds);
    }

    private static readonly string[] ExcludedClipboardFormats =
    [
        "ExcludeClipboardContentFromMonitorProcessing",
        "CanIncludeInClipboardHistory",
        "Clipboard Viewer Ignore"
    ];

    private static bool IsSensitiveClipboardContent()
    {
        try
        {
            System.Windows.IDataObject? data = System.Windows.Clipboard.GetDataObject();
            if (data is null)
            {
                return false;
            }

            foreach (string format in ExcludedClipboardFormats)
            {
                if (!data.GetDataPresent(format))
                {
                    continue;
                }

                // CanIncludeInClipboardHistory == 0 means excluded; presence of Exclude/Ignore format also means excluded
                if (format == "CanIncludeInClipboardHistory")
                {
                    object? raw = data.GetData(format);
                    if (raw is System.IO.MemoryStream ms && ms.Length >= 4)
                    {
                        byte[] buf = ms.ToArray();
                        if (BitConverter.ToInt32(buf, 0) == 0)
                        {
                            return true;
                        }
                    }
                    continue;
                }

                return true;
            }
        }
        catch
        {
            return true;
        }

        return false;
    }

    private nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == WmClipboardUpdate && IsEnabled && DateTimeOffset.UtcNow > _suppressUntil)
        {
            try
            {
                if (!IsSensitiveClipboardContent() && System.Windows.Clipboard.ContainsText())
                {
                    string text = System.Windows.Clipboard.GetText();
                    if (_detector.RecordCopy(text, DateTimeOffset.UtcNow))
                    {
                        nint fg = GetForegroundWindow();
                        DoubleCopyDetected?.Invoke(text.Trim(), fg);
                    }
                }
            }
            catch
            {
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
            RemoveClipboardFormatListener(_hwnd);
        }

        _source?.RemoveHook(WndProc);
    }
}
