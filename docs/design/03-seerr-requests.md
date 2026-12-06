# Design: Seerr request history, stage 1

Status: shipped (PRs 1-4), kept as an architecture record. Where the code differs, each PR's "Status" note in §11 says
how. This is the implementation design for [`ROADMAP.md`](../../ROADMAP.md) item 3,
stage 1 ("Client, request protection, and requester context"). Stage 2 (requester watch signal) and clearing Seerr
records after a deletion are out of scope. Their interactions are noted in [§15](#15-out-of-scope-and-interactions).

All line references are to the `chore/add-roadmap` branch at commit `1350c4c`.

## Contents

1. [Summary of decisions](#1-summary-of-decisions)
2. [The interim option: Seerr request tags](#2-the-interim-option-seerr-request-tags)
3. [Seerr API facts: verified and assumed](#3-seerr-api-facts-verified-and-assumed)
4. [Current state](#4-current-state)
5. [Data model](#5-data-model)
6. [Per-project changes](#6-per-project-changes)
7. [Ranking behavior](#7-ranking-behavior)
8. [Deletion revalidation and audit](#8-deletion-revalidation-and-audit)
9. [Requester data and privacy](#9-requester-data-and-privacy)
10. [Configuration](#10-configuration)
11. [PR breakdown](#11-pr-breakdown)
12. [Documentation updates](#12-documentation-updates)
13. [Risks](#13-risks)
14. [Open decisions for the owner](#14-open-decisions-for-the-owner)
15. [Out of scope and interactions](#15-out-of-scope-and-interactions)

## 1. Summary of decisions

| # | Decision | Why |
|---|---|---|
| D1 | The rule is two fields on each **versioned policy**: a flag and a window. Movies get them on `ScoringPolicyContext`, TV on `SeriesPolicy` / `TvPolicySettings`. It is not a `ProtectionRuleEntity` / `TvProtectionEntity` row. | AGENTS.md: "Saving settings creates a new immutable policy version; do not mutate historical runs or snapshots." A versioned field keeps the rule in that history. Protection-rule rows can be changed and are not versioned. This mirrors `ProtectRadarrListMovies` (`ScoringPolicyContext.cs:11`). |
| D2 | The rule is **off by default**, and the migration fills existing policy rows with `false`. | Seerr is optional. An enabled rule with no Seerr configured would refuse every deletion straight after the upgrade. This deliberately differs from `ProtectRadarrListMovies`, whose default is `true`. |
| D3 | Seerr is an **optional** integration. When neither `Seerr:BaseUrl` nor `Seerr:ApiKey` is set, an `UnconfiguredSeerrClient` is registered. Every call on it throws `SeerrNotConfiguredException`. Setting either key registers the real client, and `ValidateOnStart` then requires both. | Every existing client is required and validates on start. Seerr cannot be required, but a half-configured Seerr must still fail closed. |
| D4 | If the rule is enabled and Seerr is unconfigured, unreachable, or returns incomplete data, every candidate gets a missing-data veto and deletion is refused. | The roadmap requires this. Missing data is never permission to delete. |
| D5 | At deletion time, request history is **fetched live** for the same window and is never carried forward from the snapshot. A request made after the last ranking must refuse deletion. | This matches `TryGetImportListMembershipAsync` (`IRadarrMovieManagementService.cs:239-263`). |
| D6 | Requests are correlated by **(media type, stable id)**. Movies use TMDb movie IDs only. TV uses TMDb-TV and TVDb, and those never meet movie IDs. A TV request inside the request window whose TVDb and TMDb-TV IDs point at different Sonarr series is a conflict, and every series involved becomes unverifiable. Ranking and revalidation both judge conflicts only on in-window requests (§5.2). | AGENTS.md: "TVDb, TMDb TV, TMDb movie, and local Sonarr/Plex identifiers are separate namespaces. Reject conflicting identities." |
| D7 | The client pages with `take`, `skip`, `sort=added` and `sortDirection=desc`, and copies the completeness checks of `TautulliClient.GetEpisodeHistoryAsync` (`TautulliClient.cs:157-254`). Any inconsistency, truncation, or malformed row throws, and the whole history counts as unavailable. Rows are never skipped. | Partial results must not look like "no requests". |
| D8 | Every history fetch first calls `GET api/v1/auth/me` and requires `ADMIN`, `MANAGE_REQUESTS` or `REQUEST_VIEW`. | A key that cannot see all requests gets only its own, with no error. That would silently remove protection. |
| D9 | No requester name appears in any persisted or logged text: finding explanations, veto strings, `RefusalReasons`, `RankingRunSourceFailure.ErrorMessage`, exception messages, logs, or telemetry. The date and count are enough. | These strings are persisted (§9.1). |
| D10 | Decided (O1, owner): the requester display name is **held in memory only**, for the latest completed run. Snapshots persist the aggregate request count, the latest request date, and the latest requester's opaque Seerr user ID, never the name. | `RankingSnapshotEntity.cs:6` says snapshots carry "no individual user activity", and `EntitySafetyTests` enforces related rules. |
| D11 | The `/status` card uses public `GET api/v1/status` for the version and authenticated `GET api/v1/auth/me` for the key and permissions. If Seerr is not configured, the card says "Not configured", not "Unavailable". | `api/v1/status` is public, so on its own it does not prove the key works. |
| D12 | The settings toggles ship in the same PR as deletion revalidation (PR 3). | An admin must never be able to enable a rule that deletion does not yet enforce. |
| D13 | Deletion-time checks go into the shared `MovieDeletionRevalidator` and `SeriesDeletionRevalidator` that design 08 PR 1 extracts, not into the management services. PR 3 depends on 08 PR 1. Season deletion (design 06) inherits the TV checks by calling the series revalidator, and inherits the TV ranking findings by exclusion. | README cross-cutting decisions X1 and X2: there is one implementation of series-level revalidation. |
| D14 | Every Seerr source failure carries the X3 severity. A Seerr read failure is `Blocking` while the request rule in the run's own library policy is on, and `Informational` while it is off. The one exception is the TV conflict-count failure (§6.3.3), which is `Informational` because each series it counts already carries an explicit finding. | README X3: automation (design 08) needs zero `Blocking` failures, and a Seerr outage must not stop it while no Seerr rule is in use. |

## 2. The interim option: Seerr request tags

### 2.1 What it is

Seerr's Radarr and Sonarr server settings have a "Tag Requests" option. With it on, Seerr adds a per-requester tag to
the Radarr movie or Sonarr series it creates for a request. Community sources give the tag format as
`<user id> - <lowercased user name>`. This is **assumed**: Seerr's own docs were not checked. Look at the actual tag list
in Radarr and Sonarr before relying on it.

Cleanarr already treats configured tags as hard vetoes:

- Movies use `ProtectionReason.RadarrTag` rules, evaluated in `ProtectionEvaluator.EvaluateRadarrTag`
  (`ProtectionEvaluator.cs:164-176`).
- TV uses `SeriesProtectionKind.SonarrTag` rules, evaluated in `SeriesProtectionEvaluator`
  (`SeriesEvaluator.cs:76-91`).
- Both are revalidated at deletion against current manager data.

### 2.2 How to use it today

1. In Seerr, turn on **Tag Requests** for each Radarr and Sonarr server.
2. In Cleanarr, add one Radarr-tag rule (`/ranking/movies/settings`) and one Sonarr-tag rule (`/ranking/tv/settings`)
   for each requester tag that should protect media.
3. To release an item, remove its tag in Radarr or Sonarr, or deactivate the rule for that requester.

### 2.3 What tags cannot do

| Gap | Effect |
|---|---|
| No time window | A tagged item is protected until someone removes the tag. "Requested within N days" cannot be expressed. |
| One rule per requester | Each new requester needs a new rule. Until it is added, that requester's items are unprotected, with no warning. |
| Not retroactive | Only requests made after tagging is enabled are tagged. |
| No request date or requester in ranking details | The tag ID shows only as a protection finding. |
| Hand-edited tags | Anyone can remove a tag in Radarr or Sonarr, and nothing tells Cleanarr that it was removed. |
| Requester name stored in Radarr and Sonarr | The tag label carries the user name into two more systems. |

Tags have one advantage. They live in Radarr and Sonarr, which revalidation already reads, so an unreachable Seerr never
blocks a deletion.

### 2.4 When to build the integration instead

Build stage 1 if **any** of these holds:

- Protection should expire on its own after a request window. This is the main reason.
- There are more than a few requesters, or requesters change often enough that keeping tag rules in sync is error-prone.
- Request history from before tagging was enabled needs to protect media.
- The admin wants the requester and request date shown next to a cleanup decision.
- Stage 2 (requester watch signal) is wanted. It needs the client and the identity correlation built here.

If none of these holds, keep using tags and leave item 3 open in the roadmap.

## 3. Seerr API facts: verified and assumed

Sources were read on 2026-11-27 from the `develop` branch of the Seerr repository: the OpenAPI file `seerr-api.yml`,
`server/routes/request.ts`, `server/middleware/auth.ts`, `server/lib/permissions.ts`, `server/constants/media.ts`,
`server/entity/MediaRequest.ts`, `server/entity/Media.ts`, and `server/entity/User.ts`. Before writing the client, pin
these facts to the oldest Seerr version Cleanarr will support (owner decision O7).

### 3.1 Verified in source

| Fact | Source |
|---|---|
| An API key goes in the `X-Api-Key` header. A `connect.sid` cookie is the other auth scheme. Global security is `cookieAuth` or `apiKey`. | `seerr-api.yml` |
| With a matching `X-Api-Key`, the request acts as **user 1** (the original administrator), unless an `X-API-User` header names another user. Cleanarr must never send `X-API-User`. | `middleware/auth.ts` |
| An invalid API key is not rejected at authentication. The request falls through as anonymous, and protected routes then return **403**, not 401. | `middleware/auth.ts` |
| `GET /status` is public (`security: []`). It returns `version`, `commitTag`, `updateAvailable`, `commitsBehind`, `restartRequired`. | `seerr-api.yml` |
| `GET /auth/me` is not public and returns the current `User`. | `seerr-api.yml` |
| Permission bits: `NONE=0`, `ADMIN=2`, `MANAGE_REQUESTS=16`, `REQUEST_VIEW=16384`. `ADMIN` implies every permission. | `lib/permissions.ts` |
| `GET /request` takes `take`, `skip`, `filter` (`all, approved, available, pending, processing, unavailable, failed, deleted, completed`), `sort` (`added, modified`; default `added`), `sortDirection` (`asc, desc`; default `desc`), `requestedBy` (user ID), and `mediaType` (`movie, tv, all`; default `all`). | `seerr-api.yml`, `routes/request.ts` |
| If `take` is omitted the page size is **10**. There is no maximum, and the values are not validated. | `routes/request.ts` |
| `sort=added` orders by `request.createdAt`, and the tie-breaker is `request.id` in the same direction. | `routes/request.ts` |
| A caller without `MANAGE_REQUESTS` or `REQUEST_VIEW` sees **only their own requests**, with no error. | `routes/request.ts` |
| Response: `{ pageInfo: { pages, pageSize, results, page }, results: [MediaRequest], serviceErrors }`. `pageInfo.results` is the total match count. | `routes/request.ts` |
| `filter=all` (or no filter) covers request statuses PENDING, APPROVED, DECLINED, FAILED and COMPLETED. It also applies a media-status filter: UNKNOWN, PENDING, PROCESSING, PARTIALLY_AVAILABLE, AVAILABLE and DELETED, checked against `media.status`, or `media.status4k` for 4K requests. **BLOCKLISTED media is excluded.** | `routes/request.ts` |
| The list joins `media`, `seasons`, `modifiedBy` and `requestedBy`. | `routes/request.ts` |
| `MediaRequestStatus`: `PENDING=1, APPROVED=2, DECLINED=3, FAILED=4, COMPLETED=5`. The OpenAPI file lists only 1-3, so it is out of date. | `constants/media.ts` |
| `MediaStatus`: `UNKNOWN=1, PENDING=2, PROCESSING=3, PARTIALLY_AVAILABLE=4, AVAILABLE=5, BLOCKLISTED=6, DELETED=7`. The OpenAPI file says `6 = DELETED`, which is out of date. | `constants/media.ts` |
| `MediaRequest` has `id`, `status`, `media`, `requestedBy`, `modifiedBy`, `createdAt` (datetime, default `CURRENT_TIMESTAMP`), `updatedAt`, `type` (`movie` or `tv`), `seasons`, `is4k`, `isAutoRequest`, `serverId`, `profileId`, `rootFolder`, `tags`, and others. | `entity/MediaRequest.ts` |
| `Media` has `mediaType` (not null), `tmdbId` (not null), `tvdbId` (nullable, **unique**), `imdbId` (nullable), `status` and `status4k`. Its index on `(tmdbId, mediaType)` is **not unique**. | `entity/Media.ts` |
| `User.displayName` is set after load to `username`, then `plexUsername`, then `jellyfinUsername`, then **`email`**, whichever is first non-empty. `toJSON()` excludes only `settings`, so request JSON can contain the requester's `email` and other fields. | `entity/User.ts` |

### 3.2 Assumed, to be confirmed by a recorded response before PR 1 merges

- The routes above are served under the `/api/v1` prefix. That is the documented Seerr convention, but no route
  mounting code was read. The client uses relative paths `api/v1/status`, `api/v1/auth/me` and `api/v1/request`.
- A season entry in `MediaRequest.seasons` exposes `seasonNumber`. Stage 1 binds `seasons` loosely and never fails on
  it, because whole-series protection does not need it.
- `createdAt` is serialized as ISO-8601 UTC with a `Z` suffix (a JavaScript `Date` through JSON). The client still
  rejects any timestamp without an explicit offset (§6.1.4).
- Joined `requestedBy` users have `displayName` filled, meaning `@AfterLoad` runs for joined relations.
- Seerr has no general API rate limit. The client still handles 429 with `Retry-After` (§6.1.5).
- The "Tag Requests" format in §2.
- A TV request's `media.tmdbId` is a TMDb **TV** ID, and a movie request's is a TMDb **movie** ID. The API is keyed this
  way and `media.mediaType` matches `request.type`. The client rejects any row where the two types differ.

## 4. Current state

There is no Seerr code. `AGENTS.md:47` says "There is no `Cleanarr.Seerr` project", and `README.md:128` lists Seerr as
not implemented. These are the patterns the design mirrors.

### 4.1 Integration clients

- Typed options plus `AddXxxClient(Action<TOptions>)`, with `.Validate(...)` for the base URL and key and
  `.ValidateOnStart()`. See `RadarrClient`'s `ServiceCollectionExtensions.cs:10-17` and
  `SonarrServiceCollectionExtensions.cs:12-19`.
- Base URLs are normalized to a trailing slash, and a query or fragment is rejected (`ServiceCollectionExtensions.cs:34-53`).
  Requests use relative paths such as `api/v3/movie` (`RadarrClient.cs:35`).
- API keys are rejected if blank or containing a line break (`ServiceCollectionExtensions.cs:55-58`). The key is sent as
  a default `X-Api-Key` header (`SonarrServiceCollectionExtensions.cs:29`).
- Default HttpClient logging is removed for Tautulli and TMDb (`TautulliServiceCollectionExtensions.cs:28`,
  `TmdbServiceCollectionExtensions.cs:35`). It is not removed for Radarr or Sonarr.
- Errors are translated by `SonarrClient.GetAsync` (`SonarrClient.cs:133-172`):
  - an HTTP status or transport failure becomes `HttpRequestException` with a message that contains no URI;
  - a timeout becomes `HttpRequestException("... timed out")`;
  - cancellation by the caller is rethrown;
  - `JsonException` and `IOException` become `InvalidDataException`.
- Pagination with completeness checks is in `TautulliClient.GetEpisodeHistoryAsync` (`TautulliClient.cs:157-254`):
  stable totals, dedupe by row ID, conflicting duplicates rejected, and truncation detected.
- Rate limits: `TmdbClient.GetAsync` (`TmdbClient.cs:260-319`) retries 429 only for GET, honours `Retry-After`, caps the
  delay at 30 seconds, and has a configurable budget (`TmdbOptions.cs:36`).
- Tests use `SnapshotHttpMessageHandler` and `IntegrationTestServices.Build` (`IntegrationTestHttp.cs:34-131`), plus
  per-client files such as `TautulliClientTests.cs` and `DependencyInjectionTests.cs`.

### 4.2 Movie gathering and protection

- `RankingInputGatherer.GatherAsync` (`RankingInputGatherer.cs:23-177`) treats each source as independently
  unavailable. The import-list pattern is the closest analogue: it is skipped when the policy flag is off (`:219`),
  becomes a source failure and `null` membership on error (`:234-239`), and records a source timestamp only when the flag
  is on (`:148-149`).
- A source failure message is the exception's `Message` (`:283`), and it is persisted and shown. Source names are
  `SourceNames` constants (`:290-297`). `Ranking.razor:630` joins failures to snapshots on the source name, so the
  failure source and the timestamp key must be the same string.
- The TV page does not join this way. `TvRanking.razor:635-640` `FailureAffects` hard-codes `TMDb`, `Tautulli` and
  `Sonarr`, so a new TV source lists no affected series until `FailureAffects` gains a case for it (§6.5).
- `MovieScoringInput.IsOnRadarrImportList` (`MovieScoringInput.cs:34`) uses `null` to mean unknown.
- In `ProtectionEvaluator`, list membership gives a `RadarrList` finding (`ProtectionEvaluator.cs:178-189`), and unknown
  membership with the flag on gives `MissingRequiredData` (`:241-246`). `ProtectionReason` is in
  `ProtectionFinding.cs:8-42`. Findings are persisted with `Reason` as text (`ProtectionFindingEntity`).
- The policy is `ScoringPolicyContext` (`ScoringPolicyContext.cs:8-223`) and is persisted as `ScoringPolicyEntity`
  (`ScoringPolicyEntity.cs:8-28`). The repository maps the fields one by one (`ScoringPolicyRepository.cs:55, 88, 121`).
  The settings service carries values forward explicitly (`IRankingSettingsService.cs:103-111`), and so does the E2E
  seeder (`ScenarioSeeder.cs:41`).

### 4.3 TV gathering and protection

- `TvRankingInputGatherer` (`TvRankingInputGatherer.cs:27-131`) turns a source failure into an eligibility finding,
  through `SourceFindings` and `TvInputEnrichment.WithMetadataUnavailable` (`TvInputEnrichment.cs:55`), plus a
  `RankingRunSourceFailure`. It rejects ambiguous TVDb and TMDb identities across the catalog (`:84-101`).
- `SeriesPolicy` (`SeriesPolicy.cs:20-86`) has its own `Validate()`. Its persisted form is `TvPolicySettings`
  (`TvContracts.cs:7-48`) and `TvPolicyEntity` (`TvEntities.cs:3`), mapped in `TvMapping.cs:11` and
  `TvPolicyRepository.cs:45, 85`.
- `SeriesEligibilityEvaluator` and `SeriesProtectionEvaluator` are in `SeriesEvaluator.cs:3-95`. TV snapshot source
  timestamps (`TvSnapshotTimestampEntity`, `TvEntities.cs:230-239`) have a non-nullable `AsOfUtc`. They are written only
  when present (`TvRankingRepository.cs:334-336`).

### 4.4 Deletion revalidation and audit

- `RadarrMovieManagementService.RevalidateAsync` (`IRadarrMovieManagementService.cs:66-127`) loads the policy and rules,
  then credits, then import lists, and reads the Radarr record **last** (`:102`). Vetoes become `DeletionRefusedException`
  (`:125-126`). An unavailable source becomes a veto, and only the caller's cancellation propagates (`:239-263`).
- `SonarrSeriesManagementService.RevalidateAsync` (`ISonarrSeriesManagementService.cs:66-124`) and `GetCurrentVetoesAsync`
  (`:162-230`) do the same. Watch data comes forward from the ranking through `TvInputEnrichment.WithRankedWatch`, and only
  `watch-` findings are carried (`TvInputEnrichment.cs:12-33`).
- Design 08 PR 1 moves both `RevalidateAsync` bodies and `GetCurrentVetoesAsync`, with their helpers, into
  `MovieDeletionRevalidator` and `SeriesDeletionRevalidator` as a pure move, and the services delegate to them. It lands
  before PR 3 (README X1). The line references above are to the code before that move.
- `DeletionAuditor.ExecuteAsync` (`DeletionAuditor.cs:34-121`) persists `DeletionRefusedException.Reasons` as
  `RefusalReasons` (`:129-134`, `DeletionAuditEntry.cs:139`). A veto string is therefore audit data.

### 4.5 UI, E2E host and persistence safety

- `/status` (`Status.razor:70, 83`) builds its four cards and checks from **index-based** arrays, and injects each client
  directly (`:4-7`).
- Ranking details are in `Ranking.razor:321-427` (movies) and `TvRanking.razor:291-398` (TV).
- `ScenarioDefinition` has a `required` member for each client (`ScenarioDefinition.cs:15-23`), and the E2E factory
  registers each fake (`CleanarrE2EHostFactory.cs:77-83`).
- `EntitySafetyTests` (`EntitySafetyTests.cs:10-45`) bans property names containing `username`, `token` and similar, for
  a listed set of entity types. New entities must be added to that list.
- There is no snapshot retention. Ranking runs and snapshots are kept indefinitely, so anything persisted on a snapshot
  stays for good.

## 5. Data model

### 5.1 Client DTOs (`Cleanarr.Seerr`, internal to the integration boundary)

The DTOs bind **only** the fields below. Every other field is left out of the DTO, and `System.Text.Json` ignores
unknown members. That covers `email`, `plexUsername`, `plexToken`, `avatar`, `permissions` on embedded users,
`rootFolder`, `tags` and the rest, so they never reach a .NET object.

```text
SeerrRequestPage    { pageInfo: SeerrPageInfo (required), results: SeerrRequest[] (required) }
SeerrPageInfo       { pages: int, pageSize: int, results: int, page: int }       (all [JsonRequired])
SeerrRequest        { id: int, status: int, type: string, is4k: bool, isAutoRequest: bool?,
                      createdAt: DateTimeOffset (strict UTC converter), media: SeerrMedia, requestedBy: SeerrRequestUser,
                      seasons: SeerrSeasonRequest[]? }
SeerrMedia          { id: int, mediaType: string, tmdbId: int, tvdbId: int? }
SeerrRequestUser    { id: int?, displayName: string? }                           (the whole object is optional)
SeerrSeasonRequest  { seasonNumber: int }
SeerrCurrentUser    { id: int, permissions: long }                                (from auth/me; binds nothing else)
SeerrStatus         { version: string (required) }
```

The public client models are what callers see:

```text
SeerrMediaKind      { Movie, Tv }
SeerrRequestState   { Pending=1, Approved=2, Declined=3, Failed=4, Completed=5, Unknown }  (unknown values map to Unknown)
SeerrMediaRequest   (RequestId, Kind, TmdbId, TvdbId?, State, Is4k, IsAutoRequest, RequestedUtc,
                     RequesterId?, RequesterDisplayName?)
SeerrRequestHistory (Requests, RetrievedUtc, CoversSinceUtc?)   // CoversSinceUtc null = full history
SeerrServerStatus   (Version, CanViewAllRequests)
```

`RequesterDisplayName` is `null` when the display name is blank or **email-shaped** (it contains `@`), because Seerr
falls back to the email address (§3.1). Callers then show "Seerr user #id".

### 5.2 Application models (`Cleanarr.Application/Requests`)

```text
ISeerrRequestHistoryProvider
    Task<SeerrRequestHistory> GetHistoryAsync(DateTimeOffset? since, CancellationToken)
    bool IsConfigured { get; }

MediaRequestIndex                // built once per gather or revalidation from one SeerrRequestHistory
    static MediaRequestIndex Build(SeerrRequestHistory history, RequestCountingOptions options,
                                   DateTimeOffset windowStartUtc)   // asOf - RecentlyRequestedGracePeriod
    RequestHistorySummary ForMovie(int tmdbMovieId)
    TvRequestMatch        ForSeries(SeriesIdentity identity, IReadOnlyList<SeriesIdentity> catalog)

TvRequestMatch   { Summary: RequestHistorySummary?, Conflict: bool, Unverifiable: bool }

SeerrRequestDisplay (Kind, StableKey, LatestRequestedUtc, RequestCount, RequesterDisplayName?, RequesterId)
ISeerrRequesterDirectory  (singleton, in memory, §9.2)
```

`RequestCountingOptions` holds which states, 4K and auto requests count. Its default is decided in O2 and O3. The
recommended default counts every state except `Declined`, and counts both 4K and auto requests.

`windowStartUtc` is `asOf - RecentlyRequestedGracePeriod` from the library's policy, the same instant as the `since`
that deletion passes to `GetHistoryAsync` (§8). A request is **in the window** when it is counted and
`RequestedUtc >= windowStartUtc`, which is the filter `since` applies (§6.1.3 returns rows at or after `since`). That is
the fetch window, inclusive, so it is deliberately one tick wider than the protection test, which treats a request
exactly at the edge as outside (§6.2). Only in-window requests take part in the TV
conflict and unverifiable checks (§6.3.1), so ranking, which reads the full history, and revalidation, which reads only
the window, judge conflicts on the same set of requests. Counts and latest dates still use every counted request
in the history passed in.

### 5.3 Domain models

A single value record is shared by both libraries. It is a value type, not a policy or key, so sharing it does not break
the rule that movies and TV stay independent.

```csharp
// Cleanarr.Domain/Requests/RequestHistorySummary.cs
public sealed record RequestHistorySummary
{
    public required int RequestCount { get; init; }              // >= 0
    public DateTimeOffset? LatestRequestedUtc { get; init; }     // null iff RequestCount == 0
    public required DateTimeOffset AsOfUtc { get; init; }        // when Seerr was read
    // An init-validator enforces the count/latest invariant.
}
```

**Movies**

- `ScoringPolicyContext`:
  - `bool ProtectRecentlyRequestedMovies { get; init; } = false;`
  - `TimeSpan RecentlyRequestedGracePeriod { get; init; } = TimeSpan.FromDays(90);`, which must be positive.
- `MovieScoringInput`: `RequestHistorySummary? Requests { get; init; }`. `null` means unavailable or not gathered.
- `ProtectionReason.RecentlyRequested`, **appended after `Manual`** so existing member positions do not change. Findings
  are stored by name, but appending is still the safe choice.
- `ProtectionEvaluator` gets a new `EvaluateRecentlyRequested`, and `EvaluateMissingRequiredData` gets new branches:

  | Condition (flag on) | Finding |
  |---|---|
  | `Requests is null` | `MissingRequiredData`: "Seerr request history is unavailable or incomplete, so request protection cannot be verified." |
  | `asOf - Requests.AsOfUtc > DataFreshnessThreshold` or `Requests.AsOfUtc > asOf` | `MissingRequiredData`: stale or future-dated request data |
  | `LatestRequestedUtc > asOf` | `RecentlyRequested`: "Requested in Seerr with a future-dated request; protected until it can be verified." |
  | `asOf - LatestRequestedUtc < RecentlyRequestedGracePeriod` | `RecentlyRequested`: "Requested in Seerr on {yyyy-MM-dd}; protected until {yyyy-MM-dd} ({N}-day request window)." |

  The explanation text never names the requester.
- `RankingSnapshot`: `RequestHistorySummary? Requests { get; init; }` for display, and `int? SeerrLatestRequesterId`,
  kept beside the summary rather than inside it so the evaluators never see it.
- `RequestHistorySummary` is built with a constructor that enforces the invariant. `RequestCount` and
  `LatestRequestedUtc` are get-only, so `with { AsOfUtc = ... }` is the only change a caller can make.

**TV**

- `SeriesPolicy` and `TvPolicySettings`: `ProtectRecentlyRequestedSeries` (default `false`) and
  `RecentlyRequestedGracePeriod` (default 90 days). `Validate()` rejects a window that is zero or negative.
- `SeriesScoringInput`: `RequestHistorySummary? Requests` and `bool RequestIdentityConflict`.
- `SeriesEligibilityEvaluator` adds these findings when the flag is on. They follow TV's pattern of unknown data being an
  eligibility blocker.
  - `requests-unavailable`: "Seerr request history is unavailable, incomplete, or stale."
  - `requests-identity-conflict`: "A Seerr request's TVDb and TMDb TV identities point at different series." This is
    also tied to the flag. Deletion fetches Seerr only when the flag is on (§8.2), so a flag-independent finding would
    make ranking and revalidation disagree. For the same reason only in-window requests can raise it (§5.2): deletion
    reads only the window. With the flag off, Seerr data is used for display only, and a conflicting request is simply
    not shown.
- `SeriesProtectionEvaluator` adds `recently-requested`, with the same message shape as for movies and no name.
- `TvRankingItem`: `int? SeerrRequestCount`, `DateTimeOffset? SeerrLatestRequestedUtc`, `DateTimeOffset? SeerrAsOfUtc`,
  and `int? SeerrLatestRequesterId`. `TvMapping.ToItem` copies the first three from the input's summary; the requester
  ID is not on `SeriesScoringInput`, so PR 3 sets it on the item.

### 5.4 Persistence (one migration: `AddSeerrRequestProtection`)

| Table | New columns | Default for existing rows |
|---|---|---|
| `ScoringPolicies` | `ProtectRecentlyRequestedMovies` (INTEGER, not null), `RecentlyRequestedGracePeriodTicks` (INTEGER, not null) | `0`; 90 days in ticks (`77760000000000`) |
| `TvPolicies` | `ProtectRecentlyRequestedSeries`, `RecentlyRequestedGracePeriodTicks` | `0`; 90 days in ticks |
| `RankingSnapshots` | `SeerrRequestCount` (INTEGER, null), `SeerrLatestRequestedUtc` (null), `SeerrLatestRequesterId` (INTEGER, null) | `NULL` |
| `TvSnapshots` | `SeerrRequestCount`, `SeerrLatestRequestedUtc`, `SeerrLatestRequesterId` | `NULL` |

- Seerr's read time is stored as a source timestamp, not a column: key `"Seerr"` in `SnapshotSourceTimestamps` for movies,
  and in `TvSnapshotTimestamps` for TV, written only when the data was available.
- No new table. Under owner decision O1 the latest requester's Seerr user ID is persisted, as an opaque integer, and no
  requester name or email is.
- The 90-day tick defaults for existing rows are set in the migration's `Up`, not in the EF model, so a new row always
  stores the value the repository writes.
- Movies: a non-null `Requests` is authoritative for the `"Seerr"` timestamp when a snapshot is saved, so the read time
  survives even if the caller left the key out. On read, `Requests` is rebuilt only from a non-null count and a non-null
  `"Seerr"` timestamp that satisfy the invariant; anything else reads as `null`, which means unavailable.
- Existing tables keep their names. Generate the migration with
  `dotnet ef migrations add AddSeerrRequestProtection --project src\Cleanarr.Persistence --startup-project src\Cleanarr.Persistence`.
  The design-time `CleanarrDbContextFactory` uses a throwaway `cleanarr-design.db`, so the tool never builds or starts
  the web host or loads its keys. Regenerate the model snapshot with the tool and do not edit it by hand.

## 6. Per-project changes

### 6.1 New project `src/Cleanarr.Seerr`

Its csproj copies `Cleanarr.Tautulli.csproj`: `net11.0` and `Microsoft.Extensions.Http` 11.0.0. It references no other
Cleanarr project. Add it to `Cleanarr.slnx`, and reference it from `Cleanarr.Application`, `Cleanarr`,
`Cleanarr.E2EHost` and `Cleanarr.Integrations.Tests`.

Files: `SeerrOptions.cs`, `SeerrServiceCollectionExtensions.cs`, `ISeerrClient.cs`, `SeerrClient.cs`,
`UnconfiguredSeerrClient.cs`, `SeerrNotConfiguredException.cs`, `SeerrRateLimitExceededException.cs`,
`SeerrUtcDateTimeOffsetConverter.cs`, `Dtos/*.cs`, `Models/*.cs`, `_usings.cs`.

#### 6.1.1 Interface

```csharp
public interface ISeerrClient
{
    bool IsConfigured { get; }
    Task<SeerrServerStatus> GetStatusAsync(CancellationToken cancellationToken = default);
    /// since == null: full history. Otherwise the newest-first pages until a request older than since.
    Task<SeerrRequestHistory> GetRequestHistoryAsync(DateTimeOffset? since, CancellationToken cancellationToken = default);
}
```

There are no write methods. Stage 1 only reads (§15).

#### 6.1.2 Registration

```csharp
public static IServiceCollection AddSeerrClient(this IServiceCollection services, Action<SeerrOptions> configure)
```

It follows the Sonarr shape:

- `Validate` that `BaseUrl` is an absolute http or https URL with a host and no query or fragment.
- `Validate` that `ApiKey` is not blank and has no `\r` or `\n`.
- `Validate` that `PageSize` is between 1 and 500, `MaxRequests` between 1 and 1,000,000, and `MaxRateLimitRetries`
  between 0 and 5.
- `Validate` that `Timeout` is between 1 second and 5 minutes.
- `ValidateOnStart()`.
- `AddHttpClient<ISeerrClient, SeerrClient>` sets:
  - `BaseAddress`, normalized to end in `/`, which keeps any reverse-proxy prefix;
  - `Accept: application/json`;
  - `X-Api-Key` through `TryAddWithoutValidation`, after validation;
  - `Timeout = options.Timeout`;
  - and calls `.RemoveAllLoggers()`.

`UnconfiguredSeerrClient` is a public sealed class. `IsConfigured` is `false`, and every method throws
`SeerrNotConfiguredException`, which derives from `InvalidOperationException`. The Application layer registers it with
`TryAddSingleton` as a fallback (§6.3.6).

#### 6.1.3 Request history algorithm

For each fetch:

1. Call `GET api/v1/auth/me`. If `permissions & (2 | 16 | 16384)` is zero, throw `InvalidDataException("The Seerr API key
   cannot view every request, so request history would be incomplete.")`. Nothing else from the user is read.
2. Page through `GET api/v1/request?take={PageSize}&skip={skip}&filter=all&sort=added&sortDirection=desc&mediaType=all`.
   Always send `take`, because the server default is 10.
3. Check every page, and fail with `InvalidDataException` (message has no URI or body) if any of these holds:
   - `pageInfo` or `results` is missing;
   - `pageInfo.results < 0`;
   - `pageInfo.results` differs from the first page's value. A request was added or removed mid-paging, and offset
     paging may have skipped or repeated a row. **Any** change fails the fetch, an insert as much as a delete. The
     caller retries on the next ranking run or deletion attempt.
   - `results.Count > PageSize`.
4. Validate strictly only what correlation and the window need, and fail the whole history on the first row that
   breaks one of these:
   - `id > 0`;
   - `type` is `movie` or `tv`, and equals `media.mediaType`;
   - `media.tmdbId > 0`;
   - `createdAt` has an explicit offset, is converted to UTC, and lies between 2000-01-01 and 9999.

   Fields that only add detail are read leniently and never fail a fetch, because with the rule on a single odd row
   would refuse every deletion:
   - a `media.tvdbId` that is missing, zero or negative is treated as absent, and on a `movie` row it is ignored;
   - a missing `requestedBy`, or one with a non-positive `id`, gives `RequesterId = null` and no display name;
   - `seasons` is not validated.

   All of these are conservative. An absent `tvdbId` can only make a series unverifiable (§6.3.1), never unmatched.
5. Dedupe by request `id`. Because step 3 already fails on any change in the total, a duplicate ID can only come from a
   server that repeats a row. An identical duplicate is ignored. A duplicate with different content fails.
6. Order: with `sortDirection=desc`, a row whose `createdAt` is newer than the previous row's (ties allowed) fails as
   "unstable ordering", as in Tautulli.
7. Stop conditions:
   - A short or empty page while `seen < pageInfo.results` fails as truncated.
   - `since != null`: stop after the first page whose oldest row is before `since`. Every row at or after `since` has
     then been seen, because the order is descending. Return only those rows, with `CoversSinceUtc = since`.
   - `since == null`: page until `seen == pageInfo.results`. A final count mismatch fails.
   - `seen > MaxRequests` fails as truncated. The history is never returned silently capped.
8. Check `cancellationToken.ThrowIfCancellationRequested()` between pages.

A request inserted or deleted while paging is in progress changes `pageInfo.results`, and the fetch fails. A request
inserted after the last page has been read is not seen, which is the same as it arriving after the check.

#### 6.1.4 Strict timestamps

`SeerrUtcDateTimeOffsetConverter` parses with `DateTimeStyles.RoundtripKind` and rejects a value whose source string has
no `Z` and no `±hh:mm` offset. Otherwise `System.Text.Json` would read the value with the local offset, silently.

#### 6.1.5 Error translation, retries and cancellation

| Condition | Thrown |
|---|---|
| Transport failure | `HttpRequestException("The Seerr request failed.", null, status)` |
| Non-success status (401, 403, 404, 5xx) | `HttpRequestException($"Seerr returned HTTP status {code}.", null, status)` |
| 429 | Retry GET only, honouring `Retry-After` (delta or date), capped at 30 s, else exponential backoff, up to `MaxRateLimitRetries`. Then `SeerrRateLimitExceededException : HttpRequestException` |
| HttpClient timeout (OCE without caller cancellation) | `HttpRequestException("The Seerr request timed out.")` |
| Caller cancellation | `OperationCanceledException("The Seerr request was canceled.", token)` |
| `JsonException` or `IOException` | `InvalidDataException("Seerr returned an invalid response.")` or `"... an incomplete response."` |
| Validation failures above | `InvalidDataException` with a fixed message |

- No message contains the base URL, the API key, a query string, a response body, a requester name, or a title.
- Every call is a GET, so retrying is safe. The client has no non-idempotent calls.
- After a retry the whole page is fetched again with the same `skip`. A retry never moves the offset.
- As built (PR 1): the retry delay, a `Retry-After` date and `RetrievedUtc` come from a `TimeProvider`. `SeerrClient`
  takes an optional `TimeProvider` constructor parameter, resolved from DI when one is registered and
  `TimeProvider.System` otherwise, so tests use a provider whose timers fire at once.
- As built (PR 1): `skip`, the truncation check and the total check count raw rows received, and the returned list is
  the deduplicated set, so an identical duplicate never fails a fetch. `MaxRequests` is checked against raw rows read,
  and a full fetch also fails at once when `pageInfo.results` exceeds it.

#### 6.1.6 Status

`GetStatusAsync` calls `api/v1/status`, which requires a non-blank `version`, and then `api/v1/auth/me`. It returns
`SeerrServerStatus(version, canViewAllRequests)`. A 403 from `auth/me` becomes an `HttpRequestException` with status 403.

#### 6.1.7 Tests: `tests/Cleanarr.Integrations.Tests/SeerrClientTests.cs` and `DependencyInjectionTests.cs`

Base URL and registration:

- A base URL with a path prefix and no trailing slash resolves to `{prefix}/api/v1/request`.
- Registration rejects a query, a fragment, a non-http scheme, and a missing host.
- An API key with a line break fails `ValidateOnStart`, and so does `BaseUrl` without `ApiKey` (and the reverse).
- `X-Api-Key` is sent as a header and never appears in the URI. `X-API-User` is never sent.
- The HttpClient has no logging handlers. This is a **new** assertion: `DependencyInjectionTests.cs` does not check this
  today for Tautulli or TMDb.

Pagination and validation:

- Query values are `take`, `skip`, `filter=all`, `sort=added` and `sortDirection=desc`. Three pages are joined.
- Each of these throws `InvalidDataException`:
  - `pageInfo.results` changes between pages, once for an increase and once for a decrease;
  - a short page arrives before the total is reached;
  - a duplicate ID has different content;
  - ordering is unstable;
  - `MaxRequests` is exceeded;
  - `createdAt` has no offset;
  - `type` and `media.mediaType` differ;
  - `tmdbId` is missing or zero.
- These are read leniently and do not throw:
  - an identical duplicate ID is ignored;
  - a movie row with a `tvdbId` keeps no TVDb ID;
  - a zero `tvdbId` is treated as absent;
  - a missing `requestedBy` gives a `null` requester.
- With `since`, paging stops after the first page that crosses `since`, and only rows at or after `since` are returned.
- An `auth/me` without the needed permission bits throws before any `request` call. `ADMIN` alone, `MANAGE_REQUESTS`
  alone and `REQUEST_VIEW` alone each pass.

Privacy:

- JSON with `email`, `plexToken` and `plexUsername` on `requestedBy` maps successfully. Reflection over the public models
  finds no such members.
- A `displayName` containing `@` maps to a `null` `RequesterDisplayName`.

Errors and retries:

- 401, 403 and 500 become `HttpRequestException` with the right status. The message contains neither the key nor the base
  URL.
- A 429 with `Retry-After: 1` is retried. With the budget exhausted, `SeerrRateLimitExceededException` is thrown. A test
  `TimeProvider` or a short delay seam keeps the test fast.
- An HttpClient timeout becomes `HttpRequestException`. Caller cancellation (`WaitingForCancellation`) becomes
  `OperationCanceledException`.
- Malformed JSON and a truncated stream become `InvalidDataException`.

Status:

- `GetStatusAsync` needs a version. A 403 from `auth/me` is a failure, and a 200 with `ADMIN` gives
  `CanViewAllRequests = true`.
- `UnconfiguredSeerrClient` has `IsConfigured == false`, and both methods throw `SeerrNotConfiguredException`.

### 6.2 `Cleanarr.Domain`

- New `Requests/RequestHistorySummary.cs` (§5.3).
- `Scoring/ScoringPolicyContext.cs`: two properties, with validation that the window is positive.
- `Movies/MovieScoringInput.cs`: `Requests`.
- `Protection/ProtectionFinding.cs`: `RecentlyRequested`.
- `Protection/ProtectionEvaluator.cs`: `EvaluateRecentlyRequested`, plus the missing-data branches, called after
  `EvaluateRadarrList` (`:47`).
- `Ranking/RankingSnapshot.cs`: `Requests`.
- `Television/SeriesPolicy.cs`: two properties and validation. `Television/SeriesModels.cs`: `Requests` and
  `RequestIdentityConflict` on `SeriesScoringInput` (`:72`). `Television/SeriesEvaluator.cs`: the new eligibility and
  protection findings.

Tests in `Cleanarr.Domain.Tests` cover both `ProtectionEvaluatorTests` and the TV evaluator tests:

- Flag off: a `null` summary gives no finding.
- Flag on:
  - a `null` summary gives `MissingRequiredData` (movies) or `requests-unavailable` (TV);
  - a request one tick inside the window is protected, and one exactly at the window edge is not, using strict `<` as
    the grace periods do;
  - a future-dated request is protected;
  - stale `AsOfUtc` gives missing data;
  - zero requests gives no finding.
- Explanation strings never contain `{requester}`. A test builds a summary from data that includes a name and checks that
  the name is absent from every finding text.
- The same input evaluates deterministically.
- `SeriesPolicy.Validate` rejects a zero window and a negative window. `ScoringPolicyContext` throws on a zero window
  and on a negative window, since both must be positive.

### 6.3 `Cleanarr.Application`

#### 6.3.1 Provider and index (`Requests/`)

- `SeerrRequestHistoryProvider(ISeerrClient client, IClock clock)` passes calls through. `IsConfigured` reflects
  `client.IsConfigured`.
- `MediaRequestIndex.Build` groups counted requests by key:
  - `(Movie, tmdbMovieId)`;
  - `(Tv, tmdbTvId)`;
  - `(Tv, tvdbId)`, only when a `tvdbId` is present.

  Each group keeps the count, the latest `RequestedUtc` and the requester of that latest request. Where several
  requests share the latest time, the highest request ID wins, so the result is deterministic.
- `ForMovie(tmdbId)` returns a summary, with a count of 0 when there are no requests. Movie IDs are looked up only in the
  movie key space.
- `ForSeries(identity, catalog)`, where `catalog` is every Sonarr series identity in this gather. For each counted TV
  request `R`:
  - Let `A` be the series whose `TmdbId == R.tmdbId`, and `B` the series whose `TvdbId == R.tvdbId`.
  - If `A` and `B` are both non-empty and not the same single series, `R` conflicts.
  - If `B = {X}`, `X.TmdbId` is known and differs from `R.tmdbId`, `R` conflicts for `X`. The same applies the other way
    round for `A` and `tvdbId`.
  - A conflicting `R` belongs to no series. If `R` is in the window (§5.2), it is a **conflict** for every series in
    `A ∪ B` (or for `X`). If it is older than the window, it raises nothing, because revalidation would never see it.
  - Otherwise `R` belongs to the one series in `A ∪ B`.
  - **Unverifiable:** the series has no `TmdbId`, because TMDb TV failed, and at least one counted TV request in the
    window has no `tvdbId`. That request could belong to the series, so its request data is `null`. This mirrors
    `UnresolvedMovieWatchHistory.CouldBelongTo`. A request older than the window never makes a series unverifiable.
  - Ranking passes `windowStartUtc = asOfUtc - policy.RecentlyRequestedGracePeriod` with the full history, and
    revalidation passes `now - window`, the same instant as its `since`. A request at that boundary is in the window
    in both, so the two agree on which requests can conflict or leave a series unverifiable.
- Requests for media not in the library are ignored. They are counted only in a debug-level log as a number, with no IDs.

#### 6.3.2 Movie gathering (`Ranking/RankingInputGatherer.cs`)

- Add the constructor parameter `ISeerrRequestHistoryProvider requests` and `SourceNames.Seerr = "Seerr"`.
- `GatherRequestsAsync(policy, asOfUtc, failures, ct)` runs after import lists (`:62-64`):
  - When Seerr is not configured:
    - flag off: return `(null, null)` and record no failure;
    - flag on: record failure `Seerr`, "Seerr is not configured, so request protection cannot be verified.", and
      return `null`.
  - When Seerr is configured: call `GetHistoryAsync(since: null)`, whatever the flag, because the details view shows
    requests even when the rule is off. On any exception other than the caller's cancellation, record
    `Failure(SourceNames.Seerr, ex, asOfUtc)` and return `null`. The exception message is fixed and safe (§6.1.5).
  - Severity (D14, README X3): a Seerr failure is `Blocking` when `ProtectRecentlyRequestedMovies` is on in the run's
    policy, and `Informational` when it is off. With the flag off, nothing in the policy uses Seerr data, so the
    failure only explains the "unavailable" details text.
- The index is built with `windowStartUtc = asOfUtc - policy.RecentlyRequestedGracePeriod` (§5.2). The window affects
  only the TV checks, so movie counts are unchanged by it.
- Per candidate: `Requests = index?.ForMovie(identity.TmdbId) with { AsOfUtc = asOfUtc }`, and
  `sourceDataTimestamps["Seerr"] = asOfUtc` when available. When Seerr is configured or the flag is on,
  `sourceDataTimestamps["Seerr"] = null` on failure. That way `Ranking.razor:630` can list the movies affected by a
  Seerr failure.
- `RankingWorkflow` copies `input.Requests` onto `RankingSnapshot.Requests`. When the run completes it calls
  `ISeerrRequesterDirectory.Replace(Movie, runId, displays)` (§9.2).
- Update the DI factory at `ApplicationServiceCollectionExtensions.cs:68-74`.

#### 6.3.3 TV gathering (`Television/TvRankingInputGatherer.cs`)

- Add the constructor parameter `ISeerrRequestHistoryProvider requests`.
- Fetch the history once, after the catalog loop and the ambiguity pass (`:84-101`), so the TMDb TV identities are
  resolved.
- When Seerr is unconfigured and the flag is off, record no failure, as for movies. When it is unconfigured with the
  flag on, or configured and the fetch fails, record a `RankingRunSourceFailure("Seerr", <fixed message>)`, and leave
  `Requests = null` on every input. The eligibility evaluator turns that into `requests-unavailable` only when the flag
  is on. The failure is `Blocking` when `ProtectRecentlyRequestedSeries` is on in the run's policy, and `Informational`
  when it is off (D14).
- Otherwise build the index with `windowStartUtc = asOfUtc - policy.RecentlyRequestedGracePeriod` (§5.2) and apply
  `ForSeries` per input: set `Requests`, `RequestIdentityConflict`, and `null` for unverifiable series. Only in-window
  requests can raise a conflict or make a series unverifiable, as at deletion (§8.2).
- When the flag is on and `N > 0`, record a failure "Some Seerr TV requests conflict across TVDb and TMDb TV identities
  for N series." It is `Informational`: each affected series already carries the explicit `requests-identity-conflict`
  finding, which is X3's per-item case, and that finding keeps the series out of every recommendation.
- Use one constant, `"Seerr"`, for both the TV failure source and the TV timestamp key (§6.4), as the movie gatherer
  does with `SourceNames.Seerr` (README X8).
- `TvMapping.ToItem` copies the summary onto `TvRankingItem`. `TvRankingWorkflow` replaces the TV directory on
  completion.

#### 6.3.4 Deletion revalidation

See §8.

#### 6.3.5 Settings

- `ScoringPolicyUpdate` gets the two fields as nullable values, where `null` keeps the current version's value, so a
  caller that does not edit request protection (the settings page before PR 3, the E2E seeder) never resets it.
  `ScoringPolicyOverview` already exposes them through its `Policy`. `RankingSettingsService.SaveScoringPolicyAsync`
  carries them (`IRankingSettingsService.cs:103-111`).
- Validation: a window of 1 to 3650 days.
- Enabling the flag while `!IsConfigured` is **allowed**, and the overview reports `SeerrConfigured = false` so the UI
  can warn. Refusing to save would hide a misconfiguration that fail-closed already handles safely. Owner decision O6 may
  prefer a hard refusal.
- `TvRankingSettingsService` gets the same fields and the same validation.

#### 6.3.6 DI (`ApplicationServiceCollectionExtensions.cs`)

```csharp
services.TryAddSingleton<ISeerrClient, UnconfiguredSeerrClient>();      // host's AddSeerrClient wins if called first
services.AddScoped<ISeerrRequestHistoryProvider, SeerrRequestHistoryProvider>();
services.TryAddSingleton<ISeerrRequesterDirectory, SeerrRequesterDirectory>();
```

The class comment (`:5-11`) changes to list Seerr as optional.

#### 6.3.7 Tests in `Cleanarr.Application.Tests`

- `Requests/MediaRequestIndexTests`:
  - movie and TV key spaces never collide: a TV request with TMDb TV ID 100 does not match a movie with TMDb ID 100;
  - a series matches on TVDb only or on TMDb TV only;
  - TVDb and TMDb TV pointing at two series is a conflict for both;
  - a TVDb match with a differing TMDb TV is a conflict;
  - a request without TVDb against a series without a TMDb ID makes the series unverifiable;
  - window scoping: a conflicting request, or a request without TVDb, older than `windowStartUtc` raises no conflict
    and no unverifiable series, while one exactly at `windowStartUtc` does; moving the window start changes only
    `Conflict` and `Unverifiable`, never the count or latest date of a series that is neither;
  - agreement: the full history at ranking and the same history filtered to `>= since` at revalidation, with the same
    window start, give the same `Conflict` and `Unverifiable` for every series;
  - declined requests are excluded by default;
  - the latest request wins, with a tie broken by the highest ID;
  - the count includes 4K and auto requests by default.
- `Ranking/RankingInputGathererTests`:
  - Seerr unconfigured with the flag off records no failure and gives `Requests == null` with no veto;
  - Seerr unconfigured with the flag on records a failure, and every candidate has `null` requests;
  - Seerr throws `HttpRequestException`, `InvalidDataException`, or `SeerrRateLimitExceededException`: a failure is
    recorded and the run continues;
  - caller cancellation propagates;
  - a Seerr failure source equals the timestamp key `"Seerr"`;
  - a Seerr failure is `Blocking` with the flag on and `Informational` with it off;
  - no failure message contains a requester display name taken from the fake data.
- `Television/TvRankingInputGathererTests` mirrors these, plus the conflict and unverifiable paths. The conflict-count
  failure is `Informational`.
- `Radarr/RadarrMovieManagementServiceTests` and `Television/SonarrSeriesManagementServiceTests` cover the cases in §8.3.
  After design 08 PR 1 they exercise the shared revalidators through the services' delegation, so they stay where they
  are.

### 6.4 `Cleanarr.Persistence`

- `ScoringPolicyEntity` and `TvPolicyEntity` get the new properties. Map them in `ScoringPolicyRepository` (`:55`, `:88`
  defaults, `:121`) and `TvPolicyRepository` (`:45`, `:85`).
- `RankingSnapshotEntity` and `TvSnapshotEntity` get `SeerrRequestCount` and `SeerrLatestRequestedUtc`. Map them in
  `RankingSnapshotRepository.ToEntity` and `ToDomain`, and in `TvRankingRepository`. The `"Seerr"` timestamp goes through
  the existing timestamp tables. Add `AddTimestamp("Seerr", item.SeerrAsOfUtc)` next to `TvRankingRepository.cs:334-336`,
  and read it back into `TvRankingItem.SeerrAsOfUtc` with `SingleOrDefault`, as `"Tmdb"` and `"Tautulli"` are
  (`:389-393`).
- Add migration `AddSeerrRequestProtection` with the column defaults in §5.4.
- The failure severity (README X3) is a `RankingRunSourceFailure` field. PR 3 requires it, because PR 3 records the
  first Seerr failures. If design 04 PR 3 has not already added it, PR 3 adds it, with a migration that adds the column
  to both `RankingRunSourceFailureEntity` (movie runs) and `TvRunFailureEntity` (TV runs) and marks existing rows in
  both `Blocking`, and states the X3 rule in AGENTS.md. If 04 PR 3 merged first, this PR drops its own severity
  migration (README merged sequence, step 8). It is not part of PR 2.
- Tests in `Cleanarr.Persistence.Tests`:
  - `ScoringPolicyRepositoryTests` and `TvPersistenceTests`: new fields round-trip, a new version keeps them, and an
    upgraded database (rows created before the migration) reads `false` and 90 days;
  - `RankingSnapshotRepositoryTests`: `null` and zero-count summaries round-trip separately, and so does the `"Seerr"`
    timestamp;
  - `EntitySafetyTests`: no new entity types. Add a test that `RankingSnapshotEntity` and `TvSnapshotEntity` have
    exactly one property containing `requester`, `user`, `displayname`, or `email`: `int? SeerrLatestRequesterId`.
    It locks in D10 and O1 and must change deliberately if
    O1 chooses persistence.

### 6.5 Web application (`src/Cleanarr`)

- `Program.cs`, after `AddTmdbClient` (`:37-40`):

  ```csharp
  var seerr = builder.Configuration.GetSection("Seerr");
  if (!string.IsNullOrWhiteSpace(seerr["BaseUrl"]) || !string.IsNullOrWhiteSpace(seerr["ApiKey"]))
      builder.Services.AddSeerrClient(options => seerr.Bind(options));
  ```

  This must come before `AddCleanarrApplication`, so the fallback `TryAdd` leaves the real client in place.
  As built (PR 1), the condition lives in `SeerrRegistration.AddCleanarrSeerr(IServiceCollection, IConfiguration)` in
  `src/Cleanarr/Services/SeerrRegistration.cs`, which `Program.cs` calls, so the DI tests in
  `Cleanarr.E2EHost.Tests/SeerrRegistrationTests.cs` exercise the same branch.
- `appsettings.json`: add a `"Seerr": { "BaseUrl": "", "ApiKey": "" }` placeholder. The API key goes in user secrets,
  never in the file.
- `Telemetry/CleanarrTelemetryServiceCollectionExtensions.cs`: Seerr sends its key in a header, so outbound spans need no
  suppression. `PrivacyActivityProcessor` already strips URL tags. Add no telemetry tag or metric dimension with a
  requester, title, or media ID. A run-level metric for the number of Seerr requests counted is optional.
- `Components/Pages/Status.razor`: replace the index-based arrays at `:70` and `:83` with a list of
  `(ServiceStatus, Func<Task<string>>)` pairs, so a new card cannot be paired with the wrong check. Design 05's MDBList
  card lands later and extends this list (historical: item 5 was closed on 2026-12-05, so no MDBList card will land). Inject `ISeerrClient`. The Seerr card:
  - says "Not configured" in a neutral colour, with a hint about the `Seerr` section, when `!IsConfigured`;
  - says "Available" with "Seerr {version}; API key can view all requests" on success;
  - says "Unavailable" with "API key cannot view every request; request history would be incomplete" when the key lacks
    permission;
  - otherwise shows the translated error message.

  It never shows the `auth/me` user name. Add the state `ServiceState.NotConfigured`.
- `Components/Pages/RankingSettings.razor` near `:93` and `TvRankingSettings.razor` near `:63`:
  - a `MudSwitch` "Protect items requested in Seerr" and a `MudNumericField` "Request window (days)";
  - a `MudAlert` warning when Seerr is not configured and the switch is on: "Every deletion will be refused until Seerr
    is configured."
  - Carry the values forward in the save models (`RankingSettings.razor:280, 310, 435`; `TvRankingSettings.razor:298`).
- `Components/Pages/Ranking.razor`, inside the details after the cast block, before "Eligibility" (`:395`), add a
  "Seerr requests" block. Show nothing when Seerr is not configured and the flag is off.
  - Summary unavailable: "Request history unavailable for this ranking."
  - Count 0: "No Seerr requests."
  - Otherwise: "Last requested {date} by {requester}; {count} request(s)." The requester comes from the directory (§9.2).
    Fall back to "Seerr user #{id}" when the display name is unusable, or to "requester shown after the next ranking run"
    when the directory has nothing for this run.
- `Components/Pages/TvRanking.razor`: the same block inside the details (`:291-398`).
- `Components/Pages/TvRanking.razor` `FailureAffects` (`:635-640`) hard-codes `TMDb`, `Tautulli` and `Sonarr`, so a
  `Seerr` failure would list no series. Add a case for the `"Seerr"` source key that matches series whose
  `SeerrAsOfUtc` is null or whose eligibility findings include `requests-identity-conflict` (README X8), so both the
  outage failure and the conflict-count failure list their series. Designs 04 and 05 add their own cases. Whichever
  of the three lands first turns the nested conditional into a switch on the source key, and the others add a case to
  it. This ships in PR 3, with the first TV Seerr failure.
- Use MudBlazor components only, with no new CSS.

### 6.6 `Cleanarr.E2EHost`

- As built (PR 1), `FakeSeerrClient` takes the scenario's `utcNow`, a status, separate status and history exceptions,
  and a delay, and always returns an empty history. PR 3 adds the request list.
- `Fakes/FakeSeerrClient.cs` implements `ISeerrClient` and accepts:
  - a fixed `SeerrServerStatus`;
  - a request list;
  - an optional exception for status and for history, separately;
  - a delay;
  - a "can view all" flag.

  `GetRequestHistoryAsync(since)` filters `>= since` and records each call with its `since`, so host tests can assert
  live revalidation.
- `Scenarios/ScenarioDefinition.cs`: add `ISeerrClient SeerrClient { get; init; } = new UnconfiguredSeerrClient();`. It
  is not `required`, so scenarios that do not care keep compiling.
- `CleanarrE2EHostFactory.cs:77-83`: `builder.Services.AddSingleton(definition.SeerrClient);`.
- `Scenarios/SeerrFixture.cs` holds the synthetic requests. Requesters are named "Synthetic Requester A" and "Synthetic
  Requester B". One extra requester has an email-shaped display name, built at runtime under the reserved `.example`
  top-level domain (README X8), to exercise the fallback. Every ID is synthetic.
- Scenario data. Shared scenarios keep both request rules **off**, so the existing assertions about which rows are
  rankable, protected or recommended do not change. Protection is exercised on isolated hosts (§6.7).
  - **Populated:** Seerr is healthy, with display-only data.
    - One movie was requested 10 days before `UtcNow`, and one 400 days before.
    - One series has a request inside the window. Another has a request inside the window whose TVDb and TMDb TV
      identities conflict.
    - `ScenarioSeeder` (`:41` and its TV counterpart) copies the new policy fields with their defaults.
  - **IntegrationErrors:** Seerr history throws `HttpRequestException`, and the status card shows "Unavailable". With the
    rules off, the only visible effects are the `Informational` `Seerr` entry in the ranking warnings and "Request
    history unavailable" in the details.
  - **Empty:** Seerr is unconfigured, and the status card shows "Not configured".
  - **ProtectedIncomplete:** unchanged.
  - **Loading:** a delayed fake Seerr.
- Existing tests to re-check because Populated and IntegrationErrors change:
  - the status card count and order in `PopulatedScenarioTests` and `IntegrationErrorsScenarioTests`. Seerr adds a
    fifth card to the four at `1350c4c`; design 05's MDBList card comes later (historical: item 5 was closed on 2026-12-05, so no MDBList card will land);
  - the warning-list assertions in `IntegrationErrorsScenarioTests`;
  - any snapshot-count assertions in `CleanarrE2EHostFactoryTests` and `TvScenarioTests`. Seerr adds no rows there, but
    it does add source timestamps.
- `E2EScenario` doc comments mention Seerr where it applies.

### 6.7 Test projects

- `Cleanarr.E2EHost.Tests/DeletionRevalidationTests.cs`: see §8.3.
- `TelemetryPrivacyTests.cs`: after a Populated run and a refused deletion, captured logs, spans and metrics contain no
  synthetic requester name and no Seerr API key.
- `TvFixtureTests.cs`: the conflict fixture is deterministic.
- `Cleanarr.E2E.Tests`:
  - `PopulatedScenarioTests`: the status page has one more card than before, with Seerr "Available", and movie and TV
    details show the "Seerr requests" block with date, synthetic requester and count.
  - `IntegrationErrorsScenarioTests`: the Seerr card is "Unavailable", and the movie and TV ranking warnings include
    `Seerr`. On the TV page its details list the affected series (§6.5 `FailureAffects`).
  - `EmptyScenarioTests`: the Seerr card is "Not configured", and no requests block appears.
  - `IsolatedStateChangeTests` and `TvIsolatedStateChangeTests`, on an `IsolatedHostFixture` per test:
    - enabling the rule on the settings page creates a new policy version, and recommendations are withheld until the
      next run;
    - after a manual run, the movie requested 10 days earlier is protected as `RecentlyRequested`, with a finding text
      that has a date and no name, and the 400-day movie stays rankable;
    - a TV conflict series shows `requests-identity-conflict`;
    - on a host whose Seerr fails, enabling the rule protects every candidate for missing data, and a delete is refused
      and appears in `/deletions` as `Refused`;
    - the not-configured warning appears when the rule is enabled on a host without Seerr.
  - `RouteMatrix` needs no change, because no route is added. `Endpoints_AnonymousSet_MatchesAllowlist` and
    `RoutableComponents_RequireAuthorization_ExceptLoginAndError` still pass unchanged.

## 7. Ranking behavior

| Seerr state | Flag off | Flag on |
|---|---|---|
| Not configured | No failure, no veto; details show nothing | `Blocking` source failure "Seerr is not configured…"; movies `MissingRequiredData`; TV `requests-unavailable` |
| Available, no request in window | Details show requests | Not protected by this rule |
| Available, latest request inside window | Details show requests | Protected (`RecentlyRequested` / `recently-requested`) |
| Unreachable, 403, timeout, 429 exhausted | `Informational` source failure, details "unavailable" | `Blocking` source failure and missing-data veto on every candidate |
| Truncated, changed mid-paging, malformed, or permission missing | Same as unreachable | Same as unreachable |
| TV identity conflict, request in the window | Conflicting request not shown; no finding | Eligibility blocker `requests-identity-conflict` for every series involved, and one `Informational` conflict-count failure |
| TV identity conflict, request older than the window | Conflicting request not shown; no finding | Conflicting request not shown; no finding, as at deletion |
| TV series unverifiable (in-window request without TVDb) | `null` requests, no veto | `requests-unavailable` for that series |

Further points:

- A Seerr failure never fails the run, never removes a protection, and never changes another source's data.
- Severity follows the run's own library policy (D14). The movie and TV flags are independent, so the same Seerr outage
  can be `Blocking` on one library's run and `Informational` on the other's.
- The rule is part of the policy version. Changing it creates a new version, and the existing checks withhold
  recommendations until the next run: for movies, "recommendations are withheld when the ranking used another policy
  version" (AGENTS.md); for TV, `snapshots.Any(s => s.PolicyVersion != policy.PolicyVersion)` at
  `TvRankingServices.cs:139`.
- A `"Seerr"` source timestamp of `null` changes nothing except the warning list. The other consumers of
  `SourceDataTimestamps` read only the `Tautulli` key (`IRadarrMovieManagementService.cs:275`) and the `Tmdb` key
  (`StorageRecommendationWorkflow.cs:118`). The only effect is that `Ranking.razor:630` lists the affected movies under
  the Seerr failure, which is the point. The TV page does the same only once `FailureAffects` has its `Seerr` case
  (§6.5).
- Manual runs and scheduled runs both go through `RankingScheduler`. Each run fetches the full history once. For a
  history of `R` requests that costs `ceil(R / PageSize) + 1` GETs. With the default page size of 100 and 2,000 requests,
  that is 21 GETs per library per run.

## 8. Deletion revalidation and audit

Both checks go into the shared revalidators that design 08 PR 1 extracts from the management services (D13, README
X1). PR 3 therefore lands after 08 PR 1. Line references below are to the management-service code at `1350c4c`, which
08 PR 1 moves unchanged. Manual, season and automated deletions then all run the same Seerr check.

### 8.1 Movies (`MovieDeletionRevalidator`)

- Add the constructor dependency `ISeerrRequestHistoryProvider requests` to the revalidator.
  `RadarrMovieManagementService` gets no new dependency.
- Add `TryGetRequestSummaryAsync(tmdbId, policy, ct)`, which returns `RequestHistorySummary?`. It is called after
  `TryGetImportListMembershipAsync` (`:99`) and **before** `client.GetMoviesAsync` (`:102`), so Radarr is still read last.
  - Flag off: return `null` without calling Seerr. A `null` summary with the flag off produces no finding.
  - Flag on: `since = clock.UtcNow - policy.RecentlyRequestedGracePeriod`, then `GetHistoryAsync(since)`, then
    `MediaRequestIndex.Build(history, options, since).ForMovie(tmdbId) with { AsOfUtc = now }`.
  - Any exception except the caller's cancellation returns `null`, which `ProtectionEvaluator` turns into
    `MissingRequiredData`. This includes `SeerrNotConfiguredException`, HTTP errors, `InvalidDataException` for
    truncation or permission, and timeouts. It is the same shape as `:239-263`.
- `GetCurrentVetoesAsync` sets `Requests = summary` on the rebuilt `MovieScoringInput` (`:169-179`).
- Unchanged: `DeletionAuditor`, the session gate, and the "pending write blocks the DELETE" logic. A Seerr veto surfaces
  as `DeletionRefusedException`. The attempt is audited as `Refused`, with `DeleteRequestSent = false` and the veto
  string, which contains no name, in `RefusalReasons`.
- Example veto strings:
  - `RecentlyRequested: Requested in Seerr on 2026-11-20; protected until 2027-02-18 (90-day request window).`
  - `MissingRequiredData: Seerr request history is unavailable or incomplete, so request protection cannot be verified.`

### 8.2 TV (`SeriesDeletionRevalidator`)

- Add the constructor dependency `ISeerrRequestHistoryProvider requests` to the revalidator.
  `SonarrSeriesManagementService` gets no new dependency.
- In `RevalidateAsync`, after the policy and rules are loaded (`:77-88`) and before `inventory.GetSeriesAsync` (`:99`):
  - if the flag is on, fetch `GetHistoryAsync(now - window)`;
  - keep the result as `SeerrRequestHistory?`, where `null` means it failed.
- In `GetCurrentVetoesAsync`, after metadata enrichment and the ambiguity check (`:185-212`), build the index with
  `windowStartUtc = since` (`now - window`) and apply `ForSeries` against the current Sonarr catalog. Set `Requests`
  and `RequestIdentityConflict` on the input, and set `Requests = null` when the history failed or the series is
  unverifiable. Ranking scopes the conflict and unverifiable checks to the same window (§5.2, §6.3.1), so a request
  that conflicts only outside the window refuses neither at ranking nor here.
- This is a **live recomputation**. `TvInputEnrichment.WithRankedWatch` (`TvInputEnrichment.cs:14-33`) carries forward
  only `watch-` findings, so the snapshot's `requests-*` findings are deliberately not carried. Keep request findings out
  of the `watch-` prefix.
- `SeriesEvaluator` then produces `requests-unavailable`, `requests-identity-conflict` or `recently-requested`, and they
  become vetoes through the existing `$"{Code}: {Message}"` mapping (`:218-222`).
- **Season deletion (design 06)** inherits this. Its revalidation calls `SeriesDeletionRevalidator` for every
  series-level check, so the live, windowed Seerr fetch runs before each season deletion too, with no second
  implementation (README X1). On the ranking side, a season carries every series finding except an explicit exclusion
  list (README X2), so `requests-unavailable`, `requests-identity-conflict` and `recently-requested` reach season
  candidates without any change in design 06. They must stay off that exclusion list.

### 8.3 Revalidation tests

Application tests run against fake stores and a fake `ISeerrRequestHistoryProvider`, and the E2E host tests repeat them
through `FakeSeerrClient`:

1. **A request made after the ranking refuses deletion.** The ranking had zero requests. Before the delete, the fake
   adds a request one day old. The result is `DeletionRefusedException` with `RecentlyRequested`, the DELETE fake is
   never called, and the audit is `Refused`. This is the key acceptance test for D5.
2. With the flag on and Seerr unreachable, the result is a refusal with `MissingRequiredData`, and no DELETE.
3. With the flag on and Seerr not configured, the result is a refusal, and no DELETE.
4. With the flag on and a truncated or permission-limited history (`InvalidDataException`), the result is a refusal.
5. With the flag off and Seerr unreachable, deletion proceeds and Seerr is never called.
6. With the flag on and the latest request outside the window, deletion proceeds. The fake records
   `since == now - window`.
7. Caller cancellation during the Seerr fetch propagates. The audit is `Failed/Cancelled` and the DELETE is never sent.
8. Seerr is called before the final Radarr or Sonarr read. Assert the order in the fake call log.
9. TV: a conflicting identity in Seerr, or an unverifiable series, refuses deletion when the request is in the
   window. A conflicting request older than the window refuses nothing, matching the ranking (§6.3.1).
10. No `RefusalReasons` entry and no log line contains the synthetic requester name.

### 8.4 Cost of a bulk delete

Each confirmed item runs its own windowed fetch. That is one `auth/me` call plus `ceil(requests in window / PageSize)`
request pages, usually 1 page for a 90-day window. A bulk delete of 30 movies is about 60 GETs, run one after another,
because delete actions run one at a time.

A shared cache was considered and rejected:

- A scoped cache lives for the whole Blazor circuit, which is far longer than "immediately before".
- Even a short-lived cache would let a request made seconds earlier slip through.

The per-title endpoints `GET /movie/{id}` and `GET /tv/{id}` were also rejected. They go through Seerr's TMDb proxy, and
their `mediaInfo.requests` shape was not verified.

## 9. Requester data and privacy

### 9.1 Where text is persisted or emitted today, and the rule for each

| Sink | Persisted | Rule |
|---|---|---|
| Movie `ProtectionFindingEntity.Explanation`, TV `TvSnapshotFindingEntity.Message` | Yes, forever | Date and window only |
| `DeletionRefusedException.Reasons` → `DeletionAuditReasonEntity` | Yes, forever | Date and window only |
| `RankingRunSourceFailure.ErrorMessage` (`ex.Message`, `RankingInputGatherer.cs:283`) | Yes | Fixed client messages only |
| Exception messages from `Cleanarr.Seerr` | They become failures | No URI, key, body, name, or title |
| `ILogger` | Log sinks | Counts and exception type names only |
| OpenTelemetry | Exporters | No requester, title, or media-ID tags. URL tags are already stripped |

### 9.2 Recommended handling of requester names (D10, owner decision O1)

- **Persisted:** per snapshot, the request count, the latest request date, and the latest requester's Seerr user ID
  (owner decision O1, option (b)). The count and date are item-level aggregates like
  `LastWatchedUtc`.
- **In memory only:** `ISeerrRequesterDirectory`, a singleton. For each library it holds the run ID and, per stable key
  (TMDb movie ID, or Sonarr ID for TV), a `SeerrRequestDisplay`: the latest requester's display name, or `null`, and the
  Seerr user ID.
  - `Replace(library, runId, entries)` swaps the whole map when a run completes.
  - Ranking pages use an entry only when its run ID equals the snapshot run being shown, so a failed or newer run never
    shows mismatched names.
  - The map is lost on restart. Details then show "requester shown after the next ranking run".
- **Never stored or shown:** email, Plex user name, avatar, permissions, or an email-shaped display name.
- **Shown:** the display name in the ranking details only. It is not on the deletion confirmation dialog, not in
  `/deletions`, and not in the ranking table columns.

Alternatives for O1:

- (b) Persist the Seerr user ID only, an opaque integer. Stage 2 will need it.
- (c) Persist the display name on snapshots. Without a retention policy it is kept forever, and it reverses
  `RankingSnapshotEntity.cs:6`.

Either one needs a deliberate update to `EntitySafetyTests` and to the AGENTS.md persistence statement.

## 10. Configuration

| Key | Default | Notes |
|---|---|---|
| `Seerr:BaseUrl` | empty | Absolute http or https URL. A path prefix is kept, and a query or fragment is rejected. Leaving both keys empty means Seerr is not configured. |
| `Seerr:ApiKey` | empty | Required once either key is set. No line breaks. Store it in user secrets or `Seerr__ApiKey`. Never log it. |
| `Seerr:PageSize` | `100` | Requests per page (1–500). Always sent as `take`. |
| `Seerr:MaxRequests` | `50000` | Safety cap. More than this is a truncation failure, never a silent cap. |
| `Seerr:MaxRateLimitRetries` | `2` | Extra attempts after a 429, GET only (0–5). |
| `Seerr:Timeout` | `00:00:30` | HttpClient timeout per request (1 s – 5 min). |

Settings edited in the UI are versioned policy fields, not configuration:

- Movie policy: "Protect movies requested in Seerr" (default off) and "Request window (days)" (default 90).
- TV policy: "Protect series requested in Seerr" (default off) and "Request window (days)" (default 90).

## 11. PR breakdown

All four PRs target `main` from branches named `feature/seerr-client-status`, `feature/seerr-request-domain`,
`feature/seerr-request-protection` and `feature/seerr-request-details`. Each one runs `dotnet build Cleanarr.slnx` and
`dotnet test Cleanarr.slnx`. PRs that touch Razor also run `atom UiTestHeadless`.

Dependencies on other designs (README "Merged sequence", step 8):

- PR 3 depends on design 08 PR 1, which extracts the shared revalidators (X1).
- Design 04 PRs 1-3 run in parallel. Whichever of 03 PR 2 and 04 PR 2 merges second rebases its TV policy migration onto
  the other's.

### PR 1: `Cleanarr.Seerr` client and `/status` card

**Status:** implemented. The §3.2 assumptions are still unconfirmed against a recorded response from a real Seerr
server, and the oldest supported Seerr version (O7) is not yet pinned. Both are owner items before this PR merges.

**Scope:**

- §6.1 in full.
- The `Program.cs` registration and the `appsettings.json` placeholder.
- The `UnconfiguredSeerrClient` fallback in Application DI.
- `Status.razor` with the Seerr card and the de-indexed check list.
- `FakeSeerrClient`, with status only plus an empty history.
- `ScenarioDefinition.SeerrClient` and the E2E factory registration.
- Status E2E assertions for the Populated, IntegrationErrors and Empty scenarios.

**Acceptance:**

- Every test in §6.1.7 passes.
- `/status` shows a Seerr card next to the existing cards, each check independent, and a failing Seerr does not affect
  the others.
- An unconfigured Seerr shows "Not configured".
- No Seerr data reaches ranking.
- Proven by tests, never by starting `src/Cleanarr`, which AGENTS.md forbids for agents:
  - a DI test shows that a service collection built the way `Program.cs` builds it, with no `Seerr` keys, resolves
    `UnconfiguredSeerrClient`;
  - a DI test shows that one with only `Seerr:ApiKey` fails `ValidateOnStart` with the validation message;
  - the E2E host, which has no `Seerr` configuration, starts in `CleanarrE2EHostFactoryTests`.

### PR 2: Domain models, policy fields and persistence

**Status:** implemented. It follows owner decision O1 and adds `SeerrLatestRequesterId` to both snapshot tables in
the same migration (§5.4). The migration was generated by the EF Core 11 design package, which also rewrote the model
snapshot in its own layout.

**Scope:**

- §6.2 and §6.4: the domain records, policy fields, evaluator branches, entities, repositories and migration.
- The Application contracts the persistence mapping needs: the two policy fields on `TvPolicySettings` and
  `TvMapping.ToDomain`, and on `TvRankingItem` the Seerr fields `int? SeerrRequestCount`,
  `DateTimeOffset? SeerrLatestRequestedUtc` and `DateTimeOffset? SeerrAsOfUtc` (§5.3), copied by `TvMapping.ToItem`.
  `TvRankingRepository` reads and writes them (§6.4). Nothing sets them until PR 3.
- Settings service and DTO fields **without** UI controls.

**Acceptance:**

- The domain tests in §6.2 and the persistence tests in §6.4 pass.
- The migration upgrades a database with existing policies to `false` and 90 days. If design 04 PR 2 merged first,
  the migration is regenerated on top of `AddSonarrImportListProtection`.
- Existing ranking and deletion tests are unchanged and pass.
- The rule cannot be enabled from the UI yet, so there is no change in behavior.

### PR 3: Gathering, correlation and deletion revalidation, with the settings toggles

**Status:** implemented. Where the code differs from the sections above:

- `MediaRequestIndex.Build` takes the instant to stamp every summary with (the run's pinned instant, or the
  revalidation instant) instead of callers applying `with { AsOfUtc = ... }`, so a fetch that finishes after the pinned
  instant can never read as future-dated. `MatchSeries(catalog)` returns every series' match at once; `ForSeries`
  uses it.
- `ForSeries` also treats a request whose IDs name more than one series (duplicate IDs in the catalog) as a conflict,
  and makes a series with no stable ID at all unverifiable while an in-window request matches no series.
- The requester of the latest request travels beside the inputs (`RankingCandidate.LatestRequester` and
  `TvGatheringResult.Requesters`), never on `MovieScoringInput` or `SeriesScoringInput`.
- The revalidators are built by the management services with `new`, so each service gained one constructor
  parameter, `ISeerrRequestHistoryProvider`, which it passes through. That is the only change to the services.
- Requests for media not in the library are ignored, with no debug log of their count.
- No earlier PR had added the X3 severity, so this PR adds `SourceFailureSeverity` and the
  `AddSourceFailureSeverity` migration, which marks existing movie and TV failure rows `Blocking`.

**Scope:**

- §6.3: provider, index, both gatherers, DI.
- §8: the Seerr checks in the shared `MovieDeletionRevalidator` and `SeriesDeletionRevalidator` from design 08 PR 1,
  which must have merged. The management services are not edited.
- The X3 severity on every Seerr failure (D14), adding the severity field if no earlier PR has (§6.4).
- The `Seerr` case in `TvRanking.razor` `FailureAffects` (§6.5).
- The requester directory, filled but not yet displayed.
- The settings switches and window fields with the not-configured warning (§6.5). They ship here, never before
  revalidation (D12).
- Full `FakeSeerrClient` history and the E2E scenario data for protection.
- The E2E host revalidation tests (§8.3).

**Acceptance:**

- Every test in §6.3.7 and §8.3 passes, including "a request made after the ranking refuses deletion".
- With the rule on and Seerr unconfigured or down, every movie and series is protected and every delete is refused and
  audited as `Refused`.
- With the rule off, behavior matches `main` except for the extra Seerr source timestamp and an `Informational` source
  failure when Seerr is configured and failing. With the rule on, a Seerr failure is `Blocking`.
- A TV Seerr failure lists its affected series on `/ranking/tv`.
- The isolated E2E settings and protection tests pass.
- Existing Populated, IntegrationErrors, ProtectedIncomplete and TV scenario tests pass without changes to their
  protection or recommendation assertions.
- Telemetry and privacy tests show no requester names.

### PR 4: Requester context in ranking details, and documentation

**Status:** implemented. Where the code differs from the sections above:

- The block is the shared `Components/Shared/SeerrRequestDetails.razor`, used by both pages. Its text comes from
  `SeerrRequestDescription` in `Cleanarr.Application/Requests`, so the wording is unit tested.
- `RankingOverview` and `TvRankingOverview` gain `ShowSeerrRequests` and `Requesters` (keyed by TMDb movie ID or
  Sonarr series ID). The query services fill `Requesters` from the directory for the snapshot run only.
- "Show nothing when Seerr is not configured and the flag is off" is decided from the data: the block shows when Seerr is
  configured, when any snapshot carries a request summary, or when the snapshot run recorded a `Seerr` failure. The
  movie run record is loaded only for the latest run, so an older snapshot run counts only through its snapshots.
- The texts are "Last requested {date} by {requester}; {n} request(s).", "Seerr user #{id}" for a blank or email-shaped
  name, "an unknown Seerr user" when Seerr supplied no ID, and, with no directory entry for the run,
  "Last requested {date}; {n} request(s). Requester shown after the next ranking run." The date is the server's local
  short date.
- The restart case is tested in an isolated browser test that replaces the directory's movie map with another run's,
  the state a restart leaves, rather than restarting the host, which the E2E host does not support.

**Scope:**

- The details blocks in `Ranking.razor` and `TvRanking.razor`.
- The directory lookup in the ranking query services.
- The remaining E2E assertions (§6.7).
- README, AGENTS.md and ROADMAP.md updates (§12).

**Acceptance:**

- Details show the date, count and synthetic requester.
- An email-shaped name falls back to "Seerr user #id".
- After a host restart in a host test, the block shows the "after the next ranking run" text.
- Every changed sentence in the docs matches the code.

PR 4 could be merged into PR 3 if the reviewer prefers three PRs. The split keeps the safety-critical PR 3 free of
display code.

## 12. Documentation updates

**README.md**

- `:128`: Seerr row: "Authenticated status and paginated request history (read only)".
- `:38`, `:50` and `:130` ("The `/status` page currently checks Radarr, Sonarr, Plex, and Tautulli."): `/status` also
  checks Seerr, which reads "Not configured" when unset. Keep the TMDb and Plex sentences that follow `:130`. These
  sentences are shared with design 05's MDBList card, which lands later and writes their final wording (README X8) (historical: item 5 was closed on 2026-12-05, so no MDBList card will land), so
  this PR adds only Seerr and fixes no total that 05 would contradict.
- The Configure table (`:233-246`): add the `Seerr` section, and a note that Seerr is optional and the API key belongs in
  user secrets.
- "Ranking behavior" and "TV ranking": the request-window rule, off by default, independent per library, and part of
  the policy version. While it is on, a Seerr outage protects everything and refuses deletions.
- A short "Using Seerr request tags instead" note (§2).
- `:389`: remove "Seerr request context" from the list of unimplemented items, as the sentence stands when PR 4 lands.
  Design 04 edits the same sentence, so remove only this phrase and keep whatever else is still listed. Keep stage 2
  and Seerr writes listed as not implemented.

**AGENTS.md**

- `:16` and `:47`: replace the "no `Cleanarr.Seerr`" text with the project and its boundaries. Seerr is read only.
  Stage 2 and clearing Seerr records after deletion are not implemented. `:16` is shared with design 04 and other
  roadmap designs: edit only the Seerr phrase in the sentence as it then stands, and whichever PR lands second leaves
  the sentence consistent (README X8).
- `/status` wording: add an optional Seerr check to the route-table row and to "`/status` must continue checking
  Radarr, Sonarr, Plex, and Tautulli independently". Both are shared with design 05's MDBList card. This PR adds only
  the Seerr part, and design 05, which lands later, rewrites them to cover both optional cards (README X8) (historical: item 5 was closed on 2026-12-05, so no MDBList card will land).
- Repository layout: `src/Cleanarr.Seerr/ - Seerr API client (optional integration)`.
- Configuration and security (`:244`): add `Seerr` to "The application binds `Radarr`, `Sonarr`, `Plex`, `Tautulli`,
  and `Tmdb` typed options in `Program.cs`", and say that it is bound only when `Seerr:BaseUrl` or `Seerr:ApiKey` is set
  (D3).
- Integration rules: Seerr is the only optional client. Design 05 rewrites this sentence when MDBList lands (historical: item 5 was closed on 2026-12-05, so no MDBList card will land).
  - `UnconfiguredSeerrClient` fails closed.
  - Always send `take`.
  - Check `auth/me` permissions before trusting history.
  - Never send `X-API-User`.
  - DTOs must not bind user fields other than `id` and `displayName`.
- Architecture: request history is fetched live at deletion by the shared revalidators, never carried forward, and
  fetched before the final manager read. A Seerr failure is `Blocking` only while that library's request rule is on.
- Persistence: snapshots carry request aggregates, not requester identity. Requester names live only in memory.
- The "Scoring, eligibility, and protection rules" section: the request-window rule and the TV identity-conflict rule,
  which considers only requests inside the window at both ranking and deletion.
- Optionally note that `Technology and build settings` says .NET 10 while projects target `net11.0` and `global.json` pins
  11.0.0. That mismatch predates this work.

**ROADMAP.md**

- Stage 1 shipped. Move its description into README and AGENTS.md, and keep item 3 with stage 2 and the undecided
  clearing of Seerr records only.

## 13. Risks

| Risk | Mitigation |
|---|---|
| A key that is not an admin key returns only its own requests, with no error | `auth/me` permission check on every fetch, and on the status card |
| Offset paging misses a row when a request is deleted mid-fetch | `pageInfo.results` stability check, which fails the fetch |
| `filter=all` excludes requests whose media is BLOCKLISTED | Documented. A blocklisted item should not be in the library. If it is, the rule does not protect it, and an explicit protection rule is needed. Note it in the README. |
| Request timestamps parsed with a local offset | Strict converter that rejects strings without an offset |
| A future Seerr changes field names or status codes | `[JsonRequired]` on the DTOs, so a missing field fails. Unknown status values count as requests (conservative). The contract is pinned in recorded-response tests. |
| Requester names leak into persisted text | §9 rules, tests that scan findings, refusal reasons, source failures and logs for synthetic names, and the `EntitySafetyTests` addition |
| An email reaches the UI through the `displayName` fallback | DTO binds no `email`. An email-shaped display name maps to `null`. |
| An enabled rule with an unconfigured Seerr refuses every deletion | That is intended fail-closed behavior. The settings warning and the `/status` "Not configured" state make it visible. |
| Many large histories slow ranking | `PageSize` of 100, `MaxRequests` cap, one fetch per run per library |
| A bulk delete issues many GETs | Bounded by the window (§8.4). Delete actions already run one at a time. |
| TVDb is unique in Seerr but not always present on a request | Unverifiable-series handling (§6.3.1) instead of guessing |
| A season-level request protects a whole series | Intended for stage 1 (O5). Season candidates (design 06) inherit the series request findings (X2) and the series revalidator's live check (X1), so a request for any season protects every season. Season-level request protection is a later change. |
| A Seerr outage blocks automation while no Seerr rule is in use | Failures are `Informational` while the library's request rule is off (D14). Design 08 counts only `Blocking` failures. |
| Two Seerr media rows share a TMDb ID (the index is not unique) | Requests are grouped by `(type, tmdbId)`, and the union is conservative |

## 14. Open decisions for the owner

| # | Question | Recommended default |
|---|---|---|
| O1 | Persist the requester name, only the Seerr user ID, or neither? | Decided by the owner: persist the Seerr user ID only, never the name (§9.2). |
| O2 | Which request states count: pending, approved, failed, completed, declined? | Count every state except **declined** |
| O3 | Do 4K requests and Seerr auto-requests (watchlist sync) count? | Both count |
| O4 | Is the window measured from the latest request or the first? | Latest `createdAt` |
| O5 | Does a request for some seasons protect the whole series? | Yes. When item 6 ships, every season of that series inherits the protection (X1, X2) until season-level request protection is designed. |
| O6 | Should settings refuse to enable the rule while Seerr is not configured? | Allow it with a warning. Deletion fails closed either way. |
| O7 | What is the minimum supported Seerr version? Do Overseerr and Jellyseerr releases before the merge count? | The current Seerr release. Older releases are "may work" and not tested. |
| O8 | Default window length? | 90 days for both libraries |
| O9 | Fetch full history at ranking time even when the rule is off, so details always show requests? | Yes, when Seerr is configured |
| O10 | Three PRs or four? | Four (§11) |

## 15. Out of scope and interactions

- **Stage 2 (requester watch signal):** needs a per-user join of Seerr and Tautulli through the Plex account, plus
  persisted per-user data. Stage 1 keeps `RequesterId` in the client and application models, which a stage 2 matcher can
  use, but persists none of it. Stage 2 will reopen O1 and the snapshot privacy invariant. Stage 2, including clearing
  the Seerr media record after a deletion, is designed in [design 09](09-seerr-stage-2.md).
- **Clearing the Seerr media record after deletion:** not decided. `ISeerrClient` stays read only in stage 1. A write
  would be a second destructive request. It would need its own revalidation, and it would have to go through
  `DeletionAuditor`, probably as a separate audit entry or outcome. If it is ever added, a cleared record also removes the
  request history this rule reads. The order of the Radarr or Sonarr DELETE and the Seerr clear would then matter for
  idempotent retries.
- **Behavior after deletion without a clear:** Seerr keeps the old request, and the media may later show as `DELETED`
  in Seerr. If the item is added again, the old request has usually aged out of the window. A new request creates a new
  `createdAt` and protects the item again.
- **Roadmap item 6 (per-season TV):** season deletion calls `SeriesDeletionRevalidator`, so it runs this design's live
  Seerr check with no code of its own (X1). Season candidates inherit the series `requests-*` and `recently-requested`
  findings by exclusion (X2). The client already parses `seasons`, but the index ignores them. Season-level protection
  would use them later.
- **Roadmap item 8 (automation):** automated deletion goes through the same shared revalidators, so it gets the live,
  windowed Seerr check before each item with no automation-specific code. The §8.4 cost then applies per item. Its
  zero-`Blocking`-failures rule (X3) counts a Seerr failure only while the request rule is on.
