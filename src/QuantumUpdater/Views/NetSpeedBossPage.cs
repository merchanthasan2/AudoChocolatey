using System.Diagnostics;
using System.Net;
using System.Text.Json;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using QuantumUpdater.Models;
using QuantumUpdater.Services;
using QuantumUpdater.Services.Catalog;
using QuantumUpdater.Services.Winget;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;

namespace QuantumUpdater.Views;

/// <summary>
/// Dedicated NetSpeed Boss &amp; Quantum Step Products page.
/// Dynamically queries live store availability (Microsoft Store, WinGet, Scoop, Chocolatey, GitHub Releases)
/// and installs or updates directly through DeskVerve's action queue.
/// </summary>
public sealed class NetSpeedBossPage : UserControl
{
    private const string StoreId = "9NP6V92XWLSH";
    private const string WingetId = "Net.NetSpeedBoss";
    private const string ScoopId = "netspeedboss";
    private const string ScoopBucketUrl = "https://github.com/merchanthasan2/scoop-bucket";
    private const string ChocoId = "netspeedboss";
    private const string WebsiteUrl = "https://merchanthasan2.github.io/NetSpeedBoss/";
    private const string GitHubRepoUrl = "https://github.com/merchanthasan2/NetSpeedBoss";
    private const string ReleasesUrl = "https://github.com/merchanthasan2/NetSpeedBoss/releases";
    private const string LatestSetupUrl = "https://github.com/merchanthasan2/NetSpeedBoss/releases/latest/download/NetSpeedBoss-Setup.exe";
    private const string LatestReleaseApi = "https://api.github.com/repos/merchanthasan2/NetSpeedBoss/releases/latest";
    private const string QuantumStepUrl = "https://quantumstep.in";
    private const long MaxInstallerBytes = 150L * 1024 * 1024;
    private const int MaxRedirects = 4;

    private static readonly FontFamily MonoFont = new("Cascadia Mono, Consolas");
    private static readonly HttpClient GitHubHttp = CreateGitHubClient();
    private static readonly HttpClient DownloadHttp = CreateDownloadClient();

    private readonly AppServices _services;
    private readonly CancellationTokenSource _cts = new();

    private readonly Border _statusPill;
    private readonly TextBlock _statusPillText;
    private readonly TextBlock _versionSummary;
    private readonly TextBlock _actionNote;
    private readonly Button _autoInstallBtn;
    private readonly Button _refreshStoresBtn;

    private readonly TextBlock _storeStatusText;
    private readonly Button _storeInstallBtn;
    private readonly TextBlock _wingetStatusText;
    private readonly Button _wingetInstallBtn;
    private readonly TextBlock _scoopStatusText;
    private readonly Button _scoopInstallBtn;
    private readonly TextBlock _chocoStatusText;
    private readonly Button _chocoInstallBtn;
    private readonly Button _setupDownloadBtn;
    private readonly Button _portableDownloadBtn;

    private readonly TextBlock _selfUpdateStatus;
    private readonly Button _selfUpdateApplyBtn;
    private UpdateCheckResult? _patchMateUpdateCheck;

    private string _latestTagVersion = "1.4.1";
    private string _setupDownloadUrl = LatestSetupUrl;
    private string? _portableUrl;
    private string? _releaseHtmlUrl;
    private MarketplaceItem? _storeLiveItem;
    private MarketplaceItem? _wingetLiveItem;
    private MarketplaceItem? _scoopLiveItem;
    private MarketplaceItem? _chocoLiveItem;

    public NetSpeedBossPage(AppServices services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        Background = Theme.Canvas;

        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };

        var root = new StackPanel { Spacing = 18, Padding = new Thickness(0, 0, 12, 28) };

