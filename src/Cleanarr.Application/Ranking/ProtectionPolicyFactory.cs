namespace Cleanarr.Application.Ranking;

/// <summary>
///     Builds the domain <see cref="ProtectionPolicy" /> (evaluated as hard vetoes) from the persisted,
///     UI-edited <see cref="ProtectionRuleDefinition" /> set. Rules with an unparsable external ID or role
///     are skipped defensively rather than allowed to corrupt the whole policy; callers that must fail closed
///     collect them through the optional <c>unparsable</c> collection.
/// </summary>
internal static class ProtectionPolicyFactory
{
    public static ProtectionPolicy FromRules(
        IReadOnlyList<ProtectionRuleDefinition> rules,
        ICollection<ProtectionRuleDefinition>? unparsable = null)
    {
        ArgumentNullException.ThrowIfNull(rules);

        var allowlistedMovies = new List<int>();
        var allowlistedPeople = new List<PersonAllowlistEntry>();
        var allowlistedCompanies = new List<int>();
        var radarrTags = new List<int>();
        var manualMovies = new List<int>();

        foreach (var rule in rules)
            switch (rule.Reason)
            {
                case ProtectionReason.AllowlistedMovie when TryParseId(rule.ExternalId, out var movieId):
                    allowlistedMovies.Add(movieId);

                    break;

                case ProtectionReason.AllowlistedPerson when TryParseId(rule.ExternalId, out var personId) &&
                                                             Enum.TryParse<CreditRole>(rule.Role, true, out var role):
                    allowlistedPeople.Add(new()
                    {
                        TmdbPersonId = personId,
                        Role = role,
                    });

                    break;

                case ProtectionReason.AllowlistedCompany when TryParseId(rule.ExternalId, out var companyId):
                    allowlistedCompanies.Add(companyId);

                    break;

                case ProtectionReason.RadarrTag when TryParseId(rule.ExternalId, out var tagId):
                    radarrTags.Add(tagId);

                    break;

                case ProtectionReason.Manual when TryParseId(rule.ExternalId, out var manualId):
                    manualMovies.Add(manualId);

                    break;

                default:
                    unparsable?.Add(rule);

                    break;
            }

        return new()
        {
            AllowlistedMovieTmdbIds = allowlistedMovies,
            AllowlistedPeople = allowlistedPeople,
            AllowlistedCompanyTmdbIds = allowlistedCompanies,
            ProtectionRadarrTagIds = radarrTags,
            ManuallyProtectedMovieTmdbIds = manualMovies,
        };
    }

    private static bool TryParseId(string externalId, out int id) =>
        int.TryParse(externalId, NumberStyles.Integer, CultureInfo.InvariantCulture, out id);
}
