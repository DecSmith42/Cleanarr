# Design: per-season TV cleanup (and when to go per-episode)

Status: shipped through PR 6a. PRs 1-5 (section 15) are implemented: read-only season source data, preview-only
season ranking, season protections with the season preview, the audit and Sonarr write foundation, and single-row
season deletion. All three optional PR 6 items are implemented: 6a (bulk season deletion through rank), 6b (active-series season candidates) and 6c (the targeted watch recheck, O5). This is the implementation design for [`ROADMAP.md`](../../ROADMAP.md) item 6,
"Per-season and per-episode TV cleanup". It covers season-level candidates in full. Episode-level candidates are out of
scope, and [section 14](#14-episode-level-candidates-what-would-trigger-them) says what evidence would justify them.

This is the highest-risk TV change. Whole-series deletion is one Sonarr request. Removing a season takes several
non-atomic writes. Most of this document is about making that safe, auditable, and recoverable.

All line references are to the `chore/add-roadmap` branch at commit `1350c4c`.

This design follows the cross-cutting decisions X1-X8 in [`README.md`](README.md#cross-cutting-decisions). Where an
earlier draft of this document disagreed with them, it has been changed to match.

## Contents

1. [Summary of decisions](#1-summary-of-decisions)
2. [Goal and scope](#2-goal-and-scope)
3. [External API facts: verified and assumed](#3-external-api-facts-verified-and-assumed)
4. [Current state](#4-current-state)
5. [Season identity and inventory](#5-season-identity-and-inventory)
6. [Eligibility, protection, and scoring](#6-eligibility-protection-and-scoring)
7. [Season watch aggregation](#7-season-watch-aggregation)
8. [Application and persistence changes](#8-application-and-persistence-changes)
9. [Storage preview](#9-storage-preview)
10. [UI changes](#10-ui-changes)
11. [Deletion flow](#11-deletion-flow)
12. [Audit model](#12-audit-model)
13. [Configuration](#13-configuration)
14. [Episode-level candidates: what would trigger them](#14-episode-level-candidates-what-would-trigger-them)
15. [PR breakdown](#15-pr-breakdown)
16. [Documentation updates](#16-documentation-updates)
17. [Risks](#17-risks)
18. [Open decisions for the owner](#18-open-decisions-for-the-owner)
19. [Interactions with other roadmap items](#19-interactions-with-other-roadmap-items)

## 1. Summary of decisions

| # | Decision | Why |
|---|---|---|
| D1 | A season candidate is identified by **(series TVDb ID, season number)**, carried with the local Sonarr series ID. It is a separate `SeasonKey` type in its own namespace and is never converted into a `SeriesIdentity`, a movie identity, or a cache key for either. A series with no TVDb ID gets no season candidates. | Sonarr numbers seasons by TVDb. AGENTS.md: "TVDb, TMDb TV, TMDb movie, and local Sonarr/Plex identifiers are separate namespaces." |
| D2 | A season **owns** an episode file only when every episode that references the file is in that season. A file referenced from more than one season (or whose Sonarr `seasonNumber` disagrees with its episodes) is a **cross-season file**. Every season it touches gets a blocking finding, and it is never deleted by a season action. | Never count a file twice. Never delete a file that holds an episode from a season that is not being deleted. |
| D3 | Specials (season 0) are **never season candidates** while the policy flag `ProtectSpecialsFromSeasonCleanup` is on. The flag is on by default. Whole-series candidates still include specials, as today. | Specials have the least reliable numbering and air dates in Sonarr, TVDb, and Plex. |
| D4 | Seasons inherit **every series eligibility and protection finding by exclusion** (X2): every series finding applies to every season except a named exclusion list, each entry replaced by a season-scoped finding (section 6.1). All explicit TV protection rules, the continuing-series policy, and both series-wide grace periods therefore veto every season. A later, opt-in policy mode (D14) may move only the continuing and grace vetoes onto the exclusion list, with season-scoped replacements. Explicit rules are never relaxed. A series finding added by any later design (for example 03's Seerr and 04's import-list findings) is inherited without a change here. | The roadmap requires series protections to veto every season. Exclusion, not a closed carried list, means a new series veto cannot silently miss seasons. Starting with the strict form keeps the first deletion PR no less safe than whole-series deletion. |
| D5 | A new **`Season` protection kind** (series TVDb ID plus season number) vetoes that season. It **also vetoes whole-series deletion** of the series. | Deleting the series would delete the protected season. |
| D6 | Season watch activity is attributed by Tautulli's `parent_media_index`, but only for series whose Plex season numbering is **proven to agree** with Sonarr's (section 7.2). Failing to prove it blocks every season of that series. It never blocks the series row. Unresolved, truncated, and missing history follow the existing series rules, extended to seasons. | Plex can order a show differently (TMDb, absolute, DVD). A silent mismatch would make a watched season look unwatched. |
| D7 | Season scoring uses **separate rule IDs and settings** (`tv-season-*`) kept in a **separate list** in the TV policy version. `SeriesRuleIds.All` is not changed. Stored season rule weights are normalized per rule ID at load time (X7, section 8.2). | `SeriesPolicy.Validate` requires `RuleSettings.Count == SeriesRuleIds.All.Count` (`SeriesPolicy.cs:76`). Adding IDs there would break every stored policy version. |
| D8 | Season snapshots are written in the **same TV run and the same transaction** as series snapshots, in additive tables. Each snapshot persists the season's **file IDs and episode IDs**, so revalidation can detect any change. | One run publishes atomically, as today (`TvRankingWorkflow.cs:106-117`). Race detection needs the ranked file set. |
| D9 | Season and whole-series storage previews are **independent alternatives**, selected with a page toggle and never added together. Within the season preview, seasons are disjoint by construction (D2), and an overlap check makes the preview unavailable if that ever fails. In v1 the season preview is **withheld in volume mode** (design 07). | The roadmap says alternatives, not additive. `SeriesRecommendationSelector` rejects duplicate Sonarr IDs (`SeriesEvaluator.cs:337`), so mixing would be wrong anyway. Per-volume season allocation is not designed. |
| D10 | Removing a season is an ordered list of **steps**: optionally one "unmonitor the season's episodes" step, then one `DELETE api/v3/episodefile/{id}` per owned file, sent **one at a time**. Bulk delete is not used. Changing the season-level monitored flag is **not** done in this item (O3). | Per-file requests give a per-file outcome. Sonarr's bulk delete has no not-found handling (section 3). Changing the season flag needs a full-series `PUT`, which persists whatever object it is sent. |
| D11 | **The reversible write goes first.** Unmonitoring, when chosen, runs before any file is deleted. If it fails, nothing is deleted. | If deletes succeeded and unmonitoring then failed, Sonarr could download the season again. Unmonitored episodes that keep their files are a harmless, reversible state. |
| D12 | **One audit entry per season attempt**, with one child **step row per planned write**. All step rows are written, as `Planned`, in the same transaction as the pending entry, before any write is sent. Each step moves one way only, through conditional updates: `Planned -> Sent -> Succeeded / AlreadyAbsent / Failed / Unknown`, or `Planned -> NotAttempted`. The entry still moves `Pending -> final` exactly once, now with a new final outcome, **`Incomplete`**, and may also end `Refused` when a step recheck or the duration cap stops it before any file DELETE (section 12.3). Following the shared audit model (X4), `DeleteRequestSent` becomes true only when the first file DELETE is about to be sent, so an attempt whose only sent write was the unmonitor step keeps it false. Every `Incomplete` row is an unresolved attempt, and `Season` rows count as TV in every unresolved-attempt query (section 12.4). | Partial outcomes must be visible from persisted rows alone, including after a crash. The existing one-way, append-only rule is kept and extended. One audit model serves seasons and automation (design 08). |
| D13 | **Stop at the first step that does not end `Succeeded` or `AlreadyAbsent`.** A timed-out or interrupted request is `Unknown`, not `Failed`. Before each file step, a cheap recheck confirms that no TV protection rule or TV policy has been saved since revalidation and that Sonarr still reports the file in that series and season with the same episodes. A failed recheck, or an attempt past its 10-minute duration cap (`SeasonAttemptMaxDuration`), also stops it. The remaining steps become `NotAttempted`. There are no automatic retries anywhere. A retry is a new, explicitly confirmed attempt that is fully revalidated, and it targets only files Sonarr still reports. | A 409 (missing root folder) or a timeout will repeat for every file. A repeated DELETE of the same file ID is harmless: Sonarr answers 404, and Cleanarr confirms that before recording `AlreadyAbsent`. |
| D14 | Season candidates in continuing or recently aired series are a separate **opt-in policy mode** (`SeasonCandidatesInActiveSeries`, off by default). It ships after season deletion has been stable (PR 6). When on, it replaces the continuing and series-wide grace vetoes for seasons only. It adds season-scoped graces and always protects the latest regular season and any season with an unaired or undated episode. | This is the main value of season cleanup, but it relaxes a default veto, so it must be a deliberate choice. |
| D15 | Season attempts take design 08's **`DeletionTargetLocks`** (X5), the only deletion lock, keyed by library and series, so a season attempt and a whole-series attempt of the same series share one key. The `DeletionAuditor` core takes it before revalidation and holds it until the attempt's final audit write. Contention waits up to the bounded timeout and then becomes the distinct `Busy` refusal, which is audited but is not a veto. Attempts on different series do not contend. There is no separate TV lock. | `_deleteInProgress` (`TvRanking.razor:423`) is per circuit. Two tabs, or a series and a season delete of the same series, are not serialized today. One lock for every trigger avoids two locking schemes that could disagree. |
| D16 | The monitoring choice is **explicit and has no default**. The dialog states two Sonarr settings as facts: whether a recycle bin is configured, and whether Sonarr's own "unmonitor deleted episodes" setting is on. The request carries both values, and revalidation refuses if either has changed. The recycle-bin path is never displayed, stored, or logged. | AGENTS.md requires explicit file-removal and monitoring choices. Sonarr can unmonitor episodes on its own (section 3), so "leave monitoring unchanged" is not always what happens. |
| D17 | While a deletion attempt on a series is still `Pending`, and after any attempt that sent a file or series DELETE, previews **exclude** the affected series and all its seasons: a completed attempt until the next TV run that starts after it completed, a `Pending` one until it completes or is reviewed (section 9). The exclusion is inside `TvStorageRecommendationWorkflow`, so every caller, automation included, inherits it. This applies to design 07's per-volume TV branch as well as the single-path preview. They are excluded, not withheld, and the page says how many were excluded. The whole-series row shows that its bytes are out of date. | The snapshot's bytes are wrong after a season delete. Excluding can only remove candidates, never add permission. |

## 2. Goal and scope

### 2.1 Goal

Let the admin rank individual seasons of a Sonarr series as cleanup candidates, preview the free space they would
reclaim, and delete one confirmed season's episode files through Sonarr. Revalidation, protection, and auditing must be
at least as strict as whole-series deletion.

### 2.2 In scope

- Season-level domain, application, and persistence models. Season ranking within the TV run.
- Season-level watch aggregation from Tautulli, with a numbering-agreement check.
- Season protection rules, and the policy settings for season candidates.
- A season storage preview, as an alternative to the whole-series preview.
- Single-row season deletion with explicit monitoring choice, multi-step auditing, partial-outcome display, and
  explicitly confirmed retry.
- Bulk season deletion and active-series season candidates, as later, separately reviewable PRs.

### 2.3 Out of scope

- Episode-level candidates (section 14).
- Changing a season's own `monitored` flag in Sonarr (O3). This item changes episode monitoring only.
- Automated or scheduled cleanup (roadmap item 8). Season deletion stays explicitly confirmed.
- Multi-volume allocation (item 7).
- TMDb per-season ratings. Seasons reuse the series audience rating (section 6.4, O7).
- Reconciling an old `Pending` or `Incomplete` audit entry in place. The audit trail stays append-only.

## 3. External API facts: verified and assumed

"Verified" means read in the upstream source or official documentation on 2026-11-27. For Sonarr, that is the
`develop` branch on GitHub, **not the version the owner runs**. PR 1 must recheck the verified facts against the
owner's installed Sonarr version, from its `/api/v3` OpenAPI document or release notes.

**PR 1 recheck (2026-12-01).** The owner's servers were not reachable while PR 1 was written, so the recheck used public
sources only: Sonarr `develop` on GitHub (and `main` where a row says so), and Tautulli `master`. Rows marked "PR 1:
public" were confirmed there; "via summary" means the file was read through a summarizing fetch, not verbatim.
**Every fact still needs the owner's recorded responses from the installed Sonarr and Tautulli versions** before PR 5
relies on it: the `/api/v3` OpenAPI document and one response each from `config/mediamanagement`, `queue`, and
Tautulli `get_children_metadata`, with paths and titles removed.

### 3.1 Sonarr v3

| # | Fact | Status and source |
|---|---|---|
| S1 | `DELETE api/v3/episodefile/{id}` deletes one episode file. The handler returns 404 "Episode file not found" when its lookup returns null. | The handler and its 404 branch are verified: `src/Sonarr.Api.V3/EpisodeFiles/EpisodeFileController.cs`. **Assumed:** that an unknown ID reaches that branch rather than throwing earlier, and the route template (controller convention). The design fails closed on any other status (step 13.4). PR 1: public: the `[RestDeleteById]` handler and its 404 branch are unchanged on `develop`. |
| S2 | `DELETE api/v3/episodefile/bulk` takes `{ "episodeFileIds": [...] }`. It has no not-found handling, and calls `First()` on the matched files, so it throws when none match. It returns `{}` with no per-file result. | Verified: same file. This is why D10 rejects it. PR 1: public: the bulk body is `episodeFileIds` on `develop`. |
| S3 | Deleting a file moves it to Sonarr's recycle bin when both the series folder and the file exist. It throws 409 Conflict when the series root folder is missing. It always removes the database record, even when the file is already gone from disk. The deletion reason is `Manual`. | Verified: `src/NzbDrone.Core/MediaFiles/MediaFileDeletionService.cs`. PR 1: not rechecked. |
| S4 | When `AutoUnmonitorPreviouslyDownloadedEpisodes` is on, the handler for `EpisodeFileDeletedEvent` unmonitors the file's episodes for any reason other than `Upgrade`, `ManualOverride`, and `MissingFromDisk`. An API delete therefore unmonitors when that setting is on. | The handler logic is verified: `src/NzbDrone.Core/Tv/EpisodeService.cs`. That the event is published with reason `Manual` is inferred from S3. PR 1: not rechecked. |
| S5 | `PUT api/v3/episode/monitor` with `{ "episodeIds": [...], "monitored": false }` sets the monitored flag on exactly those episodes. It returns 202 with the updated episode resources. | Endpoint and behavior verified: `src/Sonarr.Api.V3/Episodes/EpisodeController.cs`. PR 1: public: the body class `EpisodesMonitoredResource` has `EpisodeIds` and `Monitored`, so the JSON names are `episodeIds` and `monitored`. |
| S6 | `GET api/v3/episode` accepts `seriesId` and an optional `seasonNumber`. | Verified: same file. PR 1: not rechecked. |
| S7 | `EpisodeFileResource` has `seriesId`, `seasonNumber`, `relativePath`, `path`, `size`, and `dateAdded`. It has **no** episode IDs, so a file's episodes come only from the episodes' `episodeFileId`. | Verified: `src/Sonarr.Api.V3/EpisodeFiles/EpisodeFileResource.cs`. PR 1: public: `SeasonNumber` is a non-nullable `int` on `develop`. Cleanarr still reads it as nullable and never relies on it (D2). |
| S8 | `EpisodeResource` has `tvdbId`, `seasonNumber`, `episodeNumber`, `episodeFileId`, `hasFile`, `monitored`, `airDateUtc`, and scene and absolute numbering fields. | Verified: `src/Sonarr.Api.V3/Episodes/EpisodeResource.cs`. PR 1: not rechecked. |
| S9 | `PUT api/v3/series/{id}` persists the object it is sent. `UpdateSeries` writes the mapped object, and its `updateEpisodesToMatchSeason` (default true) propagates a season's `monitored` change to all of that season's episodes. | Verified: `src/NzbDrone.Core/Tv/SeriesService.cs` and `src/Sonarr.Api.V3/Series/SeriesController.cs`. Round-tripping Cleanarr's partial `SonarrSeries` DTO would overwrite fields, so this is not used (D10). PR 1: not rechecked. |
| S10 | `POST api/v3/seasonpass` changes only the seasons listed in its body, then calls `SetEpisodeMonitoredStatus` with the request's `monitoringOptions`. | Verified: `src/Sonarr.Api.V3/SeasonPass/SeasonPassController.cs`. The effect of `monitoringOptions` on other seasons was **not** verified, so this is not used (O3). PR 1: not rechecked. |
| S11 | The media-management config resource has `autoUnmonitorPreviouslyDownloadedEpisodes`, `recycleBin` (a path string), and `recycleBinCleanupDays`. | Fields verified: `src/Sonarr.Api.V3/Config/MediaManagementConfigResource.cs`. PR 1: public: the route is `api/v3/config/mediamanagement` (`[V3ApiController("config/mediamanagement")]` on `MediaManagementConfigController`, GET from `ConfigController`). `GetMediaManagementSettingsAsync` requires `autoUnmonitorPreviouslyDownloadedEpisodes`. A missing `recycleBin` reads as unset, because Sonarr omits null properties (`STJson` sets `WhenWritingNull`). |
| S12 | `SeasonResource` has `seasonNumber`, `monitored`, `statistics`, and `images`. | Verified: `src/Sonarr.Api.V3/Series/SeasonResource.cs`. The fields in `statistics` are **assumed**. PR 1: not rechecked. |
| S13 | The series resource has a `seriesType` field (`standard`, `daily`, `anime`). | PR 1: public: `SeriesResource.SeriesType` is the enum `SeriesTypes` (`Standard`, `Daily`, `Anime`), and the API serializer writes enums as camelCase strings (`STJson`). `SonarrSeries.SeriesType` reads it as an unvalidated string. |
| S14 | An empty `recycleBin` setting means a deleted file is removed permanently. | PR 1: public: `RecycleBinProvider.DeleteFile` deletes permanently when the setting is null, empty, or whitespace (`string.IsNullOrWhiteSpace`), and moves the file otherwise. `GetMediaManagementSettingsAsync` uses the same test. |
| S15 | Episode file IDs are not reused for a different file after deletion. | **Assumed.** The race checks (section 11.9) reduce the impact if this is wrong. PR 1: not rechecked. The initial migration creates `EpisodeFiles` through `TableForModel`, whose key definition was not read. |
| S16 | Normal import never produces one episode file whose episodes are in two seasons. | **Not established.** The import code read did not settle it. The design does not rely on it: D2 derives a file's seasons from the episode-to-file mapping, not from `EpisodeFile.seasonNumber`. PR 1: not rechecked. |
| S17 | `GET api/v3/queue` can report queued downloads for a series, with each item's episode. | PR 1: public, and it differs between branches. `GET api/v3/queue` is paged (`page`, `pageSize` default 10, `sortKey`, `sortDirection`; response `page`, `pageSize`, `totalRecords`, `records`), and accepts `seriesIds` and `includeUnknownSeriesItems` on both `main` and `develop`, where `added` is an accepted sort key. Each item has nullable `seriesId`, `episodeId`, and `seasonNumber`. On `main` (released v4) `QueueService` yields one item per episode, with its episode set. On `develop` it yields one item per download and never sets the obsolete `Episode` property, which is the only source `QueueResource` reads `episodeId` and `seasonNumber` from, so both are null on every item there. `GetQueueForSeriesAsync` returns each item's nullable episode ID and season number, and reads the whole queue (up to 10,000 items) in one response, failing if it holds fewer records than its total, because separate pages are separate snapshots and an item removed from an earlier page can make a later page skip a still-queued item. A server that caps the page size therefore fails closed. **Open for PR 5:** a season-pack item on `main` names its own episode, but on `develop` an item names nothing, so PR 5 must treat an item for the series with neither value as queued for every season. Older Sonarr versions without the `seriesIds` filter were not checked; the client filters by series itself. |
| S18 | No status code other than 404 means "file already gone". | **Assumed.** Every other non-success status is a failure. PR 1: not rechecked. |

### 3.2 Tautulli

| # | Fact | Status and source |
|---|---|---|
| T1 | `get_history` rows include `parent_rating_key`, `parent_media_index` (season number), `media_index` (episode number), `grandparent_rating_key`, `rating_key`, `row_id`, and `guid`. `parent_title` can be empty. | Verified from the example response at `docs.tautulli.com/api-reference`. PR 1: public, via summary: `datafactory.py` `get_datatables_history` copies `parent_rating_key`, `parent_media_index`, and `media_index` from the history table without casting. Nullability is still assumed, so the client reads a missing, empty, negative, or unparsable value as null. |
| T2 | `get_history` accepts `parent_rating_key` and `grandparent_rating_key` filters. | Verified: same page. PR 1: not rechecked. PR 6c does not use either filter (O5): it reads all episode history since shortly before the ranking and resolves each show key itself. |
| T3 | `get_children_metadata` takes `rating_key` and `media_type`. It returns `children_list`, whose entries include `media_index`, `rating_key`, `parent_media_index`, and `parent_rating_key`. | Verified: same page. PR 1: public. `pmsconnect.get_item_children` (read verbatim) requests `/library/metadata/{key}/children` with no paging and no `excludeAllLeaves`, keeps every `Directory` or `Video` element without checking for a rating key, sets `children_count` from the container `size`, and returns count 0 with an empty list for an empty container. The API name maps to `webserve.py` `get_children_metadata_details` (via summary). **Assumed:** that Plex can include an "All episodes" entry among a show's seasons, with no rating key and no type. The client skips at most one such entry for a show, which can only make the season set smaller and so fails a numbering check rather than passing it, and rejects every other unverifiable result, an empty list included. |
| T4 | `get_metadata` for an episode returns `guids`, including a `tvdb://` episode GUID, plus `parent_media_index` and `media_index`. | Verified: same page. Used only as an optional strengthening (O6). PR 1: not rechecked. |
| T5 | `parent_media_index` in a history row is the Plex season number at play time. | **Assumed.** Section 7.2 limits the impact if Plex's ordering changed after the play. PR 1: not rechecked. |
| T6 | Plex lists each episode of a multi-episode file as its own episode item. | **Assumed.** If not, the numbering check in section 7.2 fails closed for that series. PR 1: not rechecked. |
| T7 | `get_activity` returns `stream_count` (a string) and `sessions`, each with `media_type`, `state`, `user_id`, `rating_key`, `grandparent_rating_key`, `parent_media_index`, `media_index`, `grandparent_title` and `guid`, with empty strings for missing values. A session is listed only while it is running and reaches history only when it stops. | From the example response at `docs.tautulli.com/api-reference` (PR 6c). **Not verified** against a running Tautulli. The client accepts `stream_count` as a string or a number, reads a missing, empty or unparsable key or index as null (which the recheck treats as unresolved), and rejects a list whose length differs from the stream count or a session with no media type. |

## 4. Current state

### 4.1 Domain

- `SeriesIdentity(SonarrId, TvdbId, TmdbId, ImdbId)` (`SeriesModels.cs:30`). `SeriesFile(FileId, SizeBytes, AddedUtc)`
  (`:38`) has no season. `SeriesEpisode` has `SeasonNumber` and `FileId` (`:40-46`).
- `SeriesScoringInput.StoredBytes` deduplicates by file ID (`SeriesModels.cs:112-115`). `EffectiveAddedUtc` is null if any
  file's added time is unknown (`:119-125`).
- `SeriesEligibilityEvaluator` (`SeriesEvaluator.cs:3-54`) checks whole-series facts: inventory, identity, lifecycle,
  freshness, `storage-unknown` (`:35`), `airing-unknown`, `airing-future`, `addition-unknown`.
- `SeriesProtectionEvaluator` (`SeriesEvaluator.cs:56-95`): `continuing-series` (`:67`), `latest-airing-grace` (`:70`),
  `latest-addition-grace` (`:72-74`), and rule matching for Series, Manual, Person, Company, and SonarrTag (`:76-91`).
- The watch guard throws for missing, stale, or inconsistent aggregates (`SeriesEvaluator.cs:124-142`).
- `SeriesRecommendationSelector` rejects duplicate Sonarr IDs (`SeriesEvaluator.cs:323-375`, check at `:337`).
- `SeriesPolicy.Validate` requires each of `SeriesRuleIds.All` exactly once (`SeriesPolicy.cs:76`).

### 4.2 Sonarr client

- `ISonarrClient` reads series, episodes, and episode files, and has one write, `DeleteSeriesAsync`.
- `DeleteSeriesAsync` sends `deleteFiles=true&addImportListExclusion=false` (`SonarrClient.cs:87-115`, URL at `:94`).
- `GetEpisodeFilesAsync` (`SonarrClient.cs:60`) deserializes `SonarrEpisodeFile` with `Id`, `SeriesId`, `Size`, and
  `DateAdded` (`SonarrEpisodeFile.cs:14`). There is no `SeasonNumber`.
- `SonarrEpisode` has `EpisodeFileId` (`SonarrEpisode.cs:19`) and `Monitored` (`:23`). `SonarrSeries` has `Statistics`
  (`SonarrSeries.cs:27`) but no `Seasons` and no `SeriesType`.
- The typed `HttpClient` has **no retry or resilience handler** (`SonarrServiceCollectionExtensions.cs:21`). This must
  stay true for every write. A standard resilience handler retries unsafe methods unless it is told not to.

### 4.3 Application

- `SonarrInventoryProvider.GetInputAsync` rejects inconsistent episode and file identities (`SonarrInventoryProvider.cs:95`)
  and summaries that show truncation (`:104`). It maps both into `SeriesScoringInput`.
- `TvRankingInputGatherer` marks duplicate TVDb and TMDb IDs ambiguous (`TvRankingInputGatherer.cs:84-101`), then
  gathers watch activity.
- `TvWatchAggregator` deduplicates history by row ID (`TvWatchAggregator.cs:59`). It requires a grandparent rating key
  (`:65`), resolves each show key to one series or bounds the series it could belong to (`watch-identity-unresolved`,
  `:167`), marks everything unavailable on any history failure (`watch-history-unavailable`, `:183`), and counts distinct
  viewers by user ID (`:194`).
- `TautulliClient.GetEpisodeHistoryAsync` (`TautulliClient.cs:157-254`) pages with consistency checks, throws on
  truncation or changing counts, and validates rows (`:212-220`). It does not read `parent_media_index` or
  `media_index`.
- `TvInputEnrichment.WithRankedWatch` (`TvInputEnrichment.cs:14`) carries the ranked watch aggregate and `watch-*`
  findings into revalidation.
- `SonarrSeriesManagementService` (`ISonarrSeriesManagementService.cs:33-234`):
  - It requires a stable TVDb or TMDb ID.
  - It loads the current policy and rules, and the latest completed ranking's snapshot.
  - It reads the current Sonarr catalog and rejects changed identity (`:108`, `:205`).
  - It rebuilds the input from current Sonarr and TMDb data, applies catalog ambiguity (`:212`), carries ranked watch
    forward, and re-evaluates.
  - It vetoes when the series is missing from the ranking (`ranking-missing`, `:175`) or watch data is stale
    (`watch-stale`, `:225`).
  - It sends one DELETE through `DeletionAuditor.ExecuteAsync` (`:59`).
- `TvStorageRecommendationWorkflow.RecommendAsync` (`TvRankingServices.cs:107`) withholds the preview for a changed
  policy version (`:139`), stale sources, or protections updated after the run (`:149`). It drops snapshots with a
  current protection (`:208`).

### 4.4 Deletion audit

- `DeletionAuditor.ExecuteAsync` (`DeletionAuditor.cs:34-121`):
  1. Revalidates, then calls the session gate (`:54`) inside the same try.
  2. Audits a stopped attempt best-effort.
  3. Writes a pending entry with `DeleteRequestSent = true` (`:70`), and blocks with `DeletionAuditUnavailableException`
     if that write fails.
  4. Sends the single DELETE (`:108`).
  5. Records `Deleted` (`:119`) or `Failed`. If that last write fails, the entry stays pending.
- `DeletionMediaKind` is `Movie` or `Series` (`DeletionAuditEntry.cs:3`). `DeletionAuditOutcome` is `Pending`, `Deleted`,
  `Refused`, `IdentityChanged`, or `Failed` (`:19`). `DeleteRequestSent` is documented at `:132`.
- `IDeletionAuditStore.CompleteAsync` allows only `Pending -> final` (`IDeletionAuditStore.cs:23`), through one
  conditional `ExecuteUpdateAsync` (`DeletionAuditRepository.cs:87`, check at `:94`).
- `CircuitDeletionSessionGate` (`CircuitDeletionSessionGate.cs:11-43`) refuses with `DeletionRefusedException` when the
  circuit's session has ended.

### 4.5 Persistence

- `TvSnapshotEntity` is keyed by run and Sonarr ID (`TvEntities.cs:116-177`). Findings, contributions, credits, and
  source timestamps are child tables. `CompleteRunAsync` writes them in one transaction and allows one snapshot per
  series (`TvRankingRepository.cs:52`).
- `TvProtectionEntity` has `Kind`, `ExternalId`, and `Role`, with no season (`TvEntities.cs:55-72`).
- `TvMapping.ToDomain` casts `TvProtectionKind` to `SeriesProtectionKind` by ordinal (`TvMapping.cs:33`). A new kind must
  be appended to **both** enums at the same position.
- `TvRankingSettings.razor:211` lists every `TvProtectionKind` in the rule editor, so a new kind appears in the UI as
  soon as the enum changes. Enforcement must ship in the same PR.
- `EntitySafetyTests` lists every entity type for the credential-name check (`EntitySafetyTests.cs:15-45`), and lists the
  deletion audit entities again for a stricter check that forbids `message`, `exception`, `uri`, `url`, `user`, `viewer`,
  `watch`, and `plays` in property names (`InlineData` at `:79-81`, method at `:82`). New entities must join the first
  list, and new audit entities the second.

### 4.6 UI

- `/ranking/tv` deletes through a JavaScript `confirm` (`TvRanking.razor:684`). The gate is per circuit
  (`RunExclusiveDeleteAsync`, `:651`). Bulk deletion loops through the ranks (`:736`) and removes deleted rows locally.
- `/deletions` shows one row per attempt, with the outcome and refusal reasons.

### 4.7 E2E host

- `SeriesFixture` gives every synthetic series a two-episode file in season 1 (`SeriesFixture.cs:45-46`), a season 2
  file, and a special (`:48`). There is no cross-season file and no numbering mismatch.
- `FakeSonarrClient` records deleted series IDs (`FakeSonarrClient.cs:56`). It has no file-level writes and no fault
  injection.

## 5. Season identity and inventory

### 5.1 Identity

```text
SeasonKey(int SonarrSeriesId, int SeriesTvdbId, int SeasonNumber)
```

- `SeriesTvdbId > 0` and `SeasonNumber >= 0` are required. A series with no TVDb ID, after metadata enrichment, gets
  season rows that carry a `season-identity-unavailable` finding and are never candidates.
- The stable part is `(SeriesTvdbId, SeasonNumber)`. `SonarrSeriesId` is the local manager key the writes use. At
  revalidation, all three must still match: the series must exist with the same TVDb ID, and the season must exist.
- `SeasonKey` lives in `Cleanarr.Domain.Television`. It is never passed where a `SeriesIdentity` is expected, never used
  as a `TvIdentityMappings` or `TvMetadata` key, and never shares a dictionary with series keys.
- Season numbers are **Sonarr's**. Plex season numbers are used only after the agreement check (section 7.2).

### 5.2 Deriving a season's inventory

Season inputs are derived from the same `SeriesScoringInput` that whole-series ranking uses. Sonarr is not read a second
time. That needs two additions to the input:

- `SeriesFile.SeasonNumber` (`int?`, from `EpisodeFile.seasonNumber`, S7). It is used only for cross-checking.
- `SeriesScoringInput.SeriesType` (`string?`, S13). Only `standard` and `daily` series get season candidates in this item.
  `anime` series get `season-series-type-unsupported`, because absolute ordering makes Plex and Sonarr season numbers
  disagree most often.

For each season number `n` that appears in the series' episode list:

1. `Episodes(n)` = episodes with `SeasonNumber == n`.
2. For each file ID referenced by any episode, `Seasons(file)` = the distinct season numbers of the episodes that
   reference it.
3. `OwnedFiles(n)` = files with `Seasons(file) == {n}`, and `SeriesFile.SeasonNumber` either `n` or null.
4. `SharedFiles(n)` = files referenced by an episode of season `n` that are not owned by `n`. This covers both cases: a
   file with episodes in several seasons, and a file whose Sonarr season number disagrees with its episodes.
5. `StoredBytes(n)` = the sum of `OwnedFiles(n)` sizes, deduplicated by file ID.

Invariant, tested in the domain: the sum of `StoredBytes(n)` over all seasons, plus the bytes of all shared files counted
once, equals the series `StoredBytes`.

A season with `SharedFiles(n)` non-empty gets the blocking finding `season-file-spans-seasons`. It is not enough to
leave the shared file out. The season could not be fully cleaned, and the unmonitor step would cover an episode whose file
is kept.

### 5.3 Domain models

New types in `Cleanarr.Domain.Television`, in a new `SeasonModels.cs`:

```text
SeasonKey                 (as above)
SeasonWatchAggregate      EpisodePlays, DistinctViewers, LastWatchedUtc, WindowStartUtc, AsOfUtc
SeasonScoringInput        Key, Series (the SeriesScoringInput it came from), Episodes, OwnedFiles,
                          SharedFileIds, Watch (SeasonWatchAggregate?), SourceFindings
                          StoredBytes, StoredEpisodeCount, LatestAiredUtc(now), EffectiveAddedUtc
SeasonEvaluation          Input, PolicyVersion, EvaluatedUtc, EligibilityFindings, ProtectionFindings,
                          ScoringFindings, Contributions, TotalScore, IsEligible, IsProtected, CanRecommend
SeasonPolicy              (nested record on SeriesPolicy, section 6.4)
SeasonRuleIds             separate from SeriesRuleIds
SeasonEvaluator, SeasonEligibilityEvaluator, SeasonProtectionEvaluator, SeasonRecommendationSelector
```

- `SeasonScoringInput.EffectiveAddedUtc` is the later of series-added and the season's owned files' added times. It is
  null if any owned file's added time is unknown. This mirrors `SeriesModels.cs:119-125`.
- `SeasonScoringInput` holds a reference to its series input. It does not copy series fields, so series-level findings
  and rules are evaluated once, on one object.

## 6. Eligibility, protection, and scoring

### 6.1 Eligibility (blockers)

A season is eligible only when the series passes all of its checks, apart from the named exclusions below, and the
season passes its own checks.

Seasons inherit **by exclusion** (X2). `SeasonEligibilityEvaluator` runs `SeriesEligibilityEvaluator` on the series
input unchanged and copies **every** finding to the season, except the findings in this exclusion list, each of which
is replaced by a season-scoped finding:

| Excluded series finding | Replaced by | Why |
|---|---|---|
| `storage-unknown` | `season-storage-unknown` | A series total that cannot be computed must not block a season whose owned bytes are known. |
| `airing-unknown` | `season-airing-unknown` | A missing air date in a future season must not block an old season. |
| `airing-future` | `season-airing-future` | The same, for a future air date in another season. |
| `addition-unknown` | `season-addition-unknown` | Only the season's owned files and the series-added time matter. |

The season-scoped replacements are at least as strict for the season being deleted. Everything else is inherited: for
example `inventory-incomplete`, the identity and lifecycle findings, `inventory-stale`, `tmdb-tv-unavailable`,
`protection-metadata-unavailable`, every `watch-*` finding, and findings later designs add, such as 03's
`requests-unavailable` and 04's `import-list-unverifiable`. A new series finding needs no change here. Adding one to the
exclusion list is a deliberate change to this table, with its season-scoped replacement. Series **scoring** findings
and contributions are not carried, because seasons are scored with their own rules (section 6.4).

Season findings:

| Code | Condition |
|---|---|
| `season-identity-unavailable` | No series TVDb ID, or season number < 0. |
| `season-series-type-unsupported` | `seriesType` is missing, unknown, or `anime`. |
| `season-storage-unknown` | No owned files, a non-positive or unknown size, or `StoredBytes(n) <= 0`. |
| `season-file-spans-seasons` | `SharedFiles(n)` is not empty. |
| `season-airing-unknown` | Any episode in the season has no air date. |
| `season-airing-future` | Any episode in the season airs in the future, whether or not it has a file. |
| `season-addition-unknown` | Series-added time or any owned file's added time is unknown or in the future. |
| `season-watch-unavailable` | The season aggregate is missing (section 7). |

### 6.2 Protection (vetoes)

`SeasonProtectionEvaluator` first runs `SeriesProtectionEvaluator` on the series input **unchanged**, removes the
protection exclusions named below by their raw series codes (`series-has-protected-season` always, and the D14 set when
that mode is on), and copies every remaining finding to the season, prefixed `series-` (for example
`protected-person` becomes `series-protected-person`). The prefix is applied only after exclusion. New series vetoes,
such as 03's `recently-requested` and 04's `protected-import-list`, are inherited the same way. It then adds season
vetoes:

| Code | Condition |
|---|---|
| `protected-season` | An active `Season` rule matches the series TVDb ID and season number. |
| `season-specials-protected` | `SeasonNumber == 0` and `ProtectSpecialsFromSeasonCleanup` is on. |
| `season-airing-grace` | The season's latest aired episode is within `LatestAiringGracePeriod`. This is redundant while the series-wide grace applies, and is kept so that D14 can drop the series-wide one. |
| `season-addition-grace` | The season's effective added time is within `RecentlyAddedGracePeriod`. |

Under D14 (`SeasonCandidatesInActiveSeries` on, PR 6 only), the series codes `continuing-series`, `latest-airing-grace`,
and `latest-addition-grace` (`SeriesEvaluator.cs:67-74`) join the exclusion list and are **not** copied.
`season-airing-grace` and `season-addition-grace` (above) replace the two graces, and these are added in place of the
continuing veto:

- `season-latest`: the highest-numbered regular season (`> 0`) is protected.
- `season-has-unaired`: any season that has an unaired or undated episode is protected.

Explicit rules (Series, Manual, Person, Company, SonarrTag, Season) are copied in every mode.

**Whole-series deletion change:** `SeriesProtectionEvaluator` gains a match for the `Season` kind: any active Season rule
whose TVDb ID matches the series. The finding is `series-has-protected-season`, with the message "A protected season
blocks whole-series deletion." `TvStorageRecommendationWorkflow.HasCurrentProtection` (`TvRankingServices.cs:208`) gets
the same match.

This series finding is on the protection exclusion list in every mode: `SeasonProtectionEvaluator` does **not** copy
`series-has-protected-season`, and `protected-season` replaces it. Otherwise protecting season 2 would also block
seasons 1 and 3. A season is vetoed by a Season rule only through `protected-season`, which needs the exact (TVDb ID,
season number) match.

The complete exclusion list is therefore, in raw series finding codes as the series evaluators produce them:
`storage-unknown`, `airing-unknown`, `airing-future`, and `addition-unknown` (section 6.1); `series-has-protected-season`;
and, under D14 only, `continuing-series`, `latest-airing-grace`, and `latest-addition-grace`. It is defined once, as a
constant of raw codes in `Cleanarr.Domain.Television`, and both the season evaluators and season revalidation (section
11.3) match it against unprefixed series findings, before any `series-` prefix is added.

### 6.3 Season protection rules

- `TvProtectionKind.Season` and `SeriesProtectionKind.Season` are appended **last** to both enums, preserving the ordinal
  cast at `TvMapping.cs:33`. A test asserts that the two enums have the same names in the same order.
- `TvProtectionRule`, `TvProtectionEntity`, and `SeriesProtectionRule` gain `SeasonNumber` (`int?`). `ExternalId` is the
  series TVDb ID.
- `TvRankingSettingsService.SaveProtectionRuleAsync` validation: `Season` requires `SeasonNumber >= 0` and no role. Every
  other kind requires `SeasonNumber == null`.
- `TvProtections` has a non-unique lookup index on `(IsActive, Kind, ExternalId)` (`TvEntityConfigurations.cs:54-59`).
  `TvProtectionRepository.SaveAsync` finds an existing rule by its `Id` only (`TvProtectionRepository.cs:36-41`), so a
  second Season rule for another season of the same series is a new row and never overwrites the first. The index gains
  `SeasonNumber` for lookup. Nothing prevents duplicate rules today, and duplicates are harmless because any match vetoes.
- The season row in `/ranking/tv` gets a "Protect season" action, like the existing series action.

### 6.4 Scoring

Season rules mirror the series rules but read season data, with their own IDs, weights, and caps:

| Rule ID | Input | Notes |
|---|---|---|
| `tv-season-episode-plays` | Season plays | Cap `SeasonEpisodePlaysNormalizationCap` (default 10). |
| `tv-season-distinct-viewers` | Season distinct viewers | Cap `SeasonDistinctViewersNormalizationCap` (default 5). |
| `tv-season-watch-recency` | Season last watched | It reuses `NoPlaysNormalizedValue` and `MaxTimeSinceLastWatchedForNormalization`. O7 asks whether these need season copies. |
| `tv-season-time-since-added` | Season effective added | It reuses `MaxTimeSinceAddedForNormalization`. |
| `tv-season-storage-impact` | Season owned bytes | Cap `SeasonStorageImpactNormalizationCapBytes` (default 20 GB). |
| `tv-season-audience-rating` | **Series** TMDb rating | It is labelled "Series audience rating" in explanations. Per-season TMDb ratings are out of scope (O7). |

- A guard like the one at `SeriesEvaluator.cs:124-142` validates `SeasonWatchAggregate`. Any rule that cannot evaluate
  produces a scoring finding and a null total, as today.
- Season scores are comparable only with other season scores. The UI never sorts seasons and series in one list.
- `SeriesPolicy` gains `Season` (a `SeasonPolicy` record). It holds `EnableSeasonCandidates`,
  `ProtectSpecialsFromSeasonCleanup`, `SeasonCandidatesInActiveSeries`, the three caps, and
  `RuleSettings: IReadOnlyList<SeriesRuleSetting>`. `SeasonPolicy.Validate` checks that each of `SeasonRuleIds.All`
  appears exactly once and nothing else does, independently of `SeriesRuleIds`. It runs after the per-ID read-time
  normalization in section 8.2, so an unknown stored season rule ID fails validation (X7).

## 7. Season watch aggregation

### 7.1 Attribution

`TvWatchAggregator` keeps its series resolution exactly as it is. Season attribution is a second pass over the rows
already resolved to a series:

1. `TautulliEpisodeHistoryRecord` gains `ParentRatingKey`, `ParentMediaIndex`, and `MediaIndex` (all `int?`, using
   `TautulliNullableIntConverter`). The client does **not** reject rows that lack them. A row missing these fields stays
   valid for series aggregation, as today.
2. For a resolved series, every in-window row must have `ParentMediaIndex >= 0` and `MediaIndex >= 0`, and
   `(ParentMediaIndex, MediaIndex)` must name an episode Sonarr has in that series (any episode, with or without a file).
   Otherwise the series gets `watch-season-unresolved`, and **every** season aggregate of that series is unavailable.
3. If step 2 passes, the series must also pass the numbering-agreement check (section 7.2). Otherwise the series gets
   `watch-season-numbering-unverified`, and every season aggregate is unavailable.
4. If both pass, each season's aggregate is computed over its rows, already deduplicated by row ID
   (`TvWatchAggregator.cs:59`):
   - plays = the row count
   - distinct viewers = distinct `UserId` values
   - last watched = the latest row date
   - window start and as-of time = the series values
5. A season with no rows, in a series whose aggregate is available, has **zero plays**, meaning no plays in the complete
   window, as for series. A series with zero resolved rows needs no numbering check, and all its seasons are zero.

The new findings are series-scoped `watch-*` findings, but they do not affect the series row's own eligibility. They are
stored with the season rows only, so that whole-series ranking behaves exactly as today.

### 7.2 Numbering agreement

Plex may order a show by TVDb, TMDb, absolute, or DVD numbering. Tautulli reports Plex's numbers, and nothing in the
APIs read so far exposes which ordering a show uses. Cleanarr therefore proves agreement from the libraries themselves.
For each Plex show key `k` resolved to the series, in a series that has at least one resolved row and at least one season
that could still be a candidate:

1. `get_children_metadata(k, "show")` returns the seasons. For each season, `get_children_metadata(seasonKey, "season")`
   returns the episodes (T3). Together they give `P_k = {(season, episode)}`. These calls are bounded by the number of
   seasons, and run only for series that need them.
2. Let `S_all` be all of Sonarr's `(season, episode)` pairs and `S_files` those with a file.
3. Agreement requires both:
   - `P_k` is a subset of `S_all` for every `k`. Every Plex episode exists in Sonarr under the same numbers.
   - `S_files` is a subset of the union of all `P_k`. Every stored Sonarr episode is in Plex under the same numbers.
4. If any call fails, is truncated, returns a child whose parent does not match, or returns a non-numeric index, the
   result is **unverified**, not agreed.

A different season ordering changes how many episodes each season has, so it fails one of the two subset checks.
Episodes swapped within a season do not affect season attribution. Plex scan lag right after an import fails closed,
and the addition grace protects those files anyway.

Residual risk, accepted and documented: history rows for episodes already gone from Plex are attributed by the
`parent_media_index` recorded at play time (T5). If the show's ordering was changed in Plex after those plays, the check
validates today's ordering, not the historical one. O6 offers a stronger check through episode TVDb GUIDs (T4).

### 7.3 Rules for unavailable data

| Situation | Series row (unchanged) | Every season of the series |
|---|---|---|
| History unavailable, truncated, or changing during paging (`TautulliClient.cs:199-247`) | `watch-history-unavailable` | Carried; unavailable |
| Series history unresolved or ambiguous (`watch-identity-unresolved`) | Unavailable | Carried; unavailable |
| A resolved row has no season or episode index, or names an episode Sonarr lacks | Available | `watch-season-unresolved`; unavailable |
| Numbering not proven to agree | Available | `watch-season-numbering-unverified`; unavailable |
| Agreement proven; season has no rows | Available | Zero plays in a complete window |

An unavailable aggregate is never zero. `SeasonWatchAggregate` is null, and the scoring guard turns that into a scoring
finding and a null total. The season is then not recommendable, and `season-watch-unavailable` blocks deletion.

### 7.4 Privacy

Only aggregate counts and dates are persisted, as for series. No user ID, user name, or per-row data is stored. Plex
season and show rating keys are used during the run and are not persisted.

## 8. Application and persistence changes

### 8.1 Ranking workflow

- Season evaluation runs inside `TvRankingWorkflow.RunAsync` after series evaluation, only when
  `EnableSeasonCandidates` is on (default off). With it off, nothing new runs, and no Tautulli children calls are made.
- A new `TvSeasonInputBuilder` derives season inputs (section 5.2). `ITvWatchAggregator.GatherAsync` returns season
  aggregates and season findings next to the series ones (a new `TvWatchResult.Seasons` member).
- A new progress phase, `EvaluatingSeasons`, is appended to `TvRankingProgressPhase`. Its numeric value and the phase
  total are assigned in merge order with designs 03, 04 and 05 (X8). No code or test here hard-codes either; tests
  compare against the enum member and the tracker's own total.
- Season evaluation adds no TV source. A failed or truncated Tautulli children-metadata call becomes the per-series
  finding `watch-season-numbering-unverified`, not a `RankingRunSourceFailure`, so `TvRanking.razor` `FailureAffects`
  needs no change. If a later change records it as a source failure, it uses one constant for the failure source and
  the timestamp key, and extends `FailureAffects` by that key (X8).
- `ITvRankingStore.CompleteRunAsync` takes an extra `IReadOnlyList<TvSeasonRankingItem>` and writes both lists in its one
  transaction. Validation: every season row's `(SonarrId)` has a series row in the same run, `(SonarrId, SeasonNumber)` is
  unique, and the policy version matches the run.
- New queries: `GetSeasonSnapshotsAsync(runId)` and `GetSeasonSnapshotAsync(runId, sonarrId, seasonNumber)`.

### 8.2 Policy persistence

- `TvPolicyEntity` gains these columns: `EnableSeasonCandidates` (false), `ProtectSpecialsFromSeasonCleanup` (true),
  `SeasonCandidatesInActiveSeries` (false), and the three season caps.
- A new `TvSeasonRuleWeights` table is keyed by `(PolicyVersion, RuleId)`, like `TvRuleWeights`.
- Older policy versions get the season defaults without rewriting them (X7). The new columns have database defaults
  that match the table above. `TvPolicyRepository.ToSettings` normalizes the stored `TvSeasonRuleWeights` rows **per
  rule ID**, the same rule design 05 (section 6.4.2) applies to its new series rule:
  - each ID in `SeasonRuleIds.All` that has no stored row is appended **disabled**, with weight 1 and the default
    display name. A version stored before this migration therefore loads with every season rule disabled.
  - an **unknown** stored season rule ID is not dropped. It reaches `SeasonPolicy.Validate`, which fails, so a
    downgraded or corrupted database fails closed.
  - the repository never writes back, and the version number does not change.
- Series behavior of old versions is unchanged, and season candidates stay off. When the admin turns on
  `EnableSeasonCandidates` from a normalized version, the settings form shows the season rules disabled, and saving
  creates a new version with whatever the admin enables. A newly created policy (no stored version) uses the defaults in
  section 13, with every season rule enabled.
- `TvPolicySettings` gains the same fields. `TvPolicyRepository.ToSettings` (`TvPolicyRepository.cs:100`) loads
  `TvSeasonRuleWeights` separately.

### 8.3 Snapshot tables (all additive)

| Table | Key | Columns |
|---|---|---|
| `TvSeasonSnapshots` | `(RunId, SonarrId, SeasonNumber)`, FK to `TvSnapshots (RunId, SonarrId)` | `SeriesTvdbId`, `Position`, `StoredFileCount`, `StoredEpisodeCount`, `StoredBytes`, `LatestAiredUtc`, `LatestAddedUtc`, `EpisodePlays`, `DistinctViewers`, `LastWatchedUtc`, `WatchWindowStartUtc`, `PolicyVersion`, `EvaluatedUtc`, `IsEligible`, `IsProtected`, `TotalScore` |
| `TvSeasonSnapshotFindings` | `+ (Stage, Position)` | `Code`, `Message` |
| `TvSeasonSnapshotContributions` | `+ Position` | the same columns as the series contributions |
| `TvSeasonSnapshotFiles` | `+ EpisodeFileId` | `SizeBytes` |
| `TvSeasonSnapshotEpisodes` | `+ EpisodeId` | `EpisodeFileId` (nullable) |

- Source timestamps are not duplicated. A season row's Sonarr, TMDb, and Tautulli as-of times are those of its series
  row (`TvRankingRepository.cs:334-336`).
- No path, relative path, or episode title is stored. The Sonarr DTOs do not declare `path` or `relativePath`, so they
  are never deserialized.
- The new entity types join the general list in `EntitySafetyTests` (`EntitySafetyTests.cs:15-45`).
- `TvRunEntity` gains nullable diagnostic count columns for section 14: `DiagSeasonsNumberingOnly`,
  `DiagSeasonsSharedFileOnly`, `DiagBytesSingleSeasonOrDaily`, and `DiagSeasonsPlaysInOneEpisode`. They hold aggregate
  counts and bytes only, and are null when season candidates are off.

### 8.4 Merge order with item 5

Historical: item 5 was closed on 2026-12-05 and none of its code will land, so this section no longer constrains any
season change. It is kept as the record of the original plan.

Item 5 (TV critic scoring) appends `tv-critic-rating` to `SeriesRuleIds.All`, adds policy and snapshot columns, and adds
the `AddTvCriticRating` migration. That hits the same `Validate` count check (`SeriesPolicy.cs:76`), which item 5 meets
with read-time normalization, and the same EF model snapshot. Recommendation: item 5 lands first, because the roadmap says
item 6 depends on stable TV scoring. PR 2 here then rebases and regenerates its migration on top. If PR 2 lands first,
item 5 still normalizes its own rule at read time, as its design says. Season rules are in a separate list, so neither item changes the
other's rule count.

## 9. Storage preview

- `TvStorageRecommendationWorkflow` gets a season counterpart, `RecommendSeasonsAsync(seasonSnapshots, seriesSnapshots,
  policy)`. It runs the same withholding checks:
  - storage measured, fresh, and valid
  - policy version unchanged
  - sources fresh, using the series row's timestamps
  - no protection rule updated after the run, including Season rules
- Candidates are season rows with `CanRecommend` and no current protection. Current protection covers series rules and
  Season rules. Selection uses a new `SeasonRecommendationSelector`: score descending, then `(SonarrId, SeasonNumber)`.
  It accumulates `StoredBytes` until the deficit is met.
- **Disjointness guard:** before selection, the workflow checks that no episode file ID appears in two candidate seasons
  (from `TvSeasonSnapshotFiles`). If any does, the season preview is unavailable with "Season file ownership is
  inconsistent; refresh TV ranking." This should be unreachable by D2, so reaching it is a defect signal, not a normal
  path.
- **Alternatives:** the overview returns both previews. The page shows one at a time through a toggle
  ("Whole series" / "Seasons", default "Whole series"). Each says "This is an alternative to the other preview, not
  additional savings." No code path sums the two.
- **After a deletion (D17):** both previews exclude any series that has a deletion attempt (whole series or any of its
  seasons) that is either:
  - still `Pending`, whatever its age and `DeleteRequestSent` value, because it may still send, or may already have
    sent, a DELETE; or
  - completed with `DeleteRequestSent` and a `CompletedUtc` after the snapshot run's start.

  The key is not `AttemptedUtc`. The auditor stamps it when the attempt starts (`DeletionAuditor.cs:45`), before the
  lock wait and revalidation, so an attempt that started before the run could still delete during or after the run's
  Sonarr read (section 11.7). Under X4 the flag means a file or series DELETE was sent, so a completed attempt that
  only unmonitored episodes, which changes no bytes, does not exclude, and neither does a `Busy` or other refusal
  written straight as final. A completed attempt stops excluding at the next TV run that starts after its
  `CompletedUtc`. A stuck `Pending` row never completes, so a new ranking does not clear it: it keeps excluding its
  series until it is reviewed. Design 08 PR 2, which adds the review row after this item lands, extends this query to
  drop reviewed rows; until then a stuck `Pending` row keeps excluding, which can only remove candidates. The preview
  states "N series changed by deletions since this ranking are excluded; refresh TV ranking." for completed attempts,
  and, separately, "N series have a deletion attempt with no recorded outcome; check them on /deletions." for
  `Pending` ones. This needs a new
  `IDeletionAuditHistory.GetSentSinceAsync(DateTimeOffset since, DeletionMediaKind[] kinds)`, called with `Series` and
  `Season`, which returns the Sonarr series IDs matching either condition. It also fixes the existing case where a
  deleted series stays in the series preview until the next run.
- The exclusion lives **inside** `TvStorageRecommendationWorkflow.RecommendAsync` (and `RecommendSeasonsAsync`), not in
  the page or the overview service, so automation, which calls `RecommendAsync(snapshots, policy)` directly (design 08
  section 8.2, step 8), inherits it. The run start is `snapshots.Min(s => s.EvaluatedUtc)`, the value the workflow already
  uses for the protections-changed check (`TvRankingServices.cs:149`): every snapshot's `EvaluatedUtc` is the run's
  `StartedUtc` (`TvRankingWorkflow.cs:37`, `SeriesEvaluator.cs:311`), which precedes the run's Sonarr read.
- **Volume mode (design 07):** in v1 the season preview is **withheld** whenever volume mode is configured, with
  "Season previews are not available when storage volumes are configured." (the fixed reason in design 07 section 8.6).
  Per-volume season allocation is not designed. The D17
  exclusion applies to design 07's per-volume TV branch (`TvStorageRecommendation.Volumes`) as well: a changed series
  is excluded from every group's preview, and the exclusion count is shown per volume group in volume mode and once
  for the page in single-path mode (matching design 07 section 8.6). Whichever of this PR 3
  and design 07's TV workflow PR lands second applies the exclusion to the other branch.

## 10. UI changes

### 10.1 `/ranking/tv` (read-only parts, PR 2 and PR 3)

- Each series' details panel gets a **Seasons** table: season number, status chip (Recommendable, Protected, Ineligible,
  Not scored), score, reclaimable bytes, plays, distinct viewers, last watched, and expandable findings and
  contributions.
- Specials show as "Specials (season 0)". With the default policy, their chip is Protected
  (`season-specials-protected`).
- Where `watch-season-numbering-unverified` applies, the panel says "Plex and Sonarr season numbering could not be
  matched; season watch activity is unavailable for this series."
- A preview toggle (`MudToggleGroup`) sits above the recommendation panel. In season mode, the "Recommended" rank column
  shows season ranks inside each series' table, and the series table's rank column shows "-".
- When D17 applies to a series, its row shows "Changed by a deletion since this ranking; sizes are out of date", or,
  for a `Pending` attempt, "A deletion attempt has no recorded outcome; check /deletions". Its season delete actions
  stay available, including "Delete remaining files" and the delete of a **different** season of
  the same series. Each is revalidated against current Sonarr state, and owned file sets are disjoint, so deleting one
  season does not change what another season's snapshot describes. Only the previews exclude the series (section 9).
- The page header text "Review whole-series cleanup candidates" and the info alert (`TvRanking.razor:19` and `:35-38`)
  are updated to say that seasons can also be reviewed. Until PR 5 they must say that season deletion is not available.

### 10.2 Season delete dialog (PR 5)

The JavaScript `confirm` cannot carry a choice, so seasons use a new `SeasonDeleteDialog.razor` (`MudDialog`). It opens
only after a read-only **preflight** (section 11.3) succeeds, and it shows:

- The series label, the season number, and the owned file count and bytes as Sonarr reports them **now**. If these differ
  from the ranking, it says so.
- **Files:** "Sonarr deletes these files. A recycle bin is configured in Sonarr, so it moves them there." Or: "No recycle
  bin is configured in Sonarr, so the files are deleted permanently." Only the fact is shown, never the path. Season
  cleanup always removes files. There is no "keep files" option, because Sonarr's episode-file delete always deletes the
  file (S3).
- **Monitoring after deletion** (required radio group, nothing preselected):
  - "Unmonitor every episode in season N, so Sonarr does not download it again."
  - "Leave monitoring unchanged. Sonarr may download these episodes again."
- If Sonarr's "unmonitor deleted episodes" setting is on, a fixed note: "Sonarr is set to unmonitor deleted episodes,
  so it will unmonitor them even if you leave monitoring unchanged."
- If the latest audit entry for this season is `Incomplete` or `Pending`, a summary of it ("3 of 5 files deleted; 1
  outcome unknown"). The confirm button then reads "Delete remaining files".
- "Delete season files" stays disabled until a monitoring option is chosen. Cancel, closing the dialog, or a dropped
  circuit sends nothing.

The dialog returns a `SeasonDeletionRequest`:

```text
SonarrId, SeriesTvdbId, SeriesTmdbId, SeasonNumber, Trigger,
Monitoring (UnmonitorSeasonEpisodes | LeaveUnchanged),
ExpectedRecycleBinConfigured, ExpectedSonarrAutoUnmonitor
```

### 10.3 `/deletions`

- The Target column shows "Sonarr #id, season N" for season entries.
- A new outcome chip, **Incomplete** (warning color): "Some files were deleted and some were not, or an outcome is
  unknown."
- Details show the monitoring choice and a step summary ("Unmonitored 12 episodes; deleted 3 of 5 files; 1 failed; 1
  not attempted"). They also show the post-check result ("Sonarr still reports 2 of the targeted files", or "Post-check
  unavailable"). An expandable list shows each step: kind, file ID, size, state, failure category, and time. File IDs and
  sizes only; never paths.
- A `Pending` season entry reads: "The attempt stopped before its outcome was recorded. The steps below show which
  requests were sent. Check Sonarr."

## 11. Deletion flow

### 11.1 Services and client additions

- `ISonarrClient` gains:
  - `DeleteEpisodeFileAsync(int episodeFileId)`, returning `Deleted` or `NotFound` (404 only, S1, S18). Other errors are
    translated like `DeleteSeriesAsync` (`SonarrClient.cs:87-115`).
  - `SetEpisodesMonitoredAsync(IReadOnlyList<int> episodeIds, bool monitored)` (S5). The response must list exactly the
    requested IDs, each with `monitored == monitored`. Otherwise it throws `InvalidDataException`.
  - `GetMediaManagementSettingsAsync()`, returning
    `SonarrMediaManagementSettings(bool AutoUnmonitorPreviouslyDownloadedEpisodes, bool RecycleBinConfigured)` (S11,
    added in PR 1). The
    client reduces `recycleBin` to a non-empty check straight away. The string never leaves the client and is never
    logged.
  - `GetQueueForSeriesAsync(int seriesId)`, returning each queued item's nullable episode ID and season number (S17,
    added in PR 1).
- A new `ISonarrSeasonManagementService` in `Cleanarr.Application.Television`:
  - `GetDeletionPreflightAsync(sonarrId, seasonNumber)`: read-only. Returns current owned files and bytes, the two
    Sonarr settings, and the latest audit summary for the season.
  - `DeleteSeasonAsync(SeasonDeletionRequest, CancellationToken)`.
- The season service depends on design 08's shared `ISeriesDeletionRevalidator` (X1, 08 PR 1) for every series-level
  check. PR 5 adds one entry point to it, `RevalidateForSeasonAsync`, which runs the same body as the series path
  (identity, catalog ambiguity, ranking presence, current inventory and TMDb rebuild, ranked watch carried forward,
  `watch-stale`, and whatever designs 03 and 04 have added, such as the live Seerr fetch and the live list-coverage
  read). Instead of refusing on every finding, it removes the findings on the shared exclusion list, matched by raw
  series code (section 6.2), and refuses on the rest, then returns the revalidated current `SeriesScoringInput`, with
  the policy and rules it loaded, for the season-specific checks. The series path's behavior does not change. The
  season service has no series-level check of its own.
- No new lock. `DeletionAuditor` takes `DeletionTargetLocks` (design 08 PR 1, X5) for season attempts, keyed by library
  and series, exactly as it does for whole-series attempts.

### 11.2 Why these writes

| Option | Used? | Reason |
|---|---|---|
| `DELETE api/v3/episodefile/{id}`, one per file | Yes | Gives a per-file result. A 404 is explicit (S1). |
| `DELETE api/v3/episodefile/bulk` | No | No per-file result, and it throws when nothing matches (S2). |
| `PUT api/v3/episode/monitor` | Yes, when chosen | Touches only the listed episodes, can be repeated safely, and its response confirms the change (S5). |
| `PUT api/v3/series/{id}` for the season flag | No | It persists the object sent (S9). Cleanarr's DTO is partial, so this would overwrite fields. Only a raw-JSON round trip could do it safely (O3). |
| `POST api/v3/seasonpass` | No | The effect of `monitoringOptions` is unverified (S10). |
| `DELETE api/v3/series/{id}` | No | That is whole-series deletion, which is unchanged. |

### 11.3 Step by step

Step 1 is the auditor's. Steps 2 to 10 are revalidation. They run inside the auditor's revalidation delegate, so any
throw is audited as `Refused`, `IdentityChanged`, or `Failed`, and **nothing is sent**.

1. **Lock.** `DeletionAuditor` takes `DeletionTargetLocks` for (TV, `sonarrId`) before calling the revalidation
   delegate (X5). Contention waits up to the shared bounded timeout and then gives the distinct `Busy` refusal, audited
   with `DeleteRequestSent = false`. `Busy` is not a veto. The lock is held until the final audit write (step 15) and
   released in a `finally` block.
2. **Request checks.** `SeriesTvdbId > 0` and `SeasonNumber >= 0`, or `DeletionIdentityChangedException`.
3. **Series-level revalidation (shared).** Record `RevalidationStartedUtc` from the clock first; the step rechecks and
   the duration cap in step 13 are measured from it. Then call `ISeriesDeletionRevalidator.RevalidateForSeasonAsync`
   (section 11.1). It loads the current TV policy and active rules, records `RevalidationPolicyVersion`, loads the
   latest completed TV run and its series snapshot, reads the Sonarr catalog (same TVDb ID, and the same TMDb ID when
   both are known, or `DeletionIdentityChangedException`), applies the catalog ambiguity check, rebuilds the series
   input from current Sonarr episodes and files and TMDb metadata, carries the ranked series watch forward, and runs
   every series-level check that the series path runs, including 03's live Seerr fetch and 04's live list-coverage
   read once those land.
   Every series eligibility and protection finding outside the shared exclusion list is a refusal reason. This step is
   the same code as whole-series revalidation, not a copy of it. It returns the revalidated series input and the policy
   and rules it loaded, so the later steps use the same policy version.
4. **Season policy.** If `EnableSeasonCandidates` is off in that policy, refuse: "Season cleanup is disabled in the TV
   policy."
5. **Season ranking.** From the same run, load the season snapshot for `(sonarrId, seasonNumber)`, including the
   snapshot file and episode IDs. Fill the audit title, season number, and ranking (run, policy version, score,
   contributions). If the season row is missing, refuse with `ranking-missing`.
6. **Season input.** Derive the season input (section 5.2) from the revalidated series input that step 3 returned. Sonarr
   is not read again for this. Carry the ranked **season** watch aggregate and its `watch-*` findings forward, as
   `WithRankedWatch` does for the series.
7. **Season re-evaluation.** Run only the season-specific parts of the season evaluator (the season findings in
   section 6.1 and the season vetoes in section 6.2) with the current policy and rules. Every finding becomes a refusal
   reason. Add a season-level equivalent of `watch-stale`. PR 6c adds a live watch recheck after step 8 (section
   11.9 and O5): Tautulli plays of the season since the ranking or in progress, or activity or history that cannot be
   read or attributed, refuse.
8. **Race checks** (section 11.9). Refuse with `season-files-changed`, `season-episodes-changed`,
   `season-download-queued`, or `season-already-clean` as they apply.
9. **Sonarr settings.** Read media-management settings. If either value differs from the request's expectation, refuse
   with `sonarr-settings-changed: The Sonarr recycle-bin or unmonitor setting changed after confirmation; confirm
   again.` If they cannot be read, refuse with `sonarr-settings-unavailable`.
10. **Plan.** Build the ordered steps:
    - When `Monitoring == UnmonitorSeasonEpisodes`: one `UnmonitorEpisodes` step covering **every** current episode in
      the season, with or without a file.
    - One `DeleteEpisodeFile` step per current owned file, in ascending file ID order. The in-memory plan keeps each
      file's revalidated episode IDs for the step recheck (step 13.1). They are not stored.
11. **Session gate.** `IDeletionSessionGate.EnsureActiveAsync`, after revalidation and before the write-ahead, exactly
    as today (`DeletionAuditor.cs:54`). It is called **once per season attempt**, not between steps (O4).
12. **Write-ahead.** The auditor registers the attempt in `ILiveDeletionAttempts` (design 08 PR 1, X4) just before this
    write, and removes it only after step 15, so the stuck-Pending timer never fires on an attempt that is still
    running. One transaction inserts the `Pending` entry (with `DeleteRequestSent = false`) and every step row as
    `Planned`. If it fails, `DeletionAuditUnavailableException`, and nothing is sent.
13. **Execute the steps in order.** For each step:
    1. **Stop checks**, in this order, before anything is written for the step. When one stops the attempt, this and
       later steps become `NotAttempted` with the category given, and step 14 follows.
       - If the caller's token is cancelled, stop with category `Cancelled`.
       - **Step recheck**, for a `DeleteEpisodeFile` step only. Revalidation runs once, and each file DELETE can take
         up to the client timeout, so without this check the last DELETE could run many minutes after the conditions
         it was confirmed under. The recheck is cheap and targeted, not a full revalidation (O11):
         - The current TV policy version still equals `RevalidationPolicyVersion` (season settings are part of the TV
           policy version), and no active TV protection rule has `UpdatedUtc` at or after `RevalidationStartedUtc`.
         - Sonarr still reports the file in that series (`GET api/v3/episodefile?seriesId=`), with `seasonNumber`
           equal to the season or null, and the series' episodes (`GET api/v3/episode?seriesId=`, S6, read **without**
           a season filter) still reference it from exactly the episode IDs in the plan, all in that season. The read
           is unfiltered so that an episode of another season that now points at the file (a cross-season file, D2)
           fails the check. Both reads are needed, because a file resource has no episode IDs (S7).
         - A failed condition stops with the new category `ConditionsChanged` and the reason
           `season-changed-during-attempt`. A failed or truncated read stops with the auditor's usual category for
           the exception (`ServiceUnavailable`, `Timeout`, or `InvalidResponse`). The reads use the caller's token;
           they send nothing.
       - **Duration cap**, for every step, checked last so that it is the final check before the `Planned -> Sent`
         write. If more than `SeasonAttemptMaxDuration` (a code constant, proposed 10 minutes, not configuration) has
         passed since `RevalidationStartedUtc`, stop with the new category `TimeLimitReached` and the reason
         `season-attempt-time-limit`. No step is therefore sent more than 10 minutes after revalidation began, and a
         sent step ends within the client timeout (100 s, the `HttpClient` default, because
         `SonarrServiceCollectionExtensions.cs` sets none).
    2. Conditional update `Planned -> Sent`. For the **first** `DeleteEpisodeFile` step, the same transaction also sets
       the entry's `DeleteRequestSent` from false to true (one way, never cleared). An unmonitor step never sets it. If
       that write fails, do not send. Mark the rest `NotAttempted` best-effort, and stop with category
       `AuditUnavailable`.
    3. Send the request with `CancellationToken.None`, so a request is never abandoned half-sent by Cleanarr. The
       `HttpClient` timeout still applies.
    4. Classify the result:
       - success -> `Succeeded`
       - 404 on a file -> re-read the series' episode files (`GET api/v3/episodefile?seriesId=`). The file is absent ->
         `AlreadyAbsent`. The file is present, or the read fails -> `Failed` (`InvalidResponse`).
       - HTTP error, 409 included -> `Failed` (`ServiceUnavailable`)
       - timeout, connection reset after sending, or an unreadable response -> `Unknown`
    5. Conditional update `Sent -> result`. If that write fails, the step stays `Sent`, which means unknown. **Stop.**
       Cleanarr must not keep writing to Sonarr when it can no longer record what it did.
    6. If the result is not `Succeeded` or `AlreadyAbsent`, stop. The remaining steps become `NotAttempted`.
14. **Post-check** (best-effort, read-only). Re-read the series' episode files. Record `PostCheckRemainingFileCount`
    (targeted file IDs Sonarr still reports) and `PostCheckNewFileCount` (owned files in the season that were not in the
    plan, because they were imported during the attempt). If the read fails, both stay null.
15. **Complete.** `CompleteAsync(id, outcome, category, summary)` with the outcome from section 12.3. If that write fails,
    the entry stays `Pending`. The steps still show what happened. The auditor then leaves `ILiveDeletionAttempts` and
    releases `DeletionTargetLocks`.
16. **Return** a `SeasonDeletionResult` to the page: outcome, counts, and post-check. Only the cases that stop before
    the write-ahead throw, as for series: `Refused` and `IdentityChanged` from steps 1 to 11, a source failure during
    revalidation (audited `Failed`, with its original exception), and audit-unavailable. The page can therefore tell
    "nothing sent" from "partly applied". A stop in step 13, including a step recheck or the duration cap that ends
    the entry `Refused` (section 12.3), is returned in the result, not thrown, because a step may already have been
    sent.

### 11.4 Why the order is unmonitor first, then delete

When step `k` fails:

| Order | State if step k fails | Harm |
|---|---|---|
| **Unmonitor -> delete (chosen)** | The episodes are unmonitored, and files `k..m` are still on disk. | Low and reversible: re-monitor in Sonarr, or retry the delete. If unmonitoring itself fails, nothing is deleted. |
| Delete -> unmonitor | Files are deleted, and the episodes are still monitored. | Sonarr can grab the season again, which undoes the cleanup and uses bandwidth and space. It cannot be undone by re-running. |

When the admin chose "leave unchanged", there is no monitoring step, and the order question does not arise.

### 11.5 Stop rules and unknown outcomes

- There is no retry inside an attempt. The Sonarr `HttpClient` has no retry handler (`SonarrServiceCollectionExtensions.cs:21`),
  and `src` has no resilience, Polly, or `ConfigureHttpClientDefaults` registration that could add one. PR 4 adds a test that a failing DELETE is sent exactly once, using simulated HTTP that counts requests.
- `Unknown` (timeout or interrupted) stops the attempt. Sonarr may still apply that request later. A later attempt sees
  the true state through revalidation.
- A 409 (missing root folder, S3) is `Failed` and stops the attempt. It would repeat for every file.
- A failed step recheck or the duration cap (step 13.1) stops the attempt before that step is written or sent. A step
  already sent is never stopped mid-request.
- A 404 is `AlreadyAbsent` only after a confirming list read (step 13.4). That stops a broken proxy path, which answers
  404 to everything, from being recorded as a successful cleanup.

### 11.6 Idempotent retry

- A retry is a **new attempt**. It needs explicit confirmation and passes every revalidation step again, against current
  Sonarr state.
- Files already deleted are absent from Sonarr's inventory, so they are never planned again. A file whose earlier
  DELETE was `Unknown` is either absent (not planned) or present (planned once more). A repeated
  `DELETE episodefile/{id}` cannot remove anything other than that file. If the earlier request did complete, the repeat
  gets a confirmed 404 and is recorded as `AlreadyAbsent`.
- The unmonitor step sets an absolute value, so repeating it is harmless.
- Two attempts on the same series cannot run at once (D15, `DeletionTargetLocks`), whether season or whole-series,
  manual or automated. Within one attempt, each step is sent at most once: the `Planned -> Sent` update is conditional,
  and the executor sends only after it returns one updated row.
- Revalidation allows the current owned set to be a **subset** of the ranked set (section 11.9). A retry after an
  `Incomplete` attempt therefore does not need a new ranking, as long as the ranking is fresh.

### 11.7 Concurrency

- `DeletionTargetLocks` (X5) serializes every attempt on one series (season or whole-series, any trigger) across
  circuits, from before revalidation to the final audit write. Attempts on different series run independently: their
  owned files are disjoint, and each revalidates against current Sonarr state. This item adds no lock and does not
  change whole-series locking.
- The per-circuit `_deleteInProgress` gate stays. It stops a double click from opening a second dialog.
- TV ranking is not blocked. A run that reads Sonarr during a deletion records real, partial state, and section 9
  excludes that series from previews anyway: the attempt is still `Pending` during the run, or completes after the
  run's start, even when it started before the run.
- Cleanarr runs as one process with one SQLite database. Running several instances is not supported, and the lock does
  not try to cover it.

### 11.8 Session gate and bulk deletion

- Single-row season deletion: one gate check per attempt (step 11).
- Bulk season deletion (PR 6): one attempt per season, each with its own gate check, as for series. The bulk loop
  stops at the **first** attempt whose outcome is `Incomplete`, `Failed` with `DeleteRequestSent`, or `Pending`.
  Sonarr is then in a state the admin should look at before more writes. A `Refused` (including `Busy`) or
  `IdentityChanged` attempt does not stop the loop. As built (PR 6a): an attempt whose outcome could not be recorded
  also stops it, because its entry stays `Pending`; every thrown attempt (refused, busy, identity changed, audit
  unavailable, a source failure during revalidation) stopped before its write-ahead, so it does not stop the loop.
- Accepted residual risk, extending the one in AGENTS.md: if the session ends while a season's steps are running, the
  remaining files of that season are still deleted, because the admin confirmed the whole season while signed in. The
  next season in a bulk action is refused.

### 11.9 Races with Sonarr

| Race | Detection | Result |
|---|---|---|
| A file is imported or upgraded into the season after ranking | A current owned file ID is not in `TvSeasonSnapshotFiles` | Refuse `season-files-changed: Sonarr has files in this season that the ranking did not see; run TV ranking again.` |
| Episodes are renumbered or moved between seasons after ranking (metadata refresh) | A current owned file's episode IDs are not all in `TvSeasonSnapshotEpisodes`, or a ranked episode is now in another season | Refuse `season-episodes-changed`. |
| Files were removed since ranking (an earlier attempt, or the admin) | The current owned set is a strict subset of the ranked set | Allowed. Fewer files are deleted. The audit records the planned set. |
| No owned files remain | The current owned set is empty | Refuse `season-already-clean`. Nothing to do. |
| Downloads are queued for the season | The queue (S17) has an item for an episode in the season, an item whose season number is the season, or an item for the series with neither value | Refuse `season-download-queued: Sonarr is downloading episodes of this season.` If the queue cannot be read, refuse `season-queue-unavailable`. |
| A file is imported during the attempt | Post-check `PostCheckNewFileCount > 0` | The new file is not touched. The outcome is unchanged, and the entry and dialog say a new file arrived. |
| A file is upgraded or moved during the attempt, before its step | The step recheck (step 13.1) finds the file no longer reported, or referenced by other episodes | Stop with `ConditionsChanged`. This and later steps are `NotAttempted`. The new file is reported by the post-check. |
| A file is upgraded between its recheck and its DELETE | That file's DELETE gets 404, the list read confirms it is absent, and the new file is not in the plan | `AlreadyAbsent`. The new file is reported by the post-check. |
| A TV protection rule or the TV policy is saved during the attempt | The step recheck sees a policy version other than `RevalidationPolicyVersion`, or a rule with `UpdatedUtc` at or after `RevalidationStartedUtc` | Stop with `ConditionsChanged` before the next file step, whether or not the change would veto the season. A retry revalidates against it. |
| The series is deleted or re-added during the attempt | The step recheck finds the file gone, or the DELETE gets 404 and the list read fails or shows the files gone | A step already sent ends `AlreadyAbsent` or `Failed`. The attempt stops there, or at the next step's recheck with `ConditionsChanged`. |
| The attempt runs long (slow or timing-out requests) | `SeasonAttemptMaxDuration` has passed since `RevalidationStartedUtc` (step 13.1) | Stop with `TimeLimitReached`. A retry is a new, fully revalidated attempt. |
| Watch activity after the ranking | PR 6c (O5): revalidation reads Tautulli's current activity and then its episode history since the ranking's watch as-of time, resolves each show key against the series, and attributes the series' rows and live episode sessions to seasons with the ranking's numbering proof | A play of the season, finished or in progress, refuses `season-watched-since-ranking`. Activity or history that cannot be read refuses `season-watch-recheck-unavailable`; a show key or row that cannot be resolved or attributed refuses `season-watch-recheck-unresolved`. Plays of other seasons, and of shows proven to be other series, do not refuse. Whole-series deletion is unchanged: the freshness threshold applies. A play during the attempt itself is not rechecked (the step recheck stays cheap, O11). |

### 11.10 After a deletion

- The page removes nothing locally after a season attempt. It reloads the overview, so D17 marks the series and
  excludes it from both previews.
- The whole-series row keeps its ranked values and shows "Changed by a deletion since this ranking". Its whole-series
  delete stays available. Revalidation reads current Sonarr state, and deleting the remainder is never more than what
  was ranked.

### 11.11 Crash recovery

- A crash or restart during step 13 leaves an entry in `Pending`, with steps in `Planned`, `Sent`, or a final state.
  That is enough to know exactly which requests may have been applied: `Sent` steps and final steps. `Planned` steps were
  never sent.
- Nothing rewrites these rows at startup. The in-memory `DeletionTargetLocks` and `ILiveDeletionAttempts` entries are
  released by the restart, so the row is then a stuck `Pending` row by age alone (design 08 section 11.1). The next
  attempt for the season revalidates from Sonarr, and the dialog shows the earlier entry's summary.

## 12. Audit model

### 12.1 Schema changes

- `DeletionMediaKind` gains `Season`. `ManagerId` stays the Sonarr **series** ID. The DELETE targets file IDs, which the
  step rows record.
- `DeletionAuditOutcome` gains `Incomplete`. The full set is the shared model's (X4): `Pending`, `Deleted`,
  `Incomplete`, `Refused`, `IdentityChanged`, `Failed`.
- `DeleteRequestSent` gains a one-way `false -> true` conditional update, used only by the first file step (section
  11.3, step 13.2).
- `DeletionFailureCategory` gains `ConditionsChanged` (a step recheck failed) and `TimeLimitReached` (the duration cap
  passed), both from section 11.3 step 13.1. They are member names only, like every other category.
- `DeletionAuditEntity` and `DeletionAuditEntry` gain these nullable columns:
  - `SeasonNumber`
  - `MonitoringChoice` (`UnmonitorSeasonEpisodes` or `LeaveUnchanged`)
  - `SonarrAutoUnmonitor` (bool)
  - `RecycleBinConfigured` (bool)
  - `PostCheckRemainingFileCount`, `PostCheckNewFileCount`
- A new `DeletionAuditSteps` table:

  | Column | Notes |
  |---|---|
  | `AuditId`, `Position` | Key. FK to `DeletionAudits.Id`, cascade, like the reason and contribution tables. |
  | `Kind` | `UnmonitorEpisodes` or `DeleteEpisodeFile`. |
  | `EpisodeFileId` | For delete steps. |
  | `EpisodeCount` | For unmonitor steps. The episode IDs are not stored. |
  | `SizeBytes` | For delete steps, from the revalidated inventory. |
  | `State` | `Planned`, `Sent`, `Succeeded`, `AlreadyAbsent`, `Failed`, `Unknown`, `NotAttempted`. |
  | `FailureCategory` | `DeletionFailureCategory` names only. |
  | `UpdatedUtc` | |

- Every enum is stored as its member name, as today. There is no exception text, URI, path, or title per file. New
  entities join the general `EntitySafetyTests` list, and `DeletionAuditStepEntity` also joins the audit-specific
  `InlineData` list (`EntitySafetyTests.cs:79-81`).

### 12.2 Permitted transitions

| Row | From | To | How |
|---|---|---|---|
| Entry | (none) | `Pending` with all step rows `Planned` | One transaction (`AddWithStepsAsync`). |
| Entry | (none) | `Refused`, `IdentityChanged`, `Failed` with no steps | As today, best-effort. |
| Step | `Planned` | `Sent` | Conditional update `WHERE State = 'Planned'`. Exactly one row, or it throws. |
| Entry | `DeleteRequestSent = false` | `true` | In the same transaction as the first `DeleteEpisodeFile` step's `Planned -> Sent`, conditional on the entry still being `Pending`. Never cleared. |
| Step | `Sent` | `Succeeded`, `AlreadyAbsent`, `Failed`, `Unknown` | Conditional update `WHERE State = 'Sent'`. |
| Step | `Planned` | `NotAttempted` | Conditional update `WHERE State = 'Planned'`, best-effort. |
| Entry | `Pending` | `Deleted`, `Incomplete`, `Failed` | Existing `CompleteAsync`, extended to also set the post-check counts in the same update. Still exactly once. |
| Entry | `Pending` with `DeleteRequestSent = false` | `Refused` | The same `CompleteAsync`, only for a step-recheck or duration-cap stop (section 12.3), conditional on `DeleteRequestSent = false`. The same transaction inserts the one refusal reason row (`season-changed-during-attempt` or `season-attempt-time-limit`). Still exactly once. |

No other change is permitted. The repository enforces each transition with a single conditional `ExecuteUpdateAsync`,
like `DeletionAuditRepository.cs:87-94`. The `IDeletionAuditStore` summary is updated to list them.

### 12.3 Outcome rules

Let `D` be the delete steps and `M` the optional monitoring step. The rows are applied in order, and the first that
holds is the outcome:

| Outcome | Condition |
|---|---|
| `Refused` | The attempt stopped at a step recheck with `ConditionsChanged`, or at the duration cap with `TimeLimitReached` (section 11.3, step 13.1), and every step in `D` is still `Planned` or `NotAttempted`. `DeleteRequestSent` is false, so the row is resolved. `M` may have succeeded, which the steps show. A recheck that stopped on a failed read is not a refusal; it falls to `Failed` below. |
| `Deleted` | `M` (if any) is `Succeeded`, every step in `D` is `Succeeded` or `AlreadyAbsent`, and the post-check reports no remaining targeted file. A post-check that is unavailable does not downgrade it. |
| `Incomplete` | At least one step in `D` is `Succeeded`, `Unknown`, or still `Sent`, and the `Deleted` conditions do not hold. A step left in `Sent` (its result write failed) counts as `Unknown`: the request went out and its effect is not recorded. Either means the media may be partly deleted. An `Incomplete` entry always has `DeleteRequestSent = true`. |
| `Failed` | No step in `D` is `Succeeded`, `Unknown`, or `Sent`. That covers a monitoring step that failed or ended `Unknown`, or a recheck read that failed before the first file step, in which cases `DeleteRequestSent` stays false; and a first file that ended `Failed`, or a stop after only `AlreadyAbsent` files, in which cases it is true. `M` may have succeeded, which the steps show. |
| `Pending` | The final write never happened. The steps are authoritative. |

`FailureCategory` on the entry is the category of the step that stopped the attempt, or null. A recheck or cap stop
after a file DELETE was sent follows the `Incomplete` and `Failed` rows like any other stop. Only a `Refused` entry gets
a reason row (section 12.2); an `Incomplete` or `Failed` entry records the stop through its category alone.

`DeleteRequestSent` follows the shared model (X4): it is true only once a file DELETE has been sent, or was about to
be sent when the `Planned -> Sent` write for it committed. A season attempt whose only sent write was the unmonitor step
has `DeleteRequestSent = false`, because unmonitoring is reversible and changes no bytes. The step rows say exactly
which writes were sent. The `/deletions` page derives "files deleted" from the steps, never from this flag. The
existing single-request series and movie paths keep setting it at their pending write, which immediately precedes
their only DELETE, so its meaning is the same for every kind.

### 12.4 Unresolved attempts and review

These follow design 08 (X4), so automation and `/deletions` treat seasons like any other TV attempt:

- Unresolved attempts are a stuck `Pending` row (any `DeleteRequestSent` value), any `Incomplete` row, and a `Failed`
  row with `DeleteRequestSent = true`, with no review row. `DeletionMediaKind.Season` is included in every unresolved
  query. A TV filter means `Series` and `Season`.
- A `Failed` or `Refused` season row with `DeleteRequestSent = false` (only the unmonitor step was sent, or nothing) is
  resolved: no file was touched.
- Review resolutions are `ConfirmedDeleted`, `ConfirmedPartial`, and `ConfirmedNotDeleted`. `ConfirmedPartial` is for a
  season row where the admin has checked Sonarr and some, but not all, targeted files are gone. A review is a separate
  insert-only row; the audit entry itself is never rewritten.
- A successful "Delete remaining files" retry is a new entry. It does not resolve the earlier `Incomplete` or `Pending`
  row, which stays in "Needs review" until reviewed.
- Whichever of this PR 4 and design 08 PR 2 lands second reconciles the schema (outcomes, the `DeleteRequestSent` rule,
  the unresolved query, and the review resolutions) to this model. `ILiveDeletionAttempts` is not part of that
  reconciliation: it ships in design 08 PR 1 with `DeletionTargetLocks`, before PR 4 here (section 15).

### 12.5 Auditor changes

`DeletionAuditor` gains `ExecuteStepsAsync`:

```text
ExecuteStepsAsync(
    DeletionAuditContext audit,
    Func<Task<DeletionPlan>> revalidateAsync,     // steps 2-10; throws to stop
    Func<DeletionStep, Task> recheckStepAsync,    // step 13.1 recheck; throws to stop
    Func<DeletionStep, Task<DeletionStepResult>> executeStepAsync,
    Func<Task<DeletionPostCheck?>> postCheckAsync,
    CancellationToken cancellationToken)
```

- It keeps the existing guarantees: the session gate (`IDeletionSessionGate`) is inside the revalidation try, a stopped
  attempt is audited best-effort with its exception propagated, and write-ahead failure blocks.
- `DeletionPlan` carries `RevalidationStartedUtc`. Before each step's `Planned -> Sent` write, the auditor calls
  `recheckStepAsync` (for a `DeleteEpisodeFile` step) and then checks `SeasonAttemptMaxDuration` against it, in that
  order. A `DeletionRefusedException` from the recheck stops with `ConditionsChanged`; any other exception stops with
  its usual category (section 11.3, step 13.1).
- It runs in the same auditor core as `ExecuteAsync`, so it takes `DeletionTargetLocks` before `revalidateAsync` and
  releases it after the final audit write (X5), and it registers the attempt in `ILiveDeletionAttempts` for the whole
  multi-step duration (X4).
- It adds the step loop, the stop rules (including the step recheck and the duration cap), the one-way
  `DeleteRequestSent` update, and outcome computation.
- `ExecuteAsync` for movies and series is **unchanged** in this item (its lock comes from design 08 PR 1). Folding it
  into the step model later is possible, but would touch the two existing destructive paths for no safety gain now.

## 13. Configuration

- **No new `appsettings` keys.** Season cleanup is controlled by the versioned TV policy, so that a change is a new
  policy version and the deletion audit records the version that was revalidated.
- New policy fields, all on `/ranking/tv/settings` in a new "Season candidates" section:

  | Field | Default | PR |
  |---|---|---|
  | `EnableSeasonCandidates` | false | 2 |
  | `ProtectSpecialsFromSeasonCleanup` | true | 2 |
  | `SeasonEpisodePlaysNormalizationCap` | 10 | 2 |
  | `SeasonDistinctViewersNormalizationCap` | 5 | 2 |
  | `SeasonStorageImpactNormalizationCapBytes` | 20 GB | 2 |
  | Season rule weights and enabled flags | weight 1, enabled for a new policy; weight 1, disabled when appended to a stored version by normalization (section 8.2) | 2 |
  | `SeasonCandidatesInActiveSeries` | false | 6 |

- The monitoring choice is per action (dialog), not configuration. O2 asks whether a remembered preference is wanted.
  The recommendation is no.
- Supported series types (`standard`, `daily`) are fixed in code, not configurable.
- `SeasonAttemptMaxDuration` (proposed 10 minutes, section 11.3 step 13.1) is a code constant, not configuration.

## 14. Episode-level candidates: what would trigger them

Episode-level candidates are not designed here. PR 2 adds read-only diagnostic counts to the TV run record, so the
decision can rest on evidence. They are aggregate counts only, with no titles and no user data:

- seasons ineligible **only** because of `watch-season-numbering-unverified`
- seasons ineligible **only** because of `season-file-spans-seasons`
- bytes in `daily` series and single-season series
- seasons whose plays all fall in one episode, while the season would otherwise be recommendable

Reconsider episode-level candidates if, over at least two monthly reviews, either of these holds:

- a large share of otherwise eligible TV bytes (suggested: 25% or more) sits in single-season or `daily` series, where a
  season is effectively the whole series, or
- seasons with almost all plays concentrated in a few episodes hold a similar share.

An episode-level design would need:

- An episode file as the unit, not an episode: a multi-episode file is one candidate covering all its episodes.
- Episode-level watch correlation through the episode TVDb GUID from Tautulli `get_metadata` (T4) to Sonarr's episode
  `tvdbId` (S8), not through numbering.
- The step model from section 12 unchanged: one delete step, plus an optional unmonitor step.

## 15. PR breakdown

Every PR runs `dotnet build Cleanarr.slnx` and `dotnet test Cleanarr.slnx`. PRs that touch Razor components also run
`atom UiTestHeadless`. Each PR updates README.md and AGENTS.md for what it ships (section 16).

Prerequisite: design 08 PR 1 (shared revalidators, `DeletionTargetLocks`, and `ILiveDeletionAttempts`, X1, X4 and X5)
lands before PR 4 here, as the merged sequence in [`README.md`](README.md#merged-sequence) orders it. If it has not,
PR 4 waits for it. This item never adds a second lock, a second live-attempt registry, or a second series revalidation.
Design 08 PR 2 (the unresolved-attempt query and review) lands after this item in the merged sequence, so PR 4 here
does not depend on it.

### PR 1: Read-only source data (no behavior change)

- Sonarr: `SonarrEpisodeFile.SeasonNumber` (nullable, not `[JsonRequired]`), `SonarrSeries.SeriesType`,
  `GetMediaManagementSettingsAsync`, `GetQueueForSeriesAsync`. No write methods.
- Tautulli: `ParentRatingKey`, `ParentMediaIndex`, and `MediaIndex` on history rows, plus `GetChildrenMetadataAsync`
  with strict validation (positive keys, numeric indexes, matching parent).
- Recheck facts S1-S18 and T1-T6 against the owner's installed versions, and update section 3 of this document.

Acceptance:

- No ranking output changes. All existing tests pass unchanged.
- The recycle-bin string never leaves `SonarrClient`: a test asserts the returned type has no string member.

Tests (`Cleanarr.Integrations.Tests`, simulated HTTP):

- Field mapping.
- Missing or empty `parent_media_index` accepted as null.
- Children metadata rejecting a mismatched parent, a non-numeric index, and truncation.
- Media-management settings with an empty and a non-empty recycle bin.
- Queue paging.

### PR 2: Preview-only season ranking (no deletion, no season preview)

- Domain season models, evaluators, and rules (sections 5 and 6, without the Season kind and D14).
- Season watch aggregation and the numbering check (section 7).
- Policy fields, `TvSeasonRuleWeights`, and the migration with column defaults and per-ID read-time normalization of
  season rules (section 8.2, X7).
- Season snapshot tables, written in the same run transaction (section 8.3).
- `/ranking/tv` season tables, read-only. The settings section has the PR 2 fields only. Diagnostics counts (section 14).

Acceptance:

- With `EnableSeasonCandidates` off (the default), no Tautulli children calls are made and no season rows are written.
  The series ranking is byte-for-byte identical.
- With it on, every season of every series has a row.
- The sum of owned season bytes plus shared bytes equals series bytes for every series.
- The page offers no season delete or season preview. Its text says season deletion is not available.

Tests:

- Domain (`Cleanarr.Domain.Tests/Television`):
  - Ownership for multi-episode files within a season.
  - A cross-season file blocks both seasons and is counted once.
  - A file whose Sonarr season number disagrees with its episodes.
  - Specials protected by default.
  - Inheritance by exclusion: a theory over every code the series eligibility and protection evaluators can produce
    asserts that each one outside the exclusion list reaches every season, and each one on it is replaced by its
    season-scoped finding. The theory enumerates the codes from the evaluators, so a series finding added later is
    covered without a test change.
  - Season-scoped airing and addition checks.
  - `anime` excluded.
  - The scoring guard for missing or inconsistent season watch.
  - Determinism for identical inputs.
- Application (`Cleanarr.Application.Tests/Television`):
  - Season attribution.
  - Zero plays only with agreement or zero rows.
  - A numbering mismatch blocks every season of that series but not the series row.
  - Unresolved, truncated, and unavailable history carried to seasons.
  - Distinct viewers per season.
  - Row-ID deduplication across seasons.
- Persistence: round-trip of season snapshots with files and episodes. A policy version stored before the migration
  loads with every season rule appended disabled and validates, and nothing is written back. A version with one season
  row missing gets only that rule appended. A stored unknown season rule ID fails validation. `EntitySafetyTests` lists.
- E2E: extend `SeriesFixture` with a cross-season file series and a numbering-mismatch series, and the Tautulli fake
  with children metadata. Scenario tests that season rows render, protected specials, and the mismatch message.

### PR 3: Season protections and season preview

- `Season` protection kind, with persistence, validation, and the settings UI (section 6.3). Whole-series veto by
  Season rules.
- `RecommendSeasonsAsync`, the disjointness guard, the preview toggle, and the D17 exclusion for both previews. The
  Volume mode does not exist until design 07, so this PR adds no volume-mode code: design 07's TV workflow PR withholds
  the season preview in volume mode and applies the D17 exclusion to its per-volume branch (section 9).

Acceptance:

- A Season rule vetoes that season and the whole-series delete of its series. Both are covered by
  `SonarrSeriesManagementServiceTests`.
- The previews are never summed. A `Pending` attempt, or an attempt with `DeleteRequestSent` that completed after the
  run's start, excludes the series from both previews, through `RecommendAsync` itself, so a direct caller gets the
  same exclusion.

Tests:

- The enum-order test for `TvProtectionKind` and `SeriesProtectionKind`.
- Rule validation.
- The protections-changed withholding for Season rules.
- The selector tie order, and overlap detection making the preview unavailable.
- The exclusion count, an unmonitor-only attempt (`DeleteRequestSent = false`) not excluding, and an E2E toggle test.
- An attempt with `AttemptedUtc` before the run's start and `CompletedUtc` after it excludes; one completed before the
  run's start does not; a `Pending` row excludes whatever its age; a `Busy` refusal does not.
- Volume mode withholds the season preview, and a changed series is excluded from every per-volume TV group.

As shipped in PR 3:

- **Order.** Design 07 PR 4 landed first, so this PR applied 06-D17 to its per-volume TV branch too (section 9):
  excluded series are removed before grouping, never listed as unallocated, and counted per group on
  `TvVolumeGroupRecommendation` through their allocation. The season preview is withheld in volume mode with
  `StorageVolumeMode.SeasonPreviewUnavailableReason` before anything is measured. The ranking pages do not render
  per-volume groups yet (design 07 PR 5), so in volume mode the page shows the counts once, for the page, and the
  per-group counts wait for that PR; the series rows say why a series was excluded in both modes.
- **Review rows.** Design 08 PR 2 had landed, so `GetSentSinceAsync` owns the reviewed-Pending rule: a reviewed Pending
  entry stops counting as Pending and counts as completed at its review time, so it excludes until the next TV run
  that starts after the review rather than stopping at once. That can only remove candidates.
- **Kinds.** There is no `Season` media kind before PR 4, so the exclusion reads
  `DeletionAttemptResolution.KindsFor(Television)`; PR 4 extends that set and the exclusion covers season attempts
  with no change here.
- **Failure.** A failed audit-trail read withholds the preview (`DeletionHistoryUnavailableReason`) rather than
  skipping the exclusion, and does not fail the ranking run. `DeletionChanges.Classify` states the rule once for the
  repository and the test doubles.
- **Tie.** "After the run's start" includes an attempt that completed at exactly the run start.
- **Season rule without a season number.** Validation requires one, but such a row would protect every season of its
  series rather than none.
- **Migration.** `AddSeasonProtections` adds the nullable `TvProtections.SeasonNumber` and adds it to the lookup index.

### PR 4: Audit and Sonarr write foundation (no UI trigger)

- `DeleteEpisodeFileAsync` and `SetEpisodesMonitoredAsync`.
- The audit schema (section 12.1), the store transitions (section 12.2), and `DeletionAuditor.ExecuteStepsAsync`, which
  takes `DeletionTargetLocks` and registers in `ILiveDeletionAttempts` like the single-request path.
- The X4 reconciliation (section 12.4), if design 08 PR 2 has already landed; otherwise 08 PR 2 does it.
- `/deletions` display of season entries and steps.
- `FakeSonarrClient` gains file-level deletes, monitoring state, a queue, and **fault injection**: fail, time out, or
  return 404 on the Nth file, and fail the monitor call.

Acceptance:

- No page can start a season deletion yet.
- Whole-series deletion behavior and its tests are unchanged.

Tests:

- `DeletionAuditorTests`:
  - Every outcome row in section 12.3, including a step left in `Sent`.
  - Write-ahead failure sends nothing.
  - A `Planned -> Sent` write failure sends nothing more.
  - A `Sent -> result` write failure stops.
  - Cancellation between steps.
  - A thrown session gate is audited as Refused with no steps.
  - `DeleteRequestSent` stays false when only the unmonitor step was sent (monitor failure or `Unknown`), and becomes
    true with the first file step's `Planned -> Sent`.
  - The attempt is in `ILiveDeletionAttempts` (design 08 PR 1) from before the write-ahead until after the final write,
    across all steps.
  - A recheck refusal before the first file step leaves every file step `NotAttempted` (`ConditionsChanged`) and the
    entry `Refused` with `DeleteRequestSent = false`, even after a successful unmonitor step. After a deleted file, the
    same refusal gives `Incomplete`. A recheck read failure gives `Failed`.
  - With a fake clock past `SeasonAttemptMaxDuration`, the next step is not sent and the rest are `NotAttempted`
    (`TimeLimitReached`). A step already sent when the cap passes is not interrupted.
- `DeletionAuditRepositoryTests`: each transition enforced one-way, including `Pending -> Refused` only while
  `DeleteRequestSent = false`, and a disallowed transition throws.
- The unresolved-attempt query is design 08 PR 2's, which lands after this item. Whichever of PR 4 and 08 PR 2 lands
  second adds a repository test that it returns `Incomplete` season rows and `Failed` season rows with
  `DeleteRequestSent = true`, not those with it false or `Refused` season rows, and that a TV filter includes `Season`.
- `SonarrClientTests`: each new method sends exactly one request even on failure (no retry). 404 maps to `NotFound`. A
  monitor response missing an ID is rejected.
- `DeletionTargetLocks`: a season attempt and a whole-series attempt of the same series share one key, so the second
  waits and then gets the `Busy` refusal (audited, `DeleteRequestSent = false`, not a veto). Attempts on different series
  do not contend.

As shipped in PR 4 (where the code differs from the sections above):

- **Order.** Design 08 PR 2 had landed, so this PR did the X4 reconciliation: `MayNeedReview` and its SQL twin treat
  every `Incomplete` entry as unresolved, `KindsFor(Television)` is `Series` and `Season`, and the D17 exclusion
  covers season attempts through it with no other change. `DeletionAuditStepRepositoryTests` holds the unresolved-query
  test, beside the transition tests.
- **Store methods.** `CompleteAsync` is not extended. It now accepts only `Deleted` or `Failed`, and only for an entry
  with no steps, so the single-request paths cannot record `Incomplete` or `Refused` after sending. Stepped entries
  complete through `CompleteStepsAsync` (`Deleted`, `Incomplete` or `Failed`, with the post-check counts) and
  `CompleteRefusedAsync` (the `Pending -> Refused` transition with its one reason row, only while
  `DeleteRequestSent` is false). The step transitions are `AddWithStepsAsync`, `MarkStepSentAsync` (the repository
  sets `DeleteRequestSent` from the step's kind in the same transaction, not from a caller flag),
  `RecordStepResultAsync` and `MarkStepsNotAttemptedAsync`. `AddAsync` refuses an entry with steps.
- **Auditor.** `ExecuteStepsAsync` refuses any media kind but `Season`, and an automated context, before the lock. It
  validates the plan after revalidation (at most one unmonitor step, first; at least one file step; each file once; the
  steps match the monitoring choice), so a plan that would be vacuously `Deleted` is audited `Failed` with nothing
  sent. A throw from the step delegate records the step `Unknown`, never `Failed`, because the request may have been
  applied; only an explicit `Failed` result is `Failed`. The post-check runs only after a file DELETE was sent.
  NotAttempted steps carry the stop's category for every stop. It returns a `DeletionStepsResult` (the outcome,
  whether the final write succeeded, the stop category, the steps and the post-check). The outcome rules live in
  `DeletionStepOutcomes.Decide` and the fixed reasons in `DeletionStepRefusals`.
- **Client.** `SetEpisodesMonitoredAsync` also refuses an empty, repeated or non-positive ID list before sending, and
  rejects a response episode whose `monitored` is missing. A timeout or transport failure is an
  `HttpRequestException` with no `StatusCode` (a timeout carries an inner `TimeoutException`, which the auditor
  records as `Timeout`), and a failure status keeps it, so PR 5 can tell "Sonarr answered with
  an error" (`Failed`) from "no answer" (`Unknown`). Both writes refuse an answer to a followed redirect (the final
  request has another method or address) as unreadable, so a 303 to a login page can never read as `Deleted`.
- **`/deletions`.** The step list is an ordered list (request, state and failure, time) inside an expansion panel,
  not a table, so it wraps in the Details column and on phones. A season entry's review hint reads its series record
  and says to check the season's files.
- **Acceptance guard.** `TvScenarioTests.SeasonWrites_AreReachableFromNoPageOrService` fails if anything in `src`
  besides the client, the E2E fake and the auditor references the new writes or `ExecuteStepsAsync`; PR 5 updates it.
- **Migration.** `AddSeasonDeletionAudit` adds six nullable `DeletionAudits` columns and the `DeletionAuditSteps` table.

### PR 5: Single-row season deletion

- `SonarrSeasonManagementService` (sections 11.1-11.10), the preflight, `SeasonDeleteDialog`, the season row delete
  action, and the results snackbar. "Delete remaining files" for `Incomplete` entries.
- `ISeriesDeletionRevalidator.RevalidateForSeasonAsync` on design 08's shared series revalidator (section 11.1). The
  whole-series entry point is unchanged.

Acceptance:

- Every revalidation refusal reason in sections 6 and 11.9 refuses with nothing sent. A step-recheck or duration-cap
  stop (section 11.3, step 13.1) sends nothing more after it.
- Season revalidation contains no series-level check of its own: every series-level refusal comes from the shared
  revalidator. Its existing series tests pass unchanged.
- A fault on the `k`th file step leaves exactly `k-1` files deleted, that step `Failed` or `Unknown`, and the rest
  `NotAttempted`, whether or not an unmonitor step came first. The entry is `Incomplete`, except `Failed` when the fault
  is on the first file step and that step ended `Failed`. When the first file step ended `Unknown`, it is `Incomplete`.
- A retry deletes only the remaining files.
- The confirm button is disabled until a monitoring option is chosen.

Tests:

- `SonarrSeasonManagementServiceTests`, mirroring `SonarrSeriesManagementServiceTests`:
  - identity changed
  - missing ranking
  - stale watch
  - each protection kind
  - continuing series refused
  - a series-level finding from the shared revalidator refuses the season (including 03's Seerr and 04's import-list
    findings once those PRs have landed), and an excluded series finding does not
  - `Busy` when a whole-series attempt of the same series holds the lock
  - files changed
  - episodes changed
  - queue
  - settings changed
  - subset allowed
  - already clean
  - unmonitor-first ordering
  - unmonitor failure deletes nothing, and the entry is `Failed` with `DeleteRequestSent = false`
  - 404 confirmed and 404 contradicted
  - post-check new file
  - step recheck: a protection rule or TV policy saved after revalidation began, a file upgraded before its step, and a
    file whose episodes changed each stop before that file's DELETE, with the rest `NotAttempted`
- E2E in `TvIsolatedStateChangeTests` (isolated host):
  - The dialog flow.
  - The choice is required.
  - Cancel sends nothing.
  - A partial failure shows Incomplete on `/deletions` and "Delete remaining files" on the row.
  - After a deletion, the series is excluded from the previews.

As shipped in PR 5 (where the code differs from the sections above):

- **Shared revalidator.** `RevalidateForSeasonAsync` returns more than section 11.1 lists: the revalidated series
  input, its `SeriesEvaluation` (whose instant the season evaluation reuses, because `SeasonEvaluator` requires the
  same evaluation, policy version and time), the policy and active rules, the run ID and the ranked series item. Both
  entry points run one private body; the series one refuses on every finding, the season one on every finding except
  the raw codes in `SeasonInheritance`.
- **Request checks.** Besides step 2, the metadata-resolved series TVDb ID must equal the request's, and the season must
  still appear in Sonarr's episode list; either failure is `IdentityChanged`. A season ranking row whose series TVDb
  ID differs is also `IdentityChanged`.
- **Refusal reasons.** The season policy switch refuses with `season-cleanup-disabled` and a missing season row with
  `ranking-missing`, one at a time. After that, the season's own findings, `season-watch-stale`, the races, the queue
  and the settings are collected and refused together, so the admin sees every reason at once. Season findings
  inherited from the series are left out of the season list, because the shared revalidator has already refused each
  of them.
- **Season watch.** Season rows store no watch timestamp, so the carried-forward season aggregate is as of the series
  row's `WatchAsOfUtc`, which is the timestamp ranking used. The season row's `watch-*` findings are carried as
  season source findings.
- **Confirmed files.** The request also carries `ConfirmedFileIds`, the owned files the dialog counted. A current
  owned file outside that set refuses with `season-files-changed-since-confirmation`, so a TV ranking that completes
  while the dialog is open cannot add a file the admin never saw counted; a subset is still allowed.
- **Season watch scoring.** The scoring findings of the enabled season watch rules (plays, viewers, recency) refuse
  too: they mean the carried-forward aggregate does not satisfy the current policy, for example a lookback window
  widened since the ranking.
- **Queue.** Only items for the series count; the rest of section 11.9's rule is unchanged.
- **Post-check.** `PostCheckNewFileCount` counts unplanned files that Sonarr files under the season (or under no
  season) and whose episodes are all in the season, or that no episode references and Sonarr files under the season.
- **Preflight and latest attempts.** The preflight throws `SeasonDeletionPreflightException` with fixed text. The
  latest attempt per season comes from a new `IDeletionAuditHistory.GetLatestSeasonAttemptsAsync`, read once per page
  load for the rows and once per preflight; `ISonarrSeasonManagementService.GetLatestAttemptsAsync` exposes it.
- **Volume mode.** As design 07 says, a single-row season delete is the same in volume mode; only the season preview
  is withheld.
- **Season watch staleness.** Because the season aggregate shares the series row's timestamp, a stale timestamp always
  refuses first as the series' `watch-stale`; `season-watch-stale` is reached only when the season aggregate is
  missing. Likewise `season-airing-grace` and `season-addition-grace` cannot refuse on their own while the series
  graces apply (section 6.2 says so), so they have no service test.
- **Audit ranking.** A season entry records only the season row's ranking. When the series checks or the missing season
  row refuse it, it records no ranking, never the series'.
- **UI.** The delete action sits in each season's expanded details beside "Protect season", shown when the season owns
  files, and reads "Delete remaining files" when the season's latest entry is `Incomplete` or `Pending`. The dialog's
  confirm button reads "Delete season files" or "Delete remaining files". A thrown `DeletionTargetBusyException` gets
  its own message. The E2E host's synthetic Sonarr now lowers a series' statistics when its files are deleted, as Sonarr
  does, because the inventory check treats statistics above the listed files as incomplete.
- **Acceptance guard.** `SeasonWrites_AreReachableFromNoPageOrService` became
  `SeasonWrites_AreReachableOnlyThroughTheSeasonService`, which also allows the season service.

### PR 6 (optional, each separately reviewable)

- **6a. Bulk season deletion through rank,** in season preview mode, with the stop rule from section 11.8. E2E covers
  stopping at the first `Incomplete`. **Done.** As built: `SeasonBulkDeletion` (Application, static) selects the
  reloaded season preview's seasons through the chosen rank (refusing in volume mode or when the reloaded preview is
  withheld) and runs one `ISonarrSeasonManagementService.DeleteSeasonAsync` attempt per season with
  `DeletionTrigger.Bulk`; the season service and the revalidators are unchanged. The page runs every target's preflight
  before confirming and refuses if any fails or the Sonarr settings they read differ. `SeasonBulkDeleteDialog` lists the
  targets and takes one required monitoring choice for all of them, and each request takes its confirmed files and
  expected settings from its own preflight. `SeasonDeletionResult` has no `DeleteRequestSent`, so the stop rule derives it from
  the file-step counts (a file step deleted, unknown or failed), which tests pin against the audit entry. An outcome
  that could not be recorded also stops the loop, because its entry stays `Pending`. Every thrown attempt stopped
  before its write-ahead, so it does not stop the loop.
- **6b. `SeasonCandidatesInActiveSeries`** (D14), with `season-latest` and `season-has-unaired`. Domain tests show that
  explicit rules still veto in this mode. **Done.** As shipped:
  - **Persistence.** PR 2 did not add the `SeasonCandidatesInActiveSeries` column that section 8.2 lists; this PR adds
    it (`AddSeasonCandidatesInActiveSeries`, database default false), so a version stored before it reads off and is
    never rewritten (X7). It is on `SeasonPolicy`, `TvSeasonPolicySettings` and the `/settings/tv` Season candidates
    section ("Allow season candidates in continuing or recently aired series").
  - **One exclusion statement.** `SeasonInheritance.ActiveSeriesExcludedProtectionCodes` holds the three D14 codes,
    and `ExcludedProtectionCodesFor(policy)` and `Inherits(code, policy)` combine them with the every-mode lists.
    `SeasonProtectionEvaluator`, the shared revalidator's season entry point (its refusal predicate now receives the
    policy that revalidation loaded) and the season service's inherited-finding subtraction all use them, so ranking and
    deletion apply the same exclusions under the same policy.
  - **`season-latest`** (detail left open): the highest season number above 0 among **all** of the series' Sonarr
    episodes, with or without a file, whatever the lifecycle and whether or not `ProtectContinuingSeries` is on. An
    announced next season with no files therefore takes it, and the season before it is then covered only by the season
    graces. A series with only specials has no latest season.
  - **`season-has-unaired`**: any episode of the season with no air date or one after the evaluation time. It
    duplicates the `season-airing-unknown` and `season-airing-future` eligibility findings as a protection, as section
    6.2 asks.
  - **Graces.** `season-airing-grace` and `season-addition-grace` are evaluated in every mode, as before. With the mode
    on they can refuse a season delete on their own, so PR 5's note that they have no service test no longer holds; they
    now have one each.
  - **Deletion uses the current policy.** As for every other check, a season delete revalidates against the current TV
    policy, not the ranked row's: turning the mode on lets a season the last ranking showed as protected by the
    continuing veto be deleted before the next TV run, while a season the current policy protects (including by
    `season-latest` or `season-has-unaired`) always refuses. The season preview is withheld after any policy change
    until TV ranking runs again.
- **6c. Targeted watch recheck** (O5). Done. `SeasonWatchRecheck` runs inside the season service's revalidation, after
  the race checks and before the queue and settings reads, and only when the ranked season watch is available, and reports its reason with the other
  season reasons. The show resolution rules moved out of `TvWatchAggregator` into `TvShowAncestry`, which both use;
  attribution reuses `TvSeasonWatchAttribution`. One client call was added, `ITautulliClient.GetActivityAsync`
  (`get_activity`), with integration tests; the ranking's history read keeps `include_activity=0`.
  Bulk season deletion calls the same service and inherits the recheck. The choices are recorded under O5.

## 16. Documentation updates

| File | Change, and when |
|---|---|
| `README.md` | **PR 2:** season ranking preview in features, `/ranking/tv` behavior, and the TV ranking section ("seasons are ranked for review; season deletion is not available"). Specials protection and the numbering requirement. Update the limitation lines (`README.md:10`, `:388`). **PR 3:** Season protections, and the season preview as an alternative. **PR 5:** season deletion, the monitoring choice, what "Incomplete" means, retry, and recycle-bin behavior. Replace "Per-season and per-episode deletion is not supported" with "Per-episode deletion is not supported". |
| `AGENTS.md` | **PR 2:** product context; the TV rule "A Sonarr series is one candidate" amended to say whole-series candidates unchanged, plus season candidates with ownership and cross-season rules; the season-numbering rule; separate season rule IDs and per-ID normalization; inheritance of series findings by exclusion, with the exclusion list. **PR 4:** the multi-step audit contract (sections 12.2 to 12.4), the `DeleteRequestSent` rule for seasons, stop rules (including the per-file step recheck and the duration cap), no-retry rule, and that season attempts take `DeletionTargetLocks` and register in `ILiveDeletionAttempts`. **PR 5:** season revalidation steps, and that they call the shared series revalidator for every series-level check; "Never round-trip a partial Sonarr DTO through a PUT"; the residual session risk per season. |
| `ROADMAP.md` | **PR 5:** move the season part of item 6 into README and AGENTS. Keep item 6 as "Per-episode TV cleanup", with the triggers from section 14. Note in item 3 that Season protections can later be fed by season-level Seerr requests. |

Every changed sentence must be checked against the code in the same PR, per the owner's PR rules.

Sentences shared with other designs are rewritten by whichever PR lands second (X8), not by each in turn. Examples:
the AGENTS.md product-context sentence "Per-season/per-episode deletion, Sonarr import-list protection, Seerr
integration, automated cleanup execution, and Compose deployment are not implemented", the README limitation lines it
mirrors, the AGENTS.md `DeletionAuditor` paragraph (shared with design 08), and the AGENTS.md storage paragraph if
design 07 changes it too. Any example host or address added to the docs uses `.example` names and RFC 5737 / RFC 3849
addresses (X8).

## 17. Risks

| Risk | Likelihood | Impact | Mitigation |
|---|---|---|---|
| Plex season numbering differs from Sonarr's, so a watched season looks unwatched | Medium (anime, TMDb ordering) | High | The agreement check blocks every season of the series (section 7.2). `anime` excluded. O6 offers a stronger check. |
| History rows from before an ordering change are misattributed | Low | Medium | Documented residual risk. The addition and airing graces cover most reorder cases. O6. |
| A partial deletion leaves a season half-deleted | Medium (Sonarr or disk errors) | Medium | Unmonitor first, stop at the first failure, step-level audit, "Delete remaining files" retry, `/deletions` detail. |
| A timeout reports `Unknown`, but Sonarr deleted the file | Medium | Low | `Unknown` counts toward `Incomplete`. Retry revalidates from Sonarr. |
| A duplicate destructive request | Low | Low (same file ID) | No retry handler, one-way step transitions, `DeletionTargetLocks` per series, confirmed 404. |
| A series-level veto added later (03, 04, or another design) is missed for seasons | Low | High | Inheritance by exclusion (section 6.1) and one shared series revalidator (X1). The domain theory enumerates the series codes. |
| Season and automation audit models drift apart | Medium | Medium | One model (X4, section 12.4). Whichever of PR 4 and design 08 PR 2 lands second reconciles the schema. |
| Sonarr unmonitors on its own, against "leave unchanged" | High when that setting is on | Low | Read the setting, state it in the dialog, refuse if it changes. |
| A full-series `PUT` overwrites series settings | n/a | High | Not used (D10). AGENTS rule added. |
| A file ID is reused for another file between revalidation and DELETE | Very low (S15 assumed) | High | Revalidation runs once per attempt, so it can be minutes before the last DELETE. Before each file DELETE, the step recheck re-reads Sonarr and requires the file in the same series and season with the same episodes (section 11.3, step 13.1); its two reads are each bounded by the client timeout. No step is sent more than `SeasonAttemptMaxDuration` (10 minutes) after revalidation began. The post-check reports it. |
| A protection rule or policy saved mid-attempt is ignored for later files | Low | High | The step recheck stops before the next file DELETE when the TV policy version changed or a rule was saved since revalidation began. A full revalidation per file is O11. |
| The audit store fails mid-attempt | Low | Medium | Stop on any step-write failure, so writes never run ahead of the record. |
| Sonarr API differences between `develop` and the owner's version | Medium | Medium | PR 1 rechecks every fact against the installed version. Simulated-HTTP tests pin the expected shapes. |
| Season scores are mistaken for series scores | Medium | Low | Separate tables and toggle. They are never sorted together. Labels say "season score". |
| Merge conflicts with item 5 migrations (historical: item 5 is closed) | High | Low | Merge order in section 8.4. |
| More Tautulli calls per run | Medium | Low | Off by default. Children calls only for series with history and a possible candidate. |
| Season deletion depends on Tautulli being reachable (PR 6c) | Medium | Low | Accepted with O5: an unreachable or incomplete Tautulli refuses season deletion, never allows it. Whole-series deletion does not read Tautulli. |
| A session that started more than a day before the ranking and was recorded after it is missed by the recheck (PR 6c) | Low | Low | History is read from one day before the ranking's watch as-of time, and a row counts as new when it stopped after that time. Longer paused sessions are a documented residual. |

## 18. Open decisions for the owner

The cross-cutting decisions X1-X8 settle the questions this design shares with others: how seasons inherit series
findings and revalidation (X1, X2), the audit model (X4), locking (X5), and policy normalization (X7). None of them was
listed below, so no open decision is removed; the affected decisions (D4, D7, D9, D12, D15, D17) were changed instead.

| # | Question | Recommendation |
|---|---|---|
| O1 | Should season cleanup in continuing or recently aired series (D14) be built at all, and when? | Yes, as PR 6b, only after single-row season deletion has been used safely. It stays off by default. |
| O2 | Should the dialog remember the last monitoring choice? | No. Keep the choice explicit every time, with nothing preselected. |
| O3 | Should the season's own `monitored` flag also be turned off? Without it, episodes added to that season later by a metadata refresh may be monitored (assumed). That needs either a raw-JSON round trip of `PUT api/v3/series/{id}` or verification of `seasonpass` (S9, S10). | Not in this item. Revisit after PR 5 if re-downloads of new episodes in cleaned seasons are seen. |
| O4 | Should the session gate run between the files of one season? | No. The season is the confirmed unit, and stopping halfway leaves a worse state. This extends the existing accepted residual risk, and AGENTS.md says so. |
| O5 | Should season revalidation re-query Tautulli for plays of that season since the ranking (`get_history` filtered by `grandparent_rating_key`, T2), refusing when Tautulli is unavailable? | **Resolved: built as PR 6c** (owner approval 2026-12-05), with these choices. **When:** in season revalidation, after the race checks and before the Sonarr queue and settings reads (which stay closest to the first send), and only when the ranked season watch is available (otherwise `season-watch-stale` already refuses); not in the step recheck. **Since:** the ranked series row's watch as-of time (the run's watch window end). History is read from one day before it, because Tautulli dates a row by when its session started and records it when it stops; a row counts as new when it started at or after the as-of time, stopped at or after five minutes before it (clock skew), or has no stop time. **Show keys:** no `grandparent_rating_key` filter. Show keys are not persisted (section 7.4), and filtering on keys known from the ranking would read a key it never saw (a show re-added in Plex) as no plays. The recheck reads all episode history in that window with the existing strict, paged `get_history` read and resolves each show key in the new rows against the series alone, by show metadata and then the rows' GUIDs, with the ranking's rules (`TvShowAncestry`). A source that names conflicting identifiers (two of one kind) refuses; it never falls through to a weaker one. When neither names any identifier (a show removed from Plex, with `plex://` episode GUIDs), the rows' title bounds the key as the ranking does: one shared title that differs from the series' title is another show. Rows of another show are ignored; any other key (no title, several titles, or the series' own title) refuses. The identity cache is not read or written. **Attribution:** the series' new rows go through `TvSeasonWatchAttribution` against the revalidated Sonarr episodes: the same index checks and numbering proof as the ranking, with Plex children read for the show keys in the new rows. **Live sessions:** history holds a session only once it stops, so a play still running would not be seen. The recheck first reads Tautulli's current activity (`get_activity`, every session in any state, paused included; a list whose length differs from the reported stream count, or a session with no media type, is unreadable). Only episode sessions count; each joins the new rows as a play dated now and goes through the same show resolution and attribution, and one with no show key refuses as unresolved. Activity is read before history, so a session that stops between the two reads is in the history read. **Users:** a play by any user counts. **Refusals:** `season-watched-since-ranking`, `season-watch-recheck-unavailable` (activity or history could not be read completely, Tautulli unreachable included) and `season-watch-recheck-unresolved` (a show key, row or season numbering that cannot be proven), all fixed text with no title, user or rating key. Whole-series deletion does not read Tautulli. |
| O6 | Should numbering agreement be strengthened with episode TVDb GUIDs (T4 to S8), at one metadata call per watched episode, with caching? | Not at first. Add it if diagnostics show many series failing the check, or if anime support is wanted. |
| O7 | Should seasons get their own TMDb season rating, and their own recency and no-plays settings? | Not at first. Reuse the series values and label them as series-level. |
| O8 | Should bulk season deletion exist (PR 6a)? | Only if single-row use shows a need. It multiplies multi-step attempts. Approved by the owner on 2026-12-05 and built as PR 6a. |
| O9 | Should the specials veto be removable in settings? | Keep the flag, default on, and add a settings warning when it is turned off. |
| O10 | Should `daily` series be supported in the first release? | Yes. Their seasons are years in Sonarr, and they are a common reclaim target. Exclude them if the numbering check fails often for them. |
| O11 | Is the per-file step recheck (policy version, rules saved since revalidation, and the file's series, season and episodes in Sonarr; section 11.3, step 13.1) enough, or should every file DELETE be preceded by a full revalidation (steps 3 to 9)? Is 10 minutes the right `SeasonAttemptMaxDuration`? | The recheck, with a 10-minute cap. It covers what can change a file's eligibility within minutes at two Sonarr reads per file. A full revalidation per file repeats the catalog, TMDb, and any Seerr and list-coverage reads for every file, and could refuse halfway on a transient source failure, leaving a partly deleted season more often. |

## 19. Interactions with other roadmap items

- **Item 5, TV critic scoring** (historical: item 5 was closed on 2026-12-05, so nothing below applies; designed in parallel in `docs/design/05-tv-critic-scoring.md`; only its rule-ID,
  normalization, and migration choices were read for this section):
  - Item 5 has no per-season critic scores. A series critic rating could later feed a `tv-season-critic-rating` rule, in
    the separate season list, labelled as series-level like the audience rating.
  - A missing rating must be an explicit finding for seasons too.
  - Merge order and migrations are covered in section 8.4.
- **Items 3 and 4, Seerr and import lists:** their series findings (`requests-unavailable`,
  `requests-identity-conflict`, `recently-requested`, `import-list-unverifiable`, `protected-import-list`) are inherited
  by every season through the exclusion rule (section 6.1), with no change here. At deletion, their live Seerr fetch and
  live list-coverage read run inside the shared series revalidator (X1), which season revalidation calls (section
  11.3, step 3), so seasons get them without a second implementation. Season-level request data could later create or
  check `Season` protections.
- **Item 7, multi-volume:** in v1 the season preview is withheld in volume mode, and the D17 exclusion applies to
  design 07's per-volume TV branch (section 9). Seasons of one series are assumed to be on one volume. A later
  per-volume season preview must treat a season's owned files as one unit.
- **Item 8, automation:** this item's step model, stop rules, and retry rules are prerequisites. Automated season
  deletion cannot use `ExecuteStepsAsync` unchanged, because it calls `IDeletionSessionGate`, which automation never
  calls (design 08 D5). It would need an automated variant on the same auditor core, as `ExecuteAutomatedAsync` is for
  the single-request path, with the lease in the gate slot and the same step loop, stop rules, step recheck, and
  duration cap. Both take `DeletionTargetLocks` and register in `ILiveDeletionAttempts`. Automation's unresolved-attempt
  check (stuck `Pending`, any `Incomplete`, and `Failed` with `DeleteRequestSent`) includes `Season` rows, and
  `ConfirmedPartial` resolves a partly deleted season (section 12.4). Automation v1 runs only in single-path storage
  mode (X6).
