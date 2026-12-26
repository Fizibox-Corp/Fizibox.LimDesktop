using System.Text.Json;

namespace Lim.Desktop.Core.Config;

public enum AiConnectionMode
{
    LunaCopilot,
    Byom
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
    public bool VoiceListeningEnabled { get; set; } = true;
    public string WakePhrase { get; set; } = "lim ơi";
    public bool RequireOwnerVoiceprint { get; set; }
    public string UpdateCatalogUrl { get; set; } = string.Empty;
    public string TtsApiEndpoint { get; set; } = string.Empty;
    public string TtsModel { get; set; } = string.Empty;
    public string TtsVoice { get; set; } = string.Empty;

    public ByomProfile GetActiveByomProfile()
    {
        return ByomProfiles.FirstOrDefault(p => string.Equals(p.Id, ActiveByomProfileId, StringComparison.OrdinalIgnoreCase))
            ?? ByomProfiles.FirstOrDefault()
            ?? new ByomProfile();
    }
}

public sealed class AppSettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly string _filePath;

    public AppSettingsStore(string? filePath = null)
    {
        _filePath = filePath ?? Path.Combine(AppPaths.DataRoot, "settings.json");
    }

    public AppSettings Load()
    {
        try
        {
            if (!File.Exists(_filePath))
            {
                return new AppSettings();
            }

            string json = File.ReadAllText(_filePath);
            return JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();
        }
        catch
        {
            return new AppSettings();
        }
    }

    public void Save(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        string? dir = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        string tempPath = _filePath + ".tmp";
        string json = JsonSerializer.Serialize(settings, JsonOptions);
        File.WriteAllText(tempPath, json);
        File.Move(tempPath, _filePath, overwrite: true);
    }
}

public static class AppPaths
{
    public static string DataRoot =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LimDesktop");

    public static string LogsDirectory => Path.Combine(DataRoot, "logs");

    public static string WorkspaceDirectory => Path.Combine(DataRoot, "workspace");
}
