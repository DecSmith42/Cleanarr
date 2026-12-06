namespace Cleanarr.Persistence.Tests;

/// <summary>
///     Guards the persistence layer against accidentally growing a property that would store API
///     credentials or individual user activity, matching the repository's rule that ranking/audit
///     records must never hold that data.
/// </summary>
public sealed class EntitySafetyTests
{
    private static readonly string[] ForbiddenNameFragments =
    [
        "apikey", "api_key", "secret", "password", "token", "credential", "username", "authorization",
    ];

    private static readonly Type[] EntityTypes =
    [
        typeof(ScoringPolicyEntity),
        typeof(ScoringRuleWeightEntity),
        typeof(ProtectionRuleEntity),
        typeof(MovieIdentityMappingEntity),
        typeof(RankingRunEntity),
        typeof(RankingRunSourceFailureEntity),
        typeof(RankingSnapshotEntity),
        typeof(EligibilityFindingEntity),
        typeof(ProtectionFindingEntity),
        typeof(SnapshotSourceTimestampEntity),
        typeof(ScoreContributionEntity),
        typeof(TvPolicyEntity),
        typeof(TvRuleWeightEntity),
        typeof(TvSeasonRuleWeightEntity),
        typeof(TvProtectionEntity),
        typeof(TvRunEntity),
        typeof(TvRunFailureEntity),
        typeof(TvSnapshotEntity),
        typeof(TvSnapshotFindingEntity),
        typeof(TvSnapshotContributionEntity),
        typeof(TvSnapshotCreditEntity),
        typeof(TvSnapshotTimestampEntity),
        typeof(TvSeasonSnapshotEntity),
        typeof(TvSeasonSnapshotFindingEntity),
        typeof(TvSeasonSnapshotContributionEntity),
        typeof(TvSeasonSnapshotFileEntity),
        typeof(TvSeasonSnapshotEpisodeEntity),
        typeof(TvIdentityMappingEntity),
        typeof(TvMetadataEntity),
        typeof(TvMetadataCreditEntity),
        typeof(TvMetadataCompanyEntity),
        typeof(DeletionAuditEntity),
        typeof(DeletionAuditReasonEntity),
        typeof(DeletionAuditContributionEntity),
        typeof(DeletionAuditStepEntity),
        typeof(RankingSnapshotStorageAllocationEntity),
        typeof(TvSnapshotStorageAllocationEntity),
        typeof(RankingRunVolumeMeasurementEntity),
        typeof(TvRunVolumeMeasurementEntity),
        typeof(MovieAutomationPolicyEntity),
        typeof(TvAutomationPolicyEntity),
        typeof(AutomationControlEventEntity),
        typeof(AutomationRunEntity),
        typeof(AutomationRunItemEntity),
        typeof(AutomationRunItemReasonEntity),
        typeof(AutomationRunReviewEntity),
        typeof(DeletionAuditReviewEntity),
        typeof(DeletionAuditFollowUpEntity),
        typeof(NotificationSettingsEntity),
        typeof(NotificationChannelEntity),
        typeof(NotificationSendEntity),
        typeof(NotificationEventEntity),
    ];

    public static IEnumerable<object[]> EntityTypeCases() =>
        EntityTypes.Select(t => new object[] { t });

    [Theory]
    [MemberData(nameof(EntityTypeCases))]
    public void Entity_HasNoPropertyNamesResemblingSecretsOrCredentials(Type entityType)
    {
        var offendingProperties = entityType
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => ForbiddenNameFragments.Any(f => p.Name.Contains(f, StringComparison.OrdinalIgnoreCase)))
            .Select(p => p.Name)
            .ToList();

