# Roadmap

This roadmap lists work that is **planned but not implemented**. Nothing here is available yet. See
[`README.md`](README.md) for what Cleanarr does today and [`AGENTS.md`](AGENTS.md) for the safety rules every item must
follow.

The order reflects risk as much as value. Items that only add data or protection come first. Items that widen what
Cleanarr can delete come later and depend on the earlier ones. Automated cleanup comes last.

## Guiding constraints

Every roadmap item must keep these existing guarantees:

- Missing, stale, or ambiguous data is never treated as permission to clean up.
- Protection rules are hard vetoes, and they are revalidated immediately before each deletion.
- Every destructive request goes through `DeletionAuditor` and the Radarr or Sonarr managed APIs.
- Movies and TV keep independent policies, protections, identities, and storage previews.
- New cleanup behavior defaults to preview only.

## Near term: data

### 3. Seerr request history: what remains

**Today:** stage 1 has shipped. The read-only Seerr client, its `/status` card, request protection for movies and
whole series, and the requester and request date in ranking details are described in [`README.md`](README.md) and
[`AGENTS.md`](AGENTS.md).

**Planned (later):** a requester watch signal, a scored signal for items the requester never watched. It needs per-user
matching of Seerr and Tautulli through the Plex account, adds per-user activity data, and waits until request
protection has been in use for a while.

**Not yet decided:** clearing the Seerr media record after a deletion, so that the item can be requested again. It is
a second write to an external service and would have to be audited through `DeletionAuditor`. Season-level request
data could later feed Season protections, now that seasons can be deleted one at a time.

## Medium term: richer TV signals

### 4. Sonarr import-list protection (closed for now)

**Today:** not implemented. Sonarr's public API exposes list configuration but not list membership, so Cleanarr cannot
tell which series a list would add.

**Closed for now:** the only reliable membership source found is the "tag existing series" import-list option, which
needs Sonarr v5. On Sonarr v4 a guarded rule would refuse every TV deletion, so the item is closed until Sonarr v5 is
stable (see [`docs/design/04-import-list-protection.md`](docs/design/04-import-list-protection.md)). Until then, tag
the series a list adds in Sonarr and protect that tag with a Sonarr-tag rule, or use explicit TV protections. An
unresolved list must never be treated as having no members.

### Not yet decided: deletions that may free no space

Detect hardlinked or recycle-bin deletions that may free no space. Today the README documents both as limitations of
the storage previews.

## Longer term: wider cleanup scope

### 6. Per-episode TV cleanup

**Today:** seasons can be ranked, previewed, protected, and deleted one at a time from their rows (see the README).
Episodes are never candidates, and there is no bulk season deletion.

**Not yet decided:** episode-level candidates, only if seasons prove insufficient. The TV run records aggregate season
diagnostics to decide it. Reconsider if, over at least two monthly reviews, a large share of otherwise eligible TV bytes
(about 25% or more) sits in single-season or `daily` series, or in seasons whose plays fall almost all in a few
episodes. An episode file would be the unit, matched to watch activity through episode TVDb IDs rather than numbering,
with the same step-by-step audit as season deletion.

## Last: automated cleanup

### 8. Automated cleanup execution

**Today:** recommendations are preview only. Every deletion is confirmed explicitly by the admin. Automated cleanup
ships as a dry run only: a versioned per-library policy (Off or Dry run) with item, byte and free-space limits, a
persisted cool-down, a kill switch, and runs that revalidate each planned item and record what would be deleted without
sending any request. It runs only in single-path storage mode.

**Planned (execution) only after the dry-run period:**

- An Execute mode on the same policy, enabled separately for movies and TV, that also needs a configuration master
  switch, with the dry run's limits re-measured after each deletion and latching stops when space is not reclaimed.
- The same revalidation as manual deletion, immediately before each request, with any veto or unavailable data stopping
  that item.
- Every attempt audited, with the automation policy version recorded alongside the ranking policy version.
- Idempotent retries that cannot send a duplicate deletion.

### Not yet decided: automation notifications

Notify the admin (by webhook, ntfy or Apprise) when an automation run deletes something, stops or is interrupted,
when automation is paused or resumed, and when a deletion attempt needs review. A design is under review
([`docs/design/10-automation-notifications.md`](docs/design/10-automation-notifications.md)); nothing is built until
the owner accepts it. Today visibility comes from `/automation`, the layout banners, `/deletions`, logs and metrics.

## Not planned

- **Additional users, roles, or viewer accounts.** Cleanarr has one admin login by design.
- **TV critic scoring (former item 5).** No stable source the owner accepts gives critic scores for whole series:
  TMDb and Sonarr carry none, and the owner decided against an MDBList or OMDb integration. The TMDb audience rating
  remains the TV rating signal. See [`docs/design/05-tv-critic-scoring.md`](docs/design/05-tv-critic-scoring.md).
- **Internet exposure.** The single-admin login is not designed for an untrusted network, and a TLS reverse proxy on
  the LAN does not change that. See the warning in [`README.md`](README.md).

## Changing this roadmap

When an item ships, move its description into `README.md` and `AGENTS.md` and remove it from here. When an item is
dropped, say so here with the reason, so that the README never implies it is coming.
