namespace Atom;

/// <summary>
///     Decides which Playwright processes belong to this checkout's browser test runs, so the cleanup after a run leaves
///     other checkouts' runs alone. Several git worktrees on one machine can run the browser suite at the same time, and
///     Chromium itself lives in the machine-wide <c>ms-playwright</c> cache, so only the Playwright driver can be told
///     apart by its path: it runs from the <c>.playwright</c> folder in the test project's own build output. The browser
///     processes are its descendants and are stopped with it.
/// </summary>
/// <remarks>
///     This file uses only the base library and implicit usings, because <c>Cleanarr.E2EHost.Tests</c> compiles it too, to
///     unit-test the selection.
/// </remarks>
internal static class PlaywrightProcessScope
{
    /// <summary>The process name of the Playwright driver, which Microsoft.Playwright runs on its bundled Node.</summary>
    public const string DriverProcessName = "node";

    /// <summary>
    ///     Whether the executable at <paramref name="executablePath" /> is a Playwright driver from this checkout: it lies
    ///     under <paramref name="ownedDirectory" /> (the test project's <c>bin</c> folder) and inside a <c>.playwright</c>
    ///     folder. Both paths must already be full paths; either separator is accepted.
    /// </summary>
    /// <param name="executablePath">The process's executable path, or <see langword="null" /> when it cannot be read.</param>
    /// <param name="ownedDirectory">The build output folder whose drivers belong to this checkout.</param>
    /// <param name="ignoreCase">Compare case-insensitively, as on Windows file systems.</param>
    public static bool IsOwnedDriver(string? executablePath, string ownedDirectory, bool ignoreCase)
    {
        if (string.IsNullOrWhiteSpace(executablePath) || string.IsNullOrWhiteSpace(ownedDirectory))
            return false;

        var comparison = ignoreCase
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        var path = Normalize(executablePath);
        var directory = Normalize(ownedDirectory).TrimEnd('/') + "/";

        if (!path.StartsWith(directory, comparison))
            return false;

        // Only the driver's bundled Node: never the test host or anything else that runs from the build output.
        return path[(directory.Length - 1)..].Contains("/.playwright/", comparison);
    }

    /// <summary>
    ///     Whether to compare paths case-insensitively: on Windows only. A macOS volume may be case-sensitive, where
    ///     <c>Cleanarr</c> and <c>cleanarr</c> can be two checkouts, and stopping another checkout's driver is the failure
    ///     this cleanup exists to avoid, while missing a leftover of our own only leaves it running.
    /// </summary>
    public static bool PlatformIgnoresCase => OperatingSystem.IsWindows();

    private static string Normalize(string path) =>
        path
            .Trim()
            .Replace('\\', '/');
}
