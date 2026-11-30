# Design: Compose deployment (roadmap item 1)

Status: shipped. PRs 1-4 are implemented, and PR 5 is dropped (owner decision 5). The smoke test's
`DOTNET_RUNNING_IN_CONTAINER` assertion, listed under PR 3, is carried by PR 2. The GHCR publish step from owner
decision 1 is not built yet, so the sample still loads a local `BuildDocker` archive with `pull_policy: never`. Kept as
an architecture record. This document planned the work for
[`ROADMAP.md`](../../ROADMAP.md) item 1, "Compose deployment", and must be read with the safety rules in
[`AGENTS.md`](../../AGENTS.md).

All host names, addresses, and paths in this document are placeholders: names under `.example` and `.invalid`
(RFC 2606), `192.0.2.0/24` addresses (RFC 5737, reserved for documentation), and `/path/to/...` directories. This
follows the placeholder convention in the [design README](README.md) (X8). No example here needs a private LAN range.

## 1. Goal and scope

### Goal

Give the owner a supported, documented way to run the Cleanarr container image with Docker Compose on a LAN host. The
setup must keep every guarantee the application already enforces: it fails closed without auth configuration, nothing is
baked into the image, storage measurement never falls back to the wrong disk, and media is changed only through Radarr
and Sonarr.

The roadmap's "done when" is:

- the README documents a supported Compose setup; and
- a test or CI step checks that the image starts, and that it fails closed without auth configuration.

### In scope

- A sample Compose definition (`compose.yaml`) plus two example environment files.
- A persistent data directory for SQLite, and read-only bind mounts for the movie and TV storage paths.
- Configuration through environment variables (an `env_file`). Optionally, file-based secrets later (section 6.4).
- `AllowedHosts` and storage-path guidance.
- A new Atom target, `TestDockerImage`, wired into the `Validate` and `Build` workflows. It proves that the image refuses
  to start without auth configuration, and that it serves `/login` and signs in with a synthetic test configuration.
- Fixes to the existing image build that the CI check depends on (section 7.2).
- One required code change: refuse to measure the container's root filesystem (section 7.1). The merged sequence and
  design 07 both depend on it.

### Out of scope

- TLS, reverse proxies, and forwarded headers. These are roadmap item 2. The Compose setup is plain HTTP on a LAN.
- Internet exposure. It is not planned, and the Compose setup must not imply otherwise.
- A Dockerfile. The image stays SDK-built through `PublishContainer`, so the Compose file has no `build:` section.
- Kubernetes, Swarm, Podman-specific setup, and automatic image updates such as Watchtower.
- Multi-volume storage (roadmap item 7) and arm64 images. arm64 is an open decision (section 13).
- Any change to the anonymous allowlist, such as a health endpoint (section 6.6).

## 2. Summary of decisions

| Topic | Proposal |
|---|---|
| Sample location | `deploy/compose/` (`compose.yaml`, `.env.example`, `cleanarr.env.example`), not the repository root |
| Image source | **Owner decision:** CI publishes an x64 image to GHCR and the Compose sample pulls it (decisions 1 and 2, [`README.md`](README.md) "Owner decisions"). Sections that describe a locally loaded archive apply only until that publishing step lands |
| Published port | Host loopback by default. The owner sets the host LAN address explicitly |
| Database | Bind-mounted host directory at `/data`, owned by UID 1654. `ConnectionStrings__Cleanarr=Data Source=/data/cleanarr.db` |
| Media | Long-syntax bind mounts, `read_only: true`, `create_host_path: false`, at `/media/movies` and `/media/tv` |
| Configuration | `env_file: cleanarr.env` (mode 600, never committed). No code change needed |
| Secrets files | **Owner decision:** not built. `env_file` only, and PR 5 is dropped (decision 5) |
| Healthcheck | None. Argued in section 6.6 |
| Restart policy | `unless-stopped`, with the restart loop on a configuration error documented |
| Hardening | `read_only` root filesystem, `tmpfs` for `/tmp` and `/home/app`, `cap_drop: [ALL]`, `no-new-privileges` |
| CI | New `TestDockerImage` Atom target. It consumes the `BuildDocker` artifact and runs the real `compose.yaml` |
| Storage guard | In a container, refuse a storage path whose longest mount-point match is `/` |

## 3. Current state

Line numbers are as of commit `1350c4c`.

### 3.1 Image build

- `_atom/IBuild.cs:59-98` defines `BuildDocker`. It runs
  `dotnet publish src/Cleanarr --configuration Release --os linux --arch x64 /t:PublishContainer` with
  `ContainerRepository`, `ContainerImageTag`, and `ContainerArchiveOutputPath` (lines 81-91). The output is a
  Docker-loadable `cleanarr.tar.gz`. Nothing is pushed to a registry.
- The image name and tag come from the `docker-image` and `docker-tag` parameters, which default to `cleanarr` and
  `latest` (`_atom/IBuild.cs:46-50`).
- The archive directory is built by hand as `<current directory>/atom-publish/Cleanarr-docker` (`_atom/IBuild.cs:73-79`).
- Only `linux-x64` is built. There is no arm64 image.
- No `Container*` MSBuild properties are set in `src/Cleanarr/Cleanarr.csproj`, so the SDK defaults apply. The base
  image is `mcr.microsoft.com/dotnet/aspnet` for the target framework, which is `net11.0`
  (`src/Cleanarr/Cleanarr.csproj:4`). Microsoft documents these defaults:
  - the image runs as the non-root `app` user, UID 1654, referenced by ID;
  - ASP.NET Core listens on HTTP port 8080 (`ASPNETCORE_HTTP_PORTS=8080`), and the SDK infers `ContainerPort` from it;
  - the working directory is `/app`.
  The PR 2 smoke test asserts each of these instead of relying on the documentation.
- `src/Cleanarr/Cleanarr.csproj:34-59` keeps `appsettings.Development.json` out of publish and container output:
  - `CopyToPublishDirectory="Never"`;
  - the `ForbidDevelopmentSettingsInPublish` target fails a publish whose file list includes it;
  - the `RemoveStaleDevelopmentSettingsFromPublishDirectory` target deletes a stale copy before `PublishContainer`.
  The smoke test adds a check on the image content as well (section 8.2, step 3).
- The image has no shell tools that a healthcheck could rely on, such as curl or wget. It may have `bash` and `cat`
  from the base distribution, but nothing below depends on them.

### 3.2 Workflows

- Workflows come from `IWorkflowBuildDefinition.Workflows` (`_atom/IBuild.cs:177-378`) through `atom gen`.
- `Validate` runs `BuildDocker` with `SuppressArtifactPublishing` (`_atom/IBuild.cs:196-199`). The generated job
  (`.github/workflows/Validate.yml:69-85`) uploads nothing, so no other job can use the image.
- `Build` runs `BuildDocker` with artifact publishing (`_atom/IBuild.cs:273`). The generated upload step
  (`.github/workflows/Build.yml:95-99`) uploads `${{ github.workspace }}/.github/publish/Cleanarr-docker`. That is not the
  directory the target writes to (see 3.1), so **the `Cleanarr-docker` artifact is probably empty today**. This is not
  verified: the repository has no remote configured locally, so no CI run could be inspected. The Atom package documents
  `RootedFileSystem.AtomPublishDirectory`, which the GitHub workflow module maps to its own conventions. The target
  should use it.
- Every generated job installs .NET `10.0.x` (`_atom/IBuild.cs:174` uses `BuildOptions.Steps.SetupDotnet.Dotnet100X()`).
  However, `global.json` pins SDK `11.0.0` with `rollForward: latestMinor`, and the projects target `net11.0`. Unless
  the runner image already carries an 11 SDK, every Atom job, `BuildDocker` included, fails at SDK resolution. The Atom
  5.3.1 package documents a `Dotnet110X` option. This is a prerequisite for any new CI job (PR 1).
- `PushToRelease` uploads the `Build` and test artifacts to a GitHub release, but not the Docker archive
  (`_atom/IBuild.cs:131-147`).

### 3.3 Configuration and fail-closed startup

