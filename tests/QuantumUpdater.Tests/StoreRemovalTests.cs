using QuantumUpdater.Models;
using QuantumUpdater.Services.Inventory;
using Xunit;

namespace QuantumUpdater.Tests;

public sealed class StoreRemovalTests
{
    [Fact]
    public void StoreRemovalRules_TreatsCleanDeploymentAsSuccessWithoutCheckingIsRegistered()
    {
        Assert.True(StoreRemovalRules.IsDeploymentSuccess(null, null));
        Assert.True(StoreRemovalRules.IsDeploymentSuccess(null, "   "));
        Assert.False(StoreRemovalRules.IsDeploymentSuccess(new InvalidOperationException("fail"), null));
        Assert.False(StoreRemovalRules.IsDeploymentSuccess(null, "error"));
    }

    [Fact]
    public void StoreRemovalRules_RetriesAllUsersForProvisionedAndMissingUserPackages()
    {
        Assert.True(StoreRemovalRules.ShouldRetryAllUsers(StoreRemovalRules.HResultPackageNotRegistered));
        Assert.True(StoreRemovalRules.ShouldRetryAllUsers(StoreRemovalRules.HResultRemoveFailed));
        Assert.False(StoreRemovalRules.ShouldRetryAllUsers(StoreRemovalRules.HResultPackageInUse));
    }

    [Fact]
    public void StoreRemovalRules_FormatsCommonAppxHResultsIntoActionableMessages()
    {
        Assert.Contains("in use", StoreRemovalRules.FormatError(StoreRemovalRules.HResultPackageInUse, null), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("depends", StoreRemovalRules.FormatError(StoreRemovalRules.HResultDependencyConflict, null), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("protects", StoreRemovalRules.FormatError(StoreRemovalRules.HResultRemoveFailed, null), StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("Microsoft.DesktopAppInstaller")]
    [InlineData("Microsoft.WindowsStore")]
    [InlineData("Microsoft.SecHealthUI")]
    [InlineData("MicrosoftCorporationII.WinAppRuntime.Main.1.8")]
    [InlineData("Microsoft.WidgetsPlatformRuntime")]
    public void StoreAppRules_MarksCoreWindowsStoreInfrastructureProtected(string idName)
    {
        var fields = new StorePackageFields(
            new StorePackageFlags(idName, IsFramework: false, IsResourcePackage: false, IsBundle: false, StoreSignature.Store),
            idName + "_8wekyb3d8bbwe",
            idName + "_1.0.0.0_x64__8wekyb3d8bbwe",
            idName,
            "Microsoft Corporation",
            "1.0.0.0",
            @"C:\Program Files\WindowsApps\" + idName,
            null,
            null);

        var entry = StoreAppRules.MapPackage(fields);
        Assert.NotNull(entry);
        Assert.True(entry!.IsProtected);
        Assert.Equal(UninstallRoute.None, entry.Route);
    }
}
