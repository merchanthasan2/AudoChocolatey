using QuantumUpdater.Models;

namespace QuantumUpdater.Services;

/// <summary>
/// Result of a manual or scheduled background update check run.
/// </summary>
public sealed record BackgroundRunResult(
    bool Ran,
    bool Succeeded,
    int PendingCount,
    int AutoUpdatedSucceeded,
    int AutoUpdatedFailed)
{
    public static BackgroundRunResult Skipped { get; } = new(false, false, 0, 0, 0);
}

/// <summary>
/// Coordinates daily/startup background update checks (49.2) and sequential background auto-updates (49.3).
/// Pure C# (no WinUI types) so all scheduling, progress, concurrency, and failure rules are unit-testable.
/// </summary>
public sealed class BackgroundUpdateScheduler : IDisposable
{
    private readonly BackgroundMonitorSettingsStore _settingsStore;
    private readonly Func<CancellationToken, Task<IReadOnlyList<UpgradeEntry>>> _refreshUpdates;
    private readonly Func<IReadOnlyList<UpgradeEntry>, Action<int, int, string>?, CancellationToken, Task<(int Succeeded, int Failed)>> _runSequentialUpdates;
    private readonly Func<DateTimeOffset> _now;
    private readonly SemaphoreSlim _runGate = new(1, 1);
    private bool _disposed;

    public BackgroundUpdateScheduler(
        BackgroundMonitorSettingsStore settingsStore,
        Func<CancellationToken, Task<IReadOnlyList<UpgradeEntry>>> refreshUpdates,
        Func<IReadOnlyList<UpgradeEntry>, Action<int, int, string>?, CancellationToken, Task<(int Succeeded, int Failed)>> runSequentialUpdates,
        Func<DateTimeOffset>? now = null)
    {
        _settingsStore = settingsStore ?? throw new ArgumentNullException(nameof(settingsStore));
        _refreshUpdates = refreshUpdates ?? throw new ArgumentNullException(nameof(refreshUpdates));
        _runSequentialUpdates = runSequentialUpdates ?? throw new ArgumentNullException(nameof(runSequentialUpdates));
        _now = now ?? (() => DateTimeOffset.UtcNow);
    }

    public event Action<int>? CheckCompleted;

    public event Action<int, int, string>? AutoUpdateProgress;

    public event Action<int, int>? AutoUpdateCompleted;

    public event Action<Exception>? CheckFailed;

    public bool IsRunning => _runGate.CurrentCount == 0;

    /// <summary>
    /// Formats auto-update progress in the canonical "completed/total updated" form.
    /// </summary>
    public static string FormatProgress(int completed, int total) => $"{completed}/{total} updated";

    /// <summary>
    /// Filters catalog entries to actionable pending updates.
    /// </summary>
    public static IReadOnlyList<UpgradeEntry> FilterPending(IReadOnlyList<UpgradeEntry>? entries)
    {
        if (entries is null || entries.Count == 0)
        {
            return Array.Empty<UpgradeEntry>();
        }

        return entries
            .Where(e => e is not null && e.Group is UpgradeGroup.Ready or UpgradeGroup.VersionNotKnown)
            .ToList();
    }

    /// <summary>
    /// Returns true when a scheduled background check should run at <paramref name="now"/>.
    /// - Disabled: always false.
    /// - "startup": true if not yet checked on the current local calendar day.
    /// - "daily": true if at/after DailyHour:DailyMinute local time and not yet checked today.
    /// </summary>
    public static bool IsCheckDue(BackgroundMonitorSettings settings, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(settings);

        if (!settings.DailyCheckEnabled)
        {
            return false;
        }

        var localNow = now.ToLocalTime();
        if (settings.LastCheckUtc is DateTimeOffset lastCheck &&
            lastCheck.ToLocalTime().Date >= localNow.Date)
        {
            return false;
        }

        var normalized = settings.Normalize();
        if (string.Equals(normalized.ScheduleMode, BackgroundMonitorSettings.ModeStartup, StringComparison.Ordinal))
        {
            return true;
        }

        var scheduledTime = new TimeSpan(normalized.DailyHour, normalized.DailyMinute, 0);
        return localNow.TimeOfDay >= scheduledTime;
    }

    /// <summary>
    /// Helper for executing an ordered list of updates strictly sequentially one at a time.
    /// </summary>
    public static async Task<(int Succeeded, int Failed)> RunOneAtATimeAsync(
        IReadOnlyList<UpgradeEntry> entries,
        Func<UpgradeEntry, CancellationToken, Task<bool>> updateOne,
        Action<int, int, string>? onProgress,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(updateOne);

        int total = entries.Count;
        int succeeded = 0;
        int failed = 0;

        for (int i = 0; i < total; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var entry = entries[i];
            bool ok;
            try
            {
                ok = await updateOne(entry, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                ok = false;
            }

            if (ok)
            {
                succeeded++;
            }
            else
            {
                failed++;
            }

            onProgress?.Invoke(i + 1, total, entry.Name);
        }

        return (succeeded, failed);
    }

    /// <summary>
    /// Runs a check (and auto-update if enabled) only when <see cref="IsCheckDue"/> is true.
    /// Non-reentrant: concurrent callers return immediately with false.
    /// </summary>
    public async Task<bool> RunIfDueAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed || !IsCheckDue(_settingsStore.Load(), _now()))
        {
            return false;
        }