- `src/Cleanarr/Program.cs:1-2` runs the `hash-password` command before any host or configuration is created.
- `src/Cleanarr/Program.cs:13` calls `AddCleanarrAuthentication`, which calls `CleanarrAuthConfiguration.Validate`
  (`src/Cleanarr/Authentication/CleanarrAuthenticationExtensions.cs:32`). This happens before `Build()` (`Program.cs:83`)
  and before migrations (`Program.cs:87`). `Validate` (`src/Cleanarr/Authentication/CleanarrAuthConfiguration.cs:21-68`)
  throws `InvalidOperationException` for any of these:
  - a missing or too-long `Auth:Username`;
  - a missing or structurally invalid `Auth:PasswordHash`;
  - a missing `AllowedHosts`, a blank or space-padded entry, or a `*`, `[::]`, or `0.0.0.0` entry.
  The messages name keys only, never values.
- An exception that escapes top-level statements is unhandled. The process aborts with a non-zero exit code, typically
  134 (SIGABRT) on Linux. Tests must assert "non-zero", not a specific value.
- `EnsureCleanarrHostFiltering` (`CleanarrAuthenticationExtensions.cs:103-116`) re-checks the built host filter after
  `Build()`. The validated list is pinned into `HostFilteringOptions` (`CleanarrAuthenticationExtensions.cs:44-48`).
- `src/Cleanarr/appsettings.json:23` sets `AllowedHosts` to `localhost;127.0.0.1;[::1]`. An operator's value replaces it
  entirely. A container reached over the LAN by any other name gets `400` until `AllowedHosts` lists that name. Ports are
  ignored by the host filter.
- `HubOriginGuardMiddleware` compares the Origin's authority with the request `Host` header
  (`src/Cleanarr/Authentication/HubOriginGuardMiddleware.cs:30-37`). Compose port mapping keeps the browser's
  `host:port` in both, so mapping a different host port works without any change.
- All five integrations validate their options with `ValidateOnStart`:
  - `src/Cleanarr.Radarr/ServiceCollectionExtensions.cs:13-17`
  - `src/Cleanarr.Sonarr/SonarrServiceCollectionExtensions.cs:15-19`
  - `src/Cleanarr.Plex/PlexServiceCollectionExtensions.cs:16-20` (BaseUrl, Token, ClientIdentifier, Product, Version)
  - `src/Cleanarr.Tautulli/TautulliServiceCollectionExtensions.cs:15-18`
  - `src/Cleanarr.Tmdb/TmdbServiceCollectionExtensions.cs:13-19` (exactly one of AccessToken or ApiKey)
  That validation runs when the host starts (`Program.cs:110`), which is after migrations. A container with valid auth
  but a missing integration setting therefore creates the database, then exits. The sample must list every required
  integration key.
- `src/Cleanarr/Program.cs:42` falls back to `Data Source=cleanarr.db`, and `appsettings.json:11` sets the same value.
  It is relative to the working directory, `/app`, which UID 1654 is not expected to be able to write. The
  README's current `docker run` guidance (`README.md:344-350`) does not set a connection string. The PR 2 smoke test
  settles whether that flow works today. Either way, the Compose sample sets an absolute path on the data volume.
  Settled by PR 2: on the .NET 11 `aspnet` base image the default path is not writable and the container exits at
  startup. `TestDockerImage` asserts that (`DefaultDatabaseIsWritable`), and the README's container instructions now set
  `ConnectionStrings__Cleanarr` with a data mount.
- `ASPNETCORE_ENVIRONMENT` is unset in the image, so the container runs as Production. User secrets and Development-only
  options (`Program.cs:68-72`) are not loaded.
- `UseHttpsRedirection` (`Program.cs:96`) logs that it cannot find an HTTPS port and does nothing. `UseHsts` has no
  effect over HTTP. Both are expected in this plain-HTTP setup.
- Data protection keys go to the `app` user's home directory, which is lost with the container. The README already
  documents the warning this logs (`README.md:226`). Sessions end at restart anyway (`AdminSessions`), so no key
  persistence is proposed.

### 3.4 Storage measurement

- `Program.cs:45-61` registers `HostStorageVolumeSource` and creates the movie and TV measurement providers only when
  `Storage:Path` or `Storage:TvPath` is non-blank. `appsettings.json:19-22` leaves both blank, which withholds
  recommendations.
- On Linux, `HostStorageVolumeSource` (`src/Cleanarr/Services/HostStorageVolumeSource.cs`) works like this:
  - `MeasuresAnyDirectory` is false (line 16);
  - `ResolvePath` resolves symbolic links segment by segment (lines 20-31, 71-93);
  - `GetMountPoints` returns `DriveInfo.GetDrives()` roots (lines 33-37);
  - `Measure` measures a mount point through `DriveInfo` (lines 44-51).
- `FileSystemStorageMeasurementProvider` (`src/Cleanarr.Application/Storage/FileSystemStorageMeasurementProvider.cs`)
  requires the directory to exist (line 22). It then picks the mount point that is the longest whole-segment prefix of the
  resolved path (lines 43-52). The root mount `/` trims to an empty string and matches every path (lines 48-52).
- `FileSystemTvStorageMeasurementProvider` wraps the same logic with its own path and no fallback.

#### What this means inside a container (reasoned from the code, not run)

On Linux, `DriveInfo.GetDrives()` enumerates the process's mount table. A bind mount appears there at its target path,
for example `/media/movies`, and `statvfs` on a bind mount reports the filesystem that backs its source. So:

- With `Storage:Path=/media/movies` and a bind mount targeted at `/media/movies`, the longest match is the bind mount
  itself. The measurement is the host filesystem that holds the source directory. **This is the intended configuration.**
- A subdirectory of the mount target, such as `/media/movies/4k`, resolves to the same mount. That is correct.
- **A path that exists in the container but is not inside any bind mount matches `/`, the container's overlay root.**
  That measures Docker's data-root disk, which is the wrong disk, with no error. Examples are `/media` (which Docker
  creates as the parent of the mount targets) and `/app`. The provider's own documentation says this must never
  happen. Section 7.1 proposes a guard. It catches only this root case: under the sample, `/data`, `/tmp`, and
  `/home/app` are mounts of their own, so a storage path set to one of them is measured without error against that
  mount. Guidance (section 6.7) and the `df` check are the defense there.
- A host directory that is a mount point itself, such as a NAS share, measures the share, provided that it was mounted
  before the container started. If the share was not mounted at container start, the bind mount captures the empty
  directory beneath it, and the measurement is the host's root disk. That is also the wrong disk, with no error.
- Docker Desktop on Windows and macOS serves bind mounts from a VM file share. The free and total space it reports
  is not a reliable measurement of the host volume. Only a Linux Docker host is supported for storage previews.

Recommendations are preview-only, so a wrong measurement produces a misleading preview, not a deletion. It still
violates the rule that missing or wrong data must never look like valid data. That is why the guard and the
`create_host_path: false` mounts are part of this design.

The PR 3 tests cover mount resolution on a real Linux mount table. The owner verifies it once after deployment against
`df` on the host (section 9, step 9).

### 3.5 Anonymous surface

The allowlist is enforced by `Endpoints_AnonymousSet_MatchesAllowlist` and
`RoutableComponents_RequireAuthorization_ExceptLoginAndError` (`tests/Cleanarr.E2EHost.Tests/AuthenticationHostTests.cs:39`
and `:74`). `GET /login` is static and anonymous, so the smoke test can probe it without any allowlist change.

### 3.6 Documentation drift found while designing

- `AGENTS.md` ("Technology and build settings") and `README.md:139`, `:151`, and `:331` say .NET 10. `global.json`
  and the projects are on .NET 11.
- `README.md:344` says the archive is written to `_atom\atom-publish\...`. In CI, the upload expects `.github/publish`.
- `AGENTS.md:17` and `AGENTS.md:272-273` say Compose deployment is not implemented. These change when this item ships
  (section 11).

## 4. Deployment layout

