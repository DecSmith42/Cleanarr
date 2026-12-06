namespace Cleanarr.Integrations.Tests;

public sealed class TautulliSeasonSourceTests
{
    private static readonly DateTimeOffset Since = DateTimeOffset.Parse("2024-01-01T12:00:00Z");

    [Fact]
    public async Task EpisodeHistory_MapsSeasonAndEpisodeFields()
    {
        var rows = string.Join(",",
            Row(2, """ "parent_rating_key":"55","parent_media_index":"3","media_index":"4" """),
            Row(1, """ "parent_rating_key":56,"parent_media_index":0,"media_index":12 """));

        await using var provider = CreateProvider(SnapshotHttpMessageHandler.Returning(HistoryPage(2, rows)));

        var records = await provider
            .GetRequiredService<ITautulliClient>()
            .GetEpisodeHistoryAsync(Since);

        Assert.Equal((55, 3, 4), (records[0].ParentRatingKey, records[0].ParentMediaIndex, records[0].MediaIndex));
        Assert.Equal((56, 0, 12), (records[1].ParentRatingKey, records[1].ParentMediaIndex, records[1].MediaIndex));
    }

    [Theory]
    [InlineData("")]
    [InlineData(""" "parent_media_index":"" """)]
    [InlineData(""" "parent_media_index":null """)]
    [InlineData(""" "parent_media_index":"special" """)]
    [InlineData(""" "parent_media_index":"1.5" """)]
    [InlineData(""" "parent_media_index":{} """)]
    [InlineData(""" "parent_media_index":-1 """)]
    [InlineData(""" "parent_media_index":"-1" """)]
    public async Task EpisodeHistory_AcceptsMissingOrEmptySeasonIndexAsNull(string fields)
    {
        var json = HistoryPage(1, Row(1, fields + (fields.Length == 0 ? "" : ",") + """ "media_index":"" """));
        await using var provider = CreateProvider(SnapshotHttpMessageHandler.Returning(json));

        var record = Assert.Single(await provider
            .GetRequiredService<ITautulliClient>()
            .GetEpisodeHistoryAsync(Since));

        Assert.Null(record.ParentMediaIndex);
        Assert.Null(record.MediaIndex);
        Assert.Null(record.ParentRatingKey);
        Assert.Equal(17, record.GrandparentRatingKey);
    }

    [Fact]
    public async Task ChildrenMetadata_ListsAShowsSeasons()
    {
        var handler = SnapshotHttpMessageHandler.Returning(Children(2,
            Child(101, 17, "0", "season"),
            Child(102, 17, "1", "season", """ "parent_media_index":"" """)));

        await using var provider = CreateProvider(handler);

        var seasons = await provider
            .GetRequiredService<ITautulliClient>()
            .GetChildrenMetadataAsync(17, TautulliChildrenParent.Show);

        Assert.Equal([new(101, 17, 0, null), new TautulliChildMetadata(102, 17, 1, null)], seasons);
        var request = Assert.Single(handler.Requests);
        Assert.Equal("https://tautulli.example/proxy/tautulli/api/v2", request.Uri.GetLeftPart(UriPartial.Path));
        var query = request.Query();
        Assert.Equal("get_children_metadata", query["cmd"]);
        Assert.Equal("17", query["rating_key"]);
        Assert.Equal("show", query["media_type"]);
        Assert.Equal("synthetic + secret", query["apikey"]);
    }

    [Fact]
    public async Task ChildrenMetadata_SkipsOneAllEpisodesEntryOfAShow()
    {
        var handler = SnapshotHttpMessageHandler.Returning(Children(3,
            AllEpisodes,
            Child(101, 17, "1", "season"),
            Child(102, 17, "2", "season")));

        await using var provider = CreateProvider(handler);

        var seasons = await provider
            .GetRequiredService<ITautulliClient>()
            .GetChildrenMetadataAsync(17, TautulliChildrenParent.Show);

        Assert.Equal([101, 102], seasons.Select(static season => season.RatingKey));
    }

    [Theory]
    [InlineData(2, true)]
    [InlineData(1, false)]
    public async Task ChildrenMetadata_RejectsShowsWithOnlyOrRepeatedAllEpisodesEntries(int count, bool repeated)
    {
        var children = repeated
            ? new[] { AllEpisodes, AllEpisodes }
            : new[] { AllEpisodes };

        await using var provider = CreateProvider(SnapshotHttpMessageHandler.Returning(Children(count, children)));

        await Assert.ThrowsAsync<InvalidDataException>(() => provider
            .GetRequiredService<ITautulliClient>()
            .GetChildrenMetadataAsync(17, TautulliChildrenParent.Show));
    }

