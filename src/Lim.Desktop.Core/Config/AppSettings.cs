using System.Reflection;
using System.Text.Json;
using Lim.Desktop.Core.Security;

namespace Lim.Desktop.Core.Config;

public enum AiConnectionMode
{
    LunaCopilot,
    Byom
}

public enum ComputerUseMode
{
    Ask,
    DryRun,
    Guide,
    Auto
}

public enum ByomProviderKind
{
    OpenAiCompatible,
    Anthropic,
    Gemini,
    AzureOpenAi,
    Ollama
}

public sealed class LunaConnectionConfig
{
    public string BaseUrl { get; set; } = string.Empty;
    public string TenantSlug { get; set; } = string.Empty;
    public Guid DeviceId { get; set; } = Guid.NewGuid();
    public string DeviceName { get; set; } = Environment.MachineName;
    public string Language { get; set; } = "vi";
}

public sealed class ByomProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Local Ollama";
    public ByomProviderKind Kind { get; set; } = ByomProviderKind.Ollama;
    public string Endpoint { get; set; } = "http://localhost:11434/v1";
    public string ModelId { get; set; } = "qwen2.5:7b";
    public string? AzureDeployment { get; set; }
    public string? AzureApiVersion { get; set; } = "2024-10-21";
    public bool RequiresApiKey { get; set; }
}

public sealed class MascotShortcutSettings
{
    public const int MaxShortcuts = 6;

    public bool ShowSubtitleButton { get; set; } = true;
    public bool ShowQuickAssistButton { get; set; } = true;
    public bool ShowTasksButton { get; set; } = true;
    public bool ShowMediaButton { get; set; } = true;
    public bool ShowDocSearchButton { get; set; }
    public bool ShowLanShareButton { get; set; }
    public bool ShowRecordButton { get; set; }
    public bool ShowMicButton { get; set; } = true;
    public bool ShowHideButton { get; set; } = true;

    public int CountEnabled() =>
        (ShowSubtitleButton ? 1 : 0) +
        (ShowQuickAssistButton ? 1 : 0) +
        (ShowTasksButton ? 1 : 0) +
        (ShowMediaButton ? 1 : 0) +
        (ShowDocSearchButton ? 1 : 0) +
        (ShowLanShareButton ? 1 : 0) +
        (ShowRecordButton ? 1 : 0) +
        (ShowMicButton ? 1 : 0) +
        (ShowHideButton ? 1 : 0);
}

public sealed class AppSettings
{
    public AiConnectionMode ActiveMode { get; set; } = AiConnectionMode.Byom;
    public string Theme { get; set; } = "Light";
    public string Language { get; set; } = "vi";
    public LunaConnectionConfig Luna { get; set; } = new();
    public string? ActiveByomProfileId { get; set; }
    public List<ByomProfile> ByomProfiles { get; set; } =
    [
        new ByomProfile
        {
            Id = "default-ollama",
            Name = "Ollama (Local)",
            Kind = ByomProviderKind.Ollama,
            Endpoint = "http://localhost:11434/v1",
            ModelId = "qwen2.5:7b",
            RequiresApiKey = false
        },
        new ByomProfile
        {
            Id = "default-openai",
            Name = "OpenAI API",
            Kind = ByomProviderKind.OpenAiCompatible,
            Endpoint = "https://api.openai.com/v1",
            ModelId = "gpt-4o-mini",
            RequiresApiKey = true
        }
    ];

    public List<string> AllowedDirectories { get; set; } = [];
    public Dictionary<string, bool> EnabledRiskyTools { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public bool AutoComputerUseEnabled { get; set; }
    public ComputerUseMode ComputerUseMode { get; set; } = ComputerUseMode.Ask;
    public bool DataDisclosureAccepted { get; set; }
    public string FastDecisionModelId { get; set; } = string.Empty;
    public bool VoiceListeningEnabled { get; set; }
    public string WakePhrase { get; set; } = "lim ơi";
    public bool RequireOwnerVoiceprint { get; set; }
    public const string DefaultUpdateCatalogUrl = "https://luna.fizibox.com/api/mobile/v1/desktop/updates/catalog?channel=stable";
    public string UpdateCatalogUrl { get; set; } = DefaultUpdateCatalogUrl;
    public bool AutoCheckForUpdates { get; set; } = true;
    public string TtsApiEndpoint { get; set; } = string.Empty;
    public string TtsModel { get; set; } = string.Empty;
    public string TtsVoice { get; set; } = string.Empty;
    public List<string> CalendarIcsUrls { get; set; } = [];
    public List<string> IndexedFolders { get; set; } = [];
    public int MeetingReminderMinutesBefore { get; set; } = 5;
    public MascotShortcutSettings MascotShortcuts { get; set; } = new();
    public bool ShowFiziboxNews { get; set; } = true;
    public bool ShowServiceNotices { get; set; } = true;
    public string HouseAdsBaseUrl { get; set; } = "https://luna.fizibox.com";
    public List<string> DismissedNoticeIds { get; set; } = [];

    public ByomProfile GetActiveByomProfile()
    {
        return ByomProfiles.FirstOrDefault(p => string.Equals(p.Id, ActiveByomProfileId, StringComparison.OrdinalIgnoreCase))
            ?? ByomProfiles.FirstOrDefault()
            ?? new ByomProfile();
    }
}

public sealed class AppSettingsStore
{
    public const string DeviceIdSecretKey = "luna.device_id";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly string _filePath;
    private readonly object _gate = new();

