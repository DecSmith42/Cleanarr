# AGENTS.md

This file is the working guide for coding agents and contributors.

## Product context

Cleanarr is an early-stage ASP.NET Core application that ranks movie and whole-TV-series cleanup candidates. The
implemented workflows combine Radarr/Sonarr inventory, Tautulli watch activity, TMDb metadata, independent configurable
scoring and protection rules, persisted ranking snapshots, and preview-only free-space recommendations.

Cleanarr supports explicitly confirmed deletion of selected Radarr movie or whole-series Sonarr records and their media
files from the ranking pages, and records every deletion attempt in a persisted audit trail shown at `/deletions`, where
the admin records a review of each attempt whose outcome is unknown or may have been applied.
Every route except a short anonymous allowlist requires one configured admin, through a cookie session. There are no
other users, roles, or stores of users.

TV runs can also rank every season of every series for review (design 06 PR 2), off by default, and preview seasons
as an alternative to the whole-series preview (design 06 PR 3). Season protection
rules protect one season and block whole-series deletion of its series. A season's files can be deleted from its row in
the series details, one season at a time, after explicit confirmation in a dialog (design 06 PR 5), through Sonarr's
file-level writes and the stepped audit model; just before it, Tautulli is read again for plays of that season since
the ranking, including one in progress (design 06 PR 6c). The season preview offers a delete-through-rank bulk action
(design 06 PR 6a) that runs one single-season attempt per season, in rank order, and stops at the first that may need
review. A TV policy setting, off by default, lets seasons of continuing or recently aired series be candidates (design
06 PR 6b). Movies and whole series can be scored by the Seerr requester watch signal (design 09 PR 2), a rule off by
default. A per-library policy switch, off by default, clears a deleted movie's or whole series' Seerr media record as
an audited follow-up step (design 09 PR 4); season deletions never clear. Per-episode deletion, Sonarr import-list
protection, a season requester rule, and automated cleanup of seasons or in volume mode are not implemented. Automated cleanup (design 08)
runs on schedule within each library's versioned automation policy: Off, DryRun (records what automation would delete
within its limits and sends nothing) or Execute, which deletes recommended movies and whole series through the same
revalidators and `DeletionAuditor` as a confirmed deletion, and only while the pinned configuration master switch
`Automation:AllowExecution` is on (off by default).
Automation notifications (design 10) are optional: a Telegram chat, a JSON webhook, or both, configured only through
`Notifications:*` keys, announce what automation already recorded (runs that deleted media or need a look,
interruptions, pauses and resumes, new unresolved deletion attempts, and, off by default, scheduled dry-run results).
`/settings/notifications` chooses the events, sends a test and shows the delivery history.
Storage can be measured on one path per library or, in volume mode (design 07), on several configured volumes, with
items allocated to volumes at ranking time, per-volume-group previews on the ranking pages, and the read-only
`/storage` overview.
`deploy/compose/` is a supported sample Compose deployment for a LAN host. Keep user-facing claims and tests explicit about that boundary.

## Repository layout

- `Cleanarr.slnx` - solution entry point
- `src/` - runtime and library projects
- `src/Cleanarr/` - Blazor web application, composition root, pages, theme, and static assets
- `src/Cleanarr/Authentication/` - single-admin login, sessions, circuit guard, request guards, and startup validation
- `src/Cleanarr.Domain/` - eligibility, protection, scoring, recommendation, automation planning, and time abstractions
- `src/Cleanarr.Application/` - ranking orchestration, data gathering, correlation, scheduling, and storage workflows
- `src/Cleanarr.Persistence/` - EF Core SQLite context, repositories, entities, and migrations
- `src/Cleanarr.Radarr/` - Radarr API client
- `src/Cleanarr.Seerr/` - Seerr API client (optional integration; reads, plus one record DELETE that nothing calls yet)
- `src/Cleanarr.Sonarr/` - Sonarr API client
- `src/Cleanarr.Plex/` - Plex API client
- `src/Cleanarr.Tautulli/` - Tautulli API client
- `src/Cleanarr.Tmdb/` - TMDb API client
- `src/Cleanarr.Notifications/` - Telegram and webhook notification clients, message text and configuration rules
- `src/Cleanarr.E2EHost/` - in-process browser-test host with synthetic integrations and scenario data
- `tests/` - test projects
- `tests/Cleanarr.Domain.Tests/` - deterministic domain tests
- `tests/Cleanarr.Application.Tests/` - correlation, protection, ranking, scheduling, and storage tests
- `tests/Cleanarr.Persistence.Tests/` - SQLite persistence tests
- `tests/Cleanarr.Integrations.Tests/` - simulated-HTTP tests for all implemented clients
- `tests/Cleanarr.E2EHost.Tests/` - E2E host infrastructure tests
- `tests/Cleanarr.E2E.Tests/` - Playwright browser tests
- `_atom/` - C# build automation and generated solution model
- `deploy/compose/` - sample Compose definition, optional TLS proxy override, and example files, never filled in
- `.github/workflows/` - CI workflows; Atom-generated workflows come from `_atom\IBuild.cs`
- `Directory.Build.props` - repository-wide compiler and package settings
- `global.json` - .NET SDK selection
- `GitVersion.yml` - version and branch conventions

`Cleanarr.Seerr` is a client for Seerr's status, request history and user list, with one write,
`DeleteMediaRecordAsync` (design 09), which only the Seerr clear calls. It is optional. Request protection is
implemented: each library's versioned policy carries a flag (off by default) and a window (90 days by default), both
editable on the settings page, and ranking and deletion revalidation read Seerr through
`ISeerrRequestHistoryProvider`. The ranking details show each item's request date, count and requester through the
shared `SeerrRequestDetails` component, whose text comes from `SeerrRequestDescription`. The ranking query services
look requesters up in `ISeerrRequesterDirectory` for the snapshot run only, and show the block only when Seerr is
configured or that run read or tried to read it. The requester watch signal (design 09 PR 2) is implemented as one
scoring rule per library, off by default (see "Scoring, eligibility, and protection rules"); it reads the Seerr user
list and Tautulli's user list through `IRequesterAccountSource`. Clearing the Seerr record after a deletion (design
09 PRs 3 and 4) is implemented: each library's versioned policy carries `ClearSeerrRecordAfterDeletion` (off by
default, a switch on the settings tab), both management services hand every movie and whole-series attempt, manual and
automated, `SeerrClearFollowUp.For(ISeerrClient)`, and `DeletionAuditor` runs it as a follow-up step (see "The
Seerr clear" under "Architecture and runtime behavior").

## Implemented application surfaces

| Route | Behavior |
|---|---|
| `/` | Static product overview |
| `/status` | Independent Radarr, Sonarr, Plex, and Tautulli checks, plus an optional Seerr check, which says whether the key can read users' Plex accounts while either library's requester rule is on, and whether it can manage requests while either library clears Seerr records |
| `/ranking/movies` | Movie ranking, credits/protection actions, preview recommendations, the Radarr recycle-bin warning, and confirmed Radarr deletion |
| `/ranking/tv` | Whole-series TV ranking, credits/protection actions, preview recommendations with a Whole series / Seasons toggle, the Sonarr recycle-bin warning, confirmed Sonarr deletion (whole series, or the season preview through a rank), and season tables with Protect season and a confirmed season delete action in the details |
| `/deletions` | Deletion audit trail (most recent attempts first), with a Needs review section and review dialog; season attempts show their target season, a step summary, the post-check and an expandable step list; a movie or series attempt with a Seerr clear shows a "Seerr record" line (`SeerrClearDisplay`), never in Needs review and with no retry |
| `/storage` | Read-only per-volume storage overview and same-volume movie plus TV projection; in legacy mode, each library's single preview side by side; both recycle-bin warnings |
| `/automation` | Automation overview: per-library status and blockers (latched runs with Acknowledge), Pause all / Resume, Run dry-run now, run history, and a line per channel when the latest run notification failed |
| `/automation/runs/{id}` | One automation run: pinned versions, limits, start measurement, stop reason, and its items; Acknowledge dry-run |
| `/settings`, `/settings/movies` | Settings page, one tab per route; both open the movie tab: versioned movie scoring policy and protection-rule editing |
| `/settings/tv` | Settings tab: independent TV policy, normalization caps, season-candidate settings, and protection-rule editing, Season rules included |
| `/settings/automation/movies`, `/settings/automation/tv` | Settings tabs: versioned automation policy per library (Off, DryRun or Execute; Execute needs the master switch and an acknowledged matching dry-run) |
| `/settings/notifications` | Settings tab: whether each notification channel is configured (never its values), versioned event and channel switches, the media-titles switch (works only with `Notifications:AllowTitles=true`), Send test per channel, the latest 50 sends and the held or expired events; read only while no channel is configured |
| `/ranking/settings`, `/ranking/movies/settings`, `/ranking/tv/settings`, `/automation/settings/movies`, `/automation/settings/tv` | `GET` endpoints that redirect, path-relative, to the matching settings tab |
| `/login` | Static sign-in page, anonymous, no circuit |
| `POST /account/login` | Credential check; anonymous, rate limited, explicit antiforgery |
| `POST /account/logout` | Ends every session; anonymous route that acts only for a signed-in caller with a valid token |
| `/Error`, `/not-found` | Production error and status-code pages; `/Error` is anonymous and static, `/not-found` needs a session |

TMDb participates in ranking but has no `/status` card. The ranking workflow correlates stable TMDb/IMDb identities.
`/ranking` remains an alias for the movie ranking page.
Every route not marked anonymous above requires a session. An anonymous request for one, including an unknown URL, gets
a redirect to `/login`; anonymous `/_blazor` requests get `401`.

## Architecture and runtime behavior

- `Cleanarr.Domain` owns deterministic policy decisions and has no UI, persistence, or integration dependencies.
- `Cleanarr.Application` gathers external data, correlates identities, evaluates policies, schedules work, and returns
  application-owned models.
- `Cleanarr.Persistence` stores immutable policy versions, ranking runs, source failures, snapshots, score contributions,
  eligibility/protection findings, source timestamps, identity mappings, and the append-only deletion audit trail in
  SQLite, with a season attempt's steps in `DeletionAuditSteps` (file IDs, sizes and an episode count; never a path,
  title or episode ID) and a deletion's Seerr clear in `DeletionAuditFollowUps` (integer codes, Seerr's media ID, the
  policy version and instants only). Snapshots may hold a Seerr request count, the latest request date, and the latest requester's opaque Seerr
  user ID (owner decision). They never hold a requester name or email, and `EntitySafetyTests` allows exactly that one
  ID property on each snapshot entity and refuses any entity property named like a Plex account or Tautulli user ID.
  While a library's requester rule is on, its snapshots also store that rule's contribution like every other (owner
  decision O1, design 09 §8.2): its value and weight, with an explanation from the fixed texts in `RequesterWatchText`
  (no counts, dates, IDs or names). With one requester, the stored value beside the stored requester ID says whether
  that Seerr user played the item in the window; nothing else about requesters or their plays is persisted. The
  requester rule's contribution is never copied into a deletion audit row: both `ToAuditRanking` methods drop it from
  the breakdown and store the sum of the retained contributions as the audited `TotalScore` (null when unscored),
  never the ranked total minus the requester contribution, which rounding breaks for a large weight. So the audited
  total and breakdown leave the requester rule out, add up, and `/deletions` shows no requester-watch content. Requester display names live only in the in-memory `ISeerrRequesterDirectory`,
  replaced when a run completes and empty after a restart. They appear only in the ranking details: never in the table
  columns, the delete confirmation, `/deletions`, findings or refusal reasons. A blank or email-shaped name shows as
  "Seerr user #id", and with no directory entry for the shown run the details say the requester is shown after the next
  ranking run. In volume mode a run also stores the storage layout fingerprint (`StorageLayoutFingerprint` on
  `RankingRunEntity` and `TvRunEntity`, a hash, null in legacy mode) and one allocation row per snapshot
  (`RankingSnapshotStorageAllocations`, keyed by snapshot ID, and `TvSnapshotStorageAllocations`, keyed by run and
  Sonarr ID): a stored code and, when allocated, the volume name. No path is ever persisted. `StorageAllocationCodes`
  fixes the stored codes (none is zero) and reads any row it cannot read back exactly as unallocated. A volume-mode
  run also stores one row per configured volume (`RankingRunVolumeMeasurements`, `TvRunVolumeMeasurements`): the
  label, the group it formed, a stored status and failure category, its figures, and the count and bytes of the
  library's selection allocated to that volume (members of one group count their own items, so rows add up).
  `StorageVolumeCodes` fixes those codes (none is zero) and reads an unreadable status or category as failed.
