using System.Text.Json;

namespace QuantumUpdater.Services;

/// <summary>
/// Persisted state for the first-run DeskVerve User Agreement (pure C#, no WinUI types).
/// </summary>
public sealed record UserAgreementState(
    bool Accepted,
    string? Version,
    DateTimeOffset? AcceptedAtUtc);

/// <summary>
/// Stores and checks acceptance of the DeskVerve User Agreement under
/// %LOCALAPPDATA%\QuantumUpdater\user-agreement.json via <see cref="SafeLocalFile"/>.
/// </summary>
public sealed class UserAgreementStore
{
    public const string CurrentVersion = "1.0";
    public const string FileName = "user-agreement.json";
    private const long MaxBytes = 16 * 1024;

    private static readonly string DefaultFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "QuantumUpdater");

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
    };

    private readonly string _folder;
    private readonly object _gate = new();

    public UserAgreementStore(string? folder = null)
    {
        _folder = string.IsNullOrWhiteSpace(folder) ? DefaultFolder : folder;
    }

    public static UserAgreementStore Default { get; } = new();

    public string Folder => _folder;

    public bool IsAccepted()
    {
        var state = Load();
        return state.Accepted
            && string.Equals(state.Version, CurrentVersion, StringComparison.Ordinal);
    }

    public UserAgreementState Load()
    {
        lock (_gate)
        {
            try
            {
                string? text = SafeLocalFile.TryReadText(_folder, FileName, MaxBytes);
                if (string.IsNullOrWhiteSpace(text))
                {
                    return new UserAgreementState(false, null, null);
                }

                return JsonSerializer.Deserialize<UserAgreementState>(text, JsonOptions)
                    ?? new UserAgreementState(false, null, null);
            }
            catch
            {
                return new UserAgreementState(false, null, null);
            }
        }
    }

    public UserAgreementState Accept()
    {
        lock (_gate)
        {
            var next = new UserAgreementState(true, CurrentVersion, DateTimeOffset.UtcNow);
            try
            {
                string json = JsonSerializer.Serialize(next, JsonOptions);
                SafeLocalFile.TryWriteText(_folder, FileName, json);
            }
            catch
            {
                // Keep in-memory flow clean even if %LOCALAPPDATA% is read-only.
            }

            return next;
        }
    }
}
