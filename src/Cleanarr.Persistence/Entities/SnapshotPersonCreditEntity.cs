namespace Cleanarr.Persistence.Entities;

/// <summary>An ordered person credit captured with a ranking snapshot.</summary>
public sealed class SnapshotPersonCreditEntity
{
    public Guid Id { get; set; }

    public Guid SnapshotId { get; set; }

    public int TmdbPersonId { get; set; }

    public string DisplayName { get; set; } = string.Empty;

    public string Role { get; set; } = string.Empty;

    public int Position { get; set; }

    public RankingSnapshotEntity Snapshot { get; set; } = null!;
}
