using Cleanarr.Application.Deletion;

namespace Cleanarr.Application.Tests.Deletion;

public sealed class DeletionAuditContextTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(DeletionTrigger.SingleRow)]
    [InlineData(DeletionTrigger.Bulk)]
    public void PublicConstructor_ManualTrigger_HasNoAutomationFields(DeletionTrigger trigger)
    {
        var context = new DeletionAuditContext(DeletionMediaKind.Movie, 42, trigger);

        Assert.Equal(trigger, context.Trigger);
        Assert.Null(context.AutomationRunId);
        Assert.Null(context.AutomationPolicyVersion);

        var entry = context.ToEntry(Guid.NewGuid(), Now, DeletionAuditOutcome.Pending);
        Assert.Equal(trigger, entry.Trigger);
        Assert.Null(entry.AutomationRunId);
        Assert.Null(entry.AutomationPolicyVersion);
    }

    [Fact]
    public void PublicConstructor_AutomatedTrigger_Throws() =>
        Assert.Throws<ArgumentException>(() =>
            new DeletionAuditContext(DeletionMediaKind.Movie, 42, DeletionTrigger.Automated));

    [Fact]
    public void PublicConstructor_UndefinedTrigger_Throws() =>
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new DeletionAuditContext(DeletionMediaKind.Movie, 42, (DeletionTrigger)99));

    [Fact]
    public void AutomatedConstructor_SetsTheTriggerAndBothFieldsAndToEntryCarriesThem()
    {
        var runId = Guid.NewGuid();
        var auditId = Guid.NewGuid();

        var context = new DeletionAuditContext(DeletionMediaKind.Series, 7, runId, 3)
        {
            TvdbId = 101,
            TmdbId = 201,
            Title = "Synthetic Series",
            RevalidationPolicyVersion = 4,
        };

        Assert.Equal(DeletionTrigger.Automated, context.Trigger);
        Assert.Equal(runId, context.AutomationRunId);
        Assert.Equal(3, context.AutomationPolicyVersion);

        var entry = context.ToEntry(auditId, Now, DeletionAuditOutcome.Pending);

        Assert.Equivalent(new DeletionAuditEntry
            {
                Id = auditId,
                MediaKind = DeletionMediaKind.Series,
                ManagerId = 7,
                TvdbId = 101,
                TmdbId = 201,
                Title = "Synthetic Series",
                Trigger = DeletionTrigger.Automated,
                AttemptedUtc = Now,
                RevalidationPolicyVersion = 4,
                AutomationRunId = runId,
                AutomationPolicyVersion = 3,
                Outcome = DeletionAuditOutcome.Pending,
            },
            entry,
            strict: true);
    }

    [Fact]
    public void AutomatedConstructor_EmptyRunId_Throws() =>
        Assert.Throws<ArgumentException>(() => new DeletionAuditContext(DeletionMediaKind.Movie, 42, Guid.Empty, 1));

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void AutomatedConstructor_NonPositivePolicyVersion_Throws(int version) =>
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new DeletionAuditContext(DeletionMediaKind.Movie, 42, Guid.NewGuid(), version));
}
