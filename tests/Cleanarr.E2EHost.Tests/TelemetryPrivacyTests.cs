using System.Collections.Concurrent;
using Cleanarr.E2EHost.Scenarios;

namespace Cleanarr.E2EHost.Tests;

public sealed class TelemetryPrivacyTests
{
    [Fact]
    public void RemovesSensitiveAndFullUrlTags()
    {
        using var activity = new Activity("outbound").Start();

        activity
            .SetTag("url.full", "https://tautulli.example/api?apikey=secret")
            .SetTag("url.path", "/api")
            .SetTag("url.query", "apikey=secret")
            .SetTag("http.request.header.authorization", "Bearer secret")
            .SetTag("db.statement", "SELECT * FROM Movies")
            .SetTag("server.address", "tautulli.example")
            .SetTag("http.route", "/status");

        new PrivacyActivityProcessor().OnEnd(activity);

        Assert.Null(activity.GetTagItem("url.full"));
        Assert.Null(activity.GetTagItem("url.path"));
        Assert.Null(activity.GetTagItem("url.query"));
        Assert.Null(activity.GetTagItem("http.request.header.authorization"));
        Assert.Null(activity.GetTagItem("db.statement"));
        Assert.Equal("tautulli.example", activity.GetTagItem("server.address"));
        Assert.Equal("/status", activity.GetTagItem("http.route"));
    }

    [Fact]
    public async Task LoginRequest_TelemetryOmitsQuery()
    {
        const string marker = "telemetry-marker";

        await using var host = await CleanarrE2EHostFactory.StartAsync(E2EScenario.Empty);

        var stopped = new ConcurrentQueue<Activity>();

        // Added after the host started, so this listener sees each span after the host's privacy processor ran.
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "Microsoft.AspNetCore",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = stopped.Enqueue,
        };

        ActivitySource.AddActivityListener(listener);

        using var client = new HttpClient
        {
            BaseAddress = host.BaseAddress,
        };

        using var response = await client.GetAsync($"/login?error=invalid&returnUrl=%2F{marker}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var deadline = Stopwatch.StartNew();
        Activity? span = null;

        while (span is null && deadline.Elapsed < TimeSpan.FromSeconds(10))
        {
            span = stopped.FirstOrDefault(activity =>
                Equals(activity.GetTagItem("server.port"), host.BaseAddress.Port) &&
                Equals(activity.GetTagItem("http.route"), "/login"));

            if (span is null)
                await Task.Delay(25);
        }

        Assert.NotNull(span);
        Assert.Null(span.GetTagItem("url.query"));
        Assert.Null(span.GetTagItem("url.path"));
        Assert.Null(span.GetTagItem("url.full"));

        var recorded = string.Join('|', span.TagObjects.Select(tag => $"{tag.Key}={tag.Value}").Append(span.DisplayName));

        Assert.DoesNotContain(marker, recorded);
        Assert.DoesNotContain("returnUrl", recorded);
        Assert.DoesNotContain("error=", recorded);
    }
}
