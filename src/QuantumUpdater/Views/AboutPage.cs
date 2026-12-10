using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using QuantumUpdater.Models;
using QuantumUpdater.Services;

namespace QuantumUpdater.Views;

/// <summary>
/// Settings &amp; About view with Start with Windows, background update preferences,
/// self-update apply, machine summary, and fixed drives.
/// </summary>
public sealed class AboutPage : UserControl
{
    private readonly AppServices _services;
    private readonly TextBlock _updateStatus;
    private readonly Button _check;
    private readonly Button _applyUpdate;
    private readonly ToggleSwitch _startWithWindows;
    private readonly TextBlock _startupStatus;
    private readonly ToggleSwitch _dailyCheck;
    private readonly ToggleSwitch _autoUpdate;
    private readonly ComboBox _scheduleCombo;
    private readonly TextBlock _backgroundStatus;
    private UpdateCheckResult? _latestCheck;
    private bool _updatingBackgroundUi;
    private bool _updatingStartupUi;

    public AboutPage(AppServices services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        Background = Theme.Canvas;

        var stack = new StackPanel { Spacing = 16, Padding = new Thickness(0, 0, 8, 24) };
        stack.Children.Add(Chrome.PageTitle("Settings & About"));

        // 1. Settings · Background & Startup card (49.1, 49.2, 49.3)
        var bgSettings = BackgroundMonitorSettingsStore.Default.Load();
        bool taskEnabled = false;
        try
        {
            taskEnabled = _services.StartWithWindows.IsEnabled();
        }
        catch
        {
            taskEnabled = false;
        }

        _startWithWindows = new ToggleSwitch
        {
            Header = "Start with Windows (Recommended · On by default)",
            OnContent = "On",
            OffContent = "Off",
            Foreground = Theme.Text,
            FontFamily = Chrome.Font,
            IsOn = taskEnabled || bgSettings.StartWithWindowsEnabled,
        };
        _startupStatus = Chrome.Caption("");
        _startupStatus.TextWrapping = TextWrapping.Wrap;
        RefreshStartupStatusText(taskEnabled, bgSettings);
        _startWithWindows.Toggled += async (_, _) => await ToggleStartWithWindowsAsync().ConfigureAwait(true);

        _dailyCheck = new ToggleSwitch
        {
            Header = "Check for updates automatically (daily)",
            OnContent = "On",
            OffContent = "Off",
            Foreground = Theme.Text,
            FontFamily = Chrome.Font,
            IsOn = bgSettings.DailyCheckEnabled,
        };

        _scheduleCombo = new ComboBox
        {
            Background = Theme.Card,
            Foreground = Theme.Text,
            BorderBrush = Theme.Stroke,
            FontFamily = Chrome.Font,
            MinWidth = 200,
        };
        _scheduleCombo.Items.Add("At startup");
        _scheduleCombo.Items.Add("Daily at 09:00");
        _scheduleCombo.Items.Add("Daily at 18:00");

        _autoUpdate = new ToggleSwitch
        {
            Header = "Auto-update apps in the background",
            OnContent = "On",
            OffContent = "Off",
            Foreground = Theme.Text,
            FontFamily = Chrome.Font,
            IsOn = bgSettings.AutoUpdateEnabled,
        };

        _backgroundStatus = Chrome.Caption("");
        _backgroundStatus.TextWrapping = TextWrapping.Wrap;

        ApplyBackgroundSettingsToUi(bgSettings);

        _dailyCheck.Toggled += (_, _) => SaveBackgroundSettings();
        _autoUpdate.Toggled += (_, _) => SaveBackgroundSettings(autoUpdateToggled: true);
        _scheduleCombo.SelectionChanged += (_, _) => SaveBackgroundSettings();

        var scheduleRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 12,
        };
        var scheduleLabel = Chrome.Line("Check schedule", Theme.Muted);
        scheduleLabel.VerticalAlignment = VerticalAlignment.Center;
        scheduleRow.Children.Add(scheduleLabel);
        scheduleRow.Children.Add(_scheduleCombo);

