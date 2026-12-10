namespace QuantumUpdater.Services.Inventory;

/// <summary>
/// Pure classification and error mapping helpers for Windows Store / AppX removal.
/// Avoids WinRT types so unit tests cover all deployment error and retry rules directly.
/// </summary>
public static class StoreRemovalRules
{
    public const int HResultRemoveFailed = unchecked((int)0x80073CFA);
    public const int HResultPackageNotRegistered = unchecked((int)0x80073CF1);
    public const int HResultPackageInUse = unchecked((int)0x80073D02);
    public const int HResultDependencyConflict = unchecked((int)0x80073D19);
    public const int HResultAccessDenied = unchecked((int)0x80070005);

    /// <summary>
    /// Evaluates a deployment result without treating DeploymentResult.IsRegistered alone as a failure.
    /// Returns success when neither ExtendedErrorCode nor ErrorText reports an error.
    /// </summary>
    public static bool IsDeploymentSuccess(Exception? extendedError, string? errorText) =>
        extendedError is null && string.IsNullOrWhiteSpace(errorText);

    /// <summary>True when a per-user Store removal failure should retry RemoveForAllUsers.</summary>
    public static bool ShouldRetryAllUsers(int hresult) =>
        hresult is HResultPackageNotRegistered or HResultRemoveFailed;

    /// <summary>Maps Windows AppX deployment HRESULTs and messages into clear user-facing text.</summary>
    public static string FormatError(int hresult, string? rawErrorText)
    {
        return hresult switch
        {
            HResultPackageInUse => "Close this Store app first — its files are currently in use.",
            HResultDependencyConflict => "Another installed app or Windows feature depends on this package.",
            HResultRemoveFailed => "Windows protects this Store app from removal, or it is provisioned in use.",
            HResultPackageNotRegistered => "This Store app is no longer installed for your account.",
            HResultAccessDenied => "Windows denied permission to remove this Store app.",
            _ => !string.IsNullOrWhiteSpace(rawErrorText)
                ? rawErrorText.Trim()
                : $"Store app could not be removed (0x{hresult:X8}).",
        };
    }
}
