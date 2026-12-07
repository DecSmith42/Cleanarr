# Design: Free-space planning across several volumes (roadmap item 7)

Status: shipped (PRs 1-6 and optional PR 7), kept as an architecture record. Optional PR 8 (hardlink detection) is
closed, not planned (owner decision, 2026-12-07). Where the
code differs from this design, the "As shipped" notes under PRs 5, 6 and 7 in section 15 say so, and the code wins. It planned the work
for
[`ROADMAP.md`](../../ROADMAP.md) item 7, "Free-space planning across several volumes", and must be read with the safety
rules in [`AGENTS.md`](../../AGENTS.md). It interacts with the Compose design in
[`01-compose-deployment.md`](01-compose-deployment.md) (section 3.9) and with designs 06 and 08 (section 3.10). It
follows the cross-cutting decisions X1-X8 in [`README.md`](README.md), which win over anything here that disagrees.

All paths, host names, volume names, and titles in this document are placeholders: `/remote/...` stands for a path as
Radarr or Sonarr report it, `/media/...` and `D:\...` for a path as Cleanarr sees it, `nas.example` for a file server
(RFC 2606), `disk_a`-style names for owner-chosen volume labels, and "Sample Film A" for a title. None of them describes
a real system.

## Contents

1. Goal and scope
2. Summary of decisions
3. Current state
4. Concepts and invariants
5. Configuration
6. Volume measurement and identity
7. Domain changes
8. Application changes
9. Persistence and migration
10. Recommendation algorithm per volume
11. Combined movie and TV projection
12. UI changes
13. Space that a deletion may not free
14. Tests
15. PR breakdown
16. Documentation updates
17. Risks
18. Open decisions for the owner

## 1. Goal and scope

### Goal

Let a library span several storage volumes. Cleanarr measures each volume and assigns each movie and each whole series
to the volume that holds its files, using an explicit mapping from Radarr's and Sonarr's own paths. It then previews
recommendations for each volume separately. A movie or series counts toward a volume only when Cleanarr can show from
configuration that it is on that volume. Movie and TV savings are added together only for the same physical volume, and
only as a labelled projection, never as one merged selection.

Every existing guarantee is kept:

- Missing, stale, unmapped, or ambiguous data is never treated as permission to clean up. An item that cannot be
  assigned is excluded from every volume's recommendation and shown with an explicit finding.
- Recommendations stay preview only. Deletion still goes through the existing confirmed flows, the management
  services, revalidation, and `DeletionAuditor`.
- Movies and TV keep independent policies, buffers, protections, identities, and previews.
- Existing single-path configuration (`Storage:Path`, `Storage:TvPath`) behaves exactly as today. Stored runs and
  snapshots are never changed or backfilled.

### In scope

- A configuration schema for named volumes and Radarr/Sonarr path-prefix mappings, validated at startup.
- Volume identity on Windows and Linux, so that two configured paths on one physical volume are measured and counted
  once.
- Parsing the Radarr movie folder path and the Sonarr series and episode-file paths, and mapping them to
  application-owned locations without leaking DTOs.
- Allocation of each ranked item to a volume at ranking time, persisted additively, plus a storage-layout fingerprint
  on each run.
- Per-volume recommendation workflows for movies and TV, per-volume measurement records on runs, and per-volume
  `Storage` source failures.
- Ranking-page UI per volume, with delete-through-rank scoped to one volume, and a read-only `/storage` page showing the
  same-volume movie plus TV projection.
- Deterministic tests with fake volume sources, and a new E2E scenario.

### Out of scope

- Detecting hardlinks, recycle-bin moves, and filesystem snapshots, which can make a deletion free less space than
  reported. These are documented limitations, with optional follow-ups (section 13, open decisions 6 and 7).
- Verifying each file's real location on disk. Cleanarr does not read individual media files (section 5.1).
- Automatic cleanup, per-season deletion, and any change to deletion revalidation or audit semantics. Automation v1
  (design 08) refuses volume mode (X6). Per-volume-group automation targets are a later design (section 3.10).
- Per-volume season previews. Design 06's season preview is withheld in volume mode for v1 (section 8.6).
- Per-volume buffer targets. Each library's policy buffer applies to each of its volumes (open decision 3).
- Multi-volume support on platforms other than Windows and Linux. Elsewhere, a second volume is withheld (section 6.4).

## 2. Summary of decisions

| # | Topic | Decision |
|---|---|---|
| D1 | Mapping shape | A Radarr or Sonarr **path prefix maps directly to a named volume**. Cleanarr never turns a remote path into a local path, and never reads item files |
| D2 | Volumes | `Storage:Volumes:<name>:Path` names one directory per free-space pool. Cleanarr measures that directory as today. Several prefixes may map to one volume, which is how the owner groups pooled filesystems |
| D3 | Matching | Longest whole-segment prefix, per source. Windows-style prefixes (drive letter or UNC) match case-insensitively with either separator. POSIX prefixes match ordinally and case-sensitively. No implicit identity mapping |
| D4 | What is allocated | Movies by the Radarr movie folder (`path`). Series by the Sonarr series folder (`path`). File paths, where reported, are a consistency check only, because both apps build them from the folder (section 3.6) |
| D5 | Unassignable items | Findings `storage-path-missing`, `storage-path-invalid`, `storage-path-unmapped`, `storage-path-inconsistent`. Such items are excluded from every volume and listed separately. The run still completes. One `StorageAllocation` entry with a count and `Informational` severity (X3) is added to its source failures (section 8.3) |
| D6 | Modes | **Legacy mode** when `Storage:Volumes` is empty: output identical to today. **Volume mode** when it is set. Setting legacy keys as well is a startup error |
| D7 | Startup validation | Structural errors (names, references, duplicate prefixes, relative paths, unknown keys) fail startup and name the key, never the value. A missing, unmounted, or unmeasurable path stays a per-volume runtime failure |
| D8 | Where allocation lives | Computed once at ranking time and persisted per snapshot (volume name plus finding code). Recommendations are still computed at query time from stored snapshots plus fresh measurements |
| D9 | Layout fingerprint | SHA-256 of the normalized layout, stored on each run. A run whose fingerprint differs from the current layout, including every pre-feature run, has its recommendations withheld as `RankingOutdated` |
| D10 | Volume identity | Windows: volume GUID path, or for UNC the remote volume serial plus total size. Linux: `major:minor` from `/proc/self/mountinfo` for the matched mount. Used live only, never persisted, never part of the fingerprint |
| D11 | Duplicates | Configured volumes with the same identity merge into one **volume group** for that measurement: one free figure, one selection over all their items. With more than one volume configured, a volume whose identity is unknown is withheld |
| D12 | Equal figures | Two groups that report equal free and total bytes get a warning, not a merge |
| D13 | Buffer | Each library's existing policy `FreeSpaceBufferBytes` applies to each volume group that library maps to |
| D14 | Selection | The existing `StorageRecommendationSelector` and `SeriesRecommendationSelector`, unchanged, run once per volume group over the items allocated to it |
| D15 | Combined preview | A per-group **projection** on `/storage`: free plus the movie preview plus the TV preview, shown only when both are available for the same group in one measurement set. It is not a recommendation and has no target of its own |
| D16 | Bulk delete | Delete-through-rank is per volume group. The page reloads the overview and checks that the group is still available with the same members before confirming. TV gains the reload that movies already do, in both modes (README defect 5) |
| D17 | Privacy | Item paths are never persisted, logged, put in telemetry, or written into failure text. Failures name the volume label and use fixed messages |
| D18 | Hardlinks | Documented limitation for v1. Link-count detection needs file visibility that D1 and the Compose design do not give (open decision 6) |

## 3. Current state

### 3.1 Configuration and wiring

- `src/Cleanarr/appsettings.json:19-22` defines `Storage:Path` and `Storage:TvPath`, both blank.
- `src/Cleanarr/Program.cs:45` registers `HostStorageVolumeSource` as the singleton `IStorageVolumeSource`.
  `Program.cs:47-53` registers a `FileSystemStorageMeasurementProvider` only when `Storage:Path` is non-blank.
  `Program.cs:55-61` does the same for `FileSystemTvStorageMeasurementProvider` and `Storage:TvPath`. Nothing
  validates the storage section at startup. A missing path surfaces only when it is measured.
- `src/Cleanarr.Application/DependencyInjection/ApplicationServiceCollectionExtensions.cs:77` falls back to
  `NullStorageMeasurementProvider`, and line 26 to `NullTvStorageMeasurementProvider`. Both always return null, so an
  unset path withholds previews.

### 3.2 Measurement

- `src/Cleanarr.Application/Storage/FileSystemStorageMeasurementProvider.cs:10-53` measures one configured path. It
  throws on a blank path (19-20) or a missing directory (22-23), resolves the path (25), then either measures the
  directory directly when the source `MeasuresAnyDirectory` (27-28), or picks the longest whole-segment mount-point
  prefix (29-30, 43-52). A not-ready volume throws (32-33).
- `src/Cleanarr.Application/Storage/IStorageVolumeSource.cs:11-33` has `MeasuresAnyDirectory`, `DirectoryExists`,
  `ResolvePath`, `GetMountPoints`, and `Measure`. It exposes no volume identity.
- `src/Cleanarr/Services/HostStorageVolumeSource.cs`:
  - On Windows, `Measure` calls `GetDiskFreeSpaceEx` on the directory itself (39-42, 53-69), which handles drive
    letters, mounted folders, and UNC shares. `ERROR_NOT_READY` returns null, and anything else throws an `IOException`
    with a fixed message (65-68).
  - Elsewhere, `ResolvePath` follows symbolic links segment by segment, up to 40 (20-31, 71-93). `GetMountPoints`
    returns `DriveInfo.GetDrives()` roots (33-37), and `Measure` reads `DriveInfo` for the mount point (44-51).
  - `DriveInfo` exposes no device number, so nothing today can tell two mount points apart by the filesystem behind
    them.
- `src/Cleanarr.Application/Storage/StorageMeasurementFailure.cs:12-17` classifies `IOException`,
  `UnauthorizedAccessException`, `InvalidOperationException`, `ArgumentException`, and `SecurityException` as
  measurement failures.
- `src/Cleanarr.Application/Television/FileSystemTvStorageMeasurementProvider.cs:7-14` wraps the movie provider with its
  own path and no fallback.

### 3.3 Movie recommendation and withholding

`src/Cleanarr.Application/Storage/StorageRecommendationWorkflow.cs`:

- A measurement failure returns `Failed` (41-50), and a null measurement returns `Unavailable` (52-53).
- A measurement older than `StorageMeasurementFreshnessThreshold` returns `Stale` (59-63). Unlike TV, a future-dated
  measurement is not checked.
- `GetOutdatedRankingReason` (86-104) withholds as `RankingOutdated` when any snapshot used another policy version
  (92-93), when a rankable snapshot is future-dated or older than `DataFreshnessThreshold` (95-98), or when a company or
  Radarr-tag rule was added or updated after the run (100-103).
- Snapshots now covered by a movie, manual, or person rule are dropped (77-79, 106-125).
- The selector receives the remaining candidates, the single measured free figure, and the policy buffer (81).

`src/Cleanarr.Domain/Recommendations/StorageRecommendationSelector.cs:33-82` orders by score, then last watch, then
viewers, then size, then TMDb ID, and selects until free plus cumulative reclaim reaches the buffer. It is pure and
deterministic. `StorageRecommendationOutcome.cs:4-15` has the statuses `Available`, `Unavailable`, `Stale`, `Failed`,
and `RankingOutdated`.

`src/Cleanarr.Application/Ranking/RankingQueryService.cs:38-67` recomputes the outcome on every page load from the
latest stored snapshots. This is why allocation must be stored with the snapshots (D8): at query time, Radarr's paths
are no longer available.

`src/Cleanarr.Persistence/Repositories/RankingSnapshotRepository.cs:95-119` (`GetLatestAsync`) returns the snapshots of
the **latest completed** run, not the latest run. A run that fails on inventory still starts, but saves no snapshots,
so the page can show an older run's snapshots while `LatestRun` is a newer failed run. Everything this design keys to a
run (fingerprint, allocations, volume measurements) is therefore read from the `RunId` on the snapshots being
recommended from. For TV, it is the completed run returned by `GetLatestCompletedRunAsync`
(`TvRankingServices.cs:238-246`). It is never read from "the latest run".

### 3.4 How a measurement failure is recorded on the movie run

`src/Cleanarr.Application/Ranking/RankingWorkflow.cs`:

