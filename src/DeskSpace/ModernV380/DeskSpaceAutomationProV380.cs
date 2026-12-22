using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Win32OpenFileDialog = Microsoft.Win32.OpenFileDialog;
using WpfBrushes = System.Windows.Media.Brushes;
using WpfCheckBox = System.Windows.Controls.CheckBox;
using WpfColor = System.Windows.Media.Color;
using WpfComboBox = System.Windows.Controls.ComboBox;
using WpfOrientation = System.Windows.Controls.Orientation;
using WpfTextBox = System.Windows.Controls.TextBox;

namespace DeskSpace;

internal sealed record RoutineActionV380(string Kind, string Target, string Label);

internal sealed record RoutineRuleV380(
    Guid Id,
    string Name,
    bool Enabled,
    string TriggerType,
    string TriggerValue,
    List<RoutineActionV380> Actions);

internal sealed record AppProfilePinV380(
    string AppCategory,
    string Label,
    string ActionKind,
    string Target);

internal sealed record RoutineHistoryEntryV380(
    Guid Id,
    Guid RuleId,
    string RuleName,
    DateTime TimestampUtc,
    bool Success,
    string Summary);

internal sealed class AutomationStoreV380
{
    public List<RoutineRuleV380> Rules { get; set; } = new();
    public List<AppProfilePinV380> Pins { get; set; } = new();
}

