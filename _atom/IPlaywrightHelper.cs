using System.ComponentModel;

namespace Atom;

internal interface IPlaywrightHelper : IBuildAccessor
{
    [ParamDefinition("pw-configuration", "The build configuration to use for browser operations.")]
    string PlaywrightConfiguration => GetParam(() => PlaywrightConfiguration, "Debug");

    [ParamDefinition("pw-scenario", "The browser test scenario to run.")]
    string PlaywrightScenario => GetParam(() => PlaywrightScenario, "All");

    [ParamDefinition("pw-slow-mo-milliseconds", "Delay each Playwright operation by this many milliseconds.")]
    int PlaywrightSlowMoMilliseconds => GetParam(() => PlaywrightSlowMoMilliseconds);

    [ParamDefinition("pw-inspector", "Open the Playwright Inspector during headed inspection.")]
    bool PlaywrightInspector => GetParam(() => PlaywrightInspector);

    async Task RunPlaywrightTest(bool headed, CancellationToken cancellationToken)
    {
        // Leftovers from a crashed earlier run in this checkout would otherwise hold files in the build output.
        StopStrayPlaywrightProcesses();

        await InstallPlaywright(cancellationToken);

        var testProject = Projects.Cleanarr_E2E_Tests.Path(RootedFileSystem);

        var filter = BuildTestFilter(PlaywrightScenario);
        var arguments = $"test {testProject.ToString().Quoted} -c {PlaywrightConfiguration.Quoted}";

        if (!string.IsNullOrEmpty(filter))
            arguments += $" --filter {filter.Quoted}";

        var environment = new Dictionary<string, string?>
        {
            ["CLEANARR_E2E_HEADED"] = headed
                ? "1"
                : "0",
            ["CLEANARR_E2E_SLOWMO_MS"] = headed && PlaywrightSlowMoMilliseconds > 0
                ? PlaywrightSlowMoMilliseconds.ToString(CultureInfo.InvariantCulture)
                : "0",
            ["PWDEBUG"] = headed && PlaywrightInspector
                ? "1"
                : string.Empty,
        };

        // A headed browser needs a display. Linux CI runners have none, so run the suite under a virtual X server
        // there. Playwright's Linux dependency install (--with-deps) provides xvfb-run.
        var runUnderXvfb = headed &&
                           OperatingSystem.IsLinux() &&
                           string.IsNullOrEmpty(System.Environment.GetEnvironmentVariable("DISPLAY"));

        var (fileName, processArguments) = runUnderXvfb
            ? ("xvfb-run", $"--auto-servernum dotnet {arguments}")
            : ("dotnet", arguments);

        // Resolved here and handed to the tests as an absolute path, because the test host runs in the test output
        // directory and would resolve a relative override somewhere else.
        var playwrightArtifactsDirectory = GetPlaywrightArtifactsDirectory();
        environment["CLEANARR_E2E_PLAYWRIGHT_DIRECTORY"] = playwrightArtifactsDirectory;

        var retryLogPath = RootedFileSystem.Path.Combine(playwrightArtifactsDirectory, "no-buffer-space-retries.txt");

        if (RootedFileSystem.File.Exists(retryLogPath))
            RootedFileSystem.File.Delete(retryLogPath);

        try
        {
            await ProcessRunner.RunAsync(new(fileName, processArguments)
                {
                    WorkingDirectory = RootedFileSystem.CurrentDirectory.Path,
                    EnvironmentVariables = environment,
                },
                cancellationToken);
        }
        finally
        {
            StopStrayPlaywrightProcesses();
            ReportNoBufferSpaceRetries(retryLogPath);
        }
    }

    /// <summary>
    ///     The browser tests' Playwright artifact directory, where the test project's <c>NoBufferSpaceRetry</c> writes
    ///     the page loads it retried after Chromium's <c>net::ERR_NO_BUFFER_SPACE</c>. It reads the overrides the way
    ///     the tests' <c>E2EOptions</c> do, resolved against Atom's working directory.
    /// </summary>
    private string GetPlaywrightArtifactsDirectory()
    {
        var artifactsRoot = ReadE2EVariable("CLEANARR_E2E_ARTIFACTS_ROOT") ??
                            RootedFileSystem.Path.Combine(RootedFileSystem.AtomRootDirectory, "artifacts");

        var playwrightDirectory = ReadE2EVariable("CLEANARR_E2E_PLAYWRIGHT_DIRECTORY") ?? "playwright";

        return RootedFileSystem.Path.GetFullPath(RootedFileSystem.Path.Combine(artifactsRoot, playwrightDirectory));
    }

    /// <summary>Reads an E2E setting as the tests' <c>E2EOptions</c> do: blank counts as unset.</summary>
    private static string? ReadE2EVariable(string variable) =>
        System.Environment.GetEnvironmentVariable(variable) is { } value && !string.IsNullOrWhiteSpace(value)
            ? value.Trim()
            : null;

