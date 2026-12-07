using Cleanarr.Application.Automation;
using Cleanarr.Application.Deletion;
using Cleanarr.Application.Notifications;
using Cleanarr.Domain.Automation;
using Cleanarr.Notifications;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cleanarr.Persistence.Tests;

/// <summary>
///     The notification dispatcher over the real SQLite repositories, where the Application tests use in-memory doubles:
///     the run, kill-switch, deletion audit and notification stores all read and write one migrated database, so the
///     unique (channel, event key) index, the UTC-ticks columns and the SQL reads take part.
/// </summary>
public sealed class NotificationDispatcherSqliteTests : IDisposable
{
    private static readonly DateTimeOffset Start = new(2026, 12, 7, 9, 0, 0, TimeSpan.Zero);
    private readonly SqliteDatabaseFixture _fixture = new();
    private readonly TestClock _clock = new(Start);
    private readonly RecordingClient _telegram = new();

    private TestDbContextFactory Factory => new(_fixture.CreateContext);

    private AutomationRunRepository Runs => new(Factory);

    private NotificationRepository Notifications => new(Factory);

    public void Dispose() =>
        _fixture.Dispose();

    [Fact]
    public async Task AFinishedRun_IsSentOnce_AndNeitherALaterTickNorARestartSendsItAgain()
    {
        var runId = await FinishExecuteRunAsync(_clock.UtcNow.AddMinutes(-1));

        var dispatcher = CreateDispatcher();
        var first = await dispatcher.RunTickAsync(CancellationToken.None);

        Assert.Equal(1, first.Sent);
        var message = Assert.Single(_telegram.Messages);
        Assert.Equal(NotificationKind.RunDeleted, message.Kind);
        Assert.Equal(runId, Assert.Single(message.Runs!).RunId);

        var send = Assert.Single(await Notifications.GetRecentSendsAsync(10));
        Assert.Equal(NotificationSendStatus.Sent, send.Status);
        Assert.Equal(Start, send.CreatedUtc);
        Assert.Equal(TimeSpan.Zero, send.CreatedUtc.Offset);

        var recorded = Assert.Single(await Notifications.GetEventsForSendAsync(send.Id));
        Assert.Equal($"run:{runId}", recorded.EventKey);
        Assert.Equal(runId, recorded.RunId);
        Assert.Equal(NotificationEventStatus.Carried, recorded.Status);

        _clock.UtcNow += NotificationLimits.TickInterval;
        await dispatcher.RunTickAsync(CancellationToken.None);

        // A new dispatcher has no memory of the first: only the stored event row keeps it from sending again.
        _clock.UtcNow += NotificationLimits.TickInterval;
        await CreateDispatcher().RunTickAsync(CancellationToken.None);

        Assert.Single(_telegram.Messages);
        Assert.Single(await Notifications.GetRecentSendsAsync(10));
    }

    [Fact]
    public async Task AnUnreachableSend_IsRetriedOnTheSameRow()
    {
        _telegram.Result = call => call == 0
            ? NotificationSendResult.Failure(NotificationFailureCategory.Unreachable)
            : NotificationSendResult.Success(200);

        await FinishExecuteRunAsync(_clock.UtcNow.AddMinutes(-1));

        var dispatcher = CreateDispatcher();
        await dispatcher.RunTickAsync(CancellationToken.None);

        var failed = Assert.Single(await Notifications.GetRecentSendsAsync(10));
        Assert.Equal(NotificationSendStatus.Failed, failed.Status);
        Assert.Equal(NotificationFailureCategory.Unreachable, failed.FailureCategory);
        Assert.Equal(Start + NotificationLimits.RetryDelay, failed.NextAttemptUtc);

        _clock.UtcNow += NotificationLimits.RetryDelay;
        await dispatcher.RunTickAsync(CancellationToken.None);

        Assert.Equal(2, _telegram.Messages.Count);

        var retried = Assert.Single(await Notifications.GetRecentSendsAsync(10));
        Assert.Equal(failed.Id, retried.Id);
        Assert.Equal(NotificationSendStatus.Sent, retried.Status);
        Assert.Equal(2, retried.Attempts);
        Assert.Null(retried.NextAttemptUtc);
    }

    [Fact]
    public async Task APauseAndAnUnresolvedAttempt_AreReadFromTheirStores()
    {
        await new AutomationControlRepository(Factory).SetPausedAsync(true, _clock.UtcNow.AddMinutes(-2));

        await new DeletionAuditRepository(Factory).AddAsync(new()
        {
            Id = Guid.NewGuid(),
            MediaKind = DeletionMediaKind.Movie,
            ManagerId = 11,
            TmdbId = 22,
            Title = "Synthetic Title",
            Trigger = DeletionTrigger.SingleRow,
            AttemptedUtc = _clock.UtcNow.AddHours(-2),
            Outcome = DeletionAuditOutcome.Failed,
            DeleteRequestSent = true,
        });

        var dispatcher = CreateDispatcher();
        await dispatcher.RunTickAsync(CancellationToken.None);

        // The pause goes at once; an unresolved attempt only on its second consecutive sighting.
        Assert.Equal([NotificationKind.AutomationPaused], _telegram.Messages.Select(message => message.Kind));

        _clock.UtcNow += NotificationLimits.TickInterval;
        await dispatcher.RunTickAsync(CancellationToken.None);

        Assert.Equal([NotificationKind.AutomationPaused, NotificationKind.AttemptsNeedReview],
            _telegram.Messages.Select(message => message.Kind));

        Assert.Equal(2, (await Notifications.GetRecentSendsAsync(10)).Count);
    }