```text
deploy/compose/
  compose.yaml            sample Compose definition (committed)
  .env.example            Compose interpolation variables: image, bind address, host paths (committed)
  cleanarr.env.example    container configuration template, including secrets (committed, no values)
```

The owner copies the directory to the Docker host and creates these files there:

```text
<deployment directory>/
  compose.yaml
  .env                    from .env.example; non-secret layout values
  cleanarr.env            from cleanarr.env.example; chmod 600; holds the credentials
  data/                   created by the owner, owned by 1654:1654; holds cleanarr.db and its journal files
```

The two environment files do different jobs:

- **`.env` is read by Compose only**, to fill `${...}` in `compose.yaml`. It never reaches the container.
- **`cleanarr.env` is passed to the container** as environment variables, which ASP.NET Core reads with `__` as the
  section separator.

Keeping them apart means host paths and the bind address are never mixed up with credentials.

The repository `.gitignore` gains `deploy/compose/.env`, `deploy/compose/cleanarr.env`, and `deploy/compose/data/`, so a
filled-in copy inside a clone cannot be committed by accident.

`deploy/compose/` is preferred over a root-level `compose.yaml`. A root file would be picked up by any `docker compose`
command run in the repository, and with no `build:` section it would do nothing useful for a developer.

### Paths inside the container

| Container path | Source | Mode | Purpose |
|---|---|---|---|
| `/data` | host `CLEANARR_DATA_DIR` | read-write, UID 1654 | SQLite database, `-wal` and `-shm` files, deletion audit trail |
| `/media/movies` | host `CLEANARR_MOVIES_DIR` | read-only | Movie free-space measurement only |
| `/media/tv` | host `CLEANARR_TV_DIR` | read-only | TV free-space measurement only |
| `/tmp`, `/home/app` | tmpfs | read-write | Runtime scratch space and data protection keys on a read-only root filesystem |

The media mounts are read-only on purpose. Cleanarr never touches media files; deletion goes through the Radarr and
Sonarr APIs ("Use Radarr or Sonarr managed APIs rather than deleting files directly"). A read-only mount makes that
structural.

Cleanarr does not translate Radarr or Sonarr paths to its own mounts. The mounts exist only so it can measure the volume
that holds each library. Mount the library root folder, or any directory on the same filesystem. That is the whole
story in single-path storage mode (`Storage__Path` and `Storage__TvPath`). In design 07's volume mode
([`07-multi-volume-storage.md`](07-multi-volume-storage.md)), Cleanarr still translates nothing, but path mappings from
Radarr's and Sonarr's own paths to Cleanarr volumes are required, so those paths matter there.

## 5. Sample files

### 5.1 `deploy/compose/compose.yaml`

Requires Docker Compose 2.24 or later (for `env_file` with `path` and `required`).

```yaml
# Sample Docker Compose definition for Cleanarr.
#
# Read the README section "Run with Docker Compose" before using this file. In short:
#   - Copy .env.example to .env and cleanarr.env.example to cleanarr.env, then fill both in.
#   - Create the data directory and give it to UID 1654, the image's non-root user.
#   - Cleanarr is plain HTTP for a trusted LAN. Never expose it to the internet.
#
# Cleanarr refuses to start without Auth__Username, a valid Auth__PasswordHash, and a restrictive AllowedHosts.
# `docker compose logs cleanarr` names the missing setting.

name: cleanarr

services:
  cleanarr:
    image: ${CLEANARR_IMAGE:-cleanarr:latest}
    # The image is loaded from the BuildDocker archive with `docker load`. "never" stops Compose from pulling an image
    # with the same name from a registry. Change this only when you use a published image (see the README).
    pull_policy: ${CLEANARR_PULL_POLICY:-never}
    restart: unless-stopped
    # Longer than the host's default shutdown timeout (30 seconds in current .NET), so a graceful shutdown is not cut
    # short by SIGKILL.
    stop_grace_period: 45s

    ports:
      # Loopback only by default. Set CLEANARR_BIND_ADDRESS in .env to this host's LAN address to reach Cleanarr from
      # other machines. Docker-published ports bypass host firewalls such as ufw, so do not use 0.0.0.0 on a host with
      # a public address.
      - "${CLEANARR_BIND_ADDRESS:-127.0.0.1}:${CLEANARR_HOST_PORT:-8080}:8080"

    env_file:
      - path: ./cleanarr.env
        required: true

    # Container layout. These override anything with the same name in cleanarr.env.
    environment:
      ASPNETCORE_ENVIRONMENT: Production
      ConnectionStrings__Cleanarr: "Data Source=/data/cleanarr.db"
      Storage__Path: /media/movies
      # Remove this line and the /media/tv mount below to withhold TV storage previews.
      Storage__TvPath: /media/tv

    volumes:
      # SQLite database and its journal files. Mount a directory, never the database file alone. Use a local disk:
      # SQLite on a network share can corrupt the database.
      - type: bind
        source: ${CLEANARR_DATA_DIR:-./data}
        target: /data
        bind:
          create_host_path: false
      # Media libraries, read-only. Cleanarr only measures free space here; deletions go through Radarr and Sonarr.
      # create_host_path: false makes a missing host path fail the start instead of creating an empty directory on the
      # wrong disk. It does not detect an unmounted network share whose empty mount-point directory still exists.
      - type: bind
        source: ${CLEANARR_MOVIES_DIR:?Set CLEANARR_MOVIES_DIR in .env}
        target: /media/movies
        read_only: true
        bind:
          create_host_path: false
      - type: bind
        source: ${CLEANARR_TV_DIR:?Set CLEANARR_TV_DIR in .env}
        target: /media/tv
        read_only: true
        bind:
          create_host_path: false

    # Hardening. The application writes only to /data, /tmp, and the app user's home directory.
    read_only: true
    tmpfs:
      - /tmp
      - /home/app
    cap_drop:
      - ALL
    security_opt:
      - no-new-privileges:true

    logging:
      driver: json-file
      options:
        max-size: "10m"
        max-file: "3"

    # To reach Radarr, Sonarr, Plex, and Tautulli by container name, join their existing network instead of using the
    # host's LAN address in cleanarr.env:
    # networks:
    #   - media

# networks:
#   media:
#     external: true
```

Notes on choices in the sample:

- **No `build:`**. There is no Dockerfile. The image comes from `atom BuildDocker` or, later, a registry (open
  decision 1).
- **`pull_policy: never`**. A locally loaded `cleanarr:latest` that is missing would otherwise make Compose try
  `docker.io/library/cleanarr`. The failure should be "image not found", not a pull from a registry the owner never
  chose.
- **`restart: unless-stopped`**. A configuration error makes the container exit, and Docker restarts it with increasing
  delays. The log names the key on every attempt, and nothing is migrated or served in the meantime. `on-failure:N` was
  rejected because it stops recovering from real crashes after N attempts.
- **`tmpfs: /home/app`**. ASP.NET Core data protection writes its key ring to the user's home directory. On a read-only
  root filesystem that write would fail the first antiforgery token, which is the login form. The tmpfs keeps the
  current behavior: keys exist for the life of the container, matching the session lifetime. Docker's default tmpfs
  mode is 1777, so UID 1654 can write to it. The smoke test confirms this by rendering `/login` and signing in. If it
  finds another write path, add a tmpfs for it. Remove `read_only` only as a last resort, and record why.
- **`stop_grace_period: 45s`**. Docker's default is 10 seconds, followed by `SIGKILL`. The ASP.NET Core host's default
  shutdown timeout is 30 seconds in current .NET (`HostOptions.ShutdownTimeout`; PR 4 confirms it for .NET 11), so 45
  seconds leaves margin. Whether an in-flight deletion request completes during shutdown depends on how the circuit and
  its cancellation token are torn down, which this design does not change or verify. A kill during a bulk deletion leaves
  the item's audit entry pending, which is by design ("pending means the media may have been deleted"). The longer grace
  period only makes a clean stop more likely.

### 5.2 `deploy/compose/.env.example`