- Every run source failure has an X3 severity (`SourceFailureSeverity`, persisted on `RankingRunSourceFailureEntity` and
  `TvRunFailureEntity`). `Blocking` means the source's data was needed and is missing, stale, truncated or unverifiable
  for a rule or recommendation in use; `Informational` means nothing in the run's active policy depended on it, or each
  affected item already carries an explicit finding. `Blocking` is the default, and failures recorded before the
  severity existed were migrated as `Blocking`. A new failure source must classify its failures deliberately, and
  automation (design 08) will require zero `Blocking` failures, not zero failures. A Seerr read failure is `Blocking`
  only while that library's request rule or requester rule is on; the TV conflict-count failure is always
  `Informational`. While the requester rule is on and Seerr is not configured, the run records a `Blocking` `Seerr`
  failure with `RequesterWatchFailures.SeerrNotConfiguredText`. The requester rule's user-list failures have their
  own sources, each defined once in `RequesterWatchFailures` and also the movie snapshots' source-timestamp key:
  `SeerrUsers` ("Seerr user list unavailable." or the fixed missing-permission text) and `TautulliUsers` ("Tautulli
  user list unavailable."). Both are always `Blocking`, because the lists are read only while that library's
  requester rule is on (and only when the Seerr history was read), and each run records each at most once. The
  `StorageAllocation` failure (volume mode, one per run when any item could not be allocated, fixed text with a count)
  is always `Informational`, because each such item carries its own allocation finding. In volume mode each volume
  that is not available adds one `Storage` failure with fixed text naming its label, for movie and TV runs alike:
  `Blocking` when one of that library's mappings targets the volume, `Informational` otherwise. The legacy movie
  `Storage` failure stays `Blocking`, and a legacy TV run still records no storage failure. Severity is never read when
  selecting or deleting: an unallocated item is excluded by its own allocation code, and a withheld volume by its own
  status.
- `Cleanarr` registers typed integration clients and application/persistence services. EF Core migrations run at startup.
- Seerr is optional. `SeerrRegistration.AddCleanarrSeerr` registers the real client only when `Seerr:BaseUrl` or
  `Seerr:ApiKey` is set, and must run before `AddCleanarrApplication`, whose `TryAddSingleton` fallback registers
  `UnconfiguredSeerrClient`. That fallback fails closed: every call throws `SeerrNotConfiguredException`.
- Settings live on one page, `Components/Pages/SettingsPage.razor`, with a literal `@page` per tab. The URL is the only
  source of the active tab: a tab click (or, below the `sm` breakpoint, the section select that replaces the tab bar)
  navigates, and `LocationChanged` selects the tab. Only the active tab is rendered, so test IDs stay unique. Each tab is
  a panel in `Components/Settings` (`MovieRankingSettingsPanel`, `TvRankingSettingsPanel`, `AutomationSettingsPanel`
  with a `Library` parameter) that keeps its own load and save logic. `UnsavedChangesGuard` (a `NavigationLock` that
  wraps the panel) asks before any in-app navigation, Back included, drops edits: typing not yet committed by a change
  event, or a model that `EditSnapshot` finds different from the last loaded or saved one. A newer navigation closes an
  open prompt. It lets a navigation to `/login` through and does not prompt on reload or close. `SettingsRoutes` holds the tab routes and maps
  the old settings routes as `GET` endpoints that redirect path-relatively to their tab, under the fallback policy; both
  hosts call `MapCleanarrLegacySettingsRedirects`. A component redirect would not do: `NavigateTo` during static
  rendering emits an absolute `Location`.
- `App.razor` gives `HeadOutlet` the same render mode as `Routes`, so a `PageTitle` change during interactive navigation
  (a settings tab switch included) reaches the document title.
- Authentication is deny-by-default: a fallback authorization policy covers every endpoint, including the hub and any
  future route, and `Components/Pages/_Imports.razor` adds `[Authorize]` to pages. The anonymous allowlist is exactly:
  static assets, `GET /login`, `/Error`, `POST /account/login`, `POST /account/logout`, and `/_e2e/ready` in the E2E host
  only. A new page or endpoint must pass `Endpoints_AnonymousSet_MatchesAllowlist` and
  `RoutableComponents_RequireAuthorization_ExceptLoginAndError`; widen the allowlist only as a deliberate decision.
- `AdminSessions` holds one per-process generation. A session is current only with that generation and an unexpired
  `cleanarr:exp` claim. Logout calls `RevokeAll`, which ends every session; a restart does the same. Lifetime is a fixed
  12 hours with no sliding.
- An open circuit outlives its cookie check, so `AdminCircuitGuard` checks every inbound activity and drops any from an
  ended session while moving the circuit to the anonymous state, which sends the browser to `/login`. It never throws,
  because a throw tears the circuit down with no redirect. `AdminAuthenticationStateProvider` revalidates every 30
  seconds for idle tabs, and `ReconnectModal.razor.js` reloads when a dropped connection's session has ended.
  `RedirectToLogin` navigates from `OnInitialized`, because dropped render acknowledgements stop `OnAfterRender`.
- `UseCleanarrForwardedHeaders` runs first in both hosts, before `UseHsts`, `UseHttpsRedirection`, and the error pages,
  so everything that reads the scheme sees the forwarded one. It adds `ForwardedProtoGuardMiddleware` and the framework
  `ForwardedHeadersMiddleware` only when `ReverseProxy:TrustedProxies` is set. `UseCleanarrAuthentication` throws if it
  has not run. The framework host filter runs before it, which is safe only because `Host` is never forwarded.
- `HubOriginGuardMiddleware` runs before authentication on `/_blazor`: a present Origin must match the request host and
  port, an unparsable Origin is a mismatch, and a WebSocket upgrade with no Origin is refused.
- Manual and scheduled rankings share `RankingScheduler`; its semaphore prevents concurrent runs, and overlapping
  scheduled runs are skipped rather than queued.
- Manual runs target one library; scheduled cycles run movies and TV sequentially with independent failure boundaries.
- TV uses dedicated domain/application models and additive persistence tables. Never coerce a series into a movie
  identity or reuse a movie policy/protection/cache key for TV.
- `StorageRecommendationWorkflow` withholds recommendations when storage data is missing or stale, or when the volume
  cannot be measured. It never turns missing data into permission to clean up. A measurement failure is recorded on the
  movie ranking run as a `Storage` source failure; it does not fail the run or break the ranking page. Its text is
  fixed, chosen from a `StorageVolumeFailureCategory` by `StorageVolumeFailures`, in both modes: an exception message
  is never persisted, because .NET can put the configured path in it. Item paths are never persisted, logged, or
  written into failure text. It also applies design 06 D17 to movies, in both modes, immediately before selection
  (after measuring in volume mode): it reads `GetSentSinceAsync` with `KindsFor(Movies)` since the earliest snapshot
  `CalculatedAtUtc` (the run start, before the Radarr read) and excludes, never withholds, each snapshot whose Radarr
  movie ID the rule names; a snapshot with no Radarr ID cannot match, because the only movie delete path takes the ID
  from the snapshot. An excluded movie is in no group and never listed as unallocated. The outcome reports the excluded rankable movies
  by TMDb ID (`ExcludedChangedTmdbIds`, `ExcludedPendingTmdbIds`; per group as counts in volume mode), and the page says how
  many were excluded and marks their rows. A failed read withholds the preview as `Unavailable` with
  `DeletionHistoryUnavailableReason`. `/storage`, the ranking query and automation inherit it through the workflow;
  the movie ranking run selects directly, so the totals it stores on the run do not apply it.
- `StorageVolumeMeasurer` measures the volume that holds a configured path through `IStorageVolumeSource`;
  `FileSystemStorageMeasurementProvider` and the TV provider call it for their one path. Windows measures the directory itself with `GetDiskFreeSpaceEx`, which covers UNC shares and
  mounted folders. Other hosts resolve symbolic links and pick the longest whole-segment mount-point prefix. Never
  measure the path's root, because on Linux and in containers that is always `/`. When
  `IStorageVolumeSource.RefusesRootMount` is true, a path whose longest matching mount point is `/` throws instead of
  being measured. `HostStorageVolumeSource` sets it when not on Windows and `DOTNET_RUNNING_IN_CONTAINER` is `true`
  (read once, at construction), because a container's root is never the media volume. It has no configuration switch;
  bare-metal Linux still measures `/`. The refusal sits in the measurer, so it applies to every path it measures.
  `IStorageVolumeSource.GetVolumeIdentity` names the filesystem behind a measured target: `win-guid:` from the volume
  GUID on Windows (`win-unc:` serial and size for network volumes only), `dev:major:minor` from
  `/proc/self/mountinfo` through `MountInfoParser` on Linux, and null elsewhere. Identity is opaque, never persisted,
  and only requested by `StorageVolumeMeasurer.Measure`; the single-path providers use `MeasureWithoutIdentity`, so an
  identity failure cannot fail them.
- In volume mode `StorageVolumeMeasurementService` takes a measurement set: each configured volume once, in name
  order, on the thread pool with `Storage:MeasurementTimeout` (10 seconds by default). A timeout is `Failed` with
  `TimedOut`. Concurrent callers share the one running call per volume; while an abandoned call is still blocked,
  that volume reports `TimedOut` again without another call, so at most one blocked thread exists per volume. Not ready is `Unavailable`, a classified exception `Failed`, a
  future-dated measurement or more free than total bytes `Invalid`, and, with more than one volume configured, a null
  identity `IdentityUnknown`. `StorageVolumeMeasurementSet` groups the available volumes by identity; a group is
  named by its members joined with ` + ` and takes its first member's figures, and groups with equal free and total
  bytes get a warning, never a merge. Staleness is checked per library. Nothing caches a set. Legacy mode never calls
  the service; `AddCleanarrApplication` falls back to `UnconfiguredStorageVolumeMeasurementService`, which reports
  every volume as failed.
- `StorageLayout` (`Cleanarr.Domain.Storage`) holds the configured volumes and the Radarr and Sonarr path-prefix
  mappings onto them. `CleanarrStorageConfiguration.AddCleanarrStorage` reads the `Storage` section,
  `StorageLayoutFactory.Create` validates it, and the layout is registered once as a singleton, so a change needs a
  restart. It runs before `AddCleanarrApplication`, whose `TryAddSingleton` fallback is the legacy
  `StorageLayout.Empty`. With no `Storage:Volumes` the layout is legacy and registers exactly the single-path
  providers. Volume mode registers no single-path provider, only `StorageVolumeMeasurementService`. In volume mode the
  movie and TV ranking workflows record the layout fingerprint when a run starts and allocate each item through
  `StoragePathAllocator` (longest whole-segment prefix per source; the folder decides the volume and file paths only
  check it) from an `ArrStorageLocation`: the Radarr movie folder and embedded `movieFile.path`, or the Sonarr series
  folder and episode-file paths. The location rides beside the scoring input (`RankingCandidate.StorageLocation`,
  `TvGatheringResult.StorageLocations`), never inside it, and its `ToString` prints no path. Allocations are saved with
  the snapshots in one transaction; readers pass the snapshots' run ID, never "the latest run".
  `StorageLayoutVolumeModeIndicator` implements design 08's `IVolumeModeIndicator` from the registered layout (volume
  mode is any layout that is not legacy). The source names `Storage` and `StorageAllocation` are defined once, in
  `StorageSourceNames`.
- In volume mode both recommendation workflows plan per volume group through the pure
  `MultiVolumeRecommendationPlanner`, which calls the existing `StorageRecommendationSelector` or
  `SeriesRecommendationSelector` once per available group over the items allocated to that group's members, against
  that library's buffer. An unallocated item, or one on a withheld volume, is listed and never selected. A volume the
  library maps to that is not available forms no group, and a group whose measurement is stale or future-dated for
  the library is withheld; other groups are unaffected. Library-level checks withhold every group: no mapping for the
  library, a snapshots' run with no or another layout fingerprint, and each existing outdated-ranking check. The
  movie outcome is `StorageMeasurementStatus.PerVolume` with `Volumes` and `Unallocated`; the TV preview has
  `IsPerVolume`, `Volumes` and `Unallocated`, with `IsAvailable` false and no items. Anything that needs a single
  available preview therefore refuses; each ranking page instead shows one card per group, with that group's own
  delete-through-rank, and lists the items no group counts. Both overviews carry the snapshots' run allocations
  (`StorageAllocations`) only when the outcome is per volume, for the pages' Volume column. The TV query passes the completed run's fingerprint and allocations
  (`TvStorageRunContext`); the two-argument TV `RecommendAsync` withholds in volume mode. Runs plan from their own
  in-memory allocations, because a run's stored allocations are not readable until it completes, store one volume row
  per configured volume, and leave the single storage and recommendation columns null. The TV volume branch applies
  design 06's changed-series exclusion (06-D17) before grouping, so an excluded series is in no group and never listed
  as unallocated, and counts it on the group its allocation names. The season preview is withheld in volume mode with
  `StorageVolumeMode.SeasonPreviewUnavailableReason`, before anything is measured.
- Design 06 D17: `TvStorageRecommendationWorkflow` excludes, never withholds, every ranked series that a deletion
  attempt may have changed since the snapshots' run started (the earliest snapshot `EvaluatedUtc`), in the
  single-path, per-volume and season previews alike, so every caller (the ranking run, the query, automation) inherits
  it. It reads `IDeletionAuditHistory.GetSentSinceAsync` with `DeletionAttemptResolution.KindsFor(Television)`, and
  `DeletionChanges.Classify` is the one statement of the rule: an unreviewed Pending entry of any age; an entry that
  sent a DELETE and completed at or after the run start (never keyed on `AttemptedUtc`); or a reviewed Pending entry
  whose review is at or after it. Refusals, busy locks included, and attempts that sent nothing never count. A failed
  read withholds the preview with `DeletionHistoryUnavailableReason`. The previews report the excluded series as
  `ExcludedChangedSonarrIds` and `ExcludedPendingSonarrIds` (per group as counts in volume mode), and the page
  says how many were excluded and marks their rows.
