using QuantumUpdater.Models;
using QuantumUpdater.Services;
using QuantumUpdater.Services.Inventory;
using QuantumUpdater.Services.Winget;
using Xunit;

namespace QuantumUpdater.Tests;

public sealed class TrackerWaveFeaturesTests
{
    [Fact]
    public void ComProgressMap_MapWithMetrics_FormatsRealDownloadedMbAndSpeed()
    {
        var clock = new DateTimeOffset(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);
        var map = new ComProgressMap(() => clock);

        var p1 = map.MapWithMetrics(ComState.Downloading, 10UL * 1024 * 1024, 50UL * 1024 * 1024, 0);
        Assert.Equal(20, p1.Percent);
        Assert.Contains("10.0 MB / 50.0 MB", p1.Phase, StringComparison.Ordinal);
        // Never invents a speed on first sample.
        Assert.DoesNotContain("/s", p1.Phase, StringComparison.Ordinal);

        clock = clock.AddSeconds(2);
        var p2 = map.MapWithMetrics(ComState.Downloading, 20UL * 1024 * 1024, 50UL * 1024 * 1024, 0);
        Assert.Equal(40, p2.Percent);
        Assert.Contains("20.0 MB / 50.0 MB", p2.Phase, StringComparison.Ordinal);
        Assert.Contains("5.0 MB/s", p2.Phase, StringComparison.Ordinal);
    }

    [Fact]
    public void WingetErrorText_MapsElevationProhibitedCode()
    {
        var err = WingetErrorText.For(unchecked((int)0x8A150056));
        Assert.False(err.IsSuccess);
        Assert.Contains("administrator", err.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AppListExporter_ExportsCatalogPackagesWithoutUnmanagedNoise()
    {
        var apps = new[]
        {
            new AppEntry("winget:Git.Git", "Git", "Git", "2.47", AppSource.MicrosoftCatalog, "Git.Git", null, null, MatchKind.Exact, UninstallRoute.Winget, false, null, null, null, null, null, null, null, null),
            new AppEntry("scoop:netspeedboss", "NetSpeed Boss", "Quantum Step", "1.4.1", AppSource.Scoop, "netspeedboss", null, null, MatchKind.Exact, UninstallRoute.Scoop, false, null, null, null, null, null, null, null, null),
            new AppEntry("reg:custom", "Unmanaged Tool", "Acme", "1.0", AppSource.InstalledDirectly, null, null, null, MatchKind.None, UninstallRoute.OwnUninstaller, false, null, null, null, null, null, null, null, null),
        };

        var res = AppListExporter.BuildExport(apps, new DateTimeOffset(2026, 12, 7, 10, 0, 0, TimeSpan.Zero));
        Assert.Equal(2, res.Count);
        Assert.Contains("\"PackageIdentifier\": \"Git.Git\"", res.Json, StringComparison.Ordinal);
        Assert.Contains("\"netspeedboss\"", res.Json, StringComparison.Ordinal);
        Assert.DoesNotContain("Unmanaged Tool", res.Json, StringComparison.Ordinal);
    }

    [Fact]
    public void MachineSummary_ReadExtended_PopulatesHardwareFields()
    {
        var hw = MachineSummary.ReadExtended();
        Assert.False(string.IsNullOrWhiteSpace(hw.Base.Name));
        Assert.False(string.IsNullOrWhiteSpace(hw.Gpu));
        Assert.False(string.IsNullOrWhiteSpace(hw.Power));
        Assert.False(string.IsNullOrWhiteSpace(hw.Uptime));
    }
}
