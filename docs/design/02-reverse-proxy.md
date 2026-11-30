# Design: running behind a TLS reverse proxy (roadmap item 2)

Status: shipped. PRs 1-3 are implemented; kept as an architecture record. This was the implementation design for
[`ROADMAP.md`](../../ROADMAP.md) item 2, now removed from the roadmap. It describes the code, tests, and documentation changes. It is not user
documentation. Section 2 describes the code as it was before these PRs.

## 1. Goal and scope

**Goal.** Let the owner put Cleanarr behind a TLS-terminating reverse proxy on the LAN. Over that path the browser uses
HTTPS end to end, the application knows the request was HTTPS, the session cookie is `Secure`, and nothing that protects
the login gets weaker.

**In scope**

- Opt-in trust of `X-Forwarded-Proto`, and only from proxy addresses listed in configuration.
- Fail-closed startup validation of that list, with the same rules as `AllowedHosts`: no catch-alls, no blank entries,
  no bypass in any environment.
- Shutting off the framework's own environment-variable switch for forwarded headers, which would trust every client.
- Making the one absolute redirect that exists today relative.
- Tests at unit and HTTP level, plus LAN documentation with sample Caddy and nginx configurations.

**Out of scope, deliberately**

- **Internet exposure.** It is still not planned. The single-admin login is not designed for an untrusted network, and
  this item does not change that. The README keeps its warning.
- `X-Forwarded-For`. Login throttling stays keyed on the connection address.
- `X-Forwarded-Host` and the RFC 7239 `Forwarded` header. The proxy must pass the original `Host` through.
- `X-Forwarded-Prefix` and hosting under a sub-path such as `/cleanarr`. Cleanarr must sit at the root of a dedicated
  host name.
- Chains of proxies. One TLS-terminating proxy hop is the supported topology.
- TLS on Kestrel itself, and any change to the session model, the circuit guard, or deletion.

## 2. Current state

All references are to the `chore/add-roadmap` branch at `1350c4c`.

### Pipeline

`src/Cleanarr/Program.cs`:

- `:13` `AddCleanarrAuthentication(builder.Configuration)` validates the auth configuration and registers everything
  authentication needs.
- `:85` `EnsureCleanarrHostFiltering()` re-checks the built `HostFilteringOptions` after `Build()`.
- `:89-93`: outside Development, `UseExceptionHandler("/Error")` and then `UseHsts()`.
- `:95` `UseStatusCodePagesWithReExecute("/not-found")`.
- `:96` `UseHttpsRedirection()`.
- `:98` `UseCleanarrAuthentication()`.

`src/Cleanarr/Authentication/CleanarrAuthenticationExtensions.cs:119-131` (`UseCleanarrAuthentication`) adds, in order:
`SecurityHeadersMiddleware` (`:123`), `HubOriginGuardMiddleware` (`:124`), `UseAuthentication` (`:125`),
`UseAuthorization` (`:126`), `UseRateLimiter` (`:127`), and `UseAntiforgery` (`:128`).

Host filtering is not in either list. `WebApplication.CreateBuilder` registers `HostFilteringStartupFilter`, which runs
before all application middleware. A probe confirmed that the startup filters are `HostFilteringStartupFilter` and
`ForwardedHeadersStartupFilter`, in that order.

The E2E host (`src/Cleanarr.E2EHost/CleanarrE2EHostFactory.cs`) mirrors the production composition. It binds
`http://127.0.0.1:0` (`:50`), sets `AllowedHosts=127.0.0.1` (`:58`), and calls `AddCleanarrAuthentication` (`:68`),
`EnsureCleanarrHostFiltering` (`:102`), `UseExceptionHandler`, `UseStatusCodePagesWithReExecute`, and
`UseCleanarrAuthentication` (`:109-111`). It calls neither `UseHsts` nor `UseHttpsRedirection`. `E2EHostOptions` has no
configuration hook. It offers only `TimeProvider` and `MapTestEndpoints`.

### Forwarded headers

The code never calls `UseForwardedHeaders` or configures `ForwardedHeadersOptions`. Behind a TLS proxy,
`Request.Scheme` is `http`, `Request.IsHttps` is false, and `Connection.RemoteIpAddress` is the proxy.

There is a latent bypass. The framework's `ForwardedHeadersStartupFilter` reads the configuration key
`ForwardedHeaders_Enabled`, which the `ASPNETCORE_FORWARDEDHEADERS_ENABLED` environment variable sets. A probe on the
pinned SDK showed that setting it to `true`:

- adds a forwarded-headers middleware before the application pipeline;
- sets `ForwardedHeaders = XForwardedFor | XForwardedProto`;
- clears `KnownProxies` and `KnownIPNetworks`, so every client is trusted.

A request carrying `X-Forwarded-For: 203.0.113.9` then reached the endpoint with `RemoteIpAddress = 203.0.113.9`. That
gives any LAN client its own login-throttle bucket per forged address, which the roadmap forbids. Nothing in the
application refuses the variable today. This is defect 1 in the [design README](README.md)'s "Existing defects", which
lists all three forms: `ASPNETCORE_FORWARDEDHEADERS_ENABLED`, `DOTNET_FORWARDEDHEADERS_ENABLED`, and the
`ForwardedHeaders_Enabled` key itself. The startup refusal in section 4.2 fixes it, independently of the rest of this
design (section 12, PR 2).

### Cookies and antiforgery

- Session cookie (`CleanarrAuthenticationExtensions.cs:50-62`): `HttpOnly`, `SameSite=Strict`, no `Domain`, and a
  browser-session lifetime. `SecurePolicy` is `Always` when `Auth:RequireSecureCookie` is true and `SameAsRequest`
  otherwise. With `SameAsRequest`, the cookie is never `Secure` behind a proxy today, because the request is `http`.
- Antiforgery cookie: framework defaults, because the code never calls `AddAntiforgery`. Its `SecurePolicy` defaults to
  `None`, so it is never `Secure` in any configuration.
- `AdminSessions.RevokeAll` (`AdminSessions.cs:74`) does not depend on the scheme.

### Redirects

- The cookie handler's login redirect is reduced to path and query (`CleanarrAuthenticationExtensions.cs:159-161`), and
  the comment there names the TLS-proxy reason.
- Every redirect in `AccountEndpoints.cs` is `Results.LocalRedirect` with a relative path.
- `RedirectToLogin.razor:14` navigates on the client, so it uses the browser's own base URI.
- **Absolute redirect found:** `Login.razor:62-66` calls `Navigation.NavigateTo(...)` during static SSR when a
  signed-in user opens `/login`. A probe against the E2E host returned
  `302 Location: http://127.0.0.1:<port>/` and `Location: http://127.0.0.1:<port>/radarr` for `?returnUrl=%2Fradarr`.
  Behind a TLS proxy that sends the browser to `http://`, which either fails or depends on the proxy redirecting back.
  This breaks the AGENTS.md rule that redirects stay relative.
