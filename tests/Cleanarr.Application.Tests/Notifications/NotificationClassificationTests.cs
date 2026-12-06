using System.Reflection;
using System.Text.Json;
using Cleanarr.Application.Automation;
using Cleanarr.Application.Notifications;
using Cleanarr.Domain.Automation;
using Cleanarr.Notifications;
using static Cleanarr.Application.Tests.Automation.AutomationTestData;

namespace Cleanarr.Application.Tests.Notifications;

/// <summary>Design 10 sections 5.1, 5.2 and 7: which rows are events, their kinds, and what a payload may carry.</summary>
public sealed class NotificationClassificationTests
{
    [Fact]
    public void StopReasonTable_ClassesEveryStopReason()
    {
        foreach (var reason in Enum.GetValues<AutomationStopReason>())
            Assert.True(NotificationStopReasonClasses.Table.ContainsKey(reason), $"{reason} is not classified.");
    }

    [Fact]
    public void StopReasonTable_LatchingClassMatchesTheAutomationLatchingReasons()
    {
        var latching = NotificationStopReasonClasses
            .Table
            .Where(pair => pair.Value == NotificationStopReasonClass.Latching)
            .Select(pair => pair.Key)
            .Order();

        Assert.Equal(AutomationStopRules.LatchingReasons.Order(), latching);
    }

    [Theory]
    [InlineData(AutomationStopReason.SpaceNotReclaimed, NotificationStopReasonClass.Latching)]
    [InlineData(AutomationStopReason.ConsecutiveRefusals, NotificationStopReasonClass.Attention)]
    [InlineData(AutomationStopReason.RevalidationFailed, NotificationStopReasonClass.Attention)]
    [InlineData(AutomationStopReason.MeasurementUnavailable, NotificationStopReasonClass.Attention)]
    [InlineData(AutomationStopReason.UnresolvedAttempt, NotificationStopReasonClass.Attention)]
    [InlineData(AutomationStopReason.MasterSwitchOff, NotificationStopReasonClass.Attention)]
    [InlineData(AutomationStopReason.PlanIncomplete, NotificationStopReasonClass.Attention)]
    [InlineData(AutomationStopReason.TargetReached, NotificationStopReasonClass.Normal)]
    [InlineData(AutomationStopReason.PlanExhausted, NotificationStopReasonClass.Normal)]
    [InlineData(AutomationStopReason.KillSwitch, NotificationStopReasonClass.AdminAction)]
    [InlineData(AutomationStopReason.HostStopping, NotificationStopReasonClass.AdminAction)]
    public void StopReason_HasItsDesignClass(AutomationStopReason reason, NotificationStopReasonClass expected) =>
        Assert.Equal(expected, NotificationStopReasonClasses.Classify(reason));

    [Fact]
    public void AnUnlistedStopReason_CountsAsAttention() =>
        Assert.Equal(NotificationStopReasonClass.Attention,
            NotificationStopReasonClasses.Classify((AutomationStopReason)999));

