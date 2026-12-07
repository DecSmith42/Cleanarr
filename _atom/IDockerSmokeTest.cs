using System.ComponentModel;
using System.Formats.Tar;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Atom;

/// <summary>
///     The Docker image smoke test (design 01, section 8.2, steps 1-6 and 9-10). It loads the <c>BuildDocker</c> archive
///     and checks the image's metadata and content, that it refuses to start on each startup-validation fault, that a
///     complete synthetic configuration serves <c>/login</c> and signs in, and that it stops cleanly. Every value it passes
///     to the image is generated here, so it can never load live keys. Values reach the containers through env files,
///     never command lines, and are never printed.
/// </summary>
internal partial interface IDockerSmokeTest : IBuildAccessor
{
    private const string ArchiveName = "cleanarr.tar.gz";
    private const string ArtifactName = "Cleanarr-docker";
    private const string Username = "smoke-admin";
    private const int ContainerPort = 8080;
    private const string AppUserId = "1654";

    /// <summary>
    ///     Whether the image starts with the default <c>Data Source=cleanarr.db</c>, relative to <c>/app</c>, and no data
    ///     mount. Observed on the .NET 11 <c>aspnet</c> base image. If a base-image change flips it, this check fails, so
    ///     the README's container instructions are reviewed with it.
    /// </summary>
    private const bool DefaultDatabaseIsWritable = false;

    private static readonly TimeSpan FailClosedTimeout = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan ReadyTimeout = TimeSpan.FromSeconds(90);
    private static readonly TimeSpan CommandTimeout = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan StopGracePeriod = TimeSpan.FromSeconds(30);

    /// <summary>The stop_grace_period in the Compose sample.</summary>
    private static readonly TimeSpan ComposeStopGracePeriod = TimeSpan.FromSeconds(45);

    [ParamDefinition("docker-image", "The Docker image name to build.")]
    string DockerImageName => GetParam(() => DockerImageName, "cleanarr");

    [ParamDefinition("docker-tag", "The Docker image tag to build.")]
    string DockerImageTag => GetParam(() => DockerImageTag, "latest");

    async Task RunDockerSmokeTest(CancellationToken cancellationToken)
    {
        var fileSystem = RootedFileSystem.FileSystem;
        var archive = FindDockerArchive();
        var image = $"{DockerImageName}:{DockerImageTag}";
        var runId = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(4));
        var workDirectory = fileSystem.Path.Combine(fileSystem.Path.GetTempPath(), $"cleanarr-smoke-{runId}");
        var containers = new List<string>();
        var loaded = false;

        fileSystem.Directory.CreateDirectory(workDirectory);

        // Generated per run, held in memory, and never printed.
        var password = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        var secrets = new List<string> { password };

        var smoke = new SmokeRun(this, image, runId, workDirectory, containers, secrets);

