using System.Text.Json;
using System.Text.Json.Serialization;

namespace Cleanarr.E2E.Tests.Infrastructure;

/// <summary>The files captured for a single browser session.</summary>
public sealed record ArtifactFiles
{
    /// <summary>Relative path of the full-page PNG screenshot, if captured.</summary>
    public string? Screenshot { get; init; }

    /// <summary>Relative path of the rendered page HTML, if captured.</summary>
    public string? Html { get; init; }

    /// <summary>Relative path of the Playwright trace ZIP, if retained.</summary>
    public string? Trace { get; init; }

    /// <summary>Relative path of the sanitized console log.</summary>
    public string? Console { get; init; }

    /// <summary>Relative path of the uncaught page-error log.</summary>
    public string? PageErrors { get; init; }

    /// <summary>Relative path of the sanitized failed-request log.</summary>
    public string? RequestFailures { get; init; }

    /// <summary>Relative path of the socket pressure snapshot, when <c>ERR_NO_BUFFER_SPACE</c> was seen.</summary>
    public string? SocketPressure { get; init; }
}

/// <summary>A machine-readable description of one captured browser session.</summary>
public sealed record ArtifactManifestEntry
{
    /// <summary>The xUnit test method the session belongs to.</summary>
    public required string Test { get; init; }

    /// <summary>The E2E scenario the host was seeded with.</summary>
    public required string Scenario { get; init; }

    /// <summary>The route that was reviewed.</summary>
    public required string Route { get; init; }

    /// <summary>The viewport the session ran at.</summary>
    public required string Viewport { get; init; }

    /// <summary>When the session started, in UTC ISO-8601.</summary>
    public required string StartedUtc { get; init; }

    /// <summary>When the session finished, in UTC ISO-8601.</summary>
    public required string CompletedUtc { get; init; }

    /// <summary><c>passed</c>, <c>failed</c>, or <c>retried</c> for a page load discarded by <see cref="NoBufferSpaceRetry" />.</summary>
    public required string Result { get; init; }

    /// <summary>Number of console errors that were not expected by the test.</summary>
    public required int UnexpectedConsoleErrors { get; init; }

    /// <summary>Number of uncaught page errors.</summary>
    public required int PageErrors { get; init; }

    /// <summary>Number of request failures that were not expected by the test.</summary>
    public required int UnexpectedRequestFailures { get; init; }

    /// <summary>The loopback base address the host was bound to.</summary>
    public required string BaseAddress { get; init; }

    /// <summary>The artifact directory, relative to the Playwright artifact root.</summary>
    public required string Directory { get; init; }

    /// <summary>The captured files.</summary>
    public required ArtifactFiles Files { get; init; }
}

/// <summary>
///     Writes per-session artifact files and maintains the aggregate <c>manifest.json</c> index under the
///     configured Playwright artifact directory. Every value written here has already been sanitized:
///     authorization headers and cookies are never captured, and URLs are redacted before being recorded.
/// </summary>
internal static class ArtifactWriter
{
    private static readonly Lock ManifestLock = new();
    private static readonly List<ArtifactManifestEntry> Entries = [];

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>Creates (and returns) the directory a session's artifacts belong in.</summary>
    public static string CreateSessionDirectory(string scenario, string testName, string route, string viewport)
    {
        var name = Sanitize($"{testName}_{AppRoutes.GetArtifactName(route)}_{viewport}");
        var directory = Path.Combine(E2EOptions.Current.PlaywrightArtifactsDirectory, Sanitize(scenario), name);

        Directory.CreateDirectory(directory);

        return directory;
    }

    /// <summary>Writes <paramref name="lines" /> to <paramref name="path" />, or writes a placeholder when empty.</summary>
    public static async Task WriteLinesAsync(string path, IEnumerable<string> lines)
    {
        var materialized = lines.ToList();

        var content = materialized.Count == 0
            ? "(none)"
            : string.Join(Environment.NewLine, materialized);

        await File
            .WriteAllTextAsync(path, content)
            .ConfigureAwait(false);
    }

    /// <summary>Writes the per-session manifest and refreshes the aggregate index.</summary>
    public static async Task WriteManifestAsync(string sessionDirectory, ArtifactManifestEntry entry)
    {
        var json = JsonSerializer.Serialize(entry, JsonOptions);

        await File
            .WriteAllTextAsync(Path.Combine(sessionDirectory, "manifest.json"), json)
            .ConfigureAwait(false);

        List<ArtifactManifestEntry> snapshot;

        lock (ManifestLock)
        {
            Entries.Add(entry);
            snapshot = [.. Entries];
        }

        var indexPath = Path.Combine(E2EOptions.Current.PlaywrightArtifactsDirectory, "manifest.json");
        var indexJson = JsonSerializer.Serialize(snapshot, JsonOptions);

        try
        {
            await File
                .WriteAllTextAsync(indexPath, indexJson)
                .ConfigureAwait(false);
        }
        catch (IOException)
        {
            // Best effort: the aggregate index is a convenience view; the per-session manifest above is
            // authoritative and must never be lost to a transient write conflict.
        }
    }

    /// <summary>
    ///     Characters that are invalid in a path segment on any supported OS or in a GitHub Actions artifact path.
    ///     <see cref="Path.GetInvalidFileNameChars" /> alone is not enough: on Linux it allows <c>?</c>, <c>:</c> and
    ///     similar characters, which Windows and artifact upload reject.
    /// </summary>
    private static readonly char[] PortableInvalidCharacters = ['"', ':', '<', '>', '|', '*', '?', '\\', '/'];

    /// <summary>Makes <paramref name="value" /> safe to use as a single path segment on any OS.</summary>
    public static string Sanitize(string value)
    {
        var invalid = Path.GetInvalidFileNameChars();

        var characters = value
            .Select(character => invalid.Contains(character) ||
                                 PortableInvalidCharacters.Contains(character) ||
                                 char.IsWhiteSpace(character) ||
                                 char.IsControl(character)
                ? '-'
                : character)
            .ToArray();

        return new(characters);
    }
}