- After the snapshots are saved, `BuildRecommendationAsync` (line 199 onward) measures again. A classified failure
  (213) becomes a `RankingRunSourceFailure` with `Source = RankingInputGatherer.SourceNames.Storage` (219-221; the
  constant `"Storage"` is defined at `RankingInputGatherer.cs:296`) whose message is `ex.Message` or the exception type
  name. The run still completes.
- Lines 104-121 append that failure to the gathered failures and pass the single free/total/as-of figures and the
  recommendation totals to `CompleteRunAsync`.
- `src/Cleanarr.Persistence/Entities/RankingRunEntity.cs:21-25` stores one `StorageFreeBytes`, `StorageTotalBytes`,
  and `StorageAsOfUtc` per run.

The persisted failure text is `ex.Message` (line 222). Cleanarr's own messages on this path are fixed text, but .NET
exceptions raised from `HostStorageVolumeSource` are not: `Path.GetFullPath` (line 22), `DriveInfo` (46-49), and
`DirectoryInfo.LinkTarget` (81) can throw messages that contain the configured path, and nothing stops them from being
persisted. Per-volume failures must use fixed messages (D17), and 07 extends the same fixed-message and category rule
to the legacy movie `Storage` failure in PR 4 (section 6.8).

### 3.5 TV

`src/Cleanarr.Application/Television/TvRankingServices.cs:101-223` (`TvStorageRecommendationWorkflow`):

- A measurement failure returns "TV storage measurement is unavailable." (124-127). A null measurement returns the
  `Storage:TvPath` message (129-130). That is how an unset `TvPath` withholds TV previews.
- It withholds a future-dated, stale, or invalid (`free > total`) measurement (134-137), another policy version
  (139-140), stale or future-dated source data (142-143, 193-206), and any protection change after the run (149-150).
- It selects with `SeriesRecommendationSelector` (`src/Cleanarr.Domain/Television/SeriesEvaluator.cs:323` onward)
  against a deficit (152-173).

`src/Cleanarr.Application/Television/TvRankingWorkflow.cs:84-101` stores the preview's single figures on the TV run.
**The TV run records no `Storage` source failure**: the TV workflow turns a measurement failure into an unavailable
preview, and the run never sees an exception. `src/Cleanarr.Persistence/Entities/TvEntities.cs:88-96` holds the TV run's
single storage figures.

### 3.6 How Radarr and Sonarr paths reach the application today

They do not reach it.

- `src/Cleanarr.Radarr/RadarrMovie.cs` deserializes `path` (58), `folderName` (79), `rootFolderPath` (96-97), and on
  `RadarrMovieFile` `relativePath` (187) and `path` (189).
- `src/Cleanarr.Application/Radarr/RadarrMovieMapper.cs:46-60` (`MapFileState`) keeps only `HasFile`, the size
  (`movieFile.size`, else `sizeOnDisk`), and the effective added date. `RankingInputGatherer.cs:122` uses it. No path
  reaches `MovieScoringInput`, `RankingCandidate` (`src/Cleanarr.Application/Ranking/RankingCandidate.cs:10-21`), or
  `RankingSnapshot`.
- `src/Cleanarr.Sonarr/SonarrSeries.cs:3-28` and `SonarrEpisodeFile.cs:3-15` carry no path fields at all.
  `src/Cleanarr.Application/Television/SonarrInventoryProvider.cs:72-111` deduplicates episode files and maps them to
  `SeriesFile(FileId, SizeBytes, AddedUtc)` (`src/Cleanarr.Domain/Television/SeriesModels.cs:38`).

PR 3 makes `Cleanarr.Sonarr` deserialize the series and episode-file `path`, and maps both clients' paths to
`ArrStorageLocation` (section 8.2). Verified in upstream source (`develop` branches, read for PR 3; not yet confirmed by
a recorded response from a real server):

- Sonarr's episode-file resource (`Sonarr.Api.V3/EpisodeFiles/EpisodeFileResource.cs`) has `path` and `relativePath`.
  Its only mapping sets `path` to `Path.Combine(series.Path, relativePath)`, and `GET api/v3/episodefile?seriesId=`
  uses it. Every episode file is therefore reported under the series folder, unless `relativePath` is rooted, in which
  case `Path.Combine` returns `relativePath` unchanged.
- Sonarr's `GET api/v3/series` (`Sonarr.Api.V3/Series/SeriesController.cs`) returns `path`, copied from the series,
  and `rootFolderPath`, which the controller derives from `path` through the root folder service.
- Radarr's `MovieFileResource` (`Radarr.Api.V3/MovieFiles/MovieFileResource.cs`) has a public mapping that sets `path`
  to `Path.Combine(movie.Path, relativePath)` and a private one that leaves it null. `MovieResource`'s mapping builds
  the embedded `movieFile` through the public one. `MovieController`'s list endpoint then sets statistics, `hasFile`,
  `sizeOnDisk` and `rootFolderPath`, but nothing touches `movieFile`, so `movieFile.path` is set whenever Radarr loads
  the movie file. That contradicts the earlier assumption that it may be
  null. Cleanarr still tolerates a null `movieFile.path`, as section 7 requires, because whether every movie's file is
  loaded for the list was not confirmed from source.

All three still need a recorded response from a real Radarr and Sonarr v3 server. The integration tests use synthetic
responses with and without each path.

Consequence for D4: the movie or series folder decides the volume. A file path, when reported, must agree with the
folder, otherwise the item is `storage-path-inconsistent`. A folder that contains a symbolic link or a mount point into
another volume cannot be detected without file visibility (section 17).

### 3.7 UI

- `src/Cleanarr/Components/Pages/Ranking.razor:106-198` renders one "Storage recommendation" card from the single
  outcome, including the delete-through-rank control (175-188).
- `BuildRows` (537 onward) keys recommendation rank by TMDb ID (`recommendationByTmdbId`), so it assumes one rank per
  movie.
- `DeleteThroughRankAsync` (793 onward) reloads the overview, refuses unless the status is `Available`, and confirms
  with "reclaiming up to" the cumulative bytes.
- `src/Cleanarr/Components/Pages/TvRanking.razor:117-160` renders the TV card with the text "This is a separate preview,
  not additional savings to add to a movie preview on the same volume." Ranks are kept in `_ranks[SonarrId]` (455,
  539). **`DeleteThroughRankAsync` (713 onward) does not reload the overview before confirming**, unlike the movie page.
  This was defect 5 in the design README, since fixed by the standalone `fix/tv-bulk-delete-reload` PR.
- Run failure details differ between the pages. `Ranking.razor` `GetFailureDetails` (619) lists snapshots whose
  `SourceDataTimestamps[source]` is present and null, so a source with no timestamp key lists nothing.
  `TvRanking.razor` `GetFailureDetails` (622) calls `FailureAffects` (635-640), which matches the hard-coded names
  `TMDb`, `Tautulli`, and `Sonarr` and returns false for any other source. X8 makes it match by source key like the
  movie page.

### 3.8 Persistence

The latest migration is `20261022153340_AddDeletionAudits`. Run tables hold single storage figures (sections 3.4 and
3.5). `RankingSnapshotEntity.ReclaimableBytes` (line 35) and `TvSnapshotEntity.StoredBytes` (line 142) hold item sizes.
Nothing stores a path or volume.

### 3.9 Tests, E2E, and item 1

- `tests/Cleanarr.Application.Tests/Storage/FileSystemStorageMeasurementProviderTests.cs:239` has a
  `FakeVolumeSource` keyed by mount point, with `MeasuresAnyDirectory`, `Resolve`, and `MeasuredPaths`.
  `StorageRecommendationWorkflowTests.cs` covers the statuses.
- `src/Cleanarr.E2EHost/Scenarios/ScenarioDefinition.cs:25-28` takes one movie `IStorageMeasurementProvider` and one TV
  provider per scenario. The fakes `FakeStorageMeasurementProvider` and `FakeTvStorageMeasurementProvider` return a
  fixed measurement or throw.
- Item 1 (`01-compose-deployment.md`) mounts `/media/movies` and `/media/tv` read-only. Its sections 4 and 6.7 already
  limit "Cleanarr does not translate Radarr or Sonarr paths" and "The container paths of Radarr and Sonarr do not
  matter" to single-path mode, and say that volume mode needs path mappings while still translating nothing (D1). Its
  PR 3 adds `RefusesRootMount` to `IStorageVolumeSource`.
  - The only item 1 wording 07 changes is section 6.7's "A library spread over several volumes is not supported
    (roadmap item 7)" (`01-compose-deployment.md:565`), and the matching sentence in the README Compose section that
    item 1's PR 4 writes. Section 16 lists the change.
  - Both designs add members to `IStorageVolumeSource`. The additions are independent, and whichever PR lands second
    rebases. The root-mount refusal applies to each volume, because each volume is measured through the same
    provider logic (section 6.1).

### 3.10 Designs 06 and 08

07 lands after design 06 and before design 08's execution (README "Merged sequence"). It relies on:

- **X3 source-failure severity.** Every failure 07 records carries a severity (sections 8.3 and 8.7). 07 uses the
  severity field from X3, which 03 PR 3 added to both `RankingRunSourceFailureEntity` and `TvRunFailureEntity`, with
  existing rows migrated as `Blocking`. 07 PR 3 reuses it and adds no severity column.
- **Design 06 season preview (06 section 9).** It is withheld in volume mode for v1 (section 8.6). Legacy mode and
  single-row season deletion are unaffected, because neither depends on a per-volume preview.
- **The 06-D17 changed-series exclusion.** It applies in 07's per-volume TV branch, per group (sections 8.6 and
  10). It reads `IDeletionAuditHistory.GetSentSinceAsync`, which design 06 adds. That query is keyed on a `Pending` row
  or on a sent DELETE's `CompletedUtc`, never on `AttemptedUtc` (06 section 9).
- **X6 automation.** Design 08 v1 refuses every automation policy except Off when volume mode is configured, at save and
  at run time. 07 only exposes the mode (`StorageLayout.IsLegacy`). The refusal belongs to design 08. Per-volume-group
  automation targets are a later design, which could build on 07's per-group allocation and measurement.
- **Defect 5 (TV bulk delete without reload).** Fixed by the standalone `fix/tv-bulk-delete-reload` PR in legacy
  mode. PR 5 adds the per-group checks in volume mode. Design 08 PR 4 depended on the fix.
- **X8 conventions.** 07's TV failure sources extend `FailureAffects` (section 12.2), and shared README and AGENTS.md
  sentences are rewritten by whichever PR lands second (section 16).

## 4. Concepts and invariants

| Term | Meaning |
|---|---|
| Volume | An owner-named free-space pool, with one measurement `Path` that Cleanarr can see |
| Mapping | `(Source, RemotePath) -> Volume`, where `Source` is `Radarr` or `Sonarr` and `RemotePath` is a prefix in that app's own filesystem view |
| Allocation | The result of mapping one item's folder: a volume name, or a finding code. Decided at ranking time, stored per snapshot |
| Measurement set | One live measurement of every configured volume: status, free and total bytes, as-of time, and identity |
| Volume group | Configured volumes that share one identity in a measurement set. A group is the unit of selection and display |
| Layout fingerprint | A hash of the normalized volumes and mappings, stored on each run |

Invariants. Each one gets a test in section 14.

1. An item counts toward a group's selection only when its stored allocation names a member of that group, and that
   allocation was produced under the current layout fingerprint, read from the run that the recommended snapshots
   belong to.
2. An item without such an allocation is never selected for any group, and is listed with its finding.
3. Groups are formed only from volumes that measured `Available` with a known identity (or the single configured
   volume). Such a group is selected from only when the library-level checks pass and its measurement is fresh for
   that library. A volume that is not `Available` forms no group. It is withheld with its own status, and its items
   are listed as on a withheld volume. A failed volume cannot be compared with any other, so another volume that is
   physically the same selects from its own items only. That under-recommends, which is the safe direction (section
   6.5).
4. One physical volume never gets two independent selections in one measurement set (D11). The remaining known gap is
   an identity that differs while free space is shared (section 6.6).
5. Movie and TV selections never mix. A combined figure exists only for one group, in one measurement set, with both
   previews available (D15).
6. Legacy mode produces exactly today's recommendation outcome objects, given the same inputs. This covers the
   recommendation outcomes only: PR 4 deliberately replaces the legacy movie `Storage` failure text with fixed text
   (section 6.8). The legacy TV bulk delete already reloads before confirming (defect 5, fixed by a standalone PR).
7. Historical rows are never updated. A run made before this feature reads back with no allocation and no fingerprint.

## 5. Configuration

### 5.1 Shape