```dotenv
# Compose interpolation values for compose.yaml. Copy to .env. These never reach the container.

# Image to run. cleanarr:latest is what `atom BuildDocker` produces by default.
CLEANARR_IMAGE=cleanarr:latest
CLEANARR_PULL_POLICY=never

# Host address and port to publish on. Keep 127.0.0.1 unless other machines on the LAN need access.
# Use this host's LAN address, for example 192.0.2.10, never 0.0.0.0 on a host with a public address.
CLEANARR_BIND_ADDRESS=127.0.0.1
CLEANARR_HOST_PORT=8080

# Host directory for the SQLite database. It must exist and be owned by UID 1654 before the first start.
CLEANARR_DATA_DIR=./data

# Host directories that hold the movie and TV libraries. Each must be on the volume you want measured. If a library
# is on a network share, the share must be mounted on the host before this container starts.
CLEANARR_MOVIES_DIR=/path/to/movies
CLEANARR_TV_DIR=/path/to/tv
```

### 5.3 `deploy/compose/cleanarr.env.example`

```dotenv
# Container configuration for Cleanarr. Copy to cleanarr.env, fill in, then restrict it:
#   chmod 600 cleanarr.env
# Never commit the filled-in file. Write values without quotes. If a value contains a $ character, wrap the whole
# value in single quotes so that Compose reads it literally.

# --- Admin login (required; Cleanarr will not start without them) ---
# Generate the hash with:
#   docker run --rm -it --network none cleanarr:latest hash-password
Auth__Username=
Auth__PasswordHash=
# true only behind a TLS proxy (roadmap item 2). On plain HTTP it makes login loop back to the sign-in page.
Auth__RequireSecureCookie=false

# --- Allowed hosts (required for LAN access) ---
# Every name or address you type in the browser's address bar, separated by semicolons. Ports are ignored.
# '*', '[::]' and '0.0.0.0' are refused. Keep 127.0.0.1 if you also use the loopback port or an SSH tunnel.
AllowedHosts=cleanarr.home.example;192.0.2.10;127.0.0.1

# --- Integrations (all required at startup) ---
Radarr__BaseUrl=http://radarr.home.example:7878/
Radarr__ApiKey=
Sonarr__BaseUrl=http://sonarr.home.example:8989/
Sonarr__ApiKey=
Plex__BaseUrl=http://plex.home.example:32400/
Plex__Token=
Plex__ClientIdentifier=
Plex__Product=Cleanarr
Plex__Version=1.0
Tautulli__BaseUrl=http://tautulli.home.example:8181/
Tautulli__ApiKey=
# Set exactly one of these two.
Tmdb__AccessToken=
# Tmdb__ApiKey=

# --- Optional ---
# Ranking__ScheduleInterval=06:00:00
# Ranking__RunOnStartup=false
# OTEL_EXPORTER_OTLP_ENDPOINT=http://collector.home.example:4317
```

PR 4 checks every key in this template against the options classes, including the Plex `Product` and `Version`
meanings and whether either has a sensible fixed value, so that the template never lists a key the code does not read.

## 6. Configuration guidance

### 6.1 Environment variables

- All configuration enters through `cleanarr.env` and the `environment:` block, which ASP.NET Core's default
  environment-variable provider reads. No code change is needed for v1.
- The image contains `appsettings.json` only. `appsettings.Development.json` is excluded by the build (section 3.1) and
  checked by the smoke test (section 8.2, step 3). Nothing credential-bearing is baked into the image, and the sample
  never mounts an `appsettings*.json` over `/app`.
- The password hash is base64 (`A-Z a-z 0-9 + / =`), which contains no `$`. Compose interpolation therefore cannot mangle
  it. API keys are normally alphanumeric. The `$` note in the template covers the rest.
- A value with a trailing carriage return is rejected by the integration validators, for example `IsValidApiKey` in
  Radarr. If `cleanarr.env` is edited on Windows, save it with LF line endings. The README notes this.

### 6.2 Generating the password hash

`docker run --rm -it --network none <image> hash-password` runs the existing command (`Program.cs:1-2`), which exits
before any configuration loads. `--network none` and the absence of `--env-file` mean the container has no credentials
and no network while the password is typed.

Do not use `docker compose run`, because that loads `cleanarr.env` into the process environment for no reason. The owner
runs this command; agents never do (AGENTS.md).

### 6.3 What `docker inspect` shows

Environment variables, the password hash and API keys included, are visible to anyone who can run `docker inspect` or
read `/proc/<pid>/environ` as root. Docker access is root-equivalent on the host already. The README states this plainly,
and states that `cleanarr.env` must be mode 600 and owned by the deploying user.

### 6.4 File-based secrets (optional, PR 5)

Compose `secrets:` with a `file:` source mounts each file at `/run/secrets/<target>`. To read those files as
configuration, Cleanarr would add the key-per-file provider:

```csharp
// Program.cs, immediately after CreateBuilder and before AddCleanarrAuthentication.
builder.Configuration.AddKeyPerFile("/run/secrets", optional: true);
```

A file named `Auth__PasswordHash` then becomes `Auth:PasswordHash`. The provider is documented for .NET 11 in the
`Microsoft.Extensions.Configuration.KeyPerFile` assembly, which is built from the ASP.NET Core repository. PR 5 must
confirm that it ships in the `Microsoft.AspNetCore.App` shared framework and needs no new package reference.

Assessment:

- **Benefit, small.** Secrets leave the container environment, so `docker inspect` no longer shows them. They do not
  become safer at rest: in standalone Compose, a `file:` secret is a bind mount of the host file, with the host file's
  owner and mode. The `uid`, `gid`, and `mode` options apply to Swarm only.
- **Cost, real.**
  - Each host secret file must be readable by UID 1654, so it is either world-readable or owned by 1654. That is
    arguably worse than a mode-600 `cleanarr.env` read by the Docker client.
  - It is a new configuration source on the startup path, so `Validate` must still see the result before `Build()`.
  - It needs tests for trailing newlines, because editors add one and a newline in an API key fails `IsValidApiKey`.
    The provider is expected to trim one trailing newline. PR 5 tests this rather than assuming it.
  - It needs a precedence decision. Added last, the files override environment variables.
- **Recommendation:** ship v1 with `env_file` only. Do PR 5 only if the owner wants secrets out of `docker inspect`
  (open decision 5). If it is done, the directory stays fixed at `/run/secrets` and is optional, and the provider is
  added before `AddCleanarrAuthentication` so that validation sees the files. It is never a path read from
  configuration.

### 6.5 AllowedHosts guidance

- List exactly the names and addresses in the browser's address bar, separated by semicolons, for example
  `cleanarr.home.example;192.0.2.10`. Ports are ignored, so a Compose port mapping needs no entry.
- The value replaces the default. To keep loopback access through the published loopback port or an SSH tunnel, include
  `127.0.0.1` (and `localhost` if it is used).
- A missing entry gives `400` from the host filter. A `Host` and `Origin` mismatch on the live connection gives `403`
  from `HubOriginGuardMiddleware`.
- `*`, `[::]`, `0.0.0.0`, blank entries, and padded entries stop startup. A subdomain wildcard such as
  `*.home.example` is accepted, but a specific list is preferred.
- Changes need `docker compose up -d`, which recreates the container. The list is pinned at startup.

### 6.6 Healthcheck: none

Arguments against adding one now:

1. The image has no HTTP client, so a Compose `healthcheck` would need either a new tool in the image or a new
   application command.
2. An HTTP probe of `/login` from inside the container sends `Host: localhost` or `127.0.0.1`. The operator's
   `AllowedHosts` replaces the default, so a correct LAN-only list would make the probe fail with `400`. Making it work
   means telling operators to keep loopback entries for the sake of the probe, which widens the host filter for no user
   benefit.
3. A new anonymous health endpoint would change the deliberate allowlist invariant.
4. Nothing depends on health. There is no `depends_on: condition: service_healthy` consumer, and plain Docker does not
   restart an unhealthy container. Crashes are already covered by the restart policy. A configuration error exits the
   process, which is a clearer signal than "unhealthy".
5. The CI smoke test, not a runtime healthcheck, is what proves that the image starts.