    /// <summary>
    ///     Prints every retried page load as a warning. The tests' own output is not shown for a passing test, so a
    ///     retry that saved one would otherwise leave no trace in the CI log.
    /// </summary>
    private void ReportNoBufferSpaceRetries(string retryLogPath)
    {
        if (!RootedFileSystem.File.Exists(retryLogPath))
            return;

        var entries = RootedFileSystem.File.ReadAllText(retryLogPath);

        if (string.IsNullOrWhiteSpace(entries))
            return;

        Logger.LogWarning(
            "Chromium reported net::ERR_NO_BUFFER_SPACE and these page loads were retried once:{NewLine}{Entries}",
            System.Environment.NewLine,
            entries);
    }

    private static string BuildTestFilter(string scenario)
    {
        var validScenarios = new[]
        {
            "Populated", "Empty", "ProtectedIncomplete", "IntegrationErrors", "Loading", "Automation", "MultiVolume",
            "Isolated",
        };

        var parts = new List<string>();

        if (scenario.Equals("All", StringComparison.OrdinalIgnoreCase)) { }
        else if (validScenarios.Contains(scenario, StringComparer.OrdinalIgnoreCase))
        {
            parts.Add($"FullyQualifiedName~{scenario}");
        }
        else
        {
            throw new StepFailedException(
                $"Unknown scenario '{scenario}'. Expected one of: {string.Join(", ", validScenarios)}, All.");
        }

        return parts.Count == 0
            ? string.Empty
            : string.Join("&", parts);
    }

    /// <summary>Builds the browser test project and installs its pinned Chromium (with OS dependencies on Linux).</summary>
    async Task InstallPlaywright(CancellationToken cancellationToken)
    {
        var testProject = Projects.Cleanarr_E2E_Tests.Path(RootedFileSystem);
        var testProjectDirectory = testProject.Parent!;

        await ProcessRunner.RunAsync(
            new("dotnet", $"build {testProject.ToString().Quoted} -c {PlaywrightConfiguration.Quoted}")
            {
                WorkingDirectory = RootedFileSystem.CurrentDirectory.Path,
                EnvironmentVariables = (Dictionary<string, string?>?)null ?? [],
            },
            cancellationToken);

        var playwrightScript = FindPlaywrightScript(testProjectDirectory, PlaywrightConfiguration);
        var arguments = $"-NoProfile -File {playwrightScript.Quoted} install chromium";

        if (OperatingSystem.IsLinux())
            arguments += " --with-deps";

        await ProcessRunner.RunAsync(new("pwsh", arguments)
            {
                WorkingDirectory = RootedFileSystem.CurrentDirectory.Path,
                EnvironmentVariables = (Dictionary<string, string?>?)null ?? [],
            },
            cancellationToken);
    }

    /// <summary>
    ///     Stops Playwright drivers left running from this checkout's E2E build output, with their browser processes.
    ///     Drivers of runs in other checkouts (other git worktrees) are left alone, because their executables lie outside
    ///     this project's <c>bin</c> folder. Any start time counts, so leftovers from a crashed earlier run are stopped too;
    ///     the price is that two simultaneous runs in the same checkout would stop each other's browsers.
    /// </summary>
    private void StopStrayPlaywrightProcesses()
    {
        var testProjectDirectory = Projects.Cleanarr_E2E_Tests.Path(RootedFileSystem).Parent!;
        // Symlinks are not resolved: a checkout under a symlinked path (on macOS, /var is /private/var) matches nothing,
        // because the driver's executable path is reported resolved. CI checkouts are not under one.
        var ownedDirectory = RootedFileSystem.Path.GetFullPath(RootedFileSystem.Path.Combine(testProjectDirectory, "bin"));

        foreach (var process in Process.GetProcessesByName(PlaywrightProcessScope.DriverProcessName))
            using (process)
            {
                try
                {
                    if (!PlaywrightProcessScope.IsOwnedDriver(process.MainModule?.FileName,
                            ownedDirectory,
                            PlaywrightProcessScope.PlatformIgnoresCase))
                        continue;

                    // The whole tree: Chromium runs from the shared ms-playwright cache, so only its parentage ties it
                    // to this checkout.
                    process.Kill(true);

                    Logger.LogWarning("Stopped stray Playwright driver (PID {ProcessId}) and its browser processes.",
                        process.Id);
                }
                catch (InvalidOperationException) { }
                catch (Win32Exception) { }
                catch (NotSupportedException) { }
                catch (AggregateException exception)
                {
                    // Kill(true) collects the children it could not stop; the run's own result must still stand.
                    Logger.LogWarning("Could not stop every process under Playwright driver (PID {ProcessId}): {Message}",
                        process.Id,
                        exception.Message);
                }
            }
    }

    private string FindPlaywrightScript(string testProjectDirectory, string configuration)
    {
        var fileSystem = RootedFileSystem.FileSystem;
        var configurationDirectory = fileSystem.Path.Combine(testProjectDirectory, "bin", configuration);

        if (!fileSystem.Directory.Exists(configurationDirectory))
            throw new StepFailedException($"No build output found at '{configurationDirectory}'.");

        var script = fileSystem
            .Directory
            .EnumerateFiles(configurationDirectory, "playwright.ps1", SearchOption.AllDirectories)
            .OrderByDescending(fileSystem.File.GetLastWriteTimeUtc)
            .FirstOrDefault();

        return script ??
               throw new StepFailedException(
                   $"Could not find a generated 'playwright.ps1' under '{configurationDirectory}'.");
    }
}
