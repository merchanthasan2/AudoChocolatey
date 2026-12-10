using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using QuantumUpdater.Models;

namespace QuantumUpdater.Services;

/// <summary>Result of a GitHub release check.</summary>
public sealed record UpdateCheckResult(
    bool HasUpdate,
    string? LatestTag,
    string? ZipUrl,
    string Message);

/// <summary>Result of applying a verified official DeskVerve self-update.</summary>
public sealed record UpdateApplyResult(
    bool Started,
    string Message,
    bool ShouldExitApp);

/// <summary>
/// Checks GitHub Releases for newer official DeskVerve packages and applies verified
/// ZIP releases cleanly via staged extraction and detached robocopy swap.
/// </summary>
public sealed class UpdateService
{
    public const string LatestReleaseUrl =
        "https://api.github.com/repos/merchanthasan2/AudoChocolatey/releases/latest";

    public const long MaxZipBytes = 250L * 1024 * 1024;
    public const long MaxExtractedBytes = 600L * 1024 * 1024;
    public const int MaxZipEntries = 5000;
    private const int MaxRedirects = 4;

    private static readonly HttpClient HttpClient = CreateHttpClient();
    private static readonly HttpClient DownloadClient = CreateDownloadClient();

    private static HttpClient CreateHttpClient()
    {
        var handler = new HttpClientHandler
        {
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
        };
        var client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(30),
        };
        client.DefaultRequestHeaders.UserAgent.Clear();
        var version = typeof(UpdateService).Assembly.GetName().Version?.ToString(3) ?? "3.2.0";
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("PatchMate", version));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github.v3+json"));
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
        var client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromMinutes(10),
        };
        var version = typeof(UpdateService).Assembly.GetName().Version?.ToString(3) ?? "3.2.0";
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("PatchMate", version));
        return client;
    }

    public async Task<UpdateCheckResult> CheckAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            using var response = await HttpClient
                .GetAsync(LatestReleaseUrl, cancellationToken)
                .ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                return new UpdateCheckResult(
                    false,
                    null,
                    null,
                    $"Update check failed (HTTP {(int)response.StatusCode}).");
            }

            await using var stream = await response.Content
                .ReadAsStreamAsync(cancellationToken)
                .ConfigureAwait(false);

            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken)
                .ConfigureAwait(false);

            var root = doc.RootElement;
            var tagName = root.TryGetProperty("tag_name", out var tagEl)
                ? tagEl.GetString()
                : null;

            if (string.IsNullOrWhiteSpace(tagName))
            {
                return new UpdateCheckResult(false, null, null, "Release response missing tag_name.");
            }

            string? zipUrl = null;
            string? fallbackZipUrl = null;
            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assets.EnumerateArray())
                {
                    if (!asset.TryGetProperty("name", out var nameEl))
                    {
                        continue;
                    }

                    var name = nameEl.GetString();
                    if (name is not null && asset.TryGetProperty("browser_download_url", out var urlEl))
                    {
                        var candidate = urlEl.GetString();
                        if (!IsOfficialReleaseAssetUrl(candidate))
                        {
                            continue;
                        }

                        if (name.Contains("PatchMate-Windows.zip", StringComparison.OrdinalIgnoreCase))
                        {
                            zipUrl = candidate;
                            break;
                        }

                        if (name.Contains("DeskVerve-Windows.zip", StringComparison.OrdinalIgnoreCase)
                            || name.Contains("QuantumUpdater-Windows.zip", StringComparison.OrdinalIgnoreCase))
                        {
                            fallbackZipUrl ??= candidate;
                        }
                    }
                }
            }

            zipUrl ??= fallbackZipUrl;

            var latestVersion = ParseTagVersion(tagName);
            var current = AppVersion.Version;
            var hasUpdate = latestVersion > current;

            string message;
            if (!hasUpdate)
            {
                message = $"You are on {AppVersion.Label}. No newer release was found.";
            }
            else if (!string.IsNullOrWhiteSpace(zipUrl))
            {
                message = $"PatchMate {tagName} is available to download and install.";
            }
            else
            {
                message = $"PatchMate {tagName} was published on GitHub, but no official Windows ZIP package is attached yet.";
            }

            return new UpdateCheckResult(hasUpdate, tagName, zipUrl, message);
        }
        catch (OperationCanceledException)
        {
            return new UpdateCheckResult(false, null, null, "Cancelled.");
        }
        catch (Exception ex)
        {
            return new UpdateCheckResult(false, null, null, ex.Message);
        }
    }

    public async Task<UpdateApplyResult> ApplyUpdateAsync(
        UpdateCheckResult? check = null,
        IProgress<ActionProgress>? progress = null,
        Action? requestApplicationExit = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            progress?.Report(new ActionProgress("Checking official release", 5));
            check ??= await CheckAsync(cancellationToken).ConfigureAwait(false);
            if (!check.HasUpdate)
            {
                return new UpdateApplyResult(false, check.Message, false);
            }

            if (string.IsNullOrWhiteSpace(check.ZipUrl) || !IsOfficialReleaseAssetUrl(check.ZipUrl))
            {
                return new UpdateApplyResult(
                    false,
                    "No verified official PatchMate-Windows.zip asset was found on GitHub Releases.",
                    false);
            }

            var stagingRoot = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "QuantumUpdater",
                "self-update-staging",
                Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(stagingRoot);

            var zipPath = Path.Combine(stagingRoot, "PatchMate-Update.zip");
            var extractDir = Path.Combine(stagingRoot, "extracted");
            Directory.CreateDirectory(extractDir);

            try
            {
                progress?.Report(new ActionProgress($"Downloading {check.LatestTag ?? "update"}", 10));
                await DownloadVerifiedAssetAsync(check.ZipUrl, zipPath, progress, cancellationToken).ConfigureAwait(false);

                progress?.Report(new ActionProgress("Verifying & extracting package", 80));
                ExtractZipSafely(zipPath, extractDir, cancellationToken);

                var payloadDir = FindUpdatePayloadDirectory(extractDir);
                if (payloadDir is null)
                {
                    TryDeleteDirectory(stagingRoot);
                    return new UpdateApplyResult(
                        false,
                        "Downloaded archive did not contain a valid PatchMate.exe binary.",
                        false);
                }

                var targetExe = File.Exists(Path.Combine(payloadDir, "PatchMate.exe"))
                    ? "PatchMate.exe"
                    : File.Exists(Path.Combine(payloadDir, "DeskVerve.exe"))
                        ? "DeskVerve.exe"
                        : "QuantumUpdater.exe";

                var installDir = Path.GetFullPath(AppContext.BaseDirectory)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

                if (ContainsShellMetacharacters(stagingRoot)
                    || ContainsShellMetacharacters(payloadDir)
                    || ContainsShellMetacharacters(installDir))
                {
                    TryDeleteDirectory(stagingRoot);
                    return new UpdateApplyResult(
                        false,
                        "Install or staging path contains unsupported shell characters; self-update aborted safely.",
                        false);
                }

                progress?.Report(new ActionProgress("Preparing restart swap", 95));
                var scriptPath = Path.Combine(stagingRoot, "apply-update.cmd");
                var scriptContent = BuildSwapBatchScript(
                    Environment.ProcessId,
                    payloadDir,
                    installDir,
                    targetExe,
                    stagingRoot);
                await File.WriteAllTextAsync(scriptPath, scriptContent, cancellationToken).ConfigureAwait(false);

                var psi = new ProcessStartInfo("cmd.exe")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WorkingDirectory = stagingRoot,
                };
                psi.ArgumentList.Add("/c");
                psi.ArgumentList.Add(scriptPath);

                Process.Start(psi);
                progress?.Report(new ActionProgress("Restarting PatchMate", 100));
                requestApplicationExit?.Invoke();

                return new UpdateApplyResult(
                    true,
                    $"Installing PatchMate {check.LatestTag} and restarting…",
                    true);
            }
            catch
            {
                TryDeleteDirectory(stagingRoot);
                throw;
            }
        }
        catch (OperationCanceledException)
        {
            return new UpdateApplyResult(false, "Self-update cancelled.", false);
        }
        catch (Exception ex)
        {
            return new UpdateApplyResult(false, $"Self-update failed: {ex.Message}", false);
        }
    }

    public async Task<string> ApplyAsync(CancellationToken cancellationToken = default)
    {
        var result = await ApplyUpdateAsync(null, null, null, cancellationToken).ConfigureAwait(false);
        return result.Message;
    }

    public static bool IsOfficialReleaseAssetUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return false;
        }

        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri))
        {
            return false;
        }

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!string.IsNullOrEmpty(uri.UserInfo) || uri.IsLoopback)
        {
            return false;
        }

        var path = uri.AbsolutePath;
        if (path.Contains("..", StringComparison.Ordinal) || path.Contains('\\'))
        {
            return false;
        }

        var host = uri.Host;
        if (string.Equals(host, "github.com", StringComparison.OrdinalIgnoreCase))
        {
            return path.StartsWith("/merchanthasan2/AudoChocolatey/releases/download/", StringComparison.OrdinalIgnoreCase)
                || path.StartsWith("/merchanthasan2/PatchMate/releases/download/", StringComparison.OrdinalIgnoreCase)
                || path.StartsWith("/merchanthasan2/DeskVerve/releases/download/", StringComparison.OrdinalIgnoreCase);
        }

        return string.Equals(host, "objects.githubusercontent.com", StringComparison.OrdinalIgnoreCase)
            || string.Equals(host, "release-assets.githubusercontent.com", StringComparison.OrdinalIgnoreCase);
    }

    public static bool TryResolveSafeExtractPath(string destinationDirectory, string entryFullName, out string targetPath)
    {
        targetPath = string.Empty;
        if (string.IsNullOrWhiteSpace(destinationDirectory) || string.IsNullOrWhiteSpace(entryFullName))
        {
            return false;
        }

        if (Path.IsPathRooted(entryFullName) || entryFullName.Contains(':'))
        {
            return false;
        }

        var destFull = Path.GetFullPath(destinationDirectory);
        var destWithSep = destFull.EndsWith(Path.DirectorySeparatorChar)
            ? destFull
            : destFull + Path.DirectorySeparatorChar;

        var relative = entryFullName.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
        var candidate = Path.GetFullPath(Path.Combine(destFull, relative));
        if (!candidate.StartsWith(destWithSep, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        targetPath = candidate;
        return true;
    }

    public static bool ContainsShellMetacharacters(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return true;
        }

        foreach (char ch in value)
        {
            if (ch is '"' or '&' or '|' or '^' or '%' or '<' or '>' or '\r' or '\n')
            {
                return true;
            }
        }

        return false;
    }

    public static string? FindUpdatePayloadDirectory(string extractedRoot)
    {
        if (string.IsNullOrWhiteSpace(extractedRoot) || !Directory.Exists(extractedRoot))
        {
            return null;
        }

        if (HasValidExeIn(extractedRoot))
        {
            return extractedRoot;
        }

        foreach (var subDir in Directory.EnumerateDirectories(extractedRoot))
        {
            if (HasValidExeIn(subDir))
            {
                return subDir;
            }
        }

        return null;
    }

    public static bool HasPeDosHeader(string filePath)
    {
        try
        {
            var info = new FileInfo(filePath);
            if (!info.Exists || info.Length < 1024)
            {
                return false;
            }

            Span<byte> magic = stackalloc byte[2];
            using var fs = File.OpenRead(filePath);
            return fs.Read(magic) == 2 && magic[0] == 0x4D && magic[1] == 0x5A;
        }
        catch
        {
            return false;
        }
    }

    internal static string BuildSwapBatchScript(
        int pid,
        string sourceDir,
        string installDir,
        string exeName,
        string stagingDir)
    {
        return string.Join(
            "\r\n",
            "@echo off",
            "setlocal",
            "set /a tries=0",
            ":wait_loop",
            $"tasklist /FI \"PID eq {pid}\" 2>NUL | find /I \"{pid}\" >NUL",
            "if not errorlevel 1 (",
            "  set /a tries+=1",
            "  if %tries% GEQ 20 goto do_copy",
            "  ping 127.0.0.1 -n 2 >NUL",
            "  goto wait_loop",
            ")",
            ":do_copy",
            $"robocopy \"{sourceDir}\" \"{installDir}\" /E /R:4 /W:1 /NFL /NDL /NJH /NJS >NUL",
            "if %errorlevel% GEQ 8 exit /b %errorlevel%",
            $"if exist \"{installDir}\\{exeName}\" start \"\" \"{installDir}\\{exeName}\"",
            $"rmdir /S /Q \"{stagingDir}\" >NUL 2>NUL",
            "endlocal");
    }

    private static bool HasValidExeIn(string dir)
    {
        var patchMate = Path.Combine(dir, "PatchMate.exe");
        if (HasPeDosHeader(patchMate))
        {
            return true;
        }

        var deskVerve = Path.Combine(dir, "DeskVerve.exe");
        if (HasPeDosHeader(deskVerve))
        {
            return true;
        }

        var legacy = Path.Combine(dir, "QuantumUpdater.exe");
        return HasPeDosHeader(legacy);
    }

    private static async Task DownloadVerifiedAssetAsync(
        string assetUrl,
        string destinationFile,
        IProgress<ActionProgress>? progress,
        CancellationToken cancellationToken)
    {
        var currentUrl = assetUrl;
        HttpResponseMessage? response = null;

        try
        {
            for (int hop = 0; hop <= MaxRedirects; hop++)
            {
                if (!IsOfficialReleaseAssetUrl(currentUrl))
                {
                    throw new InvalidOperationException("Redirect left official GitHub release domains.");
                }

                response = await DownloadClient
                    .GetAsync(currentUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                    .ConfigureAwait(false);

                int code = (int)response.StatusCode;
                if (code is 301 or 302 or 303 or 307 or 308)
                {
                    var nextUri = response.Headers.Location;
                    response.Dispose();
                    response = null;

                    if (nextUri is null)
                    {
                        throw new InvalidOperationException("Redirect response missing Location header.");
                    }

                    currentUrl = nextUri.IsAbsoluteUri
                        ? nextUri.AbsoluteUri
                        : new Uri(new Uri(currentUrl), nextUri).AbsoluteUri;
                    continue;
                }

                break;
            }

            if (response is null || !response.IsSuccessStatusCode)
            {
                throw new InvalidOperationException(
                    $"Download failed (HTTP {(response is null ? 0 : (int)response.StatusCode)}).");
            }

            long? totalLength = response.Content.Headers.ContentLength;
            if (totalLength.HasValue && totalLength.Value > MaxZipBytes)
            {
                throw new InvalidOperationException("Update archive exceeds maximum allowed size.");
            }

            await using var netStream = await response.Content
                .ReadAsStreamAsync(cancellationToken)
                .ConfigureAwait(false);

            await using var fileStream = new FileStream(
                destinationFile,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 64 * 1024,
                useAsync: true);

            var buffer = new byte[64 * 1024];
            long received = 0;
            int lastPercent = -1;

            while (true)
            {
                int read = await netStream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                received += read;
                if (received > MaxZipBytes)
                {
                    throw new InvalidOperationException("Update archive exceeded maximum allowed size.");
                }

                await fileStream.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                if (totalLength.HasValue && totalLength.Value > 0)
                {
                    int pct = 10 + (int)Math.Clamp(received * 65L / totalLength.Value, 0, 65);
                    if (pct != lastPercent)
                    {
                        lastPercent = pct;
                        progress?.Report(new ActionProgress($"Downloading update ({received / (1024 * 1024)} MB)", pct));
                    }
                }
            }

            if (received < 1024)
            {
                throw new InvalidOperationException("Downloaded update archive is unexpectedly empty.");
            }
        }
        finally
        {
            response?.Dispose();
        }
    }

    private static void ExtractZipSafely(string zipPath, string extractDir, CancellationToken cancellationToken)
    {
        using var archive = ZipFile.OpenRead(zipPath);
        if (archive.Entries.Count > MaxZipEntries)
        {
            throw new InvalidOperationException("Update archive exceeds entry limit.");
        }

        long totalExtracted = 0;
        foreach (var entry in archive.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!TryResolveSafeExtractPath(extractDir, entry.FullName, out var targetPath))
            {
                throw new InvalidOperationException($"Unsafe zip entry path refused: {entry.FullName}");
            }

            if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'))
            {
                Directory.CreateDirectory(targetPath);
                continue;
            }

            var parentDir = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrEmpty(parentDir))
            {
                Directory.CreateDirectory(parentDir);
            }

            using var entryStream = entry.Open();
            using var outStream = File.Create(targetPath);
            var buf = new byte[64 * 1024];
            int n;
            while ((n = entryStream.Read(buf, 0, buf.Length)) > 0)
            {
                totalExtracted += n;
                if (totalExtracted > MaxExtractedBytes)
                {
                    throw new InvalidOperationException("Extracted update size exceeded safety cap.");
                }

                outStream.Write(buf, 0, n);
            }
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch
        {
            // Best-effort cleanup only.
        }
    }

    public static Version ParseTagVersion(string tag)
    {
        var cleaned = tag.Trim().TrimStart('v', 'V');
        if (Version.TryParse(cleaned, out var parsed))
        {
            return parsed;
        }

        var parts = new List<int>();
        foreach (var segment in cleaned.Split('.'))
        {
            var digits = "";
            foreach (var ch in segment)
            {
                if (char.IsDigit(ch))
                {
                    digits += ch;
                }
                else
                {
                    break;
                }
            }

            parts.Add(digits.Length > 0 ? int.Parse(digits, System.Globalization.CultureInfo.InvariantCulture) : 0);
        }

        while (parts.Count < 3)
        {
            parts.Add(0);
        }

        return new Version(parts[0], parts[1], parts[2]);
    }
}
