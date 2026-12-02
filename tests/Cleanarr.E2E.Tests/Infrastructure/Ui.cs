using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Cleanarr.E2E.Tests.Infrastructure;

/// <summary>The direction a MudBlazor table column is expected to be sorted in after a click.</summary>
internal enum SortOrder
{
    /// <summary>Smallest value first.</summary>
    Ascending,

    /// <summary>Largest value first.</summary>
    Descending,
}

/// <summary>
///     Locators and interactions expressed against Cleanarr's accessible surface (roles, accessible names,
///     and the few stable <c>data-testid</c> hooks the components already publish) rather than against
///     MudBlazor's generated class names, so a component upgrade does not silently break the suite.
/// </summary>
internal static class Ui
{
    /// <summary>The application bar's navigation toggle.</summary>
    public static ILocator DrawerToggle(IPage page) =>
        page.GetByTestId("nav-drawer-toggle");

    /// <summary>The primary navigation drawer.</summary>
    public static ILocator NavigationDrawer(IPage page) =>
        page.Locator("#primary-navigation-drawer");

    /// <summary>The primary navigation menu.</summary>
    public static ILocator NavigationMenu(IPage page) =>
        page.GetByTestId("primary-navigation");

    /// <summary>A primary navigation link by its accessible name.</summary>
    public static ILocator NavigationLink(IPage page, string name) =>
        NavigationMenu(page)
            .GetByRole(AriaRole.Link,
                new()
                {
                    Name = name,
                    Exact = true,
                });

    /// <summary>
    ///     A tab header, such as one of the settings page tabs, by its accessible name. Hidden headers count too: a phone
    ///     hides the settings tab bar but keeps its selection state.
    /// </summary>
    public static ILocator Tab(IPage page, string name) =>
        page.GetByRole(AriaRole.Tab,
            new()
            {
                Name = name,
                Exact = true,
                IncludeHidden = true,
            });

    /// <summary>
    ///     Opens the settings section named <paramref name="name" /> as a user would: by its tab, or on a phone, where
    ///     the tab bar is hidden, through the section select.
    /// </summary>
    public static async Task SelectTabAsync(IPage page, string name)
    {
        var tab = Tab(page, name);

        if (await tab.IsVisibleAsync())
        {
            await tab.ClickAsync();

            return;
        }

        await page.GetByTestId("settings-section-select").ClickAsync();
        await page.GetByRole(AriaRole.Option, new() { Name = name, Exact = true }).ClickAsync();
    }

    /// <summary>A page heading by its text.</summary>
    public static ILocator Heading(IPage page, string text) =>
        page.GetByRole(AriaRole.Heading,
            new()
            {
                Name = text,
                Exact = true,
            });

    /// <summary>A button by its accessible name.</summary>
    public static ILocator Button(IPage page, string name) =>
        page.GetByRole(AriaRole.Button,
            new()
            {
                Name = name,
                Exact = true,
            });

    /// <summary>The indeterminate progress indicator Cleanarr renders while a page or run is working.</summary>
    public static ILocator ProgressIndicator(IPage page) =>
        page.GetByRole(AriaRole.Progressbar);

    /// <summary>
    ///     All cells in a table that belong to <paramref name="columnLabel" />. Counting a labelled column
    ///     is how row counts are asserted: it does not depend on how MudBlazor wraps a row template, and it
    ///     works identically at the desktop and the stacked mobile breakpoint.
    /// </summary>
    public static ILocator CellsFor(ILocator table, string columnLabel) =>
        table.Locator($"td[data-label=\"{columnLabel}\"]");

    /// <summary>
    ///     The ranking table's expand/collapse toggle for a specific movie, matched through the
    ///     <c>aria-controls</c> relationship the page already publishes rather than a row index, so the
    ///     locator is independent of the table's current sort order.
    /// </summary>
    public static ILocator RankingRowToggle(IPage page, int tmdbId) =>
        page.Locator($"[aria-controls=\"{RankingRowDetailsId(tmdbId)}\"]");

    /// <summary>The ranking table's expanded detail row for a specific movie.</summary>
    public static ILocator RankingRowDetails(IPage page, int tmdbId) =>
        page.Locator($"#{RankingRowDetailsId(tmdbId)}");

    /// <summary>Expands a ranking row and waits for its detail row to be shown.</summary>
    public static async Task<ILocator> ExpandRankingRowAsync(IPage page, int tmdbId)
    {
        var toggle = RankingRowToggle(page, tmdbId);

        await Expect(toggle)
            .ToBeVisibleAsync();

        await Expect(toggle)
            .ToHaveAttributeAsync("aria-label", $"Expand details for TMDb #{tmdbId}");

        await toggle.ClickAsync();

        await Expect(toggle)
            .ToHaveAttributeAsync("aria-expanded", "true");

        var details = RankingRowDetails(page, tmdbId);

        await Expect(details)
            .ToBeVisibleAsync();

        return details;
    }

