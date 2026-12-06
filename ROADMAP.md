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

### 3. Seerr request history: what remains

**Today:** stage 1 has shipped. The read-only Seerr client, its `/status` card, request protection for movies and
whole series, and the requester and request date in ranking details are described in [`README.md`](README.md) and
[`AGENTS.md`](AGENTS.md). The requester watch signal from design 09 has shipped too: a scored rule, off by default,
for movies and whole series, which adds cleanup pressure when the people who requested an item in Seerr have not
played it. Seerr and Tautulli users are matched through their Plex account, and per-user data stays in memory for one
ranking run.

**In progress (design 09, approved 2026-12-05):** the remaining part, designed in
[`docs/design/09-seerr-stage-2.md`](docs/design/09-seerr-stage-2.md):

- Clearing the Seerr media record after a confirmed movie or whole-series deletion, opt-in per library and audited
  through `DeletionAuditor` as a follow-up step. Season deletions never clear. The foundation (design 09 PR 3) is in
  place: the Seerr client's one write, the audited follow-up step and its table, and the policy flag, which cannot be
  turned on yet. The settings switch, the wiring in the delete paths and the `/deletions` display follow in PR 4.

**Not yet decided:** season-level request data could later feed Season protections, now that seasons can be deleted
one at a time.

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

**Done:** the recycle-bin half. The ranking pages and `/storage` warn when Radarr's or Sonarr's recycle bin is set, or
when the setting cannot be read (design 07 optional PR 7). The warning changes no preview.

**Not yet decided:** detecting hardlinked files, which still free no space while another link remains. The README
documents it as a limitation of the storage previews (design 07 open decision 6, optional PR 8).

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
switch (see the README). These extensions would each need their own design first.

### Automation notifications

**Today:** not implemented. Visibility comes from `/automation`, the layout banners, `/deletions`, logs and metrics.

**Planned (design 10, accepted 2026-12-06):** notify the admin through a Telegram bot or a generic JSON webhook when an
automation run deletes something, stops or is interrupted, when automation is paused or resumed, and when a deletion
attempt needs review, designed in
[`docs/design/10-automation-notifications.md`](docs/design/10-automation-notifications.md). Nothing is built yet.
Media titles are never sent unless both a configuration switch and a settings toggle allow them. Other channels, such
as ntfy or Apprise, may follow later.

### Not yet decided: automation with several storage volumes

Per-volume-group automation. Today automation runs only in single-path storage mode and is refused when volumes are
configured. It would need a per-group target in the automation policy, planning and re-measurement on each item's own
volume group, and a rule for movie and TV targets that share a group.

### Not yet decided: automated season cleanup

Automating season candidates. Today seasons are deleted only one at a time after explicit confirmation, and automation
acts only on whole series. It would need its own opt-in on the TV automation policy, an automated variant of the
step-by-step season attempt with the run's lease in place of the session check, and its own anti-churn key.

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
