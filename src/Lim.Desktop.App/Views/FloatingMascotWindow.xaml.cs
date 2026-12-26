using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Lim.Desktop.App.ViewModels;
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
    private readonly DispatcherTimer _animTimer;
    private readonly DispatcherTimer _calloutTimer;
    private readonly Random _rng = new();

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
        Action? onStopSpeech = null)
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
    private void HideMascot_Click(object sender, RoutedEventArgs e) => _onHideRequested();

    private void MicButton_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        _onVoiceCommand?.Invoke();
    }

    private void QuickAssistBtn_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        _onQuickAssist?.Invoke();
    }

    private void CaptureBtn_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        _onCaptureRegion?.Invoke();
    }

    private void RecordBtn_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        _onRecordRegion?.Invoke();
    }

    private void SubtitleBtn_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        _onSubtitleOverlay?.Invoke();
    }
}
