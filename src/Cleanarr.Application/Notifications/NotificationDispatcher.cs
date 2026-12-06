using Cleanarr.Notifications;

namespace Cleanarr.Application.Notifications;

/// <summary>
///     The start time of the process, captured when the dispatcher is registered, before any hosted service starts. It
///     is the first-enabled time a channel records (design 10 section 5.4), so a run that this start's interruption sweep
///     marks Interrupted falls inside the backlog window, and it bounds which Pending sends belong to an earlier process.
/// </summary>
public sealed record NotificationProcessStart(DateTimeOffset Utc);

/// <summary>What one tick did, for tests and the tick's activity. Counts only.</summary>
public sealed record NotificationTickResult
{
    public static NotificationTickResult SkippedForActiveRun { get; } = new() { SkippedActiveRun = true };

    public static NotificationTickResult NoChannel { get; } = new();

    public bool SkippedActiveRun { get; init; }

    public int Sent { get; init; }

    public int Failed { get; init; }

    public int Held { get; init; }

    public int Expired { get; init; }

    /// <summary>Whether the tick stopped early because the host is stopping.</summary>
    public bool Stopped { get; init; }
}

/// <summary>
///     The notification dispatcher (design 10 section 6.1): a hosted service that observes rows that are already final
///     (finished automation runs, kill-switch events and the unresolved-attempt set) and sends each event at most once
///     per channel. Nothing in automation or deletion references it: it only reads their stores and writes its own four
///     tables, one short statement at a time, with no transaction held across a send. It skips a tick while an
///     automation run is in progress (N9), and nothing it does or fails to do can change a run, an item, an audit entry
///     or a latch: a failed delivery is recorded only in its own sends table (N8).
/// </summary>
public sealed class NotificationDispatcher(
    IServiceScopeFactory scopeFactory,
    NotificationConfiguration configuration,
    IAutomationRunControl runControl,
    IClock clock,
    NotificationProcessStart processStart,
    ILogger<NotificationDispatcher> logger) : BackgroundService
{
    private static readonly NotificationChannelKind[] ChannelOrder =
        [NotificationChannelKind.Telegram, NotificationChannelKind.Webhook];

    private readonly NotificationMessageComposer _composer = new(configuration);

    // One tick at a time: the hosted loop and a test never overlap a tick of this instance.
    private readonly SemaphoreSlim _tickGate = new(1, 1);

    // Unresolved attempts seen by the last tick that read the set (design 10 section 5.3). In memory only, so a
    // restart delays a notification by one tick and never loses one.
    private HashSet<Guid>? _previousUnresolved;

    // Disabled events have no row, so they are seen again every tick; each is counted as suppressed once.
    private readonly HashSet<string> _countedDisabled = [];

    /// <summary>Waits between ticks. Tests replace it.</summary>
    internal Func<TimeSpan, CancellationToken, Task> Delay { get; init; } = static (delay, token) =>
        Task.Delay(delay, token);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Never block the host's start.
        await Task.Yield();

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Delay(NotificationLimits.TickInterval, stoppingToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }

            try
            {
                await RunTickAsync(stoppingToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                // A failed tick (for example a busy database) is abandoned; the next tick tries again, and the unique
                // event key keeps it from sending anything twice. Nothing escapes to stop the host.
                logger.LogWarning("A notification tick failed with {ExceptionType}.",
                    exception.GetType()
                        .Name);
            }
        }
    }

    /// <summary>
    ///     One tick of design 10 section 6.1. Once <paramref name="stopping" /> is cancelled no new send starts; a send
    ///     already started finishes, bounded by the client timeout, and its result is written with no cancellation.
    /// </summary>
    internal async Task<NotificationTickResult> RunTickAsync(CancellationToken stopping)
    {
        await _tickGate
            .WaitAsync(stopping)
            .ConfigureAwait(false);

        try
        {
            return await RunTickCoreAsync(stopping)
                .ConfigureAwait(false);
        }
        finally
        {
            _tickGate.Release();
        }
    }

    private async Task<NotificationTickResult> RunTickCoreAsync(CancellationToken stopping)
    {
        // A run's own events are complete only after it ends anyway (N9).
        if (runControl.ActiveRunId is not null)
            return NotificationTickResult.SkippedForActiveRun;

        await using var scope = scopeFactory.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var store = services.GetRequiredService<INotificationStore>();

        var settings = await store
            .GetSettingsAsync(stopping)
            .ConfigureAwait(false);

        var channels = ChannelOrder
            .Where(channel => configuration.IsConfigured(channel) && settings.IsChannelEnabled(channel))
            .ToList();

        if (channels.Count == 0)
            return NotificationTickResult.NoChannel;

        using var activity = CleanarrTelemetry.ActivitySource.StartActivity(CleanarrTelemetry.NotificationTickActivityName);

        var now = clock.UtcNow;

        // A Pending send from an earlier process, or one whose result write failed, may have reached its receiver: it
        // becomes Failed with Unknown and is never sent again (section 6.4).
        var staleCutoff = processStart.Utc > now - NotificationLimits.StalePendingAge
            ? processStart.Utc
            : now - NotificationLimits.StalePendingAge;

        await store
            .FailStalePendingSendsAsync(staleCutoff, stopping)
            .ConfigureAwait(false);

        var windows = new Dictionary<NotificationChannelKind, DateTimeOffset>();

        foreach (var channel in channels)
        {
            var firstEnabled = await store
                .EnsureChannelAsync(channel, processStart.Utc, stopping)
                .ConfigureAwait(false);

            var lookback = now - NotificationLimits.LookbackLimit;
            windows[channel] = firstEnabled > lookback
                ? firstEnabled
                : lookback;
        }

        var detection = await DetectAsync(services, windows.Values.Min(), now, stopping)
            .ConfigureAwait(false);

        await store
            .ApplyRetentionAsync(now - NotificationLimits.Retention,
                detection.UnresolvedKeys,
                NotificationLimits.RetentionBatchSize,
                stopping)
            .ConfigureAwait(false);

        var tally = new Tally();

        foreach (var channel in channels)
        {
            var completed = await DispatchChannelAsync(services,
                    store,
                    channel,
                    settings,
                    detection,
                    windows[channel],
                    tally,
                    stopping)
                .ConfigureAwait(false);

            if (!completed)
            {
                tally.Stopped = true;

                break;
            }
        }

        activity?.SetTag("cleanarr.notifications.sent", tally.Sent);
        activity?.SetTag("cleanarr.notifications.failed", tally.Failed);
        activity?.SetTag("cleanarr.notifications.held", tally.Held);
        activity?.SetTag("cleanarr.notifications.expired", tally.Expired);

        logger.LogDebug(
            "Notification tick: {Sent} sent, {Failed} failed, {Held} held, {Expired} expired.",
            tally.Sent,
            tally.Failed,
            tally.Held,
            tally.Expired);

        return new()
        {
            Sent = tally.Sent,
            Failed = tally.Failed,
            Held = tally.Held,
            Expired = tally.Expired,
            Stopped = tally.Stopped,
        };
    }

    /// <summary>
    ///     Reads the finished runs and kill-switch events since <paramref name="since" />, and the unresolved set, with
    ///     short reads and no transaction (section 6.1 step 3). The unresolved set is read only through
    ///     <see cref="IDeletionReviewService.GetUnresolvedAsync" />, never its hints, so a tick never reads Radarr or
    ///     Sonarr. A failed unresolved read leaves the sightings unchanged and announces no attempt this tick.
    /// </summary>
    private async Task<Detection> DetectAsync(
        IServiceProvider services,
        DateTimeOffset since,
        DateTimeOffset now,
        CancellationToken stopping)
    {
        var finished = await services
            .GetRequiredService<IAutomationRunStore>()
            .GetFinishedSinceAsync(since, stopping)
            .ConfigureAwait(false);

        var controlEvents = await services
            .GetRequiredService<IAutomationControlStore>()
            .GetEventsSinceAsync(since, stopping)
            .ConfigureAwait(false);

        var candidates = new List<NotificationCandidate>();

        candidates.AddRange(finished
            .Select(NotificationEventClassifier.ClassifyRun)
            .OfType<NotificationCandidate>());

        candidates.AddRange(controlEvents
            .Select(NotificationEventClassifier.ClassifyControl)
            .OfType<NotificationCandidate>());

        IReadOnlyList<NotificationAttempt>? unresolved;

        try
        {
            var entries = await services
                .GetRequiredService<IDeletionReviewService>()
                .GetUnresolvedAsync(null, stopping)
                .ConfigureAwait(false);

            // Only the library, outcome and time leave this read.
            unresolved = entries
                .Select(NotificationAttempt.From)
                .ToList();
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !stopping.IsCancellationRequested)
        {
            logger.LogWarning("Notifications could not read the unresolved deletion attempts ({ExceptionType}).",
                exception.GetType()
                    .Name);

            unresolved = null;
        }

        if (unresolved is null)
            return new(candidates, null, null);

        var current = unresolved
            .Select(attempt => attempt.AuditId)
            .ToHashSet();

        // Announced only on the second consecutive sighting, which removes the one-read race of an attempt that is
        // finishing and looks stuck (section 5.3).
        var previous = _previousUnresolved;
        _previousUnresolved = current;

        if (previous is not null)
            candidates.AddRange(unresolved
                .Where(attempt => previous.Contains(attempt.AuditId))
                .Select(NotificationEventClassifier.ClassifyAttempt));

        var keys = current
            .Select(NotificationEventKeys.Unresolved)
            .ToHashSet(StringComparer.Ordinal);

        return new(candidates, unresolved, keys);
    }

    /// <summary>
    ///     Sends for one channel in the order of section 6.1 step 5: retries, then the held digest, then new events, while
    ///     the hour has room. Returns false when it stopped because the host is stopping.
    /// </summary>
    private async Task<bool> DispatchChannelAsync(
        IServiceProvider services,
        INotificationStore store,
        NotificationChannelKind channel,
        NotificationSettings settings,
        Detection detection,
        DateTimeOffset windowStart,
        Tally tally,
        CancellationToken stopping)
    {
        var now = clock.UtcNow;

        var used = await store
            .CountSendsSinceAsync(channel, now - NotificationLimits.RateWindow, stopping)
            .ConfigureAwait(false);

        var room = NotificationLimits.SendsPerHour - used;

        // 1. Retries. A retry is another attempt of the same send, so it adds no send row, but it is still an HTTP
        // request: each one sent takes a place in this tick's room, so the hour never carries more than the cap.
        if (room > 0)
        {
            var retries = await store
                .GetDueRetriesAsync(channel,
                    now,
                    NotificationLimits.MaxAttempts,
                    now - NotificationLimits.MaxEventAge,
                    stopping)
                .ConfigureAwait(false);

            foreach (var retry in retries)
            {
                if (room <= 0)
                    break;

                if (stopping.IsCancellationRequested)
                    return false;

                if (await RetryAsync(services, store, retry, settings, detection, tally, stopping)
                        .ConfigureAwait(false))
                    room--;
            }
        }

        // 2. Held events, as one digest.
        if (room > 0 &&
            await store
                .HasHeldEventsAsync(channel, stopping)
                .ConfigureAwait(false))
        {
            if (stopping.IsCancellationRequested)
                return false;

            await SendDigestAsync(services, store, channel, settings, tally, stopping)
                .ConfigureAwait(false);

            room--;
        }

        // 3. New events.
        var fresh = detection
            .Candidates
            .Where(candidate => !candidate.HasAgeLimit || candidate.OccurredUtc >= windowStart)
            .ToList();

        if (fresh.Count == 0)
            return true;

        var recorded = await store
            .GetRecordedEventKeysAsync(channel,
                fresh
                    .Select(candidate => candidate.Key)
                    .ToList(),
                stopping)
            .ConfigureAwait(false);

        var pending = new List<NotificationCandidate>();

        // Keys that left detection (past the lookback, or since enabled) no longer need remembering.
        var detectedKeys = fresh
            .Select(candidate => channel + "|" + candidate.Key)
            .ToHashSet(StringComparer.Ordinal);

        _countedDisabled.RemoveWhere(key => key.StartsWith(channel + "|", StringComparison.Ordinal) &&
                                            !detectedKeys.Contains(key));

        foreach (var candidate in fresh.Where(candidate => !recorded.Contains(candidate.Key)))
        {
            if (!NotificationEventClassifier.IsEnabled(candidate, settings))
            {
                if (_countedDisabled.Add(channel + "|" + candidate.Key))
                    Suppressed(channel, candidate.Kind, "disabled");

                continue;
            }

            if (candidate.HasAgeLimit && candidate.OccurredUtc < now - NotificationLimits.MaxEventAge)
            {
                // Seen for the first time too late, for example after the process was down for a day: recorded, not
                // sent, so the history shows it.
                var expired = await store
                    .TryInsertEventAsync(EventRow(channel, candidate, NotificationEventStatus.Expired, null, now),
                        stopping)
                    .ConfigureAwait(false);

                if (expired)
                {
                    tally.Expired++;
                    Suppressed(channel, candidate.Kind, "expired");
                }

                continue;
            }

            pending.Add(candidate);
        }

        // One message per event kind; a message carrying a latched run goes first.
        var messages = pending
            .GroupBy(candidate => candidate.Kind)
            .OrderByDescending(group => group.Any(candidate => candidate.Latched))
            .ThenBy(group => group.Min(candidate => candidate.OccurredUtc))
            .ToList();

        foreach (var message in messages)
        {
            if (stopping.IsCancellationRequested)
                return false;

            if (room > 0)
            {
                await SendNewAsync(services, store, channel, message.Key, [.. message], settings, tally, stopping)
                    .ConfigureAwait(false);

                room--;

                continue;
            }

            // The hour is used up: the events wait for the next digest.
            foreach (var candidate in message)
            {
                var held = await store
                    .TryInsertEventAsync(EventRow(channel, candidate, NotificationEventStatus.Held, null, clock.UtcNow),
                        stopping)
                    .ConfigureAwait(false);

                if (held)
                {
                    tally.Held++;
                    Suppressed(channel, candidate.Kind, "held");
                }
            }
        }

        return true;
    }

    /// <summary>
    ///     Records a Pending send, then one event row per key it carries, each a single insert that fails on the unique
    ///     key when the key already has a row, which drops it from the message; then sends what is left and writes the
    ///     result.
    /// </summary>
    private async Task SendNewAsync(
        IServiceProvider services,
        INotificationStore store,
        NotificationChannelKind channel,
        NotificationKind kind,
        IReadOnlyList<NotificationCandidate> candidates,
        NotificationSettings settings,
        Tally tally,
        CancellationToken stopping)
    {
        var now = clock.UtcNow;
        var send = NewSend(channel, kind, settings, now);

        // From here the writes are not cancelled: an orderly shutdown still records what it started.
        await store
            .InsertSendAsync(send, CancellationToken.None)
            .ConfigureAwait(false);

        var carried = new List<NotificationCandidate>();

        foreach (var candidate in candidates)
            if (await store
                    .TryInsertEventAsync(EventRow(channel, candidate, NotificationEventStatus.Carried, send.Id, now),
                        CancellationToken.None)
                    .ConfigureAwait(false))
                carried.Add(candidate);

        if (carried.Count == 0)
        {
            // Every key was taken by another tick or process: nothing is sent.
            await store
                .CompleteSendAsync(send.Id,
                    new(NotificationSendStatus.Failed, NotificationFailureCategory.Unknown, null, null),
                    CancellationToken.None)
                .ConfigureAwait(false);

            return;
        }

        var titles = await ReadTitlesAsync(services, kind, carried, settings)
            .ConfigureAwait(false);

        var message = _composer.Compose(send.Id, kind, carried, settings, now, titles);

        await DeliverAsync(services, store, send, message, tally, stopping)
            .ConfigureAwait(false);
    }

    /// <summary>
    ///     Records a Pending digest send, claims the channel's held events for it with one conditional UPDATE, and sends
    ///     only the rows that UPDATE changed. A claim that changed none sends nothing.
    /// </summary>
    private async Task SendDigestAsync(
        IServiceProvider services,
        INotificationStore store,
        NotificationChannelKind channel,
        NotificationSettings settings,
        Tally tally,
        CancellationToken stopping)
    {
        var now = clock.UtcNow;
        var send = NewSend(channel, NotificationKind.Digest, settings, now);

        await store
            .InsertSendAsync(send, CancellationToken.None)
            .ConfigureAwait(false);

        var claimed = await store
            .ClaimHeldEventsAsync(channel, send.Id, CancellationToken.None)
            .ConfigureAwait(false);

        if (claimed.Count == 0)
        {
            await store
                .CompleteSendAsync(send.Id,
                    new(NotificationSendStatus.Failed, NotificationFailureCategory.Unknown, null, null),
                    CancellationToken.None)
                .ConfigureAwait(false);

            return;
        }

        var latched = await ReadLatchedRunsAsync(services, claimed)
            .ConfigureAwait(false);

        var message = _composer.ComposeDigest(send.Id, claimed, latched, settings, now);

        await DeliverAsync(services, store, send, message, tally, stopping)
            .ConfigureAwait(false);
    }

    /// <summary>
    ///     Claims a due retry with one conditional UPDATE and, only if the claim changed the row, rebuilds its message from
    ///     the event rows it carried and sends it again. A message is never stored, so it is built from the same persisted
    ///     rows as the first attempt. Returns whether a request was sent.
    /// </summary>
    private async Task<bool> RetryAsync(
        IServiceProvider services,
        INotificationStore store,
        NotificationSendRecord retry,
        NotificationSettings settings,
        Detection detection,
        Tally tally,
        CancellationToken stopping)
    {
        // An unresolved-attempt message is rebuilt from the current set; without it, the retry waits for a later tick.
        if (retry.Kind == NotificationKind.AttemptsNeedReview && detection.Unresolved is null)
            return false;

        var events = await store
            .GetEventsForSendAsync(retry.Id, stopping)
            .ConfigureAwait(false);

        var now = clock.UtcNow;

        if (!await store
                .TryClaimRetryAsync(retry.Id, retry.Attempts, now, CancellationToken.None)
                .ConfigureAwait(false))
            return false;

        var claimed = retry with
        {
            Attempts = retry.Attempts + 1,
            LastAttemptUtc = now,
            Status = NotificationSendStatus.Pending,
        };

        var message = await RebuildAsync(services, claimed, events, settings, detection, now)
            .ConfigureAwait(false);

        if (message is null)
        {
            // Nothing it carried can still be described (for example every attempt was reviewed): it is not sent again.
            await store
                .CompleteSendAsync(claimed.Id,
                    new(NotificationSendStatus.Failed, retry.FailureCategory, retry.HttpStatus, null),
                    CancellationToken.None)
                .ConfigureAwait(false);

            return false;
        }

        await DeliverAsync(services, store, claimed, message, tally, stopping)
            .ConfigureAwait(false);

        return true;
    }

    private async Task<NotificationMessage?> RebuildAsync(
        IServiceProvider services,
        NotificationSendRecord send,
        IReadOnlyList<NotificationEventRecord> events,
        NotificationSettings settings,
        Detection detection,
        DateTimeOffset now)
    {
        switch (send.Kind)
        {
            case NotificationKind.Test:
                return NotificationMessageComposer.ComposeTest(send.Id, now);

            case NotificationKind.Digest:
            {
                if (events.Count == 0)
                    return null;

                var latched = await ReadLatchedRunsAsync(services, events)
                    .ConfigureAwait(false);

                return _composer.ComposeDigest(send.Id, events, latched, settings, now);
            }

            case NotificationKind.AttemptsNeedReview:
            {
                var carried = events
                    .Select(notificationEvent =>
                        NotificationEventKeys.TryParseUnresolved(notificationEvent.EventKey, out var auditId)
                            ? auditId
                            : (Guid?)null)
                    .OfType<Guid>()
                    .ToHashSet();

                var candidates = (detection.Unresolved ?? [])
                    .Where(attempt => carried.Contains(attempt.AuditId))
                    .Select(NotificationEventClassifier.ClassifyAttempt)
                    .ToList();

                return candidates.Count == 0
                    ? null
                    : _composer.Compose(send.Id, send.Kind, candidates, settings, now);
            }

            case NotificationKind.AutomationPaused or NotificationKind.AutomationResumed:
            {
                var sequences = events
                    .Select(notificationEvent =>
                        NotificationEventKeys.TryParseControl(notificationEvent.EventKey, out var sequence)
                            ? sequence
                            : (long?)null)
                    .OfType<long>()
                    .ToHashSet();

                var controlEvents = await services
                    .GetRequiredService<IAutomationControlStore>()
                    .GetEventsSinceAsync(send.CreatedUtc - NotificationLimits.LookbackLimit, CancellationToken.None)
                    .ConfigureAwait(false);

                var candidates = controlEvents
                    .Where(controlEvent => sequences.Contains(controlEvent.Sequence))
                    .Select(NotificationEventClassifier.ClassifyControl)
                    .OfType<NotificationCandidate>()
                    .ToList();

                return candidates.Count == 0
                    ? null
                    : _composer.Compose(send.Id, send.Kind, candidates, settings, now);
            }

            default:
            {
                var candidates = await ReadRunCandidatesAsync(services, events)
                    .ConfigureAwait(false);

                if (candidates.Count == 0)
                    return null;

                var titles = await ReadTitlesAsync(services, send.Kind, candidates, settings)
                    .ConfigureAwait(false);

                return _composer.Compose(send.Id, send.Kind, candidates, settings, now, titles);
            }
        }
    }

    /// <summary>The run events among <paramref name="events" />, read again from the run store and classified.</summary>
    private static async Task<List<NotificationCandidate>> ReadRunCandidatesAsync(
        IServiceProvider services,
        IReadOnlyList<NotificationEventRecord> events)
    {
        var runs = services.GetRequiredService<IAutomationRunStore>();
        var candidates = new List<NotificationCandidate>();

        foreach (var notificationEvent in events)
        {
            if (notificationEvent.RunId is not { } runId)
                continue;

            var detail = await runs
                .GetAsync(runId, CancellationToken.None)
                .ConfigureAwait(false);

            if (detail is not null &&
                NotificationEventClassifier.ClassifyRun(NotificationEventClassifier.ToFinishedRun(detail)) is { } candidate)
                candidates.Add(candidate);
        }

        return candidates;
    }

    private static async Task<IReadOnlyList<NotificationCandidate>> ReadLatchedRunsAsync(
        IServiceProvider services,
        IReadOnlyList<NotificationEventRecord> events) =>
        (await ReadRunCandidatesAsync(services, events)
            .ConfigureAwait(false))
        .Where(candidate => candidate.Latched)
        .ToList();

    /// <summary>
    ///     Reads the titles of the runs a message carries, only when both halves of the opt-in are on and the kind carries
    ///     titles (section 7.2). Otherwise no item is read at all.
    /// </summary>
    private async Task<IReadOnlyDictionary<Guid, IReadOnlyList<string>>?> ReadTitlesAsync(
        IServiceProvider services,
        NotificationKind kind,
        IReadOnlyList<NotificationCandidate> candidates,
        NotificationSettings settings)
    {
        if (!_composer.TitlesAllowed(settings) || !NotificationMessageComposer.KindCarriesTitles(kind))
            return null;

        var runs = services.GetRequiredService<IAutomationRunStore>();
        var titles = new Dictionary<Guid, IReadOnlyList<string>>();

        foreach (var runId in candidates
                     .Select(candidate => candidate.RunId)
                     .OfType<Guid>())
        {
            var detail = await runs
                .GetAsync(runId, CancellationToken.None)
                .ConfigureAwait(false);

            if (detail is not null)
                titles[runId] = NotificationMessageComposer.TitlesOf(detail);
        }

        return titles;
    }

    /// <summary>
    ///     Sends one request through the channel's client and writes the result. The client takes no cancellation token
    ///     and its timeout bounds the send; the result write is not cancelled. A client that throws counts as Unknown. Once
    ///     shutdown has begun no new request starts: the send is recorded as failed before any byte left Cleanarr, so a
    ///     later tick may try it again within the usual limits. A request already started is never cancelled.
    /// </summary>
    private async Task DeliverAsync(
        IServiceProvider services,
        INotificationStore store,
        NotificationSendRecord send,
        NotificationMessage message,
        Tally tally,
        CancellationToken stopping)
    {
        if (stopping.IsCancellationRequested)
        {
            await store
                .CompleteSendAsync(send.Id,
                    new(NotificationSendStatus.Failed,
                        NotificationFailureCategory.Unknown,
                        null,
                        NextAttempt(send, retryable: true, clock.UtcNow)),
                    CancellationToken.None)
                .ConfigureAwait(false);

            return;
        }

        NotificationSendResult result;

        try
        {
            result = send.Channel switch
            {
                NotificationChannelKind.Telegram when services.GetService<ITelegramNotificationClient>() is { } telegram
                    => await telegram
                        .SendAsync(message)
                        .ConfigureAwait(false),
                NotificationChannelKind.Webhook when services.GetService<IWebhookNotificationClient>() is { } webhook
                    => await webhook
                        .SendAsync(message)
                        .ConfigureAwait(false),
                _ => NotificationSendResult.Failure(NotificationFailureCategory.InvalidConfiguration),
            };
        }
        catch (Exception exception)
        {
            result = NotificationSendResult.Failure(NotificationFailureCategory.Unknown,
                exceptionType: exception
                    .GetType()
                    .Name);
        }

        var now = clock.UtcNow;
        var channelName = send.Channel.ToString();
        var kindName = send.Kind.ToString();

        if (result.Sent)
        {
            tally.Sent++;

            CleanarrTelemetry.NotificationsSent.Add(1,
                new("channel", channelName),
                new("kind", kindName),
                new("category", "none"));

            await store
                .CompleteSendAsync(send.Id,
                    new(NotificationSendStatus.Sent, null, result.HttpStatus, null),
                    CancellationToken.None)
                .ConfigureAwait(false);

            return;
        }

        tally.Failed++;

        var category = result.FailureCategory ?? NotificationFailureCategory.Unknown;

        // Only a failure before any request byte left Cleanarr is sent again: at most three attempts, at least a minute
        // apart, and never past the maximum event age (section 6.4).
        var nextAttempt = NextAttempt(send, result.Retryable, now);

        CleanarrTelemetry.NotificationsFailed.Add(1,
            new("channel", channelName),
            new("kind", kindName),
            new("category", category.ToString()));

        logger.LogWarning(
            "A {Channel} notification ({Kind}) failed: {Category}, HTTP status {HttpStatus}, {ExceptionType}.",
            channelName,
            kindName,
            category,
            result.HttpStatus,
            result.ExceptionType ?? "no exception");

        await store
            .CompleteSendAsync(send.Id,
                new(NotificationSendStatus.Failed, category, result.HttpStatus, nextAttempt),
                CancellationToken.None)
            .ConfigureAwait(false);
    }

    private static DateTimeOffset? NextAttempt(NotificationSendRecord send, bool retryable, DateTimeOffset now)
    {
        var next = now + NotificationLimits.RetryDelay;

        return retryable &&
               send.Attempts < NotificationLimits.MaxAttempts &&
               next <= send.CreatedUtc + NotificationLimits.MaxEventAge
            ? next
            : null;
    }

    private static NotificationSendRecord NewSend(
        NotificationChannelKind channel,
        NotificationKind kind,
        NotificationSettings settings,
        DateTimeOffset now) =>
        new()
        {
            Id = Guid.NewGuid(),
            Channel = channel,
            Kind = kind,
            CreatedUtc = now,
            LastAttemptUtc = now,
            Attempts = 1,
            Status = NotificationSendStatus.Pending,
            SettingsVersion = settings.Version,
        };

    private static NotificationEventRecord EventRow(
        NotificationChannelKind channel,
        NotificationCandidate candidate,
        NotificationEventStatus status,
        Guid? sendId,
        DateTimeOffset now) =>
        new()
        {
            Channel = channel,
            EventKey = candidate.Key,
            EventKind = candidate.Kind,
            RunId = candidate.RunId,
            CreatedUtc = now,
            Status = status,
            SendId = sendId,
        };

    private static void Suppressed(NotificationChannelKind channel, NotificationKind kind, string category) =>
        CleanarrTelemetry.NotificationsSuppressed.Add(1,
            new("channel", channel.ToString()),
            new("kind", kind.ToString()),
            new("category", category));

    public override void Dispose()
    {
        _tickGate.Dispose();
        base.Dispose();
    }

    /// <summary>What one detection read found.</summary>
    /// <param name="Candidates">Run, kill-switch and newly confirmed unresolved-attempt events.</param>
    /// <param name="Unresolved">The whole unresolved set, or null when it could not be read.</param>
    /// <param name="UnresolvedKeys">The event keys of the whole unresolved set, or null when it could not be read.</param>
    private sealed record Detection(
        IReadOnlyList<NotificationCandidate> Candidates,
        IReadOnlyList<NotificationAttempt>? Unresolved,
        IReadOnlySet<string>? UnresolvedKeys);

    private sealed class Tally
    {
        public int Sent { get; set; }

        public int Failed { get; set; }

        public int Held { get; set; }

        public int Expired { get; set; }

        public bool Stopped { get; set; }
    }
}
