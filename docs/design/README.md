# Roadmap designs

Detailed implementation designs for the items in [`ROADMAP.md`](../../ROADMAP.md). Each design started as a proposal for
the owner to accept, change or reject, with open decisions listed at the end of the file. Shipped designs are kept,
marked shipped, as architecture records that list where the code differs from them, and closed designs are kept as the
record of what was considered. Item 5 is closed: references to it in other designs (its rule, migration, status card and
merge order) are historical and describe nothing that will land.

| Item | Design |
|---|---|
| 1. Compose deployment | [01-compose-deployment.md](01-compose-deployment.md) |
| 2. TLS reverse proxy | [02-reverse-proxy.md](02-reverse-proxy.md) |
| 3. Seerr request history | [03-seerr-requests.md](03-seerr-requests.md) |
| 3. Seerr stage 2 | [09-seerr-stage-2.md](09-seerr-stage-2.md) |
| 4. Sonarr import-list protection | [04-import-list-protection.md](04-import-list-protection.md) |
| 5. TV critic scoring (closed, not planned) | [05-tv-critic-scoring.md](05-tv-critic-scoring.md) |
| 6. Per-season TV cleanup | [06-season-cleanup.md](06-season-cleanup.md) |
| 7. Multi-volume storage | [07-multi-volume-storage.md](07-multi-volume-storage.md) |
| 8. Automated cleanup | [08-automated-cleanup.md](08-automated-cleanup.md) |
| 8. Automation notifications (design 08 PR 5, O8) | [10-automation-notifications.md](10-automation-notifications.md) |

## Existing defects found while designing

These exist today and are independent of any roadmap item:

1. Setting `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true` (or `DOTNET_FORWARDEDHEADERS_ENABLED`, or the
   `ForwardedHeaders_Enabled` config key) makes ASP.NET Core trust `X-Forwarded-For` from any client, which rekeys
   `LoginRateLimiter` per forged address. Fixed by design 02 PR 2: `CleanarrReverseProxyConfiguration.Validate` refuses
   all three forms at startup.
2. Fixed by design 02 PR 1: a signed-in user opening `/login` got an absolute `Location` from `Login.razor`
   (`NavigateTo` during static rendering), and `AuthenticationHostTests.Location()` hid it by folding same-host absolute
   URLs into paths. `SignedInLoginRedirectMiddleware` now redirects with a relative path, and `Location()` fails on any
   redirect that is not path-relative.
3. Fixed in the PR that added these designs: the generated workflows installed .NET 10 while `global.json` pinned a
   non-existent SDK `11.0.0`, and their empty token permissions blocked checkout of a private repository. They now
   install .NET 11, `global.json` pins `11.0.100`, and the workflows grant read access. The same PR fixed a theme race
   in `MainLayout.razor` and pointed `browser-tests.yml` at `UiTestHeadless`.
4. Fixed by design 01 PR 1: `BuildDocker` wrote its archive under `atom-publish` while `Build.yml` uploads
   `.github/publish/Cleanarr-docker`, so the Docker artifact had no archive. It now writes to the Atom publish directory.
   The same PR gave each workflow its own concurrency group and removed the DocFX jobs, which had no `docfx.json`.
5. Fixed by the standalone `fix/tv-bulk-delete-reload` PR: the TV bulk delete (`TvRanking.razor`
   `DeleteThroughRankAsync`) used cached ranks and did not reload the overview before deleting, unlike the movie page.
   It now reloads the overview, excluding series deleted in that page session, refuses with no request sent unless the
   reloaded preview is available, and names the reloaded targets in the confirmation. This satisfies design 08 PR 4's
   precondition, and design 07 PR 5 keeps only the per-group checks.
6. AGENTS.md and README still say .NET 10. Design 01 PR 1.

## Owner decisions

Recorded 2026-11-28. These override the matching open decision in each design.

- **Item 1 image source:** publish to GHCR from CI; the Compose sample pulls it (design 01 decision 1).
- **Item 3 Seerr:** build the integration (design 03, four PRs).
- **Item 4 import lists:** the owner runs Sonarr v4, so item 4 is closed as not feasible for now. Ship 04 PR 0 (tag
  guidance) and the "closed" README/ROADMAP wording from design 04; revisit when Sonarr v5 is stable. 04 PRs 1-3 are
  dropped from the merged sequence. Interactions that other designs describe for the 04 rule stay dormant.
- **Item 5 TV critic:** closed (2026-12-05). The owner decided against an MDBList integration and chose not to try
  OMDb, so 05 PRs 0-3 are dropped and section 3.4 of design 05 applies (docs only).
- **Item 1 details:** x64 image only; the Compose sample binds to loopback by default; `env_file` only, so 01 PR 5
  (file-based secrets) is dropped; agents may run the `TestDockerImage` smoke test locally, because it uses a synthetic
  test configuration and never live keys.
