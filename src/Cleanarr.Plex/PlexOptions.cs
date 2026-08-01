namespace Cleanarr.Plex;

public sealed class PlexOptions
{
    public string BaseUrl { get; set; } = string.Empty;

    public string Token { get; set; } = string.Empty;

    public string ClientIdentifier { get; set; } = string.Empty;

    public string Product { get; set; } = string.Empty;

    public string Version { get; set; } = string.Empty;
}
