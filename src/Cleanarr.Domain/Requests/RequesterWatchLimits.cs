namespace Cleanarr.Domain.Requests;

/// <summary>The range and default of each library's requester-watch minimum request age (design 09 §7.1).</summary>
public static class RequesterWatchLimits
{
    /// <summary>30 days, for a new policy and for every policy stored before the field existed.</summary>
    public static TimeSpan DefaultMinimumRequestAge { get; } = TimeSpan.FromDays(30);

    /// <summary>3650 days. The minimum is 0, which lets every matched, unplayed request in the window count.</summary>
    public static TimeSpan MaximumRequestAge { get; } = TimeSpan.FromDays(3650);

    /// <summary>Whether <paramref name="age" /> is from 0 to 3650 days.</summary>
    public static bool IsValid(TimeSpan age) =>
        age >= TimeSpan.Zero && age <= MaximumRequestAge;
}