    private static string RankingRowDetailsId(int tmdbId) =>
        $"ranking-row-details-{tmdbId.ToString(CultureInfo.InvariantCulture)}";

    /// <summary>
    ///     Makes the primary navigation usable at the current viewport. On mobile MudBlazor's responsive
    ///     drawer starts closed, so the app bar toggle is used first; on desktop the drawer is already open
    ///     and nothing is clicked.
    /// </summary>
    public static async Task OpenNavigationAsync(IPage page)
    {
        var toggle = DrawerToggle(page);

        await Expect(toggle)
            .ToBeVisibleAsync();

        if (await IsDrawerOpenAsync(page))
            return;

        await toggle.ClickAsync();

        await Expect(NavigationDrawer(page))
            .Not
            .ToHaveClassAsync(ClosedDrawerPattern());

        await Expect(NavigationMenu(page))
            .ToBeVisibleAsync();
    }

    /// <summary>Opens the navigation, follows <paramref name="linkName" />, and waits for the new route.</summary>
    public static async Task NavigateAsync(IPage page, string linkName, string expectedRoute, string expectedHeading)
    {
        await OpenNavigationAsync(page);

        var link = NavigationLink(page, linkName);

        await Expect(link)
            .ToBeVisibleAsync();

        await link.ClickAsync();

        await Expect(page)
            .ToHaveURLAsync(new Regex($"{Regex.Escape(expectedRoute)}/?$"));

        await Expect(Heading(page, expectedHeading))
            .ToBeVisibleAsync();
    }

    /// <summary>
    ///     Clicks a MudBlazor sort label by its exact column header text and waits until the table reports
    ///     the expected direction. Waiting on the header's own state is what makes the following row reads
    ///     safe: the sort indicator and the re-ordered rows arrive in the same Blazor render batch, so
    ///     there is no window in which a test could read the previous row order.
    /// </summary>
    public static async Task SortByAsync(ILocator table, string columnHeader, SortOrder order = SortOrder.Ascending)
    {
        var sortLabel = table.Locator(".mud-table-sort-label",
            new()
            {
                HasTextRegex = ExactTextPattern(columnHeader),
            });

        await Expect(sortLabel)
            .ToBeVisibleAsync();

        await sortLabel.ClickAsync();

        var expected = order == SortOrder.Ascending
            ? "mud-direction-asc"
            : "mud-direction-desc";

        await Expect(sortLabel.Locator(".mud-table-sort-label-icon"))
            .ToHaveClassAsync(new Regex(expected));
    }

    /// <summary>
    ///     Fills a MudBlazor input and commits the value. MudBlazor's default (non-immediate) binding only
    ///     updates on change, so the field is blurred explicitly instead of waiting for a debounce.
    /// </summary>
    /// <remarks>
    ///     For a numeric field, this then waits until the server reports the committed value through
    ///     <c>aria-valuenow</c>, which MudBlazor renders from the bound value. Without that wait the next action can
    ///     overlap the round trip, and a field with a <c>Format</c> rewrites its text on blur, which once lost a filled
    ///     value on a slow CI runner. Pass <paramref name="committedValue" /> when the field changes what was typed,
    ///     for example by clamping it to a minimum.
    /// </remarks>
    public static async Task FillFieldAsync(ILocator field, string value, string? committedValue = null)
    {
        await field.ClickAsync();
        await field.FillAsync(value);
        await field.PressAsync("Tab");

        if (await field.GetAttributeAsync("aria-valuenow") is not null)
            await Expect(field)
                .ToHaveAttributeAsync("aria-valuenow", committedValue ?? value);
    }

    /// <summary>Reads the trimmed text of every cell in <paramref name="cells" />.</summary>
    public static async Task<IReadOnlyList<string>> ReadCellTextsAsync(ILocator cells)
    {
        var texts = await cells.AllInnerTextsAsync();

        return [.. texts.Select(text => text.Trim())];
    }

    private static async Task<bool> IsDrawerOpenAsync(IPage page)
    {
        var classes = await NavigationDrawer(page)
                          .GetAttributeAsync("class") ??
                      string.Empty;

        return !classes.Contains("mud-drawer--closed", StringComparison.Ordinal) &&
               await NavigationMenu(page)
                   .IsVisibleAsync();
    }

    private static Regex ClosedDrawerPattern() =>
        new("mud-drawer--closed");

    private static Regex ExactTextPattern(string text) =>
        new($@"^\s*{Regex.Escape(text)}\s*$");
}