- The test helper `Location()` (`tests/Cleanarr.E2EHost.Tests/AuthenticationHostTests.cs:710`) folds a same-authority
  absolute `Location` into its path. That is why no test caught the absolute redirect. Only
  `AssertRedirectsToLoginWithReturnUrl` (`:721`) checks the raw header.

### Origin guard

`HubOriginGuardMiddleware.cs:30-38` runs only on `/_blazor`. A present `Origin` must parse as an absolute http or https
URI, and `origin.Authority` must equal `Request.Host.Value`, case-insensitively. The scheme is not compared.
`Uri.Authority` drops a port that is the default for the Origin's scheme, so `https://cleanarr.home.example` matches
the `Host` value `cleanarr.home.example` and does not match `cleanarr.home.example:443`. A WebSocket upgrade without
`Origin` is refused (`:32`).

### Login throttling

`LoginRateLimiter.cs:30-35` chains a per-address limit and a global limit. The per-address limit is 5 per minute, keyed
on `context.Connection.RemoteIpAddress` (`:32`), with IPv4-mapped addresses folded and IPv6 grouped by /64. The global
limit is 20 per minute. Both apply only to `POST /account/login`, through `LoginEndpointMarker`. The comment at `:13`
states the invariant. README `:220-221` already says that behind a proxy every visitor shares the proxy's address.

### HSTS and HTTPS redirection

- `UseHsts` emits `Strict-Transport-Security` only when `Request.IsHttps` is true and the host is not `localhost`,
  `127.0.0.1`, or `[::1]`. That never happens behind a proxy today.
- `UseHttpsRedirection` redirects only when the request is http and an HTTPS port is known. The container serves only
  `8080`, so today it does nothing beyond logging that it cannot find an HTTPS port.

### Documentation

- AGENTS.md `:270-271`: "No `UseForwardedHeaders` is configured ... never key login throttling on `X-Forwarded-For`."
- README `:203-210` ("Behind a reverse proxy"): preserve `Host`, list the public name in `AllowedHosts`, and set
  `Auth:RequireSecureCookie=true` behind TLS.
- ROADMAP `:39-54` (item 2), and `:146`, where "Internet exposure. See item 2." points at this item.
- Unrelated drift found in passing: AGENTS.md `:135` and README `:139`, `:151`, `:331` say .NET 10, while `global.json`
  pins SDK `11.0.0` and the projects target `net11.0`. Item 1's PR 1 already plans the fix (see O10). It does not
  belong in these PRs.

## 3. Design decisions

| # | Decision | Reason |
|---|---|---|
| D1 | Forward **only** `X-Forwarded-Proto`. Never enable `XForwardedFor`, `XForwardedHost`, or `XForwardedPrefix`. | The scheme is the only value Cleanarr needs. The connection address keeps the throttle honest, and `Host` stays under `AllowedHosts` and the origin guard. |
| D2 | Opt in with one key, `ReverseProxy:TrustedProxies`: a semicolon-separated list of IP addresses and CIDR ranges. Unset or blank means off, which is today's behavior. | It uses the same list syntax as `AllowedHosts` and works as one environment variable (`ReverseProxy__TrustedProxies`). Off is the safe state, so blank can mean off. |
| D3 | Use the framework's `ForwardedHeadersMiddleware` with options pinned by Cleanarr, behind a small guard middleware. Do not write a custom scheme middleware. | It is tested and documented framework code, and it handles IPv4-mapped peers and right-to-left list parsing. Section 5 lists each pitfall the probe found and the guard for it. |
| D4 | Startup fails closed on an invalid trust list, on `ForwardedHeaders_Enabled`, and on the array form of the key. A post-build check verifies the options the framework actually built. | This follows `CleanarrAuthConfiguration.Validate` and `EnsureCleanarrHostFiltering`. There is no bypass in any environment. |
| D5 | A new shared extension, `UseCleanarrForwardedHeaders()`, runs **first** in both hosts. `UseCleanarrAuthentication()` throws if it has not run. | `UseHsts` and `UseHttpsRedirection` sit outside `UseCleanarrAuthentication`, so the scheme has to be fixed before them. The marker stops a host from silently skipping the step. |
| D6 | The login throttle stays unchanged. Behind the proxy, all clients share one bucket. | This is a roadmap constraint. The cost is in section 7, risk 4. |
| D7 | The origin guard keeps comparing authority only. The proxy must pass `Host` exactly as the browser sent it, including a non-default port. | Its behavior does not depend on the scheme, so trusting the scheme changes nothing there. The fix for a 403 is in the proxy configuration. Comparing schemes is open decision O5. |
| D8 | The signed-in-user redirect in `Login.razor` becomes relative in its own PR, and every host test asserts the raw `Location`. | It is a bug today, with or without a proxy. Trusting the forwarded scheme would hide it but leave it. |

## 4. Configuration

### 4.1 Keys

| Key | Required | Default | Purpose |
|---|---|---|---|
| `ReverseProxy:TrustedProxies` | No | unset (off) | Semicolon-separated IP addresses or CIDR ranges of the reverse proxy. `X-Forwarded-Proto` is honored only on connections from these addresses. |
| `Auth:RequireSecureCookie` | No | `false` | Unchanged. Still recommended as `true` behind TLS (section 6.1). |
| `AllowedHosts` | No | loopback | Unchanged. It must list the host name the browser uses through the proxy. |

Examples: `192.0.2.20` for a proxy host on the LAN, `127.0.0.1;::1` for a proxy on the same machine, and
`172.30.0.10` for a proxy container with a fixed address on a Compose network.

Host names are not accepted. Resolving a name once at startup is fragile, and trusting DNS for this is the wrong
direction.

The list is read once at startup and pinned, like `AllowedHosts`. A configuration reload does not change which proxies
are trusted, and a change needs a restart.

### 4.2 Validation (`CleanarrReverseProxyConfiguration.Validate`)

This is a new static class in `src/Cleanarr/Authentication/`. It is called from `AddCleanarrAuthentication`, right after
`CleanarrAuthConfiguration.Validate`, so both hosts get it. Every failure throws `InvalidOperationException` with the
prefix "Cleanarr will not start:". A message names the key and the rule that failed, and never includes a configured
value.

Refused:

1. **`ForwardedHeaders_Enabled` set to anything.** This holds whether or not `TrustedProxies` is set. The message tells
   the owner to remove `ASPNETCORE_FORWARDEDHEADERS_ENABLED` (or `DOTNET_FORWARDEDHEADERS_ENABLED`) and use
   `ReverseProxy:TrustedProxies`.
2. **The array form.** The key has child sections (`ReverseProxy:TrustedProxies:0`, or a JSON array) and no string
   value. Without this check, an array would be read as "off" with no error.
3. Blank entries, such as `a;;b` or a trailing `;`, and entries with surrounding whitespace. This is the same rule as
   `AllowedHosts`.
4. Anything that does not parse as an `IPAddress`, or, with a `/`, as a `System.Net.IPNetwork`. That covers host names,
   `*`, and prefix lengths that are out of range.
