namespace Cleanarr.Domain.Automation;

/// <summary>
///     Safety tuning for automation runs. These are not owner preferences: changing one takes a code change and a
///     test.
/// </summary>
public static class AutomationConstants
{
    /// <summary>Consecutive revalidation refusals after which a run stops.</summary>
    public const int MaxConsecutiveRefusals = 3;

    /// <summary>The fraction of a deletion's expected bytes that must appear as free space after it.</summary>
    public const double ReclaimToleranceRatio = 0.5;

    /// <summary>The largest free-bytes gap allowed between a run's own measurement and the preview's: 1 GiB.</summary>
    public const long MeasurementAgreementBytes = 1024L * 1024 * 1024;

    /// <summary>When free space is measured again after each DELETE, counted from the DELETE's completion.</summary>
    public static IReadOnlyList<TimeSpan> ReclaimSettleDelays { get; } =
    [
        TimeSpan.Zero,
        TimeSpan.FromSeconds(20),
        TimeSpan.FromSeconds(60),
    ];
}
