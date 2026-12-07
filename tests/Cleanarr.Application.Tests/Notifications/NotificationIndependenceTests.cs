using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Cleanarr.Application.Automation;
using Cleanarr.Application.Deletion;
using Cleanarr.Application.Notifications;
using Cleanarr.Application.Radarr;
using Cleanarr.Application.Television;
using Cleanarr.Application.Tests.Automation;
using Cleanarr.Domain.Automation;
using Cleanarr.Notifications;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using static Cleanarr.Application.Tests.Automation.AutomationTestData;

namespace Cleanarr.Application.Tests.Notifications;

/// <summary>
///     Design 10 sections 6.3, 7.1, 8.3 and 13.2: nothing on the deletion path references notifications, a notification
///     failure changes nothing automation recorded, and no payload or delivery record carries what it must not.
/// </summary>
public sealed class NotificationIndependenceTests
{
    private static readonly string[] NotificationNamespaces =
    [
        "Cleanarr.Application.Notifications",
        "Cleanarr.Notifications",
    ];

    public static TheoryData<Type> DeletionPathTypes =>
    [
        typeof(AutomationRunner),
        typeof(DeletionAuditor),
        typeof(RadarrMovieManagementService),
        typeof(SonarrSeriesManagementService),
        typeof(SonarrSeasonManagementService),
        typeof(MovieDeletionRevalidator),
        typeof(SeriesDeletionRevalidator),
    ];

