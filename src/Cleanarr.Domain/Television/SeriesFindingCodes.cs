namespace Cleanarr.Domain.Television;

/// <summary>
///     The finding codes the series evaluators produce themselves, so season inheritance (README X2) can be tested
///     against every one of them. Source findings added before evaluation (Sonarr, TMDb and Tautulli) are copied as they
///     are and need no entry here.
/// </summary>
public static class SeriesFindingCodes
{
    public const string InventoryIncomplete = "inventory-incomplete";
    public const string IdentityUnresolved = "identity-unresolved";
    public const string IdentityInvalid = "identity-invalid";
    public const string LifecycleUnknown = "lifecycle-unknown";
    public const string InventoryStale = "inventory-stale";
    public const string StorageUnknown = "storage-unknown";
    public const string AiringUnknown = "airing-unknown";
    public const string AiringFuture = "airing-future";
    public const string AdditionUnknown = "addition-unknown";
    public const string RequestsUnavailable = "requests-unavailable";
    public const string RequestsIdentityConflict = "requests-identity-conflict";
    public const string ProtectionMetadataUnavailable = "protection-metadata-unavailable";

    public const string ContinuingSeries = "continuing-series";
    public const string LatestAiringGrace = "latest-airing-grace";
    public const string LatestAdditionGrace = "latest-addition-grace";
    public const string RecentlyRequested = "recently-requested";

    /// <summary>Every eligibility code <see cref="SeriesEvaluator" /> and its eligibility evaluator can produce.</summary>
    public static IReadOnlyList<string> Eligibility { get; } =
    [
        InventoryIncomplete,
        IdentityUnresolved,
        IdentityInvalid,
        LifecycleUnknown,
        InventoryStale,
        StorageUnknown,
        AiringUnknown,
        AiringFuture,
        AdditionUnknown,
        RequestsUnavailable,
        RequestsIdentityConflict,
        ProtectionMetadataUnavailable,
    ];

    /// <summary>Every protection code <see cref="SeriesProtectionEvaluator" /> can produce, rule matches included.</summary>
    public static IReadOnlyList<string> Protection { get; } =
    [
        ContinuingSeries,
        LatestAiringGrace,
        LatestAdditionGrace,
        RecentlyRequested,
        .. Enum
            .GetValues<SeriesProtectionKind>()
            .Select(ProtectedBy),
    ];

    /// <summary>The finding code for a match of an explicit protection rule of the given kind.</summary>
    public static string ProtectedBy(SeriesProtectionKind kind) =>
        $"protected-{kind.ToString().ToLowerInvariant()}";
}
