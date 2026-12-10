using QuantumUpdater.Models;
using QuantumUpdater.Services;
using Xunit;

namespace QuantumUpdater.Tests;

public sealed class BackgroundSchedulerTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(
        Path.GetTempPath(),
        "qu-bgsched-" + Guid.NewGuid().ToString("N"));

    public BackgroundSchedulerTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch (IOException)
        {
            // Temp cleanup is best effort.
        }
    }

    private static DateTimeOffset LocalTime(int year, int month, int day, int hour, int minute)
    {
        var dt = new DateTime(year, month, day, hour, minute, 0, DateTimeKind.Unspecified);
        return new DateTimeOffset(dt, TimeZoneInfo.Local.GetUtcOffset(dt));
    }

    private static UpgradeEntry PendingEntry(string id, string name, UpgradeGroup group = UpgradeGroup.Ready)
    {
        return new UpgradeEntry(
            CatalogId: id,
            Name: name,
            Publisher: "Publisher",
            InstalledVersion: "1.0.0",
            AvailableVersion: "2.0.0",
            SourceLabel: "winget",
            Group: group,
            UpdatedAt: null,
            UpdatedVersion: null);
    }

    [Fact]
    public void SettingsStore_SaveAndLoad_RoundTripsAllProperties()
    {
        var store = new BackgroundMonitorSettingsStore(_tempDir);
        var checkTime = new DateTimeOffset(2026, 12, 6, 9, 15, 0, TimeSpan.Zero);
        var expected = new BackgroundMonitorSettings
        {
            DailyCheckEnabled = true,
            AutoUpdateEnabled = true,
            ScheduleMode = BackgroundMonitorSettings.ModeDaily,
            DailyHour = 18,
            DailyMinute = 30,
            LastCheckUtc = checkTime,
            LastCheckCount = 4,
            LastAutoUpdateSummary = "3/4 updated (1 failed)",
        };

        Assert.True(store.Save(expected));
        var loaded = store.Load();

        Assert.Equal(expected, loaded);
    }

    [Fact]
    public void SettingsStore_MissingFile_ReturnsDefaultsWithoutThrowing()
    {
        var store = new BackgroundMonitorSettingsStore(Path.Combine(_tempDir, "missing-subdir"));

        var loaded = store.Load();

        Assert.True(loaded.DailyCheckEnabled);
        Assert.False(loaded.AutoUpdateEnabled);
        Assert.Equal(BackgroundMonitorSettings.ModeDaily, loaded.ScheduleMode);
        Assert.Equal(9, loaded.DailyHour);
        Assert.Equal(0, loaded.DailyMinute);
        Assert.Null(loaded.LastCheckUtc);
        Assert.Equal(0, loaded.LastCheckCount);
        Assert.Null(loaded.LastAutoUpdateSummary);
    }

    [Theory]
    [InlineData("{not valid json")]
    [InlineData("null")]
    [InlineData("[1, 2, 3]")]
    [InlineData("")]
    public void SettingsStore_CorruptJson_ReturnsDefaultsWithoutThrowing(string content)
    {
        File.WriteAllText(Path.Combine(_tempDir, BackgroundMonitorSettingsStore.SettingsFileName), content);
        var store = new BackgroundMonitorSettingsStore(_tempDir);

        var loaded = store.Load();

        Assert.True(loaded.DailyCheckEnabled);
        Assert.False(loaded.AutoUpdateEnabled);
        Assert.Equal(BackgroundMonitorSettings.ModeDaily, loaded.ScheduleMode);
        Assert.Equal(9, loaded.DailyHour);
    }

    [Fact]
    public void SettingsStore_NormalizesOutOfRangeValues()
    {
        var store = new BackgroundMonitorSettingsStore(_tempDir);
        store.Save(new BackgroundMonitorSettings
        {
            ScheduleMode = "invalid-mode",
            DailyHour = 99,
            DailyMinute = -12,
            LastCheckCount = -5,
        });

        var loaded = store.Load();

        Assert.Equal(BackgroundMonitorSettings.ModeDaily, loaded.ScheduleMode);
        Assert.Equal(23, loaded.DailyHour);
        Assert.Equal(0, loaded.DailyMinute);
        Assert.Equal(0, loaded.LastCheckCount);
    }

    [Fact]
    public void IsCheckDue_Disabled_ReturnsFalse()
    {
        var settings = new BackgroundMonitorSettings
        {
            DailyCheckEnabled = false,
            ScheduleMode = BackgroundMonitorSettings.ModeStartup,
            LastCheckUtc = null,
        };

        Assert.False(BackgroundUpdateScheduler.IsCheckDue(settings, LocalTime(2026, 12, 6, 12, 0)));
    }

    [Fact]
    public void IsCheckDue_StartupMode_OncePerLocalCalendarDay()
    {
        var todayMorning = LocalTime(2026, 12, 6, 7, 30);
        var todayLater = LocalTime(2026, 12, 6, 20, 0);
        var yesterday = LocalTime(2026, 12, 5, 22, 0);

        var neverChecked = new BackgroundMonitorSettings
        {
            DailyCheckEnabled = true,
            ScheduleMode = BackgroundMonitorSettings.ModeStartup,
            LastCheckUtc = null,
        };
        Assert.True(BackgroundUpdateScheduler.IsCheckDue(neverChecked, todayMorning));

        var checkedYesterday = neverChecked with { LastCheckUtc = yesterday.ToUniversalTime() };
        Assert.True(BackgroundUpdateScheduler.IsCheckDue(checkedYesterday, todayMorning));

        var checkedToday = neverChecked with { LastCheckUtc = todayMorning.ToUniversalTime() };
        Assert.False(BackgroundUpdateScheduler.IsCheckDue(checkedToday, todayLater));
    }

    [Fact]
    public void IsCheckDue_DailyMode_RespectsConfiguredTimeAndDailyOnceRule()
    {
        var settings = new BackgroundMonitorSettings
        {
            DailyCheckEnabled = true,
            ScheduleMode = BackgroundMonitorSettings.ModeDaily,
            DailyHour = 9,
            DailyMinute = 0,
            LastCheckUtc = LocalTime(2026, 12, 5, 9, 5).ToUniversalTime(),
        };

        Assert.False(BackgroundUpdateScheduler.IsCheckDue(settings, LocalTime(2026, 12, 6, 8, 59)));
        Assert.True(BackgroundUpdateScheduler.IsCheckDue(settings, LocalTime(2026, 12, 6, 9, 0)));
        Assert.True(BackgroundUpdateScheduler.IsCheckDue(settings, LocalTime(2026, 12, 6, 15, 30)));

        var checkedToday = settings with { LastCheckUtc = LocalTime(2026, 12, 6, 9, 1).ToUniversalTime() };
        Assert.False(BackgroundUpdateScheduler.IsCheckDue(checkedToday, LocalTime(2026, 12, 6, 18, 0)));
    }

    [Fact]
    public async Task RunIfDueAsync_CheckOnly_RecordsCountAndRaisesCheckCompleted()
    {
        var store = new BackgroundMonitorSettingsStore(_tempDir);
        var now = LocalTime(2026, 12, 6, 10, 0);
        store.Save(new BackgroundMonitorSettings
        {
            DailyCheckEnabled = true,
            AutoUpdateEnabled = false,
            ScheduleMode = BackgroundMonitorSettings.ModeDaily,
            DailyHour = 9,
        });

        var entries = new[]
        {
            PendingEntry("Git.Git", "Git"),
            PendingEntry("Mozilla.Firefox", "Firefox", UpgradeGroup.VersionNotKnown),
            PendingEntry("Microsoft.PowerToys", "PowerToys", UpgradeGroup.UpdatedToday),
        };

        bool autoUpdateCalled = false;
        using var scheduler = new BackgroundUpdateScheduler(
            store,
            _ => Task.FromResult<IReadOnlyList<UpgradeEntry>>(entries),
            (_, _, _) =>
            {
                autoUpdateCalled = true;
                return Task.FromResult((0, 0));
            },
            () => now);

        int? reportedCount = null;
        scheduler.CheckCompleted += count => reportedCount = count;

        bool ran = await scheduler.RunIfDueAsync();

        Assert.True(ran);
        Assert.False(autoUpdateCalled);
        Assert.Equal(2, reportedCount);

        var saved = store.Load();
        Assert.Equal(now.ToUniversalTime(), saved.LastCheckUtc);
        Assert.Equal(2, saved.LastCheckCount);
    }

    [Fact]
    public async Task RunIfDueAsync_AutoUpdateEnabled_UpdatesSequentiallyAndReportsProgress()
    {
        var store = new BackgroundMonitorSettingsStore(_tempDir);
        var now = LocalTime(2026, 12, 6, 10, 0);
        store.Save(new BackgroundMonitorSettings
        {
            DailyCheckEnabled = true,
            AutoUpdateEnabled = true,
            ScheduleMode = BackgroundMonitorSettings.ModeStartup,
        });

        var pending = new[]
        {
            PendingEntry("App.One", "App One"),
            PendingEntry("App.Two", "App Two"),
            PendingEntry("App.Three", "App Three"),
        };

        int activeUpdates = 0;
        int maxConcurrentUpdates = 0;
        var updatedOrder = new List<string>();
        var progressLabels = new List<string>();

        using var scheduler = new BackgroundUpdateScheduler(
            store,
            _ => Task.FromResult<IReadOnlyList<UpgradeEntry>>(pending),
            (list, onProgress, ct) => BackgroundUpdateScheduler.RunOneAtATimeAsync(
                list,
                async (entry, _) =>
                {
                    int current = Interlocked.Increment(ref activeUpdates);
                    maxConcurrentUpdates = Math.Max(maxConcurrentUpdates, current);
                    await Task.Delay(10, ct);
                    updatedOrder.Add(entry.Name);
                    Interlocked.Decrement(ref activeUpdates);
                    return !string.Equals(entry.CatalogId, "App.Two", StringComparison.Ordinal);
                },
                onProgress,
                ct),
            () => now);

        scheduler.AutoUpdateProgress += (completed, total, name) =>
        {
            progressLabels.Add($"{BackgroundUpdateScheduler.FormatProgress(completed, total)}:{name}");
        };

        (int Succeeded, int Failed)? completedSummary = null;
        scheduler.AutoUpdateCompleted += (s, f) => completedSummary = (s, f);

        bool ran = await scheduler.RunIfDueAsync();

        Assert.True(ran);
        Assert.Equal(1, maxConcurrentUpdates);
        Assert.Equal(["App One", "App Two", "App Three"], updatedOrder);
        Assert.Equal(
            ["1/3 updated:App One", "2/3 updated:App Two", "3/3 updated:App Three"],
            progressLabels);
        Assert.Equal((2, 1), completedSummary);
        Assert.Equal("2/3 updated (1 failed)", store.Load().LastAutoUpdateSummary);
    }

    [Fact]
    public async Task RunIfDueAsync_ConcurrentTrigger_IsGuardedBySemaphore()
    {
        var store = new BackgroundMonitorSettingsStore(_tempDir);
        var now = LocalTime(2026, 12, 6, 10, 0);
        store.Save(new BackgroundMonitorSettings
        {
            DailyCheckEnabled = true,
            ScheduleMode = BackgroundMonitorSettings.ModeStartup,
        });

        var gate = new TaskCompletionSource<IReadOnlyList<UpgradeEntry>>(TaskCreationOptions.RunContinuationsAsynchronously);
        int refreshCalls = 0;

        using var scheduler = new BackgroundUpdateScheduler(
            store,
            _ =>
            {
                Interlocked.Increment(ref refreshCalls);
                return gate.Task;
            },
            (_, _, _) => Task.FromResult((0, 0)),
            () => now);

        var firstRun = scheduler.RunIfDueAsync();
        await Task.Delay(20);
        Assert.True(scheduler.IsRunning);

        var secondRun = await scheduler.RunIfDueAsync();
        var manualSkipped = await scheduler.RunCheckNowAsync();

        Assert.False(secondRun);
        Assert.False(manualSkipped.Ran);
        Assert.Equal(1, refreshCalls);

        gate.SetResult(Array.Empty<UpgradeEntry>());
        Assert.True(await firstRun);
        Assert.False(scheduler.IsRunning);
    }

    [Fact]
    public async Task RunIfDueAsync_WhenOfflineOrThrowing_DoesNotCrashAndLeavesLastCheckUnsetForRetry()
    {
        var store = new BackgroundMonitorSettingsStore(_tempDir);
        var now = LocalTime(2026, 12, 6, 10, 0);
        store.Save(new BackgroundMonitorSettings
        {
            DailyCheckEnabled = true,
            ScheduleMode = BackgroundMonitorSettings.ModeStartup,
        });

        bool shouldFail = true;
        Exception? observedError = null;

        using var scheduler = new BackgroundUpdateScheduler(
            store,
            _ =>
            {
                if (shouldFail)
                {
                    throw new HttpRequestException("Network unreachable");
                }

                return Task.FromResult<IReadOnlyList<UpgradeEntry>>([PendingEntry("Git.Git", "Git")]);
            },
            (_, _, _) => Task.FromResult((0, 0)),
            () => now);

        scheduler.CheckFailed += ex => observedError = ex;

        bool firstAttempt = await scheduler.RunIfDueAsync();

        Assert.False(firstAttempt);
        Assert.IsType<HttpRequestException>(observedError);
        Assert.Null(store.Load().LastCheckUtc);

        shouldFail = false;
        bool retryAttempt = await scheduler.RunIfDueAsync();

        Assert.True(retryAttempt);
        Assert.Equal(1, store.Load().LastCheckCount);
        Assert.Equal(now.ToUniversalTime(), store.Load().LastCheckUtc);
    }
}