```json
{
  "Storage": {
    "Volumes": {
      "disk_a": { "Path": "/media/disk_a" },
      "disk_b": { "Path": "/media/disk_b" }
    },
    "PathMappings": [
      { "Source": "Radarr", "RemotePath": "/remote/movies", "Volume": "disk_a" },
      { "Source": "Radarr", "RemotePath": "/remote/movies-uhd", "Volume": "disk_b" },
      { "Source": "Sonarr", "RemotePath": "/remote/tv", "Volume": "disk_b" }
    ],
    "MeasurementTimeout": "00:00:10"
  }
}
```

`MeasurementTimeout` is optional, defaults to 10 seconds, and applies only in volume mode (section 8.4).

Environment-variable form, as used by the Compose `env_file`:

```text
Storage__Volumes__disk_a__Path=/media/disk_a
Storage__Volumes__disk_b__Path=/media/disk_b
Storage__PathMappings__0__Source=Radarr
Storage__PathMappings__0__RemotePath=/remote/movies
Storage__PathMappings__0__Volume=disk_a
Storage__PathMappings__1__Source=Radarr
Storage__PathMappings__1__RemotePath=/remote/movies-uhd
Storage__PathMappings__1__Volume=disk_b
Storage__PathMappings__2__Source=Sonarr
Storage__PathMappings__2__RemotePath=/remote/tv
Storage__PathMappings__2__Volume=disk_b
```

Windows example. Radarr runs on the same host, so its paths and Cleanarr's are the same strings, but the mapping is
still written out (D3: no implicit identity mapping):

```json
{
  "Storage": {
    "Volumes": {
      "pool": { "Path": "D:\\Media" },
      "disk_two": { "Path": "D:\\Media\\Disk2" },
      "nas": { "Path": "\\\\nas.example\\media" }
    },
    "PathMappings": [
      { "Source": "Radarr", "RemotePath": "D:\\Media\\Movies", "Volume": "pool" },
      { "Source": "Radarr", "RemotePath": "D:\\Media\\Disk2\\Movies", "Volume": "disk_two" },
      { "Source": "Sonarr", "RemotePath": "\\\\nas.example\\media\\tv", "Volume": "nas" }
    ]
  }
}
```

Here `D:\Media\Disk2` is a mounted folder holding a second volume. Remote prefixes are matched longest first, so a movie
under `D:\Media\Disk2\Movies` maps to `disk_two`, not `pool`. Identity (section 6.2) confirms that the two are different
volumes.

Why a prefix maps straight to a volume (D1), rather than to a local path as the *arr remote path mappings do:

- The Compose design (item 1) mounts only a directory on each volume, read-only, so that Cleanarr can measure it.
  Cleanarr never sees most item folders, so a translated local path could not be checked anyway.
- No translation step means no local-path normalization of foreign paths, which removes a class of bugs: Windows Radarr
  and Linux Cleanarr, case folding, and `Path.GetFullPath` applied to a string from another operating system.
- What is checked is limited to what can be checked: the volume's own `Path` is measured, and its identity is resolved.
  The cost is that a mapping pointing at the wrong volume cannot be detected (section 17, open decision 8).

Alternative considered and rejected: remote-to-local translation followed by matching against volume roots. It needs a
second set of paths and still gives no verification without per-file access.

### 5.2 Compose example (for item 1's sample, as a commented alternative)

```yaml
    environment:
      Storage__Volumes__disk_a__Path: /media/disk_a
      Storage__Volumes__disk_b__Path: /media/disk_b
    volumes:
      - type: bind
        source: /path/to/disk_a/movies
        target: /media/disk_a
        read_only: true
        bind:
          create_host_path: false
      - type: bind
        source: /path/to/disk_b/media
        target: /media/disk_b
        read_only: true
        bind:
          create_host_path: false
```

The mappings go in `cleanarr.env`, because the owner fills in Radarr's and Sonarr's container paths. Legacy keys
`Storage__Path` and `Storage__TvPath` must then be removed from `environment:` (D6).

### 5.3 Remote-path matching rules (Domain, pure)

The configured prefix decides the style:

