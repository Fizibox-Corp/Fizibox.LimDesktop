using System.Drawing;
using System.Windows;
using System.Windows.Interop;
using Lim.Desktop.App.Services;
using Lim.Desktop.App.ViewModels;
using Lim.Desktop.App.Views;
using Lim.Desktop.Core.Config;
using Lim.Desktop.Core.Productivity;
using Lim.Desktop.Core.Security;
using Lim.Desktop.Core.Storage;
using Lim.Desktop.Tools.Execution;
using Lim.Desktop.Tools.Policy;
using Lim.Desktop.Tools.Sandbox;
using Lim.Desktop.Tools.Security;
using Lim.Desktop.Voice;
using Wpf.Ui.Appearance;
using Forms = System.Windows.Forms;
using MediaColor = System.Windows.Media.Color;

namespace Lim.Desktop.App;

public partial class App : System.Windows.Application
{
    private const string SingleInstanceMutexName = @"Local\Fizibox.LimDesktop.SingleInstance.v1";
    private const string WakeEventName = @"Local\Fizibox.LimDesktop.WakeEvent.v1";

    private Mutex? _singleInstanceMutex;
    private EventWaitHandle? _wakeEvent;
    private CancellationTokenSource? _wakeLoopCts;
    private Forms.NotifyIcon? _trayIcon;
    private MainWindow? _mainWindow;
    private MainViewModel? _mainViewModel;
    private FloatingMascotWindow? _mascotWindow;
    private QuickAssistWindow? _quickAssistWindow;
    private SubtitleOverlayWindow? _subtitleOverlay;
    private ScreenGuideOverlayWindow? _guideOverlay;
    private TasksCalendarWindow? _tasksWindow;
    private MediaDownloaderWindow? _mediaWindow;
    private DocumentSearchWindow? _docSearchWindow;
    private LanShareWindow? _lanShareWindow;
    private GlobalHotkeyService? _hotkeys;
    private ClipboardWatchService? _clipboardWatch;
    private TextToSpeechService? _tts;
    private WindowsSessionMonitor? _sessionMonitor;
    private ActiveToolRegistry? _activeTools;
    private bool _exiting;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _singleInstanceMutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out bool createdNew);
        if (!createdNew)
        {
            try
            {
                using EventWaitHandle existingWake = EventWaitHandle.OpenExisting(WakeEventName);
                existingWake.Set();
            }
            catch
            {
            }

            Shutdown(0);
            return;
        }

        _wakeEvent = new EventWaitHandle(false, EventResetMode.AutoReset, WakeEventName);
        _wakeLoopCts = new CancellationTokenSource();
        StartWakeListener(_wakeLoopCts.Token);

        try
        {
            // Fizibox Design System v3.1 Section 5.2: apply Luna brand purple accent app-wide once
            ApplicationThemeManager.Apply(ApplicationTheme.Light);
            ApplicationAccentColorManager.Apply(MediaColor.FromRgb(0x7E, 0x53, 0x94), ApplicationTheme.Light);

            AppSettingsStore settingsStore = new();
            DpapiSecretStore secretStore = new();
            SqliteConversationStore conversationStore = new();
            SqliteProductivityStore productivityStore = new();
            JsonlAuditLogger auditLogger = new();
            DispatcherUnhandledException += (_, args) =>
            {
                auditLogger.Record("app", "ui.unhandled_exception", "error", args.Exception.Message);
                System.Windows.MessageBox.Show(
                    $"Đã xảy ra lỗi ngoài ý muốn:\n{args.Exception.Message}",
                    "Fizibox Lim Desktop",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                args.Handled = true;
            };
            RegistryEnterprisePolicyReader policyReader = new();
            EnterpriseToolPolicy enterprisePolicy = policyReader.Read();
            ToolPolicyEngine policyEngine = new(policyReader);
            PathSandbox sandbox = new(AppPaths.WorkspaceDirectory);
            sandbox.ApplyEnterpriseOverride(enterprisePolicy.AllowedDirectoriesOverride);
            _activeTools = new ActiveToolRegistry();
            WindowsHelloVerifier helloVerifier = new();
            _sessionMonitor = new WindowsSessionMonitor(_activeTools, auditLogger);
            LocalToolExecutor toolExecutor = new(
                sandbox,
                policyEngine,
                _activeTools,
                helloVerifier,
                auditLogger,
                isSessionLockedProvider: () => _sessionMonitor?.IsSessionLocked ?? false,
                productivityStore: productivityStore);

            MainViewModel vm = new(
                settingsStore,
                secretStore,
                conversationStore,
                auditLogger,
                policyReader,
                policyEngine,
                sandbox,
                _activeTools,
                helloVerifier,
                toolExecutor,
                productivityStore);
            _mainViewModel = vm;
            await vm.InitializeAsync();

            _mainWindow = new MainWindow(vm);
            vm.OwnerHwndProvider = () => _mainWindow is null ? 0 : new WindowInteropHelper(_mainWindow).Handle;
            vm.HighlightTargetRequested = (x, y, w, h, label) => Dispatcher.BeginInvoke(() =>
            {
                _guideOverlay ??= new ScreenGuideOverlayWindow();
                _guideOverlay.HighlightScreenRect(x, y, w, h, label);
            });
            var (ttsEndpoint, ttsModel, ttsVoice) = vm.GetTtsConfig();
            _tts = new TextToSpeechService
            {
                ApiEndpoint = ttsEndpoint,
                ApiModel = ttsModel,
                ApiVoice = ttsVoice,
                // Use dedicated TTS secret key bound to the exact TTS endpoint origin
                ApiKeyProvider = () =>
                {
                    string? ep = vm.GetTtsConfig().Endpoint;
                    string? key = secretStore.Get("tts.api_key");
                    string? boundOrigin = secretStore.Get("tts.api_key_origin");
                    if (string.IsNullOrWhiteSpace(ep) || string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(boundOrigin))
                    {
                        return null;
                    }

                    try
                    {
                        string currentOrigin = Lim.Desktop.Providers.Byom.ByomAiProvider.GetEndpointOrigin(
                            Lim.Desktop.Providers.Byom.ByomAiProvider.ValidateAndNormalizeEndpoint(ep));
                        return string.Equals(boundOrigin, currentOrigin, StringComparison.OrdinalIgnoreCase) ? key : null;
                    }
                    catch
                    {
                        return null;
                    }
                }
            };
            _tts.WarmUpInBackground();

            void OpenQuickAssist(nint sourceHwnd, string? explicitText, bool autoRun) => Dispatcher.Invoke(() =>
            {
                _quickAssistWindow ??= new QuickAssistWindow(
                    vm.BuildActiveProvider,
                    vm.GetFastModelId,
                    _tts,
                    CaptureRegion,
                    onSuppressClipboard: () => _clipboardWatch?.SuppressBriefly());
                _quickAssistWindow.OpenWithClipboard(sourceHwnd, explicitText, autoRun);
            });

            void OpenTasksWindow() => Dispatcher.Invoke(() =>
            {
                _tasksWindow ??= new TasksCalendarWindow(vm);
                _tasksWindow.Show();
                if (_tasksWindow.WindowState == WindowState.Minimized)
                {
                    _tasksWindow.WindowState = WindowState.Normal;
                }
                _tasksWindow.Activate();
            });

            void OpenMediaWindow() => Dispatcher.Invoke(() =>
            {
                _mediaWindow ??= new MediaDownloaderWindow(vm);
                _mediaWindow.Show();
                if (_mediaWindow.WindowState == WindowState.Minimized)
                {
                    _mediaWindow.WindowState = WindowState.Normal;
                }
                _mediaWindow.Activate();
            });

            void OpenDocSearchWindow() => Dispatcher.Invoke(() =>
            {
                _docSearchWindow ??= new DocumentSearchWindow(vm);
                _docSearchWindow.Show();
                if (_docSearchWindow.WindowState == WindowState.Minimized)
                {
                    _docSearchWindow.WindowState = WindowState.Normal;
                }
                _docSearchWindow.Activate();
            });

            void OpenLanShareWindow() => Dispatcher.Invoke(() =>
            {
                _lanShareWindow ??= new LanShareWindow(vm);
                _lanShareWindow.Show();
                if (_lanShareWindow.WindowState == WindowState.Minimized)
                {
                    _lanShareWindow.WindowState = WindowState.Normal;
                }
                _lanShareWindow.Activate();
            });

            vm.OpenTasksWindowRequested = OpenTasksWindow;
            vm.OpenMediaWindowRequested = OpenMediaWindow;
            vm.OpenDocSearchWindowRequested = OpenDocSearchWindow;
            vm.OpenLanShareWindowRequested = OpenLanShareWindow;

            void CaptureRegion() => Dispatcher.Invoke(() =>
            {
                RegionCaptureWindow cap = new();
                cap.ShowDialog();
                if (!string.IsNullOrWhiteSpace(cap.SavedImagePath))
                {
                    auditLogger.Record("productivity", "region.capture", "succeeded", cap.SavedImagePath);
                    _quickAssistWindow ??= new QuickAssistWindow(
                        vm.BuildActiveProvider,
                        vm.GetActiveModelId,
                        _tts,
                        CaptureRegion,
                        onSuppressClipboard: () => _clipboardWatch?.SuppressBriefly());
                    _quickAssistWindow.NotifyCapturedImage(cap.SavedImagePath);
                }
            });

            void ToggleSubtitleOverlay() => Dispatcher.Invoke(() =>
            {
                _subtitleOverlay ??= new SubtitleOverlayWindow(vm.BuildActiveProvider, vm.GetFastModelId);
                if (_subtitleOverlay.IsVisible)
                {
                    _subtitleOverlay.StopCaptureAndHide();
                    _mascotWindow?.SetSubtitleActive(false);
                }
                else
                {
                    _subtitleOverlay.Show();
                    _mascotWindow?.SetSubtitleActive(true);
                }
            });

        void RecordRegion() => Dispatcher.Invoke(() =>
        {
            RegionCaptureWindow selector = new() { SaveImageOnSelect = false };
            selector.ShowDialog();
            if (selector.CapturedScreenBounds is not { Width: >= 8, Height: >= 8 } bounds)
            {
                return;
            }

            RegionRecorderBarWindow recorder = new(bounds);
            recorder.ShowDialog();
            if (!recorder.WasCanceled && recorder.CapturedFrames.Count > 0)
            {
                auditLogger.Record("productivity", "region.record", "succeeded", $"{recorder.CapturedFrames.Count} frames");
                vm.AddCapturedAttachments(
                    recorder.CapturedFrames,
                    Lim.Desktop.App.Localization.AppLocalization.CurrentLanguage == "en"
                        ? "Please examine this sequence of screen-recording frames and analyze what is happening."
                        : "Hãy xem chuỗi khung hình quay màn hình này và phân tích các bước / vấn đề đang diễn ra.");
                ShowMainWindow();
            }
        });

        vm.QuickAssistRequested = () => OpenQuickAssist(ClipboardWatchService.GetForegroundWindow(), null, false);
        vm.RegionCaptureRequested = CaptureRegion;
        vm.RegionRecordRequested = RecordRegion;
        vm.SubtitleOverlayToggleRequested = ToggleSubtitleOverlay;
        vm.SpeakReplyRequested = text => _tts?.SpeakAsync(text);
        vm.EnqueueSpeakSentenceRequested = sentence => _tts?.EnqueueSentence(sentence);
        vm.StopSpeakRequested = () => _tts?.Stop();

        _mainWindow.Closing += (_, args) =>
        {
            if (!_exiting)
            {
                args.Cancel = true;
                _mainWindow.Hide();
            }
        };

        _mascotWindow = new FloatingMascotWindow(
            onOpenMain: ShowMainWindow,
            onHideRequested: () => vm.IsMascotVisible = false,
            onQuickAssist: () => OpenQuickAssist(ClipboardWatchService.GetForegroundWindow(), null, false),
            onCaptureRegion: CaptureRegion,
            onRecordRegion: RecordRegion,
            onSubtitleOverlay: ToggleSubtitleOverlay,
            onVoiceCommand: () => vm.ListenForCommandNowCommand.Execute(null),
            onStopSpeech: () => vm.StopStreamingCommand.Execute(null),
            onOpenTasks: OpenTasksWindow,
            onOpenMedia: OpenMediaWindow,
            onOpenDocSearch: OpenDocSearchWindow,
            onOpenLanShare: OpenLanShareWindow,
            onToggleLanguage: () => vm.ToggleLanguageCommand.Execute(null));

        vm.MascotMoodChanged += mood => _mascotWindow?.SetMood(mood);
        vm.MascotSpeechRequested += (text, mood, sec) => _mascotWindow?.ShowSpeech(text, mood, sec);
        vm.MascotShortcutsChanged += cfg => _mascotWindow?.ApplyShortcutConfig(cfg);
        _mascotWindow.ApplyShortcutConfig(vm.GetMascotShortcuts());
        vm.MascotVisibilityRequested += visible =>
        {
            if (_mascotWindow is null)
            {
                return;
            }

            if (visible)
            {
                _mascotWindow.Show();
            }
            else
            {
                _mascotWindow.Hide();
            }
        };

        SetupTrayIcon(vm);

        // Attach global hotkeys & clipboard listener without showing MainWindow on startup
        _hotkeys = new GlobalHotkeyService();
        _hotkeys.QuickAssistPressed += () => vm.QuickAssistRequested?.Invoke();
        _hotkeys.RegionCapturePressed += () => vm.RegionCaptureRequested?.Invoke();
        _hotkeys.SubtitleOverlayPressed += () => vm.SubtitleOverlayToggleRequested?.Invoke();
        _hotkeys.TalkShortcutPressed += () => Dispatcher.BeginInvoke(() =>
        {
            _mascotWindow?.SetMicActive(true);
            vm.ListenForCommandNowCommand.Execute(null);
        });
        _hotkeys.EmergencyStopPressed += () => Dispatcher.BeginInvoke(() =>
        {
            _tts?.Stop();
            vm.KillAllToolsCommand.Execute(null);
            _mascotWindow?.ShowSpeech(
                Lim.Desktop.App.Localization.AppLocalization.T("Đã dừng khẩn cấp (Esc × 2)!", "Emergency stop (Esc × 2)!"),
                MascotMood.Idle, 4);
        });
        _hotkeys.Attach(_mainWindow);

        _clipboardWatch = new ClipboardWatchService();
        // Prefill Quick Assist only; never auto-send clipboard contents to AI without explicit user action
        _clipboardWatch.DoubleCopyDetected += (text, fgHwnd) => OpenQuickAssist(fgHwnd, text, autoRun: false);
        _clipboardWatch.Attach(_mainWindow);

        if (vm.IsMascotVisible)
        {
            _mascotWindow.Show();
            _mascotWindow.ShowSpeech(
                Lim.Desktop.App.Localization.AppLocalization.T("Lim sẵn sàng rồi nè!", "Lim is ready!"),
                MascotMood.Happy, 4);
        }
        }
        catch (Exception ex)
        {
            try
            {
                System.IO.Directory.CreateDirectory(AppPaths.LogsDirectory);
                System.IO.File.AppendAllText(
                    System.IO.Path.Combine(AppPaths.LogsDirectory, "startup-error.log"),
                    $"[{DateTimeOffset.Now:O}] {ex}\n\n");
            }
            catch
            {
            }

            System.Windows.MessageBox.Show(
                $"Không thể khởi động Fizibox Lim Desktop:\n{ex.Message}",
                "Fizibox Lim Desktop",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    private static System.Drawing.Icon LoadTrayIcon()
    {
        try
        {
            var streamInfo = GetResourceStream(new Uri("pack://application:,,,/Assets/lim-app.ico"));
            if (streamInfo?.Stream is not null)
            {
                using var stream = streamInfo.Stream;
                return new System.Drawing.Icon(stream);
            }
        }
        catch
        {
            // Fallback to default system icon
        }

        return SystemIcons.Application;
    }

    private void SetupTrayIcon(MainViewModel vm)
    {
        _trayIcon = new Forms.NotifyIcon
        {
            Icon = LoadTrayIcon(),
            Text = Lim.Desktop.App.Localization.AppLocalization.T("Fizibox Lim Desktop · Trợ lý AI", "Fizibox Lim Desktop · AI Assistant"),
            Visible = true
        };

        Forms.ContextMenuStrip menu = new();
        menu.Items.Add(Lim.Desktop.App.Localization.AppLocalization.T("Mở Fizibox Lim Desktop", "Open Fizibox Lim Desktop"), null, (_, _) => Dispatcher.Invoke(ShowMainWindow));
        menu.Items.Add(Lim.Desktop.App.Localization.AppLocalization.T("Ẩn / Hiện trợ lý nổi Lim", "Show / Hide floating Lim"), null, (_, _) => Dispatcher.Invoke(() => vm.IsMascotVisible = !vm.IsMascotVisible));
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(Lim.Desktop.App.Localization.AppLocalization.T("Thoát", "Exit"), null, (_, _) => Dispatcher.Invoke(ExitApplication));

        _trayIcon.ContextMenuStrip = menu;
        _trayIcon.DoubleClick += (_, _) => Dispatcher.Invoke(ShowMainWindow);
    }

    private void ShowMainWindow()
    {
        if (_mainWindow is null)
        {
            return;
        }

        if (!_mainWindow.IsVisible)
        {
            _mainWindow.Show();
        }

        if (_mainWindow.WindowState == WindowState.Minimized)
        {
            _mainWindow.WindowState = WindowState.Normal;
        }

        _mainWindow.Activate();
    }

    private void StartWakeListener(CancellationToken ct)
    {
        _ = Task.Run(() =>
        {
            WaitHandle[] handles = [_wakeEvent!, ct.WaitHandle];
            while (!ct.IsCancellationRequested)
            {
                int idx = WaitHandle.WaitAny(handles);
                if (idx == 0)
                {
                    Dispatcher.BeginInvoke(ShowMainWindow);
                }
                else
                {
                    break;
                }
            }
        }, ct);
    }

    private void ExitApplication()
    {
        _exiting = true;
        _wakeLoopCts?.Cancel();
        _wakeLoopCts?.Dispose();
        _wakeEvent?.Dispose();
        _singleInstanceMutex?.Dispose();
        _mainViewModel?.ShutdownVoice();
        _clipboardWatch?.Dispose();
        _hotkeys?.Dispose();
        _tts?.Dispose();
        _activeTools?.CancelAll();
        _sessionMonitor?.Dispose();
        _trayIcon?.Dispose();
        _subtitleOverlay?.Close();
        _quickAssistWindow?.Close();
        _mascotWindow?.Close();
        _mainWindow?.Close();
        Shutdown();
    }
}
