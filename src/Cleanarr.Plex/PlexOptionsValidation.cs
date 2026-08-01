namespace Cleanarr.Plex;

internal static class PlexOptionsValidation
{
    internal static IReadOnlyCollection<string> GetFailures(PlexOptions options)
    {
        List<string> failures = [];

        if (!TryGetBaseUri(options.BaseUrl, out _))
            failures.Add(
                $"{nameof(PlexOptions.BaseUrl)} must be an absolute HTTP or HTTPS URL without a query or fragment.");

        AddHeaderFailure(failures, options.Token, nameof(PlexOptions.Token));
        AddHeaderFailure(failures, options.ClientIdentifier, nameof(PlexOptions.ClientIdentifier));
        AddHeaderFailure(failures, options.Product, nameof(PlexOptions.Product));
        AddHeaderFailure(failures, options.Version, nameof(PlexOptions.Version));

        return failures;
    }

    internal static Uri NormalizeBaseUrl(string baseUrl)
    {
        _ = TryGetBaseUri(baseUrl, out var uri);

        UriBuilder builder = new(uri!)
        {
            Path = $"{uri!.AbsolutePath.TrimEnd('/')}/",
        };

        return builder.Uri;
    }

    private static bool TryGetBaseUri(string? value, out Uri? uri)
    {
        var parsed = Uri.TryCreate(value, UriKind.Absolute, out uri);

        return parsed &&
               (uri!.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) &&
               !string.IsNullOrEmpty(uri.Host) &&
               string.IsNullOrEmpty(uri.Query) &&
               string.IsNullOrEmpty(uri.Fragment);
    }

    private static void AddHeaderFailure(List<string> failures, string? value, string name)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            failures.Add($"{name} is required.");

            return;
        }

        if (value.Contains('\r', StringComparison.Ordinal) || value.Contains('\n', StringComparison.Ordinal))
            failures.Add($"{name} must not contain line breaks.");
    }
}
