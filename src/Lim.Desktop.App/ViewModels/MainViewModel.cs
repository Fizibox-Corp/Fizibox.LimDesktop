using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Lim.Desktop.Core.Ai;
using Lim.Desktop.Core.Config;
using Lim.Desktop.Core.Notices;
using Lim.Desktop.Core.Productivity;
using Lim.Desktop.Core.Search;
using Lim.Desktop.Core.Security;
using Lim.Desktop.Core.Storage;
using Lim.Desktop.Providers.Byom;
using Lim.Desktop.Providers.Luna;
using Lim.Desktop.Tools.Catalog;
using Lim.Desktop.Tools.Execution;
using Lim.Desktop.Tools.LanShare;
using Lim.Desktop.Tools.Media;
using Lim.Desktop.Tools.Policy;
using Lim.Desktop.Tools.Sandbox;
using Lim.Desktop.Tools.Security;
using Lim.Desktop.Updater;
using Lim.Desktop.Voice;

namespace Lim.Desktop.App.ViewModels;

public enum MascotMood
{
    Idle,
    Thinking,
    Happy,
    Alert
}

public sealed partial class ChatBubbleItem : ObservableObject
{
    public bool IsUser { get; }
    public bool IsAssistant => !IsUser;
    public string SenderLabel => IsUser ? "Bạn" : "Lim";
    public DateTimeOffset Timestamp { get; }
    public string TimeText => Timestamp.ToLocalTime().ToString("HH:mm");

    [ObservableProperty]
    private string _content;

    public ChatBubbleItem(bool isUser, string content, DateTimeOffset? timestamp = null)
    {
        IsUser = isUser;
        _content = content;
        Timestamp = timestamp ?? DateTimeOffset.Now;
    }
}

public sealed partial class ToolRowItem : ObservableObject
{
    public ToolDescriptor Descriptor { get; }
    public string Id => Descriptor.Id;
    public string Category => Lim.Desktop.App.Localization.AppLocalization.GetToolText(Descriptor.Id, Descriptor.Category, Descriptor.DisplayNameVi, Descriptor.DescriptionVi).Category;
    public string DisplayName => Lim.Desktop.App.Localization.AppLocalization.GetToolText(Descriptor.Id, Descriptor.Category, Descriptor.DisplayNameVi, Descriptor.DescriptionVi).DisplayName;
    public string Description => Lim.Desktop.App.Localization.AppLocalization.GetToolText(Descriptor.Id, Descriptor.Category, Descriptor.DisplayNameVi, Descriptor.DescriptionVi).Description;
    public bool IsRisky => Descriptor.RiskTier == ToolRiskTier.Risky;
    public bool IsHardDenied => Descriptor.RiskTier == ToolRiskTier.HardDenied;
    public bool CanToggleRisky => IsRisky && !IsLockedByPolicy;
    public string ToggleLabel => IsEnabled
        ? Lim.Desktop.App.Localization.AppLocalization.T("Tắt", "Disable")
        : Lim.Desktop.App.Localization.AppLocalization.T("Bật (Hello)", "Enable (Hello)");

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ToggleLabel))]
    private bool _isEnabled;

    [ObservableProperty]
    private string _statusBadge;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanToggleRisky))]
    private bool _isLockedByPolicy;

    public ToolRowItem(ToolDescriptor descriptor, bool isEnabled, string statusBadge, bool isLockedByPolicy)
    {
        Descriptor = descriptor;
        _isEnabled = isEnabled;
        _statusBadge = statusBadge;
        _isLockedByPolicy = isLockedByPolicy;
    }
}

public sealed record AuditRowItem(string TimeText, string Category, string Action, string Outcome, string Detail);

public sealed record ChatAttachmentItem(string FilePath, string FileName, string SizeText);

public sealed record TodoRowItem(
    string Id,
    string Title,
    string RemindText,
    bool IsCompleted,
    bool HasReminder,
    bool IsOverdue = false,
    string StatusTag = "",
    DateTime? LocalDate = null);

public sealed record CalendarEventRowItem(
    string Id,
    string TimeText,
    string Summary,
    string Location,
    string SourceName,
    string CountdownText = "",
    DateTime? LocalDate = null);

public sealed partial class MainViewModel : ObservableObject
{
    private readonly AppSettingsStore _settingsStore;
    private readonly ISecretStore _secretStore;
    private readonly IConversationStore _conversationStore;
    private readonly SqliteProductivityStore _productivityStore;
    private readonly ILocalAuditLogger _auditLogger;
    private readonly IEnterprisePolicyReader _policyReader;
    private readonly ToolPolicyEngine _policyEngine;
    private readonly PathSandbox _sandbox;
    private readonly ActiveToolRegistry _activeTools;
    private readonly IUserConsentVerifier _consentVerifier;
    private readonly LocalToolExecutor _toolExecutor;
    private readonly VoiceModelManager _voiceModels;
    private readonly VoiceprintStore _voiceprintStore;
    private readonly SherpaSpeechEngine _speechEngine;
    private readonly AppSettings _settings;
    private readonly List<ConversationRecord> _allConversations = [];
    private readonly Dictionary<string, string> _lunaConversationIds = new(StringComparer.OrdinalIgnoreCase);
    private System.Windows.Threading.DispatcherTimer? _reminderTimer;
    private DateTimeOffset _lastCalendarSyncUtc = DateTimeOffset.MinValue;
    private CancellationTokenSource? _streamCts;

    public Func<nint>? OwnerHwndProvider { get; set; }
    public Action<int, int, int, int, string>? HighlightTargetRequested { get; set; }
    public Action? QuickAssistRequested { get; set; }
    public Action? RegionCaptureRequested { get; set; }
    public Action? RegionRecordRequested { get; set; }
    public Action? SubtitleOverlayToggleRequested { get; set; }
    public Action? OpenTasksWindowRequested { get; set; }
    public Action? OpenMediaWindowRequested { get; set; }
    public Action? OpenDocSearchWindowRequested { get; set; }
    public Action? OpenLanShareWindowRequested { get; set; }

    [RelayCommand]
    private void OpenTasksWindow() => OpenTasksWindowRequested?.Invoke();

    [RelayCommand]
    private void OpenMediaWindow() => OpenMediaWindowRequested?.Invoke();

    [RelayCommand]
    private void OpenDocSearchWindow()
    {
        OpenDocSearchWindowRequested?.Invoke();
        _ = RunDocumentSearchAsync();
    }

    [RelayCommand]
    private void OpenLanShareWindow() => OpenLanShareWindowRequested?.Invoke();

    public IAiProvider BuildActiveProvider() => CreateActiveProvider();
    public string GetActiveModelId() => IsLunaMode ? "luna-copilot" : _settings.GetActiveByomProfile().ModelId;
    public string GetFastModelId() =>
        !IsLunaMode && !string.IsNullOrWhiteSpace(_settings.FastDecisionModelId)
            ? _settings.FastDecisionModelId.Trim()
            : GetActiveModelId();
    public (string Endpoint, string Model, string Voice) GetTtsConfig() =>
        (_settings.TtsApiEndpoint, _settings.TtsModel, _settings.TtsVoice);

    [RelayCommand]
    private void OpenQuickAssist() => QuickAssistRequested?.Invoke();

    [RelayCommand]
    private void CaptureRegion() => RegionCaptureRequested?.Invoke();

    [RelayCommand]
    private void RecordRegion() => RegionRecordRequested?.Invoke();

    [RelayCommand]
    private void ToggleSubtitleOverlay() => SubtitleOverlayToggleRequested?.Invoke();

