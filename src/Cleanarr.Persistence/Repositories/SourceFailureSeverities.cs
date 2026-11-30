namespace Cleanarr.Persistence.Repositories;

/// <summary>Reads a stored X3 severity. Anything that is not a known name reads as <c>Blocking</c>, never lower.</summary>
internal static class SourceFailureSeverities
{
    public static SourceFailureSeverity Parse(string stored) =>
        Enum.TryParse<SourceFailureSeverity>(stored, false, out var severity) && Enum.IsDefined(severity)
            ? severity
            : SourceFailureSeverity.Blocking;
}
