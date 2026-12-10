using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.Win32;
using QuantumUpdater.Models;
using QuantumUpdater.Services.Net;
using QuantumUpdater.Services.Winget;
using Windows.Management.Deployment;

namespace QuantumUpdater.Services;

/// <summary>
/// Resolves, normalizes, and caches real application icons (64px PE resources,
/// multi-frame ICOs, full-color MSIX logos, Start Menu shortcuts, App Paths,
/// winget manifest icons, and high-res website icons).
/// </summary>
public sealed class IconService
{
    private const int MaxMemoryEntries = 500;
    private const int MaxLocalFileBytes = 4 * 1024 * 1024;
    private static readonly TimeSpan HitTtl = TimeSpan.FromDays(30);
    private static readonly TimeSpan MissTtl = TimeSpan.FromHours(4);

    private static readonly string[] SkipExecutables =
        { "unins", "setup", "update", "crash", "helper", "elevate", "redist", "vcredist", "webview2", "squirrel" };

    private static readonly HttpClient HtmlHttp = CreateHtmlClient();

    private readonly WingetReader _reader;
    private readonly SafeIconFetcher _fetcher = new();
    private readonly string _cacheDir;
    private readonly ConcurrentDictionary<string, string?> _mem = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, Task<string?>> _inFlight = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lazy<IReadOnlyList<ShortcutTarget>> _shortcutIndex = new(BuildShortcutIndex, LazyThreadSafetyMode.ExecutionAndPublication);
    private readonly object _memGate = new();
    private readonly Queue<string> _memOrder = new();

    private sealed record ShortcutTarget(string Name, string NormalizedName, string TargetPath, string? IconPath, int IconIndex);

