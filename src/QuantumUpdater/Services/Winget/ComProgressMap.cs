using System.Globalization;

namespace QuantumUpdater.Services.Winget;

/// <summary>
/// Mirror of the winget COM PackageInstallProgressState values.
/// Pure C# enum so tests do not reference WinRT COM projections.
/// </summary>
public enum ComState
{
    Queued,
    Downloading,
    Installing,
    PostInstall,
    Finished,
}

/// <summary>
/// Maps winget COM install/upgrade progress events to <see cref="ActionProgress"/>.
/// Rules (D8, 46.7.90, 35.11, 36.2):
/// - Queued -> "Waiting for Windows", percent null.
/// - Downloading -> percent = BytesDownloaded * 100 / BytesRequired only when BytesRequired > 0; never invents speed.
/// - Installing -> percent only when InstallationProgress > 0 (0..1 or 0..100 normalized); else null.
/// - PostInstall -> "Finishing", percent null.
/// - Finished -> "Done", percent 100.
/// - Percent never goes backwards within the same phase.
/// </summary>
public sealed class ComProgressMap
{
    private readonly Func<DateTimeOffset> _clock;
    private ComState? _lastState;
    private int _maxPercent;
    private DateTimeOffset? _dlStartAt;
    private ulong _dlStartBytes;
    private DateTimeOffset? _lastSpeedSampleAt;
    private ulong _lastSpeedSampleBytes;
    private double? _lastBytesPerSec;

    public ComProgressMap(Func<DateTimeOffset>? clock = null)
    {
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    public ActionProgress Map(
        ComState state,
        ulong bytesDownloaded,
        ulong bytesRequired,
        double installationProgress)
    {
        return MapCore(state, bytesDownloaded, bytesRequired, installationProgress, includeMetrics: false);
    }

    /// <summary>
    /// Maps progress including measured downloaded MB, total MB, and real download speed (only when bytes advance).
    /// </summary>
    public ActionProgress MapWithMetrics(
        ComState state,
        ulong bytesDownloaded,
        ulong bytesRequired,
        double installationProgress)
    {
        return MapCore(state, bytesDownloaded, bytesRequired, installationProgress, includeMetrics: true);
    }

    private ActionProgress MapCore(
        ComState state,
        ulong bytesDownloaded,
        ulong bytesRequired,
        double installationProgress,
        bool includeMetrics)
    {
        if (_lastState != state)
        {
            _lastState = state;
            _maxPercent = 0;
            if (state == ComState.Downloading)
            {
                _dlStartAt = null;
                _dlStartBytes = 0;
                _lastSpeedSampleAt = null;
                _lastSpeedSampleBytes = 0;
                _lastBytesPerSec = null;
            }
        }

        switch (state)
        {
            case ComState.Queued:
                return new ActionProgress("Waiting for Windows", null);

            case ComState.Downloading:
                int? pct = null;
                if (bytesRequired > 0)
                {
                    int dlPct = (int)Math.Clamp((double)bytesDownloaded * 100.0 / bytesRequired, 0.0, 100.0);
                    _maxPercent = Math.Max(_maxPercent, dlPct);
                    pct = _maxPercent;
                }
                else if (_maxPercent > 0)
                {
                    pct = _maxPercent;
                }

                string phase = includeMetrics
                    ? FormatDownloadPhase(bytesDownloaded, bytesRequired)
                    : "Downloading";
                return new ActionProgress(phase, pct);

            case ComState.Installing:
                if (installationProgress <= 0.0 || double.IsNaN(installationProgress) || double.IsInfinity(installationProgress))
                {
                    return new ActionProgress("Installing", _maxPercent > 0 ? _maxPercent : null);
                }

                double scaled = installationProgress <= 1.0
                    ? installationProgress * 100.0
                    : installationProgress;
                int instPct = (int)Math.Clamp(Math.Round(scaled), 1.0, 100.0);
                _maxPercent = Math.Max(_maxPercent, instPct);
                return new ActionProgress("Installing", _maxPercent);

            case ComState.PostInstall:
                return new ActionProgress("Finishing", null);

            case ComState.Finished:
                _maxPercent = 100;
                return new ActionProgress("Done", 100);

            default:
                return new ActionProgress("Working", null);
        }
    }

    private string FormatDownloadPhase(ulong bytesDownloaded, ulong bytesRequired)
    {
        if (bytesDownloaded == 0 && bytesRequired == 0)
        {
            return "Downloading";
        }

        var now = _clock();
        if (_dlStartAt is null && bytesDownloaded > 0)
        {
            _dlStartAt = now;
            _dlStartBytes = bytesDownloaded;
            _lastSpeedSampleAt = now;
            _lastSpeedSampleBytes = bytesDownloaded;
        }
        else if (_lastSpeedSampleAt is DateTimeOffset prevAt && bytesDownloaded > _lastSpeedSampleBytes)
        {
            double elapsed = (now - prevAt).TotalSeconds;
            if (elapsed >= 0.4)
            {
                _lastBytesPerSec = (bytesDownloaded - _lastSpeedSampleBytes) / elapsed;
                _lastSpeedSampleAt = now;
                _lastSpeedSampleBytes = bytesDownloaded;
            }
            else if (_dlStartAt is DateTimeOffset startAt && (now - startAt).TotalSeconds >= 0.4 && bytesDownloaded > _dlStartBytes)
            {
                _lastBytesPerSec = (bytesDownloaded - _dlStartBytes) / (now - startAt).TotalSeconds;
            }
        }

        string sizeText = bytesRequired > 0
            ? $"{FormatSize(bytesDownloaded)} / {FormatSize(bytesRequired)}"
            : FormatSize(bytesDownloaded);

        if (_lastBytesPerSec is double bps && bps >= 1024)
        {
            return $"Downloading · {sizeText} ({FormatSpeed(bps)})";
        }

        return $"Downloading · {sizeText}";
    }

    private static string FormatSize(ulong bytes)
    {
        double mb = bytes / (1024d * 1024d);
        if (mb >= 1.0)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{mb:0.0} MB");
        }
        double kb = bytes / 1024d;
        return string.Create(CultureInfo.InvariantCulture, $"{kb:0} KB");
    }

    private static string FormatSpeed(double bytesPerSec)
    {
        double mbps = bytesPerSec / (1024d * 1024d);
        if (mbps >= 1.0)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{mbps:0.0} MB/s");
        }
        double kbps = bytesPerSec / 1024d;
        return string.Create(CultureInfo.InvariantCulture, $"{kbps:0} KB/s");
    }
}
