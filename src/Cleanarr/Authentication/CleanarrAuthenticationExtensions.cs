using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Server.Circuits;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.HostFiltering;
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

        var requireSecureCookie = configuration.GetValue<bool>(CleanarrAuthConfiguration.RequireSecureCookieKey);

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

    /// <summary>Adds the authentication pipeline. This replaces the <c>UseAntiforgery</c> call.</summary>
    public static IApplicationBuilder UseCleanarrAuthentication(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        app.UseMiddleware<SecurityHeadersMiddleware>();
        app.UseMiddleware<HubOriginGuardMiddleware>();
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseMiddleware<SignedInLoginRedirectMiddleware>();
        app.UseRateLimiter();
        app.UseAntiforgery();

        return app;
    }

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
