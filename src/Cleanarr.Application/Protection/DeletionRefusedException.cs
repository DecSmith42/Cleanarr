namespace Cleanarr.Application.Protection;

/// <summary>
///     Thrown when execution-time revalidation finds that a deletion target is currently protected or ineligible,
///     or that the data needed to prove otherwise is missing or stale. Nothing has been deleted when this is thrown.
/// </summary>
public sealed class DeletionRefusedException : InvalidOperationException
{
    public DeletionRefusedException(IReadOnlyList<string> reasons)
        : base(BuildMessage(reasons))
    {
        Reasons = reasons;
    }

    /// <summary>The current eligibility, protection, or data-availability findings that vetoed the deletion.</summary>
    public IReadOnlyList<string> Reasons { get; }

    private static string BuildMessage(IReadOnlyList<string> reasons)
    {
        ArgumentNullException.ThrowIfNull(reasons);

        if (reasons.Count == 0)
            throw new ArgumentException("At least one reason is required to refuse a deletion.", nameof(reasons));

        return $"Deletion refused; nothing was deleted. {string.Join(" ", reasons)}";
    }
}