    [Fact]
    public async Task ChildrenMetadata_ListsASeasonsEpisodes()
    {
        var handler = SnapshotHttpMessageHandler.Returning(Children(2,
            Child(201, 102, "1", "episode", """ "parent_media_index":"1" """),
            Child(202, 102, "2", "episode", """ "parent_media_index":1 """)));

        await using var provider = CreateProvider(handler);

        var episodes = await provider
            .GetRequiredService<ITautulliClient>()
            .GetChildrenMetadataAsync(102, TautulliChildrenParent.Season);

        Assert.Equal([new(201, 102, 1, 1), new TautulliChildMetadata(202, 102, 2, 1)], episodes);
        Assert.Equal("season", Assert.Single(handler.Requests).Query()["media_type"]);
    }

    public static TheoryData<string> InvalidSeasonChildren() =>
        new()
        {
            // A child names a different parent.
            Children(2, Episode(201, 102, "1", "1"), Episode(202, 999, "2", "1")),
            // A non-numeric or missing index.
            Children(1, Episode(201, 102, "first", "1")),
            Children(1, Episode(201, 102, "", "1")),
            Children(1, Episode(201, 102, "-1", "1")),
            Children(1, Episode(201, 102, "1", "")),
            Children(1, Episode(201, 102, "1", "one")),
            // The list is shorter or longer than the reported count.
            Children(3, Episode(201, 102, "1", "1"), Episode(202, 102, "2", "1")),
            Children(1, Episode(201, 102, "1", "1"), Episode(202, 102, "2", "1")),
            // An empty container cannot be told from a failed read.
            Children(0),
            // Invalid keys, types, and season agreement.
            Children(1, Episode(0, 102, "1", "1")),
            Children(1, Episode(-5, 102, "1", "1")),
            Children(2, Episode(201, 102, "1", "1"), Episode(201, 102, "2", "1")),
            Children(2, Episode(201, 102, "1", "1"), Episode(202, 102, "2", "2")),
            Children(1, Child(201, 102, "1", "season", """ "parent_media_index":"1" """)),
            Children(1, "null"),
            // The show-only "All episodes" entry is not skipped among episodes.
            Children(2, AllEpisodes, Episode(201, 102, "1", "1")),
            Envelope("""{"children_list":[]}"""),
            Envelope("""{"children_count":0}"""),
            Envelope("[]"),
            """{"response":{"result":"success","data":null}}""",
        };

    [Theory]
    [MemberData(nameof(InvalidSeasonChildren))]
    public async Task ChildrenMetadata_RejectsMismatchedNonNumericOrTruncatedChildren(string json)
    {
        await using var provider = CreateProvider(SnapshotHttpMessageHandler.Returning(json));

        await Assert.ThrowsAsync<InvalidDataException>(() => provider
            .GetRequiredService<ITautulliClient>()
            .GetChildrenMetadataAsync(102, TautulliChildrenParent.Season));
    }

    [Fact]
    public async Task ChildrenMetadata_RejectsNonPositiveKeyWithoutARequest()
    {
        var handler = SnapshotHttpMessageHandler.Returning(Children(0));
        await using var provider = CreateProvider(handler);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => provider
            .GetRequiredService<ITautulliClient>()
            .GetChildrenMetadataAsync(0, TautulliChildrenParent.Show));

        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task ChildrenMetadata_FailureDoesNotExposeTheKey()
    {
        await using var provider = CreateProvider(SnapshotHttpMessageHandler.Returning(HttpStatusCode.BadGateway));

        var exception = await Assert.ThrowsAsync<HttpRequestException>(() => provider
            .GetRequiredService<ITautulliClient>()
            .GetChildrenMetadataAsync(17, TautulliChildrenParent.Show));

        Assert.DoesNotContain("synthetic + secret", exception.ToString());
        Assert.DoesNotContain(Uri.EscapeDataString("synthetic + secret"), exception.ToString());
    }

    [Fact]
    public async Task Activity_MapsEverySessionFromOneRequest()
    {
        // Shaped as Tautulli documents it: strings for keys, indexes and the stream count, a number for the user.
        const string episode =
            """{"session_key":"27","media_type":"episode","state":"paused","user_id":133788,"rating_key":"153037","parent_rating_key":"153036","grandparent_rating_key":"1219","parent_media_index":"6","media_index":"1","grandparent_title":"Synthetic show","guid":"com.plexapp.agents.thetvdb://121361/6/1?lang=en","type":""}""";

        const string movie =
            """{"session_key":"28","media_type":"movie","state":"playing","user_id":"2","rating_key":"77","parent_rating_key":"","grandparent_rating_key":"","parent_media_index":"","media_index":"","grandparent_title":""}""";

        var handler = SnapshotHttpMessageHandler.Returning(Activity("\"2\"", episode, movie));
        await using var provider = CreateProvider(handler);

        var sessions = await provider
            .GetRequiredService<ITautulliClient>()
            .GetActivityAsync();

        Assert.Equal(2, sessions.Count);
        Assert.Equal(("episode", 133788, 153037, 1219, 6, 1),
            (sessions[0].MediaType, sessions[0].UserId, sessions[0].RatingKey, sessions[0].GrandparentRatingKey,
                sessions[0].ParentMediaIndex, sessions[0].MediaIndex));
        Assert.Equal("Synthetic show", sessions[0].GrandparentTitle);
        Assert.Equal("com.plexapp.agents.thetvdb://121361/6/1?lang=en", sessions[0].Guid);
        Assert.Equal(("movie", 2, (int?)null, (int?)null, (int?)null),
            (sessions[1].MediaType, sessions[1].UserId, sessions[1].GrandparentRatingKey, sessions[1].ParentMediaIndex,
                sessions[1].MediaIndex));

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal("https://tautulli.example/proxy/tautulli/api/v2", request.Uri.GetLeftPart(UriPartial.Path));
        Assert.Equal("get_activity", request.Query()["cmd"]);
        Assert.Equal("synthetic + secret", request.Query()["apikey"]);
    }

