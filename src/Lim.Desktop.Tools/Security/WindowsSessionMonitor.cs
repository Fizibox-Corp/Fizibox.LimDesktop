using Lim.Desktop.Core.Storage;
using Lim.Desktop.Tools.Execution;
using Microsoft.Win32;

namespace Lim.Desktop.Tools.Security;

public sealed class WindowsSessionMonitor : IDisposable
{
    private readonly ActiveToolRegistry _activeTools;
    private readonly ILocalAuditLogger _audit;
    private bool _disposed;

    public bool IsSessionLocked { get; private set; }

    public event Action<bool>? SessionLockChanged;

    public WindowsSessionMonitor(ActiveToolRegistry activeTools, ILocalAuditLogger audit)
    {
        _activeTools = activeTools;
        _audit = audit;

        SystemEvents.SessionSwitch += OnSessionSwitch;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
    }

    private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        if (e.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.ConsoleDisconnect or SessionSwitchReason.RemoteDisconnect)
        {
            IsSessionLocked = true;
            int canceled = _activeTools.CancelNonLockSafe();
            _audit.Record("system", "session.lock", "enforced", $"Canceled {canceled} non-lock-safe tool run(s).");
            SessionLockChanged?.Invoke(true);
        }
        else if (e.Reason is SessionSwitchReason.SessionUnlock or SessionSwitchReason.ConsoleConnect or SessionSwitchReason.RemoteConnect)
        {
            IsSessionLocked = false;
            _audit.Record("system", "session.unlock", "info");
            SessionLockChanged?.Invoke(false);
        }
    }

    private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Suspend)
        {
            int canceled = _activeTools.CancelAll();
            _audit.Record("system", "power.suspend", "enforced", $"Canceled {canceled} tool run(s).");
        }
        else if (e.Mode == PowerModes.Resume)
        {
            _audit.Record("system", "power.resume", "info");
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
    }
}
