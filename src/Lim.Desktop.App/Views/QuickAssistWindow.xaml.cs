using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using Lim.Desktop.Core.Ai;
using Lim.Desktop.Voice;
using Wpf.Ui.Controls;

namespace Lim.Desktop.App.Views;

public partial class QuickAssistWindow : FluentWindow
{
    private const byte VkControl = 0x11;
    private const byte VkV = 0x56;
    private const uint KeyEventFKeyUp = 0x0002;

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint hWnd);

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, nuint dwExtraInfo);

    private readonly Func<IAiProvider> _providerFactory;
    private readonly Func<string> _modelIdProvider;
    private readonly TextToSpeechService _tts;
    private readonly Action _onRegionCapture;
    private readonly Action? _onSuppressClipboard;
    private CancellationTokenSource? _cts;
    private string? _capturedImagePath;
    private nint _sourceWindowHwnd;

    public QuickAssistWindow(
        Func<IAiProvider> providerFactory,
        Func<string> modelIdProvider,
        TextToSpeechService tts,
        Action onRegionCapture,
        Action? onSuppressClipboard = null)
    {
        InitializeComponent();
        _providerFactory = providerFactory;
        _modelIdProvider = modelIdProvider;
        _tts = tts;
        _onRegionCapture = onRegionCapture;
        _onSuppressClipboard = onSuppressClipboard;

        Closing += (_, e) =>
        {
            _cts?.Cancel();
            _tts.Stop();
            e.Cancel = true;
            Hide();
        };
    }

    public void OpenWithClipboard(nint sourceHwnd = 0, string? explicitText = null, bool autoRun = false)
    {
        if (sourceHwnd != 0)
        {
            _sourceWindowHwnd = sourceHwnd;
        }

        if (!string.IsNullOrWhiteSpace(explicitText))
        {
            InputBox.Text = explicitText.Trim();
        }
        else
        {
            try
            {
                if (System.Windows.Clipboard.ContainsText())
                {
                    string clip = System.Windows.Clipboard.GetText().Trim();
                    if (!string.IsNullOrEmpty(clip))
                    {
                        InputBox.Text = clip;
                    }
                }
            }
            catch
            {
            }
        }

        Show();
        Activate();
        if (autoRun)
        {
            _ = ExecuteAssistAsync();
        }
    }

    public void NotifyCapturedImage(string savedPath)
    {
        _capturedImagePath = savedPath;
        try
        {
            BitmapImage bmp = new();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.UriSource = new Uri(savedPath, UriKind.Absolute);
            bmp.EndInit();
            bmp.Freeze();
            CapturedPreview.Source = bmp;
        }
        catch
        {
        }

        CapturedImageTitle.Text = $"Ảnh chụp: {Path.GetFileName(savedPath)}";
        CapturedImageBar.Visibility = Visibility.Visible;
        StatusLabel.Text = "Đã chụp vùng màn hình — đang gửi ảnh cho Lim xử lý…";
        Show();
        Activate();
        _ = ExecuteAssistAsync();
    }

    public static string BuildPrompt(string taskTag, string targetLang, string sourceText, bool hasImage = false)
    {
        if (hasImage)
        {
            string extra = string.IsNullOrWhiteSpace(sourceText) ? "" : $"\nGhi chú thêm của người dùng: {sourceText}";
            return taskTag switch
            {
                "summarize" => $"Hãy đọc toàn bộ chữ và nội dung trong ảnh đính kèm rồi tóm tắt ngắn gọn các ý chính bằng {targetLang}.{extra}",
                "analyze" => $"Hãy đọc nội dung trong ảnh đính kèm và phân tích bằng {targetLang} gồm: (1) Nội dung chính, (2) Điểm quan trọng, (3) Việc cần làm hoặc gợi ý trả lời.{extra}",
                _ => $"Hãy đọc toàn bộ văn bản trong ảnh đính kèm và dịch tự nhiên, chính xác sang {targetLang}. Trình bày rõ ràng bản dịch.{extra}"
            };
        }

        return taskTag switch
        {
            "summarize" => $"Hãy tóm tắt ngắn gọn các ý chính của đoạn văn sau bằng {targetLang}:\n\n{sourceText}",
            "analyze" => $"Hãy phân tích nội dung sau bằng {targetLang} gồm: (1) Nội dung chính, (2) Điểm quan trọng, (3) Việc cần làm hoặc gợi ý trả lời:\n\n{sourceText}",
            _ => $"Hãy dịch tự nhiên, chính xác đoạn văn sau sang {targetLang}. Chỉ trả về bản dịch:\n\n{sourceText}"
        };
    }

    private void Run_Click(object sender, RoutedEventArgs e) => _ = ExecuteAssistAsync();

    private string _rawOutput = string.Empty;

    private void SetOutputMarkdown(string markdown)
    {
        _rawOutput = markdown;
        MarkdownRichText.SetMarkdown(OutputBox, markdown);
    }

    private void ClearImage_Click(object sender, RoutedEventArgs e)
    {
        _capturedImagePath = null;
        CapturedPreview.Source = null;
        CapturedImageBar.Visibility = Visibility.Collapsed;
    }

    private async Task ExecuteAssistAsync()
    {
        string text = InputBox.Text.Trim();
        bool hasImage = !string.IsNullOrWhiteSpace(_capturedImagePath) && File.Exists(_capturedImagePath);
        if (string.IsNullOrEmpty(text) && !hasImage)
        {
            StatusLabel.Text = "Vui lòng nhập văn bản hoặc bấm Chụp vùng màn hình.";
            return;
        }

        string taskTag = (TaskCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "translate";
        string lang = (LangCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Tiếng Việt";
        string prompt = BuildPrompt(taskTag, lang, text, hasImage);

        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        SetOutputMarkdown(Lim.Desktop.App.Localization.AppLocalization.T("Đang suy nghĩ…", "Thinking…"));
        StatusLabel.Text = Lim.Desktop.App.Localization.AppLocalization.CurrentLanguage == "en"
            ? (hasImage ? "Lim is reading image & thinking…" : "Lim is thinking…")
            : (hasImage ? "Lim đang đọc ảnh & suy nghĩ…" : "Lim đang suy nghĩ…");
        RunButton.IsEnabled = false;

        try
        {
            IAiProvider provider = _providerFactory();
            IReadOnlyList<string>? images = hasImage ? [_capturedImagePath!] : null;
            AiChatRequest req = new(null, _modelIdProvider(), [new AiChatMessage(AiRole.User, prompt, ImagePaths: images)]);
            bool hasRealText = false;
            int thinkingChars = 0;

            await foreach (AiStreamEvent evt in provider.StreamAsync(req, _cts.Token))
            {
                if (evt.Kind == AiStreamEventKind.ThinkingDelta && !string.IsNullOrEmpty(evt.Text))
                {
                    thinkingChars += evt.Text.Length;
                    if (!hasRealText)
                    {
                        StatusLabel.Text = Lim.Desktop.App.Localization.AppLocalization.CurrentLanguage == "en"
                            ? $"Lim is thinking… ({thinkingChars} chars)"
                            : $"Lim đang suy nghĩ… ({thinkingChars} ký tự)";
                    }
                }
                else if (evt.Kind == AiStreamEventKind.TextDelta && !string.IsNullOrEmpty(evt.Text))
                {
                    if (!hasRealText)
                    {
                        SetOutputMarkdown(string.Empty);
                        hasRealText = true;
                        StatusLabel.Text = Lim.Desktop.App.Localization.AppLocalization.T("Lim đang trả lời…", "Lim is responding…");
                    }
                    SetOutputMarkdown(_rawOutput + evt.Text);
                }
                else if (evt.Kind == AiStreamEventKind.Error)
                {
                    SetOutputMarkdown($"[Lỗi] {evt.ErrorMessage ?? evt.ErrorCode}");
                    hasRealText = true;
                    StatusLabel.Text = $"Lỗi: {evt.ErrorMessage ?? evt.ErrorCode}";
                }
            }

            if (!hasRealText)
            {
                SetOutputMarkdown("[Thông báo] Mô hình không trả về nội dung văn bản.");
            }

            if (StatusLabel.Text.StartsWith("Lim đang", StringComparison.Ordinal))
            {
                StatusLabel.Text = "Hoàn tất";
            }

            if (provider is IDisposable disp)
            {
                disp.Dispose();
            }
        }
        catch (OperationCanceledException)
        {
            StatusLabel.Text = "Đã huỷ";
        }
        catch (Exception ex)
        {
            StatusLabel.Text = $"Lỗi: {ex.Message}";
        }
        finally
        {
            RunButton.IsEnabled = true;
        }
    }

    private void CaptureRegion_Click(object sender, RoutedEventArgs e) => _onRegionCapture();

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_rawOutput))
        {
            _onSuppressClipboard?.Invoke();
            System.Windows.Clipboard.SetText(_rawOutput);
            StatusLabel.Text = Lim.Desktop.App.Localization.AppLocalization.T("Đã sao chép kết quả vào Clipboard.", "Copied result to clipboard.");
        }
    }

    private async void ReplaceSource_Click(object sender, RoutedEventArgs e)
    {
        string result = _rawOutput.Trim();
        if (string.IsNullOrWhiteSpace(result))
        {
            StatusLabel.Text = "Chưa có kết quả để thay thế.";
            return;
        }

        _onSuppressClipboard?.Invoke();
        System.Windows.Clipboard.SetText(result);
        Hide();

        if (_sourceWindowHwnd != 0)
        {
            SetForegroundWindow(_sourceWindowHwnd);
            await Task.Delay(120);
            keybd_event(VkControl, 0, 0, 0);
            keybd_event(VkV, 0, 0, 0);
            keybd_event(VkV, 0, KeyEventFKeyUp, 0);
            keybd_event(VkControl, 0, KeyEventFKeyUp, 0);
        }
    }

    private void Speak_Click(object sender, RoutedEventArgs e)
    {
        string toSpeak = !string.IsNullOrWhiteSpace(_rawOutput) ? _rawOutput : InputBox.Text;
        if (!string.IsNullOrWhiteSpace(toSpeak))
        {
            _tts.SpeakAsync(toSpeak);
        }
    }

    private void StopSpeak_Click(object sender, RoutedEventArgs e) => _tts.Stop();

    private void Close_Click(object sender, RoutedEventArgs e) => Hide();
}
