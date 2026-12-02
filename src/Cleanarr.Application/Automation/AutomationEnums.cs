namespace Cleanarr.Application.Automation;

/// <summary>A library automation acts on. Movies and TV never share a policy, run, plan or measurement.</summary>
public enum AutomationLibrary
{
    Movies,
    Television,
}

/// <summary>What started an automation run.</summary>
public enum AutomationRunTrigger
{
    /// <summary>The ranking scheduler, straight after a clean scheduled ranking of the same library.</summary>
    Scheduled,

    /// <summary>An admin's "run dry-run now".</summary>
    ManualDryRun,
}

/// <summary>An automation run's state. Only a Running row ever changes, once, to a final status.</summary>
public enum AutomationRunStatus
{
    /// <summary>The run's write-ahead row. Left over at startup, it becomes <see cref="Interrupted" />.</summary>
    Running,

    /// <summary>The plan ran to its end.</summary>
    Completed,

    /// <summary>A stop reason ended the run early.</summary>
    Stopped,

    /// <summary>A gate refused the run before it planned anything.</summary>
    Skipped,

    /// <summary>An unexpected error ended the run.</summary>
    Failed,

    /// <summary>The process stopped while the run was Running.</summary>
    Interrupted,
}

/// <summary>Why an automation run was skipped before it planned anything.</summary>
public enum AutomationSkipReason
{
    /// <summary>The library's mode is Off. Never recorded.</summary>
    ModeOff,

    /// <summary>The minimum gap since the last run has not passed. Never recorded.</summary>
    CoolDown,

    KillSwitch,
    MasterSwitchOff,
    RankingNotClean,
    RankingPolicyNotApproved,
    UnresolvedAttempt,
    LatchedStop,
    MeasurementUnavailable,
    TargetNotSet,
    TargetAlreadyMet,
    TargetAboveBuffer,
    RecommendationsWithheld,
    NoCandidates,

    /// <summary>Design 07's volume mode is configured; automation runs only in single-path storage mode.</summary>
    VolumeModeConfigured,

    /// <summary>
    ///     The policy has no byte limit per run. Validation requires one unless the mode is Off, so only a manual
    ///     dry-run under an Off policy can meet this.
    /// </summary>
    ByteLimitNotSet,
}

/// <summary>Warnings a run carries without being stopped by them.</summary>
[Flags]
public enum AutomationRunWarnings
{
    None = 0,

    /// <summary>Dry run only: the ranking policy changed since the automation policy was approved.</summary>
    RankingPolicyNotApproved = 1,
}

/// <summary>What happened to one planned item.</summary>
public enum AutomationItemOutcome
{
    /// <summary>Dry run: revalidation passed, so execute mode would have sent a DELETE.</summary>
    WouldDelete,

    /// <summary>Dry run: revalidation refused it.</summary>
    WouldRefuse,

    /// <summary>Dry run: the record no longer matched the ranked media.</summary>
    WouldBeIdentityChanged,

    Deleted,
    Refused,
    IdentityChanged,
    Failed,

    /// <summary>Execute: another attempt held the target's deletion lock past its wait timeout.</summary>
    Busy,

    /// <summary>Removed before planning because the identity was already deleted once.</summary>
    ExcludedAntiChurn,

    /// <summary>The run stopped before this item.</summary>
    NotAttempted,
}
