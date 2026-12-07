using Cleanarr.Notifications;

namespace Cleanarr.Application.Notifications;

/// <summary>A delivery record's state (design 10 section 10).</summary>
public enum NotificationSendStatus
{
    /// <summary>Recorded before its request; a send whose result was never written stays here until it is failed.</summary>
    Pending,

    Sent,
    Failed,
}

/// <summary>What happened to one (channel, event key) pair (design 10 section 10).</summary>
public enum NotificationEventStatus
{
    /// <summary>A send carried it; the event row names that send.</summary>
    Carried,

    /// <summary>The hourly limit was used up; the next digest carries it.</summary>
    Held,

    /// <summary>It was older than the maximum event age when first seen, so nothing was sent.</summary>
    Expired,
}

/// <summary>
///     What the UI controls about notifications (design 10 section 5.4): one switch per event kind, the dry-run variants
///     of the attention and interrupted events, one switch per channel, and the UI half of the title opt-in. Saved as
///     insert-only versions; with no version saved, <see cref="Default" /> applies.
/// </summary>
public sealed record NotificationSettings
{
    /// <summary>The defaults of design 10 section 5.1, as version 0: every channel on, dry-run events off, no titles.</summary>
    public static NotificationSettings Default { get; } = new();

    /// <summary>The saved version; 0 for the defaults that apply before any save.</summary>
    public int Version { get; init; }

    public DateTimeOffset? CreatedUtc { get; init; }

    public bool RunDeleted { get; init; } = true;

    /// <summary>Execute runs. A latched run is announced whatever this says (O1).</summary>
    public bool RunNeedsAttention { get; init; } = true;

    public bool RunNeedsAttentionDryRun { get; init; }

    /// <summary>Execute runs. A latched run is announced whatever this says (O1).</summary>
    public bool RunInterrupted { get; init; } = true;

    public bool RunInterruptedDryRun { get; init; }

    public bool AutomationPaused { get; init; } = true;

    public bool AutomationResumed { get; init; } = true;

    public bool AttemptsNeedReview { get; init; } = true;

    public bool DryRunResults { get; init; }

    public bool TelegramEnabled { get; init; } = true;

    public bool WebhookEnabled { get; init; } = true;

    /// <summary>The UI half of the title opt-in; titles go out only with <c>Notifications:AllowTitles</c> too (O3).</summary>
    public bool IncludeTitles { get; init; }

    /// <summary>Whether the UI switch of <paramref name="channel" /> is on.</summary>
    public bool IsChannelEnabled(NotificationChannelKind channel) =>
        channel switch
        {
            NotificationChannelKind.Telegram => TelegramEnabled,
            NotificationChannelKind.Webhook => WebhookEnabled,
            _ => false,
        };
}

/// <summary>
///     One HTTP request Cleanarr made or is about to make: a message, a digest or a test. It holds the channel kind and
///     fixed categories only, never an address, a message text or a response.
/// </summary>
public sealed record NotificationSendRecord
{
    public required Guid Id { get; init; }

    public required NotificationChannelKind Channel { get; init; }

    public required NotificationKind Kind { get; init; }

    public required DateTimeOffset CreatedUtc { get; init; }

    public required DateTimeOffset LastAttemptUtc { get; init; }

    /// <summary>When a retryable failure may next be sent; null when it is never sent again.</summary>
    public DateTimeOffset? NextAttemptUtc { get; init; }

    public required int Attempts { get; init; }

    public required NotificationSendStatus Status { get; init; }

    public NotificationFailureCategory? FailureCategory { get; init; }

    public int? HttpStatus { get; init; }

    /// <summary>The settings version the send was built under; 0 for the defaults.</summary>
    public required int SettingsVersion { get; init; }
}

/// <summary>The result written to a send after its request.</summary>
public sealed record NotificationSendCompletion(
    NotificationSendStatus Status,
    NotificationFailureCategory? FailureCategory,
    int? HttpStatus,
    DateTimeOffset? NextAttemptUtc);

/// <summary>One (channel, event key) pair: the deduplication record (design 10 section 6.2).</summary>
public sealed record NotificationEventRecord
{
    public required NotificationChannelKind Channel { get; init; }

    public required string EventKey { get; init; }

