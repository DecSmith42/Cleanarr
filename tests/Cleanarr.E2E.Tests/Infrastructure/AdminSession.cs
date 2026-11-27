using System.Runtime.CompilerServices;
using Cleanarr.E2EHost;
using Microsoft.Playwright;

namespace Cleanarr.E2E.Tests.Infrastructure;

/// <summary>
///     Signs in once per host through the real login form and caches the resulting browser storage state for that
///     host's sessions. The sign-in uses its own untraced context, so no trace or diagnostic ever sees the password.
/// </summary>
internal static class AdminSession
{
    private static readonly ConditionalWeakTable<CleanarrE2EHost, Task<string>> StorageStates = new();

    /// <summary>Gets the signed-in storage state for <paramref name="host" />, signing in on first use.</summary>
    public static Task<string> GetStorageStateAsync(IBrowser browser, CleanarrE2EHost host)
    {
        ArgumentNullException.ThrowIfNull(browser);
        ArgumentNullException.ThrowIfNull(host);

        return StorageStates.GetValue(host, key => SignInAsync(browser, key));
    }

    private static async Task<string> SignInAsync(IBrowser browser, CleanarrE2EHost host)
    {
        var context = await browser
            .NewContextAsync(new()
            {
                BaseURL = host.BaseAddress.ToString(),
            })
            .ConfigureAwait(false);

        try
        {
            var page = await context
                .NewPageAsync()
                .ConfigureAwait(false);

            await page
                .GotoAsync(AppRoutes.Login)
                .ConfigureAwait(false);

            await page
                .GetByTestId("login-username")
                .FillAsync(host.AdminUsername)
                .ConfigureAwait(false);

            await page
                .GetByTestId("login-password")
                .FillAsync(host.AdminPassword)
                .ConfigureAwait(false);

            await page
                .GetByTestId("login-submit")
                .ClickAsync()
                .ConfigureAwait(false);

            await page
                .WaitForURLAsync(new Uri(host.BaseAddress, AppRoutes.Home).ToString())
                .ConfigureAwait(false);

            return await context
                .StorageStateAsync()
                .ConfigureAwait(false);
        }
        finally
        {
            await context
                .CloseAsync()
                .ConfigureAwait(false);
        }
    }
}