- **Windows style:** the prefix matches `^[A-Za-z]:[\\/]` or starts with `\\`. `/` and `\` are equivalent, runs of
  separators collapse to one (except the leading `\\` of a UNC path), a trailing separator is ignored, and comparison
  is `OrdinalIgnoreCase`.
- **POSIX style:** the prefix starts with `/`. Runs of `/` collapse, a trailing `/` is ignored, and comparison is
  `Ordinal`. The prefix `/` alone is allowed and matches every POSIX path.
- An item path of the other style never matches.
- A match is whole-segment: `/remote/movies` contains `/remote/movies/x` and itself, but not `/remote/movies2`. This
  mirrors `FileSystemStorageMeasurementProvider.IsWithin` (lines 50-52).
- The longest matching prefix within the item's source wins. Exact duplicates are rejected at startup, so ties cannot
  happen.
- Radarr mappings apply only to Radarr items, and Sonarr mappings only to Sonarr items.
- An item path that is empty, not absolute in either style, or contains a `.` or `..` segment, a NUL, or a control
  character is `storage-path-invalid`. Nothing is resolved or normalized beyond the rules above. No I/O happens.

### 5.4 Startup validation

`Cleanarr.Application` does not reference `IConfiguration`. Its existing pattern takes an options delegate
(`AddCleanarrApplication(options => ...)`, `Program.cs:63` onward). So the work is split in two:

- `src/Cleanarr/Storage/CleanarrStorageConfiguration.cs`, in the web project, beside `CleanarrAuthConfiguration`. It
  reads the `Storage` section into a plain `StorageLayoutOptions` record (volumes as name to path, mappings as an
  indexed list, and the timeout), and performs the unknown-key check, which needs the raw `IConfiguration`. It is
  called from `Program.cs` before `Build()`, as `CleanarrAuthConfiguration.Validate` is.
- `StorageLayoutFactory.Create(StorageLayoutOptions)`, in `Cleanarr.Application/Storage`. It applies every other rule
  and returns a `StorageLayout`. It builds key paths such as `Storage:PathMappings:2:Volume` from the record's indexes
  and names, so its messages match the configuration keys. This keeps the rules testable in
  `Cleanarr.Application.Tests`.

The `StorageLayout` is registered as a singleton and never rebound, so a configuration reload cannot change it. A
change needs a restart, as `AllowedHosts` does.

Known keys under `Storage` are `Path`, `TvPath`, `Volumes`, `PathMappings`, and `MeasurementTimeout`. Each volume
accepts `Path` only. Each mapping accepts `Source`, `RemotePath`, and `Volume` only.

Each error throws `InvalidOperationException` and names the configuration key, never its value.

| Rule | Example message |
|---|---|
| `Storage:Volumes` has entries, and `Storage:Path` or `Storage:TvPath` is non-blank | "Storage:Path and Storage:TvPath cannot be combined with Storage:Volumes. Remove the legacy keys." |
| Volume mode only: an unknown key under `Storage` or under a volume or mapping (for example a misspelt `PathMapping`). In legacy mode an unknown key is logged as a warning, so an existing configuration that starts today keeps starting | "Storage:PathMapping is not a recognised storage setting." |
| `MeasurementTimeout` not a positive `TimeSpan` of at most 5 minutes (volume mode only; ignored in legacy mode) | "Storage:MeasurementTimeout must be a positive duration of at most 5 minutes." |
| Volume name not matching `^[a-z][a-z0-9_]{0,31}$`. Configuration keys are case-insensitive, so names are lowercase only. Hyphens are excluded because they are awkward in environment variable names | "Storage:Volumes:Disk-A has an invalid name." |
| More than 16 volumes | "Storage:Volumes has more than 16 entries." |
| Volume `Path` blank, not fully qualified for the host, or containing `.`/`..` segments or control characters | "Storage:Volumes:disk_a:Path must be an absolute directory path." |
| Two volumes with the same normalized `Path` | "Storage:Volumes:disk_b:Path duplicates another volume." |
| Mapping `Source` not `Radarr` or `Sonarr` (case-insensitive) | "Storage:PathMappings:2:Source must be Radarr or Sonarr." |
| `RemotePath` not absolute in either style, or containing `.`/`..`, NUL, or control characters | "Storage:PathMappings:2:RemotePath must be an absolute path." |
| `Volume` naming no configured volume | "Storage:PathMappings:2:Volume names no configured volume." |
| Same `Source` and the same normalized `RemotePath` twice | "Storage:PathMappings:3 duplicates mapping 1." |
| More than 64 mappings | "Storage:PathMappings has more than 64 entries." |

Not errors. These are logged once as warnings, by key, at startup:

- A volume with no mapping.
- A library with no mapping, whose previews are then withheld with "No Radarr path mappings are configured."

### 5.5 Runtime conditions are not startup errors

A volume path that is missing, unmounted, not ready, unreadable, refused as a container root mount (item 1, PR 3), or of
unknown identity is a per-volume status (section 6). Ranking still works, and that volume's preview is withheld. This
keeps today's behavior: "A measurement failure is recorded on the movie ranking run as a `Storage` source failure; it
does not fail the run or break the ranking page."

### 5.6 Legacy mode

When `Storage:Volumes` is empty, `StorageLayout.IsLegacy` is true and `Program.cs:47-61` registers exactly what it does
today. No allocation runs, no fingerprint is stored (null), the workflows take today's code path, and the pages render
today's cards. "Legacy" is internal wording. The README presents single-path configuration as the simple setup, not as
deprecated (open decision 1).

### 5.7 Layout fingerprint

`StorageLayout.Fingerprint` is the lowercase hex SHA-256 of a canonical UTF-8 text:

- format version `1`;
- volumes sorted by name, each `name`, `normalized path`;
- mappings sorted by `(source, normalized remote path)` ordinally, each `source`, `normalized remote path`, `volume`.

It is pure and order-independent. It contains configuration paths only in hashed form. It changes whenever an allocation
or the measured directory could change, and only then.

## 6. Volume measurement and identity

### 6.1 `IStorageVolumeSource` additions

```csharp
/// <summary>
///     A stable identifier of the filesystem that holds <paramref name="measuredTarget" />, or null when the host cannot
///     tell. Two targets on one filesystem return equal values. The value is opaque, used only within one measurement
///     set, and never persisted. Throws when the host cannot inspect the target.
/// </summary>
string? GetVolumeIdentity(string measuredTarget);
```

`measuredTarget` is what the provider already passes to `Measure`: the resolved directory on Windows, or the matched
mount point elsewhere.

`FileSystemStorageMeasurementProvider` is refactored, with no change in behavior, into a reusable
`StorageVolumeMeasurer.Measure(path) -> (StorageVolumeSpace? space, string? identity, DateTimeOffset asOf)`. The legacy
provider calls it and ignores the identity. The multi-volume service calls it once per volume. The root-mount refusal
from item 1 sits inside the measurer, so it applies to every volume.

### 6.2 Windows

- Local volumes and mounted folders: `GetVolumePathNameW(target)` gives the mount point, then
  `GetVolumeNameForVolumeMountPointW` gives `\\?\Volume{GUID}\`. The identity is `win-guid:{GUID}`.
- UNC shares and mapped network drives: `GetVolumeNameForVolumeMountPointW` fails. Instead, use
  `GetVolumeInformationW` on the share root (`\\server\share\`) for the volume serial number, and combine it with the
  total bytes from the measurement: `win-unc:{serial:X8}:{totalBytes}`.
  - Two shares merge only when the server reports the same serial for both. Windows file servers report the serial of
    the underlying volume, so their shares merge correctly.
  - **Samba does not.** Unless `volume serial number` is set, it derives the serial from the share name, so two shares
    of one server filesystem get different serials and are an undetected duplicate. Some NAS firmware behaves the same
    way. This is the unsafe direction, and section 6.6 gives the remedy.
  - Different servers whose 32-bit serials collide and whose totals are equal would merge falsely. That would
    under-recommend, which is the safe direction (section 6.5).
- An `ERROR_NOT_READY` result means not ready, as in `Measure`. Other errors throw an `IOException` with a fixed
  message.

### 6.3 Linux

- Read `/proc/self/mountinfo` once per measurement set. Each line gives the mount ID, parent ID, `major:minor`, root,
  mount point, options, optional fields, `-`, filesystem type, source, and super options.
- Mount points are octal-escaped (`\040` for a space, `\011`, `\012`, `\134`), so decode them before comparing them
  with `DriveInfo` roots.
- For the matched mount point, take the **last** line with that mount point, which is the topmost of stacked mounts.
  The identity is `dev:{major}:{minor}`.
- Bind mounts of one filesystem, including the Compose bind mounts of subdirectories of one host disk, share
  `major:minor`, so they merge correctly.
- Device numbers can change across reboots. Identity is only used within one measurement set, so that is harmless.
- The parser is a pure static function, `MountInfoParser.Parse(string text)`, in `Cleanarr.Application/Storage`, so it
  can be tested without a Linux host. `HostStorageVolumeSource` only reads the file.
- A missing or unreadable `mountinfo` gives null identity.

### 6.4 Other platforms

On macOS and any other host, `GetVolumeIdentity` returns null. A single configured volume still works. With two or more,
every volume is withheld as `IdentityUnknown` (section 6.5). Only Windows and Linux are supported for multi-volume
previews.

### 6.5 Duplicate handling

Within one measurement set:

1. Measure every configured volume. The per-volume statuses are `Available`, `Unavailable` (not ready, or a null
   measurement), `Failed` (a classified exception), `Stale` (older than the library's threshold, checked per library),
   `Invalid` (future-dated, or `free > total`), and `IdentityUnknown`.
2. When more than one volume is configured, a volume measured `Available` with a null identity becomes
   `IdentityUnknown`. With exactly one volume configured, identity is not needed.
3. Group `Available` volumes by identity. A group's name is its member names, sorted and joined with ` + `. Its free
   and total bytes are those of its first member by name. Members of a real group report equal figures. If they do not,
   because the measurements were taken moments apart, use the first member's figures and note it in the test.

Why this order is safe:

- An undetected duplicate is the unsafe direction. Two "volumes" that are really one each select toward the full
  deficit, so the preview recommends about twice as many deletions as needed.
- A false merge is the safe direction. Items from two disks are counted against one deficit, so the preview recommends
  fewer deletions than each disk needs.
- So the rules merge on equal identity and withhold on unknown identity. A volume that failed cannot be compared, so it
  is withheld, and its items are not counted. Another member of the same physical volume then selects from its own
  items only, which under-recommends.

### 6.6 Pooled filesystems

Filesystems that share free space under different device numbers defeat identity:

- ZFS datasets on one pool;
- btrfs subvolumes (depending on the kernel and how they are mounted);
- LVM thin volumes;
- fuse pools such as mergerfs, where one fuse mount spans several disks;
- **several network shares of one server filesystem**: Samba shares with per-share serials on Windows (section 6.2),
  and on Linux two NFS or CIFS mounts of one server filesystem, which can get separate anonymous device numbers
  (`0:NN`) when the client does not share a superblock between them.

The owner's grouping tool is the mapping itself (D2). Configure **one volume per free-space pool**, and map every Radarr
and Sonarr prefix on that pool to it. The README states this with a ZFS example. A fuse pool is one volume. Its reported
free space is the pool total, and a deleted file frees space on one branch only. This is a documented limitation.

### 6.7 Equal-figures warning

When two groups in one set report exactly equal `FreeBytes` and `TotalBytes`, both cards show "disk_a and disk_b report
identical free and total space. If they share one pool, map both to one volume." This is a warning only (D12), because
two freshly formatted identical disks can match legitimately.

### 6.8 Failure text and logging

Per-volume failures use fixed messages that name the volume label only:

- "Storage volume 'disk_a' could not be measured."
- "Storage volume 'disk_a' is not ready."
- "Storage volume 'disk_a' is not on a mounted volume." (item 1's guard)
- "Storage volume 'disk_a' has an unknown identity, so it cannot be told apart from other volumes."

`ex.Message` is never persisted, in either mode. A `DeletionFailureCategory`-style enum, `StorageVolumeFailureCategory`,
is stored instead, and the message is rendered from it. In legacy mode, PR 4 changes `RankingWorkflow` (line 222) so
the single movie `Storage` failure carries fixed text chosen from the category, such as "The configured storage volume
could not be measured." or item 1's root-mount text, instead of `ex.Message`. Logs carry the volume label and
category, never a path. Telemetry records counts only: volumes, groups, withheld volumes, and unallocated items.

## 7. Domain changes

New namespace `Cleanarr.Domain.Storage`, with no I/O:

- `StorageVolumeName`: a validated value type (the pattern from section 5.4), compared ordinally.
- `StorageSource { Radarr, Sonarr }`.
- `RemotePathPrefix`: holds the style and the normalized segments. `Contains(string itemPath)` implements section 5.3,
  and `SegmentCount` drives longest-match ordering.
- `StoragePathMapping(StorageSource Source, RemotePathPrefix RemotePath, StorageVolumeName Volume)`.
- `StorageLayout`: volumes (name to path string), mappings, `IsLegacy`, `Fingerprint`, and
  `VolumesFor(StorageSource)`.
- `StorageAllocationCode { Allocated, PathMissing, PathInvalid, Unmapped, Inconsistent }`, mapped to the finding codes
  in D5.
- `StorageAllocation(StorageAllocationCode Code, StorageVolumeName? Volume)`.
- `StoragePathAllocator.Allocate(StorageLayout layout, StorageSource source, string? folderPath,
  IReadOnlyList<string?> filePaths)`. Pure.
  - A null or blank folder gives `PathMissing`, an invalid folder `PathInvalid`, and no matching prefix `Unmapped`.
  - Any non-null file path that is invalid, or maps to a different volume than the folder, or to none, gives
    `Inconsistent`.
  - Null file paths are ignored, because of the private Radarr overload in section 3.6.

Recommendations (`Cleanarr.Domain.Recommendations`):

- `StorageMeasurementStatus` gains `PerVolume`. It means "see `Volumes`". Today's `Ranking.razor:807` check
  (`!= Available`) therefore refuses a bulk delete in volume mode until PR 5 updates the page. This fails closed by
  construction.
- `StorageVolumeStatus { Available, Unavailable, Stale, Failed, Invalid, IdentityUnknown }`.
- `VolumeGroupRecommendation`: `GroupName`, `Members`, `Status`, `FreeBytes?`, `TotalBytes?`, `AsOfUtc?`,
  `Set` (a `StorageRecommendationSet?`, present only when `Available`), and `IdenticalFiguresWarning`.
- `StorageRecommendationOutcome.PerVolume(IReadOnlyList<VolumeGroupRecommendation> groups,
  IReadOnlyList<UnallocatedItem> unallocated)`. `RankingOutdated(reason)` stays library-level and applies to every
  group.
- `UnallocatedItem(int TmdbId, StorageAllocationCode Code)` for movies. TV has its own record keyed by Sonarr ID.
- `MultiVolumeRecommendationPlanner.Plan(...)`: a pure function that, given the measured groups, the allocations, the
  candidate snapshots, the buffer, and the time, calls the existing selector once per group. It lives in Domain so that
  Domain tests cover invariants 1-4 without the Application layer.

No change to `StorageRecommendationSelector`, `SeriesRecommendationSelector`, `RankingSnapshot`, or `MovieFileState`.
Scoring never sees a path.

## 8. Application changes

### 8.1 Integration DTOs

- `Cleanarr.Radarr`: no change. `path` and `movieFile.path` are already deserialized.
- `Cleanarr.Sonarr`: add `public string? Path { get; init; }` to `SonarrSeries` and `SonarrEpisodeFile`. They stay
  optional, not `[JsonRequired]`, because a missing path is a finding, not a parse failure that would make the whole
  series inventory `sonarr-series-incomplete`.
- Neither client logs these fields. No client behavior changes.

### 8.2 Mapping to application-owned locations

- New `Cleanarr.Application.Storage.ArrStorageLocation(string? FolderPath, IReadOnlyList<string?> FilePaths)`.
- `RadarrMovieMapper.MapStorageLocation(RadarrMovie)` returns `(movie.Path, [movie.MovieFile?.Path])`.
- `SonarrInventoryProvider` returns, beside each `SeriesScoringInput`, an `ArrStorageLocation` from `series.Path` and
  the deduplicated episode-file paths. It is carried through `TvRankingInputGatherer`'s result as
  `StorageLocations: IReadOnlyDictionary<int, ArrStorageLocation>`, keyed by Sonarr ID, not inside the domain scoring
  input.
- `RankingCandidate` gains `ArrStorageLocation? StorageLocation`.

### 8.3 Allocation at ranking time

- `RankingWorkflow`: when the layout is not legacy, after `BuildSnapshot` (line 90), call `StoragePathAllocator` for
  each candidate. A candidate without an input or location gets `PathMissing`. The snapshots and their allocations are
  saved together through a new `IRankingSnapshotStore.SaveAsync(runId, snapshots, allocations, ct)` overload, in the
  same transaction.
- `RankingRunStore.StartRunAsync` records the layout fingerprint. A legacy layout stores null.
- `TvRankingWorkflow` does the same before `CompleteRunAsync` (line 107), which gains an allocations parameter.
- If any allocation is not `Allocated`, the run gets one source failure, `Source = "StorageAllocation"`, with the fixed
  message "{n} movies could not be assigned to a storage volume." ("1 movie ..." for one; TV: "{n} series ..."). It
  carries no paths or titles.
- In volume mode, PR 3's `RankingWorkflow` skips the single-figure measurement and selection entirely, because they
  would count every snapshot, including unallocated ones. It passes null for the legacy storage and recommendation
  columns until PR 4 adds per-volume run records. Its severity is `Informational` (X3), because each such item already has an explicit allocation finding,
  persisted per snapshot, and invariant 2 excludes it from every group. The run still completes, as with other source
  failures (open decision 9).
- Severity never grants anything. It is read only by run-health consumers (run warnings, and design 08's
  zero-`Blocking` check, which volume mode never reaches under X6). The recommendation workflows, the planner, the
  selectors, and deletion revalidation never read it. An item is excluded because of its own allocation code, not
  because of a failure entry, so an `Informational` entry cannot make an item selectable.
- The source names `Storage` and `StorageAllocation` are each defined once, in `StorageSourceNames`
  (`Cleanarr.Application/Storage`). `Storage` already exists as `RankingInputGatherer.SourceNames.Storage`
  (`RankingInputGatherer.cs:296`, used at `RankingWorkflow.cs:221`). PR 3 moves that constant into `StorageSourceNames`
  with the same value, rather than adding a second one, and updates its users, including `RankingWorkflowTests.cs:49`
  and `CleanarrE2EHostFactoryTests.cs:97`. `StorageAllocation` is new. That one constant is the failure source and
  would be the snapshot timestamp key. 07 writes no snapshot source timestamp under either key.
- Consumers of run failures were checked:
  - `RankingRunWarnings.razor` renders every entry as "Source: message".
  - The movie page's `GetFailureDetails` (`Ranking.razor:619`) lists snapshots whose `SourceDataTimestamps[source]` is
    present and null. No snapshot carries a `Storage` or `StorageAllocation` key, so those panels have no details and
    render disabled, as the `Storage` entry does today.
  - The TV page does not match by source key today. `TvRanking.razor` `FailureAffects` (635-640) hard-codes `TMDb`,
    `Tautulli`, and `Sonarr`, and any other source falls through to false. The TV panels are empty for that reason,
    not because of a missing key. Under X8, PR 5 extends `FailureAffects` with explicit cases for both constants that
    return false: no series is listed, because the unallocated list (section 12.2) carries the per-item detail and a
    per-volume `Storage` entry names its volume in its fixed text.
  - Deletion revalidation reads snapshot source timestamps, not run failures, so the new entries cannot change a
    deletion decision.

### 8.4 Measurement set service

`IStorageVolumeMeasurementService.MeasureAsync(CancellationToken) -> StorageVolumeMeasurementSet`:

- Measures each configured volume once, sequentially in name order, through `StorageVolumeMeasurer`.
- Each measurement runs on the thread pool with a per-volume timeout, 10 seconds by default
  (`Storage:MeasurementTimeout`, validated as positive). A volume that times out becomes `Failed` with category
  `TimedOut`, so a hung network mount cannot hang the page. The abandoned call may stay blocked in the kernel, which is
  noted in section 17.
- Builds groups and statuses per section 6.5, except staleness, which is checked per library because thresholds differ.
- Is registered as a singleton. It caches nothing: every call measures again.
- In legacy mode it is not registered, and nothing calls it.

### 8.5 Movie recommendation workflow

`StorageRecommendationWorkflow` branches on `StorageLayout.IsLegacy`. The legacy branch is today's code, byte for byte.
The volume branch is described in section 10. New overload:
`RecommendAsync(snapshots, StorageVolumeMeasurementSet measurements, ct)`, so that `/storage` measures once for both
libraries (section 11).

### 8.6 TV recommendation workflow

`TvStorageRecommendation` gains `IsPerVolume`, `Volumes` (per-group TV previews: the same fields as today plus the
group fields), and `Unallocated`. In volume mode `IsAvailable` stays false with
`UnavailableReason = "TV storage recommendations are shown per volume."` and empty `Items`. The current TV page then
shows a warning and offers no bulk delete until PR 5, which is again fail-closed. The volume branch uses the same
library-level checks as today (sections 3.5 and 10), plus the 06-D17 changed-series exclusion, and
`SeriesRecommendationSelector` per group:

- 06-D17: before grouping, every series with a deletion attempt (whole series or any season) that is still `Pending`,
  whatever its age and `DeleteRequestSent` value, or that completed with `DeleteRequestSent` and a `CompletedUtc` after
  the snapshot run's start, is removed from every group's candidates (`GetSentSinceAsync`, exactly as design 06 section
  9 defines it). `AttemptedUtc` is not the key. It is excluded, not withheld. In volume mode the counts of series
  excluded under 06-D17 are shown per volume group, with design 06's texts for completed and `Pending` attempts; in
  single-path mode they are shown once for the page. The series is not listed as unallocated. Exclusion can only
  remove candidates.
- Design 06's season preview (`RecommendSeasonsAsync`) is withheld in volume mode for v1, with the fixed reason
  "Season previews are not available when storage volumes are configured." It never falls back to the single-path
  figures. Per-volume season previews, which would treat a season's owned files as one unit on the series' volume (06
  section 19), are a later design. Legacy mode keeps design 06's season preview unchanged.

### 8.7 Run recording

- Movie: `BuildRecommendationAsync` in volume mode measures through the service and passes `null` for the three legacy
  storage columns. It writes one `RankingRunVolumeMeasurement` per configured volume: name, group name, status,
  category, figures, item count, and reclaimed bytes. Each non-`Available` volume (`Unavailable`, `Failed` including
  `TimedOut`, `Stale`, `Invalid`, or `IdentityUnknown`) adds a `Storage` source failure with the fixed text from section
  6.8.
- Severity (X3):
  - A per-volume `Storage` failure on a volume that the library maps to is `Blocking`. It blocks that volume's
    recommendations: the volume forms no group (invariant 3), and its items are listed as on a withheld volume. Other
    groups are unaffected.
  - A failure on a volume that no mapping of that library targets is `Informational`, because nothing in that library's
    preview depended on it. It is still recorded and shown.
  - The legacy movie `Storage` failure stays `Blocking`, as existing rows migrate.
  - Library-level withholding (`RankingOutdated`, "No Radarr path mappings are configured.") is an outcome status, not a
    source failure, carries no severity, and still withholds every group.
- TV: the same, into `TvRunVolumeMeasurement`, and **TV now records per-volume `Storage` source failures on the run**,
  with the same severities, for parity with movies. Legacy TV keeps today's behavior: no source failure (open decision
  10).

### 8.8 Query services

- `RankingQueryService` (lines 38-67) is unchanged in shape. The workflow decides the mode. `RankingOverview` gains
  `StorageLayoutFingerprintMatches`, so the page can tell "re-run ranking" apart from other withholding.
- `TvRankingQueryService` is the same.

### 8.9 Storage overview service

`IStorageOverviewService.GetAsync(ct) -> StorageOverview`:

- Takes one measurement set.
- Loads the latest movie snapshots and the latest completed TV run.
- Calls both workflows' measurement-set overloads.
- Joins the results per group name (section 11).

It has no destructive member.

### 8.10 Dependency injection

`Program.cs` replaces lines 47-61 with:

- `var layout = StorageLayoutFactory.Create(CleanarrStorageConfiguration.Read(builder.Configuration));`
- registration of `layout` as a singleton;
- in legacy mode, today's two registrations unchanged;
- otherwise, `IStorageVolumeMeasurementService`.

`AddCleanarrApplication` registers `IStorageOverviewService`. Its `TryAdd` defaults gain a legacy `StorageLayout.Empty`,
so a host without one (tests, the E2E host) is in legacy mode.

## 9. Persistence and migration

One migration, `AddMultiVolumeStorage`. Every change is additive. Existing rows are untouched and not backfilled.

| Change | Columns | Notes |
|---|---|---|
| Movie run table (`RankingRunEntity`) | `StorageLayoutFingerprint TEXT NULL` | Null for legacy and pre-feature runs |
| TV run table (`TvRunEntity`) | `StorageLayoutFingerprint TEXT NULL` | Same |
| New `RankingRunVolumeMeasurements` | `Id`, `RunId` FK (cascade), `VolumeName`, `GroupName`, `Status INT`, `FailureCategory INT NULL`, `FreeBytes`, `TotalBytes`, `AsOfUtc` (all nullable), `RecommendationItemCount INT NULL`, `RecommendationReclaimedBytes INTEGER NULL` | Unique `(RunId, VolumeName)` |
| New `TvRunVolumeMeasurements` | Same shape, FK to the TV run | Separate table. TV never reuses a movie table |
| New `RankingSnapshotStorageAllocations` | `SnapshotId` PK and FK (cascade), `Code INT`, `VolumeName TEXT NULL` | One row per snapshot in volume mode. Bytes come from `ReclaimableBytes`, because an item has one volume |
| New `TvSnapshotStorageAllocations` | `RunId` and `SonarrId`, together the PK and the FK (cascade), `Code INT`, `VolumeName TEXT NULL` | Same, for TV snapshots. TV snapshots have no single ID: they are keyed by run and Sonarr ID |

What old runs show:

| Current configuration | Latest run made under | Result |
|---|---|---|
| Legacy | Any (pre-feature, legacy, or volume) | Today's behavior. Allocation rows and fingerprints are ignored |
| Volume | Pre-feature or legacy (fingerprint null) | `RankingOutdated`: "The latest ranking predates the current storage volume configuration." Ranking rows still display |
| Volume | Volume, different fingerprint | `RankingOutdated`: "The storage volume configuration changed after the latest ranking." |
| Volume | Volume, same fingerprint | Per-volume previews |

As shipped in PR 3:

- The migration creates every table and column above, so multi-volume storage needs one migration. PR 3 writes the
  fingerprints and allocations; nothing writes the two volume measurement tables until PR 4. `GroupName` is nullable,
  for a volume that forms no group.
- `Code` holds fixed stored values (1 for allocated, 2-5 for the four findings), independent of enum ordinals and never
  zero. A row that cannot be read back exactly (an unknown code, an allocated code without a valid volume name, or a
  finding code with a volume name) reads as `PathMissing`, so a garbled row is never counted on a volume.
- Both saves refuse an allocation set that does not name exactly the saved snapshots, one each.
- Both allocation reads return nothing for a run that is not completed, and a snapshot missing from the result is
  treated as `PathMissing`.

Repositories:

- The movie snapshot repository's save writes allocations in the same transaction.
  `GetAllocationsAsync(runId)` returns a dictionary keyed by TMDb ID for the given run. Callers pass the `RunId` of the
  snapshots they recommend from, never "the latest run" (section 3.3). `IRankingRunStore` gains
  `GetStorageLayoutFingerprintAsync(runId)` for the same reason.
- The TV ranking repository does the same, keyed by Sonarr ID.
- The run repositories read and write the volume measurement rows.
- The run read models (`RankingRunRecord`, TV `run`) gain `StorageLayoutFingerprint` and `VolumeMeasurements`.

Nothing in this design writes an item path to the database.

## 10. Recommendation algorithm per volume

Movies, volume mode. `RecommendAsync(snapshots, measurements?)`:

1. If no Radarr mapping exists, return `Unavailable` with the reason "No Radarr path mappings are configured."
   In volume mode, `WithheldReason` is also set for `Unavailable`, not only for `RankingOutdated`.
2. Take `runId` from the snapshots being recommended from. They all share one run, the latest completed run
   (section 3.3). Load that run's fingerprint, not the latest run's. If it is null or differs from
   `layout.Fingerprint`, return `RankingOutdated` with the matching reason from section 9. With no snapshots there is
   nothing to recommend, and the outcome is `PerVolume` with empty groups.
3. Load the policy and the active rules. Run the existing `GetOutdatedRankingReason`
   (`StorageRecommendationWorkflow.cs:86-104`) unchanged. If it gives a reason, return `RankingOutdated`.
4. Drop snapshots covered by current rules, as in lines 77-79 today.
5. Load the allocations for `runId`. A snapshot with no allocation row in a volume-mode run is treated as
   `PathMissing`. That is defensive, because the save is transactional.
6. Take a measurement set (the one passed in, or a new one). Form groups over all configured volumes (section 6.5),
   then drop every group with no member that a Radarr mapping targets. A kept group may still include Sonarr-only
   members on the same identity. They add no movie items.
7. Report each volume that a Radarr mapping targets and that is not `Available` (`Unavailable`, `Failed`, `Invalid`,
   `IdentityUnknown`) as its own withheld entry with that status. It forms no group (section 6.5).
8. For each group, which by construction holds only `Available` volumes with one known identity, in group-name order:
   - Check freshness against the movie policy's `StorageMeasurementFreshnessThreshold`, and reject a future-dated
     measurement. This is new for movies. A failing group is withheld as `Stale` or `Invalid`.
   - The candidates are the remaining snapshots whose allocation is `Allocated` to a member of the group.
   - `selector.Select(candidates, group.FreeBytes, policy.FreeSpaceBufferBytes, now)`.
9. `Unallocated` is every remaining rankable snapshot whose code is not `Allocated`, plus those allocated to a volume
   that is withheld (steps 7 and 8), with code `Allocated`. The UI shows the latter as "on a withheld volume".
10. Return `PerVolume(groups and withheld volumes, unallocated)`.

TV, volume mode: the same steps, using today's TV checks (lines 134-150) in step 3, the 06-D17 changed-series
exclusion in step 4 (section 8.6), Sonarr mappings in steps 1, 6, and 7, the TV thresholds and buffer, and
`SeriesRecommendationSelector` with each group's deficit `max(0, buffer - free)`. The season preview is withheld
(section 8.6).

Determinism: the steps fix the volume order, the group order, the member order, and the selector order. Every input is
passed in, and the clock is read once. The planner is pure.

### Worked example (fake figures)

The movie buffer is 500 GB, and both groups are `Available`.

| Movie | Score | Size | Allocation |
|---|---|---|---|
| Sample Film A | 0.90 | 60 GB | `disk_a` |
| Sample Film B | 0.85 | 50 GB | `disk_b` |
| Sample Film C | 0.80 | 300 GB | `disk_a` |
| Sample Film D | 0.70 | 200 GB | `disk_a` |
| Sample Film E | 0.95 | 80 GB | `Unmapped` |

- `disk_a` has 100 GB free, so its deficit is 400 GB. It selects A (60), then C (360), then D (560), and meets the
  buffer.
- `disk_b` has 900 GB free, so it has no deficit and selects nothing.
- Sample Film E is listed as unallocated with "No Radarr path mapping matches this movie's folder". It is not
  recommended anywhere, despite having the highest score.
- Today, with `Storage:Path` on `disk_a`, B and E would also be counted as freeing `disk_a` space. The preview would
  stop earlier and would wrongly claim that `disk_a` meets the buffer.

## 11. Combined movie and TV projection

Movie and TV selections cannot be merged. Their scores come from independent policies on different scales, their
buffers differ, and their selectors differ. So the combined figure is a **projection**, not a selection (D15).

`/storage` shows a table with one row per group from a single measurement set:

| Column | Value |
|---|---|
| Volume | The group name, with members |
| Free / total | From the set |
| Movie preview | Reclaim and "meets movie buffer", or the withheld reason. A dash when Radarr maps nothing to the group |
| TV preview | The same, against the TV buffer, after the 06-D17 changed-series exclusion. Whole-series only, because the season preview is withheld in volume mode |
| Both previews together | `free + movie reclaim + TV reclaim`. Shown **only** when both previews are `Available` for this group in this set. Otherwise: "Not combined: [reason]" |

Fixed explanatory text: "Each preview on its own aims to restore its library's buffer. Applying both frees the
combined amount on this volume. This is a projection, not a recommendation."

Rules, each tested:

- There is never a combined figure across groups, in legacy mode, or with either preview withheld.
- Both previews come from the same measurement set, so the free figure is counted once.
- There are no delete controls on `/storage`. Deletion stays on the ranking pages.

Whether to add a shared per-volume target, for example a movie-first fill and then TV for the remainder, is open
decision 2. The recommendation is not to add one in v1.

## 12. UI changes

### 12.1 Movie ranking page (`Ranking.razor`)

- In legacy mode, nothing changes.
- In volume mode, the card at lines 106-198 becomes "Storage recommendations by volume":
  - a library-level alert for `RankingOutdated` or `Unavailable`, with the reason, and a "Run ranking" hint when the
    fingerprint does not match;
  - otherwise one `MudPaper` per group (`data-testid="ranking-volume-{group}"`) showing the group name and members,
    a status alert or the four figures as today, the identical-figures warning, the candidate count, and that
    group's own "Delete through rank" field and button (`data-testid="delete-through-rank-{group}"`);
  - an expandable "Not counted on any volume (n)" list (`data-testid="ranking-unallocated"`) with each movie and its
    finding text. It shows no paths.
- `BuildRows` (537): `recommendationByTmdbId` becomes `TmdbId -> (Group, Rank, Cumulative)`. Each movie has at most
  one group. The snapshot table gains a "Volume" column showing the group name or an "Unallocated" chip with the
  finding as a tooltip. The recommendation rank shows as `disk_a #2`.
