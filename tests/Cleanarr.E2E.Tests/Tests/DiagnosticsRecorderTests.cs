using Cleanarr.E2E.Tests.Infrastructure;

namespace Cleanarr.E2E.Tests.Tests;

public sealed class DiagnosticsRecorderTests
{
    [Theory]
    [InlineData("request-failed", "http://127.0.0.1:50861/favicon.png", "net::ERR_ABORTED", true)]
    [InlineData("request-failed", "http://127.0.0.1:50861/favicon.png?v=1", "net::ERR_ABORTED", true)]
    [InlineData("request-failed", "http://127.0.0.1:50861/favicon.png", "net::ERR_CONNECTION_REFUSED", false)]
    [InlineData("request-failed", "http://127.0.0.1:50861/Cleanarr.styles.css", "net::ERR_ABORTED", false)]
    [InlineData("request-failed", "http://127.0.0.1:50861/status/favicon.png", "net::ERR_ABORTED", false)]
    [InlineData("error-status", "http://127.0.0.1:50861/favicon.png", "net::ERR_ABORTED", false)]
    public void IsAbortedFaviconRequest_OnlyMatchesTheCancelledFaviconFetch(
        string kind,
        string url,
        string detail,
        bool expected) =>
        Assert.Equal(expected, DiagnosticsRecorder.IsAbortedFaviconRequest(new(kind, "GET", url, detail)));
}