5. **Catch-alls:** a prefix length of 0 (`0.0.0.0/0`, `::/0`) and the unspecified addresses `0.0.0.0`, `::`, and
   `[::]`.
6. **Near catch-alls:** IPv4 prefixes shorter than `/8`, and IPv6 prefixes shorter than `/48`. Without this rule,
   `0.0.0.0/1;128.0.0.0/1` trusts everything and passes check 5. The thresholds are open decision O2.
7. **Ranges with host bits set,** such as `192.0.2.5/24`. A probe showed that `IPNetwork.TryParse` accepts it and
   silently widens it to `192.0.2.0/24`. Require the parsed `BaseAddress` to equal the address as written, so that the
   trust is never wider than what the owner typed.
8. **Scope IDs** (`fe80::1%3`, `fe80::1%eth0`). Both parsers accept them, and equality then depends on the interface
   index.
9. Multicast addresses, and the IPv4 broadcast address `255.255.255.255`.
10. **IPv4-mapped and IPv4-compatible IPv6 entries.** Refused: any address in `::ffff:0:0/96` (`::ffff:192.0.2.20`),
    any address in the deprecated IPv4-compatible block `::/96` (`::192.0.2.20`), and any IPv6 network that overlaps
    either block, wider or narrower (`::ffff:0:0/96`, `::ffff:192.0.2.0/120`, `::/96`, `::/80`, `::/64`, `::/48`). The
    loopback `::1` and `::1/128` stay valid, although they sit inside `::/96`. IPv4 proxies are written in plain IPv4
    form. A mapped network counts the 96-bit prefix in its length, so `::ffff:0:0/97` would pass the IPv6 `/48` minimum
    while trusting half of the IPv4 space, and `::/48` contains the whole mapped block while passing rules 5 and 6. A
    mapped entry also adds nothing: the framework already matches a mapped peer against plain IPv4 entries
    (section 8.2).

The result is a small immutable value, `TrustedProxySet`, holding single addresses and networks. It is registered as a
singleton, and the options and the guard both use it.

### 4.3 Options pinning

`AddCleanarrAuthentication` registers a `PostConfigure<ForwardedHeadersOptions>` that runs after every `Configure`,
including the framework's environment-variable setup:

- `ForwardedHeaders` is `XForwardedProto` when the set is non-empty, and `None` otherwise.
- `KnownProxies.Clear()` and `KnownIPNetworks.Clear()` remove the loopback defaults (`::1` and `127.0.0.0/8`), and the
  configured entries are then added. Use `KnownIPNetworks`. The obsolete `KnownNetworks` raises `ASPDEPR005`, which fails
  the build because warnings are errors.
- `ForwardLimit = 1`, which is the default, set explicitly. Only the rightmost value counts, and that is the one the
  proxy wrote.
- `RequireHeaderSymmetry = false`. `AllowedHosts` on the options object stays empty, because `X-Forwarded-Host` is off.

### 4.4 Post-build check (`EnsureCleanarrForwardedHeaders`)

This sits next to `EnsureCleanarrHostFiltering` and is called right after it in both hosts. It reads
`IOptions<ForwardedHeadersOptions>.Value` and throws unless all of these hold:

- `ForwardedHeaders` is exactly `None` or exactly `XForwardedProto`;
- when it is `XForwardedProto`, `KnownProxies` plus `KnownIPNetworks` is not empty, because empty lists trust every
  source, and no network has a prefix of 0;
- `ForwardLimit` is 1.

This catches a future `Configure` call, or framework behavior, that the configuration-level checks cannot see.

### 4.5 Startup log

At Information level, log one line saying whether forwarded-scheme trust is on and how many entries it has. Do not log
the addresses. This follows the rule that messages name keys, not values.

## 5. Middleware and pipeline order

### 5.1 New pieces

- `UseCleanarrForwardedHeaders(this IApplicationBuilder app)`:
  - when the trusted set is empty, adds nothing, and sets only the marker;
  - otherwise adds `ForwardedProtoGuardMiddleware` and then `app.UseForwardedHeaders()`, which uses the pinned DI
    options;
  - always sets `app.Properties["Cleanarr.ForwardedHeadersConfigured"] = true`.
- `ForwardedProtoGuardMiddleware`, internal. It removes `X-Forwarded-Proto` from the request before the framework
  middleware sees it when:
  - `Connection.RemoteIpAddress` is null. On ASP.NET Core 11 the framework applies forwarded headers from a peer with no
    address even when trust lists are set, as on a Unix socket or named pipe; a probe confirmed this. ASP.NET Core 12
    fixes it, and this rule can go after that upgrade.
  - the rightmost value is not exactly `http` or `https`, ignoring case. A probe showed that the framework accepts
    `ftp`.
- `UseCleanarrAuthentication` throws `InvalidOperationException` when the marker is missing.

### 5.2 Order, production (`Program.cs`)

```
[framework] HostFilteringStartupFilter             Host checked against pinned AllowedHosts (Host is never rewritten)
UseCleanarrForwardedHeaders()                      NEW, first: guard, then ForwardedHeaders (proto only)
UseExceptionHandler("/Error") + UseHsts()          non-Development; HSTS now sees the forwarded https
UseStatusCodePagesWithReExecute("/not-found")
UseHttpsRedirection()                              no redirect once the scheme is https
UseCleanarrAuthentication():
  SecurityHeadersMiddleware
  HubOriginGuardMiddleware                         compares Origin authority with Host (not rewritten)
  UseAuthentication / UseAuthorization             cookie Secure flag follows the forwarded scheme
  UseRateLimiter                                   keyed on Connection.RemoteIpAddress (never rewritten)
  UseAntiforgery
```

Microsoft's guidance is that forwarded headers run before `UseHsts` and before anything that reads the scheme. Running
it before `UseExceptionHandler` also means a re-executed `/Error` or `/not-found` request sees the corrected scheme,
because re-execution reuses the same `HttpContext`.

Host filtering runs before forwarded headers. That order is safe only because `Host` is never forwarded, and the code
should carry a comment saying so.

### 5.3 Order, E2E host

The E2E host gets the same first call, so tests exercise the real thing. It still does not call `UseHsts` or
`UseHttpsRedirection`. HSTS would emit nothing over loopback anyway, because `127.0.0.1` is excluded by default. Section
8.4 covers that test gap.

## 6. Effects on each security surface

### 6.1 Session cookie

- With `SameAsRequest`, the default, a request through a trusted proxy is now `https`, so the cookie is `Secure`.
  Requests on a direct `http://` path keep a non-`Secure` cookie, as today.
- With `Auth:RequireSecureCookie=true`, nothing changes. The cookie is always `Secure`.
- The docs keep recommending `RequireSecureCookie=true` behind TLS. If the proxy stops sending `X-Forwarded-Proto`,
  because of a configuration slip or a change of proxy, `SameAsRequest` quietly drops `Secure`, and `Always` does not.
  Whether trusting a proxy should require it is open decision O4.
