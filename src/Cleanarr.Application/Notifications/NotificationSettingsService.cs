using Cleanarr.Notifications;

namespace Cleanarr.Application.Notifications;

/// <summary>
///     One channel as the settings tab shows it (design 10 section 11.1): whether it is configured and nothing else from
///     its configuration, never the token, chat ID, webhook URL or any part of them.
/// </summary>
public sealed record NotificationChannelStatus
{
    public required NotificationChannelKind Channel { get; init; }

    public required bool Configured { get; init; }

    /// <summary>Whether a configured webhook uses plain HTTP, so its URL and header are readable on the network (O8).</summary>
    public bool UsesPlainHttp { get; init; }

    /// <summary>When the next test send through this channel is allowed; null when one is allowed now.</summary>
    public DateTimeOffset? TestAvailableUtc { get; init; }
}

/// <summary>One delivery history row: a send and what it carried. Categories and counts only.</summary>
public sealed record NotificationHistoryEntry
{
    public required NotificationSendRecord Send { get; init; }

    /// <summary>How many event rows the send carried.</summary>
    public required int EventCount { get; init; }

    /// <summary>The runs it carried, for links to their pages.</summary>
    public required IReadOnlyList<Guid> RunIds { get; init; }

    /// <summary>
    ///     Whether the dispatcher will try the send again: see <see cref="NotificationLimits.IsRetryPending" />, with the
    ///     channel's configuration and its switch in the saved settings.
    /// </summary>
    public bool RetryPending { get; init; }
}

/// <summary>Everything the settings tab shows.</summary>
public sealed record NotificationSettingsView
{
    /// <summary>The current saved version, or the defaults (version 0) before any save.</summary>
    public required NotificationSettings Settings { get; init; }

    /// <summary>Telegram, then the webhook.</summary>
    public required IReadOnlyList<NotificationChannelStatus> Channels { get; init; }

    /// <summary>The configuration half of the title opt-in (<c>Notifications:AllowTitles</c>), pinned at startup.</summary>
    public required bool AllowTitles { get; init; }

    /// <summary>The latest sends, newest first.</summary>
    public required IReadOnlyList<NotificationHistoryEntry> History { get; init; }

    /// <summary>The latest held and expired events, newest first.</summary>
    public required IReadOnlyList<NotificationEventRecord> UnsentEvents { get; init; }

    /// <summary>Whether any channel is configured. With none, the tab is read only and saving is refused.</summary>
    public bool AnyChannelConfigured =>
        Channels.Any(channel => channel.Configured);
}

/// <summary>What a test send did (design 10 section 11.2).</summary>
public enum NotificationTestOutcome
{
    /// <summary>The receiver accepted it.</summary>
    Sent,

    /// <summary>It was sent, or tried, and failed; the category says why.</summary>
    Failed,

    /// <summary>The channel is not configured. Nothing was sent.</summary>
    NotConfigured,

    /// <summary>An automation run is in progress. Nothing was sent.</summary>
    RunActive,

    /// <summary>A test went through this channel less than 30 seconds ago. Nothing was sent.</summary>
    TooSoon,

    /// <summary>The channel's hourly limit is used up. Nothing was sent.</summary>
    HourlyLimit,

    /// <summary>The dispatcher was still sending after the wait. Nothing was sent.</summary>
    Busy,
}

/// <summary>The result of a test send. Categories only, never response or exception text.</summary>
public sealed record NotificationTestResult(
    NotificationTestOutcome Outcome,
    NotificationFailureCategory? FailureCategory = null,
    int? HttpStatus = null,
    bool WillRetry = false);

/// <summary>
///     The last delivery of a run's notification through one channel, when it failed (design 10 section 11.3): the run's
///     own message, or a digest that carried the run (O12).
///     Informational only: nothing reads it to decide anything.
/// </summary>
public sealed record NotificationRunDeliveryFailure
{
    public required NotificationChannelKind Channel { get; init; }

    /// <summary>The first run the send carried, if its event rows are still kept. A digest may carry several.</summary>
    public Guid? RunId { get; init; }

