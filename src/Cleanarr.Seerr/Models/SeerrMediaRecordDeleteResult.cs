namespace Cleanarr.Seerr.Models;

/// <summary>
///     What Seerr answered to one <see cref="ISeerrClient.DeleteMediaRecordAsync" /> with a success status. Every other
///     answer is an exception: an error status is an <see cref="HttpRequestException" /> that keeps its
///     <see cref="HttpRequestException.StatusCode" />, and a redirect is an <see cref="InvalidDataException" />.
/// </summary>
public enum SeerrMediaRecordDeleteResult
{
    /// <summary>
    ///     Seerr answered 204. It removed the record, or the record was already gone: Seerr answers 204 for both. For a
    ///     blocklisted record Seerr also answers 204, but keeps the record and only resets its service data (design 09
    ///     section 2.1).
    /// </summary>
    Deleted = 1,

    /// <summary>
    ///     Seerr answered another 2xx status. Seerr's handler never does, so the request may have reached something
    ///     else, and a caller must not treat it as cleared.
    /// </summary>
    UnexpectedSuccess = 2,
}