    private async Task<Guid> FinishExecuteRunAsync(DateTimeOffset completedUtc)
    {
        var runs = Runs;

        var runId = await runs.StartRunAsync(new()
        {
            Library = AutomationLibrary.Movies,
            Mode = AutomationMode.Execute,
            Trigger = AutomationRunTrigger.Scheduled,
            StartedUtc = completedUtc.AddMinutes(-10),
            AutomationPolicyVersion = 1,
            RankingRunId = Guid.NewGuid(),
            RankingPolicyVersion = 1,
            MaxItemsPerRun = 5,
            TargetFreeBytes = 60_000,
            StartFreeBytes = 50_000,
            StartTotalBytes = 100_000,
            StartMeasuredUtc = completedUtc.AddMinutes(-11),
            ItemsPlanned = 1,
        });

        await runs.AddItemAsync(runId,
            new()
            {
                Position = 0,
                MediaKind = DeletionMediaKind.Movie,
                ManagerId = 31,
                TmdbId = 41,
                ExpectedBytes = 10_000,
                CumulativeExpectedBytes = 10_000,
                RankingScore = 1,
                Outcome = AutomationItemOutcome.Deleted,
                RecordedUtc = completedUtc,
            });

        await runs.CompleteRunAsync(runId,
            AutomationRunStatus.Completed,
            AutomationStopReason.TargetReached,
            null,
            60_000,
            completedUtc);

        return runId;
    }

    private NotificationDispatcher CreateDispatcher()
    {
        var services = new ServiceCollection();
        var factory = Factory;
        services.AddSingleton<INotificationStore>(new NotificationRepository(factory));
        services.AddSingleton<IAutomationRunStore>(new AutomationRunRepository(factory));
        services.AddSingleton<IAutomationControlStore>(new AutomationControlRepository(factory));
        services.AddSingleton<IDeletionReviewService>(new StoreReviewService(new DeletionAuditRepository(factory)));
        services.AddSingleton<ITelegramNotificationClient>(_telegram);

        var provider = services.BuildServiceProvider();

        // Telegram only, with synthetic values; the process started an hour before the test's events.
        return new(provider.GetRequiredService<IServiceScopeFactory>(),
            new(new TelegramNotificationChannel("123456:SYNTHETIC-TOKEN", -1001),
                null,
                TimeSpan.FromSeconds(10),
                null,
                false),
            new AutomationRunControl(),
            _clock,
            new(Start.AddHours(-1)),
            new(),
            NullLogger<NotificationDispatcher>.Instance);
    }

    private sealed class TestClock(DateTimeOffset utcNow) : IClock
    {
        public DateTimeOffset UtcNow { get; set; } = utcNow;
    }

    /// <summary>
    ///     The unresolved read of the real review service, straight from the audit store, with no attempt live in this
    ///     process. The real service is internal to the application, and the dispatcher never reads its hints.
    /// </summary>
    private sealed class StoreReviewService(IDeletionAuditStore store) : IDeletionReviewService
    {
        public Task<IReadOnlyList<DeletionAuditEntry>> GetUnresolvedAsync(
            AutomationLibrary? library = null,
            CancellationToken cancellationToken = default) =>
            store.GetUnresolvedSentAttemptsAsync(library is { } value
                    ? DeletionAttemptResolution.KindsFor(value)
                    : null,
                cancellationToken);

        public Task<IReadOnlyDictionary<Guid, DeletionReviewHint>> GetHintsAsync(
            IReadOnlyList<DeletionAuditEntry> entries,
            CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("A tick never reads review hints.");

        public Task ReviewAsync(
            Guid auditId,
            DeletionAuditResolution resolution,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class RecordingClient : ITelegramNotificationClient
    {
        private readonly Lock _gate = new();
        private readonly List<NotificationMessage> _messages = [];

        /// <summary>The result of each send, by call number from 0. Success by default.</summary>
        public Func<int, NotificationSendResult> Result { get; set; } = _ => NotificationSendResult.Success(200);

        public IReadOnlyList<NotificationMessage> Messages
        {
            get
            {
                lock (_gate)
                    return [.. _messages];
            }
        }

        public Task<NotificationSendResult> SendAsync(NotificationMessage message)
        {
            int call;

            lock (_gate)
            {
                call = _messages.Count;
                _messages.Add(message);
            }

            return Task.FromResult(Result(call));
        }
    }
}
