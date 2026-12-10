using System.Text.Json;
using QuantumUpdater.Models;
using QuantumUpdater.Services.Winget;

namespace QuantumUpdater.Services.Inventory;

/// <summary>
/// Exports installed catalog package identifiers in a clean winget-compatible JSON backup (Task 31.2).
/// </summary>
public static class AppListExporter
{
    public sealed record ExportResult(int Count, string Json);

    public static ExportResult BuildExport(IReadOnlyList<AppEntry> apps, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(apps);

        var wingetIds = apps
            .Where(a => a.Source is AppSource.MicrosoftCatalog or AppSource.MicrosoftStore && PackageId.IsCatalogId(a.CatalogId))
            .Select(a => a.CatalogId!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var scoopIds = apps
            .Where(a => a.Source == AppSource.Scoop && !string.IsNullOrWhiteSpace(a.CatalogId))
            .Select(a => a.CatalogId!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var chocoIds = apps
            .Where(a => a.Source == AppSource.Chocolatey && !string.IsNullOrWhiteSpace(a.CatalogId))
            .Select(a => a.CatalogId!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var payload = new
        {
            CreationDate = now.ToString("yyyy-MM-ddTHH:mm:ssK"),
            WinGetVersion = "PatchMate-Export",
            Sources = new object[]
            {
                new
                {
                    SourceDetails = new
                    {
                        Argument = "https://cdn.winget.microsoft.com/cache",
                        Identifier = "Microsoft.Winget.Source_8wekyb3d8bbwe",
                        Name = "winget",
                        Type = "Microsoft.PreIndexed.Package",
                    },
                    Packages = wingetIds.Select(id => new { PackageIdentifier = id }).ToArray(),
                },
            },
            ScoopPackages = scoopIds,
            ChocolateyPackages = chocoIds,
        };

        var json = JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true });
        return new ExportResult(wingetIds.Count + scoopIds.Count + chocoIds.Count, json);
    }
}