A safe alternative, if the owner later wants a health status (open decision 6): a `probe` command, handled like
`hash-password` before any configuration loads. It would attempt a TCP connection to `127.0.0.1:8080`, or to the port
from `ASPNETCORE_HTTP_PORTS`, and exit 0 or 1. It sends no HTTP request, so the host filter and the allowlist are
untouched. Because Kestrel only listens after validation and migrations, an open port does mean that startup completed.
The cost is a .NET process start on every probe interval, roughly 50 to 100 MB of memory for a moment, so the interval
should be minutes, not seconds. It is not proposed for v1.

### 6.7 Storage-path guidance

This consolidates the storage rules from sections 3.4, 4, and 9. The README's Compose section carries the same rules.

- Set `Storage__Path` and `Storage__TvPath` to the **mount targets themselves**, `/media/movies` and `/media/tv`, or
  to a directory inside one. The sample sets them in `environment:` so that `cleanarr.env` cannot change them by
  accident.
- Never point them at a parent of the mounts (`/media`), at an image directory (`/app`), or at `/`. Those measure
  the container's own filesystem. PR 3 refuses the root case: the movie run records a `Storage` source failure, and
  the TV preview is withheld with no failure recorded. Never point them at
  `/data`, `/tmp`, or `/home/app` either: those are mounts too, and they measure the wrong volume without any error.
- On the host, `CLEANARR_MOVIES_DIR` and `CLEANARR_TV_DIR` must be directories on the volume that holds each library,
  usually the Radarr and Sonarr root folders. The container paths of Radarr and Sonarr do not matter. This holds only
  in single-path storage mode. In design 07's volume mode, path mappings from Radarr and Sonarr paths to Cleanarr
  volumes are required, so their paths must be known.
- Mount them read-only with `create_host_path: false`, so a typo fails the start instead of creating an empty
  directory on the host's root disk.
- A network share must be mounted on the host before Docker starts the container. Otherwise the bind mount captures
  the empty mount-point directory beneath it. Alternatively, use a Docker volume with the `nfs` or `cifs` driver,
  which fails the start when the share is unavailable.
- The movie and TV paths may sit on the same volume. Their previews stay independent alternatives and are never added
  together. A library spread over several volumes is not supported (roadmap item 7). Measure the volume that holds most
  of it, or leave the path unset to withhold previews.
- Remove the TV mount and `Storage__TvPath` to withhold TV previews. There is no fallback to the movie path.
- Only a Linux Docker host gives trustworthy figures. Docker Desktop is not supported for storage previews.
- After the first ranking, compare the preview's free and total space with `df -h` on the host for the same directory.

## 7. Code changes

### 7.1 Refuse the container root mount for storage (required, PR 3)

Problem: section 3.4. A storage path outside every bind mount silently measures the container's overlay root.

Change:

- Add to `IStorageVolumeSource` (`src/Cleanarr.Application/Storage/IStorageVolumeSource.cs`):
  `bool RefusesRootMount { get; }`. Its documentation: true when the root mount cannot be the media volume, as inside a
  container.
- `HostStorageVolumeSource.RefusesRootMount` returns true when the platform is not Windows and the
  `DOTNET_RUNNING_IN_CONTAINER` environment variable is `true`. The .NET base images set that variable. PR 3 asserts that
  the built image has it, through the smoke test's `docker image inspect` step. The value is read once, in the
  constructor.
- In `FileSystemStorageMeasurementProvider.GetCurrentAsync`, when `volumes.RefusesRootMount` is true and the matched
  mount point trims to an empty string (the root), throw
  `InvalidOperationException("The configured storage path is not on a mounted volume.")`. This uses the existing path:
  recommendations are withheld, and a movie run records a `Storage` source failure (AGENTS.md: "A measurement failure is
  recorded on the movie ranking run as a `Storage` source failure"). The TV provider inherits it through the wrapper;
  the TV preview is withheld with "TV storage measurement is unavailable." and the TV run records no failure.
- No configuration switch. On bare-metal Linux, `/` can legitimately be the media volume, so the rule applies only in a
  container, where it never can.
- Design 07 also adds a member to `IStorageVolumeSource` (`GetVolumeIdentity`) and refactors this provider into a shared
  `StorageVolumeMeasurer`. The additions are independent, and whichever PR lands second rebases. The merged sequence
  puts this PR first, so 07 moves the root-mount guard into `StorageVolumeMeasurer`, where it applies to every
  configured volume.

Tests (`tests/Cleanarr.Application.Tests/Storage/FileSystemStorageMeasurementProviderTests.cs`, with the existing fake
volume source extended):

- In a container, a root-only match throws and measures nothing (assert `Measure` was never called).
- In a container, a path inside `/media/movies` with mounts `/` and `/media/movies` measures `/media/movies`.
- In a container, `/media` with mounts `/`, `/media/movies`, and `/media/tv` throws. This is the "parent of the mounts"
  case.
- Outside a container, a root-only match still measures `/`, so the current behavior is unchanged.
- The TV provider gets the same refusal.
- A symbolic link from inside a mount to outside every mount throws in a container.
- A Linux-only test (skipped on other platforms; it runs in the `ubuntu-latest` and `ubuntu-24.04-arm` legs of the
  `Test` matrix) uses the real `HostStorageVolumeSource` against `/dev/shm`. It asserts that `GetMountPoints()` contains
  `/dev/shm`, and that a measurement of a directory under it selects `/dev/shm`, not `/`. This exercises the real Linux
  mount-table enumeration that container bind mounts rely on. `HostStorageVolumeSource` is in `src/Cleanarr`, so this
  test belongs in `tests/Cleanarr.E2EHost.Tests`, which already references the web project. The refusal flag must be
  injectable for this test.

### 7.2 Image build fixes (PR 1)

- `_atom/IBuild.cs:174`: replace `Dotnet100X()` with `Dotnet110X()` to match `global.json`, then run `atom gen`.
- `_atom/IBuild.cs:73-75`: build the archive directory from `RootedFileSystem.AtomPublishDirectory` instead of the
  hard-coded `atom-publish`, so the `Build` workflow's upload finds the archive. The exact property shape must be
  confirmed against the Atom 5.3.1 API. The package XML documents `AtomPublishDirectory` and `AtomArtifactsDirectory` as
  `RootedFileSystem` extension properties.
- Optional, owner decision 11: set `ContainerFamily` or pin `ContainerBaseImage` to a digest for reproducible images.
  This is not proposed by default, because a floating `aspnet:11.0` tag picks up base-image security fixes at each build.

### 7.3 No other application code changes

The sample relies only on existing behavior: environment configuration, the fail-closed validator, the host filter,
the read-only media mounts, and the existing `hash-password` command. No endpoint, middleware, or allowlist change is
proposed.

## 8. CI check: `TestDockerImage`

### 8.1 Target definition

A new interface `_atom/IDockerSmokeTest.cs`, following the pattern of `IPlaywrightHelper`, is added to `IBuild` and
defines:

```text
Target TestDockerImage
  DescribedAs("Loads the Docker image archive and checks that it fails closed and serves /login")
  UsesParam(DockerImageName), UsesParam(DockerImageTag)
  ConsumesArtifact(nameof(BuildDocker), "Cleanarr-docker")
```

Atom API names other than those already used in `IBuild.cs` (`ConsumesArtifact`, `ProducesArtifact`, `UsesParam`,
`DependsOn`, `ProcessRunner.RunAsync`) have not been checked against the package. Confirm them when implementing.

Implementation notes:

- It drives the `docker` CLI. Use `ProcessRunner` where no stdin is needed. The hash step needs stdin, so it uses
  `System.Diagnostics.Process` unless `ProcessRunner` supports input.
- Every container and Compose project it creates gets a unique name with a run-specific suffix, and is removed in a
  `finally` block (`docker rm -f`, `docker compose down --volumes`). Temporary directories are deleted.
- On failure, it prints `docker logs` for the container under test. All configuration is synthetic, so the logs contain
  no real secrets. The target still never prints the synthetic password and does not echo the environment.
- It honors the `CancellationToken` and applies a timeout to each step: 60 seconds for a fail-closed exit, and 90
  seconds for `/login` readiness.
- It needs a Linux x64 Docker engine. In CI, that is `ubuntu-latest` only. Locally, it is for the owner only (see
  section 8.4).

### 8.2 Steps

1. **Load.** Run `docker load --input <artifact>/cleanarr.tar.gz`, and confirm that `<image>:<tag>` exists.
2. **Image metadata** (`docker image inspect`):
   - `Config.User` is `1654` (or `app`);
   - `Config.ExposedPorts` contains `8080/tcp`;
   - `Config.Env` contains `ASPNETCORE_HTTP_PORTS=8080`, and `DOTNET_RUNNING_IN_CONTAINER=true` (needed by section 7.1);
   - `Config.Env` has no entry named `ASPNETCORE_FORWARDEDHEADERS_ENABLED` or `DOTNET_FORWARDEDHEADERS_ENABLED`, at any
     value. Design 02 ([`02-reverse-proxy.md`](02-reverse-proxy.md), PR 2, which lands before this PR in the merged
     sequence) refuses `ForwardedHeaders_Enabled` at startup, so a base image that set either would never start;
   - `Config.WorkingDir` is `/app`.
3. **Image content.** Run `docker create`, then `docker export | tar -t`, and list the files:
   - fail on any `appsettings.Development.json` anywhere;
   - fail on any `*.db` file under `app/`;
   - require `app/appsettings.json`.
   This checks the built artifact directly, as a backstop to the MSBuild targets.
4. **Synthetic hash.** Generate a random 32-character password in memory and pipe it as one line to
   `docker run --rm -i --network none <image> hash-password`. Read stdout as the hash. This uses the redirected-input
   path (`AdminPasswordHashCommand.cs:24-25`, `:53-65`). It runs in CI against the image only, with no configuration
   loaded. It also covers the README's container instruction for `hash-password`.
5. **Fail-closed cases.** Each runs `docker run --rm` with:
   - a host temporary data directory, mode 0777, mounted at `/data`, plus `ConnectionStrings__Cleanarr`;
   - a complete synthetic integration set: `.invalid` URLs, placeholder keys, and `AllowedHosts=localhost;127.0.0.1`;
   - then exactly one fault, from the table below.
   Supplying everything else means that the startup validator under test, and only that validator, can be what stops
   the start.

   | Case | Fault | Expected log fragment |
   |---|---|---|
   | a | no `Auth__*` at all | `Auth:Username is not set` |
   | b | username, no hash | `Auth:PasswordHash is not set` |
   | c | username, hash `not-a-hash` | `Auth:PasswordHash is not a valid password hash` |
   | d | valid auth, `AllowedHosts=*` | `disables host filtering` |
   | e | valid auth, `AllowedHosts=localhost;*` | `disables host filtering` |
   | f | valid auth, `AllowedHosts` set to an empty value | `AllowedHosts is not set` |
   | g | valid auth, `ReverseProxy__TrustedProxies=0.0.0.0/0` | `ReverseProxy:TrustedProxies` |

   Case g covers design 02's trusted-proxy validation, which lands before this PR (design 02 PR 2, merged sequence
   step 5).

   For each case, assert all of the following:
   - the container exits within 60 seconds;
   - the exit code is non-zero (no specific value);
   - the combined log contains the fragment above;
   - the log contains `Cleanarr will not start`;
   - the log contains none of the synthetic values (username, hash, integration keys), because messages name keys only;
   - the data directory is still empty, so no database was created (validation runs before `Build()` and migrations);
   - no HTTP response was ever received from the published loopback port while the container existed. A TCP connect is
     not evidence: Docker's userland proxy accepts connections on a published port as soon as the container exists. The
     exit and the empty data directory are the primary evidence.

   Integration validation runs after migrations (section 3.3), so a case that also left out an integration key would
   still pass on the auth fault alone. That is exactly why the integration set is complete.

   Readiness polls in the following steps treat a connection reset or an empty reply as "not ready yet", for the same
   userland-proxy reason.
