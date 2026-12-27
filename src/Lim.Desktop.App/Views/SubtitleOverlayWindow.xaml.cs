using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Lim.Desktop.Core.Ai;
using Lim.Desktop.Voice;
using MediaColor = System.Windows.Media.Color;

namespace Lim.Desktop.App.Views;

public sealed record SubtitleLineView(string Speaker, string TranslatedText, string OriginalText, double FontSize, Visibility OriginalVisibility);

public partial class SubtitleOverlayWindow : Window
{
    private const int GwlExStyle = -20;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExNoActivate = 0x08000000;

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(nint hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(nint hWnd, int nIndex, int dwNewLong);

    private static readonly (string Label, string LangName)[] TargetLanguages =
    [
        ("Anh", "Tiếng Anh"),
        ("Việt", "Tiếng Việt"),
        ("Nhật", "Tiếng Nhật"),
        ("Trung", "Tiếng Trung")
    ];

    private readonly Func<IAiProvider>? _providerFactory;
    private readonly Func<string>? _modelIdProvider;
    private readonly LiveMeetingCaptionService _captionService = new();
    private readonly ObservableCollection<SubtitleLineView> _items = [];
    private readonly List<(string Speaker, string Translated, string Original)> _rawLines =
    [
        ("Lim",
         Lim.Desktop.App.Localization.AppLocalization.CurrentLanguage == "en"
             ? "Click \"▶ Listen (System + Mic)\" to capture & translate 2 channels: System Audio + Microphone."
             : "Bấm \"▶ Nghe họp (Máy + Mic)\" để nhận & dịch song song 2 kênh: Audio máy (Đối phương) + Micro (Bạn).",
         Lim.Desktop.App.Localization.AppLocalization.CurrentLanguage == "en"
             ? "System audio (Other) + Microphone (You) with echo gating."
             : "Click \"▶ Nghe họp (Máy + Mic)\" to capture system audio + microphone with echo gating.")
    ];

    private double _fontSize = 22;
    private bool _showOriginal = true;
    private int _opacityStep = 1;
    private int _targetLangIdx;

    public SubtitleOverlayWindow(Func<IAiProvider>? providerFactory = null, Func<string>? modelIdProvider = null)
    {
        InitializeComponent();
        _providerFactory = providerFactory;
        _modelIdProvider = modelIdProvider;
        LinesControl.ItemsSource = _items;

        Rect workArea = SystemParameters.WorkArea;
        Left = workArea.Left + (workArea.Width - Width) / 2.0;
        Top = workArea.Bottom - Height - 44;

        _captionService.StatusChanged += status =>
            Dispatcher.BeginInvoke(() => OverlayStatusText.Text = status);
        _captionService.SegmentTranscribed += (speaker, text) =>
            _ = HandleLiveTranscriptAsync(speaker, text);

        Closed += (_, _) => _captionService.Dispose();
        RenderLines();
    }

    public void StopCaptureAndHide()
    {
        if (_captionService.IsCapturing)
        {
            _captionService.Stop();
        }

        ResetStoppedVisuals();
        Hide();
    }

    private void ResetStoppedVisuals()
    {
        ListenBtn.Content = Lim.Desktop.App.Localization.AppLocalization.T("▶ Nghe họp (Máy + Mic)", "▶ Listen (System + Mic)");
        ListenBtn.Background = new SolidColorBrush(MediaColor.FromArgb(0xAA, 0x16, 0xA3, 0x4A));
        LiveDot.Fill = new SolidColorBrush(MediaColor.FromRgb(0x94, 0xA3, 0xB8));
        OverlayStatusText.Text = Lim.Desktop.App.Localization.AppLocalization.T("Đã dừng nghe họp.", "Stopped listening.");
    }

    private async Task HandleLiveTranscriptAsync(string speaker, string originalText)
    {
        string targetLang = TargetLanguages[_targetLangIdx].LangName;
        if (_providerFactory is null || _modelIdProvider is null)
        {
            PushLine(speaker, originalText, string.Empty);
            return;
        }

        string translated = originalText;
        try
        {
            // Construct provider & read model ID on the UI thread to avoid cross-thread settings/UI access
            var (provider, modelId) = await Dispatcher.InvokeAsync(() => (_providerFactory(), _modelIdProvider()));
            string prompt = $"Dịch cực ngắn gọn, tự nhiên câu hội thoại sau sang {targetLang} (chỉ trả về duy nhất câu dịch, không giải thích):\n{originalText}";
            AiChatRequest req = new(null, modelId, [new AiChatMessage(AiRole.User, prompt)]);
            StringBuilder sb = new();
            using CancellationTokenSource cts = new(TimeSpan.FromSeconds(15));
            await foreach (AiStreamEvent evt in provider.StreamAsync(req, cts.Token))
            {
                if (evt.Kind == AiStreamEventKind.TextDelta && !string.IsNullOrEmpty(evt.Text))
                {
                    sb.Append(evt.Text);
                }
            }
            if (provider is IDisposable disp)
            {
                disp.Dispose();
            }

            string result = sb.ToString().Trim();
            if (!string.IsNullOrWhiteSpace(result))
            {
                translated = result;
            }
        }
        catch
        {
        }

        PushLine(speaker, translated, originalText);
    }

    private void ToggleLoopback_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_captionService.IsCapturing)
            {
                _captionService.Stop();
                ListenBtn.Content = "▶ Nghe họp (Máy + Mic)";
                ListenBtn.Background = new SolidColorBrush(MediaColor.FromArgb(0xAA, 0x16, 0xA3, 0x4A));
                LiveDot.Fill = new SolidColorBrush(MediaColor.FromRgb(0x94, 0xA3, 0xB8));
            }
            else
            {
                _captionService.Start();
                ListenBtn.Content = "⏹ Dừng nghe";
                ListenBtn.Background = new SolidColorBrush(MediaColor.FromArgb(0xCC, 0xDC, 0x26, 0x26));
                LiveDot.Fill = new SolidColorBrush(MediaColor.FromRgb(0x16, 0xA3, 0x4A));
            }
        }
        catch (Exception ex)
        {
            OverlayStatusText.Text = ex.Message;
        }
    }

    private void CycleTargetLang_Click(object sender, RoutedEventArgs e)
    {
        _targetLangIdx = (_targetLangIdx + 1) % TargetLanguages.Length;
        TargetLangBtn.Content = Lim.Desktop.App.Localization.AppLocalization.T(
            $"Dịch: {TargetLanguages[_targetLangIdx].Label}",
            $"Target: {TargetLanguages[_targetLangIdx].Label}");
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        nint hwnd = new WindowInteropHelper(this).Handle;
        int exStyle = GetWindowLong(hwnd, GwlExStyle);
        SetWindowLong(hwnd, GwlExStyle, exStyle | WsExNoActivate | WsExToolWindow);
    }

    public void PushLine(string speaker, string translatedText, string originalText = "")
    {
        Dispatcher.BeginInvoke(() =>
        {
            _rawLines.Add((speaker, translatedText, originalText));
            while (_rawLines.Count > 4)
            {
                _rawLines.RemoveAt(0);
            }
            RenderLines();
        });
    }

    private void RenderLines()
    {
        _items.Clear();
        Visibility origVis = _showOriginal ? Visibility.Visible : Visibility.Collapsed;
        foreach (var line in _rawLines)
        {
            Visibility lineOrigVis = _showOriginal && !string.IsNullOrWhiteSpace(line.Original) ? origVis : Visibility.Collapsed;
            _items.Add(new SubtitleLineView(line.Speaker, line.Translated, line.Original, _fontSize, lineOrigVis));
        }
    }

    private void Overlay_MouseEnter(object sender, System.Windows.Input.MouseEventArgs e) => ToolbarPanel.Opacity = 1.0;
    private void Overlay_MouseLeave(object sender, System.Windows.Input.MouseEventArgs e) => ToolbarPanel.Opacity = 0.25;

    private void Overlay_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            try
            {
                DragMove();
            }
            catch
            {
            }
        }
    }

    private void FontSmaller_Click(object sender, RoutedEventArgs e)
    {
        _fontSize = Math.Max(14, _fontSize - 2);
        RenderLines();
    }

    private void FontLarger_Click(object sender, RoutedEventArgs e)
    {
        _fontSize = Math.Min(48, _fontSize + 2);
        RenderLines();
    }

    private void CycleOpacity_Click(object sender, RoutedEventArgs e)
    {
        _opacityStep = (_opacityStep + 1) % 3;
        byte alpha = _opacityStep switch { 0 => 0x66, 1 => 0xB8, _ => 0xE6 };
        BackdropBorder.Background = new SolidColorBrush(MediaColor.FromArgb(alpha, 0x0F, 0x17, 0x2A));
    }

    private void ToggleOriginal_Click(object sender, RoutedEventArgs e)
    {
        _showOriginal = !_showOriginal;
        OrigBtn.Content = _showOriginal
            ? Lim.Desktop.App.Localization.AppLocalization.T("Lời gốc: Bật", "Original: On")
            : Lim.Desktop.App.Localization.AppLocalization.T("Lời gốc: Tắt", "Original: Off");
        RenderLines();
    }

    private void CloseOverlay_Click(object sender, RoutedEventArgs e)
    {
        StopCaptureAndHide();
    }
}
