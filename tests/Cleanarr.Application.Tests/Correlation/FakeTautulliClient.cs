using Cleanarr.Tautulli;

namespace Cleanarr.Application.Tests.Correlation;

/// <summary>
///     Hand-written <see cref="ITautulliClient" /> test double that records call counts/order and
///     lets each test configure a per-rating-key metadata result, failure, or custom handler.
/// </summary>
public sealed class FakeTautulliClient : ITautulliClient
{
    private readonly List<int> _callsInOrder = [];
    private readonly Dictionary<int, Func<CancellationToken, Task<TautulliMovieMetadata>>> _handlers = new();
    private readonly Lock _lock = new();
    private int _callCount;

    public int CallCount => _callCount;

    public IReadOnlyList<int> CallsInOrder
    {
        get
        {
            lock (_lock)
            {
                return [.. _callsInOrder];
            }
        }
    }

    public Task<IReadOnlyList<TautulliEpisodeHistoryRecord>> GetEpisodeHistoryAsync(
        DateTimeOffset since,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<TautulliUser>> GetUsersAsync(CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<TautulliChildMetadata>> GetChildrenMetadataAsync(
        int ratingKey,
        TautulliChildrenParent parent,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("Children metadata is not used by this fake yet.");

    public Task<IReadOnlyList<TautulliActivitySession>> GetActivityAsync(
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<TautulliShowMetadata> GetShowMetadataAsync(
        int ratingKey,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<TautulliInfo> GetTautulliInfoAsync(CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("Not needed for correlation tests.");

    /// <summary>Movie history returned by <see cref="GetMovieHistoryAsync" />, for watch-aggregation tests.</summary>
    public IReadOnlyList<TautulliHistoryRecord> MovieHistory { get; set; } = [];

    public Task<IReadOnlyList<TautulliHistoryRecord>> GetMovieHistoryAsync(
        DateOnly after,
        DateOnly before,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(MovieHistory);

    public Task<TautulliMovieMetadata> GetMovieMetadataAsync(
        int ratingKey,
        CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _callCount);

        lock (_lock)
        {
            _callsInOrder.Add(ratingKey);
        }

        if (!_handlers.TryGetValue(ratingKey, out var handler))
            throw new InvalidOperationException($"No fake metadata configured for rating key {ratingKey}.");

        return handler(cancellationToken);
    }

    public void SetMetadata(int ratingKey, TautulliMovieMetadata metadata) =>
        _handlers[ratingKey] = _ => Task.FromResult(metadata);

    public void SetFailure(int ratingKey, Exception exception) =>
        _handlers[ratingKey] = _ => Task.FromException<TautulliMovieMetadata>(exception);

    public void SetHandler(int ratingKey, Func<CancellationToken, Task<TautulliMovieMetadata>> handler) =>
        _handlers[ratingKey] = handler;
}
