using Cleanarr.Application.Automation;
using Cleanarr.Application.Deletion;
using Cleanarr.Application.Notifications;
using Cleanarr.Application.Tests.Automation;
using Cleanarr.Application.Tests.Deletion;
using Cleanarr.Domain.Automation;
using Cleanarr.Notifications;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cleanarr.Application.Tests.Notifications;

/// <summary>
///     An in-memory <see cref="INotificationStore" /> that keeps the repository's contract: one event row per (channel,
///     key), conditional claims and completions, insert-only settings, and the retention rules. The persistence tests
///     run the same contract against SQLite.
/// </summary>
internal sealed class MemoryNotificationStore : INotificationStore
{
    private readonly Lock _gate = new();
    private readonly List<NotificationSettings> _settings = [];
    private readonly Dictionary<NotificationChannelKind, DateTimeOffset> _channels = [];
    private readonly List<NotificationSendRecord> _sends = [];
    private readonly List<NotificationEventRecord> _events = [];

    /// <summary>Returns the exception for a completion write, or null to save it.</summary>
    public Func<Guid, NotificationSendCompletion, Exception?> CompleteFailure { get; set; } = (_, _) => null;

    /// <summary>Runs inside <see cref="TryClaimRetryAsync" /> before it checks the row, to interleave a second claim.</summary>
    public Func<Task>? BeforeClaim { get; set; }

    /// <summary>Runs inside <see cref="ClaimHeldEventsAsync" /> before it claims, to interleave a second claim.</summary>
    public Func<Task>? BeforeHeldClaim { get; set; }

    public IReadOnlyList<NotificationSendRecord> Sends
    {
        get
        {
            lock (_gate)
                return [.. _sends];
        }
    }

    public IReadOnlyList<NotificationEventRecord> Events
    {
        get
        {
            lock (_gate)
                return [.. _events];
        }
    }

    public IReadOnlyDictionary<NotificationChannelKind, DateTimeOffset> Channels
    {
        get
        {
            lock (_gate)
                return new Dictionary<NotificationChannelKind, DateTimeOffset>(_channels);
        }
    }

    public NotificationSendRecord Send(Guid id) =>
        Sends.Single(send => send.Id == id);

    public void SeedSend(NotificationSendRecord send)
    {
        lock (_gate)
            _sends.Add(send);
    }

    public void SeedEvent(NotificationEventRecord notificationEvent)
    {
        lock (_gate)
            _events.Add(notificationEvent);
    }

