using Cleanarr.Application.Television;

namespace Cleanarr.Application.Automation;

/// <summary>
///     Sends one planned item's automated deletion through its management service's internal automated entry point,
///     and so through the shared revalidator and <see cref="DeletionAuditor" />. The runner calls it only in an execute
///     run, with that run's lease; a dry-run never calls it. Movies and TV have separate implementations.
/// </summary>
internal interface IAutomationExecutor
{
    AutomationLibrary Library { get; }

    Task<AutomatedAttemptResult> DeleteAsync(AutomationPreviewItem item, AutomationRunLease lease);
}

internal sealed class MovieAutomationExecutor(RadarrMovieManagementService service) : IAutomationExecutor
{
    public AutomationLibrary Library => AutomationLibrary.Movies;

    public Task<AutomatedAttemptResult> DeleteAsync(AutomationPreviewItem item, AutomationRunLease lease)
    {
        ArgumentNullException.ThrowIfNull(item);

        return service.DeleteMovieAutomatedAsync(item.ManagerId,
            item.TmdbId ?? throw new InvalidOperationException("A planned movie always has a TMDb ID."),
            lease);
    }
}

internal sealed class TvAutomationExecutor(SonarrSeriesManagementService service) : IAutomationExecutor
{
    public AutomationLibrary Library => AutomationLibrary.Television;

    public Task<AutomatedAttemptResult> DeleteAsync(AutomationPreviewItem item, AutomationRunLease lease)
    {
        ArgumentNullException.ThrowIfNull(item);

        return service.DeleteSeriesAutomatedAsync(item.ManagerId, item.TvdbId, item.TmdbId, lease);
    }
}
