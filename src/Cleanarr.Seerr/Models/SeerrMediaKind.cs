namespace Cleanarr.Seerr.Models;

/// <summary>
///     What a Seerr request is for. A movie request's TMDb ID is a TMDb movie ID; a TV request's is a TMDb TV ID. The
///     two are separate namespaces.
/// </summary>
public enum SeerrMediaKind
{
    Movie,
    Tv,
}