    public Task<NotificationSettings> GetSettingsAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate)
            return Task.FromResult(_settings.LastOrDefault() ?? NotificationSettings.Default);
    }

    public Task<NotificationSettings> SaveSettingsAsync(
        NotificationSettings settings,
        DateTimeOffset createdUtc,
        CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var saved = settings with
            {
                Version = _settings.Count + 1,
                CreatedUtc = createdUtc,
            };

            _settings.Add(saved);

            return Task.FromResult(saved);
        }
    }

    public Task<DateTimeOffset> EnsureChannelAsync(
        NotificationChannelKind channel,
        DateTimeOffset firstEnabledUtc,
        CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (!_channels.TryGetValue(channel, out var stored))
                _channels[channel] = stored = firstEnabledUtc;

            return Task.FromResult(stored);
        }
    }

    public Task<IReadOnlySet<string>> GetRecordedEventKeysAsync(
        NotificationChannelKind channel,
        IReadOnlyCollection<string> eventKeys,
        CancellationToken cancellationToken = default)
    {
        lock (_gate)
            return Task.FromResult<IReadOnlySet<string>>(_events
                .Where(row => row.Channel == channel && eventKeys.Contains(row.EventKey))
                .Select(row => row.EventKey)
                .ToHashSet(StringComparer.Ordinal));
    }

    public Task InsertSendAsync(NotificationSendRecord send, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (_sends.Any(existing => existing.Id == send.Id))
                throw new InvalidOperationException("Duplicate send.");

            _sends.Add(send);
        }

        return Task.CompletedTask;
    }

    public Task<bool> TryInsertEventAsync(
        NotificationEventRecord notificationEvent,
        CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (_events.Any(row => row.Channel == notificationEvent.Channel &&
                                   row.EventKey == notificationEvent.EventKey))
                return Task.FromResult(false);

            _events.Add(notificationEvent);

            return Task.FromResult(true);
        }
    }

    public Task<bool> CompleteSendAsync(
        Guid sendId,
        NotificationSendCompletion completion,
        CancellationToken cancellationToken = default)
    {
        if (CompleteFailure(sendId, completion) is { } failure)
            return Task.FromException<bool>(failure);

        lock (_gate)
        {
            var index = _sends.FindIndex(send => send.Id == sendId && send.Status == NotificationSendStatus.Pending);

            if (index < 0)
                return Task.FromResult(false);

            _sends[index] = _sends[index] with
            {
                Status = completion.Status,
                FailureCategory = completion.FailureCategory,
                HttpStatus = completion.HttpStatus,
                NextAttemptUtc = completion.NextAttemptUtc,
            };

            return Task.FromResult(true);
        }
    }

    public Task<int> CountSendsSinceAsync(
        NotificationChannelKind channel,
        DateTimeOffset since,
        CancellationToken cancellationToken = default)
    {
        lock (_gate)
            return Task.FromResult(
                _sends.Count(send => send.Channel == channel && send.CreatedUtc >= since) +
                _sends
                    .Where(send => send.Channel == channel && send.Attempts > 1 && send.LastAttemptUtc >= since)
                    .Sum(send => send.Attempts - 1));
    }

    public Task<IReadOnlyList<NotificationSendRecord>> GetDueRetriesAsync(
        NotificationChannelKind channel,
        DateTimeOffset utc,
        int maxAttempts,
        DateTimeOffset createdSince,
        CancellationToken cancellationToken = default)
    {
        lock (_gate)
            return Task.FromResult<IReadOnlyList<NotificationSendRecord>>([
                .. _sends
                    .Where(send => send.Channel == channel &&
                                   send.Status == NotificationSendStatus.Failed &&
                                   send.NextAttemptUtc is { } next &&
                                   next <= utc &&
                                   send.Attempts < maxAttempts &&
                                   send.CreatedUtc >= createdSince)
                    .OrderBy(send => send.CreatedUtc),
            ]);
    }

    public async Task<bool> TryClaimRetryAsync(
        Guid sendId,
        int readAttempts,
        DateTimeOffset utc,
        CancellationToken cancellationToken = default)
    {
        if (BeforeClaim is { } hook)
        {
            BeforeClaim = null;
            await hook();
        }

        lock (_gate)
        {
            var index = _sends.FindIndex(send => send.Id == sendId &&
                                                 send.Status == NotificationSendStatus.Failed &&
                                                 send.Attempts == readAttempts &&
                                                 send.NextAttemptUtc is not null);

            if (index < 0)
                return false;

            _sends[index] = _sends[index] with
            {
                Status = NotificationSendStatus.Pending,
                Attempts = readAttempts + 1,
                LastAttemptUtc = utc,
                NextAttemptUtc = null,
                FailureCategory = null,
                HttpStatus = null,
            };

            return true;
        }
    }

    public Task<bool> HasHeldEventsAsync(NotificationChannelKind channel, CancellationToken cancellationToken = default)
    {
        lock (_gate)
            return Task.FromResult(_events.Any(row => row.Channel == channel && row.Status == NotificationEventStatus.Held));
    }

    public async Task<IReadOnlyList<NotificationEventRecord>> ClaimHeldEventsAsync(
        NotificationChannelKind channel,
        Guid sendId,
        CancellationToken cancellationToken = default)
    {
        if (BeforeHeldClaim is { } hook)
        {
            BeforeHeldClaim = null;
            await hook();
        }

        lock (_gate)
        {
            var claimed = new List<NotificationEventRecord>();

            for (var index = 0; index < _events.Count; index++)
            {
                if (_events[index].Channel != channel || _events[index].Status != NotificationEventStatus.Held)
                    continue;

                _events[index] = _events[index] with
                {
                    Status = NotificationEventStatus.Carried,
                    SendId = sendId,
                };

                claimed.Add(_events[index]);
            }

            return claimed;
        }
    }

    public Task<IReadOnlyList<NotificationEventRecord>> GetEventsForSendAsync(
        Guid sendId,
        CancellationToken cancellationToken = default)
    {
        lock (_gate)
            return Task.FromResult<IReadOnlyList<NotificationEventRecord>>([.. _events.Where(row => row.SendId == sendId)]);
    }

    public Task<IReadOnlyList<NotificationSendRecord>> GetRecentSendsAsync(
        int limit,
        CancellationToken cancellationToken = default)
    {
        lock (_gate)
            return Task.FromResult<IReadOnlyList<NotificationSendRecord>>([
                .. _sends
                    .OrderByDescending(send => send.CreatedUtc)
                    .ThenByDescending(send => send.Id)
                    .Take(limit),
            ]);
    }

    public Task<IReadOnlyList<NotificationEventRecord>> GetEventsForSendsAsync(
        IReadOnlyCollection<Guid> sendIds,
        CancellationToken cancellationToken = default)
    {
        lock (_gate)
            return Task.FromResult<IReadOnlyList<NotificationEventRecord>>([
                .. _events.Where(row => row.SendId is { } id && sendIds.Contains(id)),
            ]);
    }

    public Task<IReadOnlyList<NotificationEventRecord>> GetUnsentEventsAsync(
        int limit,
        CancellationToken cancellationToken = default)
    {
        lock (_gate)
            return Task.FromResult<IReadOnlyList<NotificationEventRecord>>([
                .. _events
                    .Where(row => row.Status is NotificationEventStatus.Held or NotificationEventStatus.Expired)
                    .Reverse()
                    .Take(limit),
            ]);
    }

    public Task<NotificationSendRecord?> GetLatestSendAsync(
        NotificationChannelKind channel,
        IReadOnlyCollection<NotificationKind> kinds,
        CancellationToken cancellationToken = default)
    {
        lock (_gate)
            return Task.FromResult(_sends
                .Where(send => send.Channel == channel && kinds.Contains(send.Kind))
                .OrderByDescending(send => send.CreatedUtc)
                .ThenByDescending(send => send.Id)
                .FirstOrDefault());
    }

    public Task<NotificationSendRecord?> GetLatestRunSendAsync(
        NotificationChannelKind channel,
        IReadOnlyCollection<NotificationKind> runKinds,
        CancellationToken cancellationToken = default)
    {
        lock (_gate)
            return Task.FromResult(_sends
                .Where(send => send.Channel == channel &&
                               (runKinds.Contains(send.Kind) ||
                                (send.Kind == NotificationKind.Digest &&
                                 _events.Any(row => row.SendId == send.Id && row.RunId is not null))))
                .OrderByDescending(send => send.CreatedUtc)
                .ThenByDescending(send => send.Id)
                .FirstOrDefault());
    }

    public Task<int> FailStalePendingSendsAsync(DateTimeOffset cutoff, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var changed = 0;

            for (var index = 0; index < _sends.Count; index++)
            {
                if (_sends[index].Status != NotificationSendStatus.Pending || _sends[index].LastAttemptUtc >= cutoff)
                    continue;

                _sends[index] = _sends[index] with
                {
                    Status = NotificationSendStatus.Failed,
                    FailureCategory = NotificationFailureCategory.Unknown,
                    NextAttemptUtc = null,
                };

                changed++;
            }

            return Task.FromResult(changed);
        }
    }

    public Task<NotificationRetentionResult> ApplyRetentionAsync(
        DateTimeOffset cutoff,
        IReadOnlySet<string>? stillUnresolvedKeys,
        int batchSize,
        CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            int sendsDeleted = 0, eventsDeleted = 0, eventsDetached = 0;

            foreach (var send in _sends
                         .Where(send => send.CreatedUtc < cutoff)
                         .OrderBy(send => send.CreatedUtc)
                         .Take(batchSize)
                         .ToList())
            {
                eventsDeleted += _events.RemoveAll(row => row.SendId == send.Id &&
                                                          row.Status != NotificationEventStatus.Held &&
                                                          !row.EventKey.StartsWith(NotificationEventKeys.UnresolvedPrefix,
                                                              StringComparison.Ordinal));

                for (var index = 0; index < _events.Count; index++)
                    if (_events[index].SendId == send.Id)
                    {
                        _events[index] = _events[index] with { SendId = null };
                        eventsDetached++;
                    }

                _sends.Remove(send);
                sendsDeleted++;
            }

            foreach (var row in _events
                         .Where(row => row.Status == NotificationEventStatus.Expired && row.CreatedUtc < cutoff)
                         .Take(batchSize)
                         .ToList())
            {
                _events.Remove(row);
                eventsDeleted++;
            }

            if (stillUnresolvedKeys is not null)
                foreach (var row in _events
                             .Where(row => row.EventKey.StartsWith(NotificationEventKeys.UnresolvedPrefix,
                                               StringComparison.Ordinal) &&
                                           row.Status != NotificationEventStatus.Held &&
                                           row.SendId is null &&
                                           row.CreatedUtc < cutoff &&
                                           !stillUnresolvedKeys.Contains(row.EventKey))
                             .Take(batchSize)
                             .ToList())
                {
                    _events.Remove(row);
                    eventsDeleted++;
                }

            return Task.FromResult(new NotificationRetentionResult(sendsDeleted, eventsDeleted, eventsDetached));
        }
    }
}

