# Cleanarr

Cleanarr is an ASP.NET Core and Blazor application for identifying movie and whole-TV-series cleanup candidates. It
combines Radarr and Sonarr inventory, Tautulli viewing activity, and TMDb metadata to produce explainable rankings and
preview-only storage recommendations. Movies and TV have independent policies, protections, and ranking histories.

> [!IMPORTANT]
> Cleanarr is in early development. Recommendations are previews. Automated cleanup deletes nothing unless both a
> library's automation policy is in Execute mode and the host configuration sets `Automation:AllowExecution=true`;
> otherwise it runs only as a dry run, which records what it would delete and sends nothing. The ranking pages offer
> explicit, confirmed Radarr and Sonarr actions that delete selected movie or whole-series records and their media
> files, or season files, one season per attempt. Per-episode deletion is not supported.

> [!WARNING]
> Cleanarr requires a single-admin login, and it still must not be exposed to the internet. It can delete media, and on
> plain HTTP, including on a LAN, the password and session cookie travel in clear. A TLS reverse proxy encrypts the
> browser's side of that on the LAN; the proxy's own hop to Cleanarr stays HTTP. It does not make internet exposure safe.

## Current capabilities

- Require a single-admin login for every page and for the live Blazor connection, with sign-out on every device at once.
- Read Radarr movie inventory and one year of Tautulli movie history.
- Correlate ranking data through stable TMDb and IMDb identities, with cached mappings and conservative fallback handling.
- Enrich movies with TMDb details, credits, people, and production-company metadata.
- Rank released movies using configurable critic rating, audience rating, watch recency, total plays, distinct viewers,
  date added, and bounded storage-impact rules.
- Explain every rule's weighted contribution to a movie's cleanup score.
- Protect movies through hard-veto allowlists for movies, people and roles, production companies, Radarr tags, enabled
  Radarr import lists, and manual entries.
- Review directors and top-billed cast in ranking details and add a movie or person/role directly to the protected list.
- Exclude unreleased, recently released, recently added, unresolved, ambiguous, or stale/incomplete movies according to
  the active policy.
- Recalculate rankings manually or on a schedule and persist immutable policy versions, runs, snapshots, findings, and
  identity mappings in SQLite.
- Show the current ranking phase and item progress while a manual ranking run is in progress.
- Preview the smallest ranked candidate set needed to restore a configured free-space buffer.
- Explicitly delete one selected movie record and its files through Radarr after confirming the destructive action.
- Explicitly delete one selected whole-series record and all its episode files through Sonarr after confirmation.
- Record every confirmed deletion attempt, including refused ones, in a persisted audit trail shown on the deletion
  history page, and record your review of any attempt whose outcome is unknown or may have been applied.
- Check Radarr, Sonarr, Plex, and Tautulli independently on the service-status page, and Seerr when it is configured.
- Rank each Sonarr series as one candidate, including all its locally stored seasons, episodes, and specials.
- Optionally rank each season of each series for review, with its own scores, owned files, and watch activity, and
  preview seasons as an alternative to the whole-series preview.
- Delete one season's files from its row, after confirming in a dialog that asks what to do with monitoring, with a
  step-by-step audit entry and a "Delete remaining files" retry when an attempt stopped part-way.
- Protect a single season. A season protection also blocks deleting the whole series, which would delete that season.
- Aggregate episode plays and distinct viewers across a show, with series-level TMDb ratings, creators, cast, and companies.
- Configure separate TV scoring weights, normalization caps, grace periods, and hard-veto protections.
- Protect continuing shows by default and protect whole shows when episodes recently aired or files were recently added.
- Optionally let seasons of continuing or recently aired shows be season candidates, with the latest season and any
  season with an unaired episode still protected.
- Optionally protect movies and whole series requested in Seerr within a configurable window, and see the latest
  request date, requester and request count in the ranking details.
- Optionally add cleanup pressure to movies and whole series that the people who requested them in Seerr have not
  played, matched to Tautulli through their Plex accounts.
- Optionally clear a movie's or whole series' Seerr media record after Cleanarr deletes it, so it can be requested again.
- Preview TV storage recommendations against a separately configured storage volume.
- Optionally spread the libraries over several storage volumes: each movie and series is assigned to a volume at
  ranking time, each volume gets its own preview, and the storage page shows every volume with both libraries' previews.
- Warn on the ranking pages and the storage page when Radarr's or Sonarr's recycle bin is set, so a deletion may not
  free space until the bin is emptied, or when Cleanarr cannot read that setting.
- Automated cleanup on a schedule, within hard limits per run: as a dry run, which records what would be deleted and
  deletes nothing, or, once you enable execution, deleting recommended movies and whole series through the same checks
  as a confirmed deletion. Each library has its own versioned automation policy, Off by default; execution also needs
  a master switch in the host configuration, off by default.
- Optionally send automation notifications to a Telegram chat, a JSON webhook, or both: deletions, runs that need a
  look, interrupted runs, pauses and resumes, and deletion attempts that need review. Channels come only from the host
  configuration; the settings tab chooses the events, sends a test and shows the delivery history.

## Pages

| Route | Purpose |
|---|---|
| `/` | Product overview |
| `/status` | Independent Radarr, Sonarr, Plex, and Tautulli health checks, plus an optional Seerr check |
| `/ranking/movies` | Movie ranking, credits, protection actions, preview recommendations, a Radarr recycle-bin warning, and confirmed Radarr deletion |
| `/ranking/tv` | Whole-series TV ranking, explanations, protection actions, whole-series or season preview recommendations, a Sonarr recycle-bin warning, confirmed Sonarr deletion (whole series, or seasons through a rank of the season preview), and season rows with Protect season and a confirmed season delete action |
| `/storage` | Read-only storage overview: each library's free space and preview, or, with several volumes, every volume with its movie and TV previews and their combined projection on the same volume, with both recycle-bin warnings |
| `/deletions` | Audit trail of the most recent movie, series and season deletion attempts, with what happened to the item's Seerr record when it was cleared, and a Needs review section for attempts whose outcome is unknown |
| `/automation` | Automation status and blockers per library, Pause all automation / Resume, Run dry-run now, Acknowledge for runs that stopped execution, and run history |
| `/automation/runs/{id}` | One automation run: what it was pinned to, why it stopped, and what each item did or would have done; a dry run can be acknowledged here |
| `/settings` | Settings, one tab per policy. Each tab has its own route, so a link or a reload opens the same tab: `/settings/movies` (movie scoring weights, grace periods, storage policy, and protection rules; `/settings` opens this tab), `/settings/tv` (independent TV scoring policy, normalization caps, season candidates, and protection rules), `/settings/automation/movies` and `/settings/automation/tv` (each library's automation policy: mode, Off, Dry run or Execute, limits, target, and version history), and `/settings/notifications` (whether each notification channel is configured, which events are sent, media titles, a test send, and the delivery history) |
| `/login` | Single-admin sign-in; the only page, with the error page, that opens without a session |

Existing `/ranking` links remain an alias for the movie ranking page. The old settings routes redirect to their tab:
`/ranking/settings` and `/ranking/movies/settings` to `/settings/movies`, `/ranking/tv/settings` to `/settings/tv`, and
`/automation/settings/movies` and `/automation/settings/tv` to the matching automation tab.

Each settings tab saves on its own, and every save creates a new version. A tab shows only its own settings; switching
to another tab, or following any other link in the app, while a tab has unsaved changes asks whether to discard them. On
a phone a **Settings section** select replaces the tab bar.

## Ranking behavior

- A higher score means a stronger cleanup candidate.
- All built-in rules are enabled with weight `1` by default, except the requester rule below, which is off. Saving
  settings creates a new immutable policy version.
- Distinct-viewer breadth and repeat plays are separate factors.
- Missing or stale required watch, identity, credit, release, or storage data never grants cleanup permission.
- Tautulli movie history that cannot be matched to a stable identity is not treated as zero plays. Every library movie
  it could belong to, by TMDb/IMDb ID when the Plex GUID carries one, otherwise by title (including Radarr's original
  and alternate titles) within a year, is protected for unavailable watch data, and the run records a Tautulli failure
  listing those movies. "No plays in lookback" means no plays in the complete lookback window, not never watched.
- The movie added date, used by the recently-added grace period and the time-since-added rule, is the later of when the
  movie was added to Radarr and when its current file was imported. An unknown import date protects the movie.
- Movie, person, company, Radarr-tag, and enabled Radarr import-list protections override ordinary scoring. Import-list
  protection is enabled by default and can be disabled in ranking settings.
- If import-list protection is enabled but Radarr cannot report list membership, the run records that source failure and
  protects movies whose membership is unknown rather than recommending them.
- Seerr request protection is off by default. When it is on (in ranking settings, with a request window of 1 to 3650
  days, 90 by default), a movie whose latest Seerr request falls inside the window is protected. Every request except a
  declined one counts, including 4K and automatic requests. The rule is part of the policy version. While it is on, a
  Seerr outage, or a Seerr that is not configured, protects every movie and refuses every deletion; the settings page
  warns when Seerr is not configured. Deletion re-reads Seerr for the window immediately before each request, so a
  request made after the last ranking still refuses it. Requests for blocklisted media are not returned by Seerr and do
  not protect anything.
- When Seerr is configured, or the request rule needed it, each movie's ranking details show its Seerr requests: "No Seerr requests.", or the latest
  request date, who made it and how many counted requests there are. The requester is the Seerr display name, or
  "Seerr user #id" when that name is blank or an email address. Names are kept in memory only, never stored, so after a
  restart the details show the date and count and say the requester is shown after the next ranking run. If the run
  could not read Seerr, the details say request history was unavailable.
- The **Requester has not watched** rule is off by default; turn it on, and set its weight, in the ranking settings'
  rule list. It adds cleanup pressure when the people who requested a movie in Seerr have not played it. Its value is
  the share of the movie's requesters who have not watched it, from 0 to 1, so it only ever adds pressure: a movie
  nobody requested scores 0, the same as one every requester watched. Requesters are the distinct Seerr users behind
  the movie's counted requests (every request except a declined one, of any age). Each requester is matched to a
  Tautulli user through the Plex account linked in Seerr, never by name or email, and counts as **not watched** only
  when all of these hold:
  - they have no play of the movie in the watch lookback window (any play in the window counts as watched, even one
    before the request);
  - their earliest request is inside the lookback window;
  - their latest request is older than the **Minimum request age** (0 to 3650 days, 30 by default; a setting next to
    the rule, saved with the policy version).

  A requester who cannot be matched (no Plex account linked in Seerr, a Plex account shared by two Seerr users, not in
  Tautulli, or a Tautulli user whose history is not kept), whose request predates the window, or whose request is too
  recent counts as having watched, so it lowers the value and never raises it. The score breakdown explains the value
  with one of a fixed set of sentences that name nobody and contain no counts or dates. If Seerr request history or the
  movie's watch data is unavailable, the movie has insufficient data and is not ranked. If either user list cannot be
  read, every movie with a request has insufficient data, while a movie with no request still scores 0; the run
  records the failure, and the ranking page lists the movies it affected. A requested movie with a play in the window
  that Tautulli recorded with no user, or under its built-in Local user (unauthenticated sessions), has insufficient
  data too, because that play could be a requester's; the run records it under the Tautulli user list. While the rule is on, a Seerr that is not
  configured leaves every movie with insufficient data, and the settings page warns. Each user list is read once
  per run, only while the rule is on, and kept in memory for that run only. The rule's value is stored with the
  ranking like every other rule, so with one requester it shows whether that Seerr user played the movie; nothing else
  about requesters or their plays is stored, logged, or shown. The deletion audit trail leaves the rule out entirely:
  the audited score and breakdown are the ranked ones without the requester rule's contribution.
- Ranking and storage selection are separate: ranking orders eligible movies, then selection stops after the configured
  free-space buffer would be reached.
- Scheduled and manual runs are serialized. A scheduled run is skipped rather than queued when another run is active.
- Recommendations are previews only and never trigger deletion. Separate movie and whole-series delete actions
  require confirmation, revalidate stable identities, and immediately before each request re-check current eligibility
  and protection rules against live Radarr/Sonarr data. A protected or ineligible item, or one whose protection cannot be
  verified (for example stale ranking data or an unavailable import list), is refused and nothing is deleted.
- Every deletion attempt is audited in SQLite: the Radarr/Sonarr ID and stable TMDb/TVDb IDs, title, single-row or bulk
  action, UTC time, the latest ranking's run, policy version, score, and weighted contributions (both leave out the
  requester rule, so the audited score is the sum of the audited contributions), the policy version used
  for revalidation, and the outcome (deleted, refused with its reasons, identity changed, or failed with a coarse error
  category). Raw error text, URLs, and keys are never stored. The audit entry is saved before the delete request is
  sent; if it cannot be saved, the deletion is blocked. If the result of a sent request cannot be recorded, the entry
  stays pending, meaning the item may have been deleted.