    public void AddCapturedAttachments(IEnumerable<string> filePaths, string? suggestedPrompt = null)
    {
        foreach (string path in filePaths)
        {
            if (!File.Exists(path) || PendingAttachments.Any(a => string.Equals(a.FilePath, path, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }
            FileInfo fi = new(path);
            string sizeText = fi.Length < 1024 ? $"{fi.Length} B" : $"{fi.Length / 1024.0:F0} KB";
            PendingAttachments.Add(new ChatAttachmentItem(path, fi.Name, sizeText));
        }

        OnPropertyChanged(nameof(HasPendingAttachments));
        if (!string.IsNullOrWhiteSpace(suggestedPrompt) && string.IsNullOrWhiteSpace(ComposerText))
        {
            ComposerText = suggestedPrompt;
        }
        ActiveSection = "chat";
    }

    public Action<string>? SpeakReplyRequested { get; set; }
    public Action<string>? EnqueueSpeakSentenceRequested { get; set; }
    public Action? StopSpeakRequested { get; set; }

    public event Action<MascotMood>? MascotMoodChanged;
    public event Action<bool>? MascotVisibilityRequested;
    public event Action<MascotShortcutSettings>? MascotShortcutsChanged;

    public MascotShortcutSettings GetMascotShortcuts() => _settings.MascotShortcuts;

    [ObservableProperty] private bool _mascotShowSubtitle = true;
    [ObservableProperty] private bool _mascotShowQuickAssist = true;
    [ObservableProperty] private bool _mascotShowTasks = true;
    [ObservableProperty] private bool _mascotShowMedia = true;
    [ObservableProperty] private bool _mascotShowDocSearch;
    [ObservableProperty] private bool _mascotShowLanShare;
    [ObservableProperty] private bool _mascotShowRecord;
    [ObservableProperty] private bool _mascotShowMic = true;
    [ObservableProperty] private bool _mascotShowHide = true;

    [ObservableProperty]
    private string _mascotShortcutsCountText = "6/6 nút";

    private bool _syncingMascotShortcuts;

    partial void OnMascotShowSubtitleChanged(bool value) => HandleMascotShortcutToggle(value, () => MascotShowSubtitle = false);
    partial void OnMascotShowQuickAssistChanged(bool value) => HandleMascotShortcutToggle(value, () => MascotShowQuickAssist = false);
    partial void OnMascotShowTasksChanged(bool value) => HandleMascotShortcutToggle(value, () => MascotShowTasks = false);
    partial void OnMascotShowMediaChanged(bool value) => HandleMascotShortcutToggle(value, () => MascotShowMedia = false);
    partial void OnMascotShowDocSearchChanged(bool value) => HandleMascotShortcutToggle(value, () => MascotShowDocSearch = false);
    partial void OnMascotShowLanShareChanged(bool value) => HandleMascotShortcutToggle(value, () => MascotShowLanShare = false);
    partial void OnMascotShowRecordChanged(bool value) => HandleMascotShortcutToggle(value, () => MascotShowRecord = false);
    partial void OnMascotShowMicChanged(bool value) => HandleMascotShortcutToggle(value, () => MascotShowMic = false);
    partial void OnMascotShowHideChanged(bool value) => HandleMascotShortcutToggle(value, () => MascotShowHide = false);

    private void HandleMascotShortcutToggle(bool newValue, Action revert)
    {
        if (_syncingMascotShortcuts || _settings is null)
        {
            return;
        }

        int enabledCount =
            (MascotShowSubtitle ? 1 : 0) +
            (MascotShowQuickAssist ? 1 : 0) +
            (MascotShowTasks ? 1 : 0) +
            (MascotShowMedia ? 1 : 0) +
            (MascotShowDocSearch ? 1 : 0) +
            (MascotShowLanShare ? 1 : 0) +
            (MascotShowRecord ? 1 : 0) +
            (MascotShowMic ? 1 : 0) +
            (MascotShowHide ? 1 : 0);

        if (newValue && enabledCount > MascotShortcutSettings.MaxShortcuts)
        {
            _syncingMascotShortcuts = true;
            try
            {
                revert();
            }
            finally
            {
                _syncingMascotShortcuts = false;
            }

            MascotShortcutsCountText = $"{MascotShortcutSettings.MaxShortcuts}/{MascotShortcutSettings.MaxShortcuts} nút (đã đạt tối đa — bỏ 1 nút trước khi thêm)";
            return;
        }

        SaveAndEmitMascotShortcuts();
    }

    private void SaveAndEmitMascotShortcuts()
    {
        if (_settings is null)
        {
            return;
        }

        _settings.MascotShortcuts.ShowSubtitleButton = MascotShowSubtitle;
        _settings.MascotShortcuts.ShowQuickAssistButton = MascotShowQuickAssist;
        _settings.MascotShortcuts.ShowTasksButton = MascotShowTasks;
        _settings.MascotShortcuts.ShowMediaButton = MascotShowMedia;
        _settings.MascotShortcuts.ShowDocSearchButton = MascotShowDocSearch;
        _settings.MascotShortcuts.ShowLanShareButton = MascotShowLanShare;
        _settings.MascotShortcuts.ShowRecordButton = MascotShowRecord;
        _settings.MascotShortcuts.ShowMicButton = MascotShowMic;
        _settings.MascotShortcuts.ShowHideButton = MascotShowHide;
        _settingsStore.Save(_settings);
        MascotShortcutsCountText = $"{_settings.MascotShortcuts.CountEnabled()}/{MascotShortcutSettings.MaxShortcuts} nút";
        MascotShortcutsChanged?.Invoke(_settings.MascotShortcuts);
    }

    [RelayCommand]
    private void ResetMascotShortcuts()
    {
        _syncingMascotShortcuts = true;
        try
        {
            MascotShowSubtitle = true;
            MascotShowQuickAssist = true;
            MascotShowTasks = true;
            MascotShowMedia = true;
            MascotShowDocSearch = false;
            MascotShowLanShare = false;
            MascotShowRecord = false;
            MascotShowMic = true;
            MascotShowHide = true;
        }
        finally
        {
            _syncingMascotShortcuts = false;
        }

        SaveAndEmitMascotShortcuts();
        SecurityNoticeText = "Đã khôi phục mặc định 6 nút tắt quanh Fizibox Lim.";
    }
    public event Action<string, MascotMood, int>? MascotSpeechRequested;
    public event Action? ChatScrollRequested;

    private bool _pendingVoiceReply;

    public ObservableCollection<ConversationRecord> Conversations { get; } = [];
    public ObservableCollection<ChatBubbleItem> Messages { get; } = [];
    public ObservableCollection<ToolRowItem> ToolRows { get; } = [];
    public ObservableCollection<ByomProfile> ByomProfiles { get; } = [];
    public ObservableCollection<string> AllowedDirectories { get; } = [];
    public ObservableCollection<AuditRowItem> AuditRows { get; } = [];
    public ObservableCollection<ChatAttachmentItem> PendingAttachments { get; } = [];

    public bool HasPendingAttachments => PendingAttachments.Count > 0;

    [ObservableProperty]
    private ConversationRecord? _selectedConversation;

    [ObservableProperty]
    private string _composerText = string.Empty;

    [ObservableProperty]
    private bool _isSending;

    [ObservableProperty]
    private bool _isLunaMode;

    [ObservableProperty]
    private bool _isMascotVisible = true;

    [ObservableProperty]
    private string _statusSummary = "Sẵn sàng";

    [ObservableProperty]
    private string _activeModeLabel = "Mô hình AI tự chọn";

    [ObservableProperty]
    private string _appVersionText = "v" + AppVersionInfo.Current;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowChat))]
    [NotifyPropertyChangedFor(nameof(ShowTools))]
    [NotifyPropertyChangedFor(nameof(ShowSettings))]
    [NotifyPropertyChangedFor(nameof(ShowConnections))]
    [NotifyPropertyChangedFor(nameof(ShowSecurity))]
    [NotifyPropertyChangedFor(nameof(ShowVoice))]
    [NotifyPropertyChangedFor(nameof(ShowAudit))]
    [NotifyPropertyChangedFor(nameof(ShowAbout))]
    private string _activeSection = "chat";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowConnections))]
    [NotifyPropertyChangedFor(nameof(ShowSecurity))]
    [NotifyPropertyChangedFor(nameof(ShowVoice))]
    [NotifyPropertyChangedFor(nameof(ShowAudit))]
    private string _settingsSubTab = "ai";

    public bool ShowChat => ActiveSection == "chat";
    public bool ShowTools => ActiveSection == "tools";
    public bool ShowSettings => ActiveSection == "settings";
    public bool ShowConnections => ShowSettings && SettingsSubTab == "ai";
    public bool ShowSecurity => ShowSettings && SettingsSubTab == "security";
    public bool ShowVoice => ShowSettings && SettingsSubTab == "voice";
    public bool ShowAudit => ShowSettings && SettingsSubTab == "audit";
    public bool ShowAbout => ActiveSection == "about";

    // About / Help / Feedback state
    public ObservableCollection<string> FeedbackCategories { get; } = ["Báo lỗi (Bug)", "Đề xuất tính năng", "Góp ý trải nghiệm"];

    [ObservableProperty]
    private string _selectedFeedbackCategory = "Góp ý trải nghiệm";

    [ObservableProperty]
    private string _feedbackTitle = string.Empty;

    [ObservableProperty]
    private string _feedbackBody = string.Empty;

    [ObservableProperty]
    private string _feedbackStatusText = string.Empty;

    // Tasks, Reminders & Calendar (.ics) state
    public ObservableCollection<TodoRowItem> TodoItems { get; } = [];
    public ObservableCollection<CalendarEventRowItem> CalendarEvents { get; } = [];
    public ObservableCollection<string> CalendarIcsUrls { get; } = [];

    [ObservableProperty]
    private string _newTodoTitle = string.Empty;

    [ObservableProperty]
    private string _newTodoRemindInput = string.Empty;

    [ObservableProperty]
    private string _newCalendarIcsUrl = string.Empty;

    [ObservableProperty]
    private string _productivityStatusText = "Sẵn sàng quản lý việc cần làm, nhắc hẹn & lịch .ics.";

    [ObservableProperty] private string _todayHeaderText = DateTime.Now.ToString("dddd, dd/MM/yyyy", new System.Globalization.CultureInfo("vi-VN"));
    [ObservableProperty] private int _pendingTasksCount;
    [ObservableProperty] private int _overdueTasksCount;
    [ObservableProperty] private int _completedTasksCount;
    [ObservableProperty] private int _todayEventsCount;
    [ObservableProperty] private string _activeTaskFilter = "all"; // all | today | overdue | done
    [ObservableProperty] private DateTime? _selectedCalendarDate;

    private readonly List<TodoRowItem> _allTodoRows = [];
    private readonly List<CalendarEventRowItem> _allCalendarRows = [];

    partial void OnSelectedCalendarDateChanged(DateTime? value) => ApplyProductivityFilters();

    [RelayCommand]
    private void SetTaskFilter(string filter)
    {
        ActiveTaskFilter = filter;
        if (filter == "all")
        {
            SelectedCalendarDate = null;
        }
        ApplyProductivityFilters();
    }

    [RelayCommand]
    private void SetQuickRemindPreset(string preset)
    {
        NewTodoRemindInput = preset switch
        {
            "15m" => "+15p",
            "1h" => "+60p",
            "17h" => "17:00",
            "tomorrow9" => DateTime.Today.AddDays(1).AddHours(9).ToString("dd/MM HH:mm"),
            _ => preset
        };
    }

    private void ApplyProductivityFilters()
    {
        DateTime? filterDate = SelectedCalendarDate?.Date;
        DateTime today = DateTime.Today;

        TodoItems.Clear();
        foreach (TodoRowItem row in _allTodoRows)
        {
            bool matchFilter = ActiveTaskFilter switch
            {
                "today" => !row.IsCompleted && (row.LocalDate == today || !row.HasReminder),
                "overdue" => row.IsOverdue && !row.IsCompleted,
                "done" => row.IsCompleted,
                _ => true
            };
            if (filterDate.HasValue)
            {
                matchFilter = matchFilter && (row.LocalDate == filterDate.Value);
            }
            if (matchFilter)
            {
                TodoItems.Add(row);
            }
        }

        CalendarEvents.Clear();
        foreach (CalendarEventRowItem ev in _allCalendarRows)
        {
            if (!filterDate.HasValue || ev.LocalDate == filterDate.Value)
            {
                CalendarEvents.Add(ev);
            }
        }
    }

    // Media Downloader (bulk queue + resume + dedupe) state
    public ObservableCollection<string> MediaFormatOptions { get; } =
    [
        "Video tốt nhất (MP4)",
        "Video 1080p (MP4)",
        "Video 720p (MP4)",
        "Chỉ âm thanh (MP3)"
    ];

    public ObservableCollection<MediaQueueRowItem> MediaQueueItems { get; } = [];

    private CancellationTokenSource? _mediaQueueCts;

    [ObservableProperty]
    private string _mediaDownloadUrl = string.Empty;

    [ObservableProperty]
    private string _selectedMediaFormatOption = "Video tốt nhất (MP4)";

    [ObservableProperty]
    private bool _isDownloadingMedia;

    [ObservableProperty]
    private string _mediaDownloadStatusText = "Dán 1 hoặc nhiều liên kết để tải video/âm thanh xem offline, tách MP3 hoặc tạo phụ đề .srt.";

    // Instant Document Search (SQLite FTS5 + dedicated Background Worker)
    private DocumentSearchIndex? _docSearchIndex;
    private DocumentIndexWorker? _docIndexWorker;
    private CancellationTokenSource? _docSearchDebounceCts;

    public ObservableCollection<string> DocSearchCategoryOptions { get; } =
    [
        "Tất cả loại tệp",
        "Tài liệu (PDF, Word, Text)",
        "Bảng tính & Slide",
        "Mã nguồn & Văn bản"
    ];

    public ObservableCollection<IndexedFolderItem> IndexedFolderItems { get; } = [];
    public ObservableCollection<DocumentSearchHitRowItem> DocSearchResults { get; } = [];

    [ObservableProperty]
    private string _docSearchQuery = string.Empty;

    [ObservableProperty]
    private string _selectedDocSearchCategory = "Tất cả loại tệp";

    [ObservableProperty]
    private bool _isIndexingDocuments;

    [ObservableProperty]
    private string _docIndexWorkerStatusText = "Worker nền đang khởi động…";

    [ObservableProperty]
    private string _docSearchTimingText = string.Empty;

    partial void OnDocSearchQueryChanged(string value) => TriggerDebouncedDocumentSearch();
    // Khi đổi ngôn ngữ chỉ thay nhãn danh mục, không được khởi tạo chỉ mục/quét thư mục nếu người dùng chưa mở Tìm tài liệu.
    private bool _syncingLocalizedLabels;

    partial void OnSelectedDocSearchCategoryChanged(string value)
    {
        if (_syncingLocalizedLabels)
        {
            return;
        }

        TriggerDebouncedDocumentSearch();
    }

    // Lim LAN Share (opt-in HTTPS TLS peer-to-peer between Windows Lim machines)
    private LimLanShareService? _lanShare;
    private readonly List<string> _lanPendingFiles = [];

    public ObservableCollection<LanPeerRowItem> LanPeers { get; } = [];
    public ObservableCollection<LanReceivedFileRowItem> LanReceivedFiles { get; } = [];

    [ObservableProperty] private string _lanShareAlias = Environment.MachineName;
    [ObservableProperty] private string _lanSharePin = string.Empty;
    [ObservableProperty] private string _lanShareAddressText = "Đang tắt (không mở cổng)";
    [ObservableProperty] private string _lanShareToggleButtonText = "Bật nhận tệp LAN";
    [ObservableProperty] private string _lanShareStatusText = "Chia sẻ tệp LAN đang tắt mặc định. Bấm 'Bật nhận tệp LAN' khi bạn muốn tìm máy Lim khác hoặc nhận tệp.";
    [ObservableProperty] private string _lanManualPeerIp = string.Empty;
    [ObservableProperty] private string _lanSendPinInput = string.Empty;
    [ObservableProperty] private string _lanPendingFilesSummary = "Chưa chọn tệp nào.";
    [ObservableProperty] private LanPeerRowItem? _selectedLanPeer;

    // House Ads ("Tin Fizibox") & Service Notices (#3301)
    private readonly HouseAdsService _houseAdsService = new();
    private List<HouseAdItem> _loadedAds = [];
    private List<HouseAdItem> _loadedNotices = [];
    private int _activeAdIndex;
    private bool _adsHiddenForSession;
    private HouseAdItem? _currentAd;
    private HouseAdItem? _currentNotice;
    private System.Windows.Threading.DispatcherTimer? _adRotateTimer;
    private System.Windows.Threading.DispatcherTimer? _houseAdsRefreshTimer;

    [ObservableProperty] private bool _showFiziboxNews = true;
    [ObservableProperty] private bool _showServiceNotices = true;
    [ObservableProperty] private string _languageToggleLabel = "VI";

    [RelayCommand]
    private void ToggleLanguage()
    {
        string next = string.Equals(_settings.Language, "en", StringComparison.OrdinalIgnoreCase) ? "vi" : "en";
        _settings.Language = next;
        _settingsStore.Save(_settings);
        LanguageToggleLabel = next.ToUpperInvariant();
        Lim.Desktop.App.Localization.AppLocalization.ApplyLanguage(next);
        SyncLocalizedDynamicLabels(next);
        MascotSpeechRequested?.Invoke(next == "en" ? "Switched UI to English!" : "Đã chuyển giao diện sang Tiếng Việt!", MascotMood.Happy, 4);
        _ = RefreshHouseAdsAsync();
    }

    private void SyncLocalizedDynamicLabels(string lang)
    {
        bool isEn = string.Equals(lang, "en", StringComparison.OrdinalIgnoreCase);

        int prevCatIdx = Math.Max(0, DocSearchCategoryOptions.IndexOf(SelectedDocSearchCategory));
        _syncingLocalizedLabels = true;
        try
        {
            DocSearchCategoryOptions.Clear();
            if (isEn)
            {
                DocSearchCategoryOptions.Add("All file types");
                DocSearchCategoryOptions.Add("Documents (PDF, Word, Text)");
                DocSearchCategoryOptions.Add("Spreadsheets & Slides");
                DocSearchCategoryOptions.Add("Code & Text");
            }
            else
            {
                DocSearchCategoryOptions.Add("Tất cả loại tệp");
                DocSearchCategoryOptions.Add("Tài liệu (PDF, Word, Text)");
                DocSearchCategoryOptions.Add("Bảng tính & Slide");
                DocSearchCategoryOptions.Add("Mã nguồn & Văn bản");
            }
            SelectedDocSearchCategory = DocSearchCategoryOptions[Math.Min(prevCatIdx, DocSearchCategoryOptions.Count - 1)];
        }
        finally
        {
            _syncingLocalizedLabels = false;
        }

        if (StatusSummary is "Sẵn sàng" or "Ready")
        {
            StatusSummary = isEn ? "Ready" : "Sẵn sàng";
        }
        if (_lanShare is null || !_lanShare.IsRunning)
        {
            LanShareToggleButtonText = isEn ? "Enable LAN Receive" : "Bật nhận tệp LAN";
            LanShareAddressText = isEn ? "Off (port closed)" : "Đang tắt (không mở cổng)";
            LanShareStatusText = isEn
                ? "LAN file sharing is off by default. Click 'Enable LAN Receive' to discover Lim devices or receive files."
                : "Chia sẻ tệp LAN đang tắt mặc định. Bấm 'Bật nhận tệp LAN' khi bạn muốn tìm máy Lim khác hoặc nhận tệp.";
        }
        else
        {
            LanShareToggleButtonText = isEn ? "Disable LAN Receive" : "Tắt nhận tệp LAN";
        }

        if (_lanPendingFiles.Count == 0)
        {
            LanPendingFilesSummary = isEn ? "No files selected." : "Chưa chọn tệp nào.";
        }

        if (!IsDownloadingMedia)
        {
            MediaDownloadStatusText = isEn
                ? "Paste one or more links to download video/audio for offline viewing, extract MP3, or generate .srt subtitles."
                : "Dán 1 hoặc nhiều liên kết để tải video/âm thanh xem offline, tách MP3 hoặc tạo phụ đề .srt.";
        }

        ProductivityStatusText = isEn
            ? "Ready to manage tasks, reminders & .ics calendars."
            : "Sẵn sàng quản lý việc cần làm, nhắc hẹn & lịch .ics.";
        TodayHeaderText = DateTime.Now.ToString(
            isEn ? "dddd, MMM dd, yyyy" : "dddd, dd/MM/yyyy",
            new System.Globalization.CultureInfo(isEn ? "en-US" : "vi-VN"));

        int prevMediaIdx = Math.Max(0, MediaFormatOptions.IndexOf(SelectedMediaFormatOption));
        MediaFormatOptions.Clear();
        foreach (string opt in isEn
            ? new[] { "Best Video (MP4)", "1080p Video (MP4)", "720p Video (MP4)", "Audio Only (MP3)" }
            : new[] { "Video tốt nhất (MP4)", "Video 1080p (MP4)", "Video 720p (MP4)", "Chỉ âm thanh (MP3)" })
        {
            MediaFormatOptions.Add(opt);
        }
        SelectedMediaFormatOption = MediaFormatOptions[Math.Min(prevMediaIdx, MediaFormatOptions.Count - 1)];

        int prevFbIdx = Math.Max(0, FeedbackCategories.IndexOf(SelectedFeedbackCategory));
        FeedbackCategories.Clear();
        foreach (string opt in isEn
            ? new[] { "Bug Report", "Feature Request", "General Feedback" }
            : new[] { "Báo lỗi (Bug)", "Đề xuất tính năng", "Góp ý trải nghiệm" })
        {
            FeedbackCategories.Add(opt);
        }
        SelectedFeedbackCategory = FeedbackCategories[Math.Min(prevFbIdx, FeedbackCategories.Count - 1)];

        int prevCuIdx = Math.Max(0, ComputerUseModeOptions.IndexOf(SelectedComputerUseModeOption));
        ComputerUseModeOptions.Clear();
        foreach (string opt in isEn
            ? new[] { "Ask per step (Default)", "Dry-run (Highlight only)", "Guide (Visual pointer)", "Auto (Windows Hello)" }
            : new[] { "Hỏi từng bước (Ask · Mặc định)", "Chạy thử không bấm (Dry-run)", "Chỉ tay hướng dẫn (Guide)", "Tự động hoàn toàn (Auto · Windows Hello)" })
        {
            ComputerUseModeOptions.Add(opt);
        }
        SelectedComputerUseModeOption = ComputerUseModeOptions[Math.Min(prevCuIdx, ComputerUseModeOptions.Count - 1)];

        MascotShortcutsCountText = isEn
            ? $"{_settings.MascotShortcuts.CountEnabled()}/{MascotShortcutSettings.MaxShortcuts} shortcuts"
            : $"{_settings.MascotShortcuts.CountEnabled()}/{MascotShortcutSettings.MaxShortcuts} nút";

        if (LunaAuthStatus is "Chưa kết nối Luna Copilot" or "Not connected to Luna Copilot")
        {
            LunaAuthStatus = isEn ? "Not connected to Luna Copilot" : "Chưa kết nối Luna Copilot";
        }
        if (ByomHealthText is "Chưa kiểm tra" or "Not tested yet")
        {
            ByomHealthText = isEn ? "Not tested yet" : "Chưa kiểm tra";
        }

        OnPropertyChanged(nameof(AutoComputerUseButtonText));
        OnPropertyChanged(nameof(VoiceDownloadButtonText));
        OnPropertyChanged(nameof(EnglishSttDownloadButtonText));
        OnPropertyChanged(nameof(VoiceListenButtonText));
        OnPropertyChanged(nameof(VoicePartialDisplay));
        OnPropertyChanged(nameof(SandboxSummaryDisplay));
        _speechEngine?.SetRecognitionLanguage(lang);
        if (_policyEngine is not null)
        {
            RefreshToolRows();
        }
        if (_voiceModels is not null && _voiceprintStore is not null)
        {
            RefreshVoiceStatus();
        }
    }

    [ObservableProperty] private bool _hasActiveFiziboxAd;
    [ObservableProperty] private string _activeFiziboxAdTitle = string.Empty;
    [ObservableProperty] private string _activeFiziboxAdText = string.Empty;
    [ObservableProperty] private System.Windows.Media.Imaging.BitmapImage? _activeFiziboxAdImage;
    [ObservableProperty] private bool _hasActiveFiziboxAdImage;

    [ObservableProperty] private bool _hasActiveServiceNotice;
    [ObservableProperty] private string _activeServiceNoticeTitle = string.Empty;
    [ObservableProperty] private string _activeServiceNoticeText = string.Empty;
    [ObservableProperty] private string _activeServiceNoticeBorderColor = "#7E5394";
    [ObservableProperty] private string _activeServiceNoticeBgColor = "#F3ECF8";
    [ObservableProperty] private bool _activeServiceNoticeDismissible = true;
    public ObservableCollection<ServiceNoticeActionItem> ActiveServiceNoticeActions { get; } = [];

    partial void OnShowFiziboxNewsChanged(bool value)
    {
        if (_settings is null) return;
        _settings.ShowFiziboxNews = value;
        _settingsStore.Save(_settings);
        if (!value)
        {
            HasActiveFiziboxAd = false;
            _adRotateTimer?.Stop();
        }
        else
        {
            _adsHiddenForSession = false;
            _ = RefreshHouseAdsAsync();
        }
    }

    partial void OnShowServiceNoticesChanged(bool value)
    {
        if (_settings is null) return;
        _settings.ShowServiceNotices = value;
        _settingsStore.Save(_settings);
        if (!value)
        {
            HasActiveServiceNotice = false;
        }
        else
        {
            _ = RefreshHouseAdsAsync();
        }
    }

    [ObservableProperty]
    private string _conversationSearch = string.Empty;

    // Voice & Voiceprint state
    [ObservableProperty]
    private string _voiceModelsStatus = string.Empty;

    [ObservableProperty]
    private double _voiceDownloadProgress;

    [ObservableProperty]
    private bool _isDownloadingModels;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VoiceDownloadButtonText))]
    private bool _canDownloadVoiceModels = true;

    public string VoiceDownloadButtonText =>
        IsDownloadingModels ? Lim.Desktop.App.Localization.AppLocalization.T("Đang tải mô hình…", "Downloading models…")
        : CanDownloadVoiceModels ? Lim.Desktop.App.Localization.AppLocalization.T("Tải mô hình giọng nói (~85 MB)", "Download voice models (~85 MB)")
        : Lim.Desktop.App.Localization.AppLocalization.T("Đã cài đặt đầy đủ", "All models installed");

    [ObservableProperty]
    private string _voiceprintStatus = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EnglishSttDownloadButtonText))]
    private bool _canDownloadEnglishStt = true;

    public string EnglishSttDownloadButtonText =>
        IsDownloadingModels ? Lim.Desktop.App.Localization.AppLocalization.T("Đang tải mô hình…", "Downloading models…")
        : CanDownloadEnglishStt ? Lim.Desktop.App.Localization.AppLocalization.T("Tải English STT (~112 MB)", "Download English STT (~112 MB)")
        : Lim.Desktop.App.Localization.AppLocalization.T("English STT: Đã cài", "English STT: Installed");

    [RelayCommand]
    private async Task DownloadEnglishSttModelAsync()
    {
        if (IsDownloadingModels)
        {
            return;
        }

        IsDownloadingModels = true;
        VoiceDownloadProgress = 0;
        try
        {
            Progress<VoiceModelProgress> prog = new(p =>
            {
                VoiceDownloadProgress = p.Percent;
                VoiceStatusText = p.StatusMessage;
            });
            await _voiceModels.DownloadEnglishSttModelAsync(prog);
            RefreshVoiceStatus();
            _speechEngine.SetRecognitionLanguage(_settings.Language);
        }
        catch (Exception ex)
        {
            VoiceStatusText = Lim.Desktop.App.Localization.AppLocalization.T($"Lỗi tải English STT: {ex.Message}", $"English STT download failed: {ex.Message}");
        }
        finally
        {
            IsDownloadingModels = false;
        }
    }

    [ObservableProperty]
    private string _wakePhraseInput = "lim ơi";

    [ObservableProperty]
    private bool _requireOwnerVoiceprint;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VoiceListenButtonText))]
    private bool _isVoiceListening;

    public string VoiceListenButtonText => IsVoiceListening
        ? Lim.Desktop.App.Localization.AppLocalization.T("Dừng nghe giọng nói", "Stop listening")
        : Lim.Desktop.App.Localization.AppLocalization.T("Bắt đầu nghe giọng nói", "Start listening");

    [ObservableProperty]
    private double _micLevelPercent;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VoicePartialDisplay))]
    private string _voicePartialTranscript = string.Empty;

    public string VoicePartialDisplay => Lim.Desktop.App.Localization.AppLocalization.T(
        $"Nghe tạm: {VoicePartialTranscript}",
        $"Live transcript: {VoicePartialTranscript}");

    public string SandboxSummaryDisplay => Lim.Desktop.App.Localization.AppLocalization.T(
        $"Thư mục Sandbox mặc định: {SandboxWorkspacePath}  ·  5 công cụ rủi ro tắt mặc định, bật qua Windows Hello hoặc khoá cứng qua Registry/GPO.",
        $"Default Sandbox folder: {SandboxWorkspacePath}  ·  5 risky tools disabled by default, enabled via Windows Hello or locked via Registry/GPO.");

    [ObservableProperty]
    private string _voiceStatusText = "Sẵn sàng cấu hình giọng nói offline.";

    partial void OnConversationSearchChanged(string value) => ApplyConversationFilter();

    partial void OnWakePhraseInputChanged(string value)
    {
        _speechEngine.WakePhrase = value;
        _settings.WakePhrase = value;
        _settingsStore.Save(_settings);
    }

    partial void OnRequireOwnerVoiceprintChanged(bool value)
    {
        _speechEngine.RequireOwnerVoiceprint = value;
        _settings.RequireOwnerVoiceprint = value;
        _settingsStore.Save(_settings);
    }

    [ObservableProperty]
    private string _enabledToolsSummary = "13/22 công cụ sẵn sàng";

    [ObservableProperty]
    private bool _hasActiveTools;

    [ObservableProperty]
    private string _activeToolBannerText = string.Empty;

    [ObservableProperty]
    private bool _hasUpdateAvailable;

    [ObservableProperty]
    private string _updateBannerText = string.Empty;

    [ObservableProperty]
    private string _updateCheckStatusText = string.Empty;

    [ObservableProperty]
    private bool _autoCheckForUpdates = true;

    partial void OnAutoCheckForUpdatesChanged(bool value)
    {
        if (_settings is null) return;
        _settings.AutoCheckForUpdates = value;
        _settingsStore.Save(_settings);
    }

    [RelayCommand]
    private void DismissUpdateBanner() => HasUpdateAvailable = false;

    [RelayCommand]
    private Task CheckForUpdatesAsync() => CheckForUpdatesInternalAsync(isManual: true);

    private async Task CheckForUpdatesInternalAsync(bool isManual)
    {
        string catalogUrl = string.IsNullOrWhiteSpace(_settings.UpdateCatalogUrl)
            ? AppSettings.DefaultUpdateCatalogUrl
            : _settings.UpdateCatalogUrl;

        if (isManual)
        {
            UpdateCheckStatusText = Lim.Desktop.App.Localization.AppLocalization.T("Đang kiểm tra phiên bản mới…", "Checking for updates…");
        }

        try
        {
            using UpdateCheckerService checker = new();
            UpdatePlan plan = await checker.CheckAsync(catalogUrl, AppVersionInfo.Current);
            if (plan.Kind is UpdatePlanKind.DeltaChain or UpdatePlanKind.FullPackage && !string.IsNullOrWhiteSpace(plan.TargetVersion))
            {
                string modeText = plan.Kind == UpdatePlanKind.DeltaChain
                    ? Lim.Desktop.App.Localization.AppLocalization.T($"delta ({plan.Steps.Count} gói)", $"delta ({plan.Steps.Count} pkgs)")
                    : Lim.Desktop.App.Localization.AppLocalization.T("bản đầy đủ", "full package");
                UpdateBannerText = Lim.Desktop.App.Localization.AppLocalization.T(
                    $"Đã có phiên bản Fizibox Lim Desktop mới: v{plan.TargetVersion} ({modeText}).",
                    $"New Fizibox Lim Desktop version available: v{plan.TargetVersion} ({modeText}).");
                HasUpdateAvailable = true;
                if (isManual)
                {
                    UpdateCheckStatusText = Lim.Desktop.App.Localization.AppLocalization.T(
                        $"Đã có bản mới: v{plan.TargetVersion} ({modeText}) — bấm «Tải về» ở thanh đầu cửa sổ.",
                        $"Update available: v{plan.TargetVersion} ({modeText}) — click 'Download' on the top banner.");
                }
            }
            else if (isManual && plan.Kind == UpdatePlanKind.UpToDate)
            {
                UpdateCheckStatusText = Lim.Desktop.App.Localization.AppLocalization.T(
                    $"Bạn đang dùng phiên bản mới nhất (v{AppVersionInfo.Current}).",
                    $"You are on the latest version (v{AppVersionInfo.Current}).");
            }
            else if (isManual)
            {
                UpdateCheckStatusText = string.IsNullOrWhiteSpace(plan.Reason)
                    ? Lim.Desktop.App.Localization.AppLocalization.T(
                        "Không kiểm tra được cập nhật lúc này (danh mục chưa sẵn sàng hoặc mạng bị gián đoạn).",
                        "Unable to check for updates right now (catalog unavailable or network interrupted).")
                    : Lim.Desktop.App.Localization.AppLocalization.T(
                        $"Không kiểm tra được cập nhật: {plan.Reason}",
                        $"Update check failed: {plan.Reason}");
            }
        }
        catch (Exception ex)
        {
            if (isManual)
            {
                UpdateCheckStatusText = Lim.Desktop.App.Localization.AppLocalization.T(
                    $"Không kết nối được máy chủ cập nhật: {ex.Message}",
                    $"Could not reach update server: {ex.Message}");
            }
        }
    }

    [ObservableProperty]
    private string _newSandboxFolderInput = string.Empty;

    [ObservableProperty]
    private string _securityNoticeText = string.Empty;

    public ObservableCollection<string> ComputerUseModeOptions { get; } =
    [
        "Hỏi từng bước (Ask · Mặc định)",
        "Chạy thử không bấm (Dry-run)",
        "Chỉ tay hướng dẫn (Guide)",
        "Tự động hoàn toàn (Auto · Windows Hello)"
    ];

    [ObservableProperty]
    private string _selectedComputerUseModeOption = "Hỏi từng bước (Ask · Mặc định)";

    [ObservableProperty]
    private string _fastDecisionModelIdInput = string.Empty;

    partial void OnFastDecisionModelIdInputChanged(string value)
    {
        _settings.FastDecisionModelId = value.Trim();
        _settingsStore.Save(_settings);
    }

    partial void OnSelectedComputerUseModeOptionChanged(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return;
        ComputerUseMode target = value switch
        {
            "Chạy thử không bấm (Dry-run)" or "Dry-run (Highlight only)" => ComputerUseMode.DryRun,
            "Chỉ tay hướng dẫn (Guide)" or "Guide (Visual pointer)" => ComputerUseMode.Guide,
            "Tự động hoàn toàn (Auto · Windows Hello)" or "Auto (Windows Hello)" => ComputerUseMode.Auto,
            _ => ComputerUseMode.Ask
        };

        if (target == ComputerUseMode.Auto && !AutoComputerUseEnabled)
        {
            _ = ToggleAutoComputerUseAsync();
            return;
        }

        if (target != ComputerUseMode.Auto && AutoComputerUseEnabled)
        {
            AutoComputerUseEnabled = false;
            _settings.AutoComputerUseEnabled = false;
        }

        _settings.ComputerUseMode = target;
        _settingsStore.Save(_settings);
        SecurityNoticeText = Lim.Desktop.App.Localization.AppLocalization.T(
            $"Chế độ thao tác màn hình hiện tại: {value}. (Nhấn Esc 2 lần bất cứ lúc nào để dừng khẩn cấp.)",
            $"Current screen automation mode: {value}. (Press Esc twice anytime for emergency stop.)");
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AutoComputerUseButtonText))]
    private bool _autoComputerUseEnabled;

    public string AutoComputerUseButtonText =>
        AutoComputerUseEnabled
            ? Lim.Desktop.App.Localization.AppLocalization.T("Tắt chế độ Auto", "Disable Auto Mode")
            : Lim.Desktop.App.Localization.AppLocalization.T("Bật chế độ Auto (Windows Hello)", "Enable Auto Mode (Windows Hello)");

    [RelayCommand]
    private async Task ToggleAutoComputerUseAsync()
    {
        if (AutoComputerUseEnabled)
        {
            AutoComputerUseEnabled = false;
            _settings.AutoComputerUseEnabled = false;
            _settingsStore.Save(_settings);
            _auditLogger.Record("security", "computer_use.auto.disable", "succeeded");
            SecurityNoticeText = "Đã tắt Auto Computer Use — Lim sẽ hỏi xác nhận trước mỗi thao tác chuột/phím.";
            RefreshAuditLog();
            return;
        }

        if (_policyEngine.IsRiskyLockedByEnterprisePolicy())
        {
            SecurityNoticeText = "Quản trị viên (GPO) đã khoá chế độ tự động thao tác màn hình.";
            return;
        }

        MessageBoxResult warn = System.Windows.MessageBox.Show(
            "Bạn đang bật chế độ Tự động thao tác màn hình (Auto Computer Use).\n\n" +
            "Khi bật, Lim có thể thực hiện chuỗi thao tác nhấp chuột, gõ phím và nhấn phím tắt liên tục mà không hiện hộp hỏi từng bước.\n" +
            "Vẫn giữ nguyên: danh sách ứng dụng an toàn, nút Dừng ngay, tự dừng khi khoá màn hình (Win+L) và ghi đầy đủ nhật ký.\n\n" +
            "Bước tiếp theo yêu cầu xác thực Windows Hello. Bạn có muốn bật không?",
            "Bật Auto Computer Use — Fizibox Lim Desktop",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (warn != MessageBoxResult.Yes)
        {
            return;
        }

        ConsentVerificationResult consent = await _consentVerifier.VerifyAsync(
            OwnerHwndProvider?.Invoke() ?? 0,
            "Fizibox Lim Desktop yêu cầu xác thực Windows Hello để bật chế độ Auto Computer Use");

        if (!consent.Verified)
        {
            SecurityNoticeText = consent.ErrorMessage ?? "Xác thực Windows Hello không thành công.";
            _auditLogger.Record("security", "computer_use.auto.enable", "passkey_failed", SecurityNoticeText);
            RefreshAuditLog();
            return;
        }

        AutoComputerUseEnabled = true;
        _settings.AutoComputerUseEnabled = true;
        _settingsStore.Save(_settings);
        _auditLogger.Record("security", "computer_use.auto.enable", "succeeded");
        SecurityNoticeText = "Đã bật Auto Computer Use — Lim sẽ tự thực hiện chuỗi thao tác chuột/phím (bấm Dừng ngay bất cứ lúc nào).";
        RefreshAuditLog();
    }

    [RelayCommand]
    private void NavigateSection(string section)
    {
        switch (section)
        {
            case "connections" or "ai":
                ActiveSection = "settings";
                SettingsSubTab = "ai";
                break;
            case "security":
                ActiveSection = "settings";
                SettingsSubTab = "security";
                break;
            case "voice":
                ActiveSection = "settings";
                SettingsSubTab = "voice";
                break;
            case "audit":
                ActiveSection = "settings";
                SettingsSubTab = "audit";
                RefreshAuditLog();
                break;
            case "settings":
                ActiveSection = "settings";
                if (SettingsSubTab == "audit")
                {
                    RefreshAuditLog();
                }
                break;
            case "tasks":
                OpenTasksWindowRequested?.Invoke();
                break;
            case "media":
                OpenMediaWindowRequested?.Invoke();
                break;
            default:
                ActiveSection = section;
                break;
        }
    }

    [RelayCommand]
    private void SelectSettingsTab(string tab)
    {
        ActiveSection = "settings";
        SettingsSubTab = tab;
        if (tab == "audit")
        {
            RefreshAuditLog();
        }
    }

    [RelayCommand]
    private void ToggleMascot() => IsMascotVisible = !IsMascotVisible;

    [RelayCommand]
    private void UseLunaCopilot()
    {
        IsLunaMode = true;
        StatusSummary = "Đang dùng Luna Copilot";
    }

    [RelayCommand]
    private void UseCustomModel()
    {
        if (_policyReader.Read().DisableByomMode)
        {
            IsLunaMode = true;
            StatusSummary = "Quản trị viên (GPO) đã khoá chế độ tự kết nối model AI ngoài.";
            return;
        }

        IsLunaMode = false;
        StatusSummary = $"Đang dùng {_settings.GetActiveByomProfile().Name}";
    }

    [RelayCommand]
    private void AttachFiles()
    {
        Microsoft.Win32.OpenFileDialog dlg = new()
        {
            Title = "Chọn tệp đính kèm cho Lim",
            Multiselect = true,
            Filter = "Tất cả tệp được hỗ trợ|*.txt;*.md;*.json;*.csv;*.xml;*.cs;*.py;*.js;*.ts;*.html;*.pdf;*.png;*.jpg;*.jpeg;*.webp;*.docx;*.xlsx|Tất cả tệp|*.*"
        };

        if (dlg.ShowDialog() != true)
        {
            return;
        }

        foreach (string file in dlg.FileNames)
        {
            if (PendingAttachments.Any(a => string.Equals(a.FilePath, file, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            FileInfo fi = new(file);
            string sizeText = fi.Length < 1024 ? $"{fi.Length} B"
                : fi.Length < 1024 * 1024 ? $"{fi.Length / 1024.0:F0} KB"
                : $"{fi.Length / (1024.0 * 1024.0):F1} MB";
            PendingAttachments.Add(new ChatAttachmentItem(file, fi.Name, sizeText));
        }

        OnPropertyChanged(nameof(HasPendingAttachments));
    }

    [RelayCommand]
    private void RemoveAttachment(ChatAttachmentItem? item)
    {
        if (item is not null && PendingAttachments.Remove(item))
        {
            OnPropertyChanged(nameof(HasPendingAttachments));
        }
    }

    [RelayCommand]
    private void KillAllTools()
    {
        _streamCts?.Cancel();
        int canceled = _activeTools.CancelAll();
        _auditLogger.Record("security", "kill_switch", "triggered", $"Canceled agent stream and {canceled} running tool(s).");
        StatusSummary = canceled > 0 ? $"Đã dừng khẩn cấp {canceled} tác vụ và luồng AI" : "Đã dừng luồng AI";
        MascotMoodChanged?.Invoke(MascotMood.Idle);
        RefreshAuditLog();
    }

    [ObservableProperty]
    private string _ttsApiKeyInput = string.Empty;

    [RelayCommand]
    private void ResetCorruptedSecrets()
    {
        if (_secretStore is not DpapiSecretStore dpapi)
        {
            return;
        }

        if (!dpapi.IsStoreCorrupted())
        {
            SecurityNoticeText = "Kho bí mật DPAPI vẫn đang hoạt động bình thường — không cần đặt lại.";
            return;
        }

        MessageBoxResult confirm = System.Windows.MessageBox.Show(
            "Kho bí mật cục bộ (secrets.dpapi) đang bị hỏng không thể giải mã.\n\n" +
            "Hệ thống sẽ sao lưu tệp cũ trước khi tạo kho mới (nếu sao lưu thất bại thao tác sẽ tự dừng). Bạn có muốn đặt lại kho bí mật để đăng nhập lại không?",
            "Xác nhận đặt lại kho bí mật — Fizibox Lim Desktop",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (confirm != MessageBoxResult.Yes)
        {
            return;
        }

        try
        {
            string backup = dpapi.ResetCorruptedStore();
            SecurityNoticeText = $"Đã sao lưu kho bí mật cũ tại {backup} và đặt lại kho mới. Bạn có thể đăng nhập lại.";
        }
        catch (Exception ex)
        {
            SecurityNoticeText = $"Không thể đặt lại kho bí mật: {ex.Message}";
        }
    }

    [RelayCommand]
    private void SaveTtsApiKeyCommandAction()
    {
        try
        {
            SaveTtsApiKey(TtsApiKeyInput);
            TtsApiKeyInput = string.Empty;
            VoiceStatusText = "Đã lưu khoá API cho dịch vụ giọng đọc (TTS) gắn theo đúng máy chủ TTS.";
        }
        catch (Exception ex)
        {
            VoiceStatusText = $"Không lưu được khoá TTS: {ex.Message}";
        }
    }

    public void SaveTtsApiKey(string apiKey)
    {
        string trimmed = (apiKey ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(trimmed) || string.IsNullOrWhiteSpace(_settings.TtsApiEndpoint))
        {
            _secretStore.SetMany(new Dictionary<string, string?>
            {
                ["tts.api_key"] = null,
                ["tts.api_key_origin"] = null
            });
            return;
        }

        string normalized = ByomAiProvider.ValidateAndNormalizeEndpoint(_settings.TtsApiEndpoint);
        _secretStore.SetMany(new Dictionary<string, string?>
        {
            ["tts.api_key"] = trimmed,
            ["tts.api_key_origin"] = ByomAiProvider.GetEndpointOrigin(normalized)
        });
    }

    [RelayCommand]
    private async Task ToggleRiskyToolAsync(ToolRowItem? row)
    {
        if (row is null || !row.CanToggleRisky)
        {
            return;
        }

        if (row.IsEnabled)
        {
            _settings.EnabledRiskyTools[row.Id] = false;
            _settingsStore.Save(_settings);
            _auditLogger.Record("security", $"risky_tool.disable.{row.Id}", "succeeded");
            SecurityNoticeText = $"Đã tắt công cụ rủi ro '{row.DisplayName}'.";
            RefreshToolRows();
            RefreshAuditLog();
            return;
        }

        MessageBoxResult warn = System.Windows.MessageBox.Show(
            $"Bạn đang bật công cụ rủi ro: {row.DisplayName} ({row.Id}).\n\n" +
            $"Mô tả: {row.Description}\n\n" +
            "Khi công cụ chạy, Lim Desktop luôn hiển thị dấu báo hoạt động, ghi nhật ký cục bộ và tự dừng khi khoá màn hình.\n" +
            "Bước tiếp theo yêu cầu xác thực Windows Hello. Bạn có muốn tiếp tục?",
            "Cảnh báo bật công cụ rủi ro — Lim Desktop",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (warn != MessageBoxResult.Yes)
        {
            return;
        }

        nint hwnd = OwnerHwndProvider?.Invoke() ?? 0;
        ConsentVerificationResult consent = await _consentVerifier.VerifyAsync(
            hwnd,
            $"Xác thực Windows Hello để bật công cụ rủi ro: {row.DisplayName}");

        if (!consent.Verified)
        {
            SecurityNoticeText = consent.ErrorMessage ?? "Xác thực Windows Hello không thành công.";
            _auditLogger.Record("security", $"risky_tool.enable.{row.Id}", "passkey_failed", SecurityNoticeText);
            RefreshAuditLog();
            return;
        }

        _settings.EnabledRiskyTools[row.Id] = true;
        _settingsStore.Save(_settings);
        _auditLogger.Record("security", $"risky_tool.enable.{row.Id}", "succeeded");
        SecurityNoticeText = $"Đã bật công cụ rủi ro '{row.DisplayName}' sau khi xác thực Windows Hello.";
        RefreshToolRows();
        RefreshAuditLog();
    }

    [RelayCommand]
    private void DisableAllRiskyTools()
    {
        _settings.EnabledRiskyTools.Clear();
        _settingsStore.Save(_settings);
        _auditLogger.Record("security", "safe_mode.enable", "succeeded", "Disabled all risky tools.");
        SecurityNoticeText = "Đã bật Chế độ An toàn: toàn bộ 5 công cụ rủi ro đã được tắt.";
        RefreshToolRows();
        RefreshAuditLog();
    }

    [RelayCommand]
    private void AddSandboxFolder()
    {
        string path = NewSandboxFolderInput.Trim();
        if (string.IsNullOrEmpty(path))
        {
            return;
        }

        if (!_sandbox.TryAddAllowedDirectory(path, out string? reason))
        {
            SecurityNoticeText = reason ?? "Thư mục không hợp lệ.";
            _auditLogger.Record("sandbox", "folder.add", "denied", SecurityNoticeText);
            RefreshAuditLog();
            return;
        }

        if (!_settings.AllowedDirectories.Contains(path, StringComparer.OrdinalIgnoreCase))
        {
            _settings.AllowedDirectories.Add(path);
            _settingsStore.Save(_settings);
        }

        if (!AllowedDirectories.Contains(path, StringComparer.OrdinalIgnoreCase))
        {
            AllowedDirectories.Add(path);
        }

        NewSandboxFolderInput = string.Empty;
        SecurityNoticeText = $"Đã cấp quyền thư mục Sandbox: {path}";
        _auditLogger.Record("sandbox", "folder.add", "succeeded", path);
        RefreshAuditLog();
    }

    [RelayCommand]
    private async Task RunQuickDiagnosticAsync()
    {
        using JsonDocument empty = JsonDocument.Parse("{}");
        ToolExecutionContext ctx = new(_settings.EnabledRiskyTools, OwnerHwnd: OwnerHwndProvider?.Invoke() ?? 0);
        ToolExecutionResult res = await _toolExecutor.ExecuteAsync("system.resources", empty.RootElement, ctx);
        SecurityNoticeText = res.Succeeded
            ? "Đã chạy thử công cụ 'system.resources' thành công (đã ghi vào Nhật ký cục bộ)."
            : $"Chạy thử thất bại: {res.Error}";
        RefreshAuditLog();
    }

    [RelayCommand]
    private void RefreshAuditLog()
    {
        AuditRows.Clear();
        try
        {
            string file = Path.Combine(AppPaths.LogsDirectory, $"audit-{DateTime.UtcNow:yyyyMMdd}.jsonl");
            if (!File.Exists(file))
            {
                return;
            }

            foreach (string line in File.ReadLines(file).Reverse().Take(120))
            {
                try
                {
                    using JsonDocument doc = JsonDocument.Parse(line);
                    JsonElement r = doc.RootElement;
                    string ts = r.TryGetProperty("timestamp", out JsonElement t) && DateTimeOffset.TryParse(t.GetString(), out DateTimeOffset dto)
                        ? dto.ToLocalTime().ToString("HH:mm:ss")
                        : "";
                    string cat = r.TryGetProperty("category", out JsonElement c) ? c.GetString() ?? "" : "";
                    string act = r.TryGetProperty("action", out JsonElement a) ? a.GetString() ?? "" : "";
                    string outc = r.TryGetProperty("outcome", out JsonElement o) ? o.GetString() ?? "" : "";
                    string det = r.TryGetProperty("detail", out JsonElement d) ? d.GetString() ?? "" : "";
                    AuditRows.Add(new AuditRowItem(ts, cat, act, outc, det));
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

    // Mode A (Luna) inputs
    [ObservableProperty]
    private string _lunaBaseUrl = string.Empty;

    [ObservableProperty]
    private string _lunaTenantSlug = string.Empty;

    [ObservableProperty]
    private string _lunaPairCode = string.Empty;

    [ObservableProperty]
    private string _lunaEmail = string.Empty;

    [ObservableProperty]
    private string _lunaOtpCode = string.Empty;

    [ObservableProperty]
    private string _lunaAuthStatus = "Chưa kết nối Luna Copilot";

    // Mode B (BYOM) inputs
    [ObservableProperty]
    private ByomProfile? _selectedByomProfile;

    [ObservableProperty]
    private string _byomApiKeyInput = string.Empty;

    [ObservableProperty]
    private string _byomHealthText = "Chưa kiểm tra";

    [ObservableProperty]
    private string _sandboxWorkspacePath = AppPaths.WorkspaceDirectory;

    public MainViewModel(
        AppSettingsStore settingsStore,
        ISecretStore secretStore,
        IConversationStore conversationStore,
        ILocalAuditLogger auditLogger,
        IEnterprisePolicyReader policyReader,
        ToolPolicyEngine policyEngine,
        PathSandbox sandbox,
        ActiveToolRegistry activeTools,
        IUserConsentVerifier consentVerifier,
        LocalToolExecutor toolExecutor,
        SqliteProductivityStore? productivityStore = null)
    {
        _settingsStore = settingsStore;
        _secretStore = secretStore;
        _conversationStore = conversationStore;
        _productivityStore = productivityStore ?? new SqliteProductivityStore();
        _auditLogger = auditLogger;
        _policyReader = policyReader;
        _policyEngine = policyEngine;
        _sandbox = sandbox;
        _activeTools = activeTools;
        _consentVerifier = consentVerifier;
        _toolExecutor = toolExecutor;
        _settings = _settingsStore.Load(_secretStore);
        MigrateLegacyByomOrigins();
        if (_policyReader.Read().DisableByomMode)
        {
            _settings.ActiveMode = AiConnectionMode.LunaCopilot;
        }
        if (!string.IsNullOrWhiteSpace(_settingsStore.LastLoadError))
        {
            _securityNoticeText = _settingsStore.LastLoadError;
        }
        _voiceModels = new VoiceModelManager();
        _voiceprintStore = new VoiceprintStore(_secretStore);
        _wakePhraseInput = string.IsNullOrWhiteSpace(_settings.WakePhrase) ? "lim ơi" : _settings.WakePhrase;
        _requireOwnerVoiceprint = _settings.RequireOwnerVoiceprint;
        _speechEngine = new SherpaSpeechEngine(_voiceModels, _voiceprintStore, _wakePhraseInput)
        {
            RequireOwnerVoiceprint = _requireOwnerVoiceprint
        };

        _speechEngine.AudioLevelChanged += rms =>
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => MicLevelPercent = Math.Min(100.0, rms * 450.0));
        _speechEngine.PartialTranscriptChanged += partial =>
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => VoicePartialTranscript = partial);
        _speechEngine.StatusChanged += status =>
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => VoiceStatusText = status);
        _speechEngine.WakeWordTriggered += () =>
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                StopSpeakRequested?.Invoke();
                _streamCts?.Cancel();
                System.Media.SystemSounds.Asterisk.Play();
                StatusSummary = "Lim đang nghe bạn nói…";
                MascotSpeechRequested?.Invoke(
                    Lim.Desktop.App.Localization.AppLocalization.T("Dạ, Lim đang nghe nè! Bạn nói đi…", "Yes, Lim is listening! Go ahead…"),
                    MascotMood.Happy, 8);
            });
        _speechEngine.CommandRecognized += cmd =>
            System.Windows.Application.Current?.Dispatcher.Invoke(() =>
            {
                VoiceStatusText = cmd.SpeakerSimilarity.HasValue
                    ? $"Đã nhận lệnh (khớp giọng chủ {cmd.SpeakerSimilarity.Value:P0}): \"{cmd.CommandText}\""
                    : $"Đã nhận lệnh: \"{cmd.CommandText}\"";
                MascotSpeechRequested?.Invoke(
                    Lim.Desktop.App.Localization.AppLocalization.T($"Đang xử lý: \"{cmd.CommandText}\"…", $"Processing: \"{cmd.CommandText}\"…"),
                    MascotMood.Thinking, 12);
                if (!IsSending)
                {
                    _pendingVoiceReply = true;
                    ComposerText = cmd.CommandText;
                    _ = SendMessageAsync();
                }
            });

        RefreshVoiceStatus();

        _isLunaMode = _settings.ActiveMode == AiConnectionMode.LunaCopilot;
        _autoComputerUseEnabled = _settings.AutoComputerUseEnabled && !_policyEngine.IsRiskyLockedByEnterprisePolicy();
        _fastDecisionModelIdInput = _settings.FastDecisionModelId;
        _mascotShowSubtitle = _settings.MascotShortcuts.ShowSubtitleButton;
        _mascotShowQuickAssist = _settings.MascotShortcuts.ShowQuickAssistButton;
        _mascotShowTasks = _settings.MascotShortcuts.ShowTasksButton;
        _mascotShowMedia = _settings.MascotShortcuts.ShowMediaButton;
        _mascotShowDocSearch = _settings.MascotShortcuts.ShowDocSearchButton;
        _mascotShowLanShare = _settings.MascotShortcuts.ShowLanShareButton;
        _mascotShowRecord = _settings.MascotShortcuts.ShowRecordButton;
        _mascotShowMic = _settings.MascotShortcuts.ShowMicButton;
        _mascotShowHide = _settings.MascotShortcuts.ShowHideButton;
        _showFiziboxNews = _settings.ShowFiziboxNews;
        _showServiceNotices = _settings.ShowServiceNotices;
        _autoCheckForUpdates = _settings.AutoCheckForUpdates;
        _languageToggleLabel = string.Equals(_settings.Language, "en", StringComparison.OrdinalIgnoreCase) ? "EN" : "VI";
        Lim.Desktop.App.Localization.AppLocalization.ApplyLanguage(_settings.Language);
        SyncLocalizedDynamicLabels(_settings.Language);
        _mascotShortcutsCountText = $"{_settings.MascotShortcuts.CountEnabled()}/{MascotShortcutSettings.MaxShortcuts} nút";
        ComputerUseMode effectiveMode = _autoComputerUseEnabled ? ComputerUseMode.Auto : _settings.ComputerUseMode;
        _selectedComputerUseModeOption = effectiveMode switch
        {
            ComputerUseMode.DryRun => "Chạy thử không bấm (Dry-run)",
            ComputerUseMode.Guide => "Chỉ tay hướng dẫn (Guide)",
            ComputerUseMode.Auto => "Tự động hoàn toàn (Auto · Windows Hello)",
            _ => "Hỏi từng bước (Ask · Mặc định)"
        };
        _lunaBaseUrl = _settings.Luna.BaseUrl;
        _lunaTenantSlug = _settings.Luna.TenantSlug;

        if (!_sandbox.IsEnterpriseLocked)
        {
            foreach (string dir in _settings.AllowedDirectories)
            {
                if (_sandbox.TryAddAllowedDirectory(dir, out _))
                {
                    AllowedDirectories.Add(dir);
                }
            }
        }
        else
        {
            IReadOnlyList<string>? overrideDirs = _policyReader.Read().AllowedDirectoriesOverride;
            if (overrideDirs is not null)
            {
                foreach (string dir in overrideDirs)
                {
                    AllowedDirectories.Add($"[GPO] {dir}");
                }
            }
        }

        _activeTools.ActiveRunsChanged += runs =>
        {
            System.Windows.Application.Current?.Dispatcher.Invoke(() =>
            {
                HasActiveTools = runs.Count > 0;
                ActiveToolBannerText = runs.Count > 0
                    ? $"Đang chạy {runs.Count} công cụ: {string.Join(", ", runs.Select(r => r.ToolId))}"
                    : string.Empty;
                if (runs.Any(r => r.RequiresVisibleIndicator))
                {
                    MascotMoodChanged?.Invoke(MascotMood.Alert);
                }
            });
        };

        foreach (ByomProfile profile in _settings.ByomProfiles)
        {
            ByomProfiles.Add(profile);
        }

        _selectedByomProfile = _settings.GetActiveByomProfile();
        UpdateModeLabel();
        RefreshToolRows();
        RefreshAuditLog();
    }

    public async Task InitializeAsync()
    {
        await _conversationStore.InitializeAsync();
        await _productivityStore.InitializeAsync();
        await ReloadConversationsAsync();
        await ReloadProductivityAsync();
        StartReminderTimer();
        InitializeDocumentIndexer();
        if (Conversations.Count == 0)
        {
            await CreateNewConversationAsync();
        }
        else
        {
            SelectedConversation = Conversations[0];
        }

        if (_settings.VoiceListeningEnabled && _voiceModels.HasVietnameseSttModel && _voiceModels.HasVadModel && !IsVoiceListening)
        {
            try
            {
                _speechEngine.StartListening();
                IsVoiceListening = true;
            }
            catch (Exception ex)
            {
                VoiceStatusText = $"Không tự bật được micro: {ex.Message}";
            }
        }

        if (_settings.AutoCheckForUpdates)
        {
            _ = CheckForUpdatesInternalAsync(isManual: false);
        }

        StartHouseAdsPolling();
    }

    partial void OnIsLunaModeChanged(bool value)
    {
        _settings.ActiveMode = value ? AiConnectionMode.LunaCopilot : AiConnectionMode.Byom;
        _settingsStore.Save(_settings);
        UpdateModeLabel();
    }

    partial void OnIsMascotVisibleChanged(bool value)
    {
        MascotVisibilityRequested?.Invoke(value);
    }

    partial void OnSelectedByomProfileChanged(ByomProfile? value)
    {
        if (value is null)
        {
            return;
        }

        _settings.ActiveByomProfileId = value.Id;
        _settingsStore.Save(_settings);
        ByomApiKeyInput = _secretStore.Get(ByomAiProvider.ApiKeySecretName(value.Id)) ?? string.Empty;
        UpdateModeLabel();
    }

    partial void OnSelectedConversationChanged(ConversationRecord? value)
    {
        if (value is not null)
        {
            _ = LoadMessagesAsync(value.Id);
        }
    }

    [RelayCommand]
    private async Task CreateNewConversationAsync()
    {
        string providerId = IsLunaMode ? "luna" : $"byom:{_settings.GetActiveByomProfile().Id}";
        string modelId = IsLunaMode ? "luna-copilot" : _settings.GetActiveByomProfile().ModelId;
        ConversationRecord created = await _conversationStore.CreateConversationAsync("Cuộc trò chuyện mới", providerId, modelId);
        _allConversations.Insert(0, created);
        Conversations.Insert(0, created);
        SelectedConversation = created;
        Messages.Clear();
    }

    [RelayCommand]
    private async Task DeleteConversationAsync(ConversationRecord? target)
    {
        ConversationRecord? toDelete = target ?? SelectedConversation;
        if (toDelete is null)
        {
            return;
        }

        MessageBoxResult confirm = System.Windows.MessageBox.Show(
            $"Bạn có chắc muốn xoá phiên chat \"{toDelete.Title}\" không?",
            "Xoá phiên chat — Lim Desktop",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (confirm != MessageBoxResult.Yes)
        {
            return;
        }

        bool wasSelected = SelectedConversation?.Id == toDelete.Id;
        await _conversationStore.DeleteConversationAsync(toDelete.Id);
        _allConversations.RemoveAll(c => c.Id == toDelete.Id);
        Conversations.Remove(toDelete);

        if (wasSelected)
        {
            if (Conversations.Count > 0)
            {
                SelectedConversation = Conversations[0];
            }
            else
            {
                await CreateNewConversationAsync();
            }
        }
    }

    [RelayCommand]
    private async Task SendMessageAsync()
    {
        string prompt = ComposerText.Trim();
        if ((string.IsNullOrEmpty(prompt) && PendingAttachments.Count == 0) || IsSending)
        {
            return;
        }

        if (!EnsureDataDisclosureAccepted())
        {
            return;
        }

        if (SelectedConversation is null)
        {
            await CreateNewConversationAsync();
        }

        string conversationId = SelectedConversation!.Id;
        ComposerText = string.Empty;

        List<ChatAttachmentItem> attachments = [.. PendingAttachments];
        PendingAttachments.Clear();
        OnPropertyChanged(nameof(HasPendingAttachments));

        string displayUserText = attachments.Count == 0
            ? prompt
            : string.IsNullOrEmpty(prompt)
                ? $"[Đính kèm: {string.Join(", ", attachments.Select(a => a.FileName))}]"
                : $"{prompt}\n\n[Đính kèm: {string.Join(", ", attachments.Select(a => a.FileName))}]";

        string enrichedPrompt = BuildPromptWithAttachments(prompt, attachments);

        bool replyByVoice = _pendingVoiceReply;
        _pendingVoiceReply = false;

        ChatBubbleItem userBubble = new(isUser: true, displayUserText);
        Messages.Add(userBubble);
        ChatScrollRequested?.Invoke();
        await _conversationStore.AppendMessageAsync(conversationId, new AiChatMessage(AiRole.User, enrichedPrompt));

        if (Messages.Count == 1)
        {
            string autoTitle = prompt.Length > 48 ? prompt[..48] + "…" : prompt;
            await _conversationStore.RenameConversationAsync(conversationId, autoTitle);
            await ReloadConversationsAsync(conversationId);
        }

        ChatBubbleItem assistantBubble = new(isUser: false, Lim.Desktop.App.Localization.AppLocalization.T("Đang suy nghĩ…", "Thinking…"));
        Messages.Add(assistantBubble);
        ChatScrollRequested?.Invoke();

        IsSending = true;
        StatusSummary = Lim.Desktop.App.Localization.AppLocalization.CurrentLanguage == "en" ? "Lim is thinking…" : "Lim đang suy nghĩ…";
        MascotMoodChanged?.Invoke(MascotMood.Thinking);

        _streamCts?.Cancel();
        _streamCts = new CancellationTokenSource();

        try
        {
            IAiProvider provider = CreateActiveProvider();
            List<AiChatMessage> history = (await _conversationStore.GetMessagesAsync(conversationId, _streamCts.Token)).ToList();
            List<string> imagePaths = attachments
                .Where(a => Path.GetExtension(a.FilePath).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".webp" or ".gif")
                .Select(a => a.FilePath)
                .ToList();
            if (imagePaths.Count > 0 && history.Count > 0)
            {
                history[^1] = history[^1] with { ImagePaths = imagePaths };
            }

            List<string>? lunaAttachmentIds = null;
            if (provider is LunaMobileV1Provider lunaProvider && attachments.Count > 0)
            {
                lunaAttachmentIds = [];
                foreach (ChatAttachmentItem att in attachments)
                {
                    string uploadedId = await lunaProvider.UploadFileAsync(att.FilePath, _streamCts.Token);
                    lunaAttachmentIds.Add(uploadedId);
                }
            }

            string modelId = IsLunaMode ? "luna-copilot" : _settings.GetActiveByomProfile().ModelId;
            IReadOnlyList<AiToolDefinition>? enabledTools = provider.Capabilities.SupportsLocalTools
                ? BuildEnabledToolDefinitions()
                : null;

            List<AiChatMessage> workingHistory = history.TakeLast(12).ToList();
            if (!IsLunaMode && workingHistory.All(m => m.Role != AiRole.System))
            {
                // Official Fizibox Lim Desktop brand context (forks distributing modified builds must rebrand per TRADEMARKS.md while keeping NOTICE)
                string baseSystemPrompt = Lim.Desktop.App.Localization.AppLocalization.IsEnglish
                    ? "You are Lim (Fizibox Lim Desktop), the user's Windows desktop AI assistant. " +
                      "Always reply concisely and naturally in the same language the user uses (if the user speaks/writes in English, reply in English; if in Vietnamese, reply in natural Vietnamese without mixing Chinese characters). " +
                      "About Fizibox (use only when asked about Fizibox, Fizibox.OS, or Fizibox Luna — highlight benefits and peace of mind): " +
                      "Fizibox (Fizibox Corp, https://fizibox.com) builds operational AI for enterprises from office to field, including Fizibox.OS & Fizibox Node (on-premise visual AI on existing IP cameras), Fizibox Luna Copilot (enterprise operations AI), and Fizibox Lim Desktop (open-source MPL-2.0 Windows AI assistant with local-first privacy and human-in-the-loop control). "
                    : "Bạn là Lim (Fizibox Lim Desktop), trợ lý AI trên Windows của người dùng. " +
                      "Trả lời ngắn gọn, tự nhiên theo đúng ngôn ngữ người dùng đang sử dụng (nếu người dùng nói hoặc yêu cầu bằng tiếng Anh thì trả lời hoàn toàn bằng tiếng Anh; nếu dùng tiếng Việt thì trả lời bằng tiếng Việt thuần, tuyệt đối không trộn chữ Trung Quốc). " +
                      "Kiến thức về Fizibox (chỉ dùng khi người dùng hỏi về Fizibox, Fizibox.OS hoặc Fizibox Luna — nhấn mạnh lợi ích và sự yên tâm, không nói chi tiết kỹ thuật nội bộ): " +
                      "Fizibox (Fizibox Corp, https://fizibox.com) là công ty công nghệ Việt Nam xây dựng AI vận hành doanh nghiệp từ văn phòng đến hiện trường, gồm: " +
                      "(1) Fizibox.OS & Fizibox Node: AI thị giác chạy tại chỗ trên camera IP sẵn có của nhà máy, kho, cảng để phát hiện sớm nguy cơ cháy/mất an toàn, kiểm tra chất lượng, đọc biển số/mã container và đếm hàng — không cần thay camera, vẫn chạy khi mất Internet; " +
                      "(2) Fizibox Luna (Fizibox Luna Copilot): nền tảng AI điều hành doanh nghiệp (CRM B2B, báo giá, bóc tách vật tư, sản xuất & QC, kho, công việc, hỗ trợ khách hàng và tri thức nội bộ), chạy độc lập hoặc song song ERP sẵn có, triển khai trên Cloud hoặc tại chỗ; " +
                      "(3) Fizibox Lim Desktop: trợ lý AI mã nguồn mở (MPL-2.0) trên Windows đưa Fizibox Luna hoặc model AI của riêng người dùng xuống ngay bàn làm việc, dữ liệu lưu cục bộ an toàn, con người luôn kiểm soát. ";

                if (provider.Capabilities.SupportsLocalTools)
                {
                    baseSystemPrompt += Lim.Desktop.App.Localization.AppLocalization.IsEnglish
                        ? "You have full permission to assist the user on Windows via local tools: " +
                          "tasks & reminders (todo_add, todo_list, todo_complete), .ics calendar (calendar_today), document search (docs_search), sandboxed files, and desktop control (app_launch, computer_observe, computer_focus_window, computer_click, computer_type, computer_hotkey, computer_scroll). " +
                          "IMPORTANT: Only report 'done' after actually invoking the tool in this turn and receiving a successful result. " +
                          "LANGUAGE RULE (overrides earlier turns): UI language is currently English — reply in English unless the user explicitly writes in another language."
                        : "BẠN CÓ ĐẦY ĐỦ QUYỀN HỖ TRỢ NGƯỜI DÙNG TRÊN WINDOWS qua các công cụ cục bộ: " +
                          "việc cần làm & nhắc hẹn (todo_add, todo_list, todo_complete), lịch họp .ics (calendar_today), tìm tài liệu (docs_search), tệp trong sandbox, và điều khiển ứng dụng (app_launch, computer_observe, computer_focus_window, computer_click, computer_type, computer_hotkey, computer_scroll). " +
                          "QUAN TRỌNG: Chỉ báo 'đã làm xong' sau khi đã thực sự gọi công cụ trong lượt này và nhận kết quả thành công.";
                }

                workingHistory.Insert(0, new AiChatMessage(AiRole.System, baseSystemPrompt));
            }

            bool hasRealText = false;
            int thinkingChars = 0;
            StringBuilder speechSentenceBuf = new();
            if (replyByVoice)
            {
                StopSpeakRequested?.Invoke();
            }

            HashSet<string> offeredToolNames = enabledTools is null
                ? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                : enabledTools.Select(t => t.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);

            for (int turn = 0; turn < 10; turn++)
            {
                List<AiToolCall> roundToolCalls = [];
                StringBuilder roundText = new();

                string? lunaConvId = _lunaConversationIds.TryGetValue(conversationId, out string? existingLunaId)
                    ? existingLunaId
                    : null;

                AiChatRequest req = new(
                    ConversationId: IsLunaMode ? lunaConvId : conversationId,
                    ModelId: modelId,
                    Messages: workingHistory,
                    Tools: enabledTools,
                    AttachmentIds: turn == 0 ? lunaAttachmentIds : null);

                await foreach (AiStreamEvent evt in provider.StreamAsync(req, _streamCts.Token))
                {
                    if (evt.Kind == AiStreamEventKind.ThinkingDelta && !string.IsNullOrEmpty(evt.Text))
                    {
                        thinkingChars += evt.Text.Length;
                        if (!hasRealText)
                        {
                            StatusSummary = Lim.Desktop.App.Localization.AppLocalization.CurrentLanguage == "en"
                                ? $"Lim is thinking… ({thinkingChars} chars)"
                                : $"Lim đang suy nghĩ… ({thinkingChars} ký tự)";
                        }
                    }
                    else if (evt.Kind == AiStreamEventKind.TextDelta && !string.IsNullOrEmpty(evt.Text))
                    {
                        if (!hasRealText)
                        {
                            assistantBubble.Content = string.Empty;
                            hasRealText = true;
                            StatusSummary = "Lim đang trả lời…";
                        }
                        roundText.Append(evt.Text);
                        assistantBubble.Content += evt.Text;
                        ChatScrollRequested?.Invoke();

                        if (replyByVoice)
                        {
                            speechSentenceBuf.Append(evt.Text);
                            FlushCompleteSentences(speechSentenceBuf, s => EnqueueSpeakSentenceRequested?.Invoke(s));
                        }
                    }
                    else if (evt.Kind == AiStreamEventKind.ToolCall && evt.ToolCall is not null)
                    {
                        roundToolCalls.Add(evt.ToolCall);
                    }
                    else if (evt.Kind == AiStreamEventKind.Completed && IsLunaMode && !string.IsNullOrWhiteSpace(evt.ConversationId))
                    {
                        _lunaConversationIds[conversationId] = evt.ConversationId;
                    }
                    else if (evt.Kind == AiStreamEventKind.Error)
                    {
                        assistantBubble.Content = $"[Lỗi] {evt.ErrorMessage ?? evt.ErrorCode ?? "Không rõ nguyên nhân"}";
                        hasRealText = true;
                        StatusSummary = "Lỗi kết nối AI";
                        MascotMoodChanged?.Invoke(MascotMood.Alert);
                        roundToolCalls.Clear();
                        break;
                    }
                }

                if (roundToolCalls.Count == 0)
                {
                    break;
                }

                workingHistory.Add(new AiChatMessage(AiRole.Assistant, roundText.ToString(), ToolCalls: roundToolCalls));

                ToolExecutionContext toolCtx = new(
                    EnabledRiskyTools: _settings.EnabledRiskyTools,
                    OwnerHwnd: OwnerHwndProvider?.Invoke() ?? 0,
                    ConfirmAsync: (desc, argsPreview) =>
                    {
                        bool approved = false;
                        System.Windows.Application.Current.Dispatcher.Invoke(() =>
                        {
                            approved = ShowScrollableToolConfirmationDialog(desc, argsPreview);
                        });
                        return Task.FromResult(approved);
                    },
                    AllowAutoComputerUse: AutoComputerUseEnabled,
                    ComputerUseMode: AutoComputerUseEnabled ? ComputerUseMode.Auto : _settings.ComputerUseMode,
                    HighlightTarget: HighlightTargetRequested);

                foreach (AiToolCall call in roundToolCalls)
                {
                    _streamCts.Token.ThrowIfCancellationRequested();
                    if (!offeredToolNames.Contains(call.Name))
                    {
                        _auditLogger.Record("tool", call.Name, "denied", "Model gọi công cụ không nằm trong danh sách được mời.");
                        workingHistory.Add(new AiChatMessage(
                            AiRole.Tool,
                            $"[Từ chối] Công cụ '{call.Name}' không được cấp trong phiên này.",
                            ToolCallId: call.Id,
                            ToolName: call.Name));
                        continue;
                    }

                    string toolId = MapFunctionNameToToolId(call.Name);
                    StatusSummary = $"Đang chạy công cụ {toolId}…";
                    if (!hasRealText)
                    {
                        assistantBubble.Content = $"Đang chạy: {toolId}…";
                        ChatScrollRequested?.Invoke();
                    }
                    MascotSpeechRequested?.Invoke(
                        Lim.Desktop.App.Localization.AppLocalization.T($"Đang chạy: {toolId}…", $"Running: {toolId}…"),
                        MascotMood.Thinking, 10);

                    JsonElement argsEl;
                    try
                    {
                        string rawArgs = string.IsNullOrWhiteSpace(call.ArgumentsJson) ? "{}" : call.ArgumentsJson;
                        using JsonDocument parsed = JsonDocument.Parse(rawArgs);
                        if (parsed.RootElement.ValueKind != JsonValueKind.Object)
                        {
                            throw new JsonException("Tham số công cụ phải là JSON object.");
                        }
                        argsEl = parsed.RootElement.Clone();
                    }
                    catch (Exception parseEx)
                    {
                        workingHistory.Add(new AiChatMessage(
                            AiRole.Tool,
                            $"[Lỗi tham số công cụ] Không parse được JSON tham số: {parseEx.Message}",
                            ToolCallId: call.Id,
                            ToolName: call.Name));
                        continue;
                    }

                    ToolExecutionResult res = await _toolExecutor.ExecuteAsync(toolId, argsEl, toolCtx, _streamCts.Token);
                    string toolOutput = res.Succeeded ? res.Output : $"[Lỗi công cụ] {res.Error}";
                    workingHistory.Add(new AiChatMessage(AiRole.Tool, toolOutput, ToolCallId: call.Id, ToolName: call.Name));
                }

                RefreshAuditLog();
                _ = ReloadProductivityAsync();
            }

            if (!hasRealText)
            {
                assistantBubble.Content = "[Thông báo] Mô hình không trả về nội dung văn bản.";
            }

            if (!string.IsNullOrWhiteSpace(assistantBubble.Content))
            {
                await _conversationStore.AppendMessageAsync(conversationId, new AiChatMessage(AiRole.Assistant, assistantBubble.Content));
            }

            if (!assistantBubble.Content.StartsWith("[Lỗi]", StringComparison.Ordinal))
            {
                StatusSummary = "Sẵn sàng";
                string preview = TextToSpeechService.StripMarkdownForSpeech(assistantBubble.Content);
                if (preview.Length > 220)
                {
                    preview = preview[..220] + "…";
                }
                if (!string.IsNullOrWhiteSpace(preview))
                {
                    MascotSpeechRequested?.Invoke(preview, MascotMood.Happy, 12);
                    if (replyByVoice && speechSentenceBuf.Length > 0)
                    {
                        string tail = speechSentenceBuf.ToString().Trim();
                        speechSentenceBuf.Clear();
                        if (!string.IsNullOrWhiteSpace(tail))
                        {
                            EnqueueSpeakSentenceRequested?.Invoke(tail);
                        }
                    }
                }
                else
                {
                    MascotMoodChanged?.Invoke(MascotMood.Happy);
                }
            }

            if (provider is IDisposable disp)
            {
                disp.Dispose();
            }
        }
        catch (OperationCanceledException)
        {
            if (assistantBubble.Content.StartsWith("Đang ", StringComparison.Ordinal))
            {
                assistantBubble.Content = "[Đã dừng]";
            }
            StatusSummary = "Đã dừng phản hồi";
            MascotMoodChanged?.Invoke(MascotMood.Idle);
        }
        catch (Exception ex)
        {
            assistantBubble.Content = $"[Lỗi] {ex.Message}";
            StatusSummary = "Lỗi kết nối AI";
            MascotMoodChanged?.Invoke(MascotMood.Alert);
        }
        finally
        {
            IsSending = false;
        }
    }

    [RelayCommand]
    private void StopStreaming()
    {
        _streamCts?.Cancel();
        StopSpeakRequested?.Invoke();
    }

    [RelayCommand]
    private async Task PairLunaAsync()
    {
        SaveLunaConfig();
        if (string.IsNullOrWhiteSpace(LunaBaseUrl) || string.IsNullOrWhiteSpace(LunaPairCode))
        {
            LunaAuthStatus = "Vui lòng nhập địa chỉ máy chủ Luna và mã ghép nối 8 ký tự.";
            return;
        }

        try
        {
            using LunaMobileV1Provider provider = new(_settings.Luna, _secretStore);
            await provider.PairAsync(LunaPairCode);
            LunaMeSummary me = await provider.GetMeAsync();
            LunaPairCode = string.Empty;
            LunaAuthStatus = $"Đã kết nối {me.TenantName} — {me.MemberName} ({me.MemberEmail})";
            StatusSummary = $"Luna · {me.TenantName}";
            _auditLogger.Record("auth", "luna.pair", "succeeded", me.TenantSlug);
            MascotMoodChanged?.Invoke(MascotMood.Happy);
        }
        catch (Exception ex)
        {
            LunaAuthStatus = $"Ghép nối thất bại: {ex.Message}";
            _auditLogger.Record("auth", "luna.pair", "failed", ex.Message);
        }
    }

    [RelayCommand]
    private async Task RequestLunaOtpAsync()
    {
        SaveLunaConfig();
        if (string.IsNullOrWhiteSpace(LunaBaseUrl) || string.IsNullOrWhiteSpace(LunaTenantSlug) || string.IsNullOrWhiteSpace(LunaEmail))
        {
            LunaAuthStatus = "Nhập đủ BaseUrl, Tenant Slug và Email để nhận OTP.";
            return;
        }

        try
        {
            using LunaMobileV1Provider provider = new(_settings.Luna, _secretStore);
            await provider.RequestOtpAsync(LunaTenantSlug, LunaEmail);
            LunaAuthStatus = "Đã gửi mã OTP tới email của bạn.";
        }
        catch (Exception ex)
        {
            LunaAuthStatus = $"Gửi OTP thất bại: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task VerifyLunaOtpAsync()
    {
        SaveLunaConfig();
        try
        {
            using LunaMobileV1Provider provider = new(_settings.Luna, _secretStore);
            await provider.VerifyOtpAsync(LunaTenantSlug, LunaEmail, LunaOtpCode);
            LunaMeSummary me = await provider.GetMeAsync();
            LunaOtpCode = string.Empty;
            LunaAuthStatus = $"Đã đăng nhập {me.TenantName} — {me.MemberName}";
            StatusSummary = $"Luna · {me.TenantName}";
            _auditLogger.Record("auth", "luna.otp_verify", "succeeded", me.TenantSlug);
        }
        catch (Exception ex)
        {
            LunaAuthStatus = $"Xác thực OTP thất bại: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task SaveAndCheckByomAsync()
    {
        if (SelectedByomProfile is null)
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(ByomApiKeyInput))
        {
            string normalizedEndpoint = ByomAiProvider.ValidateAndNormalizeEndpoint(SelectedByomProfile.Endpoint);
            _secretStore.SetMany(new Dictionary<string, string?>
            {
                [ByomAiProvider.ApiKeySecretName(SelectedByomProfile.Id)] = ByomApiKeyInput.Trim(),
                [ByomAiProvider.ApiKeyOriginSecretName(SelectedByomProfile.Id)] = ByomAiProvider.GetEndpointOrigin(normalizedEndpoint)
            });
        }

        _settingsStore.Save(_settings);
        UpdateModeLabel();

        using ByomAiProvider provider = new(SelectedByomProfile, _secretStore);
        AiHealthStatus health = await provider.CheckHealthAsync();
        ByomHealthText = health.IsHealthy ? $"{health.Summary} — {health.Detail}" : $"{health.Summary}: {health.Detail}";
        StatusSummary = health.IsHealthy ? $"{SelectedByomProfile.Name} · {SelectedByomProfile.ModelId}" : "Kết nối AI chưa sẵn sàng";
    }

    private static string BuildPromptWithAttachments(string prompt, List<ChatAttachmentItem> attachments)
    {
        if (attachments.Count == 0)
        {
            return prompt;
        }

        System.Text.StringBuilder sb = new();
        if (!string.IsNullOrWhiteSpace(prompt))
        {
            sb.AppendLine(prompt);
            sb.AppendLine();
        }

        foreach (ChatAttachmentItem att in attachments)
        {
            string ext = Path.GetExtension(att.FilePath).ToLowerInvariant();
            bool isText = ext is ".txt" or ".md" or ".json" or ".csv" or ".xml" or ".cs" or ".py" or ".js" or ".ts" or ".html" or ".yaml" or ".yml" or ".log";
            if (isText && File.Exists(att.FilePath) && new FileInfo(att.FilePath).Length <= 128 * 1024)
            {
                sb.AppendLine($"--- Tệp đính kèm: {att.FileName} ---");
                sb.AppendLine(File.ReadAllText(att.FilePath));
                sb.AppendLine($"--- Hết tệp: {att.FileName} ---");
            }
            else
            {
                sb.AppendLine($"[Tệp đính kèm: {att.FileName} ({att.SizeText}) — đường dẫn: {att.FilePath}]");
            }
        }

        return sb.ToString().Trim();
    }

    private static void FlushCompleteSentences(StringBuilder buffer, Action<string> emit)
    {
        while (true)
        {
            string current = buffer.ToString();
            int cut = -1;

            // Require at least ~90 clean spoken characters before splitting so short bullets/headings stay fluid
            for (int i = 0; i < current.Length; i++)
            {
                char ch = current[i];
                bool isParagraphBreak = ch == '\n' && i + 1 < current.Length && current[i + 1] == '\n';
                bool isSentenceEnd = ch is '.' or '!' or '?';
                if (!isSentenceEnd && !isParagraphBreak)
                {
                    continue;
                }

                // Avoid splitting decimals, file extensions ("1.5", "screen.png"), or numbered list prefixes ("1. ", "2. ")
                if (ch == '.')
                {
                    if (i + 1 < current.Length && char.IsLetterOrDigit(current[i + 1]))
                    {
                        continue;
                    }
                    if (i > 0 && char.IsDigit(current[i - 1]) && (i == 1 || current[i - 2] is '\n' or ' '))
                    {
                        continue;
                    }
                }

                string candidate = current[..(i + 1)];
                string cleanCandidate = TextToSpeechService.StripMarkdownForSpeech(candidate);
                if (cleanCandidate.Length >= 90)
                {
                    cut = isParagraphBreak ? i + 2 : i + 1;
                    break;
                }
            }

            // Fallback soft cut if buffer grows very long without sentence punctuation
            if (cut < 0 && TextToSpeechService.StripMarkdownForSpeech(current).Length >= 260)
            {
                int softCut = current.LastIndexOfAny([',', ';', '\n', ' '], Math.Min(current.Length - 1, 320));
                if (softCut > 80)
                {
                    cut = softCut + 1;
                }
            }

            if (cut < 0)
            {
                break;
            }

            string sentence = current[..cut].Trim();
            buffer.Remove(0, cut);
            if (!string.IsNullOrWhiteSpace(sentence))
            {
                emit(sentence);
            }
        }
    }

    private static string MapFunctionNameToToolId(string functionName)
    {
        int idx = functionName.IndexOf('_');
        return idx > 0 ? $"{functionName[..idx]}.{functionName[(idx + 1)..]}" : functionName;
    }

    private IReadOnlyList<AiToolDefinition> BuildEnabledToolDefinitions()
    {
        List<AiToolDefinition> list = [];

        void AddIfAllowed(string toolId, string description, string schemaJson)
        {
            ToolPolicyDecision dec = _policyEngine.Evaluate(toolId, _settings.EnabledRiskyTools);
            if (dec.Outcome == ToolDecisionOutcome.Denied)
            {
                return;
            }
            using JsonDocument doc = JsonDocument.Parse(schemaJson);
            list.Add(new AiToolDefinition(toolId.Replace('.', '_'), description, doc.RootElement.Clone()));
        }

        AddIfAllowed("system.resources", "Đọc CPU, ổ đĩa và top tiến trình đang chạy trên máy Windows.", """{"type":"object","properties":{}}""");
        AddIfAllowed("network.ports", "Xem các cổng TCP đang lắng nghe trên máy Windows.", """{"type":"object","properties":{}}""");
        AddIfAllowed("security.status", "Kiểm tra trạng thái Windows Defender và Tường lửa.", """{"type":"object","properties":{}}""");
        AddIfAllowed("device.screenshot", "Chụp toàn màn hình Windows và lưu vào workspace/captures.", """{"type":"object","properties":{}}""");
        AddIfAllowed("file.read", "Đọc tệp hoặc liệt kê thư mục trong workspace / thư mục được cấp phép.", """{"type":"object","properties":{"path":{"type":"string","description":"Đường dẫn tệp hoặc thư mục (để trống = workspace gốc)"}}}""");
        AddIfAllowed("file.write", "Tạo hoặc sửa tệp trong thư mục được cấp phép (tự sao lưu .lim-bak).", """{"type":"object","properties":{"path":{"type":"string"},"content":{"type":"string"}},"required":["path","content"]}""");
        AddIfAllowed("file.delete", "Đưa tệp trong thư mục được cấp phép vào Thùng rác.", """{"type":"object","properties":{"path":{"type":"string"}},"required":["path"]}""");
        AddIfAllowed("app.launch", "Mở ứng dụng hoặc đường dẫn URL trên máy người dùng.", """{"type":"object","properties":{"target":{"type":"string"}},"required":["target"]}""");
        AddIfAllowed("shell.exec", "Chạy lệnh cmd hoặc PowerShell (yêu cầu Windows Hello).", """{"type":"object","properties":{"command":{"type":"string"},"powershell":{"type":"boolean"}},"required":["command"]}""");
        AddIfAllowed("shell.python", "Chạy đoạn mã Python tạm (yêu cầu Windows Hello).", """{"type":"object","properties":{"code":{"type":"string"}},"required":["code"]}""");
        AddIfAllowed("network.scan", "Quét các thiết bị đang hoạt động trong mạng LAN nội bộ (yêu cầu Windows Hello).", """{"type":"object","properties":{"subnetPrefix":{"type":"string"}}}""");

        AddIfAllowed("computer.observe", "Quan sát cửa sổ đang mở và liệt kê các phần tử UI có thể bấm/gõ được đánh số #1..#80 kèm toạ độ.", """{"type":"object","properties":{"annotateScreenshot":{"type":"boolean","description":"true để chụp ảnh Set-of-Marks có đánh số"}}}""");
        AddIfAllowed("computer.focus_window", "Chuyển tiêu điểm sang một cửa sổ đang mở theo tên (vd: Calculator, Notepad, Chrome).", """{"type":"object","properties":{"title":{"type":"string"}},"required":["title"]}""");
        AddIfAllowed("computer.click", "Nhấp chuột vào phần tử UI theo số elementId từ computer_observe hoặc toạ độ x, y.", """{"type":"object","properties":{"elementId":{"type":"integer"},"x":{"type":"integer"},"y":{"type":"integer"},"button":{"type":"string","enum":["left","right"]},"doubleClick":{"type":"boolean"}}}""");
        AddIfAllowed("computer.type", "Gõ văn bản Unicode (tiếng Việt/Anh) vào ô đang chọn trên màn hình.", """{"type":"object","properties":{"text":{"type":"string"},"pressEnter":{"type":"boolean"}},"required":["text"]}""");
        AddIfAllowed("computer.hotkey", "Nhấn tổ hợp phím tắt trên Windows (vd: Down, Ctrl+C, Ctrl+V, Enter, Alt+F4). Hỗ trợ repeat (1-10) và delayMs.", """{"type":"object","properties":{"keys":{"type":"string"},"repeat":{"type":"integer"},"delayMs":{"type":"integer"}},"required":["keys"]}""");
        AddIfAllowed("computer.scroll", "Cuộn chuột lên (delta dương) hoặc xuống (delta âm, vd -600 để lướt trang/TikTok). Hỗ trợ repeat (1-10) và delayMs.", """{"type":"object","properties":{"delta":{"type":"integer"},"x":{"type":"integer"},"y":{"type":"integer"},"repeat":{"type":"integer"},"delayMs":{"type":"integer"}},"required":["delta"]}""");

        AddIfAllowed("todo.list", "Xem danh sách việc cần làm và nhắc hẹn hiện tại của người dùng.", """{"type":"object","properties":{"includeCompleted":{"type":"boolean"}}}""");
        AddIfAllowed("todo.add", "Thêm một việc cần làm mới hoặc đặt nhắc hẹn (dùng inMinutes cho số phút nữa, hoặc remindAt ISO-8601).", """{"type":"object","properties":{"title":{"type":"string"},"notes":{"type":"string"},"inMinutes":{"type":"integer"},"remindAt":{"type":"string"}},"required":["title"]}""");
        AddIfAllowed("todo.complete", "Đánh dấu hoàn thành một việc cần làm theo id hoặc từ khoá tiêu đề.", """{"type":"object","properties":{"id":{"type":"string"},"keyword":{"type":"string"}}}""");
        AddIfAllowed("calendar.today", "Xem lịch họp hôm nay và các sự kiện sắp tới từ lịch .ics đã đồng bộ.", """{"type":"object","properties":{"days":{"type":"integer"}}}""");
        AddIfAllowed("media.download", "Tải video (MP4) hoặc tách âm thanh (MP3) từ URL (YouTube, TikTok, Facebook, Instagram, X…). Format: best | 1080p | 720p | mp3. Chỉ tải nội dung người dùng có quyền sử dụng.", """{"type":"object","properties":{"url":{"type":"string"},"format":{"type":"string","enum":["best","1080p","720p","mp3"]}},"required":["url"]}""");

        return list;
    }

    private IAiProvider CreateActiveProvider()
    {
        bool gpoForbidsByom = _policyReader.Read().DisableByomMode;
        if (IsLunaMode || gpoForbidsByom)
        {
            // Never write settings.json inside provider factory (may be called from background translation/assist)
            LunaConnectionConfig snapshot = new()
            {
                BaseUrl = string.IsNullOrWhiteSpace(LunaBaseUrl) ? _settings.Luna.BaseUrl : LunaBaseUrl.Trim(),
                TenantSlug = string.IsNullOrWhiteSpace(LunaTenantSlug) ? _settings.Luna.TenantSlug : LunaTenantSlug.Trim(),
                DeviceId = _settings.Luna.DeviceId,
                DeviceName = _settings.Luna.DeviceName,
                Language = _settings.Luna.Language
            };
            return new LunaMobileV1Provider(snapshot, _secretStore);
        }

        ByomProfile active = _settings.GetActiveByomProfile();
        ByomProfile profileSnapshot = new()
        {
            Id = active.Id,
            Name = active.Name,
            Kind = active.Kind,
            Endpoint = active.Endpoint,
            ModelId = active.ModelId,
            AzureDeployment = active.AzureDeployment,
            AzureApiVersion = active.AzureApiVersion,
            RequiresApiKey = active.RequiresApiKey
        };
        return new ByomAiProvider(profileSnapshot, _secretStore);
    }

    private void SaveLunaConfig()
    {
        _settings.Luna.BaseUrl = LunaBaseUrl.Trim();
        _settings.Luna.TenantSlug = LunaTenantSlug.Trim();
        _settingsStore.Save(_settings);
    }

    private void UpdateModeLabel()
    {
        ActiveModeLabel = IsLunaMode
            ? "Luna Copilot"
            : _settings.GetActiveByomProfile().ModelId;
    }

    private void RefreshToolRows()
    {
        ToolRows.Clear();
        foreach (ToolDescriptor tool in LimToolCatalog.All)
        {
            ToolPolicyDecision decision = _policyEngine.Evaluate(tool.Id, _settings.EnabledRiskyTools);
            bool enabled = decision.Outcome != ToolDecisionOutcome.Denied;
            string badge = decision.LockedByEnterprisePolicy
                ? Lim.Desktop.App.Localization.AppLocalization.T("Khoá bởi GPO", "Locked by GPO")
                : tool.RiskTier switch
                {
                    ToolRiskTier.HardDenied => Lim.Desktop.App.Localization.AppLocalization.T("Cấm cứng", "Hard-denied"),
                    ToolRiskTier.Risky => enabled
                        ? Lim.Desktop.App.Localization.AppLocalization.T("Rủi ro · Đang bật", "Risky · Enabled")
                        : Lim.Desktop.App.Localization.AppLocalization.T("Rủi ro · Tắt mặc định", "Risky · Off by default"),
                    _ => tool.DefaultPermission switch
                    {
                        ToolPermissionLevel.Auto => Lim.Desktop.App.Localization.AppLocalization.T("Tự động", "Auto"),
                        ToolPermissionLevel.Ask => Lim.Desktop.App.Localization.AppLocalization.T("Hỏi xác nhận", "Ask"),
                        ToolPermissionLevel.Passkey => "Windows Hello",
                        _ => Lim.Desktop.App.Localization.AppLocalization.T("Tắt", "Off")
                    }
                };

            ToolRows.Add(new ToolRowItem(tool, enabled, badge, decision.LockedByEnterprisePolicy));
        }

        int enabledCount = ToolRows.Count(r => r.IsEnabled);
        EnabledToolsSummary = Lim.Desktop.App.Localization.AppLocalization.T(
            $"{enabledCount}/{ToolRows.Count} công cụ sẵn sàng",
            $"{enabledCount}/{ToolRows.Count} tools ready");
    }

    [RelayCommand]
    private async Task DownloadVoiceModelsAsync()
    {
        if (IsDownloadingModels)
        {
            return;
        }

        IsDownloadingModels = true;
        VoiceDownloadProgress = 0;
        try
        {
            Progress<VoiceModelProgress> prog = new(p =>
            {
                VoiceDownloadProgress = p.Percent;
                VoiceStatusText = p.StatusMessage;
            });
            await _voiceModels.DownloadMissingModelsAsync(prog);
            _auditLogger.Record("voice", "models.download", "succeeded", _voiceModels.ModelsRoot);
            RefreshVoiceStatus();
        }
        catch (Exception ex)
        {
            VoiceStatusText = $"Tải mô hình thất bại: {ex.Message}";
            _auditLogger.Record("voice", "models.download", "failed", ex.Message);
        }
        finally
        {
            IsDownloadingModels = false;
        }
    }

    [RelayCommand]
    private async Task EnrollVoiceprintAsync()
    {
        ToolPolicyDecision decision = _policyEngine.Evaluate("voice.voiceprint", _settings.EnabledRiskyTools);
        if (decision.LockedByEnterprisePolicy)
        {
            VoiceStatusText = "Tính năng dấu vân tay giọng chủ bị khoá bởi chính sách tổ chức (Registry/GPO).";
            return;
        }

        if (decision.Outcome == ToolDecisionOutcome.Denied)
        {
            MessageBoxResult warn = System.Windows.MessageBox.Show(
                "Đăng ký dấu vân tay giọng chủ sẽ lưu đặc trưng sinh trắc học giọng nói (mã hoá DPAPI cục bộ trên máy này).\n\n" +
                "Bước tiếp theo yêu cầu xác thực Windows Hello. Bạn có muốn bật và ghi mẫu giọng chủ (4 giây) không?",
                "Đăng ký dấu vân tay giọng chủ — Lim Desktop",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);

            if (warn != MessageBoxResult.Yes)
            {
                return;
            }
        }

        nint hwnd = OwnerHwndProvider?.Invoke() ?? 0;
        ConsentVerificationResult consent = await _consentVerifier.VerifyAsync(
            hwnd,
            "Xác thực Windows Hello để đăng ký dấu vân tay giọng chủ trong Lim Desktop");

        if (!consent.Verified)
        {
            VoiceStatusText = consent.ErrorMessage ?? "Xác thực Windows Hello không thành công.";
            _auditLogger.Record("voice", "voiceprint.enroll", "passkey_failed", VoiceStatusText);
            return;
        }

        _settings.EnabledRiskyTools["voice.voiceprint"] = true;
        _settingsStore.Save(_settings);
        RefreshToolRows();

        var (ok, msg) = await _speechEngine.EnrollOwnerAsync(4);
        VoiceStatusText = msg;
        _auditLogger.Record("voice", "voiceprint.enroll", ok ? "succeeded" : "failed", msg);
        RefreshVoiceStatus();
    }

    [RelayCommand]
    private void ClearVoiceprint()
    {
        _voiceprintStore.Clear();
        RequireOwnerVoiceprint = false;
        VoiceStatusText = "Đã xoá dấu vân tay giọng chủ khỏi máy.";
        _auditLogger.Record("voice", "voiceprint.clear", "succeeded");
        RefreshVoiceStatus();
    }

    [RelayCommand]
    private void ToggleVoiceListening()
    {
        try
        {
            if (IsVoiceListening)
            {
                _speechEngine.StopListening();
                IsVoiceListening = false;
                MicLevelPercent = 0;
                _settings.VoiceListeningEnabled = false;
                _settingsStore.Save(_settings);
            }
            else
            {
                _speechEngine.WakePhrase = WakePhraseInput;
                _speechEngine.RequireOwnerVoiceprint = RequireOwnerVoiceprint;
                _speechEngine.StartListening();
                IsVoiceListening = true;
                _settings.VoiceListeningEnabled = true;
                _settingsStore.Save(_settings);
            }
        }
        catch (Exception ex)
        {
            IsVoiceListening = false;
            VoiceStatusText = ex.Message;
        }
    }

    [RelayCommand]
    private void ListenForCommandNow()
    {
        try
        {
            StopSpeakRequested?.Invoke();
            _streamCts?.Cancel();
            _speechEngine.ListenForCommandNow(10);
            IsVoiceListening = true;
        }
        catch (Exception ex)
        {
            MascotSpeechRequested?.Invoke(ex.Message, MascotMood.Alert, 6);
        }
    }

    private async Task ReloadProductivityAsync()
    {
        IReadOnlyList<TodoTaskItem> tasks = await _productivityStore.ListTasksAsync(includeCompleted: true);
        IReadOnlyList<CalendarEventItem> events = await _productivityStore.ListUpcomingEventsAsync(
            DateTimeOffset.UtcNow.AddHours(-1),
            DateTimeOffset.UtcNow.AddDays(7));

        await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
        {
            DateTimeOffset now = DateTimeOffset.Now;
            TodayHeaderText = now.ToString("dddd, dd/MM/yyyy", new System.Globalization.CultureInfo("vi-VN"));

            _allTodoRows.Clear();
            int pending = 0, overdue = 0, completed = 0;
            foreach (TodoTaskItem t in tasks)
            {
                DateTimeOffset? localRemind = t.RemindAtUtc?.ToLocalTime();
                bool isOverdue = !t.IsCompleted && localRemind.HasValue && localRemind.Value < now;
                if (t.IsCompleted) completed++;
                else
                {
                    pending++;
                    if (isOverdue) overdue++;
                }

                string rem;
                string statusTag;
                if (t.IsCompleted)
                {
                    rem = localRemind.HasValue ? $"Đã hẹn: {localRemind.Value:dd/MM HH:mm}" : "Đã hoàn thành";
                    statusTag = "Đã xong";
                }
                else if (localRemind.HasValue)
                {
                    TimeSpan diff = localRemind.Value - now;
                    rem = $"Nhắc: {localRemind.Value:dd/MM HH:mm}";
                    statusTag = isOverdue
                        ? "Quá hạn"
                        : diff.TotalMinutes < 60
                            ? $"Còn {Math.Max(1, (int)Math.Round(diff.TotalMinutes))} phút"
                            : diff.TotalHours < 24
                                ? $"Còn {(int)Math.Round(diff.TotalHours)} giờ"
                                : $"Còn {(int)Math.Ceiling(diff.TotalDays)} ngày";
                }
                else
                {
                    rem = "Không hẹn giờ";
                    statusTag = "Đang chờ";
                }

                _allTodoRows.Add(new TodoRowItem(t.Id, t.Title, rem, t.IsCompleted, localRemind.HasValue, isOverdue, statusTag, localRemind?.Date));
            }

            PendingTasksCount = pending;
            OverdueTasksCount = overdue;
            CompletedTasksCount = completed;

            _allCalendarRows.Clear();
            int todayCount = 0;
            foreach (CalendarEventItem ev in events)
            {
                DateTimeOffset sLocal = ev.StartUtc.ToLocalTime();
                DateTimeOffset eLocal = ev.EndUtc.ToLocalTime();
                if (sLocal.Date == DateTime.Today) todayCount++;

                string timeText = ev.IsAllDay
                    ? $"{sLocal:dd/MM} · Cả ngày"
                    : $"{sLocal:dd/MM · HH:mm} – {eLocal:HH:mm}";

                string countdown = ev.IsAllDay
                    ? "Cả ngày"
                    : (now >= sLocal && now <= eLocal)
                        ? "Đang diễn ra"
                        : (sLocal > now)
                            ? ((sLocal - now).TotalMinutes < 60
                                ? $"Còn {Math.Max(1, (int)Math.Round((sLocal - now).TotalMinutes))} phút"
                                : (sLocal - now).TotalHours < 24
                                    ? $"Còn {(int)Math.Round((sLocal - now).TotalHours)} giờ"
                                    : $"{sLocal:dd/MM}")
                            : "Đã qua";

                _allCalendarRows.Add(new CalendarEventRowItem(ev.Id, timeText, ev.Summary, ev.Location, ev.SourceName, countdown, sLocal.Date));
            }
            TodayEventsCount = todayCount;

            CalendarIcsUrls.Clear();
            foreach (string u in _settings.CalendarIcsUrls)
            {
                CalendarIcsUrls.Add(u);
            }

            ApplyProductivityFilters();
        });
    }

    private void StartReminderTimer()
    {
        _reminderTimer?.Stop();
        _reminderTimer = new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(30)
        };
        _reminderTimer.Tick += async (_, _) => await CheckRemindersAndSyncCalendarsAsync();
        _reminderTimer.Start();
        _ = CheckRemindersAndSyncCalendarsAsync();
    }

    private async Task CheckRemindersAndSyncCalendarsAsync()
    {
        try
        {
            DateTimeOffset nowUtc = DateTimeOffset.UtcNow;

            if (_settings.CalendarIcsUrls.Count > 0 && nowUtc - _lastCalendarSyncUtc > TimeSpan.FromMinutes(15))
            {
                _lastCalendarSyncUtc = nowUtc;
                await SyncAllCalendarUrlsAsync(silent: true);
            }

            IReadOnlyList<TodoTaskItem> dueTasks = await _productivityStore.ClaimDueTaskRemindersAsync(nowUtc);
            foreach (TodoTaskItem t in dueTasks)
            {
                string msg = $"Nhắc việc: {t.Title}";
                System.Media.SystemSounds.Asterisk.Play();
                MascotSpeechRequested?.Invoke(msg, MascotMood.Happy, 15);
                ProductivityStatusText = $"Đến giờ nhắc: {t.Title}";
                if (IsVoiceListening)
                {
                    EnqueueSpeakSentenceRequested?.Invoke($"Đến giờ nhắc việc rồi nè, {t.Title}");
                }
            }

            IReadOnlyList<CalendarEventItem> dueMeetings = await _productivityStore.ClaimUpcomingEventRemindersAsync(
                nowUtc,
                _settings.MeetingReminderMinutesBefore);
            foreach (CalendarEventItem ev in dueMeetings)
            {
                int minsLeft = Math.Max(0, (int)Math.Round((ev.StartUtc - nowUtc).TotalMinutes));
                string msg = minsLeft <= 1
                    ? $"Sắp vào họp ngay: {ev.Summary}"
                    : $"Còn {minsLeft} phút nữa họp: {ev.Summary}";
                System.Media.SystemSounds.Asterisk.Play();
                MascotSpeechRequested?.Invoke(msg, MascotMood.Alert, 18);
                ProductivityStatusText = msg;
                if (IsVoiceListening)
                {
                    EnqueueSpeakSentenceRequested?.Invoke(msg);
                }
            }

            if (dueTasks.Count > 0 || dueMeetings.Count > 0)
            {
                await ReloadProductivityAsync();
            }
        }
        catch
        {
        }
    }

    [RelayCommand]
    private async Task AddTodoAsync()
    {
        string title = NewTodoTitle.Trim();
        if (string.IsNullOrWhiteSpace(title))
        {
            ProductivityStatusText = "Hãy nhập nội dung việc cần làm.";
            return;
        }

        DateTimeOffset? remindAt = ParseQuickRemindTime(NewTodoRemindInput);
        if (!string.IsNullOrWhiteSpace(NewTodoRemindInput) && remindAt is null)
        {
            ProductivityStatusText = "Giờ nhắc chưa đúng định dạng — thử '15:30', '+15p', hoặc '27/12 14:00'.";
            return;
        }

        await _productivityStore.AddTaskAsync(title, string.Empty, remindAt, remindAt);
        NewTodoTitle = string.Empty;
        NewTodoRemindInput = string.Empty;
        ProductivityStatusText = remindAt.HasValue
            ? $"Đã thêm việc & hẹn nhắc lúc {remindAt.Value.ToLocalTime():dd/MM HH:mm}."
            : "Đã thêm việc cần làm.";
        await ReloadProductivityAsync();
    }

    [RelayCommand]
    private async Task ToggleTodoCompletedAsync(TodoRowItem? item)
    {
        if (item is null)
        {
            return;
        }

        await _productivityStore.SetTaskCompletedAsync(item.Id, !item.IsCompleted);
        await ReloadProductivityAsync();
    }

    [RelayCommand]
    private async Task SnoozeTodoAsync(TodoRowItem? item)
    {
        if (item is null)
        {
            return;
        }

        await _productivityStore.SnoozeTaskAsync(item.Id, TimeSpan.FromMinutes(10));
        ProductivityStatusText = $"Đã hoãn nhắc '{item.Title}' thêm 10 phút.";
        await ReloadProductivityAsync();
    }

    [RelayCommand]
    private async Task DeleteTodoAsync(TodoRowItem? item)
    {
        if (item is null)
        {
            return;
        }

        await _productivityStore.DeleteTaskAsync(item.Id);
        await ReloadProductivityAsync();
    }

    [RelayCommand]
    private async Task AddCalendarIcsUrlAsync()
    {
        string url = NewCalendarIcsUrl.Trim();
        if (string.IsNullOrWhiteSpace(url))
        {
            ProductivityStatusText = "Hãy dán liên kết lịch .ics (HTTPS) từ Google Calendar hoặc Outlook.";
            return;
        }

        try
        {
            DateTimeOffset from = DateTimeOffset.UtcNow.AddDays(-1);
            DateTimeOffset to = DateTimeOffset.UtcNow.AddDays(30);
            IReadOnlyList<CalendarEventItem> events = await IcsCalendarParser.FetchFromUrlAsync(url, from, to);
            await _productivityStore.ReplaceCalendarSourceEventsAsync(url, events);

            if (!_settings.CalendarIcsUrls.Contains(url, StringComparer.OrdinalIgnoreCase))
            {
                _settings.CalendarIcsUrls.Add(url);
                _settingsStore.Save(_settings);
            }

            NewCalendarIcsUrl = string.Empty;
            ProductivityStatusText = $"Đã đồng bộ {events.Count} sự kiện từ lịch .ics.";
            await ReloadProductivityAsync();
        }
        catch (Exception ex)
        {
            ProductivityStatusText = $"Không đồng bộ được lịch .ics: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task RemoveCalendarIcsUrlAsync(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return;
        }

        _settings.CalendarIcsUrls.RemoveAll(u => string.Equals(u, url, StringComparison.OrdinalIgnoreCase));
        _settingsStore.Save(_settings);
        await _productivityStore.ReplaceCalendarSourceEventsAsync(url, []);
        ProductivityStatusText = "Đã gỡ nguồn lịch .ics.";
        await ReloadProductivityAsync();
    }

    [RelayCommand]
    private async Task ImportIcsFileAsync()
    {
        Microsoft.Win32.OpenFileDialog dlg = new()
        {
            Title = "Chọn tệp lịch .ics",
            Filter = "Tệp lịch iCalendar (*.ics)|*.ics|Tất cả tệp|*.*"
        };

        if (dlg.ShowDialog() != true)
        {
            return;
        }

        try
        {
            string text = await File.ReadAllTextAsync(dlg.FileName);
            string sourceName = "file:" + Path.GetFileName(dlg.FileName);
            IReadOnlyList<CalendarEventItem> events = IcsCalendarParser.Parse(
                text,
                sourceName,
                DateTimeOffset.UtcNow.AddDays(-1),
                DateTimeOffset.UtcNow.AddDays(30));
            await _productivityStore.ReplaceCalendarSourceEventsAsync(sourceName, events);
            ProductivityStatusText = $"Đã nhập {events.Count} sự kiện từ {Path.GetFileName(dlg.FileName)}.";
            await ReloadProductivityAsync();
        }
        catch (Exception ex)
        {
            ProductivityStatusText = $"Không đọc được tệp .ics: {ex.Message}";
        }
    }

    [RelayCommand]
    private void StopMediaDownload()
    {
        try
        {
            _mediaQueueCts?.Cancel();
            MediaDownloadStatusText = "Đang dừng hàng đợi tải…";
        }
        catch
        {
        }
    }

    [RelayCommand]
    private void ClearMediaQueue()
    {
        if (IsDownloadingMedia)
        {
            return;
        }

        MediaQueueItems.Clear();
    }

    [RelayCommand]
    private async Task DownloadMediaAsync()
    {
        if (IsDownloadingMedia)
        {
            return;
        }

        List<string> urls = (MediaDownloadUrl ?? string.Empty)
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (urls.Count == 0)
        {
            MediaDownloadStatusText = "Hãy dán ít nhất 1 liên kết (mỗi dòng 1 link).";
            return;
        }

        MediaDownloadPreset preset = SelectedMediaFormatOption switch
        {
            "Video 1080p (MP4)" or "1080p Video (MP4)" => MediaDownloadPreset.Mp41080p,
            "Video 720p (MP4)" or "720p Video (MP4)" => MediaDownloadPreset.Mp4720p,
            "Chỉ âm thanh (MP3)" or "Audio Only (MP3)" => MediaDownloadPreset.AudioMp3,
            _ => MediaDownloadPreset.BestMp4
        };

        List<MediaQueueRowItem> batchItems = [];
        List<string> failedLines = [];
        foreach (string u in urls)
        {
            var (valid, normalized, _) = MediaDownloadService.ValidateMediaUrl(u);
            if (valid && !string.IsNullOrEmpty(normalized))
            {
                string source = MediaDownloadService.ResolveSourceSubfolder(normalized, preset);
                MediaQueueRowItem row = new(normalized, source);
                batchItems.Add(row);
                MediaQueueItems.Insert(0, row);
            }
            else
            {
                failedLines.Add(u);
            }
        }

        if (batchItems.Count == 0)
        {
            MediaDownloadStatusText = "Không có liên kết http/https hợp lệ nào để tải.";
            return;
        }

        IsDownloadingMedia = true;
        _mediaQueueCts?.Dispose();
        _mediaQueueCts = new CancellationTokenSource();
        CancellationToken ct = _mediaQueueCts.Token;

        int succeeded = 0;
        int skipped = 0;
        object syncLock = new();
        string lastError = string.Empty;

        try
        {
            MediaDownloadService svc = new(_sandbox.WorkspaceRoot);
            using SemaphoreSlim globalGate = new(3, 3);
            MediaDownloadStatusText = $"Đang xử lý hàng đợi {batchItems.Count} liên kết (tối đa 3 song song, 1 luồng/domain)…";

            List<Task> tasks = batchItems.Select(async item =>
            {
                try
                {
                    await globalGate.WaitAsync(ct);
                }
                catch (OperationCanceledException)
                {
                    System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => item.SetState("Đã dừng", "#64748B", "Hàng đợi đã bị dừng."));
                    lock (syncLock) { failedLines.Add(item.Url); }
                    return;
                }

                try
                {
                    System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => item.SetState("Đang tải", "#0D9488", "Đang kết nối…"));
                    MediaDownloadResult res = await svc.DownloadAsync(
                        item.Url,
                        preset,
                        onProgress: msg => System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
                        {
                            item.DetailText = msg;
                            MediaDownloadStatusText = $"[{item.SourceLabel}] {msg}";
                        }),
                        ct: ct);

                    if (res.Succeeded && res.SkippedDuplicate)
                    {
                        Interlocked.Increment(ref skipped);
                        System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => item.SetState("Trùng · Bỏ qua", "#D97706", res.Message));
                    }
                    else if (res.Succeeded)
                    {
                        Interlocked.Increment(ref succeeded);
                        System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => item.SetState("Hoàn thành", "#16A34A", res.Message));
                    }
                    else
                    {
                        lock (syncLock)
                        {
                            failedLines.Add(item.Url);
                            lastError = res.Message;
                        }
                        System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => item.SetState("Lỗi", "#DC2626", res.Message));
                    }
                }
                catch (OperationCanceledException)
                {
                    lock (syncLock) { failedLines.Add(item.Url); }
                    System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => item.SetState("Đã dừng", "#64748B", "Đã dừng theo yêu cầu."));
                }
                catch (Exception ex)
                {
                    lock (syncLock)
                    {
                        failedLines.Add(item.Url);
                        lastError = ex.Message;
                    }
                    System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => item.SetState("Lỗi", "#DC2626", ex.Message));
                }
                finally
                {
                    globalGate.Release();
                }
            }).ToList();

            await Task.WhenAll(tasks);

            MediaDownloadUrl = string.Join(Environment.NewLine, failedLines);
            if (failedLines.Count == 0)
            {
                string skipNote = skipped > 0 ? $" (bỏ qua {skipped} link trùng)" : string.Empty;
                MediaDownloadStatusText = $"Hoàn tất: tải mới {succeeded}/{batchItems.Count} liên kết{skipNote} vào thư mục downloads.";
                MascotSpeechRequested?.Invoke(
                    Lim.Desktop.App.Localization.AppLocalization.T($"Đã tải xong {succeeded} tệp media rồi nè!", $"Downloaded {succeeded} media file(s)!"),
                    MascotMood.Happy, 6);
            }
            else
            {
                MediaDownloadStatusText = $"Tải mới {succeeded}, trùng {skipped}, còn {failedLines.Count} link lỗi/dừng (đã giữ lại trong ô nhập để bấm Tải ngay thử lại). {lastError}";
            }
        }
        catch (Exception ex)
        {
            MediaDownloadStatusText = $"Tải thất bại: {ex.Message}";
        }
        finally
        {
            IsDownloadingMedia = false;
        }
    }

    [RelayCommand]
    private async Task GenerateVideoSubtitleAsync()
    {
        if (IsDownloadingMedia)
        {
            return;
        }

        Microsoft.Win32.OpenFileDialog dlg = new()
        {
            Title = "Chọn tệp video cần tạo phụ đề tiếng Việt (.srt)",
            Filter = "Tệp Video / Audio|*.mp4;*.mkv;*.mov;*.webm;*.mp3;*.wav;*.m4a|Tất cả tệp|*.*"
        };
        if (dlg.ShowDialog() != true)
        {
            return;
        }

        IsDownloadingMedia = true;
        string inputPath = dlg.FileName;
        string tempWav = Path.Combine(Path.GetTempPath(), $"lim-sub-{Guid.NewGuid():N}.wav");
        try
        {
            MediaDownloadStatusText = "Đang trích xuất âm thanh từ video…";
            MediaDownloadResult extractRes = await MediaDownloadService.ExtractAudioToWav16kAsync(inputPath, tempWav);
            if (!extractRes.Succeeded)
            {
                MediaDownloadStatusText = extractRes.Message;
                return;
            }

            if (!_voiceModels.HasVietnameseSttModel)
            {
                MediaDownloadStatusText = "Chưa cài mô hình nhận diện giọng nói VietASR (vào Cài đặt → Giọng nói để tải).";
                return;
            }

            MediaDownloadStatusText = "Đang nhận diện lời nói tiếng Việt offline (VietASR)…";
            string transcript = await Task.Run(() => TranscribeWavFileOffline(tempWav));
            if (string.IsNullOrWhiteSpace(transcript))
            {
                MediaDownloadStatusText = "Không nhận diện được lời nói trong video.";
                return;
            }

            string srtPath = Path.ChangeExtension(inputPath, ".vi.srt");
            List<SrtSubtitleCue> cues = SplitTranscriptToSrtCues(transcript);
            await File.WriteAllTextAsync(srtPath, MediaDownloadService.BuildSrtContent(cues), new UTF8Encoding(false));
            MediaDownloadStatusText = $"Đã tạo xong phụ đề ({cues.Count} câu): {srtPath}";
            MascotSpeechRequested?.Invoke(
                Lim.Desktop.App.Localization.AppLocalization.T("Đã xuất xong tệp phụ đề .srt rồi nè!", "Exported .srt subtitle file!"),
                MascotMood.Happy, 6);
        }
        catch (Exception ex)
        {
            MediaDownloadStatusText = $"Lỗi tạo phụ đề: {ex.Message}";
        }
        finally
        {
            IsDownloadingMedia = false;
            try { if (File.Exists(tempWav)) File.Delete(tempWav); } catch { }
        }
    }

    private string TranscribeWavFileOffline(string wavPath)
    {
        byte[] bytes = File.ReadAllBytes(wavPath);
        const int headerLen = 44;
        if (bytes.Length <= headerLen)
        {
            return string.Empty;
        }

        float[] samples = SherpaSpeechEngine.Pcm16ToFloat(bytes[headerLen..], bytes.Length - headerLen);
        SherpaOnnx.OfflineRecognizerConfig cfg = new();
        cfg.FeatConfig.SampleRate = 16000;
        cfg.FeatConfig.FeatureDim = 80;
        cfg.ModelConfig.Transducer.Encoder = _voiceModels.EncoderPath!;
        cfg.ModelConfig.Transducer.Decoder = _voiceModels.DecoderPath!;
        cfg.ModelConfig.Transducer.Joiner = _voiceModels.JoinerPath!;
        cfg.ModelConfig.Tokens = _voiceModels.TokensPath;
        cfg.ModelConfig.NumThreads = Math.Clamp(Environment.ProcessorCount / 2, 2, 4);
        cfg.ModelConfig.Debug = 0;
        cfg.DecodingMethod = "greedy_search";

        using SherpaOnnx.OfflineRecognizer rec = new(cfg);
        StringBuilder sb = new();
        const int chunkSamples = 16000 * 20; // 20s chunks
        for (int offset = 0; offset < samples.Length; offset += chunkSamples)
        {
            int len = Math.Min(chunkSamples, samples.Length - offset);
            float[] slice = new float[len];
            Array.Copy(samples, offset, slice, 0, len);
            using SherpaOnnx.OfflineStream stream = rec.CreateStream();
            stream.AcceptWaveform(16000, slice);
            rec.Decode(stream);
            string piece = stream.Result.Text?.Trim() ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(piece))
            {
                if (sb.Length > 0) sb.Append(' ');
                sb.Append(piece);
            }
        }
        return sb.ToString();
    }

    private static List<SrtSubtitleCue> SplitTranscriptToSrtCues(string transcript)
    {
        string[] words = transcript.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        List<SrtSubtitleCue> cues = [];
        const int wordsPerCue = 10;
        double sec = 0.0;
        for (int i = 0; i < words.Length; i += wordsPerCue)
        {
            string line = string.Join(' ', words.Skip(i).Take(wordsPerCue));
            double dur = Math.Max(2.2, line.Split(' ').Length * 0.38);
            cues.Add(new SrtSubtitleCue(TimeSpan.FromSeconds(sec), TimeSpan.FromSeconds(sec + dur), line));
            sec += dur;
        }
        return cues;
    }

    [RelayCommand]
    private void OpenDownloadsFolder()
    {
        try
        {
            string dir = Path.Combine(_sandbox.WorkspaceRoot, "downloads");
            Directory.CreateDirectory(dir);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", dir) { UseShellExecute = true });
        }
        catch
        {
        }
    }

    [RelayCommand]
    private Task RefreshCalendarsAsync() => SyncAllCalendarUrlsAsync(silent: false);

    private async Task SyncAllCalendarUrlsAsync(bool silent)
    {
        if (_settings.CalendarIcsUrls.Count == 0)
        {
            if (!silent)
            {
                ProductivityStatusText = "Chưa có liên kết lịch .ics nào. Hãy dán link .ics HTTPS hoặc nhập tệp .ics.";
            }
            return;
        }

        int total = 0;
        DateTimeOffset from = DateTimeOffset.UtcNow.AddDays(-1);
        DateTimeOffset to = DateTimeOffset.UtcNow.AddDays(30);
        foreach (string url in _settings.CalendarIcsUrls.ToList())
        {
            try
            {
                IReadOnlyList<CalendarEventItem> events = await IcsCalendarParser.FetchFromUrlAsync(url, from, to);
                await _productivityStore.ReplaceCalendarSourceEventsAsync(url, events);
                total += events.Count;
            }
            catch
            {
            }
        }

        if (!silent)
        {
            ProductivityStatusText = $"Đã làm mới {total} sự kiện từ {_settings.CalendarIcsUrls.Count} nguồn lịch .ics.";
        }
        await ReloadProductivityAsync();
    }

    public static DateTimeOffset? ParseQuickRemindTime(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        string s = raw.Trim().ToLowerInvariant();
        if (s.StartsWith('+'))
        {
            s = s[1..];
        }

        // Relative minutes/hours like "15p", "30m", "2h"
        if ((s.EndsWith('p') || s.EndsWith('m')) && int.TryParse(s[..^1], out int mins) && mins > 0)
        {
            return DateTimeOffset.Now.AddMinutes(mins);
        }
        if (s.EndsWith('h') && int.TryParse(s[..^1], out int hrs) && hrs > 0)
        {
            return DateTimeOffset.Now.AddHours(hrs);
        }

        // Time today/tomorrow like "15:30"
        if (TimeSpan.TryParseExact(s, @"hh\:mm", System.Globalization.CultureInfo.InvariantCulture, out TimeSpan tod) ||
            TimeSpan.TryParseExact(s, @"h\:mm", System.Globalization.CultureInfo.InvariantCulture, out tod))
        {
            DateTime local = DateTime.Today.Add(tod);
            if (local <= DateTime.Now)
            {
                local = local.AddDays(1);
            }
            return new DateTimeOffset(local);
        }

        // Full date/time like "27/12 14:00" or ISO-8601
        string[] formats = ["dd/MM HH:mm", "d/M HH:mm", "dd/MM/yyyy HH:mm", "yyyy-MM-dd HH:mm"];
        if (DateTime.TryParseExact(raw.Trim(), formats, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeLocal, out DateTime parsedDt))
        {
            return new DateTimeOffset(parsedDt);
        }

        if (DateTimeOffset.TryParse(raw.Trim(), out DateTimeOffset dto))
        {
            return dto;
        }

        return null;
    }

    [RelayCommand]
    private void OpenExternalUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out Uri? uri))
        {
            return;
        }

        if (!uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase) &&
            !uri.Scheme.Equals("mailto", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch
        {
        }
    }

    [RelayCommand]
    private void OpenLocalDataFolder()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.DataRoot);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", AppPaths.DataRoot) { UseShellExecute = true });
        }
        catch
        {
        }
    }

    [RelayCommand]
    private void OpenUserGuide()
    {
        string localGuide = Path.Combine(AppContext.BaseDirectory, "USER_GUIDE.md");
        if (File.Exists(localGuide))
        {
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(localGuide) { UseShellExecute = true });
                return;
            }
            catch
            {
            }
        }

        OpenExternalUrl("https://github.com/Fizibox-Corp/Fizibox.LimDesktop/blob/main/USER_GUIDE.md");
    }

    [RelayCommand]
    private void SubmitFeedbackToGitHub()
    {
        string title = FeedbackTitle.Trim();
        string body = FeedbackBody.Trim();
        if (string.IsNullOrWhiteSpace(title) && string.IsNullOrWhiteSpace(body))
        {
            FeedbackStatusText = "Hãy nhập tiêu đề hoặc nội dung góp ý trước khi gửi.";
            return;
        }

        string fullTitle = $"[{SelectedFeedbackCategory}] {(string.IsNullOrWhiteSpace(title) ? "Góp ý từ Fizibox Lim Desktop" : title)}";
        string fullBody =
            $"{body}\n\n" +
            $"---\n" +
            $"- Phiên bản: {AppVersionText}\n" +
            $"- Hệ điều hành: {Environment.OSVersion}\n" +
            $"- Chế độ AI: {(IsLunaMode ? "Fizibox Luna" : "BYOM")}\n";

        string url = "https://github.com/Fizibox-Corp/Fizibox.LimDesktop/issues/new"
            + $"?title={Uri.EscapeDataString(fullTitle)}"
            + $"&body={Uri.EscapeDataString(fullBody)}";

        OpenExternalUrl(url);
        FeedbackStatusText = "Đã mở trang GitHub Issue với nội dung điền sẵn để bạn xem lại và gửi.";
        FeedbackTitle = string.Empty;
        FeedbackBody = string.Empty;
    }

    public void ShutdownVoice()
    {
        _reminderTimer?.Stop();
        _adRotateTimer?.Stop();
        _houseAdsRefreshTimer?.Stop();
        _speechEngine.Dispose();
        _docIndexWorker?.Dispose();
        _lanShare?.Dispose();
        _houseAdsService.Dispose();
    }

    private string ResolveHouseAdsBaseUrl() =>
        HouseAdsService.ResolveBaseUrl(IsLunaMode ? _settings.Luna.BaseUrl : null, _settings.HouseAdsBaseUrl);

    private void StartHouseAdsPolling()
    {
        _ = RefreshHouseAdsAsync();
        if (_houseAdsRefreshTimer is null)
        {
            _houseAdsRefreshTimer = new System.Windows.Threading.DispatcherTimer
            {
                Interval = TimeSpan.FromMinutes(30)
            };
            _houseAdsRefreshTimer.Tick += (_, _) => _ = RefreshHouseAdsAsync();
            _houseAdsRefreshTimer.Start();
        }
    }

    private async Task RefreshHouseAdsAsync()
    {
        if (!ShowFiziboxNews && !ShowServiceNotices)
        {
            HasActiveFiziboxAd = false;
            HasActiveServiceNotice = false;
            return;
        }

        string baseUrl = ResolveHouseAdsBaseUrl();
        bool isSignedInLuna = IsLunaMode && !string.IsNullOrWhiteSpace(_settings.Luna.TenantSlug) && !string.IsNullOrWhiteSpace(_secretStore.Get("luna.access_token"));
        HashSet<string> dismissed = _settings.DismissedNoticeIds.ToHashSet(StringComparer.OrdinalIgnoreCase);

        HouseAdsFetchResult result = await _houseAdsService.FetchAsync(
            baseUrl: baseUrl,
            showFiziboxNews: ShowFiziboxNews && !_adsHiddenForSession,
            showServiceNotices: ShowServiceNotices,
            isProTier: isSignedInLuna,
            lang: _settings.Language,
            tenantSlugIfSignedIn: isSignedInLuna ? _settings.Luna.TenantSlug : null,
            dismissedNoticeIds: dismissed);

        System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            _loadedAds = result.Ads.ToList();
            _loadedNotices = result.Notices.ToList();
            _activeAdIndex = 0;

            ShowCurrentNotice();
            ShowCurrentAd();

            _adRotateTimer?.Stop();
            if (_loadedAds.Count > 1 && ShowFiziboxNews && !_adsHiddenForSession)
            {
                _adRotateTimer = new System.Windows.Threading.DispatcherTimer
                {
                    Interval = TimeSpan.FromSeconds(result.RotateSeconds)
                };
                _adRotateTimer.Tick += (_, _) =>
                {
                    if (_loadedAds.Count == 0 || _adsHiddenForSession || !ShowFiziboxNews)
                    {
                        _adRotateTimer?.Stop();
                        return;
                    }
                    _activeAdIndex = (_activeAdIndex + 1) % _loadedAds.Count;
                    ShowCurrentAd();
                };
                _adRotateTimer.Start();
            }
        });
    }

    private void ShowCurrentAd()
    {
        if (_adsHiddenForSession || !ShowFiziboxNews || _loadedAds.Count == 0)
        {
            _currentAd = null;
            HasActiveFiziboxAd = false;
            HasActiveFiziboxAdImage = false;
            ActiveFiziboxAdImage = null;
            return;
        }

        HouseAdItem ad = _loadedAds[_activeAdIndex % _loadedAds.Count];
        _currentAd = ad;
        ActiveFiziboxAdTitle = ad.Title;
        ActiveFiziboxAdText = ad.Text;
        HasActiveFiziboxAd = true;
        HasActiveFiziboxAdImage = false;
        ActiveFiziboxAdImage = null;

        string baseUrl = ResolveHouseAdsBaseUrl();
        _ = _houseAdsService.TrackImpressionOnceAsync(baseUrl, ad.Id);

        if (!string.IsNullOrWhiteSpace(ad.ImageUrl))
        {
            string capturedId = ad.Id;
            string capturedUrl = ad.ImageUrl;
            _ = Task.Run(async () =>
            {
                byte[]? bytes = await _houseAdsService.DownloadImageBytesAsync(capturedUrl);
                if (bytes is null || bytes.Length == 0) return;
                System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
                {
                    if (_currentAd?.Id != capturedId) return;
                    try
                    {
                        System.Windows.Media.Imaging.BitmapImage bmp = new();
                        bmp.BeginInit();
                        bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                        bmp.StreamSource = new MemoryStream(bytes);
                        bmp.EndInit();
                        bmp.Freeze();
                        ActiveFiziboxAdImage = bmp;
                        HasActiveFiziboxAdImage = true;
                    }
                    catch
                    {
                        HasActiveFiziboxAdImage = false;
                    }
                });
            });
        }
    }

    private void ShowCurrentNotice()
    {
        if (!ShowServiceNotices || _loadedNotices.Count == 0)
        {
            _currentNotice = null;
            HasActiveServiceNotice = false;
            ActiveServiceNoticeActions.Clear();
            return;
        }

        HouseAdItem notice = _loadedNotices[0];
        _currentNotice = notice;
        ActiveServiceNoticeTitle = notice.Title;
        ActiveServiceNoticeText = notice.Text;
        ActiveServiceNoticeDismissible = notice.Dismissible;
        (ActiveServiceNoticeBorderColor, ActiveServiceNoticeBgColor) = notice.Severity switch
        {
            "danger" => ("#DC2626", "#FEF2F2"),
            "warning" => ("#D97706", "#FFFBEB"),
            "success" => ("#16A34A", "#F0FDF4"),
            _ => ("#7E5394", "#F3ECF8")
        };

        ActiveServiceNoticeActions.Clear();
        if (notice.Actions is not null)
        {
            foreach (HouseAdAction a in notice.Actions.Take(HouseAdsService.MaxNoticeActions))
            {
                ActiveServiceNoticeActions.Add(new ServiceNoticeActionItem(a.Label, a.Kind, a.Url));
            }
        }

        HasActiveServiceNotice = true;
        _ = _houseAdsService.TrackImpressionOnceAsync(ResolveHouseAdsBaseUrl(), notice.Id);
    }

    [RelayCommand]
    private void OpenActiveFiziboxAd()
    {
        if (_currentAd is null) return;
        _ = _houseAdsService.TrackEventAsync(ResolveHouseAdsBaseUrl(), _currentAd.Id, "click");
        if (!string.IsNullOrWhiteSpace(_currentAd.Link))
        {
            OpenExternalUrl(_currentAd.Link);
        }
    }

    [RelayCommand]
    private void DismissFiziboxAdForSession()
    {
        _adsHiddenForSession = true;
        HasActiveFiziboxAd = false;
        _adRotateTimer?.Stop();
    }

    [RelayCommand]
    private void InvokeServiceNoticeAction(ServiceNoticeActionItem? action)
    {
        if (action is null || _currentNotice is null) return;
        string baseUrl = ResolveHouseAdsBaseUrl();
        if (string.Equals(action.Kind, "ack", StringComparison.OrdinalIgnoreCase))
        {
            _ = _houseAdsService.TrackEventAsync(baseUrl, _currentNotice.Id, "ack");
            PersistDismissedNotice(_currentNotice.Id);
        }
        else if (!string.IsNullOrWhiteSpace(action.Url))
        {
            _ = _houseAdsService.TrackEventAsync(baseUrl, _currentNotice.Id, "click");
            OpenExternalUrl(action.Url);
        }
    }

    [RelayCommand]
    private void DismissActiveServiceNotice()
    {
        if (_currentNotice is null) return;
        _ = _houseAdsService.TrackEventAsync(ResolveHouseAdsBaseUrl(), _currentNotice.Id, "dismiss");
        PersistDismissedNotice(_currentNotice.Id);
    }

    private void PersistDismissedNotice(string noticeId)
    {
        if (!_settings.DismissedNoticeIds.Contains(noticeId, StringComparer.OrdinalIgnoreCase))
        {
            _settings.DismissedNoticeIds.Add(noticeId);
            _settingsStore.Save(_settings);
        }
        _loadedNotices.RemoveAll(n => string.Equals(n.Id, noticeId, StringComparison.OrdinalIgnoreCase));
        ShowCurrentNotice();
    }

    private LimLanShareService EnsureLanShareService()
    {
        if (_lanShare is not null)
        {
            _lanShare.Alias = string.IsNullOrWhiteSpace(LanShareAlias) ? Environment.MachineName : LanShareAlias.Trim();
            _lanShare.Pin = LanSharePin?.Trim() ?? string.Empty;
            return _lanShare;
        }

        _lanShare = new LimLanShareService(LimLanShareService.GetDefaultReceivedDirectory(), LanShareAlias);
        _lanShare.Pin = LanSharePin?.Trim() ?? string.Empty;
        _lanShare.PeerDiscovered += peer => System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => UpsertLanPeer(peer));
        _lanShare.FileReceived += rec => System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            LanReceivedFiles.Insert(0, new LanReceivedFileRowItem(rec));
            MascotSpeechRequested?.Invoke(
                Lim.Desktop.App.Localization.AppLocalization.T($"Vừa nhận tệp \"{rec.FileName}\" từ {rec.SenderAlias}!", $"Received \"{rec.FileName}\" from {rec.SenderAlias}!"),
                MascotMood.Happy, 6);
        });
        _lanShare.StatusChanged += msg => System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            LanShareStatusText = msg;
            if (_lanShare is not null && !_lanShare.IsRunning)
            {
                LanShareToggleButtonText = "Bật nhận tệp LAN";
                LanShareAddressText = "Đang tắt (không mở cổng)";
            }
        });
        _lanShare.ConfirmIncomingTransferAsync = req =>
        {
            bool accepted = false;
            System.Windows.Application.Current?.Dispatcher.Invoke(() =>
            {
                string filePreview = string.Join("\n", req.Files.Take(10).Select(f => $"• {f.FileName} ({f.SizeBytes / 1024.0:F1} KB)"));
                if (req.Files.Count > 10)
                {
                    filePreview += $"\n… và {req.Files.Count - 10} tệp khác";
                }
                double totalMb = req.TotalBytes / (1024.0 * 1024.0);
                string dangerWarning = req.HasDangerousExtensions
                    ? "\n\n⚠ CẢNH BÁO: Có tệp thực thi hoặc chứa macro (.exe, .lnk, .js, .ps1, .docm…). Chỉ đồng ý nếu bạn tin chắc người gửi!"
                    : string.Empty;
                MessageBoxResult r = System.Windows.MessageBox.Show(
                    $"Tên do máy gửi tự khai: «{req.SenderAlias}»\n" +
                    $"Địa chỉ IP: {req.SenderIp}  ·  Vân tay rút gọn: {req.SenderFingerprintShort}\n\n" +
                    $"Muốn gửi {req.Files.Count} tệp ({totalMb:F2} MB):\n{filePreview}{dangerWarning}\n\n" +
                    $"Tệp sẽ được kiểm tra SHA-256, gắn cờ bảo vệ Mark-of-the-Web và lưu tại Downloads\\Lim LAN.\nBạn có đồng ý nhận không?",
                    "Nhận tệp LAN — Fizibox Lim",
                    MessageBoxButton.YesNo,
                    req.HasDangerousExtensions ? MessageBoxImage.Warning : MessageBoxImage.Question);
                accepted = r == MessageBoxResult.Yes;
            });
            return Task.FromResult(accepted);
        };
        return _lanShare;
    }

    private void UpsertLanPeer(LanPeerInfo peer)
    {
        List<LanPeerInfo> current = LanPeers.Select(p => p.Peer).Where(p => !string.Equals(p.Fingerprint, peer.Fingerprint, StringComparison.OrdinalIgnoreCase)).ToList();
        current.Add(peer);
        HashSet<string> duplicateAliases = current
            .GroupBy(p => p.Alias, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        LanPeers.Clear();
        foreach (LanPeerInfo p in current.OrderBy(x => x.Alias, StringComparer.OrdinalIgnoreCase))
        {
            LanPeers.Add(new LanPeerRowItem(p, duplicateAliases.Contains(p.Alias)));
        }
    }

    [RelayCommand]
    private void ToggleLanShareServer()
    {
        LimLanShareService svc = EnsureLanShareService();
        if (svc.IsRunning)
        {
            svc.Stop();
            LanShareToggleButtonText = "Bật nhận tệp LAN";
            LanShareAddressText = "Đang tắt (không mở cổng)";
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(LanSharePin) && LanSharePin.Trim().Length < LimLanShareService.MinPinLength)
            {
                LanShareStatusText = $"Mã PIN phải có ít nhất {LimLanShareService.MinPinLength} ký tự (hoặc để trống).";
                return;
            }
            svc.Start();
            LanShareToggleButtonText = "Tắt nhận tệp LAN";
            LanShareAddressText = $"{LimLanShareService.GetPrimaryLocalIpv4()}:{svc.ListeningPort} · fp:{svc.ShortFingerprint}";
            _ = svc.AnnouncePresenceAsync();
        }
    }

    [RelayCommand]
    private async Task RefreshLanPeersAsync()
    {
        LimLanShareService svc = EnsureLanShareService();
        if (!svc.IsRunning)
        {
            svc.Start();
            LanShareToggleButtonText = "Tắt nhận tệp LAN";
            LanShareAddressText = $"{LimLanShareService.GetPrimaryLocalIpv4()}:{svc.ListeningPort}";
        }
        LanShareStatusText = "Đang quét các máy Fizibox Lim trong mạng LAN…";
        await svc.AnnouncePresenceAsync();
    }

    [RelayCommand]
    private async Task ProbeManualLanPeerAsync()
    {
        string raw = (LanManualPeerIp ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(raw))
        {
            LanShareStatusText = "Hãy nhập địa chỉ IP của máy Lim đích (ví dụ 192.168.1.25 hoặc 192.168.1.25:53318).";
            return;
        }

        string ip = raw;
        int port = LimLanShareService.DefaultPort;
        int colon = raw.LastIndexOf(':');
        if (colon > 0 && int.TryParse(raw[(colon + 1)..], out int parsedPort))
        {
            ip = raw[..colon];
            port = parsedPort;
        }

        try
        {
            LimLanShareService svc = EnsureLanShareService();
            LanShareStatusText = $"Đang kết nối TLS tới {ip}:{port}…";
            LanPeerInfo? peer = await svc.ProbePeerAsync(ip, port);
            if (peer is not null)
            {
                UpsertLanPeer(peer);
                SelectedLanPeer = LanPeers.FirstOrDefault(p => p.Peer.Fingerprint == peer.Fingerprint);
                LanShareStatusText = $"Đã kết nối an toàn với \"{peer.Alias}\" ({peer.IpAddress}:{peer.Port}).";
            }
            else
            {
                LanShareStatusText = "Không nhận được thông tin từ máy đích.";
            }
        }
        catch (Exception ex)
        {
            LanShareStatusText = $"Không kết nối được tới {ip}:{port}: {ex.Message}";
        }
    }

    public void AddLanFilesToSend(IEnumerable<string> paths)
    {
        foreach (string p in paths)
        {
            if (File.Exists(p) && !_lanPendingFiles.Contains(p, StringComparer.OrdinalIgnoreCase))
            {
                _lanPendingFiles.Add(p);
            }
        }

        LanPendingFilesSummary = _lanPendingFiles.Count == 0
            ? "Chưa chọn tệp nào."
            : $"Đã chọn {_lanPendingFiles.Count} tệp: {string.Join(", ", _lanPendingFiles.Take(3).Select(Path.GetFileName))}" + (_lanPendingFiles.Count > 3 ? "…" : string.Empty);
    }

    [RelayCommand]
    private void PickLanFilesToSend()
    {
        Microsoft.Win32.OpenFileDialog dlg = new()
        {
            Title = "Chọn tệp để gửi qua LAN — Fizibox Lim",
            Multiselect = true
        };
        if (dlg.ShowDialog() == true && dlg.FileNames.Length > 0)
        {
            AddLanFilesToSend(dlg.FileNames);
        }
    }

    [RelayCommand]
    private async Task SendSelectedLanFilesAsync()
    {
        if (SelectedLanPeer is null)
        {
            LanShareStatusText = "Hãy chọn 1 máy Fizibox Lim đích ở danh sách bên trái.";
            return;
        }

        if (_lanPendingFiles.Count == 0)
        {
            LanShareStatusText = "Hãy chọn hoặc kéo-thả ít nhất 1 tệp để gửi.";
            return;
        }

        LimLanShareService svc = EnsureLanShareService();
        List<string> snapshot = _lanPendingFiles.ToList();
        var (ok, msg) = await svc.SendFilesAsync(
            SelectedLanPeer.Peer,
            snapshot,
            LanSendPinInput,
            onProgress: p => System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => LanShareStatusText = p));

        LanShareStatusText = msg;
        if (ok)
        {
            _lanPendingFiles.Clear();
            LanPendingFilesSummary = "Chưa chọn tệp nào.";
            MascotSpeechRequested?.Invoke(msg, MascotMood.Happy, 5);
        }
    }

    [RelayCommand]
    private void OpenLanReceivedFolder()
    {
        try
        {
            string dir = LimLanShareService.GetDefaultReceivedDirectory();
            Directory.CreateDirectory(dir);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", dir) { UseShellExecute = true });
        }
        catch
        {
        }
    }

    private void InitializeDocumentIndexer()
    {
        if (_docIndexWorker is not null)
        {
            return;
        }

        if (_settings.IndexedFolders.Count == 0)
        {
            _settings.IndexedFolders.Add(_sandbox.WorkspaceRoot);
            _settingsStore.Save(_settings);
        }

        RefreshIndexedFolderChips();

        _docSearchIndex = new DocumentSearchIndex();
        _docIndexWorker = new DocumentIndexWorker(_docSearchIndex);
        _docIndexWorker.ProgressChanged += progress =>
        {
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                IsIndexingDocuments = progress.IsIndexing;
                DocIndexWorkerStatusText = progress.StatusText;
            });
        };

        _docIndexWorker.ConfigureWatchers(_settings.IndexedFolders);
        _docIndexWorker.EnqueueFullScan(_settings.IndexedFolders);
    }

    private void RefreshIndexedFolderChips()
    {
        IndexedFolderItems.Clear();
        foreach (string folder in _settings.IndexedFolders)
        {
            string label = Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (string.IsNullOrWhiteSpace(label))
            {
                label = folder;
            }
            IndexedFolderItems.Add(new IndexedFolderItem(label, folder));
        }
    }

    private void TriggerDebouncedDocumentSearch()
    {
        _docSearchDebounceCts?.Cancel();
        _docSearchDebounceCts = new CancellationTokenSource();
        CancellationToken ct = _docSearchDebounceCts.Token;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(75, ct);
                await RunDocumentSearchAsync(ct);
            }
            catch (OperationCanceledException)
            {
            }
        }, ct);
    }

    private async Task RunDocumentSearchAsync(CancellationToken ct = default)
    {
        InitializeDocumentIndexer();
        if (_docSearchIndex is null)
        {
            return;
        }

        DocumentFilterCategory category = SelectedDocSearchCategory switch
        {
            "Tài liệu (PDF, Word, Text)" or "Documents (PDF, Word, Text)" => DocumentFilterCategory.Documents,
            "Bảng tính & Slide" or "Spreadsheets & Slides" => DocumentFilterCategory.SpreadsheetsAndSlides,
            "Mã nguồn & Văn bản" or "Code & Text" => DocumentFilterCategory.CodeAndText,
            _ => DocumentFilterCategory.All
        };

        try
        {
            System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
            IReadOnlyList<DocumentSearchHit> hits = await _docSearchIndex.SearchAsync(DocSearchQuery, category, 50, ct);
            sw.Stop();

            System.Windows.Application.Current?.Dispatcher.Invoke(() =>
            {
                DocSearchResults.Clear();
                foreach (DocumentSearchHit hit in hits)
                {
                    DocSearchResults.Add(new DocumentSearchHitRowItem(hit));
                }
                DocSearchTimingText = $"{hits.Count} kết quả · {sw.ElapsedMilliseconds} ms";
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
                DocSearchTimingText = $"Lỗi tìm kiếm: {ex.Message}");
        }
    }

    [RelayCommand]
    private void AddIndexedFolder()
    {
        InitializeDocumentIndexer();
        Microsoft.Win32.OpenFolderDialog dlg = new()
        {
            Title = "Chọn thư mục cần lập chỉ mục tìm kiếm tài liệu"
        };
        if (dlg.ShowDialog() != true || string.IsNullOrWhiteSpace(dlg.FolderName))
        {
            return;
        }

        if (!_settings.IndexedFolders.Contains(dlg.FolderName, StringComparer.OrdinalIgnoreCase))
        {
            _settings.IndexedFolders.Add(dlg.FolderName);
            _settingsStore.Save(_settings);
            RefreshIndexedFolderChips();
            _docIndexWorker?.ConfigureWatchers(_settings.IndexedFolders);
            _docIndexWorker?.EnqueueFullScan(_settings.IndexedFolders);
        }
    }

    [RelayCommand]
    private async Task RemoveIndexedFolderAsync(string? folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath))
        {
            return;
        }

        _settings.IndexedFolders.RemoveAll(f => string.Equals(f, folderPath, StringComparison.OrdinalIgnoreCase));
        _settingsStore.Save(_settings);
        RefreshIndexedFolderChips();
        _docIndexWorker?.ConfigureWatchers(_settings.IndexedFolders);
        if (_docSearchIndex is not null)
        {
            await _docSearchIndex.DeleteUnderRootAsync(folderPath);
            await RunDocumentSearchAsync();
        }
    }

    [RelayCommand]
    private void RescanDocumentIndex()
    {
        InitializeDocumentIndexer();
        _docIndexWorker?.ConfigureWatchers(_settings.IndexedFolders);
        _docIndexWorker?.EnqueueFullScan(_settings.IndexedFolders);
    }

    [RelayCommand]
    private void StopDocumentIndex()
    {
        _docIndexWorker?.CancelCurrentScan();
    }

    [RelayCommand]
    private async Task OpenIndexedDocumentAsync(string? fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath) || !File.Exists(fullPath))
        {
            return;
        }

        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(fullPath) { UseShellExecute = true });
            if (_docSearchIndex is not null)
            {
                await _docSearchIndex.RecordOpenAsync(fullPath);
            }
        }
        catch
        {
        }
    }

    [RelayCommand]
    private void OpenIndexedDocumentFolder(string? fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath))
        {
            return;
        }

        try
        {
            if (File.Exists(fullPath))
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"/select,\"{fullPath}\"") { UseShellExecute = true });
            }
        }
        catch
        {
        }
    }

    [RelayCommand]
    private void AskLimAboutDocument(string? fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath) || !File.Exists(fullPath))
        {
            return;
        }

        string ext = Path.GetExtension(fullPath);
        long size = new FileInfo(fullPath).Length;
        string excerpt = DocumentTextExtractor.ExtractText(fullPath, ext, size);
        if (excerpt.Length > 3500)
        {
            excerpt = excerpt[..3500] + "\n…";
        }

        string fileName = Path.GetFileName(fullPath);
        ComposerText = string.IsNullOrWhiteSpace(excerpt)
            ? $"Hãy giúp tôi phân tích tệp \"{fileName}\" (đường dẫn: {fullPath})."
            : $"Hãy tóm tắt và phân tích các ý chính trong tài liệu \"{fileName}\":\n\n{excerpt}";
        ActiveSection = "chat";
        MascotSpeechRequested?.Invoke(
            Lim.Desktop.App.Localization.AppLocalization.T(
                $"Đã đưa nội dung \"{fileName}\" vào khung chat — bạn bấm Gửi để mình phân tích nhé!",
                $"Loaded \"{fileName}\" into chat — click Send for Lim to analyze!"),
            MascotMood.Happy, 5);
    }

    private void RefreshVoiceStatus()
    {
        bool isEn = Lim.Desktop.App.Localization.AppLocalization.IsEnglish;
        string stt = _voiceModels.HasVietnameseSttModel ? (isEn ? "VietASR 68M: Installed" : "VietASR 68M: Đã cài") : (isEn ? "VietASR 68M: Not installed" : "VietASR 68M: Chưa tải");
        string enStt = _voiceModels.HasEnglishSttModel ? (isEn ? "Whisper EN: Installed" : "Whisper EN: Đã cài") : (isEn ? "Whisper EN: Not installed" : "Whisper EN: Chưa tải");
        string vad = _voiceModels.HasVadModel ? (isEn ? "Silero VAD: Installed" : "Silero VAD: Đã cài") : (isEn ? "Silero VAD: Not installed" : "Silero VAD: Chưa tải");
        string spk = _voiceModels.HasSpeakerModel ? (isEn ? "3D-Speaker: Installed" : "3D-Speaker: Đã cài") : (isEn ? "3D-Speaker: Not installed" : "3D-Speaker: Chưa tải");
        string tts = _voiceModels.HasVietnameseTtsModel ? (isEn ? "VN/EN TTS: Installed" : "Giọng đọc VN/EN: Đã cài") : (isEn ? "VN/EN TTS: Not installed" : "Giọng đọc VN/EN: Chưa tải");
        VoiceModelsStatus = $"{stt}  ·  {enStt}  ·  {vad}  ·  {spk}  ·  {tts}";
        CanDownloadVoiceModels = !_voiceModels.AreAllModelsInstalled;
        CanDownloadEnglishStt = !_voiceModels.HasEnglishSttModel;
        VoiceprintStatus = _voiceprintStore.IsEnrolled
            ? (isEn ? "Owner voiceprint enrolled (DPAPI encrypted)" : "Đã đăng ký dấu vân tay giọng chủ (mã hoá DPAPI)")
            : (isEn ? "Owner voiceprint not enrolled" : "Chưa đăng ký dấu vân tay giọng chủ");
    }

    private async Task ReloadConversationsAsync(string? selectId = null)
    {
        IReadOnlyList<ConversationRecord> list = await _conversationStore.ListConversationsAsync();
        _allConversations.Clear();
        _allConversations.AddRange(list);
        ApplyConversationFilter(selectId);
    }

    private void ApplyConversationFilter(string? selectId = null)
    {
        string query = WakeWordDetector.Normalize(ConversationSearch);
        Conversations.Clear();
        foreach (ConversationRecord item in _allConversations)
        {
            if (string.IsNullOrEmpty(query) ||
                WakeWordDetector.Normalize(item.Title).Contains(query, StringComparison.Ordinal) ||
                WakeWordDetector.Normalize(item.ModelId).Contains(query, StringComparison.Ordinal))
            {
                Conversations.Add(item);
            }
        }

        if (!string.IsNullOrEmpty(selectId))
        {
            SelectedConversation = Conversations.FirstOrDefault(c => c.Id == selectId);
        }
    }

    private async Task LoadMessagesAsync(string conversationId)
    {
        IReadOnlyList<AiChatMessage> msgs = await _conversationStore.GetMessagesAsync(conversationId);
        Messages.Clear();
        foreach (AiChatMessage m in msgs)
        {
            Messages.Add(new ChatBubbleItem(m.Role == AiRole.User, m.Content, m.Timestamp));
        }
        ChatScrollRequested?.Invoke();
    }

    private bool EnsureDataDisclosureAccepted()
    {
        if (_settings.DataDisclosureAccepted)
        {
            return true;
        }

        string destination;
        bool isLocalOnly = false;
        if (IsLunaMode)
        {
            destination = string.IsNullOrWhiteSpace(_settings.Luna.BaseUrl) ? "máy chủ Fizibox Luna của tổ chức" : _settings.Luna.BaseUrl;
        }
        else
        {
            ByomProfile p = _settings.GetActiveByomProfile();
            destination = $"{p.Name} ({p.Endpoint})";
            if (Uri.TryCreate(p.Endpoint, UriKind.Absolute, out Uri? u) && u.IsLoopback)
            {
                isLocalOnly = true;
            }
        }

        if (isLocalOnly)
        {
            _settings.DataDisclosureAccepted = true;
            _settingsStore.Save(_settings);
            return true;
        }

        MessageBoxResult consent = System.Windows.MessageBox.Show(
            "Minh bạch dữ liệu trước lần gửi đầu tiên — Fizibox Lim Desktop\n\n" +
            $"• Dữ liệu rời khỏi máy bạn: nội dung câu hỏi và tệp/ảnh bạn chủ động đính kèm sẽ được gửi trực tiếp tới: {destination}.\n" +
            "• Dữ liệu ở lại 100% trên máy bạn: lịch sử hội thoại, việc cần làm, lịch .ics, nhật ký kiểm toán, mô hình giọng nói offline và khoá mã hoá DPAPI.\n" +
            "• Bạn có thể dừng khẩn cấp mọi lúc bằng cách nhấn phím Esc 2 lần.\n\n" +
            "Bạn đồng ý tiếp tục gửi yêu cầu tới đích trên chứ?",
            "Minh bạch dữ liệu — Fizibox Lim Desktop",
            MessageBoxButton.YesNo,
            MessageBoxImage.Information);

        if (consent != MessageBoxResult.Yes)
        {
            StatusSummary = "Đã huỷ gửi theo yêu cầu của bạn";
            return false;
        }

        _settings.DataDisclosureAccepted = true;
        _settingsStore.Save(_settings);
        return true;
    }

    private void MigrateLegacyByomOrigins()
    {
        foreach (ByomProfile profile in _settings.ByomProfiles)
        {
            string keyName = ByomAiProvider.ApiKeySecretName(profile.Id);
            string originKeyName = ByomAiProvider.ApiKeyOriginSecretName(profile.Id);
            if (!string.IsNullOrWhiteSpace(_secretStore.Get(keyName)) &&
                string.IsNullOrWhiteSpace(_secretStore.Get(originKeyName)))
            {
                try
                {
                    string normalized = ByomAiProvider.ValidateAndNormalizeEndpoint(profile.Endpoint);
                    _secretStore.Set(originKeyName, ByomAiProvider.GetEndpointOrigin(normalized));
                }
                catch
                {
                }
            }
        }
    }

    private static bool ShowScrollableToolConfirmationDialog(ToolDescriptor desc, string fullDetails)
    {
        bool approved = false;
        System.Windows.Window dialog = new()
        {
            Title = "Xác nhận chạy công cụ — Fizibox Lim Desktop",
            Width = 620,
            Height = 420,
            MinWidth = 480,
            MinHeight = 320,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            ResizeMode = ResizeMode.CanResize,
            Topmost = true
        };

        System.Windows.Controls.Grid root = new() { Margin = new Thickness(16) };
        root.RowDefinitions.Add(new System.Windows.Controls.RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new System.Windows.Controls.RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new System.Windows.Controls.RowDefinition { Height = GridLength.Auto });

        System.Windows.Controls.TextBlock header = new()
        {
            Text = $"Lim muốn chạy công cụ: {desc.DisplayNameVi} ({desc.Id})\nVui lòng kiểm tra đầy đủ nội dung bên dưới trước khi đồng ý:",
            TextWrapping = TextWrapping.Wrap,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 10)
        };
        System.Windows.Controls.Grid.SetRow(header, 0);
        root.Children.Add(header);

        System.Windows.Controls.TextBox detailsBox = new()
        {
            Text = fullDetails,
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Auto,
            FontFamily = new System.Windows.Media.FontFamily("Consolas"),
            FontSize = 13,
            Padding = new Thickness(8)
        };
        System.Windows.Controls.Grid.SetRow(detailsBox, 1);
        root.Children.Add(detailsBox);

        System.Windows.Controls.StackPanel buttons = new()
        {
            Orientation = System.Windows.Controls.Orientation.Horizontal,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0)
        };
        System.Windows.Controls.Button cancelBtn = new()
        {
            Content = "Từ chối",
            Width = 100,
            Height = 32,
            IsCancel = true,
            Margin = new Thickness(0, 0, 8, 0)
        };
        System.Windows.Controls.Button okBtn = new()
        {
            Content = "Đồng ý",
            Width = 100,
            Height = 32,
            IsDefault = true
        };
        cancelBtn.Click += (_, _) => { approved = false; dialog.Close(); };
        okBtn.Click += (_, _) => { approved = true; dialog.Close(); };
        buttons.Children.Add(cancelBtn);
        buttons.Children.Add(okBtn);
        System.Windows.Controls.Grid.SetRow(buttons, 2);
        root.Children.Add(buttons);

        dialog.Content = root;
        dialog.ShowDialog();
        return approved;
    }
}

