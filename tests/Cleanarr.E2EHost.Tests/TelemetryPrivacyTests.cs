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
}
