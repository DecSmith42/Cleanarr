namespace Cleanarr.Application.Protection;

/// <summary>
///     Thrown when a deletion target no longer exists in Radarr or Sonarr, now belongs to other media, or lacks the
///     stable identity needed to verify it. Nothing has been deleted when this is thrown.
/// </summary>
public sealed class DeletionIdentityChangedException(string message) : InvalidOperationException(message);
