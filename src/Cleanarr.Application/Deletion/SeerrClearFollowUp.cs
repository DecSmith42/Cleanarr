namespace Cleanarr.Application.Deletion;

/// <summary>
///     The Seerr clear a management service may hand <see cref="DeletionAuditor" /> for a movie or whole-series attempt
///     (design 09 section 9). The auditor runs it only when the attempt's <c>Deleted</c> outcome was written, the policy
///     revalidation loaded has the clear flag on, and <see cref="SeerrConfigured" /> is true. Its result never changes the
///     attempt's outcome. A season attempt has no slot for it.
/// </summary>
public sealed class SeerrClearFollowUp
{
    /// <param name="seerrConfigured">Whether Seerr is configured; when it is not, the auditor writes nothing.</param>
    /// <param name="resolveAsync">
    ///     Read-only resolution, given the caller's token (the lease's stop token on the automated path). It returns a
    ///     plan or a Skipped or Failed result; a throw is Failed with its category. It must send nothing.
    /// </param>
    /// <param name="sendAsync">
    ///     Sends the one <c>DELETE api/v1/media/{id}</c> for the planned media ID with no cancellation token, so a sent
    ///     request is never abandoned. A throw is classified by
    ///     <see cref="SeerrClearResolver.CategorizeSendFailure" />.
    /// </param>
    public SeerrClearFollowUp(
        bool seerrConfigured,
        Func<SeerrClearRequest, CancellationToken, Task<SeerrClearResolution>> resolveAsync,
        Func<int, Task<SeerrMediaRecordDeleteResult>> sendAsync)
    {
        ArgumentNullException.ThrowIfNull(resolveAsync);
        ArgumentNullException.ThrowIfNull(sendAsync);

        SeerrConfigured = seerrConfigured;
        ResolveAsync = resolveAsync;
        SendAsync = sendAsync;
    }

    public bool SeerrConfigured { get; }

    public Func<SeerrClearRequest, CancellationToken, Task<SeerrClearResolution>> ResolveAsync { get; }

    public Func<int, Task<SeerrMediaRecordDeleteResult>> SendAsync { get; }

    /// <summary>
    ///     The production clear: <see cref="SeerrClearResolver" /> over <paramref name="client" />, and the client's one
    ///     write sent with no cancellation token. This is the only application code that calls the write.
    /// </summary>
    public static SeerrClearFollowUp For(ISeerrClient client)
    {
        ArgumentNullException.ThrowIfNull(client);

        var resolver = new SeerrClearResolver(client);

        return new(client.IsConfigured,
            resolver.ResolveAsync,
            mediaId => client.DeleteMediaRecordAsync(mediaId, CancellationToken.None));
    }
}
