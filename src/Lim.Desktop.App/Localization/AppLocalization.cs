using System.Windows;

namespace Lim.Desktop.App.Localization;

public static class AppLocalization
{
    public static string CurrentLanguage { get; private set; } = "vi";
    public static bool IsEnglish => string.Equals(CurrentLanguage, "en", StringComparison.OrdinalIgnoreCase);
    public static string T(string vi, string en) => IsEnglish ? en : vi;

    public static void ApplyLanguage(string? language)
    {
        string normalized = string.Equals(language, "en", StringComparison.OrdinalIgnoreCase) ? "en" : "vi";
        CurrentLanguage = normalized;
        Lim.Desktop.Core.Config.AppLanguage.Current = normalized;

        System.Windows.Application? app = System.Windows.Application.Current;
        if (app is null)
        {
            return;
        }

        Uri source = new($"pack://application:,,,/Resources/Strings.{normalized}.xaml", UriKind.Absolute);
        ResourceDictionary newDict = new() { Source = source };

        var merged = app.Resources.MergedDictionaries;
        ResourceDictionary? existing = merged.FirstOrDefault(d =>
            d.Source is not null &&
            d.Source.OriginalString.Contains("Resources/Strings.", StringComparison.OrdinalIgnoreCase));

        if (existing is not null)
        {
            int idx = merged.IndexOf(existing);
            merged[idx] = newDict;
        }
        else
        {
            merged.Add(newDict);
        }
    }

    public static string Get(string key, string fallback = "")
    {
        System.Windows.Application? app = System.Windows.Application.Current;
        if (app is not null && app.TryFindResource(key) is string s)
        {
            return s;
        }
        return fallback;
    }

    public static (string Category, string DisplayName, string Description) GetToolText(string id, string catVi, string nameVi, string descVi)
    {
        if (!IsEnglish)
        {
            return (catVi, nameVi, descVi);
        }

        return id.ToLowerInvariant() switch
        {
            "file.read" => ("Files", "Read & list files", "Read and search files inside allowed folders + Workspace"),
            "file.write" => ("Files", "Create & edit files", "Write files within allowed scope (auto-creates .bak backup)"),
            "file.delete" => ("Files", "Move file to Recycle Bin", "Send file to Recycle Bin (never permanent delete)"),
            "file.upload" => ("Files", "Attach file to chat", "Attach a file within allowed scope to the conversation"),
            "docs.search" => ("Files", "Document Search (FTS5)", "Instant search by file name & contents (PDF, Word, Excel, PowerPoint, Text) inside allowed folders"),
            "shell.exec" => ("Commands", "Run cmd / PowerShell", "Run local shell command with timeout"),
            "shell.python" => ("Commands", "Run Python code", "Run temporary Python script inside Workspace"),
            "app.launch" => ("Commands", "Launch app / website", "Launch allowlisted app or open browser link"),
            "device.screenshot" => ("Devices", "Capture screenshot", "Capture full screen or region for AI analysis"),
            "device.mic" => ("Devices", "Microphone & Voice", "Record voice commands or listen for wake-word"),
            "device.camera" => ("Devices", "Camera", "Capture an image from camera for analysis"),
            "device.hand_gesture" => ("Devices", "Hand gestures", "Two-hand gesture control via camera"),
            "voice.voiceprint" => ("Voice", "Owner voiceprint", "Store local owner voice embedding for wake-word verification"),
            "network.ports" => ("Network", "View listening ports", "Inspect open connections and listening ports locally"),
            "network.scan" => ("Network", "Scan local LAN", "Discover devices and services on the local network"),
            "system.resources" => ("System", "Read system resources", "Read CPU, RAM, disk usage, and running processes"),
            "system.kill_process" => ("System", "Stop process", "Terminate a running process after confirmation"),
            "security.status" => ("Security", "Read security status", "Check Windows Update, Firewall, and Defender status"),
            "security.remediate" => ("Security", "Enable Defender / Scan", "Re-enable Firewall or trigger a Windows Defender scan"),
            "computer.observe" => ("Control", "Observe screen UI", "Read open windows & numbered UI element tree (#1..#80) with bounds"),
            "computer.focus_window" => ("Control", "Focus app window", "Bring an open window to foreground before interacting"),
            "computer.click" => ("Control", "Click UI element", "Click / double-click / right-click by element #id or coordinates"),
            "computer.type" => ("Control", "Type text into app", "Type Unicode text into the focused input control"),
            "computer.hotkey" => ("Control", "Press hotkey", "Send keyboard shortcut (Ctrl+C, Ctrl+V, Enter, Alt+F4…)"),
            "computer.scroll" => ("Control", "Scroll mouse wheel", "Scroll up or down at the specified screen position"),
            "todo.list" => ("Tasks", "List tasks & reminders", "List pending tasks and scheduled reminders"),
            "todo.add" => ("Tasks", "Add task / reminder", "Create a new task or local timed reminder"),
            "todo.complete" => ("Tasks", "Complete task", "Mark a task completed by ID or keyword"),
            "calendar.today" => ("Tasks", "View calendar (.ics)", "View today's and upcoming meetings from synced .ics calendars"),
            "media.download" => ("Utility", "Offline Video / MP3", "Download video/audio for offline viewing, extract MP3, generate .srt subtitles"),
            "denied.arbitrary_bypass" => ("Denied", "Bypass tool policy", "Hard-denied: arbitrary command execution bypassing policy"),
            "denied.disable_av" => ("Denied", "Disable antivirus", "Hard-denied: disabling antivirus or Windows Defender"),
            "denied.unlock_windows" => ("Denied", "Unlock Windows", "Hard-denied: unlocking Windows or entering OS credentials"),
            _ => (catVi, nameVi, descVi)
        };
    }
}
