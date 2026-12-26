using Lim.Desktop.Core.Ai;
using Lim.Desktop.Core.Config;
using Microsoft.Data.Sqlite;

namespace Lim.Desktop.Core.Storage;

public sealed record ConversationRecord(
    string Id,
    string Title,
    string ProviderId,
    string ModelId,
    bool Archived,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public interface IConversationStore
{
    Task InitializeAsync(CancellationToken ct = default);
    Task<ConversationRecord> CreateConversationAsync(string title, string providerId, string modelId, CancellationToken ct = default);
    Task<IReadOnlyList<ConversationRecord>> ListConversationsAsync(bool includeArchived = false, CancellationToken ct = default);
    Task RenameConversationAsync(string conversationId, string newTitle, CancellationToken ct = default);
    Task SetArchivedAsync(string conversationId, bool archived, CancellationToken ct = default);
    Task DeleteConversationAsync(string conversationId, CancellationToken ct = default);
    Task AppendMessageAsync(string conversationId, AiChatMessage message, CancellationToken ct = default);
    Task<IReadOnlyList<AiChatMessage>> GetMessagesAsync(string conversationId, CancellationToken ct = default);
}

public sealed class SqliteConversationStore : IConversationStore
{
    private readonly string _connectionString;

    public SqliteConversationStore(string? dbPath = null)
    {
        string path = dbPath ?? Path.Combine(AppPaths.DataRoot, "conversations.db");
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWriteCreate
        }.ToString();
    }

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        await using SqliteConnection conn = new(_connectionString);
        await conn.OpenAsync(ct);

        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS conversations (
                id TEXT PRIMARY KEY,
                title TEXT NOT NULL,
                provider_id TEXT NOT NULL,
                model_id TEXT NOT NULL,
                archived INTEGER NOT NULL DEFAULT 0,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS messages (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                conversation_id TEXT NOT NULL,
                role TEXT NOT NULL,
                content TEXT NOT NULL,
                tool_call_id TEXT NULL,
                tool_name TEXT NULL,
                created_at TEXT NOT NULL,
                FOREIGN KEY (conversation_id) REFERENCES conversations(id) ON DELETE CASCADE
            );
            CREATE INDEX IF NOT EXISTS idx_messages_conversation ON messages(conversation_id, id);
            """;
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<ConversationRecord> CreateConversationAsync(string title, string providerId, string modelId, CancellationToken ct = default)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        ConversationRecord record = new(
            Guid.NewGuid().ToString("N"),
            string.IsNullOrWhiteSpace(title) ? "Cuộc trò chuyện mới" : title.Trim(),
            providerId,
            modelId,
            false,
            now,
            now);

        await using SqliteConnection conn = new(_connectionString);
        await conn.OpenAsync(ct);
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO conversations (id, title, provider_id, model_id, archived, created_at, updated_at)
            VALUES ($id, $title, $providerId, $modelId, 0, $createdAt, $updatedAt);
            """;
        cmd.Parameters.AddWithValue("$id", record.Id);
        cmd.Parameters.AddWithValue("$title", record.Title);
        cmd.Parameters.AddWithValue("$providerId", record.ProviderId);
        cmd.Parameters.AddWithValue("$modelId", record.ModelId);
        cmd.Parameters.AddWithValue("$createdAt", record.CreatedAt.ToString("O"));
        cmd.Parameters.AddWithValue("$updatedAt", record.UpdatedAt.ToString("O"));
        await cmd.ExecuteNonQueryAsync(ct);
        return record;
    }

    public async Task<IReadOnlyList<ConversationRecord>> ListConversationsAsync(bool includeArchived = false, CancellationToken ct = default)
    {
        List<ConversationRecord> list = [];
        await using SqliteConnection conn = new(_connectionString);
        await conn.OpenAsync(ct);
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = includeArchived
            ? "SELECT id, title, provider_id, model_id, archived, created_at, updated_at FROM conversations ORDER BY updated_at DESC;"
            : "SELECT id, title, provider_id, model_id, archived, created_at, updated_at FROM conversations WHERE archived = 0 ORDER BY updated_at DESC;";

        await using SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            list.Add(new ConversationRecord(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetInt32(4) != 0,
                DateTimeOffset.Parse(reader.GetString(5)),
                DateTimeOffset.Parse(reader.GetString(6))));
        }

        return list;
    }

    public async Task RenameConversationAsync(string conversationId, string newTitle, CancellationToken ct = default)
    {
        await using SqliteConnection conn = new(_connectionString);
        await conn.OpenAsync(ct);
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE conversations SET title = $title, updated_at = $updatedAt WHERE id = $id;";
        cmd.Parameters.AddWithValue("$title", newTitle.Trim());
        cmd.Parameters.AddWithValue("$updatedAt", DateTimeOffset.UtcNow.ToString("O"));
        cmd.Parameters.AddWithValue("$id", conversationId);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task SetArchivedAsync(string conversationId, bool archived, CancellationToken ct = default)
    {
        await using SqliteConnection conn = new(_connectionString);
        await conn.OpenAsync(ct);
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE conversations SET archived = $archived, updated_at = $updatedAt WHERE id = $id;";
        cmd.Parameters.AddWithValue("$archived", archived ? 1 : 0);
        cmd.Parameters.AddWithValue("$updatedAt", DateTimeOffset.UtcNow.ToString("O"));
        cmd.Parameters.AddWithValue("$id", conversationId);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task DeleteConversationAsync(string conversationId, CancellationToken ct = default)
    {
        await using SqliteConnection conn = new(_connectionString);
        await conn.OpenAsync(ct);
        await using SqliteCommand fk = conn.CreateCommand();
        fk.CommandText = "PRAGMA foreign_keys = ON;";
        await fk.ExecuteNonQueryAsync(ct);

        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM conversations WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", conversationId);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task AppendMessageAsync(string conversationId, AiChatMessage message, CancellationToken ct = default)
    {
        DateTimeOffset ts = message.Timestamp ?? DateTimeOffset.UtcNow;
        await using SqliteConnection conn = new(_connectionString);
        await conn.OpenAsync(ct);

        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO messages (conversation_id, role, content, tool_call_id, tool_name, created_at)
            VALUES ($cid, $role, $content, $toolCallId, $toolName, $createdAt);
            UPDATE conversations SET updated_at = $createdAt, archived = 0 WHERE id = $cid;
            """;
        cmd.Parameters.AddWithValue("$cid", conversationId);
        cmd.Parameters.AddWithValue("$role", message.Role.ToString());
        cmd.Parameters.AddWithValue("$content", message.Content);
        cmd.Parameters.AddWithValue("$toolCallId", (object?)message.ToolCallId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$toolName", (object?)message.ToolName ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$createdAt", ts.ToString("O"));
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<IReadOnlyList<AiChatMessage>> GetMessagesAsync(string conversationId, CancellationToken ct = default)
    {
        List<AiChatMessage> list = [];
        await using SqliteConnection conn = new(_connectionString);
        await conn.OpenAsync(ct);
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT role, content, tool_call_id, tool_name, created_at
            FROM messages
            WHERE conversation_id = $cid
            ORDER BY id ASC;
            """;
        cmd.Parameters.AddWithValue("$cid", conversationId);

        await using SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            AiRole role = Enum.TryParse(reader.GetString(0), out AiRole parsed) ? parsed : AiRole.User;
            list.Add(new AiChatMessage(
                role,
                reader.GetString(1),
                reader.IsDBNull(2) ? null : reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3),
                Timestamp: DateTimeOffset.Parse(reader.GetString(4))));
        }

        return list;
    }
}