- Logout: `SignOutAsync` deletes the cookie with the same policy, so the delete `Set-Cookie` carries `Secure` when the
  original did. A `Secure` cookie is never sent over a direct `http://` path. A browser that signed in through the proxy
  therefore looks anonymous over HTTP, and logout there redirects to `/login` without revoking anything. That is the
  existing anonymous-logout behavior, and it is safe.

### 6.2 Antiforgery

- Token validation does not depend on the scheme. The token is bound to the cookie token and to the stable `admin`
  identifier.
- The antiforgery cookie defaults to `SecurePolicy=None`, so it is never `Secure`. Option O3: align it with the session
  cookie, `Always` when `RequireSecureCookie` is set and `SameAsRequest` otherwise.
  - Trade-off: a browser that uses both the proxy and a direct HTTP path would hold a `Secure` antiforgery cookie that is
    not sent over HTTP. Forms on the HTTP path would then report "expired".
  - The design discourages a direct HTTP path anyway (section 9.1, section 7 risk 5, and section 10.3), so the
    recommendation is to align.

### 6.3 Origin guard

- Unchanged. It never reads the scheme, so trusting the forwarded scheme neither opens nor closes anything there.
- Requirement on the proxy: pass `Host` exactly as received.
  - Caddy does this by default.
  - nginx must use `proxy_set_header Host $http_host;`. `$host` strips the port, so a proxy on `:8443` would send
    `Host: cleanarr.home.example` while the browser sends `Origin: https://cleanarr.home.example:8443`, and the hub
    gets a `403`.
  - A proxy that appends the default port (`Host: name:443`) also gets a `403`, because `Uri.Authority` drops `:443`
    from the Origin.
- The guard does not normalize default ports. A scheme-aware comparison would need the forwarded scheme, and it would
  break today's working configuration of a proxy that does not forward the scheme. In that configuration `Request.Scheme`
  is `http`, so the default port would be computed as 80 against an `https` Origin. Documenting the proxy requirement is
  the simpler fix. See open decision O5.

### 6.4 Host filtering

- Unchanged and still first. `X-Forwarded-Host` is ignored: a probe showed that `Host` is untouched when the header is
  present but not enabled.
- The README already says to list the public name in `AllowedHosts`. With `$http_host` the port is included, and host
  filtering ignores ports, so no extra entry is needed.

### 6.5 Login throttling

- Unchanged. `RemoteIpAddress` is never rewritten. A probe showed it stays the proxy address when a trusted peer sends
  `X-Forwarded-For`, because the header is not enabled.
- `ForwardedHeaders_Enabled` is refused at startup (section 4.2), which removes the one switch that would rewrite it.

### 6.6 Redirects

- Every redirect stays path-relative (D8). The forwarded scheme also makes any absolute URL that remains correct, but the
  design does not rely on that.
- `UseHttpsRedirection` stops having anything to do behind the proxy, because `IsHttps` is true.
- If the owner later configures an HTTPS port and a trusted proxy also serves plain HTTP with `X-Forwarded-Proto: http`,
  Cleanarr redirects to an absolute `https://` URL. That is an upgrade, not a downgrade, so it is acceptable.

### 6.7 HSTS

- Outside Development, `UseHsts` now emits `Strict-Transport-Security: max-age=2592000` (30 days) for every name reached
  through the proxy.
- HSTS binds the **host name, on every port**. If the owner reaches other plain-HTTP services on the same name on other
  ports, which the README already warns about for cookies, browsers will refuse those services over HTTP for 30 days.
- Mitigation: require a dedicated host name for Cleanarr behind the proxy. That is already the README's advice. Open
  decision O6 covers whether the application should emit HSTS at all.

### 6.8 Sessions, circuits, telemetry

- `AdminSessions`, `AdminCircuitGuard`, the 30-second revalidation, and `ReconnectModal.razor.js` do not depend on the
  scheme.
- The Blazor client builds its WebSocket URL from the page's own origin (`wss://` through the proxy). The proxy must
  pass the WebSocket upgrade through (section 10).
- Telemetry and request logs record the scheme as `https` and the client address as the proxy. Nothing new is recorded.

## 7. Risks

1. **What a forged `X-Forwarded-Proto: https` can and cannot do.** This matters when the trusted range is wider than the
   proxy, for example a whole Compose subnet.
   - Can:
     - mark the response cookie `Secure` on a cleartext connection, which only breaks the forger's own session;
     - make Cleanarr emit HSTS over HTTP, which browsers ignore over HTTP;
     - suppress `UseHttpsRedirection` for that request;
     - make `IsHttps` true for that request.
   - Cannot:
     - change the client address, so it cannot affect the throttle;
     - change `Host`, so it cannot get past host filtering or the origin guard;
     - change the path base;
     - authenticate, or skip antiforgery.

   Trusting the scheme is low-impact by construction. That is why D1 restricts trust to it, and why section 11 can accept
   a subnet when no fixed address is available.
2. **The environment-variable bypass.** `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true` would trust `X-Forwarded-For` from
   anyone. It is mitigated by the startup refusal, by `PostConfigure` pinning, and by the post-build check. Someone
   copying a generic "ASP.NET behind nginx" guide will hit this refusal, so the message must say what to do instead.
3. **Peers without an address** (Unix sockets) on ASP.NET Core 11. Mitigated by the guard. Revisit at the ASP.NET Core
   12 upgrade.
4. **Shared throttle bucket.** Any LAN device that can reach the proxy can keep the admin out of login with 5 bad
   attempts per minute. The global limit of 20 is never reached through the proxy, because the per-address limit trips
   first. This is the existing, documented behavior, and the roadmap rules out the alternative. Mitigation: it is LAN
   only, the window is one minute, and the attempt is visible in logs as "A login attempt failed.".
5. **A direct HTTP path left open.** If Kestrel is still reachable on the LAN at `:8080`, the password and cookie can
   still travel in clear on that path, and the throttle bucket for direct clients is separate. Mitigation: the docs tell
   the owner to stop publishing the port (Compose) or to bind loopback (same host), and to set
   `RequireSecureCookie=true`.
6. **Proxy misconfiguration** shows up as:
   - a `400` when `Host` is not preserved or not listed;
   - a `403` on the hub when `Host` loses or gains a port;
   - a login loop when `RequireSecureCookie=true` and the browser is on plain HTTP;
   - a dropped live connection when WebSocket upgrade or idle timeouts are wrong.

   The README gets a troubleshooting list for these.
7. **HSTS on a shared host name** (section 6.7).
8. **Silent widening by the parser** (`/24` with host bits set). Mitigated by validation rule 7.
9. **Doc drift.** Three files describe this behavior. The PR acceptance criteria require each sentence to be checked
   against the code.

## 8. Tests

All new tests go in `tests/Cleanarr.E2EHost.Tests`, where the existing auth tests live. Host-level tests start one host
per test, because login attempts are rate limited per host. No test runs `src/Cleanarr` or `hash-password`, and no test
sets the process-wide `ASPNETCORE_FORWARDEDHEADERS_ENABLED` variable: tests use the configuration key instead.