- `DeleteThroughRankAsync(group)` (793):
  - reload the overview;
  - require `PerVolume`, require the group to be present and `Available` with the same members, and require the
    fingerprint to match;
  - targets are recommended rows in that group with rank at or below N;
  - the confirmation says "on volume disk_a ... reclaiming up to X on that volume";
  - `DeletionTrigger.Bulk` is unchanged.
- Single-row delete is unchanged. It never depended on the preview.

### 12.2 TV ranking page (`TvRanking.razor`)

- The same layout as 12.1, using `_ranks` keyed by `SonarrId -> (Group, Rank)`.
- Shipped: the standalone `fix/tv-bulk-delete-reload` PR gave `DeleteThroughRankAsync` the overview reload and
  availability check that the movie page already has, with its legacy-mode tests in `TvIsolatedStateChangeTests`.
  That closes the gap in section 3.7 (README defect 5), which design 08 PR 4 depends on. PR 5 keeps only the per-group
  checks: in volume mode, the reloaded group must still be available with the same members, with the `MultiVolume`
  test.
- Design 06's "Whole series" / "Seasons" toggle stays. In volume mode, "Seasons" shows the withheld reason from section
  8.6 and offers no bulk delete. Single-row season deletion is unchanged.
- In volume mode, each group's preview shows the counts of series that the 06-D17 exclusion removed from that group,
  with design 06's texts. In single-path mode the counts are shown once for the page, as design 06 specifies.
