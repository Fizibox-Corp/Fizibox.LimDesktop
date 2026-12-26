using System.Text;
using System.Text.Json;
using Lim.Desktop.Core.Config;

namespace Lim.Desktop.Core.Storage;

public sealed record AuditEntry(
    DateTimeOffset Timestamp,
    string Category,
    string Action,
    string Outcome,
    string? Detail = null);

public interface ILocalAuditLogger
{
    void Record(string category, string action, string outcome, string? detail = null);
}

public sealed class JsonlAuditLogger : ILocalAuditLogger
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly string _logsDirectory;
    private readonly object _gate = new();

    public JsonlAuditLogger(string? logsDirectory = null)
    {
        _logsDirectory = logsDirectory ?? AppPaths.LogsDirectory;
    }

    public void Record(string category, string action, string outcome, string? detail = null)
    {
        AuditEntry entry = new(DateTimeOffset.UtcNow, category, action, outcome, detail);
        string line = JsonSerializer.Serialize(entry, JsonOptions);

        lock (_gate)
        {
            Directory.CreateDirectory(_logsDirectory);
            string file = Path.Combine(_logsDirectory, $"audit-{DateTime.UtcNow:yyyyMMdd}.jsonl");
            File.AppendAllText(file, line + Environment.NewLine, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }
    }
}
