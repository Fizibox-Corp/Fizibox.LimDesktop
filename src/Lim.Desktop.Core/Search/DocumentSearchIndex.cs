using System.Text;
using Lim.Desktop.Core.Config;
using Microsoft.Data.Sqlite;

namespace Lim.Desktop.Core.Search;

public sealed record IndexedFileMetadata(long SizeBytes, long LastWriteTicks);

public sealed record DocumentIndexEntry(
    string FullPath,
    string FileName,
    string Extension,
    long SizeBytes,
    long LastWriteTicks,
    string Content);

public sealed record DocumentSearchHit(
    string FullPath,
    string FileName,
    string Extension,
    long SizeBytes,
    DateTimeOffset LastWriteUtc,
    string Snippet,
    int OpenCount);

public enum DocumentFilterCategory
{
    All,
    Documents,
    SpreadsheetsAndSlides,
    CodeAndText
}

public sealed class DocumentSearchIndex
{
    private readonly string _connectionString;

    public string DatabasePath { get; }

    public DocumentSearchIndex(string? dbPath = null)
    {
        DatabasePath = dbPath ?? Path.Combine(AppPaths.DataRoot, "document-index.db");
        string? dir = Path.GetDirectoryName(DatabasePath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared,
            DefaultTimeout = 10
        }.ToString();
    }

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        await using SqliteConnection conn = new(_connectionString);
        await conn.OpenAsync(ct);
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = """
            PRAGMA journal_mode = WAL;
            PRAGMA synchronous = NORMAL;
            PRAGMA busy_timeout = 5000;

            CREATE TABLE IF NOT EXISTS indexed_files (
                path TEXT PRIMARY KEY,
                file_name TEXT NOT NULL,
                extension TEXT NOT NULL,
                size_bytes INTEGER NOT NULL,
                last_write_ticks INTEGER NOT NULL,
                open_count INTEGER NOT NULL DEFAULT 0,
                last_opened_utc TEXT,
                indexed_at_utc TEXT NOT NULL
            );

            CREATE VIRTUAL TABLE IF NOT EXISTS files_fts USING fts5(
                path UNINDEXED,
                file_name,
                content,
                folded,
                tokenize = 'unicode61 remove_diacritics 2'
            );
            """;
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<Dictionary<string, IndexedFileMetadata>> GetIndexedMetadataUnderRootAsync(string rootFolder, CancellationToken ct = default)
    {
        Dictionary<string, IndexedFileMetadata> map = new(StringComparer.OrdinalIgnoreCase);
        string prefix = rootFolder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;

        await using SqliteConnection conn = new(_connectionString);
        await conn.OpenAsync(ct);
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT path, size_bytes, last_write_ticks FROM indexed_files WHERE path LIKE $prefix ESCAPE '\\';";
        cmd.Parameters.AddWithValue("$prefix", EscapeLike(prefix) + "%");

        await using SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            map[reader.GetString(0)] = new IndexedFileMetadata(reader.GetInt64(1), reader.GetInt64(2));
        }

