namespace Cleanarr.Application.Settings;

/// <summary>
///     The management surface the settings UI uses to read and edit the persisted scoring policy and
///     protection rules. This wraps <see cref="IScoringPolicyStore" /> and <see cref="IProtectionRuleStore" />
///     with the UI-facing validation and defaulting that keeps the settings page from talking to
///     persistence stores directly.
/// </summary>
public interface IRankingSettingsService
{
    /// <summary>
    ///     Returns the current scoring policy merged with every known rule's catalog entry, defaulting
    ///     any rule not yet represented in a saved policy version to disabled with a weight of 1, as the store's
    ///     load-time normalisation does (README X7).
    /// </summary>
    Task<ScoringPolicyOverview> GetScoringPolicyAsync(CancellationToken cancellationToken = default);

    /// <summary>
    ///     Persists <paramref name="update" /> as a new, immutable policy version. Values not covered by
    ///     <see cref="ScoringPolicyUpdate" /> are carried forward unchanged from the current version.
    /// </summary>
    Task<ScoringPolicyOverview> SaveScoringPolicyAsync(
        ScoringPolicyUpdate update,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ProtectionRuleDefinition>> GetActiveProtectionRulesAsync(
        CancellationToken cancellationToken = default);

    /// <summary>
    ///     Creates a new protection rule (when <see cref="ProtectionRuleInput.Id" /> is empty) or updates an existing
    ///     one. Once the input is valid the write is never cancelled by <paramref name="cancellationToken" />: a
    ///     protection the admin started saving completes even if the page that started it closes, bounded by its own
    ///     timeout. A failure is logged and rethrown; a timeout surfaces as <see cref="TimeoutException" />.
    /// </summary>
    Task<ProtectionRuleDefinition> AddOrUpdateProtectionRuleAsync(
        ProtectionRuleInput input,
        CancellationToken cancellationToken = default);

    /// <summary>
    ///     Deactivates a protection rule. As with <see cref="AddOrUpdateProtectionRuleAsync" />, the write is never
    ///     cancelled by <paramref name="cancellationToken" />, only by its own timeout, and a failure is logged and
    ///     rethrown.
    /// </summary>
    Task DeactivateProtectionRuleAsync(Guid id, CancellationToken cancellationToken = default);
}

/// <summary>
///     Default <see cref="IRankingSettingsService" /> composing the scoring policy store, protection rule store, and
///     rule catalog.
/// </summary>
public sealed class RankingSettingsService : IRankingSettingsService
{
    private readonly IScoringPolicyStore _policyStore;
    private readonly IProtectionRuleStore _protectionRuleStore;
    private readonly ISeerrRequestHistoryProvider _requests;
    private readonly ILogger<RankingSettingsService> _logger;
    private readonly IReadOnlyDictionary<string, IScoringRule> _rulesById;

    public RankingSettingsService(
        IScoringPolicyStore policyStore,
        IProtectionRuleStore protectionRuleStore,
        IEnumerable<IScoringRule> scoringRules,
        ISeerrRequestHistoryProvider requests,
        ILogger<RankingSettingsService> logger)
    {
        ArgumentNullException.ThrowIfNull(policyStore);
        ArgumentNullException.ThrowIfNull(protectionRuleStore);
        ArgumentNullException.ThrowIfNull(scoringRules);
        ArgumentNullException.ThrowIfNull(requests);
        ArgumentNullException.ThrowIfNull(logger);

        _policyStore = policyStore;
        _protectionRuleStore = protectionRuleStore;
        _requests = requests;
        _logger = logger;

        var rulesById = new Dictionary<string, IScoringRule>(StringComparer.Ordinal);

        foreach (var rule in scoringRules)
            if (!rulesById.TryAdd(rule.RuleId, rule))
                throw new ArgumentException($"Duplicate rule ID '{rule.RuleId}' registered with the settings service.",
                    nameof(scoringRules));

        _rulesById = rulesById;
    }

    public async Task<ScoringPolicyOverview> GetScoringPolicyAsync(CancellationToken cancellationToken = default)
    {
        var definition = await _policyStore
            .GetCurrentDefinitionAsync(cancellationToken)
            .ConfigureAwait(false);

        return BuildOverview(definition);
    }

