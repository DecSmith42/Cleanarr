namespace Cleanarr.E2E.Tests.Infrastructure;

/// <summary>
///     Locates the repository root from the test output directory so artifacts land in a predictable
///     <c>artifacts\playwright</c> folder regardless of the configuration or target framework the tests
///     were built into.
/// </summary>
internal static class RepositoryLocator
{
    private const string SolutionFileName = "Cleanarr.slnx";

    /// <summary>
    ///     Walks up from the test assembly's directory until the solution file is found. Falls back to the
    ///     assembly directory when the tests are executed from a copied/published layout.
    /// </summary>
    public static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, SolutionFileName)))
                return directory.FullName;

            directory = directory.Parent;
        }

        return AppContext.BaseDirectory;
    }
}