        return map;
    }

    public async Task UpsertBatchAsync(IReadOnlyList<DocumentIndexEntry> entries, CancellationToken ct = default)
    {
        if (entries.Count == 0)
        {
            return;
        }

        await using SqliteConnection conn = new(_connectionString);
        await conn.OpenAsync(ct);
        await using SqliteTransaction tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct);

        await using SqliteCommand getRowId = conn.CreateCommand();
        getRowId.Transaction = tx;
        getRowId.CommandText = "SELECT rowid FROM indexed_files WHERE path = $path;";
        SqliteParameter gPath = getRowId.Parameters.Add("$path", SqliteType.Text);

        await using SqliteCommand upsertMeta = conn.CreateCommand();
        upsertMeta.Transaction = tx;
        upsertMeta.CommandText = """
            INSERT INTO indexed_files (path, file_name, extension, size_bytes, last_write_ticks, indexed_at_utc)
            VALUES ($path, $name, $ext, $size, $ticks, $at)
            ON CONFLICT(path) DO UPDATE SET
                file_name = excluded.file_name,
                extension = excluded.extension,
                size_bytes = excluded.size_bytes,
                last_write_ticks = excluded.last_write_ticks,
                indexed_at_utc = excluded.indexed_at_utc;
            """;

        SqliteParameter pPath = upsertMeta.Parameters.Add("$path", SqliteType.Text);
        SqliteParameter pName = upsertMeta.Parameters.Add("$name", SqliteType.Text);
        SqliteParameter pExt = upsertMeta.Parameters.Add("$ext", SqliteType.Text);
        SqliteParameter pSize = upsertMeta.Parameters.Add("$size", SqliteType.Integer);
        SqliteParameter pTicks = upsertMeta.Parameters.Add("$ticks", SqliteType.Integer);
        SqliteParameter pAt = upsertMeta.Parameters.Add("$at", SqliteType.Text);

        await using SqliteCommand deleteFts = conn.CreateCommand();
        deleteFts.Transaction = tx;
        deleteFts.CommandText = "DELETE FROM files_fts WHERE rowid = $rid;";
        SqliteParameter dRid = deleteFts.Parameters.Add("$rid", SqliteType.Integer);

        await using SqliteCommand insertFts = conn.CreateCommand();
        insertFts.Transaction = tx;
        insertFts.CommandText = "INSERT INTO files_fts (rowid, path, file_name, content, folded) VALUES ($rid, $path, $name, $content, $folded);";
        SqliteParameter fRid = insertFts.Parameters.Add("$rid", SqliteType.Integer);
        SqliteParameter fPath = insertFts.Parameters.Add("$path", SqliteType.Text);
        SqliteParameter fName = insertFts.Parameters.Add("$name", SqliteType.Text);
        SqliteParameter fContent = insertFts.Parameters.Add("$content", SqliteType.Text);
        SqliteParameter fFolded = insertFts.Parameters.Add("$folded", SqliteType.Text);

        string now = DateTimeOffset.UtcNow.ToString("O");
        foreach (DocumentIndexEntry entry in entries)
        {
            pPath.Value = entry.FullPath;
            pName.Value = entry.FileName;
            pExt.Value = entry.Extension;
            pSize.Value = entry.SizeBytes;
            pTicks.Value = entry.LastWriteTicks;
            pAt.Value = now;
            await upsertMeta.ExecuteNonQueryAsync(ct);

            gPath.Value = entry.FullPath;
            long rowId = Convert.ToInt64(await getRowId.ExecuteScalarAsync(ct));

            dRid.Value = rowId;
            await deleteFts.ExecuteNonQueryAsync(ct);

            fRid.Value = rowId;
            fPath.Value = entry.FullPath;
            fName.Value = entry.FileName;
            fContent.Value = entry.Content;
            fFolded.Value = FoldVietnamese($"{entry.FileName} {entry.Content}");
            await insertFts.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
    }

    public async Task DeletePathsAsync(IReadOnlyList<string> paths, CancellationToken ct = default)
    {
        if (paths.Count == 0)
        {
            return;
        }

        await using SqliteConnection conn = new(_connectionString);
        await conn.OpenAsync(ct);
        await using SqliteTransaction tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct);

        await using SqliteCommand getRowId = conn.CreateCommand();
        getRowId.Transaction = tx;
        getRowId.CommandText = "SELECT rowid FROM indexed_files WHERE path = $path;";
        SqliteParameter gPath = getRowId.Parameters.Add("$path", SqliteType.Text);

        await using SqliteCommand delMeta = conn.CreateCommand();
        delMeta.Transaction = tx;
        delMeta.CommandText = "DELETE FROM indexed_files WHERE rowid = $rid;";
        SqliteParameter mRid = delMeta.Parameters.Add("$rid", SqliteType.Integer);

        await using SqliteCommand delFts = conn.CreateCommand();
        delFts.Transaction = tx;
        delFts.CommandText = "DELETE FROM files_fts WHERE rowid = $rid;";
        SqliteParameter fRid = delFts.Parameters.Add("$rid", SqliteType.Integer);

        foreach (string path in paths)
        {
            gPath.Value = path;
            object? ridObj = await getRowId.ExecuteScalarAsync(ct);
            if (ridObj is null || ridObj is DBNull)
            {
                continue;
            }
            long rid = Convert.ToInt64(ridObj);
            fRid.Value = rid;
            await delFts.ExecuteNonQueryAsync(ct);
            mRid.Value = rid;
            await delMeta.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
    }

    public async Task DeleteUnderRootAsync(string rootFolder, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(rootFolder))
        {
            return;
        }

        string normalized = rootFolder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string prefix = normalized + Path.DirectorySeparatorChar;

        await using SqliteConnection conn = new(_connectionString);
        await conn.OpenAsync(ct);
        await using SqliteTransaction tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct);

        await using SqliteCommand selectIds = conn.CreateCommand();
        selectIds.Transaction = tx;
        selectIds.CommandText = "SELECT rowid FROM indexed_files WHERE path = $exact OR path LIKE $prefix ESCAPE '\\';";
        selectIds.Parameters.AddWithValue("$exact", normalized);
        selectIds.Parameters.AddWithValue("$prefix", EscapeLike(prefix) + "%");

        List<long> rowIds = [];
        await using (SqliteDataReader reader = await selectIds.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct))
            {
                rowIds.Add(reader.GetInt64(0));
            }
        }

        if (rowIds.Count > 0)
        {
            await using SqliteCommand delFts = conn.CreateCommand();
            delFts.Transaction = tx;
            delFts.CommandText = "DELETE FROM files_fts WHERE rowid = $rid;";
            SqliteParameter fRid = delFts.Parameters.Add("$rid", SqliteType.Integer);

            await using SqliteCommand delMeta = conn.CreateCommand();
            delMeta.Transaction = tx;
            delMeta.CommandText = "DELETE FROM indexed_files WHERE rowid = $rid;";
            SqliteParameter mRid = delMeta.Parameters.Add("$rid", SqliteType.Integer);

            foreach (long rid in rowIds)
            {
                fRid.Value = rid;
                await delFts.ExecuteNonQueryAsync(ct);
                mRid.Value = rid;
                await delMeta.ExecuteNonQueryAsync(ct);
            }
        }

        await tx.CommitAsync(ct);
    }

    public async Task RecordOpenAsync(string fullPath, CancellationToken ct = default)
    {
        await using SqliteConnection conn = new(_connectionString);
        await conn.OpenAsync(ct);
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE indexed_files
            SET open_count = open_count + 1, last_opened_utc = $now
            WHERE path = $path;
            """;
        cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
        cmd.Parameters.AddWithValue("$path", fullPath);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<long> GetTotalIndexedCountAsync(CancellationToken ct = default)
    {
        await using SqliteConnection conn = new(_connectionString);
        await conn.OpenAsync(ct);
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM indexed_files;";
        object? result = await cmd.ExecuteScalarAsync(ct);
        return result is long l ? l : 0;
    }

    public async Task<IReadOnlyList<DocumentSearchHit>> SearchAsync(
        string rawQuery,
        DocumentFilterCategory category = DocumentFilterCategory.All,
        int limit = 40,
        CancellationToken ct = default)
    {
        string ftsQuery = BuildFts5Query(rawQuery);
        List<DocumentSearchHit> hits = [];
        string extClause = BuildCategoryWhereClause(category);

        await using SqliteConnection conn = new(_connectionString);
        await conn.OpenAsync(ct);
        await using SqliteCommand cmd = conn.CreateCommand();

        if (string.IsNullOrEmpty(ftsQuery))
        {
            // Empty query returns most-opened / most-recent files
            cmd.CommandText = $"""
                SELECT path, file_name, extension, size_bytes, last_write_ticks, '', open_count
                FROM indexed_files
                WHERE 1=1 {extClause}
                ORDER BY open_count DESC, last_write_ticks DESC
                LIMIT $limit;
                """;
            cmd.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 200));
        }
        else
        {
            cmd.CommandText = $"""
                SELECT
                    f.path,
                    f.file_name,
                    f.extension,
                    f.size_bytes,
                    f.last_write_ticks,
                    snippet(files_fts, 2, '«', '»', '…', 24) AS snip,
                    f.open_count
                FROM files_fts
                JOIN indexed_files f ON f.path = files_fts.path
                WHERE files_fts MATCH $q {extClause}
                ORDER BY (bm25(files_fts, 0.0, 5.0, 1.5, 1.0) - (MIN(f.open_count, 20) * 0.25)) ASC
                LIMIT $limit;
                """;
            cmd.Parameters.AddWithValue("$q", ftsQuery);
            cmd.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 200));
        }

        await using SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            long ticks = reader.GetInt64(4);
            DateTimeOffset dt = ticks > 0 && ticks <= DateTimeOffset.MaxValue.UtcTicks
                ? new DateTimeOffset(ticks, TimeSpan.Zero)
                : DateTimeOffset.MinValue;

            hits.Add(new DocumentSearchHit(
                FullPath: reader.GetString(0),
                FileName: reader.GetString(1),
                Extension: reader.GetString(2),
                SizeBytes: reader.GetInt64(3),
                LastWriteUtc: dt,
                Snippet: reader.IsDBNull(5) ? string.Empty : reader.GetString(5).Replace('\r', ' ').Replace('\n', ' ').Trim(),
                OpenCount: reader.GetInt32(6)));
        }

        return hits;
    }

    public static string BuildFts5Query(string rawQuery)
    {
        if (string.IsNullOrWhiteSpace(rawQuery))
        {
            return string.Empty;
        }

        string folded = FoldVietnamese(rawQuery.Trim());
        List<string> terms = [];
        StringBuilder current = new();
        foreach (char c in folded)
        {
            if (char.IsLetterOrDigit(c) || c == '_')
            {
                current.Append(c);
            }
            else if (current.Length > 0)
            {
                terms.Add(current.ToString());
                current.Clear();
            }
        }
        if (current.Length > 0)
        {
            terms.Add(current.ToString());
        }

        if (terms.Count == 0)
        {
            return string.Empty;
        }

        return string.Join(" AND ", terms.Select(t => $"\"{t}\"*"));
    }

    public static string FoldVietnamese(string input)
    {
        if (string.IsNullOrEmpty(input))
        {
            return string.Empty;
        }

        string decomposed = input.Normalize(NormalizationForm.FormD);
        StringBuilder sb = new(decomposed.Length);
        foreach (char c in decomposed)
        {
            if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.NonSpacingMark)
            {
                continue;
            }
            sb.Append(c switch
            {
                'đ' => 'd',
                'Đ' => 'D',
                _ => c
            });
        }
        return sb.ToString();
    }

    private static string BuildCategoryWhereClause(DocumentFilterCategory category) => category switch
    {
        DocumentFilterCategory.Documents => "AND lower(extension) IN ('.pdf','.docx','.doc','.rtf','.odt','.txt','.md')",
        DocumentFilterCategory.SpreadsheetsAndSlides => "AND lower(extension) IN ('.xlsx','.xls','.csv','.pptx','.ppt','.ods','.odp')",
        DocumentFilterCategory.CodeAndText => "AND lower(extension) IN ('.cs','.ts','.tsx','.js','.jsx','.py','.json','.xml','.yaml','.yml','.sql','.ps1','.html','.css','.md','.txt','.log','.srt','.ics')",
        _ => string.Empty
    };

    private static string EscapeLike(string input) =>
        input.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
}