    public AppSettingsStore(string? filePath = null)
    {
        _filePath = filePath ?? Path.Combine(AppPaths.DataRoot, "settings.json");
    }

    public string? LastLoadError { get; private set; }
    public string? LastCorruptBackupPath { get; private set; }

    public AppSettings Load(ISecretStore? secretStore = null)
    {
        lock (_gate)
        {
            LastLoadError = null;
            LastCorruptBackupPath = null;

            AppSettings settings;
            if (!File.Exists(_filePath))
            {
                settings = new AppSettings();
            }
            else
            {
                try
                {
                    string json = File.ReadAllText(_filePath);
                    AppSettings? parsed = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                    if (parsed is null)
                    {
                        throw new InvalidDataException("settings.json rỗng hoặc không hợp lệ.");
                    }

                    settings = parsed;
                }
                catch (Exception ex)
                {
                    LastCorruptBackupPath = BackupCorruptedSettingsUnsafe();
                    LastLoadError = $"Tệp cấu hình bị hỏng ({ex.Message}). Đã sao lưu bản gốc tại {LastCorruptBackupPath ?? _filePath}.";
                    settings = new AppSettings();
                }
            }

            if (secretStore is not null)
            {
                EnsureStableDeviceId(settings, secretStore);
            }

            return settings;
        }
    }

    public static void EnsureStableDeviceId(AppSettings settings, ISecretStore secretStore)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(secretStore);

        string? stored = secretStore.Get(DeviceIdSecretKey);
        if (!string.IsNullOrWhiteSpace(stored) && Guid.TryParse(stored, out Guid existingId) && existingId != Guid.Empty)
        {
            settings.Luna.DeviceId = existingId;
            return;
        }

        Guid toPersist = settings.Luna.DeviceId != Guid.Empty ? settings.Luna.DeviceId : Guid.NewGuid();
        settings.Luna.DeviceId = toPersist;
        try
        {
            secretStore.Set(DeviceIdSecretKey, toPersist.ToString("D"));
        }
        catch
        {
            // Keep in-memory DeviceId if secret store is currently locked/corrupted
        }
    }

    public void Save(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        lock (_gate)
        {
            string? dir = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string tempPath = $"{_filePath}.{Guid.NewGuid():N}.tmp";
            string json = JsonSerializer.Serialize(settings, JsonOptions);
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, _filePath, overwrite: true);
        }
    }

    private string? BackupCorruptedSettingsUnsafe()
    {
        try
        {
            if (!File.Exists(_filePath))
            {
                return null;
            }

            string backupPath = $"{_filePath}.corrupt.{DateTimeOffset.UtcNow:yyyyMMddHHmmss}.bak";
            File.Copy(_filePath, backupPath, overwrite: true);
            return backupPath;
        }
        catch
        {
            return null;
        }
    }
}

public static class AppVersionInfo
{
    public static string Current { get; } = ResolveVersion();

    private static string ResolveVersion()
    {
        Assembly asm = Assembly.GetEntryAssembly() ?? typeof(AppVersionInfo).Assembly;
        string? info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(info))
        {
            int plus = info.IndexOf('+');
            return plus > 0 ? info[..plus] : info;
        }

        Version? v = asm.GetName().Version;
        return v is not null ? $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}" : "0.2.1";
    }
}

public static class AppLanguage
{
    public static string Current { get; set; } = "vi";
    public static bool IsEnglish => string.Equals(Current, "en", StringComparison.OrdinalIgnoreCase);
    public static string T(string vi, string en) => IsEnglish ? en : vi;
}

public static class AppPaths
{
    public static string DataRoot =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LimDesktop");

    public static string LogsDirectory => Path.Combine(DataRoot, "logs");

    public static string WorkspaceDirectory => Path.Combine(DataRoot, "workspace");
}
