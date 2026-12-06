using System.Reflection;
using System.Text.Json.Serialization;

namespace Cleanarr.Integrations.Tests;

public sealed class TautulliClientTests
{
    private const string ApiKey = "key +/?&= value";

    [Fact]
    public async Task GetMovieHistoryAsync_DeserializesHistoryAndSendsDateFilters()
    {
        const string json = """
                            {
                              "response": {
                                "result": "success",
                                "message": null,
                                "data": {
                                  "recordsTotal": 2,
                                  "data": [
                                    {
                                      "date": 1720000000,
                                      "title": "The Angry Birds Movie 2",
                                      "year": 2019,
                                      "media_type": "movie",
                                      "rating_key": 42,
                                      "play_duration": 5800,
                                      "user_id": 8008135,
                                      "guid": "plex://movie/5d776b59ad5437001f79c6f8"
                                    },
                                    {
                                      "date": 1720000100,
                                      "title": "Movie without a year",
                                      "year": "",
                                      "media_type": "movie",
                                      "rating_key": 43,
                                      "play_duration": 100,
                                      "user_id": "",
                                      "guid": null
                                    }
                                  ]
                                }
                              }
                            }
                            """;

        var handler = SnapshotHttpMessageHandler.Returning(json);
        await using var provider = CreateProvider(handler);

        var records = await provider
            .GetRequiredService<ITautulliClient>()
            .GetMovieHistoryAsync(new(2025, 7, 29), new(2026, 7, 29));

        Assert.Equal(2, records.Count);
        var record = records[0];
        Assert.Equal("The Angry Birds Movie 2", record.Title);
        Assert.Equal(2019, record.Year);
        Assert.Equal(1720000000, record.Date);
        Assert.Equal(8008135, record.UserId);
        Assert.Equal("plex://movie/5d776b59ad5437001f79c6f8", record.Guid);
        Assert.Null(records[1].Year);
        Assert.Null(records[1].UserId);
        Assert.Null(records[1].Guid);
        var request = Assert.Single(handler.Requests);
        var query = request.Query();
        Assert.Equal("get_history", query["cmd"]);
        Assert.Equal("movie", query["media_type"]);
        Assert.Equal("2025-07-29", query["after"]);
        Assert.Equal("2026-07-29", query["before"]);
        Assert.Equal("1000", query["length"]);
        Assert.DoesNotContain(ApiKey, request.Uri.OriginalString, StringComparison.Ordinal);
        Assert.Contains($"apikey={Uri.EscapeDataString(ApiKey)}", request.Uri.OriginalString, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GetTautulliInfoAsync_DeserializesSuccessEnvelopeAndSendsExpectedRequest()
    {
        const string json = """
                            {
                              "response": {
                                "result": "success",
                                "message": null,
                                "data": {
                                  "tautulli_version": "2.15.3",
                                  "tautulli_install_type": "git",
                                  "tautulli_branch": "master",
                                  "tautulli_commit": "def456",
                                  "tautulli_platform": "Windows",
                                  "tautulli_platform_release": "11",
                                  "tautulli_python_version": "3.13"
                                }
                              }
                            }
                            """;

        var handler = SnapshotHttpMessageHandler.Returning(json);
        await using var provider = CreateProvider(handler);

        var info = await provider
            .GetRequiredService<ITautulliClient>()
            .GetTautulliInfoAsync();

        Assert.Equal("2.15.3", info.TautulliVersion);
        Assert.Equal("git", info.TautulliInstallType);
        Assert.Equal("master", info.TautulliBranch);
        Assert.Equal("def456", info.TautulliCommit);
        Assert.Equal("Windows", info.TautulliPlatform);
        Assert.Equal("11", info.TautulliPlatformRelease);
        Assert.Equal("3.13", info.TautulliPythonVersion);

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal("https://tautulli.example/proxy/tautulli/api/v2", request.Uri.GetLeftPart(UriPartial.Path));

        Assert.Contains(request.Headers["Accept"],
            static value => value.Equals("application/json", StringComparison.OrdinalIgnoreCase));

        var query = request.Query();
        Assert.Equal(3, query.Count);
        Assert.Equal("get_tautulli_info", query["cmd"]);
        Assert.Equal("json", query["out_type"]);
        Assert.Equal(ApiKey, query["apikey"]);
        Assert.Contains($"apikey={Uri.EscapeDataString(ApiKey)}", request.Uri.OriginalString, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GetTautulliInfoAsync_RejectsFailureEnvelopeWithoutExposingServerMessage()
    {
        const string secretMessage = "server-secret-message";

        const string json = """
                            {
                              "response": {
                                "result": "error",
                                "message": "server-secret-message",
                                "data": null
                              }
                            }
                            """;

        var handler = SnapshotHttpMessageHandler.Returning(json);
        await using var provider = CreateProvider(handler);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => provider
            .GetRequiredService<ITautulliClient>()
            .GetTautulliInfoAsync());

        Assert.DoesNotContain(secretMessage, exception.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task GetTautulliInfoAsync_ThrowsForNonSuccessWithoutApiKey()
    {
        var handler = SnapshotHttpMessageHandler.Returning(HttpStatusCode.BadGateway);
        await using var provider = CreateProvider(handler);

        var exception = await Assert.ThrowsAsync<HttpRequestException>(() => provider
            .GetRequiredService<ITautulliClient>()
            .GetTautulliInfoAsync());

        Assert.Equal(HttpStatusCode.BadGateway, exception.StatusCode);
        Assert.DoesNotContain(ApiKey, exception.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(Uri.EscapeDataString(ApiKey), exception.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task GetTautulliInfoAsync_SanitizesTransportException()
    {
        var transportException = new HttpRequestException($"Transport failed for apikey={ApiKey}");
        var handler = SnapshotHttpMessageHandler.Throwing(transportException);
        await using var provider = CreateProvider(handler);

        var exception = await Assert.ThrowsAsync<HttpRequestException>(() => provider
            .GetRequiredService<ITautulliClient>()
            .GetTautulliInfoAsync());

        Assert.Null(exception.InnerException);
        Assert.DoesNotContain(ApiKey, exception.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(Uri.EscapeDataString(ApiKey), exception.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"response":""", typeof(JsonException))]
    [InlineData("""{}""", typeof(InvalidOperationException))]
    [InlineData("""{"response":{"result":"success","message":null,"data":null}}""", typeof(InvalidOperationException))]
    [InlineData("""{"response":{"result":"success","message":null,"data":{"tautulli_version":" "}}}""",
        typeof(InvalidOperationException))]
    public async Task GetTautulliInfoAsync_RejectsMalformedOrIncompleteJson(string json, Type exceptionType)
    {
        var handler = SnapshotHttpMessageHandler.Returning(json);
        await using var provider = CreateProvider(handler);

        _ = await Assert.ThrowsAsync(exceptionType,
            () => provider
                .GetRequiredService<ITautulliClient>()
                .GetTautulliInfoAsync());
    }

    [Fact]
    public async Task GetTautulliInfoAsync_PropagatesCancellation()
    {
        var handler = SnapshotHttpMessageHandler.WaitingForCancellation();
        await using var provider = CreateProvider(handler);
        using var cancellation = new CancellationTokenSource();

        var request = provider
            .GetRequiredService<ITautulliClient>()
            .GetTautulliInfoAsync(cancellation.Token);

        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request);

        Assert.True(Assert.Single(handler.Requests)
            .CancellationToken.IsCancellationRequested);
    }

    [Fact]
    public async Task GetMovieMetadataAsync_DeserializesMetadataAndSendsRatingKey()
    {
        const string json = """
                            {
                              "response": {
                                "result": "success",
                                "message": null,
                                "data": {
                                  "rating_key": "42",
                                  "media_type": "movie",
                                  "title": "The Angry Birds Movie 2",
                                  "year": "2019",
                                  "guid": "plex://movie/5d776b59ad5437001f79c6f8",
                                  "guids": ["imdb://tt5822536", "tmdb://454626"]
                                }
                              }
                            }
                            """;

        var handler = SnapshotHttpMessageHandler.Returning(json);
        await using var provider = CreateProvider(handler);

        var metadata = await provider
            .GetRequiredService<ITautulliClient>()
            .GetMovieMetadataAsync(42);

        Assert.Equal(42, metadata.RatingKey);
        Assert.Equal("movie", metadata.MediaType);
        Assert.Equal("The Angry Birds Movie 2", metadata.Title);
        Assert.Equal(2019, metadata.Year);
        Assert.Equal("plex://movie/5d776b59ad5437001f79c6f8", metadata.Guid);
        Assert.Equal(["imdb://tt5822536", "tmdb://454626"], metadata.Guids);

        var request = Assert.Single(handler.Requests);
        var query = request.Query();
        Assert.Equal("get_metadata", query["cmd"]);
        Assert.Equal("42", query["rating_key"]);
        Assert.DoesNotContain(ApiKey, request.Uri.OriginalString, StringComparison.Ordinal);
        Assert.Contains($"apikey={Uri.EscapeDataString(ApiKey)}", request.Uri.OriginalString, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GetMovieMetadataAsync_DeserializesItemWithoutExternalGuids()
    {
        const string json = """
                            {
                              "response": {
                                "result": "success",
                                "message": null,
                                "data": {
                                  "rating_key": "42",
                                  "media_type": "movie",
                                  "title": "Unmatched Movie",
                                  "year": "",
                                  "guid": "",
                                  "guids": []
                                }
                              }
                            }
                            """;

        var handler = SnapshotHttpMessageHandler.Returning(json);
        await using var provider = CreateProvider(handler);

        var metadata = await provider
            .GetRequiredService<ITautulliClient>()
            .GetMovieMetadataAsync(42);

        Assert.Null(metadata.Year);
        Assert.Empty(metadata.Guid ?? string.Empty);
        Assert.Empty(metadata.Guids);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task GetMovieMetadataAsync_RejectsNonPositiveRatingKeyWithoutSendingRequest(int ratingKey)
    {
        var handler = SnapshotHttpMessageHandler.Returning(HttpStatusCode.OK);
        await using var provider = CreateProvider(handler);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => provider
            .GetRequiredService<ITautulliClient>()
            .GetMovieMetadataAsync(ratingKey));

        Assert.Empty(handler.Requests);
    }

    [Theory]
    [InlineData("""{"response":{"result":"success","message":null,"data":null}}""")]
    [InlineData("""{"response":{"result":"success","message":null,"data":{"rating_key":"99","media_type":"movie"}}}""")]
    [InlineData(
        """{"response":{"result":"success","message":null,"data":{"rating_key":"42","media_type":"episode"}}}""")]
    [InlineData("""{"response":{"result":"success","message":null,"data":{"rating_key":null,"media_type":"movie"}}}""")]
    public async Task GetMovieMetadataAsync_RejectsMissingOrMismatchedMetadata(string json)
    {
        var handler = SnapshotHttpMessageHandler.Returning(json);
        await using var provider = CreateProvider(handler);

        await Assert.ThrowsAsync<InvalidOperationException>(() => provider
            .GetRequiredService<ITautulliClient>()
            .GetMovieMetadataAsync(42));
    }

    [Fact]
    public async Task GetMovieMetadataAsync_RejectsMalformedJson()
    {
        const string json = """{"response":""";
        var handler = SnapshotHttpMessageHandler.Returning(json);
        await using var provider = CreateProvider(handler);

        await Assert.ThrowsAsync<JsonException>(() => provider
            .GetRequiredService<ITautulliClient>()
            .GetMovieMetadataAsync(42));
    }

    [Fact]
    public async Task GetMovieMetadataAsync_ThrowsForNonSuccessWithoutApiKey()
    {
        var handler = SnapshotHttpMessageHandler.Returning(HttpStatusCode.BadGateway);
        await using var provider = CreateProvider(handler);

        var exception = await Assert.ThrowsAsync<HttpRequestException>(() => provider
            .GetRequiredService<ITautulliClient>()
            .GetMovieMetadataAsync(42));

        Assert.Equal(HttpStatusCode.BadGateway, exception.StatusCode);
        Assert.DoesNotContain(ApiKey, exception.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(Uri.EscapeDataString(ApiKey), exception.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task GetMovieMetadataAsync_SanitizesTransportException()
    {
        var transportException = new HttpRequestException($"Transport failed for apikey={ApiKey}");
        var handler = SnapshotHttpMessageHandler.Throwing(transportException);
        await using var provider = CreateProvider(handler);

        var exception = await Assert.ThrowsAsync<HttpRequestException>(() => provider
            .GetRequiredService<ITautulliClient>()
            .GetMovieMetadataAsync(42));

        Assert.Null(exception.InnerException);
        Assert.DoesNotContain(ApiKey, exception.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(Uri.EscapeDataString(ApiKey), exception.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task GetMovieMetadataAsync_PropagatesCancellation()
    {
        var handler = SnapshotHttpMessageHandler.WaitingForCancellation();
        await using var provider = CreateProvider(handler);
        using var cancellation = new CancellationTokenSource();

        var request = provider
            .GetRequiredService<ITautulliClient>()
            .GetMovieMetadataAsync(42, cancellation.Token);

        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request);

        Assert.True(Assert.Single(handler.Requests)
            .CancellationToken.IsCancellationRequested);
    }

    [Fact]
    public async Task GetUsersAsync_ReadsNumericAndStringIdsAndSendsTheCommand()
    {
        const string json = """
                            {
                              "response": {
                                "result": "success",
                                "message": null,
                                "data": [
                                  {
                                    "user_id": 1001,
                                    "username": "synthetic-user-a",
                                    "friendly_name": "Synthetic A",
                                    "email": "synthetic.a@tautulli.example",
                                    "thumb": "https://plex.example/users/synthetic-a/avatar",
                                    "keep_history": 1,
                                    "is_active": 1
                                  },
                                  {
                                    "user_id": "1002",
                                    "username": "synthetic-user-b",
                                    "friendly_name": "Synthetic B",
                                    "email": "synthetic.b@tautulli.example",
                                    "keep_history": "0",
                                    "is_active": 1
                                  },
                                  {
                                    "user_id": "5000000000",
                                    "keep_history": 1
                                  }
                                ]
                              }
                            }
                            """;

        var handler = SnapshotHttpMessageHandler.Returning(json);
        await using var provider = CreateProvider(handler);

        var users = await provider
            .GetRequiredService<ITautulliClient>()
            .GetUsersAsync();

        Assert.Equal([new TautulliUser(1001, true), new TautulliUser(1002, false), new TautulliUser(5_000_000_000, true)],
            users);

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal("https://tautulli.example/proxy/tautulli/api/v2", request.Uri.GetLeftPart(UriPartial.Path));
        var query = request.Query();
        Assert.Equal(3, query.Count);
        Assert.Equal("get_users", query["cmd"]);
        Assert.Equal("json", query["out_type"]);
        Assert.Equal(ApiKey, query["apikey"]);
        Assert.DoesNotContain(ApiKey, request.Uri.OriginalString, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{ "response": { "result": "success", "message": null, "data": [] } }""")]
    [InlineData("""{ "response": { "result": "success", "message": null, "data": null } }""")]
    [InlineData("""{ "response": { "result": "success", "message": null } }""")]
    [InlineData("""{ "response": { "result": "success", "message": null, "data": [null] } }""")]
    public async Task GetUsersAsync_RejectsAnEmptyOrMissingList(string json)
    {
        await AssertUsersRejectedAsync(json);
    }

    [Theory]
    [InlineData("""{ "user_id": 1001, "keep_history": 1 }, { "user_id": 1001, "keep_history": 1 }""")]
    [InlineData("""{ "user_id": 1001, "keep_history": 1 }, { "user_id": "1001", "keep_history": 0 }""")]
    public async Task GetUsersAsync_RejectsDuplicateIds(string rows)
    {
        await AssertUsersRejectedAsync(UsersJson(rows));
    }

    [Theory]
    [InlineData("2")]
    [InlineData("-1")]
    [InlineData("\"2\"")]
    [InlineData("\"yes\"")]
    [InlineData("\"\"")]
    [InlineData("null")]
    [InlineData("true")]
    [InlineData("1.5")]
    public async Task GetUsersAsync_RejectsABadKeepHistory(string value)
    {
        await AssertUsersRejectedAsync(UsersJson($$"""{ "user_id": 1001, "keep_history": {{value}} }"""));
    }

    [Fact]
    public async Task GetUsersAsync_SkipsTheBuiltInLocalUser()
    {
        var handler = SnapshotHttpMessageHandler.Returning(UsersJson(
            """{ "user_id": 0, "keep_history": 1 }, { "user_id": 1001, "keep_history": 1 }"""));
        await using var provider = CreateProvider(handler);

        var users = await provider.GetRequiredService<ITautulliClient>().GetUsersAsync();

        var user = Assert.Single(users);
        Assert.Equal(1001, user.PlexAccountId);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("\"0\"")]
    public async Task GetUsersAsync_RejectsAListHoldingOnlyTheLocalUser(string value)
    {
        await AssertUsersRejectedAsync(UsersJson($$"""{ "user_id": {{value}}, "keep_history": 1 }"""));
    }

    [Theory]
    [InlineData("-7")]
    [InlineData("\"-7\"")]
    [InlineData("\"abc\"")]
    [InlineData("\"\"")]
    [InlineData("\" 12\"")]
    [InlineData("\"+12\"")]
    [InlineData("null")]
    [InlineData("1.5")]
    [InlineData("\"1.5\"")]
    [InlineData("[]")]
    public async Task GetUsersAsync_RejectsAUserIdThatIsNotANonNegativeInteger(string value)
    {
        await AssertUsersRejectedAsync(UsersJson($$"""{ "user_id": {{value}}, "keep_history": 1 }"""));
    }

    [Theory]
    [InlineData("""{ "keep_history": 1 }""")]
    [InlineData("""{ "user_id": 1001 }""")]
    public async Task GetUsersAsync_RejectsAMissingRequiredField(string row)
    {
        await AssertUsersRejectedAsync(UsersJson(row));
    }

    [Fact]
    public async Task GetUsersAsync_RejectsAFailureEnvelope()
    {
        const string json = """{ "response": { "result": "error", "message": "synthetic failure", "data": [] } }""";
        var handler = SnapshotHttpMessageHandler.Returning(json);
        await using var provider = CreateProvider(handler);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => provider
            .GetRequiredService<ITautulliClient>()
            .GetUsersAsync());

        Assert.DoesNotContain("synthetic failure", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GetUsersAsync_ThrowsForNonSuccessWithoutApiKey()
    {
        var handler = SnapshotHttpMessageHandler.Returning(HttpStatusCode.Unauthorized);
        await using var provider = CreateProvider(handler);

        var exception = await Assert.ThrowsAsync<HttpRequestException>(() => provider
            .GetRequiredService<ITautulliClient>()
            .GetUsersAsync());

        Assert.Equal(HttpStatusCode.Unauthorized, exception.StatusCode);
        Assert.DoesNotContain(ApiKey, exception.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(Uri.EscapeDataString(ApiKey), exception.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task GetUsersAsync_FailureMessagesNameNoUser()
    {
        var exception = await AssertUsersRejectedAsync(UsersJson(
            """{ "user_id": 987654, "keep_history": 1, "username": "synthetic-user" }, { "user_id": 987654, "keep_history": 1 }"""));

        Assert.DoesNotContain("987654", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("synthetic", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TautulliUser_BindsNoNameOrEmailAndPrintsNoIdentifier()
    {
        var record = typeof(ITautulliClient).Assembly.GetType("Cleanarr.Tautulli.TautulliUserRecord", true)!;

        var bound = record
            .GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
            .Select(static property => property.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name ?? property.Name)
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(["keep_history", "user_id"], bound);

        Assert.Equal(["KeepsHistory", "PlexAccountId"],
            typeof(TautulliUser)
                .GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Select(static property => property.Name)
                .Order(StringComparer.Ordinal));

        var user = new TautulliUser(987_654, true);
        Assert.DoesNotContain("987654", user.ToString(), StringComparison.Ordinal);
    }

    private static async Task<InvalidDataException> AssertUsersRejectedAsync(string json)
    {
        var handler = SnapshotHttpMessageHandler.Returning(json);
        await using var provider = CreateProvider(handler);

        var exception = await Assert.ThrowsAsync<InvalidDataException>(() => provider
            .GetRequiredService<ITautulliClient>()
            .GetUsersAsync());

        Assert.DoesNotContain(ApiKey, exception.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(Uri.EscapeDataString(ApiKey), exception.ToString(), StringComparison.Ordinal);

        return exception;
    }

    private static string UsersJson(string rows) =>
        $$"""{ "response": { "result": "success", "message": null, "data": [ {{rows}} ] } }""";

    private static ServiceProvider CreateProvider(SnapshotHttpMessageHandler handler) =>
        IntegrationTestServices.Build<ITautulliClient>(handler,
            services => services.AddTautulliClient(options =>
            {
                options.BaseUrl = "https://tautulli.example/proxy/tautulli";
                options.ApiKey = ApiKey;
            }));
}
