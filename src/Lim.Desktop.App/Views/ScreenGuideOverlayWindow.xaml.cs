using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Lim.Desktop.App.Views;

public partial class ScreenGuideOverlayWindow : Window
{
    private const int GwlExStyle = -20;
    private const int WsExTransparent = 0x00000020;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExNoActivate = 0x08000000;

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(nint hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(nint hWnd, int nIndex, int dwNewLong);

    private readonly DispatcherTimer _hideTimer;

    public ScreenGuideOverlayWindow()
    {
        InitializeComponent();
        Left = SystemParameters.VirtualScreenLeft;
        Top = SystemParameters.VirtualScreenTop;
        Width = SystemParameters.VirtualScreenWidth;
        Height = SystemParameters.VirtualScreenHeight;

        _hideTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4.5) };
        _hideTimer.Tick += (_, _) =>
        {
            _hideTimer.Stop();
            Hide();
        };
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        nint hwnd = new WindowInteropHelper(this).Handle;
        int exStyle = GetWindowLong(hwnd, GwlExStyle);
        SetWindowLong(hwnd, GwlExStyle, exStyle | WsExTransparent | WsExToolWindow | WsExNoActivate);
    }

    public void HighlightScreenRect(int x, int y, int width, int height, string label)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (!IsVisible)
            {
                Show();
            }

            double dpiScaleX = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
            double dpiScaleY = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;

            double dipX = (x / dpiScaleX) - Left;
            double dipY = (y / dpiScaleY) - Top;
            double dipW = Math.Max(32, width / dpiScaleX);
            double dipH = Math.Max(24, height / dpiScaleY);

            Canvas.SetLeft(TargetFrame, Math.Max(0, dipX - 4));
            Canvas.SetTop(TargetFrame, Math.Max(0, dipY - 4));
            TargetFrame.Width = dipW + 8;
            TargetFrame.Height = dipH + 8;
            TargetFrame.Visibility = Visibility.Visible;

            LabelText.Text = label;
            Canvas.SetLeft(LabelBadge, Math.Max(8, dipX));
            Canvas.SetTop(LabelBadge, Math.Max(8, dipY - 38));
            LabelBadge.Visibility = Visibility.Visible;

            _hideTimer.Stop();
            _hideTimer.Start();
        });
    }
}