        try
        {
            Logger.LogInformation("Loading the Docker image archive.");
            await smoke.DockerOrFailAsync(["load", "--input", archive], CommandTimeout, cancellationToken);
            loaded = true;

            Logger.LogInformation("Checking the image metadata.");
            await smoke.CheckMetadataAsync(cancellationToken);

            Logger.LogInformation("Checking the image content.");
            await smoke.CheckContentAsync(cancellationToken);

            Logger.LogInformation("Generating a synthetic password hash with the image's own command.");
            var hash = await smoke.HashPasswordAsync(password, cancellationToken);
            secrets.Add(hash);

            foreach (var failClosedCase in FailClosedCases(hash))
            {
                Logger.LogInformation("Checking that the image refuses to start: case {Case}.", failClosedCase.Name);
                await smoke.CheckFailsClosedAsync(failClosedCase, cancellationToken);
            }

            Logger.LogInformation("Starting the image with a complete synthetic configuration.");
            await smoke.CheckPositiveStartAsync(hash, password, cancellationToken);

            Logger.LogInformation("Checking whether the default database path is writable.");
            await smoke.CheckDefaultDatabaseAsync(hash, cancellationToken);

            Logger.LogInformation("Checking and starting the Compose sample.");
            await smoke.CheckComposeSampleAsync(
                fileSystem.Path.Combine(RootedFileSystem.AtomRootDirectory, "deploy", "compose", "compose.yaml"),
                hash,
                password,
                cancellationToken);
        }
        finally
        {
            foreach (var project in smoke.ComposeProjects)
                await smoke.DockerAsync([..project, "down", "--volumes", "--remove-orphans"],
                    CommandTimeout,
                    CancellationToken.None);

            foreach (var container in containers)
                await smoke.DockerAsync(["rm", "--force", container], CommandTimeout, CancellationToken.None);

            if (loaded)
                await smoke.DockerAsync(["image", "rm", "--force", image], CommandTimeout, CancellationToken.None);

            try
            {
                fileSystem.Directory.Delete(workDirectory, true);
            }
            catch (IOException exception)
            {
                Logger.LogWarning("Could not delete the smoke test directory: {Message}", exception.Message);
            }
            catch (UnauthorizedAccessException exception)
            {
                Logger.LogWarning("Could not delete the smoke test directory: {Message}", exception.Message);
            }
        }
    }

    /// <summary>The archive the <c>BuildDocker</c> artifact delivered, or, for a local run, the one it just published.</summary>
    private string FindDockerArchive()
    {
        var fileSystem = RootedFileSystem.FileSystem;

        string[] candidates =
        [
            fileSystem.Path.Combine(RootedFileSystem.AtomArtifactsDirectory, ArtifactName, ArchiveName),
            fileSystem.Path.Combine(RootedFileSystem.AtomPublishDirectory, ArtifactName, ArchiveName),
        ];

        return candidates.FirstOrDefault(fileSystem.File.Exists) ??
               throw new StepFailedException(
                   $"No Docker image archive found. Run BuildDocker first. Looked in: {string.Join(", ", candidates)}");
    }

    private static IEnumerable<FailClosedCase> FailClosedCases(string hash)
    {
        Dictionary<string, string> Auth(string? passwordHash = null) =>
            new()
            {
                ["Auth__Username"] = Username,
                ["Auth__PasswordHash"] = passwordHash ?? hash,
            };

        yield return new("a", [], "Auth:Username is not set");

        yield return new("b",
            new()
            {
                ["Auth__Username"] = Username,
            },
            "Auth:PasswordHash is not set");

        yield return new("c", Auth("not-a-hash"), "Auth:PasswordHash is not a valid password hash");
        yield return new("d", new(Auth()) { ["AllowedHosts"] = "*" }, "disables host filtering");
        yield return new("e", new(Auth()) { ["AllowedHosts"] = "localhost;*" }, "disables host filtering");
        yield return new("f", new(Auth()) { ["AllowedHosts"] = "" }, "AllowedHosts is not set");

        yield return new("g",
            new(Auth()) { ["ReverseProxy__TrustedProxies"] = "0.0.0.0/0" },
            "ReverseProxy:TrustedProxies");

        yield return new("h",
            new(Auth()) { ["Automation__AllowExecution"] = "yes" },
            "Automation:AllowExecution must be true or false");

        // A chat ID with no bot token configures the Telegram channel half way, which stops startup naming the key.
        yield return new("i",
            new(Auth()) { ["Notifications__Telegram__ChatId"] = "-1001234567890" },
            "Notifications:Telegram:BotToken is not set");
    }

    /// <summary>Every integration key the application validates at start, with synthetic values that go nowhere.</summary>
    private static Dictionary<string, string> SyntheticIntegrations(string runId) =>
        new()
        {
            ["AllowedHosts"] = "localhost;127.0.0.1",
            ["Telemetry__Enabled"] = "false",
            ["Ranking__RunOnStartup"] = "false",
            ["Radarr__BaseUrl"] = "http://radarr.invalid/",
            ["Radarr__ApiKey"] = $"synthetic-radarr-{runId}",
            ["Sonarr__BaseUrl"] = "http://sonarr.invalid/",
            ["Sonarr__ApiKey"] = $"synthetic-sonarr-{runId}",
            ["Plex__BaseUrl"] = "http://plex.invalid/",
            ["Plex__Token"] = $"synthetic-plex-{runId}",
            ["Plex__ClientIdentifier"] = $"synthetic-client-{runId}",
            ["Plex__Product"] = "Cleanarr smoke test",
            ["Plex__Version"] = "0.0.0",
            ["Tautulli__BaseUrl"] = "http://tautulli.invalid/",
            ["Tautulli__ApiKey"] = $"synthetic-tautulli-{runId}",
            ["Tmdb__ApiKey"] = $"synthetic-tmdb-{runId}",
        };

    private sealed record FailClosedCase(string Name, Dictionary<string, string> Settings, string ExpectedFragment);

    private sealed record DockerResult(int ExitCode, string Output, string Error, bool TimedOut)
    {
        public bool Succeeded =>
            !TimedOut && ExitCode == 0;
    }

    /// <summary>The state of one smoke-test run: the image under test, its containers, and the values to keep secret.</summary>
    private sealed partial class SmokeRun(
        IDockerSmokeTest build,
        string image,
        string runId,
        string workDirectory,
        List<string> containers,
        List<string> secrets)
    {
        private int _containerCount;

        /// <summary>The <c>docker compose</c> arguments that select each project this run started, for cleanup.</summary>
        public List<string[]> ComposeProjects { get; } = [];

        private System.IO.Abstractions.IFileSystem FileSystem =>
            build.RootedFileSystem.FileSystem;

        public async Task CheckMetadataAsync(CancellationToken cancellationToken)
        {
            var inspect = await DockerOrFailAsync(["image", "inspect", image], CommandTimeout, cancellationToken);

            using var document = JsonDocument.Parse(inspect.Output);
            var config = document.RootElement[0].GetProperty("Config");

            var user = config.TryGetProperty("User", out var userElement) ? userElement.GetString() : null;

            if (user is not (AppUserId or "app"))
                Fail($"The image runs as user '{user}', not {AppUserId}.");

            if (!config.TryGetProperty("ExposedPorts", out var ports) ||
                !ports.TryGetProperty($"{ContainerPort}/tcp", out _))
                Fail($"The image does not expose {ContainerPort}/tcp.");

            var environment = config
                .GetProperty("Env")
                .EnumerateArray()
                .Select(entry => entry.GetString() ?? "")
                .ToList();

            foreach (var required in new[] { $"ASPNETCORE_HTTP_PORTS={ContainerPort}", "DOTNET_RUNNING_IN_CONTAINER=true" })
                if (!environment.Contains(required, StringComparer.Ordinal))
                    Fail($"The image environment does not set {required}.");

            // Design 02 refuses ForwardedHeaders_Enabled at startup, so a base image that set either would never start.
            foreach (var refused in new[] { "ASPNETCORE_FORWARDEDHEADERS_ENABLED", "DOTNET_FORWARDEDHEADERS_ENABLED" })
                if (environment.Any(entry => entry.StartsWith($"{refused}=", StringComparison.OrdinalIgnoreCase)))
                    Fail($"The image environment sets {refused}.");

            var workingDirectory = config.TryGetProperty("WorkingDir", out var directory) ? directory.GetString() : null;

            if (workingDirectory?.TrimEnd('/') != "/app")
                Fail($"The image working directory is '{workingDirectory}', not /app.");
        }

        public async Task CheckContentAsync(CancellationToken cancellationToken)
        {
            var name = NextContainerName();
            containers.Add(name);
            await DockerOrFailAsync(["create", "--name", name, image], CommandTimeout, cancellationToken);

            var exportPath = FileSystem.Path.Combine(workDirectory, "image.tar");
            await DockerOrFailAsync(["export", "--output", exportPath, name], CommandTimeout, cancellationToken);

            var entries = new List<string>();

            await using (var stream = FileSystem.File.OpenRead(exportPath))
            await using (var reader = new TarReader(stream))
                while (await reader.GetNextEntryAsync(cancellationToken: cancellationToken) is { } entry)
                    entries.Add(entry.Name.TrimStart('.', '/'));

            FileSystem.File.Delete(exportPath);

            if (entries.Any(entry => entry == "appsettings.Development.json" ||
                                     entry.EndsWith("/appsettings.Development.json", StringComparison.Ordinal)))
                Fail("The image contains appsettings.Development.json.");

            if (entries.Any(entry => entry.StartsWith("app/", StringComparison.Ordinal) &&
                                     entry.EndsWith(".db", StringComparison.OrdinalIgnoreCase)))
                Fail("The image contains a database file under /app.");

            if (!entries.Contains("app/appsettings.json", StringComparer.Ordinal))
                Fail("The image does not contain /app/appsettings.json.");
        }

        public async Task<string> HashPasswordAsync(string password, CancellationToken cancellationToken)
        {
            // Named and registered like every other container: if the CLI times out or is cancelled, killing it does
            // not stop the container, so the cleanup in RunDockerSmokeTest must be able to remove it.
            var name = NextContainerName();
            containers.Add(name);

            var result = await DockerAsync(["run", "--rm", "-i", "--name", name, "--network", "none", image, "hash-password"],
                CommandTimeout,
                cancellationToken,
                password);

            var hash = result.Output.Trim();

            if (!result.Succeeded || hash.Length == 0 || hash.Contains('\n'))
                Fail($"hash-password did not print one hash (exit code {result.ExitCode}). {result.Error}");

            return hash;
        }

        public async Task CheckFailsClosedAsync(FailClosedCase failClosedCase, CancellationToken cancellationToken)
        {
            var dataDirectory = CreateDataDirectory($"data-{failClosedCase.Name}");
            var port = FreeLoopbackPort();
            var settings = new Dictionary<string, string>(SyntheticIntegrations(runId))
            {
                ["ConnectionStrings__Cleanarr"] = "Data Source=/data/cleanarr.db",
            };

            foreach (var (key, value) in failClosedCase.Settings)
                settings[key] = value;

            var name = await StartAsync(settings, port, dataDirectory, cancellationToken);
            using var http = HttpClientFor(port);
            var answered = false;
            var stopwatch = Stopwatch.StartNew();

            // A TCP connect proves nothing: Docker's userland proxy accepts on a published port while the container
            // exists. Only an HTTP response would mean the application started.
            while (await IsRunningAsync(name, cancellationToken))
            {
                if (stopwatch.Elapsed > FailClosedTimeout)
                    Fail($"Case {failClosedCase.Name}: the container was still running after {FailClosedTimeout.TotalSeconds} seconds.",
                        await LogsAsync(name));

                answered |= await TryGetAsync(http, "/login", cancellationToken) is not null;

                await Task.Delay(TimeSpan.FromMilliseconds(250), cancellationToken);
            }

            var exitCode = await ExitCodeAsync(name, cancellationToken);
            var logs = await LogsAsync(name);
            var configured = failClosedCase.Settings.Values.Where(value => value.Length > 3).ToList();

            if (exitCode == 0)
                Fail($"Case {failClosedCase.Name}: the container exited with code 0.", logs);

            if (answered)
                Fail($"Case {failClosedCase.Name}: the application answered HTTP before exiting.", logs);

            if (!logs.Contains("Cleanarr will not start", StringComparison.Ordinal) ||
                !logs.Contains(failClosedCase.ExpectedFragment, StringComparison.Ordinal))
                Fail($"Case {failClosedCase.Name}: the log does not name the expected refusal.", logs);

            if (configured.Concat(SyntheticIntegrations(runId).Values.Where(value => value.Contains(runId, StringComparison.Ordinal)))
                .Any(value => logs.Contains(value, StringComparison.Ordinal)))
                Fail($"Case {failClosedCase.Name}: the log contains a configured value.");

            if (FileSystem.Directory.EnumerateFileSystemEntries(dataDirectory).Any())
                Fail($"Case {failClosedCase.Name}: the data directory is not empty, so the database was created.");
        }

        public async Task CheckPositiveStartAsync(string hash, string password, CancellationToken cancellationToken)
        {
            var dataDirectory = CreateDataDirectory("data-positive");
            var port = FreeLoopbackPort();
            var settings = new Dictionary<string, string>(SyntheticIntegrations(runId))
            {
                ["ConnectionStrings__Cleanarr"] = "Data Source=/data/cleanarr.db",
                ["Auth__Username"] = Username,
                ["Auth__PasswordHash"] = hash,
            };

            var name = await StartAsync(settings, port, dataDirectory, cancellationToken);

            await CheckSignInAsync(name, port, dataDirectory, password, cancellationToken);
            await CheckGracefulStopAsync(name, cancellationToken);
        }

        /// <summary>
        ///     The HTTP checks on a started container: <c>/login</c> renders with an antiforgery field, anonymous <c>/</c>
        ///     redirects to it, an unlisted host gets 400, the synthetic admin signs in, and the database is on the mount.
        /// </summary>
        private async Task CheckSignInAsync(
            string name,
            int port,
            string dataDirectory,
            string password,
            CancellationToken cancellationToken)
        {
            var cookies = new CookieContainer();
            using var http = HttpClientFor(port, cookies);

            var loginPage = await WaitForLoginAsync(name, http, cancellationToken) ??
                            Fail("/login did not become ready.", await LogsAsync(name));

            if (!loginPage.Contains("action=\"/account/login\"", StringComparison.Ordinal))
                Fail("/login has no form posting to /account/login.", await LogsAsync(name));

            var token = AntiforgeryField().Match(loginPage);

            if (!token.Success)
                Fail("/login has no antiforgery field.", await LogsAsync(name));

            using (var anonymous = HttpClientFor(port))
            using (var root = await anonymous.GetAsync("/", cancellationToken))
                if (root.StatusCode != HttpStatusCode.Redirect || Location(root) != "/login?returnUrl=%2F")
                    Fail($"Anonymous GET / returned {(int)root.StatusCode} {Location(root)}, not a redirect to /login.");

            using (var unlisted = new HttpRequestMessage(HttpMethod.Get, "/login"))
            {
                unlisted.Headers.Host = "not-listed.example";

                using var anonymous = HttpClientFor(port);
                using var response = await anonymous.SendAsync(unlisted, cancellationToken);

                if (response.StatusCode != HttpStatusCode.BadRequest)
                    Fail($"A host that is not listed got {(int)response.StatusCode}, not 400.");
            }

            using (var login = await http.PostAsync("/account/login",
                       new FormUrlEncodedContent([
                           KeyValuePair.Create("__RequestVerificationToken", WebUtility.HtmlDecode(token.Groups["token"].Value)),
                           KeyValuePair.Create("username", Username),
                           KeyValuePair.Create("password", password),
                           KeyValuePair.Create("returnUrl", "/"),
                       ]),
                       cancellationToken))
            {
                var sessionCookie = login.Headers.TryGetValues("Set-Cookie", out var setCookies) &&
                                    setCookies.Any(cookie => cookie.StartsWith(".Cleanarr.Session=", StringComparison.Ordinal));

                if (login.StatusCode != HttpStatusCode.Redirect || Location(login) != "/" || !sessionCookie)
                    Fail($"Sign-in returned {(int)login.StatusCode} {Location(login)}, not a redirect to / with a session cookie.",
                        await LogsAsync(name));
            }

            using (var home = await http.GetAsync("/", cancellationToken))
                if (home.StatusCode != HttpStatusCode.OK)
                    Fail($"GET / after sign-in returned {(int)home.StatusCode}, not 200.", await LogsAsync(name));

            if (!FileSystem.File.Exists(FileSystem.Path.Combine(dataDirectory, "cleanarr.db")))
                Fail("The data directory has no cleanarr.db, so migrations did not run on the mount.");

            // The key ring must be on the mount, where it survives a restart. The directory is mode 700 and owned by the
            // image's user, so on a Linux host only its existence can be checked from here.
            if (!FileSystem.Directory.Exists(FileSystem.Path.Combine(dataDirectory, "data-protection-keys")))
                Fail("The data directory has no data-protection-keys directory, so cookies would not survive a restart.");
        }

        /// <summary>
        ///     Steps 7-9 of design 01 section 8.2: the real <c>compose.yaml</c> with synthetic <c>.env</c> and
        ///     <c>cleanarr.env</c> files. It checks the resolved configuration, starts the sample, runs the sign-in
        ///     checks, confirms the user, and stops it within the sample's grace period.
        /// </summary>
        public async Task CheckComposeSampleAsync(
            string sampleComposeFile,
            string hash,
            string password,
            CancellationToken cancellationToken)
        {
            var directory = FileSystem.Path.Combine(workDirectory, "compose");
            FileSystem.Directory.CreateDirectory(directory);

            var composeFile = FileSystem.Path.Combine(directory, "compose.yaml");
            FileSystem.File.Copy(sampleComposeFile, composeFile);

            var dataDirectory = CreateDataDirectory(FileSystem.Path.Combine("compose", "data"));
            var moviesDirectory = FileSystem.Path.Combine(directory, "movies");
            var tvDirectory = FileSystem.Path.Combine(directory, "tv");
            FileSystem.Directory.CreateDirectory(moviesDirectory);
            FileSystem.Directory.CreateDirectory(tvDirectory);

            var port = FreeLoopbackPort();

            await FileSystem.File.WriteAllLinesAsync(FileSystem.Path.Combine(directory, ".env"),
            [
                $"CLEANARR_IMAGE={image}",
                "CLEANARR_PULL_POLICY=never",
                "CLEANARR_BIND_ADDRESS=127.0.0.1",
                $"CLEANARR_HOST_PORT={port}",
                $"CLEANARR_DATA_DIR={dataDirectory}",
                $"CLEANARR_MOVIES_DIR={moviesDirectory}",
                $"CLEANARR_TV_DIR={tvDirectory}",
            ], cancellationToken);

            var settings = new Dictionary<string, string>(SyntheticIntegrations(runId))
            {
                ["Auth__Username"] = Username,
                ["Auth__PasswordHash"] = hash,
            };

            await FileSystem.File.WriteAllLinesAsync(FileSystem.Path.Combine(directory, "cleanarr.env"),
                settings.Select(setting => $"{setting.Key}={setting.Value}"),
                cancellationToken);

            string[] project =
            [
                "compose",
                "--project-name", $"cleanarr-smoke-{runId}",
                "--project-directory", directory,
                "--file", composeFile,
            ];

            await DockerOrFailAsync([..project, "config", "--quiet"], CommandTimeout, cancellationToken);

            var config = await DockerOrFailAsync([..project, "config", "--format", "json"],
                CommandTimeout,
                cancellationToken);

            CheckComposeConfig(config.Output);
            await CheckProxyOverrideAsync(sampleComposeFile, directory, composeFile, project, cancellationToken);

            ComposeProjects.Add(project);
            await DockerOrFailAsync([..project, "up", "--detach"], CommandTimeout, cancellationToken);

            var ps = await DockerOrFailAsync([..project, "ps", "--all", "--quiet", "cleanarr"],
                CommandTimeout,
                cancellationToken);

            var container = ps.Output.Trim();

            if (container.Length == 0 || container.Contains('\n'))
                Fail("docker compose did not report one cleanarr container.");

            await CheckSignInAsync(container, port, dataDirectory, password, cancellationToken);

            // The image may not ship id. Step 2 already checked the configured user, so this only adds to it.
            var id = await DockerAsync([..project, "exec", "-T", "cleanarr", "id", "-u"], CommandTimeout, cancellationToken);

            if (id.Succeeded && id.Output.Trim() != AppUserId)
                Fail($"The Compose container runs as UID {id.Output.Trim()}, not {AppUserId}.");

            var stopwatch = Stopwatch.StartNew();
            await DockerOrFailAsync([..project, "stop"], CommandTimeout, cancellationToken);
            stopwatch.Stop();

            var exitCode = await ExitCodeAsync(container, cancellationToken);

            if (stopwatch.Elapsed >= ComposeStopGracePeriod || exitCode != 0)
                Fail($"The Compose container did not stop gracefully: exit code {exitCode} after {stopwatch.Elapsed.TotalSeconds:F1} seconds.",
                    await LogsAsync(container));
        }

        /// <summary>
        ///     The optional <c>compose.proxy.yaml</c> on top of the sample, resolved but not started: Cleanarr publishes no
        ///     port of its own, and the proxy publishes on loopback by default.
        /// </summary>
        private async Task CheckProxyOverrideAsync(
            string sampleComposeFile,
            string directory,
            string composeFile,
            string[] project,
            CancellationToken cancellationToken)
        {
            var sampleDirectory = FileSystem.Path.GetDirectoryName(sampleComposeFile)!;
            var overrideFile = FileSystem.Path.Combine(directory, "compose.proxy.yaml");

            FileSystem.File.Copy(FileSystem.Path.Combine(sampleDirectory, "compose.proxy.yaml"), overrideFile);
            FileSystem.File.Copy(FileSystem.Path.Combine(sampleDirectory, "Caddyfile.example"),
                FileSystem.Path.Combine(directory, "Caddyfile"));

            var config = await DockerOrFailAsync([..project, "--file", overrideFile, "config", "--format", "json"],
                CommandTimeout,
                cancellationToken);

            using var document = JsonDocument.Parse(config.Output);
            var services = document.RootElement.GetProperty("services");

            if (services.GetProperty("cleanarr").TryGetProperty("ports", out var cleanarrPorts) &&
                cleanarrPorts.GetArrayLength() > 0)
                Fail("With compose.proxy.yaml, Cleanarr still publishes its own port.");

            var proxyPorts = services.GetProperty("proxy").TryGetProperty("ports", out var ports)
                ? ports.EnumerateArray().ToList()
                : [];

            if (proxyPorts.Count == 0 ||
                proxyPorts.Any(port => !port.TryGetProperty("host_ip", out var hostIp) || hostIp.GetString() != "127.0.0.1"))
                Fail("With compose.proxy.yaml, the proxy does not publish only on 127.0.0.1 by default.");
        }

        /// <summary>The resolved sample: loopback publishing, read-only media, hardening, and no host wildcard.</summary>
        private void CheckComposeConfig(string json)
        {
            using var document = JsonDocument.Parse(json);
            var service = document.RootElement.GetProperty("services").GetProperty("cleanarr");

            var ports = service.TryGetProperty("ports", out var portsElement)
                ? portsElement.EnumerateArray().ToList()
                : [];

            if (ports.Count != 1)
                Fail($"The Compose sample publishes {ports.Count} ports, not exactly one.");

            // host_ip is how the Compose JSON output reports the published address. If a Compose release renames it,
            // say so rather than failing with a missing-key exception.
            if (!ports[0].TryGetProperty("host_ip", out var hostIp))
                Fail("docker compose config did not report host_ip for the published port; the JSON format may have changed.");

            if (hostIp.GetString() != "127.0.0.1")
                Fail("The Compose sample does not publish its port on 127.0.0.1 by default.");

            var volumes = service.GetProperty("volumes").EnumerateArray().ToList();

            foreach (var target in new[] { "/media/movies", "/media/tv" })
            {
                var mount = volumes.FirstOrDefault(volume => volume.GetProperty("target").GetString() == target);

                if (mount.ValueKind != JsonValueKind.Object ||
                    !mount.TryGetProperty("read_only", out var readOnly) ||
                    !readOnly.GetBoolean())
                    Fail($"The Compose sample does not mount {target} read-only.");
            }

            if (!service.TryGetProperty("read_only", out var rootReadOnly) || !rootReadOnly.GetBoolean())
                Fail("The Compose sample does not set read_only: true.");

            if (!service.TryGetProperty("cap_drop", out var capDrop) ||
                !capDrop.EnumerateArray().Any(capability =>
                    string.Equals(capability.GetString(), "ALL", StringComparison.OrdinalIgnoreCase)))
                Fail("The Compose sample does not drop all capabilities.");

            var allowedHosts = service.TryGetProperty("environment", out var environment) &&
                               environment.TryGetProperty("AllowedHosts", out var hosts)
                ? hosts.GetString() ?? ""
                : "";

            // The synthetic cleanarr.env sets a restrictive list, so an empty value here means env_file stopped reaching
            // the container and the wildcard check below would prove nothing.
            if (allowedHosts.Length == 0)
                Fail("The resolved Compose configuration has no AllowedHosts.");

            if (allowedHosts.Split(';').Any(host => host is "*" or "[::]" or "0.0.0.0"))
                Fail("The Compose configuration has an AllowedHosts wildcard.");
        }

        public async Task CheckDefaultDatabaseAsync(string hash, CancellationToken cancellationToken)
        {
            var port = FreeLoopbackPort();
            var settings = new Dictionary<string, string>(SyntheticIntegrations(runId))
            {
                ["Auth__Username"] = Username,
                ["Auth__PasswordHash"] = hash,
            };

            var name = await StartAsync(settings, port, null, cancellationToken);
            using var http = HttpClientFor(port);

            var ready = await WaitForLoginAsync(name, http, cancellationToken) is not null;

            // Not ready is evidence of an unwritable path only if the container also exited with an error. A container
            // still running at the deadline, or one that exited cleanly, proves nothing either way.
            if (!ready)
            {
                if (await IsRunningAsync(name, cancellationToken))
                    Fail($"Without a data mount, /login was not ready within {ReadyTimeout.TotalSeconds} seconds and the container was still running.",
                        await LogsAsync(name));

                if (await ExitCodeAsync(name, cancellationToken) == 0)
                    Fail("Without a data mount, the container exited with code 0 before /login was ready.", await LogsAsync(name));
            }

            if (ready != DefaultDatabaseIsWritable)
                Fail(ready
                    ? "The image now starts with the default database path under /app. Update DefaultDatabaseIsWritable and the README's container instructions."
                    : "The image no longer starts with the default database path under /app. Update DefaultDatabaseIsWritable and the README's container instructions.",
                    await LogsAsync(name));
        }

        private async Task CheckGracefulStopAsync(string name, CancellationToken cancellationToken)
        {
            var stopwatch = Stopwatch.StartNew();

            await DockerOrFailAsync(
                ["stop", "--time", ((int)StopGracePeriod.TotalSeconds).ToString(CultureInfo.InvariantCulture), name],
                CommandTimeout,
                cancellationToken);

            stopwatch.Stop();

            var exitCode = await ExitCodeAsync(name, cancellationToken);

            if (stopwatch.Elapsed >= StopGracePeriod || exitCode != 0)
                Fail($"The container did not stop gracefully: exit code {exitCode} after {stopwatch.Elapsed.TotalSeconds:F1} seconds.",
                    await LogsAsync(name));
        }

        /// <summary>Polls <c>/login</c> until it returns 200 and gives its body, or null if the container exits or time runs out.</summary>
        private async Task<string?> WaitForLoginAsync(string name, HttpClient http, CancellationToken cancellationToken)
        {
            var stopwatch = Stopwatch.StartNew();

            while (stopwatch.Elapsed < ReadyTimeout)
            {
                using (var response = await TryGetAsync(http, "/login", cancellationToken))
                    if (response?.StatusCode == HttpStatusCode.OK)
                        return await response.Content.ReadAsStringAsync(cancellationToken);

                if (!await IsRunningAsync(name, cancellationToken))
                    return null;

                await Task.Delay(TimeSpan.FromMilliseconds(500), cancellationToken);
            }

            return null;
        }

        private async Task<string> StartAsync(
            Dictionary<string, string> settings,
            int port,
            string? dataDirectory,
            CancellationToken cancellationToken)
        {
            var name = NextContainerName();
            var envFile = FileSystem.Path.Combine(workDirectory, $"{name}.env");

            await FileSystem.File.WriteAllLinesAsync(envFile,
                settings.Select(setting => $"{setting.Key}={setting.Value}"),
                cancellationToken);

            List<string> arguments =
            [
                "run",
                "--detach",
                "--name", name,
                "--env-file", envFile,
                "--publish", $"127.0.0.1:{port}:{ContainerPort}",
            ];

            if (dataDirectory is not null)
                arguments.AddRange(["--mount", $"type=bind,source={dataDirectory},target=/data"]);

            arguments.Add(image);

            containers.Add(name);
            await DockerOrFailAsync(arguments, CommandTimeout, cancellationToken);

            return name;
        }

        private string CreateDataDirectory(string name)
        {
            var directory = FileSystem.Path.Combine(workDirectory, name);
            FileSystem.Directory.CreateDirectory(directory);

            // The image runs as UID 1654, which must be able to create the database on the bind mount.
            if (!OperatingSystem.IsWindows())
                FileSystem.File.SetUnixFileMode(directory,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                    UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute |
                    UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute);

            return directory;
        }

        private async Task<bool> IsRunningAsync(string name, CancellationToken cancellationToken)
        {
            var result = await DockerOrFailAsync(["inspect", "--format", "{{.State.Status}}", name],
                CommandTimeout,
                cancellationToken);

            return result.Output.Trim() is "created" or "running" or "restarting";
        }

        private async Task<int> ExitCodeAsync(string name, CancellationToken cancellationToken)
        {
            var result = await DockerOrFailAsync(["inspect", "--format", "{{.State.ExitCode}}", name],
                CommandTimeout,
                cancellationToken);

            return int.Parse(result.Output.Trim(), CultureInfo.InvariantCulture);
        }

        private async Task<string> LogsAsync(string name)
        {
            var result = await DockerAsync(["logs", name], CommandTimeout, CancellationToken.None);

            return result.Output + result.Error;
        }

        private string NextContainerName() =>
            $"cleanarr-smoke-{runId}-{Interlocked.Increment(ref _containerCount)}";

        private static int FreeLoopbackPort()
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();

            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }

        private static HttpClient HttpClientFor(int port, CookieContainer? cookies = null) =>
            new(new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseCookies = cookies is not null,
                CookieContainer = cookies ?? new CookieContainer(),
            })
            {
                BaseAddress = new($"http://127.0.0.1:{port}"),
                Timeout = TimeSpan.FromSeconds(10),
            };

        /// <summary>A response, or null for a connection reset, an empty reply, or a timeout: not ready yet.</summary>
        private static async Task<HttpResponseMessage?> TryGetAsync(
            HttpClient http,
            string path,
            CancellationToken cancellationToken)
        {
            try
            {
                return await http.GetAsync(path, cancellationToken);
            }
            catch (HttpRequestException)
            {
                return null;
            }
            catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return null;
            }
        }

        private static string? Location(HttpResponseMessage response) =>
            response.Headers.TryGetValues("Location", out var values) ? values.SingleOrDefault() : null;

        public async Task<DockerResult> DockerOrFailAsync(
            IReadOnlyList<string> arguments,
            TimeSpan timeout,
            CancellationToken cancellationToken)
        {
            var result = await DockerAsync(arguments, timeout, cancellationToken);

            if (!result.Succeeded)
                Fail($"docker {arguments[0]} failed (exit code {result.ExitCode}{(result.TimedOut ? ", timed out" : "")}). {result.Error}");

            return result;
        }

        /// <summary>Runs the docker CLI. The arguments are never logged, and stdin carries the hash command's input.</summary>
        public async Task<DockerResult> DockerAsync(
            IReadOnlyList<string> arguments,
            TimeSpan timeout,
            CancellationToken cancellationToken,
            string? input = null)
        {
            var startInfo = new ProcessStartInfo("docker")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = input is not null,
                UseShellExecute = false,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };

            foreach (var argument in arguments)
                startInfo.ArgumentList.Add(argument);

            using var process = Process.Start(startInfo) ??
                                throw new StepFailedException("Could not start the docker CLI.");

            using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutSource.CancelAfter(timeout);

            var output = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
            var error = process.StandardError.ReadToEndAsync(CancellationToken.None);

            if (input is not null)
            {
                await process.StandardInput.WriteLineAsync(input);
                process.StandardInput.Close();
            }

            try
            {
                await process.WaitForExitAsync(timeoutSource.Token);
            }
            catch (OperationCanceledException)
            {
                try
                {
                    process.Kill(true);
                }
                catch (InvalidOperationException) { }
                catch (Win32Exception) { }

                cancellationToken.ThrowIfCancellationRequested();

                return new(-1, await output, await error, true);
            }

            // Raw output, so assertions can see a leaked value. Fail redacts everything it prints.
            return new(process.ExitCode, await output, await error, false);
        }

        private string Redact(string text) =>
            secrets.Aggregate(text, (current, secret) => current.Replace(secret, "<redacted>", StringComparison.Ordinal));

        [System.Diagnostics.CodeAnalysis.DoesNotReturn]
        private string Fail(string message, string? logs = null)
        {
            var detail = logs is null
                ? Redact(message)
                : Redact($"{message}{System.Environment.NewLine}Container log:{System.Environment.NewLine}{logs}");

            throw new StepFailedException(detail);
        }

        [GeneratedRegex("<input[^>]*name=\"__RequestVerificationToken\"[^>]*value=\"(?<token>[^\"]+)\"")]
        private static partial Regex AntiforgeryField();
    }
}