### 8.1 Unit: validation (`ReverseProxyConfigurationTests`)

- Unset, `""`, and `" "` are valid and mean off.
- Valid: `192.0.2.20`, `127.0.0.1;::1`, `::1/128`, `172.30.0.0/24`, `2001:db8:1234::/48`, `10.0.0.0/8`.
- Refused, each naming `ReverseProxy:TrustedProxies`:
  - `*`, `0.0.0.0`, `::`, `[::]`, `0.0.0.0/0`, `::/0`, and `0.0.0.0/1;128.0.0.0/1`;
  - `10.0.0.0/7` and `2001:db8::/47`;
  - `192.0.2.5/24`, `10.0.0.1/33`;
  - `fe80::1%3`, `fe80::1%3/128`;
  - `224.0.0.1`, `255.255.255.255`;
  - `::ffff:192.0.2.20`, `::ffff:192.0.2.0/120`, `::ffff:0:0/96`, `::192.0.2.20`, `::/96`, `::/80`, and `::/48`
    (rule 10);
  - `proxy.home.example`;
  - `a;;b`, `a;`, and ` 192.0.2.20`.
- The array form (`ReverseProxy:TrustedProxies:0 = 192.0.2.20`) is refused.
- `ForwardedHeaders_Enabled = true`, with and without `TrustedProxies`, is refused, and the message names
  `ForwardedHeaders_Enabled`.
- Messages contain no configured value. Use the existing sentinel pattern from
  `Validate_ExceptionMessage_ContainsNoValues`.

### 8.2 Unit: options, post-build check, middleware

- After `AddCleanarrAuthentication`, the resolved `ForwardedHeadersOptions` is:
  - with the key set: `XForwardedProto` only, exactly the configured entries, no loopback defaults, and `ForwardLimit` 1;
  - with the key unset: `None`.
- `EnsureCleanarrForwardedHeaders` throws for options changed to include `XForwardedFor`, for `XForwardedHost`, for
  proto with empty lists, for a `/0` network, and for `ForwardLimit` 2. It passes for `None` and for a valid set. Mirror
  `HostWithFilter`.
- Guard plus framework middleware, run directly on a `DefaultHttpContext` with a configured set. The probe confirmed the
  framework half of these cases:

  | Peer | `X-Forwarded-Proto` | Expected |
  |---|---|---|
  | trusted | `https` | scheme `https` |
  | untrusted | `https` | `http` |
  | IPv4-mapped IPv6 of a trusted IPv4 | `https` | `https` |
  | none (null) | `https` | `http` (guard) |
  | IPv4-mapped IPv6 peer inside a trusted IPv4 network (`::ffff:172.30.0.10` against `172.30.0.0/24`) | `https` | `https` |
  | trusted | `ftp` | `http` (guard) |
  | trusted | `https, http` | `http` (rightmost) |
  | trusted, with `X-Forwarded-For` and `X-Forwarded-Host` | `https` | scheme `https`; `RemoteIpAddress` and `Host` unchanged |

  The mapped rows matter for containers: Kestrel listening dual-stack sees an IPv4 proxy as `::ffff:a.b.c.d`. The
  loopback E2E host can never produce such a peer, so only these unit rows cover it. A probe confirmed that the framework
  matches mapped peers against both `KnownProxies` and `KnownIPNetworks`. Rule 10 refuses only mapped and compatible
  *entries* in the configuration; mapped *peers* still match plain IPv4 entries, as these rows show.
- `UseCleanarrAuthentication` without `UseCleanarrForwardedHeaders` throws.

### 8.3 HTTP level: real Kestrel host (`AuthenticationHostTests`)

E2E host change: add `E2EHostOptions.TrustedProxies` (`string?`), applied as
`builder.Configuration["ReverseProxy:TrustedProxies"]` before `AddCleanarrAuthentication`. The hook stays narrow on
purpose: a general configuration callback would let a test weaken `Auth` or `AllowedHosts`.

The test client connects from `127.0.0.1`. "Trusted" therefore means `TrustedProxies = "127.0.0.1"`, which simulates a
proxy on the same host. "Untrusted" means the default host, or `TrustedProxies = "192.0.2.20"`.

Cookie mechanics: `CookieContainer` stores a `Secure` cookie received over `http://`, but never sends it back to an
`http://` URI; the probe confirmed both. On the forwarded path this applies to every `Secure` cookie: the session
cookie, and the antiforgery cookie too if O3 aligns it. Without care, the login POST after a forwarded `GET /login`
would fail with `error=expired`.

Add a small `ForwardedClient` helper next to `TestClient` that:

- turns off `UseCookies`;
- sends `X-Forwarded-Proto: https` on every request;
- parses each `Set-Cookie` itself and sends a hand-built `Cookie` header.

Tests assert on the raw `Set-Cookie` attributes.

Tests:

1. `ForwardedProto_FromUntrustedPeer_IsIgnored`: login with `X-Forwarded-Proto: https` on the default host. The session
   cookie has no `secure` attribute. Repeat with `TrustedProxies = "192.0.2.20"`.
2. `ForwardedProto_FromTrustedPeer_SetsSecureCookie`: the login response's session cookie has `secure`, `httponly`, and
   `samesite=strict`, and the raw `Location` is `/`.
3. `ForwardedProto_AnonymousRedirect_StaysRelative`: anonymous `GET /status` through the trusted path returns the raw
   `Location` `/login?returnUrl=%2Fstatus`.
4. `Login_WhenSignedIn_RedirectIsRelative`: `GET /login` and `GET /login?returnUrl=%2Fradarr`, with and without the
   trusted forwarded scheme, return a raw `Location` of `/` and `/radarr`. This fails before PR 1.
5. `Login_RateLimit_IgnoresForwardedFor`: on a trusted host, 5 failed attempts with a different `X-Forwarded-For` each,
   then a 6th with the correct password, returns `/login?error=throttled`. Run the same check on the default host.
6. `ForwardedHost_DoesNotBypassHostFilter`: on a trusted host, a request with `Host: evil.example` and
   `X-Forwarded-Host: 127.0.0.1` returns `400`.
7. `ForwardedHost_DoesNotSatisfyOriginGuard`: a WebSocket with `Origin: http://evil.example` and
   `X-Forwarded-Host: evil.example` returns `403`.
8. `SameOriginWebSocket_ThroughTrustedProxy_IsNotRejected`: a WebSocket with the host's own `Origin` and
   `X-Forwarded-Proto: https`, with the cookie attached by hand, is not `403`. Mirrors `SameOriginWebSocket_IsNotRejected`
   at `:315`.
9. `Logout_ThroughTrustedProxy_RevokesAndClearsSecureCookie`: the delete `Set-Cookie` carries `secure`, and the old
   cookie is then rejected. Mirrors `Logout_RevokesEverySession` at `:581`. Logout ends every session, so the host must
   be private to this test, which it already is.
