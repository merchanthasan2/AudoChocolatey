using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Markup;
using QuantumUpdater.Models;
using QuantumUpdater.Services;
using QuantumUpdater.Tray;

namespace QuantumUpdater;

public class App : Application, IXamlMetadataProvider
{
    private readonly Microsoft.UI.Xaml.XamlTypeInfo.XamlControlsXamlMetaDataProvider _controlsProvider = new();
    private readonly bool _startHidden;
    private readonly CancellationTokenSource _shutdownCts = new();
    private MainWindow? _window;
    private SystemTrayHost? _tray;
    private BackgroundUpdateScheduler? _scheduler;
    private DispatcherQueue? _dispatcher;
    private DispatcherQueueTimer? _pollTimer;
    private bool _exiting;

    // Code-only WinUI: tell the XAML parser where the standard control types live.
    public IXamlType GetXamlType(Type type) => _controlsProvider.GetXamlType(type);
    public IXamlType GetXamlType(string fullName) => _controlsProvider.GetXamlType(fullName);
    public XmlnsDefinition[] GetXmlnsDefinitions() => _controlsProvider.GetXmlnsDefinitions();

    public App()
        : this(startHidden: false)
    {
    }

    public App(bool startHidden)
    {
        _startHidden = startHidden;
        CrashLog.Write("Mark:AppStart", null); // TEMP DIAGNOSTIC
        UnhandledException += (_, e) => CrashLog.Write("UI", e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => CrashLog.Write("Domain", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) => CrashLog.Write("Task", e.Exception);

        // TEMP DIAGNOSTIC (16 Nov, start crash 0xC000027B). Remove after the cause is found.
        if (!DiagSwitches.Has("nofirstchance")) // TEMP DIAGNOSTIC 46.7.38
        {
            AppDomain.CurrentDomain.FirstChanceException += (_, e) =>
            {
                if (_inFirstChance)
                {
                    return;
                }

                _inFirstChance = true;
                try
                {
                    CrashLog.Write("FirstChance", e.Exception);
                }
                finally
                {
                    _inFirstChance = false;
                }
            };
        }
    }

    [ThreadStatic]
    private static bool _inFirstChance;

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        try
        {
            Resources.MergedDictionaries.Add(new Microsoft.UI.Xaml.Controls.XamlControlsResources());
            ApplyWarmCreamSystemResources();
            _dispatcher = DispatcherQueue.GetForCurrentThread();
            _window = new MainWindow();

            try
            {
                _tray = new SystemTrayHost();
            }
            catch (Exception ex)
            {
                CrashLog.Write("TrayInit", ex);
                _tray = null;
            }

            _window.MinimizeToTrayOnClose = _tray is not null;
            _window.PendingCountChanged += count => _dispatcher.TryEnqueue(() => _tray?.SetUpdateCount(count));
            _tray?.SetUpdateCount(_window.Services.Updates.PendingCount);

            _scheduler = new BackgroundUpdateScheduler(
                BackgroundMonitorSettingsStore.Default,
                ct => _window.Services.Updates.RefreshAsync(cancellationToken: ct),
                (entries, onProgress, ct) => RunSequentialActionQueueUpdatesAsync(_window.Services, entries, onProgress, ct));

            _scheduler.CheckCompleted += count => _dispatcher.TryEnqueue(() =>
            {
                _tray?.SetUpdateCount(count);
                var settings = BackgroundMonitorSettingsStore.Default.Load();
                if (count > 0 && !settings.AutoUpdateEnabled)
                {
                    var message = count == 1 ? "1 app update available" : $"{count} app updates available";
                    _tray?.ShowBalloon("PatchMate Updates", message);
                }
            });

            _scheduler.AutoUpdateProgress += (completed, total, currentName) => _dispatcher.TryEnqueue(() =>
            {
                _tray?.ShowBalloon("PatchMate Updates", $"Updating {completed}/{total}: {currentName}");
            });

            _scheduler.AutoUpdateCompleted += (succeeded, failed) => _dispatcher.TryEnqueue(() =>
            {
                _tray?.SetUpdateCount(_window.Services.Updates.PendingCount);
                int total = succeeded + failed;
                if (total > 0)
                {
                    var msg = failed == 0
                        ? $"Updated {succeeded}/{total} apps"
                        : $"Updated {succeeded}/{total} apps ({failed} failed)";
                    _tray?.ShowBalloon("PatchMate Updates", msg, isError: failed > 0);
                }
            });

            if (_tray is not null)
            {
                _tray.OpenRequested += () => _dispatcher.TryEnqueue(() => _window?.ShowFromTray());
                _tray.CheckNowRequested += () => _dispatcher.TryEnqueue(() =>
                {
                    if (_scheduler is not null && _window is not null && _window.Services.UserAgreement.IsAccepted())
                    {
                        _ = _scheduler.RunCheckNowAsync(allowAutoUpdate: false, _shutdownCts.Token);
                    }
                });
                _tray.UpdateAllRequested += () => _dispatcher.TryEnqueue(() =>
                {
                    if (_scheduler is not null && _window is not null && _window.Services.UserAgreement.IsAccepted())
                    {
                        _ = _scheduler.RunUpdateAllNowAsync(_window.Services.Updates.Entries, _shutdownCts.Token);
                    }
                });
                _tray.ExitRequested += () => _dispatcher.TryEnqueue(() => _ = ExitFromTrayAsync());
            }

            _pollTimer = _dispatcher.CreateTimer();
            _pollTimer.Interval = TimeSpan.FromMinutes(15);
            _pollTimer.Tick += (_, _) =>
            {
                if (_scheduler is not null && _window is not null && _window.Services.UserAgreement.IsAccepted())
                {
                    _ = _scheduler.RunIfDueAsync(_shutdownCts.Token);
                }
            };
            _pollTimer.Start();

            if (!_startHidden)
            {
                _window.Activate();
                CrashLog.Write("Mark:Activated", null); // TEMP DIAGNOSTIC
            }

            if (_window.Services.UserAgreement.IsAccepted())
            {
                _ = _scheduler.RunIfDueAsync(_shutdownCts.Token);
            }
        }
        catch (Exception ex)
        {
            CrashLog.Write("Launch", ex);
            throw;
        }
    }

