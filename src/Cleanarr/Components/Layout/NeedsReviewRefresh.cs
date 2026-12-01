namespace Cleanarr.Components.Layout;

/// <summary>
///     Lets a page ask the layout's <see cref="NeedsReviewBanner" /> to read the unresolved deletion attempts again,
///     for example after a review. <see cref="MainLayout" /> cascades one instance per circuit.
/// </summary>
public sealed class NeedsReviewRefresh
{
    private Func<Task>? _handler;

    /// <summary>Asks the banner to refresh. Does nothing when no banner is listening.</summary>
    public Task RequestAsync() =>
        _handler?.Invoke() ?? Task.CompletedTask;

    internal void Attach(Func<Task> handler) =>
        _handler = handler;

    internal void Detach(Func<Task> handler)
    {
        if (_handler == handler)
            _handler = null;
    }
}
