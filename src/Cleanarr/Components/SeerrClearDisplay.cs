using Cleanarr.Application.Deletion;

namespace Cleanarr.Components;

/// <summary>
///     The "Seerr record" line <c>/deletions</c> shows for an attempt that has a Seerr clear follow-up (design 09 section
///     10). Every state has one fixed text here. None of it names media, a requester or a request, and none of it offers a
///     retry: a clear is sent at most once.
/// </summary>
public static class SeerrClearDisplay
{
    /// <summary>The line's text, or null when the attempt has no clear.</summary>
    public static string? Describe(SeerrClearSummary? clear) =>
        clear is null
            ? null
            : clear.State switch
            {
                SeerrClearState.Cleared => "Cleared",
                SeerrClearState.Skipped when clear.Reason == SeerrClearSkipReason.NothingToClear => "Nothing to clear",
                SeerrClearState.Skipped => $"Skipped: {SkipReason(clear.Reason)}",

                // The write-ahead was saved and the step stopped before the send was recorded: nothing was sent.
                SeerrClearState.Planned => "Not sent",
                SeerrClearState.Failed => $"Failed: check Seerr ({FailureCategory(clear.FailureCategory)})",

                // Sent with no recorded result, or a result that cannot be read: Seerr may or may not have removed it.
                _ => "Unknown: check Seerr",
            };

    public static string SkipReason(SeerrClearSkipReason? reason) =>
        reason switch
        {
            SeerrClearSkipReason.NothingToClear => "no request references the item",
            SeerrClearSkipReason.Ambiguous =>
                "the item's requests are on more than one record, or a request could belong to another series",
            SeerrClearSkipReason.RequestedSinceRanking => "it was requested after the ranking the deletion acted on",
            SeerrClearSkipReason.Shared4k => "the record also holds 4K data",
            _ => "reason unknown",
        };

    public static string FailureCategory(SeerrClearFailureCategory? category) =>
        category switch
        {
            SeerrClearFailureCategory.PermissionDenied => "the API key lacks the Manage Requests permission",
            SeerrClearFailureCategory.ServiceUnavailable => "Seerr was unavailable",
            SeerrClearFailureCategory.Timeout => "timed out",
            SeerrClearFailureCategory.InvalidResponse => "unexpected answer",
            SeerrClearFailureCategory.NotConfigured => "Seerr is not configured",
            SeerrClearFailureCategory.Cancelled => "cancelled before anything was sent",
            SeerrClearFailureCategory.Unexpected => "unexpected error",
            _ => "unknown error",
        };
}