        Assert.True(offendingProperties.Count == 0,
            $"{entityType.Name} has properties that look like secrets/credentials: {string.Join(", ", offendingProperties)}");
    }

    [Fact]
    public void MovieIdentityMappingEntity_HasNoIndividualUserActivityFields()
    {
        var forbidden = new[] { "user", "viewer", "watch", "play" };

        var offendingProperties = typeof(MovieIdentityMappingEntity)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => forbidden.Any(f => p.Name.Contains(f, StringComparison.OrdinalIgnoreCase)))
            .Select(p => p.Name)
            .ToList();

        Assert.Empty(offendingProperties);
    }

    [Theory]
    [InlineData(typeof(DeletionAuditEntity))]
    [InlineData(typeof(DeletionAuditReasonEntity))]
    [InlineData(typeof(DeletionAuditContributionEntity))]
    [InlineData(typeof(DeletionAuditReviewEntity))]
    [InlineData(typeof(DeletionAuditStepEntity))]
    [InlineData(typeof(DeletionAuditFollowUpEntity))]
    [InlineData(typeof(MovieAutomationPolicyEntity))]
    [InlineData(typeof(TvAutomationPolicyEntity))]
    [InlineData(typeof(AutomationControlEventEntity))]
    [InlineData(typeof(AutomationRunEntity))]
    [InlineData(typeof(AutomationRunItemEntity))]
    [InlineData(typeof(AutomationRunItemReasonEntity))]
    [InlineData(typeof(AutomationRunReviewEntity))]
    public void DeletionAuditEntities_HaveNoRawErrorOrUserActivityFields(Type entityType)
    {
        var forbidden = new[] { "message", "exception", "uri", "url", "user", "viewer", "watch", "plays" };

        var offendingProperties = entityType
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => forbidden.Any(f => p.Name.Contains(f, StringComparison.OrdinalIgnoreCase)))
            .Select(p => p.Name)
            .ToList();

        Assert.Empty(offendingProperties);
    }

    [Fact]
    public void RankingSnapshotEntity_HasNoIndividualUserActivityFields()
    {
        var forbidden = new[] { "userid", "username", "viewername", "playername" };

        var offendingProperties = typeof(RankingSnapshotEntity)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => forbidden.Any(f => p.Name.Contains(f, StringComparison.OrdinalIgnoreCase)))
            .Select(p => p.Name)
            .ToList();

        Assert.Empty(offendingProperties);
    }

    /// <summary>Season rows store counts, identifiers and scores only: no path, title, or individual user.</summary>
    [Theory]
    [InlineData(typeof(TvSeasonSnapshotEntity))]
    [InlineData(typeof(TvSeasonSnapshotFindingEntity))]
    [InlineData(typeof(TvSeasonSnapshotContributionEntity))]
    [InlineData(typeof(TvSeasonSnapshotFileEntity))]
    [InlineData(typeof(TvSeasonSnapshotEpisodeEntity))]
    public void SeasonSnapshotEntities_HaveNoPathTitleOrUserFields(Type entityType)
    {
        var forbidden = new[] { "path", "title", "user", "requester" };

        var offendingProperties = entityType
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => forbidden.Any(f => p.Name.Contains(f, StringComparison.OrdinalIgnoreCase)))
            .Select(p => p.Name)
            .ToList();

        Assert.Empty(offendingProperties);
    }

    /// <summary>
    ///     Locks in the owner decision for Seerr requester data: a snapshot may store the latest requester's opaque
    ///     Seerr user ID and nothing else about the requester. Widening this needs a deliberate decision.
    /// </summary>
    [Theory]
    [InlineData(typeof(RankingSnapshotEntity))]
    [InlineData(typeof(TvSnapshotEntity))]
    public void SnapshotEntities_StoreOnlyTheOpaqueSeerrRequesterId(Type entityType)
    {
        var forbidden = new[] { "requester", "user", "displayname", "email" };

        var offending = entityType
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => forbidden.Any(f => p.Name.Contains(f, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        var property = Assert.Single(offending);
        Assert.Equal("SeerrLatestRequesterId", property.Name);
        Assert.Equal(typeof(int?), property.PropertyType);
    }

    /// <summary>
    ///     Design 09 §8.3: the requester watch signal joins Seerr users to Tautulli users by Plex account in memory only.
    ///     No entity, in this list or anywhere in the persistence assembly, stores a Plex account ID or a Tautulli user
    ///     ID, and no snapshot entity stores any user ID other than the opaque Seerr requester ID.
    /// </summary>
    [Fact]
    public void NoEntity_StoresAPlexAccountOrTautulliUserId()
    {
        var forbidden = new[] { "PlexAccountId", "TautulliUserId", "PlexId", "PlexUserId", "AccountId" };

        var entities = EntityTypes
            .Concat(typeof(CleanarrDbContext)
                .Assembly
                .GetTypes()
                .Where(t => t.Namespace == typeof(ScoringPolicyEntity).Namespace && t.IsClass))
            .Distinct();

        var offending = entities
            .SelectMany(t => t
                .GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(p => forbidden.Any(f => p.Name.Contains(f, StringComparison.OrdinalIgnoreCase)))
                .Select(p => $"{t.Name}.{p.Name}"))
            .ToList();

        Assert.Empty(offending);
    }

    [Theory]
    [InlineData(typeof(RankingSnapshotEntity))]
    [InlineData(typeof(TvSnapshotEntity))]
    [InlineData(typeof(TvSeasonSnapshotEntity))]
    [InlineData(typeof(ScoreContributionEntity))]
    [InlineData(typeof(TvSnapshotContributionEntity))]
    [InlineData(typeof(SnapshotSourceTimestampEntity))]
    [InlineData(typeof(TvSnapshotTimestampEntity))]
    public void SnapshotEntities_StoreNoUserIdOtherThanTheSeerrRequester(Type entityType)
    {
        var offending = entityType
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.Name.Contains("UserId", StringComparison.OrdinalIgnoreCase) ||
                        p.Name.Contains("Plex", StringComparison.OrdinalIgnoreCase) ||
                        p.Name.Contains("Tautulli", StringComparison.OrdinalIgnoreCase))
            .Where(p => p.Name != "PlexRatingKey")
            .Select(p => p.Name)
            .ToList();

        Assert.Empty(offending);
    }

    /// <summary>
    ///     A review records only which of three fixed resolutions an admin picked. Any other string column would let
    ///     free text, and with it unsafe detail, into the audit trail.
    /// </summary>
    [Fact]
    public void DeletionAuditReviewEntity_HasNoFreeTextColumn()
    {
        var strings = typeof(DeletionAuditReviewEntity)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.PropertyType == typeof(string))
            .Select(p => p.Name)
            .ToList();

        Assert.Equal([nameof(DeletionAuditReviewEntity.Resolution)], strings);
    }

    /// <summary>
    ///     A season attempt's step records a Sonarr file ID and size or an episode count, and enum member names: never a
    ///     path, a title, episode IDs, or free text.
    /// </summary>
    [Fact]
    public void DeletionAuditStepEntity_StoresIdsCountsAndEnumNamesOnly()
    {
        var properties = typeof(DeletionAuditStepEntity)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .ToList();

        Assert.DoesNotContain(properties,
            p => new[] { "path", "title", "name", "episodeid" }.Any(f =>
                p.Name.Contains(f, StringComparison.OrdinalIgnoreCase)));

        Assert.Equal([
                nameof(DeletionAuditStepEntity.Kind),
                nameof(DeletionAuditStepEntity.State),
                nameof(DeletionAuditStepEntity.FailureCategory),
            ],
            properties
                .Where(p => p.PropertyType == typeof(string))
                .Select(p => p.Name));
    }

    /// <summary>
    ///     Design 09 section 9.3: a Seerr clear row holds fixed integer codes, Seerr's internal media ID, the policy
    ///     version and instants only. No title, requester, request ID, URL or exception text, and no string at all.
    /// </summary>
    [Fact]
    public void DeletionAuditFollowUpEntity_StoresCodesIdsAndInstantsOnly()
    {
        var properties = typeof(DeletionAuditFollowUpEntity)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .ToList();

        Assert.DoesNotContain(properties, p => p.PropertyType == typeof(string));

        Assert.DoesNotContain(properties,
            p => new[] { "title", "name", "request", "user", "url", "uri", "message", "exception", "path" }.Any(f =>
                p.Name.Contains(f, StringComparison.OrdinalIgnoreCase)));

        Assert.Equal([
                nameof(DeletionAuditFollowUpEntity.AuditEntryId),
                nameof(DeletionAuditFollowUpEntity.Kind),
                nameof(DeletionAuditFollowUpEntity.State),
                nameof(DeletionAuditFollowUpEntity.Reason),
                nameof(DeletionAuditFollowUpEntity.FailureCategory),
                nameof(DeletionAuditFollowUpEntity.SeerrMediaId),
                nameof(DeletionAuditFollowUpEntity.PolicyVersion),
                nameof(DeletionAuditFollowUpEntity.PlannedUtc),
                nameof(DeletionAuditFollowUpEntity.SentUtc),
                nameof(DeletionAuditFollowUpEntity.CompletedUtc),
            ],
            properties.Select(p => p.Name));
    }

    /// <summary>
    ///     Design 10 section 10: the notification tables hold enum member names, event keys, numbers and instants only.
    ///     No address, chat, message text, title or response is ever stored.
    /// </summary>
    [Theory]
    [InlineData(typeof(NotificationSettingsEntity), new string[0])]
    [InlineData(typeof(NotificationChannelEntity), new[] { nameof(NotificationChannelEntity.Channel) })]
    [InlineData(typeof(NotificationSendEntity),
        new[]
        {
            nameof(NotificationSendEntity.Channel),
            nameof(NotificationSendEntity.Kind),
            nameof(NotificationSendEntity.Status),
            nameof(NotificationSendEntity.FailureCategory),
        })]
    [InlineData(typeof(NotificationEventEntity),
        new[]
        {
            nameof(NotificationEventEntity.Channel),
            nameof(NotificationEventEntity.EventKey),
            nameof(NotificationEventEntity.EventKind),
            nameof(NotificationEventEntity.Status),
        })]
    public void NotificationEntities_StoreNoAddressMessageTitleOrResponse(Type entityType, string[] strings)
    {
        var properties = entityType
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .ToList();

        // A switch such as IncludeTitles holds no text, so only non-bool properties are checked by name.
        Assert.DoesNotContain(properties.Where(p => p.PropertyType != typeof(bool)),
            p => new[]
            {
                "address", "url", "uri", "host", "chat", "message", "text", "title", "body", "response", "exception",
                "user",
            }.Any(f => p.Name.Contains(f, StringComparison.OrdinalIgnoreCase)));

        Assert.Equal(strings,
            properties
                .Where(p => p.PropertyType == typeof(string))
                .Select(p => p.Name));
    }
}