- Attempts whose outcome Cleanarr cannot know appear in a **Needs review** section at the top of `/deletions`, and a
  banner on every page links to it while any remain:
  - **Pending:** the delete request was sent, or about to be sent, and its result was never recorded, for example
    because Cleanarr stopped or the database write failed. A delete that is still in progress is not listed.
  - **Failed after sending:** the request was sent and then failed or timed out, so Radarr or Sonarr may still have
    applied it.

  Each entry says whether Radarr or Sonarr still has the record ("could not check" when it cannot be read). Check
  Radarr or Sonarr yourself, then choose **Confirm deleted**, **Confirm partly deleted** or **Confirm not deleted**. A
  review is added beside the audit entry, which keeps the outcome Cleanarr recorded. It retries nothing, and the
  section lists every unresolved attempt however old, even ones beyond the 200 rows the history table shows.
- **Upgrade note:** pending and failed-after-sending attempts recorded by earlier versions appear in Needs review, and
  raise the banner, straight after upgrading. Review each one once.
- A season attempt's entry shows "Sonarr #id, season N", the monitoring choice, a step summary such as "Unmonitored 12 episodes; deleted 3
  of 5 files; 1 failed; 1 not attempted", what Sonarr reported afterwards, and an expandable list of each request with
  its Sonarr file ID, size, state, failure and time (never a path). A season entry is **Incomplete** when some files
  were deleted and some were not, or an outcome is unknown; Incomplete entries, pending ones, and failed ones after a
  file deletion was sent appear in Needs review. A failed or refused season attempt that sent no file deletion needs no
  review, even if it unmonitored episodes.
- **Clearing the Seerr record** is off by default. Each library's ranking settings have a switch, "Clear the Seerr
  record after a confirmed deletion", saved with the policy version. While it is on and Seerr is configured, a movie or
  whole-series deletion, single, bulk or automated, is followed by removing the item's Seerr media record, but only
  once the deletion is recorded as Deleted: a refused, failed or pending attempt never clears, and a season deletion
  never clears, because the record covers the whole series. The clear reads Seerr's full request history and sends
  nothing when no request names the item ("Nothing to clear"), when the item's requests are on more than one record or
  a TV request's identities conflict or could belong to another series, when any request was made after the ranking
  the deletion acted on (with a 10-minute margin for clock differences), or when the record holds 4K data. Declined
  requests count in these checks, and a record whose only requests are declined is still cleared. Otherwise it sends
  one `DELETE` for that record, at most once and never retried. Seerr then also deletes the record's requests, its issues
  and their comments, and users' watchlist entries for the title, so turn it on only if you want that. Clearing makes
  the item requestable straight away instead of after Seerr's daily availability sync, and unblocks a movie whose first
  request never completed. Each delete action reads the request history again, so bulk deletes are slower while it is
  on. `/deletions` shows a "Seerr record" line for each attempt that had a clear: "Cleared", "Nothing to clear",
  "Skipped: <reason>", "Not sent", "Failed: check Seerr (<reason>)" or "Unknown: check Seerr". The clear never changes
  the deletion's outcome, never appears under Needs review, and never stops or counts against an automation run; check
  Seerr yourself after a failed or unknown clear. The delete confirmations say when the record will also be cleared,
  and a single or bulk deletion clears only if its confirmation said so: turning the switch on while a confirmation is
  open does not make that deletion clear.
- Protecting a movie, or a person in a role, removes affected movies from the current recommendations immediately.
  Movie recommendations are withheld until ranking runs again when the scoring policy changed, the ranking is older
  than the data-freshness threshold or future-dated, or a company or Radarr-tag rule was added or updated after the
  run. Deactivating a rule takes effect in recommendations after the next run.
- The movie preview, on `/ranking/movies`, on `/storage` and in automation dry runs, leaves out any movie that a
  deletion attempt may have changed since the ranking ran, so a deleted movie is never recommended or counted again
  before the next movie run: one whose deletion was sent and finished after the ranking started, until the next movie
  run, and one with an attempt that has no recorded outcome, until you review it on `/deletions` and movie ranking runs
  again. `/ranking/movies` says how many it left out, and their rows say why. Attempts that were refused or sent nothing are not
  counted. If the deletion audit trail cannot be read, the movie preview is withheld.
- When Radarr or Sonarr has a recycle bin set, its ranking page shows a warning next to the storage preview, and
  `/storage` shows one for each: deleting through Cleanarr moves the files to the recycle bin, so if the bin is on the
  same volume, the space may not be freed until it is emptied. If Cleanarr cannot read the setting, the warning says
  the recycle-bin state is unknown; a failed read is never taken to mean there is no recycle bin. The setting is read
  live whenever the page loads. The warning only informs: previews, selections, deletions and automation runs are
  unchanged, and a preview still counts each item's full size. Cleanarr reads only whether a recycle bin is set; it
  never shows, logs or stores its path, and cannot tell which volume the bin is on.

### Automated cleanup

Automation works on each library's current preview recommendations, in their order, within hard limits per run. It
runs as a dry run unless you enable execution for that library and in the host configuration.

- **Policy:** each library has its own versioned policy on `/settings/automation/movies` and `/settings/automation/tv`:
  the mode (**Off**, the default, **Dry run** or **Execute**), the most items and bytes per run (counted from the
  ranking's expected sizes), the free-space target, and the minimum gap between scheduled runs (6 hours to 30 days, 24
  hours by default). The target must be no larger than the ranking policy's free-space buffer. Saving approves the
  policy against the current ranking policy; if scoring changes later, dry runs still run and show a warning, and
  execution is skipped, until you save again.
- **When it runs:** a scheduled run follows a clean scheduled ranking of the same library (movies, then TV), at most
  once per minimum gap. Clean means the ranking completed in that cycle with no source failure that a rule or
  recommendation depended on. **Run dry-run now** on `/automation` runs a dry run at once, whatever the mode, against the
  latest completed clean ranking within the data-freshness threshold. There is no "execute now": only a scheduled run
  executes.
- **What it plans:** only a prefix of the preview, in its order, stopping at the item limit, before the first item that
  would exceed the byte limit, and once the projected free space reaches the target. It never skips ahead to a smaller
  item, so an item that is refused every time stays first; `/automation` says when that happens. An item whose stable
  identity was deleted before (by any route, or confirmed deleted in a review) is never planned or deleted again.
- **Dry run:** each planned item is revalidated exactly as a confirmed deletion would be, and the run records whether it
  would be deleted, refused (with the reasons) or no longer match the ranked item. No request is sent to Radarr or
  Sonarr, no deletion audit entry is written, and a dry run never delays a manual delete. Its free space figures are
  projected, never measured.