10. `Startup_InvalidTrustedProxies_FailsClosed`: `StartAsync` with `TrustedProxies = "0.0.0.0/0"` throws before
    listening. The `ForwardedHeaders_Enabled` refusal is covered at unit level only, through `Validate` and
    `AddCleanarrAuthentication` with in-memory configuration. The E2E hook stays narrow and cannot set that key, and the
    process-wide environment variable is off limits in tests.

Change the `Location()` helper (`:710`) to return the raw header and fail on any absolute URL, so that a future absolute
redirect is caught everywhere and not only in test 4.

### 8.4 Browser (Playwright) and gaps

- PR 1 touches `Login.razor`, so run the full `atom UiTestHeadless` suite. It must pass unchanged. There is no need for a
  new Playwright test behind a TLS proxy. The Kestrel-level tests above cover every server-side behavior, and building
  real TLS into the in-process harness would be new infrastructure for little gain.
- Optional, to verify before committing to it: one `IsolatedHostFixture` test with `TrustedProxies=127.0.0.1` and
  Playwright `extraHTTPHeaders` carrying `X-Forwarded-Proto: https`. It would prove that the circuit connects and that
  logout works when the cookie is `Secure`.
  - It depends on Chromium accepting and sending a `Secure` cookie on `http://127.0.0.1`, which it treats as a
    potentially trustworthy origin.
  - It also depends on the extra headers reaching the WebSocket request.
  - If either assumption fails, drop the test. The HTTP-level tests stand on their own.
- Not automatable here: HSTS emission (loopback is excluded) and the real proxy configurations. Those are covered by the
  manual checklist in section 10.4.

## 9. Documentation changes

### 9.1 README.md

- Configuration table (`:183-188`): add the `ReverseProxy:TrustedProxies` row from section 4.1.
- Replace "Behind a reverse proxy" (`:203-210`) with:
  - supported topology: LAN only, one TLS proxy, a dedicated host name, no sub-path;
  - required proxy behavior: preserve `Host` including the port, set `X-Forwarded-Proto`, pass the WebSocket upgrade,
    and allow long idle connections;
  - Cleanarr settings: `AllowedHosts`, `ReverseProxy:TrustedProxies`, and `Auth:RequireSecureCookie=true`;
  - close the direct path: do not publish `8080`, or bind loopback;
  - `ASPNETCORE_FORWARDEDHEADERS_ENABLED` is refused at startup, and why;
  - HSTS applies to the whole host name;
  - the Caddy and nginx samples from section 10;
  - troubleshooting: `400`, hub `403`, login loop, dropped connection.
- Keep the internet warning at `:13-14`. Add one sentence that the proxy support does not make internet exposure safe.
- Sessions (`:220-221`): keep the shared-address sentence, and add that forwarded client addresses are never used.
- Upgrade note, in the release notes or the README's upgrade guidance: a deployment that sets
  `ASPNETCORE_FORWARDEDHEADERS_ENABLED` stops starting after this change. Remove that variable and set
  `ReverseProxy__TrustedProxies` instead.

### 9.2 AGENTS.md

- Replace `:270-271` with the new invariant: only `X-Forwarded-Proto`, only from `ReverseProxy:TrustedProxies`, pinned at
  startup; `X-Forwarded-For`, `-Host`, and `-Prefix` never enabled; `ForwardedHeaders_Enabled` refused; throttling keyed
  on the connection address; redirects path-relative.
- Architecture section: one bullet on `UseCleanarrForwardedHeaders` running first in both hosts, the marker check, and
  why host filtering may precede it.
- Configuration section: add the key next to `Auth:*` and `AllowedHosts`.
- Browser E2E section: mention `E2EHostOptions.TrustedProxies`, and that host tests assert the raw `Location`.

### 9.3 ROADMAP.md

- When the code and docs PRs merge, remove item 2, following "Changing this roadmap".
- Reword `:146` ("Internet exposure. See item 2.") so it stands alone and links to the README warning. Otherwise it
  points at an item that no longer exists.
- Do not renumber. Item 1's design recommends replacing numeric cross-references with item names, such as "Running
  behind a TLS reverse proxy". Follow whichever convention item 1's PR 4 settles on, because it lands first in the merged
  sequence. If PR 3 ships standalone before it, PR 3 settles the convention and item 1's PR 4 follows it (X8).

## 10. Sample proxy configurations (for the README)

Every name and address in this document is a placeholder: host names under `.example` (RFC 2606) and addresses from
RFC 5737 and RFC 3849. The exceptions are examples that must show a private range: the Compose network
`172.30.0.0/24` (sections 4.1, 8 and 11) and the `10.0.0.0/8` and `/7` validation cases, which test the `/8` minimum.
The special-purpose blocks in the rule 10 validation cases (`::ffff:0:0/96`, `::/96`, `::/48`) are not placeholders.
Use your own values.

### 10.1 Caddy

Caddy passes `Host` through, sets `X-Forwarded-Proto`, proxies WebSockets, and redirects HTTP to HTTPS, all by default.
It ignores forwarded headers sent by clients unless they come from an address listed in Caddy's own `trusted_proxies`.

```caddyfile
cleanarr.home.example {
	# Certificates from Caddy's local CA. Install its root certificate on your devices,
	# or use your own internal CA or a DNS-01 certificate.
	tls internal
	reverse_proxy 192.0.2.50:8080
}
```

Cleanarr settings for a Caddy host at `192.0.2.20`:

```text
AllowedHosts=cleanarr.home.example
ReverseProxy__TrustedProxies=192.0.2.20
Auth__RequireSecureCookie=true
```

### 10.2 nginx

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

The other proxies the README might mention need the same four things: preserve `Host`, overwrite `X-Forwarded-Proto`,
upgrade WebSockets, and allow long idle timeouts. HAProxy, for example, needs
`http-request set-header X-Forwarded-Proto https if { ssl_fc }`.

### 10.3 Same machine, no containers

Bind Kestrel to loopback only, for example `ASPNETCORE_URLS=http://127.0.0.1:5000`, and proxy to it. Then set
`ReverseProxy__TrustedProxies=127.0.0.1;::1`, because a proxy that resolves `localhost` may connect over `::1`. This
closes the direct HTTP path by construction.

### 10.4 Manual verification checklist (owner, real proxy, LAN)

1. Sign in over `https://`. In the browser developer tools, the `.Cleanarr.Session` cookie shows `Secure`.
2. The live connection is `wss://` with status `101`, and the ranking pages update interactively.
3. While signed in, open `/login`: you land on `/` over `https://`, never `http://`.
4. Five wrong passwords lead to "Too many attempts". Another device through the same proxy is throttled too, which is
   expected.
5. Sign out on one device. Another device returns to the sign-in page within about 30 seconds.
6. Start Cleanarr with `ReverseProxy__TrustedProxies=0.0.0.0/0`, and separately with
   `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true`. Both refuse to start, and the messages name the keys.

## 11. Sequencing with item 1 (Compose)