- `FailureAffects` (635-640) gains explicit cases for `StorageSourceNames.Storage` and
  `StorageSourceNames.StorageAllocation` that return false (section 8.3), alongside the source-key matching that X8
  requires.
- The text "This is a separate preview, not additional savings ..." stays, with a link to `/storage` in volume mode.

### 12.3 Run summaries

`RankingRunWarnings` already lists source failures, so per-volume `Storage` and `StorageAllocation` entries appear
without new components, with whatever severity display X3's PR gives them. In volume mode, the run summary shows a small per-volume table from `VolumeMeasurements`
instead of the single free/total row.

### 12.4 `/storage`

- A new page, `Components/Pages/Storage.razor`. It needs a session through `_Imports.razor` `[Authorize]`, so
  `RoutableComponents_RequireAuthorization_ExceptLoginAndError` covers it without changes, and the anonymous allowlist
  is unchanged.
- In legacy mode it shows "Per-volume planning is not configured." and the two library figures side by side, with the
  existing "not additive" text.
- A navigation entry is added in `MainLayout`/`NavMenu`.
- It uses MudBlazor components and theme tokens only. No new CSS.

## 13. Space that a deletion may not free

These apply in legacy mode too. Volume mode does not make them worse.

- **Hardlinks.** If a download client still seeds a hardlinked copy on the same filesystem, deleting the library file
  frees nothing until every link is removed.
  - Detecting this needs each file's link count: `statx` `stx_nlink` on Linux through P/Invoke, or
    `GetFileInformationByHandle` `nNumberOfLinks` on Windows.
  - That requires Cleanarr to see every media file. D1 and the item 1 mounts avoid that, and a remote-to-local mapping
    would be needed on top.
  - v1 documents this limitation (open decision 6). If it is ever added, an item with any file whose link count is
    above 1 becomes a new code, `MayNotFreeSpace`, and is excluded from selection. It is not counted as zero bytes,
    because a recommendation should never include an item that frees nothing.
- **Recycle bin.** When Radarr's or Sonarr's recycle bin is set, a deletion moves files into it. If the bin is on the
  same volume, nothing is freed until the bin is cleaned. An optional follow-up (open decision 7) reads
  `api/v3/config/mediamanagement` `recycleBin` from each client and shows a warning on the ranking page when it is set.
  This is cheap, read-only, and needs no file access. Shipped as optional PR 7 (section 15), on `/storage` too.
- **Filesystem snapshots** (ZFS, btrfs, or NAS snapshot schedules) keep the blocks until the snapshot expires. This is
  documented only.
- **Extras.** `movieFile.size` excludes subtitles and metadata files in the folder. This is today's behavior, and the
  error is small.

The README states these limitations next to the free-space preview.

## 14. Tests

All tests are deterministic. They use fake clocks and fake volume sources, and no real disks, except the two
platform-gated host tests that exist for item 1's pattern.

### `tests/Cleanarr.Domain.Tests/Storage`

- `RemotePathPrefixTests`:
  - POSIX whole-segment: `/remote/movies` against `/remote/movies2`, and against itself;
  - trailing and doubled separators; case sensitivity;
  - Windows case-insensitivity and mixed separators; UNC (`\\nas.example\media`) against `\\nas.example\media2`;
  - drive letter against POSIX never matching;
  - `.`, `..`, NUL, control characters, and relative paths are invalid;
  - the `/` catch-all.
- `StoragePathAllocatorTests`:
  - longest prefix wins, including nested Windows mounted folders;
  - Radarr mappings do not apply to Sonarr items;
  - null folder gives `PathMissing`, invalid gives `PathInvalid`, no match gives `Unmapped`;
  - a file under the folder on the same volume gives `Allocated`;
  - a file on another volume, or a rooted `relativePath` elsewhere, gives `Inconsistent`;
  - a null file path is ignored.
- `StorageLayoutFingerprintTests`: stable under reordering of volumes and mappings; changes when any name, path, prefix,
  or target changes; insensitive to separator and trailing-separator spelling of the same Windows path; never contains
  plain paths.
- `MultiVolumeRecommendationPlannerTests`:
  - the worked example from section 10;
  - each group selects only its own items;
  - a merged group of `disk_a` and `disk_b` selects once over the union, against one free figure;
  - a withheld group selects nothing, and its items appear as on a withheld volume;
  - unallocated items are never selected, even with the top score;
  - buffer already met gives an empty set;
  - cumulative totals saturate;
  - the selector is called once per available group.

### `tests/Cleanarr.Application.Tests/Storage`

- `StorageLayoutFactoryTests`: one test per row of section 5.4, except unknown keys. Messages name the key and never
  contain the configured value (assert that the value is absent). Legacy options give `IsLegacy`, and empty options
  give legacy.
- `MountInfoParserTests`: octal escapes, optional fields, stacked mounts (last wins), and malformed lines ignored.
- `StorageVolumeMeasurementServiceTests`, with `FakeVolumeSource` extended with an `Identities` dictionary and failure
  injection:
  - two paths on one identity merge;
  - unknown identity with two volumes gives `IdentityUnknown`, and with one volume gives `Available`;
  - one volume's `IOException` does not affect another;
  - not ready gives `Unavailable`;
  - a timeout gives `Failed`/`TimedOut` (fake blocking source, short timeout);
  - `free > total` and future-dated give `Invalid`;
  - the equal-figures warning;
  - failure text is fixed and contains no path.
- `StorageRecommendationWorkflowTests`:
  - **every existing test passes unchanged** (legacy mode);
  - volume mode with a null fingerprint, or a different one, gives `RankingOutdated` with the right reason;
  - a layout change followed by a run that fails on inventory (fingerprint stored on the failed run, snapshots from
    the older completed run) still gives `RankingOutdated`, because the fingerprint is read from the snapshots' run;
  - a volume that failed forms no group, while a sibling with the same physical disk selects from its own items only;
  - each existing outdated reason still applies in volume mode;
  - current-rule exclusion still applies per group;
  - no Radarr mappings gives `Unavailable` with a reason;
  - the measurement-set overload does not measure again.
- `RankingWorkflowTests`:
  - volume mode persists allocations and the fingerprint;
  - per-volume `Storage` failures carry fixed text naming the label;
  - a per-volume `Storage` failure is `Blocking` for a volume the library maps to, and `Informational` for one it does
    not; the legacy `Storage` failure stays `Blocking`;
  - a `StorageAllocation` failure is recorded only when the count is above zero, and is `Informational`;
  - with an `Informational` `StorageAllocation` failure on the run, an unallocated top-scoring item is still never
    selected (severity is never read by the workflow);
  - legacy runs store a null fingerprint and no allocation rows;
  - the legacy movie `Storage` failure persists fixed text from its category, not an exception message that contains
    a sentinel path (section 6.8);
  - legacy columns are null in volume mode.
- `Television/TvStorageRecommendationWorkflowTests` and `TvRankingWorkflowTests`: the same matrix for TV, plus:
  - TV per-volume `Storage` failures recorded on the run, with the same severities;
  - a series with a `Pending` attempt, or with a sent DELETE whose `CompletedUtc` is after the run's start, is excluded
    from its group (06-D17), counted per group, and not listed as unallocated; one whose `AttemptedUtc` is before the
    run's start and `CompletedUtc` after it is excluded too;
  - the season preview is withheld in volume mode with the fixed reason, and unchanged in legacy mode.
- `Radarr/RadarrMovieMapperTests`: `MapStorageLocation` with a null `movieFile`, a null `movieFile.path`, and both
  present.
- `StorageOverviewServiceTests`:
  - a combined figure only for the same group with both previews available;
  - none in legacy mode;
  - none when either preview is withheld or the libraries are on different groups;
  - one measurement set shared by both.

### `tests/Cleanarr.Integrations.Tests`

- `SonarrInventoryTests`: series `path` and episode-file `path` are parsed. Absent paths parse as null without marking
  the inventory incomplete. Paths never appear in thrown messages.
- Radarr: a recorded `GET api/v3/movie` fixture (synthetic paths) with and without `movieFile.path`.

### `tests/Cleanarr.Persistence.Tests`

- The migration applies to a database seeded with pre-feature runs. Old runs read back with a null fingerprint, no
  allocations, and no volume rows. Their snapshots are byte-identical before and after.
- New tables round-trip, and cascades delete with their run.
- The unique `(RunId, VolumeName)` constraint holds.

### `tests/Cleanarr.E2EHost.Tests`

- `CleanarrStorageConfigurationTests`: unknown keys are rejected in volume mode and only warned about in legacy mode,
  `Read` maps environment-variable-shaped keys (`Storage__Volumes__disk_a__Path`) into `StorageLayoutOptions`, and the
  combined legacy and volume keys stop startup. This project already references the web project.

- A Windows-only test: `GetVolumeIdentity` on two directories of the system drive is equal and non-null.
- A Linux-only test: the identity for `/dev/shm` differs from `/`, and two directories under `/dev/shm` are equal.
- These follow item 1's `/dev/shm` approach.

### `tests/Cleanarr.E2E.Tests`

A new `MultiVolume` scenario. `E2EScenario` gains the value, and `ScenarioDefinition` gains `StorageLayout` and a fake
`IStorageVolumeMeasurementService` with four volumes:

- `disk_a` is `Available` with a movie deficit;
- `disk_b` is `Failed`;
- `disk_c` and `disk_d` share an identity, and hold both movies and TV.

Synthetic Radarr and Sonarr paths are under `/remote/...`, with "Sample Film" titles. Tests:

- per-volume cards and statuses render;
- the unallocated list shows its findings and no paths;
- the Volume column and the `disk_a #n` ranks show;
- delete-through-rank on `disk_a` deletes only `disk_a` items, through the fake Radarr client;
- with a seeded latest completed run whose stored fingerprint differs from the scenario layout, the per-volume cards
  show the "configuration changed" alert and no bulk delete is offered. The layout is a pinned singleton, so the test
  seeds a different run instead of changing the layout;
- `/storage` shows a combined figure only for `disk_c + disk_d`;
- the TV bulk delete reloads first;
- the TV "Seasons" toggle shows the withheld reason and no bulk delete;
- the TV run warnings for `Storage` and `StorageAllocation` list no series.

Existing scenarios stay in legacy mode and must pass unchanged. In a legacy scenario, a TV bulk delete after the
preview changed (a seeded newer completed run) confirms against the reloaded ranks, and refuses with no request sent
when the reloaded preview is unavailable. This is the defect 5 test that design 08 PR 4 depends on, and it shipped
with the standalone fix. PR 5 adds
`MultiVolume` to AGENTS.md's `--pw-scenario` list, in the same PR as the scenario.

