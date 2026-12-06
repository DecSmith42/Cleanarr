namespace Cleanarr.Persistence.Entities;

/// <summary>
///     One immutable notification settings version (design 10 section 10). Insert only; the highest version is current,
///     and with no row the defaults apply.
/// </summary>
public sealed class NotificationSettingsEntity
{
    public int Version { get; set; }

    public DateTimeOffset CreatedUtc { get; set; }

    public bool RunDeleted { get; set; }

    public bool RunNeedsAttention { get; set; }

    public bool RunNeedsAttentionDryRun { get; set; }

    public bool RunInterrupted { get; set; }

    public bool RunInterruptedDryRun { get; set; }

    public bool AutomationPaused { get; set; }

    public bool AutomationResumed { get; set; }

    public bool AttemptsNeedReview { get; set; }

    public bool DryRunResults { get; set; }

    public bool TelegramEnabled { get; set; }

    public bool WebhookEnabled { get; set; }

    public bool IncludeTitles { get; set; }
}

/// <summary>A channel's first-enabled time: the start of its backlog limit. Written once, never changed.</summary>
public sealed class NotificationChannelEntity
{
    public string Channel { get; set; } = string.Empty;

    public DateTimeOffset FirstEnabledUtc { get; set; }
}

/// <summary>
///     One HTTP request Cleanarr made or is about to make. Enum member names and numbers only: never an address, a
///     message text or a response.
/// </summary>
public sealed class NotificationSendEntity
{
    public Guid Id { get; set; }

    public string Channel { get; set; } = string.Empty;

    public string Kind { get; set; } = string.Empty;

    public DateTimeOffset CreatedUtc { get; set; }

    public DateTimeOffset LastAttemptUtc { get; set; }

    public DateTimeOffset? NextAttemptUtc { get; set; }

    public int Attempts { get; set; }

    public string Status { get; set; } = string.Empty;

    public string? FailureCategory { get; set; }

    public int? HttpStatus { get; set; }

    public int SettingsVersion { get; set; }
}

/// <summary>
///     One (channel, event key) pair: the deduplication record. The carrying send is referenced by value, with no foreign
///     key, so retention can keep an unresolved event's row after its send is gone.
/// </summary>
public sealed class NotificationEventEntity
{
    public long Sequence { get; set; }

    public string Channel { get; set; } = string.Empty;

    public string EventKey { get; set; } = string.Empty;

    public string EventKind { get; set; } = string.Empty;

    public Guid? RunId { get; set; }

    public DateTimeOffset CreatedUtc { get; set; }

    public string Status { get; set; } = string.Empty;

    public Guid? SendId { get; set; }
}
