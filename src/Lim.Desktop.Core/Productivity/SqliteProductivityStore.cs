using Lim.Desktop.Core.Config;
using Microsoft.Data.Sqlite;

namespace Lim.Desktop.Core.Productivity;

public sealed record TodoTaskItem(
    string Id,
    string Title,
    string Notes,
    DateTimeOffset? DueAtUtc,
    DateTimeOffset? RemindAtUtc,
    DateTimeOffset? RemindedAtUtc,
    bool IsCompleted,
    DateTimeOffset CreatedAtUtc);

public sealed record CalendarEventItem(
    string Id,
    string SourceName,
    string Uid,
    string Summary,
    string Location,
    DateTimeOffset StartUtc,
    DateTimeOffset EndUtc,
    bool IsAllDay,
    DateTimeOffset? RemindedAtUtc);

public sealed class SqliteProductivityStore
{
    private readonly string _connectionString;

    public SqliteProductivityStore(string? dbPath = null)
    {
        string path = dbPath ?? Path.Combine(AppPaths.DataRoot, "productivity.db");
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared
        }.ToString();
    }

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        await using SqliteConnection conn = new(_connectionString);
        await conn.OpenAsync(ct);

        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = """
            PRAGMA journal_mode = WAL;
            CREATE TABLE IF NOT EXISTS tasks (
                id TEXT PRIMARY KEY,
                title TEXT NOT NULL,
                notes TEXT NOT NULL DEFAULT '',
                due_at_utc TEXT NULL,
                remind_at_utc TEXT NULL,
                reminded_at_utc TEXT NULL,
                is_completed INTEGER NOT NULL DEFAULT 0,
                created_at_utc TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS idx_tasks_remind ON tasks(is_completed, remind_at_utc);

            CREATE TABLE IF NOT EXISTS calendar_events (
                id TEXT PRIMARY KEY,
                source_name TEXT NOT NULL,
                uid TEXT NOT NULL,
                summary TEXT NOT NULL,
                location TEXT NOT NULL DEFAULT '',
                start_utc TEXT NOT NULL,
                end_utc TEXT NOT NULL,
                is_all_day INTEGER NOT NULL DEFAULT 0,
                reminded_at_utc TEXT NULL
            );
            CREATE INDEX IF NOT EXISTS idx_cal_start ON calendar_events(start_utc);
            """;
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<TodoTaskItem> AddTaskAsync(
        string title,
        string notes = "",
        DateTimeOffset? dueAtUtc = null,
        DateTimeOffset? remindAtUtc = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        TodoTaskItem item = new(
            Id: Guid.NewGuid().ToString("N")[..12],
            Title: title.Trim(),
            Notes: (notes ?? string.Empty).Trim(),
            DueAtUtc: dueAtUtc?.ToUniversalTime(),
            RemindAtUtc: (remindAtUtc ?? dueAtUtc)?.ToUniversalTime(),
            RemindedAtUtc: null,
            IsCompleted: false,
            CreatedAtUtc: DateTimeOffset.UtcNow);

        await using SqliteConnection conn = new(_connectionString);
        await conn.OpenAsync(ct);
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO tasks (id, title, notes, due_at_utc, remind_at_utc, reminded_at_utc, is_completed, created_at_utc)
            VALUES ($id, $title, $notes, $due, $remind, NULL, 0, $created);
            """;
        cmd.Parameters.AddWithValue("$id", item.Id);
        cmd.Parameters.AddWithValue("$title", item.Title);
        cmd.Parameters.AddWithValue("$notes", item.Notes);
        cmd.Parameters.AddWithValue("$due", (object?)item.DueAtUtc?.ToString("O") ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$remind", (object?)item.RemindAtUtc?.ToString("O") ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$created", item.CreatedAtUtc.ToString("O"));
        await cmd.ExecuteNonQueryAsync(ct);
        return item;
    }

    public async Task<IReadOnlyList<TodoTaskItem>> ListTasksAsync(bool includeCompleted = true, CancellationToken ct = default)
    {
        List<TodoTaskItem> list = [];
        await using SqliteConnection conn = new(_connectionString);
        await conn.OpenAsync(ct);
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = includeCompleted
            ? "SELECT id, title, notes, due_at_utc, remind_at_utc, reminded_at_utc, is_completed, created_at_utc FROM tasks ORDER BY is_completed ASC, COALESCE(remind_at_utc, '9999') ASC, created_at_utc DESC;"
            : "SELECT id, title, notes, due_at_utc, remind_at_utc, reminded_at_utc, is_completed, created_at_utc FROM tasks WHERE is_completed = 0 ORDER BY COALESCE(remind_at_utc, '9999') ASC, created_at_utc DESC;";

        await using SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            list.Add(ReadTask(reader));
        }

        return list;
    }

    public async Task<bool> SetTaskCompletedAsync(string idOrKeyword, bool completed, CancellationToken ct = default)
    {
        await using SqliteConnection conn = new(_connectionString);
        await conn.OpenAsync(ct);
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE tasks
            SET is_completed = $done
            WHERE id = $q OR lower(title) LIKE '%' || lower($q) || '%';
            """;
        cmd.Parameters.AddWithValue("$done", completed ? 1 : 0);
        cmd.Parameters.AddWithValue("$q", idOrKeyword.Trim());
        int rows = await cmd.ExecuteNonQueryAsync(ct);
        return rows > 0;
    }

    public async Task<bool> SnoozeTaskAsync(string id, TimeSpan delay, CancellationToken ct = default)
    {
        DateTimeOffset nextUtc = DateTimeOffset.UtcNow.Add(delay);
        await using SqliteConnection conn = new(_connectionString);
        await conn.OpenAsync(ct);
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE tasks
            SET remind_at_utc = $next, reminded_at_utc = NULL, is_completed = 0
            WHERE id = $id;
            """;
        cmd.Parameters.AddWithValue("$next", nextUtc.ToString("O"));
        cmd.Parameters.AddWithValue("$id", id);
        return await cmd.ExecuteNonQueryAsync(ct) > 0;
    }

    public async Task DeleteTaskAsync(string id, CancellationToken ct = default)
    {
        await using SqliteConnection conn = new(_connectionString);
        await conn.OpenAsync(ct);
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM tasks WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<IReadOnlyList<TodoTaskItem>> ClaimDueTaskRemindersAsync(DateTimeOffset nowUtc, CancellationToken ct = default)
    {
        List<TodoTaskItem> due = [];
        await using SqliteConnection conn = new(_connectionString);
        await conn.OpenAsync(ct);

        await using (SqliteCommand select = conn.CreateCommand())
        {
            select.CommandText = """
                SELECT id, title, notes, due_at_utc, remind_at_utc, reminded_at_utc, is_completed, created_at_utc
                FROM tasks
                WHERE is_completed = 0 AND remind_at_utc IS NOT NULL AND reminded_at_utc IS NULL AND remind_at_utc <= $now
                ORDER BY remind_at_utc ASC;
                """;
            select.Parameters.AddWithValue("$now", nowUtc.ToUniversalTime().ToString("O"));
            await using SqliteDataReader reader = await select.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                due.Add(ReadTask(reader));
            }
        }

        foreach (TodoTaskItem item in due)
        {
            await using SqliteCommand mark = conn.CreateCommand();
            mark.CommandText = "UPDATE tasks SET reminded_at_utc = $now WHERE id = $id;";
            mark.Parameters.AddWithValue("$now", nowUtc.ToUniversalTime().ToString("O"));
            mark.Parameters.AddWithValue("$id", item.Id);
            await mark.ExecuteNonQueryAsync(ct);
        }

        return due;
    }

    public async Task ReplaceCalendarSourceEventsAsync(
        string sourceName,
        IReadOnlyList<CalendarEventItem> events,
        CancellationToken ct = default)
    {
        await using SqliteConnection conn = new(_connectionString);
        await conn.OpenAsync(ct);
        await using SqliteTransaction tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct);

        // Preserve already-reminded timestamps for matching event IDs so refreshing ICS never double-notifies
        Dictionary<string, string> remindedMap = new(StringComparer.Ordinal);
        await using (SqliteCommand readRem = conn.CreateCommand())
        {
            readRem.Transaction = tx;
            readRem.CommandText = "SELECT id, reminded_at_utc FROM calendar_events WHERE source_name = $src AND reminded_at_utc IS NOT NULL;";
            readRem.Parameters.AddWithValue("$src", sourceName);
            await using SqliteDataReader r = await readRem.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                remindedMap[r.GetString(0)] = r.GetString(1);
            }
        }

        await using (SqliteCommand del = conn.CreateCommand())
        {
            del.Transaction = tx;
            del.CommandText = "DELETE FROM calendar_events WHERE source_name = $src;";
            del.Parameters.AddWithValue("$src", sourceName);
            await del.ExecuteNonQueryAsync(ct);
        }

        foreach (CalendarEventItem ev in events)
        {
            await using SqliteCommand ins = conn.CreateCommand();
            ins.Transaction = tx;
            ins.CommandText = """
                INSERT OR REPLACE INTO calendar_events (id, source_name, uid, summary, location, start_utc, end_utc, is_all_day, reminded_at_utc)
                VALUES ($id, $src, $uid, $sum, $loc, $start, $end, $allDay, $rem);
                """;
            ins.Parameters.AddWithValue("$id", ev.Id);
            ins.Parameters.AddWithValue("$src", sourceName);
            ins.Parameters.AddWithValue("$uid", ev.Uid);
            ins.Parameters.AddWithValue("$sum", ev.Summary);
            ins.Parameters.AddWithValue("$loc", ev.Location);
            ins.Parameters.AddWithValue("$start", ev.StartUtc.ToUniversalTime().ToString("O"));
            ins.Parameters.AddWithValue("$end", ev.EndUtc.ToUniversalTime().ToString("O"));
            ins.Parameters.AddWithValue("$allDay", ev.IsAllDay ? 1 : 0);
            ins.Parameters.AddWithValue("$rem", remindedMap.TryGetValue(ev.Id, out string? rem) ? rem : (object)DBNull.Value);
            await ins.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
    }

    public async Task<IReadOnlyList<CalendarEventItem>> ListUpcomingEventsAsync(
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        CancellationToken ct = default)
    {
        List<CalendarEventItem> list = [];
        await using SqliteConnection conn = new(_connectionString);
        await conn.OpenAsync(ct);
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, source_name, uid, summary, location, start_utc, end_utc, is_all_day, reminded_at_utc
            FROM calendar_events
            WHERE end_utc >= $from AND start_utc <= $to
            ORDER BY start_utc ASC;
            """;
        cmd.Parameters.AddWithValue("$from", fromUtc.ToUniversalTime().ToString("O"));
        cmd.Parameters.AddWithValue("$to", toUtc.ToUniversalTime().ToString("O"));

        await using SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            list.Add(ReadEvent(reader));
        }

        return list;
    }

    public async Task<IReadOnlyList<CalendarEventItem>> ClaimUpcomingEventRemindersAsync(
        DateTimeOffset nowUtc,
        int minutesBefore,
        CancellationToken ct = default)
    {
        DateTimeOffset horizon = nowUtc.ToUniversalTime().AddMinutes(Math.Clamp(minutesBefore, 1, 60));
        List<CalendarEventItem> due = [];
        await using SqliteConnection conn = new(_connectionString);
        await conn.OpenAsync(ct);

        await using (SqliteCommand select = conn.CreateCommand())
        {
            select.CommandText = """
                SELECT id, source_name, uid, summary, location, start_utc, end_utc, is_all_day, reminded_at_utc
                FROM calendar_events
                WHERE is_all_day = 0 AND reminded_at_utc IS NULL AND start_utc >= $now AND start_utc <= $horizon
                ORDER BY start_utc ASC;
                """;
            select.Parameters.AddWithValue("$now", nowUtc.ToUniversalTime().ToString("O"));
            select.Parameters.AddWithValue("$horizon", horizon.ToString("O"));
            await using SqliteDataReader reader = await select.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                due.Add(ReadEvent(reader));
            }
        }

        foreach (CalendarEventItem ev in due)
        {
            await using SqliteCommand mark = conn.CreateCommand();
            mark.CommandText = "UPDATE calendar_events SET reminded_at_utc = $now WHERE id = $id;";
            mark.Parameters.AddWithValue("$now", nowUtc.ToUniversalTime().ToString("O"));
            mark.Parameters.AddWithValue("$id", ev.Id);
            await mark.ExecuteNonQueryAsync(ct);
        }

        return due;
    }

    private static TodoTaskItem ReadTask(SqliteDataReader r) => new(
        Id: r.GetString(0),
        Title: r.GetString(1),
        Notes: r.GetString(2),
        DueAtUtc: r.IsDBNull(3) ? null : DateTimeOffset.Parse(r.GetString(3)),
        RemindAtUtc: r.IsDBNull(4) ? null : DateTimeOffset.Parse(r.GetString(4)),
        RemindedAtUtc: r.IsDBNull(5) ? null : DateTimeOffset.Parse(r.GetString(5)),
        IsCompleted: r.GetInt32(6) != 0,
        CreatedAtUtc: DateTimeOffset.Parse(r.GetString(7)));

    private static CalendarEventItem ReadEvent(SqliteDataReader r) => new(
        Id: r.GetString(0),
        SourceName: r.GetString(1),
        Uid: r.GetString(2),
        Summary: r.GetString(3),
        Location: r.GetString(4),
        StartUtc: DateTimeOffset.Parse(r.GetString(5)),
        EndUtc: DateTimeOffset.Parse(r.GetString(6)),
        IsAllDay: r.GetInt32(7) != 0,
        RemindedAtUtc: r.IsDBNull(8) ? null : DateTimeOffset.Parse(r.GetString(8)));
}
