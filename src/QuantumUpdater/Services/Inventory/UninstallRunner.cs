using System.Diagnostics;
using Windows.Management.Deployment;
using QuantumUpdater.Models;
using QuantumUpdater.Services.Chocolatey;
using QuantumUpdater.Services.Elevation;
using QuantumUpdater.Services.Scoop;
using QuantumUpdater.Services.Updates;
using QuantumUpdater.Services.Winget;

namespace QuantumUpdater.Services.Inventory;

/// <summary>
/// Executes a safe <see cref="UninstallPlan"/> through <see cref="ActionQueue"/> (46.5.19).
/// </summary>
public sealed class UninstallRunner
{
    private static readonly TimeSpan OwnTimeout = TimeSpan.FromMinutes(15);

    private readonly ActionQueue _queue;
    private readonly InstalledService _wingetInstalled;
    private readonly InstalledCatalog _catalog;
    private readonly Func<string, bool, Task>? _reportActivity;
    private readonly ScoopService? _scoop;
    private readonly ChocolateyService? _choco;
    private readonly UpdatesCatalog? _updates;
    private readonly WingetReader? _reader;

    public UninstallRunner(
        ActionQueue queue,
        InstalledService wingetInstalled,
        InstalledCatalog catalog,
        Func<string, bool, Task>? reportActivity = null,
        ScoopService? scoop = null,
        ChocolateyService? choco = null,
        UpdatesCatalog? updates = null,
        WingetReader? reader = null)
    {
        _queue = queue ?? throw new ArgumentNullException(nameof(queue));
        _wingetInstalled = wingetInstalled ?? throw new ArgumentNullException(nameof(wingetInstalled));
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _reportActivity = reportActivity;
        _scoop = scoop;
        _choco = choco;
        _updates = updates;
        _reader = reader;
    }

    public QueuedAction Enqueue(AppEntry app, UninstallPlan plan)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(plan);