    public static TheoryData<AutomationMode, AutomationRunStatus, AutomationStopReason?, AutomationItemOutcome[],
        NotificationKind?, bool> RunCases =>
        new()
        {
            // Execute: deleted items.
            { AutomationMode.Execute, AutomationRunStatus.Completed, AutomationStopReason.TargetReached, [AutomationItemOutcome.Deleted], NotificationKind.RunDeleted, false },
            { AutomationMode.Execute, AutomationRunStatus.Stopped, AutomationStopReason.MaxItemsReached, [AutomationItemOutcome.Deleted], NotificationKind.RunDeleted, false },
            { AutomationMode.Execute, AutomationRunStatus.Stopped, AutomationStopReason.KillSwitch, [AutomationItemOutcome.Deleted], NotificationKind.RunDeleted, false },
            // Execute: nothing deleted and a normal or admin stop is no event.
            { AutomationMode.Execute, AutomationRunStatus.Completed, AutomationStopReason.PlanExhausted, [AutomationItemOutcome.Refused], null, false },
            { AutomationMode.Execute, AutomationRunStatus.Stopped, AutomationStopReason.PolicyChanged, [AutomationItemOutcome.NotAttempted], null, false },
            // Execute: attention and latching stops.
            { AutomationMode.Execute, AutomationRunStatus.Stopped, AutomationStopReason.ConsecutiveRefusals, [AutomationItemOutcome.Refused], NotificationKind.RunNeedsAttention, false },
            { AutomationMode.Execute, AutomationRunStatus.Stopped, AutomationStopReason.DeleteFailed, [AutomationItemOutcome.Deleted, AutomationItemOutcome.Failed], NotificationKind.RunNeedsAttention, true },
            { AutomationMode.Execute, AutomationRunStatus.Stopped, AutomationStopReason.SpaceNotReclaimed, [AutomationItemOutcome.Deleted], NotificationKind.RunNeedsAttention, true },
            { AutomationMode.Execute, AutomationRunStatus.Stopped, AutomationStopReason.AuditUnavailable, [], NotificationKind.RunNeedsAttention, true },
            { AutomationMode.Execute, AutomationRunStatus.Failed, null, [], NotificationKind.RunNeedsAttention, true },
            // Execute: interrupted, with deleted items, is one interrupted event.
            { AutomationMode.Execute, AutomationRunStatus.Interrupted, null, [AutomationItemOutcome.Deleted], NotificationKind.RunInterrupted, true },
            // Dry run.
            { AutomationMode.DryRun, AutomationRunStatus.Completed, AutomationStopReason.TargetProjected, [AutomationItemOutcome.WouldDelete], NotificationKind.DryRunResults, false },
            { AutomationMode.DryRun, AutomationRunStatus.Completed, AutomationStopReason.PlanExhausted, [AutomationItemOutcome.WouldRefuse], null, false },
            { AutomationMode.DryRun, AutomationRunStatus.Stopped, AutomationStopReason.ConsecutiveRefusals, [AutomationItemOutcome.WouldRefuse], NotificationKind.RunNeedsAttention, false },
            { AutomationMode.DryRun, AutomationRunStatus.Failed, null, [AutomationItemOutcome.WouldDelete], NotificationKind.RunNeedsAttention, false },
            { AutomationMode.DryRun, AutomationRunStatus.Interrupted, null, [AutomationItemOutcome.WouldDelete], NotificationKind.RunInterrupted, false },
        };

    [Theory]
    [MemberData(nameof(RunCases))]
    public void ScheduledRun_IsClassifiedByTheDesignTable(
        AutomationMode mode,
        AutomationRunStatus status,
        AutomationStopReason? reason,
        AutomationItemOutcome[] outcomes,
        NotificationKind? expected,
        bool latched)
    {
        var candidate = NotificationEventClassifier.ClassifyRun(Finished(mode, status, reason, outcomes));

        Assert.Equal(expected, candidate?.Kind);

        if (candidate is not null)
        {
            Assert.Equal(latched, candidate.Latched);
            Assert.StartsWith("run:", candidate.Key);
        }
    }

    [Fact]
    public void LatchedStopWithDeletedItems_MatchesAttentionThenDeleted()
    {
        var candidate = NotificationEventClassifier.ClassifyRun(Finished(AutomationMode.Execute,
            AutomationRunStatus.Stopped,
            AutomationStopReason.DeleteFailed,
            [AutomationItemOutcome.Deleted]))!;

        Assert.Equal([NotificationKind.RunNeedsAttention, NotificationKind.RunDeleted], candidate.MatchingKinds);
    }

    [Theory]
    [InlineData(AutomationRunStatus.Completed)]
    [InlineData(AutomationRunStatus.Failed)]
    [InlineData(AutomationRunStatus.Interrupted)]
    public void ManualDryRun_NeverNotifies(AutomationRunStatus status) =>
        Assert.Null(NotificationEventClassifier.ClassifyRun(Finished(AutomationMode.DryRun,
            status,
            null,
            [AutomationItemOutcome.WouldDelete],
            AutomationRunTrigger.ManualDryRun)));

