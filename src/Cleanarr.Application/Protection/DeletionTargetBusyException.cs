namespace Cleanarr.Application.Protection;

/// <summary>
///     Thrown when another deletion attempt on the same target held its lock for longer than the wait allows. It is a
///     refusal with nothing sent, not a veto: the target was not revalidated.
/// </summary>
public sealed class DeletionTargetBusyException()
    : DeletionRefusedException([BusyReason])
{
    /// <summary>The fixed refusal reason.</summary>
    public const string BusyReason = "Another deletion of this item is in progress.";
}
