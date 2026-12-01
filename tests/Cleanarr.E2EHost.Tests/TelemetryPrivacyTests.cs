using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using Cleanarr.Application.Automation;
using Cleanarr.Application.Deletion;
using Cleanarr.Application.Protection;
using Cleanarr.Application.Radarr;
using Cleanarr.Application.Settings;
using Cleanarr.Application.Television;
using Cleanarr.Authentication;
using Cleanarr.Domain.Automation;
using Cleanarr.Domain.Time;
using Cleanarr.E2EHost.Fakes;
using Cleanarr.E2EHost.Scenarios;
using Cleanarr.Seerr;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Server;
using Microsoft.Extensions.Logging;

namespace Cleanarr.E2EHost.Tests;

public sealed class TelemetryPrivacyTests
{
    /// <summary>
    ///     Design 03 section 6.7: with both request rules on, a ranking run per library and refused deletions emit no
    ///     requester name (synthetic or email-shaped) in any captured log line, span, or metric. The E2E host uses a fake
    ///     Seerr client and holds no Seerr API key, so the key half of this check can only confirm that no key header
    ///     name or key placeholder is emitted.
    /// </summary>
    [Fact]
    public async Task SeerrProtectedRunsAndRefusedDeletions_EmitNoRequesterNameOrKey()
    {
        var captured = new ConcurrentQueue<string>();

        using var activityListener = new ActivityListener
        {
            ShouldListenTo = _ => true,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity => captured.Enqueue(DescribeActivity(activity)),
        };

        ActivitySource.AddActivityListener(activityListener);

        using var meterListener = new MeterListener
        {
            InstrumentPublished = (instrument, listener) => listener.EnableMeasurementEvents(instrument),
        };

        meterListener.SetMeasurementEventCallback<long>((instrument, _, tags, _) =>
            captured.Enqueue(DescribeMeasurement(instrument, tags)));

        meterListener.SetMeasurementEventCallback<int>((instrument, _, tags, _) =>
            captured.Enqueue(DescribeMeasurement(instrument, tags)));

        meterListener.SetMeasurementEventCallback<double>((instrument, _, tags, _) =>
            captured.Enqueue(DescribeMeasurement(instrument, tags)));

        meterListener.Start();

        var logs = new CapturingLoggerProvider();

        await using var host = await CleanarrE2EHostFactory.StartAsync(E2EScenario.Populated,
            new E2EHostOptions
            {
                LoggerProvider = logs,
            });

        var seerr = Assert.IsType<FakeSeerrClient>(host.Services.GetRequiredService<ISeerrClient>());
        await using var scope = CreateSignedInScope(host);
        await EnableBothRequestRulesAsync(scope);

        // Movie runs are ordered by start time alone: move past the seeded run's frozen instant.
        Assert
            .IsType<ScenarioClock>(host.Services.GetRequiredService<IClock>())
            .Advance(TimeSpan.FromMinutes(1));

        var scheduler = host.Services.GetRequiredService<IRankingScheduler>();
        await scheduler.TriggerManualRunAsync(RankingMediaKind.Movies);
        await scheduler.TriggerManualRunAsync(RankingMediaKind.Television);

        seerr.AddRequest(SeerrFixture.MovieRequest(100,
            SeerrFixture.LongAgoRequestedMovieId,
            ScenarioCatalog.FixedUtcNow.AddDays(-1),
            SeerrFixture.RequesterBId,
            SeerrFixture.RequesterBName));

        var movie = Assert.Single((await scope
                    .ServiceProvider
                    .GetRequiredService<IRankingQueryService>()
                    .GetOverviewAsync())
                .Snapshots,
            snapshot => snapshot.Movie.TmdbId == SeerrFixture.LongAgoRequestedMovieId)
            .Movie;

        var series = Assert.Single((await scope
                    .ServiceProvider
                    .GetRequiredService<ITvRankingQueryService>()
                    .GetOverviewAsync())
                .Snapshots,
            snapshot => snapshot.SonarrId == SeerrFixture.ConflictTmdbSeriesId);

        await Assert.ThrowsAsync<DeletionRefusedException>(() => scope
            .ServiceProvider
            .GetRequiredService<IRadarrMovieManagementService>()
            .DeleteMovieAsync(movie.RadarrId!.Value, movie.TmdbId, DeletionTrigger.SingleRow));

        await Assert.ThrowsAsync<DeletionRefusedException>(() => scope
            .ServiceProvider
            .GetRequiredService<ISonarrSeriesManagementService>()
            .DeleteSeriesAsync(series.SonarrId, series.TvdbId, series.TmdbId, DeletionTrigger.SingleRow));

        meterListener.RecordObservableInstruments();

        // Negative assertions over an empty capture would prove nothing.
        Assert.NotEmpty(logs.Lines);
        Assert.Contains(captured, line => line.StartsWith("span cleanarr.ranking.workflow", StringComparison.Ordinal));
        Assert.Contains(captured, line => line.StartsWith("metric cleanarr.ranking.runs.completed", StringComparison.Ordinal));

        var everything = string.Join('\n', captured.Concat(logs.Lines));

        foreach (var text in SeerrFixture.RequesterTexts)
            Assert.DoesNotContain(text, everything, StringComparison.OrdinalIgnoreCase);

        Assert.DoesNotContain("X-Api-Key", everything, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Seerr:ApiKey", everything, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    ///     Design 08 section 16.5: automation dry-runs of both libraries emit the <c>cleanarr.automation.run</c> span and
    ///     the <c>cleanarr.automation.*</c> metrics, and none of their spans, metrics or log lines carries a title.
    /// </summary>
    [Fact]
    public async Task AutomationDryRuns_EmitNoTitlesInSpansMetricsOrLogs()
    {
        var captured = new ConcurrentQueue<string>();

        using var activityListener = new ActivityListener
        {
            ShouldListenTo = _ => true,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity => captured.Enqueue(DescribeActivity(activity)),
        };

        ActivitySource.AddActivityListener(activityListener);

        using var meterListener = new MeterListener
        {
            InstrumentPublished = (instrument, listener) => listener.EnableMeasurementEvents(instrument),
        };

        meterListener.SetMeasurementEventCallback<long>((instrument, _, tags, _) =>
            captured.Enqueue(DescribeMeasurement(instrument, tags)));

        meterListener.Start();

        var logs = new CapturingLoggerProvider();

        await using var host = await CleanarrE2EHostFactory.StartAsync(E2EScenario.Populated,
            new E2EHostOptions
            {
                LoggerProvider = logs,
            });

        await using var scope = CreateSignedInScope(host);

        // Fresh rankings of both libraries, after the seeded run's frozen instant.
        Assert
            .IsType<ScenarioClock>(host.Services.GetRequiredService<IClock>())
            .Advance(TimeSpan.FromMinutes(1));

        var scheduler = host.Services.GetRequiredService<IRankingScheduler>();
        await scheduler.TriggerManualRunAsync(RankingMediaKind.Movies);
        await scheduler.TriggerManualRunAsync(RankingMediaKind.Television);

        var settings = scope.ServiceProvider.GetRequiredService<IAutomationSettingsService>();
        var automation = host.Services.GetRequiredService<IAutomationScheduler>();
        var outcomes = new List<AutomationRunOutcome>();

        foreach (var library in Enum.GetValues<AutomationLibrary>())
        {
            var view = await settings.GetAsync(library);

            await settings.SaveAsync(library,
                new()
                {
                    Mode = AutomationMode.DryRun,
                    Limits = new()
                    {
                        MaxItemsPerRun = AutomationLimits.MaximumItemsPerRun,
                        MaxBytesPerRun = AutomationLimits.MaximumBytesPerRun,
                    },
                    TargetFreeBytes = view.RankingFreeSpaceBufferBytes,
                });

            outcomes.Add(await automation.TriggerAutomationDryRunAsync(library));
        }

        // The overview records the unresolved-attempt gauge per library.
        await scope
            .ServiceProvider
            .GetRequiredService<IAutomationQueryService>()
            .GetOverviewAsync();

        meterListener.RecordObservableInstruments();

        var titles = (await scope
                .ServiceProvider
                .GetRequiredService<IRankingQueryService>()
                .GetOverviewAsync())
            .Snapshots
            .Select(snapshot => snapshot.MovieTitle)
            .Concat((await scope
                    .ServiceProvider
                    .GetRequiredService<ITvRankingQueryService>()
                    .GetOverviewAsync())
                .Snapshots
                .Select(snapshot => snapshot.Title))
            .OfType<string>()
            .Where(title => title.Length > 0)
            .ToList();

        // Negative assertions over an empty capture would prove nothing.
        Assert.NotEmpty(titles);
        Assert.All(outcomes, outcome => Assert.NotNull(outcome.RunId));
        Assert.Contains(outcomes, outcome => outcome.Status is AutomationRunStatus.Completed or AutomationRunStatus.Stopped);

        var automationLines = captured
            .Where(line => line.Contains("cleanarr.automation", StringComparison.Ordinal))
            .Concat(logs.Lines.Where(line => line.Contains("Automation", StringComparison.Ordinal)))
            .ToList();

        Assert.Contains(automationLines, line => line.StartsWith("span cleanarr.automation.run", StringComparison.Ordinal));
        Assert.Contains(automationLines, line => line.StartsWith("metric cleanarr.automation.runs.started", StringComparison.Ordinal));
        Assert.Contains(automationLines, line => line.StartsWith("metric cleanarr.automation.items", StringComparison.Ordinal));
        Assert.Contains(automationLines, line => line.StartsWith("metric cleanarr.automation.bytes.expected", StringComparison.Ordinal));
        Assert.Contains(automationLines, line => line.StartsWith("metric cleanarr.automation.blocked", StringComparison.Ordinal));

        var everything = string.Join('\n', automationLines);

        foreach (var title in titles)
            Assert.DoesNotContain(title, everything, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task EnableBothRequestRulesAsync(AsyncServiceScope scope)
    {
        var movieSettings = scope.ServiceProvider.GetRequiredService<IRankingSettingsService>();
        var current = await movieSettings.GetScoringPolicyAsync();

        await movieSettings.SaveScoringPolicyAsync(new()
        {
            PostReleaseGracePeriod = current.Policy.PostReleaseGracePeriod,
            WatchLookbackWindow = current.Policy.WatchLookbackWindow,
            DataFreshnessThreshold = current.Policy.DataFreshnessThreshold,
            RecentlyAddedGracePeriod = current.Policy.RecentlyAddedGracePeriod,
            FreeSpaceBufferBytes = current.Policy.FreeSpaceBufferBytes,
            ProtectRadarrListMovies = current.Policy.ProtectRadarrListMovies,
            ProtectRecentlyRequestedMovies = true,
            RuleSettings = current.RuleSettings,
        });

        var tvSettings = scope.ServiceProvider.GetRequiredService<ITvRankingSettingsService>();

        await tvSettings.SavePolicyAsync(await tvSettings.GetPolicyAsync() with
        {
            ProtectRecentlyRequestedSeries = true,
        });
    }

    private static AsyncServiceScope CreateSignedInScope(CleanarrE2EHost host)
    {
        var scope = host.Services.CreateAsyncScope();

        var principal = host
            .Services
            .GetRequiredService<AdminSessions>()
            .CreatePrincipal(host.AdminUsername);

        var authenticationState = Assert.IsAssignableFrom<IHostEnvironmentAuthenticationStateProvider>(scope
            .ServiceProvider
            .GetRequiredService<AuthenticationStateProvider>());

        authenticationState.SetAuthenticationState(Task.FromResult(new AuthenticationState(principal)));

        return scope;
    }

    private static string DescribeActivity(Activity activity) =>
        string.Join('|',
            new[] { $"span {activity.DisplayName}", activity.OperationName, activity.StatusDescription ?? "" }
                .Concat(activity.TagObjects.Select(tag => $"{tag.Key}={tag.Value}"))
                .Concat(activity.Events.SelectMany(activityEvent =>
                    activityEvent
                        .Tags
                        .Select(tag => $"{activityEvent.Name}:{tag.Key}={tag.Value}"))));

    private static string DescribeMeasurement(Instrument instrument, ReadOnlySpan<KeyValuePair<string, object?>> tags)
    {
        var parts = new List<string> { $"metric {instrument.Name}", instrument.Meter.Name };

        foreach (var tag in tags)
            parts.Add($"{tag.Key}={tag.Value}");

        return string.Join('|', parts);
    }

    /// <summary>Captures every log line, its structured values, and any exception text.</summary>
    private sealed class CapturingLoggerProvider : ILoggerProvider
    {
        private readonly ConcurrentQueue<string> _lines = new();

        public IReadOnlyCollection<string> Lines => _lines.ToArray();

        public ILogger CreateLogger(string categoryName) =>
            new CapturingLogger(categoryName, _lines);

        public void Dispose() { }

        private sealed class CapturingLogger(string category, ConcurrentQueue<string> lines) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull =>
                null;

            public bool IsEnabled(LogLevel logLevel) =>
                true;

            public void Log<TState>(
                LogLevel logLevel,
                EventId eventId,
                TState state,
                Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                var values = state is IEnumerable<KeyValuePair<string, object?>> pairs
                    ? string.Join('|', pairs.Select(pair => $"{pair.Key}={pair.Value}"))
                    : "";

                lines.Enqueue($"{logLevel}|{category}|{formatter(state, exception)}|{values}|{exception}");
            }
        }
    }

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
