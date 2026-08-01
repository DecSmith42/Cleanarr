namespace Cleanarr.Persistence.Entities;

/// <summary>EF Core entity for a single independent integration failure recorded against a ranking run.</summary>
public sealed class RankingRunSourceFailureEntity
{
    public Guid Id { get; set; }

    public Guid RunId { get; set; }

    public string Source { get; set; } = string.Empty;

    public string ErrorMessage { get; set; } = string.Empty;

    public DateTimeOffset OccurredUtc { get; set; }

    public RankingRunEntity Run { get; set; } = null!;
}
