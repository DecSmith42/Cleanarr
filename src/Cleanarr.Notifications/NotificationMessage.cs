namespace Cleanarr.Notifications;

/// <summary>
///     What a notification announces (design 10 section 5.1). <see cref="Digest" /> carries held events of several
///     kinds; <see cref="Test" /> is the settings tab's test send.
/// </summary>
public enum NotificationKind
{
    RunDeleted,
    RunNeedsAttention,
    RunInterrupted,
    AutomationPaused,
    AutomationResumed,
    AttemptsNeedReview,
    DryRunResults,
    Test,
    Digest,
}

/// <summary>The library a run acted on. Mirrors the application's automation library by name.</summary>
public enum NotificationLibrary
{
    Movies,
    Television,
}

/// <summary>
///     A run's status. Mirrors the application's automation run status by name, because this project cannot reference
///     the application layer (the application will reference it).
/// </summary>
public enum NotificationRunStatus
{
    Running,
    Completed,
    Stopped,
    Skipped,
    Failed,
    Interrupted,
}

/// <summary>
///     The only input to a channel (design 10 section 7.1): a closed allowlist of fields. Nothing here can carry a path,
///     a requester, an external ID, a refusal reason, a skip detail or exception text. Titles appear only in
///     <see cref="RunSummary.Titles" />, which the caller fills only with both title opt-ins on (section 7.2).
/// </summary>
public sealed record NotificationMessage
{
    /// <summary>The delivery record's ID, sent so a receiver can drop a duplicate.</summary>
    public required Guid SendId { get; init; }

    public required NotificationKind Kind { get; init; }

    public required DateTimeOffset SentUtc { get; init; }

    /// <summary>One entry per run the message carries.</summary>
    public IReadOnlyList<RunSummary>? Runs { get; init; }

    public ControlSummary? Control { get; init; }

    /// <summary>One entry per library with newly confirmed unresolved attempts.</summary>
    public IReadOnlyList<UnresolvedSummary>? Unresolved { get; init; }

    /// <summary>One line per event kind a digest carries.</summary>
    public IReadOnlyList<DigestLine>? Digest { get; init; }

    /// <summary>An absolute link to the page to open, built from the configured link base and a fixed route.</summary>
    public Uri? Link { get; init; }
}

/// <summary>One automation run in a message (design 10 section 7.1).</summary>
public sealed record RunSummary
{
    /// <summary>The run's own event kind.</summary>
    public required NotificationKind Kind { get; init; }

    public required NotificationLibrary Library { get; init; }

    public required AutomationMode Mode { get; init; }

    public required Guid RunId { get; init; }

    public required NotificationRunStatus Status { get; init; }

    public AutomationStopReason? StopReason { get; init; }

    public bool Latched { get; init; }

    public RunOutcomeCounts Counts { get; init; } = new();

    public long? ExpectedBytes { get; init; }

    public long? StartFreeBytes { get; init; }

    /// <summary>Projected for a dry run.</summary>
    public long? EndFreeBytes { get; init; }

    public long? TargetFreeBytes { get; init; }

    /// <summary>The run page.</summary>
    public Uri? Link { get; init; }

    /// <summary>Only with both title opt-ins (section 7.2). The formatter keeps at most 10, each cut to 100 characters.</summary>
    public IReadOnlyList<string>? Titles { get; init; }
}

/// <summary>Item counts of a run, one per item outcome, plus the items planned.</summary>
public sealed record RunOutcomeCounts
{
    public int Planned { get; init; }

    public int Deleted { get; init; }

    public int WouldDelete { get; init; }

    public int Refused { get; init; }

    public int WouldRefuse { get; init; }

    public int IdentityChanged { get; init; }

    public int WouldBeIdentityChanged { get; init; }

    public int Failed { get; init; }

    public int Busy { get; init; }

    public int ExcludedAntiChurn { get; init; }

    public int NotAttempted { get; init; }
}

/// <summary>A kill-switch change.</summary>
public sealed record ControlSummary
{
    public required bool Paused { get; init; }

    public required DateTimeOffset ChangedUtc { get; init; }
}

/// <summary>Newly confirmed unresolved deletion attempts of one library.</summary>
public sealed record UnresolvedSummary
{
    public required NotificationLibrary Library { get; init; }

    public int Pending { get; init; }

    public int Incomplete { get; init; }

    /// <summary>Failed with the DELETE request sent.</summary>
    public int FailedAfterSending { get; init; }

    /// <summary>The age of the oldest attempt.</summary>
    public TimeSpan OldestAge { get; init; }
}

/// <summary>One event kind a digest carries.</summary>
public sealed record DigestLine
{
    public required NotificationKind Kind { get; init; }

    public required int Count { get; init; }

    public required DateTimeOffset EarliestUtc { get; init; }
}