/// <summary>A channel client that records each message and answers with a scripted result.</summary>
internal sealed class RecordingNotificationClient : ITelegramNotificationClient, IWebhookNotificationClient
{
    private readonly Lock _gate = new();
    private readonly List<NotificationMessage> _messages = [];

    /// <summary>The result of each send, by call number from 0. Success by default.</summary>
    public Func<int, NotificationSendResult> Result { get; set; } = _ => NotificationSendResult.Success(200);

    /// <summary>Runs inside each send, before it returns.</summary>
    public Func<NotificationMessage, Task>? OnSend { get; set; }

    public IReadOnlyList<NotificationMessage> Messages
    {
        get
        {
            lock (_gate)
                return [.. _messages];
        }
    }

    public async Task<NotificationSendResult> SendAsync(NotificationMessage message)
    {
        int call;

        lock (_gate)
        {
            call = _messages.Count;
            _messages.Add(message);
        }

        if (OnSend is { } hook)
            await hook(message);

        return Result(call);
    }
}

/// <summary>A channel client that throws on every send.</summary>
internal sealed class ThrowingNotificationClient : ITelegramNotificationClient, IWebhookNotificationClient
{
    public int Calls { get; private set; }

    public Task<NotificationSendResult> SendAsync(NotificationMessage message)
    {
        Calls++;

        throw new InvalidOperationException("Synthetic notification failure.");
    }
}

