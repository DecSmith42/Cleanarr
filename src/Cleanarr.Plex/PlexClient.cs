namespace Cleanarr.Plex;

public sealed class PlexClient : IPlexClient
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);

    // Case-sensitive: library metadata has both a "guid" string and a "Guid" array.
    private static readonly JsonSerializerOptions LibrarySerializerOptions = new();
    private readonly HttpClient _httpClient;

    public PlexClient(HttpClient httpClient, IOptions<PlexOptions> options)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(options);

        var plexOptions = options.Value;
        var failures = PlexOptionsValidation.GetFailures(plexOptions);

        if (failures.Count > 0)
            throw new OptionsValidationException(nameof(PlexOptions), typeof(PlexOptions), failures);

        _httpClient = httpClient;
        _httpClient.BaseAddress = PlexOptionsValidation.NormalizeBaseUrl(plexOptions.BaseUrl);
        _httpClient.DefaultRequestHeaders.Accept.Clear();
        _httpClient.DefaultRequestHeaders.Accept.Add(new("application/json"));
        AddHeader("X-Plex-Token", plexOptions.Token);
        AddHeader("X-Plex-Client-Identifier", plexOptions.ClientIdentifier);
        AddHeader("X-Plex-Product", plexOptions.Product);
        AddHeader("X-Plex-Version", plexOptions.Version);
    }

    /// <inheritdoc />
    public async Task<PlexIdentity> GetIdentityAsync(CancellationToken cancellationToken = default)
    {
        using var response = await _httpClient
            .GetAsync("identity", cancellationToken)
            .ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException(
                $"The Plex identity request failed with HTTP status code {(int)response.StatusCode}.",
                null,
                response.StatusCode);

        PlexIdentityEnvelope? envelope;

        try
        {
            await using var content = await response
                .Content
                .ReadAsStreamAsync(cancellationToken)
                .ConfigureAwait(false);

            envelope = await JsonSerializer
                .DeserializeAsync<PlexIdentityEnvelope>(content, SerializerOptions, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (JsonException)
        {
            throw new InvalidOperationException("The Plex identity response was not valid JSON.");
        }

        var identity = envelope?.MediaContainer;

        if (identity is null ||
            string.IsNullOrWhiteSpace(identity.MachineIdentifier) ||
            string.IsNullOrWhiteSpace(identity.Version))
            throw new InvalidOperationException(
                "The Plex identity response did not contain a machine identifier and version.");

        return new(identity.Size, identity.Claimed, identity.MachineIdentifier, identity.Version);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<string>> GetShowSectionKeysAsync(CancellationToken cancellationToken = default) =>
        GetSectionKeysAsync("show", cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<string>> GetMovieSectionKeysAsync(CancellationToken cancellationToken = default) =>
        GetSectionKeysAsync("movie", cancellationToken);

    private async Task<IReadOnlyList<string>> GetSectionKeysAsync(string type, CancellationToken cancellationToken)
    {
        var envelope = await GetAsync<PlexSectionsEnvelope>("library/sections", "sections", cancellationToken)
            .ConfigureAwait(false);

        // A missing list is accepted only for an explicitly empty server. Every entry must name its type: an entry
        // without one could be a library of the type asked for, and leaving it out would let a match elsewhere look unique.
        var container = envelope?.MediaContainer ??
                        throw new InvalidOperationException("The Plex sections response had no container.");

        var directories = container.Directory ??
                          (container.Size == 0
                              ? []
                              : throw new InvalidOperationException("The Plex sections response had no section list."));

        // A list shorter than the reported size omits a library, where a duplicate of the item could be.
        if (container.Size is { } sectionCount && sectionCount != directories.Count)
            throw new InvalidOperationException("The Plex sections response did not list every section.");

        List<string> keys = [];

        foreach (var directory in directories)
        {
            if (directory is null || string.IsNullOrWhiteSpace(directory.Type))
                throw new InvalidOperationException("The Plex sections response contained a section without a type.");

            if (!string.Equals(directory.Type, type, StringComparison.Ordinal))
                continue;

            if (!IsDigits(directory.Key))
                throw new InvalidOperationException("The Plex sections response contained an invalid section key.");

            keys.Add(directory.Key!);
        }

        return keys
            .Distinct(StringComparer.Ordinal)
            .ToArray();
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<PlexEpisodeMatch>> FindEpisodesByGuidAsync(
        string sectionKey,
        string episodeGuid,
        CancellationToken cancellationToken = default)
    {
        if (!IsDigits(sectionKey))
            throw new ArgumentException("The Plex section key must contain only digits.", nameof(sectionKey));

        if (!IsGuid(episodeGuid, "episode"))
            throw new ArgumentException("The Plex episode GUID is not of the form plex://episode/<id>.",
                nameof(episodeGuid));

        var items = await SearchByGuidAsync(sectionKey, 4, episodeGuid, "episode search", cancellationToken)
            .ConfigureAwait(false);

        return items
            .Select(item => item is null
                ? new PlexEpisodeMatch(null, null, null)
                : new(item.Guid, item.Type, ParseKey(item.GrandparentRatingKey)))
            .ToArray();
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<PlexMovieMatch>> FindMoviesByGuidAsync(
        string sectionKey,
        string movieGuid,
        CancellationToken cancellationToken = default)
    {
        if (!IsDigits(sectionKey))
            throw new ArgumentException("The Plex section key must contain only digits.", nameof(sectionKey));

        if (!IsGuid(movieGuid, "movie"))
            throw new ArgumentException("The Plex movie GUID is not of the form plex://movie/<id>.", nameof(movieGuid));

        var items = await SearchByGuidAsync(sectionKey, 1, movieGuid, "movie search", cancellationToken)
            .ConfigureAwait(false);

        return items
            .Select(item => item is null
                ? new PlexMovieMatch(null, null, null)
                : new(item.Guid, item.Type, ParseKey(item.RatingKey)))
            .ToArray();
    }

    /// <summary>
    ///     At most two items of one type in one section for a <c>guid</c> filter. Two items are enough to tell one
    ///     match from an ignored or loose filter, without reading a whole library.
    /// </summary>
    private async Task<IReadOnlyList<PlexMetadataItem?>> SearchByGuidAsync(
        string sectionKey,
        int type,
        string guid,
        string name,
        CancellationToken cancellationToken)
    {
        var envelope = await GetAsync<PlexMetadataEnvelope>(
                $"library/sections/{sectionKey}/all?type={type.ToString(CultureInfo.InvariantCulture)}" +
                $"&guid={Uri.EscapeDataString(guid)}&X-Plex-Container-Start=0&X-Plex-Container-Size=2",
                name,
                cancellationToken)
            .ConfigureAwait(false);

        // A missing list is accepted only for an explicitly empty result: anything else is unverified, not "no match".
        var container = envelope?.MediaContainer ??
                        throw new InvalidOperationException($"The Plex {name} response had no container.");

        var items = container.Metadata ??
                    (container.Size == 0
                        ? []
                        : throw new InvalidOperationException($"The Plex {name} response had no item list."));

        // A list that disagrees with the reported size may have dropped a second match.
        if (container.Size is { } itemCount && itemCount != items.Count)
            throw new InvalidOperationException($"The Plex {name} response did not list every item.");

        return items;
    }

    /// <inheritdoc />
    public async Task<PlexShowGuids> GetShowGuidsAsync(int ratingKey, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(ratingKey);

        var envelope = await GetAsync<PlexMetadataEnvelope>(
                $"library/metadata/{ratingKey.ToString(CultureInfo.InvariantCulture)}?includeGuids=1",
                "metadata",
                cancellationToken)
            .ConfigureAwait(false);

        var items = envelope?.MediaContainer?.Metadata ?? [];

        if (items.Count != 1 || items[0] is not { } item || ParseKey(item.RatingKey) is not { } key)
            throw new InvalidOperationException("The Plex metadata response did not contain exactly one item.");

        var guids = (item.Guids ?? [])
            .Select(g => g?.Id)
            .Prepend(item.Guid)
            .Where(g => !string.IsNullOrWhiteSpace(g))
            .Select(g => g!)
            .ToArray();

        return new(key, item.Type, guids);
    }

    private async Task<T?> GetAsync<T>(string requestUri, string name, CancellationToken cancellationToken)
        where T : class
    {
        HttpResponseMessage sent;

        try
        {
            sent = await _httpClient
                .GetAsync(requestUri, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            // A DNS, connection or TLS failure can name the configured host and port: keep only fixed text.
            throw new HttpRequestException($"The Plex {name} request could not be sent.", null, ex.StatusCode);
        }

        using var response = sent;

        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException(
                $"The Plex {name} request failed with HTTP status code {(int)response.StatusCode}.",
                null,
                response.StatusCode);

        try
        {
            await using var content = await response
                .Content
                .ReadAsStreamAsync(cancellationToken)
                .ConfigureAwait(false);

            return await JsonSerializer
                .DeserializeAsync<T>(content, LibrarySerializerOptions, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (JsonException)
        {
            throw new InvalidOperationException($"The Plex {name} response was not valid JSON.");
        }
    }

    private static bool IsDigits(string? value) =>
        !string.IsNullOrEmpty(value) && value.Length <= 10 && value.All(char.IsAsciiDigit);

    private static bool IsGuid(string? value, string kind) =>
        value is not null &&
        Regex.IsMatch(value,
            $"^plex://{kind}/[A-Za-z0-9]{{1,64}}$",
            RegexOptions.CultureInvariant,
            TimeSpan.FromSeconds(1));

    /// <summary>A positive rating key from a JSON string of digits or a JSON number, otherwise null.</summary>
    private static int? ParseKey(JsonElement? element) =>
        element switch
        {
            { ValueKind: JsonValueKind.String } e when IsDigits(e.GetString()) &&
                                                       int.TryParse(e.GetString(),
                                                           NumberStyles.None,
                                                           CultureInfo.InvariantCulture,
                                                           out var key) &&
                                                       key > 0 => key,
            { ValueKind: JsonValueKind.Number } e when e.TryGetInt32(out var key) && key > 0 => key,
            _ => null,
        };

    private void AddHeader(string name, string value)
    {
        if (!_httpClient.DefaultRequestHeaders.TryAddWithoutValidation(name, value))
            throw new OptionsValidationException(nameof(PlexOptions),
                typeof(PlexOptions),
                [$"{name} is not a valid HTTP header value."]);
    }

    private sealed class PlexSectionsEnvelope
    {
        [JsonPropertyName("MediaContainer")]
        public PlexSectionsContainer? MediaContainer { get; init; }
    }

    private sealed class PlexSectionsContainer
    {
        [JsonPropertyName("size")]
        public int? Size { get; init; }

        [JsonPropertyName("Directory")]
        public List<PlexSectionDirectory?>? Directory { get; init; }
    }

    private sealed class PlexSectionDirectory
    {
        [JsonPropertyName("key")]
        public string? Key { get; init; }

        [JsonPropertyName("type")]
        public string? Type { get; init; }
    }

    private sealed class PlexMetadataEnvelope
    {
        [JsonPropertyName("MediaContainer")]
        public PlexMetadataContainer? MediaContainer { get; init; }
    }

    private sealed class PlexMetadataContainer
    {
        [JsonPropertyName("size")]
        public int? Size { get; init; }

        [JsonPropertyName("Metadata")]
        public List<PlexMetadataItem?>? Metadata { get; init; }
    }

    private sealed class PlexMetadataItem
    {
        [JsonPropertyName("ratingKey")]
        public JsonElement? RatingKey { get; init; }

        [JsonPropertyName("grandparentRatingKey")]
        public JsonElement? GrandparentRatingKey { get; init; }

        [JsonPropertyName("type")]
        public string? Type { get; init; }

        [JsonPropertyName("guid")]
        public string? Guid { get; init; }

        [JsonPropertyName("Guid")]
        public List<PlexGuid?>? Guids { get; init; }
    }

    private sealed class PlexGuid
    {
        [JsonPropertyName("id")]
        public string? Id { get; init; }
    }

    private sealed class PlexIdentityEnvelope
    {
        [JsonPropertyName("MediaContainer")]
        public PlexIdentityContainer? MediaContainer { get; init; }
    }

    private sealed class PlexIdentityContainer
    {
        [JsonPropertyName("size")]
        public int Size { get; init; }

        [JsonPropertyName("claimed")]
        public bool Claimed { get; init; }

        [JsonPropertyName("machineIdentifier")]
        public string? MachineIdentifier { get; init; }

        [JsonPropertyName("version")]
        public string? Version { get; init; }
    }
}