## 15. PR breakdown

Each PR runs `dotnet build Cleanarr.slnx` and `dotnet test Cleanarr.slnx`. UI PRs also run `atom UiTestHeadless`. Each PR
leaves legacy recommendation outcomes unchanged and volume mode fail-closed. One legacy change is deliberate: PR 4
persists the legacy movie `Storage` failure as fixed text (section 6.8). The legacy TV bulk delete reload (defect 5)
shipped earlier as a standalone fix. Documentation for volume mode ships in PR 6. Until then, volume configuration is
accepted but undocumented. PR 5 updates the AGENTS.md text that its own changes affect (section 16).

### PR 1: `feature/storage-volume-identity`

- `IStorageVolumeSource.GetVolumeIdentity`, the Windows and Linux implementations in `HostStorageVolumeSource`,
  `MountInfoParser`, and the `StorageVolumeMeasurer` refactor. Item 1's root-mount guard (its PR 3, which lands first)
  moves into the measurer.
- Acceptance:
  - existing provider tests pass unchanged;
  - the parser and host identity tests pass on their platforms;
  - no behavior change.

### PR 2: `feature/storage-layout-configuration`

- The Domain `Cleanarr.Domain.Storage` types, the matcher, the allocator, and the fingerprint.
- `CleanarrStorageConfiguration` (web project), `StorageLayoutFactory` and its validation (Application), and
  `Program.cs` wiring.
- In volume mode, both libraries return "Per-volume storage recommendations are not available in this version." as
  `Unavailable`. This is the interim fail-closed state.
- Wire design 08's `IVolumeModeIndicator` (08 section 6.2) to `StorageLayout.IsLegacy` in `Program.cs`, so that 08's
  volume-mode refusal sees volume configuration from the PR that introduces it. If 08 PR 3, which adds the interface,
  has not landed yet (the merged sequence puts it after 07), 08 PR 3 does this wiring against the `StorageLayout` that
  this PR registers, with the same test.
- Acceptance:
  - every validation rule is tested;
  - messages contain no configured values;
  - legacy configuration starts and behaves as before;
  - combined legacy and volume keys stop startup;
  - an unmounted volume path does not stop startup;
  - volume configuration makes `IVolumeModeIndicator` report volume mode, so automation refuses every policy except
    Off, with a test (X6).

### PR 3: `feature/storage-allocation-persistence`

- Sonarr DTO paths and the Radarr and Sonarr location mapping.
- Allocation during movie and TV runs.
- The `AddMultiVolumeStorage` migration, repositories, and the `Informational` `StorageAllocation` run failure, with
  `StorageSourceNames`, into which the existing `RankingInputGatherer.SourceNames.Storage` constant moves
  (section 8.3). If no earlier PR has added X3's severity field, this PR adds it, with existing rows migrating as
  `Blocking` (section 3.10).
- Confirm the assumed API fields of section 3.6 with recorded responses. Shipped: confirmed from upstream source only
  (section 3.6); recorded responses from real servers are still needed.