- **Item 2 details:** trust a fixed proxy address, not the Compose subnet; the antiforgery cookie follows the session
  cookie's Secure policy; trusting a proxy does not force `Auth:RequireSecureCookie` (the docs recommend it).
- **Item 3 details:**
  - Persist the Seerr user ID, never the display name. The ID is user activity data: it never appears in logs,
    telemetry, findings, refusal reasons or failure messages.
  - Every request except declined ones counts, including 4K and auto (watchlist) requests.
  - The default window is 90 days, measured from the latest request.
  - Season scope: a whole-series candidate is protected by a request for any of its seasons, because deleting the
    series deletes those seasons. Once item 6 exists, a season candidate is protected only by a request covering that
    season (or a whole-series request).
  - The rule may be enabled while Seerr is unconfigured, with a warning; deletions are then refused.
- **Item 3 stage 2 (2026-12-05):** build both remaining Seerr parts, the requester watch signal and clearing the Seerr
  media record after a deletion (design 09). The owner merged design 09 on 2026-12-06 with no comments, so each of its
  open decisions O1-O10 takes the design's recommendation. In particular, the requester rule's contribution is
  persisted like every other one, with fixed texts (O1), and an unmatched requester counts only in the denominator (O2).
- **Items 5-8:** every remaining open decision takes the design's recommendation, including the proposals agents made
  in design 06 (10-minute season attempt cap, `Pending -> Refused` transition, `ConditionsChanged` and
  `TimeLimitReached` categories) and design 08 (30-second lock wait, 1 GiB measurement agreement). Any can be revisited
  when that item is built.
- **Remaining item 1 and 2 decisions** (healthcheck, restart policy, base image pinning, sample location, HSTS, origin
  guard) take the design's recommendation.
