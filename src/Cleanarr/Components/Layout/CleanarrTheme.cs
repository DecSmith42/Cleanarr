using MudBlazor;

namespace Cleanarr.Components.Layout;

/// <summary>
///     The application's MudBlazor theme: an indigo Material 3 palette for light and dark mode, bundled Plus Jakarta Sans
///     headings with Inter body text, and the shared shape defaults.
/// </summary>
/// <remarks>
///     The static pages (<c>/login</c> and <c>/Error</c>) have no circuit and no MudBlazor provider, so
///     <c>wwwroot/app.css</c> repeats the background, surface, text and primary colours as <c>--cleanarr-auth-*</c>
///     variables, and <c>App.razor</c> repeats the dark background and text colours for the first paint. Change all three
///     together.
/// </remarks>
public static class CleanarrTheme
{
    private const string HeadingFont = "Plus Jakarta Sans";
    private const string BodyFont = "Inter";

    private static readonly string[] HeadingFamily = [HeadingFont, BodyFont, "system-ui", "sans-serif"];
    private static readonly string[] BodyFamily = [BodyFont, "system-ui", "sans-serif"];

    /// <summary>The theme instance shared by every circuit.</summary>
    public static MudTheme Theme { get; } = new()
    {
        PaletteLight = new PaletteLight
        {
            Primary = "#4F46E5",
            PrimaryContrastText = "#FFFFFF",
            Secondary = "#5D5C72",
            SecondaryContrastText = "#FFFFFF",
            Tertiary = "#9C3F6B",
            TertiaryContrastText = "#FFFFFF",
            Info = "#2F5BD3",
            InfoContrastText = "#FFFFFF",
            Success = "#1B7F3B",
            SuccessContrastText = "#FFFFFF",
            Warning = "#A35F00",
            WarningContrastText = "#FFFFFF",
            Error = "#BA1A1A",
            ErrorContrastText = "#FFFFFF",
            Background = "#FCF8FF",
            Surface = "#FFFFFF",
            AppbarBackground = "#4F46E5",
            AppbarText = "#FFFFFF",
            DrawerBackground = "#F6F2FC",
            DrawerText = "#47464F",
            DrawerIcon = "#47464F",
            TextPrimary = "#1C1B22",
            TextSecondary = "#47464F",
            ActionDefault = "#47464F",
            LinesDefault = "#C9C4D6",
            LinesInputs = "#787585",
            TableLines = "#E4E0EC",
            TableHover = "#F0ECF7",
            Divider = "#E4E0EC",
        },
        PaletteDark = new PaletteDark
        {
            Primary = "#C3C0FF",
            PrimaryContrastText = "#23179A",
            Secondary = "#C8C5DD",
            SecondaryContrastText = "#2F2F42",
            Tertiary = "#FFAFD3",
            TertiaryContrastText = "#5E1140",
            Info = "#AEC6FF",
            InfoContrastText = "#0A2A6B",
            Success = "#7DDB96",
            SuccessContrastText = "#00391A",
            Warning = "#F2C14E",
            WarningContrastText = "#3F2E00",
            Error = "#FFB4AB",
            ErrorContrastText = "#690005",
            Background = "#131218",
            Surface = "#1C1B22",
            AppbarBackground = "#2A2589",
            AppbarText = "#E2DFFF",
            DrawerBackground = "#1C1B22",
            DrawerText = "#C9C4D6",
            DrawerIcon = "#C9C4D6",
            TextPrimary = "#E5E1EB",
            TextSecondary = "#C9C4D6",
            ActionDefault = "#C9C4D6",
            LinesDefault = "#47464F",
            LinesInputs = "#928F9E",
            TableLines = "#36353D",
            TableHover = "#27262F",
            Divider = "#36353D",
        },
        Typography = new Typography
        {
            Default = new DefaultTypography
            {
                FontFamily = BodyFamily,
            },
            H1 = new H1Typography
            {
                FontFamily = HeadingFamily,
                FontWeight = "800",
                FontSize = "3rem",
                LineHeight = "1.15",
                LetterSpacing = "-0.025em",
            },
            H2 = new H2Typography
            {
                FontFamily = HeadingFamily,
                FontWeight = "800",
                FontSize = "2.5rem",
                LineHeight = "1.2",
                LetterSpacing = "-0.025em",
            },
            // Page titles use h3.
            H3 = new H3Typography
            {
                FontFamily = HeadingFamily,
                FontWeight = "800",
                FontSize = "2.125rem",
                LineHeight = "1.25",
                LetterSpacing = "-0.02em",
            },
            H4 = new H4Typography
            {
                FontFamily = HeadingFamily,
                FontWeight = "800",
                FontSize = "1.75rem",
                LineHeight = "1.3",
                LetterSpacing = "-0.015em",
            },
            H5 = new H5Typography
            {
                FontFamily = HeadingFamily,
                FontWeight = "700",
                FontSize = "1.375rem",
                LineHeight = "1.35",
                LetterSpacing = "-0.01em",
            },
            H6 = new H6Typography
            {
                FontFamily = HeadingFamily,
                FontWeight = "700",
                FontSize = "1.125rem",
                LineHeight = "1.4",
                LetterSpacing = "-0.005em",
            },
            Subtitle1 = new Subtitle1Typography
            {
                FontFamily = BodyFamily,
                FontWeight = "500",
                FontSize = "1rem",
                LineHeight = "1.5",
            },
            Subtitle2 = new Subtitle2Typography
            {
                FontFamily = BodyFamily,
                FontWeight = "600",
                FontSize = "0.875rem",
                LineHeight = "1.45",
            },
            Body1 = new Body1Typography
            {
                FontFamily = BodyFamily,
                FontWeight = "400",
                FontSize = "1rem",
                LineHeight = "1.5",
            },
            Body2 = new Body2Typography
            {
                FontFamily = BodyFamily,
                FontWeight = "400",
                FontSize = "0.875rem",
                LineHeight = "1.45",
            },
            Button = new ButtonTypography
            {
                FontFamily = BodyFamily,
                FontWeight = "600",
                FontSize = "0.875rem",
                LineHeight = "1.75",
                LetterSpacing = "0.01em",
                TextTransform = "none",
            },
            Caption = new CaptionTypography
            {
                FontFamily = BodyFamily,
                FontWeight = "400",
                FontSize = "0.75rem",
                LineHeight = "1.4",
            },
            Overline = new OverlineTypography
            {
                FontFamily = BodyFamily,
                FontWeight = "700",
                FontSize = "0.6875rem",
                LineHeight = "1.6",
                LetterSpacing = "0.08em",
                TextTransform = "uppercase",
            },
        },
        LayoutProperties = new LayoutProperties
        {
            DefaultBorderRadius = "12px",
            DrawerWidthLeft = "272px",
        },
    };
}
