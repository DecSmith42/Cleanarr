# Design: TV critic scoring

Status: closed, not implemented. On 2026-12-05 the owner decided against an MDBList integration and chose to close the
item rather than try OMDb, so section 3.4 applies: item 5 moved to "Not planned" in the roadmap, and no code,
migration or configuration was added. The rest of this document is kept as the record of the design.

Original status: proposed, not implemented. This is the implementation design for [`ROADMAP.md`](../../ROADMAP.md) item 5,
"TV critic scoring". It covers choosing the source, the client, the domain rule, gathering and caching, persistence, the
UI, the E2E fakes, the PR breakdown and the documentation changes. It also covers the option of closing the item.

All line references are to the `chore/add-roadmap` branch at commit `1350c4c`.

## Contents

1. [Summary of decisions](#1-summary-of-decisions)
2. [Current state](#2-current-state)
3. [Choosing the source](#3-choosing-the-source)
4. [External API facts: verified and assumed](#4-external-api-facts-verified-and-assumed)
5. [Scoring semantics](#5-scoring-semantics)
6. [Per-project changes](#6-per-project-changes)
7. [Ranking, recommendations and deletion](#7-ranking-recommendations-and-deletion)
8. [Configuration](#8-configuration)
9. [PR breakdown](#9-pr-breakdown)
10. [Documentation updates](#10-documentation-updates)
11. [Risks](#11-risks)
12. [Open decisions for the owner](#12-open-decisions-for-the-owner)

## 1. Summary of decisions

| # | Decision | Why |
|---|---|---|
| D1 | No current source gives a TV critic score. Sonarr's `Ratings` is one `value`/`votes` pair, and TMDb TV gives only `vote_average`/`vote_count` (both verified). TVmaze has only `rating.average` (verified field; its source is assumed to be users). Trakt is assumed to have community ratings only (its docs could not be fetched). A critic score needs a **new integration**. | §2.4 and §4. |
| D2 | Recommended source: **MDBList**, looked up by TVDb ID with TMDb TV as the fallback. It is the only candidate found that returns Metacritic and Rotten Tomatoes values for shows, keyed by the identifiers Sonarr already has, with a batch endpoint. OMDb is the fallback candidate. | §3. |
| D3 | **Gate before any code:** the owner runs a coverage count on their own library (PR 0, §9) and reports numbers only. If coverage is below the threshold the owner sets (O1), close the item instead (§3.4). | Nothing verified shows how many series have a critic score. With D5, low coverage makes the rule useless. |
| D4 | New rule `tv-critic-rating` in the independent TV policy. It has its own `CriticRatingSource` (`Metacritic` or `Tomatometer`) on `SeriesPolicy` / `TvPolicySettings`. It never reads `ScoringPolicyContext`, `ScoringRuleIds.CriticRating` or any movie setting. | Roadmap and AGENTS.md: movie and TV policies are independent. |
| D5 | A missing rating follows the **existing TV pattern**, not the movie one. The rule throws, the evaluator records a scoring finding, `TotalScore` becomes `null`, and the series is "Incomplete" and is never recommended. Not rated, unavailable, identity conflict and stale data each get a **distinct finding code**. | The roadmap forbids a neutral score. `SeriesAudienceRatingRule` already works this way (`SeriesEvaluator.cs:151-167`, `:296-318`). The movie rule's neutral zero (`CriticRatingScoringRule.cs:20-31`) must not be copied. |
| D6 | The rule is **off by default**: in `SeriesPolicy` defaults, in `TvPolicySettings` defaults, on a fresh database, and on every policy stored before the upgrade. | Every TV rule defaults to on today (`SeriesPolicy.cs:52-55`, `TvContracts.cs:39-47`). An enabled rule with no source would leave the whole library Incomplete. |
| D7 | Upgrade path: **read-time normalization** in `TvPolicyRepository`. A stored version that lacks a known rule ID is read with that rule appended as disabled. An unknown stored rule ID fails closed: `ToSettings` now validates what it returns, so `GetCurrentAsync` throws at load. Stored rows are never rewritten, and no new policy version is created by the upgrade. This is the shared per-rule-ID rule of README X7, which design 06 follows for season policies too. | `SeriesPolicy.Validate()` requires exactly one setting per known rule ID (`SeriesPolicy.cs:76-84`). Today it runs on save (`TvRankingServices.cs:15-17`, `TvPolicyRepository.cs:34-36`), in `TvRankingWorkflow` and inside `SeriesEvaluator.Evaluate`, which deletion revalidation calls, but not when `GetCurrentAsync` loads a stored version (`TvPolicyRepository.cs:21-22`, `:81-105`). Without normalization, every existing install would fail ranking and deletes. |
| D8 | Critic data is a separate input with its own cache, freshness and failure boundary. It is **not** added to `CachedTvMetadata` or `SourceFindings`. A failure is a scoring finding, never an eligibility finding. | A critic-source outage must not make series ineligible, and must not touch TMDb's cache or freshness. |
| D9 | Critic ratings are fetched **only during ranking, only when the rule is enabled**, and only for series whose stable identity was verified and is not ambiguous. Deletion revalidation never calls the critic source: the shared `SeriesDeletionRevalidator` that design 08 PR 1 extracts (README X1) gets **no new constructor dependency**, and neither does `SonarrSeriesManagementService`. That one revalidator serves the manual, season (06) and automated (08) callers, so none of them reads critic data. | Revalidation vetoes come only from eligibility and protection findings (`ISonarrSeriesManagementService.cs:216-222`, moved unchanged into the revalidator). A scoring input is not a veto, so a second call would add a failure surface and no safety. |
| D10 | MDBList is an **optional** integration. `Program.cs` registers the real client only when `MdbList:ApiKey` or `MdbList:BaseUrl` is non-blank in configuration. Otherwise the Application fallback registers `UnconfiguredMdbListClient`. The default base URL lives in `MdbListOptions`, not in `appsettings.json`, so an install with no `MdbList` keys starts normally. If only `BaseUrl` is set, `ValidateOnStart` fails because the key is missing. | The same mechanism as the Seerr design (`03-seerr-requests.md` D3 and §6.5). |
| D11 | The API key travels in the `apikey` query string (verified, §4.1). The client follows every Tautulli precaution: no default `HttpClient` logging, no URI in any exception, and the MDBList host excluded from HttpClient tracing. The Tautulli filter takes its host from `configuration["Tautulli:BaseUrl"]` (`CleanarrTelemetryServiceCollectionExtensions.cs:24`, `:44-51`, `:90-93`), and Tautulli's URL is always configured. MDBList's default URL lives only in `MdbListOptions` (D10), so the same lookup would filter nothing on a default install. The MDBList filter therefore uses the **effective** base URL: `MdbList:BaseUrl` when it is non-blank, otherwise `MdbListOptions.DefaultBaseUrl`. | AGENTS.md integration rules. Without the fallback, a default install would create an HttpClient span for every MDBList call with `?apikey=` in its URL, leaving only the `PrivacyActivityProcessor` scrub between the key and any exporter. |
| D12 | The rule ID, gathering and the recommendation-freshness check ship in **one PR**. | The settings table is built from `RuleSettings` (`TvRankingSettings.razor:104`), so the toggle appears as soon as the rule ID exists. |
| D13 | Every `"MDBList"` source failure is **`Blocking`** under the X3 severity. MDBList is called only while the critic rule is on, so the rule-off case, which X3 would make `Informational`, records no failure at all. One constant, `"MDBList"`, is both the failure source and the snapshot timestamp key. | README X3 and X8. With the rule on, the critic score was needed for the series it is missing from. |

## 2. Current state

### 2.1 Movie critic scoring

- Radarr's Metacritic value becomes the movie critic rating, and its TMDb value becomes the audience rating
  (`RadarrMovieMapper.cs:91-99`). A value of zero or less maps to "absent" (`RadarrMovieMapper.cs:104`).
- `CriticRatingScoringRule` scores `1 - normalized`. An absent rating is a **neutral zero contribution** with an
  explanation (`CriticRatingScoringRule.cs:20-31`). That is the movie rule's documented behavior. The TV rule must not
  copy it.

### 2.2 TV scoring

- Rule IDs live in `SeriesRuleIds` (`SeriesPolicy.cs:3-16`): audience rating, episode plays, distinct viewers, watch
  recency, time since added, and storage impact.
- `SeriesAudienceRatingRule` (`SeriesEvaluator.cs:145-168`) needs fresh, complete TMDb metadata. If it is missing, the rule
  throws `InvalidOperationException`, and confidence is scaled by `MinimumVoteCountForRatingConfidence`.
- `SeriesEvaluator.Evaluate` (`SeriesEvaluator.cs:262-320`) does these things:
  - catches `InvalidOperationException` from any enabled rule;
  - records it as `scoring-{ruleId}` with the exception message;
  - sets `TotalScore = null` when any scoring finding exists.
- `CanRecommend` needs a total score (`TvContracts.cs:167-168`). The ranking page shows such a row as "Incomplete"
  (`TvRanking.razor`, `Status`).
- `SeriesPolicy.Validate` requires one setting per known rule ID (`SeriesPolicy.cs:76-84`). The defaults enable every rule
  (`SeriesPolicy.cs:52-55`, `TvContracts.cs:39-47`).

### 2.3 TV gathering and caching

- `TvRankingInputGatherer` (`TvRankingInputGatherer.cs`) works in four steps:
  1. For each Sonarr series it builds the inventory input.
  2. It calls `ITvMetadataProvider` (lines 64-79). A failure appends the `tmdb-tv-unavailable` **source finding**, which
     makes the series ineligible, and adds a run-level `TMDb` failure.
  3. It then marks series that share a TVDb or TMDb ID as ambiguous (lines 84-101).
  4. Finally it aggregates watch activity (line 106).
- `TvMetadataProvider` (`TvMetadataProvider.cs:14-98`) resolves the TMDb TV ID, from TVDb if needed, and reads
  `ITvMetadataCache`. It refetches when the cache entry is older than `DataFreshnessThreshold` (line 43). It
  cross-checks TVDb, TMDb and IMDb against Sonarr (lines 100-108) and saves the result.
- The cache row is `TvMetadataEntity` (`TvEntities.cs:256-273`). It holds the audience rating, credits and companies, and
  it is upserted by `TvMetadataRepository`.
- Snapshot source times are rows in `TvSnapshotTimestamps`, keyed by source name (`"Sonarr"`, `"Tmdb"`, `"Tautulli"`;
  `TvRankingRepository.cs:334-336`, `:389-393`). A new source needs a new key, not a new column.
- `TvStorageRecommendationWorkflow.SourcesAreFresh` (`TvRankingServices.cs:193-206`) withholds recommendations when
  inventory, metadata or, if a watch rule is enabled, watch data is stale.

### 2.4 Rating fields already in reach

| Source | Rating it gives for a series | Critic? |
|---|---|---|
| Sonarr `SeriesResource.ratings` | The `Ratings` schema is `{ votes: int32, value: double }` with `additionalProperties: false`. This was verified in the Sonarr OpenAPI file on the `v5-develop` branch. That the `ratings` property on `SeriesResource` uses this schema, and that v4 has the same shape, is **assumed**. Cleanarr's Sonarr client does not map it today. | No. One audience-style pair from Sonarr's metadata service. Its upstream is **assumed** to be a user rating. |
| TMDb TV details | `vote_average`, `vote_count` (verified, TMDb reference). Already used as the audience rating. | No |
| Sonarr / TMDb identifiers | Sonarr gives TVDb, TMDb (when known) and IMDb IDs. TMDb `external_ids` gives TVDb and IMDb, and `TvMetadataProvider` already cross-checks them. | n/a |

### 2.5 Settings UI and persistence

- `/ranking/tv/settings` (`TvRankingSettings.razor`) has these parts:
  - an alert that says "No critic rating is inferred" (line 23), which must change;
  - a rules table generated from `RuleSettings`;
  - normalization fields, including "Votes for full rating confidence".
- Saving calls `TvRankingSettingsService.SavePolicyAsync` (`TvRankingServices.cs:11-22`). That validates the policy and
  inserts a new `TvPolicyEntity` version with one `TvRuleWeightEntity` row per rule (`TvPolicyRepository.cs:28-79`).
- `TvPolicyRepository.GetCurrentAsync` saves `new TvPolicySettings()` when the table is empty (`TvPolicyRepository.cs:21-25`).
  That is why the default in D6 matters on a fresh install.

## 3. Choosing the source

### 3.1 Candidates

| Candidate | Critic data for TV | Lookup key | Key and quota | Terms | Verdict |
|---|---|---|---|---|---|
| **MDBList** | `metacritic` and `tomatoes` entries in a `ratings` array (verified field names). The documented example was not confirmed to be a show, so show coverage is **assumed**. | `tvdb`, `tmdb`, `imdb`, `trakt` providers, media type `show` (verified). The response carries an `ids` block for cross-checking (verified). | Free account key in `apikey` query parameter (verified). The free tier is 1,000 requests a day (verified). Every tier is also limited to 1,000 reads per 5 minutes (verified). A batch of up to 200 items is available (verified). | **None found.** It aggregates third-party scores, and its rights to redistribute them are unknown. | **Recommended**, subject to D3 and O2 |
| **OMDb** | `Metascore` and a `Ratings` array (**assumed**; the field list is not on the docs page). Community reports say Metascore and Rotten Tomatoes are often `N/A` for series (**assumed**, anecdotal). | IMDb ID (`i=`), `type=series` (verified). | `apikey` query parameter (verified). Free tier is 1,000 a day (verified). No batch, so one call per series. | Content is CC BY-NC 4.0 (verified). It is not affiliated with IMDb (verified). | Fallback if MDBList is rejected on terms. Run the same coverage count first. |
| Trakt | Community ratings (`rating`, `votes`, `distribution`) (**assumed**; docs could not be fetched) | Trakt/TVDb/TMDb/IMDb IDs (**assumed**) | Client ID header (**assumed**) | Not checked | Rejected: not a critic score |
| TVmaze | `rating.average` only (verified field; the source is **assumed** to be TVmaze users). Lookup by `thetvdb`/`imdb` (verified). | TVDb, IMDb | No key, at least 20 calls per 10 s per IP (verified) | CC BY-SA 4.0 (verified) | Rejected: not a critic score |
| Sonarr `ratings` | One value/votes pair (verified) | already gathered | none | n/a | Rejected: not a critic score. It would duplicate the TMDb audience rule. |
| TMDb TV | None (verified) | already gathered | none | Attribution, non-commercial, 6-month cache limit (verified) | Rejected: no critic field |
| Close the item | n/a | n/a | n/a | n/a | Valid outcome of D3 (§3.4) |

### 3.2 Why MDBList, with conditions

- It is the only candidate found with a critic score that plausibly covers shows. Whether it actually does is the D3
  question.
- Its lookup namespaces match Cleanarr's own: TVDb from Sonarr, and TMDb TV from the verified TMDb step. IMDb is used
  only as a cross-check, so no new identity namespace enters correlation.
- A batch of up to 200 IDs keeps a whole library inside the free daily quota. That holds if a batch counts as one
  request, which is **assumed** (§4.2). If each item counts, D2 still holds for libraries under roughly 900 series a
  day, because cached "not rated" results are not refetched (§6.3.3). Above that, a supporter tier or a longer cache is
  needed (O4).
- The response carries `ids`, so every returned rating can be cross-checked against TVDb, TMDb TV and IMDb before use.

The costs are these:

- an undocumented licence for redistributing Metacritic and Rotten Tomatoes values (O2);
- an upstream collection method that is not documented and is **assumed** to be scraping, so it can change without
  notice;
- one more optional key for the owner to manage.

### 3.3 Why not OMDb first

- It has a clear licence, but the only lookup is by IMDb ID, which Sonarr does not always report.
- It costs one call per series.
- Reported TV coverage of Metascore and Rotten Tomatoes is poor (**assumed**).

If the owner rejects MDBList on terms (O2), the design below still applies with a `Cleanarr.Omdb` client. §6.1.8 lists
what changes.

### 3.4 Closing the item

If the PR 0 coverage count is below the O1 threshold, or neither licence is acceptable, close the item:

- In `ROADMAP.md`, move item 5 under "Not planned" with the reason, for example: "No stable source gives critic scores
  for enough whole series. The TMDb audience rating remains the TV rating signal."
- In `README.md`, state under the TV limitations that TV has no critic-rating rule and that this is deliberate.
- In `TvRankingSettings.razor:23`, keep "No critic rating is inferred."
- No code, migration or configuration changes.

## 4. External API facts: verified and assumed

### 4.1 Verified

| Fact | Source |
|---|---|
| MDBList key is passed as `?apikey=`. A `Authorization: Bearer` header is only for OAuth apps. | MDBList API Blueprint (`jsapi.apiary.io/apis/mdblist.apib`) |
| Media info: `GET /{media_provider}/{media_type}/{media_id}`, with provider one of `imdb, tmdb, trakt, tvdb, mal, mdblist` and type one of `movie, show, any` | same |
| Batch: `POST /{media_provider}/{media_type}`, body `{"ids": [...], "append_to_response": [...]}`, "up to 200 media items". It returns an array of media objects, each with an `ids` block. | same |
| Each `ratings[]` element has `source`, `value`, `score`, `votes`, `url`. Sources include `metacritic`, `metacriticuser`, `tomatoes`, `imdb`, `tmdb`, `trakt`, `letterboxd`, `rogerebert`, `myanimelist`. | same |
| `ids` has `imdb`, `trakt`, `tmdb`, `tvdb`, `mal`, `mdblist`. An entry can be `null`. | same |
| Rate-limit headers `X-RateLimit-Limit`, `X-RateLimit-Remaining`, and `X-RateLimit-Reset` (a Unix time, midnight UTC). A 429 body reads "Daily API limit exceeded!" and a `Retry-After` header gives the seconds until reset. | same |
| Free tier is 1,000 requests a day. Every tier is limited to 1,000 reads and 300 writes per 5 minutes, per account across all keys. | `docs.mdblist.com/docs/api` |
| In the batch sample, the top-level `id` did not match the requested ID. Results must be matched on `ids`. | MDBList API Blueprint |
| OMDb: `apikey` query parameter, `i=` IMDb lookup, and `type=series`. Content is CC BY-NC 4.0, and the free tier is 1,000 a day. | `omdbapi.com`, `omdbapi.com/apikey.aspx` |
| Sonarr `Ratings` schema is `votes` int32 and `value` double, with no other properties. | Sonarr `src/Sonarr.Api.V3/openapi.json` |
| TMDb TV details rating fields are `vote_average` and `vote_count`, with no critic score. | `developer.themoviedb.org/reference/tv-series-details` |
| TVmaze: `rating.average` is the only rating field, lookup is `/lookup/shows?thetvdb=`, the licence is CC BY-SA 4.0, and the limit is at least 20 calls per 10 s. | `tvmaze.com/api`, a live lookup response |

### 4.2 Assumed, to be confirmed by recorded responses in PR 0 or PR 1

Each of these needs a sanitized recorded response under `tests/Cleanarr.Integrations.Tests`, using synthetic IDs and no
titles, before the client merges.

| Assumption | Design response if wrong |
|---|---|
| The batch endpoint accepts `tvdb` + `show` and `tmdb` + `show`. | Fall back to one `GET` per series, within the same quota logic. |
| A batch counts as 1 request against the daily quota, not N. | Batching then saves round trips but not quota. Keep the batch, rely on the "not rated" cache, and document the quota a library needs (O4). |
| An unknown ID in a batch is **omitted** from the array, and a single unknown `GET` returns 404 or an error body. | Either way it is "unavailable", never "not rated" (§5.2). |
| A source with no score is either missing from `ratings` or present with `value: null`. | Both map to "not rated". A non-positive value also maps to "not rated", as in `RadarrMovieMapper.cs:104`. |
| `metacritic` and `tomatoes` values are on a 0-100 scale. In the sample, `value` and `score` were equal. | The client reads `value` and rejects any value above 100 as invalid data. |
| `votes` on a critic source is the critic review count. | Display only, never used for confidence in v1 (O5). |
| Show coverage of Metacritic and Tomatometer is useful. | D3 gate. Close the item if not. |
| OMDb `Metascore` / `Ratings` field names and their `N/A` encoding | Only matters if O2 picks OMDb. |

## 5. Scoring semantics

### 5.1 The rule

The rule is `SeriesCriticRatingRule` with ID `tv-critic-rating` and display name "Critic rating". It reads only
`SeriesScoringInput.CriticRating` and `SeriesPolicy.CriticRatingSource`.

1. If `CriticRatingStatus` is not `Available`, throw the matching finding (§5.2).
2. If `CriticRating.Source != policy.CriticRatingSource`, throw `scoring-tv-critic-source-mismatch`. This is defensive:
   gathering uses the current policy, but a snapshot replayed against another policy must never be scored with the
   wrong source.
3. If `CriticRating.AsOfUtc > now` or `now - AsOfUtc > policy.DataFreshnessThreshold`, throw `scoring-tv-critic-stale`.
4. If `Score` is not finite or not in `(0, 100]`, throw `scoring-tv-critic-invalid`. The mapper has already turned values
   of zero or less into "not rated".
5. Otherwise return `Contribution(1 - Score / 100, explanation)`. The explanation is, for example,
   `"Metacritic 62/100 (31 reviews); cleanup pressure 38%."`. The review count is omitted when unknown. The weight comes
   from the policy setting, as with every TV rule.

The rule is deterministic: given the same input, policy and `now`, it returns the same contribution or the same
finding. There is no confidence scaling in v1 (O5). There is no blend of Metacritic and Tomatometer: exactly one
source, chosen per policy version (O3).

### 5.2 Findings

`SeriesEvaluator` today records every rule failure as `scoring-{ruleId}`. Add
`SeriesScoringFindingException(string code, string message) : InvalidOperationException` in `Cleanarr.Domain.Television`.
The evaluator uses `ex.Code` when the exception is that type and `scoring-{ruleId}` otherwise, so existing codes do not
change.

| Code | Status | Message (persisted; no titles, IDs or URIs) |
|---|---|---|
| `scoring-tv-critic-unavailable` | The source was unconfigured, unreachable, rate-limited or invalid, the series was missing from the response, or the series was skipped because its identity is unverified or ambiguous | "A critic rating could not be retrieved for this series; it is not scored until one is." |
| `scoring-tv-critic-not-rated` | The source returned the series, with no value for the chosen critic source | "The critic source has no {Metacritic\|Tomatometer} score for this series; it is not scored without one." |
| `scoring-tv-critic-identity-conflict` | The returned `ids` disagree with TVDb, TMDb TV or IMDb, or two results claim the same series | "The critic source returned identifiers that disagree with Sonarr or TMDb." |
| `scoring-tv-critic-stale` | Data older than `DataFreshnessThreshold`, or dated in the future | "The critic rating is stale or future-dated." |
| `scoring-tv-critic-source-mismatch` | The rating is from a source other than the policy's | "The critic rating comes from a different source than this TV policy uses." |
| `scoring-tv-critic-invalid` | Value out of range | "The critic rating is outside the supported range." |
| `scoring-tv-critic-not-requested` | Deletion revalidation input, which never fetches critic data (§7.3) | "Critic ratings are not re-read at deletion time." |

Each of these makes `TotalScore` null. With the rule enabled, **every series with no usable critic score leaves the
recommendations**. That is the explicit, non-neutral behavior the roadmap requires, and it is the reason for D3.

### 5.3 What a missing rating is not

- It is not a zero contribution. That would be neutral, as in the movie rule.
- It is not maximum pressure. That would be unfavorable to keeping, and the roadmap forbids a guessed score.
- It is not an eligibility finding. It does not block deletion (§7.3), and a critic outage must not make the library
  ineligible.

## 6. Per-project changes

### 6.1 New project `src/Cleanarr.MdbList`

Copy the target framework and package versions from `Cleanarr.Tautulli.csproj`. AGENTS.md still says .NET 10, but
`global.json` pins 11.0.0, so do not hard-code either. The project references no other Cleanarr project. Add it to
`Cleanarr.slnx`, and reference it from `Cleanarr.Application`, `Cleanarr`, `Cleanarr.E2EHost` and
`Cleanarr.Integrations.Tests`.

Files: `MdbListOptions.cs`, `MdbListServiceCollectionExtensions.cs`, `IMdbListClient.cs`, `MdbListClient.cs`,
`UnconfiguredMdbListClient.cs`, `MdbListNotConfiguredException.cs`, `MdbListRateLimitExceededException.cs`,
`MdbListMediaInfo.cs` (DTOs), `MdbListShowRatings.cs` (client models), `_usings.cs`.

#### 6.1.1 Interface

```csharp
public enum MdbListLookupNamespace { Tvdb, TmdbTv }

public sealed record MdbListShowLookup(MdbListLookupNamespace Namespace, int Id);

public sealed record MdbListCriticScore(double Value, int? Votes);

public sealed record MdbListShowRatings(
    MdbListShowLookup Lookup,
    int? TvdbId, int? TmdbId, string? ImdbId,
    MdbListCriticScore? Metacritic,
    MdbListCriticScore? Tomatometer);

public sealed record MdbListBatchResult(
    IReadOnlyDictionary<MdbListShowLookup, MdbListShowRatings> Found,
    IReadOnlySet<MdbListShowLookup> Conflicting);   // duplicates within the response

public interface IMdbListClient
{
    bool IsConfigured { get; }
    Task<MdbListStatus> GetStatusAsync(CancellationToken cancellationToken = default);
    Task<MdbListBatchResult> GetShowRatingsAsync(
        IReadOnlyList<MdbListShowLookup> lookups, CancellationToken cancellationToken = default);
}
```

A lookup that is in neither `Found` nor `Conflicting` was not returned. The caller treats it as unavailable (§4.2).
There are no write methods.

#### 6.1.2 Registration

`AddMdbListClient(this IServiceCollection, Action<MdbListOptions>)` follows the TMDb and Tautulli shape:

- **Validation**, with `ValidateOnStart()`:
  - `BaseUrl` is absolute http or https, with a host and no query or fragment.
  - `ApiKey` is not blank and has no `\r`, `\n` or `&`, and is URL-safe once escaped.
  - `BatchSize` is 1-200, `MaxRateLimitRetries` is 0-5, `MaxRetryAfter` is 1-60 s, and `Timeout` is 1 s-5 min.
- **`AddHttpClient<IMdbListClient, MdbListClient>`**:
  - `BaseAddress` is normalized to end in `/`, which keeps any path prefix;
  - it sets `Accept: application/json` and `Timeout`;
  - it calls `.RemoveAllLoggers()`.
- **Unconfigured case**: `AddMdbListClient` always registers the real client. Whether it is called at all is decided in
  `Program.cs` (§6.5). `UnconfiguredMdbListClient` is a public sealed class that the Application layer registers with
  `TryAddSingleton` as the fallback. `IsConfigured` is `false`, and every call throws `MdbListNotConfiguredException :
  InvalidOperationException`.

#### 6.1.3 Key handling (Tautulli precautions)

- The key is appended per request as `apikey=` + `Uri.EscapeDataString(key)` on a relative URI with no leading slash. It
  is never put in `BaseAddress`.
- Every exception is rebuilt without its inner exception and without the URI, as `TautulliClient` does:
  - transport failure: `HttpRequestException("The MDBList request failed.", null, status)`;
  - non-success status: `HttpRequestException($"MDBList returned HTTP status {code}.", null, status)`;
  - client timeout: `HttpRequestException("The MDBList request timed out.")`;
  - caller cancellation: `OperationCanceledException("The MDBList request was canceled.", token)`;
  - `JsonException` or `IOException`: `InvalidDataException("MDBList returned an invalid response.")`.
- No message contains the base URL, the key, the query string, the body, a title or an ID list.
- In `CleanarrTelemetryServiceCollectionExtensions`, the MDBList host is added to `FilterHttpRequestMessage` next to the
  Tautulli host, so no HttpClient span is created for it. `AddCleanarrTelemetry` runs from raw configuration
  (`Program.cs:6`, and the E2E host at `CleanarrE2EHostFactory.cs:86`), before any options are bound, so the host
  cannot come from `IOptions<MdbListOptions>`:
  - `MdbListOptions` exposes `public const string DefaultBaseUrl = "https://api.mdblist.com/"`, which is also the
    property's initial value;
  - the host is `GetConfiguredHost(effective)`, where `effective` is `configuration["MdbList:BaseUrl"]` when it is
    non-blank and `MdbListOptions.DefaultBaseUrl` otherwise. A non-blank but unparsable value fails `ValidateOnStart`
    anyway (§6.1.2);
  - the filter is built by one internal method that takes the configuration and returns the predicate, so tests can
    call it without sending a request;
  - the filter applies whether or not the real client is registered, so it does not depend on the `Program.cs`
    condition (§6.5).

  `PrivacyActivityProcessor` already strips `url.query`, which gives a second layer of protection.

#### 6.1.4 Batch algorithm

1. Group the lookups by namespace and split each group into chunks of `BatchSize`.
2. For each chunk, `POST tvdb/show?apikey=…` or `tmdb/show?apikey=…` with body `{"ids": ["<id>", …]}`. Send no
   `append_to_response`. The media type is always `show`, never `any`, so a movie with the same numeric ID can never
   match.
3. Parse the array strictly at the top level. If it is not an array, the whole chunk fails with `InvalidDataException`.
4. For each element, check `ids`. Its `tvdb` (for the `Tvdb` namespace) or `tmdb` (for `TmdbTv`) must equal a requested
   ID. Ignore the top-level `id`, because it did not match in the sample (§4.1). Handle the edge cases this way:
   - An element whose key matches no requested ID is ignored.
   - Two elements that claim the same requested ID put that lookup in `Conflicting`.
   - An element with an unparsable `ids` block makes that lookup unavailable. It is omitted, not failed.
5. Read `ratings[]` entries whose `source` is `metacritic` or `tomatoes`:
   - A `value` that is null, missing, or zero or less maps to `null`, meaning not rated.
   - A value above 100 or not finite makes the lookup invalid, and it is omitted, so it counts as unavailable.
   - `votes` that are zero or less map to `null`.
   - Duplicate entries for one source with different values make the lookup conflicting.
6. Check `cancellationToken` between chunks.

Each element is checked on its own, because a bad element can only make its own series unavailable. That is
conservative, so per-element omission is safe here. A malformed chunk fails as a whole.

#### 6.1.5 Rate limits and retries

- The batch `POST` is a read-only lookup that changes no server state, so it is safe to repeat. This is the documented
  exception to "retry only idempotent operations": the operation is idempotent even though the verb is not. The client
  has no other `POST`.
- A 429 response is handled in one of three ways:
  - If `Retry-After` is at most `MaxRetryAfter`, retry the same chunk, up to `MaxRateLimitRetries` times.
  - If `Retry-After` is greater, or the body reports the daily limit, throw `MdbListRateLimitExceededException :
    HttpRequestException` straight away. A daily reset can be hours away, and the run must not wait for it.
  - Otherwise use exponential backoff, capped at `MaxRetryAfter`.
- There is no automatic retry on 5xx. The next ranking run is the retry.

#### 6.1.6 Status

`GetStatusAsync` makes a single cheap authenticated call. It returns `MdbListStatus(bool KeyAccepted, int?
DailyLimit, int? Remaining)` from the rate-limit headers. The endpoint is **assumed**: a one-ID `GET tvdb/show/{id}`
with a fixed synthetic ID, or a documented user/limits endpoint if PR 1 finds one. A 401 or 403 becomes
`HttpRequestException` with that status.

#### 6.1.7 Tests: `tests/Cleanarr.Integrations.Tests/MdbListClientTests.cs` and `DependencyInjectionTests.cs`

All of them use simulated HTTP (`IntegrationTestHttp.cs`).

- **Base URL and path:**
  - A base URL with a path prefix and no trailing slash resolves to `{prefix}/tvdb/show`.
  - Registration rejects a query, a fragment, a non-http scheme and a missing host.
  - A key containing a line break fails `ValidateOnStart`.
  - With nothing configured, the unconfigured client is resolved, and its calls throw `MdbListNotConfiguredException`.
- **Key exposure:**
  - The key appears only in the query string, escaped, and never in a header.
  - Every exception from transport failure, 401, 404, 500, timeout and invalid JSON has no inner exception, and its
    message contains neither the key nor the base URL.
  - The registered HttpClient has no logging handlers.
- **Batch:**
  - Chunking at `BatchSize` works, and the media type is always `show`.
  - Elements are matched on `ids`, not `id`. An unrequested element is ignored.
  - A duplicate element for one ID goes to `Conflicting`.
  - An omitted ID is in neither set.
  - Each of these maps to not rated: a missing `metacritic` entry, `value: null`, `value: 0` and a negative value.
  - A `value` of 101 omits the lookup.
  - A top-level object instead of an array throws `InvalidDataException`.
- **Rate limits:**
  - A 429 with `Retry-After: 2` retries the same chunk.
  - A 429 with `Retry-After: 40000`, or with the daily-limit body, throws `MdbListRateLimitExceededException` and does
    not retry.
  - Retries never exceed `MaxRateLimitRetries`.
  - Caller cancellation propagates as `OperationCanceledException`.
- **Telemetry**, in `tests/Cleanarr.E2EHost.Tests/TelemetryPrivacyTests.cs` next to `LoginRequest_TelemetryOmitsQuery`.
  These call the filter predicate (§6.1.3) directly, so no request leaves the test and none can pass vacuously behind a
  stub handler:
  - **Default URL:** with no `MdbList` keys in configuration, the predicate rejects a request to
    `MdbListOptions.DefaultBaseUrl` + `tvdb/show?apikey=…`. This is the default install.
  - **Configured URL:** with `MdbList:BaseUrl` set to a proxy host under `.example`, the predicate rejects a request to
    that host.
  - The predicate still accepts a request to an unrelated host, and still rejects the configured Tautulli host.

#### 6.1.8 If OMDb is chosen instead (O2)

- Lookup is `GET ?i={imdbId}&type=series&apikey=…`, one call per series. A series without an IMDb ID from Sonarr or TMDb
  is unavailable.
- Map `Metascore` to Metacritic, and the `Ratings` entry for Rotten Tomatoes ("NN%") to Tomatometer. `"N/A"` means not
  rated.
- `Response: "False"` with an error means unavailable, and the error text is never copied.
- The returned `imdbID` must equal the requested ID, or the result is a conflict.
- Everything else in this design is unchanged.

### 6.2 `Cleanarr.Domain`

In `Television/SeriesPolicy.cs`:

- add `SeriesRuleIds.CriticRating = "tv-critic-rating"`, appended **last** to `All`;
- add `public SeriesCriticRatingSource CriticRatingSource { get; init; } = SeriesCriticRatingSource.Metacritic;`;
- change the default `RuleSettings` to `new SeriesRuleSetting(id, 1, IsEnabled: id != SeriesRuleIds.CriticRating)`;
- in `Validate()`, add `!Enum.IsDefined(CriticRatingSource)` to the first check.

In `Television/SeriesModels.cs`:

```csharp
public enum SeriesCriticRatingSource { Metacritic, Tomatometer }

public enum SeriesCriticRatingStatus { NotRequested, Available, NotRated, Unavailable, IdentityConflict }

public sealed record SeriesCriticRating(
    SeriesCriticRatingSource Source, double Score, int? ReviewCount, DateTimeOffset AsOfUtc);

// on SeriesScoringInput:
public SeriesCriticRatingStatus CriticRatingStatus { get; init; }   // default NotRequested
public SeriesCriticRating? CriticRating { get; init; }              // non-null only when Available
public DateTimeOffset? CriticRatingCheckedUtc { get; init; }        // set for Available and NotRated
```

`CriticRatingCheckedUtc` lets the page show "not rated as of …" without a fake score. The status alone decides whether
the rule throws. Only an `Available` input reaches the source, freshness and range checks, and those use
`CriticRating.AsOfUtc`.

In `Television/SeriesEvaluator.cs`:

- add `SeriesCriticRatingRule` (§5.1), registered last in `Rules`;
- add `SeriesScoringFindingException` and the code selection in the evaluator's catch (§5.2).

No movie type is touched. Neither `ScoringRuleIds.CriticRating` nor `CriticRatingScoringRule` is referenced.

**Tests** (`tests/Cleanarr.Domain.Tests/Television`):

- **Scores:** 0.62 gives a normalized value of 0.38. A score of 100 gives 0. A score just above 0 gives just under 1.
  The weight is applied from the setting, and the explanation names the source and the score.
- **Findings:** each status in §5.2 gives its own code and a null `TotalScore`. A source mismatch, a stale date, a
  future date, NaN and 101 each give their code.
- **Disabled rule:** no contribution and no finding, whatever the status, so existing scores are unchanged.
- **Determinism:** the same input, policy and `now` give an equal `SeriesEvaluation`.
- **Policy validation:** an undefined `CriticRatingSource` fails. The default policy has the critic rule disabled, and
  six rules enabled as before.
- **Code regression:** a rule throwing a plain `InvalidOperationException` still yields `scoring-{ruleId}`.
- **Existing tests that enable every rule.** `SeriesEvaluatorTests.cs` builds policies from `SeriesRuleIds.All` at lines
  153-159, 184-187, 206-208 and 317-319. Lines 184-187 enable every rule with weight 2, and lines 153-159 enable all but
  the watch rules. Once the critic ID is in `All`, those policies enable the critic rule with no critic data, and their
  totals become null. Change each one to leave `tv-critic-rating` disabled unless the test is about it. The policies
  built from defaults are unaffected: `TvScenarioTests.cs:29`, `TvPersistenceTests.cs:56` and `ScenarioSeeder.cs:42`
  copy the defaults, which have the rule off.
- **Movie isolation:** a test asserts that `ScoringPolicyContext` and the movie rules are untouched by any change to
  `SeriesPolicy.CriticRatingSource`. This is a compile-level separation, so the check is that the TV rule takes only
  `SeriesPolicy`.

### 6.3 `Cleanarr.Application`

#### 6.3.1 Contracts (`Television/TvContracts.cs`)

- `TvPolicySettings`:
  - add `TvCriticRatingSource CriticRatingSource` (default `Metacritic`);
  - append `new(SeriesRuleIds.CriticRating, "Critic rating", 1, IsEnabled: false)` to the default `RuleSettings`.
- Add the `TvCriticRatingSource` enum, mirrored to the domain enum as `TvCreditRole` mirrors `SeriesCreditRole`.
- `TvRankingItem`: add `CriticRating` (double?), `CriticRatingSource` (string?), `CriticReviewCount` (int?),
  `CriticRatingAsOfUtc` (DateTimeOffset?) and `CriticRatingStatus` (string, default `"NotRequested"`).
- Add `TvRankingProgressPhase.GatheringCriticRatings`, appended after the last existing member so existing numeric
  values stay the same. Other designs append TV phases too, so its numeric value and the new `TotalPhases` are
  assigned in merge order (README X8): this design hard-codes neither. `TotalPhases` grows by one, so update any TV
  progress assertion to the value current when PR 2 lands; check `RankingProgressTests.cs:20` to see whether it is the
  movie or TV tracker.
- `TvMapping.ToDomain` maps `CriticRatingSource`. `TvMapping.ToItem` copies the new fields.

#### 6.3.2 Provider (`Television/TvCriticRatingProvider.cs`)

```csharp
public sealed record TvCriticRatingOutcome(
    SeriesCriticRatingStatus Status, SeriesCriticRating? Rating);

public sealed record TvCriticRatingResult(
    IReadOnlyDictionary<int, TvCriticRatingOutcome> BySonarrId,
    IReadOnlyList<RankingRunSourceFailure> Failures);

public interface ITvCriticRatingProvider
{
    Task<TvCriticRatingResult> GetAsync(
        IReadOnlyList<SeriesScoringInput> inputs,  // already identity-resolved, not ambiguous
        SeriesCriticRatingSource source,
        TimeSpan freshness,
        DateTimeOffset now,
        CancellationToken cancellationToken = default);
}
```

`TvCriticRatingProvider(IMdbListClient client, ITvCriticRatingCache cache)` works in these steps:

1. **Choose the lookup key.** Use TVDb when `Identity.TvdbId > 0`. Otherwise use TMDb TV when `Identity.TmdbId > 0`,
   which the TMDb step has already verified. Otherwise the series is `Unavailable`.
2. **Read the cache** for every key. A fresh entry, where `FetchedUtc <= now` and `now - FetchedUtc <= freshness`, is used
   as is. That includes a fresh "not rated" entry.
3. **Check identity** on every entry, cached or new, against the input:
   - `TvdbId`, `TmdbId` and `ImdbId` must each equal the series value when both sides are present;
   - IMDb is compared case-insensitively;
   - any difference gives `IdentityConflict`.
   This mirrors `TvMetadataProvider.ValidateIdentity` (`TvMetadataProvider.cs:100-108`).
4. **Fetch the rest** in one `GetShowRatingsAsync` call. Then handle the result:
   - `Found`: map to `Available` if the chosen source has a value, otherwise `NotRated`, and save to the cache;
   - `Conflicting`: `IdentityConflict`, not cached;
   - omitted: `Unavailable`, not cached.
5. **Handle failures.** If the client throws an expected failure (`TvSourceFailure.IsExpected`, or
   `MdbListNotConfiguredException`), every not-yet-resolved series is `Unavailable`. Cached results already read are
   kept, and one run-level failure is added:
   - `Source = "MDBList"`, with a fixed message: "Critic ratings could not be retrieved for some series." or "MDBList
     is not configured; the TV critic rule cannot score any series.";
   - a `MdbListRateLimitExceededException` is reported as "The MDBList request limit was reached; remaining series were
     not scored.";
   - the severity is `Blocking` (D13). The provider runs only while the critic rule is enabled, so no `Informational`
     MDBList failure arises. The X3 severity field is already in place: design 03 PR 3 or design 04 PR 3 adds it in
     merged-sequence step 8, before this design (step 9), on both `RankingRunSourceFailureEntity` and
     `TvRunFailureEntity`. This PR only classifies its own failures;
   - `"MDBList"` is one constant, for example `TvCriticRatingProvider.SourceName`, shared with the snapshot timestamp
     key (§6.4.1) and the `FailureAffects` case (§6.5).
6. Caller cancellation propagates.

**Caching rules:**

- Both Metacritic and Tomatometer are stored from each response. Switching `CriticRatingSource` in a new policy version
  then needs no refetch while the cache is fresh.
- Only `Available` and `NotRated` are cached. "Unavailable" and "conflict" are never cached, so they are retried next run.
- The freshness window is `policy.DataFreshnessThreshold`, the same as TMDb. A separate critic cache lifetime is O4.

#### 6.3.3 Cache contract

```csharp
public sealed record CachedTvCriticRating
{
    public required string LookupNamespace { get; init; }   // "tvdb" | "tmdb-tv"
    public required int LookupId { get; init; }
    public int? TvdbId { get; init; }
    public int? TmdbId { get; init; }
    public string? ImdbId { get; init; }
    public double? MetacriticScore { get; init; }
    public int? MetacriticReviews { get; init; }
    public double? TomatometerScore { get; init; }
    public int? TomatometerReviews { get; init; }
    public DateTimeOffset FetchedUtc { get; init; }
}

public interface ITvCriticRatingCache
{
    Task<IReadOnlyList<CachedTvCriticRating>> GetAsync(
        IReadOnlyCollection<(string Namespace, int Id)> keys, CancellationToken cancellationToken = default);
    Task SaveAsync(IReadOnlyList<CachedTvCriticRating> ratings, CancellationToken cancellationToken = default);
}
```

The namespace is part of the key, so a TVDb ID and a TMDb TV ID with the same number never meet. This follows AGENTS.md:
"TVDb, TMDb TV, TMDb movie ... are separate namespaces."

#### 6.3.4 Gathering (`Television/TvRankingInputGatherer.cs`)

Inject `ITvCriticRatingProvider`. After the ambiguity pass (lines 84-101) and before watch aggregation:

```text
if policy has tv-critic-rating enabled:
    progress.Report(GatheringCriticRatings, "Gathering TV critic ratings")
    eligible = inputs where IdentityResolved && MetadataComplete       // verified, not ambiguous
    result  = criticRatings.GetAsync(eligible, policy.CriticRatingSource, policy.DataFreshnessThreshold, now, ct)
    failures.AddRange(result.Failures)
    inputs  = inputs.Select(i => TvInputEnrichment.WithCriticRating(i, result.BySonarrId.GetValueOrDefault(i.SonarrId)))
              // a missing entry => Unavailable
```

- When the rule is disabled, the provider is never called and every input stays `NotRequested`. Its rule is not
  evaluated, so nothing changes.
- A series skipped for identity reasons is `Unavailable`. It already carries the eligibility finding that explains why.
- The critic source is never added to `SourceFindings` (D8).
- `TvDebugItemLimit` still applies after correlation. Critic lookups run before the limit, as watch correlation does, so
  a development limit does not change which ratings are used.

#### 6.3.5 Enrichment (`Television/TvInputEnrichment.cs`)

Add `WithCriticRating(SeriesScoringInput, TvCriticRatingOutcome?)`. A null outcome sets `Unavailable`. It sets only the
three critic properties (§6.2). `TvMapping.ToItem` writes `CriticRatingCheckedUtc` to `TvRankingItem.CriticRatingAsOfUtc`. `WithMetadata`, `WithMetadataUnavailable` and `WithRankedWatch` are unchanged.

#### 6.3.6 Recommendations (`Television/TvRankingServices.cs`)

Extend `SourcesAreFresh` (lines 193-206) with this clause:

```text
&& (!policy.RuleSettings.Any(r => r.IsEnabled && r.RuleId == SeriesRuleIds.CriticRating) ||
    (item.CriticRatingAsOfUtc is { } c && c <= now && now - c <= policy.DataFreshnessThreshold))
```

Without it, a snapshot scored with a critic rating could be recommended after that rating went stale. Turning the rule
on or off already creates a new policy version, and the existing `PolicyVersion` check (lines 139-140) then withholds
recommendations until the next run.

#### 6.3.7 DI (`DependencyInjection/ApplicationServiceCollectionExtensions.cs`)

- Register `services.AddScoped<ITvCriticRatingProvider, TvCriticRatingProvider>()` next to `ITvMetadataProvider`
  (line 28).
- Register `TryAddSingleton<IMdbListClient, UnconfiguredMdbListClient>()` as a fallback, so test hosts that do not
  register MDBList still resolve.

#### 6.3.8 Tests (`tests/Cleanarr.Application.Tests/Television`)

- **Provider:**
  - A fresh cache hit makes no client call.
  - A stale entry is refetched.
  - A fresh "not rated" entry is not refetched.
  - "Unavailable" and "conflict" are never cached.
  - TVDb is preferred, TMDb TV is the fallback, and a series with neither is unavailable.
  - A TVDb ID and a TMDb ID with the same number stay separate.
  - A cross-check mismatch on each of TVDb, TMDb and IMDb, cached and new, gives `IdentityConflict`.
  - Switching the source uses the stored other score without a fetch.
- **Failures:**
  - The unconfigured client gives every series `Unavailable` and one "not configured" failure.
  - A rate-limit exception mid-batch keeps results already read from cache, gives the rest `Unavailable`, and adds one
    failure.
  - No failure message contains a title, an ID or a URI.
  - Every MDBList failure is `Blocking`, and its source equals the `"MDBList"` timestamp key.
  - Cancellation propagates.
- **Gatherer:**
  - With the rule disabled, the provider is never called, no MDBList failure is recorded, and the snapshots are
    identical to today's.
  - Ambiguous, unresolved or TMDb-failed series are not sent to the provider.
  - Critic failure adds no `SourceFindings`, so eligibility is unchanged.
  - The new progress phase is reported only when the rule is enabled.
- **Recommendations:**
  - With the rule enabled, a `CanRecommend` item whose `CriticRatingAsOfUtc` is stale withholds recommendations.
  - With the rule disabled, a null `CriticRatingAsOfUtc` does not.
- **Deletion:** see §7.3.
- **Settings:** saving with `CriticRatingSource = Tomatometer` and the rule enabled creates a new version, and reading
  it back gives both values.

### 6.4 `Cleanarr.Persistence`

#### 6.4.1 Entities and configuration

- `TvPolicyEntity`: add `string CriticRatingSource`, max length 32, required, with database default `'Metacritic'`.
- `TvSnapshotEntity`: add `double? CriticRating`, `string? CriticRatingSource` (max 32), `int? CriticReviewCount` and
  `string CriticRatingStatus` (max 32, default `'NotRequested'`).
- `TvSnapshotTimestamps`: a new source key, `"MDBList"`, the same constant as the failure source (D13), written only
  when `CriticRatingAsOfUtc` is set. Read it back with
  `SingleOrDefault`, as `"Tmdb"` and `"Tautulli"` are (`TvRankingRepository.cs:389-393`). No schema change.
- New `TvCriticRatingEntity` in `TvEntities.cs`, table `TvCriticRatings`. Its primary key is `(LookupNamespace,
  LookupId)`, and its columns mirror `CachedTvCriticRating`. Configure it in `TvEntityConfigurations.cs`.
- Add `TvCriticRatingEntity` to `EntitySafetyTests.EntityTypes`. None of its property names contain the forbidden
  fragments, and it holds no user activity.
- The scores are cached third-party values. Each series row is overwritten on refresh, and nothing is kept beyond the
  current value. Purging is O8, and the licence question that may require it is O2.

#### 6.4.2 Repositories

- `TvPolicyRepository.SaveNewVersionAsync` and `ToSettings` (`TvPolicyRepository.cs:42-70`, `:81-105`) read and write
  `CriticRatingSource`.
- **Read-time normalization (D7).** In `ToSettings`, after ordering the stored rows by `Position`, append each ID in
  `SeriesRuleIds.All` that is missing as a disabled setting: weight 1 and the default display name.
  - **`ToSettings` then validates** its result with `TvMapping.ToDomain(settings).Validate()`, as `SaveNewVersionAsync`
    already does before writing (`TvPolicyRepository.cs:34-36`). Today `GetCurrentAsync` returns `ToSettings(entity)`
    (`:21-22`) and `ToSettings` (`:81-105`) never validates; validation runs only on save and later in the workflow and
    the evaluator. Validating at load makes a bad stored version fail where it is read.
  - An **unknown** stored rule ID is not dropped. `Validate()` rejects any rule ID outside `SeriesRuleIds.All`
    (`SeriesPolicy.cs:76-84`), so `GetCurrentAsync` throws, and a downgraded or corrupted database fails closed at load.
    That also stops the settings page from loading the policy, which is deliberate: the admin must not edit or re-save a
    version that cannot be evaluated. `SaveNewVersionAsync` returns through `ToSettings` too, which is harmless because
    it has just validated the same values.
  - The repository never writes back. The stored version keeps its six rows, and its version number does not change,
    so snapshots ranked under it stay valid for the `PolicyVersion` check.
  - This is the shared stored-policy rule of README X7, applied per rule ID: missing known IDs are appended disabled
    with default settings, and an unknown stored ID fails closed. Design 06 applies the same rule to season policies,
    so the two must not diverge.
- A new `TvCriticRatingRepository : ITvCriticRatingCache` does a batched read by key and a transactional upsert, as
  `TvMetadataRepository` does.
- `TvRankingRepository` maps the new snapshot columns and the `"MDBList"` timestamp.

**Why read-time normalization, not a data migration:**

- A migration that inserts a seventh `TvRuleWeights` row into every stored version would also work. But it rewrites
  historical policy versions, which AGENTS.md treats as immutable.
- It would also need raw SQL that duplicates the default display name.
- Read-time normalization reads a missing rule exactly as the old code behaved, which is "not evaluated". It also covers
  any future rule addition.

#### 6.4.3 Migration `AddTvCriticRating`

Generate it with:

```powershell
dotnet ef migrations add AddTvCriticRating --project src\Cleanarr.Persistence --startup-project src\Cleanarr.Persistence
```

The design-time `CleanarrDbContextFactory` uses a throwaway database, so the web host and its keys are never loaded. Do
not hand-edit the model snapshot.

The migration contains:

- `AddColumn` `TvPolicies.CriticRatingSource`, default `'Metacritic'`;
- `AddColumn` for the four `TvSnapshots` columns, all nullable except `CriticRatingStatus`, which defaults to
  `'NotRequested'`;
- `CreateTable` `TvCriticRatings`.

It does not touch `TvRuleWeights`.

#### 6.4.4 Tests (`tests/Cleanarr.Persistence.Tests`)

- **Upgrade, the D7 acceptance test:**
  1. Migrate a SQLite database to the migration immediately before `AddTvCriticRating`. That is `AddDeletionAudits`
     at `1350c4c`. By the time this PR lands (merged-sequence step 9), step 8 has added design 03's
     `AddSeerrRequestProtection`, design 04's `AddSonarrImportListProtection` and the X3 severity migration from 03 PR 3
     or 04 PR 3. 03 and 04 merge in either order, so the immediate predecessor is whichever of those merged last.
     Resolve it from the migration list rather than hard-coding a name.
  2. Insert a TV policy with the six current rule rows and a completed snapshot.
  3. Migrate to latest.
  4. Check these results:
     - `GetCurrentAsync` returns the same version number, seven settings, and the critic rule disabled.
     - `Validate()` passes.
     - The stored rule rows are still six.
     - Evaluating a fixed input gives the same `TotalScore` as before the migration.
- **Fresh database:** `GetCurrentAsync` saves version 1 with seven rules, and the critic rule is disabled.
- **Unknown rule ID:** with a stored row whose rule ID is not in `SeriesRuleIds.All`, `GetCurrentAsync` throws
  `ArgumentException` from the validation in `ToSettings`, and nothing is written.
- **Policy round-trip:** `CriticRatingSource` round-trips.
- **Cache:** upsert, batched read, and namespace separation for the same numeric ID across `tvdb` and `tmdb-tv`.
- **Snapshots:** the new fields and the `"MDBList"` timestamp round-trip. A snapshot written before the migration reads
  as `NotRequested` with null critic fields.
- **Entity safety:** `EntitySafetyTests` covers `TvCriticRatingEntity`.

### 6.5 Web application (`src/Cleanarr`)

- `Program.cs`, after `AddTmdbClient` and before the Application registration, so the fallback `TryAdd` leaves the
  real client in place:

  ```csharp
  var mdbList = builder.Configuration.GetSection("MdbList");
  if (!string.IsNullOrWhiteSpace(mdbList["ApiKey"]) || !string.IsNullOrWhiteSpace(mdbList["BaseUrl"]))
      builder.Services.AddMdbListClient(options => mdbList.Bind(options));
  ```
- **Telemetry:** add the MDBList host to the HttpClient filter (§6.1.3). The host comes from the effective base URL,
  configured or `MdbListOptions.DefaultBaseUrl`, not from the condition above, so a default install is filtered.
- **`/ranking/tv/settings`** (`TvRankingSettings.razor`):
  - The "Critic rating" row appears in the rules table from `RuleSettings`.
  - Add a `MudSelect` "Critic source" bound to `CriticRatingSource` (Metacritic, Rotten Tomatoes Tomatometer). It is
    disabled while the rule is disabled, but its value is still saved with the version.
  - Replace "No critic rating is inferred." (line 23) with: "The critic rule is off by default. When enabled, a series
    with no critic score from the selected source is not scored, never treated as neutral."
  - When the rule is enabled and the client is unconfigured (`IMdbListClient.IsConfigured == false`), show a warning
    `MudAlert`: "MDBList is not configured (`MdbList:ApiKey`), so every series will be unscored while this rule is
    enabled." Saving is still allowed (O6).
  - Add the field and alert to the `ApplyPolicy` / `SavePolicyAsync` model mapping (lines 290-370 region).
- **`/ranking/tv`** (`TvRanking.razor:322-325`): next to the audience line, add a "Critic rating" line, for example
  "Metacritic 62/100 (31 reviews)", "Not rated by Metacritic", "Unavailable" or "Not requested". The new scoring
  findings already appear through the findings loop. The contribution appears in the breakdown with the others.
- **`/ranking/tv` failure details** (`TvRanking.razor:635-640` at `1350c4c`): `FailureAffects` hard-coded `TMDb`,
  `Tautulli` and `Sonarr`, so an `"MDBList"` failure would list no series. Designs 03 and 04 land before this one
  (merged-sequence step 8, this design step 9), and the first of them turns the nested conditional into a switch on the source key.
  This design adds a case to that switch for the `"MDBList"` source key (D13) that matches series whose
  `CriticRatingStatus` is `Unavailable` (README X8).
- **`/status`** (`Components/Pages/Status.razor`): add an MDBList card (O7).
  - At `1350c4c` the page pairs `_services` (line 70) with `checks` (line 83) by index. Design 03 PR 1 replaces both
    with one list of `(ServiceStatus, Func<Task<string>>)` pairs before this design lands, so a new card cannot get
    the wrong check. This PR adds the MDBList entry to that list. Status-card count assertions in the E2E tests go up
    by one from the count with the Seerr card.
  - Inject `IMdbListClient`.
  - When it is not configured, show "Not configured" in a neutral colour, not "Unavailable", and make no call.
  - When it is configured, call `GetStatusAsync` and show whether the key is accepted and the remaining daily quota from
    the headers. **Each page load spends one request of the daily quota**, so the check runs once per load and never on
    a timer.
  - Never show the key or the URL.
  - The card is independent of the other checks, Seerr's included.
- **Allowlist:** no new routes and no anonymous endpoints. `Endpoints_AnonymousSet_MatchesAllowlist` is unchanged.

### 6.6 `Cleanarr.E2EHost`

- **`Fakes/FakeMdbListClient.cs`** implements `IMdbListClient`. It is driven by a new `Scenarios/MdbListFixture.cs`
  with synthetic TVDb/TMDb IDs that match `SeriesFixture` / `TvScenarioFixture`. It uses invented scores and no real
  titles.
- **Wiring:** MDBList is an optional integration, so its scenario client is non-required with an unconfigured
  default, as in the Seerr design (`03-seerr-requests.md` §6.6; README X8):
  - add `public IMdbListClient MdbListClient { get; init; } = new UnconfiguredMdbListClient();` to
    `Scenarios/ScenarioDefinition.cs` (next to `TmdbClient`, line 23). It is not `required`, so scenarios that do not
    care keep compiling;
  - set it in `Scenarios/ScenarioCatalog.cs` only for the scenarios that need a configured fake (`Populated` and
    `IntegrationErrors`). The others keep the default;
  - register it in `CleanarrE2EHostFactory.cs` next to `AddSingleton(definition.TmdbClient)` (line 81).
- **Fixture rows for `Populated`:**
  - one series with Metacritic only;
  - one with Tomatometer only;
  - one with both;
  - one returned as not rated;
  - one omitted from the response, which is unavailable;
  - one whose `ids.imdb` disagrees, which is a conflict.
- **Other scenarios:**
  - `IntegrationErrors`: the fake throws `HttpRequestException` for every call.
  - `Empty`: the unconfigured default.
  - `Isolated`, `Loading` and `ProtectedIncomplete`: the existing behavior, with the rule disabled.
- **Policy in scenarios.** Because the rule is off by default, the seeded policy in every shared scenario stays as it
  is, and no scenario seeds the rule on. Tests that enable it change state, so they run on an `IsolatedHostFixture`
  host per test (§6.7), as design 03's request-rule tests do. Shared-scenario assertions about which rows are rankable,
  scored or recommended do not change.
- **Assertion to update:** `tests/Cleanarr.E2EHost.Tests/TvScenarioTests.cs:164` expects `6`. It becomes `7`, plus a
  check that the critic rule is disabled.

### 6.7 Browser tests (`tests/Cleanarr.E2E.Tests`)

These are required because the change touches Razor pages.

- **Shared scenarios (read only):**
  - Settings page: the critic row is present and disabled by default. With the rule off, no unconfigured warning is
    shown.
  - `IntegrationErrors` with the rule off: no "MDBList" failure is listed.
  - Status page: the MDBList card shows "Not configured" in `Empty` and healthy in `Populated`.
- **`TvIsolatedStateChangeTests`, on an `IsolatedHostFixture` host per test.** Each test starts its own host with
  `StartHostAsync(scenario)`, enables the rule on the settings page, and, where it checks ranking, triggers a manual TV
  run:
  - `Populated`: enabling the rule, choosing Tomatometer and saving shows the version increment snackbar, and
    reloading shows the saved values.
  - `Empty`, which has the unconfigured fake: enabling the rule shows the unconfigured warning before saving.
  - `Populated`, after a run with the rule on: each fixture row shows its critic line; the not rated, unavailable and
    conflict rows show "Incomplete" with their finding codes; rated rows show a "Critic rating" contribution.
  - `IntegrationErrors`, after a run with the rule on: the run completes; an "MDBList" source failure is listed and
    its details list the affected series (§6.5 `FailureAffects`); no series is ineligible because of it.

## 7. Ranking, recommendations and deletion

### 7.1 Ranking

The rule adds one stage to gathering (§6.3.4) and one rule to evaluation. Eligibility and protection are unchanged.
When the rule is disabled, which is the default, no external call is made and every score is the same as today's
(§6.2 and §6.3.8 test this).

### 7.2 Recommendations

`StorageRecommendationWorkflow`'s TV counterpart already drops items without a total score. The only additions are
the critic freshness clause (§6.3.6) and the policy-version check, which runs when the rule is toggled. Recommendations
stay preview only.

### 7.3 Deletion

- Design 08 PR 1 moves `GetCurrentVetoesAsync` (`ISonarrSeriesManagementService.cs:162-230` at `1350c4c`) unchanged
  into the shared `SeriesDeletionRevalidator` (README X1). That revalidator does not call `ITvCriticRatingProvider` and
  gets **no new constructor dependency**; nor does `SonarrSeriesManagementService`, which delegates to it. The rule
  covers every caller of the revalidator: manual deletion, season deletion (design 06) and automated deletion
  (design 08). The input it builds keeps `CriticRatingStatus = NotRequested`. With the rule enabled, the evaluator
  emits `scoring-tv-critic-not-requested`. That is a scoring finding, and the vetoes are built only from eligibility
  and protection findings (lines 216-222 before the move), so it is not a veto.
- This is intended. A critic score is a ranking signal, not a protection. Deletion is still refused for every existing
  reason. The admin's confirmation is based on the ranked snapshot, whose contributions, including the critic one, are
  written to the audit through `ToAuditRanking`.
- A critic-source outage therefore cannot block a manual deletion, and it cannot allow one. The audit stores only
  `DeletionFailureCategory` values, as today.
- Automation (design 08) is different. With the critic rule on, an outage records a `Blocking` `"MDBList"` failure
  (D13), and 08 runs only on a library run with zero `Blocking` failures (README X3). A critic outage therefore stops
  automated TV cleanup for that run, without vetoing any item. With the rule off it records nothing.

**Tests** (`tests/Cleanarr.Application.Tests/Television/SonarrSeriesManagementServiceTests.cs`, which exercise the shared
revalidator through the service's delegation, as designs 03 and 04 do):

- **No dependency:** no constructor of `SeriesDeletionRevalidator` (internal, visible to the tests since 08 PR 1) or
  `SonarrSeriesManagementService` has a parameter of type `ITvCriticRatingProvider` or `IMdbListClient` (reflection over the constructors). This test fails
  if a later change wires the provider in, which a "provider that throws if called" double could not detect when
  nothing can reach it.
- **Not requested:** with the critic rule enabled, the input the revalidator evaluates has `CriticRatingStatus =
  NotRequested`, the evaluation carries `scoring-tv-critic-not-requested`, and a valid series deletion still succeeds:
  the refusal reasons contain no `scoring-` code.
- The audit's ranking contributions include `tv-critic-rating` from the snapshot.
- A series whose snapshot had `scoring-tv-critic-not-rated` is still deletable from its row. Like any "Incomplete" row
  today, it is never part of "Delete recommendations".

Design 06's season revalidation and design 08's automated path call the same `SeriesDeletionRevalidator`, so they need
no critic-specific test of their own.

## 8. Configuration

| Key | Default | Notes |
|---|---|---|
| `MdbList:ApiKey` | empty | Secret. Keep it in user secrets or environment variables, and never commit it. Empty means unconfigured (D10). |
| `MdbList:BaseUrl` | `https://api.mdblist.com/` | Override only for a proxy. It may carry a path prefix, but no query or fragment. |
| `MdbList:BatchSize` | `100` | 1-200 (the documented maximum). |
| `MdbList:MaxRateLimitRetries` | `2` | 0-5. Applies only when `Retry-After` is at most `MaxRetryAfter`. |
| `MdbList:MaxRetryAfter` | `00:00:30` | 1-60 s. A longer `Retry-After` fails fast. |
| `MdbList:Timeout` | `00:00:30` | 1 s-5 min. |

The policy fields are stored in the database, not in configuration: the rule's enabled flag and weight, and
`CriticRatingSource`. They are edited on `/ranking/tv/settings`.

`appsettings.json` gets an `"MdbList": { "ApiKey": "" }` placeholder and **no** `BaseUrl`. A non-blank `BaseUrl` would
register the real client and then fail startup without a key (D10). The default URL lives in `MdbListOptions`.
`appsettings.Development.json` stays excluded from publish, as today.

## 9. PR breakdown

### PR 0: Coverage count (owner, no merge)

- **Goal:** decide D3 before any code. The owner does this, with their own key, outside the repository.
- **Steps:**
  1. Export the TVDb IDs from Sonarr.
  2. POST them in batches of 200 to `tvdb/show`.
  3. Count the shows returned, the shows with a positive `metacritic` value, and the shows with a positive `tomatoes`
     value.
  4. Note whether `X-RateLimit-Remaining` went down by 1 or by N per batch.
- **Report** only five things: library size, the three counts, and the quota behavior. No titles, IDs or keys.
- If OMDb is under consideration (O2), repeat with IMDb IDs.
- **Done when:** the owner records a go or no-go against O1. No-go means §3.4, as a docs-only PR.

### PR 1: `Cleanarr.MdbList` client and `/status` card

- **Scope:**
  - the new project, registration and the unconfigured client (§6.1);
  - the telemetry filter;
  - the `Program.cs` registration and the `/status` card;
  - the client tests and `DependencyInjectionTests`;
  - sanitized recorded responses for each assumption in §4.2 that PR 0 settled;
  - E2E fake and status-card E2E test.
- **Acceptance:**
  - Every §6.1.7 test passes.
  - A test proves the key never appears in exception messages or headers.
  - The HttpClient has no logging handlers.
  - The MDBList host is filtered from tracing, including on a default install with no `MdbList` keys, where the host
    comes from `MdbListOptions.DefaultBaseUrl` (§6.1.3).
  - The app starts with no `MdbList` configuration.
  - The status card shows "Not configured" in `Empty`.
  - `dotnet build Cleanarr.slnx` and `dotnet test Cleanarr.slnx` pass, and `atom UiTestHeadless` passes.
- No ranking behavior changes.

### PR 2: Rule, gathering, persistence and freshness (one unit, D12)

- **Scope:**
  - domain types and the rule (§6.2);
  - application contracts, provider, cache contract, gatherer, enrichment, the `SourcesAreFresh` clause and DI (§6.3);
  - persistence entities, repositories, read-time normalization and the `AddTvCriticRating` migration (§6.4);
  - the settings select, the alert text, the ranking critic line, the `"MDBList"` case in `FailureAffects` and the
    unconfigured warning (§6.5);
  - the `Blocking` severity on MDBList failures, using the X3 severity field that design 03 or 04 added (§6.3.2);
  - the progress phase, with its value and `TotalPhases` taken in merge order (§6.3.1);
  - E2E fixtures and the `TvScenarioTests` update (§6.6);
  - browser tests (§6.7).
- **Acceptance:**
  - The upgrade test in §6.4.4 passes, with the same version and the same scores.
  - A fresh database has the rule disabled.
  - With the rule disabled, scores, findings, contributions and eligibility are unchanged against a fixed scenario. The
    only new snapshot values are `CriticRatingStatus = NotRequested` and null critic fields.
  - With it enabled, each status in §5.2 produces its code and a null total, and an MDBList failure is `Blocking` and
    lists its affected series on `/ranking/tv`.
  - The deletion tests in §7.3 pass.
  - The critic source is never called from deletion: the shared `SeriesDeletionRevalidator` has no critic dependency.
  - All tests and `atom UiTestHeadless` pass.
- The settings UI ships here, not in a later PR. The toggle appears as soon as the rule ID exists, so the gathering and
  freshness check behind it must ship in the same change.

### PR 3: Documentation

This could be folded into PR 2 if the owner prefers. It contains README, AGENTS.md and ROADMAP.md (§10). It lands after
designs 03 and 04 (merged sequence), so it writes the final text of the sentences it shares with them (§10, README X8).

- **Acceptance:** every changed sentence is checked against the code.
- **Acceptance:** the README states the off-by-default rule, the missing-rating behavior, the optional key and the quota.

## 10. Documentation updates

This PR lands after designs 03 and 04 (README merged sequence, steps 8 and 9), so under README X8 it is the second
lander for every sentence it shares with them and writes their final text. Line numbers are at `1350c4c`.

### README.md (user-facing)

- **TV ranking:**
  - replace "It does not invent a critic rating." (`README.md:101`) with the optional critic-rating rule, off by
    default, using MDBList's Metacritic or Rotten Tomatoes Tomatometer score, and keep the point it made: a missing
    critic score is never invented or treated as neutral;
  - one source per policy version.
- **Behavior to state plainly:**
  - With the rule on, a series without a score from the chosen source is not scored and is not recommended. It is not
    treated as neutral.
  - The critic score is not re-checked at deletion, because it is not a protection.
- **Configuration:** `MdbList:ApiKey` (optional secret), `BaseUrl`, `BatchSize`, retries and timeout. Mention the free
  daily quota, and that MDBList is a third-party aggregator whose terms the user must accept.
- **`/status`:** add the MDBList card to the three sentences that list the checks: the feature bullet (`:38`), the
  Pages table row (`:50`) and "The `/status` page currently checks …" (`:130`). Design 03 has already added Seerr to
  them, so this PR writes the final wording: Radarr, Sonarr, Plex and Tautulli, plus optional Seerr and MDBList checks
  that show "Not configured" when unset. Keep "TMDb … does not have a status card" in `:130`.
- **Limitations:** no blending of sources, no confidence scaling, no per-season critic scores.

### AGENTS.md (contributor-facing)

- **Repository layout:** add `src/Cleanarr.MdbList/` - "MDBList API client (TV critic ratings)".
- **Configuration:** add `MdbList` to the typed options bound in `Program.cs` (`AGENTS.md:244`, which design 03 has
  extended with `Seerr`). Note that it is optional and that its key is in the query string, so its host is filtered
  from HttpClient tracing like Tautulli's, using `MdbListOptions.DefaultBaseUrl` when `MdbList:BaseUrl` is unset.
- **Integration rules:**
  - Rewrite design 03's "Seerr is the only optional client." to "Seerr and MDBList are the optional clients. Each
    registers an unconfigured fallback that fails closed when its keys are unset." Design 03's Seerr sub-bullets stay.
  - Treat MDBList as independently unavailable.
  - Its batch `POST` is a read and may be retried on 429.
  - A missing element is unavailable, not unrated.
  - Always use media type `show`.
- **Scoring rules:** the sentence "TV critic scoring and automatic import-list protection are not implemented"
  (`AGENTS.md:334`) is shared with design 04, whose PR 3 lands first and removes the import-list claim. This PR removes
  what remains of the sentence and adds "TV critic scoring uses the `tv-critic-rating` rule, off by default, and is
  independent of the movie critic rule. A missing, stale, conflicting or unavailable critic rating is a scoring finding
  that leaves the series unscored, never neutral. Critic data is fetched only during ranking, never at deletion. An
  MDBList failure is a `Blocking` source failure." Design 04's import-list bullet stays as it is. `AGENTS.md:16`
  (Product context) does not mention TV critic scoring, so it needs no edit here.
- **Architecture:** add one line saying that `TvPolicyRepository` appends rule IDs missing from a stored version as
  disabled, validates every version it loads so an unknown rule ID fails at load, and never rewrites stored versions.
- **`/status` wording.** The route-table row (`AGENTS.md:54`), the TMDb sentence (`:66`) and the integration rule
  (`:308`) already carry design 03's Seerr part. This PR writes their final text for both optional cards:
  - **Route table:** "Independent Radarr, Sonarr, Plex, and Tautulli checks, plus optional Seerr and MDBList checks".
  - **TMDb sentence:** keep "TMDb participates in ranking but has no `/status` card", and add "Seerr and MDBList have
    one each, which shows Not configured when the integration is unset".
  - **Integration rules:** "`/status` must continue checking Radarr, Sonarr, Plex, and Tautulli independently, and
    Seerr and MDBList independently when they are configured".

### ROADMAP.md

Remove item 5, per "Changing this roadmap". If the item is closed instead, move it to "Not planned" with the reason
(§3.4).

### In-app text

- `TvRankingSettings.razor:23`: change the alert (§6.5).

## 11. Risks

| Risk | Effect | Mitigation |
|---|---|---|
| Low TV critic coverage | With the rule on, most series become Incomplete and the preview shrinks. This is safe, but it is not useful. | D3 coverage gate. The rule is off by default. The UI text explains the effect. |
| MDBList terms or licence unclear | Cached third-party critic scores may not be redistributable. | O2. Data stays local to one admin's database and is never shown publicly. Purge on removal (O8). |
| Aggregator upstream changes shape or drops a source | Series turn Unavailable or Not rated. | Strict parsing that fails closed into findings. Run-level source failure. Recorded-response tests. |
| Daily quota exhausted mid-run | Some series stay unscored for that run. | Batching, the "not rated" cache, fail-fast on a long `Retry-After`, and a run-level failure message. |
| Key leakage through the query string | The key appears in logs or traces. | Tautulli precautions, a tracing host filter, and tests (§6.1.3, §6.1.7). |
| Identity mismatch in the aggregator | A wrong show's score is applied. | Lookup by the Sonarr or TMDb-verified ID, cross-check of every returned ID, `show` media type only, and duplicate results treated as a conflict. |
| Upgrade breaks existing policies | Ranking and deletion fail on every install. | Read-time normalization and the upgrade test (§6.4.4). |
| Rule toggled on with no key | The whole library is Incomplete. | Unconfigured warning on the settings page, a "Not configured" status card, and one clear source failure per run. |
| Critic outage with the rule on stops automated TV cleanup | The `Blocking` MDBList failure (D13) means design 08 does not run on that TV run. Manual deletion is unaffected (§7.3). | Intended: data the policy uses is missing. Turning the rule off records no MDBList failure. |
| Snapshot replayed against another source | Wrong-source score. | `scoring-tv-critic-source-mismatch` finding. The policy-version check withholds recommendations. |

## 12. Open decisions for the owner

| # | Question | Recommendation |
|---|---|---|
| O1 | What critic coverage (share of Sonarr series with a score from the chosen source) justifies building this? | 50% or more for at least one of Metacritic and Tomatometer. Below that, close the item (§3.4). |
| O2 | Is MDBList acceptable, given that it has no published API terms and redistributes third-party scores? Or should Cleanarr use OMDb (CC BY-NC 4.0, IMDb ID only, weaker reported TV coverage), or neither? | MDBList if PR 0 coverage passes and the owner accepts the terms risk for private, single-admin use. Otherwise OMDb if its own count passes. Otherwise close. |
| O3 | Should a policy be able to use the other source, or a mean of both, when the chosen one is missing? | No, not in v1. One source per policy version keeps the score explainable and deterministic. A fallback would be a separate, explicit policy field later. |
| O4 | Should critic data have its own cache lifetime, longer than `DataFreshnessThreshold`, to save quota? Critic scores change slowly. | Start with `DataFreshnessThreshold`. Add a separate TV policy field only if PR 0 shows that quota is a problem. |
| O5 | Should the review count scale confidence, like the audience rule's vote threshold? | No, not in v1. The meaning of `votes` for critic sources is assumed (§4.2). Revisit once recorded responses confirm it. |
| O6 | Should saving a policy with the rule enabled be refused while MDBList is unconfigured? | No. Warn instead. Policy versions are domain data and should not depend on host configuration, and the outcome is fail-safe (Incomplete). |
| O7 | Should MDBList get a `/status` card, when TMDb has none? | Yes. It is optional and quota-limited, so "Not configured" and the remaining quota are useful to see. |
| O8 | Should cached critic rows be purged when the key is removed or the rule stays disabled? | Purge rows older than the freshness threshold at the start of each ranking that has the rule enabled. Leave the rows alone otherwise. They hold no user data. |
| O9 | Should the critic score count toward deletion revalidation in any way? | No (§7.3). It is a scoring signal, not a protection. If a "keep if acclaimed" veto is wanted, it should be a separate, explicit TV protection rule with its own revalidation, and that is out of scope here. |
