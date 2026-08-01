namespace Cleanarr.Tmdb;

/// <summary>
///     Configuration for the TMDb (The Movie Database) typed client.
/// </summary>
public sealed class TmdbOptions
{
    /// <summary>
    ///     The absolute base address of the TMDb REST API. Defaults to the public TMDb v3 API.
    /// </summary>
    public string BaseUrl { get; set; } = "https://api.themoviedb.org/3/";

    /// <summary>
    ///     The TMDb API Read Access Token used as an OAuth-style bearer credential. Never store this
    ///     value in source control; supply it through configuration providers or user secrets.
    /// </summary>
    public string AccessToken { get; set; } = string.Empty;

    /// <summary>
    ///     The TMDb v3 API key. Configure either this value or <see cref="AccessToken" />, but not both.
    ///     API keys are sent using TMDb's <c>api_key</c> query parameter.
    /// </summary>
    public string ApiKey { get; set; } = string.Empty;

    /// <summary>
    ///     The ISO 639-1/ISO 3166-1 language tag (for example "en-US") requested for translatable
    ///     fields. Left blank, TMDb falls back to its own default language.
    /// </summary>
    public string Language { get; set; } = "en-US";

    /// <summary>
    ///     The maximum number of additional attempts made after an initial HTTP 429 response before
    ///     giving up on a request. Retries only ever apply to safe GET requests and honor TMDb's
    ///     Retry-After header when present.
    /// </summary>
    public int MaxRateLimitRetries { get; set; } = 2;
}
