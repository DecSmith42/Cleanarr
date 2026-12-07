# Design: Automated cleanup execution

Status: shipped. PRs 1 to 4 are implemented; PR 5 (notifications) shipped as design 10,
[`10-automation-notifications.md`](10-automation-notifications.md). Each PR in section 17 lists where the
code differs from this design. This is the implementation design for [`ROADMAP.md`](../../ROADMAP.md) item 8,
"Automated cleanup execution". It is the last and highest-risk roadmap item: it lets Cleanarr send Radarr and Sonarr
DELETE requests without an admin confirming each one.

All line references are to the `chore/add-roadmap` branch at commit `1350c4c`.

The rollout is staged. The first release that ships any of this is **dry-run only**: it records what automation would
delete and sends nothing. Real deletion comes in a later PR, behind a separate policy mode and a configuration master
switch.

## Contents

1. [Summary of decisions](#1-summary-of-decisions)
2. [Goal and scope](#2-goal-and-scope)
3. [Preconditions on earlier roadmap items](#3-preconditions-on-earlier-roadmap-items)
4. [Current state](#4-current-state)
5. [Safety invariants](#5-safety-invariants)
6. [Data model](#6-data-model)
7. [Replacing the session gate for automated attempts](#7-replacing-the-session-gate-for-automated-attempts)
8. [Run algorithm](#8-run-algorithm)
9. [Scheduling, the ranking semaphore, and cool-down](#9-scheduling-the-ranking-semaphore-and-cool-down)
10. [Kill switch and stopping mid-run](#10-kill-switch-and-stopping-mid-run)
11. [Idempotency, pending rows, and admin review](#11-idempotency-pending-rows-and-admin-review)
12. [Storage measurement](#12-storage-measurement)
13. [Configuration versus UI-managed policy](#13-configuration-versus-ui-managed-policy)
14. [UI](#14-ui)
15. [Visibility, logging, and telemetry](#15-visibility-logging-and-telemetry)
16. [Tests](#16-tests)
17. [PR breakdown](#17-pr-breakdown)
18. [Documentation updates](#18-documentation-updates)
19. [Risks](#19-risks)
20. [Open decisions for the owner](#20-open-decisions-for-the-owner)
21. [Out of scope and interactions](#21-out-of-scope-and-interactions)

## 1. Summary of decisions

| # | Decision | Why |
|---|---|---|
| D1 | Automation acts only on the **current preview recommendation set** for a library, in its order, and only on a prefix of it. It has no candidate-selection logic of its own. | What automation may delete is always a prefix of what the ranking page already shows as recommended. Every withholding rule in `StorageRecommendationWorkflow` and `TvStorageRecommendationWorkflow` applies unchanged. |
| D2 | Each library has its own **immutable, versioned automation policy**, in separate tables `MovieAutomationPolicies` and `TvAutomationPolicies`. Every save inserts a new version. The default is `Mode = Off`. | This matches `ScoringPolicies` and `TvPolicies`. AGENTS.md forbids reusing a movie policy for TV. |
| D3 | `Mode` is `Off`, `DryRun` or `Execute`. Until the execution PR (PR 4), validation rejects `Execute`, so it cannot be saved. | This is the staged rollout. An admin can never save a mode that the code does not yet enforce. |
| D4 | Real deletion needs **both** the library policy in `Execute` mode **and** the configuration master switch `Automation:AllowExecution = true`. The switch defaults to `false` and is read once at startup and pinned. Dry-run does not need it. | Someone who takes over the admin session cannot turn on unattended deletion from the UI alone. They would also need write access to the host configuration and a restart. |
| D5 | Each automated attempt goes through `DeletionAuditor`. In the slot where the manual path calls `IDeletionSessionGate`, it calls an **`AutomationRunLease`**. Only the automation runner can construct a lease (internal constructor). The public `DeleteMovieAsync` / `DeleteSeriesAsync` reject the new `DeletionTrigger.Automated`. `IDeletionSessionGate` keeps no default implementation, and the lease never implements it. | The manual path is untouched. A UI component cannot claim to be automation, and automation cannot claim to be an admin session. |
| D6 | One revalidation implementation per library is extracted from the management services. Manual deletion, automated deletion and dry-run all call the same code, and design 06's season service calls the same series revalidator for every series-level check (X1). The extraction is PR 1, a pure move that lands early, before designs 03 PR 3 and 04 PR 3, which then edit the extracted revalidator. | The roadmap requires "the same revalidation as manual deletion". Sharing the code makes that true by construction, and there is no second implementation of series-level revalidation. |
| D7 | Every run is pinned at start to: its automation policy version, the ranking run ID, the ranking policy version, the master-switch value, and a frozen ordered plan. In execute mode the lease rechecks these **before each item and again in the gate slot**; a dry-run rechecks its pins before each item with its own check (§8.2 step 11.1). Any change stops the run. | A policy save, a kill switch, or a new ranking cannot change what an in-progress run does. It can only stop the run. |
| D8 | Automation runs **inside the ranking scheduler's semaphore**, straight after a *clean* scheduled ranking of the same library: movie ranking, then movie automation, then TV ranking, then TV automation. | No ranking can complete under a running automation. The TV run measures after the movie run, so a shared volume is never counted twice. |
| D9 | A **clean ranking** means: the ranking run started in this scheduler cycle, its status is `Completed`, and it recorded zero **`Blocking`** source failures for that library, `Storage` included (X3). `Informational` failures do not make a ranking unclean. | A partial ranking may hide data that a veto needs. A failure that nothing in the active policy depended on hides nothing, and treating it as blocking would stop automation for no safety gain. |
| D10 | Cool-down and run state are **persisted** in `AutomationRuns`, never held in memory. A run row still `Running` at startup is marked `Interrupted`. An interrupted execution run blocks further execution for that library until an admin acknowledges it. | `RunOnStartup` and restarts must not reset the minimum gap. A crash must not be retried automatically. |
| D11 | An **unresolved attempt** blocks all execution for its library until an admin records a review (X4). That is a *stuck* `Pending` row (§11.1: any `Pending` row not held by a live attempt in this process, whatever its age), any `Incomplete` row (design 06), or a `Failed` row with `DeleteRequestSent = true`, from any trigger and for every media kind, `Season` included. The TV library means `Series` and `Season` rows. Reviews go in an append-only `DeletionAuditReviews` table. The audit row itself is never changed. | The roadmap requires that a pending row block retry and require admin review. A Failed row with the DELETE sent, or a partly deleted season, is just as ambiguous. A manual or season delete that is still in flight is live, not stuck, so it neither stops automation nor raises the banner. |
| D12 | The gate slot is the **last cut-off**. The kill switch, a policy change and host shutdown are observed between items, during revalidation, and in the gate slot. Once the gate slot passes, the pending write and the DELETE run with `CancellationToken.None`, and the DELETE relies on the client's own timeout. | Cancelling the pending write can leave a stuck row for a DELETE that was never sent. Cancelling a sent DELETE makes its outcome unknowable. |
| D13 | Every automated audit entry records `AutomationRunId` and `AutomationPolicyVersion`, alongside the existing `Ranking.PolicyVersion` and `RevalidationPolicyVersion`. | The roadmap requires this. |
| D14 | Hard limits per run: `MaxItemsPerRun`, `MaxBytesPerRun` (counted in *expected* bytes from the ranking), and `TargetFreeBytes`. The target is re-measured after each deletion in execute mode, and projected in dry-run. The plan is a strict prefix of the preview, after only anti-churned identities are removed (D18): the first item that would exceed `MaxBytesPerRun` ends it. | Expected bytes bound the run even when measurement is misleading, for example with a recycle bin. A strict prefix keeps the preview order. The cost is a possible head-of-line stall (§8.5). |
| D15 | `TargetFreeBytes` must be no larger than the library's ranking-policy `FreeSpaceBufferBytes`. This is checked when the policy is saved **and** at run start, because the ranking policy can change later. | The preview set stops at the buffer, so a higher target could never be reached and would only mislead. |
| D16 | With no valid storage measurement, there is **no run**: no execution and no dry-run. "Valid" means present, not future-dated, within the freshness threshold, and free bytes no greater than total bytes, for both libraries. The preview's own measurement must pass the same check and agree with the run's (§8.2 step 8). There is no storage-independent mode. | Missing data is never permission. Today the movie preview checks only age (`StorageRecommendationWorkflow.cs:62`), and the TV check is stricter (`TvRankingServices.cs:133-137`). Automation applies the stricter check to both. |
| D17 | Some stops **latch** the library: the stop reasons `SpaceNotReclaimed`, `DeleteFailed` and `AuditUnavailable`, and, by run status, an execute run that is `Interrupted`, ends `Failed` (an unexpected runner exception), or is left `Running` because a run-store write failed (§8.4). Execution then stays blocked until an admin acknowledges the run. | Without a latch, a wrong volume or a recycle bin would cost one deletion per day for ever. |
| D18 | **Anti-churn:** automation never deletes a stable identity (TMDb movie ID, or TVDb/TMDb TV ID) that already has a `Deleted` audit entry from any trigger. Only manual deletion can remove it again. | Both clients send `addImportExclusion=false` / `addImportListExclusion=false` (`RadarrClient.cs:80`, `SonarrClient.cs:94`), so a list can re-add the item. Automation must not loop. |
| D19 | There are no external notifications (email, webhook, push) in this item. Visibility comes from the `/automation` pages, banners, `/deletions`, logs and metrics. | An outbound channel is a new integration, with secrets, that sends data off the host. It needs its own design. |
| D20 | Automation is **whole-item only**: movies and whole Sonarr series. Season candidates from item 6 are never automated by this design. Unresolved season attempts still block TV automation (D11). | Item 6 is its own high-risk change. Automating it needs a separate opt-in. |
| D21 | **One deletion lock** (X5): `DeletionTargetLocks`, in the `DeletionAuditor` core, keyed by library and series (a season attempt and a whole-series attempt of one series share a key; movies key by movie). It is taken before revalidation and held until the attempt's final audit write, by manual, season and automated attempts. Contention waits up to a bounded timeout and then becomes a distinct **`Busy`** refusal: audited, not a veto, and not counted toward `MaxConsecutiveRefusals`. Dry runs never take it. | Manual deletes do not take the scheduler semaphore, so automation and an admin could otherwise act on one target at once. Design 06 uses the same lock for season attempts (06 D15) and has no lock of its own. |
| D22 | Automation v1 runs **only in single-path storage mode** (`Storage:Path`, `Storage:TvPath`) (X6). When design 07's volume mode is configured, every automation policy except `Off` is refused at save and at run time, with an explicit reason. Per-volume-group automation is a later design. | In volume mode the library has no single measurement, the previews are per volume group, and the policy has no per-volume target. Running against one figure would be wrong; refusing is the fail-closed choice. |

## 2. Goal and scope

### 2.1 Goal

Let the owner opt each library, separately, into scheduled cleanup that frees disk space within hard limits, with the
same safety guarantees as a confirmed manual deletion. Every attempt must be auditable, stoppable and impossible to
duplicate.

### 2.2 In scope

- Versioned automation policies for movies and TV, with Off, DryRun and Execute modes.
- Dry-run runs that record what would be deleted and why, and send nothing.
- Execution runs that send DELETE requests through the existing management services and `DeletionAuditor`.
- Per-run limits, a cool-down, a global kill switch, and latching stops.
- Blocking and admin review for ambiguous attempts (stuck pending, incomplete, failed after send, interrupted runs).
- `/automation` pages, `/deletions` changes, banners, telemetry.
- A configuration master switch for execution.

### 2.3 Out of scope

- Per-season or per-episode automation (item 6).
- Allocation across several volumes (item 7). Automation runs only in single-path storage mode, where the target
  applies to the library's one configured volume, and is refused in volume mode (D22, §12.5).
- External notifications (D19).
- Running more than one Cleanarr instance against one database (§19).
- Any candidate source other than the preview recommendation set, such as "delete everything scoring above X".
- Manual "execute now" from the UI. The existing bulk delete already covers confirmed deletion (O11).

## 3. Preconditions on earlier roadmap items

The roadmap says item 8 is "planned only after the items above are stable". This design keeps that order for the
execution PR, with one exception: **PR 1** (the shared revalidators as a pure move, plus `DeletionTargetLocks` and `ILiveDeletionAttempts`) lands
early, before designs 03 PR 3 and 04 PR 3, which then edit the extracted revalidator rather than the management
services (X1, `README.md` merged sequence step 4). PR 1 adds no automation. PRs 2 and 3 follow items 6 and 7 in the
merged sequence by default (O9), and PR 4 lands last, after the TV bulk-delete reload fix (§4.6) and with X3-X6 in
place.

| Item | Effect on this design | Precondition |
|---|---|---|
| 1. Compose deployment | `Storage:Path` and `Storage:TvPath` must point at the mounted media volume, not `/`. Otherwise re-measurement never shows reclaimed space. The run then stops with `SpaceNotReclaimed` and latches (D17). | Execution needs item 1's storage-path guidance documented. The latch keeps a wrong path safe, but only after one deletion. |
| 2. TLS reverse proxy | None. Automation runs in the background and has no request context. | None. |
| 3. Seerr request history | A Seerr protection rule takes part through the shared revalidator (D6), with no automation-specific code. Seerr unavailable means a veto on every item, and the run stops after the refusal limit (§8.4). A Seerr failure while every Seerr rule is off is `Informational` (X3) and does not make the ranking unclean. | PR 1 lands before 03 PR 3, which adds its live Seerr fetch to the extracted revalidator (X1). Its revalidation tests must also run against the automated path (§16.2). |
| 4. Sonarr import-list protection | Import-list membership is a TV veto through the shared revalidator. Its D4 already refuses unless every covered list tags with `sync` or `add`. Lag between a list fetch and the tag (04 G1) matters more without a human, so while the 04 rule (`ProtectSonarrImportListSeries`) is on, automation also requires the ranking's coverage read and the deletion-time read to agree (§7.5). If item 4 is closed as not feasible, anti-churn (D18) is the only guard against Sonarr re-adding a listed series. | PR 1 lands before 04 PR 3, which adds its live coverage read to the extracted revalidator (X1). Coverage agreement (§7.5) is a precondition of automating TV while the 04 rule is on: PR 3 checks it in dry-run and PR 4 in execute. Note in the README that anti-churn exists. |
| 5. TV critic scoring (historical: closed on 2026-12-05, nothing lands) | It would have changed the TV score and therefore the preview order. A ranking-policy change stops execution until the automation policy is re-approved (D7, O4). | None. |
| 6. Season cleanup ([`06-season-cleanup.md`](06-season-cleanup.md)) | It adds season candidates as a separate, independent preview (06 D9), `DeletionMediaKind.Season`, the `Incomplete` outcome (06 D12, §12.3) and multi-step attempts through `DeletionAuditor.ExecuteStepsAsync` (06 §12.5). Its season service reuses the shared series revalidator (X1). Automation reads only the whole-series preview and refuses any candidate that is not a whole series (D20). Unresolved `Season` attempts block TV automation (D11), and season attempts take `DeletionTargetLocks` under the series key; 06 has no lock of its own (06 D15, D21). | Execution must not ship while season candidates could enter the whole-series preview list; an item 6 integration test pins that before PR 4. Whichever of 06 PR 4 and 08 PR 2 lands second reconciles the audit schema to X4. 06 PR 4 can test `ILiveDeletionAttempts` registration against 08 PR 1, but tests the unresolved-attempt query only once 08 PR 2 has landed (§17, PR 2). |
| 7. Multi-volume storage ([`07-multi-volume-storage.md`](07-multi-volume-storage.md)) | In volume mode the movie preview returns `StorageMeasurementStatus.PerVolume` and the TV preview `IsAvailable = false` with "TV storage recommendations are shown per volume." (07 §7, §8.6), and the single-path measurement providers are not registered (07 §8.10). Automation v1 therefore runs only in single-path mode, and every non-`Off` policy is refused at save and at run time in volume mode (D22, §12.5). | None for ordering. This design owns the volume-mode refusal (07 §3.10). 08 PR 3 adds it, keyed on whether volume-mode configuration is present (`IVolumeModeIndicator`, §6.2), and implements it from `StorageLayout.IsLegacy` when 07 has landed (the merged-sequence order). If 07 has not landed, there is no volume configuration, so the check is a no-op until the 07 PR that introduces volume configuration (07 PR 2, `StorageLayout`) wires it to `StorageLayout.IsLegacy`, with a test that volume configuration makes automation refuse. |

## 4. Current state

### 4.1 Deletion path

- `DeletionAuditor.ExecuteAsync` (`src/Cleanarr.Application/Deletion/DeletionAuditor.cs:34-121`) runs in this order:
  revalidate (49-50), then `IDeletionSessionGate.EnsureActiveAsync` (54-56), then the pending entry with
  `DeleteRequestSent = true` (68-77), then DELETE (106-117), then the outcome (119-120). If the pending write fails, it
  throws `DeletionAuditUnavailableException` (79-104). Stopped attempts are recorded best-effort, and their original
  exception propagates (58-66, 123-146).
- `IDeletionSessionGate` (`src/Cleanarr.Application/Deletion/IDeletionSessionGate.cs:3-16`) deliberately has no default
  implementation. The host registers `CircuitDeletionSessionGate`
  (`src/Cleanarr/Authentication/CleanarrAuthenticationExtensions.cs:81`).
- `CircuitDeletionSessionGate` (`src/Cleanarr/Authentication/CircuitDeletionSessionGate.cs:17-42`) reads the circuit's
  authentication state for each deletion. If that state is missing or cannot be read, it treats the session as ended
  (38-41). In a background DI scope, `RevalidatingServerAuthenticationStateProvider` has no state, so the read should
  throw and the gate should refuse. **Inferred from the code, not run:** any background caller of the manual path is
  therefore refused today. PR 1 adds a test that pins this fail-closed property (§16.5).
- `DeletionAuditor` is scoped (`ApplicationServiceCollectionExtensions.cs:35`). The management services are scoped (36,
  49).
- `DeletionTrigger` has `SingleRow` and `Bulk` (`DeletionAuditEntry.cs:9-17`). `DeletionAuditOutcome` has `Pending`,
  `Deleted`, `Refused`, `IdentityChanged` and `Failed` (19-40). `DeleteRequestSent` (128-132) marks an attempt that may
  have been applied. `DeletionMediaKind` has `Movie` and `Series` (3-7). Design 06 adds `Season` and `Incomplete`. Under X4,
  `DeleteRequestSent` marks a destructive request (a file or record DELETE), so a season attempt whose only sent write
  was an unmonitor step has `DeleteRequestSent = false`.
- `IDeletionAuditStore` (`IDeletionAuditStore.cs:14-29`) is append-only. Its only mutation is `CompleteAsync` on a
  pending row, done as one conditional `UPDATE` (`DeletionAuditRepository.cs:65-96`). `GetRecentAsync` returns the
  latest N rows (98-123). `/deletions` asks for 200 (`DeletionHistory.razor:93`), so an unresolved pending row can
  scroll off the page.
- `DeletionHistory.razor:53-55` labels any trigger other than `Bulk` as "Single row". A new trigger member must update
  this.

### 4.2 Revalidation

- Movies: `RadarrMovieManagementService` (`src/Cleanarr.Application/Radarr/IRadarrMovieManagementService.cs:29-284`)
  loads the latest completed snapshot (72-80), the current policy (82-87), the active rules and unparsable rules
  (89-94), credits only when person or company rules exist (96-97, 214-236), and import-list membership when the policy
  protects lists (99-100, 239-263). It reads the Radarr record last (102-115) and evaluates eligibility, protection,
  unparsable rules and future-dated watch data as vetoes (146-208). It refuses when the movie is not in the latest
  ranking (155-156).
- TV: `SonarrSeriesManagementService` (`src/Cleanarr.Application/Television/ISonarrSeriesManagementService.cs:33-234`)
  requires a stable ID (73-75). It loads the current TV policy and rules (77-88), the latest completed run's snapshot
  (90-97, 126-144), and the Sonarr catalog (99-110). It rebuilds input with metadata (181-200), checks ambiguity
  (209-212), carries the ranked watch data forward (214), and refuses stale or missing watch data (224-227).
- Both services throw `DeletionIdentityChangedException` (`DeletionIdentityChangedException.cs:7`) and
  `DeletionRefusedException` (`DeletionRefusedException.cs:7-16`).
- Both clients send `deleteFiles=true` and no import exclusion (`RadarrClient.cs:80`, `SonarrClient.cs:94`). No HTTP
  client has a retry handler (no Polly or resilience package outside TMDb's own rate-limit handling), so a DELETE is
  never retried by transport.

### 4.3 Scheduling

- `RankingScheduler` (`src/Cleanarr.Application/Ranking/RankingScheduler.cs`) has one `SemaphoreSlim(1, 1)` (22). A
  manual trigger waits on it with no timeout (32-34). A scheduled tick that cannot take the lock is skipped and counted
  (87-95). A scheduled cycle runs movies, then TV (99). Each library is in its own try, so one failure does not suppress
  the other, and only exception type names are logged (103-119). Each run uses its own DI scope (144).
- `RankingSchedulerOptions` has `Interval` (6 hours by default) and `RunOnStartup` (`RankingSchedulerOptions.cs:10-21`).
  These are bound from `Ranking:ScheduleInterval` and `Ranking:RunOnStartup` (`Program.cs:65-66`).
- The scheduler is registered as a singleton and a hosted service (`ApplicationServiceCollectionExtensions.cs:84-93`).

### 4.4 Storage and recommendations

- `StorageRecommendationWorkflow.RecommendCoreAsync` (`src/Cleanarr.Application/Storage/StorageRecommendationWorkflow.cs:35-84`)
  returns `Failed` on a measurement exception (47-50) and `Unavailable` for null (52-53). It returns `Stale` by age only
  (62-63) and `RankingOutdated` for a policy mismatch, stale or future-dated snapshots, or company or tag rules newer
  than the ranking (86-104). It drops snapshots covered by current movie, manual or person rules (106-125). Selection is
  `StorageRecommendationSelector` (`StorageRecommendationSelector.cs:33-107`): score descending with deterministic tie
  breaks, stopping once the buffer is met.
- `TvStorageRecommendationWorkflow` (`src/Cleanarr.Application/Television/TvRankingServices.cs:101-224`) also rejects
  future-dated or invalid measurements (133-137). It withholds on a policy change (139-140), stale sources (142-143) and
  changed protections (148-150), then selects up to the deficit (152-167).
- `FileSystemStorageMeasurementProvider` measures live on every call (`AsOfUtc = clock.UtcNow`), so re-measurement after
  a deletion is a real reading.

### 4.5 Policy versioning

- Movies: `ScoringPolicyEntity.Version` is database-assigned (`ScoringPolicyEntity.cs:11`).
  `ScoringPolicyRepository.SaveNewVersionAsync` inserts a row (`ScoringPolicyRepository.cs:40-74`). The current policy
  is the highest version.
- TV: `TvPolicyEntity` (`TvEntities.cs:3-7`) and `TvPolicyRepository.SaveNewVersionAsync`
  (`TvPolicyRepository.cs:28`) work the same way, with their own table.

### 4.6 UI

- Movie bulk delete (`Ranking.razor:793-870`) reloads the overview, requires `MeasurementStatus == Available`, confirms
  in the browser, and deletes the selected prefix one by one with `DeletionTrigger.Bulk`. TV bulk delete
  (`TvRanking.razor:713-730`, `DeleteThroughRankAsync`) is **not** the same: it builds its targets from the page's
  cached `_ranks` and confirms, but does not reload the overview or recheck availability before deleting (README
  defect 5). Each target is still fully revalidated by the service. Design 07 PR 5, or an earlier standalone fix, makes
  the TV page reload like the movie page; that fix is a precondition of PR 4, so manual and automated TV deletion act on
  the same current preview. Each page runs one delete at a time (`RunExclusiveDeleteAsync`, `Ranking.razor:720`,
  `TvRanking.razor:651`). Two circuits, or a circuit and a background run, are not serialized against each other.
- `/deletions` is read-only (`DeletionHistory.razor:1`).
- Authentication tests: `Endpoints_AnonymousSet_MatchesAllowlist` and
  `RoutableComponents_RequireAuthorization_ExceptLoginAndError` (`tests/Cleanarr.E2EHost.Tests/AuthenticationHostTests.cs:39`,
  `:74`).

## 5. Safety invariants

The implementation must keep all of these. §16 tests each one.

1. No DELETE request is ever sent in `DryRun` mode, or while the code has no `Execute` support. The dry-run code path
   has no reference to a delete delegate.
2. No automated DELETE request is sent without a passing shared revalidation, a passing lease check in the gate slot,
   and a saved pending audit entry, in that order.
3. Missing, stale or invalid storage data, ranking data or source data stops the item or the run. It never widens what
   is deleted.
4. A kill switch, policy save, master-switch change, new ranking, or unresolved ambiguous attempt can stop a run. It can
   never add items to a run.
5. Once a DELETE has been sent for a target, automation never sends another for that target until an admin has
   reviewed any ambiguous outcome. After a `Deleted` outcome it never sends one for that stable identity at all.
6. The manual path's behavior is unchanged, except per-target serialization through `DeletionTargetLocks` (D21): a
   second attempt on the same movie or series waits, and after the bounded timeout is refused as `Busy`, audited, with
   nothing sent.
7. Movies and TV never share a policy, run, lease, plan or measurement.

## 6. Data model

### 6.1 Domain (`src/Cleanarr.Domain/Automation/`)

No UI, persistence or integration dependencies.

```text
enum AutomationMode { Off, DryRun, Execute }

sealed record AutomationLimits
    int  MaxItemsPerRun      1..20                    (default 1)
    long? MaxBytesPerRun     > 0, <= 50 TiB           (no default: null only while Mode is Off, required otherwise)
    TimeSpan MinimumGapBetweenRuns   >= 6 h, <= 30 d  (default 24 h)
    Validate()
// The target is not a limit with a default. It lives on the policy as long? TargetFreeBytes (§6.2), must be
// > 0 when set, is required unless Mode is Off, and must not exceed the ranking FreeSpaceBufferBytes (D15).

static class AutomationConstants
    MaxConsecutiveRefusals = 3
    ReclaimToleranceRatio  = 0.5          // fraction of expected bytes that must appear free
    MeasurementAgreementBytes = 1 GiB     // largest free-bytes gap between step 6's and the preview's measurement
    ReclaimSettleDelays    = [0 s, 20 s, 60 s]   // re-measure schedule after each DELETE

sealed record AutomationPlanItem(int Position, long ExpectedBytes, long CumulativeExpectedBytes, double Score)
    // plus a library-specific key: MoviePlanKey(RadarrId, TmdbId) or SeriesPlanKey(SonarrId, TvdbId?, TmdbId?)

static class AutomationPlanner
    // Pure and deterministic. Input: the ordered preview items with anti-churned identities already removed (the
    // runner records each removed item as ExcludedAntiChurn), limits, the target, and the measured free bytes.
    // Output: the longest prefix such that
    //   count <= MaxItemsPerRun,
    //   cumulative expected bytes <= MaxBytesPerRun,
    //   and, when the measured free bytes plus the cumulative expected bytes before an item already reach
    //   TargetFreeBytes, that item is excluded (the prefix stops as soon as the target is projected met).
    // The first item that is missing a manager ID or stable identity, or would exceed MaxBytesPerRun, ends the
    // plan (PlanIncomplete or MaxBytesReached). The planner never skips ahead.

enum AutomationStopReason
    TargetReached, TargetProjected (dry-run), MaxItemsReached, MaxBytesReached, PlanExhausted, PlanIncomplete,
    KillSwitch, PolicyChanged, RankingChanged, MasterSwitchOff, HostStopping,
    UnresolvedAttempt, ConsecutiveRefusals, AuditUnavailable, DeleteFailed, RevalidationFailed,
    MeasurementUnavailable, SpaceNotReclaimed

static class AutomationStopRules
    bool Latches(AutomationStopReason)  // SpaceNotReclaimed, DeleteFailed, AuditUnavailable. The status latches
                                        // (Interrupted, Failed, left Running; D17) have no stop reason and are
                                        // applied by IAutomationRunStore.GetUnacknowledgedBlockingRunsAsync (§6.2)
    AutomationStopReason? AfterDeletion(long expectedBytes, long freeBefore, long freeAfter, long target)
```

Movie and TV keys are separate types, so a series key can never be passed where a movie key is expected. The limits and
the planner are shared value logic, not a shared policy.

### 6.2 Application (`src/Cleanarr.Application/Automation/`)

```text
enum AutomationLibrary { Movies, Television }
enum AutomationRunTrigger { Scheduled, ManualDryRun }
enum AutomationRunStatus { Running, Completed, Stopped, Skipped, Failed, Interrupted }
enum AutomationSkipReason
    ModeOff (not recorded), CoolDown (not recorded), KillSwitch, MasterSwitchOff, RankingNotClean,
    RankingPolicyNotApproved, UnresolvedAttempt, LatchedStop, MeasurementUnavailable, TargetNotSet,
    TargetAlreadyMet, TargetAboveBuffer, RecommendationsWithheld, NoCandidates, VolumeModeConfigured (D22)
[Flags] enum AutomationRunWarnings { None, RankingPolicyNotApproved }   // dry-run only (§8.2 step 5)
enum AutomationItemOutcome
    WouldDelete, WouldRefuse, WouldBeIdentityChanged,        // dry-run
    Deleted, Refused, IdentityChanged, Failed,               // execute (mirrors the audit outcome)
    Busy,                                                    // execute: DeletionTargetLocks timed out (D21)
    ExcludedAntiChurn,                                       // removed before planning (D18)
    NotAttempted                                             // the run stopped before this item

sealed record AutomationPolicySettings
    int Version, DateTimeOffset CreatedUtc, AutomationMode Mode, AutomationLimits Limits,
    long? TargetFreeBytes (required unless Off), int ApprovedRankingPolicyVersion

sealed record AutomationLeaseRefusal(AutomationLeaseRefusalScope Scope, AutomationStopReason? StopReason,
                                     string Reason)
enum AutomationLeaseRefusalScope { Run, Item }   // Item only for anti-churn; every other check is Run

interface IMovieAutomationPolicyStore { GetCurrentAsync; SaveNewVersionAsync; GetHistoryAsync(limit) }
interface ITvAutomationPolicyStore    { same shape, separate table }

interface IAutomationControlStore     // global kill switch, append-only events
    Task<AutomationControlState> GetCurrentAsync(ct)    // Paused, ChangedUtc
    Task SetPausedAsync(bool paused, DateTimeOffset utc, ct)

interface IAutomationRunStore
    Task<Guid> StartRunAsync(AutomationRunStart start, ct)          // write-ahead Running row
    Task AddItemAsync(Guid runId, AutomationRunItemRecord item, ct)
    Task CompleteRunAsync(Guid runId, AutomationRunStatus, AutomationStopReason?, AutomationSkipReason?,
                          long? endFreeBytes, DateTimeOffset utc, ct)   // conditional UPDATE, Running -> final, once;
                                                                        // ItemsDeleted and ExpectedBytesDeleted are
                                                                        // counted from the Deleted or WouldDelete item
                                                                        // rows in the same transaction
    Task RecordSkippedAsync(AutomationRunStart start, AutomationSkipReason reason, string? skipDetail, ct)
    Task<int> MarkInterruptedAsync(DateTimeOffset utc, ct)          // startup: every Running row -> Interrupted
    Task<DateTimeOffset?> GetLastStartAsync(AutomationLibrary, AutomationMode, ct)   // cool-down: every status but
                                                                                    // Skipped, Running included
    Task<IReadOnlyList<AutomationRunRecord>> GetUnacknowledgedBlockingRunsAsync(AutomationLibrary, ct)
        // execute runs with no AutomationRunReviews row whose status is Interrupted, Failed or Running, or Stopped
        // with a reason for which AutomationStopRules.Latches is true (D17). Runs are serialized by the scheduler
        // lock, so a Running row seen at step 2 belongs to no active run: a run-store write failed and left it
        // there. Readers outside the lock (layout banner, nav dot, /automation blockers, Acknowledge) also drop
        // the run registered in IAutomationRunControl, so an in-progress run is never shown as latched
    Task AcknowledgeAsync(Guid runId, DateTimeOffset utc, ct)        // append-only AutomationRunReviews row
    Task<IReadOnlyList<AutomationRunRecord>> GetRecentAsync(int limit, ct)
    Task<AutomationRunDetail?> GetAsync(Guid runId, ct)

interface IAutomationMasterSwitch { bool AllowExecution { get; } }  // no default implementation (§13)

interface IAutomationRunControl     // singleton, in-process only
    IDisposable Register(AutomationLibrary, Guid runId, CancellationTokenSource cts)
    void RequestStop(AutomationLibrary? library)        // the kill switch and policy saves call this
    AutomationLibrary? ActiveLibrary { get; }           // for the "automation running" banner

sealed class AutomationRunner (scoped)
    Task<AutomationRunOutcome> RunAsync(AutomationLibrary, AutomationRunTrigger, DateTimeOffset cycleStartUtc,
                                        CancellationToken hostStopping)

    // Dry-run per-item check (PR 3), private to the runner; it is not the lease
    Task<AutomationStopReason?> CheckDryRunItemAsync(ct)   // stop token, pause, automation policy version pin,
                                                           // ranking policy version and ranking run ID pins

sealed class AutomationRunLease        // PR 4, execute only; constructor is internal; created only by AutomationRunner
    Guid RunId; AutomationLibrary Library; int AutomationPolicyVersion; Guid RankingRunId;
    int RankingPolicyVersion; CancellationToken StopToken
    Task<AutomationLeaseRefusal?> CheckItemAsync(AutomationPlanItem item, ct)  // execute, before revalidation; no throw
    Task EnsureActiveAsync(DeletionAuditContext audit, ct)      // gate slot; on refusal stores it, then throws
                                                                // DeletionRefusedException so the auditor records Refused
    AutomationLeaseRefusal? TakeLastRefusal()                   // the runner reads the typed refusal after a
                                                                // Refused AutomatedAttemptResult

sealed record AutomatedAttemptResult(Guid AuditId, DeletionAuditOutcome Outcome, bool DeleteRequestSent,
                                     Exception? Error)
    // returned by DeletionAuditor.ExecuteAutomatedAsync (PR 4). DeleteRequestSent is true once the DELETE delegate
    // has been invoked; Error is the exception that stopped the attempt, null for Deleted. Outcome is what the
    // auditor recorded or tried to record; a failed outcome write leaves the row Pending (§8.4)

interface IVolumeModeIndicator         // PR 3; true when design 07's volume mode is configured (D22, §3)
    bool IsVolumeModeConfigured { get; }

interface IAutomationSettingsService   // UI-facing; validates D3, D4, D15, D22
interface IAutomationQueryService      // UI-facing read models for /automation and banners
```

Revalidators extracted from the management services (D6):

```text
internal interface IMovieDeletionRevalidator
    Task RevalidateAsync(int radarrId, int tmdbId, DeletionAuditContext audit, CancellationToken ct)
internal interface ISeriesDeletionRevalidator
    Task RevalidateAsync(int sonarrId, int? tvdbId, int? tmdbId, DeletionAuditContext audit, CancellationToken ct)
    // PR 3 adds an optional ImportListCoverageExpectation? argument, null for manual and season callers (§7.5)

sealed class DeletionTargetLocks      // singleton, in-process; used only inside the DeletionAuditor core (D21)
    Task<IAsyncDisposable> AcquireAsync(DeletionTargetKey key, CancellationToken ct)
        // waits up to WaitTimeout, then throws DeletionTargetBusyException (a DeletionRefusedException)
    // DeletionTargetKey: (Movies, RadarrId) or (Television, SonarrId); Series and Season attempts share the TV key

internal interface ILiveDeletionAttempts   // singleton, in-process, PR 1; written only by the DeletionAuditor core
    IDisposable Register(Guid auditId)     // inside the lock, just before the pending write; disposed in a finally
                                           // after the final audit write (§11.1)
    IReadOnlySet<Guid> Snapshot()
```

The bodies move as they are from `RadarrMovieManagementService.RevalidateAsync` (66-127, with its helpers) and
`SonarrSeriesManagementService.RevalidateAsync` (66-124, with its helpers). The services keep their public signatures
and delegate. Design 06's season service calls `ISeriesDeletionRevalidator` for every series-level check and adds only
season-specific checks on top (X1). Designs 03 PR 3 and 04 PR 3 edit these extracted revalidators, so PR 1 lands before
them. `Cleanarr.Application.csproj` gains `<InternalsVisibleTo Include="Cleanarr.Application.Tests" />`.

Management services gain internal automated entry points (PR 4 only):

```text
internal Task<AutomatedAttemptResult> DeleteMovieAutomatedAsync(int radarrId, int tmdbId, AutomationRunLease lease,
                                                                CancellationToken ct)
internal Task<AutomatedAttemptResult> DeleteSeriesAutomatedAsync(int sonarrId, int? tvdbId, int? tmdbId,
                                                                 AutomationRunLease lease, CancellationToken ct)
```

`DeletionAuditor.ExecuteAutomatedAsync` audits the attempt exactly as the core does, then returns an
`AutomatedAttemptResult` instead of rethrowing, so the runner learns from the auditor, not from the exception type,
whether a DELETE was sent (§8.2 step 11.3). The public `ExecuteAsync` still propagates the original exception.

`ct` is the lease's stop token. `DeletionAuditor.ExecuteAutomatedAsync` uses it for revalidation and the gate slot only.
The pending write, the DELETE delegate and the outcome write use `CancellationToken.None` (D12). This differs from the
manual path, where `ExecuteAsync` passes the caller's token to the pending write (`DeletionAuditor.cs:75-77`). The
manual path keeps its current behavior.

Deletion model changes:

- `DeletionTrigger.Automated`, documented as "A scheduled automation run under an Execute-mode automation policy". The
  enum's summary changes from "explicitly confirmed ranking-page action" to "what requested the deletion".
- `DeletionAuditContext` and `DeletionAuditEntry` gain `Guid? AutomationRunId` and `int? AutomationPolicyVersion`. The
  context sets both only through an internal constructor overload used by the lease path.
- `IDeletionAuditStore` gains:
  - `Task<IReadOnlyList<DeletionAuditEntry>> GetUnresolvedSentAttemptsAsync(IReadOnlySet<DeletionMediaKind>? kinds,
    ct)`. These are `Pending` rows of any age, any `Incomplete` row, or `Failed` rows with `DeleteRequestSent`, with no
    review row, for every media kind (X4). The application layer maps a library to kinds: movies are `{Movie}`, TV is
    `{Series, Season}`, and `null` means all. It also drops any Pending row that is live in `ILiveDeletionAttempts`
    (§11.1). The query has no limit, and the set is expected to stay tiny.
  - `Task<bool> HasDeletedIdentityAsync(DeletionMediaKind kind, int? tmdbId, int? tvdbId, ct)` (anti-churn, D18). TV
    automation asks for `Series` only: a deleted season is not a deleted series.
  - `Task AddReviewAsync(DeletionAuditReview review, ct)`. It throws when the audit ID does not exist, is not
    unresolved, or already has a review. The application layer also refuses a Pending row that is live; a Pending row
    that is not live is accepted at once, whatever its age (§11.1).

### 6.3 Persistence (one migration: `AddAutomatedCleanup`, in PR 2)

All new enums are stored as member names (max length 30), like `DeletionAudits`. Timestamps that are sorted use the
UTC-ticks conversion from `DeletionAuditEntityConfigurations.cs` (the `AttemptedUtc` conversion near line 13). Members
appended to shared enums (`DeletionTrigger.Automated` here; `DeletionMediaKind.Season` and
`DeletionAuditOutcome.Incomplete` from design 06) take their numeric values in merge order, and nothing in this design
depends on those values (X8).

| Table | Columns | Notes |
|---|---|---|
| `MovieAutomationPolicies` | `Version` (PK, identity), `CreatedUtc`, `Mode`, `MaxItemsPerRun`, `MaxBytesPerRun` (nullable: no default, required unless `Off`), `TargetFreeBytes` (nullable), `MinimumGapTicks`, `ApprovedRankingPolicyVersion` | Insert only. A missing row reads as a lazily created default (`Off`, limits at their defaults, no byte limit, no target, approved ranking version 0), the way `ScoringPolicyRepository` creates its default. |
| `TvAutomationPolicies` | same columns | Separate table and version sequence. `ApprovedRankingPolicyVersion` refers to `TvPolicies.Version`. |
| `AutomationControlEvents` | `Sequence` (PK), `Paused`, `ChangedUtc` | Insert only. Current state is the latest row. No rows means not paused. |
| `AutomationRuns` | `Sequence` (PK), `Id` (alternate key), `Library`, `Mode`, `Trigger`, `Status`, `StopReason`, `SkipReason`, `SkipDetail` (500, nullable: the preview workflow's withheld reason, which is a code-authored constant and never source text), `Warnings`, `AutomationPolicyVersion`, `RankingRunId`, `RankingPolicyVersion`, `MaxItemsPerRun`, `MaxBytesPerRun`, `TargetFreeBytes`, `StartedUtc`, `CompletedUtc`, `StartFreeBytes`, `StartTotalBytes`, `StartMeasuredUtc`, `EndFreeBytes`, `ItemsPlanned`, `ItemsDeleted`, `ExpectedBytesDeleted` | Index on (`Library`, `Mode`, `StartedUtc`) for cool-down. The only update is `Running` to a final status, once, as a conditional `UPDATE` (the pattern from `DeletionAuditRepository.cs:83-95`), plus the startup `Interrupted` sweep. Limits are copied so history shows what applied. |
| `AutomationRunItems` | (`RunId`, `Position`) PK, `MediaKind`, `ManagerId`, `TmdbId`, `TvdbId`, `Title` (500), `ExpectedBytes`, `CumulativeExpectedBytes`, `RankingScore`, `Outcome`, `DeletionAuditId` (nullable, by value), `FreeBytesAfter` (execute, measured), `ProjectedFreeBytesAfter` (dry-run), `RecordedUtc` | Insert only. One row per planned item, including `NotAttempted` rows written when a run stops. |
| `AutomationRunItemReasons` | (`RunId`, `Position`, `Index`) PK, `Reason` (2000) | Refusal reasons for dry-run items. Execute items link to `DeletionAuditReasons` through `DeletionAuditId` instead. |
| `AutomationRunReviews` | `RunId` (PK), `AcknowledgedUtc` | Insert only. It acknowledges an interrupted or latched run. |
| `DeletionAuditReviews` | `AuditId` (PK, by value), `ReviewedUtc`, `Resolution` (`ConfirmedDeleted`, `ConfirmedPartial`, `ConfirmedNotDeleted`) | Insert only, at most one per audit row. No free-text column, so nothing unsafe can be typed into the audit. `ConfirmedPartial` is for an `Incomplete` season attempt, or any attempt the admin finds partly applied (X4). |
| `DeletionAudits` (altered) | `+ AutomationRunId` (nullable Guid), `+ AutomationPolicyVersion` (nullable int) | Existing rows get null. The new `Trigger` value `Automated` fits the existing 30-character column. |
| `RankingRunSourceFailures`, `TvRunFailures` (altered, only if X3 has not shipped yet) | `+ Severity` (`Blocking` or `Informational`) | Existing rows migrate as `Blocking` (X3). Clean-ranking checks (D9) read it. |
| `TvRuns` (altered, only once item 4 has shipped) | `+ ImportListCoverageFingerprint` (nullable, 64) | A SHA-256 hex digest over the covered Sonarr list IDs with their `tagExisting` modes and the protected tag IDs, sorted. No names, URLs or fields (04 D12, D13). Written by the TV ranking when the 04 rule is on and coverage is verified; null otherwise (§7.5). |

`DeletionAudits` gets a new index on (`Outcome`, `DeleteRequestSent`, `MediaKind`) for the unresolved query (`Outcome` first, because `/deletions` and the banner query every media kind), and one on
(`MediaKind`, `TmdbId`) and (`MediaKind`, `TvdbId`) for anti-churn.

The migration is additive and needs no data backfill. Rollback note: an older binary cannot parse `Trigger = Automated`
(`DeletionAuditRepository.cs:134` uses `Enum.Parse`), so `/deletions` would break after downgrading past PR 4 once
automated rows exist. The README upgrade notes must say so (§18).

## 7. Replacing the session gate for automated attempts

### 7.1 The problem

`DeletionAuditor` asks `IDeletionSessionGate` whether the admin who confirmed the deletion is still signed in. An
automated run has no admin and no circuit. As §4.1 shows, the existing gate refuses every attempt from a background
scope, so automation cannot reuse the manual entry point. That refusal is correct and must stay.

### 7.2 Design

- `DeletionAuditor` gets a private core that takes a `Func<CancellationToken, Task> gate`. The core keeps the existing
  order, wrapped in the target lock (§7.4): take `DeletionTargetLocks`, revalidate, then gate, then pending write, then
  DELETE, then outcome, then release. Design 06's `ExecuteStepsAsync` takes the same lock in the same place.
- `ExecuteAsync` (public, unchanged signature) passes `sessionGate.EnsureActiveAsync`. It throws
  `ArgumentException` if `audit.Trigger == DeletionTrigger.Automated`, so the manual entry point can never record an
  automated attempt.
- A new `internal ExecuteAutomatedAsync(DeletionAuditContext audit, AutomationRunLease lease, ...)` requires
  `audit.Trigger == Automated` and passes `ct => lease.EnsureActiveAsync(audit, ct)` as the gate. It never calls
  `IDeletionSessionGate`. It returns an `AutomatedAttemptResult` (§6.2) rather than rethrowing.
- The public `DeleteMovieAsync` / `DeleteSeriesAsync` throw `ArgumentOutOfRangeException` for `DeletionTrigger.Automated`
  before doing any work. The Razor pages cannot reach the internal methods, and they cannot construct a lease.
- `IDeletionSessionGate` keeps no default implementation, and `CircuitDeletionSessionGate` is still the only production
  implementation. The lease is not registered in DI and does not implement `IDeletionSessionGate`. A host without a
  session gate still fails at dependency resolution, because `DeletionAuditor` still takes the gate in its constructor.
- `IAutomationMasterSwitch` has no default implementation either. `RankingScheduler`, a singleton that is resolved at
  host start, takes it as a constructor dependency, so a host that forgets it fails at startup and not at the first run.

### 7.3 What the lease checks in the gate slot

The gate slot comes after revalidation and before the pending write. It is the last point at which nothing has been
sent. `EnsureActiveAsync` throws `DeletionRefusedException` with one safe reason string when any of these fails. The
auditor then records a `Refused` row with `DeleteRequestSent = false`, exactly like an ended session today.

1. The lease's stop token is not cancelled. The kill switch, a policy save and host shutdown all cancel it.
2. `IAutomationControlStore.GetCurrentAsync` is not paused (a fresh database read).
3. The current automation policy version for the library equals the pinned version, and its mode is `Execute`.
4. `IAutomationMasterSwitch.AllowExecution` is true. The value is pinned, so this is a defensive check.
5. The current ranking policy version equals the pinned one, and the latest completed ranking run ID equals the pinned
   one.
6. `GetUnresolvedSentAttemptsAsync(library)` is empty, with TV covering `Series` and `Season` rows (D11). That
   includes this run's own earlier items: if an outcome write failed and left a row pending, that row is no longer
   live, so it is unresolved at once (§11.1) and the run stops.
7. `HasDeletedIdentityAsync` is false for this target's stable identity (D18). This is normally already enforced
   before planning. The check repeats here because a manual delete may have happened during the run.
8. The items attempted in this run are below `MaxItemsPerRun`, and the expected bytes, including this item, are within
   `MaxBytesPerRun`.

Each failed check produces a typed `AutomationLeaseRefusal`. Check 7 has scope `Item`, so the run continues with the
next item; like `Busy`, it neither adds to nor resets the `MaxConsecutiveRefusals` count. Every other check has scope `Run`, with the matching stop reason, so the run stops. The runner never parses
reason strings.

The lease is execute-only and ships in PR 4. A dry-run never constructs one: it has its own per-item check (§8.2
step 11.1), because checks 3, 4 and 6 would stop every dry-run that runs under a non-`Execute` policy, with the master
switch off, or with an unresolved attempt, none of which blocks a dry-run.

`CheckItemAsync` runs checks 1-8 before revalidation, so the run wastes no source calls. When it returns a refusal, the
item is recorded as `NotAttempted` (run scope) or `ExcludedAntiChurn` (item scope), and no audit row is written,
because there was no attempt. The gate-slot check repeats them because revalidation can take seconds. A gate-slot
refusal is audited as `Refused` with `DeleteRequestSent = false`, and the runner reads its scope from
`TakeLastRefusal()`.

### 7.4 Per-target serialization (`DeletionTargetLocks`, D21)

Manual deletes do not take the scheduler semaphore. An admin could therefore delete item X from a ranking page while
automation is revalidating X. The lease's unresolved-attempt check is a read, then an insert, so on its own it does not
close that race.

Settled by X5: one process-wide `DeletionTargetLocks` singleton, the only deletion lock. PR 1 adds it.

- **Key.** Library and series for TV, so a `Season` attempt and a whole-`Series` attempt of the same Sonarr series share
  one key. Library and Radarr ID for movies.
- **Scope.** The auditor core takes it **before revalidation** and holds it until the attempt's **final audit write**
  (the outcome, or the best-effort stopped-attempt record), **for every trigger**: manual, bulk, season
  (`ExecuteStepsAsync`) and automated. Different targets are not serialized, so two tabs deleting different series no
  longer exclude each other. Design 06 has no lock of its own (06 D15).
- **Contention.** A second attempt on the same key waits up to `DeletionTargetLocks.WaitTimeout`, a constant of 30
  seconds. If the lock is freed, it revalidates and finds the record gone (`IdentityChanged`). Only an automated
  attempt also sees the first attempt's unresolved row, through lease check 6; manual revalidation does not read the
  audit trail. If the wait times out, it throws `DeletionTargetBusyException`, a `DeletionRefusedException`
  with the fixed reason "Another deletion of this item is in progress." The auditor records it best-effort as `Refused`
  with `DeleteRequestSent = false`, like any stopped attempt. On the manual path the exception propagates; on the
  automated path it arrives as the `Error` of the `AutomatedAttemptResult` (§6.2). No source call is made.
- **Busy is not a veto.** The runner recognizes it by the result's error type, records the item as `Busy` and moves to the next item. It
  neither counts toward nor resets `MaxConsecutiveRefusals` (§8.2 step 11.4). The other attempt's outcome is picked up
  by the next lease check (check 6).
- **Dry runs never take it.** They call the shared revalidator directly and never enter the auditor (§8.2 step 11.2),
  so a dry-run can never delay or refuse a manual delete.
- **Live registration.** `ILiveDeletionAttempts` (§11.1) ships with the lock in PR 1 and is registered inside it, so
  a Pending row whose attempt holds the lock is never stuck. The unresolved-attempt query that reads it ships in PR 2.

The manual path changes only on the same target: it may wait, and after the timeout it is refused as `Busy` with nothing
sent. Manual deletes of different targets are unaffected.

Optional extra, for defense against a second process (O1): a partial unique index on `DeletionAudits(MediaKind,
ManagerId) WHERE Outcome = 'Pending'`. A second pending insert would then fail, and the auditor would turn it into
`DeletionAuditUnavailableException`. This blocks a manual retry of a crashed target until review, so it changes manual
UX and is left to the owner.

### 7.5 Import-list coverage agreement (TV, while the 04 rule is on)

Design 04 asks that automation require, beyond its own rules, that the ranking's coverage read and the deletion's read
agree (04 §16, "Automated cleanup"). **Recommended: accept it, as a precondition of automating TV while
`ProtectSonarrImportListSeries` is on.** It only adds refusals, and it closes part of the lag window (04 G1) that a human
would otherwise catch by looking at the page.

- The `sync`-or-`add` part needs no new code: 04 D4 already refuses every deletion unless every covered list is
  verifiably tagging, and the shared revalidator enforces it for every trigger.
- The TV ranking records `TvRuns.ImportListCoverageFingerprint` (§6.3) when the rule is on and coverage is verified.
  An unverified coverage read is already a `Blocking` `"Sonarr import lists"` source failure, so the ranking is not
  clean (D9).
- The automated path and dry-run pass the pinned run's fingerprint to `ISeriesDeletionRevalidator` as an
  `ImportListCoverageExpectation`. After its live coverage read (04 §10 step 1), the revalidator computes the same
  digest and adds the refusal reason `import-list-coverage-changed` when the expectation is present and the digests
  differ, or when the pinned fingerprint is null while the rule is on. It is an ordinary veto: audited as `Refused`,
  counted toward `MaxConsecutiveRefusals`.
- Manual and season callers pass no expectation, so their behavior does not change.
- With the rule off, or before item 4 ships, there is nothing to compare and the check does nothing.

## 8. Run algorithm

### 8.1 Entry

`AutomationRunner.RunAsync(library, trigger, cycleStartUtc, hostStopping)` runs in its own DI scope, inside the
scheduler lock (§9).

### 8.2 Steps

1. **Load the policy.** Read the current library policy.
   - If the trigger is `Scheduled` and the mode is `Off`, return without recording anything, so the history does not
     fill up with noise.
   - A `ManualDryRun` trigger uses the current limits and target whatever the mode, and always runs as a dry run. If
     no target is set, it is recorded as `Skipped(TargetNotSet)`.
   - Effective mode: `Execute` only if the policy says `Execute` and the trigger is `Scheduled`. Otherwise `DryRun`.
2. **Global blocks.** If volume mode is configured (`IVolumeModeIndicator`: design 07's `StorageLayout.IsLegacy` is
   false; before 07 lands there is no volume configuration and this check always passes, §3), record
   `Skipped(VolumeModeConfigured)` with "Automation runs only in single-path storage mode (`Storage:Path`,
   `Storage:TvPath`); volume mode is configured." This comes before any measurement, because the single-path
   measurement providers are not registered in volume mode (D22, §12.5). If the kill switch is paused, record
   `Skipped(KillSwitch)`. In effective `Execute` mode, also:
   - If the master switch is off, record `Skipped(MasterSwitchOff)`.
   - If `GetUnacknowledgedBlockingRunsAsync(library)` returns an interrupted, latched or left-`Running` execute run
     (D17), record `Skipped(LatchedStop)`.
   - If `GetUnresolvedSentAttemptsAsync(library)` is not empty, record `Skipped(UnresolvedAttempt)`.
3. **Cool-down.** For a scheduled trigger: if `GetLastStartAsync(library, effectiveMode) + MinimumGapBetweenRuns > now`,
   return without recording a row. A recorded skip every cycle would fill the history; `/automation` shows the next
   eligible time instead. Manual dry-runs have no cool-down and do not reset the execute cool-down.
4. **Clean ranking (D9).**
   - Scheduled: the latest ranking run record for the library must have started at or after `cycleStartUtc`, have
     status `Completed`, and have zero `Blocking` failures, `Storage` included.
   - Manual dry-run: the latest completed run must have zero `Blocking` failures and be within the library's
     `DataFreshnessThreshold`.
   - Otherwise record `Skipped(RankingNotClean)`.
   - Severity follows X3. `Blocking`: the source's data was needed and is missing, stale, truncated or unverifiable for
     at least one rule or recommendation in use. `Informational`: the source failed but nothing in the active policy
     depended on it (for example Seerr failing while every Seerr rule is off), or a per-item condition already recorded
     as an explicit finding on that item. Rows from before the severity column read as `Blocking`, and a recording site
     that cannot decide records `Blocking`. AGENTS.md states the rule in the PR that ships the severity (§18.2).
   - Legacy TV runs record no `Storage` failure (07 open decision 10), so step 6's own measurement is the TV storage
     check.
5. **Ranking-policy approval (O4).** If the current ranking policy version differs from
   `ApprovedRankingPolicyVersion`, an execute run records `Skipped(RankingPolicyNotApproved)`. A dry-run goes ahead with
   `Warnings = RankingPolicyNotApproved` on its run row, so the admin can see what the new scoring would do before
   re-approving.
6. **Measure (D16).** Read the library's single-path measurement provider (`Storage:Path` for movies,
   `Storage:TvPath` for TV). Step 2 has already refused volume mode, so there is exactly one measurement per library.
   If it throws, returns null, is future-dated, is older than the library's `StorageMeasurementFreshnessThreshold`, or
   reports free bytes above total bytes, record `Skipped(MeasurementUnavailable)`.
7. **Target.**
   - If `TargetFreeBytes` is not set, record `Skipped(TargetNotSet)`. Validation should prevent this outside `Off`; the
     check is defensive.
   - If `TargetFreeBytes` is above the library's current ranking `FreeSpaceBufferBytes`, record
     `Skipped(TargetAboveBuffer)` (D15).
   - If measured free bytes are already at or above `TargetFreeBytes`, record `Skipped(TargetAlreadyMet)`.
8. **Recommendations.** Call the library's preview workflow: `IStorageRecommendationWorkflow.RecommendAsync()` for
   movies, or `ITvStorageRecommendationWorkflow.RecommendAsync(snapshots, policy)` for TV.
   - Any status other than available (movies: `MeasurementStatus != Available`; TV: `!IsAvailable`) records
     `Skipped(RecommendationsWithheld)`, with the workflow's reason in `SkipDetail`. Volume-mode results (movies:
     `PerVolume`; TV: `IsPerVolume`) cannot reach this step because step 2 refused volume mode; if one ever did, it
     would be withheld here too, which fails closed.
   - The preview takes its own measurement, and it must pass the same D16 check as step 6 (present, not
     future-dated, within the freshness threshold, free bytes no greater than total bytes); otherwise record
     `Skipped(MeasurementUnavailable)`. TV's `TvStorageRecommendation` already exposes `CurrentFreeBytes`,
     `StorageTotalBytes` and `StorageAsOfUtc` (`TvContracts.cs:177-181`). The movie `StorageRecommendationSet` exposes
     only `CurrentFreeBytes` (`StorageRecommendationSet.cs:13`), so PR 3 adds the measurement's total bytes and as-of
     time to it.
   - If the preview's free bytes and step 6's differ by more than `MeasurementAgreementBytes`, record
     `Skipped(MeasurementUnavailable)`: two disagreeing readings cannot say which one is right. Within the tolerance,
     the planner uses the higher of the two free values, which never widens the plan.
9. **Plan.** Remove preview items whose stable identity `HasDeletedIdentityAsync` reports as deleted before (D18).
   Then `AutomationPlanner` builds the frozen, ordered prefix (§6.1). An empty plan records `Skipped(NoCandidates)`.
   Removed items are written as `ExcludedAntiChurn` rows once the run row exists.
10. **Start (write-ahead).** `StartRunAsync` saves a `Running` row with every pinned value, the limits, the start
    measurement and `ItemsPlanned`. Then register with `IAutomationRunControl`, which creates the stop token linked to
    `hostStopping`. If this write fails, nothing has happened. Log the exception type and return.
11. **For each plan item, in order:**
    1. **Per-item check.**
       - **Execute:** `lease.CheckItemAsync(item)`. A run-scope refusal stops the run with its stop reason. An
         item-scope refusal (anti-churn) records the item and moves to the next one (§7.3).
       - **Dry-run:** the runner's own `CheckDryRunItemAsync`, never the lease (§7.3). It checks that the stop token is
         not cancelled, the kill switch is not paused (a fresh read), the current automation policy version equals the
         pinned one, and the current ranking policy version and latest completed ranking run ID equal the pinned
         ones. It does not check the mode, the master switch or unresolved attempts, none of which blocks a dry-run. A
         failed check stops the run with `KillSwitch`, `PolicyChanged`, `RankingChanged` or `HostStopping`, and the
         rest of the plan is `NotAttempted`. A check that cannot read its data stops the run as `Failed`, never a pass
         (§8.4).
    2. **Dry-run:** call the shared revalidator with a throwaway `DeletionAuditContext` (trigger `Automated`), using the
       stop token, and for TV the pinned run's coverage expectation (§7.5). The dry-run never enters `DeletionAuditor`,
       so it never takes `DeletionTargetLocks` (D21) and can never delay or refuse a manual delete.
       - Completes: record `WouldDelete`. Add the item's expected bytes to the projected free bytes. Stop with
         `TargetProjected` once the projection reaches the target.
       - `DeletionRefusedException`: record `WouldRefuse` with its reasons.
       - `DeletionIdentityChangedException`: record `WouldBeIdentityChanged`.
       - Anything else: stop the run as `Failed` with the exception type name only.
    3. **Execute:** call `DeleteMovieAutomatedAsync` / `DeleteSeriesAutomatedAsync`, which run
       `DeletionAuditor.ExecuteAutomatedAsync` (for TV, with the lease's pinned coverage expectation, §7.5) and return
       its `AutomatedAttemptResult` (§6.2). The runner classifies on the result's `DeleteRequestSent` first, and only
       then on the type of `Error`:
       - No error: the audit row is `Deleted`. Re-measure on the settle schedule (§12.2). Record `Deleted` with
         `FreeBytesAfter`. Then apply `AutomationStopRules.AfterDeletion`: `TargetReached` or `SpaceNotReclaimed` stop
         the run; otherwise continue.
       - `DeleteRequestSent = true` with an error: the DELETE was sent and failed, timed out or was interrupted. Stop
         with `DeleteFailed`, whatever the exception type and whether the stop token is cancelled meanwhile (a DELETE
         timeout during a Pause is `DeleteFailed`, not `KillSwitch`). This latches. The audit row is `Failed` with
         `DeleteRequestSent = true`, and it now blocks the library (D11).
       - Not sent, `DeletionAuditUnavailableException`: stop with `AuditUnavailable`. This latches.
       - Not sent, `DeletionTargetBusyException` (checked before its base type): another attempt holds the target's
         lock past `WaitTimeout` (§7.4). The audit row is `Refused` with `DeleteRequestSent = false`. Record `Busy` with
         the audit ID and continue. It is not a veto and does not count toward the refusal limit.
       - Not sent, `DeletionRefusedException`: record `Refused` and the audit ID. Then call `lease.TakeLastRefusal()`.
         A run-scope lease refusal stops the run with its stop reason. An item-scope lease refusal (anti-churn)
         continues and does not count toward the refusal limit. No lease refusal means revalidation vetoed the item:
         continue, counting consecutive refusals.
       - Not sent, `DeletionIdentityChangedException`: record `IdentityChanged` and continue. This counts toward the
         refusal limit.
       - Not sent, cancellation of the stop token during revalidation or the gate slot: the auditor records
         `Failed(Cancelled)` with `DeleteRequestSent = false`, the same as the manual path. Stop with `KillSwitch`,
         `PolicyChanged` or `HostStopping`, whichever set it. After the gate slot passes, the stop token is no longer
         observed for that item (D12).
       - Not sent, any other error: a source read failed during revalidation, for example an unreachable Radarr or
         Sonarr (`HttpRequestException`) or a client timeout. The auditor records `Failed` with
         `DeleteRequestSent = false`, which is not an unresolved attempt. Stop with `RevalidationFailed`, logging the
         exception type only. This does not latch: nothing was sent, and the next run revalidates from scratch.
    4. After `MaxConsecutiveRefusals` consecutive `Refused`, `IdentityChanged`, `WouldRefuse` or
       `WouldBeIdentityChanged` results, stop with `ConsecutiveRefusals`. Repeated refusals usually mean that optional
       data the revalidator turns into a veto when it is unavailable is missing for every item: TMDb credits or TV
       metadata, Radarr's import-list read, or Seerr (§3). Every further item would then be refused for the same
       reason. An unreachable Radarr or Sonarr is not a refusal: its catalog read throws, and the run stops with
       `RevalidationFailed`. A `Busy` result and an item-scope (anti-churn) lease refusal are skipped by this count:
       they neither add to it nor reset it (D21).
12. **End.** If every item was processed, the stop reason is `PlanExhausted`. A `MaxItemsPerRun` or `MaxBytesPerRun`
    plan cut is recorded as that reason. Write `NotAttempted` rows for any items left. Then `CompleteRunAsync` with
    status `Completed` (target reached or plan exhausted), `Stopped` (any other stop reason) or `Failed`.
    `EndFreeBytes` is a final measurement, or null when measurement fails. Unregister from `IAutomationRunControl`.

All writes after the decision to stop use `CancellationToken.None`, like `DeletionAuditor` (`DeletionAuditor.cs:161-181`),
so a cancelled run is still recorded.

### 8.3 What each item records

Each item records its position, stable IDs, manager ID, title, expected and cumulative expected bytes, and the ranking
score. Execute items add the audit ID, the measured free bytes after deletion, and the outcome. Dry-run items add the
projected free bytes, the outcome and the refusal reasons. The run row records both policy versions and the ranking run
ID. Each audit row records `AutomationRunId`, `AutomationPolicyVersion`, `Ranking.PolicyVersion` and
`RevalidationPolicyVersion`.

### 8.4 Failure handling

| Failure | Where | Item | Run | Latches |
|---|---|---|---|---|
| Kill switch paused | before item or gate slot | `NotAttempted`, or audit `Refused` (sent = false) | `Stopped(KillSwitch)` | No (the switch itself blocks) |
| Stop token cancelled during revalidation | revalidation | audit `Failed(Cancelled)`, sent = false | `Stopped(KillSwitch, PolicyChanged or HostStopping)` | No |
| Stop requested after the gate slot passed | pending write or DELETE | the pending write and DELETE proceed with `CancellationToken.None`, and the outcome is recorded | stops before the next item | No |
| Automation policy saved | before item or gate slot | as above | `Stopped(PolicyChanged)` | No |
| Ranking policy or ranking run changed | before item or gate slot | as above | `Stopped(RankingChanged)` | No |
| Host stopping | before item, gate slot, or between items | as above | `Stopped(HostStopping)`. If the process dies first, the run becomes `Interrupted` at next start | Interrupted: yes |
| Revalidation veto or unavailable data | revalidation | `Refused` / `WouldRefuse` | continue, then `ConsecutiveRefusals` after 3 in a row | No |
| A source read throws during revalidation (Radarr or Sonarr unreachable, client timeout) | revalidation | audit `Failed`, sent = false (not unresolved) | `Stopped(RevalidationFailed)` in execute; a dry-run stops as `Failed` (§8.2 step 11.2) | No |
| Identity changed | revalidation | `IdentityChanged` / `WouldBeIdentityChanged` | continue (counts toward refusals) | No |
| Anti-churn hit | before planning, before item, or gate slot | `ExcludedAntiChurn`, or audit `Refused` | continue (item-scope lease refusal); not counted toward refusals | No |
| Target lock busy past `WaitTimeout` (a manual, bulk or season attempt holds it) | auditor, before revalidation | `Busy`, audit `Refused` (sent = false) | continue; not counted toward refusals (D21) | No |
| Import-list coverage differs from the ranking's (TV, 04 rule on) | revalidation | `Refused` / `WouldRefuse` (`import-list-coverage-changed`) | continue, counts toward refusals (§7.5) | No |
| Pending write fails | auditor | audit `Failed(AuditUnavailable)`, sent = false | `Stopped(AuditUnavailable)` | Yes |
| DELETE throws or times out | auditor | audit `Failed`, sent = true | `Stopped(DeleteFailed)`, classified on the result's `DeleteRequestSent`, whatever the exception type and even if a stop was requested meanwhile | Yes, and the row blocks the library |
| Outcome write fails after DELETE | auditor | audit stays `Pending` | next item's lease check finds it, `Stopped(UnresolvedAttempt)` | Row blocks the library |
| Measurement fails after DELETE | runner | `Deleted`, `FreeBytesAfter` null | `Stopped(MeasurementUnavailable)` | No |
| Space not reclaimed after settle | runner | `Deleted` | `Stopped(SpaceNotReclaimed)` | Yes |
| Run-store write fails mid-run | runner | — | log the type, stop sending (next lease check fails closed when the store is unreadable). The run row stays `Running`; a later cycle in the same process sees it at step 2 (`GetUnacknowledgedBlockingRunsAsync`), and it becomes `Interrupted` at next start | Yes |
| Unexpected exception in the runner | runner | — | `Failed`, type name logged | Execute: yes |

A lease check that cannot read its own data (database error) is a refusal, never a pass. The same holds for the
dry-run per-item check, which then stops the run as `Failed`.

### 8.5 Head-of-line stall

The plan is a strict prefix, and `MaxItemsPerRun` counts planned items, with a default of 1. An item that revalidation
refuses every time, such as one with permanently unverifiable metadata, therefore uses up the whole run, and every later
run, while it stays first in the preview.

This is deliberate. Skipping ahead would let automation delete items the preview ranks lower than one it could not
verify. Anti-churned identities are the only exclusion, because they are removed before planning (§8.2 step 9).

Visibility: `/automation` shows "the first candidate was refused in the last N runs" with its reasons. The admin can
then protect the item, fix the source, or delete it manually. Raising `MaxItemsPerRun` does not skip it either: it only
lets later items in the same run go ahead after the refusal.

## 9. Scheduling, the ranking semaphore, and cool-down

### 9.1 Placement in the cycle

`RankingScheduler.TryScheduledRunAsync` (`RankingScheduler.cs:84-126`) changes from "for each library: rank" to "for each
library: rank, then automate":

```text
take lock (skip the tick if held, unchanged)
cycleStart = clock.UtcNow
for library in [Movies, Television]:
    try   rank(library)                            // unchanged, own scope
    catch log type; continue                       // unchanged: automation for this library is skipped
    try   automate(library, Scheduled, cycleStart) // new scope
    catch log type                                 // never suppresses the next library
release lock
```

Automation for a library runs only when its ranking in the same cycle did not throw. It then also checks that the
ranking was clean (step 4). Movie automation finishes before TV ranking starts, so TV measures the volume after the
movie run (§12.4).

`TriggerManualRunAsync` (manual ranking) never runs automation.

A new `TriggerAutomationDryRunAsync(AutomationLibrary)` takes the lock the same way as a manual ranking, waiting for it,
and runs `AutomationRunner` with `ManualDryRun`.

### 9.2 Side effect: manual ranking waits

`TriggerManualRunAsync` waits on the lock with no timeout (`RankingScheduler.cs:32-34`). An execute run can take a while:
up to `MaxItemsPerRun` items × (revalidation + DELETE + up to 60 seconds of settle), so about 25 minutes at the cap of
20. A manual ranking requested meanwhile waits.

- The ranking pages show "Automation is running for movies or TV; a manual ranking will start when it finishes" while
  `IAutomationRunControl.ActiveLibrary` is set.
- Manual deletes do not take the scheduler lock and are not blocked. `DeletionTargetLocks` serializes them per target
  only (D21).
- A scheduled tick that arrives during a long run is skipped, as today.

### 9.3 Cool-down

- The gap is per library and per effective mode. It is measured from the `StartedUtc` of the last run of that mode with
  status `Completed`, `Stopped`, `Failed` or `Interrupted`. `Skipped` rows do not count.
- It is read from `AutomationRuns`, so restarts and `RunOnStartup` cannot shorten it.
- The minimum allowed gap is 6 hours, with a default of 24 hours. The default ranking interval is 6 hours, so an execute
  run happens at most once a day by default.
- Clock moving backwards: if the last start is in the future, the run is treated as still cooling down and does not run. An unclear clock never
  shortens the gap.

### 9.4 Startup

`RankingScheduler.ExecuteAsync` (`RankingScheduler.cs:60`) calls `MarkInterruptedAsync` at its top, before the
`RunOnStartup` run and the first tick: every `Running` row becomes `Interrupted`. It logs the count, never titles.
`TriggerAutomationDryRunAsync` waits for the sweep to finish before taking the lock, so no run of this process can be
swept. If the sweep throws, the scheduler logs the type and carries on; the rows it left `Running` still block
execution at step 2 (D17), so a failed sweep fails closed. An interrupted execute run latches its library until
acknowledged. An interrupted dry-run does not latch, because nothing was sent.

## 10. Kill switch and stopping mid-run

### 10.1 Controls

| Control | Scope | Effect | Persistence |
|---|---|---|---|
| **Pause all automation** (button on `/automation` and in the "automation running" banner) | Both libraries, both modes | Writes `AutomationControlEvents(Paused = true)`, then calls `IAutomationRunControl.RequestStop(null)` | Survives restart |
| **Resume** | Both libraries | Writes `Paused = false`. Needs a confirmation dialog | Survives restart |
| **Set a library to Off** | One library | Saves a new policy version with `Mode = Off`, then `RequestStop(library)` | Versioned |
| **Any other policy save** | One library | New version. The running run stops at its next check (`PolicyChanged`) | Versioned |
| **`Automation:AllowExecution = false`** | Execution, both libraries | Takes effect after a restart (pinned, O2) | Configuration |

Pause needs no confirmation: stopping must be one click.

### 10.2 How a mid-run stop takes effect

1. `RequestStop` cancels the run's stop token at once. An in-progress revalidation or settle wait is cancelled.
   - Before revalidation, the item is `NotAttempted`, with no audit row.
   - During revalidation, the auditor records `Failed(Cancelled)` with `DeleteRequestSent = false`.
   - At the gate slot, the lease sees the cancelled token or the persisted state and refuses, so the audit row is
     `Refused` with `DeleteRequestSent = false`.

   In all three cases nothing is sent.
2. If the gate slot had already passed, the pending write and the DELETE run with `CancellationToken.None` (D12). The
   DELETE completes or times out on the client's own timeout, and its outcome is recorded. The run then stops before
   the next item.
3. The persisted pause or policy version is what the lease rechecks (and, in a dry-run, its own per-item check,
   §8.2 step 11.1). A stop request that arrives between in-process
   cancellation and the next check is therefore not lost, even if the in-process signal were missed (for example, from
   another scope).

**Guarantee:** after Pause is clicked, at most one DELETE request can still be sent or complete: the one whose gate
slot had already passed. This is the
same accepted residual risk as the manual path's pending write (AGENTS.md, `DeletionAuditor` paragraph).

## 11. Idempotency, pending rows, and admin review

### 11.1 Stuck versus in-flight Pending rows

A manual delete writes a Pending row for the length of its DELETE request and takes no scheduler lock. That row is not
evidence of a problem, so "unresolved" counts only **stuck** Pending rows. A Pending row is stuck when its ID is not
registered in `ILiveDeletionAttempts`, whatever its age.

`ILiveDeletionAttempts` is an in-process singleton set (PR 1) that the `DeletionAuditor` core adds to inside the
target lock, just before the pending write, and removes from in a `finally` after the final audit write, for every
trigger. Design 06's multi-step `ExecuteStepsAsync` registers for the attempt's whole duration, from the pending write
through every step to the final write, so a season attempt that is still running is never stuck (X4). Because
registration precedes the pending write, every Pending row that is not live belongs to an attempt that has ended
without recording its outcome: one from before a restart, or an in-process manual, season or automated attempt whose
final write failed. Such a row is unresolved at once. There is no age threshold; the row's age is shown in Needs
review for display only.

Reads filter the store's Pending rows against a `Snapshot()` of the live set taken after the query. An attempt that
finishes between the two reads can make its row look stuck for one read. That fails closed: the lease stops the run
with `UnresolvedAttempt`, which does not latch, and the next read no longer returns the row. It can never cause a
second DELETE.

`Incomplete` rows and `Failed` rows with `DeleteRequestSent = true` are always unresolved, because their outcome is
already final and the media may be partly or wholly deleted. This holds for every media kind, `Season` included. The
lease check, run step 2, the layout banner and `AddReviewAsync` all use this definition, and `AddReviewAsync` accepts a
stuck Pending row at once.

### 11.2 Mechanisms

| Duplicate risk | Prevented by |
|---|---|
| The same scheduler cycle runs automation twice | The scheduler lock, and one automation call per library per cycle |
| Runs on consecutive ticks | The persisted cool-down (§9.3) |
| Crash after the pending write, then automatic retry | The pending row is unresolved, so the library is blocked until reviewed (D11). The interrupted run latches too (D10) |
| DELETE timed out or failed after sending | The `Failed` row with sent = true is unresolved, so the library is blocked until reviewed. `DeleteFailed` latches |
| Transport-level retry of a DELETE | No retry handler on the Radarr or Sonarr clients (§4.2). A test pins this (§16.4) |
| Automation and a manual or season delete race on one target | `DeletionTargetLocks` (D21), plus revalidation inside the lock. A timed-out wait is a `Busy` refusal, never a second DELETE |
| A season attempt partly deleted a series that automation then targets | The `Incomplete` row is unresolved, so TV automation is blocked until reviewed (D11) |
| A list re-adds a deleted item, and automation deletes it again | Anti-churn (D18) |
| A two-process deployment | Not supported (§19). The optional partial unique index (§7.4) is the defense |

### 11.3 Admin review flow

1. `/deletions` gets a **Needs review** section at the top, fed by `GetUnresolvedSentAttemptsAsync(null, ...)` (stuck
   rows, any `Incomplete` row and `Failed` rows with the DELETE sent, for every media kind, §11.1) with no row limit.
   The main table is still the latest 200 rows. The layout shows a banner on every page while the section is not
   empty. A TV filter on the section means `Series` and `Season` rows.
2. Each entry shows a hint. Cleanarr reads the current Radarr or Sonarr record for the manager ID: "record still
   present with the same TMDb ID", "record not found", or "could not check". The hint is only advice. Cleanarr never
   resolves an entry automatically.
3. The admin checks Radarr or Sonarr and picks **Confirm deleted**, **Confirm partly deleted** (`ConfirmedPartial`) or
   **Confirm not deleted**, with a confirmation dialog. `ConfirmedPartial` fits an `Incomplete` season attempt (its
   step rows show which files went), or any attempt the admin finds partly applied. This appends a
   `DeletionAuditReviews` row. The audit row stays `Pending`, `Incomplete` or `Failed`, because that is what the system
   recorded.
4. Interrupted or latched runs appear on `/automation` with **Acknowledge**, which appends `AutomationRunReviews`. The
   dialog names the stop reason and what to check, for example: "Free space did not increase after a deletion. Check
   Radarr's recycle bin, whether the files were hardlinks (for example, still seeding in a download client), and that
   `Storage:Path` is on the media volume."
5. A review does not retry anything. The next scheduled run starts from a fresh ranking and fresh revalidation. If the
   item still exists, it is evaluated like any other candidate. Anti-churn applies only when the item really was
   deleted (`Deleted` outcome, or a `ConfirmedDeleted` review, on a `Movie` or `Series` row: both count as deleted for
   D18). `ConfirmedPartial` does not count, and no `Season` row counts.

The review flow ships in PR 2. It is also useful without automation, because manual pending rows exist today with no
way to mark them as checked.

## 12. Storage measurement

### 12.1 Unavailable measurement

There is no target-based run without a valid measurement, and there is no other kind of run (D16). Unavailable, failed,
stale, future-dated or invalid measurements skip the run (`MeasurementUnavailable`), and so does a preview measurement
that fails the same check or disagrees with the run's by more than `MeasurementAgreementBytes` (§8.2 step 8).
Recommendations would be withheld anyway. The skip is recorded so the admin can see that automation is not doing anything.

### 12.2 Re-measurement after each deletion (execute)

After a `Deleted` outcome, measure at each `ReclaimSettleDelays` point (0 s, 20 s, 60 s), using the stop token for the
waits. Stop at the first reading where `freeAfter - freeBefore >= ReclaimToleranceRatio × expectedBytes`.

- If the target is reached, stop with `TargetReached`.
- If no reading shows enough reclaimed space, stop with `SpaceNotReclaimed`, which latches.
- If any reading fails, stop with `MeasurementUnavailable`. The deletion happened, but the stop condition cannot be
  evaluated.

The tolerance exists because Radarr and Sonarr may delete files after the API call returns, and other activity on the
volume moves free space. **Assumed and not verified:** whether Radarr's and Sonarr's DELETE removes files before
responding. The settle schedule makes the design safe either way.

### 12.3 Dry-run projection

Nothing is freed, so the stop is a projection: `projected = startFree + cumulative expected bytes of WouldDelete items`.
The run detail, item rows and stop reason (`TargetProjected`) say **projected**, never measured.

### 12.4 Movies and TV on one volume

The runs are sequential (§9.1), and every run measures live at its start and after each deletion. If movies and TV share
a volume, the TV run sees the movie run's freed space, and its preview recomputes the deficit from that reading. Nothing
is counted twice.

### 12.5 Single-path mode only (X6)

Automation v1 runs only in **single-path storage mode**: `Storage:Path` for movies and `Storage:TvPath` for TV, each
one measured volume (D22). Items whose files live elsewhere free nothing there, so they trigger `SpaceNotReclaimed`,
which latches.

When design 07's **volume mode** is configured ([`07-multi-volume-storage.md`](07-multi-volume-storage.md)), the
library has no single measurement: the movie preview returns `PerVolume`, the TV preview `IsPerVolume` with
`IsAvailable = false`, and the single-path measurement providers are not registered. So in volume mode:

- `IAutomationSettingsService` refuses to save any mode other than `Off` for either library, with "Automation runs only
  in single-path storage mode (`Storage:Path`, `Storage:TvPath`); volume mode is configured."
- The runner records `Skipped(VolumeModeConfigured)` with the same reason for any policy other than `Off`, and for a
  manual dry-run, before it measures anything (§8.2 step 2). A policy saved in `DryRun` or `Execute` before volume mode
  was configured is therefore refused at run time, and is not changed.
- `/automation` shows the reason on both library cards, and the settings pages offer only `Off`.
- Volume-mode-only run failures, such as 07's `StorageAllocation` entry (`Informational` under X3), never reach
  automation.

**Per-volume-group automation was left to a later design**, owned by neither 07 nor this design. It would need a per-group
target inside the immutable automation policy (with the renaming problem of 07 open decision 3), planning and
re-measurement on the item's own volume group, and a rule for shared targets across movies and TV (07 open decision 2).
The owner closed it as not planned on 2026-12-07: the owner's library is one pooled filesystem, measured correctly in
single-path mode, so the volume-mode refusal stays.

## 13. Configuration versus UI-managed policy

**Decision:** the policy lives in the UI and is versioned (D2). Execution also needs a configuration master switch
(D4).

| Setting | Where | Default | Why |
|---|---|---|---|
| Mode, limits, target, gap | UI, versioned per library | `Off` | Immutable history, an audit link through `AutomationPolicyVersion`, and the same handling as ranking policies |
| `Automation:AllowExecution` | Configuration (environment, user secrets, appsettings) | `false` | A second factor outside the admin session. It needs host access |
| Kill switch | UI, persisted event log | not paused | Must work at once without host access |
| Settle schedule, tolerance, refusal limit | Domain constants | §6.1 | Safety tuning, not owner preference. Changing them takes a code change and a test |

Master switch details:

- `ConfiguredAutomationMasterSwitch` is in `src/Cleanarr` and reads `Automation:AllowExecution` once, in `Program.cs`,
  before `Build()`. It is registered as a singleton holding that value, the same way validated `AllowedHosts` are
  pinned. A configuration reload cannot turn it on (O2 covers reload-to-off).
- Any value other than a parsable boolean fails startup.
- `IAutomationSettingsService` refuses to save `Execute` while the switch is off, with the message "Execution is
  disabled by `Automation:AllowExecution`". The runner checks again (step 2, and lease check 4).
- If the switch is turned off while a policy is in `Execute`, scheduled runs are recorded as `Skipped(MasterSwitchOff)`,
  and `/automation` shows a warning. The policy is not changed.
- `Cleanarr.E2EHost` registers its own `IAutomationMasterSwitch`, set by the scenario. PR 4 adds a scenario with it on.
  Every other scenario has it off.
- `appsettings.json` gets no `Automation` section, so the default stays off with nothing to remove.

## 14. UI

All pages are Blazor Interactive Server and MudBlazor, and need a session through `_Imports.razor`. The anonymous
allowlist does not change.

### 14.1 Navigation

Add **Automation** to the nav in `MainLayout.razor`. When there are unresolved attempts or latched runs, show a red dot
on the nav item and a `MudAlert` banner in the layout, linking to `/deletions#needs-review` or `/automation`.

### 14.2 `/automation`: overview and history

- One card per library: mode chip (Off, Dry run, Execute), policy version, limits, target, gap, approved ranking-policy
  version (with a warning if it is not current), last run and its result, the next eligible time from the cool-down, and
  blockers (kill switch, master switch, volume mode, unresolved attempts, latched runs) with links.
- The global **Pause all automation** / **Resume** control. While paused, a persistent warning shows on this page and the
  ranking pages.
- **Run dry-run now** per library. It is disabled while a run is active.
- The run history table shows the latest 100 runs, with skipped runs hidden by a default-on filter: started, library, mode, trigger, status, stop or skip reason, items
  deleted (or would delete) of those planned, expected bytes, free space at start and end (marked "projected" for
  dry-run), and a link to the detail.
- Latched or interrupted execute runs have **Acknowledge** (§11.3).

### 14.3 `/automation/runs/{id:guid}`: run detail

- Header: the pinned versions, ranking run, limits, start measurement, and the stop reason in plain words.
- Item table: position, title, expected and cumulative bytes, score, outcome chip, free after (measured) or projected
  free after, refusal reasons, and a link to the `/deletions` entry for execute items.
- A dry-run shows the banner "Dry run: nothing was deleted. Free space figures are projected."

### 14.4 `/automation/settings/movies` and `/automation/settings/tv`

- Mode select.
  - Before PR 4, `Execute` is not offered.
  - From PR 4 it is disabled when the master switch is off, with the reason shown.
  - If O3 is accepted, it is also disabled until a recent dry-run under the same limits has been acknowledged.
  - In volume mode only `Off` is offered, with the single-path reason (D22, §12.5).
- The limits and target fields show the library's current ranking buffer, and validate that the target is no larger
  than the buffer.
- Saving shows the new version. Saving in `Execute` mode opens a confirmation dialog:

  > Automation may delete up to N items and X per run from {library}, at most once every G, until free space reaches T.
  > Files are deleted and items are not added to the import exclusion list.

- Saving also records `ApprovedRankingPolicyVersion` as the current ranking policy version, which is how an admin
  re-approves after a scoring change (O4).
- A read-only version history list.

### 14.5 Existing pages

- `/deletions`:
  - The Action column shows "Automated" with run and automation-policy version links. Fix `DeletionHistory.razor:53-55`
    so it handles all three triggers explicitly.
  - Add the Needs review section (§11.3).
  - Extend the footnote that explains versions to cover the automation policy version.
- `/ranking/movies` and `/ranking/tv`:
  - A banner when the library is in `Execute` mode ("Automation may delete recommended items, up to …").
  - The "automation running" notice (§9.2).
  - A link to the last dry-run. The manual delete flow does not change, except that a delete of a target another
    attempt is already deleting can wait and then fail with the `Busy` message (D21).
  - `/ranking/tv` bulk delete reloads the overview before deleting, like the movie page (§4.6). This lands with design
    07 PR 5 or an earlier standalone fix, before PR 4; it is not part of this design's PRs.
- `/` (static overview): one sentence on automation. It stays static.

## 15. Visibility, logging, and telemetry

- **Logs** carry the run ID, library, mode, counts, stop or skip reason, and exception type names only. They never carry
  titles, exception messages, URIs or byte figures tied to a title. This follows `RankingScheduler.cs:115-118`.
- **Metrics** (`CleanarrTelemetry`):
  - `cleanarr.automation.runs.started`, `.completed`, `.stopped`, `.skipped` and `.failed`, tagged with `library`,
    `mode`, `trigger` and `reason`.
  - `cleanarr.automation.items`, tagged with `library`, `mode` and `outcome`.
  - `cleanarr.automation.bytes.expected` (a histogram, tagged with `library` and `mode`).
  - `cleanarr.automation.blocked` (a gauge of unresolved attempts per library).
- **Traces:** one `cleanarr.automation.run` activity with the run ID and library tags. Item spans carry the position
  only. The existing `PrivacyActivityProcessor` and `TelemetryPrivacyTests` extend to these names.
- **Notifications:** none in this item (D19). Telemetry can feed external alerting if the owner configures OTLP export.
  A webhook or push notification is O8.

## 16. Tests

All tests use simulated HTTP or E2E host fakes, never live services.

### 16.1 `Cleanarr.Domain.Tests`

- `AutomationLimits.Validate`: bounds for each field, and the default values.
- `AutomationPlanner`:
  - keeps the preview order and returns a strict prefix;
  - stops at `MaxItemsPerRun`;
  - stops at the first item over `MaxBytesPerRun` and never skips ahead to a smaller item;
  - stops at the first item lacking a manager ID or stable identity;
  - excludes items once the projected target is met;
  - returns an empty plan when the target is already met;
  - saturates byte sums;
  - is deterministic across repeated calls.
- `AutomationStopRules`: the tolerance boundary (exactly 50 percent), target reached, no gain, negative gain (other
  activity), and the latch table (the three latching stop reasons; the status latches of D17 are tested through
  `GetUnacknowledgedBlockingRunsAsync`, §16.2 and §16.3).

### 16.2 `Cleanarr.Application.Tests`

Use fake Radarr and Sonarr clients that count DELETE calls, in-memory stores, `FrozenClock`, and an advancing clock for
settle waits.

- **Shared revalidator:** every existing `RadarrMovieManagementServiceTests` and `SonarrSeriesManagementServiceTests`
  case passes unchanged after the extraction (PR 1). A theory runs the same veto fixtures through the manual path, the
  automated path and dry-run, and asserts identical refusal reasons.
- **Manual path not weakened:**
  - `DeleteMovieAsync` / `DeleteSeriesAsync` with `DeletionTrigger.Automated` throw before any source call.
  - `DeletionAuditor.ExecuteAsync` with an automated context throws.
  - The manual path calls `IDeletionSessionGate` exactly once and never touches a lease. The existing `CallbackGate`
    tests (`DeletionAuditorTests.cs:391`) still pass.
- **Automated auditor path:** `ExecuteAutomatedAsync` returns an `AutomatedAttemptResult` and never rethrows, and its
  `DeleteRequestSent` is true only once the DELETE delegate has run. It never calls `IDeletionSessionGate`. It calls
  `lease.EnsureActiveAsync` after revalidation and before the pending write. A lease refusal is audited `Refused` with `DeleteRequestSent = false` and
  no DELETE. The audit row carries `AutomationRunId`, `AutomationPolicyVersion`, `Ranking.PolicyVersion` and
  `RevalidationPolicyVersion`.
- **Dry-run:**
  - zero DELETE calls on both fake clients in every scenario, including when the policy mode is `Execute` and the
    trigger is manual;
  - no `DeletionAudits` rows;
  - item outcomes and projected free bytes are correct;
  - `TargetProjected` stops the run;
  - the dry-run per-item check stops the run on a pause, an automation policy save, a ranking-policy change or a new
    ranking run mid-run, and never stops it for a non-`Execute` mode, the master switch off or an unresolved attempt;
    no lease is constructed.
- **Gating:**
  - mode Off: nothing recorded;
  - master switch off: execute skipped, dry-run allowed;
  - the kill switch skips;
  - unresolved stuck `Pending`, `Incomplete` and `Failed`-after-send rows block execute, and do not block dry-run,
    including `Season` rows for TV; a `Season` unmonitor-only `Failed` row (sent = false) does not block;
  - volume mode refuses saving any non-`Off` mode and skips every run with `VolumeModeConfigured`, before measuring;
  - a latched, interrupted, `Failed` or left-`Running` unacknowledged execute run blocks execute, and acknowledging it
    unblocks;
  - anti-churn refuses after a `Deleted` row or a `ConfirmedDeleted` review.
- **Mid-run stops:** pause between items gives `NotAttempted` for the rest. Pause during revalidation is cancelled and
  ends with audit `Failed(Cancelled)`, sent = false, no DELETE. Pause at the gate slot ends with audit `Refused`, no
  DELETE. Pause after the pending write: the DELETE completes and the run stops. Also
  cover a policy save, a ranking-policy change and host stopping mid-run.
- **Limits:** max items, max bytes (expected bytes, even when measurement shows more freed), `TargetReached` after a
  re-measure, target above buffer at run time (the ranking policy changed after the automation policy was saved),
  target already met.
- **Measurement:** null, throwing, future-dated, stale, and free above total at start all skip. A failure after a
  deletion stops with `MeasurementUnavailable`. No gain after the settle schedule stops with `SpaceNotReclaimed` and
  latches. A delayed gain inside the schedule continues.
- **Failures:**
  - a pending write failure stops the run and latches;
  - a DELETE `HttpRequestException` or timeout stops with `DeleteFailed`, the row has sent = true, and the next run is
    blocked; a DELETE timeout while a Pause is requested is still `DeleteFailed`, not `KillSwitch`;
  - an `HttpRequestException` from the Radarr or Sonarr catalog read during revalidation stops with
    `RevalidationFailed`: audit `Failed` with sent = false, no DELETE, no latch, and nothing in Needs review;
  - a `CompleteAsync` failure leaves a pending row, and the next item's lease check stops the run;
  - three consecutive refusals stop the run; a gate-slot anti-churn refusal between them neither adds to nor resets
    the count;
  - an identity change continues.
- **Crash simulation:** a store throws after the pending write, and the process "restarts" (new runner and scope, same
  stores). `MarkInterruptedAsync` marks the run interrupted, and the next scheduled cycle is skipped with
  `LatchedStop` and then `UnresolvedAttempt` after acknowledgement, until the review is recorded.
- **Scheduler:**
  - automation runs inside the lock, after the same library's ranking;
  - a ranking exception skips that library's automation and not the other's;
  - movie automation completes before TV ranking starts;
  - a manual ranking trigger waits during automation;
  - a scheduled tick is skipped during automation;
  - `RunOnStartup` respects the persisted cool-down;
  - a manual dry-run does not reset the execute cool-down;
  - a clock moving backwards is treated as still cooling down (no run).
- **Clean ranking:** a run with any `Blocking` source failure, `Storage` included, skips. A run whose only failures are
  `Informational` goes ahead. A pre-severity row reads as `Blocking`. A run older than the cycle start skips.
- **Concurrency (D21):** two concurrent attempts on one target are serialized and the second sees `IdentityChanged`. A
  season attempt and a whole-series attempt of the same series share a key. A wait past `WaitTimeout` is audited
  `Refused` with `DeleteRequestSent = false`, makes no source call, is recorded `Busy`, and does not count toward
  `MaxConsecutiveRefusals`. Different targets are not serialized. A dry-run never takes the lock: a dry-run of a target
  whose lock is held completes without waiting.
- **Live attempts:** a season attempt running `ExecuteStepsAsync`, for any length of time, is never reported as stuck
  while it runs. A Pending row that is not live is unresolved at once, however young: one left by an in-process manual
  attempt whose outcome write failed blocks execute at step 2 and at lease check 6, and `AddReviewAsync` accepts it
  straight away. An attempt that finishes between the store read and the live-set snapshot stops the run with
  `UnresolvedAttempt`, without a latch or a second DELETE.
- **Measurement agreement:** a preview measurement that fails the D16 check, or differs from step 6's by more than
  `MeasurementAgreementBytes`, skips with `MeasurementUnavailable`; within the tolerance the planner uses the higher
  free value.
- **Coverage agreement (§7.5):** with the 04 rule on, a changed coverage digest or a null pinned fingerprint refuses in
  dry-run and execute; manual and season deletes are unaffected.
- If item 3 has shipped, its Seerr revalidation cases run against the automated path too.

### 16.3 `Cleanarr.Persistence.Tests`

- The migration applies on a populated database. Existing audit rows read back with null automation fields.
- Policy tables are insert-only, and each library's version sequence is independent.
- Run status moves `Running` to final exactly once. A second `CompleteRunAsync` throws, and `MarkInterruptedAsync` only
  touches `Running` rows.
- `GetUnresolvedSentAttemptsAsync` returns rows older than the latest 200, includes `Incomplete` rows and every media
  kind, maps TV to `Series` and `Season`, returns a `Pending` row of any age, excludes reviewed rows, and excludes
  `Failed` rows with sent = false.
- `GetUnacknowledgedBlockingRunsAsync` returns unreviewed execute runs that are `Interrupted`, `Failed`, `Running`, or
  `Stopped` with a latching reason, and no dry-run rows and no reviewed runs.
- A review is unique per audit row, accepts all three resolutions, and is rejected for resolved rows.
- `DeletionTrigger.Automated` round-trips.
- `EntitySafetyTests` adds every new entity to the secret-name theory (`EntitySafetyTests.cs:52`) and to the
  raw-error/user-activity theory (`:82`). It asserts there is no free-text column on reviews.

### 16.4 `Cleanarr.Integrations.Tests`

- A test pins that the Radarr and Sonarr DELETE requests are sent exactly once on a 5xx or a timeout: no retry.

### 16.5 `Cleanarr.E2EHost.Tests`

- **Fail-closed background scope:** resolve `IRadarrMovieManagementService` in a scope created outside any circuit, and
  call `DeleteMovieAsync(..., SingleRow)`. It is refused by `CircuitDeletionSessionGate`, gets an audit `Refused` row,
  and sends no DELETE to the fake.
- **DI:** a host without `IAutomationMasterSwitch` fails at startup. A host without `IDeletionSessionGate` still fails
  at resolution. Production assemblies have exactly one `IDeletionSessionGate` implementation, and the lease type does
  not implement it.
- The master switch is pinned: changing configuration after build does not change `AllowExecution`.
- `Endpoints_AnonymousSet_MatchesAllowlist` is unchanged. `RoutableComponents_RequireAuthorization_ExceptLoginAndError`
  covers the new pages.
- Telemetry privacy covers the automation metrics and activities: no titles.

### 16.6 `Cleanarr.E2E.Tests` (Playwright)

A new scenario, `Automation`:

- the settings pages save a new version and show the history, and `Execute` is absent (PR 3) or disabled with the
  master-switch reason (PR 4);
- a dry-run from the overview shows on the detail page with "projected" labels;
- pause and resume;
- the Needs-review flow on `/deletions`;
- the "automation running" banner;
- the run detail.

PR 4 adds a scenario with the master switch on: an execute run deletes in the fake, the audit shows Automated, and a
latched run shows Acknowledge. Run `atom UiTestHeadless` for every PR that touches Razor.

## 17. PR breakdown

Every PR runs `dotnet build Cleanarr.slnx` and `dotnet test Cleanarr.slnx`, and `atom UiTestHeadless` when Razor
changes.

### PR 1: Extract shared revalidators and add `DeletionTargetLocks` and `ILiveDeletionAttempts` (lands early)

Lands early in the merged sequence (`README.md` step 4), before designs 03 PR 3 and 04 PR 3 and before design 06's
deletion PRs (X1, X5). It adds no automation.

- Move the revalidation bodies into `MovieDeletionRevalidator` and `SeriesDeletionRevalidator`, and have the
  management services delegate. No behavior change. Design 06's season service later calls the series revalidator.
- Add `InternalsVisibleTo` for `Cleanarr.Application.Tests`.
- Add the fail-closed background-scope test (§16.5).
- Add `DeletionTargetLocks` in the `DeletionAuditor` core for all triggers (§7.4), with the `Busy` refusal and the
  concurrency tests (§16.2). Design 06 uses it for season attempts (06 D15).
- Add `ILiveDeletionAttempts` (§6.2, §11.1), registered by the auditor core inside the lock just before the pending
  write and removed in a `finally` after the final audit write, for every trigger, with a test of that window. Nothing
  reads it until PR 2's unresolved-attempt query.
- AGENTS.md: the shared revalidators (03 and 04 edit them, not the services), the lock and the live-attempt set.

**Acceptance:** all existing tests pass unchanged. No public API, migration or UI change. The diff of the moved code is
a pure move (reviewed as such). The only manual-path change is the same-target wait and `Busy` refusal.

### PR 2: Persistence, domain models, and pending review

**Shipped.** As built:

- `MaxBytesPerRun` has no default (O6), so it is nullable on the policy and run tables, null only while the mode is
  `Off`, and required by validation otherwise, like `TargetFreeBytes`. A non-`Off` policy also needs an approved
  ranking policy version; the default `Off` version stores 0.
- With no settings service yet, `AutomationPolicySettings.Validate` (run by both policy stores on save) refuses
  `Execute`. PR 4 moves that refusal to the master switch.
- `IMovieAutomationPolicyStore`, `ITvAutomationPolicyStore`, `IAutomationControlStore` and `IAutomationRunStore`
  are implemented and registered. The runner, lease, `IAutomationRunControl`, `IAutomationMasterSwitch`,
  `IVolumeModeIndicator`, and the settings and query services belong to PRs 3 and 4 and do not exist yet.
- `GetLastStartAsync` counts a `Running` row as well as the §9.3 statuses, so a run left `Running` by a failed write
  never shortens the gap.
- The unresolved set is read only through `IDeletionReviewService` (application layer), which filters the store's
  raw rows against `ILiveDeletionAttempts` and also supplies the §11.3 hints. Design 06 PR 4 has not landed, so there
  is no `Season` kind, `Incomplete` outcome or `IDeletionAuditHistory.GetSentSinceAsync` yet: 06 PR 4 reconciles,
  extending `DeletionAttemptResolution.MayNeedReview`, its SQL twin in `DeletionAuditRepository`, and
  `DeletionAttemptResolution.KindsFor`, and adds the `Season` unresolved-query tests.
- The X3 severity column had already shipped (03 PR 3), and item 4 is closed, so the migration adds neither.

- Add the domain `Automation` types (§6.1) and the application contracts and stores (§6.2), with no runner yet.
- Add the `AddAutomatedCleanup` migration (§6.3), including the X3 severity column if it has not shipped yet, and the
  `TvRuns` coverage fingerprint once item 4 has shipped.
- Add `DeletionTrigger.Automated` and the audit fields. The public delete methods reject `Automated`.
- If design 06 has landed, extend its `IDeletionAuditHistory.GetSentSinceAsync` to drop `Pending` rows that have a
  review, so a reviewed attempt stops excluding its series from the TV preview (06 section 9).
- Add `GetUnresolvedSentAttemptsAsync`, `HasDeletedIdentityAsync` and `AddReviewAsync`, with the X4 unresolved set and
  the three review resolutions, reading PR 1's `ILiveDeletionAttempts`. If design 06 PR 4 has landed, this PR
  reconciles its audit schema to X4 and adds 06 PR 4's unresolved-query tests for `Season` rows; otherwise 06 PR 4
  does the reconciliation. 06 PR 4 tests the unresolved query only once this PR has landed.
- `/deletions`: the Needs-review section, the review dialog, the layout banner, and explicit labels for all triggers.

**Acceptance:**

- the migration applies forward on a copy of an existing database;
- reviews work for existing manual pending rows. Historical manual Pending, `Incomplete` and Failed-after-send rows
  appear in Needs review and raise the banner straight after the upgrade, which is intended. The README tells the owner
  to review them once;
- a manual delete still in flight never appears in Needs review, and a non-live Pending row appears at once whatever
  its age (the `ILiveDeletionAttempts` tests);
- `Execute` cannot be saved, and no page exposes automation policy yet;
- the persistence and safety tests in §16.3 pass;
- README documents the review flow.

### PR 3: Dry-run automation (first user-visible release)

**Shipped.** As built:

- `AutomationRunner` is internal and scoped, and reads each library through an internal `IAutomationLibrarySource`
  (`MovieAutomationSource`, `TvAutomationSource`). It never references `DeletionAuditor`, a management service,
  `DeletionTargetLocks` or a delete call. The shared revalidators are registered in DI for it; the management services
  still build their own from the same dependencies, so the manual path is unchanged. The throwaway automated
  `DeletionAuditContext` is never saved.
- Pins and the per-item check: the movie ranking run store gained `GetLatestCompletedAsync`, which the clean-ranking
  check (manual dry-run) and the per-item ranking-run pin read. The run's stop cause comes from persisted state first
  (pause, policy version, ranking pins), then from the reason given to `IAutomationRunControl.RequestStop`.
- A manual dry-run under an `Off` policy with no byte limit is recorded as the new skip reason `ByteLimitNotSet` rather
  than failing in the planner. An empty plan whose first item is incomplete or over the byte limit is `NoCandidates`
  with a fixed `SkipDetail`; an empty plan because the higher free value already meets the target is
  `TargetAlreadyMet`.
- A dry-run stores its projected free bytes in `EndFreeBytes`, and the pages label it projected.
  `ExcludedAntiChurn` items are recorded after the plan's positions.
- `GetLastStartAsync(library, DryRun)` counts manual dry-runs, so a manual dry-run also delays the next scheduled one
  (section 9.3 as written).
- `TriggerAutomationDryRunAsync` lives on `IAutomationScheduler`, implemented by `RankingScheduler`. The caller's token
  bounds only the wait for the lock; the run uses the scheduler's own shutdown token. The startup sweep is started by
  whichever comes first, the hosted service or a trigger, and runs once.
- The movie `StorageRecommendationSet` gained `StorageTotalBytes` and `StorageAsOfUtc`; null fails the agreement check.
- Item 4 is closed, so there is no coverage fingerprint or expectation (section 7.5 stays dormant). This PR adds no
  migration: new enum members are stored by name.
- `/automation`, `/automation/runs/{id}` and `/automation/settings/movies|tv`, a notice on both ranking pages, and the
  `Automation` Playwright scenario. There are no execute runs yet, so the Acknowledge action is not shown.

As planned:

- `AutomationRunner` in dry-run only. There is no execute branch in this PR: the effective mode is always `DryRun`.
- The dry-run per-item check (`CheckDryRunItemAsync`, §8.2 step 11.1). The lease is not in this PR; it ships in PR 4.
- The preview-measurement agreement check (§8.2 step 8), including total bytes and as-of time on the movie
  `StorageRecommendationSet`.
- Scheduler integration and `TriggerAutomationDryRunAsync`.
- The startup interrupted sweep, the cool-down, and the kill switch.
- `/automation`, the run detail, and the settings pages with `Off` and `DryRun` only.
- The volume-mode refusal at save and at run time (D22) through `IVolumeModeIndicator`, wired to
  `StorageLayout.IsLegacy` if design 07 PR 2 has landed and otherwise a no-op that 07 PR 2 wires (§3), and the
  clean-ranking check on `Blocking` failures (D9).
- For TV with the 04 rule on: the ranking records the coverage fingerprint, and dry-run passes the expectation (§7.5).
- Banners, metrics and logs.

**Acceptance:**

- dry-run tests prove zero DELETE calls, zero audit rows, and no `DeletionTargetLocks` acquisition;
- every gating and skip reason in §8.2 that applies to dry-run is tested;
- the Playwright `Automation` scenario passes;
- README, AGENTS.md and ROADMAP.md say dry-run ships and execution does not (§18).

**Owner gate before PR 4:** run dry-runs on the real library for an agreed period, and review them on `/automation`.

### PR 4: Execution behind the policy and the master switch

**Shipped.** As built:

- The runner never takes a management service. It calls an internal `IAutomationExecutor` per library
  (`MovieAutomationExecutor`, `TvAutomationExecutor`), which calls the management service's internal automated entry
  point, so the dry-run safety test now states the invariant as "the runner reaches a delete only through its executors,
  and a dry-run never calls one" (the dry-run tests run with executors that throw). The management services are
  registered as their concrete types too, for the executors.
- `AutomationRunLease` takes the item as `CheckItemAsync(item)`, which makes it the lease's current item, and
  `EnsureActiveAsync` refuses an attempt on any other target. A gate pass counts toward the limits and clears the current
  item, so a second gate call for the same item is refused. A check that cannot read its data is a run-scope refusal
  with no stop reason, which fails the run (and so latches it, D17), in both slots. Every read uses no cancellation
  token; persisted state (pause, policy version and mode, ranking pins) labels a stop before the in-process reason.
- `DeletionAuditor.ExecuteAutomatedAsync` shares `ExecuteLockedAsync` with the manual path: it passes the lease as the
  gate and `CancellationToken.None` as the token for the pending write, the DELETE and the failure category after the
  gate. The manual path passes its caller's token in both places, as before. Busy (a lock timeout) is inside the
  returned result too.
- Section 12.2 does not say what the gain is measured from. The run reads its single-path provider just before each
  attempt, after the lease's check and before the lock wait and revalidation, and measures the gain from that reading,
  so space freed or used by other activity since an earlier reading is not credited to or charged against the
  deletion. A failed reading there stops with `MeasurementUnavailable` and nothing sent; a reading at the target stops
  with `TargetReached`.
- A stop request does not cut a settle wait short (section 10.2 left this open): the waits send nothing, and a run
  must not end without judging whether its deletion freed space. Only host shutdown does, and then the space counts as
  not reclaimed, which latches. An execute run stores a final measurement in `EndFreeBytes`.
- An attempt the executor returned is held until its item is written, so a write failure after a DELETE still records
  the item with its real outcome and audit link, never `NotAttempted`. The final run write is separate from the failure
  path: if it fails the row stays `Running`, which latches an execute run, with its real stop reason lost but its items
  intact. A pause stops the run in progress even if the pause write fails. The lease rechecks the stop token as its
  last step before a pass.
- An attempt cancelled during the lock wait or revalidation is recorded as an item `Failed`, linked to its
  `Failed(Cancelled)` audit entry, and the run stops with the persisted cause.
- O3 is implemented as the owner decisions accepted it: `IAutomationSettingsService` refuses Execute unless a dry-run of
  that library from the last 7 days was acknowledged, evaluated every planned item (it ended at its projected target,
  its plan's end or a limit), ran under the current ranking policy version, and has the same item limit, byte limit and
  target. Any such dry-run in the window may match the limits being saved, not only the newest. The minimum gap is not
  compared, because runs do not copy it.
- The runner chooses the run's ID and registers it with `IAutomationRunControl` before saving its Running row
  (`AutomationRunStart.Id`), so a reader outside the scheduler lock never sees that row unregistered and cannot
  acknowledge a run that is still starting.
  `AcknowledgeRunAsync` acknowledges such a dry-run, or an execute run that latches (D17), never the run in progress.
- `IAutomationMasterSwitch` is implemented by `ConfiguredAutomationMasterSwitch` in `src/Cleanarr/Services`
  (`CleanarrAutomationConfiguration`): unset or blank is off, `true` or `false` in any case is read, anything else
  stops startup naming the key. `RankingScheduler` takes it and logs the pinned state when it starts.
- `RankingScheduler.RunScheduledCycleForTestsAsync` (internal, visible to the E2E and E2E host test projects) runs one
  scheduled cycle on demand, because execute runs start only from a scheduled cycle and the browser tests' host has
  no scheduled ticks. No page can reach it. `E2EHostOptions.AllowAutomationExecution` sets the host's switch.
- Item 4 is closed, so the coverage expectation (section 7.5) stays dormant on the execute path as on the dry-run.

Lands last (`README.md` merged sequence step 13). Preconditions:

- the TV bulk-delete reload fix (§4.6, README defect 5), which shipped as the standalone `fix/tv-bulk-delete-reload`
  PR;
- X3 (severity), X4 (audit model, reconciled with design 06), X5 (`DeletionTargetLocks` and `ILiveDeletionAttempts`, from
  PR 1) and X6 (volume-mode refusal, from PR 3) in place;
- the item 6 integration test that season candidates never enter the whole-series preview.

Contents:

- `AutomationRunLease`, `DeletionAuditor.ExecuteAutomatedAsync` with its `AutomatedAttemptResult`, and the internal
  management entry points.
- `IAutomationMasterSwitch` and `Automation:AllowExecution`.
- Execute in validation and the UI, with the confirmation dialog.
- Re-measurement and settle, latching stops, anti-churn, `Busy` handling, the `RevalidationFailed` stop, the coverage
  expectation on the execute path, and the execute branch of the runner, which classifies each attempt on
  `DeleteRequestSent` (§8.2 step 11.3).

**Acceptance:**

- every §16.2 execute, mid-run-stop, failure and crash test passes;
- the master switch defaults to off, and the E2E scenario shows Execute disabled;
- with the switch on in the E2E fake, an execute run deletes only plan items and stops at each limit;
- audits carry both policy versions;
- docs are updated, and ROADMAP item 8 is removed or reduced to its remaining parts.

### PR 5: notifications, see design 10

Built as its own design, [`10-automation-notifications.md`](10-automation-notifications.md), which settles O8: a
Telegram channel and a generic JSON webhook, configured only through `Notifications:*` keys, observing persisted runs,
kill-switch events and unresolved attempts. It shipped in that design's three PRs.

## 18. Documentation updates

### 18.1 README.md

- **PR 1:** if the README describes deletion concurrency, say that a second delete of an item already being deleted
  waits briefly and is then refused as busy.
- **PR 2:** under Pages, `/deletions` gains the review section. Explain what Pending, Incomplete and Failed-after-send
  mean and how to review them, including "Confirm partly deleted". Add an upgrade note: older rows of these kinds
  appear in Needs review straight after upgrading and should be reviewed once.
- **PR 3:**
  - Current capabilities: "Automated cleanup dry-run: on a schedule, records what would be deleted within configured
    limits; nothing is deleted."
  - Pages: `/automation`, the run detail and the settings pages.
  - Limitations: execution is not implemented. Automation runs only in single-path storage mode (`Storage:Path`,
    `Storage:TvPath`) and is refused in volume mode; per-volume automation is not implemented.
- **PR 4:**
  - Capabilities: describe execution with its limits, the master switch, the kill switch and latching stops.
  - Configuration table: `Automation:AllowExecution`, default `false`, read at startup.
  - A safety section: recycle bin, storage path on the media volume, no import exclusion, anti-churn, at most one
    DELETE after Pause, and single instance only.
  - Upgrade note: no downgrade past this version once automated audit rows exist.

### 18.2 AGENTS.md

- **Product context:** replace "automated cleanup execution ... not implemented". After PR 3: "automated cleanup is
  dry-run only". After PR 4, describe the policy-gated execution. That sentence also lists items 1, 3, 4 and 6, so
  whichever PR lands second rewrites it from the current text rather than from this wording (X8). The same applies to
  the `--pw-scenario` list.
- **Route table:** add `/automation`, `/automation/runs/{id}`, `/automation/settings/movies` and
  `/automation/settings/tv`.
- **Architecture (PR 1):** the shared `MovieDeletionRevalidator` and `SeriesDeletionRevalidator`, which every deletion
  path (manual, season, automated, dry-run) calls; `DeletionTargetLocks`, the only deletion lock, keyed by library
  and series or movie, held from before revalidation to the final audit write, with a `Busy` refusal on timeout; and
  `ILiveDeletionAttempts`, registered inside the lock just before the pending write until the final audit write, so
  that any Pending row not in it is unresolved at once.
- **Architecture (severity, X3):** whichever PR ships the source-failure severity (PR 2, if no earlier one has) states
  the rule: `Blocking` when the source's data was needed and is missing, stale, truncated or unverifiable for a rule or
  recommendation in use; `Informational` when nothing in the active policy depended on it, or the condition is already
  an explicit finding on the item; existing rows are `Blocking`; automation needs zero `Blocking` failures.
- **Architecture:** new bullets covering:
  - runs inside the scheduler lock after a clean ranking (zero `Blocking` source failures);
  - the frozen plan as a prefix of the preview;
  - the lease in the gate slot, never an `IDeletionSessionGate`;
  - the public delete methods rejecting `Automated`;
  - `IAutomationMasterSwitch` with no default;
  - unresolved attempts (stuck `Pending`, any `Incomplete`, `Failed` with the DELETE sent, every media kind) blocking
    the library;
  - automation only in single-path storage mode;
  - latching stops;
  - the persisted cool-down and the interrupted sweep;
  - an in-flight DELETE is never cancelled.
- **Destructive-operation safety:** "Route every new destructive action through `DeletionAuditor`" now says manual
  triggers use `ExecuteAsync` and automation uses `ExecuteAutomatedAsync` with a lease. The revalidation code must stay
  shared.
- **Configuration and security:** `Automation:AllowExecution`, pinned at startup, with no bypass in any environment.
- **Browser E2E:** the `Automation` scenario in the `--pw-scenario` list.

### 18.3 ROADMAP.md

- **PR 3:** item 8 "Today" says dry-run ships. "Planned" keeps execution.
- **PR 4:** move item 8's description into README and AGENTS.md, and remove it, following "Changing this roadmap".
  Record any deferred part, such as notifications or per-volume-group automation (D22), as its own item or under "Not
  planned" with a reason.

## 19. Risks

| Risk | Effect | Mitigation |
|---|---|---|
| Radarr or Sonarr recycle bin on the same volume, or hardlinked files (a common setup where a download client still seeds the same data) | Deletions free no space, so the run would keep deleting | Expected-bytes `MaxBytesPerRun` cap. `SpaceNotReclaimed` stops after the first item and latches. README warning. The ranking's reclaimable bytes overstate real savings for hardlinked files, which is an existing preview limitation |
| Upgrade day: historical manual `Pending`, `Incomplete` or `Failed`-after-send rows | Banner appears at PR 2, and the first execute run is skipped with `UnresolvedAttempt` | Expected and correct. PR 2 acceptance and README tell the owner to review them once |
| A long season attempt holds a series' lock | A manual or automated attempt on that series waits, then is refused as `Busy` | Audited, nothing sent, not a veto. Different series are not affected. The admin retries later |
| Severity misclassified as `Informational` | A ranking that hid veto data counts as clean | X3's rule, and a recording site that cannot decide records `Blocking`. Revalidation still vetoes missing data per item |
| Volume mode configured after an automation policy was saved | The saved `DryRun` or `Execute` policy would act on a single figure that no longer exists | Refused at run time with `VolumeModeConfigured` (D22); the policy is kept, and `/automation` shows the reason |
| `Storage:Path` measures the wrong volume | The target is never reached, or is reached falsely | Same latch for no gain. A false "reached" only stops early, which is safe. Item 1 path guidance |
| Import list re-adds a deleted item (no exclusion is sent) | Delete and re-download loop | Anti-churn (D18). `ProtectRadarrListMovies` defaults on. Item 4 for TV, with coverage agreement between ranking and deletion while its rule is on (§7.5) |
| Protection rule deactivated or scoring changed by mistake | More candidates become eligible | A ranking-policy change stops execution until re-approved (O4). Rule deactivation is not gated: it already widens the manual preview. Owner may extend O4 to rules |
| Admin session compromised | Attacker sets Execute | Master switch in configuration (D4). Limits and gap bound the damage. Pause is one click |
| Crash or shutdown mid-DELETE | Unknown outcome | Pending, `Incomplete` or failed-after-send row blocks the library, and the interrupted run latches. Admin review |
| Long execute run blocks manual ranking | UX delay | Bounded by limits. Banner (§9.2) |
| Two Cleanarr instances share one database | The semaphore and in-process locks do not cover the second process | Not supported. Document it. Optional partial unique index (§7.4). A database lease is a future option |
| SQLite busy during lease or audit writes | Attempt refused or blocked | Fails closed: a refusal or `AuditUnavailable`, which latches |
| Clock jumps | Cool-down or freshness misjudged | A future last-start skips. Future-dated data is a veto (existing). Never shortens the gap |
| Downgrade after automated rows exist | `/deletions` fails to parse `Automated` | Upgrade note. Accept: forward-only |
| Season candidates (item 6) entering the series preview | Automation deletes less than a whole series, or a wrong unit | D20. Automation refuses any non-series candidate. Item 6 integration test before PR 4 |
| TV bulk delete acts on cached ranks (README defect 5) | A manual TV bulk delete runs against a stale preview while automation reads a fresh one | The reload fix is a precondition of PR 4 (§4.6). Per-item revalidation already guards each delete |
| Bugs in the new planner or runner | Wrong items or too many | Dry-run period before PR 4. Prefix-of-preview invariant. Hard caps. Every attempt still goes through full revalidation |

## 20. Open decisions for the owner

| # | Question | Recommendation |
|---|---|---|
| O1 | Add the partial unique index on pending rows (§7.4) as a second-process defense? (The per-target lock is settled by X5: D21.) | No for now, because it changes manual retry after a crash. |
| O2 | When `Automation:AllowExecution` is pinned at startup, should a configuration reload be able to turn it **off** (never on)? | No. Keep one rule: restart to change. The UI kill switch is the fast off. |
| O3 | Require an acknowledged dry-run, with the same limits and within 7 days, before `Execute` can be selected? | Yes. It is cheap and makes the staged rollout part of the product. |
| O4 | Does a ranking-policy change stop execution until the automation policy is re-saved (`ApprovedRankingPolicyVersion`)? Should protection-rule deactivation do the same? | Policy: yes. Rule deactivation: no, but show it on `/automation`. |
| O5 | Should unresolved attempts block the whole library, or only the affected item? | Whole library. Ambiguity means something went wrong, and the set is tiny. X4 settles that unresolved attempts block automation, but not whether the block covers the library or only the item, so this stays open. |
| O6 | Limit ceilings and defaults (`MaxItemsPerRun` 1-20, default 1; gap at least 6 h, default 24 h; `MaxBytesPerRun` ceiling 50 TiB with no default; constants in §6.1; `DeletionTargetLocks.WaitTimeout` 30 s)? | As stated. Revisit after the dry-run period. |
| O7 | Anti-churn scope: deleted for ever, or for N days? Does a `ConfirmedDeleted` review count? | For ever. Yes, it counts. |
| O8 | External notifications (webhook or push) for executed runs and latches? | Settled by design 10 ([`10-automation-notifications.md`](10-automation-notifications.md)), which shipped Telegram and webhook notifications. |
| O9 | May PRs 2 and 3 land before items 6 and 7, ahead of their place in the merged sequence? (Execution relative to item 7 is settled by X6: single-path mode only, refused in volume mode, D22.) | Allowed but not needed. X4 makes whichever of 06 PR 4 and 08 PR 2 lands second reconcile the audit schema. 08 PR 3 always adds the volume-mode refusal (this design owns it, 07 §3.10); if 07 has not landed, the refusal is a no-op until 07 PR 2 wires it to its volume configuration (§3). Either order is safe. Default: the merged sequence. |
| O10 | An allowed time-of-day window for execute runs? | Not in the first execution release. The gap is enough. |
| O11 | A manual "execute automation now" button? | No. Bulk delete already covers confirmed deletion. |
| O12 | Do manual dry-runs need a clean, fresh ranking (as designed), or may they run on any completed ranking? | Clean and fresh, so dry-run results predict what execute would do. |
| O13 | Accept design 04's ask that, while its rule is on, automation require the ranking's coverage read and the deletion-time read to agree (§7.5)? | Yes, as a precondition of automating TV with the rule on. It only adds refusals and narrows the lag window (04 G1). |

The cross-cutting decisions in [`README.md`](README.md) settle what were open here: the lock choice in O1 (X5), the
execution-before-item-7 part of O9 (X6), the clean-ranking definition (X3), and the unresolved-attempt set and review
resolutions (X4).

## 21. Out of scope and interactions

- **Item 6, season cleanup:** automation reads only whole-series candidates (D20). Season attempts share the series
  revalidator (X1) and the series lock key (D21), and their unresolved rows block TV automation (D11). Automating seasons
  would need its own mode or flag on `TvAutomationPolicies`, season-specific checks on top of the shared series
  revalidator, an automated variant of design 06's `ExecuteStepsAsync`, and its own anti-churn key. `ExecuteStepsAsync`
  cannot be used unchanged, because it calls `IDeletionSessionGate`; the variant would run on the same auditor core
  (lock, `ILiveDeletionAttempts`, step model) and pass a lease in the gate slot, as `ExecuteAutomatedAsync` does. It would be designed after item 6.
- **Item 7, multi-volume storage:** automation v1 runs only in single-path storage mode, and every non-`Off` policy is
  refused at save and at run time in volume mode (D22, §12.5). Per-volume-group automation (per-group targets,
  planning and re-measurement on the item's group) is a later design, owned by neither
  [`07-multi-volume-storage.md`](07-multi-volume-storage.md) nor this one.
- **Item 4, import-list protection:** while its rule is on, automation requires coverage agreement (§7.5, O13).
- **Item 3, Seerr:** request protection is enforced through the shared revalidator. Clearing Seerr records after an
  automated deletion is the same open question as for manual deletion. If it is ever built, it must be a second audited
  write, so automation would also need its result to be idempotent.
- **Multi-instance deployments, notifications, and any candidate source beyond the preview** are not part of this
  item.
