namespace Cleanarr.Notifications;

/// <summary>
///     Composes the plain-text message both channels send (design 10 section 7.4): the Telegram <c>text</c> and the
///     webhook body's <c>text</c> field. Plain text, so nothing needs escaping and a cut can never split markup.
/// </summary>
public static class NotificationTextFormatter
{
    /// <summary>The cap on the whole text, in UTF-16 code units, well under Telegram's 4,096 limit.</summary>
    public const int MaximumLength = 3500;

    /// <summary>The most titles one run lists.</summary>
    public const int MaximumTitles = 10;

    /// <summary>The longest a title is kept, in UTF-16 code units.</summary>
    public const int MaximumTitleLength = 100;

    /// <summary>Whether any run the message carries is latched (design 08 D17).</summary>
    public static bool IsLatched(NotificationMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);

        return message.Runs?.Any(static run => run.Latched) == true;
    }

    /// <summary>
    ///     Whether Telegram sends the message silently (section 9): dry-run results, a test, or a digest of dry-run
    ///     results only, and never a message that carries a latched run.
    /// </summary>
    public static bool IsSilent(NotificationMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);

        if (IsLatched(message))
            return false;

        return message.Kind switch
        {
            NotificationKind.DryRunResults or NotificationKind.Test => true,
            NotificationKind.Digest => message.Digest is { Count: > 0 } lines &&
                                       lines.All(static line => line.Kind == NotificationKind.DryRunResults),
            _ => false,
        };
    }

    /// <summary>Composes the message text, at most <see cref="MaximumLength" /> UTF-16 code units.</summary>
    public static string Format(NotificationMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);

        var heading = message.Kind == NotificationKind.Digest
            ? DigestHeading(message.Digest)
            : NotificationText.Heading(message.Kind);

        var first = IsLatched(message)
            ? NotificationText.LatchedLine
            : heading;

        var body = new List<string>();

        if (IsLatched(message))
            body.Add(heading);

        foreach (var run in message.Runs ?? [])
            AddRun(body, run);

        if (message.Control is { } control)
            body.Add(string.Create(CultureInfo.InvariantCulture,
                $"{(control.Paused ? "Paused" : "Resumed")} at {Time(control.ChangedUtc)}"));

        foreach (var unresolved in message.Unresolved ?? [])
            body.Add(string.Create(CultureInfo.InvariantCulture,
                $"{NotificationText.Library(unresolved.Library)}: {unresolved.Pending} pending, {unresolved.Incomplete} incomplete, {unresolved.FailedAfterSending} failed after sending; oldest {Age(unresolved.OldestAge)} old"));

        foreach (var line in message.Digest ?? [])
            body.Add(string.Create(CultureInfo.InvariantCulture,
                $"{line.Count} {NotificationText.KindName(line.Kind)} since {Time(line.EarliestUtc)}"));

        var last = message.Kind == NotificationKind.Test
            ? null
            : message.Link?.AbsoluteUri ?? NotificationText.PageName(message.Kind);

        return Fit(first, body, last, NotificationText.PageName(message.Kind));
    }

    private static void AddRun(List<string> body, RunSummary run)
    {
        var line = $"{NotificationText.Library(run.Library)} {NotificationText.Mode(run.Mode)}: {NotificationText.Status(run.Status)}";

        if (run.StopReason is { } reason)
            line += $" ({NotificationText.StopReason(reason)})";

        body.Add(line);

        var counts = Counts(run.Counts);

        if (counts.Length > 0)
            body.Add(counts);

        var bytes = Bytes(run);

        if (bytes.Length > 0)
            body.Add(bytes);

        if (run.Titles is { Count: > 0 } titles)
        {
            foreach (var title in BoundTitles(titles))
                body.Add("- " + title);

            if (titles.Count > MaximumTitles)
                body.Add(string.Create(CultureInfo.InvariantCulture, $"and {titles.Count - MaximumTitles} more"));
        }

        if (run.Link is { } link)
            body.Add("Run: " + link.AbsoluteUri);
    }

    private static string Counts(RunOutcomeCounts counts)
    {
        var parts = new List<string>();

        Add(counts.Planned, "planned");
        Add(counts.Deleted, "deleted");
        Add(counts.WouldDelete, "would delete");
        Add(counts.Refused, "refused");
        Add(counts.WouldRefuse, "would refuse");
        Add(counts.IdentityChanged, "identity changed");
        Add(counts.WouldBeIdentityChanged, "identity would have changed");
        Add(counts.Failed, "failed");
        Add(counts.Busy, "busy");
        Add(counts.ExcludedAntiChurn, "excluded as already deleted once");
        Add(counts.NotAttempted, "not attempted");

        return string.Join(", ", parts);

        void Add(int count, string label)
        {
            if (count != 0)
                parts.Add(string.Create(CultureInfo.InvariantCulture, $"{count} {label}"));
        }
    }

    private static string Bytes(RunSummary run)
    {
        var parts = new List<string>();

        if (run.ExpectedBytes is { } expected)
            parts.Add($"expected to free {Size(expected)}");

        if (run.StartFreeBytes is { } start)
            parts.Add($"free space at start {Size(start)}");

        if (run.EndFreeBytes is { } end)
            parts.Add(run.Mode == AutomationMode.DryRun
                ? $"projected free space at end {Size(end)}"
                : $"free space at end {Size(end)}");

        if (run.TargetFreeBytes is { } target)
            parts.Add($"target {Size(target)}");

        return parts.Count == 0
            ? string.Empty
            : char.ToUpperInvariant(parts[0][0]) + string.Join(", ", parts)[1..];
    }

    private static string DigestHeading(IReadOnlyList<DigestLine>? lines)
    {
        if (lines is not { Count: > 0 })
            return NotificationText.Heading(NotificationKind.Digest);

        var count = lines.Sum(static line => line.Count);
        var earliest = lines.Min(static line => line.EarliestUtc);

        return string.Create(CultureInfo.InvariantCulture,
            $"{count} more automation {(count == 1 ? "event" : "events")} since {earliest.UtcDateTime:HH:mm} UTC");
    }

    /// <summary>
    ///     Joins the lines under the cap. When they do not fit, whole body lines go from the end and "and N more lines"
    ///     takes their place, keeping the first line and the last (the link or page name).
    /// </summary>
    private static string Fit(string first, List<string> body, string? last, string pageName)
    {
        var whole = Join(first, body, null, last);

        if (whole.Length <= MaximumLength)
            return whole;

        for (var kept = body.Count - 1; kept >= 0; kept--)
        {
            var more = string.Create(CultureInfo.InvariantCulture, $"and {body.Count - kept} more lines");
            var text = Join(first, body.GetRange(0, kept), more, last);

            if (text.Length <= MaximumLength)
                return text;
        }

        // Only reachable when the first and last lines alone exceed the cap, which only a very long link base can do.
        // A cut link would point somewhere else, so the page name takes its place.
        if (last is not null && last != pageName)
            return Fit(first, body, pageName, pageName);

        return Cut(Join(first, [], null, last), MaximumLength);
    }

    private static string Join(string first, IEnumerable<string> body, string? more, string? last)
    {
        var lines = new List<string> { first };
        lines.AddRange(body);

        if (more is not null)
            lines.Add(more);

        if (last is not null)
            lines.Add(last);

        return string.Join('\n', lines);
    }

    /// <summary>
    ///     The titles a channel may carry (section 7.2): at most <see cref="MaximumTitles" />, each on one line and cut
    ///     to <see cref="MaximumTitleLength" /> UTF-16 code units without splitting a surrogate pair. Both the text and
    ///     the webhook's structured body use this, so neither carries more.
    /// </summary>
    public static IReadOnlyList<string> BoundTitles(IReadOnlyList<string> titles)
    {
        ArgumentNullException.ThrowIfNull(titles);

        return titles
            .Take(MaximumTitles)
            .Select(CleanTitle)
            .ToList();
    }

    /// <summary>Keeps a title on one line and cuts it to <see cref="MaximumTitleLength" />.</summary>
    private static string CleanTitle(string title)
    {
        var builder = new StringBuilder(title.Length);

        foreach (var character in title)
            builder.Append(char.IsControl(character)
                ? ' '
                : character);

        return Cut(builder.ToString().Trim(), MaximumTitleLength);
    }

    /// <summary>Cuts to at most <paramref name="length" /> UTF-16 code units, never splitting a surrogate pair.</summary>
    internal static string Cut(string text, int length)
    {
        if (text.Length <= length)
            return text;

        var end = length;

        if (end > 0 && char.IsHighSurrogate(text[end - 1]))
            end--;

        return text[..end];
    }

    private static string Time(DateTimeOffset value) =>
        value.UtcDateTime.ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture);

    private static string Age(TimeSpan age)
    {
        if (age < TimeSpan.Zero)
            age = TimeSpan.Zero;

        return age.TotalDays >= 1
            ? string.Create(CultureInfo.InvariantCulture, $"{(int)age.TotalDays} d {age.Hours} h")
            : age.TotalHours >= 1
                ? string.Create(CultureInfo.InvariantCulture, $"{(int)age.TotalHours} h {age.Minutes} min")
                : string.Create(CultureInfo.InvariantCulture, $"{(int)age.TotalMinutes} min");
    }

    /// <summary>A byte figure in decimal units, as the rest of Cleanarr shows sizes.</summary>
    private static string Size(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB", "PB"];
        var value = (double)bytes;
        var unit = 0;

        while (Math.Abs(value) >= 1000 && unit < units.Length - 1)
        {
            value /= 1000;
            unit++;
        }

        return unit == 0
            ? string.Create(CultureInfo.InvariantCulture, $"{bytes} B")
            : string.Create(CultureInfo.InvariantCulture, $"{value:0.#} {units[unit]}");
    }
}
