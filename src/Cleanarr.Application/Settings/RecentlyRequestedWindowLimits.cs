namespace Cleanarr.Application.Settings;

/// <summary>
///     The range both settings services accept for a library's Seerr request window. The domain only requires a
///     positive window; saving a policy through settings narrows it to whole days from 1 to 3650.
/// </summary>
public static class RecentlyRequestedWindowLimits
{
    public static TimeSpan Minimum { get; } = TimeSpan.FromDays(1);

    public static TimeSpan Maximum { get; } = TimeSpan.FromDays(3650);

    /// <summary>Throws <see cref="ArgumentException" /> when <paramref name="window" /> is outside the range.</summary>
    public static void Validate(TimeSpan window, string paramName)
    {
        if (window < Minimum || window > Maximum)
            throw new ArgumentException("The Seerr request window must be from 1 to 3650 days.", paramName);
    }
}
