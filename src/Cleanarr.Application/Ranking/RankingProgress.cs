namespace Cleanarr.Application.Ranking;

public enum RankingProgressPhase
{
    LoadingPolicy = 1,
    LoadingProtectionRules = 2,
    GatheringInventory = 3,
    GatheringWatchActivity = 4,
    EnrichingMetadata = 5,
    EvaluatingAndScoring = 6,
    SavingResults = 7,
}

public sealed record RankingProgressSnapshot
{
    public required RankingProgressPhase Phase { get; init; }

    public required int CurrentItem { get; init; }

    public int? TotalItems { get; init; }

    public int TotalPhases =>
        Enum.GetValues<RankingProgressPhase>()
            .Length;

    public string PhaseLabel =>
        Phase switch
        {
            RankingProgressPhase.LoadingPolicy => "Loading scoring policy",
            RankingProgressPhase.LoadingProtectionRules => "Loading protection rules",
            RankingProgressPhase.GatheringInventory => "Gathering Radarr inventory",
            RankingProgressPhase.GatheringWatchActivity => "Gathering watch activity",
            RankingProgressPhase.EnrichingMetadata => "Enriching TMDb metadata",
            RankingProgressPhase.EvaluatingAndScoring => "Evaluating and scoring movies",
            RankingProgressPhase.SavingResults => "Saving ranking results",
            _ => Phase.ToString(),
        };
}

public interface IRankingProgressReporter
{
    RankingProgressSnapshot? Current { get; }

    void Start();

    void Report(RankingProgressPhase phase, int currentItem = 0, int? totalItems = null);

    void Complete();
}

public sealed class RankingProgressTracker : IRankingProgressReporter
{
    private readonly Lock _sync = new();
    private RankingProgressSnapshot? _current;

    public RankingProgressSnapshot? Current
    {
        get
        {
            lock (_sync)
            {
                return _current;
            }
        }
    }

    public void Start() =>
        Report(RankingProgressPhase.LoadingPolicy);

    public void Report(RankingProgressPhase phase, int currentItem = 0, int? totalItems = null)
    {
        if (currentItem < 0)
            throw new ArgumentOutOfRangeException(nameof(currentItem));

        if (totalItems is < 0)
            throw new ArgumentOutOfRangeException(nameof(totalItems));

        lock (_sync)
        {
            _current = new()
            {
                Phase = phase,
                CurrentItem = currentItem,
                TotalItems = totalItems,
            };
        }
    }

    public void Complete()
    {
        lock (_sync)
        {
            _current = null;
        }
    }
}
