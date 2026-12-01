namespace Cleanarr.Application.Automation;

/// <summary>
///     One immutable version of a library's automation policy. Every save inserts a new version; movies and TV keep
///     separate version sequences. A library with no saved version reads as <see cref="Default" />.
/// </summary>
public sealed record AutomationPolicySettings
{
    /// <summary>The policy of a library no admin has configured: Off, default limits, no byte cap and no target.</summary>
    public static AutomationPolicySettings Default { get; } = new();

    /// <summary>Assigned by the store when the version is saved; ignored on save.</summary>
    public int Version { get; init; }

    /// <summary>Assigned by the store when the version is saved; ignored on save.</summary>
    public DateTimeOffset CreatedUtc { get; init; }

    public AutomationMode Mode { get; init; } = AutomationMode.Off;

    public AutomationLimits Limits { get; init; } = AutomationLimits.Default;

    /// <summary>
    ///     The free space a run works towards, above zero. Required unless <see cref="Mode" /> is Off. It must also be
    ///     no larger than the library's ranking free-space buffer, which the settings service checks on save and the
    ///     runner checks again at run time, because the ranking policy can change later.
    /// </summary>
    public long? TargetFreeBytes { get; init; }

    /// <summary>
    ///     The library's ranking policy version this automation policy was approved against. Zero means none, which
    ///     only an Off policy may have.
    /// </summary>
    public int ApprovedRankingPolicyVersion { get; init; }

    /// <summary>
    ///     Throws <see cref="ArgumentException" /> when the policy cannot be saved. <see cref="AutomationMode.Execute" />
    ///     is always refused: no version of Cleanarr implements execution yet, so an admin can never save a mode the
    ///     code does not enforce.
    /// </summary>
    public void Validate()
    {
        if (!Enum.IsDefined(Mode))
            throw new ArgumentException("Unknown automation mode.");

        if (Mode == AutomationMode.Execute)
            throw new ArgumentException("Automated execution is not available in this version of Cleanarr.");

        ArgumentNullException.ThrowIfNull(Limits);
        Limits.Validate();

        if (TargetFreeBytes is <= 0)
            throw new ArgumentException("The automation free-space target must be above zero.");

        if (ApprovedRankingPolicyVersion < 0)
            throw new ArgumentException("The approved ranking policy version cannot be negative.");

        if (Mode == AutomationMode.Off)
            return;

        if (TargetFreeBytes is null)
            throw new ArgumentException("Automation needs a free-space target unless it is off.");

        if (Limits.MaxBytesPerRun is null)
            throw new ArgumentException("Automation needs a byte limit per run unless it is off.");

        if (ApprovedRankingPolicyVersion == 0)
            throw new ArgumentException("Automation needs an approved ranking policy version unless it is off.");
    }
}
