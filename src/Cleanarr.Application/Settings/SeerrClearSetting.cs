namespace Cleanarr.Application.Settings;

/// <summary>
///     The settings rule for each library's <c>ClearSeerrRecordAfterDeletion</c> flag (design 09 D11). The flag is stored
///     with every policy version, but nothing can turn it on yet: no management service passes the clear step, and there
///     is no settings switch, so both settings services refuse to save it on until design 09 PR 4 adds them.
/// </summary>
public static class SeerrClearSetting
{
    public const string NotAvailableMessage =
        "Clearing the Seerr record after a deletion is not available yet, so it cannot be turned on.";

    /// <summary>Throws <see cref="ArgumentException" /> when <paramref name="enabled" /> is true.</summary>
    public static void Validate(bool enabled, string paramName)
    {
        if (enabled)
            throw new ArgumentException(NotAvailableMessage, paramName);
    }
}
