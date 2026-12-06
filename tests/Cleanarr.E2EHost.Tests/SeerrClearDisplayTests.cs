using Cleanarr.Application.Deletion;
using Cleanarr.Components;

namespace Cleanarr.E2EHost.Tests;

/// <summary>Design 09 section 10: the fixed "Seerr record" texts on <c>/deletions</c>.</summary>
public sealed class SeerrClearDisplayTests
{
    [Fact]
    public void NoClear_ShowsNoLine() =>
        Assert.Null(SeerrClearDisplay.Describe(null));

    [Fact]
    public void EachState_HasItsFixedText()
    {
        Assert.Equal("Cleared", SeerrClearDisplay.Describe(Summary(SeerrClearState.Cleared)));

        Assert.Equal("Nothing to clear",
            SeerrClearDisplay.Describe(Summary(SeerrClearState.Skipped, SeerrClearSkipReason.NothingToClear)));

        Assert.Equal("Skipped: the record also holds 4K data",
            SeerrClearDisplay.Describe(Summary(SeerrClearState.Skipped, SeerrClearSkipReason.Shared4k)));

        Assert.Equal("Skipped: it was requested after the ranking the deletion acted on",
            SeerrClearDisplay.Describe(Summary(SeerrClearState.Skipped, SeerrClearSkipReason.RequestedSinceRanking)));

        Assert.StartsWith("Skipped: the item's requests are on more than one record",
            SeerrClearDisplay.Describe(Summary(SeerrClearState.Skipped, SeerrClearSkipReason.Ambiguous)),
            StringComparison.Ordinal);

        // A row left Planned was never sent; a row left Sent has an unknown result.
        Assert.Equal("Not sent", SeerrClearDisplay.Describe(Summary(SeerrClearState.Planned)));
        Assert.Equal("Unknown: check Seerr", SeerrClearDisplay.Describe(Summary(SeerrClearState.Sent)));

        Assert.Equal("Unknown: check Seerr",
            SeerrClearDisplay.Describe(Summary(SeerrClearState.Unknown, category: SeerrClearFailureCategory.Timeout)));

        Assert.Equal("Failed: check Seerr (the API key lacks the Manage Requests permission)",
            SeerrClearDisplay.Describe(Summary(SeerrClearState.Failed,
                category: SeerrClearFailureCategory.PermissionDenied)));
    }

    [Fact]
    public void EveryDefinedValue_HasItsOwnText()
    {
        foreach (var state in Enum.GetValues<SeerrClearState>())
            Assert.False(string.IsNullOrWhiteSpace(SeerrClearDisplay.Describe(Summary(state))));

        var reasons = Enum
            .GetValues<SeerrClearSkipReason>()
            .Select(reason => SeerrClearDisplay.SkipReason(reason))
            .ToList();

        Assert.Equal(reasons.Count, reasons.Distinct().Count());
        Assert.DoesNotContain(SeerrClearDisplay.SkipReason(null), reasons);

        var categories = Enum
            .GetValues<SeerrClearFailureCategory>()
            .Select(category => SeerrClearDisplay.FailureCategory(category))
            .ToList();

        Assert.Equal(categories.Count, categories.Distinct().Count());
        Assert.DoesNotContain(SeerrClearDisplay.FailureCategory(null), categories);
    }

    private static SeerrClearSummary Summary(
        SeerrClearState state,
        SeerrClearSkipReason? reason = null,
        SeerrClearFailureCategory? category = null) =>
        new()
        {
            State = state,
            Reason = reason,
            FailureCategory = category,
            PolicyVersion = 2,
            PlannedUtc = DateTimeOffset.UnixEpoch,
        };
}