    public required NotificationKind EventKind { get; init; }

    public Guid? RunId { get; init; }

    public required DateTimeOffset CreatedUtc { get; init; }

    public required NotificationEventStatus Status { get; init; }

    /// <summary>The send that carried it; null while it is held, when it expired, or after retention cleared it.</summary>
    public Guid? SendId { get; init; }
}

/// <summary>How many rows one retention pass removed or changed.</summary>
public sealed record NotificationRetentionResult(int SendsDeleted, int EventsDeleted, int EventsDetached);

/// <summary>
///     The dispatcher's own four tables (design 10 section 10). Every write is one short statement on these tables, and
///     no method holds a transaction while the caller sends anything. Nothing in automation or deletion reads them.
/// </summary>
public interface INotificationStore
{
    /// <summary>The highest saved settings version, or <see cref="NotificationSettings.Default" /> when none is saved.</summary>
    Task<NotificationSettings> GetSettingsAsync(CancellationToken cancellationToken = default);

    /// <summary>Inserts <paramref name="settings" /> as a new version and returns it with its version and time.</summary>
    Task<NotificationSettings> SaveSettingsAsync(
        NotificationSettings settings,
        DateTimeOffset createdUtc,
        CancellationToken cancellationToken = default);

    /// <summary>
    ///     Records <paramref name="firstEnabledUtc" /> as the channel's first-enabled time unless one is already recorded,
    ///     and returns the recorded time. The time is written once and never changes.
    /// </summary>
    Task<DateTimeOffset> EnsureChannelAsync(
        NotificationChannelKind channel,
        DateTimeOffset firstEnabledUtc,
        CancellationToken cancellationToken = default);

    /// <summary>Which of <paramref name="eventKeys" /> already have an event row for <paramref name="channel" />.</summary>
    Task<IReadOnlySet<string>> GetRecordedEventKeysAsync(
        NotificationChannelKind channel,
        IReadOnlyCollection<string> eventKeys,
        CancellationToken cancellationToken = default);

    /// <summary>Inserts a send. Its status is <see cref="NotificationSendStatus.Pending" /> until its result is written.</summary>
    Task InsertSendAsync(NotificationSendRecord send, CancellationToken cancellationToken = default);

    /// <summary>
    ///     Inserts one event row. Returns false, and changes nothing, when the (channel, event key) pair already has a row:
    ///     that event was already carried, held or expired, and must not be sent again.
    /// </summary>
    Task<bool> TryInsertEventAsync(NotificationEventRecord notificationEvent, CancellationToken cancellationToken = default);

    /// <summary>
    ///     Writes a send's result, only while it is <see cref="NotificationSendStatus.Pending" />. Returns false when the
    ///     send is missing or no longer pending.
    /// </summary>
    Task<bool> CompleteSendAsync(
        Guid sendId,
        NotificationSendCompletion completion,
        CancellationToken cancellationToken = default);

    /// <summary>
    ///     How many requests <paramref name="channel" /> made at or after <paramref name="since" />: one for each send
    ///     created since then, plus every retry of a send whose last attempt was since then. A retry adds no row, so it is
    ///     counted from the send's attempts; a send retried across the window's edge counts all its retries, so the count
    ///     can run a little high but never low.
    /// </summary>
    Task<int> CountSendsSinceAsync(
        NotificationChannelKind channel,
        DateTimeOffset since,
        CancellationToken cancellationToken = default);

    /// <summary>
    ///     Failed sends of <paramref name="channel" /> created at or after <paramref name="createdSince" />, with a next
    ///     attempt time at or before <paramref name="utc" /> and fewer than <paramref name="maxAttempts" /> attempts,
    ///     oldest first. A send older than that is never sent again, however long the process was down.
    /// </summary>
    Task<IReadOnlyList<NotificationSendRecord>> GetDueRetriesAsync(
        NotificationChannelKind channel,
        DateTimeOffset utc,
        int maxAttempts,
        DateTimeOffset createdSince,
        CancellationToken cancellationToken = default);

    /// <summary>
    ///     Claims a retry with one conditional UPDATE: from Failed with <paramref name="readAttempts" /> attempts to Pending
    ///     with one more. Returns false, and the caller must not send, when another tick or a test send took it first.
    /// </summary>
    Task<bool> TryClaimRetryAsync(
        Guid sendId,
        int readAttempts,
        DateTimeOffset utc,
        CancellationToken cancellationToken = default);

