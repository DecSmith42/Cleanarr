namespace Cleanarr.E2EHost.Fakes;

/// <summary>
///     A deterministic, in-memory <see cref="ISeerrClient" /> used only by the E2E host. It never makes a network call.
///     It returns a fixed status and an empty request history, or throws the caller-supplied exception for status and
///     for history separately. Each history call is recorded with its <c>since</c> value.
/// </summary>
public sealed class FakeSeerrClient(
    DateTimeOffset utcNow,
    SeerrServerStatus status,
    Exception? statusException = null,
    Exception? historyException = null,
    TimeSpan delay = default
) : ISeerrClient
{
    private readonly ConcurrentQueue<DateTimeOffset?> _historyCalls = new();

    /// <summary>The <c>since</c> value of every history call, in call order.</summary>
    public IReadOnlyList<DateTimeOffset?> HistoryCalls => _historyCalls.ToArray();

    public bool IsConfigured => true;

    public async Task<SeerrServerStatus> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        await DelayAsync(cancellationToken)
            .ConfigureAwait(false);

        if (statusException is not null)
            throw statusException;

        return status;
    }

    public async Task<SeerrRequestHistory> GetRequestHistoryAsync(
        DateTimeOffset? since,
        CancellationToken cancellationToken = default)
    {
        _historyCalls.Enqueue(since);

        await DelayAsync(cancellationToken)
            .ConfigureAwait(false);

        if (historyException is not null)
            throw historyException;

        return new([], utcNow, since?.ToUniversalTime());
    }

    private async Task DelayAsync(CancellationToken cancellationToken)
    {
        if (delay > TimeSpan.Zero)
            await Task
                .Delay(delay, cancellationToken)
                .ConfigureAwait(false);

        cancellationToken.ThrowIfCancellationRequested();
    }
}
