using System.Text.Json;

namespace QuantumUpdater.Services;

/// <summary>
/// User preferences and last-run state for background update checking (49.2)
/// and background auto-updating (49.3). Pure C# (no WinUI types).
/// </summary>
public sealed record BackgroundMonitorSettings
{
    public const string ModeStartup = "startup";
    public const string ModeDaily = "daily";

    public bool DailyCheckEnabled { get; init; } = true;

    public bool AutoUpdateEnabled { get; init; } = false;

    public bool StartWithWindowsEnabled { get; init; } = true;

    public bool StartWithWindowsDefaultApplied { get; init; } = false;

    public string ScheduleMode { get; init; } = ModeDaily;

    public int DailyHour { get; init; } = 9;

    public int DailyMinute { get; init; } = 0;

    public DateTimeOffset? LastCheckUtc { get; init; }

    public int LastCheckCount { get; init; }

    public string? LastAutoUpdateSummary { get; init; }

    public BackgroundMonitorSettings Normalize()
    {
        var mode = string.Equals(ScheduleMode, ModeStartup, StringComparison.OrdinalIgnoreCase)
            ? ModeStartup
            : ModeDaily;

        return this with
        {
            ScheduleMode = mode,
            DailyHour = Math.Clamp(DailyHour, 0, 23),
            DailyMinute = Math.Clamp(DailyMinute, 0, 59),
            LastCheckCount = Math.Max(0, LastCheckCount),
        };
    }
}

/// <summary>
/// Loads and saves <see cref="BackgroundMonitorSettings"/> under %LOCALAPPDATA%\QuantumUpdater\background-settings.json
/// via <see cref="SafeLocalFile"/>. Never throws on file or JSON errors.
/// </summary>
public sealed class BackgroundMonitorSettingsStore
{
    public const string SettingsFileName = "background-settings.json";
    private const long MaxBytes = 64 * 1024;

    private static readonly string DefaultFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "QuantumUpdater");

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
    };

    private readonly string _folder;
    private readonly object _gate = new();

    public static BackgroundMonitorSettingsStore Default { get; } = new();

    public BackgroundMonitorSettingsStore()
        : this(DefaultFolder)
    {
    }

    public BackgroundMonitorSettingsStore(string folder)
    {
        _folder = folder ?? throw new ArgumentNullException(nameof(folder));
    }

    public event Action<BackgroundMonitorSettings>? Changed;

    public string Folder => _folder;

    public BackgroundMonitorSettings Load()
    {
        lock (_gate)
        {
            return LoadLocked();
        }
    }

    public bool Save(BackgroundMonitorSettings? settings)
    {
        if (settings is null)
        {
            return false;
        }

        var normalized = settings.Normalize();
        bool ok;
        lock (_gate)
        {
            ok = SaveLocked(normalized);
        }

        if (ok)
        {
            RaiseChanged(normalized);
        }

        return ok;
    }

    public BackgroundMonitorSettings Update(Func<BackgroundMonitorSettings, BackgroundMonitorSettings> updater)
    {
        ArgumentNullException.ThrowIfNull(updater);
        BackgroundMonitorSettings updated;
        bool saved;
        lock (_gate)
        {
            var current = LoadLocked();
            updated = updater(current).Normalize();
            saved = SaveLocked(updated);
        }

        if (saved)
        {
            RaiseChanged(updated);
        }

        return updated;
    }

    private BackgroundMonitorSettings LoadLocked()
    {
        try
        {
            string? text = SafeLocalFile.TryReadText(_folder, SettingsFileName, MaxBytes);
            if (string.IsNullOrWhiteSpace(text))
            {
                return new BackgroundMonitorSettings();
            }

            var parsed = JsonSerializer.Deserialize<BackgroundMonitorSettings>(text, JsonOptions);
            return (parsed ?? new BackgroundMonitorSettings()).Normalize();
        }
        catch
        {
            return new BackgroundMonitorSettings();
        }
    }

    private bool SaveLocked(BackgroundMonitorSettings normalized)
    {
        try
        {
            string json = JsonSerializer.Serialize(normalized, JsonOptions);
            return SafeLocalFile.TryWriteText(_folder, SettingsFileName, json);
        }
        catch
        {
            return false;
        }
    }

    private void RaiseChanged(BackgroundMonitorSettings settings)
    {
        try
        {
            Changed?.Invoke(settings);
        }
        catch
        {
            // Listener failures never break settings persistence.
        }
    }
}

/// <summary>Result of applying the one-time default Start with Windows configuration.</summary>
public sealed record DefaultStartupApplyResult(
    bool IsEnabled,
    bool AppliedNow,
    bool RequiresProgramFilesInstall,
    string? ErrorMessage);

/// <summary>
/// Ensures Start with Windows is turned ON by default on first run without overriding
/// a user who explicitly disables it later in Settings (pure C#, testable).
/// </summary>
public static class StartupDefaults
{
    public static DefaultStartupApplyResult EnsureDefaultStartWithWindows(
        StartWithWindowsService service,
        BackgroundMonitorSettingsStore store,
        string? executablePath = null)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(store);

        var settings = store.Load();
        bool currentlyEnabled = false;
        try
        {
            currentlyEnabled = service.IsEnabled();
        }
        catch
        {
            currentlyEnabled = false;
        }

        if (currentlyEnabled)
        {
            if (!settings.StartWithWindowsDefaultApplied || !settings.StartWithWindowsEnabled)
            {
                store.Update(s => s with
                {
                    StartWithWindowsEnabled = true,
                    StartWithWindowsDefaultApplied = true,
                });
            }

            return new DefaultStartupApplyResult(true, false, false, null);
        }

        if (!settings.StartWithWindowsEnabled || settings.StartWithWindowsDefaultApplied)
        {
            return new DefaultStartupApplyResult(false, false, false, null);
        }

        try
        {
            service.Enable(executablePath);
            store.Update(s => s with
            {
                StartWithWindowsEnabled = true,
                StartWithWindowsDefaultApplied = true,
            });
            return new DefaultStartupApplyResult(true, true, false, null);
        }
        catch (Exception ex)
        {
            bool needsProgramFiles = ex.Message.Contains("Program Files", StringComparison.OrdinalIgnoreCase);
            return new DefaultStartupApplyResult(false, false, needsProgramFiles, ex.Message);
        }
    }
}
