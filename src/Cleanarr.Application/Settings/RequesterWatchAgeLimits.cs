namespace Cleanarr.Application.Settings;

/// <summary>
///     The range both settings services accept for a library's requester-watch minimum request age: 0 to 3650 days
///     (design 09 §7.1), the same range the domain enforces.
/// </summary>
public static class RequesterWatchAgeLimits
{
    /// <summary>Returns <paramref name="age" />, or throws <see cref="ArgumentException" /> when it is out of range.</summary>
    public static TimeSpan Validate(TimeSpan age, string paramName) =>
        RequesterWatchLimits.IsValid(age)
            ? age
            : throw new ArgumentException("The minimum request age must be from 0 to 3650 days.", paramName);
}
