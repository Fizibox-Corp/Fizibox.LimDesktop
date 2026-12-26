using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Lim.Desktop.Core.Config;
using WpfPoint = System.Windows.Point;

namespace Lim.Desktop.App.Views;

public partial class RegionCaptureWindow : Window
{
    private WpfPoint _startDip;
    private bool _selecting;

    public string? SavedImagePath { get; private set; }
    public System.Drawing.Rectangle? CapturedScreenBounds { get; private set; }
    public bool SaveImageOnSelect { get; set; } = true;

    public RegionCaptureWindow()
    {
        InitializeComponent();
        Left = SystemParameters.VirtualScreenLeft;
        Top = SystemParameters.VirtualScreenTop;
        Width = SystemParameters.VirtualScreenWidth;
        Height = SystemParameters.VirtualScreenHeight;
    }

    private void Window_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close();
        }
    }

    private void Canvas_MouseDown(object sender, MouseButtonEventArgs e)
    {
        _startDip = e.GetPosition(OverlayCanvas);
        _selecting = true;
        SelectionRect.Visibility = Visibility.Visible;
        SizeBadge.Visibility = Visibility.Visible;
        UpdateSelection(_startDip);
        CaptureMouse();
    }

    private void Canvas_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (_selecting)
        {
            UpdateSelection(e.GetPosition(OverlayCanvas));
        }
    }

    private void Canvas_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_selecting)
        {
            return;
        }

        _selecting = false;
        ReleaseMouseCapture();

        WpfPoint endDip = e.GetPosition(OverlayCanvas);
        double x = Math.Min(_startDip.X, endDip.X);
        double y = Math.Min(_startDip.Y, endDip.Y);
        double w = Math.Abs(endDip.X - _startDip.X);
        double h = Math.Abs(endDip.Y - _startDip.Y);

        if (w < 8 || h < 8)
        {
            Close();
            return;
        }

        // Make overlay fully transparent instead of calling Hide() (which ends ShowDialog prematurely)
        Opacity = 0;
        SelectionRect.Visibility = Visibility.Collapsed;
        SizeBadge.Visibility = Visibility.Collapsed;
        UpdateLayout();
        Thread.Sleep(60);

        DpiScale dpi = VisualTreeHelper.GetDpi(this);
        int pxX = (int)Math.Round((Left + x) * dpi.DpiScaleX);
        int pxY = (int)Math.Round((Top + y) * dpi.DpiScaleY);
        int pxW = Math.Max(1, (int)Math.Round(w * dpi.DpiScaleX));
        int pxH = Math.Max(1, (int)Math.Round(h * dpi.DpiScaleY));
        CapturedScreenBounds = new System.Drawing.Rectangle(pxX, pxY, pxW, pxH);

        if (!SaveImageOnSelect)
        {
            Close();
            return;
        }

        string capturesDir = Path.Combine(AppPaths.WorkspaceDirectory, "captures");
        Directory.CreateDirectory(capturesDir);
        string filePath = Path.Combine(capturesDir, $"region-{DateTime.UtcNow:yyyyMMdd-HHmmss}.png");

        using Bitmap bmp = new(pxW, pxH);
        using Graphics g = Graphics.FromImage(bmp);
        g.CopyFromScreen(pxX, pxY, 0, 0, new System.Drawing.Size(pxW, pxH));
        bmp.Save(filePath, ImageFormat.Png);

        try
        {
            System.Windows.Forms.Clipboard.SetImage(bmp);
        }
        catch
        {
        }

        SavedImagePath = filePath;
        Close();
    }

    private void UpdateSelection(WpfPoint current)
    {
        double x = Math.Min(_startDip.X, current.X);
        double y = Math.Min(_startDip.Y, current.Y);
        double w = Math.Abs(current.X - _startDip.X);
        double h = Math.Abs(current.Y - _startDip.Y);

        Canvas.SetLeft(SelectionRect, x);
        Canvas.SetTop(SelectionRect, y);
        SelectionRect.Width = w;
        SelectionRect.Height = h;

        SizeLabel.Text = $"{(int)w} × {(int)h} px";
        Canvas.SetLeft(SizeBadge, x);
        Canvas.SetTop(SizeBadge, Math.Max(4, y - 28));
    }
}
