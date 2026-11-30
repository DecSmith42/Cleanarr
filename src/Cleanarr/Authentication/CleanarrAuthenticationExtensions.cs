using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Server.Circuits;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.HostFiltering;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Cleanarr.Authentication;

/// <summary>
///     The single-admin authentication composition, shared by the web application and the E2E host so browser tests
///     exercise the real thing.
/// </summary>
public static class CleanarrAuthenticationExtensions
{
    private const string SessionCookieName = ".Cleanarr.Session";
    private const string ForwardedHeadersMarker = "Cleanarr.ForwardedHeadersConfigured";

    /// <summary>
    ///     Validates the configuration and registers authentication. Call after
    ///     <c>AddInteractiveServerComponents</c>, whose default authentication state provider this replaces.
    /// </summary>
    public static IServiceCollection AddCleanarrAuthentication(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        CleanarrAuthConfiguration.Validate(configuration);
        var trustedProxies = CleanarrReverseProxyConfiguration.Validate(configuration);

        services.AddSingleton(new AdminCredentials(configuration[CleanarrAuthConfiguration.UsernameKey]!,
            configuration[CleanarrAuthConfiguration.PasswordHashKey]!));

        services.AddSingleton<AdminSessions>();
        services.TryAddSingleton(TimeProvider.System);

        var allowedHosts = configuration[CleanarrAuthConfiguration.AllowedHostsKey]!.Split(';');

        // Pinned to the list validated above. Left unset, the framework re-reads the key on every configuration reload,
        // where a wildcard would turn filtering off with none of the startup checks running.
        services.Configure<HostFilteringOptions>(options =>
        {
            options.AllowedHosts = allowedHosts;
            options.AllowEmptyHosts = false;
        });

        services.AddSingleton(trustedProxies);

        // Pinned after every Configure, including the framework's own environment-variable setup, so only
        // X-Forwarded-Proto is ever read and only from the validated proxies. X-Forwarded-For would rekey login
        // throttling, and X-Forwarded-Host would rewrite Host after host filtering has checked it.
        services.PostConfigure<ForwardedHeadersOptions>(options =>
        {
            options.KnownProxies.Clear();
            options.KnownIPNetworks.Clear();
            options.AllowedHosts.Clear();
            options.ForwardLimit = 1;
            options.RequireHeaderSymmetry = false;

            options.ForwardedHeaders = trustedProxies.IsEmpty
                ? ForwardedHeaders.None
                : ForwardedHeaders.XForwardedProto;

            foreach (var address in trustedProxies.Addresses)
                options.KnownProxies.Add(address);

            foreach (var network in trustedProxies.Networks)
                options.KnownIPNetworks.Add(network);
        });

        var requireSecureCookie = configuration.GetValue<bool>(CleanarrAuthConfiguration.RequireSecureCookieKey);

        // The antiforgery cookie follows the session cookie, so it is Secure wherever the session cookie is.
        services.Configure<AntiforgeryOptions>(options => options.Cookie.SecurePolicy = requireSecureCookie
            ? CookieSecurePolicy.Always
            : CookieSecurePolicy.SameAsRequest);

        services
            .AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
            .AddCookie(options =>
            {
                options.Cookie.Name = SessionCookieName;
                options.Cookie.HttpOnly = true;
                options.Cookie.SameSite = SameSiteMode.Strict;

                options.Cookie.SecurePolicy = requireSecureCookie
                    ? CookieSecurePolicy.Always
                    : CookieSecurePolicy.SameAsRequest;

                options.ExpireTimeSpan = AdminSessions.Lifetime;
                options.SlidingExpiration = false;
                options.LoginPath = "/login";
                options.ReturnUrlParameter = "returnUrl";
                options.Events.OnValidatePrincipal = RejectEndedSessionAsync;
                options.Events.OnRedirectToLogin = RedirectToLoginAsync;
            });

        services
            .AddAuthorizationBuilder()
            .SetFallbackPolicy(new AuthorizationPolicyBuilder()
                .RequireAuthenticatedUser()
                .Build());

        services.AddCascadingAuthenticationState();
        services.AddScoped<AuthenticationStateProvider, AdminAuthenticationStateProvider>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<CircuitHandler, AdminCircuitGuard>());
        services.AddScoped<IDeletionSessionGate, CircuitDeletionSessionGate>();

        services.AddRateLimiter(options =>
        {
            options.GlobalLimiter = LoginRateLimiter.Create();

            options.OnRejected = (context, _) =>
            {
                context.HttpContext.Response.Redirect("/login?error=throttled");

                return ValueTask.CompletedTask;
            };
        });

