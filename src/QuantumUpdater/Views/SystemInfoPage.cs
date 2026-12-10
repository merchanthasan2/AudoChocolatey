using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using QuantumUpdater.Services;
using QuantumUpdater.Services.Catalog;
using QuantumUpdater.Services.Winget;
using Windows.ApplicationModel.DataTransfer;

namespace QuantumUpdater.Views;

/// <summary>
/// Full-page CPU-Z / GPU-Z / HWiNFO-style System Information tab with per-card Copy,
/// Copy Full Report, Copy JSON, Save .txt, and 1-click installation of popular PC diagnostic tools.
/// </summary>
public sealed class SystemInfoPage : UserControl
{
    private static readonly (string Id, string Name, string Publisher, string Homepage, string Summary)[] DiagnosticApps =
    [
        ("CPUID.CPU-Z", "CPU-Z", "CPUID", "https://www.cpuid.com/softwares/cpu-z.html", "Detailed CPU, motherboard chipset, SPD memory timings, and cache telemetry."),
        ("TechPowerUp.GPU-Z", "GPU-Z", "TechPowerUp", "https://www.techpowerup.com/gpuz/", "Graphics card BIOS, VRAM type, clock speeds, and thermal sensors."),
        ("REALiX.HWiNFO", "HWiNFO", "REALiX", "https://www.hwinfo.com/", "Deep sensor suite for CPU package temps, motherboard EC fans, VRMs, and NVMe SMART."),
        ("CrystalDewWorld.CrystalDiskInfo", "CrystalDiskInfo", "Crystal Dew World", "https://crystalmark.info/en/software/crystaldiskinfo/", "Real-time SSD/HDD SMART health, wear level, and drive temperature."),
        ("Rem0o.FanControl", "FanControl", "Rem0o", "https://getfancontrol.com/", "Custom GPU, case, and CPU fan curve controller for Windows."),
        ("Net.NetSpeedBoss", "NetSpeed Boss", "Quantum Step", "https://merchanthasan2.github.io/NetSpeedBoss/", "Live taskbar download/upload speed meter, Bufferbloat & DNS diagnostics."),
    ];

    private readonly AppServices _services;
    private readonly StackPanel _sectionsHost;
    private readonly Button _copyAllBtn;
    private readonly Button _copyJsonBtn;
    private readonly Button _refreshBtn;
    private readonly TextBlock _statusText;
    private HardwareReport _report;

    public SystemInfoPage(AppServices services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        Background = Theme.Canvas;

        _report = HardwareInfoService.Collect();

        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };

        var root = new StackPanel { Spacing = 16, Padding = new Thickness(0, 0, 12, 28) };

        // Header + full-page copy controls
        var head = new Grid { ColumnSpacing = 12 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var left = new StackPanel { Spacing = 4 };
        left.Children.Add(Chrome.PageTitle("System Info"));
        _statusText = Chrome.Caption($"Captured {_report.CapturedAt:HH:mm:ss} on {_report.ComputerName} · All specifications are selectable and ready to copy.");
        left.Children.Add(_statusText);
        Grid.SetColumn(left, 0);
        head.Children.Add(left);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Bottom };
        _copyAllBtn = Chrome.Action("Copy Full Page");
        _copyAllBtn.Click += (_, _) => CopyWithFeedback(HardwareInfoService.FormatFullTextReport(_report), _copyAllBtn, "Full hardware report copied to clipboard.");

        _copyJsonBtn = Chrome.SecondaryButton("Copy JSON");
        _copyJsonBtn.Click += (_, _) => CopyWithFeedback(HardwareInfoService.FormatJsonReport(_report), _copyJsonBtn, "JSON hardware report copied to clipboard.");

        var saveBtn = Chrome.SecondaryButton("Save .txt");
        saveBtn.Click += (_, _) => SaveTextReport();

        _refreshBtn = Chrome.SecondaryButton("Refresh");
        _refreshBtn.Click += async (_, _) => await RefreshAsync().ConfigureAwait(true);

        actions.Children.Add(_copyAllBtn);
        actions.Children.Add(_copyJsonBtn);
        actions.Children.Add(saveBtn);
        actions.Children.Add(_refreshBtn);
        Grid.SetColumn(actions, 1);
        head.Children.Add(actions);
        root.Children.Add(head);

        _sectionsHost = new StackPanel { Spacing = 14 };
        root.Children.Add(_sectionsHost);
        RenderReport();

