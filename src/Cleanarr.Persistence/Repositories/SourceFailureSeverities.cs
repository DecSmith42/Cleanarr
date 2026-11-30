namespace Cleanarr.Persistence.Repositories;

/// <summary>
///     Reads a stored X3 severity. Only the exact name <c>Informational</c> reads as informational; anything else,
///     including numbers, combined names, other casing and blanks, reads as <c>Blocking</c>, never lower.
/// </summary>
internal static class SourceFailureSeverities
{
    public static SourceFailureSeverity Parse(string stored) =>
        string.Equals(stored, nameof(SourceFailureSeverity.Informational), StringComparison.Ordinal)
            ? SourceFailureSeverity.Informational
            : SourceFailureSeverity.Blocking;
}