- `IStorageOverviewService` (`Cleanarr.Application.Storage`, scoped) serves `/storage` and has no destructive member.
  In volume mode it takes one measurement set and passes that one instance to the movie and TV workflows'
  measurement-set overloads, sequentially because they share the scope's database context, with the latest movie
  snapshots and the latest completed TV run (its own fingerprint and allocations, as the TV query reads them). Rows come
  from the set (each group, and each volume that formed no group), never from either outcome, and each library's entry is
  joined by group name. Whether a library maps a row is read from the layout, so a mapped row with no entry is withheld,
  not shown as unmapped. Legacy mode never measures volumes, calls the legacy overloads and never combines. The page
  (`Components/Pages/StoragePage.razor`) shows labels, figures and fixed texts (`StorageOverviewText`,
  `StorageVolumeDisplay`) only, and no delete control.
- Recycle-bin warning (design 07 optional PR 7): `IRecycleBinStatusService` (`Cleanarr.Application.Storage`, scoped)
  reads Radarr's and Sonarr's media-management settings live on every call and returns `RecycleBinState`
  (`NotConfigured`, `Configured`, `Unknown`). Any failed read, or one that takes over 30 seconds (body included), is `Unknown`, never `NotConfigured`; it logs the exception
  type only, throws only on the caller's cancellation, and caches and persists nothing. The shared
  `RecycleBinNotice` shows `RecycleBinText`'s fixed text, naming the manager only, on `/ranking/movies` (Radarr, in the
  storage recommendation card), `/ranking/tv` (Sonarr, above the preview toggle) and `/storage` (both), and nothing
  when no bin is set. It is informational only: selection, preview figures, deletion, revalidation and automation never
  read it. The season delete dialog keeps its own read through `GetDeletionPreflightAsync`.
