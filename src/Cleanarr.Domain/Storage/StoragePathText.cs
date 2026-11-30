namespace Cleanarr.Domain.Storage;

/// <summary>Which path syntax a configured prefix or an item path uses. Paths of different styles never match.</summary>
public enum StoragePathStyle
{
    /// <summary>A drive-letter path such as <c>D:\Media</c> or a UNC path such as <c>\\nas.example\media</c>.</summary>
    Windows,

    /// <summary>A path that starts with <c>/</c>.</summary>
    Posix,
}

/// <summary>
///     A path string parsed into its style and normalized segments, with no I/O. Windows-style paths treat <c>/</c> and
///     <c>\</c> alike and compare case-insensitively; POSIX paths compare ordinally. Runs of separators collapse and a
///     trailing separator is ignored. Empty, relative, and dot-segment paths and paths containing a NUL or a control
///     character are refused, because nothing here resolves or normalizes beyond these rules.
/// </summary>
internal sealed class StoragePathText
{
    /// <summary>The first segment of a UNC path. It cannot collide with a real segment, which never holds a separator.</summary>
    private const string UncRoot = @"\\";

    private StoragePathText(StoragePathStyle style, IReadOnlyList<string> segments)
    {
        Style = style;
        Segments = segments;
        Canonical = BuildCanonical(style, segments);
    }

    public StoragePathStyle Style { get; }

    /// <summary>
    ///     The normalized segments. A Windows path starts with its drive (<c>D:</c>) or the UNC marker; a POSIX path's
    ///     root contributes no segment, so <c>/</c> alone has none.
    /// </summary>
    public IReadOnlyList<string> Segments { get; }

    /// <summary>
    ///     One spelling per path: Windows paths upper-cased with <c>\</c> separators, POSIX paths with <c>/</c>.
    ///     Two paths that match each other exactly have equal canonical text.
    /// </summary>
    public string Canonical { get; }

    public StringComparison Comparison =>
        Style == StoragePathStyle.Windows
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

    public static bool TryParse(string? value, out StoragePathText? path)
    {
        path = null;

        if (string.IsNullOrEmpty(value) || value.Any(char.IsControl))
            return false;

        StoragePathStyle style;
        List<string> segments;

        if (value.StartsWith(UncRoot, StringComparison.Ordinal))
        {
            style = StoragePathStyle.Windows;
            segments = [UncRoot, .. Split(value[2..], '\\', '/')];

            // A UNC path needs at least a server.
            if (segments.Count < 2)
                return false;
        }
        else if (IsDriveRooted(value))
        {
            style = StoragePathStyle.Windows;
            segments = [value[..2], .. Split(value[3..], '\\', '/')];
        }
        else if (value[0] == '/')
        {
            style = StoragePathStyle.Posix;
            segments = Split(value, '/');
        }
        else
        {
            return false;
        }

        if (segments.Any(segment => segment is "." or ".."))
            return false;

        path = new(style, segments);

        return true;
    }

    /// <summary>Whether <paramref name="other" /> is this path or lies under it, by whole segments.</summary>
    public bool Contains(StoragePathText other)
    {
        ArgumentNullException.ThrowIfNull(other);

        if (other.Style != Style || other.Segments.Count < Segments.Count)
            return false;

        for (var i = 0; i < Segments.Count; i++)
            if (!string.Equals(Segments[i], other.Segments[i], Comparison))
                return false;

        return true;
    }

    private static bool IsDriveRooted(string value) =>
        value.Length >= 3 && char.IsAsciiLetter(value[0]) && value[1] == ':' && value[2] is '\\' or '/';

    private static List<string> Split(string value, params char[] separators) =>
        [.. value.Split(separators, StringSplitOptions.RemoveEmptyEntries)];

    private static string BuildCanonical(StoragePathStyle style, IReadOnlyList<string> segments)
    {
        if (style == StoragePathStyle.Posix)
            return "/" + string.Join('/', segments);

        var upper = segments
            .Select(segment => segment.ToUpperInvariant())
            .ToList();

        return upper[0] == UncRoot
            ? UncRoot + string.Join('\\', upper.Skip(1))
            : upper[0] + @"\" + string.Join('\\', upper.Skip(1));
    }
}