public sealed partial class MediaQueueRowItem : ObservableObject
{
    public string Url { get; }
    public string SourceLabel { get; }

    [ObservableProperty]
    private string _statusBadge = "Chờ tải";

    [ObservableProperty]
    private string _statusColor = "#64748B";

    [ObservableProperty]
    private string _detailText = "Đang xếp hàng đợi…";

    public MediaQueueRowItem(string url, string sourceLabel)
    {
        Url = url;
        SourceLabel = sourceLabel;
    }

    public void SetState(string badge, string colorHex, string detail)
    {
        StatusBadge = badge;
        StatusColor = colorHex;
        DetailText = detail;
    }
}

public sealed record IndexedFolderItem(string DisplayName, string FullPath);

public sealed class DocumentSearchHitRowItem
{
    public string FullPath { get; }
    public string FileName { get; }
    public string DirectoryPath { get; }
    public string ExtensionBadge { get; }
    public string Snippet { get; }
    public Visibility SnippetVisibility => string.IsNullOrWhiteSpace(Snippet) ? Visibility.Collapsed : Visibility.Visible;
    public string MetaSummary { get; }

    public DocumentSearchHitRowItem(DocumentSearchHit hit)
    {
        FullPath = hit.FullPath;
        FileName = hit.FileName;
        DirectoryPath = Path.GetDirectoryName(hit.FullPath) ?? string.Empty;
        ExtensionBadge = string.IsNullOrWhiteSpace(hit.Extension)
            ? "FILE"
            : hit.Extension.TrimStart('.').ToUpperInvariant();
        Snippet = hit.Snippet;

        string sizeText = hit.SizeBytes >= 1024 * 1024
            ? $"{hit.SizeBytes / (1024.0 * 1024.0):F1} MB"
            : hit.SizeBytes >= 1024
                ? $"{hit.SizeBytes / 1024.0:F0} KB"
                : $"{hit.SizeBytes} B";
        string dateText = hit.LastWriteUtc > DateTimeOffset.MinValue
            ? hit.LastWriteUtc.ToLocalTime().ToString("dd/MM/yyyy HH:mm")
            : string.Empty;
        string freqText = hit.OpenCount > 0 ? $" · Đã mở {hit.OpenCount} lần" : string.Empty;
        MetaSummary = $"{sizeText} · {dateText}{freqText}";
    }
}