    public required NotificationFailureCategory FailureCategory { get; init; }

    public int? HttpStatus { get; init; }

    /// <summary>Whether the dispatcher will try the send again.</summary>
    public bool RetryDue { get; init; }

    public required DateTimeOffset LastAttemptUtc { get; init; }
}

/// <summary>A save the settings tab may not make, with fixed text written for the page.</summary>
public sealed class NotificationSettingsException(string message) : Exception(message);

/// <summary>
///     The settings tab's view of notifications (design 10 section 11). It controls only what is sent, never where to:
///     channel addresses and secrets come only from configuration (N4), and nothing here reads or returns them.
/// </summary>
public interface INotificationSettingsService
{
    /// <summary>The settings, the channels' status, the title switch's configuration half and the delivery history.</summary>
    Task<NotificationSettingsView> GetAsync(CancellationToken cancellationToken = default);

    /// <summary>
    ///     Saves <paramref name="settings" /> as a new version. Refused with <see cref="NotificationSettingsException" />
    ///     when no channel is configured. A channel switch of an unconfigured channel, and the title switch while
    ///     <c>Notifications:AllowTitles</c> is off, keep their current value: the tab shows them disabled.
    /// </summary>
    Task<NotificationSettings> SaveAsync(NotificationSettings settings, CancellationToken cancellationToken = default);

    /// <summary>
    ///     Sends the fixed test message through <paramref name="channel" /> as its own send, through the same client and
    ///     send record as a real event. Refused, sending nothing, when the channel is not configured, an automation run is
    ///     in progress, a test went through the channel less than 30 seconds ago, or the channel's hour is used up.
    /// </summary>
    Task<NotificationTestResult> SendTestAsync(
        NotificationChannelKind channel,
        CancellationToken cancellationToken = default);

    /// <summary>
    ///     For each configured channel whose latest run notification failed, that failure (design 10 section 11.3). A
    ///     digest that carried a run counts as that run's notification; a digest that carried no run does not (O12).
    /// </summary>
    Task<IReadOnlyList<NotificationRunDeliveryFailure>> GetRunDeliveryFailuresAsync(
        CancellationToken cancellationToken = default);
}

/// <summary>
///     Serializes the sending of this process: each dispatcher tick and each test send, so two tabs cannot both pass the
///     30-second check, and a test and a tick cannot both read the same hourly count and both send past the limit.
/// </summary>
public sealed class NotificationSendGate : IDisposable
{
    internal SemaphoreSlim Gate { get; } = new(1, 1);

    public void Dispose() =>
        Gate.Dispose();
}