        return _queue.Enqueue(
            app.Key,
            ActionKind.Remove,
            app.Name,
            (progress, token) => ExecuteAsync(app, plan, progress, token));
    }

    private async Task<ActionOutcome> ExecuteAsync(
        AppEntry app,
        UninstallPlan plan,
        IProgress<ActionProgress> progress,
        CancellationToken token)
    {
        if (!plan.CanRun)
        {
            return new ActionOutcome(false, plan.SummaryText);
        }

        progress.Report(new ActionProgress("Removing", null));
        ActionResult result = await RunPlanAsync(plan, token).ConfigureAwait(false);

        // If Winget failed (and not cancelled), fall back automatically to Store / MSI / native uninstaller.
        if (!result.Success && !token.IsCancellationRequested && plan.Route == UninstallRoute.Winget)
        {
            var nativeFallback = UninstallPlanner.PlanNativeFallback(app);
            if (nativeFallback.CanRun)
            {
                progress.Report(new ActionProgress("Trying app uninstaller", null));
                result = await RunPlanAsync(nativeFallback, token).ConfigureAwait(false);
                plan = nativeFallback;
            }
        }

        // If QuietUninstallString failed (and not cancelled), try interactive UninstallString before failing.
        if (!result.Success && !token.IsCancellationRequested && plan.Route == UninstallRoute.OwnUninstaller)
        {
            var altPlan = UninstallPlanner.PlanAlternativeCommand(app);
            if (altPlan is not null
                && (!string.Equals(altPlan.Program, plan.Program, StringComparison.OrdinalIgnoreCase)
                    || !altPlan.Arguments.SequenceEqual(plan.Arguments, StringComparer.Ordinal)))
            {
                progress.Report(new ActionProgress("Opening app uninstaller", null));
                result = await RunPlanAsync(altPlan, token).ConfigureAwait(false);
            }
        }

        if (result.Success)
        {
            _reader?.InvalidateLocalCatalog();
            _catalog.RemoveEntry(app.Key);
            _updates?.RemoveCandidate(app.CatalogId, app.Name);
            _ = Task.Run(async () =>
            {
                await _catalog.RefreshAsync(cancellationToken: CancellationToken.None).ConfigureAwait(false);
                if (_updates is not null)
                {
                    await _updates.RefreshAsync(cancellationToken: CancellationToken.None).ConfigureAwait(false);
                }
            });
        }

        if (_reportActivity is not null && !token.IsCancellationRequested)
        {
            try
            {
                await _reportActivity(app.CatalogId ?? app.Name, result.Success).ConfigureAwait(false);
            }
            catch
            {
                // Ignore activity reporting failure.
            }
        }

        return new ActionOutcome(result.Success, result.Text, result.StillRunning);
    }

    private Task<ActionResult> RunPlanAsync(UninstallPlan plan, CancellationToken token)
    {
        return plan.Route switch
        {
            UninstallRoute.Winget when !string.IsNullOrEmpty(plan.CatalogId) =>
                _wingetInstalled.UninstallAsync(plan.CatalogId, token),
            UninstallRoute.Scoop when !string.IsNullOrEmpty(plan.CatalogId) && _scoop is not null =>
                _scoop.UninstallAsync(plan.CatalogId, token),
            UninstallRoute.Chocolatey when !string.IsNullOrEmpty(plan.CatalogId) && _choco is not null =>
                _choco.UninstallAsync(plan.CatalogId, token),
            UninstallRoute.Store when !string.IsNullOrEmpty(plan.StoreFullName) =>
                RemoveStoreAppAsync(plan.StoreFullName, token),
            UninstallRoute.Msi or UninstallRoute.OwnUninstaller =>
                RunNativeUninstallerAsync(plan, token),
            _ => Task.FromResult(RunOutcome.NotStarted(plan.SummaryText)),
        };
    }

    private static async Task<ActionResult> RemoveStoreAppAsync(string fullName, CancellationToken token)
    {
        var pm = new PackageManager();
        var first = await TryRemoveStoreOnceAsync(pm, fullName, RemovalOptions.None, token).ConfigureAwait(false);
        if (first.Success || token.IsCancellationRequested)
        {
            return first.Result;
        }

        // Provisioned / machine-wide Store apps often fail per-user removal under an elevated token.
        if (StoreRemovalRules.ShouldRetryAllUsers(first.HResult))
        {
            var allUsers = await TryRemoveStoreOnceAsync(pm, fullName, RemovalOptions.RemoveForAllUsers, token).ConfigureAwait(false);
            if (allUsers.Success || token.IsCancellationRequested)
            {
                return allUsers.Result;
            }

            if (allUsers.HResult == StoreRemovalRules.HResultPackageNotRegistered && !IsStorePackagePresent(pm, fullName))
            {
                return new ActionResult(true, false, false, "Removed.", null, null);
            }

            return allUsers.Result;
        }

        if (first.HResult == StoreRemovalRules.HResultPackageNotRegistered && !IsStorePackagePresent(pm, fullName))
        {
            return new ActionResult(true, false, false, "Removed.", null, null);
        }

        return first.Result;
    }

    private sealed record StoreAttempt(bool Success, int HResult, ActionResult Result);

    private static async Task<StoreAttempt> TryRemoveStoreOnceAsync(
        PackageManager pm,
        string fullName,
        RemovalOptions options,
        CancellationToken token)
    {
        try
        {
            var op = options == RemovalOptions.None
                ? pm.RemovePackageAsync(fullName)
                : pm.RemovePackageAsync(fullName, options);
            var res = await op.AsTask(token).ConfigureAwait(false);

            if (StoreRemovalRules.IsDeploymentSuccess(res.ExtendedErrorCode, res.ErrorText))
            {
                return new StoreAttempt(true, 0, new ActionResult(true, false, false, "Removed.", null, null));
            }

            int hr = res.ExtendedErrorCode?.HResult ?? 0;
            var msg = StoreRemovalRules.FormatError(hr, res.ErrorText);
            return new StoreAttempt(false, hr, new ActionResult(false, false, false, msg, null, null));
        }
        catch (OperationCanceledException)
        {
            return new StoreAttempt(false, 0, new ActionResult(false, false, false, "The removal was cancelled.", null, null));
        }
        catch (Exception ex)
        {
            int hr = ex.InnerException?.HResult is int inner && inner != 0 ? inner : ex.HResult;
            var msg = StoreRemovalRules.FormatError(hr, ex.Message);
            return new StoreAttempt(false, hr, new ActionResult(false, false, false, msg, null, null));
        }
    }

    private static bool IsStorePackagePresent(PackageManager pm, string fullName)
    {
        try
        {
            return pm.FindPackagesForUser(string.Empty).Any(p =>
                string.Equals(p.Id.FullName, fullName, StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return true;
        }
    }

    private static async Task<ActionResult> RunNativeUninstallerAsync(UninstallPlan plan, CancellationToken token)
    {
        if (string.IsNullOrEmpty(plan.Program))
        {
            return RunOutcome.NotStarted("Uninstaller program missing.");
        }

        if (plan.RunAsNormalUser)
        {
            bool interactiveWindow = plan.Route == UninstallRoute.OwnUninstaller;
            var launch = await Task.Run(() => NormalUserLauncher.Launch(plan.Program, plan.Arguments, showWindow: interactiveWindow), token).ConfigureAwait(false);
            if (!launch.Started || launch.ProcessId is null)
            {
                return RunOutcome.NotStarted(launch.Error ?? "Could not start uninstaller as current user.");
            }

            try
            {
                using var proc = Process.GetProcessById(launch.ProcessId.Value);
                using var timeoutCts = new CancellationTokenSource(OwnTimeout);
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, timeoutCts.Token);
                await proc.WaitForExitAsync(linked.Token).ConfigureAwait(false);
                int code = proc.ExitCode;
                if (code == 0 || code == 3010 || code == 1641)
                {
                    return new ActionResult(true, code == 3010 || code == 1641, false, code == 0 ? "Removed." : "Removed. Restart the PC to finish.", null, null);
                }

                return new ActionResult(false, false, false, $"The uninstaller stopped (code {code}).", null, null);
            }
            catch (ArgumentException)
            {
                // Process already exited before we attached.
                return new ActionResult(true, false, false, "Removed.", null, null);
            }
            catch (OperationCanceledException)
            {
                return new ActionResult(false, false, false, "The removal was cancelled.", null, null);
            }
        }

        var psi = new ProcessStartInfo
        {
            FileName = plan.Program,
            UseShellExecute = false,
            CreateNoWindow = false,
        };
        foreach (var arg in plan.Arguments)
        {
            psi.ArgumentList.Add(arg);
        }

        using var process = new Process { StartInfo = psi };
        await Task.Run(process.Start, token).ConfigureAwait(false);
        using var cts = new CancellationTokenSource(OwnTimeout);
        using var merged = CancellationTokenSource.CreateLinkedTokenSource(token, cts.Token);
        try
        {
            await process.WaitForExitAsync(merged.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch
            {
                // Ignore kill errors.
            }

            return new ActionResult(false, false, false, token.IsCancellationRequested ? "The removal was cancelled." : "The removal took too long.", null, null);
        }

        int exit = process.ExitCode;
        if (exit == 0 || exit == 3010 || exit == 1641)
        {
            return new ActionResult(true, exit == 3010 || exit == 1641, false, exit == 0 ? "Removed." : "Removed. Restart the PC to finish.", null, null);
        }

        return new ActionResult(false, false, false, $"The uninstaller stopped (code {exit}).", null, null);
    }
}
