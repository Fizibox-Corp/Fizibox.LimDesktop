using System.Collections.Concurrent;

namespace Lim.Desktop.Tools.Execution;

public sealed record ActiveToolSnapshot(
    string RunId,
    string ToolId,
    bool AllowWhileLocked,
    bool RequiresVisibleIndicator,
    DateTimeOffset StartedAt);

public sealed class ActiveToolRegistry
{
    private sealed record TrackedRun(ActiveToolSnapshot Info, CancellationTokenSource Cts);

    private readonly ConcurrentDictionary<string, TrackedRun> _runs = new(StringComparer.Ordinal);

    public event Action<IReadOnlyList<ActiveToolSnapshot>>? ActiveRunsChanged;

    public int ActiveCount => _runs.Count;

    public bool HasVisibleIndicatorActive => _runs.Values.Any(r => r.Info.RequiresVisibleIndicator);

    public IReadOnlyList<ActiveToolSnapshot> Snapshot() =>
        _runs.Values.Select(r => r.Info).OrderBy(i => i.StartedAt).ToList();

    public IDisposable Register(
        string toolId,
        bool allowWhileLocked,
        bool requiresVisibleIndicator,
        CancellationToken externalCt,
        out CancellationTokenSource linkedCts)
    {
        string runId = Guid.NewGuid().ToString("N")[..12];
        linkedCts = CancellationTokenSource.CreateLinkedTokenSource(externalCt);
        ActiveToolSnapshot info = new(runId, toolId, allowWhileLocked, requiresVisibleIndicator, DateTimeOffset.UtcNow);
        _runs[runId] = new TrackedRun(info, linkedCts);
        Notify();

        return new ReleaseHandle(this, runId, linkedCts);
    }

    public int CancelAll()
    {
        int count = 0;
        foreach (TrackedRun run in _runs.Values)
        {
            try
            {
                run.Cts.Cancel();
                count++;
            }
            catch
            {
            }
        }
        return count;
    }

    public int CancelNonLockSafe()
    {
        int count = 0;
        foreach (TrackedRun run in _runs.Values)
        {
            if (run.Info.AllowWhileLocked)
            {
                continue;
            }

            try
            {
                run.Cts.Cancel();
                count++;
            }
            catch
            {
            }
        }
        return count;
    }

    private void Unregister(string runId)
    {
        if (_runs.TryRemove(runId, out _))
        {
            Notify();
        }
    }

    private void Notify() => ActiveRunsChanged?.Invoke(Snapshot());

    private sealed class ReleaseHandle(ActiveToolRegistry owner, string runId, CancellationTokenSource cts) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                owner.Unregister(runId);
                cts.Dispose();
            }
        }
    }
}