        return services;
    }

    /// <summary>
    ///     Refuses to continue if the host filter the framework actually built is open. This backs up
    ///     <see cref="CleanarrAuthConfiguration" />, which can only see configuration. Call after <c>Build()</c> and
    ///     before migrations.
    /// </summary>
    public static void EnsureCleanarrHostFiltering(this IHost app)
    {
        ArgumentNullException.ThrowIfNull(app);

        var allowedHosts = app
            .Services
            .GetRequiredService<IOptions<HostFilteringOptions>>()
            .Value
            .AllowedHosts;

        if (allowedHosts is null || allowedHosts.Count == 0 || allowedHosts.Any(CleanarrAuthConfiguration.IsTopLevelWildcard))
            throw new InvalidOperationException(
                $"Cleanarr will not start: host filtering is not restricted. Set {CleanarrAuthConfiguration.AllowedHostsKey}.");
    }

    /// <summary>
    ///     Refuses to continue if the forwarded-headers options the framework actually built could trust more than
    ///     <c>X-Forwarded-Proto</c> from the configured proxies. This backs up
    ///     <see cref="CleanarrReverseProxyConfiguration" />, which can only see configuration. Call after <c>Build()</c>,
    ///     next to <see cref="EnsureCleanarrHostFiltering" />.
    /// </summary>
    public static void EnsureCleanarrForwardedHeaders(this IHost app)
    {
        ArgumentNullException.ThrowIfNull(app);

        var options = app
            .Services
            .GetRequiredService<IOptions<ForwardedHeadersOptions>>()
            .Value;

        var safe = options.ForwardLimit == 1 &&
                   options.ForwardedHeaders switch
                   {
                       ForwardedHeaders.None => true,
                       ForwardedHeaders.XForwardedProto =>
                           options.KnownProxies.Count + options.KnownIPNetworks.Count > 0 &&
                           options.KnownIPNetworks.All(network => network.PrefixLength > 0),
                       _ => false,
                   } &&
                   MatchesValidatedList(options, app.Services.GetService<TrustedProxySet>());

        if (!safe)
            throw new InvalidOperationException(
                "Cleanarr will not start: forwarded headers are not restricted to X-Forwarded-Proto from " +
                $"{CleanarrReverseProxyConfiguration.TrustedProxiesKey}.");
    }

    /// <summary>
    ///     Applies <c>X-Forwarded-Proto</c> from the trusted proxies, and adds nothing when none are configured. Call
    ///     first in the pipeline, before <c>UseHsts</c>, <c>UseHttpsRedirection</c> and anything else that reads the
    ///     scheme. <see cref="UseCleanarrAuthentication" /> refuses to run without it.
    /// </summary>
    /// <remarks>
    ///     The framework's host filter runs before this. That order is safe only because <c>Host</c> is never taken from
    ///     a forwarded header.
    /// </remarks>
    public static IApplicationBuilder UseCleanarrForwardedHeaders(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        var trustedProxies = app.ApplicationServices.GetRequiredService<TrustedProxySet>();

        app
            .ApplicationServices
            .GetRequiredService<ILoggerFactory>()
            .CreateLogger(typeof(CleanarrAuthenticationExtensions))
            .LogInformation("Forwarded-scheme trust is {State}, with {Count} trusted proxy entries.",
                trustedProxies.IsEmpty ? "off" : "on",
                trustedProxies.Count);

        if (!trustedProxies.IsEmpty)
        {
            app.UseMiddleware<ForwardedProtoGuardMiddleware>();
            app.UseForwardedHeaders();
        }

        app.Properties[ForwardedHeadersMarker] = true;

        return app;
    }

    /// <summary>
    ///     Adds the authentication pipeline. This replaces the <c>UseAntiforgery</c> call. Throws unless
    ///     <see cref="UseCleanarrForwardedHeaders" /> ran first.
    /// </summary>
    public static IApplicationBuilder UseCleanarrAuthentication(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        if (!app.Properties.ContainsKey(ForwardedHeadersMarker))
            throw new InvalidOperationException(
                $"Call {nameof(UseCleanarrForwardedHeaders)} first in the pipeline, before {nameof(UseCleanarrAuthentication)}.");

        app.UseMiddleware<SecurityHeadersMiddleware>();
        app.UseMiddleware<HubOriginGuardMiddleware>();
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseMiddleware<SignedInLoginRedirectMiddleware>();
        app.UseRateLimiter();
        app.UseAntiforgery();

        return app;
    }

    // With the validated list registered, the built options must trust exactly that list, so a later Configure or
    // PostConfigure cannot add a proxy that validation never saw.
    private static bool MatchesValidatedList(ForwardedHeadersOptions options, TrustedProxySet? trustedProxies) =>
        trustedProxies is null ||
        (options.ForwardedHeaders == (trustedProxies.IsEmpty ? ForwardedHeaders.None : ForwardedHeaders.XForwardedProto) &&
         options.KnownProxies.Count == trustedProxies.Addresses.Count &&
         options.KnownProxies.All(trustedProxies.Addresses.Contains) &&
         options.KnownIPNetworks.Count == trustedProxies.Networks.Count &&
         options.KnownIPNetworks.All(trustedProxies.Networks.Contains));

    private static async Task RejectEndedSessionAsync(CookieValidatePrincipalContext context)
    {
        var sessions = context
            .HttpContext
            .RequestServices
            .GetRequiredService<AdminSessions>();

        if (sessions.IsCurrent(context.Principal))
            return;

        context.RejectPrincipal();
        await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    }

    private static Task RedirectToLoginAsync(RedirectContext<CookieAuthenticationOptions> context)
    {
        // The hub client needs a status it can react to, not a login page or a re-executed not-found page.
        if (context.Request.Path.StartsWithSegments("/_blazor"))
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;

            if (context.HttpContext.Features.Get<IStatusCodePagesFeature>() is { } statusCodePages)
                statusCodePages.Enabled = false;

            return Task.CompletedTask;
        }

        // Path and query only. RedirectUri is absolute with the scheme the app sees, which is http behind a TLS proxy.
        context.Response.Redirect(new Uri(context.RedirectUri).PathAndQuery);

        return Task.CompletedTask;
    }
}
