# Design: Seerr stage 2, the requester watch signal and clearing Seerr records

Status: accepted on 2026-12-06, with every open decision taking its recommendation, and O11 decided by the owner;
shipped (PRs 1-4), kept as an architecture record; "As shipped in PR 4" in section 13 lists where the code differs. This is the implementation design for [`ROADMAP.md`](../../ROADMAP.md) item 3's two remaining parts. The
owner approved building both on 2026-12-05:

- **A. Requester watch signal.** A scored rule, off by default, for movies and whole series. It adds cleanup pressure
  when the people who requested an item in Seerr have not played it.
- **B. Clearing the Seerr media record after a deletion.** An opt-in setting. After Cleanarr confirms a movie or
  whole-series deletion, it removes that item's Seerr media record, so the item can be requested again.

Stage 1 ([design 03](03-seerr-requests.md)) shipped the read-only client, request protection, and the requester in
ranking details. Its §15 left both parts out of scope and said stage 2 would reopen the snapshot privacy invariant.
§8 of this design does that.

All line references are to `main` at commit `e836c47`. Design 08 PR 4 (automated execution) was in progress on
`feature/automation-execution` when this was written and has since merged (#40). B depends on it. §9.7 was written
against that branch as it stood on 2026-12-05, and PR 3 re-checks it against `main`.

## Contents

1. [Summary of decisions](#1-summary-of-decisions)
2. [API facts: verified and assumed](#2-api-facts-verified-and-assumed)
3. [Current state](#3-current-state)
4. [A: user matching](#4-a-user-matching)
5. [A: the scoring rules](#5-a-the-scoring-rules)
6. [A: gathering, failures and severity](#6-a-gathering-failures-and-severity)
7. [A: policy fields and load-time normalisation](#7-a-policy-fields-and-load-time-normalisation)
8. [Privacy: what is persisted](#8-privacy-what-is-persisted)
9. [B: clearing the Seerr media record](#9-b-clearing-the-seerr-media-record)
10. [UI](#10-ui)
11. [Configuration](#11-configuration)
12. [Tests](#12-tests)
13. [PR breakdown](#13-pr-breakdown)
14. [Documentation updates](#14-documentation-updates)
15. [Risks](#15-risks)
16. [Open decisions for the owner](#16-open-decisions-for-the-owner)

## 1. Summary of decisions

| # | Decision | Why |
|---|---|---|
| D1 | A Seerr user and a Tautulli user are matched by **Plex account ID**: Seerr's `user.plexId` against Tautulli's `user_id`. There is no name or email matching, and no Plex API call. | Both fields hold the plex.tv account `id` (§2). Seerr's own watch-data route joins them the same way (`server/routes/media.ts`, `/:id/watch_data`). Names and emails are neither stable nor unique. |
| D2 | An unmatched or ambiguous requester never adds pressure. It counts in the rule's denominator as if it had watched, and the explanation says why. A failed read of the Seerr or Tautulli user list, or unavailable watch data, makes the item `InsufficientData`, like every other watch rule. | AGENTS.md: missing or ambiguous data is never favourable. "Not matched" is a known state of one requester. "Could not read" is missing data. |
| D3 | "Watched" means any play by the matched requester of that movie, or any episode of that series, inside the policy's watch lookback window. A requester counts as **not watched** only when all three hold: they have no such play; their earliest counted request is inside the lookback window; and their latest counted request is older than a minimum request age (30 days by default). | Counting any play in the window, not only plays after the request, is the conservative reading. A request older than the window could hide a play outside it, so it adds no pressure. A recent request has had no time to be watched. |
| D4 | One rule per library: `requester-unwatched` for movies and `tv-requester-unwatched` for whole series. Season candidates get no requester rule. | Season rules are a separate list (`SeasonRuleIds`). Seerr's season-level request data is not used anywhere yet (ROADMAP item 3). |
| D5 | Each rule is a normal scoring rule in its library's versioned policy. It is **disabled** in a new install's default policy, and appended disabled when an older stored policy loads (X7). Each library gains one field: `RequesterWatchMinimumRequestAge`. | Settings stay versioned. X7 applies to every new rule ID. |
| D6 | The Seerr user list (`GET api/v1/user`) is read only while a library's requester rule is enabled. The read checks `auth/me` for `ADMIN` or `MANAGE_USERS` first, because without either Seerr silently drops `plexId` from every user. | The same pattern as D8 in design 03: a key that cannot see the field must fail, not look like "no Plex users". |
| D7 | Tautulli's user list (`get_users`) is read only while a library's requester rule is enabled. An empty list is a failure. A matched user whose `keep_history` is off is unmatched. | Tautulli returns `[]` when its database query fails (`plexpy/users.py`). With `keep_history` off, Tautulli records no plays for that user, so "no plays" means nothing. |
| D8 | Per-user data (the Seerr user list, the Tautulli user list, and which requester played which item) lives **in memory, for one ranking run only**. It is never persisted, logged, put in a metric, or written into a finding, explanation, refusal reason, failure message or `/deletions`. | AGENTS.md and design 03 D9. Stage 2 adds a join key, the Plex account ID, which makes Tautulli's `user_id` personal data. |
| D9 | Persisted: the rule's normalised value and weight, as for every contribution, with an explanation chosen from a fixed set of texts that contains no counts, dates, IDs or names. Owner decision O1 is whether to persist the value at all (§8). | AGENTS.md: "Record every weighted contribution so the UI can explain the total." Combined with the latest requester's stored Seerr user ID, the value says whether that user watched. |
| D10 | While a library's requester rule is on, a Seerr failure in that library's run is `Blocking`, as it already is while the request rule is on. A failed read of either user list is a `Blocking` failure under its own new source, `SeerrUsers` or `TautulliUsers` (§6.3). | X3: the data is needed for a rule in use. |
| D11 | B is one versioned policy flag per library, `ClearSeerrRecordAfterDeletion`, off by default. Clearing runs only after a movie or whole-series attempt whose `Deleted` outcome was **written successfully**. It never runs for seasons. | The clear is a write to an external service, so it is opt-in and versioned, like every other setting that changes what a deletion does. A Seerr media record covers the whole series, so clearing it for one season would drop requests for the other seasons. |
| D12 | The clear is an audited follow-up step owned by `DeletionAuditor`. It is recorded in a new insert-and-transition table, `DeletionAuditFollowUps`, one row per audit entry. A row moves `Planned`, then `Sent`, then a result, and it never changes the audit entry's outcome, `DeleteRequestSent`, the X4 unresolved set, or any automation stop, latch or refusal count. | Every destructive write goes through `DeletionAuditor` (AGENTS.md). Seerr's record is not media, so an unknown clear must never block cleanup. |
| D13 | The clear sends **at most one** `DELETE api/v1/media/{id}`, with no automatic or manual retry in v1. A row left `Sent` is shown as "unknown", and the admin checks Seerr. | AGENTS.md: retries must not duplicate a destructive request. After a clear, a new request creates a new media record, and a retry that looked the item up again could wipe that fresh request. |
| D14 | The record is found from a **live, full read of request history** inside the target lock, immediately before the write. Nothing is sent when no request references the item, when more than one media record matches, when the record also holds 4K data, or when a request was made after the ranking the admin acted on (with a clock-skew margin). | Only records that hold requests can block a new request (§2.3). The request read reuses the stage 1 client and its completeness checks, and it shows both duplicates and new requests. |
| D15 | Automated deletions (design 08) clear on the same terms as manual ones. A clear's result never affects the run. | One deletion path, one rule. Seerr's record is not part of the free-space measurement or any stop rule. |

## 2. API facts: verified and assumed

Sources were read on 2026-12-05:

- Seerr at tag `v3.5.2` (commit `18a90b4`, the latest release, published 2026-11-12), checked against `develop` at
  `e460211`. The files read were `server/routes/media.ts`, `server/routes/user/index.ts`, `server/routes/auth.ts`,
  `server/routes/index.ts`, `server/middleware/auth.ts`, `server/lib/permissions.ts`, `server/entity/User.ts`,
  `server/entity/Media.ts`, `server/entity/MediaRequest.ts`, `server/entity/Season.ts`, `server/entity/Watchlist.ts`,
  `server/entity/Issue.ts`, `server/subscriber/MediaSubscriber.ts`, `server/subscriber/MediaRequestSubscriber.ts`,
  `server/lib/availabilitySync.ts` and `server/lib/settings/index.ts`. The routes, user, permission and auth files are
  identical on both refs. `Media.ts` on `develop` adds one nullable text column that this design does not read.
- Tautulli `master` at commit `5bab508` (release `v2.19.1`): `plexpy/webserve.py`, `plexpy/users.py`,
  `plexpy/plextv.py` and `plexpy/activity_processor.py`.

### 2.1 Verified in source

Seerr routes in this section are written as Seerr's own route files declare them, relative to the `/api/v1` base
(`GET /user` is `GET api/v1/user`). Every other section gives the full relative path the client sends.

| Fact | Source |
|---|---|
| `User.plexId` is a nullable integer column with no unique constraint. `userType` is `PLEX=1`, `LOCAL=2`, `JELLYFIN=3`, `EMBY=4`. | `entity/User.ts`, `constants/user.ts` |
| Plex sign-in sets `plexId` to the plex.tv account's `id`. A local user can be linked to a Plex account later, which also sets `plexId`; the linking route refuses an account another user already has, but nothing in the schema prevents duplicates from other paths. | `routes/auth.ts` (Plex login), `routes/user/usersettings.ts` |
| `plexId` and `email` are in `User.filteredFields`. `GET /user` and `GET /user/{id}` return them only when the caller has `MANAGE_USERS` (or `ADMIN`, which implies every permission). Otherwise the property is **absent**, with no error. | `entity/User.ts` (`filter`), `routes/user/index.ts` |
| `GET /user` takes `take`, `skip`, `sort` and `sortDirection`. With no `sort` it orders by `user.id`, ascending by default. The response is `{ pageInfo: { pages, pageSize, results, page }, results: [User] }`. Without `take`, the page size is `max(10, includeIds.length)`. | `routes/user/index.ts` |
| `/user` routes need only an authenticated caller (`isAuthenticated()`). | `routes/index.ts` |
| Permission bits: `ADMIN=2`, `MANAGE_USERS=8`, `MANAGE_REQUESTS=16`, `REQUEST_VIEW=16384`. | `lib/permissions.ts` |
| `DELETE /media/{id}` requires `MANAGE_REQUESTS`. It removes the media row, or, if the row is `BLOCKLISTED`, only resets its service data. It answers **204 when the row does not exist**, and 500 on any other error. | `routes/media.ts` |
| `DELETE /media/{id}/file` also requires `MANAGE_REQUESTS`, and it **deletes the movie or series in Radarr or Sonarr**. Cleanarr must never call it. | `routes/media.ts` |
| The `/media/{id}` delete loads the row and calls `remove`. `Media.seasons` is `eager` with `cascade: true`, so TypeORM loads the season rows and removes them itself, and no subscriber listens to `Season`. Requests are not loaded; they, issues (with their comments) and watchlist entries reference the media with `onDelete: 'CASCADE'`, so the database removes them and no `afterRemove` subscriber runs. `MediaSubscriber` has no remove hook. So the delete sends nothing to Radarr or Sonarr. | `routes/media.ts`, `entity/MediaRequest.ts`, `entity/Season.ts`, `entity/Issue.ts`, `entity/Watchlist.ts`, `subscriber/*.ts` |
| A new request for media whose status is `UNKNOWN` or `DELETED` sets it to `PENDING`. A movie request is refused while the first existing request for that `(tmdbId, movie)` is neither `DECLINED` nor `COMPLETED`. | `entity/MediaRequest.ts` |
| The availability sync job marks media whose files are gone as `DELETED`. Its default schedule is daily at 05:00. | `lib/availabilitySync.ts`, `lib/settings/index.ts` |
| Seerr's own `/media/{id}/watch_data` route reads Tautulli's watch users for a rating key and selects Seerr users `WHERE user.plexId IN (<tautulli user_id values>)`. | `routes/media.ts` |
| Tautulli's `user_id` is the plex.tv account `id`, for the server owner and for every friend and shared user. | `plexpy/plextv.py` (`get_full_users_list`) |
| `get_users` is an API command that needs an admin API key. It returns the users not marked deleted, each with `user_id`, `keep_history`, `is_active` and other fields. The documented example shows `user_id` as a **string**. On a database error it logs and returns `[]`. | `plexpy/webserve.py` (`get_full_users_list`, `@addtoapi("get_users")`), `plexpy/users.py` |
| Tautulli writes no history for a session whose user has `keep_history` off, or whose library has it off. | `plexpy/activity_processor.py` |

### 2.2 Assumed, to be confirmed by a recorded response before the client PR merges

- `GET api/v1/user` is served under `/api/v1`, like the stage 1 routes.
- With `MANAGE_USERS`, every user object carries a `plexId` property, `null` for a user with no Plex link, rather than
  omitting it. The DTO requires the property (§4.3), so a missing one fails the read rather than looking unlinked.
- Media IDs are never reused. TypeORM declares SQLite primary keys as `AUTOINCREMENT`, and Postgres uses a sequence.
  D13 and D14 do not depend on this, because the record is looked up again for every attempt and a retry is never sent.
- Tautulli's `history` rows carry the same `user_id` as `get_users`. The existing aggregators already read it.

### 2.3 What clearing adds over Seerr's own behaviour

Seerr's availability sync already marks deleted media as `DELETED`, and a `DELETED` item can be requested again (§2.1).
So clearing is not needed to make most deleted items requestable. It adds three things:

1. **Immediacy.** The record is gone when the deletion completes, instead of after the next daily sync.
2. **Unblocked movie requests.** A movie whose first request is still `PENDING`, `APPROVED` or `FAILED` (for example,
   one imported by hand, so that its request never completed) cannot be requested again until that request is removed.
3. **A clean request history.** The old requests and requester no longer show in Seerr.

It also costs something. The cascade deletes the item's Seerr issues, issue comments, season rows and **users'
watchlist entries** for that title. §14 puts this in the README, and the setting's help text says so (§10).

## 3. Current state

- `ISeerrClient` (`src/Cleanarr.Seerr/ISeerrClient.cs`) is read only: `GetStatusAsync` and `GetRequestHistoryAsync`.
  `SeerrServerStatus.CanViewAllRequests` reports the `auth/me` permission check. The request DTO binds the requester's
  `id` and `displayName` only (AGENTS.md, Integration rules), and binds the joined media's `id`, `mediaType`,
  `tmdbId` and `tvdbId` (`Dtos/SeerrRequestPage.cs`).
- `ITautulliClient` reads movie and episode history. Both history records bind `user_id` as `UserId`
  (`TautulliHistory.cs`, `TautulliEpisodeHistory.cs`), and the aggregators use it only to count distinct viewers. The
  movie record's comment says the ID "is not personally identifying on its own". Stage 2 makes it a join key, so that
  comment changes (§8).
- Scoring: `ScoreAggregator.Aggregate` (`Scoring/ScoreAggregator.cs`) turns any `ScoringDataUnavailableException` into
  `InsufficientData`, and `ScoreBreakdown.TotalScore` is the sum of weighted contributions. An unknown rule ID in the
  enabled weights throws. Series rules follow the same pattern in `SeriesEvaluator.cs`.
- Policies: movie rule weights are rows with `IsEnabled` (`ScoringPolicyRepository.cs:59-67`), read back with no
  normalisation (`:130-138`). `SeriesPolicy.Validate` requires exactly one setting per ID in `SeriesRuleIds.All`
  (`SeriesPolicy.cs:92-100`), and only season rules are normalised at load (`TvPolicyRepository.cs:155-176`). Adding a
  series rule ID without normalisation would make every stored TV policy fail validation.
- Snapshots persist the latest requester's Seerr user ID, never a name (design 03 D10, `EntitySafetyTests`).
- Deletion: `DeletionAuditor.ExecuteAsync` writes `Pending`, sends the DELETE, then calls `TryCompleteAsync`, which
  swallows a failed outcome write (`DeletionAuditor.cs:629-800`). Design 08 PR 4 (merged as #40)
  adds `ExecuteAutomatedAsync`, which returns an `AutomatedAttemptResult`.

## 4. A: user matching

### 4.1 Requesters of an item

For each item, the requesters are the **distinct Seerr user IDs** on its counted requests. Counted means what request
protection counts: every request except a declined one, including 4K and automatic requests. TV requests for any season
count for the whole series, as in stage 1. A request whose requester has no ID is an unmatched requester with no ID. Per
requester, the gatherer keeps the earliest and latest `createdAt` of that requester's counted requests on the item.

The stage 1 history read is reused. While the requester rule is on, the run reads the **full** history
(`since = null`), as it already does whenever Seerr is configured (design 03 O9), and matching considers every counted
request, not only those inside the request window.

### 4.2 Matching one requester

| Case | Result |
|---|---|
| The Seerr user list does not contain the requester's ID | Unmatched (`SeerrUserMissing`) |
| The Seerr user's `plexId` is null | Unmatched (`NoPlexAccount`). Local, Jellyfin and Emby users land here. |
| Another Seerr user has the same `plexId` | Unmatched (`AmbiguousPlexAccount`), for every user sharing it |
| No Tautulli user has that `user_id` (Tautulli lists only users not marked deleted) | Unmatched (`NotInTautulli`) |
| The Tautulli user has `keep_history` off | Unmatched (`HistoryNotKept`) |
| Otherwise | Matched to that Plex account ID |

`userType` is bound but not used to decide. A local user linked to a Plex account has a `plexId` and is matched, as
Seerr's own watch-data route would match it.

The reasons are internal enum values. They are counted per run for the debug log (§6.4) and never persisted per item.

### 4.3 DTOs

- `SeerrUserDto` binds `id` (required), `userType` (required) and `plexId` (required property, nullable value) and
  nothing else: no `email`, `displayName`, `username`, `plexUsername` or avatar. This is a deliberate exception to the
  AGENTS.md rule that Seerr DTOs bind only `id` and `displayName`, and AGENTS.md is updated to say so.
- `TautulliUser` binds `user_id` (required, number or numeric string), `keep_history` (required, 0 or 1) and nothing
  else. Tautulli's username, friendly name, email and avatar are never bound.

### 4.4 Reading the user lists

`ISeerrClient.GetUsersAsync`:

1. `GET api/v1/auth/me`. Fail unless the permissions include `ADMIN` or `MANAGE_USERS`.
2. Page `GET api/v1/user?take={PageSize}&skip={n}&sortDirection=asc`, which orders by `user.id`, and apply the stage 1
   completeness checks: `pageInfo.results` stays the same on every page, no page is short before the last, IDs strictly
   increase, no ID repeats, and the total is at most `Seerr:MaxUsers` (default 10,000). Any failure throws
   `InvalidDataException`, and the list counts as unavailable.
3. Return `SeerrUser(int Id, SeerrUserKind Kind, long? PlexAccountId)`. `ToString` prints nothing but the count.

`ITautulliClient.GetUsersAsync` sends `cmd=get_users`, skips Tautulli's built-in "Local" user (`user_id` 0, which
`plexpy/__init__.py` inserts for unauthenticated sessions and `get_users` returns), rejects an empty list or one
holding only that user, any row whose `user_id` is negative or not an integer or whose `keep_history` is not 0 or 1,
and duplicate `user_id` values, and returns `TautulliUser(long PlexAccountId, bool KeepsHistory)`.

Both reads run at most once per ranking run, and only while that library's requester rule is enabled.

### 4.5 Watches per account

The existing history reads already return each row's `user_id`. While the rule is on, the movie and TV aggregators also
build, for each item whose watch data is available, the set of Plex account IDs with at least one play in the lookback
window. This uses the same correlation, the same lookback and the same unresolved-history handling as the watch
aggregate, so an item whose watch data is unavailable (`null`) has no set either. The set stays in memory and is
dropped when the run's gathering ends.

### 4.6 The summary

For each item, the gatherer turns 4.1 to 4.5 into a `RequesterWatchSummary` (in `Cleanarr.Domain.Requests`) with
counts only: `Requesters`, `NotWatched`, `Watched`, `TooRecent`, `RequestBeforeLookback` and `Unmatched`, which sum
to `Requesters`. It carries no user ID. The summary sits on the scoring input (`MovieScoringInput.RequesterWatch`,
`SeriesScoringInput.RequesterWatch`). Null means unavailable, which is never the same as zero requesters. It is not
persisted (§8).

Each requester falls into exactly one bucket, checked in this order: `Unmatched` (4.2), `Watched` (a play in the
window), `TooRecent` (latest counted request newer than the minimum request age), `RequestBeforeLookback` (earliest
counted request before the window start), otherwise `NotWatched`.

## 5. A: the scoring rules

### 5.1 Value

```
requesters == 0  ->  0, "Not requested in Seerr."
otherwise        ->  NotWatched / Requesters
```

Every other bucket counts in the denominator only, so it lowers the value and never raises it (D2). The value is in
`[0, 1]` like every other rule's, and the aggregator applies the policy weight.

Because `TotalScore` is a sum, the rule only adds pressure. A never-requested item gets 0, the same as an item that
every requester watched. That is intended. The signal is about requests: something a user asked for and never played is
more disposable than its other scores alone suggest. It says nothing about media that nobody requested.

### 5.2 Unavailable data

The rule throws `ScoringDataUnavailableException`, so the item is `InsufficientData`, when:

- `RequesterWatch` is null. That covers Seerr history unavailable, the Seerr or Tautulli user list unavailable for an
  item that has at least one counted request, and watch data unavailable for the item; or
- the summary's counts do not add up.

An item with zero counted requests needs neither user list. It scores 0 even when a user list failed.

### 5.3 Explanations

The explanation is one of a fixed set of texts in `RequesterWatchText` (`Cleanarr.Domain.Requests`), chosen by the
first case that applies. It contains no counts, dates, IDs or names (D9, O1):

| Case | Text |
|---|---|
| No requesters | "Not requested in Seerr." |
| `NotWatched == Requesters` | "No requester has played this in the lookback window." |
| `NotWatched > 0` | "Some requesters have not played this in the lookback window." |
| Any `Unmatched` | "A requester could not be matched to a Tautulli user, so is treated as having watched for scoring." |
| Any `RequestBeforeLookback` | "A request predates the lookback window, so is treated as having watched for scoring." |
| Any `TooRecent` | "A request is too recent to count." |
| Otherwise | "Every requester has played this in the lookback window." |

When `NotWatched > 0` and another bucket is also non-empty, the second text that applies is appended, so an
unmatched requester is always stated (AGENTS.md: "an explicit finding or failure"). The texts are unit tested, as
`SeerrRequestDescription` is.

### 5.4 Rule IDs and display names

| Library | ID | Display name |
|---|---|---|
| Movies | `requester-unwatched` (`ScoringRuleIds.RequesterUnwatched`) | "Requester has not watched" |
| TV (whole series) | `tv-requester-unwatched` (`SeriesRuleIds.RequesterUnwatched`) | "Requester has not watched" |

`SeriesRuleIds.All` gains the ID last. No code depends on the position (X8).

### 5.5 Deletion and automation

Scoring is not re-run at deletion, so neither revalidator changes for A. Automation acts on the preview, which already
reflects the scores. No requester rule is evaluated at deletion time, and nothing about requester watches is in an
audit row.

## 6. A: gathering, failures and severity

### 6.1 Movies (`RankingInputGatherer`)

While the movie policy's requester rule is enabled:

1. Read the full Seerr history, as today when Seerr is configured. If Seerr is not configured, the history is
   unavailable and every movie's `RequesterWatch` is null.
2. Read the Seerr user list and the Tautulli user list, each in its own failure boundary.
3. Build the per-movie account sets with the watch aggregate (§4.5).
4. Build each movie's summary. Leave it null when the history is unavailable, when the item has a counted request and
   either user list failed, or when its watch data is null.

With the rule disabled, no user list is read and every summary is null. The rule is not evaluated, so null is harmless.

### 6.2 TV (`TvRankingInputGatherer`)

The same, keyed by Sonarr series, with requests matched to series exactly as stage 1's `MediaRequestIndex.ForSeries`
does. A series whose request match is a conflict or unverifiable (stage 1's `requests-identity-conflict` and
unverifiable cases) has a null summary.

### 6.3 Source failures (X3)

| Failure | Source | Text (fixed) | Severity |
|---|---|---|---|
| Seerr history read fails | `Seerr` (existing) | existing text | `Blocking` while the request rule **or** the requester rule is on; otherwise `Informational` |
| Seerr user list read fails, including a missing permission | `SeerrUsers` (new) | "Seerr user list unavailable." or "Seerr API key cannot read users' Plex accounts; it needs the Admin or Manage Users permission." | `Blocking` (only read while the rule is on) |
| Tautulli user list read fails | `TautulliUsers` (new) | "Tautulli user list unavailable." | `Blocking` (only read while the rule is on) |

Each run records each failure at most once. The texts are constants. An exception message is never persisted. The two
new sources each use one constant for the failure source and, where one exists, the timestamp key (X8). They are
separate from `Seerr` and `Tautulli` because the existing `FailureAffects` cases in `TvRanking.razor` match on
`SeerrAsOfUtc` and `WatchAsOfUtc`, which a user-list failure leaves set. PR 2 adds a case for each new source: the
affected series are those whose stored insufficient-data reasons name the requester rule's ID. That reason text is the
aggregator's existing per-rule reason, built from the rule's fixed unavailable message, so nothing new is persisted
for it (§8).

### 6.4 Logging and telemetry

The run logs at debug level only counts: requesters, matched, and unmatched by reason. No log, metric or trace carries
a Seerr user ID, Plex account ID, Tautulli user ID, title, or an item's watch state.

## 7. A: policy fields and load-time normalisation

### 7.1 Fields

| Policy | Field | Default | Range |
|---|---|---|---|
| Movie (`ScoringPolicyContext`, `ScoringPolicyEntity`) | `RequesterWatchMinimumRequestAge` | 30 days | 0 to 3650 days |
| TV (`SeriesPolicy`, `TvPolicySettings`, `TvPolicyEntity`) | `RequesterWatchMinimumRequestAge` | 30 days | 0 to 3650 days |

The migration `AddRequesterWatchSignal` adds both columns, fills existing rows with 30 days, and changes no rule rows.

### 7.2 Normalisation (X7)

- **Movies.** `ScoringPolicyRepository.ToDefinition` appends, for each known ID in a new
  `ScoringRuleIds.All` with no stored row, a disabled setting with weight 1. Unknown stored IDs are kept. Today
  `ScoreAggregator` refuses an unknown ID only among enabled weights, and the movie settings validation does not check
  IDs, so PR 2 adds a load-time check: a definition with any unknown rule ID, enabled or not, fails, as
  `SeriesPolicy.Validate` does for TV. Nothing is written back. The default entity
  for a new database includes `requester-unwatched`, disabled.
- **TV.** `TvPolicyRepository.ToSettings` normalises series rule rows exactly as `SeasonRuleSettings` already
  normalises season rows: stored rows in stored order, unknown IDs kept so that `SeriesPolicy.Validate` fails, then each
  missing known ID appended disabled with weight 1 and its default display name. `SeriesPolicy.Validate` keeps its
  "each supported rule once" check, which a normalised stored policy now passes.
- A test loads a policy row stored before this change and checks that it validates, has the new rule disabled, and
  produces the same scores as before.

## 8. Privacy: what is persisted

### 8.1 What changes

Snapshots already store the latest requester's opaque Seerr user ID (design 03 D10). With the rule enabled, a snapshot
also stores the `requester-unwatched` contribution. For an item with one requester, the stored value (0 or 1) beside the
stored requester ID says whether that Seerr user played the item in the window. That is per-user activity data, which
`RankingSnapshotEntity` says snapshots do not carry. Design 03 §15 said stage 2 would reopen the point.

### 8.2 Options (owner decision O1)

- **(a) Recommended.** Persist the value and weight like every contribution, with a fixed explanation (§5.3), and
  persist nothing else new. The scoring record stays complete and the UI can explain the total. The data stays on the
  host, behind the single admin login, and the admin can already see the same thing in Tautulli. Requires an owner
  decision, an AGENTS.md change to the persistence statement, and a change to the `RankingSnapshotEntity` comment.
- (b) Do not persist the contribution, and rebuild it in memory for display only. This breaks "record every weighted
  contribution" and leaves snapshot totals that cannot be explained after a restart.
- (c) Stop persisting the requester's Seerr user ID while the rule is on. This reverses design 03 D10 and breaks the
  requester display after a restart.

### 8.3 Rules either way

| Data | Persisted | Logged or in telemetry | Shown |
|---|---|---|---|
| Seerr user list (ID, kind, Plex account ID) | Never | Never, counts only | Never |
| Tautulli user list (account ID, keep-history flag) | Never | Never, counts only | Never |
| Which account played which item | Never | Never | Never |
| `RequesterWatchSummary` counts | Never | Never | Never. The explanation uses fixed texts |
| Contribution value, weight, fixed explanation | Yes, under O1 (a) | No | Ranking details score breakdown |
| Findings, refusal reasons, `/deletions`, failure text | No requester-watch content at all | | |

`EntitySafetyTests` keeps "exactly one Seerr user ID property per snapshot entity" and adds a check that no entity has
a property named like a Plex account or Tautulli user ID (`PlexAccountId`, `TautulliUserId`, `PlexId`, `UserId` on a
snapshot entity). The `TautulliHistoryRecord.UserId` comment changes to say the value is user activity data, used to
count viewers and, in memory, to match requesters.

## 9. B: clearing the Seerr media record

### 9.1 Triggers

The clear runs when **all** hold:

1. The attempt is a `Movie` or `Series` attempt, from any trigger: single row, bulk or automated. A `Season` attempt
   never clears.
2. The library policy version that revalidation loaded has `ClearSeerrRecordAfterDeletion` on. The flag is read from
   the same policy object revalidation used, so it is pinned to `RevalidationPolicyVersion`.
3. Seerr is configured.
4. The DELETE returned success, and the auditor's write of the `Deleted` outcome **succeeded**. `TryCompleteAsync`
   returns whether it did, and a failed write means no clear.

It never runs for a `Refused`, `IdentityChanged`, `Failed`, `Pending` or unknown attempt, and never later. A
`ConfirmedDeleted` review of a pending entry does not trigger a clear (D13).

### 9.2 The step

Inside the target lock, straight after the `Deleted` write, still in `ExecuteLockedAsync` and in the automated
equivalent:

1. **Write-ahead.** Insert the `DeletionAuditFollowUps` row: `AuditEntryId`, `Kind = ClearSeerrMediaRecord`,
   `State = Planned`, `PlannedUtc`. If the insert fails, log the audit ID and exception type and stop. Nothing is sent.
2. **Resolve**, read only, through the `resolveAsync` delegate the management service passes:
   - `GET auth/me`. Without `ADMIN` or `MANAGE_REQUESTS`: `Failed`, `PermissionDenied`.
   - Read the full request history (`since = null`) with the stage 1 client and completeness checks.
   - Match requests to the deleted item exactly as request protection does: TMDb movie ID for a movie; TVDb or TMDb TV
     ID for a series, with stage 1's conflict rules.
   - Then, in order:
     - no matching request: `Skipped`, `NothingToClear`;
     - matching requests on more than one media ID, or a TV identity conflict: `Skipped`, `Ambiguous`;
     - any matching request with `createdAt` at or after the **cut-off**: `Skipped`, `RequestedSinceRanking`. The
       cut-off is the earlier of the snapshots' run start (the earliest snapshot `CalculatedAtUtc` or `EvaluatedUtc`,
       which the management service already holds) and the attempt's `AttemptedUtc`, minus a fixed 10-minute margin
       for clock skew between Seerr and Cleanarr;
     - any matching request with `is4k`, or the media's `status4k` not `UNKNOWN` or `DELETED`: `Skipped`, `Shared4k`;
     - otherwise the plan is that one media ID.
   - A read failure is `Failed` with its category (§9.4). Nothing is sent.
3. **Planned to Sent.** A conditional write records `SeerrMediaId` and `SentUtc`. If it fails, stop. The row stays
   `Planned`, which means not sent.
4. **Send** `DELETE api/v1/media/{id}` once, with `CancellationToken.None`, through the `sendAsync` delegate.
5. **Sent to result** (§9.4). If this write fails, the row stays `Sent`, which means unknown.

Each transition is one conditional `UPDATE ... WHERE State = <expected>`, like the step transitions in design 06. The
row never changes after it reaches a final state. Resolution never reads Radarr or Sonarr and never re-checks the
deletion: it is already recorded.

`RequestedSinceRanking` keeps any request the admin could not have seen. That covers a user who re-requested the item
after the ranking the admin acted on, with request protection off, as well as one who requested it between the Radarr
or Sonarr DELETE and the clear. `createdAt` is Seerr's clock and the cut-off is Cleanarr's, so the margin errs towards
keeping a request: a request up to 10 minutes older than the cut-off is also kept.

### 9.3 Data model

`DeletionAuditFollowUpEntity`, table `DeletionAuditFollowUps`:

| Column | Notes |
|---|---|
| `AuditEntryId` | Primary key part 1, foreign key to the audit entry |
| `Kind` | Primary key part 2. `ClearSeerrMediaRecord` is the only value (stored code 1, never 0) |
| `State` | `Planned`, `Sent`, `Cleared`, `Skipped`, `Failed`, `Unknown` (stored codes, none 0; an unreadable code reads as `Unknown`) |
| `Reason` | For `Skipped`: `NothingToClear`, `Ambiguous`, `RequestedSinceRanking`, `Shared4k`. Otherwise null |
| `FailureCategory` | For `Failed` and `Unknown`: `SeerrClearFailureCategory` (§9.4). Otherwise null |
| `SeerrMediaId` | Set at `Sent`. Seerr's internal row ID, which is not user data |
| `PolicyVersion` | The library policy version that asked for the clear |
| `PlannedUtc`, `SentUtc`, `CompletedUtc` | |

There is no title, requester, request ID, URL or exception text. `IDeletionAuditStore` gains `AddFollowUpAsync`,
`MarkFollowUpSentAsync` and `CompleteFollowUpAsync`, each one conditional write. The `DeletionAuditEntry` read model
gains a nullable `SeerrClear` summary for `/deletions`.

### 9.4 Results and failure categories

| Seerr answer | State | Category |
|---|---|---|
| 204 (Seerr also returns 204 when the row is already gone) | `Cleared` | |
| 403 | `Failed` | `PermissionDenied` |
| Any other 4xx or 5xx | `Failed` | `ServiceUnavailable` (5xx) or `InvalidResponse` (other 4xx, including a 404 from a Seerr with no such route) |
| Any 2xx other than 204 | `Failed` | `InvalidResponse` |
| No answer, timeout, transport failure | `Unknown` | `Timeout` or `ServiceUnavailable` |
| A 3xx, or an answer to a followed redirect | `Unknown` | `InvalidResponse` |

`SeerrClearFailureCategory` is `PermissionDenied`, `ServiceUnavailable`, `Timeout`, `InvalidResponse`,
`NotConfigured`, `Cancelled` (only before the send) and `Unexpected`. A 500 is `Failed` even though Seerr may have
removed some rows. Seerr's handler returns 500 only when its own `remove` threw, and the next request or
availability sync shows the state. `/deletions` shows `Failed` and `Unknown` alike as "check Seerr".

### 9.5 Idempotency

- One audit entry has at most one follow-up row per kind (primary key), so one attempt sends at most one Seerr DELETE.
- There is no retry, automatic or manual (D13). Uniqueness is per audit entry, never per item: if an import list adds
  the item back and it is deleted again, that is a new attempt with its own follow-up row, which looks the record up
  afresh and applies the same skips.
- The write is idempotent on Seerr's side too: a repeated DELETE for a gone row returns 204 and changes nothing. That
  is not relied on.

### 9.6 Locking, cost and timing

The step runs inside `DeletionTargetLocks`, before the lock is released, so the next attempt on the same target starts
after it. Attempts on other targets are unaffected. Its cost is one `auth/me` read plus the full request history,
about 20 GETs for 2,000 requests at the default page size of 100. Delete actions already run one at a time, so a bulk
delete of 30 movies adds about 600 GETs and the time they take. The settings help text says a bulk delete is slower with
clearing on. A read is bounded by `Seerr:Timeout` and the send by the same timeout.

### 9.7 Automated deletions (design 08)

On `feature/automation-execution`, `ExecuteAutomatedAsync` runs the automated attempt inside the same lock and returns
`AutomatedAttemptResult`. The follow-up step runs there on the same terms, after the `Deleted` write and before the
result is returned. The step's result is not part of `AutomatedAttemptResult`'s stop inputs: a skipped, failed or
unknown clear is not `DeleteFailed`, not `AuditUnavailable`, latches nothing, and does not count as a refusal. The
post-deletion free-space re-measurement happens after the step, which does not change the measurement. If that branch
changes before it merges, B's implementation PR follows the merged code and records any difference here.

**Checked against `main` by PR 3.** The merged code matches the paragraph above, with these differences and choices:

- `ExecuteAutomatedAsync` returns `Deleted` once the DELETE delegate returned, even when the auditor's write of the
  `Deleted` outcome failed and the entry stayed `Pending` (the next lease check finds that entry). The clear follows the
  write, not the returned result: a failed write means no follow-up row and no clear, on both paths.
- The step runs inside `ExecuteLockedAsync`, which both paths share, so it is one implementation. The manual path takes
  it through an `ExecuteAsync` overload, the automated path through an optional parameter; `ExecuteStepsAsync` has no
  slot for it.
- Tokens: resolution gets the pre-gate token, which is the caller's on the manual path and the lease's stop token on
  the automated path. A stop request or a cancelled caller after the DELETE therefore records the clear as `Failed`,
  `Cancelled`, with nothing sent. The write-ahead, the send and every follow-up write get `CancellationToken.None`.
- The runner's settle measurements are counted from when `DeleteAsync` returns, which is after the step, so a clear
  delays the first settle reading by its Seerr reads and send. It does not change what is measured.
- The step never throws: every delegate and store write is caught, so it cannot turn into the automated path's
  `catch (Exception)` (a `Failed` result with `DeleteRequestSent`, which would stop and latch the run) or into a failed
  manual deletion.
- The flag, the run start and, for a series, the catalog of series identities are recorded on `DeletionAuditContext`
  by the two revalidators, next to `RevalidationPolicyVersion`, so the step reads exactly what revalidation loaded. The
  movie run start is the snapshot's `CalculatedAtUtc` (every snapshot of a run carries the run's pinned instant); the TV
  run start is the earlier of the run's `StartedUtc` and the snapshot's `EvaluatedUtc`. A missing run start fails the
  clear (`Unexpected`) before any read, never a fall-back to `AttemptedUtc` alone.

**Interpretations made by PR 3.**

- Matching takes every request in the history that names the item, whatever its state. Declined requests take part in
  the `Ambiguous`, `RequestedSinceRanking` and `Shared4k` checks too, because Seerr's delete removes every request on
  the record. A record whose only requests are declined is therefore cleared, unless a check skips it. Owner decision
  O11, 2026-12-06: this is intended, rather than deciding `NothingToClear` from counted requests only.
- For a series, `Ambiguous` is checked with `NothingToClear`: a series that owns no request is still `Ambiguous`, not
  `NothingToClear`, when a conflicting request names it, or when it has no TMDb TV ID and some TV request has no TVDb
  ID. Such a request could belong to the series, so nothing is sent and the skip says why.
- A request without a media ID, or whose media has no readable `status4k`, never yields a plan: the first is
  `Ambiguous`, the second `Shared4k`.
- A series is matched with stage 1's rules against the catalog revalidation saw, over the full history and with no
  window: a conflict or an unverifiable request of any age is `Ambiguous`. This is the same test as
  `RequestersUnverifiable` in the requester watch signal.
- Permission comes from `SeerrServerStatus.CanManageRequests`, which the status read fills from `auth/me` (one extra
  GET of the public `status` route). A read failure maps 401 and 403 to `PermissionDenied`, a timeout to `Timeout`, an
  unreadable answer to `InvalidResponse`, and any other status or transport failure to `ServiceUnavailable`. The send
  maps exactly as §9.4; a send that throws before anything leaves the process (an unconfigured client) is `Failed`,
  `NotConfigured`.
- With the flag on and Seerr not configured, §9.1 condition 3 fails, so no row is written. `NotConfigured` is recorded
  only when a configured client throws `SeerrNotConfiguredException` anyway.
- An unreadable stored state reads as `Unknown`, and so does a `Skipped` row whose reason cannot be read. An unreadable
  failure category reads as `Unexpected`, because `SeerrClearFailureCategory` has no `Unknown` member.

### 9.8 Interactions

- **Request protection** reads Seerr history live at deletion. A cleared record removes the item's requests. That item
  is already deleted, so no later decision reads them.
- **The requester display** for the deleted item's old snapshot still shows the stored Seerr user ID, and the name until
  restart. It is history, not current Seerr state.
- **D17 exclusions and anti-churn** read the audit outcome, which the follow-up never changes.
- **`/status`** shows whether the key has `MANAGE_REQUESTS` when either library's clear flag is on (§10).

## 10. UI

- **Settings, movie and TV tabs:**
  - The requester rule appears in the rule list with its weight and switch.
  - Next to it, a "Minimum request age (days)" field.
  - While the rule is on and Seerr is not configured, the tab warns that every item with a request will have
    insufficient data.
  - A switch "Clear the Seerr record after a confirmed deletion", off by default. Its help text states the cascade
    (§2.3), that seasons never clear, and that bulk deletes are slower. It warns when Seerr is not configured.
- **Delete confirmations (movie and series, single and bulk):** one more line while the flag is on: "The item's Seerr
  record will also be cleared." `SeasonDeleteDialog` is unchanged.
- **`/deletions`:** a "Seerr record" line for each entry that has a follow-up row. It reads "Cleared", "Nothing to
  clear", "Skipped: <reason text>", "Not sent", "Failed: check Seerr (<category>)" or "Unknown: check Seerr". It never
  appears in the Needs review section, and there is no retry button.
- **`/status`:** the Seerr card adds "Can read users' Plex accounts" while a requester rule is on, and "Can manage
  requests" while a clear flag is on. It shows no other users' data.
- **Ranking details:** the requester rule shows in the score breakdown with its fixed explanation. The existing
  requester block is unchanged.

## 11. Configuration

| Key | Default | Notes |
|---|---|---|
| `Seerr:MaxUsers` | `10000` | Safety cap on the user list. More is a failure, never a silent cap. |

The rule weights, the minimum request age and the clear flag are versioned policy fields edited in the UI, not
configuration.

## 12. Tests

### 12.1 Integrations (simulated HTTP)

- `SeerrClientTests`:
  - The user read needs `ADMIN` or `MANAGE_USERS` and fails with only `MANAGE_REQUESTS` or `REQUEST_VIEW`.
  - A user object with no `plexId` property fails the read.
  - The completeness checks: a total change while paging, a short page, IDs out of order, a duplicate, and more users
    than `MaxUsers`.
  - The DTO binds no email or name, checked by reflection.
  - `DeleteMediaRecordAsync`:
    - sends exactly one `DELETE api/v1/media/{id}` with no path suffix;
    - 204 is success;
    - 403, 500, 404 and 200 map as in §9.4;
    - a timeout carries an inner `TimeoutException`;
    - a 3xx throws `InvalidDataException`;
    - it never retries, even after a 429.
- `TautulliClientTests`: `get_users` with numeric and string `user_id`, an empty list rejected, duplicate IDs rejected,
  bad `keep_history` rejected, and no name or email bound.
- `RedirectTests` gains the Seerr DELETE and both user reads.
- A source scan, like `SeasonWrites_AreReachableOnlyThroughTheSeasonService`, checks that only the client, the E2E fake
  and the clearing delegate reference `DeleteMediaRecordAsync`, and that no source string contains `media/{0}/file` or
  `/file"`.

### 12.2 Domain

- Each bucket of §4.6 and its precedence.
- The value formula, including `Requesters == 0` and all-unmatched (value 0).
- Each explanation in §5.3, and the appended second text.
- `RequesterWatch` null throws, so the item is `InsufficientData`.
- An item with zero requests scores 0 with no user lists.
- Determinism for identical inputs.

### 12.3 Application

- The matcher: every row of §4.2, including two Seerr users sharing a `plexId` and a linked local user.
- Gathering:
  - no user-list reads with the rule off;
  - a Seerr user-list failure gives `Blocking` with fixed text, leaves requested items null and scores unrequested items;
  - the same for a Tautulli user-list failure;
  - unresolved movie history leaves the summary null.
- Severity: a Seerr history failure is `Blocking` with only the requester rule on.
- Privacy: run with synthetic names and IDs, then scan findings, explanations, source failures, logs and metrics for any
  Seerr user ID, Plex account ID or name.
- The follow-up step in `DeletionAuditor`:
  - each trigger condition of §9.1, including a failed `Deleted` write (no row, no send) and a season attempt (no row);
  - each skip reason, including `RequestedSinceRanking` at exactly the cut-off and inside the margin;
  - write-ahead failure (no send);
  - Planned-to-Sent failure (no send, row `Planned`);
  - result-write failure (row `Sent`);
  - each answer in §9.4;
  - cancellation after the send does not stop the result write;
  - the audit entry's outcome and `DeleteRequestSent` are unchanged in every case;
  - the X4 unresolved set and `HasDeletedIdentityAsync` are unchanged.
- Automated path: a failed or unknown clear does not stop, latch or count against the run.

### 12.4 Persistence

- The migrations upgrade a database with existing policies and audit rows.
- Both normalisation paths (§7.2).
- The follow-up store's conditional transitions refuse every out-of-order write.
- An unreadable stored code reads as `Unknown`.
- `EntitySafetyTests` additions (§8.3).

### 12.5 Browser (E2E host fakes only)

- `FakeSeerrClient` serves users with configurable `plexId` values and permissions, records media DELETEs, and injects
  faults (fail, time out, 403).
- The Tautulli fake serves `get_users`.
- The settings tabs: the rule, the minimum request age, the clear switch and their warnings.
- A movie and a series deletion with clearing on show "Cleared" on `/deletions`. With the fault set, they show "Unknown:
  check Seerr" and no Needs review entry.
- A season deletion with clearing on sends no Seerr DELETE.
- The confirmation dialogs show the extra line only while the flag is on.

## 13. PR breakdown

Each PR targets `main` and runs `dotnet build Cleanarr.slnx` and `dotnet test Cleanarr.slnx`. PRs that touch Razor also
run `atom UiTestHeadless`. Each updates AGENTS.md, README and ROADMAP item 3 for what it ships.

| PR | Branch | Scope | Depends on |
|---|---|---|---|
| 1 | `feature/seerr-user-matching-sources` | `ISeerrClient.GetUsersAsync` and `ITautulliClient.GetUsersAsync` with DTOs, checks and tests (§4.3, §4.4, §12.1 reads), both E2E fakes, `Seerr:MaxUsers`. Nothing reads them yet. | This design |
| 2 | `feature/requester-watch-signal` | The matcher, account sets, summary, both rules, policy fields, migration, X7 normalisation, gathering, severity, failure texts, `EntitySafetyTests`, the settings controls, the score-breakdown text, `/status` permission line, and docs. The rule can be enabled only from this PR on, so it is never editable before it is computed. | PR 1 |
| 3 | `feature/seerr-clear-foundation` | `DeleteMediaRecordAsync`, the media `status4k` DTO field, `auth/me` `MANAGE_REQUESTS`, the follow-up table and store, the auditor step in both the manual and automated paths, and the policy flag fields and migration, with **no** way to turn the flag on (no UI, and the settings service refuses `true`). Application and persistence tests. | PR 2 (shared Seerr client files) and design 08 PR 4 merged |
| 4 | `feature/seerr-clear-wiring` | The management services pass the resolve and send delegates, the settings switch, the dialog lines, the `/deletions` display, the `/status` line, E2E tests and docs. | PR 3 |

PRs 1-2 (A) and 3-4 (B) can be reviewed apart. PR 3 builds on design 08 PR 4 (now merged) because both change
`DeletionAuditor` and the automated path.

**As shipped in PR 4.** Where the code differs from, or settles, the sections above:

- Both management services build `SeerrClearFollowUp.For(ISeerrClient)` per attempt and pass it on the automated
  path, and on the manual path only when the caller passes `seerrClearConfirmed`. They do not check the flag or Seerr
  themselves; the auditor's §9.1 conditions decide.
- A manual deletion clears only if its confirmation said so. The pages work out once whether the confirmation shows
  the sentence and pass that answer with every deletion it covers, single or bulk; the revalidated policy must also
  ask for the clear. A flag turned on in another tab while a confirmation without the sentence is open clears
  nothing, which settles the race between §10's confirmation and §9.1's execution-time policy read.
- The delete confirmations add their sentence while the flag is on **and Seerr is configured**, because with Seerr
  unconfigured nothing is cleared (§9.1 condition 3). A policy that cannot be read when the dialog opens adds the
  sentence rather than leaving it out. The settings switch warns when Seerr is not configured, as §10 says.
- `/status` shows "Can manage requests" as a second line under the Seerr card, so it can show with the requester
  rule's line. A library whose policy cannot be read counts as having both on.
- `/deletions` shows a row left `Planned` as "Not sent" and one left `Sent` as "Unknown: check Seerr", and gives
  each skip reason and failure category a fixed text (`SeerrClearDisplay`).
- O11 (owner decision, 2026-12-06): a record whose only requests are declined is still cleared, and declined requests
  take part in matching and count towards the `RequestedSinceRanking`, `Ambiguous` and `Shared4k` checks. PR 3
  implemented it (§9.7); PR 4 documents it in the README.

## 14. Documentation updates

- **README:**
  - Ranking behaviour and TV ranking: the requester rule, off by default, the minimum request age, what counts as
    watched, unmatched requesters, and `InsufficientData` when the user lists are unavailable.
  - Configure: `Seerr:MaxUsers`, and that the rule needs a Seerr key with `MANAGE_USERS` and a Tautulli admin key.
  - Deletion: the clear flag, its triggers, that seasons never clear, the cascade cost (§2.3), no retry, and "check
    Seerr" on `/deletions`.
  - Remove "a Seerr requester watch signal, and clearing Seerr records after a deletion remain unimplemented" as each
    lands.
- **AGENTS.md:**
  - Seerr is no longer read only, and `DeleteMediaRecordAsync` is the only write.
  - The DTO exception for `plexId` and `userType`.
  - The persistence statement under O1.
  - Per-user data stays in memory for one run.
  - The follow-up model and that it never changes the outcome, X4 or automation.
  - The severity rule for the requester rule.
  - The reachability test.
  - The X7 normalisation of movie and series rules.
- **ROADMAP item 3:** "planned (design 09)" until PR 2 and PR 4 land, then removed, keeping "season-level request data
  could later feed Season protections".
- **Design 03 §15:** a pointer to this design.

## 15. Risks

| Risk | Mitigation |
|---|---|
| A key without `MANAGE_USERS` hides `plexId`, so every requester looks unlinked | `auth/me` check, and a required `plexId` property. The read fails rather than scoring |
| Two Seerr users share a Plex account | Both unmatched (`AmbiguousPlexAccount`) |
| Tautulli does not keep a user's history | `keep_history` check makes the user unmatched |
| Tautulli's library-level `keep_history` is off | Not detectable per user. The existing watch rules have the same gap. README notes it |
| Plays on another server or before Tautulli was installed | Out of reach, as for every watch rule. The lookback-window check and minimum age limit the effect |
| Stored contribution reveals one user's watch state | O1, fixed texts, no counts, AGENTS.md statement |
| A clear deletes a fresh request | `RequestedSinceRanking` check inside the lock. No retry |
| A clear deletes 4K data the admin keeps elsewhere | `Shared4k` skip |
| A clear removes issues and watchlist entries | Opt-in, help text, README |
| Cleanarr calls Seerr's file-deleting route by mistake | Client builds only `api/v1/media/{id}`. Source scan for `/file`. Reachability test |
| An unknown clear blocks cleanup | It never enters X4 or automation's stop rules |
| Bulk deletes get slower with clearing on | Documented. Delete actions already run one at a time |

## 16. Open decisions for the owner

Unless the owner comments otherwise, each recommendation is treated as decided.

| # | Question | Recommendation |
|---|---|---|
| O1 | Persist the requester rule's contribution value, which with the stored Seerr user ID reveals whether one user watched? (§8.2) | (a): persist it like every contribution, with fixed explanation texts and nothing else new |
| O2 | Does an unmatched requester count as watched (denominator only), or make the item `InsufficientData`? | Denominator only. Otherwise every item requested by a local or Jellyfin user would drop out of cleanup entirely |
| O3 | What counts as watched? | Any play in the lookback window. A request older than the window, or newer than the minimum age (default 30 days), adds no pressure |
| O4 | A requester rule for season candidates? | No. Revisit with season-level request protection |
| O5 | Do season deletions clear Seerr? | Never. The record covers the whole series |
| O6 | Is clearing worth its cost (immediacy and unblocked movie requests, against lost issues and watchlist entries, §2.3)? | Build it, opt-in and off by default, with the cost in the help text |
| O7 | Offer a manual "retry clear"? | Not in v1. A retry that looks the item up again could wipe a new request, and Seerr's own sync covers the common case |
| O8 | A configuration master switch for clearing, as automation has? | No. A versioned policy flag is enough: clearing removes Seerr bookkeeping, not media |
| O9 | Clear on automated deletions? | Yes, on the same flag, with no effect on the run |
| O10 | Find the record from request history (records with requests only) or the full `GET /media` list? | Request history. Only records with requests block a new request, and it reuses the checked client |
| O11 | Clear a record whose only requests were declined? Do declined requests take part in matching? | Decided by the owner on 2026-12-06: yes. Declined requests take part in matching and count towards the `Ambiguous`, `RequestedSinceRanking` and `Shared4k` checks, because Seerr's delete removes them too |
