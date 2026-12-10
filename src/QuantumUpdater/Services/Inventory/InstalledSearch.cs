using QuantumUpdater.Models;

namespace QuantumUpdater.Services.Inventory;

/// <summary>
/// Multi-token, compact-normalized search matcher for the Installed screen (pure C#, testable).
/// Allows finding apps by name, publisher, package ID, version, or install folder
/// regardless of word order or missing spaces/hyphens.
/// </summary>
public static class InstalledSearch
{
    public static bool Matches(AppEntry app, string query)
    {
        ArgumentNullException.ThrowIfNull(app);
        if (string.IsNullOrWhiteSpace(query))
        {
            return true;
        }

        var tokens = query.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0)
        {
            return true;
        }

        var compactName = Compact(app.Name);
        var compactPub = Compact(app.Publisher);
        var compactId = Compact(app.CatalogId);

        foreach (var token in tokens)
        {
            var compactToken = Compact(token);
            bool tokenMatched =
                app.Name.Contains(token, StringComparison.OrdinalIgnoreCase)
                || (!string.IsNullOrEmpty(app.Publisher) && app.Publisher.Contains(token, StringComparison.OrdinalIgnoreCase))
                || (!string.IsNullOrEmpty(app.CatalogId) && app.CatalogId.Contains(token, StringComparison.OrdinalIgnoreCase))
                || (!string.IsNullOrEmpty(app.Version) && app.Version.Contains(token, StringComparison.OrdinalIgnoreCase))
                || (!string.IsNullOrEmpty(app.InstallLocation) && app.InstallLocation.Contains(token, StringComparison.OrdinalIgnoreCase))
                || (compactToken.Length >= 2 && (compactName.Contains(compactToken, StringComparison.OrdinalIgnoreCase)
                    || compactPub.Contains(compactToken, StringComparison.OrdinalIgnoreCase)
                    || compactId.Contains(compactToken, StringComparison.OrdinalIgnoreCase)));

            if (!tokenMatched)
            {
                return false;
            }
        }

        return true;
    }

    private static string Compact(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        Span<char> buf = value.Length <= 256 ? stackalloc char[value.Length] : new char[value.Length];
        int len = 0;
        foreach (char ch in value)
        {
            if (char.IsLetterOrDigit(ch))
            {
                buf[len++] = ch;
            }
        }

        return new string(buf[..len]);
    }
}
