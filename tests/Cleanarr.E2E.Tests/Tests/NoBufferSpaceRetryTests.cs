using Cleanarr.E2E.Tests.Infrastructure;
using Microsoft.Playwright;

namespace Cleanarr.E2E.Tests.Tests;

public sealed class NoBufferSpaceRetryTests
{
    [Theory]
    [InlineData("net::ERR_NO_BUFFER_SPACE at http://127.0.0.1:63932/status", true)]
    [InlineData("net::ERR_CONNECTION_REFUSED at http://127.0.0.1:63932/status", false)]
    [InlineData("net::ERR_ABORTED at http://127.0.0.1:63932/status", false)]
    [InlineData("Timeout 90000ms exceeded.", false)]
    [InlineData("err_no_buffer_space", false)]
    public void ShouldRetry_MatchesOnlyNoBufferSpaceInTheLoadException(string message, bool expected) =>
        Assert.Equal(expected, NoBufferSpaceRetry.ShouldRetry(false, new PlaywrightException(message)));

    [Fact]
    public void ShouldRetry_FollowsTheRecorderWhenTheLoadDidNotThrow()
    {
        Assert.True(NoBufferSpaceRetry.ShouldRetry(true, null));
        Assert.False(NoBufferSpaceRetry.ShouldRetry(false, null));
    }

    [Theory]
    [InlineData("WebSocket connection to 'ws://127.0.0.1:64757/_blazor?id=x' failed: net::ERR_NO_BUFFER_SPACE", true)]
    [InlineData("Failed to load resource: net::ERR_NO_BUFFER_SPACE", true)]
    [InlineData("Failed to load resource: net::ERR_CONNECTION_RESET", false)]
    [InlineData("Error: Failed to start the transport 'WebSockets'", false)]
    [InlineData(null, false)]
    public void IsNoBufferSpace_MatchesTheErrorCodeOnly(string? text, bool expected) =>
        Assert.Equal(expected, DiagnosticsRecorder.IsNoBufferSpace(text));

    [Fact]
    public async Task LoadAsync_DoesNotRetryALoadWithoutTheError()
    {
        var harness = new Harness(_ => false);

        var result = await harness.LoadAsync();

        Assert.False(result.Retried);
        Assert.Null(result.Failure);
        Assert.Equal(1, result.Session.Number);
        Assert.Equal(1, harness.Started);
        Assert.Empty(harness.Discarded);
    }

    [Fact]
    public async Task LoadAsync_DoesNotRetryAnotherError()
    {
        var refused = new PlaywrightException("net::ERR_CONNECTION_REFUSED at http://127.0.0.1:1/status");
        var harness = new Harness(_ => false, _ => refused);

        var result = await harness.LoadAsync();

        Assert.False(result.Retried);
        Assert.Same(refused, result.Failure);
        Assert.Equal(1, harness.Started);
        Assert.Empty(harness.Discarded);
    }

    [Fact]
    public async Task LoadAsync_RetriesOnceInAFreshSessionAndDiscardsTheFirst()
    {
        var noBufferSpace = new PlaywrightException("net::ERR_NO_BUFFER_SPACE at http://127.0.0.1:1/status");

        var harness = new Harness(session => session.Number == 1,
            session => session.Number == 1
                ? noBufferSpace
                : null);

        var result = await harness.LoadAsync();

        Assert.True(result.Retried);
        Assert.Null(result.Failure);
        Assert.Equal(2, result.Session.Number);
        Assert.Equal(2, harness.Started);

        var (discarded, exception) = Assert.Single(harness.Discarded);
        Assert.Equal(1, discarded.Number);
        Assert.Same(noBufferSpace, exception);
    }

    [Fact]
    public async Task LoadAsync_RetriesALoadThatOnlyLoggedTheError()
    {
        // An asset or WebSocket failure does not make the load throw, but the recorder saw it.
        var harness = new Harness(session => session.Number == 1);

        var result = await harness.LoadAsync();

        Assert.True(result.Retried);
        Assert.Null(result.Failure);
        Assert.Equal(2, result.Session.Number);
        Assert.Null(Assert.Single(harness.Discarded).Exception);
    }

    [Fact]
    public async Task LoadAsync_GivesTheRetryNoSecondRetry()
    {
        var harness = new Harness(_ => true,
            session => new PlaywrightException($"net::ERR_NO_BUFFER_SPACE in attempt {session.Number}"));

        var result = await harness.LoadAsync();

        Assert.True(result.Retried);
        Assert.Equal(2, result.Session.Number);
        Assert.Equal("net::ERR_NO_BUFFER_SPACE in attempt 2", result.Failure?.Message);
        Assert.Equal(2, harness.Started);
        Assert.Single(harness.Discarded);
    }

    [Fact]
    public void Describe_NamesTheTestTheExceptionTheSnapshotAndTheArtifacts()
    {
        var outcome = new SessionOutcome(true,
            "Unexpected request failure: [request-failed] GET http://127.0.0.1:1/app.css -> net::ERR_NO_BUFFER_SPACE" +
            Environment.NewLine +
            "Socket pressure snapshot: tcp: TimeWait=3;" +
            Environment.NewLine,
            "artifacts/attempt");

        var entry = NoBufferSpaceRetry.Describe("Route_Renders",
            "/status",
            outcome,
            new PlaywrightException("net::ERR_NO_BUFFER_SPACE at http://127.0.0.1:1/status\nCall log:\n - navigating"));

        Assert.Contains("Retried the page load of Route_Renders (/status) once after net::ERR_NO_BUFFER_SPACE.", entry);
        Assert.Contains("Load exception: PlaywrightException: net::ERR_NO_BUFFER_SPACE at http://127.0.0.1:1/status",
            entry);
        Assert.DoesNotContain("Call log", entry);
        Assert.Contains("Socket pressure snapshot: tcp: TimeWait=3;", entry);
        Assert.Contains("Artifacts: artifacts/attempt", entry);
    }

    private sealed record FakeSession(int Number);

    private sealed class Harness(
        Func<FakeSession, bool> sawNoBufferSpace,
        Func<FakeSession, Exception?>? loadFailure = null)
    {
        public int Started { get; private set; }

        public List<(FakeSession Session, Exception? Exception)> Discarded { get; } = [];

        public Task<LoadResult<FakeSession>> LoadAsync() =>
            NoBufferSpaceRetry.LoadAsync(() => Task.FromResult(new FakeSession(++Started)),
                session => loadFailure?.Invoke(session) is { } failure
                    ? Task.FromException(failure)
                    : Task.CompletedTask,
                (session, exception) => NoBufferSpaceRetry.ShouldRetry(sawNoBufferSpace(session), exception),
                (session, exception) =>
                {
                    Discarded.Add((session, exception));

                    return Task.CompletedTask;
                });
    }
}
