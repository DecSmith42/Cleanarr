using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Cleanarr.Authentication;

/// <summary>
///     The login and logout endpoints. Both are anonymous so a stale form never bounces through the login redirect,
///     and both validate antiforgery explicitly, because binding the form would turn a bad token into a 400 or 500.
///     Failures redirect with a fixed error code and never echo what was submitted.
/// </summary>
public static class AccountEndpoints
{
    private const string Root = "/";
    private const string LoginPath = "/login";

    private static readonly string[] ReservedReturnPrefixes = [LoginPath, "/account", "/_blazor"];

    /// <summary>Maps <c>POST /account/login</c> and <c>POST /account/logout</c>.</summary>
    public static IEndpointRouteBuilder MapCleanarrAccountEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        endpoints
            .MapPost("/account/login", LoginAsync)
            .AllowAnonymous()
            .DisableAntiforgery()
            .WithMetadata(new LoginEndpointMarker());

        endpoints
            .MapPost("/account/logout", LogoutAsync)
            .AllowAnonymous()
            .DisableAntiforgery();

        return endpoints;
    }

    /// <summary>
    ///     Returns <paramref name="returnUrl" /> when it is a local URL outside the account flow, otherwise the root.
    /// </summary>
    public static string SafeReturnUrl(string? returnUrl)
    {
        if (!RedirectHttpResult.IsLocalUrl(returnUrl))
            return Root;

        // IsLocalUrl also accepts "~/path". The checks below and a raw Location header do not understand that form.
        var path = returnUrl![0] == '~' ? returnUrl[1..] : returnUrl;

        return ReservedReturnPrefixes.Any(prefix => path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            ? Root
            : path;
    }

    private static async Task<IResult> LoginAsync(
        HttpContext context,
        IAntiforgery antiforgery,
        AdminCredentials credentials,
        AdminSessions sessions,
        ILoggerFactory loggerFactory)
    {
        var form = await TryReadFormAsync(context);

        if (form is null)
            return Results.LocalRedirect("/login?error=expired");

        var returnUrl = SafeReturnUrl(form["returnUrl"]);

        // Before the antiforgery check: a token issued to an anonymous form in another tab no longer validates once
        // this browser is signed in, and that visitor only needs to reach the target.
        if (IsAuthenticated(context))
            return Results.LocalRedirect(returnUrl);

        if (!await antiforgery.IsRequestValidAsync(context))
            return Results.LocalRedirect("/login?error=expired");

        string username = form["username"].ToString();
        string password = form["password"].ToString();

        if (username.Length > CleanarrAuthConfiguration.MaximumUsernameLength ||
            password.Length > AdminPasswordHash.MaximumPasswordLength ||
            !credentials.Verify(username, password))
        {
            loggerFactory
                .CreateLogger(typeof(AccountEndpoints))
                .LogWarning("A login attempt failed.");

            return Results.LocalRedirect($"/login?error=invalid&returnUrl={Uri.EscapeDataString(returnUrl)}");
        }

        var principal = sessions.CreatePrincipal(username);

        await context.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme,
            principal,
            new()
            {
                IsPersistent = false,
                ExpiresUtc = AdminSessions.ExpiresUtc(principal),
            });

        return Results.LocalRedirect(returnUrl);
    }

    private static async Task<IResult> LogoutAsync(
        HttpContext context,
        IAntiforgery antiforgery,
        AdminSessions sessions)
    {
        // Otherwise anyone on the network could end the admin's sessions with a token from the public login form.
        if (!IsAuthenticated(context))
            return Results.LocalRedirect(LoginPath);

        if (await TryReadFormAsync(context) is null || !await antiforgery.IsRequestValidAsync(context))
            return Results.LocalRedirect(Root);

        sessions.RevokeAll();
        await context.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);

        return Results.LocalRedirect(LoginPath);
    }

    private static bool IsAuthenticated(HttpContext context) =>
        context.User.Identity?.IsAuthenticated == true;

    private static async Task<IFormCollection?> TryReadFormAsync(HttpContext context)
    {
        if (!context.Request.HasFormContentType)
            return null;

        try
        {
            return await context.Request.ReadFormAsync(context.RequestAborted);
        }
        catch (Exception exception) when (exception is InvalidDataException or BadHttpRequestException or IOException)
        {
            return null;
        }
    }
}
