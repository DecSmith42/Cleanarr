# Roadmap

This roadmap lists work that is **planned but not implemented**. Nothing here is available yet. See
[`README.md`](README.md) for what Cleanarr does today and [`AGENTS.md`](AGENTS.md) for the safety rules every item must
follow.

The order reflects risk as much as value. Items that only add data or protection come first. Items that widen what
Cleanarr can delete come later and depend on the earlier ones. Automated cleanup of movies and whole series has shipped
(see the README); what would widen it comes last.

## Guiding constraints

Every roadmap item must keep these existing guarantees:

- Missing, stale, or ambiguous data is never treated as permission to clean up.
- Protection rules are hard vetoes, and they are revalidated immediately before each deletion.
- Every destructive request goes through `DeletionAuditor` and the Radarr or Sonarr managed APIs.
- Movies and TV keep independent policies, protections, identities, and storage previews.
- New cleanup behavior defaults to preview only.

## Near term: data

### Not yet decided: season-level Seerr request data

Season-level request data could feed Season protections, now that seasons can be deleted one at a time. Today season
candidates have no requester rule, a request for any season protects every season of that series, and season
deletions never clear a Seerr record.

**Deferred (owner decision, 2026-12-07):** decided together with automated season cleanup, once the owner has reviewed
about a month of live automation runs.

## Medium term: richer TV signals

### 4. Sonarr import-list protection (closed for now)

**Today:** not implemented. Sonarr's public API exposes list configuration but not list membership, so Cleanarr cannot
tell which series a list would add.

**Closed for now:** the only reliable membership source found is the "tag existing series" import-list option, which
needs Sonarr v5. On Sonarr v4 a guarded rule would refuse every TV deletion, so the item is closed until Sonarr v5 is
stable (see [`docs/design/04-import-list-protection.md`](docs/design/04-import-list-protection.md)). Until then, tag
the series a list adds in Sonarr and protect that tag with a Sonarr-tag rule, or use explicit TV protections. An
unresolved list must never be treated as having no members.

## Longer term: wider cleanup scope

### 6. Per-episode TV cleanup

**Today:** seasons can be ranked, previewed, protected, and deleted from their rows or through a rank of the season
preview, one season per attempt, including seasons of continuing or recently aired series when that setting is on (see
the README). Each season attempt rechecks Tautulli for plays of that season since the ranking, and for one in progress,
first. Episodes are never candidates.

**Not yet decided:** episode-level candidates, only if seasons prove insufficient. The TV run records aggregate season
diagnostics to decide it. Reconsider if, over at least two monthly reviews, a large share of otherwise eligible TV bytes
(about 25% or more) sits in single-season or `daily` series, or in seasons whose plays fall almost all in a few
episodes. An episode file would be the unit, matched to watch activity through episode TVDb IDs rather than numbering,
with the same step-by-step audit as season deletion.

## Last: wider automated cleanup

Automated cleanup of movies and whole series ships behind a per-library Execute policy and a configuration master
switch (see the README). This extension would need its own design first.

### Not yet decided: automated season cleanup

Automating season candidates. Today seasons are deleted only one at a time after explicit confirmation, and automation
acts only on whole series. It would need its own opt-in on the TV automation policy, an automated variant of the
step-by-step season attempt with the run's lease in place of the session check, and its own anti-churn key.

**Deferred (owner decision, 2026-12-07):** until the owner has reviewed about a month of live automation runs. The TV
ranking run already records aggregate season diagnostics to inform it.

## Not planned

- **Additional users, roles, or viewer accounts.** Cleanarr has one admin login by design.
- **TV critic scoring (former item 5).** No stable source the owner accepts gives critic scores for whole series:
  TMDb and Sonarr carry none, and the owner decided against an MDBList or OMDb integration. The TMDb audience rating
  remains the TV rating signal. See [`docs/design/05-tv-critic-scoring.md`](docs/design/05-tv-critic-scoring.md).
- **Internet exposure.** The single-admin login is not designed for an untrusted network, and a TLS reverse proxy on
  the LAN does not change that. See the warning in [`README.md`](README.md).
- **Hardlink detection (design 07 open decision 6, optional PR 8).** Closed on 2026-12-07. On the owner's server,
  downloads sit on a separate filesystem from the media library, so imports are copies and no media file is
  hardlinked. Detection would also need every library tree mounted read-only into Cleanarr. The README still documents
  hardlinked files as a limitation of the storage previews, because other setups may have them. The recycle-bin half
  of "deletions that may free no space" has shipped as a warning (see the README).
- **Automation with several storage volumes.** Closed on 2026-12-07. The owner's library is one pooled filesystem,
  measured correctly in single-path storage mode. Automation stays refused when volumes are configured, as the README
  describes.

## Changing this roadmap

When an item ships, move its description into `README.md` and `AGENTS.md` and remove it from here. When an item is
dropped, say so here with the reason, so that the README never implies it is coming.
