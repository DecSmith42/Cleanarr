using System.Globalization;
using Cleanarr.Application.Requests;

namespace Cleanarr.Application.Tests.Requests;

public sealed class SeerrRequestDescriptionTests
{
    private static readonly DateTimeOffset Latest = new(2026, 3, 4, 5, 6, 7, TimeSpan.Zero);

    private static string Format(DateTimeOffset value) => value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static SeerrRequestDisplay Entry(string? name, int? id) =>
        new(SeerrRequestLibrary.Movies, 1, Latest, 2, name, id);

    [Fact]
    public void Describe_NullCount_SaysHistoryUnavailable() =>
        Assert.Equal(SeerrRequestDescription.Unavailable,
            SeerrRequestDescription.Describe(null, null, Entry("Synthetic Requester A", 7), Format));

    [Fact]
    public void Describe_PositiveCountWithoutDate_SaysHistoryUnavailable() =>
        Assert.Equal(SeerrRequestDescription.Unavailable, SeerrRequestDescription.Describe(2, null, null, Format));

    [Fact]
    public void Describe_ZeroCount_SaysNoRequests() =>
        Assert.Equal(SeerrRequestDescription.NoRequests, SeerrRequestDescription.Describe(0, null, null, Format));

    [Fact]
    public void Describe_NamedRequester_ShowsDateNameAndCount() =>
        Assert.Equal("Last requested 2026-03-04 by Synthetic Requester A; 2 requests.",
            SeerrRequestDescription.Describe(2, Latest, Entry("Synthetic Requester A", 7), Format));

    [Fact]
    public void Describe_OneRequest_UsesSingular() =>
        Assert.Equal("Last requested 2026-03-04 by Synthetic Requester A; 1 request.",
            SeerrRequestDescription.Describe(1, Latest, Entry("Synthetic Requester A", 7), Format));

    [Theory]
    [InlineData(null)]
    [InlineData("  ")]
    [InlineData("someone@requester.example")]
    public void Describe_UnusableName_FallsBackToSeerrUserId(string? name) =>
        Assert.Equal("Last requested 2026-03-04 by Seerr user #7; 2 requests.",
            SeerrRequestDescription.Describe(2, Latest, Entry(name, 7), Format));

    [Fact]
    public void Describe_NoNameAndNoId_SaysUnknownSeerrUser() =>
        Assert.Equal("Last requested 2026-03-04 by an unknown Seerr user; 2 requests.",
            SeerrRequestDescription.Describe(2, Latest, Entry(null, null), Format));

    [Fact]
    public void Describe_NoDirectoryEntry_SaysRequesterShownAfterNextRun() =>
        Assert.Equal("Last requested 2026-03-04; 2 requests. Requester shown after the next ranking run.",
            SeerrRequestDescription.Describe(2, Latest, null, Format));
}