    [Theory]
    [InlineData("\"0\"")]
    [InlineData("0")]
    public async Task Activity_WithNoSessions_IsEmpty(string streamCount)
    {
        await using var provider = CreateProvider(SnapshotHttpMessageHandler.Returning(Activity(streamCount)));

        Assert.Empty(await provider
            .GetRequiredService<ITautulliClient>()
            .GetActivityAsync());
    }

    public static TheoryData<string> InvalidActivity() =>
    [
        Activity("\"2\"", """{"media_type":"episode"}"""),
        Activity("\"0\"", """{"media_type":"episode"}"""),
        Activity("\"1\"", """{"media_type":""}"""),
        Activity("\"1\"", """{"rating_key":"5"}"""),
        Activity("\"1\"", "null"),
        Activity("\"many\"", """{"media_type":"episode"}"""),
        Envelope("""{"stream_count":"0"}"""),
        Envelope("""{"sessions":[]}"""),
        Envelope("null"),
    ];

    [Theory]
    [MemberData(nameof(InvalidActivity))]
    public async Task Activity_RejectsMissingMismatchedOrUntypedSessions(string json)
    {
        await using var provider = CreateProvider(SnapshotHttpMessageHandler.Returning(json));

        await Assert.ThrowsAsync<InvalidDataException>(() => provider
            .GetRequiredService<ITautulliClient>()
            .GetActivityAsync());
    }

    [Fact]
    public async Task Activity_FailureDoesNotExposeTheKey()
    {
        await using var provider = CreateProvider(SnapshotHttpMessageHandler.Returning(HttpStatusCode.BadGateway));

        var exception = await Assert.ThrowsAsync<HttpRequestException>(() => provider
            .GetRequiredService<ITautulliClient>()
            .GetActivityAsync());

        Assert.DoesNotContain("synthetic + secret", exception.ToString());
        Assert.DoesNotContain(Uri.EscapeDataString("synthetic + secret"), exception.ToString());
    }

    private static string Activity(string streamCount, params string[] sessions) =>
        Envelope($$"""{"stream_count":{{streamCount}},"sessions":[{{string.Join(",", sessions)}}],"lan_bandwidth":0}""");

    private const string AllEpisodes =
        """{"rating_key":"","parent_rating_key":"17","media_index":"","parent_media_index":"","media_type":"","title":"All episodes"}""";

    private static string Row(long id, string extraFields) =>
        $$"""{"row_id":{{id}},"date":{{Since.ToUnixTimeSeconds()}},"media_type":"episode","user_id":2,"rating_key":77,"grandparent_rating_key":17{{(string.IsNullOrWhiteSpace(extraFields) ? "" : "," + extraFields)}}}""";

    private static string HistoryPage(int count, string rows) =>
        Envelope($$"""{"recordsTotal":{{count}},"recordsFiltered":{{count}},"data":[{{rows}}]}""");

    private static string Episode(int key, int parent, string index, string season) =>
        Child(key, parent, index, "episode", $$""" "parent_media_index":"{{season}}" """);

    private static string Child(int key, int parent, string index, string mediaType, string extraFields = "") =>
        $$"""{"rating_key":"{{key}}","parent_rating_key":"{{parent}}","media_index":"{{index}}","media_type":"{{mediaType}}","title":"Synthetic"{{(string.IsNullOrWhiteSpace(extraFields) ? "" : "," + extraFields)}}}""";

    private static string Children(int count, params string[] children) =>
        Envelope($$"""{"children_count":{{count}},"children_type":"episode","children_list":[{{string.Join(",", children)}}]}""");

    private static string Envelope(string data) =>
        $$$"""{"response":{"result":"success","data":{{{data}}}}}""";

    private static ServiceProvider CreateProvider(SnapshotHttpMessageHandler handler) =>
        IntegrationTestServices.Build<ITautulliClient>(handler,
            services => services.AddTautulliClient(options =>
            {
                options.BaseUrl = "https://tautulli.example/proxy/tautulli";
                options.ApiKey = "synthetic + secret";
            }));
}