public sealed class LanPeerRowItem
{
    public LanPeerInfo Peer { get; }
    public string Alias => _hasDuplicateAlias ? $"{Peer.Alias}  ⚠ Trùng tên" : Peer.Alias;
    public string EndpointLabel => $"{Peer.IpAddress}:{Peer.Port} · fp:{(Peer.Fingerprint.Length >= 8 ? Peer.Fingerprint[..8] : Peer.Fingerprint)}";
    public string SecurityTag => Peer.PinRequired ? "TLS · PIN" : "TLS";
    private readonly bool _hasDuplicateAlias;

    public LanPeerRowItem(LanPeerInfo peer, bool hasDuplicateAlias = false)
    {
        Peer = peer;
        _hasDuplicateAlias = hasDuplicateAlias;
    }
}

public sealed class LanReceivedFileRowItem
{
    public string FilePath { get; }
    public string FileName { get; }
    public string Subtitle { get; }

    public LanReceivedFileRowItem(ReceivedLanFile rec)
    {
        FilePath = rec.FilePath;
        FileName = rec.FileName;
        string sizeText = rec.SizeBytes >= 1024 * 1024
            ? $"{rec.SizeBytes / (1024.0 * 1024.0):F1} MB"
            : $"{rec.SizeBytes / 1024.0:F1} KB";
        Subtitle = $"Từ {rec.SenderAlias} · {sizeText} · {rec.ReceivedAtUtc.ToLocalTime():HH:mm:ss}";
    }
}

public sealed record ServiceNoticeActionItem(string Label, string Kind, string? Url);