6. **Positive start with plain `docker run`** (PR 2). Start the image detached with the complete synthetic
   configuration, the hash from step 4, a mode 0777 temporary data directory at `/data`, and
   `ConnectionStrings__Cleanarr=Data Source=/data/cleanarr.db`, published on a free loopback port. Run the HTTP checks
   listed under step 8, then stop and remove the container. Separately, start it once more without the connection-string
   override and without a data mount, and record whether `/login` becomes ready. That run settles whether the default
   `Data Source=cleanarr.db` under `/app` is writable as UID 1654 (section 3.3). The target asserts the observed result,
   so a base-image change that flips it is noticed, and the README follows it.
7. **Sample validity** (PR 4). Copy `deploy/compose/` to a temporary directory and write a synthetic `.env` and
   `cleanarr.env` there:
   - the image tag under test;
   - `CLEANARR_BIND_ADDRESS=127.0.0.1` and a free port;
   - temporary data, movies, and TV directories, with the data directory at mode 0777;
   - the hash from step 4, and `AllowedHosts=localhost;127.0.0.1`.
   Run `docker compose config --quiet`. Then assert, from `docker compose config --format json`, that:
   - the published port's `host_ip` is `127.0.0.1`;
   - both media mounts are `read_only`;
   - `read_only: true` and `cap_drop: [ALL]` are present;
   - no `AllowedHosts` wildcard appears.
8. **Positive start through the real sample** (PR 4; PR 2 runs these HTTP checks against the step 6 container).
   Run `docker compose up -d`.
   Then:
   - poll `GET http://127.0.0.1:<port>/login` until it returns `200` (90-second timeout). The body contains the login
     form posting to `/account/login`, with an antiforgery field. This proves data protection works on the read-only
     root filesystem;
   - `GET /` without a cookie returns `302` with a `Location` of `/login?returnUrl=%2F`;
   - `GET /login` with `Host: not-listed.example` returns `400`;
   - sign in: `POST /account/login` with the antiforgery token, the synthetic username, and the synthetic password
     returns a redirect and sets `.Cleanarr.Session`. Then `GET /` with that cookie returns `200`. This proves that a
     hash made by the image's own command verifies in the same image;
   - the data directory now contains `cleanarr.db`, so migrations ran on the bind mount as UID 1654;
   - `docker compose exec cleanarr id -u` prints `1654`. Skip this check if the image has no `id`; step 2 already covers
     the user.
9. **Graceful stop.** Run `docker compose stop` with the sample's grace period. Assert an exit code of 0 and that the
   stop took less than the grace period. A kill would mean that shutdown hangs. PR 2 makes the same check with
   `docker stop` on the step 6 container.
10. **Cleanup.** Run `docker compose down`, remove the image, and delete the temporary directories. Leave no state
    on the runner.

`Ranking__RunOnStartup` is false and the integration URLs use `.invalid`, so no step makes outbound calls to a media
service.

### 8.3 Workflow wiring (`IWorkflowBuildDefinition.Workflows`)

- **Validate:**
  - remove `SuppressArtifactPublishing` from `BuildDocker` (`_atom/IBuild.cs:196-199`), so the archive is uploaded;
  - add `new(nameof(TestDockerImage))` without a matrix. It runs on the default `ubuntu-latest`. The Validate workflow
    otherwise suppresses artifact publishing everywhere, so state the reason in a comment next to the change.
- **Build:** add `new(nameof(TestDockerImage))` after `BuildDocker`.
- If a later item publishes the image (open decision 1), that push target must
  `ConsumesArtifact(nameof(BuildDocker), ...)` and `DependsOn(nameof(TestDockerImage))`, so that only a tested archive
  is published.
- Run `atom gen`. Confirm that the generated `TestDockerImage` job `needs: BuildDocker`, downloads `Cleanarr-docker`,
  and runs on `ubuntu-latest`. Never hand-edit the generated YAML.
- Alternative, if artifact transfer proves awkward in Atom: have `TestDockerImage` call a shared
  `PublishContainerArchive(path)` helper that is extracted from `BuildDocker`, building and testing in one job. This is
  simpler to wire, but it tests a rebuild instead of the uploaded bytes. It is not the default.

