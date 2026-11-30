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

## Near term: deployment and data

### 1. Compose deployment

**Today:** the Atom `BuildDocker` target produces a container image through `PublishContainer`. There is no Compose
definition.

**Planned:**

- A sample `compose.yaml` for the web application, with a persistent volume for the SQLite database and read-only
  mounts for the movie and TV storage paths.
- Configuration through environment variables or secrets, not baked into the image. `appsettings.Development.json` stays
  out of every image.
- Documented storage-path guidance, so that `Storage:Path` and `Storage:TvPath` point at mounted media directories
  rather than `/`.

**Done when:** the README documents a supported Compose setup, and a test or CI step checks that the image starts and
fails closed without auth configuration.

### 2. Running behind a TLS reverse proxy

**Today:** `ReverseProxy:TrustedProxies` trusts `X-Forwarded-Proto`, and nothing else, from the listed proxy addresses,
so secure cookies and the scheme are correct behind a TLS proxy. Login throttling stays keyed on the connection address.
The README covers the settings briefly; full LAN proxy documentation with sample configurations is still planned.
Cleanarr must not be exposed to the internet.

**Planned:**

- Documentation for a LAN deployment behind a TLS proxy, with sample Caddy and nginx configurations.

**Not planned:** internet exposure. The single-admin login is not designed for an untrusted network, and this item does
not change that.

### 3. Seerr request history

**Today:** the read-only `Cleanarr.Seerr` client and its `/status` card exist. Nothing reads request history yet.

**Interim, no new code:** enable request tagging in Seerr, which adds the requester as a Radarr or Sonarr tag, and
protect requested items with the existing Radarr-tag and Sonarr-tag rules. Build the integration only if tags are not
enough.

**Planned, in stages:**

1. **Client, request protection, and requester context.**
   - A `Cleanarr.Seerr` client that follows the integration rules: typed options and `HttpClient`, base-URL
     normalization, simulated-HTTP tests, and no dependency on the web application or other clients.
   - Request history mapped to application-owned models and correlated through stable TMDb or TVDb identities.
   - A protection rule for items requested within a configurable window, independent for movies and TV.
   - Requester and request date shown in ranking details.
   - A `/status` card.
   - An unavailable Seerr is a source failure, never a removed protection. While a Seerr rule is enabled and Seerr is
     unreachable, deletions are refused because the veto cannot be verified.
2. **Requester watch signal (later).** A scored signal for items the requester never watched, which needs per-user
   matching of Seerr and Tautulli through the Plex account. This adds per-user activity data and is deferred until
   stage 1 is stable.

**Not yet decided:** clearing the Seerr media record after a deletion, so that the item can be requested again. It is
a second write to an external service and would have to be audited through `DeletionAuditor`. Season-level request
data becomes relevant only with item 6.

## Medium term: richer TV signals

### 4. Sonarr import-list protection (closed for now)

**Today:** not implemented. Sonarr's public API exposes list configuration but not list membership, so Cleanarr cannot
tell which series a list would add.

**Closed for now:** the only reliable membership source found is the "tag existing series" import-list option, which
needs Sonarr v5. On Sonarr v4 a guarded rule would refuse every TV deletion, so the item is closed until Sonarr v5 is
stable (see [`docs/design/04-import-list-protection.md`](docs/design/04-import-list-protection.md)). Until then, tag
the series a list adds in Sonarr and protect that tag with a Sonarr-tag rule, or use explicit TV protections. An
unresolved list must never be treated as having no members.

### 5. TV critic scoring

**Today:** TV ranking has no critic-rating rule.

**Planned:** a configurable TV critic-rating rule from TMDb or another stable source, in the independent TV policy. It
must not reuse the movie rule's settings. A missing rating is an explicit finding, not a neutral or favorable score.

## Longer term: wider cleanup scope

### 6. Per-season and per-episode TV cleanup

**Today:** a Sonarr series is one candidate, and deletion is whole-series only.

**Planned:**

- Season-level candidates first. Episode-level candidates only if seasons prove insufficient.
- New domain, application, and persistence models. A season is never coerced into a series or movie identity.
- Watch history aggregated per season, with the same rules for unresolved, truncated, and missing history.
- Revalidation, protection, and auditing equal to whole-series deletion, including the choice of file removal and
  monitoring in Sonarr.

This is the largest and riskiest TV change. It depends on the TV scoring work above being stable.

### 7. Free-space planning across several volumes

**Today:** each library measures one configured volume. Movie and TV previews are independent alternatives and are
never added together.

**Planned:** let a library span several volumes, measure each one, and allocate recommendations to the volume that holds
each item's files. A preview that could combine movie and TV savings must only count both when they free space on the
same volume.

## Last: automated cleanup

### 8. Automated cleanup execution

**Today:** recommendations are preview only. Every deletion is confirmed explicitly by the admin.

**Planned only after the items above are stable:**

- A deliberate, documented automation policy that is off by default and enabled separately for movies and TV.
- Hard limits per run, such as a maximum number of items, a maximum number of bytes, and a target free-space level that
  stops the run once reached.
- A dry-run mode that records what would have been deleted without sending any request.
- The same revalidation as manual deletion, immediately before each request, with any veto or unavailable data stopping
  that item.
- Every attempt audited, with the automation policy version recorded alongside the ranking policy version.
- Idempotent retries that cannot send a duplicate deletion.

## Not planned

- **Additional users, roles, or viewer accounts.** Cleanarr has one admin login by design.
- **Internet exposure.** See item 2.

## Changing this roadmap

When an item ships, move its description into `README.md` and `AGENTS.md` and remove it from here. When an item is
dropped, say so here with the reason, so that the README never implies it is coming.