- **06 PR 6a-c approved (2026-12-05):** build the three optional design 06 PR 6 items, each its own PR, in order.
- **08 PR 5 notifications (2026-12-06):** [design 10](10-automation-notifications.md) is accepted. The owner answered
  its open decisions O1-O10 with the recommendations except O2: v1 builds a Telegram channel (a bot token and a chat
  ID, sent to the same shared bot the owner's server already uses) and the generic JSON webhook, and ntfy and Apprise
  become possible later channels.
- **Recycle-bin warning approved, hardlink detection not (2026-12-05):** design 07 optional PR 7 ships the read-only
  recycle-bin warning (open decision 7). Open decision 6 stays document only, so optional PR 8 is not built.
- **Roadmap decisions (2026-12-07):** hardlink detection (design 07 open decision 6, optional PR 8) and automation
  with several storage volumes are closed, not planned: on the owner's server downloads are on a separate filesystem
  from the library, so no media file is hardlinked, and the library is one pooled filesystem that single-path mode
  measures correctly. Automated season cleanup and season-level Seerr request data are deferred until the owner has
  reviewed about a month of live automation runs. Per-episode cleanup and Sonarr import-list protection are unchanged.
- **Design docs after shipping:** keep each one, marked shipped, as an architecture record. The PR that ships an item
  updates its design to match the code.

## Cross-cutting decisions

These resolve conflicts between designs that were written in parallel. Every design follows them.

### X1. One series revalidator, shared by seasons and automation

Design 08 PR 1 extracts the Radarr and Sonarr revalidation (`RevalidateAsync`, `GetCurrentVetoesAsync`) into one
shared revalidator per library, as a pure move. It lands early, before designs 03 PR 3 and 04 PR 3, which then edit the
extracted revalidator rather than the management services. Season deletion (06) calls the series revalidator for every
series-level check, including design 03's live Seerr fetch and design 04's live list-coverage read, and adds only
season-specific checks on top. There is no second implementation of series-level revalidation.

### X2. Seasons inherit every series eligibility finding by exclusion

A season carries every series eligibility and protection finding except an explicit, named exclusion list of findings
that the season replaces with its own (for example series-level storage or recency findings that the season computes
for itself; design 06 §6.1 has the list). A
new series-level finding added by any later design is therefore inherited automatically.

### X3. Source-failure severity

Run source failures gain a severity, `Blocking` or `Informational`, in both tables: `RankingRunSourceFailureEntity`
(movies) and `TvRunFailureEntity` (TV).

- `Blocking`: the source's data was needed and is missing, stale, truncated or unverifiable for at least one rule or
  recommendation in use.
- `Informational`: the source failed but nothing in the active policy depended on it (for example Seerr failing while
  every Seerr rule is off), or a per-item condition already recorded as an explicit finding on that item (for example
  an unmapped path in design 07).
- Existing failures migrate as `Blocking`. Design 08 requires zero `Blocking` failures for the library's run, not zero
  failures. AGENTS.md states the rule when the severity ships.
- No single PR owns the field. The first PR to need it (likely 03 PR 3, 07 PR 3 or 08 PR 2) adds the column, migrates
  existing rows as `Blocking` and writes the AGENTS.md rule; later PRs only classify their own failures.

### X4. Deletion audit model shared by seasons and automation

- Outcomes: `Pending`, `Deleted`, `Incomplete` (06), `Refused`, `IdentityChanged`, `Failed`.
- `DeleteRequestSent` is true only once a destructive request (a file or record DELETE) has been sent. A season
  attempt whose only sent write was an unmonitor step has `DeleteRequestSent=false`.
- Unresolved attempts, which block automation and appear in the `/deletions` "Needs review" section, are: a stuck
  `Pending` row, any `Incomplete` row, and a `Failed` row with `DeleteRequestSent=true`, for every media kind including
  `Season`. A TV filter means `Series` and `Season`.
- Review resolutions: `ConfirmedDeleted`, `ConfirmedPartial`, `ConfirmedNotDeleted`.
- Multi-step season attempts (`ExecuteStepsAsync`) register in `ILiveDeletionAttempts` for their whole duration, so the
  attempt that is still running is never treated as stuck. A `Pending` row that is not live counts as unresolved at
  once, whatever its age.
- Whichever of design 06 PR 4 and design 08 PR 2 lands second reconciles the schema to this model.

### X5. One deletion lock

`DeletionTargetLocks` (design 08) is the only lock. It lives in the `DeletionAuditor` core, is keyed by library and
series (a season attempt and a whole-series attempt of the same series share one key; movies key by movie), and is
taken before revalidation and held until the attempt's final audit write. Manual, season and automated attempts all
take it. Contention waits up to a bounded timeout and then becomes a distinct `Busy` refusal, which is audited but is
not a veto and does not count toward automation's consecutive-refusal limit. Dry runs never take it. Design 06 has no
lock of its own.

### X6. Automation and multi-volume storage

Automation v1 (design 08) runs only in single-path storage mode. When volume mode (design 07) is configured, every
automation policy except Off is refused at save and at run time with an explicit reason. Per-volume-group automation
targets were left to a later design, owned by neither 07 nor 08 v1; the owner closed them as not planned on
2026-12-07.

### X7. Stored-policy normalization

Every new rule in a stored policy (movie, series or season) is handled per rule ID at load time: a missing known ID is
appended disabled with default settings; an unknown stored ID fails closed. Stored rows are never rewritten. Designs 05
and 06 both follow this.

### X8. Small conventions

- Enum values appended by more than one design (for example `TvRankingProgressPhase`) are assigned in merge order. No
  design hard-codes their numeric values or a phase total.
- TV failure details: `TvRanking.razor` `FailureAffects` matches by source key like the movie page, and every design
  that adds a TV source (03, 04, 05, 07) extends it; the first of them to land turns it into a switch on the source key.
  Each source uses one constant for both its failure source and its
  timestamp key.
- E2E scenario clients for optional integrations are non-required, with an unconfigured default.
- Placeholders: host names under `.example` (RFC 2606) and addresses from RFC 5737 / RFC 3849, except where an example
  must show a private LAN range.
- Shared README and AGENTS.md sentences (for example "TV critic scoring and automatic import-list protection are not
  implemented", the `/status` card count): whichever PR lands second rewrites them.

## Merged sequence

1. Done: 01 PR 1, the Docker artifact path and the .NET 11 wording in README and AGENTS.md.
2. Done: 02 PR 1, relative login redirect.
3. Done: 04 PR 0, list-tag guidance and the item-4 "closed for now" wording (docs only).
4. Done: 08 PR 1, extract shared revalidators and add `DeletionTargetLocks` and `ILiveDeletionAttempts` (X1, X4, X5).
5. Done: 02 PR 2, trusted-proxy scheme and the forwarded-headers refusal.
6. Done: 01 PR 2 smoke test, which also asserts the `DOTNET_RUNNING_IN_CONTAINER=true` that 01 PR 3 relies on. Done:
   01 PR 3, container root-mount guard.
7. Done: 01 PR 4 Compose sample (ships item 1). The sample still loads a local `BuildDocker` archive: the GHCR publish
   step from the item 1 owner decision is not built yet. Done: 02 PR 3 proxy docs (ships item 2).
8. 03 PRs 1-4 (Seerr). Done: 03 PR 1, the `Cleanarr.Seerr` client and `/status` card; 03 PR 2, the domain models, policy fields and persistence; 03 PR 3, gathering, deletion revalidation, the settings toggles and the X3 severity column; 03 PR 4, requester context in ranking details and the docs (ships item 3 stage 1). 04 PRs 1-3 are dropped while item 4 is closed (see Owner decisions); if they return, they run
   in parallel with 03, and the second to merge rebases its TV policy migration and, if the other added it, drops its
   own X3 severity migration. The severity column covers both `RankingRunSourceFailureEntity` and `TvRunFailureEntity`.
9. Dropped: 05 PRs 0-3. Item 5 is closed (see Owner decisions); the closing docs PR moved it to "Not planned".
10. 06 PRs 1-5, then optional 6a-c. Done: 06 PR 1, read-only season source data from Sonarr and Tautulli; 06 PR 2,
    preview-only season ranking (season models, watch attribution with the numbering check, policy fields and season
    snapshot tables, and the read-only Seasons table); 06 PR 3, the Season protection kind (series and season vetoes,
    settings and "Protect season"), the season preview with its disjointness guard and the Whole series / Seasons
    toggle, and the 06-D17 changed-series exclusion in the single-path, per-volume and season previews, with the season
    preview withheld in volume mode; 06 PR 4, the audit and Sonarr write foundation with no UI trigger (the stepped
    audit model and `ExecuteStepsAsync`, the Sonarr file-delete and monitor writes, the X4 reconciliation with
    `Incomplete` and `Season`, and the `/deletions` display of season attempts); 06 PR 5, single-row season deletion
    (`SonarrSeasonManagementService` on the shared series revalidator's new season entry point, the read-only preflight,
    `SeasonDeleteDialog`, the season row delete and "Delete remaining files"; differences from the design are listed
    under PR 5 in design 06); 06 PR 6a, bulk season deletion through rank in the season preview (`SeasonBulkDeletion`
    and `SeasonBulkDeleteDialog`, one season service attempt per season with the 11.8 stop rule); 06 PR 6b,
    `SeasonCandidatesInActiveSeries` (D14: the continuing veto and series-wide graces stop reaching seasons, replaced by
    the season graces, `season-latest` and `season-has-unaired`; details under PR 6 in design 06); 06 PR 6c, the
    targeted Tautulli watch recheck before a season deletion (O5, resolved in design 06). All optional PR 6 items are
    done.
11. 07 PRs 1-6, after 01 PR 3. Done: 07 PRs 1-6 (ships item 7). 07 PR 1, volume identity and the shared `StorageVolumeMeasurer`; 07 PR 2,
    storage layout configuration and startup validation, with volume mode withholding every preview; 07 PR 3, Radarr
    and Sonarr paths, allocation during movie and TV runs, and the `AddMultiVolumeStorage` migration (fingerprints,
    allocations, and the volume measurement tables PR 4 writes); 07 PR 4, the measurement-set service with timeouts,
    per-volume recommendations in both workflows (`PerVolume`), per-volume run records, the TV per-volume `Storage`
    failures, and fixed text for the legacy movie `Storage` failure. Design 06 PR 3 has since applied the 06-D17
    exclusion to the TV volume branch and withholds the season preview in volume mode, because 07 PR 4 landed first. 08 PR 3 wires
    `IVolumeModeIndicator` to the registered `StorageLayout`. 07 PR 5, the per-volume cards on both ranking pages with
    each group's own delete-through-rank and its per-group checks, the Volume column, the run volume tables, the TV
    `FailureAffects` cases for `Storage` and `StorageAllocation`, and the `MultiVolume` E2E scenario (differences from
    the design are listed under PR 5 in design 07). 07 PR 6, `IStorageOverviewService` and the read-only `/storage` page
    with the same-group movie plus TV projection, and the documentation (differences are listed under PR 6 in design
    07; the `/storage` link from the TV page is a follow-up).
12. Done: 08 PR 2 (persistence, domain models, and the deletion review flow). Done: 08 PR 3 (dry run: the dry-run
    runner, scheduler integration, startup sweep, cool-down, kill switch, `/automation` pages, and
    `IVolumeModeIndicator` wired to the registered `StorageLayout`).
13. Done: 08 PR 4 (execution behind the per-library Execute policy and the `Automation:AllowExecution` master switch,
    with X3-X6 in place; ships item 8). Differences from the design are listed under PR 4 in design 08.
14. Done: 09 PRs 1-4 (Seerr stage 2): PR 1, the Seerr and Tautulli user reads; PR 2, the requester watch signal;
    PR 3, the clearing foundation, which built on 08 PR 4 because both change `DeletionAuditor` and the automated
    path; PR 4, the clearing switch, its wiring into the delete paths, and the `/deletions` and `/status` lines
    (ships item 3).
15. 08 PR 5, notifications ([design 10](10-automation-notifications.md), accepted 2026-12-06). Its three PRs land in
    order: PR 1, the Telegram and webhook clients and configuration; PR 2, events, dispatcher and persistence; PR 3,
    the settings tab and documentation. 08 PR 4 has shipped, so nothing blocks PR 1.
