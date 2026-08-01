namespace Cleanarr.Application.Ranking;

public enum RankingMediaKind
{
    Movies,
    Television,
}

/// <summary>Triggers ranking runs, whether on a configured schedule or by explicit manual request.</summary>
public interface IRankingScheduler
{
    Task TriggerManualRunAsync(CancellationToken cancellationToken = default);

    Task TriggerManualRunAsync(RankingMediaKind mediaKind, CancellationToken cancellationToken = default) =>
        mediaKind == RankingMediaKind.Movies
            ? TriggerManualRunAsync(cancellationToken)
            : throw new NotSupportedException("This scheduler does not support TV ranking.");
}
