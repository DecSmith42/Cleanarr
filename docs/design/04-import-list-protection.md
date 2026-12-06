# Design: Sonarr import-list protection (roadmap item 4)

Status: feasibility study and proposed design, not implemented. This covers [`ROADMAP.md`](../../ROADMAP.md) item 4,
"Sonarr import-list protection". It compares the possible sources of list membership, recommends one, and designs it.
It also gives the exact README and ROADMAP wording to use if the owner closes the item instead.

All Cleanarr line references are to the `chore/add-roadmap` branch at commit `1350c4c`. Sonarr source references are to:

- `develop` at `03f822c7`, which is the `v5.0.0.3041` prerelease tag (2026-11-22). This is the current v5 code.
- `v4.0.20.3014` at `cab419ad` (2026-09-16), the latest stable release.

"Verified" below means read in that source or in the Cleanarr code. It does not mean tested against a running Sonarr.

## Contents

1. [Summary of decisions](#1-summary-of-decisions)
2. [Why it matters: the harm model](#2-why-it-matters-the-harm-model)
3. [Current state in Cleanarr](#3-current-state-in-cleanarr)
4. [External facts: verified and assumed](#4-external-facts-verified-and-assumed)
5. [Option (a): a Sonarr endpoint that reveals list items](#5-option-a-a-sonarr-endpoint-that-reveals-list-items)
6. [Option (b): resolving membership from the list providers](#6-option-b-resolving-membership-from-the-list-providers)
7. [Option (c): tags that Sonarr's list sync applies](#7-option-c-tags-that-sonarrs-list-sync-applies)
8. [Comparison](#8-comparison)
9. [Recommended design: list-tag coverage protection](#9-recommended-design-list-tag-coverage-protection)
10. [Deletion revalidation and audit](#10-deletion-revalidation-and-audit)
11. [Configuration and the Sonarr-side runbook](#11-configuration-and-the-sonarr-side-runbook)
12. [PR breakdown](#12-pr-breakdown)
13. [Documentation wording](#13-documentation-wording)
14. [Risks](#14-risks)
15. [Open decisions for the owner](#15-open-decisions-for-the-owner)
16. [Out of scope and interactions](#16-out-of-scope-and-interactions)

## 1. Summary of decisions

**Recommendation: build for one membership source, the tags that Sonarr itself applies to series on a list, and close
the other paths.**

- Sonarr v5 can tag every library series that is on a list, and can remove the tag when the series leaves the list.
  This is the import-list option `tagExisting`.
- Cleanarr adds a TV policy rule that protects series carrying those tags.
- While the rule is enabled, Cleanarr refuses every TV deletion whenever it cannot verify that the tags are complete.
  That includes Sonarr v4, which has no `tagExisting`. With the rule off, which is the default, nothing changes.
- **The rule depends on Sonarr v5, which is still a prerelease** (latest `v5.0.0.3041`, 2026-11-22). The only stable
  line, v4.0.20, cannot tag series already in the library.
- Resolving membership from the list providers is closed as not worth building. Sonarr has no endpoint for list items,
  and there is no open upstream request for one.

| # | Decision | Why |
|---|---|---|
| D1 | Option (a), a Sonarr membership endpoint, is **not available**. Sonarr stores list items internally but exposes no endpoint for them. | Verified: §5. Radarr's `api/v3/importlist/movie` has no Sonarr equivalent in either the v3 or v5 API. |
| D2 | Option (b), resolving lists from the providers, is **closed**, Plex watchlist included. | There are ten or more provider types with different credentials and namespaces. Sonarr filters, maps and caps list items in ways Cleanarr cannot reproduce. Cleanarr must not reuse Sonarr's provider tokens. §6. |
| D3 | Option (c) is the membership source: **Sonarr list tags with `tagExisting` set to `add` or `sync`**. | Sonarr does the fetching, mapping and tagging. Tags already reach Cleanarr in `api/v3/series`, and revalidation already reads them live. §7. |
| D4 | Tags alone do not meet the roadmap's rule. A list with no tag, or with `tagExisting = none`, would look like a list with no members. So Cleanarr reads Sonarr's list configuration and **refuses deletion unless every covered list is verifiably tagging**. | ROADMAP item 4: "An unresolved list must never be treated as having no members." |
| D5 | The rule is one flag on the **versioned TV policy**, `ProtectSonarrImportListSeries`, plus a per-version set of ignored list IDs. The protected tag IDs are **derived from the list configuration on every read**. They are never copied into protection rules. | A list added in Sonarr later is covered without admin action. This mirrors the movie flag `ProtectRadarrListMovies` (`ScoringPolicyContext.cs:11`). |
| D6 | Per-list control is **opt-out**. Every enabled list (`enableAutomaticAdd = true`) is covered unless the admin ignores it in the current policy version. | New lists are protected by default, so the failure direction is safe. |
| D7 | The flag defaults to **off**, and the migration fills existing TV policy rows with `false`. | v4 is the only stable Sonarr line, and there the rule refuses every deletion. Enabling it must be a deliberate choice. Seerr design D2 takes the same approach. |
| D8 | Unverifiable coverage is a **TV eligibility finding** (`import-list-unverifiable`). A tag match is a **protection finding** (`protected-import-list`). Both are hard vetoes. | TV puts missing or stale data in eligibility findings (`SeriesEvaluator.cs:9-50`) and vetoes in protection findings. |
| D9 | `SeriesScoringInput.IsOnSonarrImportList` is `bool?` and **defaults to `null`**. | A code path that forgets to set it then fails closed when the flag is on. The movie field defaults to `false` (`MovieScoringInput.cs:34`); TV does not copy that. |
| D10 | Any Sonarr health entry from `ImportListStatusCheck` makes coverage unverifiable for **all** TV deletions. This is a **best-effort** signal (§4.1): Sonarr caches health and can briefly show a failing list as healthy. | Health names failing lists only in localized text, which Cleanarr must not parse. A failing list adds no tags, so new members are unprotected until it recovers. Sonarr itself never removes a tag while a list carrying it has failed (§4.2), so the gap only delays new protection. |
| D11 | At deletion time, coverage is **read live** and never carried forward from the ranking snapshot. | Same as Radarr list membership (`IRadarrMovieManagementService.cs:238-263`). A list or tag change after the run must be seen. |
| D12 | The Sonarr import-list DTO **binds no `fields`**. The response body is never logged or copied into an exception, and a test enforces both. | Verified: Sonarr returns provider OAuth tokens and the Sonarr-list API key unmasked in `fields` (§4.4). |
| D13 | Persisted text (findings, refusal reasons, source failures, audit) names lists by **Sonarr list ID**, never by list name. Names are shown only live on the settings page. | List names are admin-chosen and often contain a person's name, for example the owner of a watchlist. AGENTS.md forbids storing user activity, and Seerr design D9 applies the same rule. |
| D14 | The settings toggle ships in the **same PR** as deletion revalidation (PR 3). | An admin must never be able to enable a rule that deletion does not yet enforce. Seerr design D12 has the same rule. |
| D15 | The deletion-time coverage read goes into the shared `SeriesDeletionRevalidator` that design 08 PR 1 extracts, not into `SonarrSeriesManagementService`. PR 3 depends on 08 PR 1. Season deletion (design 06) inherits the check by calling the series revalidator, and inherits the ranking findings by exclusion. | README cross-cutting decisions X1 and X2: there is one implementation of series-level revalidation. |
| D16 | Every `"Sonarr import lists"` source failure is **`Blocking`** under the X3 severity. Coverage is read only while the rule is on, so the rule-off case, which X3 would make `Informational`, records no failure at all. | README X3. Unverified coverage vetoes every TV deletion, so the data was needed. |

If the owner declines to build (decision O1), close the item with the wording in §13.2. That still documents the tag
workaround (§11), because it costs no code.

## 2. Why it matters: the harm model

`SonarrClient.DeleteSeriesAsync` sends `deleteFiles=true&addImportListExclusion=false` (`SonarrClient.cs:94`, pinned
by `SonarrClientTests.cs:90-103`). Deleting a series that is still on an enabled list therefore does not stop Sonarr from
adding it again. The next list sync finds a TVDb ID that is neither in the library nor excluded, and adds the series
again (`ImportListSyncService.cs:224-271`, verified). If the list has `searchForMissingEpisodes` on, Sonarr then
downloads it again.

A false negative, where a listed series is deleted, causes:

1. A deletion the list owner did not want.
2. A re-download that uses the bandwidth and disk space the deletion was meant to free.
3. A ranking that shows freed space which does not last.

Over-protection costs only a missed cleanup candidate. The design therefore makes over-protection the failure direction
(§7.3).

## 3. Current state in Cleanarr

### 3.1 Sonarr client

- `ISonarrClient` has system status, series, episodes, episode files, and delete (`ISonarrClient.cs:3-16`). It has no
  import-list, tag or health call.
- `SonarrSeries.Tags` is `[JsonRequired]` (`SonarrSeries.cs`). `GetSeriesAsync` rejects null or non-positive tags
  (`SonarrClient.cs:23-24`).
- `GetAsync<T>` already turns `JsonException` and `IOException` into body-free `InvalidDataException` messages, and
  status codes into a generic `HttpRequestException` (`SonarrClient.cs:133-171`). New calls must use it.

### 3.2 TV domain

- `SeriesProtectionKind.SonarrTag` rules match on `input.Tags.Contains(rule.ExternalId)` (`SeriesEvaluator.cs:85`).
  This is the only tag-based TV protection.
- `SeriesPolicy` has no import-list field (`SeriesPolicy.cs:20-55`). `SeriesScoringInput.Tags` comes straight from
  Sonarr (`SeriesModels.cs:108`, `SonarrInventoryProvider.cs:55`).
- The TV settings page asks for Sonarr tag rules by numeric tag ID (`TvRankingSettings.razor:172-175`, `:270`).
  Cleanarr has no tag-label lookup, so the workaround needs the admin to find tag IDs by hand.

### 3.3 TV gathering and revalidation

- `TvRankingInputGatherer.GatherAsync` reads the Sonarr catalog, enriches each series with TMDb data, and gathers
  watch activity. It records source failures by string source name, for example `"Sonarr"` and `"TMDb"`
  (`TvRankingInputGatherer.cs:27-131`).
- `SonarrSeriesManagementService.RevalidateAsync` reads the current policy and rules, the latest ranked item, and then
  the current Sonarr catalog. It evaluates with `SeriesEvaluator` (`ISonarrSeriesManagementService.cs:66-124`,
  `:162-230`). The class remarks say current Sonarr state is read last, to keep the gap before the DELETE short
  (`:25-32`).
- Design 08 PR 1 moves `RevalidateAsync` and `GetCurrentVetoesAsync`, with their helpers, into a shared
  `SeriesDeletionRevalidator` as a pure move, and the service delegates to it. It lands before PR 3 (README X1). Line
  references in §10 are to the code before that move.
- `TvRanking.razor:635-640` `FailureAffects` lists the series behind a source failure by hard-coding `TMDb`,
  `Tautulli` and `Sonarr`. A new TV source lists nothing until it gains a case there (README X8).

### 3.4 Movie analogue

- `ProtectRadarrListMovies`, default `true`, is on the versioned movie policy (`ScoringPolicyContext.cs:11`).
- `RadarrImportListProvider` reads `api/v3/importlist/movie` and returns a set of TMDb IDs
  (`RadarrImportListProvider.cs`, `RadarrClient.cs:53-68`).
- Gathering records a `"Radarr import lists"` source failure and leaves membership `null`
  (`RankingInputGatherer.cs:213-238`). `null` with the flag on is a `MissingRequiredData` veto
  (`ProtectionEvaluator.cs:241-246`). Revalidation reads membership live (`IRadarrMovieManagementService.cs:238-263`).

## 4. External facts: verified and assumed

### 4.1 Sonarr list configuration and API surface (verified in source)

| Fact | Source |
|---|---|
| The v3 API import-list files are `ImportListController`, `ImportListResource`, the bulk resource, and the exclusion controller, resource and validator. There is no items controller. v5 (`Sonarr.Api.V5/ImportLists`) has the same set plus `Settings/ImportListSettingsController`. | Repository tree at `03f822c7` |
| `ProviderControllerBase` routes are `GET`, `GET {id}`, `POST`, `PUT {id}`, `PUT bulk`, `DELETE {id}`, `DELETE bulk`, `GET schema`, `POST test`, `POST testall`, and `POST action/{name}`. `test` returns `{}` or validation failures. `testall` returns validation results. Neither returns items. | `Sonarr.Api.V3/ProviderControllerBase.cs` |
| The `action/{name}` actions are OAuth flows for Plex, Trakt, Simkl, AniList and MAL; `getProfiles`, `getLanguageProfiles`, `getTags` and `getRootFolders` for the Sonarr list; and `getAccountLists` for TMDb. None returns list items. | Each `*Import.cs` / `*ImportBase.cs` |
| `ImportListResource` has `enableAutomaticAdd`, `searchForMissingEpisodes`, `shouldMonitor`, `monitorNewItems`, `rootFolderPath`, `qualityProfileId`, `seriesType`, `language`, `seasonFolder`, `listType`, `listOrder`, `minRefreshInterval` and `tagExisting`. The base `ProviderResource` adds `id`, `name`, `fields`, `implementation`, `implementationName`, `configContract`, `infoLink`, `message`, `tags` and `presets`. | `ImportListResource.cs`, `ProviderResource.cs` at `03f822c7` |
| `TagExisting` is an enum: `None = 0`, `Add = 1`, `Sync = 2`. | `ImportLists/TagExistingType.cs` |
| **`TagExisting` does not exist in v4.0.20.3014** or on `main`. It was added as "add tags to existing series" on 2026-07-17 (`a29f15e9`) and changed to the three-value enum on 2026-10-10 (`be26be8a`, PR 9032, issue 9025). It is in the v5 prereleases only. | `ImportListDefinition.cs` at each ref; commit history |
| Stored list items: Sonarr persists each list's last successful fetch in an `ImportListItems` table (`ImportListItemService.SyncSeriesForList`). This is the data behind "Clean Library" and tag sync. No API exposes it. | `ImportListItems/ImportListItemService.cs`, `FetchAndParseImportListService.cs:76-82` |
| Import-list status (`LastInfoSync`, `HasRemovedItemSinceLastClean`, back-off) is not in any API resource. | `ImportListStatus.cs`, `ProviderResource.cs` (v3 and v5) |
| `GET api/v3/health` returns `source` (the check class name, for example `ImportListStatusCheck`), `type`, `message` and `wikiUrl`. `ImportListStatusCheck` reports a warning when some enabled lists are in failure back-off and an error when all are. The list names appear only inside the localized `message`. | `Health/HealthResource.cs:28`, `HealthCheck/Checks/ImportListStatusCheck.cs` |
| Health results are **cached**. `GET api/v3/health` returns the cache. `ImportListStatusCheck` is recomputed when a list is updated or deleted, when any list's status changes (every recorded success or failure), and by the scheduled health task every 6 hours. | `HealthCheck/HealthCheckService.cs:34-64`, `ImportListStatusCheck.cs:10-12`, `Jobs/TaskManager.cs:101-104` |
| Import lists have no failure grace period, so every failure sets a back-off (`DisabledTill`). Back-off escalates from 1 minute through 5, 15 and 30 minutes up to 24 hours. A list counts as "blocked" for health only while it is disabled. So when a recompute happens after a back-off has expired and before the next retry fails, health shows the list as healthy, typically for minutes. Health also never reports a list that has never synced. | `ThingiProvider/Status/ProviderStatusServiceBase.cs:43-46`, `:85-135`; `EscalationBackOff.cs`; `ImportListStatusService.cs` (no override) |
| `api/v3/config/importlist` has `listSyncLevel` (`disabled`, `logOnly`, `keepAndUnmonitor`, `keepAndTag`) and `listSyncTag`. | `Config/ImportListConfigResource.cs`, `ListSyncLevelType.cs` |
| Episode history event types are `Unknown`, `Grabbed`, `SeriesFolderImported`, `DownloadFolderImported`, `DownloadFailed`, `EpisodeFileDeleted`, `EpisodeFileRenamed` and `DownloadIgnored`. None records that a series was added, or by what. | `History/EpisodeHistory.cs` |
| `AddSeriesOptions` has monitoring options, `SearchForMissingEpisodes` and `SearchForCutoffUnmetEpisodes`. It has no add-method or origin field, and `SeriesScannedHandler` removes it after the first scan. | `Tv/AddSeriesOptions.cs`, `Tv/SeriesScannedHandler.cs:71` |

### 4.2 Sonarr list sync behavior (verified in `ImportListSyncService.cs` at `03f822c7` unless noted)

| Fact | Lines |
|---|---|
| A series added by a list gets all of that list's `tags`, and all the tags of every other list that offered it in the same run. | 245-279 |
| A series **already in the library** gets the list's tags only when `tagExisting` is not `None` and the list has at least one tag. | 231-238, 288-306 |
| With `Sync`, a tag is removed from every series that no enabled list carrying that tag still contains. A tag is never removed while any list carrying it has never synced or still has a failure recorded (`DisabledTill` set, which only a later success clears). | 338-404 |
| **The mode belongs to the tag, not the list.** If any enabled `Sync` list carries a tag, removal applies to that tag across the library. An `Add` list sharing the tag gets no exemption: its current stored items keep the tag, but a series that has left it loses the tag. | 342-352, 380-383 |
| "Contains" for removal matches stored items on TVDb, IMDb, TMDb, MAL or AniList IDs. | 406-433 |
| Items are tagged or added only after mapping to a TVDb ID. IMDb, TMDb, AniList and MAL IDs are mapped through Sonarr's metadata search, and an item that fails mapping is skipped. | 158-222 |
| Items whose TVDb ID is in Sonarr's import-list exclusions are skipped **before** the existing-series tagging step, so an excluded series in the library is never list-tagged. | 224-238 |
| Lists with `enableAutomaticAdd = false` are skipped for adding, tagging and tag removal. | 151-156, 340 |
| In v4.0.20, list tags are applied only to series the list adds (`Tags = importList.Tags`). There is no tagging of existing series and no removal. | `ImportListSyncService.cs` at `cab419ad`, line 249 |
| `Clean Library` (`keepAndTag`) only adds `listSyncTag` to series that are on no list. It never removes it, and runs only when every list has synced successfully and one has removed an item. | 447-498 |
| A scheduled sync skips a list until `LastInfoSync + MinRefreshInterval`. Updating a list in Sonarr queues an immediate single-list sync, which ignores the interval. | `FetchAndParseImportListService.cs:52-63`, `:105-115`; `ImportListUpdatedHandler.cs` |
| The scheduled `ImportListSync` task runs every 5 minutes. | `Jobs/TaskManager.cs:126-128` |
| `MinRefreshInterval` per provider: Sonarr list 5 min; Plex watchlist, Plex RSS, custom, RSS, Simkl, MAL and TMDb 6 h; Trakt and AniList 12 h. | Each provider class |
| A paged list stops at 1,000 items (`MaxNumResultsPerQuery`) and the fetch is still recorded as a success. The Plex watchlist request is capped at 10 pages of 100. | `HttpImportListBase.cs:23`, `:73-77`, `:95`; `Plex/PlexListRequestGenerator.cs`, `Plex/PlexImport.cs:21` |
| A fetch with any failure leaves the list's stored items unchanged and records a failure back-off. | `FetchAndParseImportListService.cs:76-84`, `HttpImportListBase.cs:98-165` |

### 4.3 Provider facts (b)

| Fact | Status |
|---|---|
| Item identity fields set by each Sonarr parser: Plex watchlist and Plex RSS: TVDb, TMDb, IMDb. Trakt: TVDb, IMDb. Simkl: TVDb, TMDb, IMDb, MAL. AniList: AniList. MAL: MAL. Custom: TVDb, TMDb, IMDb. Generic RSS: TVDb. Sonarr list: TVDb. TMDb (v5): TMDb. IMDb list (v4 only): IMDb. | Verified in each parser at `03f822c7`, IMDb at `cab419ad` |
| The IMDb list type was removed from `develop` as defunct (`33da537a`, 2025-02-19). It is still in v4.0.20. TMDb list types are new in v5 (PR 8997). An MDBList type is an open PR (9281). | Verified in commit history and PR list |
| Plex watchlist: Sonarr calls `https://discover.provider.plex.tv/library/sections/watchlist/all` with a plex.tv account token obtained through Plex OAuth. | Verified in `PlexTvService.cs:115-132` |
| That endpoint has no official Plex documentation. Plex's published API docs cover the media server only, and community sources report that the host has already moved from `metadata.provider.plex.tv`. | Assumed, from search results: Plex forum threads and a plex-api-spec PR |
| Trakt: Sonarr uses its own registered Trakt client ID and OAuth access and refresh tokens. A list type can apply rating, genre, year and item-limit filters. | Verified in `Trakt/TraktImportBase.cs`, `Trakt/TraktSettingsBase.cs:117-138` |
| Trakt pages with `X-Pagination-*` headers and caps the page size. Requests without paging return one page. | Assumed: Trakt docs not fetched; community sources only |

### 4.4 Secrets in the import-list response (verified in source, not tested live)

Sonarr's `SchemaBuilder` replaces a field value with `********` only when the field's `Privacy` is `ApiKey` or
`Password` (`Sonarr.Http/ClientSchema/SchemaBuilder.cs:18`, `:41`). Several list credentials have no `Privacy`:

- The OAuth `AccessToken` fields of Plex, Trakt, Simkl and AniList are `Hidden` only. Trakt, Simkl and AniList also
  have `RefreshToken`.
- The Sonarr-list `ApiKey` has no `Privacy` attribute (`Sonarr/SonarrSettings.cs:33`).

`GET api/v3/importlist` therefore returns these values in clear to any holder of the Sonarr API key. Cleanarr already
holds that key, so the response does not widen what Cleanarr can reach. It does put third-party tokens into Cleanarr's
process memory on every read (D12, risk R6).

### 4.5 Assumed, to confirm with a recorded response before PR 1 merges

- The v3 API serializes `tagExisting` as a camelCase string (`"none"`, `"add"`, `"sync"`). `STJson` registers
  `JsonStringEnumConverter(JsonNamingPolicy.CamelCase)` (`NzbDrone.Common/Serializer/System.Text.Json/STJson.cs:29-33`).
  That the API uses these options is assumed. The DTO should also accept the integers 0-2.
- v4.0.20 omits `tagExisting` entirely, rather than sending `null`. This follows from the resource class, but no
  response was recorded.
- Sonarr import-list IDs are not reused after a list is deleted. If they are, the ignore entry check in §9.5 limits the
  harm.
- Tags also select delay profiles, release profiles, indexers, download clients, notifications and auto-tagging rules.
  This is from Sonarr's UI and wiki, not read in source here. It matters for the runbook (§11.2).

## 5. Option (a): a Sonarr endpoint that reveals list items

| Candidate | What it gives | Verdict |
|---|---|---|
| `GET api/v3/importlist` | Configuration: enabled flag, tags, `tagExisting`, refresh interval. No items. | Needed for coverage checks (§9), not membership |
| `POST api/v3/importlist/test`, `testall` | Fetches one page and returns validation failures only | No items |
| `POST api/v3/importlist/action/{name}` | OAuth and select-option helpers | No items |
| `GET api/v3/importlistexclusion` | TVDb IDs the admin told Sonarr never to add | The opposite of membership. Useful only to explain §7.3 gap G4 |
| `GET api/v3/config/importlist` with `keepAndTag` | A tag on series that are on **no** list, applied only after a full successful clean and never removed | Cannot express current membership. A series added to a list later keeps the tag |
| `GET api/v3/history` | Episode grab, import, failure, deletion and rename events | No series-added event (§4.1) |
| Series `addOptions` | Monitoring and search options | No origin, and removed after the first scan |
| `POST api/v3/command` `ImportListSync` | Runs a sync | A write with side effects: it adds series and starts searches. Scheduled fetches still honor `MinRefreshInterval`, so it does not force a fresh fetch. Not acceptable from a read-only check |
| `ImportListItems` table | Exactly the membership needed: per-list items with TVDb, TMDb, IMDb, MAL and AniList IDs | **Not exposed.** Reading Sonarr's database directly breaks the "managed APIs only" rule |

**Verdict:** no membership endpoint exists. A Sonarr-side endpoint equivalent to Radarr's `importlist/movie` would
return the stored items. An issue search for an "import list items" endpoint found no request (Sonarr issues searched
2026-11-27). Filing one is the owner's choice (O9). If Sonarr ships one, §9's provider interface is the place to swap
it in (§16).

## 6. Option (b): resolving membership from the list providers

| Provider (Sonarr type) | Credentials Cleanarr would need | Namespace | Paging | Failure modes and divergence | Verdict |
|---|---|---|---|---|---|
| Plex watchlist | A plex.tv **account** token for each watchlist owner. Cleanarr's `Plex:Token` is for the media server and is not necessarily that account's token. | TVDb, TMDb, IMDb GUIDs | `X-Plex-Container-Start/Size`; Sonarr caps at 1,000 | Undocumented host that has moved before; per-account; a token for another account silently returns a different watchlist | Closed. Reconsider only for an owner who stays on Sonarr v4 (O4) |
| Plex RSS (friends' watchlists) | The RSS URL. That it works as a bearer secret is assumed. | TVDb, TMDb, IMDb (verified parser) | None | Feed format has no official documentation (assumed) | Closed |
| Trakt list, user, popular, smart list | Cleanarr's own Trakt app and OAuth device flow, with a refresh token stored in Cleanarr. That public lists need only a client ID is assumed. | TVDb, IMDb (the only IDs Sonarr's parser reads) | Headers; page cap (assumed, §4.3) | Sonarr applies rating, genre, year and limit filters (verified); "popular" and "smart" lists change daily | Closed |
| IMDb list (v4 only) | None (public CSV export) | IMDb, mapped to TVDb by Sonarr's metadata search | None | Removed from Sonarr v5 as defunct | Closed |
| Simkl | Simkl app plus OAuth refresh token (verified fields) | TVDb, TMDb, IMDb, MAL | Not checked | Upstream issues 8574 and 8978 report sync failures (read by title only) | Closed |
| AniList, MyAnimeList | OAuth refresh token (verified fields) | AniList or MAL only. Mapping to TVDb uses Sonarr's metadata search, which Cleanarr cannot call | Not checked | Mapping failures drop items silently (verified, §4.2) | Closed: no namespace Cleanarr can correlate |
| Custom list | The list URL. It would have to be configured separately in Cleanarr, because reading it from Sonarr's `fields` is ruled out (D12). | TVDb, TMDb, IMDb | None | The simplest case, but a niche | Closed: not worth one client |
| Sonarr instance | That instance's API key | TVDb | None | Optional filters by profile, tag and root folder | Closed |
| TMDb list, account, discover, person (v5) | TMDb token; account lists need user auth | TMDb TV | Pages | Discover and person lists are queries, not lists | Closed |

The following points apply to every provider:

1. **Credentials.** Each provider needs its own secret, and most need OAuth refresh tokens that rotate. Cleanarr has no
   store for rotating secrets. It would have to persist live OAuth tokens in SQLite, which is a new class of secret.
   Taking the tokens from Sonarr's `fields` (§4.4) is credential harvesting and is ruled out.
2. **Divergence from Sonarr.** "On the list" means what Sonarr fetched after its own filters, the 1,000-item cap and
   mapping to TVDb. A Cleanarr reimplementation would disagree in both directions, and the disagreement cannot be
   detected.
3. **Moving target.** The provider set changed in the last year: IMDb was removed, TMDb was added, and MDBList is
   pending. Each change means a new client plus simulated-HTTP tests, or a list that is silently unresolved.
4. **Unresolved lists.** Every unsupported or failing provider has to refuse all deletions (ROADMAP rule). With nine or
   more providers, the chance that one is unavailable is high.

**Verdict:** closed. The cost is one client per provider plus secret storage. The result would still disagree with
Sonarr, and Sonarr already does this work.

## 7. Option (c): tags that Sonarr's list sync applies

### 7.1 What each Sonarr version guarantees

| Sonarr | `tagExisting` | A series tagged with the list's tag means | A listed series without the tag |
|---|---|---|---|
| v4.0.20 (stable) | absent | "Added by a tagged list at some time" | Any series that was already in the library when it appeared on the list |
| v5, `none` | `none` | Same as v4 | Same as v4 |
| v5, `add` | `add` | "Was on a tagged list at a sync since the option was set". Sonarr never removes the tag, unless a `sync` list carries the same tag (§4.2); then the tag behaves as `sync`. | Only the gaps in §7.3 |
| v5, `sync` | `sync` | "On a tagged list at the last successful sync of every list that carries the tag" | Only the gaps in §7.3 |

On v4, or with `none`, tags can only show that a list added a series, and miss every series that was already in the
library. That is the case "keep everything on my watchlist" cares about most. A tag rule built on that would silently
leave those series unprotected.

### 7.2 Why tags alone still fail the roadmap rule

A list with `add` or `sync` but **no tag** tags nothing, so all its members look untagged. The same is true of a list
left on `none`, or any list on v4. Nothing in `api/v3/series` tells Cleanarr that such a list exists. A zero-code
workaround (manual Sonarr-tag rules) therefore treats those lists as having no members. That is exactly what the
roadmap forbids, so the workaround is documented as partial (§11.3). Building the guard is what makes (c) meet the rule.

### 7.3 Residual gaps that remain with `add` or `sync`

| # | Gap | Direction | Mitigation |
|---|---|---|---|
| G1 | **Lag.** A series added to a list at the provider is tagged only after the next fetch: up to the 6-12 h `MinRefreshInterval` plus the 5-minute task, or longer in back-off. | Under-protects | Health back-off is a veto (D10). The lag is undetectable because `LastInfoSync` is not exposed. Documented as accepted residual risk (R1). |
| G2 | **1,000-item cap.** Items past 1,000 are never fetched, and the fetch counts as a success. | Under-protects | Cannot be detected. Runbook: keep each list under 1,000 shows (R2). |
| G3 | **Mapping failure.** An item whose IMDb, TMDb, AniList or MAL ID cannot be mapped to TVDb is not tagged. | Under-protects | Sonarr cannot add such an item either. Documented. |
| G4 | **Sonarr exclusion.** A library series that is in Sonarr's import-list exclusions is never list-tagged. | Under-protects | Documented. The admin told Sonarr to ignore that series for lists (O6). |
| G5 | **Successful empty fetch** (provider bug or wrong account) with `sync`: Sonarr strips the tag from every member. The title of issue 7555 describes a similar empty-result clean (read by title only). | Under-protects | `add` avoids this, but only when no `sync` list shares the tag (§4.2). The trade-off is O2. |
| G6 | **First sync after enabling.** Cleanarr sees `add` or `sync` straight away, but tags exist only after the list's next fetch. Saving a changed list starts that fetch at once (verified: `ImportListUpdatedHandler`). A newly created list is probably first fetched by the 5-minute task, because the handler listens only for updates; whether creation also raises an update event is assumed. | Under-protects for minutes | Runbook: after changing a list, wait for the sync in Sonarr's tasks or events before deleting. Owner may add a hold (O3). |
| G7 | **Shared tag.** With `sync`, Sonarr removes the tag from any series no list contains, including series the admin tagged by hand for a Cleanarr Sonarr-tag rule. | Under-protects the manual rule | The settings page warns when an active Sonarr-tag rule uses a `sync` list's tag (§9.7). |
| G8 | **Disabled list.** A list with `enableAutomaticAdd = false` is ignored by Sonarr, so its tags linger. | Over-protects only if a rule uses that tag | Not covered (D6). Documented. |
| G9 | **`add` ratchet.** A series that leaves the list stays tagged, unless a `sync` list shares the tag. | Over-protects | Remove the tag in Sonarr, or use `sync`. |
| G10 | **Mixed modes on one tag.** An admin who sets one list to `add` for safety and another to `sync` with the same tag gets `sync` behavior for both (§4.2). | Under-protects relative to what the admin expects | The guard treats such a tag as `sync`. The settings page warns about mixed modes (§9.7). The runbook says one mode per tag. |

G1 and G2 also apply to the existing Radarr list protection, and to any provider-based design. They are not specific to
tags.

## 8. Comparison

| Criterion | (a) Sonarr endpoint | (b) Providers | (c) Tags, guarded (recommended) | (c) Tags, manual rules only |
|---|---|---|---|---|
| Available now | No | Yes, at high cost | Sonarr v5 prerelease only | Yes, partial |
| Reliability | n/a | Diverges from Sonarr; many sources fail independently | Matches Sonarr's own sync, apart from G1-G7 | Silently misses untagged lists |
| Credentials | Sonarr key | One or more per provider, including OAuth refresh tokens | Sonarr key only | Sonarr key only |
| Namespace | Mixed | Mixed, some uncorrelatable (AniList, MAL) | Tag IDs on the series Cleanarr already reads | Same |
| Paging | n/a | Per provider | None: one small config list | None |
| Unresolved list refuses deletion | n/a | Possible, but often | Yes (§9.3) | **No** |
| New code | n/a | One client per provider, plus a secret store | One client call pair, one policy flag, one evaluator check, settings UI | None |

## 9. Recommended design: list-tag coverage protection

### 9.1 Semantics

When `ProtectSonarrImportListSeries` is on in the current TV policy:

1. **Covered lists** are every Sonarr import list with `enableAutomaticAdd = true`, minus the lists ignored in this
   policy version (§9.5).
2. A covered list is **verified** when its `tags` is not empty **and** its `tagExisting` is `add` or `sync`. A missing,
   `none` or unrecognized `tagExisting` makes it **unverified**, and so does an empty tag set. For display and for O2,
   a tag carried by any enabled `sync` list counts as `sync` for every list that carries it (G10).
3. **Coverage is verified** when all of these hold:
   - The list configuration was read and is valid.
   - Every covered list is verified.
   - `api/v3/health` was read and contains no entry with `source == "ImportListStatusCheck"`. This check is best-effort
     (D10): it catches lists in failure back-off, not every failing or never-synced list.

   With zero covered lists, coverage is verified with an empty tag set: there is nothing to protect.
4. **Protected tags** are the union of the covered lists' tags.
5. For each series:
   - Coverage unverified: `IsOnSonarrImportList = null`, which gives the eligibility finding `import-list-unverifiable`.
     It is a veto, and it applies to every series.
   - The series' current Sonarr tags intersect the protected tags: `true`, which gives the protection finding
     `protected-import-list`. It is a veto.
   - Otherwise: `false`, with no finding.
6. When the flag is off, nothing is read and nothing changes.

Finding messages carry only IDs, for example "On Sonarr import list 3 (tag 7)". If several lists match, it lists the
first three IDs and a count (D13).

### 9.2 `Cleanarr.Sonarr`

New members of `ISonarrClient`:

```csharp
Task<IReadOnlyList<SonarrImportList>> GetImportListsAsync(CancellationToken cancellationToken = default);

Task<IReadOnlyList<SonarrHealthCheck>> GetHealthAsync(CancellationToken cancellationToken = default);

Task<IReadOnlyList<SonarrTag>> GetTagsAsync(CancellationToken cancellationToken = default); // labels for the UI only
```

DTOs bind only what the design uses (D12):

```csharp
public sealed class SonarrImportList
{
    [JsonRequired] public int Id { get; init; }
    public string Name { get; init; } = string.Empty;          // live UI only, never persisted
    public string Implementation { get; init; } = string.Empty; // for example "PlexImport"
    [JsonRequired] public bool EnableAutomaticAdd { get; init; }
    [JsonRequired] public IReadOnlyList<int> Tags { get; init; } = [];
    public SonarrTagExisting? TagExisting { get; init; }        // null when absent (Sonarr v4)
}

public enum SonarrTagExisting { None, Add, Sync, Unrecognized }  // tolerant converter: string or 0-2
public sealed class SonarrHealthCheck { [JsonRequired] public string Source { get; init; } = ""; public string Type { get; init; } = ""; }
public sealed class SonarrTag { [JsonRequired] public int Id { get; init; } [JsonRequired] public string Label { get; init; } = ""; }
```

- There is no `Fields` property, and no `Message` on the health DTO. The client's `JsonSerializerOptions` must keep
  the default `UnmappedMemberHandling.Skip`. Cleanarr sets it nowhere today (verified by grep).
- `GetImportListsAsync` validation throws `InvalidDataException` with a fixed message when an ID is not positive, an ID
  repeats, or a tag is not positive. It never includes a value from the body.
- An unknown `tagExisting` string maps to `Unrecognized`, which counts as unverified, so a future fourth mode fails
  closed.
- All three go through the existing `GetAsync<T>`, so they inherit body-free errors, timeouts and cancellation
  (`SonarrClient.cs:133-171`). The Sonarr client registers no retry handler today, and these calls add none.

### 9.3 `Cleanarr.Application`

New `Television/SonarrImportListCoverage.cs`:

```csharp
public sealed record SonarrImportListCoverage(
    bool IsVerified,
    IReadOnlySet<int> ProtectedTagIds,
    IReadOnlyList<SonarrImportListCoverageEntry> Lists,   // id, implementation, enabled, tags, mode, verdict; name for UI only
    IReadOnlyList<string> UnverifiedReasons,              // fixed codes: config-unavailable, health-unavailable,
                                                          // list-failing, list-untagged:{id}, tag-existing-off:{id},
                                                          // tag-existing-unsupported:{id}
    DateTimeOffset AsOfUtc);

public interface ISonarrImportListCoverageProvider
{
    Task<SonarrImportListCoverage> GetAsync(IReadOnlyCollection<IgnoredImportList> ignored, DateTimeOffset now,
        CancellationToken cancellationToken);
}
```

- The provider reads the list configuration, then health. A failure of either returns `IsVerified = false` with
  `config-unavailable` or `health-unavailable`. It never throws, except on caller cancellation.
- `TvInputEnrichment.WithImportListMembership(input, coverage)` sets `IsOnSonarrImportList` from `input.Tags`. Tags
  come from the same Sonarr catalog read that built the input.
- `TvRankingInputGatherer` calls the provider once per run, after the catalog read, only when the flag is on.
  - When coverage is unverified, it adds a `RankingRunSourceFailure` with `Source = "Sonarr import lists"` and a fixed
    message that lists the reason codes. Its severity is `Blocking` (D16). If design 03 PR 3 has not already added the
    X3 severity field, PR 3 adds it, with a migration that adds the column to both `RankingRunSourceFailureEntity`
    (movie runs) and `TvRunFailureEntity` (TV runs) and marks existing rows in both `Blocking`, and states the X3 rule
    in AGENTS.md. If 03 PR 3 merged first, this PR drops its own severity migration (README merged sequence, step 8).
  - When the read succeeds, it records a `"Sonarr import lists"` source timestamp on each snapshot. The value travels
    on a new `SeriesScoringInput.ImportListCoverageAsOfUtc` (`DateTimeOffset?`, like `MetadataAsOfUtc`), which
    `WithImportListMembership` sets to the coverage `AsOfUtc` when the configuration and health reads succeeded and
    leaves `null` when the flag is off or a read failed. `TvMapping.ToItem` copies it to a new
    `TvRankingItem.ImportListCoverageAsOfUtc` (`DateTimeOffset?`). Persistence is in §9.5.
  - The failure source and the timestamp key are one constant, `"Sonarr import lists"` (README X8).
  - When the flag is off, the provider is not called and no failure or timestamp is recorded.
- `ITvRankingSettingsService` exposes live coverage for the settings page. It also saves the flag and ignored lists as
  a new immutable policy version.
- The DI registration goes next to the other TV services in `ApplicationServiceCollectionExtensions.cs`.

### 9.4 `Cleanarr.Domain`

- `SeriesPolicy.ProtectSonarrImportListSeries` (`bool`, default `false`). It is not part of `Validate()`, since any
  value is valid.
- `SeriesScoringInput.IsOnSonarrImportList` (`bool?`, default `null`, D9), and
  `SeriesScoringInput.ImportListCoverageAsOfUtc` (`DateTimeOffset?`), carried for the snapshot timestamp only (§9.3).
  No evaluator reads it.
- `SeriesEligibilityEvaluator`: flag on and `null` gives `import-list-unverifiable`, "Sonarr import-list membership
  cannot be verified, so list protection cannot be confirmed."
- `SeriesProtectionEvaluator`: flag on and `true` gives `protected-import-list`, with the ID-only message from the
  application.
- The domain never sees list configuration. It sees only the per-series `bool?`, the coverage read time that no rule
  reads, and the policy flag. This keeps the
  domain free of integration DTOs.

### 9.5 `Cleanarr.Persistence`

One migration, `AddSonarrImportListProtection`:

- `TvPolicyEntity.ProtectSonarrImportListSeries`: `INTEGER NOT NULL DEFAULT 0` (D7).
- A new `TvPolicyIgnoredImportListEntity (PolicyVersion, SonarrImportListId, Implementation)`, keyed on
  `(PolicyVersion, SonarrImportListId)`. It is a child of the policy version, like `TvRuleWeightEntity`
  (`TvEntities.cs:40`).
- An ignore entry applies only while the live list with that ID has the same `Implementation`. If the ID is gone or the
  implementation differs, the entry is inert and the list is covered. A reused ID therefore protects more, not less.
- No list names, URLs or fields are persisted. `EntitySafetyTests` gains a check that no new column holds names or
  provider data.
- Snapshots need no new columns. Findings are already persisted (`TvSnapshotFindingEntity`), and the source timestamp
  uses `TvSnapshotTimestampEntity` (`TvEntities.cs:230-239`):
  - `TvRankingRepository` writes it with `AddTimestamp("Sonarr import lists", item.ImportListCoverageAsOfUtc)` next to
    the existing calls (`TvRankingRepository.cs:334-336`), so no row is written while the value is `null`;
  - it reads it back into `TvRankingItem.ImportListCoverageAsOfUtc` with `SingleOrDefault`, as `"Tmdb"` and
    `"Tautulli"` are (`:389-393`);
  - both use the same `"Sonarr import lists"` constant as the failure source (§9.3, README X8).

### 9.6 Ranking behavior

- Flag on, coverage verified: listed series are protected and still ranked, as with any protection. Unlisted series
  behave as today.
- Flag on, coverage unverified: every series is ineligible with `import-list-unverifiable`, the run completes, and the
  TV ranking page shows the `Blocking` source failure. Recommendations are withheld, because ineligible series are not
  candidates.
- Flag off: no list read, no source failure and no timestamp. A Sonarr list problem cannot affect the run's severity.
- Flag on, zero covered lists: verified, no protection. The settings page says "No enabled Sonarr import lists".

### 9.7 Web application UI (`TvRankingSettings.razor`)

New "Sonarr import lists" section, under the policy form:

- A switch: "Protect series on Sonarr import lists". The help text says that it needs Sonarr v5 with "Tag existing
  series" set to Add or Sync on every enabled list, each list having a tag, and that otherwise every TV deletion is
  refused.
- A live table with one row per Sonarr list:
  - name and implementation;
  - automatic add on or off;
  - tags, as labels from `GetTagsAsync` with IDs, falling back to IDs alone;
  - tag-existing mode;
  - verdict ("Covered", "Not tagging existing series", "No tag", "Ignored", "Automatic add off");
  - an "Ignore" checkbox. Ignore changes save as part of a new policy version.
- Warnings:
  - Coverage unverified while the flag is on, listing the reasons in words.
  - An active Sonarr-tag protection rule uses the tag of a `sync` list (G7).
  - One tag is carried by both `add` and `sync` lists, so all of them behave as `sync` (G10).
  - A list tag is also the `listSyncTag` of Clean Library (`keepAndTag`), which marks series that are on **no** list.
- The ranking page renders the two new finding codes through the generic finding list. It needs one change:
  `TvRanking.razor` `FailureAffects` (`:635-640`) gains a case for the `"Sonarr import lists"` source key that matches
  series whose eligibility findings include `import-list-unverifiable` (README X8). Without it the failure lists no
  series. The timestamp alone is not enough, because a read that succeeds can still leave coverage unverified. Designs
  03 and 05 add their own cases. Whichever of the three lands first turns the nested conditional into a switch on the
  source key, and the others add a case to it.

A `/status` card is not required. The settings table already shows reachability. Adding one would mean changing
`Status.razor` and the "independent checks" statement for little gain (O8).

### 9.8 `Cleanarr.E2EHost`

- `FakeSonarrClient` gains import-list, health and tag data, plus an exception hook, like `FakeRadarrClient`'s
  `importListMovies` (`FakeRadarrClient.cs:13-14`).
- The `Populated` scenario gets two lists: one covered (`sync`, tag 1) and one with automatic add off. It also gets one
  series with tag 1.
- The `ProtectedIncomplete` scenario gets a v4-style list with no `tagExisting`. Both scenarios leave the flag off, and
  no shared scenario ever turns it on, so the existing assertions about which rows are rankable, protected or
  recommended do not change.
- Tests that turn the flag on change state, so they run in `TvIsolatedStateChangeTests` on an `IsolatedHostFixture`
  host per test (`StartHostAsync(scenario)`), as design 03's request-rule tests do. They enable the flag on the
  settings page and trigger a manual TV run on that host only.

## 10. Deletion revalidation and audit

The check goes into the shared `SeriesDeletionRevalidator` that design 08 PR 1 extracts (D15, README X1), so PR 3
lands after 08 PR 1. `ISonarrImportListCoverageProvider` is a constructor dependency of the revalidator, and
`SonarrSeriesManagementService` is not edited. Line references are to `ISonarrSeriesManagementService.cs` at `1350c4c`,
which 08 PR 1 moves unchanged. In the revalidator's `RevalidateAsync` (moved from `:66-124`):

1. After loading the policy, and only when the flag is on, read coverage through `ISonarrImportListCoverageProvider`.
   Do this **before** `inventory.GetSeriesAsync`, so the Sonarr catalog stays the last read before the audit write
   (`:25-32`). Never use the snapshot's findings for this (D11).
2. In `GetCurrentVetoesAsync`, after `TvInputEnrichment.WithRankedWatch` (`:214`), apply
   `TvInputEnrichment.WithImportListMembership(input, coverage)`. `SeriesEvaluator` then yields the veto codes, which
   flow into `DeletionRefusedException` like the existing findings (`:216-222`).
3. A coverage read that fails, including a timeout, gives `null` membership, which is a refusal. It never propagates as
   an error that skips the evaluator. That matches `TryGetImportListMembershipAsync` for movies.
4. `DeletionAuditor` records refusals as Refused with `DeleteRequestSent = false`, as today. Refusal reasons contain
   only finding codes and ID-only messages (D13).

Season deletion (design 06) calls `SeriesDeletionRevalidator` for every series-level check, so it runs this live
coverage read before each season deletion with no code of its own (README X1). Automated deletion (design 08) uses the
same revalidator.

Cost of a bulk delete: two extra small GETs per item (`importlist`, `health`). A bulk delete of 50 series adds 100
local requests. Caching across items would let a list or tag change during the bulk go unseen, so the design does not
cache (O7).

There is a race: a list sync can tag a series after Cleanarr's read and before the DELETE. The window is the same as
for any revalidated Sonarr field, and it is accepted on the same terms as the existing tag rules.

## 11. Configuration and the Sonarr-side runbook

### 11.1 Cleanarr configuration

There are no new `appsettings` keys. The feature uses the existing `Sonarr:BaseUrl` and `Sonarr:ApiKey`. Everything
else lives in the versioned TV policy: the flag and the ignored lists.

### 11.2 Sonarr setup (README content, for the guarded rule)

1. Run a Sonarr version whose import-list editor has "Tag existing series" (v5 at the time of writing).
2. Create one dedicated tag, for example `cleanarr-list`. Do not use it on indexers, download clients, release or delay
   profiles, notifications, or auto-tagging. In Sonarr, tags also select those, so adding a tag to many series could
   change how they download (assumed, §4.5).
3. On every import list you want honored, add that tag and set "Tag existing series" to **Add** or **Sync** (see O2 for
   the trade-off). Use the same mode on every list that shares the tag: if any list sharing it uses Sync, Sonarr
   removes the tag as Sync does for all of them. Save each list. Saving starts a sync.
4. Wait for the sync to finish (Sonarr System, Tasks or Events), then enable "Protect series on Sonarr import lists" in
   Cleanarr's TV settings.
5. Keep each list under 1,000 shows (G2).
6. Do not put the same tag on a series by hand if a list uses Sync, because Sonarr will remove it (G7).

### 11.3 Zero-code interim (README content, today)

Until the guarded rule ships, or on Sonarr v4:

- **v5:** follow steps 1-3 above, then add a Sonarr-tag protection rule in `/ranking/tv/settings` with that tag's
  numeric ID. To find the ID, call `GET api/v3/tag` with the `X-Api-Key` header. Do not put the API key in a URL. This
  rule does **not** detect a list that has no tag or does not tag existing series. Check every enabled list by hand.
- **v4:** give each list a tag and add a matching Sonarr-tag rule. This protects only series that a list **added**. A
  series that was already in the library when it appeared on a list is not protected. Add explicit series or manual
  protections for those.

## 12. PR breakdown

Branch names follow `<type>/<descriptor>`. No issue keys exist yet.

Dependencies on other designs (README "Merged sequence"): PR 0 can merge first (step 3). PR 3 depends on design 08
PR 1, which extracts the shared revalidators (X1). PRs 1-3 run in parallel with design 03 PRs 1-4. Whichever of this
PR 2 and 03 PR 2 merges second rebases its TV policy migration onto the other's.

### PR 0: `chore/sonarr-list-tag-guidance` (docs only, can merge now)

- README: replace the TV import-list paragraph with the interim text (§13.1, first block) and add §11.3 as a short
  how-to.
- ROADMAP item 4: record the findings and the chosen direction (§13.1, ROADMAP block).
- **Acceptance:** every claim matches §4 and the code. Nothing says Cleanarr reads list membership.

### PR 1: `feature/sonarr-import-list-client`

- `ISonarrClient.GetImportListsAsync`, `GetHealthAsync` and `GetTagsAsync`, with the DTOs in §9.2.
- `FakeSonarrClient` support, with no scenario changes yet.
- Tests in `tests/Cleanarr.Integrations.Tests/SonarrClientTests.cs`, simulated HTTP only:
  - The v5 response parses, including `tagExisting` as a string and as an integer.
  - The v4 response, with no `tagExisting`, gives `null`.
  - An unknown mode gives `Unrecognized`.
  - A body whose `fields` holds token-like values parses. No token value appears in the result, in any exception
    message (forced by a later malformed property), or in captured logs.
  - A non-positive or duplicate ID or tag throws `InvalidDataException` with a fixed message.
  - A non-success status gives `HttpRequestException` with no URI or body. Cancellation and timeouts translate as for
    existing calls.
  - Paths are relative to a base URL with a proxy prefix: `https://sonarr.example/proxy/sonarr/api/v3/importlist`.
  - Health binds only `source` and `type`.
- **Acceptance:** no behavior change, build and all six test projects pass, and no new public type outside
  `Cleanarr.Sonarr`.

### PR 2: `feature/tv-import-list-policy-model`

- Domain:
  - `SeriesPolicy.ProtectSonarrImportListSeries` and `SeriesScoringInput.IsOnSonarrImportList` (`bool?`, default
    `null`), plus `SeriesScoringInput.ImportListCoverageAsOfUtc` (§9.4).
  - The two evaluator checks.
- Application:
  - `TvPolicySettings` fields (flag and ignored lists) and `TvMapping`.
  - `TvRankingItem.ImportListCoverageAsOfUtc`, copied by `TvMapping.ToItem` (§9.3). Nothing sets it until PR 3.
  - `SonarrImportListCoverage` and its provider, which nothing calls yet.
- Persistence: the migration and repository mapping in §9.5.
- Tests:
  - Domain (`tests/Cleanarr.Domain.Tests/Television`):
    - flag off: no finding for any membership value;
    - flag on and `null`: `import-list-unverifiable`;
    - flag on and `true`: `protected-import-list`;
    - flag on and `false`: no finding;
    - the result is deterministic for identical inputs.
  - Application coverage-provider tests:
    - each unverified reason;
    - ignored-list matching, including a reused ID with a different implementation, which stays covered;
    - automatic add off: not covered;
    - zero lists: verified with an empty set;
    - union of shared tags;
    - health with an `ImportListStatusCheck` entry;
    - health or config read throws: unverified, not thrown;
    - caller cancellation propagates.
  - Persistence:
    - policy round trip with ignored lists;
    - the `"Sonarr import lists"` timestamp round-trips through `TvRankingRepository`, and a `null` value writes no row;
    - the migration sets `false` on existing rows;
    - `EntitySafetyTests` checks the new columns.
- **Acceptance:** the flag cannot be set from the UI yet. The settings service saves whatever `TvPolicySettings` it is
  given (`TvRankingServices.cs:11-22`), so a caller could already store the flag as on. That fails closed: nothing
  gathers coverage yet, so `IsOnSonarrImportList` stays `null`, every series gets `import-list-unverifiable`, and
  revalidation, which re-runs the evaluator, refuses every TV deletion. All defaults leave ranking and deletion
  unchanged. If design 03 PR 2 merged first, the migration is regenerated on top of `AddSeerrRequestProtection`.

### PR 3: `feature/sonarr-import-list-protection` (ships the item)

- **Depends on design 08 PR 1.** The revalidation (§10) edits the extracted `SeriesDeletionRevalidator`, not
  `SonarrSeriesManagementService`.
- Gathering (§9.3), revalidation (§10), settings service save and load, the settings UI (§9.7), the
  `FailureAffects` case (§9.7), and E2E scenarios (§9.8).
- The X3 severity on the source failure (D16), adding the severity field if no earlier PR has (§9.3).
- README, AGENTS.md and ROADMAP updates (§13.1, shipped block).
- Tests:
  - `TvWorkflowTests` and gatherer:
    - flag off: no import-list calls, and no source failure;
    - verified coverage protects only tagged series;
    - unverified coverage records one `Blocking` `"Sonarr import lists"` source failure and makes every series
      ineligible;
    - the source timestamp is recorded, under the same key as the failure source.
  - `SonarrSeriesManagementServiceTests`, which exercise the shared revalidator through the service's delegation:
    - a series tagged after the ranking is refused at deletion;
    - a list switched to `none` after the ranking refuses;
    - a v4 response refuses;
    - health failing refuses;
    - a config read that throws refuses;
    - in each refusal, `DeleteSeriesAsync` is never called and the audit is Refused with `DeleteRequestSent=false`;
    - with verified coverage and no tag match, the DELETE proceeds;
    - coverage is read before the catalog (order asserted through the test doubles);
    - refusal text has no list names.
  - Settings service: toggling or ignoring creates a new policy version, and history is unchanged.
  - Playwright (`atom UiTestHeadless`):
    - shared scenarios, read only: the settings section renders the list table and warnings with the flag off;
    - on an `IsolatedHostFixture` host per test (§9.8), after enabling the flag on the settings page:
      - with an unverified list (`ProtectedIncomplete`), the warning shows;
      - after a manual run in `Populated`, a protected series shows `protected-import-list` on `/ranking/tv`;
      - after a manual run in `ProtectedIncomplete`, the `"Sonarr import lists"` warning on `/ranking/tv` lists the
        affected series;
      - a refused delete shows the refusal.
  - `Endpoints_AnonymousSet_MatchesAllowlist` and `RoutableComponents_RequireAuthorization_ExceptLoginAndError` still
    pass. There are no new routes.
- **Acceptance:** the roadmap rule holds in every unverified case listed in §9.1. Browser tests pass. Docs match the
  code.

## 13. Documentation wording

### 13.1 If the recommendation is accepted

**README, now (PR 0).** Replace `README.md:110-113` from "Sonarr import-list protection" onward:

> TV has independent versioned settings and separate series, manual, person/role, production-company, and Sonarr-tag
> protections. Defaults are not copied from the movie policy. Sonarr import-list protection is **not implemented** yet.
> Sonarr's API exposes list configuration but not list contents, so Cleanarr cannot read which series a list contains.
> In the meantime you can tag list series in Sonarr and protect that tag with a Sonarr-tag rule; see "Protecting Sonarr
> list series with tags". That is partial: on Sonarr v4 a list tags only the series it adds, and a list without a tag
> is not detected.

**ROADMAP item 4, now (PR 0).** Replace `ROADMAP.md:83-92`:

> ### 4. Sonarr import-list protection
>
> **Today:** not implemented. Sonarr's API exposes list configuration but not list contents. Resolving lists from each
> provider was investigated and rejected: it needs separate credentials per provider and cannot match Sonarr's own
> filtering and ID mapping.
>
> **Planned:** an optional TV policy rule, off by default, that uses the tags Sonarr v5 applies to series on a list
> ("Tag existing series"). While the rule is enabled, Cleanarr will read Sonarr's list configuration and refuse every
> TV deletion unless each enabled list tags existing series with at least one tag and no list is failing. Sonarr v4
> cannot tag existing series, so enabling the rule there refuses all TV deletions. Explicit TV protections and manual
> Sonarr-tag rules remain the alternative.
>
> **Done when:** the rule ships, or this item is closed as not feasible and the README says so. An unresolved list must
> never be treated as having no members.

**When PR 3 ships.** README "TV" paragraph:

> Sonarr import-list protection is an optional TV policy rule, off by default. It protects every series that carries a
> tag of an enabled Sonarr import list. It needs Sonarr v5 with "Tag existing series" set to Add or Sync, and a tag on
> each enabled list. If any enabled list has no tag or does not tag existing series, if Sonarr's health reports a
> failing list, or if Sonarr's list configuration cannot be read, every TV deletion is refused. Sonarr's health report
> can lag, so a list that has just started failing may not be noticed at once. Sonarr updates tags only when it next
> fetches a list, every 6 to 12 hours for most list types, so a series added to a list very recently may not be
> protected yet. Lists over 1,000 shows are truncated by Sonarr.

Also edit `README.md:388`: remove "Sonarr import-list protection," from the list of unimplemented features, as the
sentence stands when PR 3 lands. Design 03 edits the same sentence, so remove only this phrase and keep whatever else
is still listed (README X8).

README `:127`, the Sonarr row of the integrations table: change the description to "Authenticated status,
series/episode/file inventory, import-list configuration and health for list-tag protection, whole-series ranking, and
explicit series deletion".

AGENTS.md has two sentences to change. Both are shared with other designs, so PR 3 edits them as they stand when it
lands (README X8):

- `AGENTS.md:16` (Product context): remove "Sonarr import-list protection," from the list of unimplemented features,
  and add "Sonarr import-list protection uses the tags Sonarr applies to list series; Cleanarr never reads list
  contents." after it. Design 03 edits the same sentence; remove only this phrase.
- `AGENTS.md:334`: the sentence "TV critic scoring and automatic import-list protection are not implemented." is shared
  with design 05 (historical: item 5 was closed on 2026-12-05, and its closing PR rewrote this sentence). Whichever of this PR 3 and 05's documentation PR lands second rewrites it, so neither gives a final
  replacement that the other would contradict:
  - if this PR lands first, remove only the import-list claim, so that the sentence still says TV critic scoring is
    not implemented, and design 05 later rewrites it;
  - if design 05 has already rewritten it, delete whatever import-list claim remains; the bullet below then states the
    rule.

Then add this bullet to "Scoring, eligibility, and protection rules":

> - Sonarr import-list membership comes only from tags that Sonarr's list sync applies (`tagExisting` add or sync). With
>   `ProtectSonarrImportListSeries` on, a list that is enabled and not ignored, but has no tag, has `tagExisting` none
>   or missing, or appears in `ImportListStatusCheck` health, makes coverage unverifiable, and every TV deletion is
>   refused. Coverage is read live at deletion by the shared series revalidator, and a coverage failure is always a
>   `Blocking` source failure. Never bind or log the `fields` of `api/v3/importlist`: they hold provider tokens in
>   clear. Persist list IDs, never list names.

ROADMAP: remove item 4, as "Changing this roadmap" requires.

### 13.2 If the owner closes the item instead

README `:110-113`:

> TV has independent versioned settings and separate series, manual, person/role, production-company, and Sonarr-tag
> protections. Defaults are not copied from the movie policy. Sonarr import-list protection is **not supported and not
> planned**. Sonarr's API does not expose which series a list contains, and resolving each list provider separately
> would not match Sonarr's results. To keep list series, tag them in Sonarr (Sonarr v5's "Tag existing series" option
> tags every series on a list) and add a Sonarr-tag protection rule for that tag. Cleanarr cannot check that every
> list is tagged, so a list without a tag is not protected.

README `:388`: remove "Sonarr import-list protection," from the list of unimplemented features, keep whatever else the
sentence still lists (other designs edit it too, README X8), and add "Sonarr import-list protection is not planned."
after it. At `1350c4c` the result is "Per-season or per-episode ranking/deletion, automated cleanup execution, and
Seerr request context remain unimplemented. Sonarr import-list protection is not planned."

ROADMAP: move item 4 into "Not planned":

> - **Sonarr import-list protection.** Sonarr's API exposes list configuration but not list contents, and resolving each
>   provider separately cannot match Sonarr's filtering and ID mapping. Use Sonarr list tags with a Sonarr-tag
>   protection rule instead. This will be reconsidered if Sonarr adds an API for list contents.

## 14. Risks

| # | Risk | Likelihood | Impact | Mitigation |
|---|---|---|---|---|
| R1 | Tag lag (G1) lets a just-listed series be deleted, then re-added and re-downloaded | Medium | Medium: one unwanted delete and re-download | Documented. Health back-off veto. Same limit as the movie rule. |
| R2 | Sonarr's silent 1,000-item cap (G2) | Low for personal lists, high for popular or discover lists | Under-protection | Runbook. A settings-page note for Trakt popular, TMDb discover and similar list types. |
| R3 | `sync` strips tags after a successful empty fetch (G5) | Low | Many series unprotected until the next good fetch | O2: allow or require `add`. |
| R4 | Sonarr v5 changes or renames `tagExisting` before stable | Medium: still prerelease | Coverage unverified, so every TV deletion is refused (fails closed) | Tolerant enum parsing. A recorded-response test per supported version. |
| R5 | The owner enables the flag on v4 | Medium | Every TV deletion refused | Default off (D7). The settings page says why. |
| R6 | Provider tokens from `fields` reach Cleanarr memory | Certain on each read | A dump or verbose logging could expose them | DTO binds no `fields`, body never logged, test-enforced (D12). Seen only by the Sonarr-key holder, who can already read them. |
| R7 | List names in persisted text | Prevented | Personal data in SQLite | ID-only messages (D13), `EntitySafetyTests`. |
| R8 | A shared tag changes Sonarr download behavior | Low | Unexpected indexer or profile selection | Runbook: dedicated tag. |
| R9 | A health check entry from a list the owner ignored still refuses everything | Medium | Deletion blocked by an ignored list | Accepted (D10). The settings page names the cause. Fix the list in Sonarr or delete it. |
| R10 | Revalidation calls add latency to bulk deletes | Low | Slower bulk delete | Two local GETs per item. No caching (O7). |

## 15. Open decisions for the owner

| # | Decision | Recommendation |
|---|---|---|
| O1 | Build the guarded tag rule (PRs 1-3), or close the item with §13.2 and the zero-code workaround? | Build. It is the only design that keeps the roadmap rule and needs no new credentials. |
| O2 | Accept both `add` and `sync`, or require one? `add` keeps protection after a bad fetch but over-protects. `sync` releases series that leave a list but trusts every successful fetch. A tag shared with any `sync` list behaves as `sync` (G10). | Accept both. Recommend `add`, on every list sharing the tag, in the README for "never delete what was listed". |
| O3 | Add a hold period (for example, refuse TV deletions for N minutes after Cleanarr first sees a list or mode change) for G6? | No. It needs persisted change tracking for a window of minutes. Document the runbook step instead. |
| O4 | Which Sonarr version does the owner run? If v4 long term, the guarded rule is unusable there. Would a Plex-watchlist-only provider client be wanted for that case? | Ship the guard anyway (it fails closed) and wait for v5 stable. No Plex client. |
| O5 | Opt-out (all enabled lists covered unless ignored) or opt-in per list? | Opt-out (D6). |
| O6 | Series in Sonarr's import-list exclusions are never list-tagged (G4). Accept, or treat any library series whose TVDb ID is excluded as unverifiable? | Accept and document. Exclusion is the admin's own instruction to Sonarr. |
| O7 | Read coverage once per bulk delete instead of once per item? | No. Per item keeps revalidation honest. |
| O8 | Add a `/status` card for Sonarr import lists? | No. The settings page shows coverage. |
| O9 | File an upstream Sonarr request for a list-items endpoint that serves the stored `ImportListItems`, like Radarr's `importlist/movie`? | Optional. If it ships, swap the coverage provider's membership source (§16). |
| O10 | Apply the same health and never-synced scrutiny to the existing Radarr list rule (§16)? | Yes, as a separate roadmap item. |

## 16. Out of scope and interactions

- **Movie parity.** Radarr's `GET api/v3/importlist/movie` serves the stored items of enabled lists. It returns no
  failure status, and it has nothing for a list that has never synced (verified in Radarr `develop`
  `ImportListMoviesController.GetDiscoverMovies`). A list that has never fetched successfully therefore looks empty to
  the existing movie rule, which is the gap this item forbids for TV. Radarr's health endpoint likely has an equivalent
  `ImportListStatusCheck` (assumed, not read). Fixing that is a separate change to `RadarrImportListProvider` (O10), and
  this design does not change movie behavior.
- **A future Sonarr items endpoint.** `ISonarrImportListCoverageProvider` is the seam. A membership endpoint would
  change step 5 of §9.1 from "tags intersect" to "stable ID on a covered list's items". The verification rules for
  unverified lists and health would stay. Identities would then need TVDb, TMDb-TV and IMDb correlation under the
  existing namespace rules.
- **Seerr (item 3).** Seerr request tags and list tags are both Sonarr tags. They do not interact, except that G7 also
  applies if the owner reuses a Seerr requester tag as a list tag. Do not.
- **Per-season cleanup (item 6).** List membership is per series. A season candidate inherits its series'
  `import-list-unverifiable` and `protected-import-list` findings by exclusion (README X2): they must stay off design
  06's exclusion list. At deletion, season revalidation calls `SeriesDeletionRevalidator`, so the live coverage read
  in §10 runs for each season deletion too (README X1, D15). Design 06 adds no list code.
- **Automated cleanup (item 8).** Lag (G1) matters more without a human in the loop. Automated deletion goes through
  the same shared revalidator, so it gets the live coverage read. A coverage failure is `Blocking` (D16), so it stops
  automation under X3. Item 8 should require `sync`-or-`add` coverage. Precondition for design 08, recommended in 08
  §7.5 and pending the owner's decision on 08 O13: while the list rule is on, the ranking's coverage read and the
  deletion's read must agree. This design does not implement that comparison; it is 08's to build.