    public async Task<ScoringPolicyOverview> SaveScoringPolicyAsync(
        ScoringPolicyUpdate update,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(update);

        var seenRuleIds = new HashSet<string>(StringComparer.Ordinal);

        foreach (var setting in update.RuleSettings)
        {
            if (!seenRuleIds.Add(setting.RuleId))
                throw new ArgumentException($"Duplicate rule setting for rule ID '{setting.RuleId}'.", nameof(update));

            if (!_rulesById.ContainsKey(setting.RuleId))
                throw new ArgumentException($"Unknown scoring rule ID '{setting.RuleId}'.", nameof(update));
        }

        var current = await _policyStore
            .GetCurrentDefinitionAsync(cancellationToken)
            .ConfigureAwait(false);

        // Only the fields ScoringPolicyUpdate exposes are edited; every other configured policy value
        // (normalization caps, etc.) is carried forward unchanged rather than reset to a type default.
        var updatedPolicy = current.Policy with
        {
            PostReleaseGracePeriod = update.PostReleaseGracePeriod,
            WatchLookbackWindow = update.WatchLookbackWindow,
            DataFreshnessThreshold = update.DataFreshnessThreshold,
            RecentlyAddedGracePeriod = update.RecentlyAddedGracePeriod,
            FreeSpaceBufferBytes = update.FreeSpaceBufferBytes,
            ProtectRadarrListMovies = update.ProtectRadarrListMovies,
            ProtectRecentlyRequestedMovies =
                update.ProtectRecentlyRequestedMovies ?? current.Policy.ProtectRecentlyRequestedMovies,
            RecentlyRequestedGracePeriod =
                update.RecentlyRequestedGracePeriod ?? current.Policy.RecentlyRequestedGracePeriod,
            RequesterWatchMinimumRequestAge = RequesterWatchAgeLimits.Validate(
                update.RequesterWatchMinimumRequestAge ?? current.Policy.RequesterWatchMinimumRequestAge,
                nameof(update)),
            ClearSeerrRecordAfterDeletion =
                update.ClearSeerrRecordAfterDeletion ?? current.Policy.ClearSeerrRecordAfterDeletion,
        };

        RecentlyRequestedWindowLimits.Validate(updatedPolicy.RecentlyRequestedGracePeriod, nameof(update));

        var saved = await _policyStore
            .SaveNewVersionAsync(updatedPolicy, update.RuleSettings, cancellationToken)
            .ConfigureAwait(false);

        return BuildOverview(saved);
    }

    public Task<IReadOnlyList<ProtectionRuleDefinition>> GetActiveProtectionRulesAsync(
        CancellationToken cancellationToken = default) =>
        _protectionRuleStore.GetActiveRulesAsync(cancellationToken);

    public async Task<ProtectionRuleDefinition> AddOrUpdateProtectionRuleAsync(
        ProtectionRuleInput input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);

        if (!IsPositiveWholeNumber(input.ExternalId))
            throw new ArgumentException("External ID must be a positive whole-number TMDb/Radarr identifier.",
                nameof(input));

        string? role = null;

        if (input.Reason == ProtectionReason.AllowlistedPerson)
        {
            if (!Enum.TryParse<CreditRole>(input.Role, true, out var parsedRole))
                throw new ArgumentException(
                    "A valid person role (Cast, Director, Writer, or OtherCrew) is required for person allowlist rules.",
                    nameof(input));

            role = parsedRole.ToString();
        }
        else if (!string.IsNullOrWhiteSpace(input.Role))
        {
            throw new ArgumentException("A role can only be set for person allowlist rules.", nameof(input));
        }

        var definition = new ProtectionRuleDefinition
        {
            Id = input.Id,
            Reason = input.Reason,
            ExternalId = input.ExternalId.Trim(),
            DisplayLabel = input.DisplayLabel.Trim(),
            Role = role,
            IsActive = input.IsActive,
            // Ignored by the store: it always stamps audit timestamps itself.
            CreatedUtc = DateTimeOffset.UnixEpoch,
            UpdatedUtc = DateTimeOffset.UnixEpoch,
        };

        return await ProtectionRuleWrite
            .RunAsync(token => _protectionRuleStore.AddOrUpdateAsync(definition, token),
                new("Movie", "save", definition.Reason.ToString(), definition.ExternalId, definition.Id),
                ProtectionWriteTimeout,
                _logger,
                cancellationToken)
            .ConfigureAwait(false);
    }

    public Task DeactivateProtectionRuleAsync(Guid id, CancellationToken cancellationToken = default) =>
        ProtectionRuleWrite.RunAsync(token => _protectionRuleStore.DeactivateAsync(id, token),
            new("Movie", "deactivation", "", "", id),
            ProtectionWriteTimeout,
            _logger,
            cancellationToken);

    /// <summary>How long a protection write may run before it is reported as failed; tests shorten it.</summary>
    internal TimeSpan ProtectionWriteTimeout { get; init; } = ProtectionRuleWrite.DefaultTimeout;

    private ScoringPolicyOverview BuildOverview(ScoringPolicyDefinition definition)
    {
        var catalog = _rulesById
            .Values
            .Select(r => new ScoringRuleCatalogEntry
            {
                RuleId = r.RuleId,
                DisplayName = r.DisplayName,
            })
            .OrderBy(r => r.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var settingsByRuleId = definition.RuleSettings.ToDictionary(s => s.RuleId, StringComparer.Ordinal);

        var mergedSettings = catalog
            .Select(entry => settingsByRuleId.TryGetValue(entry.RuleId, out var existing)
                ? existing
                : new()
                {
                    RuleId = entry.RuleId,
                    Weight = 1d,
                    IsEnabled = false,
                })
            .ToList();

        return new()
        {
            Policy = definition.Policy,
            RuleSettings = mergedSettings,
            RuleCatalog = catalog,
            SeerrConfigured = _requests.IsConfigured,
        };
    }

    private static bool IsPositiveWholeNumber(string externalId) =>
        int.TryParse(externalId.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) && id > 0;
}
