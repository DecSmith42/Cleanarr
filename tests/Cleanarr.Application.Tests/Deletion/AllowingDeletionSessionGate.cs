using Cleanarr.Application.Deletion;

namespace Cleanarr.Application.Tests.Deletion;

/// <summary>A session gate that always passes, for tests about everything else a deletion goes through.</summary>
internal sealed class AllowingDeletionSessionGate : IDeletionSessionGate
{
    public Task EnsureActiveAsync(CancellationToken cancellationToken) =>
        Task.CompletedTask;
}
