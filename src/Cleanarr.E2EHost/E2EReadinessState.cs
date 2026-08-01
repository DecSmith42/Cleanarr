namespace Cleanarr.E2EHost;

/// <summary>
///     Tracks whether the current scenario has finished seeding. Backs the <c>/_e2e/ready</c> endpoint so
///     a caller (e.g. an xUnit fixture) can poll until the host's synthetic data is fully in place before
///     driving the UI.
/// </summary>
internal sealed class E2EReadinessState
{
    private volatile bool _isReady;

    public bool IsReady => _isReady;

    public void MarkReady() =>
        _isReady = true;
}