### 8.4 Who runs it

The target starts the built image with synthetic configuration only. It cannot load live keys: the image contains no
development settings, no user secrets are loaded in Production, and every value is generated.

AGENTS.md still says that agents must not run anything that starts `src/Cleanarr`. Until the owner decides otherwise
(open decision 8), agents rely on CI for this target and say so in the PR description, as the global PR rules require
for CI-only checks.

## 9. Owner runbook (README content, summarized)

1. Have a Linux x64 Docker host with Compose 2.24 or later.
2. Get the image: run `atom BuildDocker` on any machine with the .NET 11 SDK, copy `cleanarr.tar.gz` to the host, then
   run `docker load --input cleanarr.tar.gz`. A release asset or registry path replaces this step if decided.
3. Copy `deploy/compose/` to a deployment directory. Copy `.env.example` to `.env` and `cleanarr.env.example` to
   `cleanarr.env`, then run `chmod 600 cleanarr.env`.
4. Create the data directory: `mkdir data && sudo chown 1654:1654 data && chmod 700 data`. The directory must be on a
   local disk, not a network share.
5. Generate the hash: `docker run --rm -it --network none cleanarr:latest hash-password`. Paste it into `cleanarr.env`.
6. Fill in `AllowedHosts`, the integration settings, and the TMDb credential.
7. Set the host media directories in `.env`. If they are network shares, make sure they are mounted at boot before
   Docker starts. Otherwise use a Docker volume with the `nfs` or `cifs` driver instead of a bind mount, so the
   container fails to start when the share is unavailable.
8. Run `docker compose up -d`. Open `http://<listed host>:<port>/login`. If the container keeps restarting,
   `docker compose logs cleanarr` names the missing setting.
9. After the first movie ranking, compare the storage preview's free and total space with `df -h` on the host for the
   same directory. A mismatch means the path is not on the intended volume.
10. Back up by stopping the container (`docker compose stop`) and copying `data/` with its `-wal` and `-shm` files. The
    deletion audit trail lives there. Migrations run forward only at startup, so take a backup before loading a newer
    image. An older image may not start against a migrated database.
11. Run one instance per data directory. Two containers on the same database would run two schedulers. The ranking
    semaphore and the one-at-a-time delete rule are per process.

## 10. PR breakdown

Each PR follows the repository's PR rules: build and test with the AGENTS.md commands, run browser tests when the rules
require them, and state CI-only checks in the description. Branch names follow `<type>/<descriptor>`.

