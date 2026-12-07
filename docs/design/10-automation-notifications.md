# Design: Automation notifications

Status: shipped. PRs 1 to 3 are implemented; each lists where the code differs from this design. The owner asked for this design on 2026-12-05 and answered its open decisions on
2026-12-06 (section 17). Every answer took the recommendation except O2, the channels: v1 builds a **Telegram** channel
and the **generic JSON webhook**, and ntfy and Apprise become possible later channels. It is design 08's optional PR 5
and settles open decision O8 of [`08-automated-cleanup.md`](08-automated-cleanup.md), which deferred external
notifications (08 D19) to a separate design for the channel, the secret handling and the payload privacy.

Line and symbol references are to `main` at commit `e836c47`, where automation is dry-run only. Section 4.2 lists what
arrives with 08 PR 4 (execution), which was in progress when this was written and has since shipped. This design does
not depend on PR 4's exact code, only on what design 08 already specifies: execute runs, latching stops and run
acknowledgement. The PR that builds it uses whatever names PR 4 shipped.

## Contents

1. [Summary of decisions](#1-summary-of-decisions)
2. [Goal and scope](#2-goal-and-scope)
3. [Channel options](#3-channel-options)
4. [Current state](#4-current-state)
5. [Events](#5-events)
6. [Delivery model](#6-delivery-model)
7. [Payload and privacy](#7-payload-and-privacy)
8. [Configuration and secrets](#8-configuration-and-secrets)
9. [HTTP rules](#9-http-rules)
10. [Data model](#10-data-model)
11. [UI](#11-ui)
12. [Logging and telemetry](#12-logging-and-telemetry)
13. [Tests](#13-tests)
14. [PR breakdown](#14-pr-breakdown)
15. [Documentation updates](#15-documentation-updates)
16. [Risks](#16-risks)
17. [Owner decisions](#17-owner-decisions)
18. [Out of scope and interactions](#18-out-of-scope-and-interactions)

## 1. Summary of decisions

| # | Decision | Why |
|---|---|---|
| N1 | Notifications are an **observer of persisted records**. A separate hosted service, `NotificationDispatcher`, polls rows that are already final: finished automation runs, kill-switch events, and the unresolved-attempt set. The automation runner, `DeletionAuditor`, the management services and the revalidators never reference notifications. | Delivery then happens after the run's final audit write by construction, and no notification code runs inside a deletion attempt. A notification failure cannot block, delay or change a deletion, or turn into permission to delete. |
| N2 | Six event kinds (section 5): an execute run that deleted something, a run that stopped on an attention stop rule or failed, an interrupted run, a kill-switch change, new unresolved deletion attempts, and (off by default) a scheduled dry run with results. **Skipped runs never notify.** | These are what the admin must see without opening `/automation`. A skip such as `RankingNotClean` or `LatchedStop` repeats every cycle and is a consequence of a state the admin was already told about. |
| N3 | v1 channels: a built-in **Telegram** channel (a bot token and a chat ID, sent to the fixed `https://api.telegram.org` host) and a **generic JSON webhook** (O2, answered 2026-12-06). ntfy, Apprise, Discord, Gotify and email are possible later channels, not rejected (section 3.4). | The owner's server already sends its alerts to one shared Telegram bot by calling the Bot API directly, with no relay service such as Apprise or ntfy, so Cleanarr sends to the same bot and chat. The webhook is the escape hatch for anything else. The Telegram token sits in the URL path, so section 8.3 and section 12 keep it out of every log, exception, trace, record and page. |
| N4 | Channel endpoints and secrets come **only from configuration** (environment, user secrets, the Compose `cleanarr.env`), never from the UI or the database. Setting any key of a channel registers it, and startup validation then checks all of its keys, naming the key and never the value. | The same model as Seerr (`SeerrRegistration.AddCleanarrSeerr`). Someone with the admin session cannot point notifications at a new address, and nothing secret is stored in SQLite. |
| N5 | The UI owns only **what** is sent: per-event toggles, per-channel enable, in a versioned, insert-only settings table. The title opt-in is a configuration switch (`Notifications:AllowTitles`) and a UI toggle, both needed (O3). | The same split as 08 D4: a hijacked admin session can turn notifications down, but cannot widen what leaves the host. |
| N6 | The payload is built from a **closed allowlist** of fields: kinds, library, mode, trigger, status, stop reason as an enum name with fixed text, counts, byte figures, UTC timestamps, the run ID and a link. Titles only with the opt-in. Never paths, requester names or IDs, Seerr IDs, external media IDs, refusal reasons, `SkipDetail`, or exception text. | Refusal reasons and skip details can name people, companies or titles. Fixed text from enums cannot. |
| N7 | Delivery is **at most once per (channel, event)**. Each event key is recorded, under a unique key, before the send that carries it. A send is retried only when it failed before any request byte left Cleanarr (DNS, connection or TLS handshake failure), up to 3 attempts. Any HTTP answer, 429 and 5xx included, and any timeout are final: a receiver or a proxy in front of it may have acted on the request. | A POST is not idempotent, and AGENTS.md allows retries only for idempotent operations. A duplicate message is a nuisance; it is still not worth a design that sends one. The delivery history shows what was missed. |
| N8 | A delivery failure is recorded only in `NotificationSends`, with a fixed category enum. It is never a ranking source failure (X3), an audit row, a run status or a latch, and nothing in automation reads it. | Notifications are information, not a safety control. |
| N9 | The dispatcher skips its tick while `IAutomationRunControl.ActiveRunId` is set, writes one short single-row statement at a time, and never holds a transaction across a send. This reduces contention; it does not exclude it (section 6.5). | It keeps SQLite write contention away from `DeletionAuditor`'s pending write, whose failure is `AuditUnavailable`, which latches (08 D17). |
| N10 | **Not a liveness monitor.** A dead process, a stopped scheduler, an unreadable database or a run left `Running` produce silence. The README says so, and points to OTLP metrics (08 section 15) for alerting on absence. | The dispatcher runs in the same process and reads the same database. It cannot report its own failure. |

## 2. Goal and scope

### 2.1 Goal

Tell the owner, off the host and without opening Cleanarr, when automation has done something that needs a look:
deleted media, stopped or latched, was interrupted, was paused or resumed, or left a deletion attempt needing review.
Do this without adding any path by which a notification affects a deletion, and without sending media titles, user
activity or secrets to a third party by default.

### 2.2 In scope

- The events, their per-event settings, deduplication and rate limiting (section 5).
- Two channels: Telegram and a generic webhook (section 3).
- Configuration, secret handling and startup validation (section 8).
- The payload allowlist and the title opt-in (section 7).
- Delivery, retries and failure records (section 6).
- A `/settings/notifications` tab with a test send and the delivery history (section 11).

### 2.3 Out of scope

- Notifications for anything other than automation and deletion review: ranking runs, `/status` failures, manual
  deletions that succeed. Manual attempts appear only through the unresolved-attempt event.
- ntfy, Apprise, Discord, Gotify and SMTP channels (section 3.4, O2). Each is a possible later channel.
- A local Telegram Bot API server, Telegram channel usernames (`@name`) as the chat, and forum topics
  (`message_thread_id`) (section 3.1).
- Inbound actions from a notification (for example Telegram inline buttons or ntfy actions). Every control stays in
  the signed-in UI.
- Reminders for unresolved attempts that stay unresolved (O4).
- Liveness monitoring (N10).

## 3. Channel options

### 3.1 Facts for the v1 channels

Facts were checked against each project's own documentation: the webhook convention on 2026-12-05, and Telegram on
2026-12-06 against the [Bot API](https://core.telegram.org/bots/api) (its "Making requests", `sendMessage`,
`ResponseParameters`, formatting and `LinkPreviewOptions` sections) and the [bot FAQ](https://core.telegram.org/bots/faq).
Anything not confirmed there is marked **assumed**, as in design 03 section 3; PR 1 confirms it against a recorded
response.

**Generic webhook.** There is no standard. The convention that Radarr's own Webhook connection follows is a JSON body
sent by POST (or PUT, chosen by a setting) with an `eventType` discriminator, plus optional basic auth and custom
headers ([`WebhookProxy.cs`](https://github.com/Radarr/Radarr/blob/baf55ead2b6f83022897346f7fc9d9445ffaec47/src/NzbDrone.Core/Notifications/Webhook/WebhookProxy.cs),
`WebhookMethod.cs` and `WebhookPayload.cs` in the same folder). The receiver (Home Assistant, n8n, Node-RED, a script)
decides what to do with it.

**Telegram Bot API:**

- Requests go to `https://api.telegram.org/bot<token>/<METHOD_NAME>`, so **the bot token is in the URL path**. All
  queries must use HTTPS. GET and POST are accepted, and parameters may be sent as `application/json` (except file
  uploads), form data or a query string. The token "looks something like" `123456:ABC-DEF1234ghIkl-zyx57W2v1u123ew11`;
  that is an example, and no format is stated (**assumed**: digits, a colon, then letters, digits, `_` and `-`).
- Every response is a JSON object with a boolean `ok`, a `result` on success, and on failure an optional
  human-readable `description`, an integer `error_code` whose "contents are subject to change", and optional
  `parameters`. `ResponseParameters.retry_after` is, when flood control is exceeded, the seconds to wait before the
  request can be repeated; `migrate_to_chat_id` says the group became a supergroup with a new ID. The docs do not say
  that the HTTP status equals `error_code`, nor which status flood control uses; the FAQ says a bot over the limits
  "will begin receiving 429 errors" (**assumed**: the HTTP status carries the error, and flood control is HTTP 429).
- `sendMessage` takes `chat_id` (required: an integer chat ID, or `@username` of a bot, supergroup or channel) and
  `text`, "1-4096 characters after entities parsing". Optional fields include `parse_mode` (`MarkdownV2`, `HTML`, or
  legacy `Markdown`), `entities`, `link_preview_options` (`is_disabled` turns the preview off), `disable_notification`
  (sends the message silently), `protect_content` and `message_thread_id` (forum topics only). The docs do not say
  what unit the 4,096 limit counts, nor state that text with no `parse_mode` is sent unparsed (**assumed**: no parsing
  without `parse_mode`, and the limit counts UTF-16 code units, the unit Telegram uses for entity offsets).
- Formatting, if a parse mode were used: HTML needs `<`, `>` and `&` escaped as entities; MarkdownV2 needs a backslash
  before each of ``_ * [ ] ( ) ~ ` > # + - = | { } . !`` and before a backslash. Cleanarr uses neither (section 9).
- Chat identifiers have at most 52 significant bits, so "a signed 64-bit integer or double-precision float type is
  safe". The docs do not state that group and supergroup IDs are negative (**assumed**, as every published example
  shows).
- The FAQ advises avoiding more than one message a second to one chat, says a bot cannot send more than 20 messages a
  minute to a group, and gives about 30 messages a second in bulk. These limits are per bot, not per sender.
- It is a cloud service only: every message, and the token, go to Telegram's servers. A local Bot API server can take
  the requests instead of `https://api.telegram.org`; the docs do not give its URL form, and v1 does not support it.

### 3.2 Facts for possible later channels

Checked on 2026-12-05. None is built in v1 (section 3.4); the facts are kept so a later channel starts from them.

**ntfy** ([publishing](https://docs.ntfy.sh/publish/), [FAQ](https://docs.ntfy.sh/faq/)):

- Publish with an HTTP PUT or POST to `<server>/<topic>`, with the message as the body. The `X-Title`, `X-Priority`
  (1 to 5, 3 is the default) and `X-Tags` headers set the title, priority and tags. JSON publishing posts to the server
  root URL, not the topic URL, with `topic` as the only required field, plus `title`, `message`, `priority`, `tags` and
  `click`.
- Protected topics accept an access token as `Authorization: Bearer <token>`, or basic auth. The docs warn that basic
  auth is only base64 and needs HTTPS. Every token in the docs starts `tk_`; the docs do not state that as a rule
  (**assumed**).
- The server is open source and self-hostable. On the public `ntfy.sh` there is no sign-up and no access control by
  default, so **the topic name works as a password**: anyone who knows it can read and publish. Cached messages are kept
  12 hours by default.
- Limits, from the publishing page's Limitations section: a message is at most 4,096 bytes (longer ones become
  attachments). By default a visitor may send a burst of 60 requests, refilled at one every 5 seconds, and `ntfy.sh`
  allows 250 messages a day. These three figures came from a summary of the page, not a verbatim quote (**assumed**).

**Apprise API** ([caronc/apprise-api](https://github.com/caronc/apprise-api), MIT):

- A self-hosted HTTP front end for the Apprise library, published as the `caronc/apprise` Docker image.
- `POST /notify/{KEY}` "Sends notification(s) through a saved configuration", taking `body`, `title`, `type`
  (`info`, `success`, `warning` or `failure`, default `info`), `tag` and `format` (`text`, `markdown` or `html`). It
  accepts JSON when the request has `Content-Type: application/json`.
- The saved configuration holds service URLs, which carry their own credentials (for example `discord://<id>/<token>`,
  `mailto://<user>:<pass>@<host>`). With a saved key, **those credentials stay in Apprise**, and Cleanarr would hold only
  the Apprise address and the key.
- The stateless `POST /notify` takes the service URLs in the request. A later Apprise channel would not use it, because
  it would put every service's credentials in Cleanarr's configuration and request bodies.

**Discord** ([webhook resource](https://docs.discord.com/developers/resources/webhook),
[message limits](https://docs.discord.com/developers/resources/message),
[rate limits](https://docs.discord.com/developers/topics/rate-limits)):

- Executing a webhook is `POST /webhooks/{webhook.id}/{webhook.token}`. **The token is in the URL path**, and anyone
  holding the URL can post.
- `content` is at most 2,000 characters. A message carries up to 10 embeds, with a combined text limit of 6,000
  characters. `allowed_mentions: {"parse": []}` suppresses every ping.
- A 429 carries `Retry-After` and a `retry_after` body field. The docs say to read the rate-limit headers rather than
  hard-code limits.

**Email (SMTP)**:

- Microsoft does not recommend `System.Net.Mail.SmtpClient` for new development, "because `SmtpClient` doesn't support
  many modern protocols", and suggests MailKit. The class is not marked `[Obsolete]`
  ([SmtpClient](https://learn.microsoft.com/dotnet/api/system.net.mail.smtpclient)).
- MailKit is MIT licensed, at version 5.0.0 on NuGet, which has breaking changes from 4.x
  ([MailKit](https://github.com/jstedfast/MailKit)). Its `SecureSocketOptions` maps `StartTls` to port 587 and
  `SslOnConnect` to port 465, and calls `StartTlsWhenAvailable` and `None` not recommended.
- SMTP needs a host, port, TLS mode, user, password, sender and recipient. It is a new protocol, not an HTTP POST, and
  a new package dependency.

**Gotify** ([push messages](https://gotify.net/docs/pushmsg),
[API spec](https://github.com/gotify/server/blob/master/docs/spec.json)):

- `POST /message` with an application token in the `X-Gotify-Key` header, `Authorization: Bearer <token>`, or a
  `token` query parameter. JSON fields are `title`, `message` (the only required one), `priority` and `extras`.
- A self-hosted server with its own Android client. No hosted service was found (**assumed**).

### 3.3 Comparison

| Channel | Transport | Where the secret sits | Data leaves the LAN | Cleanarr code | Reaches the phone |
|---|---|---|---|---|---|
| Telegram (v1) | HTTPS POST, JSON | Token in the URL path | Always | Small, plus token redaction | Yes, Telegram app |
| Generic webhook (v1) | HTTP POST, JSON | Optional header value, or the URL | Only if the receiver is outside | Smallest | Through the receiver |
| ntfy (later) | HTTP POST, JSON | Topic name, optional token header | Only with `ntfy.sh` | Small | Yes, ntfy app |
| Apprise API (later) | HTTP POST, JSON | Key in the URL path, service credentials stay in Apprise | Depends on the services configured in Apprise | Small | Through its services |
| Discord (later) | HTTP POST, JSON | Token in the URL path | Always | Small, plus rate-limit handling | Yes |
| Gotify (later) | HTTP POST, JSON | Header value | No (self-hosted) | Small | Android only |
| Email (later) | SMTP | User and password | Usually | New dependency, TLS modes | Yes |

### 3.4 Decision (O2, answered 2026-12-06)

v1 builds two channels: **Telegram** and the **generic webhook**. This changes the original recommendation (webhook,
ntfy and Apprise with a saved key).

- The owner's server already has a notification setup: other tools on it post to one shared Telegram bot by calling
  the Bot API directly. There is no relay service such as Apprise or ntfy. Cleanarr sends to the same bot and chat, so
  its alerts arrive where the owner already looks, with no new service to run.
- Configuration is a bot token and a chat ID (section 8.1). Cleanarr does not parse a Shoutrrr `telegram://` URL; the
  token key's character rule refuses one (section 8.2).
- The original objection was that the token sits in the URL path, which exception text, telemetry and logs treat as
  not secret. The design meets it head on instead of avoiding it: the host is fixed and HTTPS only, so on the network a
  proxy or observer sees only `api.telegram.org`; the token is never in a log, exception message, trace, delivery record
  or page (section 8.3); the HTTP client spans for that host are dropped (section 12); and tests use distinctive token
  values to prove each of those (section 13).
- The webhook stays as the escape hatch: anything that takes JSON can consume it, and it adds almost no code.
- ntfy, Apprise (with a saved key), Discord, Gotify and email are possible later channels, not rejected. Each can be
  added as its own channel without changing the event model.

## 4. Current state

### 4.1 On `main` at `e836c47`

- Automation is dry-run only. `AutomationRunStatus` is `Running`, `Completed`, `Stopped`, `Skipped`, `Failed` or
  `Interrupted` (`src/Cleanarr.Application/Automation/AutomationEnums.cs`). `AutomationStopReason`
  (`src/Cleanarr.Domain/Automation/AutomationStopReason.cs`) already lists the execute reasons, including the latching
  `AuditUnavailable`, `DeleteFailed` and `SpaceNotReclaimed`.
- `IAutomationRunStore` (`AutomationStores.cs`) completes a run once, from `Running` to a final status, with
  `CompleteRunAsync`. `MarkInterruptedAsync` sets every `Running` row to `Interrupted` and sets `CompletedUtc` to the
  sweep time (`AutomationRunRepository.cs:177-210`). `GetRecentAsync` reads run records, and `GetAsync` one run with
  its items. There is no query by `CompletedUtc`.
- Latching is already modelled: `AutomationStopRules.LatchingReasons` lists the three latching stop reasons, and
  `GetUnacknowledgedBlockingRunsAsync` also treats an execute run that is `Interrupted`, `Failed` or left `Running` as
  blocking (08 D17). `AcknowledgeAsync` and `AutomationRunRecord.AcknowledgedUtc` exist, as does
  `AutomationSkipReason.LatchedStop`.
- Each run item stores a `Title` (`AutomationRunItemRecord`). That is the only title the notification payload could
  ever take.
- The kill switch is the append-only `AutomationControlEvents` table, with a `Sequence`, `Paused` and `ChangedUtc`
  (`src/Cleanarr.Persistence/Entities/AutomationEntities.cs:33`).
  `AutomationSettingsService.SetPausedAsync` writes the event and then stops any run (`AutomationUiServices.cs:112-124`).
  It appends a row on every call, even when the state does not change. `IAutomationControlStore` exposes only
  `GetCurrentAsync`, with no sequence and no event list.
- `IAutomationRunControl` exposes `ActiveLibrary` and `ActiveRunId` (`AutomationServices.cs:52-64`).
- Every reader of the unresolved set goes through `IDeletionReviewService.GetUnresolvedAsync`, which drops Pending
  entries held by a live attempt (interface at `DeletionReviewService.cs:30`, the filter in its `GetUnresolvedAsync`).
  The SQL form counts Pending, `Incomplete`, and Failed with the DELETE sent (`DeletionAuditRepository.cs:645-658`).
  (The interface's doc comment does not mention `Incomplete`; the implementation includes it.) `GetHintsAsync`, which
  reads Radarr and Sonarr, is not used here.
- Integration clients set `AllowAutoRedirect = false` on `UseSocketsHttpHandler`. The Seerr, Tautulli and TMDb clients
  also remove HTTP client loggers with `RemoveAllLoggers`. Seerr validates its options with `ValidateOnStart`
  (`SeerrServiceCollectionExtensions.AddSeerrClient`), which runs when the host starts, after `Build()`, while
  `CleanarrAuthConfiguration.Validate` and the storage configuration throw before `Build()` and name the key.
  `RedirectTests` (`tests/Cleanarr.Integrations.Tests`) runs every client through its registration against a
  redirecting server.
- Telemetry: `PrivacyActivityProcessor` clears URL path, query and template tags and anything named like
  `authorization`, `api-key` or `cookie`, but not the host (`src/Cleanarr/Telemetry/PrivacyActivityProcessor.cs`). The
  HTTP client instrumentation filter excludes only the Tautulli host
  (`CleanarrTelemetryServiceCollectionExtensions.cs:44-51`). `TelemetryPrivacyTests` covers it.
- The Compose template is `deploy/compose/cleanarr.env.example`. `ComposeSampleTests` fails if it lists a key nothing
  reads (options classes, or the `DirectlyReadKeys` list), and if any key in its secrets list has a value.
- `EntitySafetyTests` forbids entity property names containing `apikey`, `api_key`, `secret`, `password`, `token`,
  `credential`, `username` or `authorization`.
- Settings tabs are literal `@page` routes on `SettingsPage.razor` with `SettingsRoutes` constants
  (`src/Cleanarr/Components/Settings/SettingsRoutes.cs`).
- SQLite: the connection string is `Data Source=cleanarr.db` (`appsettings.json`). Microsoft.Data.Sqlite retries a
  busy or locked database until the command timeout, 30 seconds by default
  ([database errors](https://learn.microsoft.com/dotnet/standard/data/sqlite/database-errors)).
- No configuration key holds the URL Cleanarr is reached at. `AllowedHosts` lists host names only.

### 4.2 Arrived with 08 PR 4 (since shipped)

- Execute runs, whose items record `Deleted`, `Refused`, `Failed` and `Busy` with audit links, so latching stops can
  actually happen.
- The **Acknowledge** action on `/automation` (the store side is already on `main`, section 4.1).
- The `Automation:AllowExecution` master switch, added to the Compose template and `ComposeSampleTests`.

Notifications PR 2 (section 14) lands after 08 PR 4, which has shipped, so the execute events can be tested against
real execute runs.

## 5. Events

### 5.1 Event kinds

| Kind | Source | When | Default |
|---|---|---|---|
| `RunDeleted` | `AutomationRuns`, final status | An execute run ended `Completed`, `Stopped` or `Failed` with at least one `Deleted` item | On |
| `RunNeedsAttention` | `AutomationRuns`, final status | A run ended `Failed`, or `Stopped` with an attention stop reason (section 5.2) | On for execute, off for dry runs |
| `RunInterrupted` | `AutomationRuns`, status `Interrupted` | The startup sweep marked the run interrupted | On for execute, off for dry runs |
| `AutomationPaused` / `AutomationResumed` | `AutomationControlEvents` | An event row whose `Paused` differs from the row before it | On |
| `AttemptsNeedReview` | `IDeletionReviewService.GetUnresolvedAsync` | Attempts newly in the unresolved set, from any trigger | On |
| `DryRunResults` | `AutomationRuns`, final status | A **scheduled** dry run ended `Completed` or `Stopped` with at least one `WouldDelete` item | Off |
| `Test` | The settings tab | The admin pressed **Send test** | Not a setting |

**One run produces at most one message**, under the key `run:{runId}`. When a run matches more than one kind, the
first match in this order names the message, and the others' facts ride in it: `RunInterrupted`, then
`RunNeedsAttention`, then `RunDeleted`, then `DryRunResults`. So an interrupted execute run that had deleted items is
one `RunInterrupted` message with its deleted count. The message is sent if any matching kind is enabled.

An execute run is **latched** (08 D17) when it stopped on a latching reason (section 5.2) or ended `Failed` or
`Interrupted`. Its message opens with "Latched: acknowledge on `/automation`", is never sent silently, and carries
`"latched": true` in the webhook body (section 9). The
latched variants of `RunNeedsAttention` and `RunInterrupted` cannot be turned off while their channel is enabled
(O1): a latch blocks automation until the admin acts.

An admin's own pause adds no extra run message: a run stopped by `KillSwitch`, `PolicyChanged`, `RankingChanged` or
`HostStopping` still produces `RunDeleted` or `DryRunResults` if it qualifies, and the pause is its own event.

Manual dry runs never notify: the admin started them from the page and is looking at the result. Skipped runs never
notify (N2). A run still `Running` produces nothing until it is completed or swept.

### 5.2 Attention stop reasons

| Class | Stop reasons | Notifies |
|---|---|---|
| Latching | `SpaceNotReclaimed`, `DeleteFailed`, `AuditUnavailable` (`AutomationStopRules.LatchingReasons`) | `RunNeedsAttention`, latched, cannot be turned off |
| Attention | `ConsecutiveRefusals`, `RevalidationFailed`, `MeasurementUnavailable`, `UnresolvedAttempt`, `MasterSwitchOff`, `PlanIncomplete` | `RunNeedsAttention` |
| Normal | `TargetReached`, `TargetProjected`, `MaxItemsReached`, `MaxBytesReached`, `PlanExhausted` | Only through `RunDeleted` or `DryRunResults` |
| Admin action | `KillSwitch`, `PolicyChanged`, `RankingChanged`, `HostStopping` | Only through `RunDeleted` or `DryRunResults`. The pause itself is its own event |

The class of each stop reason is a single table in code (`NotificationStopReasonClasses`), and a test enumerates every
`AutomationStopReason` value so a new reason cannot be left unclassified. An unclassified value counts as Attention.

### 5.3 Unresolved attempts

- The dispatcher reads `GetUnresolvedAsync(null)` once per tick. It never calls `GetHintsAsync`, so a notification
  tick never reads Radarr or Sonarr.
- An audit ID notifies only after it has been seen in **two consecutive ticks**. Design 08 section 11.1 accepts a
  one-read race in which an attempt that is finishing looks stuck. A second sighting a tick later removes that false
  alarm. The first sightings are kept in memory, so a restart delays a notification by one tick and never loses it.
- All newly confirmed IDs in one tick go into one message: counts by library and by outcome (Pending, Incomplete,
  Failed after sending), the age of the oldest, and a link to `/deletions`. The event key is per audit ID (section 6.2),
  so each attempt is announced once.
- A reviewed attempt leaves the set. Nothing is sent when it does.
- Attempts already unresolved when a channel is first enabled are announced once, in one message, at the first tick
  after the second sighting. This is deliberate: after an upgrade the admin should know they are there.

### 5.4 Per-event settings, rate limiting and deduplication

- **Settings:** one toggle per event kind, the dry-run variants of `RunNeedsAttention` and `RunInterrupted`, and a
  per-channel enable. They live in the versioned `NotificationSettings` table (section 10). Saving creates a version.
- **Deduplication:** every event has a stable key (section 6.2), and `NotificationEvents` has a unique index on
  (channel, event key). A second insert for the same pair fails and nothing is sent. Restarts, overlapping ticks and
  re-reads cannot send an event twice.
- **Backlog limit:** run and kill-switch events are considered only if they happened at or after the channel's
  `FirstEnabledUtc` (section 10), so enabling a channel never replays history, and never more than `LookbackLimit`
  (7 days) before the tick. `FirstEnabledUtc` is the process start time of the first process in which the channel was
  configured and enabled, captured before any hosted service starts, so a run that this start's interruption sweep
  marks `Interrupted` is inside the window. Of the events in the window, one older than `MaxEventAge` (24 hours) when
  the dispatcher first sees it, for example after the process was down for a day, is recorded as `Expired` with no
  send, so the history shows it. Unresolved attempts have no age limit (section 5.3).
- **Rate limit:** at most 12 **sends** (HTTP requests) per channel per rolling hour, test sends included, counted from
  `NotificationSends` (section 10). An aggregated message that carries 20 event keys is one send, and a retry is an
  attempt of the same send, not a new one. An event that finds the hour used up is recorded `Held`. Each tick drains
  held events as soon as the hour has room, whether or not a new event arrived: the next send carries every held event
  as one digest ("4 more automation events since 14:00 UTC", with counts by kind and a link to `/automation`), and
  their rows record the ID of that send. A held latched event is sent first.
- **Aggregation:** one tick sends at most one message per channel per event kind. Two runs completing in one tick
  (movies and TV in the same cycle) become one `RunDeleted` message with a line per run.

The limits are constants, not settings (O6).

## 6. Delivery model

### 6.1 The dispatcher

`NotificationDispatcher` is a `BackgroundService` in `Cleanarr.Application.Notifications`, registered only when at least
one channel is configured. Each tick, every 60 seconds:

1. If `IAutomationRunControl.ActiveRunId` is set, skip the tick (N9). A run's own events are complete only after it
   ends anyway.
2. Read the current `NotificationSettings`. If no channel is enabled, stop here.
3. Detect events in a fresh DI scope, with short reads and no transaction:
   - runs with a final status (not `Skipped`) whose `CompletedUtc` is at or after the earliest enabled channel's
     `FirstEnabledUtc` and within `LookbackLimit`, and that have no event row yet for some enabled channel. This needs a new run-store read,
     `GetFinishedSinceAsync(since)`, returning run records with their item outcome counts;
   - `AutomationControlEvents` rows at or after that time with no event row, compared with the row before each.
     This needs a new control-store read, `GetEventsSinceAsync(since)`, returning `Sequence`, `Paused` and
     `ChangedUtc`;
   - the unresolved set (section 5.3).
4. Classify each event (sections 5.1 and 5.2), drop the disabled ones, mark the ones older than `MaxEventAge`
   `Expired`, and build each payload from the allowlist (section 7).
5. Send, per enabled channel, in this order, while the hour has room (section 5.4):
   1. **Retries:** `Failed` sends with a retryable category (section 6.4), fewer than 3 attempts and a due time,
      oldest first. Each is claimed before it is sent, with one conditional UPDATE from `Failed` with its read
      attempt count to `Pending` with the count plus one. Only a claim that changes the row sends; one that changes
      nothing was taken by another tick or a test send and is skipped.
   2. **Held events:** insert a `Pending` digest send, then claim the channel's `Held` events with one conditional
      UPDATE from `Held` to `Carried` with that `SendId`. The digest carries only the rows that UPDATE changed,
      latched ones named first. If it changed none, the digest is marked `Failed` with `Unknown` and nothing is
      sent.
   3. **New events:** for each message, insert a `NotificationSends` row as `Pending`, then one `NotificationEvents`
      row per event key it carries (each single-row insert fails on the unique key if the key already exists, and a
      key that fails is dropped from the message), send, then update the send to its result. With the hour used up,
      the event rows are inserted `Held` instead, with no send.

   No transaction spans a send. A send whose result write fails stays `Pending`, and the retry step reads only
   `Failed` rows, so it is never sent again (section 6.4).

The dispatcher never takes the scheduler lock, `DeletionTargetLocks`, or any automation service, and calls nothing in
the deletion path. It reads the run store, the control store and `IDeletionReviewService.GetUnresolvedAsync` (whose
implementation also holds Radarr and Sonarr clients for `GetHintsAsync`, which the dispatcher never calls), and writes
only its own four tables (section 10).

### 6.2 Event keys

| Event | Key |
|---|---|
| Run events (`RunInterrupted`, `RunNeedsAttention`, `RunDeleted`, `DryRunResults`) | `run:{runId}` |
| `AutomationPaused`, `AutomationResumed` | `control:{sequence}`; a row that repeats the previous state gets no event row |
| `AttemptsNeedReview` | `unresolved:{auditId}`, one event row per attempt; the message is the send that carried them |
| Test send | `test:{guid}` |

An aggregated message (section 5.4) inserts the event row for every key it carries before sending, so a key carried
once is never carried again. Event rows are the deduplication record; each is kept at least as long as
the send that carried it, and always past the detection lookback (section 10).

### 6.3 Why nothing in automation calls it

An in-process signal from the runner (for example a `Channel<T>` written after `CompleteRunAsync`) would be lost on a
restart and would put notification code on the runner's path. Polling the persisted rows:

- happens only after the final run write, so delivery is always after the run's last audit write (N1);
- survives restarts, because the rows are durable and the delivery table is the cursor;
- needs no change to `AutomationRunner` or `DeletionAuditor`. A test pins that neither references a notification type
  (section 13).

The cost is up to 60 seconds of latency, which is fine for a once-a-day run.

### 6.4 Failures and retries

| Result | Delivery status | Retry |
|---|---|---|
| 2xx | `Sent` | No |
| DNS failure, connection refused, TLS handshake failure (no request byte was sent) | `Failed` with `Unreachable` or `Tls` | Yes |
| 429 | `Failed` with `RateLimited` | No: a proxy or receiver may already have acted on it. Telegram's `retry_after` is not read: the send is final, and its event is not re-sent later. The hourly cap keeps Cleanarr's own traffic far below every documented limit, but Telegram's limits are per bot, so other senders sharing the bot can still cause one (section 16) |
| Other 4xx | `Failed` with `Rejected` and the status code | No. For Telegram this covers a wrong token (401, **assumed**), a bot that cannot post to the chat (403, **assumed**) and a bad or migrated chat ID (400, **assumed**; `migrate_to_chat_id` is not followed, because the configuration is pinned). Each is fixed by changing configuration and restarting |
| 5xx, 503 included | `Failed` with `ServerError` and the status code | No |
| 3xx | `Failed` with `Redirected` | No |
| Timeout after the request was sent | `Failed` with `Unknown` | No: the receiver may have it |
| Configuration refused at send time | `Failed` with `InvalidConfiguration` | No |
| Process ends during the send (crash, or a shutdown that outlasts the host's timeout) | Stays `Pending`; `Failed` with `Unknown` at the next start | No |

- A retry is a new attempt of the same send, at most 3 attempts in all, at least 1 minute apart and never past
  `MaxEventAge`. The send records the attempt count and the next due time. The clients classify a failure as
  `Unreachable` or `Tls` only when the exception shows the connection or handshake failed (`HttpRequestError`
  `NameResolutionError` or `ConnectionError` before the request was written, or an `AuthenticationException`); anything
  they cannot place is `Unknown`.
- A `Pending` send found at startup was in flight when the process stopped. It becomes `Failed` with `Unknown` and is
  not retried. While the process runs, each tick does the same for a `Pending` send older than 5 minutes, well past
  the 20-second timeout cap: its result write failed. `Unknown` never retries, so neither path can send it again.
- Every write after the send uses `CancellationToken.None`, as `DeletionAuditor` does, so a result is recorded during
  an orderly shutdown. `Notifications:Timeout` is capped at 20 seconds, below the host's default 30-second shutdown
  timeout, so a send started before shutdown normally finishes and is recorded.
- A failure is logged at Warning with the channel kind, event kind, category and status code only.
- A write to `NotificationSends` or `NotificationEvents` that fails (for example a busy database past the 30-second command timeout) is
  logged and abandons the tick. The next tick tries again; the unique key keeps it from sending twice.

### 6.5 SQLite contention

The dispatcher's writes are single-row statements on its own tables, a few per tick. The `ActiveRunId` check in step 1
is a snapshot: a run can start while a tick is sending or recording its result, and manual deletes never set it. So
it lowers the chance of overlap; it does not prevent it, and nothing coordinates the two further. What bounds the
effect is the size of the writes: each holds SQLite's write lock for one short statement, while Microsoft.Data.Sqlite
retries a locked database for 30 seconds (section 4.1). An audit write that meets a notification write waits for that
statement, not for a send. **Residual risk, accepted:** if the database is already slow enough that one short write
holds the lock for most of 30 seconds, an audit write could time out; that database would fail audit writes without
notifications too. Long reads (the delivery history page) use `AsNoTracking` and a row limit.

## 7. Payload and privacy

### 7.1 The allowlist

`NotificationMessage` is the only input to a channel formatter. It is a closed record:

| Field | Type | Notes |
|---|---|---|
| `SendId` | GUID | The `NotificationSends` ID; sent so a receiver can drop a duplicate |
| `Kind` | enum | Section 5.1, including `Test`; for a digest, `Digest` |
| `SentUtc` | `DateTimeOffset` | |
| `Runs` | list of `RunSummary`, optional | One per run the message carries (section 5.4 aggregates movies and TV) |
| `Control` | `ControlSummary`, optional | `Paused` (bool) and `ChangedUtc` |
| `Unresolved` | list of `UnresolvedSummary`, optional | One per library: counts by outcome (Pending, Incomplete, Failed after sending) and the oldest attempt's age |
| `Digest` | list of `DigestLine`, optional | Event kind and count, and the earliest event time |
| `Link` | absolute URI, optional | Built from `Notifications:LinkBaseUrl` and a fixed route (section 7.3) |

`RunSummary` is itself closed:

| Field | Type | Notes |
|---|---|---|
| `Kind` | enum | The run's own kind (section 5.1) |
| `Library` | enum | `Movies` or `Television` |
| `Mode` | enum | `DryRun` or `Execute` |
| `RunId` | GUID | |
| `Status` | enum | `AutomationRunStatus` |
| `StopReason` | enum, optional | With fixed text from `NotificationText` |
| `Latched` | bool | |
| `Counts` | record of ints | One count per `AutomationItemOutcome` (deleted, would delete, refused, would refuse, identity changed, would be identity changed, failed, busy, excluded by anti-churn, not attempted) and items planned |
| `ExpectedBytes`, `StartFreeBytes`, `EndFreeBytes`, `TargetFreeBytes` | long, optional | `EndFreeBytes` is labeled projected for a dry run |
| `Link` | absolute URI, optional | The run page |
| `Titles` | list of strings, optional | Only with the opt-in (section 7.2) |

The human-readable text (the Telegram message, and the `text` field of the webhook body) is composed only from these
fields and fixed strings, by one shared formatter (section 7.4).

**Never included**, and enforced by tests (section 13): file or folder paths, volume labels, requester names, Seerr user
IDs, Seerr request data, TMDb, TVDb, IMDb or manager IDs, refusal reasons, `SkipDetail`, finding codes or text,
protection rule names, exception messages or types, configuration values, user names, host names other than the
configured link base, and watch activity of any kind.

Refusal reasons are excluded because the revalidators' reasons can name a protected person, company or tag. External
IDs are excluded because each one identifies a title as surely as the title does.

### 7.2 Titles (opt-in)

- Off by default. With the opt-in, `RunDeleted` and `DryRunResults` add the titles of the run's `Deleted` or
  `WouldDelete` items, at most 10 (then "and N more"), cut to 100 characters each. No other event carries titles.
  `AttemptsNeedReview` never does: the admin opens `/deletions` anyway.
- The opt-in needs both `Notifications:AllowTitles = true` in configuration and the UI toggle (O3). The configuration
  switch is read once at startup and pinned, like `Automation:AllowExecution`. Without it the toggle is shown disabled
  with the key to set.
- The settings tab states the risk next to the toggle: "Titles reveal what is in your library and what you delete. They
  are sent to every enabled channel, and from there to whatever service it forwards to. Telegram messages always leave
  your network and are kept on Telegram's servers, and anyone who can read the chat can read them."
- The titles come from `AutomationRunItemRecord.Title`, already stored. Nothing new is persisted.

### 7.3 The link

- `Notifications:LinkBaseUrl` (optional) is the address the admin types to reach Cleanarr, for example
  `https://cleanarr.home.example/`. It must be an absolute HTTP or HTTPS URL with no query, fragment or user info, and
  its host must match the validated `AllowedHosts`, using the host filter's own matching (which accepts subdomain
  wildcards such as `*.home.example`), so a link can never point anywhere Cleanarr would not answer.
- Links are that base plus a fixed relative route: `automation/runs/{id}`, `automation` or `deletions`. They are never
  derived from a request's `Host` header (the dispatcher has no request) or from `X-Forwarded-*`.
- With no base set, messages carry no link, and the text names the page ("Open Automation in Cleanarr").
- Every linked page still requires the admin session. A link reveals the run ID, nothing else.
- Telegram messages turn link previews off (`link_preview_options.is_disabled`, section 9), so Telegram's servers
  never try to fetch the link.

### 7.4 Message text

- **Plain text.** The Telegram message is sent with no `parse_mode` and no `entities`, so nothing is parsed as
  formatting and no character needs escaping: a title with `<`, `&`, `*` or `_` arrives as typed. That text with no
  `parse_mode` is not parsed is **assumed** (section 3.1); PR 1 confirms it with a recorded request whose text holds
  every HTML and MarkdownV2 special character. Plain text also means a cut can never split a tag or an escape sequence.
- **Layout.** A first line that names the event (for a latched run, "Latched: acknowledge on `/automation`"), then one
  line per run, counts and byte figures in fixed wording, the optional titles, and the link (or the page name) last.
- **Length.** The limit is 4,096 characters after entity parsing; its unit is **assumed** to be UTF-16 code units
  (section 3.1). The formatter caps the whole text at 3,500 UTF-16 code units, well under the limit whatever the unit
  turns out to be for the characters Cleanarr writes. Titles are already capped (section 7.2), and a message that would
  still be longer drops whole lines from the end of the run and title lines and adds "and N more lines", keeping the
  first line and the link. A cut never splits a surrogate pair. The same text goes in the webhook body's `text` field.

## 8. Configuration and secrets

### 8.1 Keys

| Key | Required when the channel is configured | Secret | Notes |
|---|---|---|---|
| `Notifications:Telegram:BotToken` | Yes | Yes | The bot's token. It is put in the URL path of every request, so section 8.3 applies in full |
| `Notifications:Telegram:ChatId` | Yes | Not a credential, handled as one | The numeric chat ID (section 8.2). It cannot post on its own, but it identifies the owner's chat, so it is never logged, persisted or shown, and the Compose template leaves it empty |
| `Notifications:Webhook:Url` | Yes | Yes | Absolute HTTP or HTTPS. May carry a token in its path or query, so the whole URL is treated as secret |
| `Notifications:Webhook:AuthorizationHeader` | No | Yes | Sent verbatim as `Authorization`; no line breaks |
| `Notifications:Timeout` | No | No | Default 10 seconds, 1 to 20 seconds (section 6.4) |
| `Notifications:LinkBaseUrl` | No | No | Section 7.3 |
| `Notifications:AllowTitles` | No | No | `true` or `false`; anything else stops startup |

There is no Telegram base URL key: the host is fixed at `https://api.telegram.org/` in code (section 3.4), so the
token only ever travels over HTTPS to that host, and the telemetry filter can match a constant (section 12). A local
Bot API server would need its own key and rules, and is out of scope (section 2.3).

They enter through the same providers as every other key: environment variables (`Notifications__Telegram__BotToken`),
user secrets for `src/Cleanarr` during development, and in the Compose sample `cleanarr.env`. They never go in
`appsettings.json` or `appsettings.Development.json` in the repository, and the settings UI cannot set them.

### 8.2 Startup validation

`CleanarrNotificationConfiguration.Validate(configuration)` in `src/Cleanarr/Services` throws before `Build()`, like
`CleanarrAuthConfiguration.Validate` and the storage configuration, so the message can name the configuration key
(`Notifications:Telegram:ChatId`). `AddCleanarrNotifications` then registers the validated, pinned options, the way
`AddCleanarrSeerr` registers only when Seerr is configured. (Seerr's own checks are `ValidateOnStart`, which runs after
`Build()` and names the option, not the key; this design does not copy that.)

- A channel is configured when any of its keys is set to a non-blank value, as `AddCleanarrSeerr` decides for Seerr. An
  empty `Notifications__Telegram__BotToken=` line in `cleanarr.env` therefore configures nothing. Once a channel is
  configured, every required key of that channel must be non-blank and valid, or startup fails. No channel configured
  registers no dispatcher and no client.
- `Notifications:Timeout`, `Notifications:LinkBaseUrl` and `Notifications:AllowTitles` are validated whenever they are
  set, with or without a channel, so a mistake is caught before a channel is added.
- Each failure message names the key and the rule ("`Notifications:Telegram:ChatId` must be a non-zero whole number"),
  never the value. A test sets distinctive values and asserts none appears in the exception.
- **Bot token:** 1 to 256 characters (**assumed** bound), each a letter, digit, `:`, `_` or `-`. This is the hard rule,
  and it exists so the value can never change the request path: no `/`, `?`, `#`, `%`, `.`, space or line break can
  reach it. The documented shape (digits, a colon, then the secret) is only an example in the docs (section 3.1), so
  Cleanarr does not require it. A Shoutrrr `telegram://` URL, or a full `api.telegram.org` URL, fails the character rule
  and is refused with a message saying to set the token alone.
- **Chat ID:** an optional leading `-` and 1 to 19 ASCII digits, parsed with the invariant culture as a signed 64-bit
  integer, not zero, with no spaces, `+` sign or other characters. The docs make a signed 64-bit integer safe for any
  chat ID (section 3.1). Group and supergroup IDs are **assumed** negative, which this accepts. A channel username
  (`@name`) is refused in v1 with a message saying to use the numeric ID; the owner's existing setup uses a numeric
  chat. The value is sent as a JSON number.
- **URL rules:** `LinkBaseUrl` is an absolute HTTP or HTTPS URL with no user info, query or fragment, normalized with a
  trailing slash (section 7.3). `Webhook:Url` is absolute HTTP or HTTPS with no user info and no fragment; it may have
  a path, and a query only because some receivers take their token there. Its path and query are never logged or shown
  (section 8.3).
- Header values reject line breaks, as every client does.
- **Plain `http` (O8, answered 2026-12-06):** allowed for the webhook, because a LAN receiver often has no TLS. Telegram
  is HTTPS only by construction, so this never applies to the bot token. A webhook URL that uses `http` always logs a
  startup warning naming the key, because the whole URL is secret and so is any `AuthorizationHeader` sent with it, and
  the settings tab shows the same warning. The README says that a webhook URL and header sent over plain HTTP are
  readable on the network.
- The validated values are pinned into a singleton at startup: a configuration reload cannot change where
  notifications go. A change needs a restart.

### 8.3 Secrets are never logged, persisted, shown or put in exception text

The bot token is in the URL path of every Telegram request, so every surface that can carry a request URI is covered,
not only the obvious ones.

- **Logs:** HTTP client loggers removed (`RemoveAllLoggers`), as for Tautulli, whose key is in the query string. Log
  lines carry the channel kind, event kind, category and status only. No code logs, formats or stores an
  `HttpRequestMessage`, an `HttpResponseMessage`, `response.RequestMessage` or a request URI: their `ToString` prints
  the URI.
- **Building the request:** the client's `BaseAddress` is the fixed `https://api.telegram.org/`, with no token. Each
  send builds its relative URI (`bot{token}/sendMessage`) from the pinned options, uses it for that one request, and
  keeps it nowhere else. The options and pinned configuration types are sealed classes, not records, whose `ToString`
  prints no value, so a debugger display, a log template or an exception that formats them cannot show the token, chat
  ID or webhook URL.
- **Response bodies:** never logged, stored or shown. Telegram's `description` and `parameters` are not read
  (section 9).
- **Persistence:** the entities hold the channel kind, never an address, token, chat ID or header. `EntitySafetyTests`
  gains the new entities; their names avoid the forbidden fragments.
- **UI:** the settings tab shows each channel as "Configured" or "Not configured" and nothing else from its
  configuration: never the token, chat ID, webhook URL or any part of it.
- **Exceptions:** each client catches transport and HTTP exceptions and throws its own with fixed text and the
  category. The .NET connect failure message includes the host and port
  ([`ConnectHelper.cs`](https://github.com/dotnet/runtime/blob/6d574553e558082e62acb45eec182efb57f44762/src/libraries/System.Net.Http/src/System/Net/Http/SocketsHttpHandler/ConnectHelper.cs)),
  which for Telegram is only `api.telegram.org`; the client never copies an inner exception's message or its
  `ToString`, and logs only its type name. The final-request check (section 9) names no address. Startup validation
  messages name keys only (section 8.2).
- **Telemetry:** section 12. No HTTP client span is created for the Telegram host or the webhook host, and no metric
  carries a URL.
- **On the network:** Telegram requests are HTTPS only, so an HTTP proxy (for example one set through `HTTPS_PROXY`)
  sees a `CONNECT` to `api.telegram.org` and never the path; DNS sees the host only. Telegram itself necessarily sees
  the token.
- **Delivery history:** stores status codes and categories only, never response bodies.

### 8.4 The Compose sample

The template gets a commented "Notifications (optional)" block with every key in section 8.1. Every secret key (the
token, the chat ID, the webhook URL and header) is left empty, and an example such as
`https://receiver.home.example/hook` appears only in a comment beside the webhook URL. The Compose invariants
hold: configuration enters only through `cleanarr.env` and the `environment:` block, nothing is baked into the image,
and the template has no real values. `ComposeSampleTests` changes:

- `CleanarrEnvTemplate_ListsOnlyKeysTheApplicationReads` learns the notification keys. Its `OptionKeys<T>(section)`
  helper reads only top-level properties, so each channel's options class is added with its own section
  (`Notifications:Telegram`, `Notifications:Webhook`), and the top-level keys come from the shared options class or
  `DirectlyReadKeys`.
- `CleanarrEnvTemplate_HasNoValuesForSecrets` adds `Notifications:Telegram:BotToken`, `Notifications:Telegram:ChatId`,
  `Notifications:Webhook:Url` and `Notifications:Webhook:AuthorizationHeader`.
- `atom TestDockerImage` must pass. The image needs no new network access: a notification is an ordinary outbound
  request from the container.

## 9. HTTP rules

A new project, `src/Cleanarr.Notifications`, holds the two clients, independent of the web application and of every
other integration, like the existing clients. Each is a typed `HttpClient` registered with:

- `UseSocketsHttpHandler(handler => handler.AllowAutoRedirect = false)`, and a 3xx answer is `Redirected`, never success.
  A followed redirect would send the webhook's header to the address it names, and `SocketsHttpHandler` only clears
  `Authorization` on a redirect ([AllowAutoRedirect](https://learn.microsoft.com/dotnet/api/system.net.http.socketshttphandler.allowautoredirect)).
  `RedirectTests` adds both.
- A final-request check, as AGENTS.md requires of every write: if the response's request has another method or
  address than the one sent (a handler that follows redirects was wired in), the send is `Redirected`. No message or
  log names the address or the `Location` header.
- `RemoveAllLoggers()`.
- `HttpClient.Timeout` from `Notifications:Timeout`. Each send is classified by the HTTP status alone; the response body
  is never read, parsed, logged or stored, and the response is disposed. This holds for Telegram too: a successful
  `sendMessage` echoes the sent message, which can be several kilobytes, and a failure's `description` is free text, so
  Cleanarr reads neither. That a Telegram failure always comes with a non-2xx status matching its `error_code` is
  **assumed** (section 3.1); PR 1 confirms it against recorded answers, and if it does not hold, the client reads the
  `ok` field only, from a body capped at 64 KiB.
- The Telegram request path is relative to the fixed base, with no leading slash. The webhook posts to its configured
  URL exactly as given, path and query included, with nothing appended, so a reverse-proxy prefix in it is kept.
- Exactly one request per send. No Polly or standard resilience handler: retries are the dispatcher's, under section
  6.4's rules.
- `HttpClient.SendAsync` takes one token for the whole operation and has no point after the request is written at
  which it could be swapped, so the stopping token is never passed to it. The dispatcher checks the stopping token
  immediately before the send, and once shutdown has begun it starts no send. The send itself uses
  `CancellationToken.None`, bounded by the client timeout, which is shorter than the host's shutdown timeout (section
  6.4), and the result write after it is uncancelled too. Only a process that ends without an orderly shutdown leaves a
  row `Pending`.

Formats:

- **Telegram:** `POST bot{token}/sendMessage` to `https://api.telegram.org/` with `Content-Type: application/json` and
  the body `chat_id` (a JSON number), `text` (section 7.4), `link_preview_options: {"is_disabled": true}` and
  `disable_notification`. Messages are silent (`disable_notification: true`) for `DryRunResults`, `Test`, and a digest
  whose every event is `DryRunResults`; every other message notifies, and so does any message that carries a latched
  run. No `parse_mode`, `entities`,
  `reply_markup`, `protect_content` or `message_thread_id` is sent. The token is in the path only, never in the body or
  a query string.
- **Webhook:** `POST` with `Content-Type: application/json` and the serialized `NotificationMessage` under a
  versioned schema name, `"schema": "cleanarr.notification.v1"`, plus `eventType` (the kind) to match the Radarr
  convention, `latched` (true when any run it carries is latched) and `text` (section 7.4).

## 10. Data model

One migration, `AddNotifications`:

- **`NotificationSettings`** (insert-only, like the automation policies): `Version`, `CreatedUtc`, one bool per event
  toggle, one bool per channel kind (`TelegramEnabled`, `WebhookEnabled`) and `IncludeTitles`. A missing
  row reads as the default: every configured channel enabled, the defaults in section 5.1, no titles.
- **`NotificationChannels`**: `Channel` (enum, key) and `FirstEnabledUtc`, written once: the start time of the first
  process in which the channel was configured and enabled, captured before any hosted service starts. It is the start of the backlog limit (section 5.4).
- **`NotificationSends`**: one row per HTTP request Cleanarr makes (a message, a digest or a test): `Id`, `Channel`,
  `Kind`, `CreatedUtc`, `LastAttemptUtc`, `NextAttemptUtc` (nullable), `Attempts`, `Status` (`Pending`, `Sent`,
  `Failed`), `FailureCategory` (enum, nullable: `Unreachable`, `Tls`, `RateLimited`, `Rejected`, `ServerError`,
  `Redirected`, `Unknown`, `InvalidConfiguration`), `HttpStatus` (int, nullable), `SettingsVersion`. The hourly cap
  counts these rows.
- **`NotificationEvents`**: one row per (channel, event key), the deduplication record: `Channel`, `EventKey` (unique
  with `Channel`), `EventKind`, `RunId` (nullable), `CreatedUtc`, `Status` (`Carried`, `Held`, `Expired`), `SendId`
  (nullable, the send that carried it).
- No message text, address, title or response is stored in either.
- Retention (O7), at the start of a tick, at most 500 rows at a time:
  - sends older than 90 days are deleted, with the `run:`, `control:` and `test:` rows they carried; an `unresolved:`
    row kept past its send (below) has its `SendId` cleared;
  - a `run:` or `control:` event row is deleted with the send that carried it, so the history's event counts and run
    links (section 11.1) and the `/automation` failed-delivery line (section 11.3) keep their association for as long
    as the send is shown. A `Held` row is never deleted, because it still waits for a digest. An `Expired` row, which
    has no send, is deleted once it is older than 90 days. Every one of these ages is past `LookbackLimit` plus a
    day, so detection can never find the source of a deleted row again (section 5.4);
  - an `unresolved:` event row is deleted only once its attempt is no longer unresolved and the row is older than 90
    days, so an attempt that stays unresolved is never announced twice;
  - `test:` rows go with their send.

## 11. UI

### 11.1 `/settings/notifications`

A new settings tab: a literal `@page "/settings/notifications"` on `SettingsPage.razor`, a `SettingsRoutes.Notifications`
constant, and a `NotificationSettingsPanel` in `Components/Settings` inside `UnsavedChangesGuard`, like the other panels.
It is covered by the fallback authorization policy and `RoutableComponents_RequireAuthorization_ExceptLoginAndError`, and
adds no endpoint, so the anonymous allowlist is unchanged.

The tab shows:

- **Channels:** Telegram and the webhook, each "Configured" or "Not configured" and nothing more from its
  configuration (section 8.3), the plain HTTP warning for a webhook that uses `http`, an enable switch, and a **Send
  test** button. Unconfigured channels list the keys to set and link to the README.
- **Events:** a switch per event kind (section 5.1), with the dry-run variants indented. The latched variants are
  shown on and fixed, with the reason.
- **Titles:** the switch and the risk text (section 7.2), disabled unless `Notifications:AllowTitles` is true.
- **Delivery history:** the latest 50 sends: time, channel, kind, the number of events carried, status, category,
  HTTP status and attempts, with a link to the run where there is one, and any held or expired events. The history refreshes when the tab is opened and after a test
  send.

Saving creates a new `NotificationSettings` version. With no channel configured, the tab is read only.

### 11.2 Test send

- Sends a fixed message ("Cleanarr test notification") with no run data, through one channel, as event key
  `test:{guid}` in its own send, and shows the result category in a snackbar.
- At most one test per channel every 30 seconds; the button is disabled meanwhile. Tests count toward the hourly limit,
  through the same `NotificationSends` count the dispatcher uses. Like the dispatcher (N9), the button refuses while an
  automation run is active, with "Try again when the automation run has finished."
- It runs in the Blazor event handler under the admin session, never sends anything from the settings form, and goes
  through the same client and send record as a real event.

### 11.3 Other pages

- `/automation` shows a small line under the library cards when the last delivery for a run failed: "The notification
  for this run could not be sent (category)." It reads only `NotificationSends` and `NotificationEvents`, and it is informational.
  A digest that carried a run (section 5.4) is that run's delivery, so a failed digest shows the line like a failed run
  message does, and a sent one clears it (O12). A digest that carried no run is not considered.
- No banner. A failed notification is not something that blocks anything.

## 12. Logging and telemetry

- Log lines: dispatcher tick summaries at Debug, failures at Warning, with channel kind, event kind, category, status
  code, run ID and exception type names only. Never a request, response, URI, token, chat ID or response body
  (section 8.3).
- Metrics in `CleanarrTelemetry`: `cleanarr.notifications.sent`, `.failed` and `.suppressed` (expired, digested,
  disabled), tagged with `channel`, `kind` and `category`. The metrics pipeline registers no HTTP client
  instrumentation today; PR 1 keeps it that way, so no metric carries a URL.
- Traces: `AddHttpClientInstrumentation`'s filter (`FilterHttpRequestMessage`, which today excludes only the Tautulli
  host) also excludes every request to the fixed host `api.telegram.org` and to the configured webhook host, so no
  span is created for a notification request at all. For Telegram this matters most: the span's `url.full` and
  `url.path` would hold the token. `PrivacyActivityProcessor` already clears those tags on any span that does exist,
  as a second layer, and `RecordException` stays off, so no exception event carries a message. The dispatcher's own
  activity, `cleanarr.notifications.tick`, carries counts only.
- `PrivacyActivityProcessor` is unchanged; `TelemetryPrivacyTests` adds cases proving that no Telegram or webhook
  request produces a span, and that no tag on any recorded span carries a configured value.

## 13. Tests

All tests use simulated HTTP or E2E host fakes, never the real Telegram API or a live webhook receiver. Secret tests use
distinctive values that cannot appear by chance, for example a token `987654321:CLEANARR-TEST-TOKEN_zz9q`, a chat ID
`-1009876543210123` and a webhook URL with a distinctive path and query, and assert each is absent.

### 13.1 `Cleanarr.Integrations.Tests`

- Each client: request method, path, headers and JSON body against a recorded shape; the webhook URL used exactly
  as configured, path and query included; a 2xx, 4xx, 5xx (503 as `ServerError`), 429, timeout, DNS, connection and TLS failure each mapped to its
  category, with only the failures before the request was written marked retryable; one request per send, never a
  retry inside the client.
- Telegram: the request goes to `https://api.telegram.org/bot{token}/sendMessage` with the token in the path only (not
  the body, a query or a header); `chat_id` is a JSON number; `text` is the formatter's output with no `parse_mode`
  or `entities`; link previews are off; `disable_notification` follows section 9. A 429 with a `retry_after` body is
  `RateLimited`, final, and is never retried by the client or the dispatcher; 400, 401 and 403 answers, one with a
  `migrate_to_chat_id` body, are `Rejected` and send nothing more. A `description` in an error body never appears in
  an exception, log line or category.
- Message text (section 7.4): a title holding every HTML and MarkdownV2 special character is sent unchanged; a message
  over the cap drops whole lines, keeps the first line and the link, and never splits a surrogate pair.
- `RedirectTests` adds both clients through their real registration.
- No exception message, exception `ToString`, log line (through a capturing logger provider, with HTTP client logging
  at its most verbose) or category contains the token, chat ID, webhook URL, its path or query, or the authorization
  header. The options types' `ToString` prints none of them.
- Options validation: each rule in section 8.2, with messages that name the key and not the value. Token values with
  `/`, `?`, `#`, `%`, `.`, a space or a line break are refused, and so are a Shoutrrr `telegram://` URL and a full
  `api.telegram.org` URL. Chat IDs `0`, `+5`, ` 5`, `5.0`, `1e3`, a number past 64 bits and `@channel` are refused;
  `123456789` and `-1001234567890` are accepted.

### 13.2 `Cleanarr.Application.Tests`

- Event detection: each row of sections 5.1 and 5.2; manual dry runs and skipped runs never notify; one message per
  run; the dry-run variants follow their toggles.
- `NotificationStopReasonClasses` covers every `AutomationStopReason` value.
- Unresolved attempts: notify only on the second consecutive sighting; a live Pending entry never notifies; a reviewed
  entry sends nothing; reads go only through `IDeletionReviewService`, and `GetHintsAsync` is never called.
- Deduplication: a second tick, a restart and two overlapping detections send each (channel, key) once. Two
  overlapping claims of one retry, or of one set of held events, send it once; a digest whose claim changes no row
  sends nothing; a send whose result write fails stays `Pending`, is never retried, and becomes `Failed` with
  `Unknown` on a later tick.
- Backlog, digest and rate limits: an aggregate of many keys counts as one send; held events drain on a later tick
  with no new event; a latched held event goes first; `Expired` rows.
- `FirstEnabledUtc`: a run interrupted by the sweep of the start that first configures a channel is announced.
- Retention: after the cleanup, a tick finds no run or control event to announce again, and an attempt still
  unresolved after 90 days is not announced again. An event row stays while its send stays, and a `Held` row is
  never removed.
- Shutdown: once the stopping token is cancelled, no new send starts, and a send already started finishes and records
  its result.
- Retry rules: only `Unreachable` and `Tls` retry, at most 3 attempts; 429, 5xx and `Unknown` never retry; a `Pending` row at
  startup becomes `Failed` with `Unknown`.
- Kill switch: a row that repeats the previous state sends nothing; a pause and then a resume send two messages.
- One message per run: an interrupted execute run with deleted items sends one `RunInterrupted` message; latched
  variants are sent with their toggle off, and are never silent on Telegram.
- No tick work while `ActiveRunId` is set.
- Payload allowlist: a reflection test that `NotificationMessage` has exactly the fields in section 7.1; for every event
  kind, the composed text of each channel contains no configured title unless both opt-ins are on, and never a path,
  refusal reason, skip detail, finding code, external ID or exception text taken from seeded data with distinctive
  values.
- Delivery records: after sends that succeed, fail with each category and carry a Telegram error body, no
  `NotificationSends` or `NotificationEvents` row holds the token, chat ID, webhook URL or any response text.
- Independence: `AutomationRunner`, `DeletionAuditor`, the three management services (`RadarrMovieManagementService`,
  `SonarrSeriesManagementService`, `SonarrSeasonManagementService`) and both revalidators have no
  dependency on any type in `Cleanarr.Application.Notifications` or `Cleanarr.Notifications` (a reflection test over
  constructor parameters and fields), and a notification client that throws on every send changes no run, item, audit
  row or stop reason in the existing runner tests.

### 13.3 `Cleanarr.Persistence.Tests`

- The migration, the unique index on (channel, event key), insert-only settings, the retention rules.
- `EntitySafetyTests` includes the four entities.

### 13.4 `Cleanarr.E2EHost.Tests`

- Startup fails for each invalid configuration with the key named and the value absent.
- `ComposeSampleTests` changes in section 8.4.
- `TelemetryPrivacyTests` and the anonymous-allowlist tests pass unchanged except for the added cases.

### 13.5 `Cleanarr.E2E.Tests`

- The E2E host gets a recording notification sink (an in-process fake channel, non-required, unconfigured by default,
  per X8) and an `Automation` scenario variant with it configured.
- The settings tab renders configured and unconfigured channels, saves toggles, sends a test, and shows the history.
  With a distinctive Telegram token and chat ID configured in the host, the tab's HTML and the delivery history contain
  neither.
- A dry run completed in the scenario with `DryRunResults` on appears in the sink and the history; with it off, nothing
  is sent.

## 14. PR breakdown

### PR 1: `Cleanarr.Notifications` Telegram and webhook clients and configuration

- The Telegram and webhook typed clients, the shared message formatter (section 7.4), their options, validation and
  registration (section 8.2), no dispatcher and no UI.
- Integration tests, `RedirectTests`, startup validation tests, the telemetry filter for the Telegram and webhook hosts
  and its test, and the distinctive-value secret tests of section 13.1.
- Confirms each Telegram fact marked **assumed** in section 3.1 that the client relies on (status codes for errors and
  flood control, plain text without `parse_mode`, the length unit) against recorded answers, and records the result in
  this design.
- No README or AGENTS.md change yet: a configured channel sends nothing until PR 2, and the docs land with PR 3.
- Can land at any time. Done when the clients pass their tests and a configured channel only validates and registers.

**As built (PR 1).** Where the code differs from the text above, this is what shipped:

- **The Telegram facts marked assumed are not confirmed against a live bot.** No bot and no recorded answers were
  available, so PR 1 ships section 9's fallback (owner decision O11, section 17) instead of relying on them: a 2xx answer counts as `Sent` only when
  its body (read up to 64 KiB, with nothing but the top-level `ok` parsed, logged or kept) has `"ok": true`; any
  other 2xx is `Failed` with `Unknown` and is never retried. Non-2xx answers are classified by status as section 6.4
  says, so the 429 and 4xx facts only decide which final category a failure gets. Plain text without `parse_mode`
  and the unit of the 4,096 limit stay assumed; the 3,500-unit cap covers either unit.
- **The clients return a result instead of throwing** (section 8.3 said "throws its own"). `SendAsync` returns a
  `NotificationSendResult` carrying the category, the HTTP status and the exception's type name only. No exception,
  inner exception or message leaves the client, which is stricter than a fixed-text exception.
- **`SendAsync` takes no cancellation token**, so the rule in section 9 (the send is bounded by the client timeout,
  never cancelled midway) holds by construction. The dispatcher checks the stopping token before calling.
- **The message model and formatter live in `Cleanarr.Notifications`**, with `NotificationLibrary` and
  `NotificationRunStatus` mirroring the application's enums by name, because PR 2's dispatcher in the application
  layer references this project and the reverse would be a cycle. The stop reason and mode use the domain enums
  directly.
- **Classification of transport failures:** `HttpRequestError.NameResolutionError` and `ConnectionError` are
  `Unreachable`, `SecureConnectionError` or an inner `AuthenticationException` is `Tls`; everything else, a timeout
  included, is `Unknown`. Tests on real loopback sockets confirm that a closed port is `ConnectionError` and that a
  connection closed after the request was read is not.
- **Bounds:** the webhook's structured `runs[].titles` carry the same bounded titles as the text (at most 10, each
  cut to 100 UTF-16 code units). A link that cannot fit under the 3,500 cap with the first line is never cut, which
  would point it somewhere else; the page name replaces it.
- **Telemetry:** the HTTP client trace filter excludes the Tautulli host, the fixed `api.telegram.org` and the
  configured webhook host; a test through the real OpenTelemetry pipeline confirms no span is recorded for either
  notification host while an ordinary request still is.

### PR 2: Events, dispatcher and persistence

- `NotificationSettings`, `NotificationChannels`, `NotificationSends`, `NotificationEvents` and the migration; the new store reads
  `GetFinishedSinceAsync` and `GetEventsSinceAsync` (section 6.1); event detection, classification, payload
  building, the dispatcher, deduplication, backlog, digest, retries, retention, metrics.
- Application, persistence and independence tests.
- After 08 PR 4 (shipped), so the execute events are tested against real execute runs. Done when every section 13.2
  test passes and the runner tests are unchanged.

**As built (PR 2).** Where the code differs from the text above, or the text left a choice open, this is what shipped:

- **Time filters run in memory.** `AutomationRuns.CompletedUtc` and `AutomationControlEvents.ChangedUtc` are stored as
  text, which SQLite cannot compare as a time, and this PR does not convert populated columns. `GetFinishedSinceAsync`
  filters the status in SQL (no Running or Skipped row leaves the database) and the completion time in memory, then
  counts items only for the runs that remain. `GetEventsSinceAsync` reads newest first, a page of 100 at a time, until it
  reaches the event before the window, which it keeps only as the predecessor of the oldest event returned. Every
  timestamp in the four new tables uses the UTC-ticks conversion. (The storage follow-up below also bounds the
  completion time in `GetFinishedSinceAsync`'s SQL.)
- **A retry rebuilds its message** from the event rows its send carried, because no message text is stored: runs are
  read again from the run store, kill-switch events by sequence, and unresolved attempts from the current set. An
  attempt reviewed in between drops out; a send left with nothing to describe is closed with its first failure category
  and no next attempt. A retry adds no send row, so the hourly count adds the retries of every send last tried within
  the hour to the sends created in it, and each retry sent takes a place in the tick's room: the hour never carries
  more than 12 requests. A send created more than 24 hours ago is never retried, however long the process was down. An
  unresolved-attempt retry waits for a tick that could read the unresolved set.
- **No request starts once shutdown has begun.** A send prepared when shutdown begins is recorded `Failed` with
  `Unknown` before any byte left Cleanarr, with a next attempt inside the usual limits; a request already started
  finishes and its result is written.
- **Retention keeps an old unresolved event row while a kept send still carries it**; once that send goes, the row is
  detached and may go on a later tick.
- **A held latched run is named in the digest's `Runs`** (an allowlist field) as well as in its kind line, so the digest
  opens with the latched line and is never silent. A digest line's earliest time is when its first event was held,
  because an event row records when it was written, not when the event happened.
- **A new-event send whose keys all fail the unique insert** (another tick or process took them) is marked `Failed` with
  `Unknown` and sends nothing, as an empty digest claim does.
- **Disabled events get no row**, as the status set has no value for them, so they are seen again each tick inside the
  lookback. Each is counted in `.suppressed` once per process. So turning a toggle on announces the matching events of
  the last 24 hours (older ones are recorded `Expired`), within the channel's backlog window.
- **Retention runs after the detection reads**, not before them, because its unresolved rule needs the current set.
  When that set cannot be read, run and kill-switch events are still sent, the unresolved rule is skipped, and the
  sightings are kept. "Two consecutive ticks" counts only ticks that read the set: a tick skipped for an active run
  neither confirms nor resets a sighting.
- **`RunDeleted` matches `Completed`, `Stopped` or `Failed`** as the table says; an interrupted run's deleted count rides
  in its `RunInterrupted` message.
- **Metrics** are tagged `channel`, `kind` and `category`: the failure category for `.failed`, `none` for `.sent`, and
  `expired`, `held` or `disabled` for `.suppressed`.
- **Registration and timing.** The host's `AddCleanarrNotifications` registers the dispatcher when a channel is
  configured, capturing the process start time then, before the host is built. The first tick runs one interval (60
  seconds) after start. Until PR 3's tab saves a version, the defaults of section 5.1 apply.

### PR 3: Settings tab, test send, history, and docs

- The `/settings/notifications` tab, test send, delivery history, the `/automation` informational line, the E2E sink
  and scenario, the Compose template block and `ComposeSampleTests`, `atom TestDockerImage`.
- README, AGENTS.md, ROADMAP and design updates (section 15). Ships the item.

**As built (PR 3).** Where the code differs from the text above, or the text left a choice open, this is what shipped:

- **One send path.** `NotificationDelivery.SendAndRecordAsync` was taken out of the dispatcher unchanged and is shared
  with the test send: it resolves the channel's client, records a missing client as `InvalidConfiguration` and a
  throwing one as `Unknown`, writes the result with no cancellation, and counts the metrics. Delivery semantics did not
  change.
- **A test send is a send like any other.** `INotificationSettingsService.SendTestAsync` records a Pending `Test` send
  and a `test:` event row before the request, and gets a next attempt by the usual rule, so an `Unreachable` or `Tls`
  failure is retried by the dispatcher's existing `Test` rebuild. It is allowed while the channel's switch is off, so
  the admin can check a channel before turning it on; such a test gets no next attempt, because the dispatcher only
  serves channels that are switched on and the retry would otherwise go out late. It is refused while a run is in progress, within 30 seconds of
  the channel's latest test and at the hourly limit. The cooldown is read from the store, so it holds across tabs and
  circuits. A process-wide `NotificationSendGate` serializes each test send and each dispatcher tick, so two tests
  cannot both pass the wait and a test and a tick cannot both read the same hourly count and send past the limit. A
  test waits up to 15 seconds for a tick that is sending, then reports that notifications are being sent.
- **Saving.** Saving is refused while no channel is configured (the tab is read only then). A save keeps the stored
  value of a switch the tab shows disabled: the switch of an unconfigured channel, and the titles switch while
  `Notifications:AllowTitles` is off.
- **History.** The tab shows the latest 50 sends, newest first, with their run links, and the held and expired events
  separately; a refresh button reloads both, and the page does not poll. A failed send shows "tried again soon" only
  while the dispatcher will retry it: a next attempt and attempts left, created within `MaxEventAge`, and its channel
  configured and switched on in the saved settings. A send on a channel switched off or no longer configured shows no
  retry; switched back on within the window, it is retried and shows one again.
- **The `/automation` line** is one line per configured channel, under the library cards, shown when that channel's
  latest send of a run kind (`RunDeleted`, `RunNeedsAttention`, `RunInterrupted`, `DryRunResults`) failed. Digests were
  not considered at first; see "Digest follow-up" below. A failure with a retry still due adds "It will be tried again.", by the same rule as the history, so
  not while the channel is switched off. A channel no longer configured shows no line. A failed read shows no line.
- **The E2E variant is a host option, not a scenario.** `E2EHostOptions.NotificationSink` on the Automation scenario
  configures the Telegram channel with a synthetic, distinctive token and chat ID and registers the recording sink as
  the Telegram client; the dispatcher's process start is the scenario clock's instant. Tests call
  `NotificationDispatcher.RunTickAsync` instead of waiting for the timer.
- **Docker smoke.** `atom TestDockerImage` adds a fail-closed case: a Telegram chat ID with no token stops startup,
  naming `Notifications:Telegram:BotToken`.

**Storage follow-up (after PR 3).** A later PR tidied the storage and tests without changing delivery:

- **`GetFinishedSinceAsync` bounds the completion time in SQL.** `CompletedUtc` is still text, and populated rows are
  not converted. The run read keeps only rows that SQLite's `strftime('%s')` reads as no earlier than one whole second
  before the window, applying any offset suffix; a value SQLite cannot parse is kept. That bound can only keep a row
  too many, so the exact comparison still runs in memory, and runs completed more than two seconds before the window no
  longer leave the database. SQLite still evaluates the bound on every finished row; no index serves it.
  `GetEventsSinceAsync` is unchanged.
- **`NotificationEvents.RunId` is indexed** (migration `AddNotificationEventRunIdIndex`); no data changes.
- **The dispatcher is also tested over the real SQLite repositories** (`NotificationDispatcherSqliteTests`): a run is
  sent once and neither a later tick nor a restarted dispatcher sends it again, an `Unreachable` send is retried on
  the same row, and a pause and an unresolved attempt are read from their stores.
- **The independence test cannot fail by chance.** `PayloadsAndDeliveryRecords_NeverCarrySeededPrivateValues` masks
  GUIDs before it searches for the seeded IDs, so a random run ID can no longer spell one, and it now checks every
  seeded item's IDs.

**Digest follow-up (O12, after PR 3).** The `/automation` line now also reflects digests, with no change to delivery,
the hourly cap or the schema:

- **What counts as a run's delivery.** `INotificationStore.GetLatestRunSendAsync` returns the channel's newest send that
  is either of a run kind or a `Digest` with at least one carried event row that has a run ID (an `EXISTS` over the
  `SendId` index). Any run counts, latched (08 D17) or not. A digest that carried only pause, resume or
  unresolved-attempt events, or none (a claim that changed no row), is skipped: it neither shows the line nor clears or
  hides an earlier failed run message.
- **Same line, same rules.** A failed digest shows the same text as a failed run message, links the first run it carried
  (by event row order) and, like an aggregated run message, does not say how many runs it carried; the delivery history
  lists them all. "It will be tried again." follows the same rule as before: a digest is retried by the dispatcher's
  existing `Digest` rebuild, so it is promised only while a next attempt is due within `MaxEventAge` and the channel is
  configured and switched on. A sent digest that carried a run clears an earlier failure on that channel, as a sent run
  message does.

## 15. Documentation updates

- **README.md (PR 3):** a "Notifications" section: what notifies and when, the two channels and how to configure each
  (with `cleanarr.env` examples using placeholders: creating a bot, finding the numeric chat ID, and that a Shoutrrr
  URL is not accepted), the title opt-in and its risk, that Telegram messages always leave the network, the plain-HTTP
  warning for the webhook, that delivery is at most once and may miss a message, and that notifications are not a
  liveness monitor (N10). Pages: the new settings tab.
- **AGENTS.md (PR 3):** the routes table gains `/settings/notifications`; the architecture section gains the dispatcher
  rules (N1, N7 to N9), the payload allowlist and the independence test; Configuration and security gains the keys and
  the rule that notification endpoints and secrets come only from configuration; Integration rules gain the two
  clients under the redirect, logging and telemetry rules, and the rule that the Telegram token is in the URL path and
  must never reach a log, exception, trace, record or page; Product context says notifications exist.
- **ROADMAP.md:** the design PR recorded "design under review", and the owner-decisions PR records it as accepted and
  not yet built. PR 3 removes the entry, following "Changing this roadmap".
- **Design 08:** PR 3 changes PR 5's heading from "optional, not planned" to point at this design, and marks O8 as
  settled by it.
- **This design:** PR 3 marks it shipped and lists differences, per the owner decision on design docs.

## 16. Risks

| Risk | Effect | Mitigation |
|---|---|---|
| The Telegram bot token leaks through a log, trace, exception, record or page | Anyone with it can post as the bot, read updates sent to it, and so reach every chat the bot is in, including the other tools that share it on the owner's server | Fixed HTTPS host; token in the path of a per-send relative URI only; `RemoveAllLoggers`; no request, response or URI ever logged or formatted; options types print no value; fixed-text exceptions; no HTTP client span for the host; nothing persisted or shown (section 8.3); tests with a distinctive token on every surface (section 13) |
| A webhook URL or header leaks the same ways | Anyone with it can post to the receiver | The whole webhook URL treated as secret, with the same rules and tests |
| Titles sent to a third party | Library contents and deletions disclosed; on Telegram they always leave the network and stay on Telegram's servers | Off by default; needs configuration and UI; risk text; never in review events |
| The shared bot hits Telegram's per-bot limits | A 429 that Cleanarr's own hourly cap cannot prevent, because other senders use the same bot | 429 is final and recorded (section 6.4); the delivery history and the `/automation` line show the missed message; Cleanarr sends at most 12 messages an hour |
| Telegram changes its error answers, or the facts marked **assumed** in section 3.1 do not hold | A failure looks like success, or the reverse | PR 1 confirms them against recorded answers; a success needs a 2xx status, and anything Cleanarr cannot place is `Unknown` and not retried |
| A group chat is upgraded to a supergroup | Its old chat ID is refused (400, `migrate_to_chat_id`) | `Rejected`, shown in the history; the admin sets the new ID and restarts. The new ID is never followed automatically, because configuration is pinned |
| Dispatcher write contends with an audit write | Audit write delayed by one short statement | Single-row writes, no transaction across a send, ticks skipped while a run is active (best effort), 30-second busy retry; residual risk stated in section 6.5 |
| Notification client hangs | Dispatcher tick stalls | Client timeout; the body is never read; the dispatcher is its own hosted service and blocks nothing else |
| Missed notification (timeout, process stopped mid-send) | Admin not told | At most once by design; the delivery history and the `/automation` line show it; the pages remain the source of truth |
| Duplicate notification | Nuisance | Retries only when no request byte was sent; `SendId` lets a webhook receiver drop one anyway |
| Silence mistaken for health | Admin assumes all is well | N10, README, OTLP metrics for alerting on absence |
| False "needs review" alarm | Admin checks an attempt that was fine | Second sighting required (section 5.3) |
| Alert fatigue | Admin ignores messages | Skips never notify; dry-run results off and silent on Telegram; hourly cap with digest |

## 17. Owner decisions

The owner answered every decision on 2026-12-06. Each took the recommendation except O2. O11 was raised and answered during PR 1, and O12 after PR 3.

| # | Question | Answer (2026-12-06) |
|---|---|---|
| O1 | Event set and defaults (section 5.1)? | As recommended: a run that deleted something, an attention stop or failure, an interrupted run, a kill-switch change and a new unresolved attempt are on by default; dry-run results, dry-run attention and dry-run interrupted are off; skipped runs never notify; latched runs cannot be turned off. |
| O2 | Channels in v1? | **Changed from the recommendation** (webhook, ntfy and Apprise with a saved key): a built-in **Telegram** channel and the **generic JSON webhook**. The owner's server already sends its alerts to one shared Telegram bot through the Bot API, with no relay service, and Cleanarr sends to the same bot and chat, configured as a bot token and a chat ID (no Shoutrrr URL). ntfy, Apprise, Discord, Gotify and email are possible later channels, not rejected (section 3.4). |
| O3 | Titles opt-in: UI only, configuration only, or both? | Both, as recommended (N5). A hijacked admin session cannot start sending titles off the host. |
| O4 | Remind about attempts that stay unresolved? | No, as recommended. The layout banner already shows them on every page; one message per attempt. |
| O5 | Notify on Resume as well as Pause? | Yes, as recommended. Resume re-enables deletion, so it is the more important of the two. |
| O6 | Rate limits and backlog as constants (12 sends an hour, 24-hour event age, 7-day lookback, 60-second tick, 3 attempts)? | Constants with tests, as recommended. |
| O7 | Delivery history retention? | 90 days, as recommended. |
| O8 | Allow plain `http` endpoints? | Yes, with a startup warning and a settings-tab warning, as recommended. This now applies only to the webhook, because Telegram is HTTPS only (section 8.2). |
| O9 | Sign webhook bodies (HMAC) in v1? | No, as recommended. The optional `Authorization` header is enough on a LAN. |
| O10 | `Notifications:LinkBaseUrl` must be in `AllowedHosts`? | Yes, as recommended, so a link can only point at an address Cleanarr answers on. |
| O11 | PR 1 could not confirm the Telegram facts marked assumed (no bot, no recorded answers). How does the client decide a 2xx is a success? | Answered 2026-12-06 during PR 1: section 9's fallback. A 2xx is `Sent` only when the body, read capped at 64 KiB with nothing else parsed or kept, has `"ok": true`; otherwise it is `Failed` with `Unknown`, never retried. Non-2xx answers are classified by status as designed. The assumed facts stay recorded as unconfirmed against a live bot. |
| O12 | Should the `/automation` line (section 11.3) also reflect a failed digest that carried a run? As shipped in PR 3 it read only run messages, so a run whose events were held by the hourly cap and then lost with a failed digest was never shown there. | Answered 2026-12-07: yes. A digest that carried a run is that run's delivery: a failed one shows the line like a failed run message, with the same retry wording (only while the channel is configured and switched on), and a sent one clears it. Digests that carried no run are ignored. Delivery, the cap and the schema are unchanged ("Digest follow-up" under PR 3). |

## 18. Out of scope and interactions

- **Design 08:** nothing in this design changes automation. It reads the run, control and review data 08 already
  persists and adds no gate, latch or stop reason. Acknowledging a latched run sends nothing.
- **Design 06:** season attempts reach notifications only through the unresolved-attempt event (an `Incomplete` or
  stuck season attempt), with the same counts as any other attempt.
- **Design 07 and X6:** automation does not run in volume mode, so no run event names a volume. Unresolved attempts are
  independent of storage mode and still notify.
- **Design 02:** `LinkBaseUrl` should be the proxy's HTTPS address when a TLS proxy is in use.
- **Seerr stage 2 and any future requester data:** never in a notification (section 7.1).
- **Multi-instance deployments:** not supported (08 section 19). Two processes on one database would each run a
  dispatcher; the unique delivery key still sends each event once per channel.
