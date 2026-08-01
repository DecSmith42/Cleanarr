namespace Cleanarr.Plex;

public sealed class PlexClient : IPlexClient
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);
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

    private void AddHeader(string name, string value)
    {
        if (!_httpClient.DefaultRequestHeaders.TryAddWithoutValidation(name, value))
            throw new OptionsValidationException(nameof(PlexOptions),
                typeof(PlexOptions),
                [$"{name} is not a valid HTTP header value."]);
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
