using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Automation;

namespace Lim.Desktop.Tools.ComputerUse;

public sealed record UiElementTarget(
    int Id,
    string Name,
    string ControlType,
    int CenterX,
    int CenterY,
    Rectangle Bounds);

public sealed record DesktopObservation(
    string ForegroundWindowTitle,
    IReadOnlyList<string> OpenWindows,
    IReadOnlyList<UiElementTarget> Elements,
    string? AnnotatedScreenshotPath,
    bool ScreenUnchanged = false);

public sealed class DesktopAutomationEngine
{
    private const uint InputMouse = 0;
    private const uint InputKeyboard = 1;
    private const uint MouseEventFLeftDown = 0x0002;
    private const uint MouseEventFLeftUp = 0x0004;
    private const uint MouseEventFRightDown = 0x0008;
    private const uint MouseEventFRightUp = 0x0010;
    private const uint MouseEventFWheel = 0x0800;
    private const uint KeyEventFKeyUp = 0x0002;
    private const uint KeyEventFUnicode = 0x0004;

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type;
        public InputUnion Union;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MouseInput Mouse;
        [FieldOffset(0)] public KeyboardInput Keyboard;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public int Dx;
        public int Dy;
        public uint MouseData;
        public uint DwFlags;
        public uint Time;
        public nuint DwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput
    {
        public ushort WVk;
        public ushort WScan;
        public uint DwFlags;
        public uint Time;
        public nuint DwExtraInfo;
    }

