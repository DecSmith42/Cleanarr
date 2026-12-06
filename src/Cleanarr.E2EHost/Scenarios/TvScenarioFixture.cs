namespace Cleanarr.E2EHost.Scenarios;

internal static class TvScenarioFixture
{
    public static ScenarioDefinition Configure(ScenarioDefinition definition)
    {
        // MultiVolume builds its own Sonarr library, with paths, and seeds its own TV policy and run.
        if (definition.Scenario == E2EScenario.MultiVolume)
            return definition;

        var sonarr = SeriesFixture.Build(definition.Scenario, definition.UtcNow);
        var tautulli = (FakeTautulliClient)definition.TautulliClient;
        var tmdb = (FakeTmdbClient)definition.TmdbClient;

        tmdb.TvDelay = definition.Scenario == E2EScenario.Loading
            ? TimeSpan.FromMilliseconds(100)
            : TimeSpan.Zero;

        SeriesFixture.ConfigureWatch(tautulli, sonarr, definition.UtcNow);
        ConfigureMetadata(tmdb, sonarr.Series);

        if (definition.Scenario == E2EScenario.IntegrationErrors)
        {
            tautulli.EpisodeHistoryException =
                new HttpRequestException("Synthetic E2E failure: TV episode history unavailable.");

            tmdb.TvException = new HttpRequestException("Synthetic E2E failure: TV metadata unavailable.");

            sonarr.MediaManagementException =
                new HttpRequestException("Synthetic E2E failure: Sonarr media-management settings unavailable.");
        }
        else if (definition.Scenario == E2EScenario.Empty)
        {
            // No recycle bin, so neither ranking page nor /storage shows a recycle-bin warning.
            sonarr.MediaManagementSettings = new(false, false);
        }
        else if (definition.Scenario == E2EScenario.ProtectedIncomplete)
        {
            tmdb.TvDetails = tmdb
                .TvDetails
                .Where(pair => pair.Key != SeriesFixture.IncompleteId)
                .ToDictionary(pair => pair.Key, pair => pair.Value);
        }

        return definition with
        {
            SonarrClient = sonarr,
            TvStorageMeasurementProvider = new FakeTvStorageMeasurementProvider(
                definition.Scenario is E2EScenario.ProtectedIncomplete or E2EScenario.IntegrationErrors
                    ? null
                    : new()
                    {
                        FreeBytes = 10_000_000_000,
                        TotalBytes = 2_000_000_000_000,
                        AsOfUtc = definition.UtcNow,
                    }),
            SeedAsync = async (services, cancellationToken) =>
            {
                await definition
                    .SeedAsync(services, cancellationToken)
                    .ConfigureAwait(false);

                if (definition.Scenario == E2EScenario.Loading)
                    return;

                await using var scope = services.CreateAsyncScope();
                var settings = scope.ServiceProvider.GetRequiredService<ITvRankingSettingsService>();

                if (definition.Scenario != E2EScenario.Empty)
                {
                    var policy = await settings
                        .GetPolicyAsync(cancellationToken)
                        .ConfigureAwait(false);

                    // Season candidates are on, so the series details show season rows; whole-series ranking is
                    // unchanged by them.
                    await settings
                        .SavePolicyAsync(policy with
                            {
                                FreeSpaceBufferBytes = 100_000_000_000,
                                Season = policy.Season with
                                {
                                    EnableSeasonCandidates = true,
                                },
                            },
                            cancellationToken)
                        .ConfigureAwait(false);

                    await settings
                        .SaveProtectionRuleAsync(new()
                            {
                                Kind = TvProtectionKind.Manual,
                                ExternalId = SeriesFixture.ManualId,
                                DisplayLabel = "Velvet Signal",
                            },
                            cancellationToken)
                        .ConfigureAwait(false);
                }

                await scope
                    .ServiceProvider
                    .GetRequiredService<ITvRankingWorkflow>()
                    .RunAsync(cancellationToken)
                    .ConfigureAwait(false);
            },
        };
    }

    internal static void ConfigureMetadata(FakeTmdbClient client, IReadOnlyList<SonarrSeries> series)
    {
        client.TvDetails = series.ToDictionary(show => show.TmdbId!.Value,
            show => new TmdbTvDetails
            {
                Id = show.TmdbId!.Value,
                Name = show.Title,
                VoteAverage = 6.5m,
                VoteCount = 250,
                Status = show.Status,
                FirstAirDate = new(2018, 1, 1),
                LastAirDate = new(2022, 1, 1),
                CreatedBy =
                [
                    new()
                    {
                        Id = show.Id + 3_000_000,
                        Name = $"Creator for {show.Title}",
                    },
                ],
                ProductionCompanies =
                [
                    new()
                    {
                        Id = 42,
                        Name = "Synthetic TV Studio",
                    },
                ],
            });

        client.TvExternalIds = series.ToDictionary(show => show.TmdbId!.Value,
            show => new TmdbTvExternalIds
            {
                Id = show.TmdbId!.Value,
                TvdbId = show.TvdbId,
                ImdbId = show.ImdbId,
            });

        client.TvCredits = series.ToDictionary(show => show.TmdbId!.Value,
            show => new TmdbTvAggregateCredits
            {
                Id = show.TmdbId!.Value,
                Cast =
                [
                    new()
                    {
                        Id = show.Id + 4_000_000,
                        Name = $"Cast for {show.Title}",
                        Order = 0,
                        Roles =
                        [
                            new()
                            {
                                Character = "Synthetic lead",
                                EpisodeCount = 4,
                                CreditId = $"cast-{show.Id}",
                            },
                        ],
                    },
                ],
                Crew =
                [
                    new()
                    {
                        Id = show.Id + 5_000_000,
                        Name = $"Director for {show.Title}",
                        Department = "Directing",
                        Jobs =
                        [
                            new()
                            {
                                Job = "Director",
                                EpisodeCount = 4,
                                CreditId = $"director-{show.Id}",
                            },
                        ],
                    },
                ],
            });
    }
}