        var startCard = new StackPanel { Spacing = 8 };
        startCard.Children.Add(new TextBlock
        {
            Text = "Settings · Startup & Background Updates",
            FontFamily = Chrome.Font,
            FontSize = Theme.SectionSize,
            FontWeight = FontWeights.SemiBold,
            Foreground = Theme.Text,
        });
        startCard.Children.Add(_startWithWindows);
        startCard.Children.Add(_startupStatus);
        startCard.Children.Add(new Border
        {
            Height = 1,
            Background = Theme.Stroke,
            Margin = new Thickness(0, 4, 0, 4),
        });
        startCard.Children.Add(_dailyCheck);
        startCard.Children.Add(scheduleRow);
        startCard.Children.Add(_autoUpdate);
        startCard.Children.Add(_backgroundStatus);
        stack.Children.Add(Chrome.Card(startCard));

        // 2. DeskVerve identity & real self-update card
        var identity = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 12,
        };
        var logo = BrandAssets.Emblem(40);
        AutomationProperties.SetAccessibilityView(logo, AccessibilityView.Raw);
        identity.Children.Add(logo);
        var verStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        verStack.Children.Add(new TextBlock
        {
            Text = $"DeskVerve {AppVersion.Label}",
            FontFamily = Chrome.Font,
            FontSize = Theme.SectionSize,
            FontWeight = FontWeights.SemiBold,
            Foreground = Theme.Text,
        });
        verStack.Children.Add(Chrome.Caption("Quantum Step · Windows App SDK 1.8"));
        identity.Children.Add(verStack);

        _updateStatus = Chrome.Line("Check GitHub Releases for newer official DeskVerve packages.");
        _check = Chrome.Action("Check for DeskVerve updates");
        _check.Click += async (_, _) => await CheckAsync().ConfigureAwait(true);

        _applyUpdate = Chrome.SecondaryButton("Download & Install Update");
        _applyUpdate.Visibility = Visibility.Collapsed;
        _applyUpdate.Click += (_, _) => QueueSelfUpdate();

        var updateBtns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        updateBtns.Children.Add(_check);
        updateBtns.Children.Add(_applyUpdate);

        var appStack = new StackPanel { Spacing = 10 };
        appStack.Children.Add(identity);
        appStack.Children.Add(_updateStatus);
        appStack.Children.Add(updateBtns);
        stack.Children.Add(Chrome.Card(appStack));

        // 3. Hardware & Windows card (26.2)
        var hw = MachineSummary.ReadExtended();
        var machine = hw.Base;
        var hwGrid = new Grid { RowSpacing = 8, ColumnSpacing = 16 };
        hwGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(145) });
        hwGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        AddFact(hwGrid, 0, "Computer", machine.Name);
        AddFact(hwGrid, 1, "Operating system", $"{machine.Windows} ({hw.Architecture})");
        AddFact(hwGrid, 2, "Processor", $"{machine.Cpu} · {hw.CpuThreads}");
        AddFact(hwGrid, 3, "Graphics", hw.Gpu);
        AddFact(hwGrid, 4, "Memory", machine.Memory);
        AddFact(hwGrid, 5, "Storage", machine.Disk);
        AddFact(hwGrid, 6, "Power & battery", hw.Power);
        AddFact(hwGrid, 7, "System uptime", hw.Uptime);
        stack.Children.Add(Chrome.Card(hwGrid));

        // 4. Fixed volumes card
        var volumes = _services.Disk.Volumes();
        if (volumes.Count > 0)
        {
            var volStack = new StackPanel { Spacing = 8 };
            volStack.Children.Add(new TextBlock
            {
                Text = "Fixed drives",
                FontFamily = Chrome.Font,
                FontSize = Theme.SectionSize,
                FontWeight = FontWeights.SemiBold,
                Foreground = Theme.Text,
            });
            foreach (var vol in volumes)
            {
                double totalGb = vol.Total / (1024.0 * 1024 * 1024);
                double freeGb = vol.Free / (1024.0 * 1024 * 1024);
                double usedPct = Math.Clamp((vol.Total - vol.Free) * 100.0 / vol.Total, 0, 100);

                var row = new StackPanel { Spacing = 4 };
                row.Children.Add(Chrome.Line($"{vol.Name.TrimEnd('\\')}   ·   {freeGb:0.#} GB free of {totalGb:0.#} GB", Theme.Text));
                row.Children.Add(new ProgressBar
                {
                    Minimum = 0,
                    Maximum = 100,
                    Value = usedPct,
                    Height = 6,
                    Foreground = usedPct > 90 ? Theme.Warning : Theme.Accent,
                });
                volStack.Children.Add(row);
            }
            stack.Children.Add(Chrome.Card(volStack));
        }

        Content = new ScrollViewer { Background = Theme.Canvas, Content = stack };

        Loaded += (_, _) =>
        {
            BackgroundMonitorSettingsStore.Default.Changed += OnBackgroundSettingsChanged;
            ApplyBackgroundSettingsToUi(BackgroundMonitorSettingsStore.Default.Load());
        };
        Unloaded += (_, _) => BackgroundMonitorSettingsStore.Default.Changed -= OnBackgroundSettingsChanged;
    }

    private void OnBackgroundSettingsChanged(BackgroundMonitorSettings settings)
    {
        _services.Post(() => ApplyBackgroundSettingsToUi(settings));
    }

    private void ApplyBackgroundSettingsToUi(BackgroundMonitorSettings settings)
    {
        _updatingBackgroundUi = true;
        try
        {
            _dailyCheck.IsOn = settings.DailyCheckEnabled;
            _autoUpdate.IsOn = settings.AutoUpdateEnabled;
            _scheduleCombo.IsEnabled = settings.DailyCheckEnabled;
            _scheduleCombo.SelectedIndex = string.Equals(settings.ScheduleMode, BackgroundMonitorSettings.ModeStartup, StringComparison.OrdinalIgnoreCase)
                ? 0
                : settings.DailyHour == 18 ? 2 : 1;

            _backgroundStatus.Text = FormatBackgroundStatus(settings);
        }
        finally
        {
            _updatingBackgroundUi = false;
        }
    }

    private void SaveBackgroundSettings(bool autoUpdateToggled = false)
    {
        if (_updatingBackgroundUi)
        {
            return;
        }

        bool dailyCheck = _dailyCheck.IsOn;
        bool autoUpdate = _autoUpdate.IsOn;
        if (autoUpdateToggled && autoUpdate && !dailyCheck)
        {
            dailyCheck = true;
        }

        var (mode, hour, minute) = _scheduleCombo.SelectedIndex switch
        {
            0 => (BackgroundMonitorSettings.ModeStartup, 9, 0),
            2 => (BackgroundMonitorSettings.ModeDaily, 18, 0),
            _ => (BackgroundMonitorSettings.ModeDaily, 9, 0),
        };

        var updated = BackgroundMonitorSettingsStore.Default.Update(current => current with
        {
            DailyCheckEnabled = dailyCheck,
            AutoUpdateEnabled = autoUpdate,
            ScheduleMode = mode,
            DailyHour = hour,
            DailyMinute = minute,
        });

        ApplyBackgroundSettingsToUi(updated);
    }

    private static string FormatBackgroundStatus(BackgroundMonitorSettings settings)
    {
        string checkPart = settings.LastCheckUtc is DateTimeOffset lastCheck
            ? $"Last check: {lastCheck.ToLocalTime():g} ({settings.LastCheckCount} {(settings.LastCheckCount == 1 ? "update" : "updates")} available)"
            : "No background update check run yet.";

        if (string.IsNullOrWhiteSpace(settings.LastAutoUpdateSummary))
        {
            return checkPart;
        }

        return $"{checkPart} · Last auto-update: {settings.LastAutoUpdateSummary}";
    }

    private void RefreshStartupStatusText(bool taskEnabled, BackgroundMonitorSettings settings)
    {
        if (taskEnabled)
        {
            _startupStatus.Text = "Enabled — DeskVerve starts automatically when you sign in to Windows.";
            _startupStatus.Foreground = Theme.HealthyText;
        }
        else if (settings.StartWithWindowsEnabled)
        {
            _startupStatus.Text = "On by default — scheduled task activates automatically once installed under Program Files.";
            _startupStatus.Foreground = Theme.Muted;
        }
        else
        {
            _startupStatus.Text = "Disabled.";
            _startupStatus.Foreground = Theme.Muted;
        }
    }

    private async Task ToggleStartWithWindowsAsync()
    {
        if (_updatingStartupUi)
        {
            return;
        }

        bool target = _startWithWindows.IsOn;
        _startWithWindows.IsEnabled = false;
        try
        {
            await Task.Run(() =>
            {
                if (target)
                {
                    _services.StartWithWindows.Enable();
                }
                else
                {
                    _services.StartWithWindows.Disable();
                }

                BackgroundMonitorSettingsStore.Default.Update(s => s with
                {
                    StartWithWindowsEnabled = target,
                    StartWithWindowsDefaultApplied = true,
                });
            }).ConfigureAwait(true);

            RefreshStartupStatusText(target, BackgroundMonitorSettingsStore.Default.Load());
        }
        catch (Exception ex)
        {
            _startupStatus.Text = ex.Message;
            _startupStatus.Foreground = Theme.CriticalText;
            if (!target)
            {
                BackgroundMonitorSettingsStore.Default.Update(s => s with
                {
                    StartWithWindowsEnabled = false,
                    StartWithWindowsDefaultApplied = true,
                });
            }

            _updatingStartupUi = true;
            try
            {
                _startWithWindows.IsOn = _services.StartWithWindows.IsEnabled();
            }
            finally
            {
                _updatingStartupUi = false;
            }
        }
        finally
        {
            _startWithWindows.IsEnabled = true;
        }
    }

    private async Task CheckAsync()
    {
        _check.IsEnabled = false;
        _applyUpdate.Visibility = Visibility.Collapsed;
        _updateStatus.Text = "Checking the official release…";
        _updateStatus.Foreground = Theme.Muted;
        try
        {
            var result = await _services.Update.CheckAsync().ConfigureAwait(true);
            _latestCheck = result;
            _updateStatus.Text = result.Message;
            _updateStatus.Foreground = result.HasUpdate ? Theme.WarningText : Theme.HealthyText;
            if (result.HasUpdate && !string.IsNullOrWhiteSpace(result.ZipUrl))
            {
                _applyUpdate.Content = $"Download & Install {result.LatestTag}";
                _applyUpdate.Visibility = Visibility.Visible;
            }
        }
        catch (Exception ex)
        {
            _updateStatus.Text = "Offline or failed. " + ex.Message;
            _updateStatus.Foreground = Theme.WarningText;
        }
        finally
        {
            _check.IsEnabled = true;
        }
    }

    private void QueueSelfUpdate()
    {
        var snapshot = _latestCheck;
        _applyUpdate.IsEnabled = false;
        _updateStatus.Text = "Queued DeskVerve self-update in the activity bar below…";
        _updateStatus.Foreground = Theme.Muted;

        _services.Queue.Enqueue(
            "deskverve-self-update",
            ActionKind.Update,
            $"DeskVerve {snapshot?.LatestTag ?? "Update"}",
            async (progress, ct) =>
            {
                var result = await _services.Update.ApplyUpdateAsync(
                    snapshot,
                    progress,
                    requestApplicationExit: () => _services.Post(App.RequestUpdateRestartExit),
                    ct).ConfigureAwait(false);

                _services.Post(() =>
                {
                    _updateStatus.Text = result.Message;
                    _updateStatus.Foreground = result.Started ? Theme.HealthyText : Theme.CriticalText;
                    _applyUpdate.IsEnabled = !result.Started;
                });

                return new ActionOutcome(result.Started, result.Started ? null : result.Message);
            });
    }

    private static void AddFact(Grid grid, int row, string label, string value)
    {
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var l = Chrome.Caption(label);
        l.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetRow(l, row);
        Grid.SetColumn(l, 0);
        grid.Children.Add(l);

        var v = Chrome.Line(value, Theme.Text);
        Grid.SetRow(v, row);
        Grid.SetColumn(v, 1);
        grid.Children.Add(v);
    }
}