Order, from the [merged sequence](README.md#merged-sequence):

- PR 1 lands first of all designs' PRs, because every new CI job needs the .NET 11 toolchain.
- Design 02's PR 1 (relative login redirect) and PR 2 (trusted-proxy scheme and the forwarded-headers refusal), design
  04's PR 0, and design 08's PR 1 land between PR 1 and PR 2 here.
- PR 2, then PR 3.
- PR 4 ships item 1, and design 02's PR 3 (proxy docs) follows it.
- Design 07's PRs land after PR 3.
- PR 5 is optional and outside the sequence.

### PR 1: `fix/ci-dotnet-11-and-docker-artifact`

Changes:

- `Dotnet110X()` in `IBuild.Options`, then `atom gen`. Done in the PR that added these designs, together with the
  `global.json` SDK pin and read permissions for private checkout.
- `BuildDocker` writes to `AtomPublishDirectory`.
- README and AGENTS.md say .NET 11, and the README states the archive path correctly.

Acceptance:

- All generated workflows set up .NET `11.0.x`.
- The `Build` workflow's `Cleanarr-docker` artifact contains `cleanarr.tar.gz`. Check this in the first run after merge,
  or on a manually dispatched run on the branch.
- `atom BuildDocker` still writes the archive locally to the documented path.

Tests: no new unit tests; CI is the evidence. `dotnet build Cleanarr.slnx` passes with warnings as errors.

### PR 2: `feature/docker-image-smoke-test`

Changes:

- The `IDockerSmokeTest` interface with the `TestDockerImage` target, covering steps 1-6 and 9-10 of section 8.2 using
  plain `docker run`: load, metadata, image content, hash, fail-closed cases, a positive start that serves `/login`
  and signs in, and a graceful stop. There is no Compose file yet.
- `BuildDocker` publishes its artifact in Validate, and `TestDockerImage` is wired into Validate and Build, then
  `atom gen`.
- AGENTS.md lists the target in the Atom target table, and states that agents rely on CI for it.

Acceptance:

- The `TestDockerImage` job runs after `BuildDocker` in both workflows and passes.
- The positive start serves `/login`, refuses a host that is not listed, and signs in with the synthetic hash.
- Introducing a fault makes it fail. Do this on a throwaway branch through the manual `Validate` trigger, not as pushes
  to the PR branch, so that the PR keeps one push per review round. The PR description records the results:
  - removing the `Auth:Username` check from `Validate` fails case a;
  - adding `appsettings.Development.json` with `CopyToPublishDirectory=Always`, which the MSBuild guard should already
    stop, shows the image-content check as the second line of defense.
- Step 6's second run settles section 3.3's open question: whether the image starts with the default relative
  connection string. If
  it does not, the PR changes the README's `docker run` instructions to set `ConnectionStrings__Cleanarr` and mount a
  data directory.

Tests: the target itself is the test. `Endpoints_AnonymousSet_MatchesAllowlist` stays green, because no route changes.

### PR 3: `improvement/container-storage-root-mount-guard` (required; owner decision 4 is settled)

Changes: section 7.1.

Acceptance:

- In a container, a storage path outside every mount withholds recommendations. A `Storage` source failure is recorded
  for the movie run only; the TV preview is withheld with no failure recorded.
- Outside a container, behavior is unchanged.
- The smoke test asserts `DOTNET_RUNNING_IN_CONTAINER=true` in the image metadata.
- The README storage paragraph (`README.md:271-273`) and the AGENTS.md storage bullet (`AGENTS.md:107`) describe the
  container rule.

Tests: the Application and E2EHost tests listed in section 7.1. The movie ranking-run test asserts the `Storage` source
failure and withheld recommendations for the refused case.

### PR 4: `feature/compose-sample` (ships roadmap item 1)

Changes:

- `deploy/compose/compose.yaml`, `.env.example`, and `cleanarr.env.example` (section 5).
- `.gitignore` entries.
- `TestDockerImage` steps 7-10 run against the sample.
- README, AGENTS.md, and ROADMAP.md updates (section 11).

Acceptance:

- The CI smoke test brings the sample up with synthetic configuration and does all of the following:
  - serves `/login`;
  - signs in;
  - creates the database in the bind-mounted data directory as UID 1654;
  - refuses a host that is not listed;
  - stops gracefully.
- `docker compose config` confirms loopback binding, read-only media mounts, and the hardening options.
- The sample contains no real host names, paths, keys, or machine names. Only `*.example`, `.invalid`, `192.0.2.x`, and
  `/path/to/...` placeholders appear.
- Every key in `cleanarr.env.example` maps to a key the code reads. Check against the options classes and
  `CleanarrAuthConfiguration`.
- The README's "Run with Docker Compose" section matches what the smoke test proves. Each sentence is checked against
  the code, as the PR rules require.

Tests:

- The smoke test.
- An E2EHost test that reads `deploy/compose/cleanarr.env.example`, maps the `__` keys to `:` keys, and asserts that
  each required key is one that `CleanarrAuthConfiguration` or an options class reads. It catches a renamed option that
  the template still lists.

### PR 5: `feature/key-per-file-secrets` (dropped by owner decision 5; kept for reference)

Changes: section 6.4. The README gains a Compose `secrets:` variant, kept as a comment block in the sample.

Acceptance:

- A file-provided `Auth__PasswordHash` satisfies `Validate`, and a missing secrets directory is ignored.
- Files override environment variables, and the precedence is documented.
- A file with a trailing newline produces a value that the validators accept, or the documentation states otherwise
  after the test shows actual behavior.

Tests: E2EHost unit tests that build configuration with a temporary key-per-file directory, covering:

- precedence;
- a trailing newline in the username;
- a trailing newline in an API key (`IsValidApiKey`);
- a missing directory.

A smoke-test case mounts a secret file in place of `Auth__PasswordHash` and still signs in.

## 11. Documentation changes when shipped (PR 4 unless noted)

Several of these sentences are shared with other designs. Design 02's PR 2 rewrites the forwarded-headers bullet next
to the Compose bullet in AGENTS.md "Configuration and security", and design 07 edits the same storage paragraph and
bullet as PR 3. Whichever PR lands second rewrites a shared sentence (X8), so the line numbers below will have moved by
then.

### README.md

- A new section, "Run with Docker Compose", under "Getting started", covering:
  - prerequisites: a Linux x64 Docker host and Compose 2.24 or later;
  - obtaining the image;
  - the runbook in section 9;
  - the two environment files and what each is for;
  - `AllowedHosts` for Compose, linking the existing "Allowed hosts" section;
  - storage-path guidance: point `Storage__Path` and `Storage__TvPath` at the mount targets, never their parent;
    network shares must be mounted first; verify against `df`; Docker Desktop is not supported for storage previews;
  - backup, upgrade, and rollback;
  - limitations: plain HTTP, never on the internet, no healthcheck, x64 only, one instance per data directory,
    secrets visible to `docker inspect`.
- "Package a Docker image" (`README.md:329-350`) points to the Compose section, and its `docker run` text gains the
  connection string and data mount if PR 2 found them necessary.
- The technology list (`README.md:145`) adds "Sample Docker Compose deployment".
- .NET version mentions are updated in PR 1.

### AGENTS.md

- "Product context" (line 17): remove "Compose deployment" from the list of things that are not implemented.
- "Repository layout": add `deploy/compose/`, a sample Compose definition and example environment files that are never
  filled in.
- "Configuration and security" (lines 272-273): replace "No Compose definition exists; do not document Compose
  deployment as supported" with the invariants:
  - the sample binds to loopback by default;
  - media mounts are read-only with `create_host_path: false`;
  - configuration enters only through environment files (or `/run/secrets` after PR 5);
  - nothing is baked into the image;
  - no `AllowedHosts` wildcard;
  - no healthcheck that requires an anonymous endpoint or a loopback `AllowedHosts` entry;
  - `TestDockerImage` must pass for any change to the image, the sample, startup validation, or the host filter.
- "Atom build automation" target table: add `TestDockerImage` (PR 2).
- "Architecture and runtime behavior", storage bullet: the container root-mount refusal (PR 3).

### ROADMAP.md

- Remove item 1 as the roadmap's own rule requires ("When an item ships, move its description into README.md and
  AGENTS.md and remove it from here").
- The roadmap cross-references items by number: "See item 2" under "Not planned", and "only with item 6" in item 3.
  Removing item 1 and renumbering would break them. Either keep the remaining numbers, or replace numeric references with
  item names, such as "Running behind a TLS reverse proxy". Name references are recommended, because they survive the
  next removal too.
- Item 2 (TLS reverse proxy) gains a note that its documentation should extend the Compose sample, for example with a
  proxy service on a shared network.

### This design document

Owner decision 12: delete it when PR 4 merges, or keep it under `docs/design/` as a record and mark it "Implemented".

## 12. Risks

| Risk | Effect | Mitigation |
|---|---|---|
| Storage path outside a bind mount | Preview measured against Docker's data-root disk | PR 3 guard. Guidance to use the mount targets. `df` check after deploying |
| Network share not mounted when the container starts | Bind mount captures the empty directory, so the wrong disk is measured | Mount ordering, or `nfs`/`cifs` Docker volumes, which fail the start. `create_host_path: false` covers missing paths only |
| Docker Desktop host | Storage figures come from the VM share | Documented as unsupported for storage previews |
| Published on `0.0.0.0` | LAN-wide, or internet exposure on a host with a public address. Docker bypasses ufw and firewalld rules | Loopback default. The README warns about firewall bypass and the existing "never expose" rule |
| Plain HTTP on the LAN | Password and session cookie in clear on the LAN | Existing documented limitation. TLS is item 2 |
| Restart loop on misconfiguration | Repeated restarts and log noise | Docker backs off. The log names the key. Nothing is migrated or served in the meantime |
| Data directory permissions | First start fails with a SQLite error | Runbook step 4. The smoke test proves the path works as UID 1654 |
| SQLite on a network share | Database corruption, audit trail lost | Documented: local disk only |
| Data directory deleted | Policies, history, and the deletion audit trail lost | Backup guidance. Bind mount rather than an anonymous volume, so `down --volumes` cannot remove it |
| Two instances on one database | Concurrent schedulers and deletions not serialized | Documented: one instance per data directory |
| `SIGKILL` during a deletion | Audit entry left pending | 45-second grace period. Pending is already the designed "may have been deleted" state |
| Secrets in the environment | Visible to `docker inspect` and root on the host | Mode 600 `cleanarr.env`. Docker access is already root-equivalent. Optional PR 5 |
| Filled-in env file committed | Credential leak | `.gitignore` entries. Only `*.example` files are tracked |
| Unexpected write on the read-only root | 500 error or startup failure | The smoke test renders `/login` and signs in on the hardened sample. Add a tmpfs rather than dropping `read_only` |
| Same-named image pulled from a registry | Running an image the owner never built | `pull_policy: never` until a registry is chosen |
| Forward-only migrations | An older image may not start after an upgrade | Back up before upgrading. Documented |
| Toolchain drift | CI jobs fail before any check runs | PR 1 first |
| Atom wiring differs from this design | The smoke job cannot find the archive | Confirm in PR 2 with `atom gen` output. Fallback in section 8.3 |
| Base image changes the user, port, or distribution | Mount permissions or port break | Smoke-test metadata assertions fail the build first |

## 13. Open decisions for the owner

1. **Where the image comes from.** Options:
   - (a) a local `atom BuildDocker` plus `docker load`, as today;
   - (b) attach `cleanarr.tar.gz` to each GitHub release from `PushToRelease`, consuming the tested artifact;
   - (c) push to a registry such as GHCR from the `Build` workflow on release. That needs `packages: write`, a
     `ContainerRegistry` push, version and `latest` tags, and optionally signing and provenance.

   The recommendation is (b) now and (c) if the repository becomes public. Whatever is chosen, the README's "Get the
   image" step and the sample's `CLEANARR_IMAGE` and `CLEANARR_PULL_POLICY` defaults follow it.
2. **Architectures.** x64 only (today), or also `linux-arm64` for ARM NAS and single-board hosts. arm64 means
   `ContainerRuntimeIdentifiers`, a second archive or a multi-arch push, and a smoke test on `ubuntu-24.04-arm`.
3. **Default published address.** Loopback (proposed) or the LAN. With loopback, the owner must set
   `CLEANARR_BIND_ADDRESS` deliberately for LAN use.
4. **Container storage guard (PR 3).** Settled: required, not optional. The merged sequence lands it as step 6, and
   design 07 builds on it (07 PR 1 moves the guard into `StorageVolumeMeasurer`). Documentation alone is not enough.
5. **File-based secrets (PR 5).** Now, later, or not at all.
6. **Healthcheck.** None (proposed), or the TCP-only `probe` command in section 6.6.
7. **Restart policy.** `unless-stopped` (proposed) or `on-failure:N`.
8. **Local runs of `TestDockerImage`.** Whether agents may run it locally, given that it uses synthetic configuration
   only. If yes, AGENTS.md should say so explicitly as an exception to "anything else that starts `src/Cleanarr`".
9. **Smoke test on every pull request.** Run it in Validate (proposed), at the cost of an artifact upload and a few
   minutes, or only in Build.
10. **Sample location.** `deploy/compose/` (proposed) or a root `compose.yaml`.
11. **Base image pinning.** A floating `aspnet:11.0` (proposed), or a pinned digest with Dependabot updates.
12. **This document after shipping.** Delete it, or keep it as an implemented record.
