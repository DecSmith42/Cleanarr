namespace Cleanarr.Application.Deletion;

/// <summary>
///     Confirms that the operator who requested a deletion still has an active session. There is deliberately no
///     default implementation in this project, so a host that forgets to supply one fails at dependency resolution
///     rather than deleting without the check.
/// </summary>
public interface IDeletionSessionGate
{
    /// <summary>
    ///     Completes only when the session is active. Throws
    ///     <see cref="Cleanarr.Application.Protection.DeletionRefusedException" /> when it has ended or cannot be
    ///     verified.
    /// </summary>
    Task EnsureActiveAsync(CancellationToken cancellationToken);
}