    private delegate bool EnumWindowsProc(nint hWnd, nint lParam);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out PointStruct lpPoint);

    [StructLayout(LayoutKind.Sequential)]
    private struct PointStruct
    {
        public int X;
        public int Y;
    }

    private ulong _lastScreenHash;
    private string? _lastAnnotatedPath;
    private (int X, int Y)? _lastAiCursorPos;

    public static bool HasUserMovedPointerAway((int X, int Y)? expectedPos, int currentX, int currentY, int thresholdPx = 28)
    {
        if (expectedPos is null)
        {
            return false;
        }

        int dx = currentX - expectedPos.Value.X;
        int dy = currentY - expectedPos.Value.Y;
        return (dx * dx + dy * dy) > (thresholdPx * thresholdPx);
    }

    public static ulong ComputeFastImageHash(Bitmap bmp)
    {
        ulong hash = 14695981039346656037UL;
        int stepX = Math.Max(1, bmp.Width / 32);
        int stepY = Math.Max(1, bmp.Height / 18);
        for (int y = 0; y < bmp.Height; y += stepY)
        {
            for (int x = 0; x < bmp.Width; x += stepX)
            {
                Color c = bmp.GetPixel(x, y);
                hash ^= (uint)((c.R & 0xF0) << 16 | (c.G & 0xF0) << 8 | (c.B & 0xF0));
                hash *= 1099511628211UL;
            }
        }
        return hash;
    }

    public void ResetCursorYieldTracking() => _lastAiCursorPos = null;

    private bool CheckUserYielded(out string yieldMessage)
    {
        if (_lastAiCursorPos is not null && GetCursorPos(out PointStruct cur) &&
            HasUserMovedPointerAway(_lastAiCursorPos, cur.X, cur.Y))
        {
            _lastAiCursorPos = null;
            yieldMessage = "Đã tạm dừng nhường quyền vì bạn vừa tự di chuyển chuột.";
            return true;
        }

        yieldMessage = string.Empty;
        return false;
    }

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(nint hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(nint hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(nint hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, nint lParam);

    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, Input[] pInputs, int cbSize);

    private readonly object _gate = new();
    private Dictionary<int, UiElementTarget> _lastElements = [];

    public DesktopObservation Observe(string? annotatedOutputDir = null, int maxElements = 80)
    {
        nint fg = GetForegroundWindow();
        string fgTitle = ReadWindowTitle(fg);
        List<string> openWindows = ListOpenWindowTitles();
        List<UiElementTarget> targets = [];

        if (fg != 0)
        {
            try
            {
                AutomationElement root = AutomationElement.FromHandle(fg);
                System.Windows.Automation.Condition interactiveCond = new OrCondition(
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ComboBox),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.MenuItem),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.TabItem),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Hyperlink),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.CheckBox),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.RadioButton),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document));

                AutomationElementCollection found = root.FindAll(TreeScope.Descendants, interactiveCond);
                int id = 1;
                foreach (AutomationElement el in found)
                {
                    if (id > maxElements)
                    {
                        break;
                    }

                    try
                    {
                        if (el.Current.IsOffscreen || !el.Current.IsEnabled)
                        {
                            continue;
                        }

                        Rect rect = el.Current.BoundingRectangle;
                        if (rect.IsEmpty || rect.Width < 4 || rect.Height < 4)
                        {
                            continue;
                        }

                        string name = (el.Current.Name ?? string.Empty).Trim();
                        string typeName = el.Current.ControlType?.ProgrammaticName?.Replace("ControlType.", "") ?? "Control";
                        if (string.IsNullOrEmpty(name) && typeName != "Edit" && typeName != "Document")
                        {
                            continue;
                        }

                        Rectangle b = new((int)rect.X, (int)rect.Y, (int)rect.Width, (int)rect.Height);
                        targets.Add(new UiElementTarget(id++, name, typeName, b.X + b.Width / 2, b.Y + b.Height / 2, b));
                    }
                    catch
                    {
                    }
                }
            }
            catch
            {
            }
        }

        lock (_gate)
        {
            _lastElements = targets.ToDictionary(t => t.Id);
        }

        string? somPath = null;
        if (!string.IsNullOrWhiteSpace(annotatedOutputDir))
        {
            somPath = CaptureSetOfMarksScreenshot(annotatedOutputDir, targets);
        }

        return new DesktopObservation(fgTitle, openWindows, targets, somPath);
    }

    public string FormatObservationForAi(DesktopObservation obs)
    {
        StringBuilder sb = new();
        sb.AppendLine($"Cửa sổ đang mở tiêu điểm: \"{obs.ForegroundWindowTitle}\"");
        sb.AppendLine($"Các cửa sổ đang mở ({obs.OpenWindows.Count}): {string.Join(" | ", obs.OpenWindows.Take(12))}");
        if (!string.IsNullOrEmpty(obs.AnnotatedScreenshotPath))
        {
            sb.AppendLine($"Ảnh Set-of-Marks: {obs.AnnotatedScreenshotPath}");
        }

        sb.AppendLine($"Phần tử tương tác ({obs.Elements.Count}):");
        foreach (UiElementTarget el in obs.Elements)
        {
            sb.AppendLine($"  #{el.Id} [{el.ControlType}] \"{el.Name}\" @ ({el.CenterX}, {el.CenterY})");
        }

        return sb.ToString();
    }

    public bool TryGetElementBounds(int elementId, out Rectangle bounds, out string description)
    {
        lock (_gate)
        {
            if (_lastElements.TryGetValue(elementId, out UiElementTarget? el))
            {
                bounds = el.Bounds;
                description = $"#{el.Id} [{el.ControlType}] \"{el.Name}\"";
                return true;
            }
        }

        bounds = Rectangle.Empty;
        description = string.Empty;
        return false;
    }

    public bool TryDescribeElement(int elementId, out string description)
    {
        lock (_gate)
        {
            if (_lastElements.TryGetValue(elementId, out UiElementTarget? el))
            {
                description = $"#{el.Id} [{el.ControlType}] \"{el.Name}\" @ ({el.CenterX}, {el.CenterY})";
                return true;
            }
        }

        description = string.Empty;
        return false;
    }

    public (bool Ok, string Message) Click(int? elementId, int? x, int? y, string button = "left", bool doubleClick = false)
    {
        if (CheckUserYielded(out string yieldMsg))
        {
            return (false, yieldMsg);
        }

        int targetX;
        int targetY;
        string desc;

        if (elementId.HasValue)
        {
            UiElementTarget? el;
            lock (_gate)
            {
                _lastElements.TryGetValue(elementId.Value, out el);
            }

            if (el is null)
            {
                return (false, $"Không tìm thấy phần tử #{elementId.Value}. Hãy gọi computer.observe trước.");
            }

            targetX = el.CenterX;
            targetY = el.CenterY;
            desc = $"#{el.Id} [{el.ControlType}] \"{el.Name}\" @ ({targetX}, {targetY})";
        }
        else if (x.HasValue && y.HasValue)
        {
            targetX = x.Value;
            targetY = y.Value;
            desc = $"({targetX}, {targetY})";
        }
        else
        {
            return (false, "Cần cung cấp elementId hoặc toạ độ x, y.");
        }

        SetCursorPos(targetX, targetY);
        _lastAiCursorPos = (targetX, targetY);
        Thread.Sleep(25);

        bool right = string.Equals(button, "right", StringComparison.OrdinalIgnoreCase);
        uint down = right ? MouseEventFRightDown : MouseEventFLeftDown;
        uint up = right ? MouseEventFRightUp : MouseEventFLeftUp;

        int clicks = doubleClick ? 2 : 1;
        for (int i = 0; i < clicks; i++)
        {
            Input[] inputs =
            [
                new Input { Type = InputMouse, Union = new InputUnion { Mouse = new MouseInput { DwFlags = down } } },
                new Input { Type = InputMouse, Union = new InputUnion { Mouse = new MouseInput { DwFlags = up } } }
            ];
            SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>());
            if (i + 1 < clicks)
            {
                Thread.Sleep(40);
            }
        }

        return (true, $"Đã {(doubleClick ? "double-click" : "click")} {(right ? "chuột phải" : "chuột trái")} vào {desc}.");
    }

    public (bool Ok, string Message) TypeText(string text, bool pressEnter = false, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(text))
        {
            return (false, "Nội dung cần gõ đang trống.");
        }

        const int chunkSize = 16;
        for (int offset = 0; offset < text.Length; offset += chunkSize)
        {
            ct.ThrowIfCancellationRequested();
            int count = Math.Min(chunkSize, text.Length - offset);
            List<Input> inputs = new(count * 2);
            for (int i = 0; i < count; i++)
            {
                char ch = text[offset + i];
                inputs.Add(new Input
                {
                    Type = InputKeyboard,
                    Union = new InputUnion { Keyboard = new KeyboardInput { WScan = ch, DwFlags = KeyEventFUnicode } }
                });
                inputs.Add(new Input
                {
                    Type = InputKeyboard,
                    Union = new InputUnion { Keyboard = new KeyboardInput { WScan = ch, DwFlags = KeyEventFUnicode | KeyEventFKeyUp } }
                });
            }

            SendInput((uint)inputs.Count, [.. inputs], Marshal.SizeOf<Input>());
        }

        if (pressEnter)
        {
            ct.ThrowIfCancellationRequested();
            Input[] enter =
            [
                new Input { Type = InputKeyboard, Union = new InputUnion { Keyboard = new KeyboardInput { WVk = 0x0D } } },
                new Input { Type = InputKeyboard, Union = new InputUnion { Keyboard = new KeyboardInput { WVk = 0x0D, DwFlags = KeyEventFKeyUp } } }
            ];
            SendInput((uint)enter.Length, enter, Marshal.SizeOf<Input>());
        }

        return (true, $"Đã gõ {text.Length} ký tự{(pressEnter ? " + Enter" : "")}.");
    }

    public (bool Ok, string Message) PressHotkey(string hotkey, int repeat = 1, int delayMs = 200, CancellationToken ct = default)
    {
        if (!TryParseHotkey(hotkey, out List<ushort> vks))
        {
            return (false, $"Tổ hợp phím không hợp lệ: '{hotkey}'.");
        }

        int count = Math.Clamp(repeat, 1, 10);
        int wait = Math.Clamp(delayMs, 50, 4000);
        for (int r = 0; r < count; r++)
        {
            ct.ThrowIfCancellationRequested();
            List<Input> inputs = [];
            foreach (ushort vk in vks)
            {
                inputs.Add(new Input { Type = InputKeyboard, Union = new InputUnion { Keyboard = new KeyboardInput { WVk = vk } } });
            }
            for (int i = vks.Count - 1; i >= 0; i--)
            {
                inputs.Add(new Input { Type = InputKeyboard, Union = new InputUnion { Keyboard = new KeyboardInput { WVk = vks[i], DwFlags = KeyEventFKeyUp } } });
            }

            SendInput((uint)inputs.Count, [.. inputs], Marshal.SizeOf<Input>());
            if (r + 1 < count && ct.WaitHandle.WaitOne(wait))
            {
                ct.ThrowIfCancellationRequested();
            }
        }

        return (true, $"Đã nhấn tổ hợp phím: {hotkey} ({count} lần).");
    }

    public (bool Ok, string Message) Scroll(int delta, int? x = null, int? y = null, int repeat = 1, int delayMs = 400, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (x.HasValue && y.HasValue)
        {
            SetCursorPos(x.Value, y.Value);
            if (ct.WaitHandle.WaitOne(20))
            {
                ct.ThrowIfCancellationRequested();
            }
        }

        int count = Math.Clamp(repeat, 1, 10);
        int wait = Math.Clamp(delayMs, 50, 4000);
        for (int r = 0; r < count; r++)
        {
            ct.ThrowIfCancellationRequested();
            Input[] inputs =
            [
                new Input
                {
                    Type = InputMouse,
                    Union = new InputUnion { Mouse = new MouseInput { DwFlags = MouseEventFWheel, MouseData = unchecked((uint)delta) } }
                }
            ];
            SendInput(1, inputs, Marshal.SizeOf<Input>());
            if (r + 1 < count && ct.WaitHandle.WaitOne(wait))
            {
                ct.ThrowIfCancellationRequested();
            }
        }

        return (true, $"Đã cuộn chuột (delta={delta}, {count} lần).");
    }

    public (bool Ok, string Message) FocusWindow(string titleContains)
    {
        if (string.IsNullOrWhiteSpace(titleContains))
        {
            return (false, "Thiếu tên cửa sổ cần chuyển sang.");
        }

        nint found = 0;
        string matchedTitle = string.Empty;
        EnumWindows((hWnd, _) =>
        {
            if (!IsWindowVisible(hWnd))
            {
                return true;
            }

            string title = ReadWindowTitle(hWnd);
            if (!string.IsNullOrWhiteSpace(title) && title.Contains(titleContains.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                found = hWnd;
                matchedTitle = title;
                return false;
            }

            return true;
        }, 0);

        if (found == 0)
        {
            return (false, $"Không tìm thấy cửa sổ nào chứa '{titleContains}'.");
        }

        ShowWindow(found, 9); // SW_RESTORE
        SetForegroundWindow(found);
        Thread.Sleep(100);
        return (true, $"Đã chuyển tiêu điểm sang cửa sổ \"{matchedTitle}\".");
    }

    private static readonly HashSet<string> SensitiveProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "cmd", "powershell", "pwsh", "windowsterminal", "wt", "conhost",
        "consent", "credentialuibroker", "lockapp", "regedit", "mmc",
        "taskmgr", "msiexec", "wscript", "cscript", "bash", "wsl"
    };

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hWnd, out uint lpdwProcessId);

    public static bool ContainsWindowsKey(string hotkey)
    {
        if (string.IsNullOrWhiteSpace(hotkey))
        {
            return false;
        }

        foreach (string part in hotkey.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (part.Equals("WIN", StringComparison.OrdinalIgnoreCase) ||
                part.Equals("LWIN", StringComparison.OrdinalIgnoreCase) ||
                part.Equals("RWIN", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    public bool IsSensitiveForegroundWindow(out string reason)
    {
        reason = string.Empty;
        nint hwnd = GetForegroundWindow();
        if (hwnd == 0)
        {
            return false;
        }

        string title = ReadWindowTitle(hwnd);
        if (title.Equals("Run", StringComparison.OrdinalIgnoreCase) ||
            title.Equals("Chạy", StringComparison.OrdinalIgnoreCase) ||
            title.Contains("User Account Control", StringComparison.OrdinalIgnoreCase) ||
            title.Contains("Windows Security", StringComparison.OrdinalIgnoreCase) ||
            title.Contains("Bảo mật Windows", StringComparison.OrdinalIgnoreCase) ||
            title.Contains("Password", StringComparison.OrdinalIgnoreCase) ||
            title.Contains("Mật khẩu", StringComparison.OrdinalIgnoreCase))
        {
            reason = $"cửa sổ nhạy cảm ({title})";
            return true;
        }

        try
        {
            _ = GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid > 0)
            {
                using System.Diagnostics.Process proc = System.Diagnostics.Process.GetProcessById((int)pid);
                if (SensitiveProcessNames.Contains(proc.ProcessName))
                {
                    reason = $"tiến trình nhạy cảm ({proc.ProcessName})";
                    return true;
                }
            }
        }
        catch
        {
            // Fail closed when process identity cannot be read (e.g., elevated/UAC window)
            reason = "cửa sổ đặc quyền cao hoặc không xác minh được tiến trình";
            return true;
        }

        return false;
    }

    public static bool TryParseHotkey(string hotkey, out List<ushort> virtualKeys)
    {
        virtualKeys = [];
        if (string.IsNullOrWhiteSpace(hotkey))
        {
            return false;
        }

        string[] parts = hotkey.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (string part in parts)
        {
            ushort? vk = part.ToUpperInvariant() switch
            {
                "CTRL" or "CONTROL" => 0x11,
                "ALT" => 0x12,
                "SHIFT" => 0x10,
                "WIN" or "LWIN" => 0x5B,
                "ENTER" or "RETURN" => 0x0D,
                "ESC" or "ESCAPE" => 0x1B,
                "TAB" => 0x09,
                "SPACE" => 0x20,
                "BACKSPACE" => 0x08,
                "DELETE" or "DEL" => 0x2E,
                "UP" => 0x26,
                "DOWN" => 0x28,
                "LEFT" => 0x25,
                "RIGHT" => 0x27,
                "HOME" => 0x24,
                "END" => 0x23,
                "PGUP" or "PAGEUP" => 0x21,
                "PGDN" or "PAGEDOWN" => 0x22,
                "F1" => 0x70, "F2" => 0x71, "F3" => 0x72, "F4" => 0x73,
                "F5" => 0x74, "F6" => 0x75, "F7" => 0x76, "F8" => 0x77,
                "F9" => 0x78, "F10" => 0x79, "F11" => 0x7A, "F12" => 0x7B,
                _ when part.Length == 1 && char.IsLetterOrDigit(part[0]) => (ushort)char.ToUpperInvariant(part[0]),
                _ => null
            };

            if (!vk.HasValue)
            {
                virtualKeys.Clear();
                return false;
            }

            virtualKeys.Add(vk.Value);
        }

        return virtualKeys.Count > 0;
    }

    private static List<string> ListOpenWindowTitles()
    {
        List<string> titles = [];
        EnumWindows((hWnd, _) =>
        {
            if (IsWindowVisible(hWnd))
            {
                string t = ReadWindowTitle(hWnd);
                if (!string.IsNullOrWhiteSpace(t))
                {
                    titles.Add(t);
                }
            }
            return true;
        }, 0);
        return titles;
    }

    private static string ReadWindowTitle(nint hWnd)
    {
        if (hWnd == 0)
        {
            return string.Empty;
        }

        StringBuilder sb = new(256);
        _ = GetWindowText(hWnd, sb, sb.Capacity);
        return sb.ToString().Trim();
    }

    private string CaptureSetOfMarksScreenshot(string outputDir, IReadOnlyList<UiElementTarget> targets)
    {
        Directory.CreateDirectory(outputDir);
        string path = Path.Combine(outputDir, $"som-{DateTime.UtcNow:yyyyMMdd-HHmmss}.png");
        Rectangle screen = System.Windows.Forms.Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1280, 720);

        using Bitmap bmp = new(screen.Width, screen.Height);
        using Graphics g = Graphics.FromImage(bmp);
        g.CopyFromScreen(screen.Location, System.Drawing.Point.Empty, screen.Size);
        ulong frameHash = ComputeFastImageHash(bmp) ^ ComputeTargetsHash(targets);
        if (frameHash == _lastScreenHash && !string.IsNullOrEmpty(_lastAnnotatedPath) && File.Exists(_lastAnnotatedPath))
        {
            return _lastAnnotatedPath;
        }
        _lastScreenHash = frameHash;

        using Pen boxPen = new(Color.FromArgb(200, 126, 83, 148), 1.5f);
        using SolidBrush tagBrush = new(Color.FromArgb(230, 126, 83, 148));
        using Font tagFont = new("Segoe UI", 9f, System.Drawing.FontStyle.Bold);

        foreach (UiElementTarget el in targets)
        {
            int x = el.Bounds.X - screen.X;
            int y = el.Bounds.Y - screen.Y;
            g.DrawRectangle(boxPen, x, y, el.Bounds.Width, el.Bounds.Height);
            string label = el.Id.ToString();
            SizeF sz = g.MeasureString(label, tagFont);
            g.FillRectangle(tagBrush, x, Math.Max(0, y - sz.Height), sz.Width + 4, sz.Height);
            g.DrawString(label, tagFont, Brushes.White, x + 2, Math.Max(0, y - sz.Height));
        }

        bmp.Save(path, ImageFormat.Png);
        _lastAnnotatedPath = path;
        return path;
    }

    private static ulong ComputeTargetsHash(IReadOnlyList<UiElementTarget> targets)
    {
        ulong hash = 14695981039346656037UL;
        foreach (UiElementTarget el in targets)
        {
            unchecked
            {
                hash = (hash ^ (ulong)el.Id) * 1099511628211UL;
                hash = (hash ^ (ulong)el.Bounds.X) * 1099511628211UL;
                hash = (hash ^ (ulong)el.Bounds.Y) * 1099511628211UL;
                hash = (hash ^ (ulong)el.Bounds.Width) * 1099511628211UL;
                hash = (hash ^ (ulong)el.Bounds.Height) * 1099511628211UL;
                foreach (char c in el.Name)
                {
                    hash = (hash ^ c) * 1099511628211UL;
                }
                foreach (char c in el.ControlType)
                {
                    hash = (hash ^ c) * 1099511628211UL;
                }
            }
        }
        return hash;
    }
}