        // Header
        var head = new Grid { ColumnSpacing = 12 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var titleStack = new StackPanel { Spacing = 4 };
        titleStack.Children.Add(Chrome.PageTitle("NetSpeed Boss & Our Products"));
        titleStack.Children.Add(Chrome.Line("Apps engineered by Quantum Step — check live store availability and install directly from PatchMate."));
        Grid.SetColumn(titleStack, 0);
        head.Children.Add(titleStack);

        var siteBtn = Chrome.SecondaryButton("Visit quantumstep.in");
        siteBtn.VerticalAlignment = VerticalAlignment.Center;
        siteBtn.Click += async (_, _) => await OpenExternalAsync(QuantumStepUrl).ConfigureAwait(true);
        Grid.SetColumn(siteBtn, 1);
        head.Children.Add(siteBtn);
        root.Children.Add(head);

        // Hero showcase card (responsive 2-column layout so action buttons never clip)
        var heroGrid = new Grid { ColumnSpacing = 20 };
        heroGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.35, GridUnitType.Star) });
        heroGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var leftCol = new StackPanel { Spacing = 12 };
        var brandRow = new Grid { ColumnSpacing = 14 };
        brandRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        brandRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var nsbIconFrame = new Border
        {
            Width = 60,
            Height = 60,
            CornerRadius = new CornerRadius(14),
            Background = Theme.PrimaryBg,
            BorderBrush = Theme.StrokeStrong,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(6),
            Child = BrandAssets.LoadImage("netspeedboss-icon.png", 46, 46, 256),
        };
        Grid.SetColumn(nsbIconFrame, 0);
        brandRow.Children.Add(nsbIconFrame);

        var brandMeta = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        _statusPillText = new TextBlock
        {
            Text = "Checking stores…",
            FontFamily = Chrome.Font,
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = Theme.AccentText,
        };
        _statusPill = new Border
        {
            Background = Theme.AccentChip,
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 2, 8, 2),
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = _statusPillText,
        };
        brandMeta.Children.Add(_statusPill);
        brandMeta.Children.Add(new TextBlock
        {
            Text = "NetSpeed Boss",
            FontFamily = Chrome.Font,
            FontSize = 22,
            FontWeight = FontWeights.SemiBold,
            Foreground = Theme.Text,
        });
        _versionSummary = Chrome.Caption("Quantum Step · Windows 10 & 11 (x64 & ARM64) · MIT Open Source");
        brandMeta.Children.Add(_versionSummary);
        Grid.SetColumn(brandMeta, 1);
        brandRow.Children.Add(brandMeta);
        leftCol.Children.Add(brandRow);

        leftCol.Children.Add(Chrome.Line(
            "Your live internet download and upload speed right on the Windows taskbar. Track per-app traffic, block bandwidth hogs in Windows Firewall, monitor multi-WAN adapters, run Bufferbloat & DNS diagnostics, inspect Wi-Fi channels, and display an in-game HUD overlay.",
            Theme.Muted));

        var highlights = new Grid { ColumnSpacing = 12, RowSpacing = 6 };
        highlights.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        highlights.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        AddFeatureBullet(highlights, 0, 0, "Taskbar & floating speed meters");
        AddFeatureBullet(highlights, 0, 1, "Live per-app Firewall control");
        AddFeatureBullet(highlights, 1, 0, "Bufferbloat Doctor & Speedtest");
        AddFeatureBullet(highlights, 1, 1, "Gaming HUD overlay & Display DDC/CI");
        leftCol.Children.Add(highlights);

        // Split hero actions cleanly across two rows so nothing overflows narrow widths
        var heroActionsStack = new StackPanel { Spacing = 8, Margin = new Thickness(0, 4, 0, 0) };
        var primaryActionsRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        _autoInstallBtn = Chrome.Action("Install from best store");
        _autoInstallBtn.Click += (_, _) => InstallBestAvailable();

        _refreshStoresBtn = Chrome.SecondaryButton("Refresh stores");
        _refreshStoresBtn.Click += async (_, _) => await RefreshAvailabilityAsync().ConfigureAwait(true);

        primaryActionsRow.Children.Add(_autoInstallBtn);
        primaryActionsRow.Children.Add(_refreshStoresBtn);

        var linksRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var webBtn = Chrome.SecondaryButton("Official Website");
        webBtn.Click += async (_, _) => await OpenExternalAsync(WebsiteUrl).ConfigureAwait(true);
        var githubBtn = Chrome.SecondaryButton("GitHub Repo");
        githubBtn.Click += async (_, _) => await OpenExternalAsync(GitHubRepoUrl).ConfigureAwait(true);
        var relPageBtn = Chrome.GhostButton("Release Notes");
        relPageBtn.Click += async (_, _) => await OpenExternalAsync(_releaseHtmlUrl ?? ReleasesUrl).ConfigureAwait(true);
        linksRow.Children.Add(webBtn);
        linksRow.Children.Add(githubBtn);
        linksRow.Children.Add(relPageBtn);

        heroActionsStack.Children.Add(primaryActionsRow);
        heroActionsStack.Children.Add(linksRow);
        leftCol.Children.Add(heroActionsStack);

        _actionNote = Chrome.Caption("");
        _actionNote.Visibility = Visibility.Collapsed;
        _actionNote.Foreground = Theme.AccentText;
        leftCol.Children.Add(_actionNote);

        Grid.SetColumn(leftCol, 0);
        heroGrid.Children.Add(leftCol);

        var previewImage = BrandAssets.LoadImage("netspeedboss-dashboard.png", 360, null, 900);
        previewImage.Width = double.NaN;
        previewImage.MaxWidth = 360;
        previewImage.Stretch = Stretch.Uniform;

        var shotBorder = new Border
        {
            CornerRadius = Theme.RadiusLarge,
            BorderBrush = Theme.StrokeStrong,
            BorderThickness = new Thickness(1),
            Background = Theme.PrimaryBg,
            MaxWidth = 360,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Child = previewImage,
        };
        Grid.SetColumn(shotBorder, 1);
        heroGrid.Children.Add(shotBorder);
        root.Children.Add(Chrome.Card(heroGrid));

        // Available Stores & Direct Installer Grid
        root.Children.Add(new TextBlock
        {
            Text = "Available stores & installers for NetSpeed Boss",
            FontFamily = Chrome.Font,
            FontSize = Theme.SectionSize,
            FontWeight = FontWeights.SemiBold,
            Foreground = Theme.Text,
        });

        var storeGrid = new Grid { ColumnSpacing = 12, RowSpacing = 12 };
        storeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        storeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        storeGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        storeGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        storeGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        (_storeStatusText, _storeInstallBtn) = BuildStoreCard(
            storeGrid, 0, 0,
            "Microsoft Store",
            $"Store ID: {StoreId}",
            "Official Microsoft Store MSIX package by Quantum Step with automatic Store updates.",
            "Install via Store",
            () => InstallStoreItem(_storeLiveItem, new MarketplaceItem(
                StoreId, "NetSpeed Boss", "Quantum Step", _latestTagVersion, "Microsoft Store",
                "Live taskbar internet speed monitor", "utilities", true, MarketplaceItemState.Install, null, null,
                CatalogSourceKind.Store, Homepage: WebsiteUrl, License: "MIT")),
            "Open Store app",
            async _ => await OpenExternalAsync($"ms-windows-store://pdp/?productid={StoreId}").ConfigureAwait(true));

        (_wingetStatusText, _wingetInstallBtn) = BuildStoreCard(
            storeGrid, 0, 1,
            "WinGet (Windows Package Manager)",
            $"winget install {WingetId}",
            "Official Windows Package Manager feed (Per-user Inno Setup installer, no admin prompt).",
            "Install via WinGet",
            () => InstallStoreItem(_wingetLiveItem, new MarketplaceItem(
                WingetId, "NetSpeed Boss", "Quantum Step", _latestTagVersion, "Microsoft catalog",
                "Live taskbar internet speed monitor", "utilities", true, MarketplaceItemState.Install, null, null,
                CatalogSourceKind.Winget, Homepage: WebsiteUrl, License: "MIT")),
            "Copy command",
            btn => CopyCommandWithFeedback($"winget install {WingetId}", btn));

        (_scoopStatusText, _scoopInstallBtn) = BuildStoreCard(
            storeGrid, 1, 0,
            "Scoop (Official Quantum Step Bucket)",
            $"scoop install {ScoopId}",
            "Installs from github.com/merchanthasan2/scoop-bucket right inside PatchMate.",
            "Install via Scoop",
            () => InstallStoreItem(_scoopLiveItem, new MarketplaceItem(
                ScoopId, "NetSpeed Boss", "Quantum Step", _latestTagVersion, "Scoop · netspeedboss",
                "Live taskbar internet speed monitor", "utilities", true, MarketplaceItemState.Install, null, null,
                CatalogSourceKind.Scoop, ScoopId, ScoopBucketUrl, WebsiteUrl, "MIT")),
            "Copy command",
            btn => CopyCommandWithFeedback($"scoop bucket add netspeedboss {ScoopBucketUrl}; scoop install {ScoopId}", btn));

        (_chocoStatusText, _chocoInstallBtn) = BuildStoreCard(
            storeGrid, 1, 1,
            "Chocolatey",
            $"choco install {ChocoId}",
            "Chocolatey package channel for automated Windows deployments.",
            "Install via Chocolatey",
            () => InstallStoreItem(_chocoLiveItem, new MarketplaceItem(
                ChocoId, "NetSpeed Boss", "Quantum Step", _latestTagVersion, "Chocolatey",
                "Live taskbar internet speed monitor", "utilities", true, MarketplaceItemState.Install, null, null,
                CatalogSourceKind.Chocolatey, Homepage: WebsiteUrl, License: "MIT")),
            "Package page",
            async _ => await OpenExternalAsync("https://community.chocolatey.org/packages/netspeedboss").ConfigureAwait(true));

        // Direct GitHub Release card spanning row 2 — installs Setup.exe directly inside PatchMate!
        var releaseStack = new StackPanel { Spacing = 8 };
        releaseStack.Children.Add(new TextBlock
        {
            Text = "Direct Download & In-App Installer (GitHub Releases)",
            FontFamily = Chrome.Font,
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            Foreground = Theme.Text,
        });
        releaseStack.Children.Add(Chrome.Line(
            "Download and run the official NetSpeedBoss-Setup.exe silently inside PatchMate, or open Portable ZIP releases in your browser.",
            Theme.Muted));

        var relBtns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        _setupDownloadBtn = Chrome.Action("Install v1.4.1 Setup.exe");
        _setupDownloadBtn.Click += (_, _) => EnqueueDirectSetupInstall();

        _portableDownloadBtn = Chrome.SecondaryButton("Portable ZIP / GitHub Releases");
        _portableDownloadBtn.Click += async (_, _) => await OpenExternalAsync(_portableUrl ?? _releaseHtmlUrl ?? ReleasesUrl).ConfigureAwait(true);

        relBtns.Children.Add(_setupDownloadBtn);
        relBtns.Children.Add(_portableDownloadBtn);
        releaseStack.Children.Add(relBtns);

        var releaseCard = Chrome.Card(releaseStack);
        releaseCard.Margin = new Thickness(0);
        Grid.SetRow(releaseCard, 2);
        Grid.SetColumnSpan(releaseCard, 2);
        storeGrid.Children.Add(releaseCard);
        root.Children.Add(storeGrid);

        // Other Quantum Step Products section
        root.Children.Add(new TextBlock
        {
            Text = "More from Quantum Step",
            FontFamily = Chrome.Font,
            FontSize = Theme.SectionSize,
            FontWeight = FontWeights.SemiBold,
            Foreground = Theme.Text,
        });

        var dvCardGrid = new Grid { ColumnSpacing = 14 };
        dvCardGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        dvCardGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        dvCardGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var dvLogoBox = new Border
        {
            Width = 48,
            Height = 48,
            CornerRadius = Theme.RadiusSmall,
            Background = Theme.Subtle,
            BorderBrush = Theme.Stroke,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(6),
            Child = BrandAssets.Emblem(34),
        };
        Grid.SetColumn(dvLogoBox, 0);
        dvCardGrid.Children.Add(dvLogoBox);

        var dvInfo = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        dvInfo.Children.Add(new TextBlock
        {
            Text = $"PatchMate · v{AppVersion.Label}",
            FontFamily = Chrome.Font,
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            Foreground = Theme.Text,
        });
        dvInfo.Children.Add(Chrome.Line(
            "Windows software updater, multi-store app installer (WinGet, Microsoft Store, Scoop, Chocolatey), and disk maintenance suite by Quantum Step.",
            Theme.Muted));
        _selfUpdateStatus = Chrome.Caption("You are running PatchMate on this PC.");
        dvInfo.Children.Add(_selfUpdateStatus);
        Grid.SetColumn(dvInfo, 1);
        dvCardGrid.Children.Add(dvInfo);

        var dvRight = new StackPanel { Spacing = 6, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
        var dvBtnRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var checkSelfBtn = Chrome.SecondaryButton("Check self-update");
        checkSelfBtn.Click += async (_, _) => await CheckPatchMateSelfUpdateAsync().ConfigureAwait(true);

        _selfUpdateApplyBtn = Chrome.Action("Update PatchMate");
        _selfUpdateApplyBtn.Visibility = Visibility.Collapsed;
        _selfUpdateApplyBtn.Click += (_, _) => QueuePatchMateSelfUpdate();

        var qsLinkBtn = Chrome.GhostButton("quantumstep.in");
        qsLinkBtn.Click += async (_, _) => await OpenExternalAsync(QuantumStepUrl).ConfigureAwait(true);

        dvBtnRow.Children.Add(checkSelfBtn);
        dvBtnRow.Children.Add(_selfUpdateApplyBtn);
        dvBtnRow.Children.Add(qsLinkBtn);
        dvRight.Children.Add(dvBtnRow);
        Grid.SetColumn(dvRight, 2);
        dvCardGrid.Children.Add(dvRight);
        root.Children.Add(Chrome.Card(dvCardGrid));

        scroll.Content = root;
        Content = scroll;

        Loaded += (_, _) => _ = RefreshAvailabilityAsync();
        Unloaded += (_, _) => _cts.Cancel();
    }

    private (TextBlock Status, Button PrimaryBtn) BuildStoreCard(
        Grid grid,
        int row,
        int col,
        string title,
        string idLine,
        string description,
        string installLabel,
        Action onInstall,
        string secondaryLabel,
        Action<Button> onSecondary)
    {
        var stack = new StackPanel { Spacing = 8 };
        stack.Children.Add(new TextBlock
        {
            Text = title,
            FontFamily = Chrome.Font,
            FontSize = 15.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = Theme.Text,
            TextWrapping = TextWrapping.Wrap,
        });
        stack.Children.Add(new TextBlock
        {
            Text = idLine,
            FontFamily = MonoFont,
            FontSize = 12,
            Foreground = Theme.AccentText,
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true,
        });
        stack.Children.Add(Chrome.Line(description, Theme.Muted));

        var status = Chrome.Caption("Checking catalog…");
        status.TextWrapping = TextWrapping.Wrap;
        stack.Children.Add(status);

        var btns = new Grid { ColumnSpacing = 8, Margin = new Thickness(0, 4, 0, 0) };
        btns.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        btns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var primary = Chrome.Action(installLabel);
        primary.Padding = new Thickness(12, 7, 12, 7);
        primary.Click += (_, _) => onInstall();
        Grid.SetColumn(primary, 0);

        var secondary = Chrome.SecondaryButton(secondaryLabel);
        secondary.Padding = new Thickness(12, 7, 12, 7);
        secondary.HorizontalAlignment = HorizontalAlignment.Left;
        secondary.Click += (_, _) => onSecondary(secondary);
        Grid.SetColumn(secondary, 1);

        btns.Children.Add(primary);
        btns.Children.Add(secondary);
        stack.Children.Add(btns);

        var card = Chrome.Card(stack);
        card.Margin = new Thickness(0);
        Grid.SetRow(card, row);
        Grid.SetColumn(card, col);
        grid.Children.Add(card);
        return (status, primary);
    }

    private static void AddFeatureBullet(Grid grid, int row, int col, string text)
    {
        var label = new TextBlock
        {
            Text = "• " + text,
            FontFamily = Chrome.Font,
            FontSize = 13,
            Foreground = Theme.Text,
            TextWrapping = TextWrapping.Wrap,
        };
        Grid.SetRow(label, row);
        Grid.SetColumn(label, col);
        grid.Children.Add(label);
    }

    private async Task RefreshAvailabilityAsync()
    {
        _refreshStoresBtn.IsEnabled = false;
        try
        {
            var token = _cts.Token;

            var installedEntry = _services.InstalledApps.FindByCatalogIdOrName(WingetId, "NetSpeed Boss")
                ?? _services.InstalledApps.FindByCatalogIdOrName(StoreId, "NetSpeedBoss")
                ?? _services.InstalledApps.FindByCatalogIdOrName(ScoopId, "netspeedboss");

            var releaseTask = FetchLatestGitHubReleaseAsync(token);
            var storeDetailsTask = TryGetDetailsAsync(StoreId, token);
            var wingetDetailsTask = TryGetDetailsAsync(WingetId, token);
            var catalogSearchTask = TrySearchNetSpeedBossAsync(token);

            await Task.WhenAll(releaseTask, storeDetailsTask, wingetDetailsTask, catalogSearchTask).ConfigureAwait(true);
            if (token.IsCancellationRequested) return;

            var release = await releaseTask;
            var storeDetails = await storeDetailsTask;
            var wingetDetails = await wingetDetailsTask;
            var searchResults = await catalogSearchTask;

            if (!string.IsNullOrWhiteSpace(release.Version))
            {
                _latestTagVersion = release.Version!;
            }
            if (!string.IsNullOrWhiteSpace(release.SetupUrl) && IsOfficialNetSpeedBossAssetUrl(release.SetupUrl))
            {
                _setupDownloadUrl = release.SetupUrl!;
            }
            if (!string.IsNullOrWhiteSpace(release.PortableUrl))
            {
                _portableUrl = release.PortableUrl;
            }
            _releaseHtmlUrl = release.HtmlUrl;
            _setupDownloadBtn.Content = $"Install v{_latestTagVersion} Setup.exe";

            _storeLiveItem = ResolveLiveItem(searchResults, StoreId, storeDetails, CatalogSourceKind.Store, "Microsoft Store");
            _wingetLiveItem = ResolveLiveItem(searchResults, WingetId, wingetDetails, CatalogSourceKind.Winget, "Microsoft catalog");
            _scoopLiveItem = searchResults.FirstOrDefault(i => i.SourceKind == CatalogSourceKind.Scoop && i.CatalogId.Contains("netspeedboss", StringComparison.OrdinalIgnoreCase));
            _chocoLiveItem = searchResults.FirstOrDefault(i => i.SourceKind == CatalogSourceKind.Chocolatey && i.CatalogId.Contains("netspeedboss", StringComparison.OrdinalIgnoreCase));

            _storeStatusText.Text = storeDetails is not null || _storeLiveItem is not null
                ? $"Live in Microsoft Store · v{BestVersion(_latestTagVersion, storeDetails?.LatestVersion, _storeLiveItem?.Version)}"
                : $"Microsoft Store ID ready · v{_latestTagVersion}";
            _storeStatusText.Foreground = (storeDetails is not null || _storeLiveItem is not null) ? Theme.HealthyText : Theme.TextSecondary;

            _wingetStatusText.Text = wingetDetails is not null || _wingetLiveItem is not null
                ? $"Live in WinGet · v{BestVersion(_latestTagVersion, wingetDetails?.LatestVersion, _wingetLiveItem?.Version)}"
                : $"WinGet package Net.NetSpeedBoss · v{_latestTagVersion}";
            _wingetStatusText.Foreground = (wingetDetails is not null || _wingetLiveItem is not null) ? Theme.HealthyText : Theme.TextSecondary;
            _wingetInstallBtn.IsEnabled = true;

            _scoopStatusText.Text = _services.Scoop.IsAvailable
                ? $"Scoop ready · netspeedboss bucket · v{BestVersion(_latestTagVersion, _scoopLiveItem?.Version)}"
                : "Install Scoop on this PC to use this channel";
            _scoopInstallBtn.IsEnabled = _services.Scoop.IsAvailable;
            _scoopStatusText.Foreground = _services.Scoop.IsAvailable ? Theme.HealthyText : Theme.TextSecondary;

            _chocoStatusText.Text = _services.Chocolatey.IsAvailable
                ? $"Chocolatey ready · v{BestVersion(_latestTagVersion, _chocoLiveItem?.Version)}"
                : "Install Chocolatey to use this channel";
            _chocoInstallBtn.IsEnabled = _services.Chocolatey.IsAvailable;
            _chocoStatusText.Foreground = _services.Chocolatey.IsAvailable ? Theme.HealthyText : Theme.TextSecondary;

            string? installedVer = installedEntry?.Version;
            if (installedEntry is not null)
            {
                bool hasNewer = IsVersionNewer(_latestTagVersion, installedVer);

                _statusPillText.Text = hasNewer ? $"Installed ({installedVer}) · Update v{_latestTagVersion} available" : $"Installed · v{NormalizeDisplayVersion(installedVer) ?? _latestTagVersion}";
                _statusPillText.Foreground = hasNewer ? Theme.AccentText : Theme.HealthyText;
                _statusPill.Background = hasNewer ? Theme.AccentChip : Theme.OkChip;
                _autoInstallBtn.Content = hasNewer ? $"Update to v{_latestTagVersion} in PatchMate" : $"Reinstall v{_latestTagVersion} in PatchMate";
            }
            else
            {
                _statusPillText.Text = $"Latest release v{_latestTagVersion} live";
                _statusPillText.Foreground = Theme.AccentText;
                _statusPill.Background = Theme.AccentChip;
                _autoInstallBtn.Content = $"Install NetSpeed Boss v{_latestTagVersion}";
            }

            _versionSummary.Text = $"Latest v{_latestTagVersion} · Quantum Step · MIT Open Source · Microsoft Store, WinGet, Scoop & Chocolatey";
        }
        finally
        {
            _refreshStoresBtn.IsEnabled = true;
        }
    }

    private void InstallBestAvailable()
    {
        if (_wingetLiveItem is not null)
        {
            InstallStoreItem(_wingetLiveItem, _wingetLiveItem);
            return;
        }
        if (_storeLiveItem is not null)
        {
            InstallStoreItem(_storeLiveItem, _storeLiveItem);
            return;
        }
        if (_services.Scoop.IsAvailable)
        {
            InstallStoreItem(_scoopLiveItem, new MarketplaceItem(
                ScoopId, "NetSpeed Boss", "Quantum Step", _latestTagVersion, "Scoop · netspeedboss",
                "Live taskbar internet speed monitor", "utilities", true, MarketplaceItemState.Install, null, null,
                CatalogSourceKind.Scoop, ScoopId, ScoopBucketUrl, WebsiteUrl, "MIT"));
            return;
        }
        if (_services.Chocolatey.IsAvailable)
        {
            InstallStoreItem(_chocoLiveItem, new MarketplaceItem(
                ChocoId, "NetSpeed Boss", "Quantum Step", _latestTagVersion, "Chocolatey",
                "Live taskbar internet speed monitor", "utilities", true, MarketplaceItemState.Install, null, null,
                CatalogSourceKind.Chocolatey, Homepage: WebsiteUrl, License: "MIT"));
            return;
        }

        // Fall back to direct verified GitHub Setup installer inside PatchMate
        EnqueueDirectSetupInstall();
    }

    private void InstallStoreItem(MarketplaceItem? liveItem, MarketplaceItem fallbackItem)
    {
        var target = _services.Catalog.RefreshItemState(liveItem ?? fallbackItem);
        _services.Catalog.EnqueueInstall(target);
        ShowQueuedFeedback($"Queued NetSpeed Boss ({target.SourceLabel}) in the activity bar below.");
    }

    private void EnqueueDirectSetupInstall()
    {
        var url = _setupDownloadUrl;
        if (!IsOfficialNetSpeedBossAssetUrl(url))
        {
            ShowQueuedFeedback("Official Setup URL could not be verified.", isError: true);
            return;
        }

        ShowQueuedFeedback($"Downloading NetSpeed Boss v{_latestTagVersion} Setup.exe in the activity bar below…");

        _services.Queue.Enqueue(
            "netspeedboss-direct-setup",
            ActionKind.Install,
            $"NetSpeed Boss v{_latestTagVersion} Setup",
            async (progress, ct) =>
            {
                var stagingDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "QuantumUpdater",
                    "nsb-setup-staging",
                    Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(stagingDir);
                var exePath = Path.Combine(stagingDir, "NetSpeedBoss-Setup.exe");

                try
                {
                    progress.Report(new ActionProgress("Downloading Setup.exe", 5));
                    await DownloadVerifiedSetupAsync(url, exePath, progress, ct).ConfigureAwait(false);

                    progress.Report(new ActionProgress("Installing NetSpeed Boss", 82));
                    var psi = new ProcessStartInfo(exePath)
                    {
                        UseShellExecute = false,
                        CreateNoWindow = true,
                    };
                    psi.ArgumentList.Add("/VERYSILENT");
                    psi.ArgumentList.Add("/SUPPRESSMSGBOXES");
                    psi.ArgumentList.Add("/NORESTART");

                    using var proc = Process.Start(psi)
                        ?? throw new InvalidOperationException("Failed to start NetSpeedBoss-Setup.exe.");
                    await proc.WaitForExitAsync(ct).ConfigureAwait(false);
                    if (proc.ExitCode != 0)
                    {
                        return new ActionOutcome(false, $"NetSpeed Boss Setup exited with code {proc.ExitCode}.");
                    }

                    progress.Report(new ActionProgress("Refreshing installed apps", 95));
                    try
                    {
                        await _services.InstalledApps.RefreshAsync(cancellationToken: ct).ConfigureAwait(false);
                    }
                    catch
                    {
                        // Catalog refresh failure should not fail successful setup install.
                    }

                    _services.Post(() => _ = RefreshAvailabilityAsync());
                    progress.Report(new ActionProgress("Installed", 100));
                    return new ActionOutcome(true, null);
                }
                catch (OperationCanceledException)
                {
                    return new ActionOutcome(false, "Cancelled.");
                }
                catch (Exception ex)
                {
                    return new ActionOutcome(false, ex.Message);
                }
                finally
                {
                    try
                    {
                        if (Directory.Exists(stagingDir))
                        {
                            Directory.Delete(stagingDir, recursive: true);
                        }
                    }
                    catch
                    {
                        // Best-effort temp cleanup.
                    }
                }
            });
    }

    private void ShowQueuedFeedback(string text, bool isError = false)
    {
        _actionNote.Text = text;
        _actionNote.Foreground = isError ? Theme.CriticalText : Theme.AccentText;
        _actionNote.Visibility = Visibility.Visible;
    }

    private static bool IsOfficialNetSpeedBossAssetUrl(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            || !string.IsNullOrEmpty(uri.UserInfo)
            || uri.IsLoopback)
        {
            return false;
        }

        if (uri.AbsolutePath.Contains("..", StringComparison.Ordinal) || uri.AbsolutePath.Contains('\\'))
        {
            return false;
        }

        if (string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase))
        {
            return uri.AbsolutePath.StartsWith("/merchanthasan2/NetSpeedBoss/releases/", StringComparison.OrdinalIgnoreCase);
        }

        return string.Equals(uri.Host, "objects.githubusercontent.com", StringComparison.OrdinalIgnoreCase)
            || string.Equals(uri.Host, "release-assets.githubusercontent.com", StringComparison.OrdinalIgnoreCase);
    }

    private static async Task DownloadVerifiedSetupAsync(
        string initialUrl,
        string destinationExe,
        IProgress<ActionProgress> progress,
        CancellationToken ct)
    {
        var currentUrl = initialUrl;
        HttpResponseMessage? response = null;

        try
        {
            for (int hop = 0; hop <= MaxRedirects; hop++)
            {
                if (!IsOfficialNetSpeedBossAssetUrl(currentUrl))
                {
                    throw new InvalidOperationException("Redirect left official GitHub release domains.");
                }

                response = await DownloadHttp
                    .GetAsync(currentUrl, HttpCompletionOption.ResponseHeadersRead, ct)
                    .ConfigureAwait(false);

                int code = (int)response.StatusCode;
                if (code is 301 or 302 or 303 or 307 or 308)
                {
                    var location = response.Headers.Location;
                    response.Dispose();
                    response = null;
                    if (location is null)
                    {
                        throw new InvalidOperationException("Redirect response missing Location header.");
                    }

                    currentUrl = location.IsAbsoluteUri
                        ? location.AbsoluteUri
                        : new Uri(new Uri(currentUrl), location).AbsoluteUri;
                    continue;
                }

                break;
            }

            if (response is null || !response.IsSuccessStatusCode)
            {
                throw new InvalidOperationException(
                    $"Download failed (HTTP {(response is null ? 0 : (int)response.StatusCode)}).");
            }

            long? totalBytes = response.Content.Headers.ContentLength;
            if (totalBytes.HasValue && totalBytes.Value > MaxInstallerBytes)
            {
                throw new InvalidOperationException("Installer size exceeds maximum limit.");
            }

            await using var netStream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using var fileStream = new FileStream(destinationExe, FileMode.Create, FileAccess.Write, FileShare.None, 65536, true);
            var buffer = new byte[65536];
            long received = 0;
            int lastPct = -1;

            while (true)
            {
                int read = await netStream.ReadAsync(buffer, ct).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                received += read;
                if (received > MaxInstallerBytes)
                {
                    throw new InvalidOperationException("Installer exceeded maximum size limit.");
                }

                await fileStream.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                if (totalBytes.HasValue && totalBytes.Value > 0)
                {
                    int pct = 5 + (int)Math.Clamp(received * 70L / totalBytes.Value, 0, 70);
                    if (pct != lastPct)
                    {
                        lastPct = pct;
                        progress.Report(new ActionProgress($"Downloading Setup ({received / (1024 * 1024)} MB)", pct));
                    }
                }
            }
        }
        finally
        {
            response?.Dispose();
        }

        if (!UpdateService.HasPeDosHeader(destinationExe))
        {
            throw new InvalidOperationException("Downloaded file is not a valid Windows executable.");
        }
    }

    private async Task<CatalogDetails?> TryGetDetailsAsync(string catalogId, CancellationToken ct)
    {
        try
        {
            return await _services.Catalog.GetDetailsAsync(catalogId, ct).ConfigureAwait(false);
        }
        catch
        {
            return null;
        }
    }

    private async Task<IReadOnlyList<MarketplaceItem>> TrySearchNetSpeedBossAsync(CancellationToken ct)
    {
        try
        {
            return await _services.Catalog.SearchFullCatalogAsync("NetSpeedBoss", ct).ConfigureAwait(false);
        }
        catch
        {
            return Array.Empty<MarketplaceItem>();
        }
    }

    private MarketplaceItem? ResolveLiveItem(
        IReadOnlyList<MarketplaceItem> results,
        string catalogId,
        CatalogDetails? details,
        CatalogSourceKind kind,
        string sourceLabel)
    {
        var fromSearch = results.FirstOrDefault(r => string.Equals(r.CatalogId, catalogId, StringComparison.OrdinalIgnoreCase));
        if (fromSearch is not null) return fromSearch;
        if (details is not null)
        {
            return new MarketplaceItem(
                CatalogId: catalogId,
                Name: string.IsNullOrWhiteSpace(details.Name) ? "NetSpeed Boss" : details.Name,
                Publisher: details.Publisher ?? "Quantum Step",
                Version: details.LatestVersion ?? _latestTagVersion,
                SourceLabel: sourceLabel,
                Summary: details.Description,
                Category: "utilities",
                IsPopular: true,
                State: MarketplaceItemState.Install,
                InstalledVersion: null,
                UpdateVersion: null,
                SourceKind: kind,
                Homepage: details.Homepage ?? WebsiteUrl,
                License: details.License ?? "MIT");
        }
        return null;
    }

    private async Task CheckPatchMateSelfUpdateAsync()
    {
        _selfUpdateStatus.Text = "Checking GitHub Releases for PatchMate updates…";
        _selfUpdateApplyBtn.Visibility = Visibility.Collapsed;
        try
        {
            var status = await _services.Update.CheckAsync(CancellationToken.None).ConfigureAwait(true);
            _patchMateUpdateCheck = status;
            if (status.HasUpdate)
            {
                _selfUpdateStatus.Text = $"PatchMate {status.LatestTag} is available (currently v{AppVersion.Label}).";
                if (!string.IsNullOrWhiteSpace(status.ZipUrl))
                {
                    _selfUpdateApplyBtn.Content = $"Update to {status.LatestTag}";
                    _selfUpdateApplyBtn.Visibility = Visibility.Visible;
                }
            }
            else
            {
                _selfUpdateStatus.Text = status.Message;
            }
        }
        catch
        {
            _selfUpdateStatus.Text = $"PatchMate v{AppVersion.Label} · could not reach GitHub Releases.";
        }
    }

    private void QueuePatchMateSelfUpdate()
    {
        var snapshot = _patchMateUpdateCheck;
        _selfUpdateApplyBtn.IsEnabled = false;
        _selfUpdateStatus.Text = "Queued PatchMate self-update in the activity bar below…";

        _services.Queue.Enqueue(
            "patchmate-self-update",
            ActionKind.Update,
            $"PatchMate {snapshot?.LatestTag ?? "Update"}",
            async (progress, ct) =>
            {
                var result = await _services.Update.ApplyUpdateAsync(
                    snapshot,
                    progress,
                    requestApplicationExit: () => _services.Post(App.RequestUpdateRestartExit),
                    ct).ConfigureAwait(false);

                _services.Post(() =>
                {
                    _selfUpdateStatus.Text = result.Message;
                    _selfUpdateApplyBtn.IsEnabled = !result.Started;
                });

                return new ActionOutcome(result.Started, result.Started ? null : result.Message);
            });
    }

    private static async Task<(string? Version, string? SetupUrl, string? PortableUrl, string? HtmlUrl)> FetchLatestGitHubReleaseAsync(CancellationToken ct)
    {
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(4));

            using var resp = await GitHubHttp.GetAsync(LatestReleaseApi, timeoutCts.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                return (null, null, null, null);
            }

            using var doc = await JsonDocument.ParseAsync(
                await resp.Content.ReadAsStreamAsync(timeoutCts.Token).ConfigureAwait(false),
                cancellationToken: timeoutCts.Token).ConfigureAwait(false);

            var root = doc.RootElement;
            string? tag = root.TryGetProperty("tag_name", out var tProp) ? tProp.GetString() : null;
            string? htmlUrl = root.TryGetProperty("html_url", out var uProp) ? uProp.GetString() : null;

            string? setupUrl = null;
            string? portableUrl = null;
            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assets.EnumerateArray())
                {
                    var name = asset.TryGetProperty("name", out var nEl) ? nEl.GetString() : null;
                    var dl = asset.TryGetProperty("browser_download_url", out var dlEl) ? dlEl.GetString() : null;
                    if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(dl))
                    {
                        continue;
                    }

                    if (name.Contains("Setup", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    {
                        setupUrl ??= dl;
                    }
                    else if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                    {
                        portableUrl ??= dl;
                    }
                }
            }

            string? ver = string.IsNullOrWhiteSpace(tag) ? null : tag.Trim().TrimStart('v', 'V');
            return (ver, setupUrl, portableUrl, htmlUrl);
        }
        catch
        {
            return (null, null, null, null);
        }
    }

    private static async Task OpenExternalAsync(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            await Launcher.LaunchUriAsync(uri);
        }
    }

    private static void CopyCommandWithFeedback(string cmd, Button button)
    {
        var dp = new DataPackage();
        dp.SetText(cmd);
        Clipboard.SetContent(dp);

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

    private static string BestVersion(string baseline, params string?[] candidates)
    {
        var bestText = NormalizeDisplayVersion(baseline) ?? "1.4.1";
        Version.TryParse(NormalizeFourPart(bestText), out var bestVer);

        foreach (var raw in candidates)
        {
            var clean = NormalizeDisplayVersion(raw);
            if (clean is null) continue;
            if (Version.TryParse(NormalizeFourPart(clean), out var parsed) && bestVer is not null && parsed > bestVer)
            {
                bestVer = parsed;
                bestText = clean;
            }
        }
        return bestText;
    }

    private static bool IsVersionNewer(string latest, string? installed)
    {
        var cleanLatest = NormalizeDisplayVersion(latest);
        var cleanInstalled = NormalizeDisplayVersion(installed);
        if (cleanLatest is null || cleanInstalled is null) return false;

        if (Version.TryParse(NormalizeFourPart(cleanLatest), out var lVer)
            && Version.TryParse(NormalizeFourPart(cleanInstalled), out var iVer))
        {
            return lVer > iVer;
        }
        return !string.Equals(cleanLatest, cleanInstalled, StringComparison.OrdinalIgnoreCase);
    }

    private static string? NormalizeDisplayVersion(string? v)
    {
        if (string.IsNullOrWhiteSpace(v)) return null;
        var s = v.Trim().TrimStart('v', 'V');
        if (string.Equals(s, "Unknown", StringComparison.OrdinalIgnoreCase)) return null;
        return s.EndsWith(".0", StringComparison.Ordinal) && s.Count(c => c == '.') == 3 ? s[..^2] : s;
    }

    private static string NormalizeFourPart(string v)
    {
        int dots = v.Count(c => c == '.');
        return dots == 2 ? v + ".0" : v;
    }

    private static HttpClient CreateGitHubClient()
    {
        var handler = new HttpClientHandler
        {
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
        };
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(5) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"PatchMate/{AppVersion.Label}");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }

    private static HttpClient CreateDownloadClient()
    {
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.None,
        };
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(10) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"PatchMate/{AppVersion.Label}");
        return client;
    }
}