Item 1 is designed in parallel in [`01-compose-deployment.md`](01-compose-deployment.md). This section was checked
against that file as it stood when this design was written, and that file may still change. What it says now:

- The Compose project and service are both named `cleanarr`.
- Port `8080` is published as `${CLEANARR_BIND_ADDRESS:-127.0.0.1}:${CLEANARR_HOST_PORT:-8080}:8080`, which is loopback
  by default.
- Settings live in `cleanarr.env`. `environment:` holds only container-layout overrides, including
  `ASPNETCORE_ENVIRONMENT: Production`, so `UseHsts` is active (section 6.7).
- There is deliberately no healthcheck, so no in-container probe hits the host filter.
- There is no user-defined network. A commented external `media` network is offered instead.
- TLS and proxies are left to this item. Its ROADMAP section asks that this item's docs extend the Compose sample with a
  proxy service on a shared network.
- Its only `Program.cs` change is an optional `AddKeyPerFile("/run/secrets")` right after `CreateBuilder` (its PR 5).
- Its PR 1 fixes the .NET 11 wording.

Nothing in it sets `ASPNETCORE_FORWARDEDHEADERS_ENABLED`, so the startup refusal here does not conflict with it. Its
smoke test also asserts that the image itself sets neither that variable nor `DOTNET_FORWARDEDHEADERS_ENABLED`.