        if (!await _runGate.WaitAsync(0, cancellationToken).ConfigureAwait(false))
        {
            return false;
        }

        try
        {
            var settings = _settingsStore.Load();
            if (!IsCheckDue(settings, _now()))
            {
                return false;
            }

            var result = await ExecuteCheckAndMaybeAutoUpdateAsync(
                allowAutoUpdate: settings.AutoUpdateEnabled,
                cancellationToken).ConfigureAwait(false);
            return result.Succeeded;
        }
        finally
        {
            _runGate.Release();
        }
    }

    /// <summary>
    /// Forces an immediate update check regardless of schedule.
    /// Non-reentrant: returns <see cref="BackgroundRunResult.Skipped"/> if already running.
    /// </summary>
    public async Task<BackgroundRunResult> RunCheckNowAsync(
        bool allowAutoUpdate = false,
        CancellationToken cancellationToken = default)
    {
        if (_disposed)
        {
            return BackgroundRunResult.Skipped;
        }

        if (!await _runGate.WaitAsync(0, cancellationToken).ConfigureAwait(false))
        {
            return BackgroundRunResult.Skipped;
        }

        try
        {
            return await ExecuteCheckAndMaybeAutoUpdateAsync(allowAutoUpdate, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _runGate.Release();
        }
    }

    /// <summary>
    /// Runs sequential updates for the supplied pending entries under the scheduler re-entrancy guard.
    /// </summary>
    public async Task<(int Succeeded, int Failed)> RunUpdateAllNowAsync(
        IReadOnlyList<UpgradeEntry> entries,
        CancellationToken cancellationToken = default)
    {
        if (_disposed)
        {
            return (0, 0);
        }

        var pending = FilterPending(entries);
        if (pending.Count == 0)
        {
            return (0, 0);
        }

        if (!await _runGate.WaitAsync(0, cancellationToken).ConfigureAwait(false))
        {
            return (0, 0);
        }

        try
        {
            return await ExecuteAutoUpdateAsync(pending, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _runGate.Release();
        }
    }

    private async Task<BackgroundRunResult> ExecuteCheckAndMaybeAutoUpdateAsync(
        bool allowAutoUpdate,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<UpgradeEntry> entries;
        try
        {
            entries = await _refreshUpdates(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            RaiseCheckFailed(ex);
            return new BackgroundRunResult(Ran: true, Succeeded: false, PendingCount: 0, 0, 0);
        }

        var pending = FilterPending(entries);
        int pendingCount = pending.Count;
        var checkedAt = _now().ToUniversalTime();

        _settingsStore.Update(s => s with
        {
            LastCheckUtc = checkedAt,
            LastCheckCount = pendingCount,
        });

        RaiseCheckCompleted(pendingCount);

        int succeeded = 0;
        int failed = 0;
        if (allowAutoUpdate && pendingCount > 0)
        {
            (succeeded, failed) = await ExecuteAutoUpdateAsync(pending, cancellationToken).ConfigureAwait(false);
        }

        return new BackgroundRunResult(
            Ran: true,
            Succeeded: true,
            PendingCount: pendingCount,
            AutoUpdatedSucceeded: succeeded,
            AutoUpdatedFailed: failed);
    }

    private async Task<(int Succeeded, int Failed)> ExecuteAutoUpdateAsync(
        IReadOnlyList<UpgradeEntry> pending,
        CancellationToken cancellationToken)
    {
        int succeeded = 0;
        int failed = 0;

        try
        {
            (succeeded, failed) = await _runSequentialUpdates(
                pending,
                RaiseAutoUpdateProgress,
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            RaiseCheckFailed(ex);
            failed = Math.Max(1, pending.Count - succeeded);
        }

        int total = succeeded + failed;
        if (total > 0)
        {
            var summary = failed == 0
                ? $"{succeeded}/{total} updated"
                : $"{succeeded}/{total} updated ({failed} failed)";

            _settingsStore.Update(s => s with
            {
                LastAutoUpdateSummary = summary,
                LastCheckCount = Math.Max(0, s.LastCheckCount - succeeded),
            });
        }

        RaiseAutoUpdateCompleted(succeeded, failed);
        return (succeeded, failed);
    }

    private void RaiseCheckCompleted(int pendingCount)
    {
        try
        {
            CheckCompleted?.Invoke(pendingCount);
        }
        catch
        {
            // Listener failures never break background scheduling.
        }
    }

    private void RaiseAutoUpdateProgress(int completed, int total, string currentName)
    {
        try
        {
            AutoUpdateProgress?.Invoke(completed, total, currentName);
        }
        catch
        {
            // Listener failures never break background scheduling.
        }
    }

    private void RaiseAutoUpdateCompleted(int succeeded, int failed)
    {
        try
        {
            AutoUpdateCompleted?.Invoke(succeeded, failed);
        }
        catch
        {
            // Listener failures never break background scheduling.
        }
    }

    private void RaiseCheckFailed(Exception ex)
    {
        try
        {
            CheckFailed?.Invoke(ex);
        }
        catch
        {
            // Listener failures never break background scheduling.
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _runGate.Dispose();
    }
}
