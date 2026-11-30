namespace Cleanarr.Application.Requests;

/// <summary>
///     The Seerr run failures both gatherers record, under the one source name that is also the <c>"Seerr"</c>
///     source-timestamp key (README X8). Messages are fixed or come from the Seerr client's own fixed messages, so they
///     never carry a URI, key, title, requester name or Seerr user ID.
/// </summary>
public static class SeerrRequestFailures
{
    /// <summary>The failure source and the source-timestamp key, for movies and TV alike.</summary>
    public const string Source = "Seerr";

    /// <summary>Recorded only while the library's request rule is on, so always <c>Blocking</c>.</summary>
    public static RankingRunSourceFailure NotConfigured(DateTimeOffset occurredUtc) =>
        new()
        {
            Source = Source,
            ErrorMessage = "Seerr is not configured, so request protection cannot be verified.",
            OccurredUtc = occurredUtc,
            Severity = SourceFailureSeverity.Blocking,
        };

    /// <summary>A failed history read.</summary>
    public static RankingRunSourceFailure ReadFailed(
        Exception exception,
        SourceFailureSeverity severity,
        DateTimeOffset occurredUtc) =>
        new()
        {
            Source = Source,
            ErrorMessage = Message(exception),
            OccurredUtc = occurredUtc,
            Severity = severity,
        };

    /// <summary>
    ///     The Seerr client translates every failure into one of these types with a fixed message. Anything else gets
    ///     a fixed message here, so an unexpected exception text can never reach a persisted failure.
    /// </summary>
    private static string Message(Exception exception) =>
        exception is HttpRequestException or InvalidDataException or SeerrNotConfiguredException &&
        exception.Message is { Length: > 0 } message
            ? message
            : "Seerr request history could not be read.";
}
