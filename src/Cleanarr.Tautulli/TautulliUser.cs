namespace Cleanarr.Tautulli;

/// <summary>One validated Tautulli user, reduced to what matching a Seerr requester to a Plex account needs.</summary>
/// <param name="PlexAccountId">
///     Tautulli's <c>user_id</c>: the plex.tv account ID, always positive and unique within one list.
/// </param>
/// <param name="KeepsHistory">
///     Whether Tautulli records this user's plays (<c>keep_history</c>). With it off, Tautulli writes no history for the
///     user, so an absence of plays means nothing.
/// </param>
/// <remarks>
///     The account ID is user activity data: never log it or put it in a message. <see cref="ToString" /> prints neither
///     value. Tautulli's user name, friendly name, email and avatar are never read.
/// </remarks>
public sealed record TautulliUser(long PlexAccountId, bool KeepsHistory)
{
    public override string ToString() => nameof(TautulliUser);
}

internal sealed class TautulliUserRecord
{
    [JsonRequired]
    [JsonPropertyName("user_id")]
    [JsonConverter(typeof(TautulliStrictIntegerConverter))]
    public long UserId { get; init; }

    [JsonRequired]
    [JsonPropertyName("keep_history")]
    [JsonConverter(typeof(TautulliStrictIntegerConverter))]
    public long KeepHistory { get; init; }
}
