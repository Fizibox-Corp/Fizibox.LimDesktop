using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Lim.Desktop.App.ViewModels;
using Lim.Desktop.Core.Config;
using MediaColor = System.Windows.Media.Color;
using WpfPoint = System.Windows.Point;

namespace Lim.Desktop.App.Views;

public partial class FloatingMascotWindow : Window
{
    private readonly Action _onOpenMain;
    private readonly Action _onHideRequested;
    private readonly Action? _onQuickAssist;
    private readonly Action? _onCaptureRegion;
    private readonly Action? _onRecordRegion;
    private readonly Action? _onSubtitleOverlay;
    private readonly Action? _onVoiceCommand;
    private readonly Action? _onStopSpeech;
    private readonly Action? _onOpenTasks;
    private readonly Action? _onOpenMedia;
    private readonly Action? _onOpenDocSearch;
    private readonly Action? _onOpenLanShare;
    private readonly Action? _onToggleLanguage;
    private readonly DispatcherTimer _animTimer;
    private readonly DispatcherTimer _calloutTimer;
    private readonly Random _rng = new();

    private bool _isSubtitleActive;
    private bool _isMicActive;

    private MascotMood _mood = MascotMood.Idle;
    private double _phase;
    private int _ticksUntilBlink = 95;
    private int _blinkFramesRemaining;

    private bool _isMouseDown;
    private bool _isDragging;
    private WpfPoint _dragStartScreen;
    private double _windowStartLeft;
    private double _windowStartTop;

    public FloatingMascotWindow(
        Action onOpenMain,
        Action onHideRequested,
        Action? onQuickAssist = null,
        Action? onCaptureRegion = null,
        Action? onRecordRegion = null,
        Action? onSubtitleOverlay = null,
        Action? onVoiceCommand = null,
        Action? onStopSpeech = null,
        Action? onOpenTasks = null,
        Action? onOpenMedia = null,
        Action? onOpenDocSearch = null,
        Action? onOpenLanShare = null,
        Action? onToggleLanguage = null)
    {
        InitializeComponent();
        _onOpenMain = onOpenMain;
        _onHideRequested = onHideRequested;
        _onQuickAssist = onQuickAssist;
        _onCaptureRegion = onCaptureRegion;
        _onRecordRegion = onRecordRegion;
        _onSubtitleOverlay = onSubtitleOverlay;
        _onVoiceCommand = onVoiceCommand;
        _onStopSpeech = onStopSpeech;
        _onOpenTasks = onOpenTasks;
        _onOpenMedia = onOpenMedia;
        _onOpenDocSearch = onOpenDocSearch;
        _onOpenLanShare = onOpenLanShare;
        _onToggleLanguage = onToggleLanguage;

        Rect workArea = SystemParameters.WorkArea;
        Left = workArea.Right - Width - 24;
        Top = workArea.Bottom - Height - 28;

        _animTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        _animTimer.Tick += OnAnimationTick;
        _animTimer.Start();

        _calloutTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(7) };
        _calloutTimer.Tick += (_, _) =>
        {
            _calloutTimer.Stop();
            CalloutBorder.Visibility = Visibility.Collapsed;
        };