- The migration also creates the volume measurement tables of section 9, which PR 4 writes.
- Acceptance:
  - volume-mode runs persist one allocation per snapshot and a fingerprint;
  - the `StorageAllocation` failure is `Informational`, and an unallocated item is never selectable;
  - legacy runs persist neither;
  - old databases migrate with untouched rows;
  - no path is persisted (a test scans the new tables' text columns for `/` and `\`).

### PR 4: `feature/per-volume-recommendations`

- The measurement-set service with timeouts, the volume branch of both workflows, `PerVolume`, per-volume run records,
  and the TV `Storage` source failures, with the severities of section 8.7.
- In the TV volume branch, the 06-D17 changed-series exclusion per group, and the withheld season preview.
- The fixed-message and category rule for the legacy movie `Storage` failure (section 6.8).
- Acceptance:
  - invariants 1-7 have passing tests;
  - legacy workflow tests pass unchanged, including design 06's season preview;
  - the legacy movie `Storage` failure persists fixed text, never `ex.Message`, tested with an exception whose message
    contains a sentinel path. `IntegrationErrorsScenarioTests` (`tests/Cleanarr.E2E.Tests`), which asserts
    "Storage: Synthetic E2E failure", changes to the fixed text, and the PR runs `atom UiTestHeadless`;
  - a per-volume `Storage` failure is `Blocking` for a mapped volume and withholds only that volume;
  - the current pages render no bulk delete in volume mode (they fail closed through `PerVolume` and
    `IsAvailable=false`).

As shipped in PR 4:

- **06-D17 and the season preview.** Design 06 PR 3, which adds the changed-series exclusion and
  `RecommendSeasonsAsync`, had not landed. Design 06 section 9 says whichever of the two PRs lands second applies the
  exclusion to the other branch, so PR 4 builds no `GetSentSinceAsync` and leaves a marked point in the TV volume
  branch, after the current-protection filter and before grouping, where 06 PR 3 applies it. PR 4 defines the fixed
  reason `StorageVolumeMode.SeasonPreviewUnavailableReason`, which 06 PR 3 uses to withhold the season preview in
  volume mode. Until then the TV volume branch is no less safe than the single-path preview, which also lacks 06-D17,
  and the TV page shows no volume preview and offers no bulk delete in volume mode. The section 14 tests for 06-D17
  and the season preview move to 06 PR 3. Design 06 PR 3 has since shipped both, with those tests.
- **Run-time inputs.** A run's stored allocations are not readable until it completes, so both runs plan from their
  in-memory allocations. The movie run calls the planner directly, as its legacy branch calls the selector; the TV run
  calls the workflow's new overload with a `TvStorageRunContext` (fingerprint and allocations). The TV query passes the
  completed run's context; the two-argument TV `RecommendAsync` has no run and withholds in volume mode with "TV
  storage recommendations need the ranking run's storage allocations.". The movie workflow also withholds, as
  `RankingOutdated`, snapshots that do not all share one run.
- **Clock.** The workflows and runs read the clock after taking the measurement set, so a volume measured during the
  call is never future-dated against it.
- **Hung volumes.** At most one call per volume runs at a time: concurrent callers wait on the same call. While a
  timed-out call is still blocked, that volume reports `TimedOut` again without starting another call, so at most one
  blocked thread exists per volume, and the abandonment is logged once. Both workflows run their library-level checks
  before measuring, and again after, so an outdated ranking never waits for every volume.
- **Identity reads.** `GetVolumeIdentity` (PR 1) reads `/proc/self/mountinfo` once per volume, not once per set as
  section 6.3 says. A mount change between two reads in one set could keep two paths on one filesystem from merging for
  that set. This is left as it is.
- **Volume rows.** Each member of a group records the count and bytes of the group's selection allocated to that member
  (section 8.7 left this open), so rows add up without double counting. `GroupName` is null for a volume that was not
  available. The stored status and category codes are fixed (`StorageVolumeCodes`), and an unreadable one reads back as
  `Failed`.
- **Failure categories.** `StorageVolumeFailureCategory` has `MeasurementFailed`, `NotReady`, `NotMounted`,
  `IdentityUnknown`, `TimedOut`, `Stale` and `Invalid`, each with fixed text in `StorageVolumeFailures`. The
  measurer throws `StorageVolumeNotMountedException` and the single-path providers `StorageVolumeNotReadyException`,
  both still `InvalidOperationException`s with the earlier messages, so the category never depends on message text.
- **Pages.** The movie page shows an info alert for `PerVolume`; the TV page shows the per-volume reason. Neither has a
  bulk-delete control in volume mode. `RankingOverview.StorageLayoutFingerprintMatches` (section 8.8) is left to PR 5,
  which is its only reader.
- **Telemetry.** The movie run's activity records counts only: volumes, groups, withheld volumes and unallocated items.

### PR 5: `feature/per-volume-ranking-ui`

- Ranking and TV ranking per-volume cards, the Volume column, per-volume delete-through-rank with its per-group
  checks, the TV `FailureAffects` cases for 07's sources, the season toggle's withheld state, run
  summary tables, and the `MultiVolume` E2E scenario.
- AGENTS.md, in this PR: add `MultiVolume` to the Browser E2E `--pw-scenario` list, and extend the architecture
  bullet that contains "Delete actions on each ranking page run one at a time" with the per-group checks.
- The TV reload fix (defect 5) has shipped as a standalone fix with its legacy-mode tests (section 12.2), and it
  carried the AGENTS.md sentence that both ranking pages reload the overview before a bulk delete and refuse unless the
  preview is available. This PR keeps only the per-group checks.
- Acceptance:
  - E2E `MultiVolume` and all existing scenarios pass;
  - the legacy-mode TV bulk delete still reloads before confirming (its tests from the standalone fix pass);
  - a bulk delete affects only the selected group;
  - a stale fingerprint or a withheld group refuses with no request sent;
  - TV run warnings for `Storage` and `StorageAllocation` list no series.

As shipped in PR 5:

- **Fingerprint check.** `RankingOverview` gains no `StorageLayoutFingerprintMatches` (section 8.8). The movie
  workflow already returns `RankingOutdated` with `StorageVolumeMode.LayoutChangedReason` or
  `RankingPredatesLayoutReason` when the snapshots' run does not carry the current fingerprint, and the TV workflow
  withholds with the same reasons, so a per-volume outcome implies a matching fingerprint. The per-group bulk delete
  requires the reloaded outcome to be per volume, and the "Run ranking" hint comes from
  `StorageVolumeDisplay.IsLayoutMismatch` on the withheld reason.
- **Allocations on the overviews.** The Volume column needs every row's volume, not only the rankable rows that
  `Unallocated` lists, so `RankingOverview` and `TvRankingOverview` gain `StorageAllocations`: the snapshots' run
  allocations, read only when the outcome is per volume, and empty otherwise. A row allocated to a withheld volume
  shows that volume's name; only a row with an allocation finding shows the "Unallocated" chip. The column is shown
  only for a per-volume outcome.
- **Texts.** `StorageVolumeDisplay` holds the fixed texts: a withheld group's reason per failure category, the status
  labels of the run volume table, and why an item is not counted (its finding code with a sentence, or the withheld
  volume's name). None names a path.
- **Targets.** A per-group bulk delete takes its targets from the reloaded group's own selection, through the
  selected rank, so it cannot reach another group's items even if ranks changed. The movie confirmation states the
  group's cumulative reclaim; the TV confirmation sums the selected series' stored bytes, as the TV preview has no
  cumulative figure per item.
- **Changed-series counts.** In volume mode the TV page shows design 06's notices per group, from each group's
  counts, and not once for the page.
- **`/storage` link.** The TV text "This is a separate preview, not additional savings ..." stays, without the link to
  `/storage`, which PR 6 adds.
- **Season toggle.** The season preview was already withheld in volume mode by design 06 PR 3; PR 5 adds the
  `MultiVolume` test that the "Seasons" view shows the reason and no delete control.
- **Run summaries.** Neither page showed a single free/total row on the run summary, so the per-volume table
  (`RankingRunVolumes`) is added below the run figures in volume mode only.

### PR 6: `feature/storage-overview-page` (ships item 7)

- `IStorageOverviewService`, `/storage`, and navigation.
- README, AGENTS.md, and ROADMAP.md updates, including the shared sentences under X8, and the item 1 sample comment
  (section 16).
- Acceptance:
  - combined figures only under the rules in section 11, covered by tests;
  - route authorization tests pass with no allowlist change;
  - the documentation matches the code (every sentence checked).

As shipped in PR 6:

- **Page.** The component is `Components/Pages/StoragePage.razor`, not `Storage.razor`, so its class does not share a
  name with the `Cleanarr.Storage` namespace. Its parts are `StoragePreviewCell` and `StorageLegacyFigures` in
  `Components/Shared`. The navigation entry sits under Cleanup, after TV ranking.
- **Service.** `StorageOverviewService` reads the latest movie snapshots and the latest completed TV run (with that run's
  own fingerprint and allocations) itself, rather than through the two query services, so one measurement set serves
  both workflows. Rows come from the set: each group, and each volume that formed no group. Whether a library maps a
  row is read from the layout, so a mapped row with no entry (for example, no movie ranking yet) is withheld, not shown
  as a dash.
- **Texts.** The not-combined reasons and the legacy texts are fixed, in `StorageOverviewText`; withheld groups reuse
  `StorageVolumeDisplay`. The explanatory text is section 11's, verbatim. The legacy view shows each library's free and
  total space, buffer and preview side by side, with the TV page's "separate preview, not additional savings" wording.
- **E2E.** In the `MultiVolume` scenario Sonarr also maps `disk_a`, so both previews are available there and the rule
  gives `disk_a` a combined figure too, not only `disk_c + disk_d`. The test asserts the rule: a figure on both groups,
  and "Not combined" on `disk_b`, which only Radarr maps. A Populated (legacy) test checks that legacy mode shows no
  table and no combined figure.
- **`/storage` link from the TV page.** Not added (section 12.2): a parallel PR was changing `TvRanking.razor`. It is a
  follow-up, since added by optional PR 7.
- **Compose sample.** `compose.yaml` gains section 5.2's commented volumes, and `cleanarr.env.example` commented path
  mappings and the timeout. `ComposeSampleTests` checks the template's storage keys with
  `CleanarrStorageConfiguration.Read`, because they are indexed and owner-named.
- **LVM thin volumes.** Section 6.6 lists them as pooled, but each thin volume is its own filesystem with its own
  free space, and Cleanarr never measures a thin pool's capacity. The README advises one volume per thin volume.
- **Open decisions 6 and 7** were deferred when PR 6 shipped: the README documented hardlinks and the recycle bin as
  limitations, and `ROADMAP.md` had a "Not yet decided" note. Decision 7 was later approved and shipped as optional
  PR 7. Decision 6 was closed on 2026-12-07 (see optional PR 8).

### Optional PR 7: `feature/arr-recycle-bin-warning` (open decision 7)

Read-only media-management configuration reads, and a page warning.

As shipped in PR 7 (the owner approved the warning on 2026-12-05):

- **Radarr read.** `IRadarrClient.GetMediaManagementSettingsAsync` reads `api/v3/config/mediamanagement` and returns
  `RadarrMediaManagementSettings(bool RecycleBinConfigured)`. As in `SonarrClient`, the path is reduced to a
  `string.IsNullOrWhiteSpace` test inside the client, the test Radarr's `RecycleBinProvider` uses, and the type has no
  string member, which a test enforces. `autoUnmonitorPreviouslyDownloadedMovies` is required only to recognise the
  resource. Failures carry fixed text; a 3xx is a failure, as for every read. Sonarr's existing read is reused.
- **State.** `IRecycleBinStatusService` (`Cleanarr.Application.Storage`, scoped) reads each manager live on every call
  and returns `RecycleBinState`: `NotConfigured`, `Configured`, or `Unknown` for any failed read, never
  `NotConfigured`. It logs the exception type only, and caches and persists nothing.
- **Pages.** `RecycleBinNotice` shows `RecycleBinText`'s fixed warning, naming the manager only: on `/ranking/movies`
  inside the storage recommendation card, on `/ranking/tv` above the Whole series / Seasons toggle so it covers both
  previews, and on `/storage` one per manager. Nothing shows when no recycle bin is set.
- **No behaviour change.** Selection, the previews' figures, deletion, revalidation and automation never read it. The
  warning says the space "may not" be freed, because Cleanarr cannot tell which volume the bin is on.
- **`/storage` link.** PR 6's follow-up is done: in volume mode the TV per-volume text links to `/storage`, and the
  movie per-volume text gained the same sentence and link, which it never had.

### Optional PR 8: `feature/hardlink-detection` (open decision 6)

Was to be built only if the owner accepted library-wide read-only mounts and a remote-to-local mapping.

**Closed, not planned (owner decision, 2026-12-07).** On the owner's server, downloads sit on a separate filesystem
from the media library, so imports are copies and no media file is hardlinked. The README keeps hardlinked files as a
documented limitation of the storage previews, and `ROADMAP.md` lists hardlink detection under "Not planned".

## 16. Documentation updates (PR 6 unless noted)

PR 5 makes the AGENTS.md changes that its own code needs: the `MultiVolume` scenario and the legacy TV bulk-delete
reload (section 15). Everything else here ships in PR 6.

### README.md

- Configuration table (around line 242): add `Storage:Volumes:<name>:Path`, `Storage:PathMappings` (`Source`,
  `RemotePath`, `Volume`), and `Storage:MeasurementTimeout`.
- Replace the sentence "Each library currently uses one configured measurement volume; automatic multi-volume
  allocation is not supported." (line 278-279) with a "Several volumes" section covering:
  - when to use it, and that single paths remain the simple option;
  - one volume per free-space pool, with the ZFS and mergerfs advice from section 6.6;
  - mappings use Radarr's and Sonarr's own paths, are matched by longest prefix, and are never implicit;
  - unassigned items are listed and never counted;
  - Windows and Linux only for more than one volume;
  - a configuration change needs a restart and a new ranking run;
  - the combined figure on `/storage` is a projection;
  - the limitations in section 13.
- Add `/storage` to the routes list.

### AGENTS.md

- Routes table: add `/storage` ("Read-only per-volume storage overview and same-volume movie plus TV projection").
- Architecture bullets:
  - replace the single-volume description with the measurement-set, identity, and grouping rules;
  - add "Allocation is decided at ranking time from Radarr and Sonarr folder paths through explicit prefix mappings,
    stored per snapshot with the run's layout fingerprint; a mismatched fingerprint withholds recommendations";
  - add "Item paths are never persisted, logged, or written into failure text";
  - add "Legacy single-path mode must keep producing today's recommendation outcomes; storage failure text is fixed in
    both modes";
  - add the severity of 07's failures: `StorageAllocation` is `Informational`, a per-volume `Storage` failure is
    `Blocking` for a volume the library maps to, and severity is never read when selecting or deleting;
  - add "In volume mode the TV season preview is withheld, and design 06's changed-series exclusion applies per group".
- Scoring section (line 335): replace "Multi-volume allocation is not implemented" with the same-group projection rule.
- Configuration section: the storage keys and the startup validation rules.
- Browser E2E: nothing more. PR 5 already added `MultiVolume` to the `--pw-scenario` list.
- Repository layout: no new projects.

### Shared sentences (X8)

Some README and AGENTS.md sentences are also changed by other designs: the AGENTS.md storage sentence "TV and movie
storage previews are independent alternatives, not additive savings. Multi-volume allocation is not implemented.",
which design 06's season previews also touch, the scenario list, and the routes table. Whichever PR lands second
rewrites each such sentence so that it states both changes. 07 adds no `/status` card.

### ROADMAP.md

- Remove item 7 when PR 6 merges.
- If open decision 6 or 7 is deferred, add a short "Not yet decided" note under the medium-term section instead:
  "Detect hardlinked or recycle-bin deletions that may free no space."

### `01-compose-deployment.md` and the Compose sample

- Section 6.7 (`01-compose-deployment.md:565`): replace "A library spread over several volumes is not supported
  (roadmap item 7)" with a pointer to the README "Several volumes" section.
- The README Compose section written by item 1's PR 4: the same replacement in its storage-path guidance.
- Item 1's other path sentences already say that they hold in single-path mode only, so they need no change.
- Add the commented example from section 5.2 to `compose.yaml` and `cleanarr.env.example`.

### This document

Kept, marked shipped, as an architecture record, as the design README decides for every design document.

## 17. Risks

| Risk | Effect | Mitigation |
|---|---|---|
| Mapping points a prefix at the wrong volume | Items counted on the wrong volume. The preview over- or under-recommends there | Cannot be detected without file access (D1). The README advice is to compare the preview with `df`. Open decision 8 offers a cheap check |
| Duplicate volume not detected (pooled filesystem, different device IDs) | Each "volume" selects its full deficit: over-recommendation | One volume per pool (section 6.6), the equal-figures warning, and README examples |
| Several shares of one server filesystem (Samba per-share serials, separate NFS or CIFS superblocks) | Undetected duplicate: over-recommendation | One volume per server filesystem, with every share's prefixes mapped to it. The README names Samba's `volume serial number` setting. The equal-figures warning usually fires, because the shares report the same free and total space |
| Fingerprint read from the wrong run (a failed run newer than the displayed snapshots) | Allocations from an old layout used | The fingerprint and allocations are always read by the snapshots' `RunId` (section 3.3), with a regression test |
| False identity merge (UNC serial collision) | Under-recommendation | The safe direction. Serial plus total bytes reduces the chance |
| Folder contains a symlink or mount into another volume | Its bytes are counted on the folder's volume | Documented. Cleanarr does not inspect folder contents |
| Hardlinks, recycle bin, snapshots | The preview overstates reclaim | Section 13. Documented, with optional PRs 7 and 8 |
| Hung network mount | A page load or ranking run stalls | Per-volume timeout. An abandoned blocked thread is accepted, logged once per volume |
| Path text leaking into the database, logs, or telemetry | Exposes library structure and titles | D17, fixed messages, and the PR 3 scan test. No path in `StorageAllocation` text |
| Volume label chosen to contain a title | A title in run failure rows | README: labels describe disks, not content. Labels are already owner-controlled configuration |
| Layout changed without a new ranking | Recommendations from the old allocation | The fingerprint withholds them until the next run |
| Owner sets both legacy and volume keys | Ambiguous intent | A startup error naming the keys |
| Interim PRs leave volume mode half-wired | Confusing pages | Fail-closed statuses in PRs 2 and 4. No documentation until PR 6 |
| Radarr `movieFile.path` null in the embedded resource | No consistency check for movies | Folder-only allocation still works. Confirmed by fixture in PR 3 |
| Item 1 and item 7 both edit `IStorageVolumeSource` | Merge conflict | Additive members. Whichever lands second rebases, and the guard moves into the measurer |
| Larger SQLite footprint | One row per snapshot per run | Small (two integers and a short text). Runs are retained as today |
| Combined projection read as a recommendation | The owner deletes both previews, expecting one target | Fixed text, no delete controls on `/storage`, and a separate page |
| A failure classified `Informational` read as "nothing missing" | A consumer treats unallocated items or an unmapped volume as safe | Severity is never read by selection, the planner, or deletion revalidation. Items are excluded by their own allocation code, with a test (sections 8.3 and 14) |
| Owner expects automation or season previews in volume mode | Neither runs | Design 08 v1 refuses volume mode with an explicit reason (X6). The season preview shows a fixed withheld reason. Both fail closed |
| A series changed by a deletion stays in a group's TV preview | Its stale bytes counted on that volume | The 06-D17 exclusion applies per group, with a test |

## 18. Open decisions for the owner

1. **Naming of single-path mode.** Keep `Storage:Path` and `Storage:TvPath` indefinitely as the simple setup
   (proposed), or deprecate them in favor of one volume plus a `/` catch-all mapping.
2. **Combined preview.** A projection only (proposed), or also a shared per-volume target. A shared target needs a fill
   order (movie first, TV first, or a configured split) and becomes policy-versioned behavior.
3. **Per-volume buffers.** Each library's single policy buffer on every volume (proposed for v1), or per-volume targets.
   Per-volume targets need volume names inside the immutable policy versions, so a renamed volume becomes a policy
   change. Consequence under X6: automation v1 (design 08) refuses volume mode, so no per-volume automation target
   exists either. Per-volume-group automation targets are a later design, which may need per-volume targets.
4. **Startup failure on structural storage errors.** Fail startup (proposed, consistent with auth), or log and withhold
   previews.
5. **Unassigned items in the UI.** Show the finding only (proposed), or also the Radarr or Sonarr root folder, which
   helps diagnose a missing mapping but may contain a username or share name. Root folders would still never be
   persisted.
6. **Hardlink detection.** Closed on 2026-12-07: document only, and PR 8 is not planned. Originally: document only
   (proposed), or PR 8. PR 8 needs every library tree mounted read-only into
   Cleanarr, a remote-to-local mapping, and per-file stat calls on every ranking run.
7. **Recycle-bin warning.** Add PR 7 (proposed: yes, cheap and read-only) or document only.
8. **Mapping sanity check.** Optionally, when a volume's `Path` is itself the target of a known Radarr or Sonarr root
   folder bind mount, compare the free space that Radarr's `api/v3/rootfolder` reports for that root folder with
   Cleanarr's measurement, and warn on a large mismatch. This is cheap and read-only, and catches a prefix mapped to the
   wrong disk. It relies on the *arr apps' own measurement, which is the same disk-view problem in reverse. Decide
   whether it is worth a PR.
9. **`StorageAllocation` as a run source failure.** Record it as `Informational` (proposed, so it is visible in run
   warnings) or show it only on the ranking page. Either way the items are excluded by their own findings.
10. **TV `Storage` source failures in legacy mode.** Keep today's behavior (proposed, no legacy change), or also record
    them for legacy TV runs for parity, as `Blocking`.
11. **Volume name in the deletion audit.** Optionally add a nullable `StorageVolume` column to bulk deletion audit
    entries, so the audit shows which volume's preview a bulk delete came from. It is additive to an append-only table.
    Not required for safety.
12. **Measurement timeout default.** 10 seconds (proposed), or another value, or no timeout.