- **Execute:** needs the library's policy in **Execute** mode and `Automation:AllowExecution=true` in the host
  configuration (see [Configure](#configure)); without the switch, Execute cannot be saved and an Execute policy's
  scheduled runs are skipped. Saving Execute also needs a dry run of that library from the last 7 days, acknowledged on
  its run page, that went through its whole plan under the current ranking policy with the same item limit, byte limit
  and target, and asks you to confirm. Each planned item then goes
  through the same revalidation and audit as a confirmed deletion, and is deleted with its files and without adding an
  import exclusion. Its audit entry on `/deletions` shows "Automated" with its run and automation policy version. A delete of
  an item someone else is already deleting waits up to 30 seconds and is then skipped as busy. Free space is measured just before each
  deletion and again after it (at once, then 20 and 60 seconds later) until at least half the expected bytes appear; a
  pause does not cut those readings short. The run stops when the target is reached.
- **What stops an execute run:** the target reached; the item or byte limit; three refusals in a row; Radarr or Sonarr
  unreachable during revalidation; a measurement that fails after a deletion; or a pause, a policy save, a new ranking or
  host shutdown. These end only that run. Some stops **latch** the library, so no further execute run starts until you
  press **Acknowledge** on `/automation`: free space that did not increase after a deletion, a DELETE request that
  failed or timed out after it was sent, an audit entry that could not be saved before a DELETE, and a run that failed
  unexpectedly or was cut off by a restart. Execution is also skipped while any deletion attempt of that library needs
  review on `/deletions`.
- **When a run is skipped:** every skip is recorded with its reason: automation paused, volume mode configured,
  execution disabled by the master switch, an unacknowledged latched run, an attempt that needs review, ranking not
  clean, ranking policy not approved (execute only), storage measurement missing, stale, future-dated, invalid or
  disagreeing with the preview's by more than 1 GiB, no target or byte limit, target above the buffer or already met,
  recommendations withheld, or nothing to plan.
- **Pause all automation** on `/automation` stops a run in progress and keeps automation paused across restarts until
  you resume it. Saving a policy also stops that library's run in progress. A DELETE already sent is never cancelled,
  so after Pause at most one more deletion can complete: the one whose request had already been approved to send.
- Automation runs only in single-path storage mode (`Storage:Path`, `Storage:TvPath`). With volumes configured, only
  Off can be saved and every run is skipped; per-volume automation is not planned. Seasons are never automated.

Before enabling execution:

- Point `Storage:Path` and `Storage:TvPath` at the mounted media volume itself, or re-measurement cannot see the space
  a deletion frees and the first deletion latches the library.
- A Radarr or Sonarr recycle bin on the same volume, or files hardlinked elsewhere (for example still seeding in a
  download client), free no space when deleted. The run then stops after one deletion and latches.
- Deletions add no import exclusion, so a list can add a deleted item back. Automation never deletes the same item
  twice; only a confirmed manual delete can.
- Run one Cleanarr instance per database. The scheduler lock and the per-item deletion lock work within one process.
- **Upgrade note:** once automated deletions are recorded, do not downgrade to a version before automated execution:
  older versions cannot read the "Automated" audit entries.

### Notifications

Cleanarr can tell you, off the host, when automation has done something that needs a look. Nothing is sent until you
configure a channel. Telegram and a generic JSON webhook are the only channels; ntfy, Apprise and others are not
implemented. Notifications only observe what automation has already recorded: a notification that fails never
changes a run, a deletion or a latch.

**Events.** Choose them on `/settings/notifications`:

| Event | Sent when | Default |
|---|---|---|
| Run deleted media | A scheduled execute run deleted at least one item | On |
| Run needs attention | A scheduled run failed, or stopped on a reason that needs a look (for example three refusals in a row, a failed revalidation, unavailable free-space figures, or a deletion that failed or freed no space) | On for execute runs, off for dry runs |
| Run interrupted | A restart cut a scheduled run off | On for execute runs, off for dry runs |
| Automation paused, Automation resumed | The kill switch on `/automation` changed state | On |
| Attempts need review | A deletion attempt, from any trigger, joined the Needs review set on `/deletions` (it is announced after it is seen on two checks in a row, a minute apart) | On |
| Dry-run results | A scheduled dry run found items it would delete | Off |

- An execute run that latched its library (it failed, was interrupted, or stopped on a latching reason) is always sent
  while a channel is on, whatever its switch says, and its message starts with "Latched".
- Skipped runs and manual dry runs never notify. A run produces at most one message, and runs that finish together are
  sent as one message.
- At most 12 messages per channel per hour are sent, test messages included. Events beyond that wait and go out as one
  digest when the hour has room. An event first seen more than a day after it happened, for example after Cleanarr was
  stopped for a day, is recorded as expired and not sent. Turning an event on later sends the matching events of the
  last 24 hours.
- Cleanarr checks for new events once a minute, and not while an automation run is in progress, so a message arrives
  up to a minute or so after the run ends.

**Telegram.** Cleanarr posts to the Bot API at `https://api.telegram.org` with a bot token and a numeric chat ID:

1. Create a bot with [@BotFather](https://t.me/BotFather) and copy its token, or reuse a bot you already have.
2. Add the bot to the chat, or start a private chat with it, and send it a message.
3. Find the chat's numeric ID, for example from the `chat.id` of that message in the bot's `getUpdates` answer. Group
   IDs are negative. A `@username` is not accepted.
4. Set both keys and restart:

```env
Notifications__Telegram__BotToken=<bot-token>
Notifications__Telegram__ChatId=<numeric-chat-id>
```

Set the token alone: a Shoutrrr `telegram://` URL or an `api.telegram.org` URL is refused at startup. Messages are plain
text with link previews off, and dry-run results and test messages are sent silently. **Telegram messages always leave
your network** and are kept on Telegram's servers; anyone who can read the chat can read them. The token is never
logged, stored, traced or shown, but anyone who has it can post as the bot.

**Webhook.** Cleanarr sends a JSON `POST` to the URL you set, with an optional value sent as the `Authorization`
header:

```env
Notifications__Webhook__Url=https://receiver.home.example/hook
Notifications__Webhook__AuthorizationHeader=Bearer <token>
```

The body has `schema` (`cleanarr.notification.v1`), `eventType` (the message kind, for example `RunDeleted`, `Digest` or `Test`), `latched`,
a human-readable `text`, `sendId` (unique per send, so a receiver can drop a duplicate), `kind`, `sentUtc`, and, as the
event needs, `runs` (library, mode, status, stop reason, outcome counts and byte figures per run), `control`,
`unresolved`, `digest` and `link`. The whole URL and the header are treated as secrets. Plain `http` is allowed for a
receiver on your LAN, but **a webhook URL and header sent over plain HTTP are readable on the network**; Cleanarr logs
a warning at startup and the settings tab shows one. Redirects are never followed.

**What a message contains.** Counts, byte figures, run IDs, library, mode, status, a fixed description of the stop
reason, UTC times and a link. Never file paths, requester names, Seerr data, TMDb, TVDb, IMDb or Radarr and Sonarr IDs,
refusal reasons or error text. Set `Notifications:LinkBaseUrl` to the address you type to reach Cleanarr (its host
must be in `AllowedHosts`) to add links to the run, `/automation` or `/deletions`; without it, the message names the
page instead. Every linked page still needs the admin session.

**Media titles (opt-in).** Messages about deleted or would-be-deleted items can list up to 10 titles, each cut to 100
characters, only while both `Notifications:AllowTitles=true` is set in the configuration and the titles switch is on in
the settings tab. Titles reveal what is in your library and what you delete. They are sent to every enabled channel,
and from there to whatever service it forwards to. Review attempts never carry titles.

**Delivery.** Each event is sent at most once per channel. A send is retried, up to three attempts, only when it failed
before any byte left Cleanarr (the receiver could not be reached, or TLS failed). Any answer from the receiver, a 429
or a 5xx included, and any timeout are final, because the receiver may already have acted on it. So a message can be
missed: the delivery history on `/settings/notifications` shows each send with its result, kept for 90 days, and
`/automation` says when the latest run's notification could not be sent, including a digest that carried the run
because the hourly limit was reached.

**Not a liveness monitor.** Notifications run inside Cleanarr and read its database. A stopped process, a stopped
scheduler or an unreadable database produces silence, not a message. To be alerted when Cleanarr stops working, alert
on the absence of its OpenTelemetry metrics (see [OpenTelemetry](#opentelemetry)), for example the
`cleanarr.notifications.*` counters or the HTTP server metrics.

**Configuration.** Channels and their secrets come only from configuration (environment variables, user secrets or
`cleanarr.env`), never from the UI or the database, and are read once at startup, so a change needs a restart. A channel
is configured once any of its keys has a value; then every required key must be valid, or Cleanarr will not start and
names the key. `Notifications:Timeout` is 1 to 20 seconds (10 by default) and `Notifications:AllowTitles` must be
`true` or `false`. The settings tab shows each channel only as "Configured" or "Not configured", and is read only while
no channel is configured.

### TV ranking

TV ranking uses audience rating, episode plays, distinct viewers, watch recency, time since added, and bounded storage
impact. It has no critic-rating rule, by design: no source the project uses gives critic scores for whole series, and
it does not invent one. Episode plays count individual history plays; distinct viewers are
deduplicated across the whole series. "No plays in lookback" does not mean the show has never been watched.

Each series is one candidate, even if it contains multiple seasons or incomplete downloads. Multi-episode files count
once toward reclaimable bytes. Continuing shows are protected by default; TV settings can disable that veto. The release
grace period uses the latest aired episode, and the added grace period uses the later of the series-added date and latest
episode-file addition. Unknown identities, lifecycle status, required timestamps, or incomplete watch/source data are
explicit findings, never favorable cleanup signals.

TV has its own **Requester has not watched** rule and minimum request age, off by default and configured on the TV
settings tab independently of movies. It works as the movie rule does, for the whole series: a request for any season
counts for the series, and any play of any episode in the lookback window counts as watched. A series has insufficient
data for the rule when a Seerr request of any age (not only one inside the request window, which request protection
uses) has TVDb and TMDb TV identities that point at different series, one of them this one, or could belong to it but
cannot be verified against it (the series has no TMDb TV ID and the request has no TVDb ID), or when a requested
series has an episode play by Tautulli's Local user. When a user list fails, the TV ranking page lists the requested
series the rule could not score whose Seerr and watch data were read.
Season candidates have no requester rule.

#### Season ranking and the season preview

Seasons are ranked for review and can be previewed, protected, and deleted, one season per attempt (see
[Season deletion](#season-deletion)). Season ranking is off by default. Turn on "Rank seasons as candidates" in `/settings/tv`; the next TV run then adds a
**Seasons** table to each series' details, with every season's status, season score, reclaimable bytes, plays, distinct
viewers, last watched date, findings, and score breakdown. Season scores are comparable only with other seasons, never
with series scores, and whole-series ranking is unchanged whether season ranking is on or off.

- A season owns a file only when every episode in that file belongs to the season. A file that holds episodes of two
  seasons, or that Sonarr files under a different season, is shared: it counts toward neither season's reclaimable
  bytes and blocks every season it touches.
- Every series finding applies to every season, except the series-wide storage, air-date, and addition checks, which
  each season makes for itself. Series protections, including continuing-series protection and the series-wide grace
  periods, therefore protect every season, unless you turn on the setting below.
- "Allow season candidates in continuing or recently aired series" in `/settings/tv` is off by default. When on, for
  seasons only, continuing-series protection and the series-wide airing and addition grace periods no longer apply.
  Instead each season is protected while one of its own episodes aired, or one of its own files (or the series) was
  added, within those grace periods; the latest regular season of every series is always protected, counting seasons
  Sonarr lists with no files yet; and so is any season with an unaired or undated episode. Whole series are unchanged,
  and series, manual, person, company, tag, Season, and Seerr request protections still protect every season they
  match. Season deletion checks the same protections against the current TV policy.
- Specials (season 0) are protected from season cleanup by default; the setting can be turned off.
- Only `standard` and `daily` Sonarr series have season candidates; `anime` series do not.
- Season watch activity uses Plex's season and episode numbers, so Cleanarr first checks that Plex numbers the show the
  way Sonarr does. If it cannot prove that, or a play has no season or episode number, every season of that series shows
  watch activity as unavailable ("Plex and Sonarr season numbering could not be matched"), never as zero plays. The
  series row is not affected.
- Seasons have their own rule weights and caps for plays, viewers, and storage. Watch recency, no-plays pressure, and
  addition age reuse the TV values, and the season audience rating is the series' TMDb rating. A policy version saved
  before season ranking existed loads with every season rule disabled; enable the rules you want and save.
- The latest run also shows aggregate season diagnostics (counts and bytes only) that help judge whether per-episode
  candidates would be worth adding.

The **Whole series** / **Seasons** toggle above the storage recommendation switches between two previews. The season
preview picks the highest-scoring recommendable seasons, across all series, until the free-space buffer is met, and each
series' Seasons table shows its season ranks. It is an alternative to the whole-series preview, not additional savings:
the page shows one at a time and never adds them together. It has its own **Delete season recommendations** action
(see [Deleting recommended seasons together](#deleting-recommended-seasons-together)), and each season row has its own
delete. It is withheld
under the same conditions as the whole-series preview (storage not measured or stale, a changed policy, stale source
data, or protections changed since the ranking), when the ranking has no season rows, and whenever storage volumes are
configured ("Season previews are not available when storage volumes are configured.").

A **Season** protection rule names the series TVDb ID and a Sonarr season number; "Protect season" in a season's details
adds one. It protects that season only, so the other seasons of the series stay candidates, and it also blocks deleting
the whole series, which would delete the protected season. Series, manual, person, company, and tag rules protect every
season of the series they match.

Both TV previews leave out any series that a deletion attempt may have changed since the ranking ran: one whose
deletion was sent and finished after the ranking started, until the next TV run, and one with an attempt that has no
recorded outcome, until you review it on `/deletions` and TV ranking runs again. Their sizes are out of date, so the preview says how many it
left out and their rows say why. Attempts that were refused or sent nothing are not counted.

#### Season deletion

Each season in a series' **Seasons** table has a **Delete** action in its expanded details, beside "Protect season",
for a season that owns files. It deletes that season's files through Sonarr, and keeps the series in Sonarr. It
needs season ranking turned on in the current TV policy and the season in the latest completed TV ranking. The season
preview can also delete its recommended seasons together; see
[Deleting recommended seasons together](#deleting-recommended-seasons-together).

1. Cleanarr first reads, without changing anything, the files the season owns in Sonarr now, Sonarr's recycle-bin and
   "unmonitor deleted episodes" settings, and the season's latest deletion attempt. If any of it cannot be read, nothing
   opens and nothing is sent.
2. The dialog shows the series, the season, and its file count and size now, and says so if they differ from the
   ranking. It says whether Sonarr has a recycle bin (the files are moved there) or not (they are deleted permanently);
   no path is ever shown. Season cleanup always removes files: Sonarr's episode-file delete has no "keep files" option.
3. You must choose what happens to monitoring; nothing is preselected and the delete button stays disabled until you
   choose. **Unmonitor** every episode of the season, so Sonarr does not download it again, or **leave monitoring
   unchanged**, in which case Sonarr may download the episodes again. If Sonarr is set to unmonitor deleted episodes,
   the dialog says it will unmonitor them either way. Cancel or closing the dialog sends nothing.
4. Cleanarr then checks everything again against current data, like a whole-series delete: every series-level check
   (identity, the ranking, eligibility, every series protection, stale watch data, and the live Seerr check when the
   request rule is on), then the season's own checks and protections, including a Season rule for that season and
   specials protection. It refuses, sending nothing, when the season's watch data no longer fits the current policy,
   when Sonarr has files in the season that the dialog did not count, or files or episodes that the ranking did not see, a download for the season is queued (or the queue cannot be read), the season has no files left, or
   Sonarr's recycle-bin or unmonitor setting changed since the dialog opened.
   It also asks Tautulli again for plays since the ranking, including anything playing right now, by any user, and
   refuses when the season was played or is being played, when Tautulli cannot be reached or returns incomplete
   activity or history, or when a newer play cannot be matched safely to a series
   and season. So deleting a season needs Tautulli, unlike deleting a whole series. Plays of the series' other seasons,
   and of other shows, do not stop it. A play that started more than a day before the ranking but was recorded only
   after it is not seen.
5. Cleanarr unmonitors the season's episodes first when you chose that, then deletes the season's files one at a time,
   lowest file ID first, with one Sonarr request per file and no automatic retries. Before each file it checks that the
   TV policy and protection rules were not saved since the attempt started, and that Sonarr still files that file under
   the same season with the same episodes; any change stops the attempt before that file. No request is sent more than
   10 minutes after the checks began.
6. The attempt stops at the first request that fails or gets no answer. A file Sonarr says is already gone counts as
   deleted only after Cleanarr reads the series' files again and the file is not there. Afterwards Cleanarr reads the
   files again and reports any targeted file Sonarr still lists, and any new file that arrived in the season during the
   attempt, which it never touches.

The result is shown when the attempt ends, and the page reloads its ranking; the series is then marked as changed and
left out of both previews until the next TV run. Its whole-series delete and its other seasons' deletes stay available.

On `/deletions` the attempt is **Deleted**, **Refused** (nothing was deleted; it can still have unmonitored episodes),
**Failed** (no file was deleted), or **Incomplete**: some files were deleted and some were not, or a request's outcome
is unknown. When a season's latest attempt is Incomplete, or has no recorded outcome, its **Delete** action reads
**Delete remaining files**: a new, fully checked attempt that deletes only the files Sonarr still lists. A file whose earlier request had
no answer is either gone or deleted again by the same file ID. A retry does not resolve the earlier entry, which stays
in Needs review until you review it.

The season's own monitored flag in Sonarr is not changed, so episodes a metadata refresh adds to that season later may
be monitored. If your session ends while a season's files are being deleted, the rest of that season is still deleted,
because you confirmed the whole season while signed in.

#### Deleting recommended seasons together

In the **Seasons** preview, **Delete season recommendations** deletes the files of every recommended season from rank 1
through the rank you choose. It keeps every series in Sonarr.

1. Cleanarr first reloads the ranking, leaving out series changed by a deletion since the ranking, and sends nothing if
   the season preview is no longer available. It is never offered while storage volumes are configured, because the
   season preview is withheld then.
2. It reads each selected season's files and Sonarr's settings, as the single-season dialog does, and sends nothing if
   any of them cannot be read, or if a selected season's series has changed since the reload (for example because a
   ranking run finished meanwhile).
3. The dialog lists every selected season with its rank and its file count and size now, says whether Sonarr has a
   recycle bin, and asks one monitoring question that applies to every season; nothing is preselected. Cancel or closing
   the dialog sends nothing.
4. The seasons are then deleted one at a time, in rank order, each exactly like a single-season delete: every season is
   checked again against current data immediately before its files are deleted, and recorded on `/deletions` as a
   **Bulk** attempt. A season that no longer qualifies is refused and the next season goes ahead.
5. The action stops at the first season where only some files were deleted, where the deletion failed after a file
   request was sent, or whose outcome is unknown or could not be recorded, so you can check Sonarr and `/deletions` before anything else is
   deleted. The remaining seasons are not attempted.

The preview panel then lists each season's result, and the page reloads; series that changed are marked and left out of
both previews until the next TV run.

TV has its own Seerr request rule with the same behavior as the movie rule, off by default, and the same requests
block in each series' details. A request for any season
protects the whole series. A request whose TVDb and TMDb TV IDs point at different series marks every series involved
with an identity conflict, and a series without a TMDb TV ID is protected while a request inside the window has no
TVDb ID, because the request could belong to it.

TV has independent versioned settings and separate series, season, manual, person/role, production-company, and
Sonarr-tag protections. Defaults are not copied from the movie policy. Sonarr import-list protection is **not implemented**.
Sonarr's API exposes list configuration but not list contents, so Cleanarr cannot read which series a list contains.
In the meantime you can tag list series in Sonarr and protect that tag with a Sonarr-tag rule; see "Protecting Sonarr
list series with tags". That is partial: on Sonarr v4 a list tags only the series it adds, and a list without a tag is
not detected.

Manual ranking targets the selected library. Scheduled cycles run movies and TV sequentially under the same no-overlap
lock; a source failure in one library does not prevent the other library's run. Movie and TV storage previews are
independent alternatives, not a combined cleanup plan.

#### Protecting Sonarr list series with tags

Cleanarr cannot check which series are on a Sonarr import list, or whether every list is tagged. These steps protect
the series that Sonarr tags; they protect nothing on a list that has no tag.

1. Create one dedicated tag in Sonarr, for example `cleanarr-list`. Do not use it on indexers, download clients,
   release or delay profiles, notifications, or auto-tagging, because in Sonarr tags also select those.
2. Add the tag to every import list you want honored.
   - **Sonarr v4:** a list applies its tags only to the series it **adds**. A series that was already in the library
     when it appeared on a list gets no tag and is not protected; add an explicit series or manual protection for it.
   - **Sonarr v5** (with the "Tag existing series" list option): set it to **Add** or **Sync**, so Sonarr also tags
     series already in the library. Use the same mode on every list that shares the tag: if any of them uses Sync,
     Sonarr removes the tag from series that no list still contains, including series you tagged by hand. Saving a
     list starts a sync.
3. In `/settings/tv`, add a **Sonarr tag** protection rule with the tag's numeric ID. To find the ID, call
   `GET api/v3/tag` on Sonarr with the `X-Api-Key` header; do not put the API key in a URL.

Sonarr updates list tags only when it next fetches a list, every 6 to 12 hours for most list types, so a series added to
a list very recently may not be protected yet. Check by hand that every enabled list carries the tag.

## Integrations

| Service | Implemented use |
|---|---|
| Radarr | Authenticated status, inventory, import-list membership, metadata, whether a recycle bin is set (read only), and explicit movie deletion |
| Tautulli | Authenticated status, paginated movie/episode history, viewer aggregates, movie/show GUIDs, show season/episode listings for season ranking, a recheck of current activity and episode history before a season deletion, and the user list (Plex account and whether history is kept) for the requester rule |
| TMDb | Movie and TV details, credits, creators, production companies, and stable IDs |
| Plex | Public server-identity probe |
| Sonarr | Authenticated status, series/episode/file inventory, whole-series and season ranking, media-management settings and the download queue for season deletion (read only), and explicit series and season deletion |
| Seerr | Optional. Authenticated status, paginated request history and the user list's Plex account links, used by request protection and the requester rule; one write, removing a deleted item's media record, only while a library's clear switch is on |

The `/status` page currently checks Radarr, Sonarr, Plex, and Tautulli. It also checks Seerr, which reads "Not
configured" when the `Seerr` section is unset, and "Unavailable" when the API key cannot view every request. While
either library's requester rule is on, the Seerr card also says whether the key can read users' Plex accounts, and
while either library clears Seerr records, whether it can manage requests. TMDb is used by the ranking workflow but does not
have a status card. Plex identity confirms reachability, not credential validity.

Integration clients use typed options and typed `HttpClient` registrations. Each implemented client validates its base
URL and credentials, preserves reverse-proxy path prefixes, and translates service-specific failures. Tests use simulated
HTTP handlers, or a local loopback server for redirect handling, and never require live services.

No client follows an HTTP redirect, because a redirect could carry the API key to another address. Any 3xx answer is a
failure: `/status` and ranking report the service as unavailable, and a deletion answered with a redirect is recorded
as failed with its outcome unknown, so it appears under Needs review on `/deletions`. Set each base URL to the address
the service answers on directly. One that relied on a redirect, such as `http://` to `https://`, a missing path
prefix, or a reverse proxy's login page, now fails instead of being followed.

## Technology

- .NET 11 and C# 14
- ASP.NET Core with Blazor Interactive Server
- MudBlazor 9
- Entity Framework Core with SQLite
- xUnit and Microsoft.Playwright
- Atom C# build automation
- Docker image packaging through Atom
- Sample Docker Compose deployment

## Getting started

### Prerequisites

Install the [.NET 11 SDK](https://dotnet.microsoft.com/download/dotnet/11.0). [`global.json`](global.json) selects the
required SDK.

### First run: set up the admin login

Cleanarr has one admin account, and it refuses to start until that account is configured. It also refuses an unsafe
`AllowedHosts` value. There is no default password, setup page, or way to switch this off, in any environment.

1. Generate a password hash. The password must be 15 to 1,024 characters. Cleanarr asks for it twice without showing it,
   and prints only the hash. The command takes no other arguments, so never put the password on the command line:

   ```powershell
   dotnet run --project src\Cleanarr\Cleanarr.csproj -- hash-password
   ```

   For a container, run `docker run --rm -it <image> hash-password`.

   That applies to a real terminal. With redirected input, Cleanarr says so on stderr and reads one line, with no second
   prompt. Git Bash under mintty can look redirected to .NET, and the password is then shown as you type; use PowerShell
   or prefix the command with `winpty` instead.

2. Store the username and the hash. Locally, use user secrets:

   ```powershell
   dotnet user-secrets set Auth:Username <name> --project src\Cleanarr
   dotnet user-secrets set Auth:PasswordHash <hash> --project src\Cleanarr
   ```

   In a container, set the `Auth__Username` and `Auth__PasswordHash` environment variables.

3. Set `AllowedHosts` if you reach Cleanarr by anything other than `localhost`, `127.0.0.1`, or `[::1]`.

| Key | Required | Default | Purpose |
|---|---|---|---|
| `Auth:Username` | Yes | None | Admin username, up to 256 characters; case-sensitive |
| `Auth:PasswordHash` | Yes | None | Hash from `hash-password`; never the password itself |
| `Auth:RequireSecureCookie` | No | `false` | `true` sends the session cookie over HTTPS only |
| `AllowedHosts` | No | `localhost;127.0.0.1;[::1]` | Semicolon-separated host names and addresses that may reach Cleanarr |
| `ReverseProxy:TrustedProxies` | No | None | Semicolon-separated IP addresses or CIDR ranges of a TLS reverse proxy whose `X-Forwarded-Proto` is trusted |

#### Allowed hosts

`AllowedHosts` lists the names and addresses in the browser's address bar, separated by semicolons. Ports are ignored, so
Docker port mapping needs no entry. Matching is case-insensitive. Your value replaces the default entirely, for example
`cleanarr.lan;192.168.1.50`.

- A request for a host that is not listed gets a `400` response. This is what you see when you open a container by its
  LAN IP before listing that IP.
- `*`, `[::]`, and `0.0.0.0` are refused at startup, because any one of them turns host filtering off. Blank entries and
  entries with surrounding spaces are refused too, and so is setting the key to nothing. Subdomain wildcards such as
  `*.home.lan` are allowed.
- Changes take effect at restart. Editing the value on a running instance does nothing.

#### Behind a reverse proxy

One TLS-terminating proxy on your LAN is supported, with Cleanarr at the root of a dedicated host name, not a sub-path
such as `/cleanarr`. This does not make internet exposure safe. [Run behind a TLS reverse proxy](#run-behind-a-tls-reverse-proxy)
has sample Caddy, nginx and Compose configurations and troubleshooting; these are the settings it relies on.

- The proxy must pass the `Host` header exactly as the browser sent it, including any non-default port, set
  `X-Forwarded-Proto`, and pass WebSocket upgrades through. Otherwise requests get a `400` response, or the live
  connection gets a `403` response.
- List the public name in `AllowedHosts`.
- Set `ReverseProxy:TrustedProxies` to the proxy's address, for example `192.0.2.20`, or `127.0.0.1;::1` for a proxy on
  the same machine. Cleanarr then knows the browser used HTTPS, and marks its cookies `Secure`. Only that one header is
  used: forwarded client addresses and host names are always ignored. Catch-alls such as `0.0.0.0/0`, IPv4 ranges wider
  than `/8`, IPv6 ranges wider than `/48`, and host names are refused at startup. Changes take effect at restart.
- Set `Auth:RequireSecureCookie` to `true` as well, so cookies stay `Secure` even if the proxy stops sending the header.
- Close the direct path: do not publish Cleanarr's own port on the LAN, or bind it to loopback, so HTTP never bypasses
  the proxy.
- Outside Development, Cleanarr sends a 30-day `Strict-Transport-Security` header over HTTPS, except to `localhost`
  and loopback addresses. It applies to the whole host name on every port. Do not share the name with plain-HTTP services.

> [!IMPORTANT]
> `ASPNETCORE_FORWARDEDHEADERS_ENABLED`, `DOTNET_FORWARDEDHEADERS_ENABLED`, and the `ForwardedHeaders_Enabled` key are
> refused at startup, whatever their value, because they would trust forwarded client addresses from anyone and let any
> client dodge the login limit. If you set one by following a generic ASP.NET Core proxy guide, remove it and set
> `ReverseProxy__TrustedProxies` instead.

> [!WARNING]
> With `Auth:RequireSecureCookie` set to `true` on plain HTTP, the browser discards the session cookie, so login loops
> back to the sign-in page with no error.

#### Sessions

- A session lasts 12 hours and is not extended by activity.
- Signing out signs out every device.
- Restarting Cleanarr signs everyone out.
- The cookies are protected with keys kept on disk (see `DataProtection:KeysPath` in [Configure](#configure)). Those
  keys survive a restart, so a sign-in page left open across a restart or an image update still submits, but the
  session itself does not: the admin signs in again after every restart.
- Open pages return to the sign-in page within about 30 seconds of a session ending, or on the next click. A deletion
  already running stops before its next item, and each refused item is recorded in the audit trail. A delete request
  already sent to Radarr or Sonarr cannot be recalled.
- Five login attempts per minute are allowed from one address, and twenty in total. Behind a reverse proxy every visitor
  shares the proxy's address, because forwarded client addresses are never used.
- The session cookie is `SameSite=Strict`, so following a link to Cleanarr from another site may show the sign-in page
  first even though you are signed in.
- Other services on the same host name, such as a different port, receive the session cookie. A dedicated host name is
  stronger.
- Containers log a data-protection warning about keys that are not persisted. This is expected: sessions end at restart
  anyway, and the only other effect is that a sign-in form left open across a restart asks you to try again.

### Configure

The application reads these configuration sections:

| Section | Purpose |
|---|---|
| `Radarr`, `Sonarr`, `Plex`, `Tautulli`, `Tmdb` | Integration base URLs and service-specific credentials |
| `Seerr:BaseUrl`, `Seerr:ApiKey` | Optional Seerr address and API key; leave both empty to leave Seerr unconfigured |
| `Seerr:PageSize` | Items per page for both the request history and the user list (1-500, default 100) |
| `Seerr:MaxRequests` | Safety cap on the request history only (1-1,000,000, default 50,000) |
| `Seerr:MaxUsers` | Safety cap on the Seerr user list (1-1,000,000, default 10,000), read by the requester rule; more users fails the read |
| `Seerr:MaxRateLimitRetries`, `Seerr:Timeout` | Retries after HTTP 429 (0-5, default 2) and the request timeout (default 30 seconds) |
| `Ranking:ScheduleInterval` | Scheduled recalculation interval; defaults to six hours |
| `Ranking:RunOnStartup` | Whether to run ranking when the application starts; defaults to `false` |
| `Ranking:CorrelationCacheFreshnessThreshold` | Stable-ID mapping revalidation interval; defaults to 30 days |
| `Ranking:TmdbMetadataCacheFreshnessThreshold` | Persisted TMDb movie metadata refresh interval; defaults to 30 days |
| `Ranking:DebugItemLimit` | Development-only limit on the first Radarr movies ranked; unset by default and ignored outside Development |
| `Ranking:TvDebugItemLimit` | Independent Development-only limit on the first Sonarr series ranked; unset by default |
| `Storage:Path` | Existing movie media directory; free space is measured on the volume that holds it |
| `Storage:TvPath` | Separate TV media directory; unset by default, withholding TV storage previews until configured |
| `Storage:Volumes:<name>:Path` | Several storage volumes, instead of `Storage:Path` and `Storage:TvPath`: one directory on each free-space pool (see [Several volumes](#several-volumes)) |
| `Storage:PathMappings:<n>` | `Source` (`Radarr` or `Sonarr`), `RemotePath` (a folder prefix as that application reports it), and `Volume` (a configured volume name) |
| `Storage:MeasurementTimeout` | How long one volume measurement may take before that volume is withheld; defaults to 10 seconds, at most 5 minutes |
| `Auth`, `AllowedHosts` | Admin login and allowed host names; see [First run](#first-run-set-up-the-admin-login) |
| `ConnectionStrings:Cleanarr` | SQLite connection string; defaults to `Data Source=cleanarr.db` |
| `DataProtection:KeysPath` | Directory for the keys that protect the session and antiforgery cookies; defaults to `data-protection-keys` next to the database file. Outside Windows startup sets its permissions to 700 (owner only), leaving a setgid bit inherited from a group-shared data directory in place. Startup fails if it cannot be created, written or given those permissions, and also when it is unset and the connection string names no plain database file (such as `:memory:`) |
| `Telemetry:Enabled` | Optional OpenTelemetry export switch; export is also enabled when an OTLP endpoint is configured |
| `Automation:AllowExecution` | Master switch for automated deletion; `false` (the default) or `true`. Read once at startup, so a change needs a restart; any other value stops startup. See [Automated cleanup](#automated-cleanup) |
| `Notifications` | Optional notification channels (`Notifications:Telegram:*`, `Notifications:Webhook:*`), `Notifications:Timeout`, `Notifications:LinkBaseUrl` and `Notifications:AllowTitles`. Read once at startup; see [Notifications](#notifications) |

Seerr is optional. Once either `Seerr:BaseUrl` or `Seerr:ApiKey` is set, both are required and startup fails until
they are valid. The key needs the Admin, Manage Requests, or View Requests permission, or the status card reports that
request history would be incomplete. Keep the key in user secrets or the `Seerr__ApiKey` environment variable.

The requester rule (movies or TV) also needs the Seerr key to have the Admin or Manage Users permission, because
without either Seerr leaves out every user's Plex account link; the run then records "Seerr API key cannot read users'
Plex accounts" and every requested item has insufficient data. It also needs a Tautulli API key that can read the user
list (`get_users`), which Tautulli allows only for its admin key. The `/status` Seerr card shows whether the key can
read users' Plex accounts while either rule is on. Tautulli's per-user "keep history" setting is honoured: a requester
whose history Tautulli does not keep counts as unmatched. A library-level "keep history" setting cannot be seen per
user, so if a Plex library's history is off in Tautulli, its requesters look as if they never played anything, which
adds pressure; the other watch rules have the same gap.

Clearing Seerr records after a deletion needs the Seerr key to have the Admin or Manage Requests permission; without
either, each clear is recorded as failed and nothing is removed. The `/status` Seerr card shows whether the key can
manage requests while either library's switch is on.

To protect requested media without connecting Seerr, turn on "Tag Requests" in Seerr's Radarr and Sonarr settings. Seerr
then tags each requested item with its requester, and a Radarr-tag or Sonarr-tag protection rule for that tag protects
it. Tags have no request window, need one rule per requester, and copy requester names into Radarr and Sonarr.

Configure exactly one TMDb credential: `Tmdb:AccessToken` for a v4 read-access bearer token or `Tmdb:ApiKey` for a v3 API
key. Never commit real API keys or tokens, and keep them out of files that ship:

- **Local development:** store credentials in .NET user secrets, which the Development environment loads automatically
  and which override `appsettings*.json`:

  ```powershell
  dotnet user-secrets set "Radarr:ApiKey" "<radarr-api-key>" --project src\Cleanarr
  ```

  To move settings you already keep in `src\Cleanarr\appsettings.Development.json`, import that file, then remove the
  credentials from it:

  ```powershell
  Get-Content src\Cleanarr\appsettings.Development.json | dotnet user-secrets set --project src\Cleanarr
  ```

- **Deployments and containers:** use environment variables such as `Radarr__ApiKey`, or another deployment
  configuration provider.

`appsettings.Development.json` is gitignored and never shipped: the build excludes it from publish and container output,
removes any copy an older publish left in the publish directory, and fails any publish whose file list would include it.

Cleanarr measures the volume that actually holds each storage path. On Linux and in containers, that is the longest
mount point containing the path after symbolic links are resolved, so point it at the mounted media directory rather
than relying on `/`. In a container (detected through `DOTNET_RUNNING_IN_CONTAINER=true`, which the .NET base images
and so the Cleanarr image set), a storage path that no mount holds except the container's own root filesystem is refused
rather than measured, because `/` there is never the media volume: point each path at a bind-mount target or a
directory inside one, never at a parent of the mounts. On Windows, drive-letter, mounted-folder, and UNC
(`\\server\share\...`) paths are supported.

When a library's storage path is blank, missing, unmounted, or cannot be measured, ranking still works but its storage
recommendations are withheld. A movie ranking run records the failed measurement as a `Storage` source failure, with
fixed text such as "The configured storage volume could not be measured." rather than the system's error message.
Set `Storage:TvPath` explicitly; it does not fall back to the movie path. The two paths may point to the same volume, but
their previews must not be added together. A library spread over several volumes uses the settings in
[Several volumes](#several-volumes) instead. EF Core migrations are applied automatically at startup.

#### Several volumes

Single paths remain the simple option: use `Storage:Path` and `Storage:TvPath` when each library sits on one volume.
When a library is spread over several disks or shares, configure volumes and path mappings instead. They cannot be
combined with `Storage:Path` or `Storage:TvPath`.

```json
{
  "Storage": {
    "Volumes": {
      "disk_a": { "Path": "/media/disk_a" },
      "disk_b": { "Path": "/media/disk_b" }
    },
    "PathMappings": [
      { "Source": "Radarr", "RemotePath": "/movies", "Volume": "disk_a" },
      { "Source": "Radarr", "RemotePath": "/movies-uhd", "Volume": "disk_b" },
      { "Source": "Sonarr", "RemotePath": "/tv", "Volume": "disk_b" }
    ]
  }
}
```

- **One volume per free-space pool.** A volume's `Path` is any directory on that pool that Cleanarr can read; only its
  free space is measured. Datasets of one ZFS pool, btrfs subvolumes and a mergerfs pool share their free space, so
  configure each pool as one volume and map every prefix on it to that volume. LVM thin volumes are separate
  filesystems, each with its own free space: configure each as its own volume. Cleanarr measures filesystem free space
  only, never a thin pool's remaining capacity. Several shares of one
  server filesystem are one volume too: map every share's prefixes to a single volume. (A Windows host tells network
  shares apart by their volume serial number, which Samba sets per share with `volume serial number`.)
  A mergerfs pool reports the whole pool's free space, but a deletion frees space on one disk only. Label volumes after
  the disk, never after what is on it.
- **Mappings use Radarr's and Sonarr's own paths**: each movie or series folder as that application reports it, not
  Cleanarr's path. The longest whole-folder prefix wins, and nothing is mapped implicitly, even when the paths are the
  same. Names are lower case letters, digits and `_`, starting with a letter, at most 32 characters; there can be at
  most 16 volumes and 64 mappings.
- **Unassigned items are listed and never counted.** An item under no prefix, with no folder, or with a file outside
  its folder's volume, shows its reason on the ranking page and is never recommended.
- **Volumes on one filesystem form one group**, with one preview. More than one volume needs Windows or Linux, where
  Cleanarr can tell filesystems apart; elsewhere every volume is withheld. Two groups that report exactly the same free
  and total space get a warning, never a merge.
- **A change needs a restart and a new ranking run.** The configuration is checked at startup, and an invalid one stops
  startup with an error naming the setting. Until the next ranking run, recommendations are withheld because the
  latest ranking used another configuration. A missing or unmounted volume does not stop startup; it is withheld.
- **Each volume group has its own preview** on each ranking page, against that library's buffer, with a bulk delete
  that affects only that group. A volume that cannot be measured, or whose measurement is stale, withholds only its own
  preview. The season preview is withheld in this mode.
- **The storage page shows the combined figure as a projection.** `/storage` lists every volume with its movie and TV
  previews. Only when both previews are available for the same group does it show free space plus both reclaims. Each
  preview on its own aims to restore its own library's buffer; the combined figure is not a recommendation, and there
  is no combined figure across groups or with single paths.
- **Space a deletion may not free**, in either mode: a file still hardlinked elsewhere on the same filesystem (for
  example by a seeding download client) and filesystem snapshots keep the space until they are removed, and Cleanarr
  detects neither. Radarr's or Sonarr's recycle bin on the same volume keeps it until the bin is emptied; Cleanarr
  warns when a recycle bin is set (see [Ranking behavior](#ranking-behavior)) but does not change the preview.
  Subtitles and metadata files are not counted. Compare a preview with `df -h` for the same volume after the first
  ranking run.

In the Compose sample, `compose.yaml` and `cleanarr.env.example` carry a commented example of this setup.

In the Development environment, set `Ranking:DebugItemLimit` to a positive integer to rank only that many movies while
testing. The limit is applied before TMDb enrichment and is ignored in other environments.

### Run locally

```powershell
dotnet restore
dotnet run --project src\Cleanarr\Cleanarr.csproj
```

The development launch profile serves `http://localhost:5158` and `https://localhost:7264`.
With the default settings, the database and the `data-protection-keys` directory are created in `src\Cleanarr`, and
Git ignores both. On Windows the keys are encrypted with DPAPI for your user account.
The application stops at startup with an error naming the missing setting until the admin login is configured.

### OpenTelemetry

Cleanarr emits standard OpenTelemetry traces, metrics, and logs. ASP.NET Core, outbound HTTP, EF Core, runtime, and
process instrumentation are enabled in the web host. Ranking runs also emit bounded application telemetry. Export is
disabled unless `Telemetry:Enabled` is `true` or one of the standard OTLP endpoint variables is set.

For Rider's OpenTelemetry tools, Aspire Dashboard, or another OTLP collector, configure the standard environment
variables. For example:

```powershell
$env:OTEL_EXPORTER_OTLP_ENDPOINT = "http://localhost:18889"
$env:OTEL_SERVICE_NAME = "Cleanarr"
dotnet run --project src\Cleanarr\Cleanarr.csproj
```

Use `OTEL_EXPORTER_OTLP_TRACES_ENDPOINT`, `OTEL_EXPORTER_OTLP_METRICS_ENDPOINT`, or
`OTEL_EXPORTER_OTLP_LOGS_ENDPOINT` to configure signals independently. Standard variables such as
`OTEL_EXPORTER_OTLP_PROTOCOL`, `OTEL_EXPORTER_OTLP_HEADERS`, `OTEL_TRACES_SAMPLER`, and
`OTEL_RESOURCE_ATTRIBUTES` are passed through by the OpenTelemetry SDK. Store collector authorization headers in
environment variables, user secrets, or another secret configuration provider.

Telemetry intentionally excludes request headers, bodies, query strings, SQL statements, database connection strings,
media identifiers, titles, and viewer activity. Tautulli outbound spans are suppressed because its API key is carried in
the query string, and so are outbound spans to Telegram, whose requests carry the bot token in the path, and to the
configured webhook host, whose whole URL is secret. Notifications add the `cleanarr.notifications.tick` activity and the
`cleanarr.notifications.sent`, `cleanarr.notifications.failed` and `cleanarr.notifications.suppressed` counters.

### Build and test

```powershell
dotnet build Cleanarr.slnx
dotnet test Cleanarr.slnx
```

Warnings are treated as errors. The solution contains domain, application, persistence, integration-client, E2E-host,
and browser E2E test projects.

### Package a Docker image

Install the .NET 11 SDK, then run:

```powershell
atom BuildDocker
```

This uses the .NET SDK's built-in `PublishContainer` target to package `cleanarr:latest` as a Docker-loadable archive.
Override the image name or tag when needed:

```powershell
atom BuildDocker --docker-image ghcr.io/example/cleanarr --docker-tag 1.0.0
```

The archive is written to `atom-publish\Cleanarr-docker\cleanarr.tar.gz` in the repository root. In GitHub Actions, the
`Build` workflow uploads it as the `Cleanarr-docker` artifact. Load it into Docker with
`docker load --input atom-publish/Cleanarr-docker/cleanarr.tar.gz` from the repository root. The container listens on port `8080`. Set `Auth__Username` and `Auth__PasswordHash`
first, or the container exits with an error naming the missing setting, including when upgrading from an earlier version.

The container runs as the non-root user `1654`, which cannot write to `/app`, so the default database path does not
work there: the container exits at startup. Mount a data directory that user can write, and point the database at it,
for example `--mount type=bind,source=/srv/cleanarr,target=/data` with
`ConnectionStrings__Cleanarr="Data Source=/data/cleanarr.db"`. The keys that protect the session and antiforgery
cookies are then kept in `/data/data-protection-keys`, where they survive restarts. A restart still signs the admin
out (see [Sessions](#sessions)).
Also set `AllowedHosts` to the names you use: the default covers only `localhost`, `127.0.0.1`, and `[::1]`, so the
container starts normally but answers a LAN IP or host name with a `400` response. Configure integrations, persistence, storage,
and telemetry through environment variables or another deployment configuration provider; do not put credentials in the
image. For a supported, hardened setup, use the Compose sample below.

### Run with Docker Compose

[`deploy/compose/`](deploy/compose) holds a sample Compose definition for a Linux x64 Docker host on your LAN. It needs
Docker Compose 2.24 or later. The sample is plain HTTP: never expose it to the internet. For HTTPS, put it behind a TLS
reverse proxy on the LAN, as described in [Run behind a TLS reverse proxy](#run-behind-a-tls-reverse-proxy).

The sample's two environment files do different jobs:

- `.env` is read by Compose only, to fill in `compose.yaml`: the image, the published address and port, and the host
  directories. It never reaches the container.
- `cleanarr.env` is passed to the container. It holds the admin login, `AllowedHosts`, and the integration settings,
  including API keys. Save it with LF line endings.

To set it up:

1. Get the image: run `atom BuildDocker` on a machine with the .NET 11 SDK, copy
   `atom-publish/Cleanarr-docker/cleanarr.tar.gz` to the Docker host, and run
   `docker load --input cleanarr.tar.gz`. The sample uses `cleanarr:latest` and never pulls from a registry
   (`CLEANARR_PULL_POLICY=never`).
2. Copy `deploy/compose/` to a deployment directory. Copy `.env.example` to `.env` and `cleanarr.env.example` to
   `cleanarr.env`, then run `chmod 600 cleanarr.env`.
3. Create the data directory on a local disk, never a network share, and give it to the image's user:
   `mkdir data && sudo chown 1654:1654 data && chmod 700 data`. It holds the SQLite database, its journal files, the
   deletion audit trail, and the `data-protection-keys` directory, which holds the keys for the session and antiforgery
   cookies. Outside Windows those keys are stored unencrypted, so keep the directory private to that user.
4. Generate the password hash with `docker run --rm -it --network none cleanarr:latest hash-password`, and paste it into
   `cleanarr.env`. Do not use `docker compose run`, which would load `cleanarr.env` for no reason.
5. Fill in `AllowedHosts` and the integration settings in `cleanarr.env`. List every name and address you type in the
   browser, and keep `127.0.0.1` if you also use the loopback port or an SSH tunnel; see
   [Allowed hosts](#allowed-hosts).
6. Set `CLEANARR_MOVIES_DIR` and `CLEANARR_TV_DIR` in `.env` (see storage below). To reach Cleanarr from other machines,
   set `CLEANARR_BIND_ADDRESS` to this host's LAN address. It defaults to `127.0.0.1`. Docker-published ports bypass
   host firewalls such as ufw, so never use `0.0.0.0` on a host with a public address.
7. Run `docker compose up -d`, then open `http://<listed host>:<port>/login`. If the container keeps restarting,
   `docker compose logs cleanarr` names the missing or refused setting.

What the sample does:

- It mounts `data/` at `/data` and sets `ConnectionStrings__Cleanarr=Data Source=/data/cleanarr.db`, so the cookie keys
  are kept in `/data/data-protection-keys` and survive restarts and image updates. A restart still signs the admin
  out; see [Sessions](#sessions).
- It mounts the movie and TV directories read-only at `/media/movies` and `/media/tv`, with `create_host_path: false`,
  so a mistyped path fails the start instead of creating an empty directory. Cleanarr only measures free space there;
  deletions always go through Radarr and Sonarr.
- It sets `Storage__Path=/media/movies` and `Storage__TvPath=/media/tv` itself, so `cleanarr.env` cannot point them
  elsewhere by accident. Remove the TV line and mount to withhold TV storage previews.
- It runs with a read-only root filesystem, a tmpfs for `/tmp` and `/home/app`, all capabilities dropped, and
  `no-new-privileges`. It restarts with `unless-stopped` and gives a stop 45 seconds before Docker kills it.
- It has no healthcheck. `TestDockerImage` in CI is what proves that the image starts, refuses to start without the
  admin login, and signs in through this sample.

Storage paths:

- Point `CLEANARR_MOVIES_DIR` and `CLEANARR_TV_DIR` at directories on the volume that holds each library, usually the
  Radarr and Sonarr root folders. Their paths inside Radarr and Sonarr do not matter.
- In a container, a storage path that no mount holds is refused rather than measured against the container's own disk
  (see [Configure](#configure)). Never point `Storage__Path` or `Storage__TvPath` at `/media`, `/app`, `/data`, `/tmp`,
  or `/home/app`.
- A network share must be mounted on the host before Docker starts the container. Otherwise the bind mount captures
  the empty directory beneath it and the wrong disk is measured. Alternatively, use a Docker volume with the `nfs` or
  `cifs` driver, which fails the start when the share is unavailable.
- After the first movie ranking, compare the storage preview with `df -h` for the same host directory. A mismatch
  means the path is not on the intended volume.
- Docker Desktop is not supported for storage previews, because its figures come from the virtual machine's share.
- These path rules are for single paths. For a library spread over several volumes, see
  [Several volumes](#several-volumes) and the commented example in `compose.yaml` and `cleanarr.env.example`.

Operations and limitations:

- Back up by running `docker compose stop` and copying `data/`, including its `-wal` and `-shm` files and the
  `data-protection-keys` directory. If that directory is lost or deleted, the next start creates new keys, and
  sign-in pages left open from before must be reloaded. Migrations run
  forward only at startup, so back up before loading a newer image; an older image may not start against a migrated
  database.
- Run one instance per data directory. The ranking lock and the one-at-a-time delete rule are per process.
- When Cleanarr creates a key, the log warns that no XML encryptor is configured and the key may be stored
  unencrypted. That is expected outside Windows; the directory's permissions are what protect the key.
- The images are x64 only.
- Environment variables, including the password hash and API keys, are visible to anyone who can run `docker inspect`.
  Docker access is already root-equivalent on the host. Keep `cleanarr.env` at mode 600, owned by the deploying user.

### Run behind a TLS reverse proxy

To use HTTPS on your LAN, put one TLS-terminating reverse proxy in front of Cleanarr. It does not make internet exposure
safe: never publish Cleanarr or its proxy to the internet.

TLS covers only the connection from the browser to the proxy. The hop from the proxy to Cleanarr is still plain HTTP,
carrying the password and session cookie in clear. Keep that hop off the shared network: run the proxy on the same
machine as Cleanarr, or on the same Compose network as in the sample below. If the proxy must run on another machine,
the HTTP hop crosses your LAN, so restrict it to the proxy as described below and treat that link as trusted.

Supported setup:

- One proxy hop, on your LAN. Chains of proxies are not supported.
- Cleanarr at the root of a dedicated host name, such as `cleanarr.home.example`. Sub-paths such as `/cleanarr` are not
  supported, and HSTS (below) applies to the whole host name.

The proxy must:

- pass the `Host` header exactly as the browser sent it, including any non-default port;
- set `X-Forwarded-Proto`, overwriting anything the client sent;
- pass WebSocket upgrades through, because the live connection is a WebSocket;
- allow long idle connections, an hour or more, so open pages are not dropped.

Cleanarr settings, in `cleanarr.env` or your configuration provider:

```text
AllowedHosts=cleanarr.home.example
ReverseProxy__TrustedProxies=192.0.2.20
Auth__RequireSecureCookie=true
```

- `AllowedHosts` lists the name in the browser's address bar.
- `ReverseProxy__TrustedProxies` is the proxy's own address, as Cleanarr sees the connection. The details are in
  [Behind a reverse proxy](#behind-a-reverse-proxy).
- `Auth__RequireSecureCookie=true` keeps the cookies `Secure` even if the proxy stops sending `X-Forwarded-Proto`.

Close the direct path, so plain HTTP from other devices cannot bypass the proxy:

- **Proxy on the same machine or Compose network:** stop publishing Cleanarr's own port, or bind it to loopback.
- **Proxy on another machine:** Cleanarr's port must stay reachable from the proxy, so publish it on the Cleanarr host's
  LAN address and allow only the proxy's address to connect, with a firewall rule on that host. Docker-published ports
  bypass ufw and firewalld rules, so for a container put the rule in Docker's `DOCKER-USER` chain, or in your router or
  switch.

With `RequireSecureCookie` on, signing in over a direct HTTP path loops back to the sign-in page anyway.

#### Caddy

Caddy passes `Host` through, sets `X-Forwarded-Proto`, proxies WebSockets, and redirects HTTP to HTTPS, all by default.

```caddyfile
cleanarr.home.example {
	# Certificates from Caddy's local certificate authority. Install its root certificate on your devices,
	# or use your own internal CA or a DNS-01 certificate.
	tls internal
	reverse_proxy 192.0.2.50:8080
}
```

With Caddy on `192.0.2.20` and Cleanarr on `192.0.2.50`, set `ReverseProxy__TrustedProxies=192.0.2.20`.

#### nginx

```nginx
map $http_upgrade $connection_upgrade {
    default upgrade;
    ''      close;
}

server {
    # LAN only: bind 80 and 443 to the proxy's LAN address (listen 192.0.2.20:80); never expose them to the internet.
    listen 80;
    server_name cleanarr.home.example;
    return 301 https://$host$request_uri;
}

server {
    listen 443 ssl;
    http2 on;
    server_name cleanarr.home.example;

    ssl_certificate     /etc/nginx/tls/cleanarr.crt;
    ssl_certificate_key /etc/nginx/tls/cleanarr.key;

    location / {
        proxy_pass http://192.0.2.50:8080;
        proxy_http_version 1.1;

        # Host exactly as the browser sent it, port included. $host would drop a non-default port
        # and the live connection would get a 403.
        proxy_set_header Host $http_host;

        # Overwrites anything the client sent. Cleanarr ignores X-Forwarded-For and X-Forwarded-Host.
        proxy_set_header X-Forwarded-Proto $scheme;

        # Blazor's live connection is a WebSocket.
        proxy_set_header Upgrade $http_upgrade;
        proxy_set_header Connection $connection_upgrade;
        proxy_read_timeout 1h;
        proxy_send_timeout 1h;
    }
}
```

Other proxies need the same four things. HAProxy, for example, needs
`http-request set-header X-Forwarded-Proto https if { ssl_fc }`.

#### Same machine, no containers

Bind Cleanarr to loopback only, for example `ASPNETCORE_URLS=http://127.0.0.1:5000`, and proxy to it. Set
`ReverseProxy__TrustedProxies=127.0.0.1;::1`, because a proxy that resolves `localhost` may connect over `::1`. This
closes the direct path by construction.

#### With the Compose sample

[`deploy/compose/compose.proxy.yaml`](deploy/compose/compose.proxy.yaml) adds a Caddy proxy to the Compose sample:

1. Copy `Caddyfile.example` to `Caddyfile` and put your host name in it.
2. In `cleanarr.env`, set `AllowedHosts` to that host name, `ReverseProxy__TrustedProxies=172.30.0.10`, and
   `Auth__RequireSecureCookie=true`.
3. Set `CLEANARR_BIND_ADDRESS` in `.env` to this host's LAN address. The proxy publishes ports 80 and 443 there.
4. Run `docker compose -f compose.yaml -f compose.proxy.yaml up -d`.

The override puts both services on a network with a fixed subnet and gives the proxy the fixed address `172.30.0.10`,
so Cleanarr trusts exactly that one address. It also stops publishing Cleanarr's own port (`ports: !reset []`), so the
proxy is the only way in. Caddy keeps its certificates in the `caddy-data` volume. Install Caddy's root certificate on
your devices: `docker compose -f compose.yaml -f compose.proxy.yaml exec proxy cat /data/caddy/pki/authorities/local/root.crt`.

#### Troubleshooting

- **`400 Bad Request`:** the host name is not in `AllowedHosts`, or the proxy changed the `Host` header.
- **The page loads but stays disconnected, and the browser shows a `403` for `/_blazor`:** the proxy dropped or added a
  port in `Host`. With nginx, use `proxy_set_header Host $http_host;`, not `$host`. A proxy that adds `:443` causes it
  too.
- **Signing in returns to the sign-in page with no error:** the browser is on plain HTTP while `RequireSecureCookie` is
  on, or the proxy is not sending `X-Forwarded-Proto` and `ReverseProxy__TrustedProxies` does not match the address it
  connects from.
- **Open pages drop their connection after a minute or so:** the proxy does not pass WebSocket upgrades, or its idle
  timeout is too short.
- **Cleanarr refuses to start and names `ForwardedHeaders_Enabled`:** remove `ASPNETCORE_FORWARDEDHEADERS_ENABLED` or
  `DOTNET_FORWARDEDHEADERS_ENABLED` and use `ReverseProxy__TrustedProxies`.

#### Check your setup

1. Sign in over `https://`. In the browser's developer tools, the `.Cleanarr.Session` cookie shows `Secure`.
2. The live connection is `wss://` with status `101`, and the ranking pages update interactively.
3. While signed in, open `/login`: you land on `/` over `https://`, never `http://`.
4. After five wrong passwords within a minute, the next attempt shows "Too many attempts". Another device through the
   same proxy is throttled too: behind a proxy every device shares the proxy's address.
5. Sign out on one device. Another device returns to the sign-in page within about 30 seconds.

## Browser E2E tests

`Cleanarr.E2E.Tests` drives Chromium against `Cleanarr.E2EHost`, an in-process Kestrel host with synthetic integrations
and a temporary SQLite database per scenario. It never calls live media services.

Cleanarr uses [Atom](https://invex-games.github.io/atom/README.html) for browser-test automation. Install its optional
global tool with `dotnet tool install --global Invex.Atom.Tool`, or invoke the build project directly. Both UI targets
build the test project and install the pinned Chromium revision automatically:

```powershell
# Full headless suite
atom UiTestHeadless

# One scenario
atom UiTestHeadless --pw-scenario Populated

# Headed inspection
atom UiTest --pw-scenario Populated --pw-slow-mo-milliseconds 250
atom UiTest --pw-scenario Empty --pw-inspector true

# Direct invocation when the global tool is unavailable
dotnet run --project _atom\_atom.csproj -- UiTestHeadless --pw-scenario All
```

`--pw-scenario` accepts `Populated`, `Empty`, `ProtectedIncomplete`, `IntegrationErrors`, `Loading`, `Isolated`,
`Automation`, `MultiVolume`, or `All` (the default). `--pw-configuration` selects the build configuration. `UiTest` also accepts
`--pw-slow-mo-milliseconds` and `--pw-inspector`.

Each browser session writes a full-page screenshot, rendered HTML, Playwright trace, console/page/request logs, and a
manifest under `artifacts\playwright\<scenario>\<test>_<route>_<viewport>\`. These files are gitignored review aids, not
pixel-perfect baselines; never commit them.

## Project status

Cleanarr is not ready to manage a production library automatically. Movie and whole-series TV ranking, preview
recommendations, explicitly confirmed deletion through Radarr or Sonarr, an audit trail of deletion attempts, and
automated cleanup (a dry run, or deletion behind a per-library policy and a configuration master switch) are implemented. Seasons can be ranked, previewed, protected, and deleted, singly
or through a rank of the season preview. Per-episode ranking, per-episode deletion, Sonarr import-list protection, and automated cleanup of seasons remain unimplemented. Automated cleanup across several volumes and hardlink detection are not planned. Access control is a single admin login by design; additional users,
roles, or viewer accounts are not planned.

See [`ROADMAP.md`](ROADMAP.md) for planned work and what is deliberately out of scope.

## Contributing

See [`AGENTS.md`](AGENTS.md) for the repository architecture, commands, safety invariants, and contribution guidance.

## License

Cleanarr is licensed under the [MIT License](LICENSE.txt).