    [Theory]
    [MemberData(nameof(DeletionPathTypes))]
    public void DeletionPathType_HasNoNotificationDependency(Type type)
    {
        var referenced = type
            .GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
            .SelectMany(constructor => constructor.GetParameters())
            .Select(parameter => parameter.ParameterType)
            .Concat(type
                .GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static)
                .Select(field => field.FieldType))
            .Concat(type
                .GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static)
                .Select(property => property.PropertyType))
            .SelectMany(Flatten)
            .Where(IsNotificationType)
            .Select(found => found.FullName)
            .Distinct()
            .ToList();

        Assert.Empty(referenced);
    }

    [Fact]
    public void NoAutomationOrDeletionType_HasANotificationDependency()
    {
        var offenders = typeof(AutomationRunner)
            .Assembly
            .GetTypes()
            .Where(type => type.Namespace is "Cleanarr.Application.Automation" or "Cleanarr.Application.Deletion")
            .Where(type => type
                .GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                .SelectMany(constructor => constructor.GetParameters())
                .Select(parameter => parameter.ParameterType)
                .Concat(type
                    .GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance |
                               BindingFlags.Static)
                    .Select(field => field.FieldType))
                .SelectMany(Flatten)
                .Any(IsNotificationType))
            .Select(type => type.FullName)
            .ToList();

        Assert.Empty(offenders);
    }

    [Fact]
    public async Task AClientThatThrowsOnEverySend_ChangesNoRunItemAuditOrStopReason()
    {
        // The execute scenario of AutomationExecuteTests: three movies deleted until the measured target is reached.
        var automation = new RunnerHarness();
        automation.MasterSwitch.AllowExecution = true;
        var executor = automation.UseAuditingExecutors();
        automation.Movies.Policy = DryRunPolicy() with { Mode = AutomationMode.Execute };
        automation.Movies.MeasureFactory = () => Measurement(50 * GiB + executor.Deletes.Count * 4 * GiB,
            automation.Clock.UtcNow);

        var harness = new NotificationHarness(automation);
        var client = new ThrowingNotificationClient();
        harness.Telegram = client;

        var dispatcher = harness.CreateDispatcher();

        var outcome = await automation.RunAsync(AutomationRunTrigger.Scheduled);

        var (run, items) = automation.Single();
        var runsBefore = Snapshot(automation.Runs.Runs);
        var itemsBefore = Snapshot(items);
        var auditsBefore = Snapshot(automation.Audits.Entries);

        automation.Clock.UtcNow += NotificationLimits.TickInterval;
        await dispatcher.RunTickAsync(CancellationToken.None);
        automation.Clock.UtcNow += NotificationLimits.RetryDelay;
        await dispatcher.RunTickAsync(CancellationToken.None);

        Assert.Equal(1, client.Calls);
        Assert.Equal(AutomationRunStatus.Completed, outcome.Status);
        Assert.Equal(AutomationStopReason.TargetReached, outcome.StopReason);
        Assert.Equal(runsBefore, Snapshot(automation.Runs.Runs));
        Assert.Equal(itemsBefore, Snapshot(automation.Runs.Items(run.Id)));
        Assert.Equal(auditsBefore, Snapshot(automation.Audits.Entries));
        Assert.Empty(await automation.Runs.GetUnacknowledgedBlockingRunsAsync(AutomationLibrary.Movies));

        // The failure is recorded only in the sends table.
        var send = Assert.Single(harness.Store.Sends);
        Assert.Equal(NotificationSendStatus.Failed, send.Status);
        Assert.Equal(NotificationFailureCategory.Unknown, send.FailureCategory);

        // And the next run is not blocked by it.
        automation.Clock.UtcNow += TimeSpan.FromDays(2);
        Assert.NotEqual(AutomationSkipReason.LatchedStop, (await automation.RunAsync(AutomationRunTrigger.Scheduled)).SkipReason);
    }

    [Fact]
    public async Task ATickDuringARun_DoesNothing_AndTheRunIsUnchanged()
    {
        var automation = new RunnerHarness();
        var harness = new NotificationHarness(automation);
        var dispatcher = harness.CreateDispatcher();
        var during = new List<NotificationTickResult>();

        automation.Movies.Revalidator = async (_, _) => during.Add(await dispatcher.RunTickAsync(CancellationToken.None));

        await automation.RunAsync(AutomationRunTrigger.Scheduled);

        Assert.NotEmpty(during);
        Assert.All(during, result => Assert.True(result.SkippedActiveRun));
        Assert.Empty(harness.Store.Sends);
    }

    [Fact]
    public async Task PayloadsAndDeliveryRecords_NeverCarrySeededPrivateValues()
    {
        // Every title opt-in off; seeded rows hold distinctive titles, IDs and refusal reasons.
        var harness = new NotificationHarness();
        var recorded = (RecordingNotificationClient)harness.Telegram;

        harness.SeedRun(AutomationMode.Execute,
            AutomationRunStatus.Stopped,
            AutomationStopReason.ConsecutiveRefusals,
            outcomes: [AutomationItemOutcome.Deleted, AutomationItemOutcome.Refused, AutomationItemOutcome.Refused]);

        harness.Runs.Seed(new()
        {
            Id = Guid.NewGuid(),
            Library = AutomationLibrary.Television,
            Mode = AutomationMode.Execute,
            Trigger = AutomationRunTrigger.Scheduled,
            Status = AutomationRunStatus.Skipped,
            SkipReason = AutomationSkipReason.RecommendationsWithheld,
            SkipDetail = "Distinctive Skip Detail",
            AutomationPolicyVersion = 1,
            MaxItemsPerRun = 5,
            StartedUtc = harness.Clock.UtcNow.AddMinutes(-5),
            CompletedUtc = harness.Clock.UtcNow.AddMinutes(-5),
        });

        await harness.AddUnresolvedAsync(DeletionAuditOutcome.Failed);
        await harness.Control.SetPausedAsync(true, harness.Clock.UtcNow);

        var dispatcher = harness.CreateDispatcher();
        await dispatcher.RunTickAsync(CancellationToken.None);
        harness.Clock.UtcNow += NotificationLimits.TickInterval;
        await dispatcher.RunTickAsync(CancellationToken.None);

        Assert.Equal(3, recorded.Messages.Count);

        // Run IDs are random GUIDs, whose hex digits could spell a seeded number by chance, so they are masked first.
        // Nothing seeded is GUID-shaped, so the mask hides no leak.
        var composed = GuidShaped.Replace(string.Join("\n",
                recorded.Messages.Select(message =>
                    NotificationTextFormatter.Format(message) + JsonSerializer.Serialize(message))),
            "<guid>");

        var seededIds = Enumerable
            .Range(0, 3)
            .SelectMany(index => new[]
            {
                NotificationHarness.SeededItemManagerId + index,
                NotificationHarness.SeededItemTmdbId + index,
            })
            .Append(NotificationHarness.UnresolvedManagerId)
            .Append(NotificationHarness.UnresolvedTmdbId)
            .Select(id => id.ToString(System.Globalization.CultureInfo.InvariantCulture));

        foreach (var forbidden in new[]
                     {
                         "Distinctive Title", "Distinctive Unresolved Title", "Distinctive Person Name", "Distinctive Skip Detail",
                     }
                     .Concat(seededIds))
            Assert.DoesNotContain(forbidden, composed, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DeliveryRecords_HoldNoTokenChatIdUrlOrResponseText()
    {
        // The real PR 1 clients, answered by a handler that echoes a Telegram error body.
        var harness = new NotificationHarness { WebhookConfigured = true };
        var services = new ServiceCollection();

        var requests = 0;
        services.ConfigureHttpClientDefaults(builder =>
            builder.AddHttpMessageHandler(() => new CannedHandler(() => Interlocked.Increment(ref requests))));
        services.AddNotificationClients(harness.Configuration());

        var provider = services.BuildServiceProvider();
        harness.Telegram = provider.GetRequiredService<ITelegramNotificationClient>();
        harness.Webhook = provider.GetRequiredService<IWebhookNotificationClient>();

        harness.SeedRun(AutomationMode.Execute,
            AutomationRunStatus.Completed,
            AutomationStopReason.TargetReached,
            outcomes: [AutomationItemOutcome.Deleted]);

        await harness
            .CreateDispatcher()
            .RunTickAsync(CancellationToken.None);

        Assert.Equal(2, requests);

        Assert.All(harness.Store.Sends, send =>
        {
            Assert.Equal(NotificationSendStatus.Failed, send.Status);
            Assert.Equal(NotificationFailureCategory.Rejected, send.FailureCategory);
            Assert.Equal(400, send.HttpStatus);
        });

        var records = JsonSerializer.Serialize(harness.Store.Sends) + JsonSerializer.Serialize(harness.Store.Events);

        foreach (var forbidden in new[]
                 {
                     NotificationHarness.DistinctiveToken, "CLEANARR-TEST-TOKEN",
                     NotificationHarness.DistinctiveChatId.ToString(System.Globalization.CultureInfo.InvariantCulture),
                     "receiver.home.example", "CLEANARR-HOOK-PATH", "CLEANARR-HOOK-QUERY", "CLEANARR-HOOK-HEADER",
                     "CLEANARR-RESPONSE-DESCRIPTION",
                 })
            Assert.DoesNotContain(forbidden, records, StringComparison.Ordinal);
    }

    /// <summary>A GUID in its dashed or 32-digit form.</summary>
    private static readonly Regex GuidShaped = new(
        "[0-9a-fA-F]{8}-?[0-9a-fA-F]{4}-?[0-9a-fA-F]{4}-?[0-9a-fA-F]{4}-?[0-9a-fA-F]{12}",
        RegexOptions.CultureInvariant);

    private static string Snapshot<T>(IEnumerable<T> rows) =>
        JsonSerializer.Serialize(rows);

    private static bool IsNotificationType(Type type) =>
        type.Namespace is { } name &&
        NotificationNamespaces.Any(prefix => name == prefix || name.StartsWith(prefix + ".", StringComparison.Ordinal));

    private static IEnumerable<Type> Flatten(Type type)
    {
        yield return type;

        if (type.HasElementType && type.GetElementType() is { } element)
            foreach (var inner in Flatten(element))
                yield return inner;

        if (type.IsGenericType)
            foreach (var argument in type.GetGenericArguments())
            foreach (var inner in Flatten(argument))
                yield return inner;
    }

    /// <summary>Answers every request with a Telegram-shaped 400 whose description is distinctive text.</summary>
    private sealed class CannedHandler(Action onRequest) : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            onRequest();

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)
            {
                RequestMessage = request,
                Content = new StringContent(
                    """{"ok":false,"error_code":400,"description":"CLEANARR-RESPONSE-DESCRIPTION","parameters":{"migrate_to_chat_id":-1001}}""",
                    Encoding.UTF8,
                    "application/json"),
            });
        }
    }
}
