using Cleanarr.Application.Deletion;

namespace Cleanarr.Application.Tests.Deletion;

/// <summary>Every row of design 06 section 12.3, through the one statement of the rule.</summary>
public sealed class DeletionStepOutcomesTests
{
    private const DeletionStepState P = DeletionStepState.Planned;
    private const DeletionStepState S = DeletionStepState.Sent;
    private const DeletionStepState Ok = DeletionStepState.Succeeded;
    private const DeletionStepState Gone = DeletionStepState.AlreadyAbsent;
    private const DeletionStepState F = DeletionStepState.Failed;
    private const DeletionStepState U = DeletionStepState.Unknown;
    private const DeletionStepState N = DeletionStepState.NotAttempted;

    private static readonly DateTimeOffset Now = new(2026, 10, 1, 9, 0, 0, TimeSpan.Zero);

    public static TheoryData<DeletionStepState?, DeletionStepState[], DeletionFailureCategory?, int?, DeletionAuditOutcome>
        Rows =>
        new()
        {
            // Refused: a recheck or cap stop before any file step was sent, even after a succeeded unmonitor step.
            { Ok, [N, N], DeletionFailureCategory.ConditionsChanged, null, DeletionAuditOutcome.Refused },
            { null, [N, N], DeletionFailureCategory.TimeLimitReached, null, DeletionAuditOutcome.Refused },
            { Ok, [P, N], DeletionFailureCategory.TimeLimitReached, null, DeletionAuditOutcome.Refused },

            // The same stops after a file was deleted follow the later rows.
            { Ok, [Ok, N], DeletionFailureCategory.ConditionsChanged, null, DeletionAuditOutcome.Incomplete },
            { null, [Gone, N], DeletionFailureCategory.ConditionsChanged, null, DeletionAuditOutcome.Failed },
            { null, [Ok, N], DeletionFailureCategory.TimeLimitReached, null, DeletionAuditOutcome.Incomplete },

            // A recheck that failed on a read is not a refusal.
            { Ok, [N, N], DeletionFailureCategory.ServiceUnavailable, null, DeletionAuditOutcome.Failed },

            // Deleted: every file gone, the unmonitor step succeeded, and the post-check agrees or is unavailable.
            { Ok, [Ok, Ok], null, 0, DeletionAuditOutcome.Deleted },
            { null, [Ok, Gone], null, 0, DeletionAuditOutcome.Deleted },
            { null, [Gone, Gone], null, null, DeletionAuditOutcome.Deleted },
            { Ok, [Ok, Ok], null, null, DeletionAuditOutcome.Deleted },

            // Incomplete: a file deleted, unknown, or left Sent, and not every condition for Deleted.
            { null, [Ok, Ok], null, 1, DeletionAuditOutcome.Incomplete },
            { null, [Ok, F, N], DeletionFailureCategory.ServiceUnavailable, null, DeletionAuditOutcome.Incomplete },
            { null, [U, N], DeletionFailureCategory.Timeout, null, DeletionAuditOutcome.Incomplete },
            { Ok, [S, N], DeletionFailureCategory.AuditUnavailable, null, DeletionAuditOutcome.Incomplete },
            { null, [Ok, S], DeletionFailureCategory.AuditUnavailable, null, DeletionAuditOutcome.Incomplete },

            // Failed: no file deleted, unknown, or Sent.
            { F, [N, N], DeletionFailureCategory.ServiceUnavailable, null, DeletionAuditOutcome.Failed },
            { U, [N, N], DeletionFailureCategory.Timeout, null, DeletionAuditOutcome.Failed },
            { S, [N, N], DeletionFailureCategory.AuditUnavailable, null, DeletionAuditOutcome.Failed },
            { null, [F, N], DeletionFailureCategory.ServiceUnavailable, null, DeletionAuditOutcome.Failed },
            { Ok, [Gone, F], DeletionFailureCategory.ServiceUnavailable, null, DeletionAuditOutcome.Failed },
            { null, [Gone], null, 1, DeletionAuditOutcome.Failed },
            { Ok, [N, N], DeletionFailureCategory.Cancelled, null, DeletionAuditOutcome.Failed },
            { Ok, [N, N], DeletionFailureCategory.AuditUnavailable, null, DeletionAuditOutcome.Failed },
        };

    [Theory]
    [MemberData(nameof(Rows))]
    public void Decide_FollowsTheOutcomeRulesInOrder(
        DeletionStepState? monitor,
        DeletionStepState[] files,
        DeletionFailureCategory? stop,
        int? remaining,
        DeletionAuditOutcome expected)
    {
        var steps = new List<DeletionAuditStep>();

        if (monitor is { } monitorState)
            steps.Add(Step(steps.Count, DeletionStepKind.UnmonitorEpisodes, monitorState));

        foreach (var file in files)
            steps.Add(Step(steps.Count, DeletionStepKind.DeleteEpisodeFile, file));

        var postCheck = remaining is { } count
            ? new DeletionPostCheck(count, 0)
            : null;

        Assert.Equal(expected, DeletionStepOutcomes.Decide(steps, stop, postCheck));
    }

    [Fact]
    public void Decide_WithNoFileSteps_IsNeverDeleted() =>
        Assert.Equal(DeletionAuditOutcome.Failed,
            DeletionStepOutcomes.Decide([Step(0, DeletionStepKind.UnmonitorEpisodes, Ok)], null, null));

    private static DeletionAuditStep Step(int position, DeletionStepKind kind, DeletionStepState state) =>
        new()
        {
            Position = position,
            Kind = kind,
            EpisodeFileId = kind == DeletionStepKind.DeleteEpisodeFile
                ? 7000 + position
                : null,
            State = state,
            UpdatedUtc = Now,
        };
}