    public IconService(WingetReader reader, string? cacheDir = null)
    {
        _reader = reader ?? throw new ArgumentNullException(nameof(reader));
        _cacheDir = cacheDir ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "QuantumUpdater",
            "icons",
            "v2");
    }

    /// <summary>Returns a cached local image path immediately without starting network work, or null.</summary>
    public string? TryGetCachedPath(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return null;
        }

        if (_mem.TryGetValue(key, out var hit))
        {
            if (hit is not null && File.Exists(hit))
            {
                return hit;
            }
            _mem.TryRemove(key, out _);
        }

        if (TryFindDiskHit(key, out var diskPath))
        {
            RememberInMemory(key, diskPath);
            return diskPath;
        }

        return null;
    }

    /// <summary>Builds a WinUI <see cref="ImageSource"/> sized cleanly for the target pixel box.</summary>
    public static ImageSource? LoadImageSource(string filePath, int decodePixels)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return null;
        }

        try
        {
            return new BitmapImage(new Uri(filePath, UriKind.Absolute))
            {
                DecodePixelType = DecodePixelType.Logical,
                DecodePixelWidth = Math.Clamp(decodePixels, 16, 256),
            };
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Resolves and caches a real icon for an installed app.</summary>
    public Task<string?> ResolveInstalledAsync(AppEntry app, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(app);
        var key = app.Key;
        if (TryGetCachedPath(key) is string cached)
        {
            return Task.FromResult<string?>(cached);
        }

        if (IsKnownMiss(key))
        {
            return Task.FromResult<string?>(null);
        }

        return DedupeAsync(key, async () =>
        {
            var local = await Task.Run(() => ExtractLocalIcon(app), cancellationToken).ConfigureAwait(false);
            if (local is not null)
            {
                RememberInMemory(key, local);
                ClearMiss(key);
                return local;
            }

            if (!string.IsNullOrWhiteSpace(app.CatalogId))
            {
                var remote = await ResolveCatalogAsync(app.CatalogId, null, cancellationToken).ConfigureAwait(false);
                if (remote is not null)
                {
                    RememberInMemory(key, remote);
                    ClearMiss(key);
                    return remote;
                }
            }

            WriteMiss(key);
            return null;
        });
    }

    public Task<string?> ResolveCatalogAsync(string catalogId, CancellationToken cancellationToken = default)
        => ResolveCatalogAsync(catalogId, null, cancellationToken);

    /// <summary>Resolves and caches a real icon for a catalog/marketplace app.</summary>
    public Task<string?> ResolveCatalogAsync(string catalogId, string? fallbackHomepage, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(catalogId))
        {
            return Task.FromResult<string?>(null);
        }

        var cacheKey = "catalog:" + catalogId;
        if (TryGetCachedPath(cacheKey) is string cached)
        {
            return Task.FromResult<string?>(cached);
        }

        if (IsKnownMiss(cacheKey))
        {
            return Task.FromResult<string?>(null);
        }

        return DedupeAsync(cacheKey, async () =>
        {
            // 1. Bundled first-party product artwork (NetSpeed Boss, DeskVerve)
            var bundled = TryResolveBundledProductIcon(cacheKey, catalogId, catalogId);
            if (bundled is not null)
            {
                RememberInMemory(cacheKey, bundled);
                ClearMiss(cacheKey);
                return bundled;
            }

            // 2. Local Start Menu shortcut / App Paths match (if user has it installed already)
            var shortcutMatch = await Task.Run(() => TryExtractFromShortcuts(cacheKey, catalogId, catalogId), cancellationToken).ConfigureAwait(false);
            if (shortcutMatch is not null)
            {
                RememberInMemory(cacheKey, shortcutMatch);
                ClearMiss(cacheKey);
                return shortcutMatch;
            }

            CatalogDetails? details = null;
            if (PackageId.IsCatalogId(catalogId))
            {
                try
                {
                    details = await _reader.DetailsAsync(catalogId, cancellationToken).ConfigureAwait(false);
                }
                catch
                {
                    details = null;
                }
            }

            if (details is not null && details.Icons.Count > 0)
            {
                var orderedIcons = details.Icons
                    .OrderByDescending(i => string.Equals(i.FileType, "Png", StringComparison.OrdinalIgnoreCase));

                foreach (var icon in orderedIcons)
                {
                    var fetched = await TryFetchAndSaveRemoteIconAsync(cacheKey, icon.Url, details.Homepage ?? fallbackHomepage, icon.Sha256, cancellationToken).ConfigureAwait(false);
                    if (fetched is not null)
                    {
                        RememberInMemory(cacheKey, fetched);
                        ClearMiss(cacheKey);
                        return fetched;
                    }
                }
            }

            var homepage = !string.IsNullOrWhiteSpace(details?.Homepage) ? details!.Homepage : fallbackHomepage;
            if (!string.IsNullOrWhiteSpace(homepage))
            {
                var fetched = await TryFetchFromHomepageAsync(cacheKey, homepage!, cancellationToken).ConfigureAwait(false);
                if (fetched is not null)
                {
                    RememberInMemory(cacheKey, fetched);
                    ClearMiss(cacheKey);
                    return fetched;
                }
            }

            WriteMiss(cacheKey);
            return null;
        });
    }

    private Task<string?> DedupeAsync(string key, Func<Task<string?>> work)
    {
        var task = _inFlight.GetOrAdd(key, _ => RunTrackedAsync(key, work));
        return task;
    }

    private async Task<string?> RunTrackedAsync(string key, Func<Task<string?>> work)
    {
        try
        {
            return await work().ConfigureAwait(false);
        }
        finally
        {
            _inFlight.TryRemove(key, out _);
        }
    }

    private async Task<string?> TryFetchAndSaveRemoteIconAsync(
        string cacheKey,
        string? url,
        string? makerSite,
        string? sha256,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return null;
        }

        var img = await _fetcher.FetchImageAsync(url, makerSite, sha256, cancellationToken).ConfigureAwait(false);
        if (img is null)
        {
            return null;
        }

        if (string.Equals(img.Extension, ".ico", StringComparison.OrdinalIgnoreCase))
        {
            var png = IconCodec.DecodeBestIcoFrameToPng(img.Data, out _, out _);
            if (png is not null)
            {
                return SaveImageBytes(cacheKey, png, ".png");
            }
        }

        return SaveImageBytes(cacheKey, img.Data, img.Extension);
    }

    private async Task<string?> TryFetchFromHomepageAsync(string cacheKey, string homepage, CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(homepage, UriKind.Absolute, out var homeUri) || homeUri.Scheme != Uri.UriSchemeHttps)
        {
            return null;
        }

        IReadOnlyList<Uri> candidates;
        try
        {
            using var resp = await HtmlHttp.GetAsync(homeUri, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                candidates = IconCodec.RankHomepageIconCandidates(string.Empty, homeUri);
            }
            else
            {
                var finalUri = resp.RequestMessage?.RequestUri ?? homeUri;
                var html = await ReadBoundedTextAsync(resp.Content, 256 * 1024, cancellationToken).ConfigureAwait(false);
                candidates = IconCodec.RankHomepageIconCandidates(html, finalUri);
            }
        }
        catch
        {
            candidates = IconCodec.RankHomepageIconCandidates(string.Empty, homeUri);
        }

        byte[]? smallFallbackBytes = null;
        string? smallFallbackExt = null;

        foreach (var cand in candidates.Take(6))
        {
            var img = await _fetcher.FetchImageAsync(cand.AbsoluteUri, homepage, null, cancellationToken).ConfigureAwait(false);
            if (img is null)
            {
                continue;
            }

            if (string.Equals(img.Extension, ".ico", StringComparison.OrdinalIgnoreCase))
            {
                var png = IconCodec.DecodeBestIcoFrameToPng(img.Data, out int w, out int h);
                if (png is null)
                {
                    continue;
                }

                if (w >= 32 && h >= 32)
                {
                    return SaveImageBytes(cacheKey, png, ".png");
                }

                smallFallbackBytes ??= png;
                smallFallbackExt ??= ".png";
                continue;
            }

            if (IconCodec.TryGetPngDimensions(img.Data, out int pw, out int ph) && (pw < 24 || ph < 24))
            {
                smallFallbackBytes ??= img.Data;
                smallFallbackExt ??= ".png";
                continue;
            }

            return SaveImageBytes(cacheKey, img.Data, img.Extension);
        }

        if (smallFallbackBytes is not null && smallFallbackExt is not null)
        {
            return SaveImageBytes(cacheKey, smallFallbackBytes, smallFallbackExt);
        }

        return null;
    }

    private string? ExtractLocalIcon(AppEntry app)
    {
        Directory.CreateDirectory(_cacheDir);

        // 1. Bundled first-party product icons (NetSpeed Boss, DeskVerve)
        var bundled = TryResolveBundledProductIcon(app.Key, app.Name, app.CatalogId);
        if (bundled is not null)
        {
            return bundled;
        }

        // 2. DisplayIcon from Registry
        if (!string.IsNullOrWhiteSpace(app.DisplayIcon) && ParseDisplayIcon(app.DisplayIcon, out var iconPath, out var iconIndex))
        {
            if (File.Exists(iconPath))
            {
                var ext = Path.GetExtension(iconPath).ToLowerInvariant();
                if (ext is ".png" or ".jpg" or ".jpeg")
                {
                    return SaveFileCopy(app.Key, iconPath, ext);
                }
                if (ext == ".ico")
                {
                    var normalizedIco = TryNormalizeIcoFileToCache(app.Key, iconPath);
                    if (normalizedIco is not null)
                    {
                        return normalizedIco;
                    }
                }
                if (ext is ".exe" or ".dll" or ".cpl")
                {
                    var extracted = ExtractExeIconPng(app.Key, iconPath, iconIndex);
                    if (extracted is not null)
                    {
                        return extracted;
                    }
                }
            }
        }

        // 3. Store / MSIX manifest full-color logo
        if (app.Source == AppSource.MicrosoftStore || !string.IsNullOrWhiteSpace(app.StoreFullName))
        {
            var storeLogo = FindMsixLogo(app);
            if (storeLogo is not null)
            {
                return SaveFileCopy(app.Key, storeLogo, Path.GetExtension(storeLogo));
            }
        }

        // 4. Main executable inside InstallLocation
        if (!string.IsNullOrWhiteSpace(app.InstallLocation) && Directory.Exists(app.InstallLocation))
        {
            var exe = FindMainExecutable(app.InstallLocation, app.Name, app.CatalogId);
            if (exe is not null)
            {
                var extracted = ExtractExeIconPng(app.Key, exe, 0);
                if (extracted is not null)
                {
                    return extracted;
                }
            }
        }

        // 5. Start Menu / Desktop .lnk & Windows App Paths fallback
        var shortcut = TryExtractFromShortcuts(app.Key, app.Name, app.CatalogId);
        if (shortcut is not null)
        {
            return shortcut;
        }

        return null;
    }

    private string? TryResolveBundledProductIcon(string cacheKey, string? name, string? catalogId)
    {
        string brandDir = Path.Combine(AppContext.BaseDirectory, "Assets", "Brand");
        if (MatchesProductToken(name, catalogId, "netspeedboss", "Net.NetSpeedBoss", "9NP6V92XWLSH", "NetSpeed Boss"))
        {
            var nsb = Path.Combine(brandDir, "netspeedboss-icon.png");
            if (File.Exists(nsb))
            {
                return SaveFileCopy(cacheKey, nsb, ".png");
            }
        }

        if (MatchesProductToken(name, catalogId, "PatchMate", "DeskVerve", "QuantumUpdater", "DeskVerve.Utility"))
        {
            var dv = Path.Combine(brandDir, "patchmate-emblem-256.png");
            if (File.Exists(dv))
            {
                return SaveFileCopy(cacheKey, dv, ".png");
            }
        }

        return null;
    }

    private static bool MatchesProductToken(string? name, string? catalogId, params string[] tokens)
    {
        foreach (var token in tokens)
        {
            if ((!string.IsNullOrWhiteSpace(catalogId) && catalogId.Contains(token, StringComparison.OrdinalIgnoreCase))
                || (!string.IsNullOrWhiteSpace(name) && name.Contains(token, StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
        }
        return false;
    }

    private string? TryExtractFromShortcuts(string cacheKey, string? appName, string? catalogId)
    {
        var list = _shortcutIndex.Value;
        if (list.Count == 0)
        {
            return null;
        }

        var normName = NormalizeMatchToken(appName);
        var normCat = NormalizeMatchToken(catalogId);
        var tailCat = NormalizeMatchToken(catalogId?.Split('.', '-', '_').LastOrDefault());

        ShortcutTarget? best = null;
        int bestScore = 0;

        foreach (var entry in list)
        {
            int score = 0;
            if (!string.IsNullOrEmpty(normName))
            {
                if (string.Equals(entry.NormalizedName, normName, StringComparison.Ordinal))
                {
                    score = 100;
                }
                else if (entry.NormalizedName.Contains(normName, StringComparison.Ordinal) || normName.Contains(entry.NormalizedName, StringComparison.Ordinal))
                {
                    score = Math.Min(entry.NormalizedName.Length, normName.Length) >= 4 ? 70 : 0;
                }
            }

            if (score < 80 && !string.IsNullOrEmpty(tailCat) && tailCat.Length >= 3)
            {
                var stem = NormalizeMatchToken(Path.GetFileNameWithoutExtension(entry.TargetPath));
                if (string.Equals(entry.NormalizedName, tailCat, StringComparison.Ordinal) || string.Equals(stem, tailCat, StringComparison.Ordinal))
                {
                    score = Math.Max(score, 85);
                }
                else if (entry.NormalizedName.Contains(tailCat, StringComparison.Ordinal) || stem.Contains(tailCat, StringComparison.Ordinal))
                {
                    score = Math.Max(score, 60);
                }
            }

            if (score > bestScore)
            {
                bestScore = score;
                best = entry;
            }
        }

        if (best is null || bestScore < 60)
        {
            return null;
        }

        var source = !string.IsNullOrWhiteSpace(best.IconPath) && File.Exists(best.IconPath)
            ? best.IconPath
            : best.TargetPath;

        if (string.IsNullOrWhiteSpace(source) || !File.Exists(source))
        {
            return null;
        }

        var ext = Path.GetExtension(source).ToLowerInvariant();
        if (ext == ".ico")
        {
            return TryNormalizeIcoFileToCache(cacheKey, source);
        }
        if (ext is ".png" or ".jpg" or ".jpeg")
        {
            return SaveFileCopy(cacheKey, source, ext);
        }
        if (ext is ".exe" or ".dll")
        {
            return ExtractExeIconPng(cacheKey, source, best.IconIndex);
        }

        return null;
    }

    internal static bool ParseDisplayIcon(string raw, out string path, out int index)
    {
        path = string.Empty;
        index = 0;

        var s = raw.Trim();
        if (s.Length == 0)
        {
            return false;
        }

        if (s.StartsWith('"'))
        {
            int endQuote = s.IndexOf('"', 1);
            if (endQuote > 1)
            {
                path = s[1..endQuote];
                var rest = s[(endQuote + 1)..].TrimStart(',', ' ');
                if (int.TryParse(rest, out int parsed))
                {
                    index = parsed;
                }
                path = Environment.ExpandEnvironmentVariables(path);
                return !string.IsNullOrWhiteSpace(path);
            }
        }

        int comma = s.LastIndexOf(',');
        if (comma > 0 && int.TryParse(s[(comma + 1)..].Trim(), out int idx))
        {
            path = Environment.ExpandEnvironmentVariables(s[..comma].Trim());
            index = idx;
            return !string.IsNullOrWhiteSpace(path);
        }

        path = Environment.ExpandEnvironmentVariables(s);
        return !string.IsNullOrWhiteSpace(path);
    }

    private static string? FindMsixLogo(AppEntry app)
    {
        var installRoot = app.InstallLocation;
        if ((string.IsNullOrWhiteSpace(installRoot) || !Directory.Exists(installRoot))
            && !string.IsNullOrWhiteSpace(app.StoreFullName)
            && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
        {
            try
            {
                var pkg = new PackageManager().FindPackageForUser(string.Empty, app.StoreFullName);
                installRoot = pkg?.InstalledPath;
            }
            catch
            {
                installRoot = null;
            }
        }

        if (string.IsNullOrWhiteSpace(installRoot) || !Directory.Exists(installRoot))
        {
            return null;
        }

        try
        {
            var manifest = Path.Combine(installRoot, "AppxManifest.xml");
            if (!File.Exists(manifest))
            {
                return null;
            }

            var doc = XDocument.Load(manifest);
            var candidates = new List<(string Rel, int Priority)>();

            var vis = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "VisualElements");
            if (vis is not null)
            {
                var sq44 = vis.Attribute("Square44x44Logo")?.Value;
                if (!string.IsNullOrWhiteSpace(sq44)) candidates.Add((sq44, 100));
                var sq150 = vis.Attribute("Square150x150Logo")?.Value;
                if (!string.IsNullOrWhiteSpace(sq150)) candidates.Add((sq150, 90));
            }

            var logoRel = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "Logo")?.Value;
            if (!string.IsNullOrWhiteSpace(logoRel))
            {
                candidates.Add((logoRel, 80));
            }

            foreach (var (rel, _) in candidates.OrderByDescending(c => c.Priority))
            {
                var relPath = rel.Replace('/', '\\');
                var exact = Path.Combine(installRoot, relPath);
                if (File.Exists(exact))
                {
                    return exact;
                }

                var dir = Path.GetDirectoryName(exact);
                var stem = Path.GetFileNameWithoutExtension(exact);
                var ext = Path.GetExtension(exact);
                if (dir is null || !Directory.Exists(dir))
                {
                    continue;
                }

                var matches = Directory.GetFiles(dir, $"{stem}*{ext}");
                if (matches.Length > 0)
                {
                    // Prefer full-color scaled / sized assets; avoid monochrome altform-unplated or high-contrast silhouettes.
                    var best = matches
                        .OrderByDescending(ScoreMsixAssetPath)
                        .First();
                    return best;
                }
            }
        }
        catch
        {
            // Ignore malformed manifests.
        }

        return null;
    }

    private static int ScoreMsixAssetPath(string path)
    {
        var name = Path.GetFileName(path).ToLowerInvariant();
        int score = 100;
        if (name.Contains("altform-unplated") || name.Contains("altform-lightunplated")) score -= 80;
        if (name.Contains("contrast-black") || name.Contains("contrast-white")) score -= 120;
        if (name.Contains("targetsize-64") || name.Contains("scale-200")) score += 60;
        else if (name.Contains("targetsize-48") || name.Contains("targetsize-96")) score += 50;
        else if (name.Contains("scale-150") || name.Contains("scale-125") || name.Contains("targetsize-32")) score += 30;
        else if (name.Contains("scale-100") || name.Contains("targetsize-44")) score += 25;
        return score;
    }

    private static string? FindMainExecutable(string installDir, string appName, string? catalogId)
    {
        try
        {
            var candidates = new List<string>();
            candidates.AddRange(Directory.GetFiles(installDir, "*.exe", SearchOption.TopDirectoryOnly));
            foreach (var sub in Directory.GetDirectories(installDir))
            {
                var dirName = Path.GetFileName(sub).ToLowerInvariant();
                if (dirName is "bin" or "app" || dirName.StartsWith("app-", StringComparison.Ordinal))
                {
                    candidates.AddRange(Directory.GetFiles(sub, "*.exe", SearchOption.TopDirectoryOnly));
                }
            }

            var normApp = NormalizeMatchToken(appName);
            var normTail = NormalizeMatchToken(catalogId?.Split('.', '-', '_').LastOrDefault());

            string? bestPath = null;
            int bestScore = int.MinValue;

            foreach (var file in candidates)
            {
                var stem = Path.GetFileNameWithoutExtension(file).ToLowerInvariant();
                if (SkipExecutables.Any(skip => stem.Contains(skip, StringComparison.Ordinal)))
                {
                    continue;
                }

                var normStem = NormalizeMatchToken(stem);
                int score = 10;
                if (!string.IsNullOrEmpty(normApp) && (normStem == normApp || normApp.Contains(normStem, StringComparison.Ordinal) || normStem.Contains(normApp, StringComparison.Ordinal)))
                {
                    score += 200;
                }
                if (!string.IsNullOrEmpty(normTail) && normTail.Length >= 3 && (normStem == normTail || normStem.Contains(normTail, StringComparison.Ordinal)))
                {
                    score += 150;
                }

                try
                {
                    long len = new FileInfo(file).Length;
                    if (len > 500_000) score += 20;
                }
                catch
                {
                    // Ignore size check failures.
                }

                if (score > bestScore)
                {
                    bestScore = score;
                    bestPath = file;
                }
            }

            return bestPath;
        }
        catch
        {
            return null;
        }
    }

    private string? TryNormalizeIcoFileToCache(string cacheKey, string icoPath)
    {
        try
        {
            var info = new FileInfo(icoPath);
            if (!info.Exists || info.Length == 0 || info.Length > MaxLocalFileBytes)
            {
                return null;
            }

            var bytes = File.ReadAllBytes(icoPath);
            var png = IconCodec.DecodeBestIcoFrameToPng(bytes, out _, out _);
            if (png is not null)
            {
                return SaveImageBytes(cacheKey, png, ".png");
            }

            return ExtractExeIconPng(cacheKey, icoPath, 0);
        }
        catch
        {
            return null;
        }
    }

    private string? ExtractExeIconPng(string cacheKey, string exePath, int iconIndex)
    {
        IntPtr[] hIcons = new IntPtr[1];
        uint[] ids = new uint[1];

        foreach (int targetSize in new[] { 64, 48, 32 })
        {
            uint extracted = NativeMethods.PrivateExtractIconsW(exePath, iconIndex, targetSize, targetSize, hIcons, ids, 1, 0);
            if (extracted >= 1 && hIcons[0] != IntPtr.Zero)
            {
                try
                {
                    var png = ConvertHIconToPngBytes(hIcons[0]);
                    if (png is not null)
                    {
                        return SaveImageBytes(cacheKey, png, ".png");
                    }
                }
                finally
                {
                    NativeMethods.DestroyIcon(hIcons[0]);
                    hIcons[0] = IntPtr.Zero;
                }
            }
        }

        var large = new IntPtr[1];
        if (NativeMethods.ExtractIconExW(exePath, iconIndex, large, null, 1) >= 1 && large[0] != IntPtr.Zero)
        {
            try
            {
                var png = ConvertHIconToPngBytes(large[0]);
                if (png is not null)
                {
                    return SaveImageBytes(cacheKey, png, ".png");
                }
            }
            finally
            {
                NativeMethods.DestroyIcon(large[0]);
            }
        }

        return null;
    }

    private static byte[]? ConvertHIconToPngBytes(IntPtr hIcon)
    {
        if (!NativeMethods.GetIconInfo(hIcon, out var info))
        {
            return null;
        }

        try
        {
            int width = 32;
            int height = 32;
            if (info.hbmColor != IntPtr.Zero && NativeMethods.GetObject(info.hbmColor, Marshal.SizeOf<NativeMethods.BITMAP>(), out var bmp) > 0)
            {
                width = Math.Clamp(bmp.bmWidth, 1, 256);
                height = Math.Clamp(bmp.bmHeight, 1, 256);
            }
            else if (info.hbmMask != IntPtr.Zero && NativeMethods.GetObject(info.hbmMask, Marshal.SizeOf<NativeMethods.BITMAP>(), out var maskBmp) > 0)
            {
                width = Math.Clamp(maskBmp.bmWidth, 1, 256);
                height = Math.Clamp(maskBmp.bmHeight, 1, 256);
            }

            if (info.hbmColor == IntPtr.Zero)
            {
                return null;
            }

            var dc = NativeMethods.GetDC(IntPtr.Zero);
            if (dc == IntPtr.Zero)
            {
                return null;
            }

            try
            {
                var bi = new NativeMethods.BITMAPINFO
                {
                    bmiHeader = new NativeMethods.BITMAPINFOHEADER
                    {
                        biSize = (uint)Marshal.SizeOf<NativeMethods.BITMAPINFOHEADER>(),
                        biWidth = width,
                        biHeight = -height, // Top-down scanlines
                        biPlanes = 1,
                        biBitCount = 32,
                        biCompression = 0, // BI_RGB
                    },
                };

                var colorPixels = new byte[width * height * 4];
                if (NativeMethods.GetDIBits(dc, info.hbmColor, 0, (uint)height, colorPixels, ref bi, 0) == 0)
                {
                    return null;
                }

                byte[]? maskPixels = null;
                if (info.hbmMask != IntPtr.Zero)
                {
                    maskPixels = new byte[width * height * 4];
                    if (NativeMethods.GetDIBits(dc, info.hbmMask, 0, (uint)height, maskPixels, ref bi, 0) == 0)
                    {
                        maskPixels = null;
                    }
                }

                return IconCodec.NormalizeBgraAndEncodePng(colorPixels, maskPixels, width, height);
            }
            finally
            {
                NativeMethods.ReleaseDC(IntPtr.Zero, dc);
            }
        }
        finally
        {
            if (info.hbmColor != IntPtr.Zero) NativeMethods.DeleteObject(info.hbmColor);
            if (info.hbmMask != IntPtr.Zero) NativeMethods.DeleteObject(info.hbmMask);
        }
    }

    private string? SaveFileCopy(string cacheKey, string srcPath, string ext)
    {
        try
        {
            var info = new FileInfo(srcPath);
            if (!info.Exists || info.Length == 0 || info.Length > MaxLocalFileBytes)
            {
                return null;
            }

            Directory.CreateDirectory(_cacheDir);
            var cleanExt = string.IsNullOrWhiteSpace(ext) ? ".png" : (ext.StartsWith('.') ? ext : "." + ext);
            var dst = Path.Combine(_cacheDir, HashKey(cacheKey) + cleanExt);
            File.Copy(srcPath, dst, overwrite: true);
            return dst;
        }
        catch
        {
            return null;
        }
    }

    private string? SaveImageBytes(string cacheKey, byte[] bytes, string ext)
    {
        try
        {
            Directory.CreateDirectory(_cacheDir);
            var cleanExt = string.IsNullOrWhiteSpace(ext) ? ".png" : (ext.StartsWith('.') ? ext : "." + ext);
            var dst = Path.Combine(_cacheDir, HashKey(cacheKey) + cleanExt);
            File.WriteAllBytes(dst, bytes);
            return dst;
        }
        catch
        {
            return null;
        }
    }

    private bool TryFindDiskHit(string key, out string path)
    {
        path = string.Empty;
        if (!Directory.Exists(_cacheDir))
        {
            return false;
        }

        var stem = HashKey(key);
        foreach (var ext in new[] { ".png", ".ico", ".jpg", ".jpeg" })
        {
            var candidate = Path.Combine(_cacheDir, stem + ext);
            if (File.Exists(candidate))
            {
                var age = DateTime.UtcNow - File.GetLastWriteTimeUtc(candidate);
                if (age < HitTtl)
                {
                    path = candidate;
                    return true;
                }
            }
        }

        return false;
    }

    private bool IsKnownMiss(string key)
    {
        var miss = Path.Combine(_cacheDir, HashKey(key) + ".miss");
        if (!File.Exists(miss))
        {
            return false;
        }

        var age = DateTime.UtcNow - File.GetLastWriteTimeUtc(miss);
        return age < MissTtl;
    }

    private void WriteMiss(string key)
    {
        try
        {
            Directory.CreateDirectory(_cacheDir);
            File.WriteAllText(Path.Combine(_cacheDir, HashKey(key) + ".miss"), DateTime.UtcNow.ToString("O"));
        }
        catch
        {
            // Ignore cache write failures.
        }
    }

    private void ClearMiss(string key)
    {
        try
        {
            var miss = Path.Combine(_cacheDir, HashKey(key) + ".miss");
            if (File.Exists(miss)) File.Delete(miss);
        }
        catch
        {
            // Ignore cleanup failure.
        }
    }

    private void RememberInMemory(string key, string path)
    {
        lock (_memGate)
        {
            if (_mem.TryAdd(key, path))
            {
                _memOrder.Enqueue(key);
                while (_memOrder.Count > MaxMemoryEntries)
                {
                    var oldest = _memOrder.Dequeue();
                    _mem.TryRemove(oldest, out _);
                }
            }
            else
            {
                _mem[key] = path;
            }
        }
    }

    private static IReadOnlyList<ShortcutTarget> BuildShortcutIndex()
    {
        var list = new List<ShortcutTarget>();
        var dirs = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.Programs),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
        };

        foreach (var root in dirs.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
            {
                continue;
            }

            try
            {
                foreach (var lnk in Directory.EnumerateFiles(root, "*.lnk", SearchOption.AllDirectories))
                {
                    var name = Path.GetFileNameWithoutExtension(lnk);
                    if (name.Contains("uninstall", StringComparison.OrdinalIgnoreCase)
                        || name.Contains("help", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (TryReadLnkTarget(lnk, out var targetPath, out var iconPath, out int iconIndex))
                    {
                        list.Add(new ShortcutTarget(name, NormalizeMatchToken(name), targetPath, iconPath, iconIndex));
                    }
                }
            }
            catch
            {
                // Skip unreadable folders.
            }
        }

        // Also index App Paths (HKLM + HKCU)
        foreach (var rootKey in new[] { Registry.LocalMachine, Registry.CurrentUser })
        {
            try
            {
                using var appPaths = rootKey.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths");
                if (appPaths is null) continue;
                foreach (var subName in appPaths.GetSubKeyNames())
                {
                    using var sub = appPaths.OpenSubKey(subName);
                    var rawVal = sub?.GetValue(null) as string;
                    if (string.IsNullOrWhiteSpace(rawVal)) continue;
                    var exePath = Environment.ExpandEnvironmentVariables(rawVal.Trim().Trim('"'));
                    if (File.Exists(exePath))
                    {
                        var stem = Path.GetFileNameWithoutExtension(subName);
                        list.Add(new ShortcutTarget(stem, NormalizeMatchToken(stem), exePath, null, 0));
                    }
                }
            }
            catch
            {
                // Ignore registry read error.
            }
        }

        return list;
    }

    private static bool TryReadLnkTarget(string lnkPath, out string targetPath, out string? iconPath, out int iconIndex)
    {
        targetPath = string.Empty;
        iconPath = null;
        iconIndex = 0;

        object? shellObj = null;
        try
        {
            var clsid = new Guid("00021401-0000-0000-C000-000000000046");
            var linkType = Type.GetTypeFromCLSID(clsid);
            if (linkType is null)
            {
                return false;
            }

            shellObj = Activator.CreateInstance(linkType);
            if (shellObj is not NativeMethods.IShellLinkW link || shellObj is not NativeMethods.IPersistFile persist)
            {
                return false;
            }

            persist.Load(lnkPath, 0);

            var targetBuf = new StringBuilder(260);
            link.GetPath(targetBuf, targetBuf.Capacity, IntPtr.Zero, 0);
            targetPath = Environment.ExpandEnvironmentVariables(targetBuf.ToString().Trim());

            var iconBuf = new StringBuilder(260);
            link.GetIconLocation(iconBuf, iconBuf.Capacity, out iconIndex);
            var rawIcon = Environment.ExpandEnvironmentVariables(iconBuf.ToString().Trim());
            if (!string.IsNullOrWhiteSpace(rawIcon))
            {
                iconPath = rawIcon;
            }

            return !string.IsNullOrWhiteSpace(targetPath) || !string.IsNullOrWhiteSpace(iconPath);
        }
        catch
        {
            return false;
        }
        finally
        {
            if (shellObj is not null && Marshal.IsComObject(shellObj))
            {
                Marshal.FinalReleaseComObject(shellObj);
            }
        }
    }

    private static string NormalizeMatchToken(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return string.Empty;
        }

        var sb = new StringBuilder(input.Length);
        foreach (char c in input)
        {
            if (char.IsLetterOrDigit(c))
            {
                sb.Append(char.ToLowerInvariant(c));
            }
        }
        return sb.ToString();
    }

    private static string HashKey(string key) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key.ToLowerInvariant())))[..20].ToLowerInvariant();

    private static HttpClient CreateHtmlClient()
    {
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 3,
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
        };
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(5) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("PatchMate/3.2");
        return client;
    }

    private static async Task<string> ReadBoundedTextAsync(HttpContent content, int maxBytes, CancellationToken ct)
    {
        using var stream = await content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        var buf = new byte[Math.Min(maxBytes, 64 * 1024)];
        using var ms = new MemoryStream();
        int read;
        while (ms.Length < maxBytes && (read = await stream.ReadAsync(buf.AsMemory(0, (int)Math.Min(buf.Length, maxBytes - ms.Length)), ct).ConfigureAwait(false)) > 0)
        {
            ms.Write(buf, 0, read);
        }

        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static class NativeMethods
    {
        [ComImport]
        [Guid("000214F9-0000-0000-C000-000000000046")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IShellLinkW
        {
            void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cchMaxPath, IntPtr pfd, int fFlags);
            void GetIDList(out IntPtr ppidl);
            void SetIDList(IntPtr pidl);
            void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cchMaxName);
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
            void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cchMaxPath);
            void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
            void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cchMaxPath);
            void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
            void GetHotkey(out short pwHotkey);
            void SetHotkey(short wHotkey);
            void GetShowCmd(out int piShowCmd);
            void SetShowCmd(int iShowCmd);
            void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cchIconPath, out int piIcon);
            void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
            void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, int dwReserved);
            void Resolve(IntPtr hwnd, int fFlags);
            void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
        }

        [ComImport]
        [Guid("0000010b-0000-0000-C000-000000000046")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IPersistFile
        {
            void GetClassID(out Guid pClassID);
            [PreserveSig] int IsDirty();
            void Load([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, uint dwMode);
            void Save([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, bool fRemember);
            void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string pszFileName);
            void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string ppszFileName);
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        internal static extern uint PrivateExtractIconsW(
            string szFileName,
            int nIconIndex,
            int cxIcon,
            int cyIcon,
            [Out] IntPtr[] phicon,
            [Out] uint[] piconid,
            uint nIcons,
            uint flags);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        internal static extern uint ExtractIconExW(string lpszFile, int nIconIndex, IntPtr[]? phiconLarge, IntPtr[]? phiconSmall, uint nIcons);

        [DllImport("user32.dll")]
        internal static extern bool DestroyIcon(IntPtr hIcon);

        [DllImport("user32.dll")]
        internal static extern bool GetIconInfo(IntPtr hIcon, out ICONINFO piconinfo);

        [DllImport("user32.dll")]
        internal static extern IntPtr GetDC(IntPtr hWnd);

        [DllImport("user32.dll")]
        internal static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

        [DllImport("gdi32.dll")]
        internal static extern bool DeleteObject(IntPtr hObject);

        [DllImport("gdi32.dll", CharSet = CharSet.Auto)]
        internal static extern int GetObject(IntPtr hObj, int cbSize, out BITMAP pv);

        [DllImport("gdi32.dll")]
        internal static extern int GetDIBits(IntPtr hdc, IntPtr hbmp, uint uStartScan, uint cScanLines, [Out] byte[] lpvBits, ref BITMAPINFO lpbmi, uint uUsage);

        [StructLayout(LayoutKind.Sequential)]
        internal struct ICONINFO
        {
            public bool fIcon;
            public int xHotspot;
            public int yHotspot;
            public IntPtr hbmMask;
            public IntPtr hbmColor;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct BITMAP
        {
            public int bmType;
            public int bmWidth;
            public int bmHeight;
            public int bmWidthBytes;
            public ushort bmPlanes;
            public ushort bmBitsPixel;
            public IntPtr bmBits;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct BITMAPINFOHEADER
        {
            public uint biSize;
            public int biWidth;
            public int biHeight;
            public ushort biPlanes;
            public ushort biBitCount;
            public uint biCompression;
            public uint biSizeImage;
            public int biXPelsPerMeter;
            public int biYPelsPerMeter;
            public uint biClrUsed;
            public uint biClrImportant;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct BITMAPINFO
        {
            public BITMAPINFOHEADER bmiHeader;
            public uint bmiColors;
        }
    }
}
