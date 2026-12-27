using System.Collections.Concurrent;
using System.Threading.Channels;

namespace Lim.Desktop.Core.Search;

public sealed record IndexWorkerProgress(
    bool IsIndexing,
    int ScannedFiles,
    int IndexedFiles,
    int SkippedFiles,
    long TotalInIndex,
    string CurrentFile,
    string StatusText);

public sealed class DocumentIndexWorker : IDisposable
{
    private static readonly HashSet<string> ExcludedDirectoryNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".svn", ".hg", ".vs", ".vscode", ".idea",
        "node_modules", "bin", "obj", "packages", "__pycache__", ".venv", "venv",
        "$Recycle.Bin", "System Volume Information", "Windows", "Program Files", "Program Files (x86)", "AppData"
    };

    private const int BatchSize = 50;

    private readonly DocumentSearchIndex _index;
    private readonly Channel<IndexJob> _jobs = Channel.CreateBounded<IndexJob>(new BoundedChannelOptions(2048)
    {
        FullMode = BoundedChannelFullMode.DropOldest,
        SingleReader = true,
        SingleWriter = false
    });

    private readonly List<FileSystemWatcher> _watchers = [];
    private readonly ConcurrentDictionary<string, DateTime> _recentWatchEvents = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _watcherLock = new();
    private readonly CancellationTokenSource _lifetimeCts = new();
    private readonly Thread _workerThread;

    private CancellationTokenSource? _activeScanCts;
    private int _disposed;

    public event Action<IndexWorkerProgress>? ProgressChanged;

    public DocumentSearchIndex Index => _index;

    public DocumentIndexWorker(DocumentSearchIndex index)
    {
        _index = index;
        _workerThread = new Thread(WorkerLoop)
        {
            Name = "Lim.DocumentIndexWorker",
            IsBackground = true,
            Priority = ThreadPriority.BelowNormal
        };
        _workerThread.Start();
    }

    public void ConfigureWatchers(IEnumerable<string> folders)
    {
        lock (_watcherLock)
        {
            foreach (FileSystemWatcher w in _watchers)
            {
                w.EnableRaisingEvents = false;
                w.Dispose();
            }
            _watchers.Clear();

            foreach (string raw in folders.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (string.IsNullOrWhiteSpace(raw) || !Directory.Exists(raw))
                {
                    continue;
                }

                try
                {
                    string watchedRoot = raw;
                    FileSystemWatcher watcher = new(watchedRoot)
                    {
                        IncludeSubdirectories = true,
                        NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size
                    };
                    watcher.Created += (_, e) => EnqueueSingleFile(watchedRoot, e.FullPath, isDelete: false);
                    watcher.Changed += (_, e) => EnqueueSingleFile(watchedRoot, e.FullPath, isDelete: false);
                    watcher.Deleted += (_, e) => EnqueueSingleFile(watchedRoot, e.FullPath, isDelete: true);
                    watcher.Renamed += (_, e) =>
                    {
                        EnqueueSingleFile(watchedRoot, e.OldFullPath, isDelete: true);
                        EnqueueSingleFile(watchedRoot, e.FullPath, isDelete: false);
                    };
                    watcher.EnableRaisingEvents = true;
                    _watchers.Add(watcher);
                }
                catch
                {
                }
            }
        }
    }

    public void EnqueueFullScan(IEnumerable<string> folders)
    {
        List<string> roots = folders
            .Where(f => !string.IsNullOrWhiteSpace(f) && Directory.Exists(f))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (roots.Count == 0)
        {
            return;
        }

        CancelCurrentScan();
        _activeScanCts = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCts.Token);
        _jobs.Writer.TryWrite(new IndexJob(IndexJobKind.FullScan, roots, null, _activeScanCts.Token));
    }

    public void CancelCurrentScan()
    {
        try
        {
            _activeScanCts?.Cancel();
        }
        catch
        {
        }
    }

    private void EnqueueSingleFile(string watchedRoot, string path, bool isDelete)
    {
        if (string.IsNullOrWhiteSpace(path) || IsPathInExcludedDirectory(watchedRoot, path))
        {
            return;
        }

        // Debounce rapid bursts on the same file (e.g. Word/Excel save cycles)
        DateTime now = DateTime.UtcNow;
        if (_recentWatchEvents.TryGetValue(path, out DateTime prev) && (now - prev).TotalMilliseconds < 600)
        {
            return;
        }
        _recentWatchEvents[path] = now;

        _jobs.Writer.TryWrite(new IndexJob(
            isDelete ? IndexJobKind.DeleteFile : IndexJobKind.UpsertFile,
            null,
            path,
            _lifetimeCts.Token));
    }

    private void WorkerLoop()
    {
        try
        {
            RunWorkerAsync(_lifetimeCts.Token).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
        }
    }

    private async Task RunWorkerAsync(CancellationToken ct)
    {
        await _index.InitializeAsync(ct);
        long initialCount = await _index.GetTotalIndexedCountAsync(ct);
        ReportProgress(new IndexWorkerProgress(false, 0, 0, 0, initialCount, string.Empty,
            Lim.Desktop.Core.Config.AppLanguage.T($"Sẵn sàng · {initialCount:N0} tệp trong chỉ mục.", $"Ready · {initialCount:N0} files indexed.")));

        await foreach (IndexJob job in _jobs.Reader.ReadAllAsync(ct))
        {
            if (job.Token.IsCancellationRequested)
            {
                continue;
            }

            try
            {
                switch (job.Kind)
                {
                    case IndexJobKind.FullScan when job.Folders is not null:
                        await ProcessFullScanAsync(job.Folders, job.Token);
                        break;
                    case IndexJobKind.UpsertFile when !string.IsNullOrEmpty(job.SinglePath):
                        await ProcessSingleUpsertAsync(job.SinglePath, job.Token);
                        break;
                    case IndexJobKind.DeleteFile when !string.IsNullOrEmpty(job.SinglePath):
                        await _index.DeletePathsAsync([job.SinglePath], job.Token);
                        break;
                }
            }
            catch (OperationCanceledException)
            {
                long count = await _index.GetTotalIndexedCountAsync(ct);
                ReportProgress(new IndexWorkerProgress(false, 0, 0, 0, count, string.Empty, $"Đã dừng quét nền · {count:N0} tệp trong chỉ mục."));
            }
            catch
            {
            }
        }
    }

    private async Task ProcessFullScanAsync(IReadOnlyList<string> roots, CancellationToken ct)
    {
        int scanned = 0;
        int indexed = 0;
        int skipped = 0;
        DateTime lastEmit = DateTime.MinValue;
        List<DocumentIndexEntry> batch = new(BatchSize);

        long totalBefore = await _index.GetTotalIndexedCountAsync(ct);
        ReportProgress(new IndexWorkerProgress(true, 0, 0, 0, totalBefore, string.Empty, "Worker nền đang quét thư mục…"));

        foreach (string root in roots)
        {
            ct.ThrowIfCancellationRequested();
            if (!Directory.Exists(root))
            {
                continue;
            }

            Dictionary<string, IndexedFileMetadata> existing = await _index.GetIndexedMetadataUnderRootAsync(root, ct);
            HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);

            foreach (string filePath in EnumerateFilesSafe(root, ct))
            {
                ct.ThrowIfCancellationRequested();
                scanned++;
                seen.Add(filePath);

                FileInfo fi;
                try
                {
                    fi = new FileInfo(filePath);
                    if (!fi.Exists)
                    {
                        continue;
                    }
                }
                catch
                {
                    continue;
                }

                long size = fi.Length;
                long ticks = fi.LastWriteTimeUtc.Ticks;

                if (existing.TryGetValue(filePath, out IndexedFileMetadata? prev) &&
                    prev.SizeBytes == size &&
                    prev.LastWriteTicks == ticks)
                {
                    skipped++;
                }
                else
                {
                    string ext = fi.Extension;
                    string content = DocumentTextExtractor.IsContentIndexable(ext)
                        ? DocumentTextExtractor.ExtractText(filePath, ext, size)
                        : string.Empty;

                    batch.Add(new DocumentIndexEntry(filePath, fi.Name, ext, size, ticks, content));
                    indexed++;

                    if (batch.Count >= BatchSize)
                    {
                        await _index.UpsertBatchAsync(batch, ct);
                        batch.Clear();
                    }
                }

                if ((DateTime.UtcNow - lastEmit).TotalMilliseconds >= 250)
                {
                    lastEmit = DateTime.UtcNow;
                    ReportProgress(new IndexWorkerProgress(
                        true,
                        scanned,
                        indexed,
                        skipped,
                        totalBefore + indexed,
                        fi.Name,
                        $"Worker đang quét nền: {scanned:N0} tệp (mới/cập nhật {indexed:N0}, giữ nguyên {skipped:N0})…"));
                }
            }

            if (batch.Count > 0)
            {
                await _index.UpsertBatchAsync(batch, ct);
                batch.Clear();
            }

            // Prune deleted files under this root
            List<string> stale = existing.Keys.Where(k => !seen.Contains(k)).ToList();
            if (stale.Count > 0)
            {
                await _index.DeletePathsAsync(stale, ct);
            }
        }

        long totalAfter = await _index.GetTotalIndexedCountAsync(ct);
        ReportProgress(new IndexWorkerProgress(
            false,
            scanned,
            indexed,
            skipped,
            totalAfter,
            string.Empty,
            Lim.Desktop.Core.Config.AppLanguage.T(
                $"Hoàn tất chỉ mục · {totalAfter:N0} tệp (quét {scanned:N0}, cập nhật {indexed:N0}, bỏ qua không đổi {skipped:N0}).",
                $"Index complete · {totalAfter:N0} files (scanned {scanned:N0}, updated {indexed:N0}, unchanged {skipped:N0}).")));
    }

    private async Task ProcessSingleUpsertAsync(string filePath, CancellationToken ct)
    {
        if (!File.Exists(filePath))
        {
            return;
        }

        FileInfo fi = new(filePath);
        string ext = fi.Extension;
        string content = DocumentTextExtractor.IsContentIndexable(ext)
            ? DocumentTextExtractor.ExtractText(filePath, ext, fi.Length)
            : string.Empty;

        await _index.UpsertBatchAsync([new DocumentIndexEntry(filePath, fi.Name, ext, fi.Length, fi.LastWriteTimeUtc.Ticks, content)], ct);
    }

    private static IEnumerable<string> EnumerateFilesSafe(string root, CancellationToken ct)
    {
        Stack<string> dirs = new();
        dirs.Push(root);

        while (dirs.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            string current = dirs.Pop();

            string[] files;
            try
            {
                files = Directory.GetFiles(current);
            }
            catch
            {
                continue;
            }

            foreach (string f in files)
            {
                yield return f;
            }

            string[] subDirs;
            try
            {
                subDirs = Directory.GetDirectories(current);
            }
            catch
            {
                continue;
            }

            foreach (string sub in subDirs)
            {
                try
                {
                    string name = Path.GetFileName(sub);
                    if (ExcludedDirectoryNames.Contains(name))
                    {
                        continue;
                    }

                    FileAttributes attr = File.GetAttributes(sub);
                    if ((attr & FileAttributes.ReparsePoint) != 0)
                    {
                        continue;
                    }

                    dirs.Push(sub);
                }
                catch
                {
                }
            }
        }
    }

    public static bool IsPathInExcludedDirectory(string watchedRoot, string fullPath)
    {
        string relative;
        try
        {
            relative = Path.GetRelativePath(watchedRoot, fullPath);
        }
        catch
        {
            return false;
        }

        string[] segments = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        // Only check intermediate directory segments under the watched root (not ancestor segments like AppData)
        for (int i = 0; i < segments.Length - 1; i++)
        {
            if (ExcludedDirectoryNames.Contains(segments[i]))
            {
                return true;
            }
        }
        return false;
    }

    private void ReportProgress(IndexWorkerProgress progress)
    {
        try
        {
            ProgressChanged?.Invoke(progress);
        }
        catch
        {
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        lock (_watcherLock)
        {
            foreach (FileSystemWatcher w in _watchers)
            {
                try
                {
                    w.EnableRaisingEvents = false;
                    w.Dispose();
                }
                catch
                {
                }
            }
            _watchers.Clear();
        }

        CancelCurrentScan();
        _lifetimeCts.Cancel();
        _jobs.Writer.TryComplete();
        _workerThread.Join(TimeSpan.FromSeconds(2));
        _activeScanCts?.Dispose();
        _lifetimeCts.Dispose();
    }

    private enum IndexJobKind
    {
        FullScan,
        UpsertFile,
        DeleteFile
    }

    private sealed record IndexJob(IndexJobKind Kind, IReadOnlyList<string>? Folders, string? SinglePath, CancellationToken Token);
}
