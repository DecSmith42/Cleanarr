namespace Cleanarr.Application.Requests;

/// <summary>
///     Builds the "Seerr requests" sentence in the ranking details (design 03 §6.5). The requester name comes only from
///     the in-memory <see cref="ISeerrRequesterDirectory" /> entry for the run being shown, never from persisted data.
/// </summary>
public static class SeerrRequestDescription
{
    /// <summary>The text when the item's request history was unavailable, incomplete or not gathered.</summary>
    public const string Unavailable = "Request history unavailable for this ranking.";

    /// <summary>The text when the complete history holds no counted request for the item.</summary>
    public const string NoRequests = "No Seerr requests.";

    /// <summary>The text that replaces the requester when the directory has nothing for this run, as after a restart.</summary>
    public const string RequesterAfterNextRun = "Requester shown after the next ranking run.";

    /// <summary>Describes one item's requests.</summary>
    /// <param name="requestCount">The snapshot's counted requests; null when history was unavailable.</param>
    /// <param name="latestRequestedUtc">The snapshot's latest counted request time.</param>
    /// <param name="requester">The directory entry for this item in the run being shown, or null.</param>
    /// <param name="formatDate">Formats the request date for display.</param>
    public static string Describe(
        int? requestCount,
        DateTimeOffset? latestRequestedUtc,
        SeerrRequestDisplay? requester,
        Func<DateTimeOffset, string> formatDate)
    {
        ArgumentNullException.ThrowIfNull(formatDate);

        if (requestCount is not { } count || count < 0)
            return Unavailable;

        if (count == 0)
            return NoRequests;

        // A positive count always has a date; treat anything else as unreadable rather than inventing one.
        if (latestRequestedUtc is not { } latest)
            return Unavailable;

        var requests = count == 1
            ? "1 request"
            : string.Create(CultureInfo.InvariantCulture, $"{count} requests");

        return requester is null
            ? $"Last requested {formatDate(latest)}; {requests}. {RequesterAfterNextRun}"
            : $"Last requested {formatDate(latest)} by {RequesterLabel(requester)}; {requests}.";
    }

    /// <summary>
    ///     The requester's usable display name, else "Seerr user #id". The directory already holds null for a blank or
    ///     email-shaped name; this checks again so an email can never be shown.
    /// </summary>
    public static string RequesterLabel(SeerrRequestDisplay requester)
    {
        ArgumentNullException.ThrowIfNull(requester);

        if (!string.IsNullOrWhiteSpace(requester.RequesterDisplayName) &&
            !requester.RequesterDisplayName.Contains('@', StringComparison.Ordinal))
            return requester.RequesterDisplayName.Trim();

        return requester.RequesterId is { } id
            ? string.Create(CultureInfo.InvariantCulture, $"Seerr user #{id}")
            : "an unknown Seerr user";
    }
}