/// <summary>
///     The dispatcher over the automation test doubles: the run store, the kill switch, the audit store behind the
///     review service, a mutable clock and an in-memory notification store. Telegram is configured by default.
/// </summary>
internal sealed class NotificationHarness
{
    public const string DistinctiveToken = "987654321:CLEANARR-TEST-TOKEN_zz9q";
    public const long DistinctiveChatId = -1009876543210123;

    // Private IDs on seeded rows, which no payload or delivery record may carry. Item n of a seeded run adds n.
    public const int SeededItemManagerId = 914242001;
    public const int SeededItemTmdbId = 917770001;
    public const int UnresolvedManagerId = 914343001;
    public const int UnresolvedTmdbId = 918880001;

    public NotificationHarness(RunnerHarness? automation = null)
    {
        Automation = automation ?? new RunnerHarness();
        // The process, and so each channel's first-enabled time, started an hour before the test's events.
        ProcessStart = Automation.Clock.UtcNow.AddHours(-1);
    }

    public RunnerHarness Automation { get; }

    public MutableClock Clock =>
        Automation.Clock;

    public MemoryAutomationRunStore Runs =>
        Automation.Runs;

    public MemoryAutomationControlStore Control =>
        Automation.Control;

    public MemoryDeletionAuditStore Audits =>
        Automation.Audits;