- **Code.** The `Program.cs` change here is one call at the top of the pipeline and one check next to
  `EnsureCleanarrHostFiltering`. Item 1's only change there is in configuration sources, before
  `AddCleanarrAuthentication`. The two do not overlap, and either order rebases trivially. Item 2's PR 2 does not depend
  on Compose. The [merged sequence](README.md#merged-sequence) lands it before item 1's PR 2.
- **A proxy on the Docker host, not in Compose,** reaching item 1's published loopback port: the connection Cleanarr
  sees normally comes from the Compose network's gateway address, not from `127.0.0.1`. Docker's port publishing proxies
  or NATs the connection, so trusting `127.0.0.1` would do nothing.
  - The owner trusts the gateway instead. `docker network inspect cleanarr_default` shows it.
  - The gateway is stable only if the subnet is fixed. Item 1's sample does not fix it, so this item's docs give that
    case its own small override that sets `networks: default: ipam: config: - subnet: ...`, in the same shape as the
    `proxy` network in the override below.
  - Verify on the host before documenting this: the source address depends on Docker's `userland-proxy` setting.
- **README.** Both items rewrite deployment prose. Land item 1's Compose section first (its PR 4), then item 2's docs PR
  (PR 3), which adds the proxy section and an optional proxy example on top of Compose. This keeps one owner per README
  section at a time. Wherever the two items touch the same README or AGENTS.md sentence, whichever PR lands second
  rewrites it (cross-cutting decision X8). That covers PR 2's AGENTS.md forwarded-headers bullet, which sits next to item
  1's Compose bullet, and PR 3 if it ships before item 1's PR 4.
- **What this item's own override provides**, so the proxy example stays tight and item 1's sample stays unchanged:
  - a user-defined network with a fixed subnet, and a fixed address for the proxy container, so
    `ReverseProxy__TrustedProxies` is one address and not the whole bridge range;
  - `ports: !reset []` on the `cleanarr` service, which stops publishing `8080`, so the proxy is the only path;
  - environment-variable names that match section 4.1.

  If a fixed address is not practical, trusting the Compose subnet is acceptable, given the impact analysis in risk 1.
  The README must then say that any container on that network can set the scheme.
- **Item 1's "fails closed" CI check** also starts the image with `ReverseProxy__TrustedProxies=0.0.0.0/0` and asserts
  that it exits non-zero (its section 8.2, step 5, case g). That is cheap and covers this item's validation end to end
  in the container. It relies on this item's PR 2, which lands before item 1's PR 2 in the merged sequence.

An illustrative override file, for example `compose.proxy.yaml`, used with `docker compose -f compose.yaml -f
compose.proxy.yaml up -d` on top of item 1's `compose.yaml`. The `cleanarr` service name comes from item 1. The proxy
service, image, and network are placeholders. The three Cleanarr settings could equally go in `cleanarr.env`; they are
shown here so the example is self-contained.

The proxy's ports follow item 1's rule: they bind to `CLEANARR_BIND_ADDRESS`, loopback by default, and the owner sets it
in `.env` to the Docker host's LAN address. Docker-published ports bypass host firewalls such as ufw and firewalld, so
never publish them on `0.0.0.0` on a host with a public address. TLS does not change the existing rule: never expose
Cleanarr, or this proxy, to the internet.

```yaml
services:
  cleanarr:
    environment:
      AllowedHosts: cleanarr.home.example
      ReverseProxy__TrustedProxies: 172.30.0.10
      Auth__RequireSecureCookie: "true"
    ports: !reset []          # drop item 1's published port: reachable only through the proxy (Compose 2.24+)
    networks: [proxy]

  proxy:
    image: caddy:<pinned-version>
    ports:
      # LAN only. Set CLEANARR_BIND_ADDRESS in .env to this host's LAN address. Docker-published ports bypass host
      # firewalls such as ufw, so do not use 0.0.0.0 on a host with a public address. Never expose this to the internet.
      - "${CLEANARR_BIND_ADDRESS:-127.0.0.1}:80:80"
      - "${CLEANARR_BIND_ADDRESS:-127.0.0.1}:443:443"
    volumes:
      - ./Caddyfile:/etc/caddy/Caddyfile:ro
      - caddy-data:/data
    networks:
      proxy:
        ipv4_address: 172.30.0.10

networks:
  proxy:
    ipam:
      config:
        - subnet: 172.30.0.0/24

volumes:
  caddy-data:
```

In this setup the Caddyfile's upstream is `reverse_proxy cleanarr:8080`.

## 12. Pull requests

Branch names follow `<type>/<descriptor>`. None of these has an issue key yet.

Order, from the [merged sequence](README.md#merged-sequence): PR 1 lands early, right after item 1's PR 1. PR 2 is
independent of Compose and lands after design 08's PR 1 and before item 1's PR 2. PR 3 lands after item 1's PR 4, or
standalone without the Compose example.

### PR 1: `fix/relative-login-redirect`

Shipped with the second option: `SignedInLoginRedirectMiddleware` runs in `UseCleanarrAuthentication` after
authorization and redirects a signed-in `GET` or `HEAD` of `/login` with `AccountEndpoints.SafeReturnUrl`. `Login.razor`
no longer redirects.

- `Login.razor`: a signed-in visitor is redirected with a path-relative `Location`. One approach is to issue
  `HttpContext.Response.Redirect(AccountEndpoints.SafeReturnUrl(ReturnUrl))` in static SSR and skip rendering the form.
  The implementer must verify how `EndpointHtmlRenderer` treats a response that has already been redirected.
  Alternatively, move the redirect out of the component.
- The `Location()` helper returns the raw header and fails on absolute URLs. Add test 4 from section 8.3, minus the
  forwarded variant.
- Acceptance:
  - signed-in `GET /login` and `GET /login?returnUrl=%2Fradarr` return `302` with raw `Location` `/` and `/radarr`;
  - every existing host test still passes with the stricter helper;
  - `dotnet build Cleanarr.slnx` and `dotnet test Cleanarr.slnx` pass;
  - `atom UiTestHeadless` passes, because the change touches a Razor component.
- This PR is independent of the proxy work and of Compose. It fixes the design README's defect 2, and lands second in
  the merged sequence, after item 1's PR 1.

### PR 2: `feature/trusted-proxy-scheme`

- Code:
  - add `CleanarrReverseProxyConfiguration` (validation and `TrustedProxySet`) and `ForwardedProtoGuardMiddleware`;
  - in `AddCleanarrAuthentication`, validate, register the set, and add the `PostConfigure`;
  - add `UseCleanarrForwardedHeaders`, `EnsureCleanarrForwardedHeaders`, and the marker check in
    `UseCleanarrAuthentication`;
  - call both new methods in `Program.cs` and `CleanarrE2EHostFactory.cs`;
  - add `E2EHostOptions.TrustedProxies`.
- If owner decision O3 is "align", also add the antiforgery cookie policy.
- Tests: sections 8.1 to 8.3, all of them.
- Docs in the same PR, because AGENTS.md requires both files to change when safety constraints change:
  - AGENTS.md updates (section 9.2);
  - the README table row and a short replacement for "Behind a reverse proxy" covering the key and the
    `ASPNETCORE_FORWARDEDHEADERS_ENABLED` refusal.
- Acceptance:
  - with the key unset, request handling is unchanged: same responses, headers, and cookies, and no forwarded-headers
    middleware in the pipeline. There are two deliberate exceptions, and the PR description must call both out:
    - startup now refuses `ForwardedHeaders_Enabled`;
    - under O3, the antiforgery cookie becomes `Secure` when `RequireSecureCookie=true`;
  - every validation case in section 8.1 fails startup with a key-only message;
  - a trusted peer's `X-Forwarded-Proto: https` gives a `Secure` session cookie, and an untrusted peer's is ignored;
  - `X-Forwarded-For` never changes the throttle bucket, and `X-Forwarded-Host` never changes `Host`;
  - every redirect is path-relative;
  - `Endpoints_AnonymousSet_MatchesAllowlist` and `RoutableComponents_RequireAuthorization_ExceptLoginAndError` pass
    unchanged, because the allowlist does not change;
  - build and all six test projects pass;
  - `atom UiTestHeadless` passes. No Razor file changes, but the request pipeline of both hosts does, so run the browser
    suite anyway.
- Every sentence changed in AGENTS.md and the README must be checked against the code.

The `ForwardedHeaders_Enabled` refusal fixes an existing defect (the design README's defect 1) and does not need the
rest of this PR. It could be split out as its own small PR that lands earlier: validation rule 1 with its unit tests,
the README upgrade note from section 9.1, a matching AGENTS.md sentence, and the PR-description callout that startup
now refuses `ForwardedHeaders_Enabled`. PR 2 then adds everything else on top. This split is optional, and the merged
sequence does not number it.

### PR 3: `chore/reverse-proxy-docs` (after item 1's PR 4, or standalone without the Compose example)

- README: the full proxy section (section 9.1), the Caddy and nginx samples, the same-machine variant, the Compose proxy
  example matched to item 1's real service names, and troubleshooting.
- ROADMAP: remove item 2 and reword the "Not planned" line (section 9.3).
- Acceptance:
  - each sample is checked against the documented requirements: `Host` with port, `X-Forwarded-Proto`, WebSocket upgrade,
    timeouts;
  - no real host names or addresses: only `.example` names, RFC 5737 and RFC 3849 addresses, and the private Compose
    network range where the example must show one;
  - the owner has run the manual checklist in section 10.4 on the LAN, with the result noted in the PR without host
    names;
  - the README still says internet exposure is not supported.

If item 1 slips, PR 3 can ship standalone without the Compose example, and item 1's PR 4 adds it. Shared README and
AGENTS.md sentences are then rewritten by item 1's PR 4, as the second to land (X8).

## 13. Open decisions for the owner

| # | Question | Recommendation |
|---|---|---|
| O1 | Key shape: one `ReverseProxy:TrustedProxies` list of addresses and CIDRs, or separate address and network keys? | One key. It mirrors `AllowedHosts` and is easy to set as one environment variable. |
| O2 | How broad may a trusted range be? Proposed minimums are IPv4 `/8` and IPv6 `/48`, with IPv4-mapped and IPv4-compatible IPv6 entries refused (rule 10) so that the IPv4 minimum cannot be bypassed through an IPv6 prefix. Should IPv4 also be limited to private, loopback, link-local, and CGNAT ranges? | Use the minimum prefixes and refuse mapped and compatible entries; IPv4 proxies are written in plain IPv4 form. Do not enforce private ranges: IPv6 LANs commonly use global addresses, and the impact analysis in risk 1 shows that a wide scheme trust is low-impact. |
| O3 | Align the antiforgery cookie's `SecurePolicy` with the session cookie? | Yes. It costs only a mixed proxy-and-direct setup, which the docs already discourage. |
| O4 | Should a non-empty `TrustedProxies` require `Auth:RequireSecureCookie=true` at startup? | No. Strongly recommend it in the docs. With the forwarded scheme, `SameAsRequest` already marks the cookie `Secure` on the proxy path. Enforcing it would tie two settings together and refuse a setup that keeps a direct HTTP path during a migration. |
| O5 | Should the origin guard also require the Origin scheme to equal `Request.Scheme` when proxy trust is on, or normalize explicit default ports? | No for both. It adds little: `SameSite=Strict` is schemeful in current browsers and the cookie is `Secure`. Each change risks a `403` for proxies that work today. Document the `Host` requirement. |
| O6 | HSTS through the proxy: keep `UseHsts` as is (30 days, whole host name), leave HSTS to the proxy and stop emitting it, or put it behind a setting? | Keep it, and require a dedicated host name in the docs. Revisit if the owner shares names across services. |
| O7 | Settled by ROADMAP item 2: login throttling stays keyed on the connection address, so the shared bucket behind the proxy is accepted despite the LAN lockout risk. | No decision left. Per-client throttling through a trusted `X-Forwarded-For` stays rejected. |
| O8 | Compose: a fixed proxy address, or trust the Compose subnet? | A fixed address, set by this item's `compose.proxy.yaml` override (section 11). Item 1's sample needs no change. |
| O9 | Sub-path hosting (`/cleanarr`) and `X-Forwarded-Prefix`: confirm not supported. | Confirm. It touches Blazor's base href, static assets, and cookie paths, and needs its own design. |
| O10 | Settled by item 1's PR 1 (`fix/ci-dotnet-11-and-docker-artifact`), which fixes the .NET 10 versus .NET 11 wording drift in AGENTS.md and the README. | No decision left. Nothing here. |