    [Theory]
    [InlineData(AutomationRunStatus.Skipped)]
    [InlineData(AutomationRunStatus.Running)]
    public void SkippedAndRunningRuns_NeverNotify(AutomationRunStatus status) =>
        Assert.Null(NotificationEventClassifier.ClassifyRun(Finished(AutomationMode.Execute,
            status,
            null,
            [AutomationItemOutcome.Deleted])));

    [Fact]
    public void DryRunVariants_FollowTheirOwnToggles()
    {
        var attention = NotificationEventClassifier.ClassifyRun(Finished(AutomationMode.DryRun,
            AutomationRunStatus.Failed,
            null,
            []))!;

        var interrupted = NotificationEventClassifier.ClassifyRun(Finished(AutomationMode.DryRun,
            AutomationRunStatus.Interrupted,
            null,
            []))!;

        Assert.False(NotificationEventClassifier.IsEnabled(attention, NotificationSettings.Default));
        Assert.False(NotificationEventClassifier.IsEnabled(interrupted, NotificationSettings.Default));

        var on = NotificationSettings.Default with
        {
            RunNeedsAttentionDryRun = true,
            RunInterruptedDryRun = true,
            RunNeedsAttention = false,
            RunInterrupted = false,
        };

        Assert.True(NotificationEventClassifier.IsEnabled(attention, on));
        Assert.True(NotificationEventClassifier.IsEnabled(interrupted, on));
    }

    [Fact]
    public void LatchedRuns_AreEnabledWithEveryToggleOff()
    {
        var off = NotificationSettings.Default with
        {
            RunDeleted = false,
            RunNeedsAttention = false,
            RunInterrupted = false,
        };

        foreach (var (status, reason) in new (AutomationRunStatus, AutomationStopReason?)[]
                 {
                     (AutomationRunStatus.Interrupted, null),
                     (AutomationRunStatus.Failed, null),
                     (AutomationRunStatus.Stopped, AutomationStopReason.DeleteFailed),
                 })
        {
            var candidate = NotificationEventClassifier.ClassifyRun(Finished(AutomationMode.Execute, status, reason, []))!;

            Assert.True(candidate.Latched);
            Assert.True(NotificationEventClassifier.IsEnabled(candidate, off));
        }
    }

    [Fact]
    public void ARunIsSent_WhenAnyKindItMatchesIsOn()
    {
        // Stopped on refusals with a deleted item: attention first, deleted second.
        var candidate = NotificationEventClassifier.ClassifyRun(Finished(AutomationMode.Execute,
            AutomationRunStatus.Stopped,
            AutomationStopReason.ConsecutiveRefusals,
            [AutomationItemOutcome.Deleted, AutomationItemOutcome.Refused]))!;

        Assert.Equal(NotificationKind.RunNeedsAttention, candidate.Kind);

        Assert.True(NotificationEventClassifier.IsEnabled(candidate,
            NotificationSettings.Default with { RunNeedsAttention = false }));

        Assert.False(NotificationEventClassifier.IsEnabled(candidate,
            NotificationSettings.Default with { RunNeedsAttention = false, RunDeleted = false }));
    }

    [Fact]
    public void KillSwitchRow_ThatRepeatsTheStateBeforeIt_IsNoEvent()
    {
        Assert.Null(NotificationEventClassifier.ClassifyControl(new(2, true, Now, true)));
        Assert.Null(NotificationEventClassifier.ClassifyControl(new(1, false, Now, null)));

        Assert.Equal(NotificationKind.AutomationPaused,
            NotificationEventClassifier.ClassifyControl(new(1, true, Now, null))!.Kind);

        Assert.Equal(NotificationKind.AutomationResumed,
            NotificationEventClassifier.ClassifyControl(new(3, false, Now, true))!.Kind);
    }