- Recommendations remain preview-only. The Radarr and Sonarr management services revalidate stable identities and then,
  immediately before each explicitly confirmed deletion request, re-run the ranking eligibility and protection evaluators
  against current manager data, current rules and policy, and TMDb metadata. Watch activity is not re-aggregated: the
  item must be in the latest completed ranking, whose watch data must be available and within the data-freshness
  threshold (TV also carries forward that ranking's watch findings). A season deletion alone also rechecks Tautulli
  for plays since the ranking (see the season service below). Any veto, unparsable active rule, or data
  unavailable to verify a veto throws `DeletionRefusedException` and nothing is deleted. Movie recommendations also drop snapshots covered by movie, manual, or person rules added after the run, and movies a deletion attempt may have changed since the run started (design 06 D17, as for TV);
  movie recommendations are withheld when the ranking used another policy version, is stale or future-dated, or predates
  an added or updated company or Radarr-tag rule. Delete actions on each ranking page run one at a time. Before a bulk
  delete, both ranking pages reload the overview, excluding items deleted in that page session as well as those the D17
  rule excludes, and refuse with no
  request sent unless the reloaded preview is available; the confirmation names the reloaded targets. In volume mode
  each group has its own bulk delete: it refuses with no request sent unless the reloaded outcome is still per volume
  (which needs the snapshots' run to carry the current layout fingerprint) and the group is still present, available,
  and made of the same member volumes, and its targets come from that reloaded group only, so another group's items are
  never deleted. Automated execution goes through the same revalidators and auditor (see the automation bullets).
- Both management services run each attempt through `DeletionAuditor`, which writes one `IDeletionAuditStore` entry per
  attempt. Refused, identity-changed (`DeletionIdentityChangedException`), and failed attempts are recorded best-effort
  and their original exception always propagates. An attempt that passes revalidation first saves a pending entry; if
  that write fails, `DeletionAuditUnavailableException` blocks the DELETE. After the request, the entry records deleted
  or failed; if that last write fails it stays pending, meaning the media may have been deleted. Callers state whether
  the request came from a single row or a bulk action.
- Season attempts use `DeletionAuditor.ExecuteStepsAsync`, never `ExecuteAsync`, which
  movies and whole series keep unchanged (`ExecuteAsync` refuses a `Season` context). It refuses any kind but `Season`
  and any automated context before the lock, and audits as Failed a plan whose `RevalidationStartedUtc` is before the
  attempt began or in the future.
  Revalidation returns a `DeletionPlan` (at most one unmonitor step, first, then at least one file step, each file
  once, matching the monitoring choice; anything else is audited Failed with nothing sent), then the session gate runs
  once. The write-ahead (`AddWithStepsAsync`) saves the Pending entry with `DeleteRequestSent=false` and every step
  Planned. Before each step: cancellation, then the delegate's recheck for a file step (`DeletionRefusedException` stops
  with `ConditionsChanged`, any other throw with its usual category), then `SeasonAttemptMaxDuration` (10 minutes from
  `RevalidationStartedUtc`, `TimeLimitReached`). Each step is written Planned to Sent before it is sent and Sent to its
  result after; the first file step's Planned-to-Sent write also sets `DeleteRequestSent` one way. A failed Sent write
  sends nothing more; a failed result write leaves the step Sent and stops; a throw from the send delegate is
  `Unknown`. Remaining steps become NotAttempted best-effort. The post-check runs only after a file DELETE, and
  `DeletionStepOutcomes.Decide` is the one statement of the outcome rules: Refused (a recheck or cap stop before any
  file step was sent, with one fixed reason from `DeletionStepRefusals`), Deleted, Incomplete, or Failed. Stops after
  the write-ahead are returned in a `DeletionStepsResult`, not thrown. The store enforces every step and entry
  transition with one conditional write (see `IDeletionAuditStore`): `CompleteAsync` takes only Deleted or Failed and
  only entries with no steps; `CompleteStepsAsync` and `CompleteRefusedAsync` take only entries with steps, and Refused
  only while `DeleteRequestSent` is false.
- `SonarrSeasonManagementService` (design 06 PR 5) is the only caller of `ExecuteStepsAsync` and of the Sonarr season
  writes. Its revalidation delegate takes `RevalidationStartedUtc` from the clock first, refuses a request without a
  series TVDb ID or with a negative season number as identity changed, then calls
  `ISeriesDeletionRevalidator.RevalidateForSeasonAsync`: the same body as whole-series revalidation, refusing on every
  series finding except the raw codes `SeasonInheritance.Inherits` excludes under the policy that revalidation loaded
  (so the D14 exclusions apply only while that policy has the mode on), and returning the revalidated series input, its
  evaluation, and the policy and rules it loaded. The service has no series-level check of its own. On top it refuses
  when `EnableSeasonCandidates` is off, the series TVDb ID or the season changed, or the latest completed run has no
  row for the season (`ranking-missing`); it derives the season input from the revalidated series input (Sonarr is not
  read again), carries the ranked season watch (as of the series row's watch timestamp) and its `watch-*` findings
  forward, and refuses on the season's own findings from `SeasonEvaluator` (inherited ones excluded), on the scoring
  findings of the enabled season watch rules (carried watch data the current policy cannot use, such as a longer
  lookback), on `season-watch-stale`, on any owned file not in the request's `ConfirmedFileIds` (the files the dialog
  counted; `season-files-changed-since-confirmation`), on the races in design 06 section 11.9 (`season-already-clean`, `season-files-changed`,
  `season-episodes-changed`, `season-download-queued`, `season-queue-unavailable`; a current owned set that is a
  subset of the ranked set is allowed), and on Sonarr settings that differ from what the dialog showed
  (`sonarr-settings-changed`) or cannot be read (`sonarr-settings-unavailable`). After the races and before
  the queue and settings reads, only when the ranked season watch is available, `SeasonWatchRecheck` (design 06 PR 6c, O5) reads Tautulli's current activity (`GetActivityAsync`, one `get_activity` read, any state) and then its episode history live from one day
  before the ranked watch as-of time, never filtered by show key: a row is new when it started at or after that time,
  stopped at or after five minutes before it, or has no stop time. Each live episode session joins those rows as a play
  in progress dated now (activity is read first, so a session that stops between the reads is in history); other media
  types are ignored, and a live episode with no show key is unresolved. Each show key in the new rows is resolved against
  the series alone with the ranking's rules (`TvShowAncestry`, show metadata then the rows' GUIDs, no identity
  cache; conflicting identifiers refuse, and with no identifier at all one shared title other than the series' own makes it another show), and the series' rows are attributed through `TvSeasonWatchAttribution` against the revalidated episodes. A
  play of the season by any user, finished or in progress, refuses (`season-watched-since-ranking`); activity or history that cannot be read completely
  (`season-watch-recheck-unavailable`) or a show key, row or numbering that cannot be proven
  (`season-watch-recheck-unresolved`) refuses too, never read as no plays; other seasons and other shows do not. Its
  reasons are fixed text with no title, user or rating key. Whole-series deletion never reads Tautulli. The identity
  checks, the policy switch and a missing season row refuse one at a time; the season findings, races, queue,
  settings and watch recheck are reported together. The plan is one unmonitor step covering every current episode of the season when chosen, then
  one file step per current owned file in ascending ID order. The step recheck reads the current TV policy version, the
  active TV rules (any with `UpdatedUtc` at or after the revalidation start counts as a change), the series' episode
  files and its unfiltered episodes, and stops with `ConditionsChanged` unless the file is still filed under the series
  and season (or no season) with exactly the planned episodes, all in that season. Steps are sent with
  `CancellationToken.None`. An error status is `Failed` (`ServiceUnavailable`); no answer, a timeout or an
  unreadable answer is thrown and becomes `Unknown`; a 404 is `AlreadyAbsent` only when a fresh read of the series'
  files no longer lists the file, and `Failed` (`InvalidResponse`) otherwise. The post-check reads files and episodes
  and counts planned files still listed and unplanned files of the season. A retry is a new attempt that plans only the
  files Sonarr still lists. `GetDeletionPreflightAsync` is read only and throws `SeasonDeletionPreflightException`
  with fixed text. `GetLatestAttemptsAsync` reads `IDeletionAuditHistory.GetLatestSeasonAttemptsAsync` (the latest
  entry per series and season); an Incomplete or Pending latest entry makes the row offer "Delete remaining files". A
  single-row season delete is the same in volume mode, where only the season preview (and so the bulk season action)
  is withheld. The session gate runs
  once per attempt (design 06 O4), so a session that ends while a season's steps run does not stop the rest of that
  season, which the admin confirmed while signed in. Never round-trip a partial Sonarr DTO through a PUT: the season's
  own monitored flag is not changed (design 06 O3).
- Bulk season deletion (design 06 PR 6a) is `SeasonBulkDeletion` (`Cleanarr.Application.Television`, static) and the
  season preview's "Delete season recommendations" on `/ranking/tv`. It has no deletion path of its own: each season is
  one `ISonarrSeasonManagementService.DeleteSeasonAsync` attempt with `DeletionTrigger.Bulk`, so it gets the full
  revalidation, the target lock, its own session gate check and the step audit; the season service and the revalidators
  are unchanged. The page reloads the overview first (the page session's deleted series and the D17 exclusions left
  out), and `SelectTargets` refuses with nothing sent in volume mode or unless the reloaded season preview is available,
  then takes its seasons ranked 1 through the chosen rank. The page runs the read-only preflight for every target, one
  at a time, and sends nothing if any fails, if any read another Sonarr ID, season or series TVDb ID than its reloaded
  target (`PreflightsMatchTargets`; a TV run can complete between the reload and a preflight, and the requests carry the
  preflight's identity while the dialog labels from the reload), or if they read different Sonarr settings
  (`SettingsAgree`). `SeasonBulkDeleteDialog` names each reloaded target with its current files and bytes and takes one
  required monitoring choice for all of them; `CreateRequests` builds each request from that season's own preflight
  (`ConfirmedFileIds` and the expected settings), as the single-row dialog does. `RunAsync` sends the attempts one at a
  time with `CancellationToken.None`, checks the page token only between attempts (where the page also shows progress),
  and applies the stop rule of design 06 section 11.8 in `StopsBulk`: it stops after an attempt that is Incomplete,
  Pending, Failed with a file DELETE sent (`FileDeleteSent`: a file step counted as deleted, unknown or failed, which is
  exactly when the entry's `DeleteRequestSent` is set), or whose outcome was not recorded. Deleted, Refused, Failed with
  only the unmonitor step sent, and every thrown attempt (all of which stop before the write-ahead: refused, busy,
  identity changed, audit unavailable, a source failure) go on. The rest are reported as not attempted. The page lists
  each season's result in the season preview panel, removes nothing locally and reloads, so D17 marks every changed
  series.
- `DeletionAuditor` calls `IDeletionSessionGate` after revalidation and before the pending audit write, inside the same
  try, because a bulk delete is one event handler that the circuit guard never sees again. A refusal is audited as
  Refused with `DeleteRequestSent=false`, per item. Never call the gate inside the DELETE try: the pending row already
  says the DELETE was sent, and nothing clears that. `Cleanarr.Application` has no default implementation, so a host
  without one fails at dependency resolution. Accepted residual risk: a session that ends while the pending write waits
  for SQLite does not stop that one DELETE, which the admin confirmed while signed in; the next bulk item is refused.
- The Seerr clear (design 09 section 9) is an audited follow-up step owned by
  `DeletionAuditor`. A movie or whole-series attempt may carry a `SeerrClearFollowUp` (`ExecuteAsync` overload, or
  `ExecuteAutomatedAsync`'s optional parameter; `ExecuteStepsAsync` has no slot, so a season never clears). It runs
  only when the attempt's `Deleted` write succeeded (`TryCompleteAsync` reports it), Seerr is configured, and the
  policy revalidation loaded has `ClearSeerrRecordAfterDeletion` on: the revalidators copy the flag, the run start
  (`RankingStartedUtc`) and, for a series, the identity catalog (`SeriesCatalog`) onto `DeletionAuditContext`. Inside
  the target lock: a Planned row (`AddFollowUpAsync`), read-only resolution (`SeerrClearResolver`: `auth/me` must show
  `ADMIN` or `MANAGE_REQUESTS`, then the full request history, matched through `MediaRequestIndex.RequestsForMovie`
  or `RequestsForSeries`, every state counted; skips are NothingToClear, Ambiguous, RequestedSinceRanking at or after
  the earlier of the run start and the attempt minus 10 minutes, and Shared4k), Planned to Sent with the media ID, one
  DELETE with no token, then Sent to its result (section 9.4). Resolution gets the pre-gate token (the caller's, or the
  lease's stop token). A failed write stops where it is: Planned means not sent, Sent means unknown. The step never
  throws, logs only the audit ID and exception type names, and never changes the entry's outcome,
  `DeleteRequestSent`, the X4 unresolved set, `HasDeletedIdentityAsync`, D17, or what `ExecuteAutomatedAsync`
  returns, so a skipped, failed or unknown clear never stops, latches or counts against an automation run. There is no
  retry. Rows live in `DeletionAuditFollowUps` (primary key audit ID and kind, so one Seerr DELETE per attempt), with
  integer codes fixed by `DeletionFollowUpCodes` (none 0; an unreadable state, or a Skipped row with an unreadable
  reason, reads as Unknown) and Seerr's media ID: never a title, requester, request ID, URL or exception text. Each
  transition is one conditional write (`MarkFollowUpSentAsync`, `CompleteFollowUpAsync`, whose legal pairs
  `SeerrClearResult.IsValidFrom` states). `DeletionAuditEntry.SeerrClear` is the read model for `/deletions`, whose
  "Seerr record" line comes from `SeerrClearDisplay` (a row left Planned reads "Not sent", one left Sent "Unknown:
  check Seerr"). `SeerrClearFollowUp.For(ISeerrClient)` is the production step, and the only application code that
  calls `DeleteMediaRecordAsync`: `RadarrMovieManagementService` and `SonarrSeriesManagementService` pass it to
  `ExecuteAutomatedAsync` for every automated attempt, and to `ExecuteAsync` only when the caller passes
  `seerrClearConfirmed` (the confirmation the admin accepted said the record will be cleared), built per attempt
  because it reads `ISeerrClient.IsConfigured` when built; the auditor's conditions decide whether it runs. Never hand it to a season
  attempt or write a second send delegate. The movie and TV delete confirmations add one sentence while the library's
  flag is on and Seerr is configured (or the policy cannot be read), and pass that same answer as
  `seerrClearConfirmed` to every deletion the confirmation covers, so a flag turned on while a confirmation is open
  never clears unannounced; `SeasonDeleteDialog` is unchanged.
- While a library's request rule is on, its revalidator reads Seerr request history live for the request window
  (`since = now - window`), never carried forward from the snapshot, and before the final Radarr or Sonarr read, so a
  request made after the ranking refuses the deletion. Any Seerr failure, including an unconfigured Seerr, refuses it.
  With the rule off, Seerr is never called at deletion.
- Execution-time revalidation lives in `MovieDeletionRevalidator` and `SeriesDeletionRevalidator` (internal, behind
  `IMovieDeletionRevalidator` and `ISeriesDeletionRevalidator`); the management services only delegate to them. New
  revalidation checks go in the revalidators, not the services, and any new deletion path calls the same revalidator
  rather than a copy.
- `DeletionTargetLocks` is the only deletion lock: a singleton keyed by library and Radarr movie or Sonarr series ID. A
  season attempt shares its series' key, so it and a whole-series attempt of that series contend.
  `DeletionAuditor` takes it before revalidation and holds it until the attempt's final audit write (and, after a
  recorded movie or series deletion, until its Seerr clear step ends), for every trigger,
  so attempts on one target run one at a time and the later one revalidates against what the earlier one left.
  Attempts on different targets never wait for each other. A wait over 30 seconds throws
  `DeletionTargetBusyException`, a `DeletionRefusedException`, audited as Refused with `DeleteRequestSent=false` and
  no source call. It is not a veto, although it derives from `DeletionRefusedException`; anything that counts vetoes
  must check for it first. An uncontended lock is taken without checking the caller's token; a contended one queues.
- `ILiveDeletionAttempts` holds the audit IDs of attempts still running in this process. The auditor registers an
  attempt inside the lock just before the pending write (or a season attempt's write-ahead, for all of its steps) and
  removes it after the final audit write (after the Seerr clear step, when one runs; the entry is already Deleted
  then), so a pending entry
  that is not live belongs to an attempt that ended without recording its outcome. Only `DeletionReviewService` reads
  it.
- Unresolved attempts (design 08 X4): a Pending entry not held by a live attempt (whatever its age, with no threshold),
  any Incomplete entry, or a Failed entry with `DeleteRequestSent=true`, with no review. A Failed or Refused season entry
  with `DeleteRequestSent=false` is resolved even when its unmonitor step was sent. `DeletionAttemptResolution.MayNeedReview`
  states the outcome rule and `DeletionAuditRepository` repeats it in SQL; keep them in step. `DeletionAttemptResolution.KindsFor`
  maps a library to media kinds (TV is `Series` and `Season`), and the D17 exclusion reads with it too. `IDeletionAuditStore.GetUnresolvedSentAttemptsAsync`
  returns raw rows with no limit; every reader goes through `IDeletionReviewService`, which drops live Pending entries
  using a live-set snapshot taken after the query. The `/deletions` Needs review section and the layout banner use only
  that service, and the banner reads only the database, never Radarr or Sonarr.
- A review (`DeletionAuditReviews`: `ConfirmedDeleted`, `ConfirmedPartial`, `ConfirmedNotDeleted`) is insert only, one
  per audit entry by primary key, with no free-text column. It never changes the audit row and never retries anything.
  `AddReviewAsync` checks and inserts in one transaction and refuses an entry that needs no review or already has one;
  the service also refuses a live attempt. Review hints read each manager's catalog once, only when the section is not
  empty, and any failure is "could not check"; a season entry's hint reads its series record. `HasDeletedIdentityAsync`
  (anti-churn, for automation) counts a Deleted outcome or a `ConfirmedDeleted` review on an entry of the asked media
  kind, so a deleted season never counts as a deleted series.
- `DeletionTrigger.Automated` is the automation runner's. The public `DeletionAuditContext` constructor, so both
  public delete methods, and `DeletionAuditor.ExecuteAsync` and `ExecuteStepsAsync` refuse it with `ArgumentException`
  before the lock, any source call or any audit write. Only the internal context constructor sets `AutomationRunId` and
  `AutomationPolicyVersion`, which the audit stores (null on manual rows).
- Automated attempts use the internal `DeletionAuditor.ExecuteAutomatedAsync`, which runs the same core as
  `ExecuteAsync` (the target lock, revalidation, live registration, pending entry, DELETE, outcome) with an
  `AutomationRunLease` where the manual path calls `IDeletionSessionGate`. The lease's stop token bounds only the lock
  wait, revalidation and the gate slot; the pending write, the DELETE and the outcome use `CancellationToken.None` (an
  in-flight DELETE is never cancelled), and a DELETE failure is categorized against that token, so a timeout during a
  pause is `Timeout`. It never throws for a stopped attempt: it returns an `AutomatedAttemptResult` whose
  `DeleteRequestSent` is true once the DELETE delegate ran. It refuses a context of another run or policy version, a
  manual trigger, or a `Season` kind. Only the management services' internal `DeleteMovieAutomatedAsync` and
  `DeleteSeriesAutomatedAsync` call it, with the same revalidator as their public methods, and only the internal
  `IAutomationExecutor`s (`MovieAutomationExecutor`, `TvAutomationExecutor`) call those; the management services are
  registered as their concrete types for them. The lease is never registered in DI and never implements
  `IDeletionSessionGate`; only the runner constructs it (internal constructor).
- Automation persistence (design 08 PR 2): `Cleanarr.Domain.Automation` holds `AutomationMode`,
  `AutomationLimits`, `AutomationPlanner` (a strict prefix of the preview, never skipping ahead) and
  `AutomationStopRules`. `Cleanarr.Application.Automation` holds the stores: separate insert-only
  `MovieAutomationPolicies` and `TvAutomationPolicies` (a missing row reads as the default Off version), the append-only
  `AutomationControlEvents` kill switch, and `AutomationRuns` with items, item reasons and `AutomationRunReviews`. A run
  row changes only from Running to a final status, once, by conditional UPDATE, or in the startup Interrupted sweep.
  A non-Off policy needs a target, a byte limit (which has no default) and an approved ranking policy version; whether
  Execute may be chosen is the settings service's check.
- Automation runs (design 08 PRs 3 and 4): `AutomationRunner` (internal, scoped) runs as Execute only for a scheduled
  run of a library whose policy is Execute; every other run, a manual one included, is a dry-run. It never references
  `DeletionAuditor`, a management service or `DeletionTargetLocks`: it reaches a delete only through its
  `IAutomationExecutor`s, which a dry-run never calls (the dry-run tests run with executors that throw). In a dry-run
  each planned item goes through the shared `IMovieDeletionRevalidator` or
  `ISeriesDeletionRevalidator` (registered in DI for it; the management services still build their own from the same
  dependencies) with a throwaway automated `DeletionAuditContext` that is never saved, so a dry-run writes no audit row
  and never delays a manual delete. It reads each library through an internal `IAutomationLibrarySource`
  (`MovieAutomationSource`, `TvAutomationSource`), so movies and TV never share a policy, run, preview or measurement.
  The steps follow design 08 section 8.2: a scheduled run of an Off library or one still in its persisted cool-down
  (`GetLastStartAsync`, which counts manual dry-runs too; a last start in the future still cools down) records
  nothing; volume mode skips (`VolumeModeConfigured`, before any measurement), then the kill switch, then a clean
  ranking (scheduled: the latest run started in this scheduler cycle, is Completed and has zero `Blocking` failures;
  manual: the latest completed run has zero `Blocking` failures and is within `DataFreshnessThreshold`); a ranking
  policy the automation policy was not approved against is a warning on a dry-run, not a skip. The single-path
  measurement and the preview's own measurement must both be present, not future-dated, fresh and no fuller than
  total, and within 1 GiB of each other; the planner then uses the higher free value. Previously deleted identities
  are removed (anti-churn), and the plan is a strict prefix of the preview. Before each item `CheckDryRunItemAsync`
  rechecks host shutdown, the persisted pause, the automation policy version and the ranking policy version and
  latest completed ranking run pins; a read that fails makes the run `Failed`, never a pass. Every skip and run is
  recorded with fixed text only; a dry-run stores its projected free bytes as `EndFreeBytes`. Logs and metrics
  (`cleanarr.automation.*`) carry run IDs, libraries, modes, reasons and exception type names, never titles.
- Execute runs (design 08 PR 4) add, before the cool-down: the master switch (`MasterSwitchOff`), an unacknowledged
  blocking execute run (`LatchedStop`) and any unresolved deletion attempt of the library through
  `IDeletionReviewService` (`UnresolvedAttempt`); the cool-down is per effective mode, and an automation policy not
  approved against the current ranking policy skips (`RankingPolicyNotApproved`). The run creates one
  `AutomationRunLease`, pinned to its automation policy version, ranking run, ranking policy version and limits.
  `CheckItemAsync` (before revalidation, no audit row) and `EnsureActiveAsync` (the gate slot, a refusal is audited
  Refused with `DeleteRequestSent=false`) run the same checks with fresh reads and no token: host shutdown, the pause,
  the policy version and Execute mode, the master switch, the ranking pins, the stop token, unresolved attempts, the
  item's identity deleted before (item scope, which neither adds to nor resets the refusal count) and the item and
  byte limits. A check that cannot read its data is a run-scope refusal with no stop reason, which fails the run. Each
  attempt is classified on `DeleteRequestSent` first: sent with an error is `DeleteFailed`, whatever the error and
  even during a stop; then `DeletionAuditUnavailableException` is `AuditUnavailable`, `DeletionTargetBusyException`
  (before its base type) is `Busy` and continues uncounted, a refusal continues and counts unless the lease refused (run
  scope stops with its reason), an identity change counts, a cancelled stop token stops with the persisted cause, and
  anything else is `RevalidationFailed` (nothing sent, no latch). Three counted refusals in a row stop the run. The library's
  single-path provider is read just before each attempt (a failed reading stops with `MeasurementUnavailable` and
  nothing sent; a reading at the target stops with `TargetReached`), and after a deletion at 0, 20 and 60 seconds from
  the DELETE's completion (the runner's `Delay`, which tests replace) until the gain over that reading reaches half the
  expected bytes; `AutomationStopRules.AfterDeletion` gives `TargetReached`, a failed reading `MeasurementUnavailable`,
  and no gain `SpaceNotReclaimed`. Only host shutdown cuts a settle wait short, and then the space counts as not
  reclaimed. An attempt the executor returned is recorded with its real outcome even if a later write fails, and the
  run's final write is separate, so a failed one leaves the run Running (and latched) with its items intact. `SpaceNotReclaimed`,
  `DeleteFailed` and `AuditUnavailable` latch, and so does an execute run left Interrupted, Failed or Running, until
  `IAutomationSettingsService.AcknowledgeRunAsync`; readers outside the scheduler lock drop the run in progress. An
  execute run stores a final measurement in `EndFreeBytes`.
- `IAutomationMasterSwitch` has no default implementation. The host registers `ConfiguredAutomationMasterSwitch`
  (`CleanarrAutomationConfiguration.AddCleanarrAutomation`, before `Build()`), and `RankingScheduler` takes it, so a
  host without one fails when the scheduler is resolved at startup. The E2E host registers its own from
  `E2EHostOptions.AllowAutomationExecution`. `RankingScheduler.RunScheduledCycleForTestsAsync` (internal, visible to
  the E2E and E2E host test projects) runs one scheduled cycle for tests; no page reaches it, and there is no "execute
  now".
- `RankingScheduler` also implements `IAutomationScheduler`. A scheduled cycle ranks movies, runs movie automation,
  ranks TV, then runs TV automation, inside its one lock, each in its own scope and try; a library whose ranking threw
  gets no automation that cycle. Manual rankings never run automation. `TriggerAutomationDryRunAsync` waits for the
  lock like a manual ranking; the caller's token bounds only that wait, and the run stops on the scheduler's own
  shutdown token, a pause or a policy save. The startup sweep (`MarkInterruptedAsync`) runs once, before any
  automation run of the process, whichever path asks first; a failed sweep is logged and leaves rows Running, which
  still count toward the cool-down.
- `IAutomationRunControl` (singleton) holds the run in progress. `IAutomationSettingsService` saves a policy (Off only
  in volume mode, with `AutomationText.VolumeModeReason`; target no larger than the ranking buffer; Execute only with
  the master switch on and an acknowledged dry-run of that library from the last 7 days that evaluated every planned item
  (it ended at its projected target, its plan's end or a limit) under the current ranking policy version, with the same
  item limit, byte limit and target, design 08 O3), approves it against the current ranking policy version, then calls
  `RequestStop` for that library. `AcknowledgeRunAsync` acknowledges such a dry-run or a latched execute run, never the
  run in progress. Pausing
  writes the kill-switch event first and then stops any run. `IAutomationQueryService` serves the pages and only reads
  the database and in-process state.
- Notifications (design 10): `NotificationDispatcher` (a singleton `BackgroundService`, registered by
  `AddCleanarrNotificationDispatcher` only when a channel is configured) ticks every 60 seconds and only observes
  persisted rows: finished scheduled runs (`NotificationEvents.ClassifyRun`; manual dry runs and skipped runs give
  nothing), kill-switch events and the unresolved-attempt set, announced on its second consecutive sighting. Nothing on
  the deletion path references notifications (N1); `NotificationIndependenceTests` checks `AutomationRunner`,
  `DeletionAuditor`, the management services and the revalidators by reflection, and that a failing send changes no
  run, audit row or latch. It skips a tick while `IAutomationRunControl.ActiveRunId` is set, writes one short statement
  at a time and never holds a transaction across a send (N9). Delivery is at most once per (channel, event key) (N7):
  the event row and a Pending `NotificationSends` row are written before the send, and only `Unreachable` and `Tls`
  failures (nothing sent) are retried, up to 3 attempts a minute apart, within 24 hours; any HTTP answer and any
  timeout are final. A failure is recorded only in `NotificationSends` with a fixed `NotificationFailureCategory`
  (N8), never as a source failure, audit row, run status or latch. Each channel sends at most 12 an hour, test sends
  included, and holds the rest for one digest; an event first seen more than 24 hours after it happened is Expired.
  Disabled events get no row, so turning one on later announces the last 24 hours. Latched execute runs are sent
  whatever their switch says. Records are kept 90 days. Messages are built only from `NotificationMessage`'s closed
  field list and `NotificationText`'s fixed strings (N6): counts, bytes, run IDs, enum text, UTC times and a link,
  plus at most 10 titles of 100 characters only while both `Notifications:AllowTitles` and the settings switch allow
  them. `NotificationDelivery.SendAndRecordAsync` is the one send path, shared by the dispatcher and
  `INotificationSettingsService.SendTestAsync`, which refuses during a run, within 30 seconds of the channel's last test
  (read from the store) and at the hourly limit, and records a `test:` event and send like any other. The singleton
  `NotificationSendGate` serializes each dispatcher tick and each test send, so the two never read the same hourly count;
  a test waits up to 15 seconds for a tick that is sending, then reports Busy. `NotificationSettings` is insert-only and versioned (version 0 is the
  defaults); `SaveAsync` refuses while no channel is configured and keeps an unconfigured channel's switch and, without
  `AllowTitles`, the titles switch unchanged. `GetRunDeliveryFailuresAsync` feeds the `/automation` line from each
  channel's latest run-kind send. That line and the history promise a retry only through `NotificationLimits.IsRetryPending`,
  which also needs the channel configured and switched on in the saved settings, as the dispatcher's retry step does.

Do not bypass these project boundaries by passing integration DTOs into domain logic, querying EF Core directly from
components, or moving policy decisions into Razor pages.

## Technology and build settings

- .NET 11 (`global.json`)
- C# 14
- ASP.NET Core with Blazor Interactive Server
- MudBlazor 9
- Entity Framework Core with SQLite
- Nullable reference types and implicit usings enabled
- Warnings treated as errors

Use the SDK selected by `global.json`. Do not lower compiler strictness, broadly suppress warnings, or disable nullable
analysis to work around an issue. Follow `.editorconfig`.

## Commands

Run commands from the repository root:

```powershell
dotnet restore
dotnet build Cleanarr.slnx
dotnet test Cleanarr.slnx
dotnet run --project src\Cleanarr\Cleanarr.csproj
```

Run a focused suite with its project:

```powershell
dotnet test tests\Cleanarr.Domain.Tests\Cleanarr.Domain.Tests.csproj
dotnet test tests\Cleanarr.Application.Tests\Cleanarr.Application.Tests.csproj
dotnet test tests\Cleanarr.Persistence.Tests\Cleanarr.Persistence.Tests.csproj
dotnet test tests\Cleanarr.Integrations.Tests\Cleanarr.Integrations.Tests.csproj
dotnet test tests\Cleanarr.E2EHost.Tests\Cleanarr.E2EHost.Tests.csproj
```

There is no separate repository lint command. Compiler analyzers and warnings-as-errors are enforced by the build.

## Atom build automation

[Atom](https://invex-games.github.io/atom/README.html) defines build logic in `_atom\IBuild.cs` and Playwright helpers in
`_atom\IPlaywrightHelper.cs`. Use the optional global tool:

```powershell
dotnet tool install --global Invex.Atom.Tool
atom <Target>
```

The equivalent direct form is:

```powershell
dotnet run --project _atom\_atom.csproj -- <Target>
```

Repository-defined targets are:

| Target | Purpose |
|---|---|
| `Build` | Publish and stage the web application |
| `BuildDocker` | Package the web application as a Docker-loadable image archive through `PublishContainer` |
| `TestDockerImage` | Load the `BuildDocker` archive and smoke-test the image: metadata and content, refusal of each startup-validation fault, a synthetic sign-in, the `deploy/compose/` sample's resolved configuration and a sign-in through it, and graceful stops. Needs a Linux x64 Docker engine with Compose 2.24 or later |
| `Test` | Install Chromium, then run and stage all six test projects |
| `UiTestHeadless` | Build the E2E project, install Chromium, and run browser tests headlessly |
| `UiTest` | Build the E2E project, install Chromium, and run browser tests headed (under `xvfb-run` on Linux when no display is set) |
| `PushToRelease` | Upload staged application and test artifacts to a GitHub release |
| `BuildDocs`, `ServeDocs`, `PublishDocs` | Build, serve, or publish DocFX documentation. There is no `docfx.json` yet, so they fail, and no workflow runs them |

Targets are asynchronous C# definitions. Use `DependsOn` for ordering, artifact declarations for inputs/outputs, and pass
the provided `CancellationToken`. Declare ordinary inputs with `ParamDefinition`, secrets with `SecretDefinition`, and
requirements with `RequiresParam`/`UsesParam`. Never print secret values.

`IWorkflowBuildDefinition.Workflows` is the source for Atom-generated GitHub workflows. Run `atom gen` after changing it;
do not hand-edit generated workflow output. Release and documentation publishing require a GitHub token and must not be
run casually.

## Browser E2E workflow

Run browser tests whenever a change touches Razor components, routes/layouts, MudBlazor theming, static UI assets, or CSS.
`Cleanarr.E2E.Tests` uses Chromium against `Cleanarr.E2EHost`; scenarios use synthetic integrations and a temporary SQLite
database, never live Radarr, Sonarr, Plex, Tautulli, or TMDb services.

Atom installs the pinned Chromium revision automatically. There is no separate `InstallPlaywright` target and no
`scripts\test-ui.ps1` or `scripts\inspect-ui.ps1` workflow.

```powershell
# Full suite
atom UiTestHeadless

# Headless scenario
atom UiTestHeadless --pw-scenario Populated

# Headed scenario
atom UiTest --pw-scenario Populated --pw-slow-mo-milliseconds 250
atom UiTest --pw-scenario Empty --pw-inspector true
```

`--pw-scenario` accepts `Populated`, `Empty`, `ProtectedIncomplete`, `IntegrationErrors`, `Loading`, `Isolated`,
`Automation`, `MultiVolume`, or `All`.
Both targets accept `--pw-configuration`; only `UiTest` consumes `--pw-slow-mo-milliseconds` and `--pw-inspector`. The
Atom wrapper currently filters by scenario, not an arbitrary xUnit test expression.

Review the generated screenshot, HTML, trace, console/page/request logs, and manifest under
`artifacts\playwright\<scenario>\<test>_<route>_<viewport>\`. These artifacts are gitignored, must never be committed, and
are diagnostic captures rather than screenshot baselines. The harness sanitizes secrets, authorization headers, and
cookies and removes its browser and temporary databases after runs.

Before and after each run, `UiTest` and `UiTestHeadless` stop any Playwright driver still running from this checkout's
`tests\Cleanarr.E2E.Tests\bin\` folder, with its whole process tree, which holds the Chromium processes, and log each one
as a warning. Drivers from other checkouts or git worktrees are left alone, so several worktrees can run the suite at
once. Chromium runs from the machine-wide `ms-playwright` cache, so a browser whose driver has already exited cannot be
traced to a checkout and is not stopped. The start time is not checked, so a crashed earlier run's driver is stopped
too, and two runs at once in the same checkout would stop each other.

On Windows, Chromium intermittently gets `net::ERR_NO_BUFFER_SPACE` loading a page, an asset or the Blazor WebSocket,
about once per 1,500 tests. It happens headed and headless, on CI and locally. A Chromium NetLog of one local failure
showed a single `connect()` to the loopback host failing with Winsock error 10055 while Chromium held two sockets; the
next attempt 1 ms later, and every one after it, succeeded. A snapshot from the same kind of failure showed free ports
and memory. So it is not exhaustion, and a plain .NET loop of 73,000 loopback connects did not reproduce it. The cause is
unknown. When Chromium reports the error, `DiagnosticsRecorder` takes a `Socket pressure snapshot`, with TCP connection
counts by state, the dynamic port range, free memory and commit, and Chromium process and handle counts. It records
counts only, never addresses or machine details.

`NoBufferSpaceRetry` retries a session's first page load once when Chromium reports that error during it, and for no
other error. The first page load is the session's navigation plus a wait of up to five seconds for the load event, so
late fonts and stylesheets count. The failed attempt is finished like any session and discarded as a whole, because
one failed connect also causes errors that do not carry the code, such as Blazor's "Failed to start the transport" or
the unhandled-error banner. Its artifacts go to `<test>_no-buffer-space-attempt_<route>_<viewport>\` with `Result`
`retried` in its manifest, and the retry runs in a fresh browser context. Each retry is logged with the snapshot to
`no-buffer-space-retry.txt` in that folder, to `artifacts\playwright\no-buffer-space-retries.txt` and to standard
output, and `UiTest` and `UiTestHeadless` print that list as a warning when the run ends, so a retry that saved a
test still shows in the CI log. The retry gets no retry of its own, and a test that still fails names the discarded
attempt's folder. The test body is never retried, because it may change host state, so the error inside a test body,
in a sign-in that `AdminSession` caches, or in a test's own extra page still fails the test with the snapshot in its
failure message.

Browser sessions sign in through the real login form; there is no test-only way around authentication. `AdminSession`
caches each host's `StorageState`, so existing tests stay signed in without changes. Use `RunAnonymousAsync` for a session
with no cookie, and `GotoStaticAsync` for static pages such as `/login`, which never open a circuit. Tests that sign out or
revoke sessions use `IsolatedHostFixture`, because logout ends every session on that host, and they call
`ExpectStatusCode(401)` for the hub and disconnect requests that follow. Login attempts are rate limited per host, so
HTTP-level tests start a host per test. `E2EHostOptions.TrustedProxies` is the only configuration value a test can set;
with `127.0.0.1` it simulates a proxy on the same machine. `E2EHostOptions.AllowAutomationExecution` (off by default)
sets the host's pinned automation master switch, as `Automation:AllowExecution` does in production; it changes no
authentication or host setting. `E2EHostOptions.NotificationSink` (unset by default) configures the Telegram channel
with the sink's synthetic token and chat ID and registers the `RecordingNotificationSink` as the Telegram client and
the dispatcher, so tests drive `NotificationDispatcher.RunTickAsync` and nothing reaches Telegram. Host tests assert
the raw `Location` header. `E2EHostOptions.LoggerProvider` only
observes the host's logs, for privacy tests. The host clock is `ScenarioClock`, fixed at the scenario instant until a
test advances it; advance it before running movie ranking a second time, because movie runs are ordered by start time
alone and two runs at one instant tie.

## Configuration and security

The application binds `Radarr`, `Sonarr`, `Plex`, `Tautulli`, and `Tmdb` typed options in `Program.cs`, and
`Seerr` only when `Seerr:BaseUrl` or `Seerr:ApiKey` is set; `Seerr:MaxUsers` (default 10,000, 1 to 1,000,000) caps the
Seerr user list read. Ranking scheduler
options come from `Ranking`; free-space measurement comes from `Storage:Path`; persistence uses
`ConnectionStrings:Cleanarr`. `CleanarrDataProtectionConfiguration` persists the Data Protection key ring, which
protects the session and antiforgery cookies, in `DataProtection:KeysPath`, by default `data-protection-keys` next to
the database file, under the fixed application name `Cleanarr`, encrypted with DPAPI on Windows and unencrypted
elsewhere. `EnsureCleanarrDataProtectionKeys` creates the directory, sets its permission bits to 700 outside Windows, keeping any setgid, setuid or sticky bit (refusing one it cannot
change), and proves it writable with a flushed one-byte probe after the other startup checks and before migrations, so a refused configuration writes nothing to the data
directory. The session generation in `AdminSessions` is still per process, so a restart still signs the admin out.
`Automation:AllowExecution` is the automation master switch: read once before
`Build()`, pinned (a reload cannot change it), off when unset or blank, and startup fails, naming the key, for anything
but `true` or `false`. There is no bypass in any environment, and `appsettings.json` has no `Automation` section.
TV uses `Storage:TvPath` independently, with no movie-path fallback. An unset path withholds TV recommendations.
Volume mode uses `Storage:Volumes:<name>:Path`, `Storage:PathMappings:<n>` (`Source`, `RemotePath`, `Volume`), and
`Storage:MeasurementTimeout` instead. Startup fails, naming the key and never the value, when legacy and volume keys are
combined, a volume name or path is invalid or duplicated, a mapping has an unknown source, a relative or dot-segment
remote path, an unknown volume, or a duplicate prefix, there are more than 16 volumes or 64 mappings, the timeout is
not above zero and at most 5 minutes, or volume mode has an unrecognised `Storage` key (legacy mode only logs a
warning). Mappings with no volumes are refused in either mode. A missing or unmounted volume path never stops startup.
The admin login comes from `Auth:Username` and `Auth:PasswordHash`, with optional `Auth:RequireSecureCookie`, and host
filtering from `AllowedHosts`. A TLS reverse proxy is trusted through `ReverseProxy:TrustedProxies`.
Notifications read `Notifications:Telegram:BotToken` and `ChatId`, `Notifications:Webhook:Url` and
`AuthorizationHeader`, `Notifications:Timeout` (1 to 20 seconds, 10 by default), `Notifications:LinkBaseUrl` (its host
must be in `AllowedHosts`) and `Notifications:AllowTitles` (`true` or `false`), validated and pinned once by
`CleanarrNotificationConfiguration.AddCleanarrNotifications` before `Build()`. Any key of a channel configures it, and
then startup fails, naming the key and never the value, unless every key is valid: a numeric chat ID, a token that is
not a Shoutrrr or `api.telegram.org` URL, an absolute `http` or `https` webhook URL with no user info or fragment.
Plain `http` is allowed and logs a startup warning. The token, chat ID, webhook URL and header never appear in a log,
exception, trace, record or page; the settings tab shows only "Configured" or "Not configured".

- Keep local credentials in user secrets, environment variables, or an appropriate deployment configuration provider.
  `src/Cleanarr` has a `UserSecretsId`, so `dotnet user-secrets` works for the web project.
- `appsettings.Development.json` can hold real local credentials. `Cleanarr.csproj` excludes it from publish and container
  output, deletes stale copies from the publish directory, and fails any publish whose file list includes it. Do not
  weaken those targets.
- Never commit API keys, tokens, authorization headers, real media paths, titles, or user activity.
- Startup fails closed. `CleanarrAuthConfiguration.Validate` throws before `Build()` unless `Auth:Username`, a structurally
  valid `Auth:PasswordHash`, and a restrictive `AllowedHosts` are set, so `dotnet run` fails until secrets are set.
  `appsettings.json` supplies a loopback `AllowedHosts`, so only an unsafe override stops startup; an unlisted host gets a
  `400`. `*`, `[::]`, and `0.0.0.0` are refused because any one disables host filtering for the whole list.
  `AddCleanarrAuthentication` pins the validated list into `HostFilteringOptions`, so a configuration reload cannot reopen
  the filter and a change needs a restart. There is no bypass in any environment; do not add one.
- `hash-password` and `Validate` enforce the same length limits as login, through shared constants, so no accepted
  configuration can be impossible to sign in with.
- Only a PBKDF2 hash is stored, generated by the `hash-password` command before any configuration loads. The owner runs
  that command. Agents must not run it or anything else that starts `src/Cleanarr`, which would load live keys; tests call
  `AdminPasswordHashCommand.Run(...)` directly. The one exception is `atom TestDockerImage`, which agents may run
  locally: it starts the built image with generated synthetic configuration only, passed through env files and never
  printed, and the image contains no development settings or user secrets.
- The admin login does not make the application safe for an untrusted network. Do not expose it to the internet, and do
  not imply otherwise: plain HTTP sends the password and session cookie in clear.
- Only `X-Forwarded-Proto` is ever read, and only from the addresses and ranges in `ReverseProxy:TrustedProxies`; unset
  or blank trusts no proxy. `CleanarrReverseProxyConfiguration.Validate` refuses catch-alls, IPv4 ranges wider than `/8`
  and IPv6 ranges wider than `/48`, ranges with host bits set, scope IDs, multicast and broadcast, IPv4-mapped or
  IPv4-compatible IPv6 entries, host names, and the array form. It also refuses `ForwardedHeaders_Enabled` in any form
  (`ASPNETCORE_FORWARDEDHEADERS_ENABLED`, `DOTNET_FORWARDEDHEADERS_ENABLED`), which would trust `X-Forwarded-For` from
  every client. A `PostConfigure` pins `ForwardedHeadersOptions` to the validated list, and
  `EnsureCleanarrForwardedHeaders` re-checks the built options after `Build()`. A change needs a restart. Never enable
  `XForwardedFor`, `XForwardedHost`, or `XForwardedPrefix`: login throttling stays keyed on the connection address, so
  behind a proxy all clients share one bucket, and `Host` stays under host filtering and the origin guard. The
  antiforgery cookie follows the session cookie's `Secure` policy. Keep redirects relative. `NavigationManager.NavigateTo` during static rendering redirects to an
  absolute URI, so a signed-in `GET /login` is redirected by `SignedInLoginRedirectMiddleware` instead.
  `AuthenticationHostTests.Location()` fails on any redirect that is not path-relative.
- The Atom `BuildDocker` target uses the .NET SDK `PublishContainer` target to package the web application into a
  container image. `TestDockerImage` runs after it in the Validate and Build workflows and tests the uploaded archive, so
  a later target that publishes the image must consume that artifact and depend on `TestDockerImage`.
- `deploy/compose/` is the sample Compose deployment. Keep its invariants: it publishes on loopback by default; media
  mounts are read-only with `create_host_path: false`; configuration enters only through `cleanarr.env` and the
  sample's `environment:` block, never baked into the image; the templates hold placeholders only and no `AllowedHosts`
  wildcard; there is no healthcheck that needs an anonymous endpoint or a loopback `AllowedHosts` entry. The optional
  `compose.proxy.yaml` override adds a Caddy TLS proxy at a fixed address on a fixed subnet, stops publishing Cleanarr's
  own port, and publishes the proxy on `CLEANARR_BIND_ADDRESS`. Only the compose files and the `*.example` templates are
  tracked; `.gitignore` covers filled-in copies (`.env`, `cleanarr.env`, `Caddyfile`, `data/`). `TestDockerImage`
  validates the sample and signs in through it, and resolves the proxy override without starting it, so it must pass
  for any change to the image, the sample, startup validation, or the host filter.
  `ComposeSampleTests` fails if `cleanarr.env.example` lists a key nothing reads.

## Engineering guidelines

- Register services through dependency injection; avoid service location and global mutable state.
- Use typed options and typed `HttpClient` clients for external services.
- Keep service API models at integration boundaries and map them to application-owned models.
- Use asynchronous APIs and accept `CancellationToken` for network, database, and long-running operations.
- Preserve nullable correctness and prefer explicit domain types over dictionaries, anonymous cross-layer payloads, or
  type assertions.
- Use `DateTimeOffset` and explicit UTC handling for release, added, watch, and persistence timestamps.
- Use MudBlazor components, layout primitives, and theme tokens. Keep providers in `MainLayout.razor`, DI registration in
  `Program.cs`, and static asset references in `App.razor`.
- Put shared colors, typography, and defaults in `MudTheme`; add custom CSS only when component parameters and utilities
  cannot express the requirement. Do not add new Bootstrap usage.
- The theme lives in `Components/Layout/CleanarrTheme.cs`. The static `/login` and `/Error` pages have no MudBlazor
  provider, so `wwwroot/app.css` repeats its colours as `--cleanarr-auth-*` variables, and the inline dark fallback in
  `App.razor` repeats the dark background, surface and text colours; change all three together. The browser theme test
  asserts the light and dark body and app bar colours.
- Fonts are bundled in `wwwroot/fonts` (Inter and Plus Jakarta Sans, latin subset, SIL OFL 1.1 with their licences) and
  declared in `app.css`; the application loads nothing from a CDN.
- Add or update tests for behavior changes. Integration tests must use simulated HTTP and browser tests must use
  `Cleanarr.E2EHost` fakes.

## Integration rules

- Treat Radarr, Sonarr, Plex, Tautulli, TMDb, and Seerr as independently unavailable. Preserve successful results and surface
  clear source-specific failures.
- Centralize authentication, base URL handling, API versioning, timeouts, rate-limit behavior, and error translation in
  each client.
- Keep each client independently reusable; it must not reference the web application or another integration project.
- Preserve reverse-proxy path prefixes by normalizing base URLs with a trailing slash and using relative API paths without
  a leading slash.
- Reject base URLs containing a query or fragment and reject line breaks in header values.
- No client follows redirects. Each registration sets `AllowAutoRedirect = false` on its primary handler
  (`UseSocketsHttpHandler`), because a followed redirect sends the credential (a header, or Tautulli's and TMDb's
  query-string key) to whatever address it names, and a 303 turns a DELETE into a GET that can answer 200. A 3xx is a
  failure: a read fails with an `HttpRequestException` carrying the status, never an empty or valid result, and the
  Radarr movie DELETE, every Sonarr write (`DeleteSeriesAsync`, `DeleteEpisodeFileAsync`,
  `SetEpisodesMonitoredAsync`) and the Seerr record DELETE (`DeleteMediaRecordAsync`) throw `InvalidDataException`,
  because the outcome is unknown: never success, `NotFound` or a plain error status. For a Radarr or Sonarr write,
  `DeletionAuditor` records that as Failed with `InvalidResponse` and `DeleteRequestSent=true` (a season step as
  Unknown), so it needs review. For the Seerr DELETE it records only the follow-up row, as `Unknown` with
  `InvalidResponse` (`SeerrClearResolver.CategorizeSendFailure`): the audit entry stays Deleted and the row never
  enters the X4 unresolved set. The writes also keep a final-request check,
  in case a handler that follows redirects is ever wired in. No message names the address or the `Location` header.
  `RedirectTests` runs every client through its real registration against a loopback server that redirects.
- Do not log API keys, access tokens, authorization headers, request URIs containing secrets, or sensitive activity data.
- Tautulli requires its API key in the query string. Keep default `HttpClient` logging disabled and ensure transport
  exceptions cannot expose the URI.
- `Cleanarr.Notifications` has two clients, `TelegramNotificationClient` (the fixed `https://api.telegram.org` host,
  with the bot token in the request path) and `WebhookNotificationClient` (a JSON `POST` to the configured URL with an
  optional `Authorization` header). Both return a `NotificationSendResult` with a fixed category and never throw the
  URI or response text. HTTP client spans to the Telegram host and the webhook host are suppressed, like Tautulli's,
  and default `HttpClient` logging stays off. Telegram counts as Sent only for a 2xx with `"ok": true`.
- Preserve source service and stable external identifiers when correlating media.
- Radarr and Sonarr use authenticated `api/v3/system/status` probes. Plex `identity` is public and confirms reachability,
  not credential validity.
- The Plex library reads (`GetShowSectionKeysAsync`, `FindEpisodesByGuidAsync`, `GetMovieSectionKeysAsync`,
  `FindMoviesByGuidAsync`, `GetShowGuidsAsync`) serve only the TV and movie watch fallbacks; `GetShowGuidsAsync`
  reads any library item, a movie included. `FindEpisodesByGuidAsync` and `FindMoviesByGuidAsync` refuse a section
  key that is not digits or a GUID not of the form `plex://episode/<letters and digits>` (`plex://movie/...` for
  movies) before sending, and ask for at most two items. Rating keys must be positive
  integers (a JSON number or a string of digits). A response missing its container, a section without a type, or a
  missing item list without an explicit `size` of 0, or a list whose length differs from `size`, fails rather than
  reading as no match. Failures, transport ones
  included, carry fixed text and the HTTP status, never the address or an inner exception. The
  Plex client's default `HttpClient` logging is off, because the queries carry watch-history GUIDs. The E2E Plex fake
  has no TV or movie sections.
- Keep status response models strict enough to reject missing required fields rather than accepting default JSON values.
- Season source data (design 06 PR 1): season ranking reads `SonarrSeries.SeriesType`, `SonarrEpisodeFile.SeasonNumber`,
  the Tautulli history fields `ParentMediaIndex` and `MediaIndex`, and `ITautulliClient.GetChildrenMetadataAsync`
  (only while season candidates are on). Season deletion reads `ISonarrClient.GetMediaManagementSettingsAsync` and
  `GetQueueForSeriesAsync`, and the recycle-bin warning reads the former too. The history field `ParentRatingKey` is
  read but not used yet. `SonarrClient` reduces Sonarr's recycle-bin path to
  `RecycleBinConfigured` straight away; the path never leaves the client, and `SonarrMediaManagementSettings` must
  never gain a string member (a test enforces it). `RadarrClient.GetMediaManagementSettingsAsync` does the same for
  Radarr (`RadarrMediaManagementSettings`, one `RecycleBinConfigured` flag, no string member, with the same test); it
  requires `autoUnmonitorPreviouslyDownloadedMovies` only to recognise the resource and fails with fixed text, so no
  message carries the address. The queue read asks for the whole queue (up to 10,000 items) in one response,
  because separate pages can skip an item, and fails if any record is missing, or on an item with no series ID. Released Sonarr reports one queue item per episode, with its episode and season; its development branch
  reports one item per download with neither, so a caller must treat a queued season number, or an item with neither
  value, as queued too. History season and episode indexes read a missing, empty, negative, or unparsable value as
  null. Children metadata skips at most one show entry with no rating key and no type (Plex's "All episodes") and
  rejects any other unverifiable child, including an empty list. The E2E Tautulli fake serves configured children
  metadata and the E2E Sonarr fake serves the settings and the queue; unit-test doubles throw `NotSupportedException`
  for the methods their tests do not use.
- Requester matching source data (design 09 PR 1): `ITautulliClient.GetUsersAsync` sends `cmd=get_users` through the
  usual envelope and binds only `user_id` and `keep_history` (`TautulliUserRecord`), both required, each a JSON number
  or a string of digits. It skips Tautulli's built-in "Local" user (`user_id` 0, added for unauthenticated sessions and
  no plex.tv account). It throws `InvalidDataException` on an empty list (Tautulli answers `[]` when its own database
  read fails) or one holding only the Local user, a negative or non-integer `user_id`, a `keep_history` other than 0
  or 1, or a repeated `user_id`, and returns `TautulliUser(PlexAccountId, KeepsHistory)`. `ISeerrClient.GetUsersAsync` is described under
  the Seerr rules below. Only `RequesterAccountSource` calls either user read, for the gatherers while a requester rule
  is on (design 09 PR 2). `SeerrUser` and `TautulliUser` print
  no ID from `ToString`, and `SeerrUserList` prints only its count. The E2E fakes serve configured lists, empty by
  default (`FakeSeerrClient.SetUsers`, `FakeTautulliClient.Users`, whose empty list throws as the real client does), and
  unit-test doubles throw `NotSupportedException`.
- Sonarr writes for season cleanup (design 06 PR 4): `ISonarrClient.DeleteEpisodeFileAsync` (`DELETE
  api/v3/episodefile/{id}`, 404 alone is `NotFound`) and `SetEpisodesMonitoredAsync` (`PUT api/v3/episode/monitor`,
  refusing an empty, repeated or non-positive ID list before sending, and rejecting a response that does not list
  exactly the requested episodes, each with the requested flag). Each sends exactly one request and never retries.
  Other failure statuses keep `HttpRequestException.StatusCode`; a transport failure or timeout has none, because
  Sonarr may have applied it, and a timeout carries an inner `TimeoutException`, which `DeletionAuditor` records as
  `Timeout`. A 3xx answer, or an answer to a followed redirect (the final request has another method or address), is
  an `InvalidDataException`, never `Deleted`, `NotFound` or a confirmation, as for every write (see the redirect rule
  above). In `src`, only the client, the E2E fake, the auditor and the season management service reference
  them (`SeasonWrites_AreReachableOnlyThroughTheSeasonService` enforces it). `FakeSonarrClient` records file deletes and monitoring
  changes (later reads reflect them), serves a configured queue and media-management settings, and injects faults:
  `FileDeleteFaults` (Fail, TimeOut or NotFound on the Nth file DELETE) and `MonitorException`.
- `/status` must continue checking Radarr, Sonarr, Plex, and Tautulli independently, and Seerr when it is configured;
  an unconfigured Seerr shows "Not configured" and is never called.
- Seerr is the only optional client. Its rules:
  - Never send `X-API-User`, which would make the key act as another Seerr user.
  - Check `auth/me` permissions (`ADMIN`, `MANAGE_REQUESTS`, or `REQUEST_VIEW`) before trusting request history,
    because without one Seerr silently returns only the key's own requests.
  - Always send `take`, because the server default page size is 10. Any change in the total while paging, a short page,
    unstable ordering, a conflicting duplicate, or more than `MaxRequests` fails the whole history.
  - `GetUsersAsync` reads `GET api/v1/user` only after `auth/me` shows `ADMIN` or `MANAGE_USERS`, because without
    either Seerr silently omits `plexId` from every user; otherwise it fails with fixed text asking for the Admin or
    Manage Users permission. It pages by ascending ID with `take`, `skip` and `sortDirection=asc` and the same
    `PageSize`, and any change in the total, a short page, an ID that does not strictly increase (so any repeat), or a
    total above `Seerr:MaxUsers`, or a list without the key's own `auth/me` user (an empty one included), fails the
    whole list with `InvalidDataException`. A user type Seerr adds later reads
    as `SeerrUserKind.Unknown`.
  - DTOs bind no user fields other than `id` and `displayName`, and an email-shaped display name is dropped. The one
    deliberate exception is `SeerrUserDto`, which binds `id`, `userType` and `plexId` only: `plexId` is a required
    property whose value may be null, so a missing property fails the read instead of looking unlinked. A
    non-positive `id` or `plexId` fails it too. `SeerrUser.PlexAccountId` and `SeerrServerStatus.CanReadUserPlexAccounts`
    (the `ADMIN` or `MANAGE_USERS` bit from `auth/me`, shown on `/status`), with their accessors, are the only members
    exempted from `PublicModels_HaveNoEmailTokenOrPlexUserMembers`. The missing-permission text is the public constant
    `SeerrMessages.CannotReadUserPlexAccounts`, which the gatherers recognise to choose their fixed failure text.
  - The requester's Seerr user ID is user activity data, and so is a Seerr user's Plex account ID. Never put either, a
    display name, or a title in a log, telemetry, or exception message.
  - `DeleteMediaRecordAsync` is the client's only write: exactly one `DELETE api/v1/media/{id}`, never with a path
    suffix (Seerr's `media/{id}/file` route deletes the media in Radarr or Sonarr and must never be called), and never
    retried, not even after a 429. 204 is `SeerrMediaRecordDeleteResult.Deleted` and any other 2xx `UnexpectedSuccess`;
    an error status keeps `HttpRequestException.StatusCode`; a transport failure or timeout has none, and a timeout
    carries an inner `TimeoutException` (reads now do too); a 3xx or an answer to another request is an
    `InvalidDataException`. `SeerrServerStatus.CanManageRequests` reports `ADMIN` or `MANAGE_REQUESTS`. Requests carry
    the media record's ID and 4K status (`MediaId`, `MediaStatus4k`, null when missing or unknown), read leniently.
    `FakeSeerrClient` records media DELETEs (`MediaDeletes`) and injects faults (`SetMediaDeleteFault`: 500, 403 or a
    timeout). `SeerrWriteReachabilityTests` fails if anything in `src` but `Cleanarr.Seerr`, the E2E fake and
    `SeerrClearFollowUp.cs` names the write, or if any source contains `media/{0}/file` or `/file"`.
- Account explicitly for pagination, partial responses, cancellation, and rate limits. Retry only idempotent operations.

## Scoring, eligibility, and protection rules

- Scoring must be deterministic for identical inputs, policy, and clock.
- Keep rules independently configurable and testable.
- Record every weighted contribution so the UI can explain the total.
- Missing, stale, unresolved, or ambiguous data must produce an explicit finding or failure; never treat it as favorable.
- Seerr request protection: every request except a declined one counts, including 4K and automatic requests, and an
  item is protected while its latest counted request is inside the window. Movies match TMDb movie IDs only; a series
  matches TMDb TV or TVDb IDs, and a request for any of its seasons protects the whole series. A TV request whose TVDb
  and TMDb TV IDs name different series is an identity conflict (`requests-identity-conflict`), and a series with no
  TMDb TV ID is unverifiable while a request has no TVDb ID. Both checks consider only requests inside the window, at
  ranking and at deletion alike. With the rule on, unavailable Seerr data protects every item and refuses deletions.
- Keep eligibility, protection, scoring, ranking, and storage selection as separate stages.
- Protection rules for movies, people/roles, production companies, Radarr tags, and manual entries are hard vetoes.
- A protection add, update or deactivation the admin started runs through `ProtectionRuleWrite` in both settings
  services: the caller's token never cancels it, only a 30-second timeout, so it completes after the page or circuit
  that started it closes. A failure is logged at Error (library, operation, rule kind and IDs, exception type: never a
  label or exception text) and rethrown, and a timeout surfaces as `TimeoutException`, not as a cancellation a page
  would swallow. Both protection repositories create their own context per call, so a write never depends on the
  circuit scope. The TV pages check their lifetime after the write instead of reading its token; every protection
  page shows any write failure.
- A TV Season rule (`TvProtectionKind.Season`, appended last to it and to `SeriesProtectionKind`, which `TvMapping`
  casts by ordinal) names the series TVDb ID and a Sonarr season number (`SeasonNumber`, required for Season rules
  only). It gives the series `series-has-protected-season`, which vetoes whole-series deletion through the shared
  revalidator and removes the series from the whole-series preview, and gives that season alone `protected-season`.
  The season preview excludes a season only for its own Season rule or a series-level rule; a Season rule for another
  season of the series does not. A Season rule with no season number, which validation never saves, protects every
  season of its series.
- Saving settings creates a new immutable policy version; do not mutate historical runs or snapshots.
- A Sonarr series is one candidate, including all locally stored episodes and specials. Deduplicate episode-file IDs
  before summing sizes; never rank individual episodes or count a multi-episode file more than once. Whole-series
  candidates are unchanged by season ranking.
- Season candidates (design 06 PR 2) are separate rows, evaluated only while the policy's `EnableSeasonCandidates` is
  on (off by default); with it off, no Tautulli children call is made and no season row is written. They are derived
  from the series input alone (`SeasonInventoryBuilder`), keyed by `SeasonKey` (series TVDb ID and Sonarr season
  number, with the Sonarr series ID), which is never a series identity or cache key. A season owns a file only when
  every episode referencing it is in that season and the file's Sonarr season number is that season or null; any other
  file of the season is shared, counts toward no season, and blocks every season it touches
  (`season-file-spans-seasons`). Owned season bytes plus the bytes of files no season owns always equal the series bytes. Specials are
  protected by default (`season-specials-protected`), and only `standard` and `daily` series have candidates.
- Seasons inherit series findings by exclusion (README X2): `SeasonEvaluator` evaluates against the series' finished
  `SeriesEvaluation` and copies every eligibility finding, and every protection finding prefixed `series-`, except the
  raw codes in `SeasonInheritance` (`storage-unknown`, `airing-unknown`, `airing-future`, `addition-unknown`, each
  replaced by a `season-` finding, and `series-has-protected-season`, replaced by the season's own exact Season-rule
  match, `protected-season`). A new series finding reaches seasons with no change; add one to the exclusion lists only deliberately, with
  its season replacement. Series codes are constants in `SeriesFindingCodes`, which the inheritance theory enumerates.
- Active-series season candidates (design 06 D14, PR 6b): while the TV policy's `SeasonCandidatesInActiveSeries` is on
  (off by default; a version stored before it existed reads off, with nothing written back), seasons also do not inherit
  `continuing-series`, `latest-airing-grace` or `latest-addition-grace`
  (`SeasonInheritance.ActiveSeriesExcludedProtectionCodes`). The season graces (`season-airing-grace`,
  `season-addition-grace`, evaluated in every mode) replace the two graces, and two season vetoes replace the continuing
  veto: `season-latest` on the highest-numbered regular season, counting every Sonarr episode with or without a file,
  whatever the lifecycle; and `season-has-unaired` on any season with an undated or future episode. Explicit rules,
  Seerr findings and every other series finding are still inherited, and whole-series ranking and deletion never read
  the setting. `SeasonInheritance.ExcludedProtectionCodesFor` and `Inherits` are the one statement of the exclusions,
  used by `SeasonProtectionEvaluator`, the shared revalidator's season entry point and the season service.
- TV watch correlation (`TvWatchAggregator`) resolves each history show key from the identity cache, then Tautulli show
  metadata, then the rows' GUIDs, by `TvShowAncestry`'s strict rules; a title only bounds which series stay unresolved.
  Plex can give shows new rating keys (a library move or rescan) while Tautulli history keeps the old ones, whose
  metadata then fails. Before the title step, a show key with nothing resolved, bounded or excluded is looked up in Plex
  (`TvPlexShowLookup`) through up to two of its rows' `plex://episode/` GUIDs, most recent first: the TV sections, then
  each section filtered by GUID, then the episode's show with `includeGuids=1`. Plex does not document the `guid` filter
  (python-plexapi uses it), so only exactly one item, the requested GUID, type `episode`, with a show key whose metadata
  is type `show`, is trusted; anything else falls to the title step, which only bounds. The show's GUIDs then go through
  `TvShowAncestry.Resolve`; conflicting identifiers (two of one kind, even beside a unique one of another kind) leave
  every series they could name (including any with no identifier of that kind) and every series the title names
  unresolved. A resolution is cached under the old show key. Season numbering for that history is checked under the old
  key, which Plex no longer knows, so its season activity stays unverified: historical season and episode numbers
  predate the rekey. At most three lookups run at once, each limited to 20 seconds; after three failures in a row the
  rest of the run is not tried, even if a lookup still in flight then succeeds. A failure or timeout leaves the show
  unresolved; only the caller's cancellation cancels the run. Without a registered `IPlexClient` the step is skipped.
  One information line per run (`Cleanarr.Application.Television.TvWatchAggregator`) gives outcome counts, with no key,
  title or GUID.
- Season watch activity is attributed by Tautulli's season and episode numbers only after `TvSeasonWatchAttribution`
  proves Plex numbers the show as Sonarr does: every Plex episode of each resolved show key exists in Sonarr, and every
  Sonarr episode with a file is in Plex. A row without indexes, or naming an episode Sonarr lacks, gives
  `watch-season-unresolved`; any failed or inconsistent check gives `watch-season-numbering-unverified`; either leaves
  every season of the series unavailable, never zero. These findings ride on the season inputs only and never reach the
  series row. Zero season plays need agreement, or a series with no resolved rows.
- The requester watch signal (design 09): `requester-unwatched` (`ScoringRuleIds.RequesterUnwatched`,
  `RequesterUnwatchedScoringRule`) for movies and `tv-requester-unwatched` (`SeriesRuleIds.RequesterUnwatched`, appended
  last to `SeriesRuleIds.All`, `SeriesRequesterUnwatchedRule`) for whole series, both "Requester has not watched", off
  by default in a new policy (`SeriesRuleIds.DisabledByDefault`, the movie default entity) and when appended at load.
  Season candidates have none. The value is `RequesterWatchSummary.NormalizedValue` (`NotWatched / Requesters`, 0 with
  no requesters); a null or inconsistent `RequesterWatch` throws `ScoringDataUnavailableException` (the series
  evaluator records it as `scoring-tv-requester-unwatched`, and catches that type as well as
  `InvalidOperationException`). The explanation comes from `RequesterWatchText.For`. Each library's policy has
  `RequesterWatchMinimumRequestAge` (0 to 3650 days, 30 by default, `RequesterWatchLimits`). The gatherers take
  requesters (distinct Seerr user IDs of the counted requests of any age, each with its earliest and latest request;
  each request with no requester ID is its own unmatched requester) from `MediaRequestIndex`, match each through
  `RequesterAccountMatcher` (Seerr `plexId` against Tautulli `user_id`; no ID, missing user, no Plex account, a shared
  account, not in Tautulli, or history not kept is unmatched), and bucket them with `RequesterWatchSummaryBuilder`
  (Unmatched, Watched, TooRecent, RequestBeforeLookback, otherwise NotWatched, in that order). The viewing accounts come
  from the same correlation, lookback and unresolved-history handling as the watch aggregate
  (`MovieWatchAggregation.ViewerAccounts`, which counts only plays inside `[asOf - lookback, asOf]` although the play
  aggregate keeps the day-granular history bounds, and `TvWatchResult.ViewerAccounts`). Account 0 (Tautulli's
  built-in Local user) is never a viewing account. A requested movie with a play in the window that has no account or
  account 0 (`UnattributedPlayTmdbIds`), or a requested series with an account-0 play (`UnattributedPlaySonarrIds`; the
  TV history read still rejects a null user), gets no summary, and, only while both user lists were read, the run records
  one `Blocking` `TautulliUsers` failure with fixed text and a count (a failed list already covers every requested item,
  so each source records one failure and the pages' lists stay attributable to their source). A summary is null when the Seerr history or the item's watch data is
  unavailable, when a series' request match is a conflict or unverifiable in the request window, or when any request of
  any age conflicts for it or leaves it unverifiable (`TvRequestMatch.RequestersUnverifiable`; request protection
  still judges only the window), or when the item has a counted request and either user list failed; an item with no counted request gets `RequesterWatchSummary.NotRequested`. The user lists,
  matcher and viewing accounts are per-user data held in memory for one ranking run and dropped when gathering ends:
  never persisted, logged, put in a metric, finding, explanation, refusal reason or failure message. The gatherers log
  only counts, at debug level (`RequesterAccounts.LogCounts`). Deletion never evaluates the rule as a veto: the series
  revalidator's evaluation may record its scoring finding, which nothing refuses on.
- The ranking pages list the items a `SeerrUsers` or `TautulliUsers` failure affected. Movies use the null source
  timestamps. TV snapshots store only the Seerr, watch and metadata timestamps, so `TvRanking.razor` lists series with
  the requester rule's scoring finding, a counted request, Seerr and watch timestamps, and no
  `requests-identity-conflict` finding; a series nulled by an older conflicting request can still appear.
- Movie rule rows are normalised per rule ID at load (README X7) by `ScoringPolicyRepository.ToDefinition`: the stored
  rows, unknown IDs included, then each ID in `ScoringRuleIds.All` with no stored row appended disabled with weight 1;
  nothing is written back. `ScoringPolicyDefinition.ValidateRuleSettings` then refuses an unknown or repeated rule ID,
  enabled or not, at load and before a save, as `SeriesPolicy.Validate` does for TV. `TvPolicyRepository` normalises
  series rule rows the same way as season rows (stored order, unknown IDs kept so validation fails, missing known IDs
  appended disabled with `TvPolicySettings.DefaultDisplayNames`). A new rule ID needs no migration of rule rows.
- Season rules have their own IDs (`SeasonRuleIds`, `tv-season-*`) in a separate list on the policy version
  (`TvSeasonRuleWeights`). `TvPolicyRepository` normalizes them per rule ID at load (README X7): a missing known ID is
  appended disabled with weight 1, an unknown stored ID is kept so `SeasonPolicy.Validate` fails closed, and nothing is
  written back. Season rows (`TvSeasonSnapshots` and their findings, contributions, files and episodes tables) are
  written with the series snapshots in one transaction, and the run stores aggregate season diagnostic counts.
- Movie added grace and added-age scoring use the later of Radarr's movie-added and current file-import time; an
  unknown import date for a reported file is a blocker.
- Uncorrelated Tautulli movie history (no rating key, or an unresolved/ambiguous rating key) is reported by
  `TautulliWatchAggregator` as `UnresolvedHistory`. `RankingInputGatherer` leaves watch data unavailable (null, with a
  null Tautulli source timestamp) for every movie it could belong to, never zero plays.
- Plex can give movies new rating keys (a library move or rescan) while Tautulli history keeps the old ones, whose
  metadata then fails. Before reporting a rating key as unresolved, `TautulliWatchAggregator` looks it up in Plex
  (`MoviePlexLookup`) when every one of its rows carries the same `plex://movie/` GUID (a row with a legacy agent's ID or
  no GUID may name another movie, so the key is not looked up): the movie sections, then each section
  filtered by GUID (`type=1`), then the item's metadata with `includeGuids=1`. Only exactly one item across all movie
  sections, with the requested GUID, type `movie` and a rating key whose metadata is type `movie`, is trusted; the
  same movie in two libraries is ambiguous. The metadata must still list the requested GUID (Plex may have re-matched
  the item). The item must have exactly one TMDb ID and at most one IMDb ID; conflicting IDs or no TMDb ID leave the key
  unresolved, and with conflicting IDs every movie they name, by TMDb or IMDb ID, also keeps unknown watch activity. A resolution is cached (`Confirmed`, stamped with `IClock`) under the
  old Tautulli key, so the correlator resolves it from the cache while it is fresh. At most three lookups run at once,
  each limited to 20 seconds; after three failures in a row the rest of the run is not tried. Any failure leaves the
  key unresolved; only the run's cancellation is rethrown. Without a registered `IPlexClient` the step is skipped.
  One information line per run (`Cleanarr.Application.Watch.TautulliWatchAggregator`) gives outcome counts, with no
  key, title or GUID.
- TV continuing protection defaults on, and reaches every season unless active-series season candidates are on. TV
  release grace uses latest aired episode; added grace and added-age scoring
  use the later of series-added and latest file-added time. Unknown required dates/status remain blockers.
- Aggregate ungrouped Tautulli episode history by resolved show identity, deduplicating history row IDs and viewers.
  Page by the filtered result count. Missing/unresolved/truncated history is not zero plays; zero means no plays in the
  complete lookback window, not never watched.
- TVDb, TMDb TV, TMDb movie, and local Sonarr/Plex identifiers are separate namespaces. Reject conflicting identities.
- TV metadata uses aggregate credits and details' creator data. Apply protection against all fetched credits, not only
  top-billed people displayed in the UI. TV has no critic-rating rule (item 5 is closed, not planned), and automatic import-list protection is not
  implemented.
- TV and movie storage previews are independent alternatives, not additive savings. In volume mode each item is
  allocated to a volume at ranking time and each library previews per volume group; movie and TV selections never
  mix. The only combined figure is `/storage`'s projection (design 07 section 11): the group's free bytes from the one
  measurement set, counted once, plus the movie reclaim plus the TV reclaim, shown only when both previews are
  available for that same group in that set. There is never one across groups, in legacy mode, or with either preview
  withheld, and it is a projection, not a selection or a recommendation. TV deletion is whole-series, through
  `SonarrSeriesManagementService`, or one season's files, through `SonarrSeasonManagementService`.
- The season preview (`RecommendSeasonsAsync`, design 06 section 9) is an alternative to the whole-series preview,
  never added to it: the page shows one at a time. Its only delete is the bulk season action described under
  `SeasonBulkDeletion`; each season row also has its own. It runs the same
  withholding checks (storage, policy version, source freshness from the series row with the watch timestamp gated on
  the season watch rules, protections changed after the run, Season rules included), never selects a season whose
  series row is not shown, and selects with `SeasonRecommendationSelector` (score descending, then Sonarr ID and
  season number). If two candidate seasons list the same episode file, which ownership makes unreachable, the preview
  is unavailable (`SeasonOwnershipInconsistentReason`). Automation never reads it.

## Destructive-operation safety

Media deletion is the highest-risk behavior.

- Default any new cleanup functionality to preview/dry-run.
- Keep candidate calculation separate from deletion execution.
- Require explicit user confirmation unless a deliberate, documented automation policy is enabled: a library policy in
  Execute and the pinned master switch `Automation:AllowExecution` on. A dry-run must never reach an executor, a delete
  call or `DeletionAuditor`.
- Revalidate candidates, protections, source data, and storage conditions immediately before execution.
- Use Radarr or Sonarr managed APIs rather than deleting files directly.
- Make file removal and future-monitoring/exclusion choices explicit.
- Make retries idempotent so they cannot issue duplicate destructive requests.
- Audit target, reason, score breakdown, policy version, timestamp, and outcome without exposing secrets. Route every
  new destructive action through `DeletionAuditor`: manual triggers use `ExecuteAsync` (or `ExecuteStepsAsync` for a
  season), automation uses `ExecuteAutomatedAsync` with a lease, and every path calls the same shared revalidator;
  store only `DeletionFailureCategory` values, never exception text,
  URIs, or keys.
- Never convert an integration, correlation, scoring, persistence, audit, or validation failure into permission to
  delete.
- A follow-up step after a deletion, such as the Seerr clear, runs only once the `Deleted` outcome is recorded, never
  changes that outcome, the unresolved set or an automation run's result, and is never retried.

## Documentation

Keep `README.md` user-focused: implemented features, limitations, setup, configuration, and supported workflows. Keep this
file contributor-focused: architecture, invariants, commands, and safety rules. Clearly label planned behavior and update
both files when repository-wide commands, architecture, integration support, or safety constraints change.
