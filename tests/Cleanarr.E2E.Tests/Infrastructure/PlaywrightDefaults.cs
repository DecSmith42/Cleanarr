using System.Runtime.CompilerServices;
using Microsoft.Playwright;

namespace Cleanarr.E2E.Tests.Infrastructure;

/// <summary>
///     Applies the repository-wide Playwright defaults exactly once per test process. Timeouts are
///     deliberately generous: the <c>Loading</c> scenario deliberately delays its fake integration clients
///     so loading states are observable, and retrying assertions must outlive those delays.
/// </summary>
internal static class PlaywrightDefaults
{
    [ModuleInitializer]
    internal static void Initialize() =>
        Assertions.SetDefaultExpectTimeout(E2EOptions.Current.ExpectTimeoutMilliseconds);
}