    public MemoryNotificationStore Store { get; } = new();

    /// <summary>The Telegram client; replace before the first tick.</summary>
    public ITelegramNotificationClient Telegram { get; set; } = new RecordingNotificationClient();

    /// <summary>The webhook client, used only when <see cref="WebhookConfigured" />.</summary>
    public IWebhookNotificationClient Webhook { get; set; } = new RecordingNotificationClient();

    public bool TelegramConfigured { get; set; } = true;

    public bool WebhookConfigured { get; set; }

    public bool AllowTitles { get; set; }

    public Uri? LinkBaseUrl { get; set; } = new("https://cleanarr.home.example/");

    public DateTimeOffset ProcessStart { get; set; }

    /// <summary>Counts the review service's hint reads, which a tick must never make.</summary>
    public CountingReviewService Reviews =>
        _reviews ??= new(Automation.Reviews);

    private CountingReviewService? _reviews;

    public RecordingNotificationClient Recorded =>
        (RecordingNotificationClient)Telegram;

    public NotificationConfiguration Configuration() =>
        new(TelegramConfigured
                ? new TelegramNotificationChannel(DistinctiveToken, DistinctiveChatId)
                : null,
            WebhookConfigured
                ? new WebhookNotificationChannel(new("https://receiver.home.example/hook/CLEANARR-HOOK-PATH?key=CLEANARR-HOOK-QUERY"),
                    "Bearer CLEANARR-HOOK-HEADER")
                : null,
            TimeSpan.FromSeconds(10),
            LinkBaseUrl,
            AllowTitles);

    /// <summary>The process's send gate, shared by default by the dispatchers and settings services this harness creates.</summary>
    public NotificationSendGate SendGate { get; } = new();

    /// <summary>A dispatcher sharing this harness's stores; a second one stands for a restart or another process.</summary>
    public NotificationDispatcher CreateDispatcher(NotificationSendGate? gate = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton<INotificationStore>(Store);
        services.AddSingleton<IAutomationRunStore>(Runs);
        services.AddSingleton<IAutomationControlStore>(Control);
        services.AddSingleton<IDeletionReviewService>(Reviews);

        if (TelegramConfigured)
            services.AddSingleton(Telegram);

        if (WebhookConfigured)
            services.AddSingleton(Webhook);

        var provider = services.BuildServiceProvider();

        return new(provider.GetRequiredService<IServiceScopeFactory>(),
            Configuration(),
            Automation.RunControl,
            Clock,
            new(ProcessStart),
            gate ?? new NotificationSendGate(),
            NullLogger<NotificationDispatcher>.Instance);
    }

    /// <summary>The settings tab's service over this harness's store, configuration, clients and run control.</summary>
    public INotificationSettingsService CreateSettingsService(NotificationSendGate? gate = null)
    {
        var services = new ServiceCollection();

        if (TelegramConfigured)
            services.AddSingleton(Telegram);

        if (WebhookConfigured)
            services.AddSingleton(Webhook);

        return new NotificationSettingsService(Store,
            Configuration(),
            Automation.RunControl,
            gate ?? SendGate,
            services.BuildServiceProvider(),
            Clock,
            NullLogger<NotificationSettingsService>.Instance);
    }

    public Task<NotificationSettings> SaveSettingsAsync(Func<NotificationSettings, NotificationSettings> change) =>
        Store.SaveSettingsAsync(change(NotificationSettings.Default), Clock.UtcNow);

