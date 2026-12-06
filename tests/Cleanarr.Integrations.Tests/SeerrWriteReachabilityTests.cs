namespace Cleanarr.Integrations.Tests;

/// <summary>
///     Design 09 section 12.1: the one Seerr write is reachable only through the client, the E2E fake and the
///     application's clearing code, and nothing in the source can name Seerr's file-deleting route.
/// </summary>
public sealed class SeerrWriteReachabilityTests
{
    [Fact]
    public void TheMediaRecordDelete_IsReferencedOnlyByTheClientTheFakeAndTheClearingCode()
    {
        var source = SourceDirectory();

        string[] allowed =
        [
            Path.Combine("Cleanarr.E2EHost", "Fakes", "FakeSeerrClient.cs"),
            Path.Combine("Cleanarr.Application", "Deletion", "SeerrClearFollowUp.cs"),
        ];

        var callers = SourceFiles(source)
            .Select(path => Path.GetRelativePath(source, path))
            .Where(path => !path.StartsWith("Cleanarr.Seerr" + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            .Where(path => !allowed.Contains(path))
            .Where(path => File
                .ReadAllText(Path.Combine(source, path))
                .Contains(nameof(ISeerrClient.DeleteMediaRecordAsync), StringComparison.Ordinal))
            .ToList();

        Assert.Empty(callers);
    }

    [Fact]
    public void NoSource_NamesSeerrsFileDeletingRoute()
    {
        var source = SourceDirectory();

        var offenders = SourceFiles(source)
            .Where(path =>
            {
                var text = File.ReadAllText(path);

                return text.Contains("media/{0}/file", StringComparison.OrdinalIgnoreCase) ||
                       text.Contains("/file\"", StringComparison.OrdinalIgnoreCase);
            })
            .Select(path => Path.GetRelativePath(source, path))
            .ToList();

        Assert.Empty(offenders);
    }

    [Fact]
    public void TheSeerrClient_BuildsExactlyOneDelete_ForTheBareRecordRoute()
    {
        var seerr = Path.Combine(SourceDirectory(), "Cleanarr.Seerr");
        var client = File.ReadAllText(Path.Combine(seerr, "SeerrClient.cs"));

        // One DELETE request is built, and only as a message: no DeleteAsync shortcut with another path.
        Assert.Equal(1, Count(client, "new HttpRequestMessage(HttpMethod.Delete"));
        Assert.Equal(0, Count(client, "DeleteAsync("));

        // The record path is one literal, and the ID is its last segment: nothing is appended after it.
        Assert.Equal(1, Count(client, "\"api/v1/media/\""));
        Assert.Contains("string.Concat(\"api/v1/media/\", mediaId.ToString(CultureInfo.InvariantCulture));",
            client,
            StringComparison.Ordinal);

        // No Seerr source can spell the suffix another way: no "file" literal, and no literal that ends in or starts
        // with a file segment. Comments may name the route, to warn against it; code may not.
        foreach (var path in SourceFiles(seerr))
        {
            var text = string.Join('\n',
                File
                    .ReadAllLines(path)
                    .Where(line => !line
                        .TrimStart()
                        .StartsWith("//", StringComparison.Ordinal)));

            Assert.DoesNotContain("\"file\"", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("\"/file", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("/file\"", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("}/file", text, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static int Count(string text, string value)
    {
        var count = 0;

        for (var index = text.IndexOf(value, StringComparison.Ordinal);
             index >= 0;
             index = text.IndexOf(value, index + value.Length, StringComparison.Ordinal))
            count++;

        return count;
    }

    private static IEnumerable<string> SourceFiles(string source) =>
        Directory
            .EnumerateFiles(source, "*.*", SearchOption.AllDirectories)
            .Where(path => path.EndsWith(".cs", StringComparison.Ordinal) ||
                           path.EndsWith(".razor", StringComparison.Ordinal))
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}",
                               StringComparison.Ordinal) &&
                           !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}",
                               StringComparison.Ordinal));

    private static string SourceDirectory()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Cleanarr.slnx")))
                return Path.Combine(directory.FullName, "src");
        }

        throw new DirectoryNotFoundException("The repository root was not found above the test output.");
    }
}