    private async Task ExitFromTrayAsync()
    {
        if (_exiting || _window is null)
        {
            return;
        }

        _exiting = true;
        try
        {
            bool approved = await _window.RequestExitAsync().ConfigureAwait(true);
            if (!approved)
            {
                return;
            }

            _pollTimer?.Stop();
            _shutdownCts.Cancel();
            _scheduler?.Dispose();
            _tray?.Dispose();
            _tray = null;
            Exit();
        }
        finally
        {
            _exiting = false;
        }
    }

    /// <summary>Exits cleanly during an approved self-update file swap and relaunch.</summary>
    public static void RequestUpdateRestartExit()
    {
        if (Current is not App app || app._dispatcher is null)
        {
            Environment.Exit(0);
            return;
        }

        app._dispatcher.TryEnqueue(() =>
        {
            app._pollTimer?.Stop();
            app._shutdownCts.Cancel();
            app._scheduler?.Dispose();
            app._tray?.Dispose();
            app._tray = null;
            app._window?.ForceExit();
            app.Exit();
        });
    }

    private static async Task<(int Succeeded, int Failed)> RunSequentialActionQueueUpdatesAsync(
        AppServices services,
        IReadOnlyList<UpgradeEntry> entries,
        Action<int, int, string>? onProgress,
        CancellationToken cancellationToken)
    {
        int total = entries.Count;
        int succeeded = 0;
        int failed = 0;

        for (int i = 0; i < total; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var entry = entries[i];
            var state = await RunSingleQueuedUpdateAsync(services, entry, cancellationToken).ConfigureAwait(false);
            if (state == ActionState.Done)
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

    private static async Task<ActionState> RunSingleQueuedUpdateAsync(
        AppServices services,
        UpgradeEntry entry,
        CancellationToken cancellationToken)
    {
        var tcs = new TaskCompletionSource<ActionState>(TaskCreationOptions.RunContinuationsAsynchronously);
        Guid actionId = Guid.Empty;
        object sync = new();

        void OnQueueChanged(QueuedAction snapshot)
        {
            Guid targetId;
            lock (sync)
            {
                targetId = actionId;
            }

            if (targetId == Guid.Empty || snapshot.Id != targetId)
            {
                return;
            }

            if (snapshot.State is ActionState.Done or ActionState.Failed or ActionState.Cancelled)
            {
                tcs.TrySetResult(snapshot.State);
            }
        }

        services.Queue.Changed += OnQueueChanged;
        try
        {
            QueuedAction queued;
            lock (sync)
            {
                queued = services.UpdateActions.Update(entry);
                actionId = queued.Id;
            }

            var current = services.Queue.Items.FirstOrDefault(x => x.Id == queued.Id);
            if (current is not null && current.State is ActionState.Done or ActionState.Failed or ActionState.Cancelled)
            {
                tcs.TrySetResult(current.State);
            }

            using var reg = cancellationToken.Register(() =>
            {
                services.Queue.Cancel(queued.Id);
                tcs.TrySetCanceled(cancellationToken);
            });

            return await tcs.Task.ConfigureAwait(false);
        }
        finally
        {
            services.Queue.Changed -= OnQueueChanged;
        }
    }

    private void ApplyWarmCreamSystemResources()
    {
        var orange = Windows.UI.Color.FromArgb(255, 0xE0, 0x6A, 0x1A);
        var orangeHover = Windows.UI.Color.FromArgb(255, 0xC9, 0x5B, 0x12);
        var orangePressed = Windows.UI.Color.FromArgb(255, 0xB0, 0x4E, 0x0D);
        var ink = Windows.UI.Color.FromArgb(255, 0x1C, 0x18, 0x14);
        var creamWhite = Windows.UI.Color.FromArgb(255, 0xFF, 0xFB, 0xF3);

        Resources["SystemAccentColor"] = orange;
        Resources["SystemAccentColorLight1"] = orange;
        Resources["SystemAccentColorDark1"] = orangeHover;
        Resources["SystemAccentColorDark2"] = orangePressed;

        Resources["AccentButtonBackground"] = Theme.PrimaryBg;
        Resources["AccentButtonBackgroundPointerOver"] = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(255, 0x33, 0x2B, 0x23));
        Resources["AccentButtonBackgroundPressed"] = new Microsoft.UI.Xaml.Media.SolidColorBrush(ink);
        Resources["AccentButtonForeground"] = Theme.PrimaryFg;
        Resources["AccentButtonForegroundPointerOver"] = Theme.PrimaryFg;
        Resources["AccentButtonForegroundPressed"] = Theme.PrimaryFg;

        Resources["ToggleSwitchFillOn"] = new Microsoft.UI.Xaml.Media.SolidColorBrush(orange);
        Resources["ToggleSwitchFillOnPointerOver"] = new Microsoft.UI.Xaml.Media.SolidColorBrush(orangeHover);
        Resources["ToggleSwitchFillOnPressed"] = new Microsoft.UI.Xaml.Media.SolidColorBrush(orangePressed);

        Resources["CheckBoxCheckBackgroundFillChecked"] = new Microsoft.UI.Xaml.Media.SolidColorBrush(orange);
        Resources["CheckBoxCheckBackgroundFillCheckedPointerOver"] = new Microsoft.UI.Xaml.Media.SolidColorBrush(orangeHover);
        Resources["CheckBoxCheckBackgroundFillCheckedPressed"] = new Microsoft.UI.Xaml.Media.SolidColorBrush(orangePressed);
        Resources["CheckBoxCheckBackgroundStrokeChecked"] = new Microsoft.UI.Xaml.Media.SolidColorBrush(orange);
        Resources["CheckBoxCheckBackgroundStrokeCheckedPointerOver"] = new Microsoft.UI.Xaml.Media.SolidColorBrush(orangeHover);
        Resources["CheckBoxCheckGlyphForegroundChecked"] = new Microsoft.UI.Xaml.Media.SolidColorBrush(creamWhite);

        Resources["ProgressBarForeground"] = new Microsoft.UI.Xaml.Media.SolidColorBrush(orange);
    }
}
