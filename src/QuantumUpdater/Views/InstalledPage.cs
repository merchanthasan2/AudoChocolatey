using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using QuantumUpdater.Models;
using QuantumUpdater.Services;
using QuantumUpdater.Services.Inventory;
using QuantumUpdater.Views.Controls;
using Windows.System;

namespace QuantumUpdater.Views;

/// <summary>
/// Full Installed inventory screen (46.5.21-22, mockup 02-installed.html).
/// Displays all merged Registry + Store + Winget + Scoop + Chocolatey apps with multi-token search
/// across all entries, real size/name/removable sorting, authentic icons, and multi-fallback uninstallations.
/// </summary>
public sealed class InstalledPage : Grid
{
    private readonly AppServices _services;
    private readonly TextBlock _subtitle;
    private readonly Button _refresh;
    private readonly AutoSuggestBox _searchBox;
    private readonly Button _clearSearchBtn;
    private readonly ComboBox _sortBox;
    private readonly ToggleSwitch _showSystem;
    private readonly StackPanel _sourcePills;
    private readonly VirtualList _list;

    private AppSource? _sourceFilter;
    private bool _removableOnly;
    private int _sortMode;
    private IReadOnlyList<AppEntry> _visibleEntries = Array.Empty<AppEntry>();

    public InstalledPage(AppServices services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));

        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Header
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Search + sort
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Source chips
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // List

        // Header
        var header = new Grid { ColumnSpacing = 12, Margin = new Thickness(0, 0, 0, 16) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _subtitle = Chrome.Caption("Loading installed apps…");
        var left = new StackPanel { Spacing = 4 };
        left.Children.Add(Chrome.PageTitle("Installed & Uninstaller"));
        left.Children.Add(_subtitle);
        Grid.SetColumn(left, 0);
        header.Children.Add(left);

        _refresh = Chrome.SecondaryButton("Check again");
        _refresh.VerticalAlignment = VerticalAlignment.Bottom;
        _refresh.Click += async (_, _) => await RefreshAsync().ConfigureAwait(true);

        var exportBtn = Chrome.SecondaryButton("Export app list");
        exportBtn.VerticalAlignment = VerticalAlignment.Bottom;
        exportBtn.Click += (_, _) => ExportInstalledAppsList();

        var winSettingsBtn = Chrome.SecondaryButton("Windows Settings");
        winSettingsBtn.VerticalAlignment = VerticalAlignment.Bottom;
        winSettingsBtn.Click += async (_, _) => await Launcher.LaunchUriAsync(new Uri("ms-settings:appsfeatures"));

        var headerBtns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Bottom };
        headerBtns.Children.Add(winSettingsBtn);
        headerBtns.Children.Add(exportBtn);
        headerBtns.Children.Add(_refresh);
        Grid.SetColumn(headerBtns, 1);
        header.Children.Add(headerBtns);
        Grid.SetRow(header, 0);
        Children.Add(header);

        // Toolbar row
        _searchBox = Chrome.SearchBox("Search any app, publisher, ID, or folder (e.g. chrome, netspeedboss)…");
        _searchBox.MinWidth = 300;
        _searchBox.MaxWidth = 520;
        _searchBox.HorizontalAlignment = HorizontalAlignment.Stretch;
        _searchBox.TextChanged += (_, _) => Rebuild();

        _clearSearchBtn = Chrome.SecondaryButton("Clear");
        _clearSearchBtn.Visibility = Visibility.Collapsed;
        _clearSearchBtn.Click += (_, _) =>
        {
            _searchBox.Text = string.Empty;
            _sourceFilter = null;
            _removableOnly = false;
            Rebuild();
        };

        _sortBox = new ComboBox
        {
            Background = Theme.Card,
            Foreground = Theme.Muted,
            BorderBrush = Theme.Stroke,
            SelectedIndex = 0,
            MinWidth = 170,
        };
        _sortBox.Items.Add("Sort: Name (A–Z)");
        _sortBox.Items.Add("Sort: Largest first");
        _sortBox.Items.Add("Sort: Source");
        _sortBox.Items.Add("Sort: Removable first");
        _sortBox.SelectionChanged += (_, _) =>
        {
            _sortMode = Math.Max(0, _sortBox.SelectedIndex);
            Rebuild();
        };

        _showSystem = new ToggleSwitch
        {
            OnContent = "Show Windows parts",
            OffContent = "Show Windows parts",
            Foreground = Theme.Muted,
            FontFamily = Chrome.Font,
            IsOn = false,
        };
        _showSystem.Toggled += (_, _) => Rebuild();

        var tool = new Grid { ColumnSpacing = 10, Margin = new Thickness(0, 0, 0, 10) };
        tool.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        tool.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        tool.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        tool.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        Grid.SetColumn(_searchBox, 0);
        Grid.SetColumn(_clearSearchBtn, 1);
        Grid.SetColumn(_sortBox, 2);
        Grid.SetColumn(_showSystem, 3);
        tool.Children.Add(_searchBox);
        tool.Children.Add(_clearSearchBtn);
        tool.Children.Add(_sortBox);
        tool.Children.Add(_showSystem);
        Grid.SetRow(tool, 1);
        Children.Add(tool);

        // Source filter pills
        _sourcePills = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Margin = new Thickness(0, 0, 0, 14),
        };
        var pillsScroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = _sourcePills,
        };
        Grid.SetRow(pillsScroll, 2);
        Children.Add(pillsScroll);

        // VirtualList
        _list = new VirtualList();
        _list.RowPrepared += BindRowIcon;
        _list.RowAction += async (key, action) => await OnRowActionAsync(key, action).ConfigureAwait(true);

        var frame = new Border
        {
            Background = Theme.Card,
            BorderBrush = Theme.Stroke,
            BorderThickness = new Thickness(1),
            CornerRadius = Theme.RadiusLarge,
            Child = _list,
        };
        Grid.SetRow(frame, 3);
        Children.Add(frame);

        Loaded += (_, _) =>
        {
            _services.InstalledApps.Changed += OnChanged;
            _services.Queue.Changed += OnQueueChanged;
            Rebuild();
        };
        Unloaded += (_, _) =>
        {
            _services.InstalledApps.Changed -= OnChanged;
            _services.Queue.Changed -= OnQueueChanged;
        };
    }

    public void FocusSearch() => _searchBox.Focus(FocusState.Programmatic);

    public async Task RefreshAsync()
    {
        _refresh.IsEnabled = false;
        _subtitle.Text = "Running complete refresh across installed apps, updates, icons & drives…";
        try
        {
            await _services.RefreshAllAsync().ConfigureAwait(true);
        }
        finally
        {
            _refresh.IsEnabled = true;
            Rebuild();
        }
    }

    private void OnChanged() => Rebuild();

    private void OnQueueChanged(QueuedAction _) => Rebuild();

    private void Rebuild()
    {
        var allApps = _services.InstalledApps.Apps;
        string q = (_searchBox.Text ?? string.Empty).Trim();
        _clearSearchBtn.Visibility = q.Length > 0 || _sourceFilter.HasValue || _removableOnly
            ? Visibility.Visible
            : Visibility.Collapsed;

        // When user actively types a search query, search across protected Windows components too so apps are never hidden silently.
        var browsePool = (_showSystem.IsOn || q.Length > 0)
            ? allApps
            : allApps.Where(a => !a.IsProtected).ToList();

        int total = browsePool.Count;
        int catCount = browsePool.Count(a => a.Source == AppSource.MicrosoftCatalog);
        int storeCount = browsePool.Count(a => a.Source == AppSource.MicrosoftStore);
        int directCount = browsePool.Count(a => a.Source == AppSource.InstalledDirectly);
        int scoopCount = browsePool.Count(a => a.Source == AppSource.Scoop);
        int chocoCount = browsePool.Count(a => a.Source == AppSource.Chocolatey);
        int removableCount = browsePool.Count(a => !a.IsProtected && UninstallPlanner.Plan(a).CanRun);

        RebuildSourcePills(total, removableCount, catCount, storeCount, directCount, scoopCount, chocoCount);

        IEnumerable<AppEntry> filtered = browsePool;
        if (_sourceFilter is AppSource src)
        {
            filtered = filtered.Where(a => a.Source == src);
        }

        if (_removableOnly)
        {
            filtered = filtered.Where(a => !a.IsProtected && UninstallPlanner.Plan(a).CanRun);
        }

        if (q.Length > 0)
        {
            filtered = filtered.Where(a => InstalledSearch.Matches(a, q));
        }

        filtered = _sortMode switch
        {
            1 => filtered.OrderByDescending(a => a.SizeBytes ?? -1L)
                .ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase),
            2 => filtered.OrderBy(a => SourceLabel(a.Source), StringComparer.OrdinalIgnoreCase)
                .ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase),
            3 => filtered.OrderBy(a => !a.IsProtected && UninstallPlanner.Plan(a).CanRun ? 0 : 1)
                .ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase),
            _ => filtered.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase),
        };

        _visibleEntries = filtered.ToList();

        string updatedSuffix = _services.InstalledApps.SavedAt is DateTimeOffset s
            ? $" · Updated {s.ToLocalTime():HH:mm}"
            : string.Empty;
        _subtitle.Text = q.Length > 0
            ? $"Showing {_visibleEntries.Count} match(es) across all {allApps.Count} installed apps{updatedSuffix}"
            : $"{total} apps shown ({allApps.Count} total){updatedSuffix}";
        _subtitle.Foreground = Theme.Muted;

        var batchByKey = _services.Queue.CurrentBatch
            .GroupBy(i => i.Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Last(), StringComparer.OrdinalIgnoreCase);

        var listItems = new List<ListItem>(_visibleEntries.Count + 1);
        foreach (var app in _visibleEntries)
        {
            batchByKey.TryGetValue(app.Key, out var active);
            AppRowState state = AppRowState.Ready;
            string? phase = null;
            int? pct = null;
            string? err = null;

            if (active is not null)
            {
                switch (active.State)
                {
                    case ActionState.Waiting:
                        state = AppRowState.Waiting;
                        break;
                    case ActionState.Working:
                        state = AppRowState.Working;
                        phase = active.Phase ?? "Removing";
                        pct = active.Percent;
                        break;
                    case ActionState.Failed:
                        state = AppRowState.Failed;
                        err = active.Message;
                        break;
                }
            }

            var plan = app.IsProtected ? null : UninstallPlanner.Plan(app);
            bool canRemove = !app.IsProtected && (plan?.CanRun == true);
            string? sizeTag = FormatSize(app.SizeBytes);
            string baseSource = app.IsProtected ? "Protected" : SourceLabel(app.Source);
            string sourceDisplay = sizeTag is not null ? $"{sizeTag} · {baseSource}" : baseSource;

            listItems.Add(new RowItem(new AppRowModel
            {
                Key = app.Key,
                Name = app.Name,
                Publisher = app.Publisher ?? SourceLabel(app.Source),
                FromVersion = app.Version,
                ToVersion = app.UpdateVersion,
                SourceLabel = sourceDisplay,
                State = state,
                Phase = phase,
                Percent = pct,
                ErrorText = err,
                CanSelect = false,
                ActionLabel = app.IsProtected ? "Protected" : (canRemove ? "Remove" : "Open Settings"),
            }));
        }

        _list.SetItems(listItems);
    }

    private void RebuildSourcePills(int total, int removable, int cat, int store, int direct, int scoop, int choco)
    {
        _sourcePills.Children.Clear();
        AddPill("All", total, null, removableOnly: false);
        AddRemovablePill(removable);
        AddPill("Microsoft catalog", cat, AppSource.MicrosoftCatalog, removableOnly: false);
        AddPill("Microsoft Store", store, AppSource.MicrosoftStore, removableOnly: false);
        AddPill("Installed directly", direct, AppSource.InstalledDirectly, removableOnly: false);
        if (scoop > 0 || _services.Scoop.IsAvailable)
        {
            AddPill("Scoop", scoop, AppSource.Scoop, removableOnly: false);
        }
        if (choco > 0 || _services.Chocolatey.IsAvailable)
        {
            AddPill("Chocolatey", choco, AppSource.Chocolatey, removableOnly: false);
        }
    }

    private void AddPill(string label, int count, AppSource? filter, bool removableOnly)
    {
        bool active = !_removableOnly && _sourceFilter == filter;
        var btn = Chrome.PillButton($"{label} ({count})", active);
        btn.Click += (_, _) =>
        {
            _removableOnly = removableOnly;
            _sourceFilter = filter;
            Rebuild();
        };
        _sourcePills.Children.Add(btn);
    }

    private void AddRemovablePill(int count)
    {
        var btn = Chrome.PillButton($"Removable ({count})", _removableOnly);
        btn.Click += (_, _) =>
        {
            _removableOnly = !_removableOnly;
            if (_removableOnly)
            {
                _sourceFilter = null;
            }
            Rebuild();
        };
        _sourcePills.Children.Add(btn);
    }

    private async Task OnRowActionAsync(string key, RowAction action)
    {
        if (action == RowAction.Cancel)
        {
            var running = _services.Queue.CurrentBatch.FirstOrDefault(i =>
                string.Equals(i.Key, key, StringComparison.OrdinalIgnoreCase)
                && i.State is ActionState.Waiting or ActionState.Working);
            if (running is not null)
            {
                _services.Queue.Cancel(running.Id);
            }
            return;
        }

        if (action is not (RowAction.Update or RowAction.Retry))
        {
            return;
        }

        var app = _visibleEntries.FirstOrDefault(a => string.Equals(a.Key, key, StringComparison.OrdinalIgnoreCase));
        if (app is null)
        {
            return;
        }

        var plan = UninstallPlanner.Plan(app);
        if (!plan.CanRun)
        {
            var openSettings = await ConfirmDialog.ShowAsync(XamlRoot, new ConfirmRequest(
                Title: app.Name,
                Body: plan.SummaryText,
                Apps: null,
                Note: plan.RefusalReason,
                MainButton: "Open Windows Settings",
                Danger: false,
                TileName: app.Name)).ConfigureAwait(true);

            if (openSettings)
            {
                await Launcher.LaunchUriAsync(new Uri("ms-settings:appsfeatures"));
            }
            return;
        }

        var confirm = await ConfirmDialog.ShowAsync(XamlRoot, new ConfirmRequest(
            Title: $"Remove {app.Name}?",
            Body: plan.SummaryText,
            Apps: null,
            Note: "Your documents, photos, and other personal files stay on this PC.",
            MainButton: "Remove",
            Danger: true,
            TileName: app.Name)).ConfigureAwait(true);

        if (confirm)
        {
            _services.Uninstaller.Enqueue(app, plan);
        }
    }

    private void BindRowIcon(AppRow row, AppRowModel model)
    {
        var app = _visibleEntries.FirstOrDefault(a => string.Equals(a.Key, model.Key, StringComparison.OrdinalIgnoreCase));
        if (app is null) return;

        int ticket = row.Icon.CurrentTicket;
        var cached = _services.Icons.TryGetCachedPath(app.Key);
        if (cached is not null)
        {
            var img = IconService.LoadImageSource(cached, 32);
            if (img is not null)
            {
                row.Icon.SetImage(ticket, img);
                return;
            }
        }

        _ = Task.Run(async () =>
        {
            var path = await _services.Icons.ResolveInstalledAsync(app, CancellationToken.None).ConfigureAwait(false);
            if (path is null) return;
            _services.Post(() =>
            {
                var img = IconService.LoadImageSource(path, 32);
                if (img is not null)
                {
                    row.Icon.SetImage(ticket, img);
                }
            });
        });
    }

    private void ExportInstalledAppsList()
    {
        try
        {
            var export = AppListExporter.BuildExport(_services.InstalledApps.Apps, DateTimeOffset.Now);
            var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            var fileName = $"PatchMate-Apps-Backup-{DateTime.Now:yyyy-MM-dd}.json";
            var path = Path.Combine(docs, fileName);
            File.WriteAllText(path, export.Json);
            _subtitle.Text = $"Exported {export.Count} catalog app IDs to Documents\\{fileName}";
            _subtitle.Foreground = Theme.HealthyText;
        }
        catch (Exception ex)
        {
            _subtitle.Text = $"Could not export app list: {ex.Message}";
            _subtitle.Foreground = Theme.CriticalText;
        }
    }

    private static string? FormatSize(long? bytes)
    {
        if (bytes is not > 0) return null;
        double mb = bytes.Value / (1024.0 * 1024.0);
        return mb >= 1024 ? $"{mb / 1024.0:0.0} GB" : $"{Math.Max(1, (long)Math.Round(mb))} MB";
    }

    private static string SourceLabel(AppSource source) => source switch
    {
        AppSource.MicrosoftCatalog => "Microsoft catalog",
        AppSource.MicrosoftStore => "Microsoft Store",
        AppSource.Scoop => "Scoop",
        AppSource.Chocolatey => "Chocolatey",
        _ => "Installed directly",
    };
}