    /// <summary>Seeds a finished scheduled run completed <paramref name="completedAgo" /> before now.</summary>
    public AutomationRunRecord SeedRun(
        AutomationMode mode,
        AutomationRunStatus status,
        AutomationStopReason? reason = null,
        TimeSpan? completedAgo = null,
        AutomationRunTrigger trigger = AutomationRunTrigger.Scheduled,
        AutomationLibrary library = AutomationLibrary.Movies,
        params AutomationItemOutcome[] outcomes)
    {
        var completed = Clock.UtcNow - (completedAgo ?? TimeSpan.FromMinutes(1));

        var run = new AutomationRunRecord
        {
            Id = Guid.NewGuid(),
            Library = library,
            Mode = mode,
            Trigger = trigger,
            Status = status,
            StopReason = reason,
            AutomationPolicyVersion = 1,
            MaxItemsPerRun = 5,
            StartedUtc = completed.AddMinutes(-10),
            CompletedUtc = status == AutomationRunStatus.Running
                ? null
                : completed,
            ItemsPlanned = outcomes.Length,
            ItemsDeleted = outcomes.Count(outcome => outcome is AutomationItemOutcome.Deleted
                or AutomationItemOutcome.WouldDelete),
            ExpectedBytesDeleted = outcomes.Count(outcome => outcome is AutomationItemOutcome.Deleted
                or AutomationItemOutcome.WouldDelete) * 4 * AutomationTestData.GiB,
            StartFreeBytes = 50 * AutomationTestData.GiB,
            EndFreeBytes = 58 * AutomationTestData.GiB,
            TargetFreeBytes = 60 * AutomationTestData.GiB,
        };

        return Runs.Seed(run,
            [
                .. outcomes.Select((outcome, index) => new AutomationRunItemRecord
                {
                    Position = index,
                    MediaKind = DeletionMediaKind.Movie,
                    ManagerId = SeededItemManagerId + index,
                    TmdbId = SeededItemTmdbId + index,
                    Title = $"Distinctive Title {index} <&*_>",
                    ExpectedBytes = 4 * AutomationTestData.GiB,
                    CumulativeExpectedBytes = (index + 1) * 4 * AutomationTestData.GiB,
                    RankingScore = 10,
                    Outcome = outcome,
                    RecordedUtc = completed,
                    Reasons = ["Protected by Distinctive Person Name"],
                }),
            ]);
    }

    /// <summary>Adds an unresolved attempt attempted <paramref name="attemptedAgo" /> before now.</summary>
    public async Task<DeletionAuditEntry> AddUnresolvedAsync(
        DeletionAuditOutcome outcome = DeletionAuditOutcome.Pending,
        DeletionMediaKind kind = DeletionMediaKind.Movie,
        TimeSpan? attemptedAgo = null)
    {
        var entry = new DeletionAuditEntry
        {
            Id = Guid.NewGuid(),
            MediaKind = kind,
            ManagerId = UnresolvedManagerId,
            TmdbId = UnresolvedTmdbId,
            Title = "Distinctive Unresolved Title",
            Trigger = DeletionTrigger.SingleRow,
            AttemptedUtc = Clock.UtcNow - (attemptedAgo ?? TimeSpan.FromHours(2)),
            Outcome = outcome,
            DeleteRequestSent = true,
            SeasonNumber = kind == DeletionMediaKind.Season
                ? 1
                : null,
        };

        await Audits.AddAsync(entry);

        return entry;
    }
}

/// <summary>Forwards the unresolved read and counts hint reads, which the dispatcher must never make.</summary>
internal sealed class CountingReviewService(IDeletionReviewService inner) : IDeletionReviewService
{
    public int UnresolvedReads { get; private set; }

    public int HintReads { get; private set; }

    public Exception? Failure { get; set; }

    public Task<IReadOnlyList<DeletionAuditEntry>> GetUnresolvedAsync(
        AutomationLibrary? library = null,
        CancellationToken cancellationToken = default)
    {
        UnresolvedReads++;

        return Failure is not null
            ? Task.FromException<IReadOnlyList<DeletionAuditEntry>>(Failure)
            : inner.GetUnresolvedAsync(library, cancellationToken);
    }

    public Task<IReadOnlyDictionary<Guid, DeletionReviewHint>> GetHintsAsync(
        IReadOnlyList<DeletionAuditEntry> entries,
        CancellationToken cancellationToken = default)
    {
        HintReads++;

        return Task.FromResult<IReadOnlyDictionary<Guid, DeletionReviewHint>>(new Dictionary<Guid, DeletionReviewHint>());
    }

    public Task ReviewAsync(
        Guid auditId,
        DeletionAuditResolution resolution,
        CancellationToken cancellationToken = default) =>
        inner.ReviewAsync(auditId, resolution, cancellationToken);
}
