namespace Cleanarr.Application.Deletion;

/// <summary>
///     Thrown when the write-ahead audit entry for a revalidated deletion cannot be saved. The DELETE request was
///     never sent, so nothing has been deleted.
/// </summary>
public sealed class DeletionAuditUnavailableException(Exception innerException)
    : InvalidOperationException(
        "The deletion audit record could not be saved, so the deletion was not sent; nothing was deleted.",
        innerException);
