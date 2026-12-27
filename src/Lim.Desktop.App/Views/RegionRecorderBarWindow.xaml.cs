using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Lim.Desktop.Core.Config;

namespace Lim.Desktop.App.Views;

public partial class RegionRecorderBarWindow : Window
{
    private readonly Rectangle _captureBounds;
    private readonly DispatcherTimer _timer;
    private readonly DateTimeOffset _startedAt = DateTimeOffset.UtcNow;
    private readonly string _outputDir;

    public List<string> CapturedFrames { get; } = [];
    public bool WasCanceled { get; private set; }

    public RegionRecorderBarWindow(Rectangle captureBounds)
    {
        InitializeComponent();
        _captureBounds = captureBounds;
        _outputDir = Path.Combine(AppPaths.WorkspaceDirectory, "captures", $"rec-{DateTime.UtcNow:yyyyMMdd-HHmmss}");
        Directory.CreateDirectory(_outputDir);

        Rect workArea = SystemParameters.WorkArea;
        Left = workArea.Left + (workArea.Width - Width) / 2.0;
        Top = workArea.Top + 18;

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
        _timer.Tick += OnCaptureTick;
        _timer.Start();

        CaptureOneFrame();
    }

    private void OnCaptureTick(object? sender, EventArgs e)
    {
        TimeSpan elapsed = DateTimeOffset.UtcNow - _startedAt;
        if (CapturedFrames.Count >= 6 || elapsed.TotalSeconds >= 15)
        {
            _timer.Stop();
            Close();
            return;
        }

        CaptureOneFrame();
        TimerLabel.Text = Lim.Desktop.App.Localization.AppLocalization.CurrentLanguage == "en"
            ? $"Recording {elapsed:mm\\:ss} ({CapturedFrames.Count} frames)"
            : $"Đang quay {elapsed:mm\\:ss} ({CapturedFrames.Count} khung)";
    }

    private void CaptureOneFrame()
    {
        try
        {
            string file = Path.Combine(_outputDir, $"frame-{CapturedFrames.Count + 1:D2}.png");
            using Bitmap bmp = new(_captureBounds.Width, _captureBounds.Height);
            using Graphics g = Graphics.FromImage(bmp);
            g.CopyFromScreen(_captureBounds.Location, System.Drawing.Point.Empty, _captureBounds.Size);
            bmp.Save(file, ImageFormat.Png);
            CapturedFrames.Add(file);
        }
        catch
        {
        }
    }

    private void Stop_Click(object sender, RoutedEventArgs e)
    {
        _timer.Stop();
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        _timer.Stop();
        WasCanceled = true;
        CapturedFrames.Clear();
        Close();
    }

    private void Bar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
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
}
