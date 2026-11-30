using System.Diagnostics.CodeAnalysis;
using System.Text;

namespace Cleanarr.Application.Storage;

/// <summary>One mount from a Linux <c>/proc/self/mountinfo</c> table.</summary>
/// <param name="MountPoint">The decoded mount point, as <c>DriveInfo</c> reports it.</param>
/// <param name="Major">The major device number of the filesystem behind the mount.</param>
/// <param name="Minor">The minor device number of the filesystem behind the mount.</param>
/// <param name="FileSystemType">The filesystem type, such as <c>ext4</c> or <c>tmpfs</c>.</param>
public sealed record MountInfoEntry(string MountPoint, uint Major, uint Minor, string FileSystemType);

/// <summary>
///     Reads the Linux <c>/proc/self/mountinfo</c> format, so a mount point can be tied to the device number of the
///     filesystem behind it. Bind mounts of one filesystem share a device number, so they report one identity. The
///     parser is pure, so it is tested without a Linux host; the host source only reads the file.
/// </summary>
public static class MountInfoParser
{
    private const char FieldSeparator = ' ';
    private const string OptionalFieldsEnd = "-";
    private const char MountPointSeparator = '/';

    // Mount ID, parent ID, major:minor, root, mount point, and mount options come before the optional fields.
    private const int FixedFieldCount = 6;

    /// <summary>
    ///     Parses a mountinfo table into its mounts, in file order. A line that does not have the expected shape is
    ///     ignored rather than guessed at.
    /// </summary>
    public static IReadOnlyList<MountInfoEntry> Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        var entries = new List<MountInfoEntry>();

        foreach (var line in text.Split('\n'))
        {
            if (TryParseLine(line.TrimEnd('\r'), out var entry))
                entries.Add(entry);
        }

        return entries;
    }

    /// <summary>
    ///     Returns the identity of the filesystem mounted at <paramref name="mountPoint" />, as <c>dev:{major}:{minor}</c>,
    ///     or null when no mount matches. When several mounts are stacked on one mount point, the last one listed is the
    ///     one on top, and its device is the one that a path below that mount point reaches.
    /// </summary>
    public static string? FindIdentity(IReadOnlyList<MountInfoEntry> entries, string mountPoint)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(mountPoint);

        if (string.IsNullOrWhiteSpace(mountPoint))
            return null;

        var normalized = Normalize(mountPoint);

        var match = entries.LastOrDefault(entry => string.Equals(Normalize(entry.MountPoint),
            normalized,
            StringComparison.Ordinal));

        return match is null
            ? null
            : string.Create(CultureInfo.InvariantCulture, $"dev:{match.Major}:{match.Minor}");
    }

    private static bool TryParseLine(string line, [NotNullWhen(true)] out MountInfoEntry? entry)
    {
        entry = null;

        var fields = line.Split(FieldSeparator, StringSplitOptions.RemoveEmptyEntries);

        if (fields.Length < FixedFieldCount + 2)
            return false;

        // The optional fields have no fixed count, so the separator is found by scanning past the fixed fields.
        var separator = Array.IndexOf(fields, OptionalFieldsEnd, FixedFieldCount);

        if (separator < 0 || separator + 1 >= fields.Length)
            return false;

        if (!int.TryParse(fields[0], NumberStyles.None, CultureInfo.InvariantCulture, out _) ||
            !int.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture, out _) ||
            !TryParseDevice(fields[2], out var major, out var minor))
            return false;

        var mountPoint = Decode(fields[4]);

        if (mountPoint.Length == 0 || mountPoint[0] != MountPointSeparator)
            return false;

        entry = new(mountPoint, major, minor, Decode(fields[separator + 1]));

        return true;
    }

    private static bool TryParseDevice(string field, out uint major, out uint minor)
    {
        minor = 0;
        var colon = field.IndexOf(':', StringComparison.Ordinal);

        return uint.TryParse(field.AsSpan(0, Math.Max(colon, 0)),
                   NumberStyles.None,
                   CultureInfo.InvariantCulture,
                   out major) &&
               colon >= 0 &&
               uint.TryParse(field.AsSpan(colon + 1), NumberStyles.None, CultureInfo.InvariantCulture, out minor);
    }

    // The kernel writes a space, tab, newline, or backslash in a path as a backslash and three octal digits.
    private static string Decode(string field)
    {
        if (!field.Contains('\\', StringComparison.Ordinal))
            return field;

        var decoded = new StringBuilder(field.Length);

        for (var index = 0; index < field.Length; index++)
        {
            if (field[index] == '\\' &&
                index + 3 < field.Length &&
                IsOctal(field[index + 1]) &&
                IsOctal(field[index + 2]) &&
                IsOctal(field[index + 3]))
            {
                decoded.Append((char)(((field[index + 1] - '0') << 6) |
                                      ((field[index + 2] - '0') << 3) |
                                      (field[index + 3] - '0')));

                index += 3;
            }
            else
            {
                decoded.Append(field[index]);
            }
        }

        return decoded.ToString();
    }

    private static bool IsOctal(char character) => character is >= '0' and <= '7';

    private static string Normalize(string mountPoint)
    {
        var trimmed = mountPoint.TrimEnd(MountPointSeparator);

        return trimmed.Length == 0
            ? MountPointSeparator.ToString()
            : trimmed;
    }
}