    [Fact]
    public void DefaultSettings_MatchDesignSection51()
    {
        var defaults = NotificationSettings.Default;

        Assert.Equal(0, defaults.Version);
        Assert.True(defaults.RunDeleted);
        Assert.True(defaults.RunNeedsAttention);
        Assert.False(defaults.RunNeedsAttentionDryRun);
        Assert.True(defaults.RunInterrupted);
        Assert.False(defaults.RunInterruptedDryRun);
        Assert.True(defaults.AutomationPaused);
        Assert.True(defaults.AutomationResumed);
        Assert.True(defaults.AttemptsNeedReview);
        Assert.False(defaults.DryRunResults);
        Assert.True(defaults.TelegramEnabled);
        Assert.True(defaults.WebhookEnabled);
        Assert.False(defaults.IncludeTitles);
    }

    [Fact]
    public void NotificationMessage_HasExactlyTheAllowlistFields()
    {
        Assert.Equal(["Control", "Digest", "Kind", "Link", "Runs", "SendId", "SentUtc", "Unresolved"],
            PropertyNames(typeof(NotificationMessage)));

        Assert.Equal(
            [
                "Counts", "EndFreeBytes", "ExpectedBytes", "Kind", "Latched", "Library", "Link", "Mode", "RunId",
                "StartFreeBytes", "Status", "StopReason", "TargetFreeBytes", "Titles",
            ],
            PropertyNames(typeof(RunSummary)));

        Assert.Equal(["ChangedUtc", "Paused"], PropertyNames(typeof(ControlSummary)));

        Assert.Equal(["FailedAfterSending", "Incomplete", "Library", "OldestAge", "Pending"],
            PropertyNames(typeof(UnresolvedSummary)));

        Assert.Equal(["Count", "EarliestUtc", "Kind"], PropertyNames(typeof(DigestLine)));
    }

    public static TheoryData<bool, bool> OptIns =>
        new()
        {
            { false, false },
            { true, false },
            { false, true },
            { true, true },
        };