    /// <summary>Whether <paramref name="channel" /> has held events waiting for a digest.</summary>
    Task<bool> HasHeldEventsAsync(NotificationChannelKind channel, CancellationToken cancellationToken = default);

    /// <summary>
    ///     Claims every held event of <paramref name="channel" /> for <paramref name="sendId" /> with one conditional
    ///     UPDATE from Held to Carried, and returns the rows that UPDATE changed. A concurrent claim gets none of them.
    /// </summary>
    Task<IReadOnlyList<NotificationEventRecord>> ClaimHeldEventsAsync(
        NotificationChannelKind channel,
        Guid sendId,
        CancellationToken cancellationToken = default);

    /// <summary>The event rows a send carried.</summary>
    Task<IReadOnlyList<NotificationEventRecord>> GetEventsForSendAsync(
        Guid sendId,
        CancellationToken cancellationToken = default);

    /// <summary>
    ///     The <paramref name="limit" /> most recent sends of every channel, newest first, for the delivery history
    ///     (design 10 section 11.1). A read with no tracking and a row limit (section 6.5).
    /// </summary>
    Task<IReadOnlyList<NotificationSendRecord>> GetRecentSendsAsync(
        int limit,
        CancellationToken cancellationToken = default);

    /// <summary>The event rows the given sends carried, in the order they were written.</summary>
    Task<IReadOnlyList<NotificationEventRecord>> GetEventsForSendsAsync(
        IReadOnlyCollection<Guid> sendIds,
        CancellationToken cancellationToken = default);

    /// <summary>
    ///     The <paramref name="limit" /> most recent event rows no send carried, Held or Expired, newest first, for the
    ///     delivery history.
    /// </summary>
    Task<IReadOnlyList<NotificationEventRecord>> GetUnsentEventsAsync(
        int limit,
        CancellationToken cancellationToken = default);

    /// <summary>
    ///     The most recently created send of <paramref name="channel" /> whose kind is one of <paramref name="kinds" />,
    ///     or null when there is none.
    /// </summary>
    Task<NotificationSendRecord?> GetLatestSendAsync(
        NotificationChannelKind channel,
        IReadOnlyCollection<NotificationKind> kinds,
        CancellationToken cancellationToken = default);

    /// <summary>
    ///     The most recently created send of <paramref name="channel" /> that delivered a run's notification: one whose
    ///     kind is one of <paramref name="runKinds" />, or a <see cref="NotificationKind.Digest" /> that carried at least one
    ///     event row with a run ID. A digest that carried only control or unresolved-attempt events, or none, is not one.
    ///     Null when there is none (design 10 section 11.3).
    /// </summary>
    Task<NotificationSendRecord?> GetLatestRunSendAsync(
        NotificationChannelKind channel,
        IReadOnlyCollection<NotificationKind> runKinds,
        CancellationToken cancellationToken = default);

    /// <summary>
    ///     Marks every Pending send whose last attempt is before <paramref name="cutoff" /> Failed with
    ///     <see cref="NotificationFailureCategory.Unknown" /> and no next attempt: its result was never written, so the
    ///     receiver may have it, and it is never sent again. Returns how many changed.
    /// </summary>
    Task<int> FailStalePendingSendsAsync(DateTimeOffset cutoff, CancellationToken cancellationToken = default);

    /// <summary>
    ///     One retention pass (design 10 section 10), at most <paramref name="batchSize" /> rows per rule: sends created
    ///     before <paramref name="cutoff" /> go, with the run, control and test events they carried, and an unresolved
    ///     event they carried keeps its row with no send; expired events created before the cutoff go; an unresolved event
    ///     created before the cutoff goes only when it is not held and its key is not in
    ///     <paramref name="stillUnresolvedKeys" />, and never when that set is null (the unresolved set could not be read).
    /// </summary>
    Task<NotificationRetentionResult> ApplyRetentionAsync(
        DateTimeOffset cutoff,
        IReadOnlySet<string>? stillUnresolvedKeys,
        int batchSize,
        CancellationToken cancellationToken = default);
}