        Closed += (_, _) =>
        {
            _animTimer.Stop();
            _calloutTimer.Stop();
        };
    }

    public void ShowSpeech(string text, MascotMood mood = MascotMood.Happy, int autoHideSeconds = 8)
    {
        Dispatcher.Invoke(() =>
        {
            // Respect user hiding the mascot — never pop back up uninvited
            if (!IsVisible)
            {
                return;
            }

            _mood = mood;
            ApplyMoodVisuals();
            CalloutText.Text = text;
            CalloutBorder.Visibility = Visibility.Visible;

            _calloutTimer.Stop();
            _calloutTimer.Interval = TimeSpan.FromSeconds(Math.Clamp(autoHideSeconds, 2, 20));
            _calloutTimer.Start();
        });
    }

    public void SetMood(MascotMood mood)
    {
        _mood = mood;
        Dispatcher.Invoke(ApplyMoodVisuals);
    }

    private void ApplyMoodVisuals()
    {
        switch (_mood)
        {
            case MascotMood.Thinking:
                AuraInnerStop.Color = MediaColor.FromRgb(0x7E, 0x53, 0x94);
                StatusDot.Fill = new SolidColorBrush(MediaColor.FromRgb(0x7E, 0x53, 0x94));
                MouthPath.Data = Geometry.Parse("M 53,70 A 3,3 0 1 1 59,70 A 3,3 0 1 1 53,70");
                break;

            case MascotMood.Happy:
                AuraInnerStop.Color = MediaColor.FromRgb(0x16, 0xA3, 0x4A);
                StatusDot.Fill = new SolidColorBrush(MediaColor.FromRgb(0x16, 0xA3, 0x4A));
                MouthPath.Data = Geometry.Parse("M 47,68 Q 56,77 65,68");
                break;

            case MascotMood.Alert:
                AuraInnerStop.Color = MediaColor.FromRgb(0xEA, 0x58, 0x0C);
                StatusDot.Fill = new SolidColorBrush(MediaColor.FromRgb(0xEA, 0x58, 0x0C));
                MouthPath.Data = Geometry.Parse("M 49,73 Q 56,68 63,73");
                break;

            default:
                AuraInnerStop.Color = MediaColor.FromRgb(0x7E, 0x53, 0x94);
                StatusDot.Fill = new SolidColorBrush(MediaColor.FromRgb(0x16, 0xA3, 0x4A));
                MouthPath.Data = Geometry.Parse("M 49,69 Q 56,75 63,69");
                break;
        }
    }

    private void OnAnimationTick(object? sender, EventArgs e)
    {
        double speed = _mood == MascotMood.Thinking ? 0.16 : 0.08;
        _phase += speed;

        BobTransform.Y = Math.Sin(_phase) * (_mood == MascotMood.Happy ? 4.2 : 2.5);
        SproutRotate.Angle = Math.Sin(_phase * 1.35) * (_mood == MascotMood.Thinking ? 11.0 : 6.0);
        AuraEllipse.Opacity = 0.22 + (Math.Sin(_phase * 0.9) + 1.0) * 0.10;

        if (_blinkFramesRemaining > 0)
        {
            _blinkFramesRemaining--;
            bool closed = _blinkFramesRemaining > 0;
            SetEyesClosed(closed);
        }
        else if (--_ticksUntilBlink <= 0)
        {
            _blinkFramesRemaining = 4;
            _ticksUntilBlink = _rng.Next(85, 170);
            SetEyesClosed(true);
        }
    }

    private void SetEyesClosed(bool closed)
    {
        double h = closed ? 2.2 : 14.0;
        double top = closed ? 56.0 : 50.0;
        LeftEye.Height = h;
        RightEye.Height = h;
        System.Windows.Controls.Canvas.SetTop(LeftEye, top);
        System.Windows.Controls.Canvas.SetTop(RightEye, top);

        Visibility shine = closed ? Visibility.Collapsed : Visibility.Visible;
        LeftEyeShine1.Visibility = shine;
        LeftEyeShine2.Visibility = shine;
        RightEyeShine1.Visibility = shine;
        RightEyeShine2.Visibility = shine;
    }

    private void Root_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _isMouseDown = true;
        _isDragging = false;
        _dragStartScreen = PointToScreen(e.GetPosition(this));
        _windowStartLeft = Left;
        _windowStartTop = Top;
        CaptureMouse();
    }

    private void Root_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_isMouseDown)
        {
            return;
        }

        WpfPoint current = PointToScreen(e.GetPosition(this));
        double dx = current.X - _dragStartScreen.X;
        double dy = current.Y - _dragStartScreen.Y;
        if (!_isDragging && (Math.Abs(dx) > 4 || Math.Abs(dy) > 4))
        {
            _isDragging = true;
        }

        if (_isDragging)
        {
            Left = _windowStartLeft + dx;
            Top = _windowStartTop + dy;
        }
    }

    private void Root_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isMouseDown)
        {
            return;
        }

        _isMouseDown = false;
        ReleaseMouseCapture();

        if (!_isDragging)
        {
            _onOpenMain();
        }
    }

    private void OpenMain_Click(object sender, RoutedEventArgs e) => _onOpenMain();
    private void StopSpeech_Click(object sender, RoutedEventArgs e)
    {
        CalloutBorder.Visibility = Visibility.Collapsed;
        _onStopSpeech?.Invoke();
    }
    private void QuickAssist_Click(object sender, RoutedEventArgs e) => _onQuickAssist?.Invoke();
    private void CaptureRegion_Click(object sender, RoutedEventArgs e) => _onCaptureRegion?.Invoke();
    private void MoodHappy_Click(object sender, RoutedEventArgs e) => SetMood(MascotMood.Happy);
    private void MoodThinking_Click(object sender, RoutedEventArgs e) => SetMood(MascotMood.Thinking);
    private void ToggleLanguage_Click(object sender, RoutedEventArgs e) => _onToggleLanguage?.Invoke();
    private void HideMascot_Click(object sender, RoutedEventArgs e) => _onHideRequested();

    public void ApplyShortcutConfig(MascotShortcutSettings config)
    {
        if (config is null)
        {
            return;
        }

        Dispatcher.BeginInvoke(() =>
        {
            SubtitleBtn.Visibility = config.ShowSubtitleButton ? Visibility.Visible : Visibility.Collapsed;
            QuickAssistBtn.Visibility = config.ShowQuickAssistButton ? Visibility.Visible : Visibility.Collapsed;
            TasksBtn.Visibility = config.ShowTasksButton ? Visibility.Visible : Visibility.Collapsed;
            MediaBtn.Visibility = config.ShowMediaButton ? Visibility.Visible : Visibility.Collapsed;
            DocSearchBtn.Visibility = config.ShowDocSearchButton ? Visibility.Visible : Visibility.Collapsed;
            LanShareBtn.Visibility = config.ShowLanShareButton ? Visibility.Visible : Visibility.Collapsed;
            RecordBtn.Visibility = config.ShowRecordButton ? Visibility.Visible : Visibility.Collapsed;
            MicButton.Visibility = config.ShowMicButton ? Visibility.Visible : Visibility.Collapsed;
            HideBtn.Visibility = config.ShowHideButton ? Visibility.Visible : Visibility.Collapsed;

            // Evenly distribute visible left-arc buttons around Lim's center so toggling any button never leaves gaps
            List<System.Windows.Controls.Border> visibleArc = [];
            if (config.ShowSubtitleButton) visibleArc.Add(SubtitleBtn);
            if (config.ShowQuickAssistButton) visibleArc.Add(QuickAssistBtn);
            if (config.ShowTasksButton) visibleArc.Add(TasksBtn);
            if (config.ShowMediaButton) visibleArc.Add(MediaBtn);
            if (config.ShowDocSearchButton) visibleArc.Add(DocSearchBtn);
            if (config.ShowLanShareButton) visibleArc.Add(LanShareBtn);
            if (config.ShowRecordButton) visibleArc.Add(RecordBtn);
            if (config.ShowMicButton) visibleArc.Add(MicButton);

            if (visibleArc.Count > 0)
            {
                const double cx = 108.0;
                const double cy = 58.0;
                const double rx = 92.0;
                const double ry = 56.0;
                const double startDeg = 132.0; // top-left (CC)
                const double endDeg = 246.0;   // bottom-left (Mic)

                for (int i = 0; i < visibleArc.Count; i++)
                {
                    double t = visibleArc.Count == 1 ? 0.5 : (double)i / (visibleArc.Count - 1);
                    double deg = startDeg + (endDeg - startDeg) * t;
                    double rad = deg * Math.PI / 180.0;
                    System.Windows.Controls.Border btn = visibleArc[i];
                    double w = double.IsNaN(btn.Width) ? 28.0 : btn.Width;
                    double h = double.IsNaN(btn.Height) ? 28.0 : btn.Height;
                    double left = Math.Clamp(cx + Math.Cos(rad) * rx - w / 2.0, 2.0, 152.0);
                    double top = Math.Clamp(cy - Math.Sin(rad) * ry - h / 2.0, 2.0, 98.0);
                    System.Windows.Controls.Canvas.SetLeft(btn, left);
                    System.Windows.Controls.Canvas.SetTop(btn, top);
                }
            }
        });
    }

    public void SetSubtitleActive(bool active)
    {
        _isSubtitleActive = active;
        Dispatcher.BeginInvoke(() =>
        {
            SubtitleBtn.Background = new SolidColorBrush(active
                ? MediaColor.FromRgb(0x7E, 0x53, 0x94)
                : MediaColor.FromArgb(0xF5, 0xFF, 0xFF, 0xFF));
            SubtitleBtnText.Foreground = new SolidColorBrush(active
                ? MediaColor.FromRgb(0xFF, 0xFF, 0xFF)
                : MediaColor.FromRgb(0x7E, 0x53, 0x94));
            SubtitleBtn.Tag = active
                ? Lim.Desktop.App.Localization.AppLocalization.T("Phụ đề họp · Đang bật", "Live Subtitles · Active")
                : Lim.Desktop.App.Localization.AppLocalization.T("Phụ đề họp (Ctrl+Alt+M)", "Live Subtitles (Ctrl+Alt+M)");
        });
    }

    public void SetMicActive(bool active)
    {
        _isMicActive = active;
        Dispatcher.BeginInvoke(() =>
        {
            MicButton.Background = new SolidColorBrush(active
                ? MediaColor.FromRgb(0x16, 0xA3, 0x4A)
                : MediaColor.FromRgb(0x7E, 0x53, 0x94));
            MicButton.Tag = active
                ? Lim.Desktop.App.Localization.AppLocalization.T("Đang nghe lệnh của bạn…", "Listening for your command…")
                : Lim.Desktop.App.Localization.AppLocalization.T("Nói chuyện / Ngắt lời Lim", "Push-to-Talk / Interrupt Lim");
        });
    }

    private void RadialBtn_MouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (sender is System.Windows.Controls.Border b)
        {
            if (b.RenderTransform is ScaleTransform st)
            {
                st.ScaleX = 1.15;
                st.ScaleY = 1.15;
            }

            b.BorderThickness = new Thickness(2.0);
            if (b == HideBtn)
            {
                b.Background = new SolidColorBrush(MediaColor.FromRgb(0xFE, 0xE2, 0xE2));
                b.BorderBrush = new SolidColorBrush(MediaColor.FromRgb(0xDC, 0x26, 0x26));
            }

            if (b.Tag is string label && !string.IsNullOrWhiteSpace(label))
            {
                ActionHintText.Text = label;
                ActionHintBadge.Visibility = Visibility.Visible;
            }
        }
    }

    private void RadialBtn_MouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (sender is System.Windows.Controls.Border b)
        {
            if (b.RenderTransform is ScaleTransform st)
            {
                st.ScaleX = 1.0;
                st.ScaleY = 1.0;
            }

            b.BorderThickness = new Thickness(b == MicButton ? 1.6 : 1.3);
            if (b == HideBtn)
            {
                b.Background = new SolidColorBrush(MediaColor.FromArgb(0xE8, 0xFF, 0xFF, 0xFF));
                b.BorderBrush = new SolidColorBrush(MediaColor.FromRgb(0x94, 0xA3, 0xB8));
            }
            else if (b == SubtitleBtn)
            {
                SetSubtitleActive(_isSubtitleActive);
            }
            else if (b == MicButton)
            {
                SetMicActive(_isMicActive);
            }
        }

        ActionHintBadge.Visibility = Visibility.Collapsed;
    }

    private static void PulseButtonPress(object sender)
    {
        if (sender is not System.Windows.Controls.Border b || b.RenderTransform is not ScaleTransform st)
        {
            return;
        }

        st.ScaleX = 0.88;
        st.ScaleY = 0.88;
        DispatcherTimer t = new() { Interval = TimeSpan.FromMilliseconds(150) };
        t.Tick += (_, _) =>
        {
            t.Stop();
            st.ScaleX = b.IsMouseOver ? 1.15 : 1.0;
            st.ScaleY = b.IsMouseOver ? 1.15 : 1.0;
        };
        t.Start();
    }

    private void MicButton_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        PulseButtonPress(sender);
        SetMicActive(true);
        _onVoiceCommand?.Invoke();
        DispatcherTimer resetTimer = new() { Interval = TimeSpan.FromSeconds(10) };
        resetTimer.Tick += (_, _) =>
        {
            resetTimer.Stop();
            SetMicActive(false);
        };
        resetTimer.Start();
    }

    private void QuickAssistBtn_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        PulseButtonPress(sender);
        _onQuickAssist?.Invoke();
    }

    private void TasksBtn_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        PulseButtonPress(sender);
        _onOpenTasks?.Invoke();
    }

    private void MediaBtn_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        PulseButtonPress(sender);
        _onOpenMedia?.Invoke();
    }

    private void DocSearchBtn_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        PulseButtonPress(sender);
        _onOpenDocSearch?.Invoke();
    }

    private void LanShareBtn_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        PulseButtonPress(sender);
        _onOpenLanShare?.Invoke();
    }

    private void HideBtn_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        PulseButtonPress(sender);
        _onHideRequested();
    }

    private void CaptureBtn_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        PulseButtonPress(sender);
        _onCaptureRegion?.Invoke();
    }

    private void RecordBtn_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        PulseButtonPress(sender);
        _onRecordRegion?.Invoke();
    }

    private void SubtitleBtn_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        PulseButtonPress(sender);
        _onSubtitleOverlay?.Invoke();
    }
}
