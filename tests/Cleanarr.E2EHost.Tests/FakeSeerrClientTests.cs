using Cleanarr.E2EHost.Fakes;
using Cleanarr.E2EHost.Scenarios;
using Cleanarr.Seerr;
using Cleanarr.Seerr.Models;

namespace Cleanarr.E2EHost.Tests;

/// <summary>The fake's media record DELETE and its fault injection (design 09 PR 3).</summary>
public sealed class FakeSeerrClientTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task ADelete_IsRecorded_AndRemovesThatRecordsRequestsOnly()
    {
        var seerr = Fake();

        Assert.Equal(SeerrMediaRecordDeleteResult.Deleted, await seerr.DeleteMediaRecordAsync(77));

        // Seerr answers 204 for a record that is already gone, too.
        Assert.Equal(SeerrMediaRecordDeleteResult.Deleted, await seerr.DeleteMediaRecordAsync(77));

        Assert.Equal([77, 77], seerr.MediaDeletes);
        Assert.Equal([3], (await seerr.GetRequestHistoryAsync(null)).Requests.Select(request => request.RequestId));
    }

    [Theory]
    [InlineData(FakeSeerrMediaDeleteFault.Fail, HttpStatusCode.InternalServerError)]
    [InlineData(FakeSeerrMediaDeleteFault.Forbidden, HttpStatusCode.Forbidden)]
    public async Task AStatusFault_KeepsItsStatus_AndRemovesNothing(FakeSeerrMediaDeleteFault fault, HttpStatusCode status)
    {
        var seerr = Fake();
        seerr.SetMediaDeleteFault(fault);

        var exception = await Assert.ThrowsAsync<HttpRequestException>(() => seerr.DeleteMediaRecordAsync(77));

        Assert.Equal(status, exception.StatusCode);
        Assert.Equal([77], seerr.MediaDeletes);
        Assert.Equal(3, (await seerr.GetRequestHistoryAsync(null)).Requests.Count);
    }

    [Fact]
    public async Task ATimeout_HasNoStatusAndAnInnerTimeout_AndClearingTheFaultRestoresDeletes()
    {
        var seerr = Fake();
        seerr.SetMediaDeleteFault(FakeSeerrMediaDeleteFault.TimeOut);

        var exception = await Assert.ThrowsAsync<HttpRequestException>(() => seerr.DeleteMediaRecordAsync(77));

        Assert.Null(exception.StatusCode);
        Assert.IsType<TimeoutException>(exception.InnerException);

        seerr.SetMediaDeleteFault(FakeSeerrMediaDeleteFault.None);

        Assert.Equal(SeerrMediaRecordDeleteResult.Deleted, await seerr.DeleteMediaRecordAsync(77));
        Assert.Equal([77, 77], seerr.MediaDeletes);
    }

    [Fact]
    public async Task AnUnconfiguredFake_ThrowsAndRecordsNothing()
    {
        var seerr = Fake();
        seerr.SetConfigured(false);

        var task = seerr.DeleteMediaRecordAsync(77);

        Assert.True(task.IsFaulted);
        await Assert.ThrowsAsync<SeerrNotConfiguredException>(() => task);
        Assert.Empty(seerr.MediaDeletes);
    }

    [Fact]
    public async Task ANonPositiveId_IsAFaultedTask_AndRecordsNothing()
    {
        var seerr = Fake();

        var task = seerr.DeleteMediaRecordAsync(0);

        Assert.True(task.IsFaulted);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => task);
        Assert.Empty(seerr.MediaDeletes);
    }

    [Fact]
    public async Task ACancelledToken_IsACancelledTask_AndRecordsOrRemovesNothing()
    {
        var seerr = Fake();

        var task = seerr.DeleteMediaRecordAsync(77, new(canceled: true));

        Assert.True(task.IsCanceled);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        Assert.Empty(seerr.MediaDeletes);
        Assert.Equal([1, 2, 3],
            (await seerr.GetRequestHistoryAsync(null)).Requests.Select(request => request.RequestId).Order());
    }

    private static FakeSeerrClient Fake() =>
        new(Now,
            SyntheticServices.HealthySeerrStatus(),
            requests: [Request(1, 77), Request(2, 77), Request(3, 78)]);

    private static SeerrMediaRequest Request(int requestId, int mediaId) =>
        new(requestId,
            SeerrMediaKind.Movie,
            1000 + mediaId,
            null,
            SeerrRequestState.Approved,
            false,
            false,
            Now.AddDays(-requestId),
            null,
            null)
        {
            MediaId = mediaId,
        };
}