        // Popular PC Hardware & Sensor Apps section
        root.Children.Add(BuildPopularDiagnosticToolsCard());

        scroll.Content = root;
        Content = scroll;
    }

    public async Task RefreshAsync()
    {
        _refreshBtn.IsEnabled = false;
        _statusText.Text = "Reading SMBIOS, memory DIMMs, GPU adapters, cooling sensors, and drives…";
        try
        {
            _report = await Task.Run(HardwareInfoService.Collect).ConfigureAwait(true);
            RenderReport();
            _statusText.Text = $"Refreshed {_report.CapturedAt:HH:mm:ss} on {_report.ComputerName}.";
            _statusText.Foreground = Theme.HealthyText;
        }
        finally
        {
            _refreshBtn.IsEnabled = true;
        }
    }

    private void RenderReport()
    {
        _sectionsHost.Children.Clear();

        // Quick Overview Strip
        var overview = new Grid { ColumnSpacing = 12, RowSpacing = 12 };
        overview.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        overview.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        overview.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        AddStatBox(overview, 0, "Processor", _report.Processor.Summary);
        AddStatBox(overview, 1, "Memory & GPU", $"{_report.Memory.Summary}\n{_report.Graphics.Summary}");
        AddStatBox(overview, 2, "Cooling & Storage", $"{_report.CoolingAndSensors.Summary}\n{_report.Storage.Summary}");
        _sectionsHost.Children.Add(overview);

        // Two-column hardware section layout for high density without crowding
        var pairs = new[]
        {
            (_report.Processor, _report.MotherboardAndBios),
            (_report.Memory, _report.Graphics),
            (_report.CoolingAndSensors, _report.Storage),
            (_report.NetworkAndPower, _report.OperatingSystem),
        };

        foreach (var (leftSection, rightSection) in pairs)
        {
            var row = new Grid { ColumnSpacing = 14 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var leftCard = BuildHardwareCard(leftSection);
            var rightCard = BuildHardwareCard(rightSection);
            Grid.SetColumn(leftCard, 0);
            Grid.SetColumn(rightCard, 1);
            row.Children.Add(leftCard);
            row.Children.Add(rightCard);
            _sectionsHost.Children.Add(row);
        }
    }

    private Border BuildHardwareCard(HardwareSection section)
    {
        var stack = new StackPanel { Spacing = 10 };

        var top = new Grid { ColumnSpacing = 8 };
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var title = new TextBlock
        {
            Text = section.Title,
            FontFamily = Chrome.Font,
            FontSize = 15.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = Theme.Text,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var copyBtn = Chrome.GhostButton("Copy");
        copyBtn.Click += (_, _) => CopyWithFeedback(
            HardwareInfoService.FormatSectionText(section),
            copyBtn,
            $"Copied {section.Title} to clipboard.");

        Grid.SetColumn(title, 0);
        Grid.SetColumn(copyBtn, 1);
        top.Children.Add(title);
        top.Children.Add(copyBtn);
        stack.Children.Add(top);

        var grid = new Grid { RowSpacing = 7, ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(155) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        for (int i = 0; i < section.Facts.Count; i++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var k = new TextBlock
            {
                Text = section.Facts[i].Label,
                FontFamily = Chrome.Font,
                FontSize = 12.5,
                Foreground = Theme.Muted,
                TextWrapping = TextWrapping.Wrap,
            };
            var v = new TextBlock
            {
                Text = section.Facts[i].Value,
                FontFamily = Chrome.Font,
                FontSize = 12.5,
                Foreground = Theme.Text,
                TextWrapping = TextWrapping.Wrap,
                IsTextSelectionEnabled = true,
            };
            Grid.SetRow(k, i);
            Grid.SetColumn(k, 0);
            Grid.SetRow(v, i);
            Grid.SetColumn(v, 1);
            grid.Children.Add(k);
            grid.Children.Add(v);
        }

        stack.Children.Add(grid);
        var card = Chrome.Card(stack);
        card.Margin = new Thickness(0);
        return card;
    }

    private UIElement BuildPopularDiagnosticToolsCard()
    {
        var stack = new StackPanel { Spacing = 10 };
        stack.Children.Add(new TextBlock
        {
            Text = "Popular PC Diagnostics & Sensor Apps",
            FontFamily = Chrome.Font,
            FontSize = Theme.SectionSize,
            FontWeight = FontWeights.SemiBold,
            Foreground = Theme.Text,
        });
        stack.Children.Add(Chrome.Line(
            "Install trusted community diagnostics directly via DeskVerve for deeper VRM voltages, GPU hotspot temps, and custom fan curves.",
            Theme.Muted));

        var grid = new Grid { ColumnSpacing = 10, RowSpacing = 10 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        for (int i = 0; i < DiagnosticApps.Length; i++)
        {
            if (i % 2 == 0)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            }

            var (id, name, publisher, homepage, summary) = DiagnosticApps[i];
            var installed = _services.InstalledApps.FindByCatalogIdOrName(id, name);

            var rowGrid = new Grid { ColumnSpacing = 10 };
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var meta = new StackPanel { Spacing = 2 };
            meta.Children.Add(new TextBlock
            {
                Text = $"{name} · {publisher}",
                FontFamily = Chrome.Font,
                FontSize = 13.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = Theme.Text,
            });
            meta.Children.Add(Chrome.Caption(summary));
            Grid.SetColumn(meta, 0);

            var item = _services.Catalog.RefreshItemState(new MarketplaceItem(
                CatalogId: id,
                Name: name,
                Publisher: publisher,
                Version: installed?.Version ?? "Latest",
                SourceLabel: "Microsoft catalog",
                Summary: summary,
                Category: "utilities",
                IsPopular: true,
                State: installed is not null ? MarketplaceItemState.Installed : MarketplaceItemState.Install,
                InstalledVersion: installed?.Version,
                UpdateVersion: installed?.UpdateVersion,
                SourceKind: CatalogSourceKind.Winget,
                Homepage: homepage));

            var btn = item.State == MarketplaceItemState.Installed
                ? Chrome.SecondaryButton("Installed")
                : Chrome.Action("Install");
            btn.IsEnabled = item.State != MarketplaceItemState.Installed;
            btn.VerticalAlignment = VerticalAlignment.Center;
            btn.Click += (_, _) =>
            {
                _services.Catalog.EnqueueInstall(item);
                btn.Content = "Queued";
                btn.IsEnabled = false;
                _statusText.Text = $"Queued {name} install in the activity bar below.";
                _statusText.Foreground = Theme.AccentText;
            };
            Grid.SetColumn(btn, 1);

            rowGrid.Children.Add(meta);
            rowGrid.Children.Add(btn);

            var subCard = new Border
            {
                Background = Theme.Subtle,
                BorderBrush = Theme.Stroke,
                BorderThickness = new Thickness(1),
                CornerRadius = Theme.RadiusSmall,
                Padding = new Thickness(12, 10, 12, 10),
                Child = rowGrid,
            };
            Grid.SetRow(subCard, i / 2);
            Grid.SetColumn(subCard, i % 2);
            grid.Children.Add(subCard);
        }

        stack.Children.Add(grid);
        return Chrome.Card(stack);
    }

    private static void AddStatBox(Grid grid, int col, string title, string value)
    {
        var s = new StackPanel { Spacing = 4 };
        s.Children.Add(Chrome.Caption(title));
        s.Children.Add(new TextBlock
        {
            Text = value,
            FontFamily = Chrome.Font,
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = Theme.Text,
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true,
        });
        var card = Chrome.Card(s);
        card.Margin = new Thickness(0);
        Grid.SetColumn(card, col);
        grid.Children.Add(card);
    }

    private void CopyWithFeedback(string text, Button button, string statusMsg)
    {
        var dp = new DataPackage();
        dp.SetText(text);
        Clipboard.SetContent(dp);

        _statusText.Text = statusMsg;
        _statusText.Foreground = Theme.HealthyText;

        var original = button.Content;
        button.Content = "Copied!";
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.6) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (Equals(button.Content, "Copied!"))
            {
                button.Content = original;
            }
        };
        timer.Start();
    }

    private void SaveTextReport()
    {
        try
        {
            var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            var file = $"DeskVerve-SystemInfo-{Environment.MachineName}-{DateTime.Now:yyyy-MM-dd}.txt";
            var path = Path.Combine(docs, file);
            File.WriteAllText(path, HardwareInfoService.FormatFullTextReport(_report));
            _statusText.Text = $"Saved full system report to Documents\\{file}";
            _statusText.Foreground = Theme.HealthyText;
        }
        catch (Exception ex)
        {
            _statusText.Text = $"Could not save report: {ex.Message}";
            _statusText.Foreground = Theme.CriticalText;
        }
    }
}
