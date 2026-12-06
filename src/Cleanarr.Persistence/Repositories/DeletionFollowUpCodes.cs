using Cleanarr.Application.Deletion;

namespace Cleanarr.Persistence.Repositories;

/// <summary>
///     Maps deletion follow-up rows to and from their stored codes. The codes are fixed here, independent of enum
///     ordinals, and none is zero, so a default or garbled column never reads back as a real value. Reading claims the
///     least: an unreadable state reads as <see cref="SeerrClearState.Unknown" />, and so does a Skipped row whose reason
///     cannot be read; an unreadable failure category reads as <see cref="SeerrClearFailureCategory.Unexpected" />.
/// </summary>
internal static class DeletionFollowUpCodes
{
    public const int ClearSeerrMediaRecord = 1;

    public static int Kind(DeletionFollowUpKind kind) =>
        kind switch
        {
            DeletionFollowUpKind.ClearSeerrMediaRecord => ClearSeerrMediaRecord,
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown follow-up kind."),
        };

    public static int State(SeerrClearState state) =>
        state switch
        {
            SeerrClearState.Planned => 1,
            SeerrClearState.Sent => 2,
            SeerrClearState.Cleared => 3,
            SeerrClearState.Skipped => 4,
            SeerrClearState.Failed => 5,
            SeerrClearState.Unknown => 6,
            _ => throw new ArgumentOutOfRangeException(nameof(state), state, "Unknown follow-up state."),
        };

    public static int? Reason(SeerrClearSkipReason? reason) =>
        reason switch
        {
            null => null,
            SeerrClearSkipReason.NothingToClear => 1,
            SeerrClearSkipReason.Ambiguous => 2,
            SeerrClearSkipReason.RequestedSinceRanking => 3,
            SeerrClearSkipReason.Shared4k => 4,
            _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, "Unknown skip reason."),
        };

    public static int? Category(SeerrClearFailureCategory? category) =>
        category switch
        {
            null => null,
            SeerrClearFailureCategory.PermissionDenied => 1,
            SeerrClearFailureCategory.ServiceUnavailable => 2,
            SeerrClearFailureCategory.Timeout => 3,
            SeerrClearFailureCategory.InvalidResponse => 4,
            SeerrClearFailureCategory.NotConfigured => 5,
            SeerrClearFailureCategory.Cancelled => 6,
            SeerrClearFailureCategory.Unexpected => 7,
            _ => throw new ArgumentOutOfRangeException(nameof(category), category, "Unknown failure category."),
        };

    public static SeerrClearSummary ToSummary(DeletionAuditFollowUpEntity entity)
    {
        ArgumentNullException.ThrowIfNull(entity);

        var state = ReadState(entity.State);
        var reason = ReadReason(entity.Reason);

        // A Skipped row must say why; one that cannot is read as unknown rather than as a reasoned skip.
        if (state == SeerrClearState.Skipped && reason is null)
            state = SeerrClearState.Unknown;

        return new()
        {
            State = state,
            Reason = state == SeerrClearState.Skipped
                ? reason
                : null,
            FailureCategory = entity.FailureCategory is null
                ? null
                : ReadCategory(entity.FailureCategory.Value),
            SeerrMediaId = entity.SeerrMediaId,
            PolicyVersion = entity.PolicyVersion,
            PlannedUtc = entity.PlannedUtc,
            SentUtc = entity.SentUtc,
            CompletedUtc = entity.CompletedUtc,
        };
    }

    private static SeerrClearState ReadState(int code) =>
        code switch
        {
            1 => SeerrClearState.Planned,
            2 => SeerrClearState.Sent,
            3 => SeerrClearState.Cleared,
            4 => SeerrClearState.Skipped,
            5 => SeerrClearState.Failed,
            6 => SeerrClearState.Unknown,
            _ => SeerrClearState.Unknown,
        };

    private static SeerrClearSkipReason? ReadReason(int? code) =>
        code switch
        {
            1 => SeerrClearSkipReason.NothingToClear,
            2 => SeerrClearSkipReason.Ambiguous,
            3 => SeerrClearSkipReason.RequestedSinceRanking,
            4 => SeerrClearSkipReason.Shared4k,
            _ => null,
        };

    private static SeerrClearFailureCategory ReadCategory(int code) =>
        code switch
        {
            1 => SeerrClearFailureCategory.PermissionDenied,
            2 => SeerrClearFailureCategory.ServiceUnavailable,
            3 => SeerrClearFailureCategory.Timeout,
            4 => SeerrClearFailureCategory.InvalidResponse,
            5 => SeerrClearFailureCategory.NotConfigured,
            6 => SeerrClearFailureCategory.Cancelled,
            7 => SeerrClearFailureCategory.Unexpected,
            _ => SeerrClearFailureCategory.Unexpected,
        };
}