/// <summary>Default <see cref="INotificationSettingsService" />.</summary>
internal sealed class NotificationSettingsService(
    INotificationStore store,
    NotificationConfiguration configuration,
    IAutomationRunControl runControl,
    NotificationSendGate sendGate,
    IServiceProvider services,
    IClock clock,
    ILogger<NotificationSettingsService> logger) : INotificationSettingsService
{
    private static readonly NotificationChannelKind[] ChannelOrder =
        [NotificationChannelKind.Telegram, NotificationChannelKind.Webhook];

    /// <summary>
    ///     The kinds that name a run's own message (design 10 section 5.1). A digest that carried a run also delivers that
    ///     run's notification, so the <c>/automation</c> line reads it too (owner decision O12).
    /// </summary>
    private static readonly NotificationKind[] RunKinds =
    [
        NotificationKind.RunInterrupted,
        NotificationKind.RunNeedsAttention,
        NotificationKind.RunDeleted,
        NotificationKind.DryRunResults,
    ];

    public async Task<NotificationSettingsView> GetAsync(CancellationToken cancellationToken = default)
    {
        var settings = await store
            .GetSettingsAsync(cancellationToken)
            .ConfigureAwait(false);

        var now = clock.UtcNow;
        var channels = new List<NotificationChannelStatus>();

        foreach (var channel in ChannelOrder)
        {
            var configured = configuration.IsConfigured(channel);
            DateTimeOffset? testAvailable = null;

            if (configured)
            {
                var lastTest = await store
                    .GetLatestSendAsync(channel, [NotificationKind.Test], cancellationToken)
                    .ConfigureAwait(false);

                if (lastTest is not null && lastTest.CreatedUtc + NotificationLimits.TestCooldown > now)
                    testAvailable = lastTest.CreatedUtc + NotificationLimits.TestCooldown;
            }

            channels.Add(new()
            {
                Channel = channel,
                Configured = configured,
                UsesPlainHttp = channel == NotificationChannelKind.Webhook && configuration.Webhook?.UsesPlainHttp == true,
                TestAvailableUtc = testAvailable,
            });
        }

        var sends = await store
            .GetRecentSendsAsync(NotificationLimits.HistoryLimit, cancellationToken)
            .ConfigureAwait(false);

        var events = await store
            .GetEventsForSendsAsync(sends
                    .Select(send => send.Id)
                    .ToList(),
                cancellationToken)
            .ConfigureAwait(false);

        var bySend = events
            .Where(row => row.SendId is not null)
            .ToLookup(row => row.SendId!.Value);

        var history = sends
            .Select(send => new NotificationHistoryEntry
            {
                Send = send,
                EventCount = bySend[send.Id]
                    .Count(),
                RunIds = bySend[send.Id]
                    .Select(row => row.RunId)
                    .OfType<Guid>()
                    .Distinct()
                    .ToList(),
                RetryPending = NotificationLimits.IsRetryPending(send, IsServed(send.Channel, settings), now),
            })
            .ToList();

        var unsent = await store
            .GetUnsentEventsAsync(NotificationLimits.HistoryLimit, cancellationToken)
            .ConfigureAwait(false);

        return new()
        {
            Settings = settings,
            Channels = channels,
            AllowTitles = configuration.AllowTitles,
            History = history,
            UnsentEvents = unsent,
        };
    }

    public async Task<NotificationSettings> SaveAsync(
        NotificationSettings settings,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);

        if (!configuration.AnyChannel)
            throw new NotificationSettingsException(
                "No notification channel is configured, so there is nothing to save. Configure a channel and restart.");

        var current = await store
            .GetSettingsAsync(cancellationToken)
            .ConfigureAwait(false);

        // Switches the tab shows disabled keep their value: an unconfigured channel's switch, and the title switch while
        // the configuration does not allow titles (O3), so a crafted save cannot change them either.
        var input = settings with
        {
            TelegramEnabled = configuration.IsConfigured(NotificationChannelKind.Telegram)
                ? settings.TelegramEnabled
                : current.TelegramEnabled,
            WebhookEnabled = configuration.IsConfigured(NotificationChannelKind.Webhook)
                ? settings.WebhookEnabled
                : current.WebhookEnabled,
            IncludeTitles = configuration.AllowTitles
                ? settings.IncludeTitles
                : current.IncludeTitles,
        };

        return await store
            .SaveSettingsAsync(input, clock.UtcNow, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<NotificationTestResult> SendTestAsync(
        NotificationChannelKind channel,
        CancellationToken cancellationToken = default)
    {
        if (!configuration.IsConfigured(channel))
            return new(NotificationTestOutcome.NotConfigured);

        // Like the dispatcher (N9), nothing is sent while a run is in progress.
        if (runControl.ActiveRunId is not null)
            return new(NotificationTestOutcome.RunActive);

        // A tick that is sending holds the gate; a test waits a little for it, then gives up rather than hang the page.
        if (!await sendGate
                .Gate
                .WaitAsync(NotificationLimits.TestGateWait, cancellationToken)
                .ConfigureAwait(false))
            return new(NotificationTestOutcome.Busy);

        try
        {
            var now = clock.UtcNow;

            var lastTest = await store
                .GetLatestSendAsync(channel, [NotificationKind.Test], cancellationToken)
                .ConfigureAwait(false);

            if (lastTest is not null && now - lastTest.CreatedUtc < NotificationLimits.TestCooldown)
                return new(NotificationTestOutcome.TooSoon);

            // Tests count toward the hourly limit, through the same count the dispatcher uses.
            var used = await store
                .CountSendsSinceAsync(channel, now - NotificationLimits.RateWindow, cancellationToken)
                .ConfigureAwait(false);

            if (used >= NotificationLimits.SendsPerHour)
                return new(NotificationTestOutcome.HourlyLimit);

            if (runControl.ActiveRunId is not null)
                return new(NotificationTestOutcome.RunActive);

            var settings = await store
                .GetSettingsAsync(cancellationToken)
                .ConfigureAwait(false);

            var send = new NotificationSendRecord
            {
                Id = Guid.NewGuid(),
                Channel = channel,
                Kind = NotificationKind.Test,
                CreatedUtc = now,
                LastAttemptUtc = now,
                Attempts = 1,
                Status = NotificationSendStatus.Pending,
                SettingsVersion = settings.Version,
            };

            // The dispatcher retries only on channels whose switch is on, so a test through a channel switched off gets no
            // next attempt: it would otherwise wait, and go out late once the channel is switched on.
            var allowRetry = settings.IsChannelEnabled(channel);

            // From here nothing is cancelled: leaving the page while the request is out must still record its result.
            await store
                .InsertSendAsync(send, CancellationToken.None)
                .ConfigureAwait(false);

            await store
                .TryInsertEventAsync(new()
                    {
                        Channel = channel,
                        EventKey = NotificationEventKeys.Test(Guid.NewGuid()),
                        EventKind = NotificationKind.Test,
                        CreatedUtc = now,
                        Status = NotificationEventStatus.Carried,
                        SendId = send.Id,
                    },
                    CancellationToken.None)
                .ConfigureAwait(false);

            var result = await NotificationDelivery
                .SendAndRecordAsync(services,
                    store,
                    send,
                    NotificationMessageComposer.ComposeTest(send.Id, now),
                    clock,
                    logger,
                    allowRetry)
                .ConfigureAwait(false);

            return result.Sent
                ? new(NotificationTestOutcome.Sent, HttpStatus: result.HttpStatus)
                : new(NotificationTestOutcome.Failed,
                    result.FailureCategory ?? NotificationFailureCategory.Unknown,
                    result.HttpStatus,
                    NotificationDelivery.NextAttempt(send, allowRetry && result.Retryable, clock.UtcNow) is not null);
        }
        finally
        {
            sendGate.Gate.Release();
        }
    }

    public async Task<IReadOnlyList<NotificationRunDeliveryFailure>> GetRunDeliveryFailuresAsync(
        CancellationToken cancellationToken = default)
    {
        var failures = new List<NotificationRunDeliveryFailure>();
        NotificationSettings? settings = null;

        foreach (var channel in ChannelOrder.Where(configuration.IsConfigured))
        {
            var latest = await store
                .GetLatestRunSendAsync(channel, RunKinds, cancellationToken)
                .ConfigureAwait(false);

            if (latest is not { Status: NotificationSendStatus.Failed })
                continue;

            var events = await store
                .GetEventsForSendAsync(latest.Id, cancellationToken)
                .ConfigureAwait(false);

            settings ??= await store
                .GetSettingsAsync(cancellationToken)
                .ConfigureAwait(false);

            failures.Add(new()
            {
                Channel = channel,
                RunId = events
                    .Select(row => row.RunId)
                    .OfType<Guid>()
                    .Cast<Guid?>()
                    .FirstOrDefault(),
                FailureCategory = latest.FailureCategory ?? NotificationFailureCategory.Unknown,
                HttpStatus = latest.HttpStatus,
                RetryDue = NotificationLimits.IsRetryPending(latest, IsServed(channel, settings), clock.UtcNow),
                LastAttemptUtc = latest.LastAttemptUtc,
            });
        }

        return failures;
    }

    /// <summary>
    ///     Whether the dispatcher serves <paramref name="channel" />: configured, and switched on in the saved settings. Its
    ///     retry step reads only these channels, so a failed send on any other is not tried again while that lasts.
    /// </summary>
    private bool IsServed(NotificationChannelKind channel, NotificationSettings settings) =>
        configuration.IsConfigured(channel) && settings.IsChannelEnabled(channel);
}