    [Theory]
    [MemberData(nameof(OptIns))]
    public void Titles_AreSentOnlyWithBothOptIns(bool allowTitles, bool includeTitles)
    {
        var composer = new NotificationMessageComposer(Configuration(allowTitles));
        var settings = NotificationSettings.Default with { IncludeTitles = includeTitles };
        var candidate = NotificationEventClassifier.ClassifyRun(Finished(AutomationMode.Execute,
            AutomationRunStatus.Completed,
            AutomationStopReason.TargetReached,
            [AutomationItemOutcome.Deleted]))!;

        var titles = new Dictionary<Guid, IReadOnlyList<string>>
        {
            [candidate.RunId!.Value] = ["Distinctive Title 0"],
        };

        var message = composer.Compose(Guid.NewGuid(), candidate.Kind, [candidate], settings, Now, titles);
        var text = NotificationTextFormatter.Format(message) + JsonSerializer.Serialize(message);

        Assert.Equal(allowTitles && includeTitles, text.Contains("Distinctive Title 0", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(NotificationKind.RunNeedsAttention)]
    [InlineData(NotificationKind.RunInterrupted)]
    public void Titles_AreNeverSentWithOtherRunKinds(NotificationKind kind)
    {
        var composer = new NotificationMessageComposer(Configuration(true));
        var settings = NotificationSettings.Default with { IncludeTitles = true };

        var candidate = NotificationEventClassifier.ClassifyRun(kind == NotificationKind.RunInterrupted
            ? Finished(AutomationMode.Execute, AutomationRunStatus.Interrupted, null, [AutomationItemOutcome.Deleted])
            : Finished(AutomationMode.Execute,
                AutomationRunStatus.Stopped,
                AutomationStopReason.DeleteFailed,
                [AutomationItemOutcome.Deleted]))!;

        Assert.Equal(kind, candidate.Kind);

        var titles = new Dictionary<Guid, IReadOnlyList<string>>
        {
            [candidate.RunId!.Value] = ["Distinctive Title 0"],
        };

        var message = composer.Compose(Guid.NewGuid(), kind, [candidate], settings, Now, titles);

        Assert.DoesNotContain("Distinctive Title 0", NotificationTextFormatter.Format(message), StringComparison.Ordinal);
        Assert.Null(message.Runs![0].Titles);
    }

    [Fact]
    public void Links_UseTheConfiguredBaseAndFixedRoutes()
    {
        var composer = new NotificationMessageComposer(Configuration(false));
        var candidate = NotificationEventClassifier.ClassifyRun(Finished(AutomationMode.Execute,
            AutomationRunStatus.Completed,
            AutomationStopReason.TargetReached,
            [AutomationItemOutcome.Deleted]))!;

        var message = composer.Compose(Guid.NewGuid(), candidate.Kind, [candidate], NotificationSettings.Default, Now);

        Assert.Equal("https://cleanarr.home.example/automation", message.Link!.AbsoluteUri);
        Assert.Equal($"https://cleanarr.home.example/automation/runs/{candidate.RunId:D}",
            message.Runs![0].Link!.AbsoluteUri);

        var attempt = NotificationEventClassifier.ClassifyAttempt(new(Guid.NewGuid(),
            NotificationLibrary.Movies,
            Cleanarr.Application.Deletion.DeletionAuditOutcome.Pending,
            Now.AddHours(-3)));

        var review = composer.Compose(Guid.NewGuid(), attempt.Kind, [attempt], NotificationSettings.Default, Now);

        Assert.Equal("https://cleanarr.home.example/deletions", review.Link!.AbsoluteUri);
        Assert.Equal(TimeSpan.FromHours(3), review.Unresolved![0].OldestAge);
    }

    [Fact]
    public void WithNoLinkBase_MessagesCarryNoLink()
    {
        var composer = new NotificationMessageComposer(new(null, null, TimeSpan.FromSeconds(10), null, false));
        var candidate = NotificationEventClassifier.ClassifyRun(Finished(AutomationMode.Execute,
            AutomationRunStatus.Completed,
            AutomationStopReason.TargetReached,
            [AutomationItemOutcome.Deleted]))!;

        var message = composer.Compose(Guid.NewGuid(), candidate.Kind, [candidate], NotificationSettings.Default, Now);

        Assert.Null(message.Link);
        Assert.Null(message.Runs![0].Link);
    }

    private static NotificationConfiguration Configuration(bool allowTitles) =>
        new(null, null, TimeSpan.FromSeconds(10), new("https://cleanarr.home.example/"), allowTitles);

    private static string[] PropertyNames(Type type) =>
        [
            .. type
                .GetProperties(BindingFlags.Public | BindingFlags.Instance)
                // A record's compiler-generated equality contract is not a field of the payload.
                .Where(property => property.Name != "EqualityContract")
                .Select(property => property.Name)
                .Order(StringComparer.Ordinal),
        ];

    internal static AutomationFinishedRun Finished(
        AutomationMode mode,
        AutomationRunStatus status,
        AutomationStopReason? reason,
        AutomationItemOutcome[] outcomes,
        AutomationRunTrigger trigger = AutomationRunTrigger.Scheduled) =>
        new(new()
            {
                Id = Guid.NewGuid(),
                Library = AutomationLibrary.Movies,
                Mode = mode,
                Trigger = trigger,
                Status = status,
                StopReason = reason,
                AutomationPolicyVersion = 1,
                MaxItemsPerRun = 5,
                StartedUtc = Now.AddMinutes(-20),
                CompletedUtc = status == AutomationRunStatus.Running
                    ? null
                    : Now.AddMinutes(-10),
                ItemsPlanned = outcomes.Length,
            },
            outcomes
                .GroupBy(outcome => outcome)
                .ToDictionary(group => group.Key, group => group.Count()));
}