internal static class DeskSpaceAutomationProV380
{
    private const int MaxHistoryEntries = 30;
    private static readonly object StoreLock = new();
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private static readonly HashSet<string> DangerousScriptExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".bat", ".cmd", ".ps1", ".psm1", ".psd1", ".vbs", ".vbe",
        ".js", ".jse", ".wsf", ".wsh", ".hta", ".scr", ".msi",
        ".msp", ".msix", ".appx", ".appref-ms", ".reg", ".com",
        ".pif", ".dll", ".cpl", ".sct", ".inf", ".jar", ".sh",
        ".py", ".rb", ".pl", ".php"
    };

    internal static readonly string[] SupportedActionKinds =
    {
        "ApplyWindowLayout",
        "StartFocusTimer",
        "SwitchDeskTouchProfile",
        "SwitchThemeMode",
        "OpenAppOrUrl",
        "CopySnippet"
    };

    internal static readonly string[] SupportedTriggerTypes =
    {
        "Manual",
        "AppCategory",
        "MonitorTopology",
        "Schedule"
    };

    internal static string DefaultRoutinesPath =>
        System.IO.Path.Combine(WorkspaceStore.Root, "routines-v380.json");

    internal static string DefaultHistoryPath =>
        System.IO.Path.Combine(WorkspaceStore.Root, "routine-history-v380.json");

    private static readonly object TriggerLock = new();
    private static bool _triggersStarted;
    private static DispatcherTimer? _scheduleTimer;
    private static DispatcherTimer? _appCategoryTimer;
    private static string _lastObservedAppCategory = "";
    private static readonly HashSet<string> FiredScheduleSlots = new(StringComparer.Ordinal);
    private static readonly Dictionary<Guid, DateTime> LastRuleTriggerUtc = new();

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle, uint dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageName(IntPtr hProcess, uint dwFlags, StringBuilder lpExeName, ref int lpdwSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);

    internal static bool MatchesScheduleSlot(string? triggerValue, DateTime localNow)
    {
        if (string.IsNullOrWhiteSpace(triggerValue))
            return false;

        foreach (string raw in triggerValue.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
        {
            string slot = raw.Trim();
            if (DateTime.TryParseExact(slot, new[] { "HH:mm", "H:mm" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed) &&
                parsed.Hour == localNow.Hour &&
                parsed.Minute == localNow.Minute)
            {
                return true;
            }
        }
        return false;
    }

    internal static bool MatchesAppCategory(string? triggerValue, string? currentCategory)
    {
        if (string.IsNullOrWhiteSpace(triggerValue) || string.IsNullOrWhiteSpace(currentCategory))
            return false;

        string targetCat = currentCategory.Trim();
        foreach (string raw in triggerValue.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
        {
            string item = raw.Trim();
            if (item == "*" || string.Equals(item, targetCat, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    internal static bool MatchesTopologySignature(string? triggerValue, string? currentSignature)
    {
        if (string.IsNullOrWhiteSpace(triggerValue) || triggerValue.Trim() == "*")
            return true;
        if (string.IsNullOrWhiteSpace(currentSignature))
            return false;

        string actual = currentSignature.Trim();
        foreach (string raw in triggerValue.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
        {
            string item = raw.Trim();
            if (item == "*" || string.Equals(item, actual, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static string? TryGetForegroundProcessNameFast()
    {
        IntPtr hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero)
            return null;
        _ = GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == 0 || pid == (uint)Environment.ProcessId)
            return null;

        IntPtr hProc = OpenProcess(0x1000, false, pid);
        if (hProc == IntPtr.Zero)
            return null;
        try
        {
            var sb = new StringBuilder(512);
            int cap = sb.Capacity;
            if (!QueryFullProcessImageName(hProc, 0, sb, ref cap) || cap <= 0)
                return null;
            return System.IO.Path.GetFileNameWithoutExtension(sb.ToString());
        }
        catch
        {
            return null;
        }
        finally
        {
            CloseHandle(hProc);
        }
    }

    internal static void EnsureTriggersStarted(Dispatcher dispatcher)
    {
        if (dispatcher == null)
            return;

        lock (TriggerLock)
        {
            if (_triggersStarted)
                return;
            _triggersStarted = true;

            _scheduleTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
            {
                Interval = TimeSpan.FromSeconds(20)
            };
            _scheduleTimer.Tick += (_, _) => CheckScheduledTriggers();
            _scheduleTimer.Start();

            _appCategoryTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
            {
                Interval = TimeSpan.FromSeconds(3)
            };
            _appCategoryTimer.Tick += (_, _) => CheckForegroundCategoryTrigger();
            _appCategoryTimer.Start();

            MonitorTopologyV380.TopologyChanged += OnMonitorTopologyChanged;
        }
    }

    private static void CheckScheduledTriggers()
    {
        try
        {
            var now = DateTime.Now;
            var store = LoadStore();
            foreach (var rule in store.Rules)
            {
                if (!rule.Enabled || !string.Equals(rule.TriggerType, "Schedule", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!MatchesScheduleSlot(rule.TriggerValue, now))
                    continue;

                string slotKey = $"{rule.Id:N}|{now:yyyy-MM-dd HH:mm}";
                lock (TriggerLock)
                {
                    if (FiredScheduleSlots.Count > 200)
                        FiredScheduleSlots.Clear();
                    if (!FiredScheduleSlots.Add(slotKey))
                        continue;
                }
                _ = ExecuteAsync(rule);
            }
        }
        catch
        {
        }
    }

    private static void CheckForegroundCategoryTrigger()
    {
        try
        {
            string? proc = TryGetForegroundProcessNameFast();
            if (string.IsNullOrEmpty(proc))
                return;

            string cat = ClassifyAppExtended(proc);
            if (string.Equals(cat, _lastObservedAppCategory, StringComparison.OrdinalIgnoreCase))
                return;
            _lastObservedAppCategory = cat;

            var store = LoadStore();
            var utcNow = DateTime.UtcNow;
            foreach (var rule in store.Rules)
            {
                if (!rule.Enabled || !string.Equals(rule.TriggerType, "AppCategory", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!MatchesAppCategory(rule.TriggerValue, cat))
                    continue;

                lock (TriggerLock)
                {
                    if (LastRuleTriggerUtc.TryGetValue(rule.Id, out var prev) && (utcNow - prev).TotalSeconds < 60)
                        continue;
                    LastRuleTriggerUtc[rule.Id] = utcNow;
                }
                _ = ExecuteAsync(rule);
            }
        }
        catch
        {
        }
    }

    private static void OnMonitorTopologyChanged(string signature)
    {
        try
        {
            var store = LoadStore();
            var utcNow = DateTime.UtcNow;
            foreach (var rule in store.Rules)
            {
                if (!rule.Enabled || !string.Equals(rule.TriggerType, "MonitorTopology", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!MatchesTopologySignature(rule.TriggerValue, signature))
                    continue;

                lock (TriggerLock)
                {
                    if (LastRuleTriggerUtc.TryGetValue(rule.Id, out var prev) && (utcNow - prev).TotalSeconds < 10)
                        continue;
                    LastRuleTriggerUtc[rule.Id] = utcNow;
                }
                _ = ExecuteAsync(rule);
            }
        }
        catch
        {
        }
    }

    internal static (string Placeholder, string Help) GetTriggerHint(string? triggerType) => (triggerType ?? "") switch
    {
        "AppCategory" => ("e.g. Coding, Accounting, Meetings, Design, Excel", "Runs when foreground app enters category: Coding, Accounting, Meetings, Design, Excel, Browser, Documents, Files, Media, or *"),
        "MonitorTopology" => ("Monitor signature or * for any monitor change", "Runs when monitors connect/disconnect. Enter exact signature or * for any display change"),
        "Schedule" => ("24h HH:mm (e.g. 09:30 or 09:30,14:00)", "Runs once daily at each listed local 24h HH:mm time (checked every 20s)"),
        _ => ("Not needed for Manual trigger", "Manual routines run via 'Run Now' or the Alt+Space Command Bar")
    };

    internal static (string Placeholder, string Help, bool SupportsBrowse) GetActionHint(string? kind) => (kind ?? "") switch
    {
        "ApplyWindowLayout" => ("Saved window layout name", "Enter a saved Window Power layout name (or click Pick/Browse to choose one)", true),
        "StartFocusTimer" => ("Minutes or Minutes|Label (e.g. 25|Deep Work)", "Enter 1–240 minutes, optionally '|Session Label' (e.g. 50|Closing Books)", false),
        "SwitchDeskTouchProfile" => ("DeskTouch profile name", "Enter DeskTouch profile name (1–40 safe chars, e.g. Work or Travel)", false),
        "SwitchThemeMode" => ("Light, Dark, or System", "Enter Light, Dark, or System", false),
        "OpenAppOrUrl" => ("https://... or full path to .exe / file", "Enter an http(s) URL or an existing file/.exe path (or click Pick/Browse)", true),
        "CopySnippet" => ("Text to copy to clipboard", "Enter exact text that this step copies to clipboard", false),
        _ => ("Target value", "Enter target parameter for this action", false)
    };

    private static void OpenTargetPicker(
        string actionKind,
        WpfTextBox targetBox,
        FrameworkElement anchorControl,
        TextBlock statusText)
    {
        if (string.Equals(actionKind, "OpenAppOrUrl", StringComparison.Ordinal))
        {
            var dlg = new Win32OpenFileDialog
            {
                Title = "Select application or file to open",
                Filter = "Applications & Files|*.exe;*.lnk;*.xlsx;*.pdf;*.docx;*.txt|All Files|*.*",
                CheckFileExists = true
            };
            var ownerWin = Window.GetWindow(anchorControl);
            if (ownerWin != null ? dlg.ShowDialog(ownerWin) == true : dlg.ShowDialog() == true)
            {
                targetBox.Text = dlg.FileName;
                statusText.Text = "Selected file/app: " + System.IO.Path.GetFileName(dlg.FileName);
            }
            return;
        }

        if (string.Equals(actionKind, "ApplyWindowLayout", StringComparison.Ordinal))
        {
            var profiles = MonitorTopologyV380.LoadSavedLayoutProfiles();
            if (profiles.Count == 0)
            {
                statusText.Text = "No saved Window Layouts found yet. Save one in Window Power Studio first.";
                return;
            }
            var cm = new ContextMenu();
            foreach (var prof in profiles)
            {
                string profName = prof.Name;
                var mi = new MenuItem { Header = profName };
                mi.Click += (_, _) =>
                {
                    targetBox.Text = profName;
                    statusText.Text = $"Selected layout '{profName}'.";
                };
                cm.Items.Add(mi);
            }
            cm.PlacementTarget = anchorControl;
            cm.IsOpen = true;
        }
    }

    internal static string ClassifyAppExtended(string? processName)
    {
        string n = (processName ?? "").Trim().ToLowerInvariant();
        if (n.EndsWith(".exe", StringComparison.Ordinal))
            n = n[..^4];

        return n switch
        {
            "code" or "devenv" or "studio64" or "rider64" or "wt" or "powershell" or "pwsh" or "cmd" => "Coding",
            "tally" or "wintax" or "wintds" => "Accounting",
            "ms-teams" or "teams" or "zoom" or "webex" => "Meetings",
            "figma" or "photoshop" or "illustrator" or "blender" => "Design",
            _ => DeskSpaceContextSuggestionsV237.Classify(n)
        };
    }

    internal static bool IsActionSafe(RoutineActionV380 action, out string reason)
    {
        if (action == null)
        {
            reason = "Action is null.";
            return false;
        }

        string kind = (action.Kind ?? "").Trim();
        string target = (action.Target ?? "").Trim();

        switch (kind)
        {
            case "ApplyWindowLayout":
                if (!DeskSpaceWindowLayoutsV179.ValidName(target))
                {
                    reason = "Window layout name must be 1–40 safe characters.";
                    return false;
                }
                reason = "Apply saved window layout profile.";
                return true;

            case "StartFocusTimer":
                if (!TryParseFocusTarget(target, action.Label, out int mins, out _))
                {
                    reason = "Focus timer duration must be 1–240 minutes (e.g. '25' or '25|Deep Work').";
                    return false;
                }
                reason = $"Start {mins}-minute focus session.";
                return true;

            case "SwitchDeskTouchProfile":
                if (target.Length is < 1 or > 40 ||
                    !target.All(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_'))
                {
                    reason = "DeskTouch profile name must be 1–40 letters, digits, spaces, '-' or '_'.";
                    return false;
                }
                reason = $"Switch DeskTouch profile to '{target}'.";
                return true;

            case "SwitchThemeMode":
                if (!TryNormalizeThemeMode(target, out string canonical))
                {
                    reason = "Theme mode must be 'Light', 'Dark', or 'System'.";
                    return false;
                }
                reason = $"Switch DeskSpace theme mode to '{canonical}'.";
                return true;

            case "OpenAppOrUrl":
                return ValidateOpenAppOrUrl(target, out reason);

            case "CopySnippet":
                if (string.IsNullOrEmpty(action.Target) || action.Target.Length > 65536)
                {
                    reason = "Snippet text must be non-empty and at most 65,536 characters.";
                    return false;
                }
                reason = "Copy snippet text to clipboard.";
                return true;

            default:
                reason = $"Unsupported action kind '{kind}'.";
                return false;
        }
    }

    private static readonly HashSet<string> DangerousShellExes = new(StringComparer.OrdinalIgnoreCase)
    {
        "powershell.exe", "pwsh.exe", "cmd.exe", "wscript.exe", "cscript.exe",
        "mshta.exe", "reg.exe", "regsvr32.exe", "rundll32.exe"
    };

    private static bool ValidateOpenAppOrUrl(string target, out string reason)
    {
        if (string.IsNullOrWhiteSpace(target) || target.Any(char.IsControl))
        {
            reason = "Target path or URL is empty or contains invalid characters.";
            return false;
        }

        string fileName = "";
        try { fileName = System.IO.Path.GetFileName(target); } catch { }
        if (!string.IsNullOrEmpty(fileName) && DangerousShellExes.Contains(fileName))
        {
            reason = $"Shell runner '{fileName}' cannot be launched automatically from a routine.";
            return false;
        }

        string rawExt = "";
        try { rawExt = System.IO.Path.GetExtension(target); } catch { }
        if (!string.IsNullOrEmpty(rawExt) && DangerousScriptExtensions.Contains(rawExt))
        {
            reason = $"Executable script/installer extension '{rawExt}' is blocked.";
            return false;
        }

        if (System.IO.Path.IsPathFullyQualified(target))
        {
            string mode = (rawExt.Equals(".exe", StringComparison.OrdinalIgnoreCase) ||
                           rawExt.Equals(".lnk", StringComparison.OrdinalIgnoreCase))
                ? "Open application"
                : "Open file";

            if (!DeskSpaceDueShelfV74.IsAllowedAction(mode, target))
            {
                reason = "Target file or application does not exist or failed DeskSpace safety validation.";
                return false;
            }

            reason = $"Open verified {mode.ToLowerInvariant()}: {System.IO.Path.GetFileName(target)}.";
            return true;
        }

        if ((target.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
             target.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) &&
            DeskSpaceDueShelfV74.IsAllowedAction("Open URL", target))
        {
            reason = $"Open verified HTTP(S) URL: {target}.";
            return true;
        }

        reason = "OpenAppOrUrl requires an http(s) URL or an existing fully-qualified safe file/.exe path.";
        return false;
    }

    internal static string BuildDryRunSummary(RoutineRuleV380 rule)
    {
        if (rule == null)
            return "Invalid routine (null).";

        var sb = new StringBuilder();
        sb.AppendLine($"Routine: {rule.Name}");
        sb.AppendLine($"Status: {(rule.Enabled ? "Enabled" : "Disabled")}  |  Trigger: {rule.TriggerType} ({rule.TriggerValue})");
        sb.AppendLine(new string('-', 56));

        if (rule.Actions == null || rule.Actions.Count == 0)
        {
            sb.AppendLine("No actions defined (zero side effects).");
            return sb.ToString();
        }

        int invalidCount = 0;
        for (int i = 0; i < rule.Actions.Count; i++)
        {
            var act = rule.Actions[i];
            bool safe = IsActionSafe(act, out string reason);
            if (!safe)
                invalidCount++;
            string tag = safe ? "[OK]" : "[WARNING - BLOCKED]";
            string labelPart = string.IsNullOrWhiteSpace(act?.Label) ? "" : $" ({act.Label})";
            sb.AppendLine($"{i + 1}. {tag} {act?.Kind}{labelPart}: {reason}");
        }

        sb.AppendLine(new string('-', 56));
        sb.Append(invalidCount == 0
            ? $"Dry-run passed: {rule.Actions.Count} validated step(s). Nothing was executed."
            : $"Dry-run warning: {invalidCount} invalid step(s) will block execution until fixed.");
        return sb.ToString();
    }

    internal static async Task<string> ExecuteAsync(RoutineRuleV380 rule, bool forceEvenIfDisabled = false)
    {
        if (rule == null)
            throw new ArgumentNullException(nameof(rule));

        if (!rule.Enabled && !forceEvenIfDisabled)
            return $"Skipped '{rule.Name}': routine is disabled.";

        var actions = rule.Actions ?? new List<RoutineActionV380>();
        if (actions.Count == 0)
        {
            string emptyMsg = $"Routine '{rule.Name}' has no actions.";
            AppendHistory(new RoutineHistoryEntryV380(Guid.NewGuid(), rule.Id, rule.Name, DateTime.UtcNow, true, emptyMsg));
            return emptyMsg;
        }

        // Validate every step before running any step.
        for (int i = 0; i < actions.Count; i++)
        {
            if (!IsActionSafe(actions[i], out string invalidReason))
            {
                string blockedMsg = $"Aborted '{rule.Name}' at step {i + 1}: {invalidReason}";
                AppendHistory(new RoutineHistoryEntryV380(Guid.NewGuid(), rule.Id, rule.Name, DateTime.UtcNow, false, blockedMsg));
                return blockedMsg;
            }
        }

        var stepLogs = new List<string>(actions.Count);
        bool allSucceeded = true;

        foreach (var act in actions)
        {
            try
            {
                string stepResult = await ExecuteSingleActionAsync(act).ConfigureAwait(false);
                stepLogs.Add(stepResult);
            }
            catch (Exception ex)
            {
                allSucceeded = false;
                stepLogs.Add($"{act.Kind} failed: {ex.Message}");
            }
        }

        string summary = string.Join("; ", stepLogs);
        AppendHistory(new RoutineHistoryEntryV380(Guid.NewGuid(), rule.Id, rule.Name, DateTime.UtcNow, allSucceeded, summary));
        return summary;
    }

    private static async Task<string> ExecuteSingleActionAsync(RoutineActionV380 act)
    {
        string kind = act.Kind.Trim();
        string target = (act.Target ?? "").Trim();

        switch (kind)
        {
            case "StartFocusTimer":
            {
                TryParseFocusTarget(target, act.Label, out int mins, out string label);
                await RunOnUiOrDirectAsync(() => DeskSpaceFocusRingV380.StartFocus(mins, label)).ConfigureAwait(false);
                return $"Started focus timer ({mins} min: {label})";
            }

            case "ApplyWindowLayout":
            {
                var profile = MonitorTopologyV380.LoadSavedLayoutProfiles()
                    .FirstOrDefault(p => string.Equals(p.Name, target, StringComparison.OrdinalIgnoreCase));
                if (profile == null)
                    return $"Layout '{target}' not found";
                var (restored, skipped) = DeskSpaceWindowLayoutsV179.Restore(profile);
                return $"Layout '{profile.Name}': restored {restored}, skipped {skipped}";
            }

            case "SwitchDeskTouchProfile":
            {
                DeskSpaceDeskTouchBridgeV378.SwitchProfileAsync(target);
                return $"Switched DeskTouch profile to '{target}'";
            }

            case "SwitchThemeMode":
            {
                TryNormalizeThemeMode(target, out string mode);
                var current = DeskSpaceAppearanceV148.Load();
                current.Mode = mode;
                DeskSpaceAppearanceV148.Save(current);
                await RunOnUiOrDirectAsync(() => DeskSpaceFluentBackdropV380.ReapplyLiveTheme()).ConfigureAwait(false);
                return $"Theme mode set to '{mode}'";
            }

            case "OpenAppOrUrl":
            {
                string launchTarget = target;
                if (!System.IO.Path.IsPathFullyQualified(target) &&
                    DeskSpaceReminderBrowserV80.TryUrl(target, out string normalizedUrl))
                {
                    launchTarget = normalizedUrl;
                }
                Process.Start(new ProcessStartInfo(launchTarget) { UseShellExecute = true });
                return $"Launched '{launchTarget}'";
            }

            case "CopySnippet":
            {
                string text = act.Target ?? "";
                await RunOnUiOrDirectAsync(() =>
                {
                    if (Application.Current != null || Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
                        System.Windows.Clipboard.SetText(text);
                }).ConfigureAwait(false);
                return $"Copied snippet ({text.Length} chars)";
            }

            default:
                throw new InvalidOperationException($"Unsupported action kind '{kind}'.");
        }
    }

    private static Task RunOnUiOrDirectAsync(Action action)
    {
        var app = Application.Current;
        if (app != null && !app.Dispatcher.CheckAccess())
            return app.Dispatcher.InvokeAsync(action).Task;
        action();
        return Task.CompletedTask;
    }

    private static bool TryParseFocusTarget(string target, string? fallbackLabel, out int minutes, out string label)
    {
        minutes = 25;
        label = string.IsNullOrWhiteSpace(fallbackLabel) ? "Focus Session" : fallbackLabel.Trim();
        if (string.IsNullOrWhiteSpace(target))
            return false;

        string[] parts = target.Split('|', 2);
        if (!int.TryParse(parts[0].Trim(), out minutes) || minutes < 1 || minutes > 240)
            return false;

        if (parts.Length > 1 && !string.IsNullOrWhiteSpace(parts[1]))
            label = parts[1].Trim();
        return true;
    }

    private static bool TryNormalizeThemeMode(string target, out string canonical)
    {
        canonical = "";
        switch ((target ?? "").Trim().ToLowerInvariant())
        {
            case "light":
                canonical = "Light";
                return true;
            case "dark":
                canonical = "Dark";
                return true;
            case "system":
                canonical = "System";
                return true;
            default:
                return false;
        }
    }

    internal static AutomationStoreV380 LoadStore(string? storagePath = null)
    {
        string path = storagePath ?? DefaultRoutinesPath;
        lock (StoreLock)
        {
            try
            {
                if (!File.Exists(path))
                    return new AutomationStoreV380();
                var info = new FileInfo(path);
                if (info.Length > 2 * 1024 * 1024)
                    return new AutomationStoreV380();
                var data = JsonSerializer.Deserialize<AutomationStoreV380>(
                    File.ReadAllText(path, Encoding.UTF8),
                    JsonOptions);
                if (data == null)
                    return new AutomationStoreV380();
                data.Rules ??= new List<RoutineRuleV380>();
                data.Pins ??= new List<AppProfilePinV380>();
                return data;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                return new AutomationStoreV380();
            }
        }
    }

    internal static void SaveStore(AutomationStoreV380 store, string? storagePath = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        string path = storagePath ?? DefaultRoutinesPath;
        string? dir = System.IO.Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);

        lock (StoreLock)
        {
            string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(tmp, JsonSerializer.Serialize(store, JsonOptions), new UTF8Encoding(false));
                File.Move(tmp, path, true);
            }
            finally
            {
                try
                {
                    if (File.Exists(tmp))
                        File.Delete(tmp);
                }
                catch (IOException) { }
            }
        }
    }

    internal static IReadOnlyList<RoutineHistoryEntryV380> LoadHistory(string? historyPath = null)
    {
        string path = historyPath ?? DefaultHistoryPath;
        lock (StoreLock)
        {
            try
            {
                if (!File.Exists(path))
                    return Array.Empty<RoutineHistoryEntryV380>();
                var list = JsonSerializer.Deserialize<List<RoutineHistoryEntryV380>>(
                    File.ReadAllText(path, Encoding.UTF8),
                    JsonOptions);
                return list?.Where(x => x != null).Take(MaxHistoryEntries).ToList()
                    ?? new List<RoutineHistoryEntryV380>();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                return Array.Empty<RoutineHistoryEntryV380>();
            }
        }
    }

    internal static void AppendHistory(RoutineHistoryEntryV380 entry, string? historyPath = null)
    {
        ArgumentNullException.ThrowIfNull(entry);
        string path = historyPath ?? DefaultHistoryPath;
        string? dir = System.IO.Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);

        lock (StoreLock)
        {
            var items = LoadHistory(path).ToList();
            items.Insert(0, entry);
            if (items.Count > MaxHistoryEntries)
                items = items.Take(MaxHistoryEntries).ToList();

            string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(tmp, JsonSerializer.Serialize(items, JsonOptions), new UTF8Encoding(false));
                File.Move(tmp, path, true);
            }
            finally
            {
                try
                {
                    if (File.Exists(tmp))
                        File.Delete(tmp);
                }
                catch (IOException) { }
            }
        }
    }

    internal static void Show(Window? owner)
    {
        var p = DeskSpaceDesignV283.Current;
        var win = DeskSpaceFluentBackdropV380.CreateModernWindow(
            "DeskSpace · Automation Pro & App Pins",
            960,
            660,
            owner,
            transient: false);
        win.MinWidth = 760;
        win.MinHeight = 520;

        var store = LoadStore();

        var tabs = new TabControl
        {
            Margin = new Thickness(14),
            Background = DeskSpaceDesignV283.Solid(p.Surface),
            BorderBrush = DeskSpaceDesignV283.Solid(p.Border),
            Foreground = DeskSpaceDesignV283.Solid(p.Text),
            ItemContainerStyle = DeskSpaceExcelProV380.BuildTabItemStyle(p)
        };

        var logList = new System.Windows.Controls.ListBox { Margin = new Thickness(0, 0, 0, 8) };
        DeskSpaceDesignV283.Selection(logList, p);

        void RefreshLogs()
        {
            logList.Items.Clear();
            foreach (var h in LoadHistory())
            {
                string icon = h.Success ? "OK" : "ERR";
                logList.Items.Add($"[{icon}] {h.TimestampUtc.ToLocalTime():g}  ·  {h.RuleName}  —  {h.Summary}");
            }
        }

        tabs.Items.Add(BuildRoutinesTab(p, store, RefreshLogs));
        tabs.Items.Add(BuildPinsTab(p, store, RefreshLogs));
        tabs.Items.Add(BuildHistoryTab(p, logList, RefreshLogs));

        RefreshLogs();
        win.Content = tabs;
        win.Show();
        win.Activate();
    }

    private static TabItem BuildRoutinesTab(
        DeskSpaceDesignV283.Palette p,
        AutomationStoreV380 store,
        Action refreshLogs)
    {
        var tab = new TabItem { Header = "Routines" };
        var root = new DockPanel { Margin = new Thickness(10) };

        var status = new TextBlock
        {
            Text = "Build multi-step safe routines. Use Dry-Run to verify all steps before executing.",
            Foreground = DeskSpaceDesignV283.Solid(p.Muted),
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 8, 0, 0)
        };
        DockPanel.SetDock(status, Dock.Bottom);
        root.Children.Add(status);

        var rulesList = new System.Windows.Controls.ListBox { Width = 260, Margin = new Thickness(0, 0, 12, 0) };
        DeskSpaceDesignV283.Selection(rulesList, p);
        DockPanel.SetDock(rulesList, Dock.Left);
        root.Children.Add(rulesList);

        var nameBox = new WpfTextBox();
        DeskSpaceDesignV283.Input(nameBox, p);
        DeskSpaceFluentBackdropV380.AttachPlaceholder(nameBox, "e.g. Morning Accounting Setup");
        var enabledCheck = new WpfCheckBox { Content = "Enabled", IsChecked = true, Foreground = DeskSpaceDesignV283.Solid(p.Text), Margin = new Thickness(0, 2, 0, 8) };
        var triggerTypeCombo = new WpfComboBox { ItemsSource = SupportedTriggerTypes, SelectedIndex = 0, Width = 170, Margin = new Thickness(0, 0, 8, 0) };
        var triggerValBox = new WpfTextBox { MinWidth = 260 };
        DeskSpaceDesignV283.Input(triggerValBox, p);

        var triggerHelp = new TextBlock
        {
            Foreground = DeskSpaceDesignV283.Solid(p.Muted),
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 10)
        };

        void SyncTriggerUi()
        {
            string trig = triggerTypeCombo.SelectedItem as string ?? "Manual";
            var (ph, help) = GetTriggerHint(trig);
            DeskSpaceFluentBackdropV380.AttachPlaceholder(triggerValBox, ph);
            triggerValBox.IsEnabled = !string.Equals(trig, "Manual", StringComparison.Ordinal);
            triggerHelp.Text = help;
        }
        triggerTypeCombo.SelectionChanged += (_, _) => SyncTriggerUi();
        SyncTriggerUi();

        var actionKindCombo = new WpfComboBox { ItemsSource = SupportedActionKinds, SelectedIndex = 0, Width = 190, Margin = new Thickness(0, 0, 8, 0) };
        var actionTargetBox = new WpfTextBox { MinWidth = 240, Margin = new Thickness(0, 0, 8, 0) };
        DeskSpaceDesignV283.Input(actionTargetBox, p);
        var actionLabelBox = new WpfTextBox { MinWidth = 150, Margin = new Thickness(0, 0, 8, 0) };
        DeskSpaceDesignV283.Input(actionLabelBox, p);
        DeskSpaceFluentBackdropV380.AttachPlaceholder(actionLabelBox, "Optional friendly label");

        var actionHelp = new TextBlock
        {
            Foreground = DeskSpaceDesignV283.Solid(p.Muted),
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 2, 0, 6)
        };

        System.Windows.Controls.Button? browseTargetBtn = null;
        void SyncActionUi()
        {
            string kind = actionKindCombo.SelectedItem as string ?? "ApplyWindowLayout";
            var (ph, help, canBrowse) = GetActionHint(kind);
            DeskSpaceFluentBackdropV380.AttachPlaceholder(actionTargetBox, ph);
            actionHelp.Text = help;
            if (browseTargetBtn != null)
            {
                browseTargetBtn.IsEnabled = canBrowse;
                browseTargetBtn.Content = string.Equals(kind, "ApplyWindowLayout", StringComparison.Ordinal) ? "Pick Layout…" : "Browse…";
            }
        }

        var stepsList = new System.Windows.Controls.ListBox { Height = 120, Margin = new Thickness(0, 0, 0, 8) };
        DeskSpaceDesignV283.Selection(stepsList, p);

        var dryRunBox = new WpfTextBox
        {
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            Height = 120,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            FontFamily = new System.Windows.Media.FontFamily("Consolas, Segoe UI")
        };
        DeskSpaceDesignV283.Input(dryRunBox, p);

        var draftActions = new List<RoutineActionV380>();
        Guid? editingId = null;

        void RefreshRulesList()
        {
            rulesList.Items.Clear();
            foreach (var r in store.Rules)
                rulesList.Items.Add($"{(r.Enabled ? "●" : "○")} {r.Name} ({r.Actions.Count})");
        }

        void RefreshDraftSteps()
        {
            stepsList.Items.Clear();
            foreach (var a in draftActions)
                stepsList.Items.Add($"{a.Kind}  →  {a.Target}" + (string.IsNullOrWhiteSpace(a.Label) ? "" : $" [{a.Label}]"));
        }

        RoutineRuleV380 BuildDraftRule() => new(
            editingId ?? Guid.NewGuid(),
            string.IsNullOrWhiteSpace(nameBox.Text) ? "Untitled Routine" : nameBox.Text.Trim(),
            enabledCheck.IsChecked == true,
            triggerTypeCombo.SelectedItem as string ?? "Manual",
            triggerValBox.Text.Trim(),
            draftActions.ToList());

        rulesList.SelectionChanged += (_, _) =>
        {
            int idx = rulesList.SelectedIndex;
            if (idx < 0 || idx >= store.Rules.Count)
                return;
            var r = store.Rules[idx];
            editingId = r.Id;
            nameBox.Text = r.Name;
            enabledCheck.IsChecked = r.Enabled;
            triggerTypeCombo.SelectedItem = r.TriggerType;
            triggerValBox.Text = r.TriggerValue;
            draftActions.Clear();
            if (r.Actions != null)
                draftActions.AddRange(r.Actions);
            RefreshDraftSteps();
            dryRunBox.Text = BuildDryRunSummary(r);
            SyncTriggerUi();
        };

        var editor = new StackPanel();
        editor.Children.Add(DeskSpaceFluentBackdropV380.CreateSectionHeader("Routine Editor", p));
        editor.Children.Add(DeskSpaceFluentBackdropV380.CreateLabeledField("Routine Name", nameBox, p, 6));
        editor.Children.Add(enabledCheck);

        var trigRow = new WrapPanel { Orientation = WpfOrientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
        trigRow.Children.Add(DeskSpaceFluentBackdropV380.CreateLabeledField("Trigger", triggerTypeCombo, p, 2));
        trigRow.Children.Add(DeskSpaceFluentBackdropV380.CreateLabeledField("Trigger Value", triggerValBox, p, 2));
        editor.Children.Add(trigRow);
        editor.Children.Add(triggerHelp);

        editor.Children.Add(DeskSpaceFluentBackdropV380.CreateSectionHeader("Add Action Step", p));
        var actFields = new WrapPanel { Orientation = WpfOrientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
        actFields.Children.Add(DeskSpaceFluentBackdropV380.CreateLabeledField("Action", actionKindCombo, p, 2));
        actFields.Children.Add(DeskSpaceFluentBackdropV380.CreateLabeledField("Target (Required)", actionTargetBox, p, 2));
        actFields.Children.Add(DeskSpaceFluentBackdropV380.CreateLabeledField("Label (Optional)", actionLabelBox, p, 2));
        editor.Children.Add(actFields);

        browseTargetBtn = DeskSpaceFluentBackdropV380.CreatePillButton("Pick Layout…", () =>
            OpenTargetPicker(actionKindCombo.SelectedItem as string ?? "", actionTargetBox, browseTargetBtn!, status),
            false, "Browse file/app or pick saved window layout");
        browseTargetBtn.Margin = new Thickness(0, 0, 6, 0);
        actionKindCombo.SelectionChanged += (_, _) => SyncActionUi();
        SyncActionUi();

        var actBtns = new WrapPanel { Orientation = WpfOrientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
        var addStepBtn = DeskSpaceFluentBackdropV380.CreatePillButton("Add Step", () =>
        {
            var act = new RoutineActionV380(
                actionKindCombo.SelectedItem as string ?? "CopySnippet",
                actionTargetBox.Text,
                actionLabelBox.Text.Trim());
            if (!IsActionSafe(act, out string reason))
            {
                status.Text = "Blocked unsafe step: " + reason;
                return;
            }
            draftActions.Add(act);
            RefreshDraftSteps();
            status.Text = "Added validated step: " + reason;
        }, false, "Validate and append action step");
        addStepBtn.Margin = new Thickness(0, 0, 6, 0);

        var remStepBtn = DeskSpaceFluentBackdropV380.CreatePillButton("Remove Step", () =>
        {
            int idx = stepsList.SelectedIndex;
            if (idx >= 0 && idx < draftActions.Count)
            {
                draftActions.RemoveAt(idx);
                RefreshDraftSteps();
            }
        }, false, "Remove selected step");

        actBtns.Children.Add(browseTargetBtn);
        actBtns.Children.Add(addStepBtn);
        actBtns.Children.Add(remStepBtn);
        editor.Children.Add(actBtns);
        editor.Children.Add(actionHelp);
        editor.Children.Add(stepsList);

        var ruleBtns = new WrapPanel { Orientation = WpfOrientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        var newBtn = DeskSpaceFluentBackdropV380.CreatePillButton("New", () =>
        {
            editingId = null;
            nameBox.Text = "New Routine";
            enabledCheck.IsChecked = true;
            triggerValBox.Text = "";
            draftActions.Clear();
            RefreshDraftSteps();
            dryRunBox.Text = "";
        }, false, "Start a new routine");
        newBtn.Margin = new Thickness(0, 0, 6, 4);

        var saveBtn = DeskSpaceFluentBackdropV380.CreatePillButton("Save Routine", () =>
        {
            var rule = BuildDraftRule();
            int existingIdx = store.Rules.FindIndex(x => x.Id == rule.Id);
            if (existingIdx >= 0)
                store.Rules[existingIdx] = rule;
            else
                store.Rules.Add(rule);
            editingId = rule.Id;
            SaveStore(store);
            RefreshRulesList();
            status.Text = $"Saved routine '{rule.Name}'.";
        }, false, "Persist routine to routines-v380.json");
        saveBtn.Margin = new Thickness(0, 0, 6, 4);

        var dryBtn = DeskSpaceFluentBackdropV380.CreatePillButton("Preview Dry-Run", () =>
        {
            var rule = BuildDraftRule();
            dryRunBox.Text = BuildDryRunSummary(rule);
            status.Text = "Dry-run preview updated (zero side effects).";
        }, false, "Inspect all steps without executing anything");
        dryBtn.Margin = new Thickness(0, 0, 6, 4);

        var runNowBtn = DeskSpaceFluentBackdropV380.CreatePillButton("Run Now", async () =>
        {
            var rule = BuildDraftRule();
            dryRunBox.Text = BuildDryRunSummary(rule);
            string result = await ExecuteAsync(rule, forceEvenIfDisabled: true);
            status.Text = "Execution: " + result;
            refreshLogs();
        }, true, "Validate and execute routine now");
        runNowBtn.Margin = new Thickness(0, 0, 6, 4);

        var delBtn = DeskSpaceFluentBackdropV380.CreatePillButton("Delete", () =>
        {
            int idx = rulesList.SelectedIndex;
            if (idx < 0 || idx >= store.Rules.Count)
                return;
            store.Rules.RemoveAt(idx);
            SaveStore(store);
            editingId = null;
            RefreshRulesList();
            status.Text = "Deleted routine.";
        }, false, "Delete selected routine");
        delBtn.Margin = new Thickness(0, 0, 6, 4);

        ruleBtns.Children.Add(newBtn);
        ruleBtns.Children.Add(saveBtn);
        ruleBtns.Children.Add(dryBtn);
        ruleBtns.Children.Add(runNowBtn);
        ruleBtns.Children.Add(delBtn);

        editor.Children.Add(ruleBtns);
        editor.Children.Add(DeskSpaceFluentBackdropV380.CreateSectionHeader("Dry-Run Summary", p));
        editor.Children.Add(dryRunBox);

        RefreshRulesList();
        root.Children.Add(new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = DeskSpaceFluentBackdropV380.CreateCard(editor, p)
        });

        tab.Content = root;
        return tab;
    }

    private static TabItem BuildPinsTab(
        DeskSpaceDesignV283.Palette p,
        AutomationStoreV380 store,
        Action refreshLogs)
    {
        var tab = new TabItem { Header = "Per-App Quick Pins" };
        var stack = new StackPanel { Margin = new Thickness(12) };

        string[] categories = { "Coding", "Accounting", "Meetings", "Design", "Excel", "Documents", "Browser", "Files", "Media", "Other" };
        var catCombo = new WpfComboBox { ItemsSource = categories, SelectedIndex = 0, Width = 140, Margin = new Thickness(0, 0, 8, 0) };
        var labelBox = new WpfTextBox { Width = 175, Margin = new Thickness(0, 0, 8, 0), ToolTip = "Button label" };
        DeskSpaceDesignV283.Input(labelBox, p);
        DeskSpaceFluentBackdropV380.AttachPlaceholder(labelBox, "e.g. Focus 25m");
        var kindCombo = new WpfComboBox { ItemsSource = SupportedActionKinds, SelectedIndex = 1, Width = 185, Margin = new Thickness(0, 0, 8, 0) };
        var targetBox = new WpfTextBox { MinWidth = 220, Text = "25", Margin = new Thickness(0, 0, 8, 0), ToolTip = "Target value" };
        DeskSpaceDesignV283.Input(targetBox, p);

        var pinsList = new System.Windows.Controls.ListBox { Height = 230, Margin = new Thickness(0, 8, 0, 8) };
        DeskSpaceDesignV283.Selection(pinsList, p);
        var status = new TextBlock { Foreground = DeskSpaceDesignV283.Solid(p.Muted), TextWrapping = TextWrapping.Wrap, Text = "Pin quick actions for Coding, Accounting, Meetings, Design, and other app categories." };

        System.Windows.Controls.Button? browsePinBtn = null;
        void SyncPinUi()
        {
            string kind = kindCombo.SelectedItem as string ?? "StartFocusTimer";
            var (ph, help, canBrowse) = GetActionHint(kind);
            DeskSpaceFluentBackdropV380.AttachPlaceholder(targetBox, ph);
            status.Text = help;
            if (browsePinBtn != null)
            {
                browsePinBtn.IsEnabled = canBrowse;
                browsePinBtn.Content = string.Equals(kind, "ApplyWindowLayout", StringComparison.Ordinal) ? "Pick Layout…" : "Browse…";
            }
        }

        void RefreshPins()
        {
            pinsList.Items.Clear();
            foreach (var pin in store.Pins)
                pinsList.Items.Add($"[{pin.AppCategory}] {pin.Label}  —  {pin.ActionKind}({pin.Target})");
        }

        var row = new WrapPanel { Orientation = WpfOrientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        row.Children.Add(DeskSpaceFluentBackdropV380.CreateLabeledField("App Category", catCombo, p, 4));
        row.Children.Add(DeskSpaceFluentBackdropV380.CreateLabeledField("Pin Label", labelBox, p, 4));
        row.Children.Add(DeskSpaceFluentBackdropV380.CreateLabeledField("Action", kindCombo, p, 4));
        row.Children.Add(DeskSpaceFluentBackdropV380.CreateLabeledField("Target (Required)", targetBox, p, 4));

        var btns = new WrapPanel { Orientation = WpfOrientation.Horizontal };
        browsePinBtn = DeskSpaceFluentBackdropV380.CreatePillButton("Browse…", () =>
            OpenTargetPicker(kindCombo.SelectedItem as string ?? "", targetBox, browsePinBtn!, status),
            false, "Browse file/app or pick saved window layout");
        browsePinBtn.Margin = new Thickness(0, 0, 8, 4);
        kindCombo.SelectionChanged += (_, _) => SyncPinUi();
        SyncPinUi();

        var addPinBtn = DeskSpaceFluentBackdropV380.CreatePillButton("Add Pin", () =>
        {
            string kind = kindCombo.SelectedItem as string ?? "CopySnippet";
            var action = new RoutineActionV380(kind, targetBox.Text, labelBox.Text);
            if (!IsActionSafe(action, out string reason))
            {
                status.Text = "Blocked unsafe pin: " + reason;
                return;
            }
            string cat = catCombo.SelectedItem as string ?? "Coding";
            string lbl = string.IsNullOrWhiteSpace(labelBox.Text) ? $"{cat} Action" : labelBox.Text.Trim();
            store.Pins.Add(new AppProfilePinV380(cat, lbl, kind, targetBox.Text.Trim()));
            SaveStore(store);
            RefreshPins();
            status.Text = $"Added pin '{lbl}' for {cat}.";
        }, true, "Validate and save quick pin");
        addPinBtn.Margin = new Thickness(0, 0, 8, 4);

        var runPinBtn = DeskSpaceFluentBackdropV380.CreatePillButton("Run Selected Pin", async () =>
        {
            int idx = pinsList.SelectedIndex;
            if (idx < 0 || idx >= store.Pins.Count)
                return;
            var pin = store.Pins[idx];
            var rule = new RoutineRuleV380(
                Guid.NewGuid(),
                $"Pin: {pin.Label}",
                true,
                "Manual",
                pin.AppCategory,
                new List<RoutineActionV380> { new(pin.ActionKind, pin.Target, pin.Label) });
            status.Text = await ExecuteAsync(rule, forceEvenIfDisabled: true);
            refreshLogs();
        }, false, "Execute selected quick pin");
        runPinBtn.Margin = new Thickness(0, 0, 8, 4);

        var removePinBtn = DeskSpaceFluentBackdropV380.CreatePillButton("Remove Selected", () =>
        {
            int idx = pinsList.SelectedIndex;
            if (idx < 0 || idx >= store.Pins.Count)
                return;
            store.Pins.RemoveAt(idx);
            SaveStore(store);
            RefreshPins();
            status.Text = "Removed quick pin.";
        }, false, "Delete selected quick pin");
        removePinBtn.Margin = new Thickness(0, 0, 8, 4);

        btns.Children.Add(addPinBtn);
        btns.Children.Add(browsePinBtn);
        btns.Children.Add(runPinBtn);
        btns.Children.Add(removePinBtn);

        stack.Children.Add(DeskSpaceFluentBackdropV380.CreateSectionHeader("Per-App Category Quick Pins", p));
        stack.Children.Add(row);
        stack.Children.Add(btns);
        stack.Children.Add(pinsList);
        stack.Children.Add(status);

        RefreshPins();
        tab.Content = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = DeskSpaceFluentBackdropV380.CreateCard(stack, p)
        };
        return tab;
    }

    private static TabItem BuildHistoryTab(
        DeskSpaceDesignV283.Palette p,
        System.Windows.Controls.ListBox logList,
        Action refreshLogs)
    {
        var tab = new TabItem { Header = "Execution Log" };
        var dock = new DockPanel { Margin = new Thickness(12) };

        var btnRow = new StackPanel { Orientation = WpfOrientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        var refreshBtn = DeskSpaceFluentBackdropV380.CreatePillButton("Refresh", refreshLogs, false, "Reload recent execution entries");
        btnRow.Children.Add(refreshBtn);
        DockPanel.SetDock(btnRow, Dock.Top);
        dock.Children.Add(btnRow);
        dock.Children.Add(DeskSpaceFluentBackdropV380.CreateCard(logList, p));

        tab.Content = dock;
        return tab;
    }
}
