namespace Cleanarr.Application.Protection;

/// <summary>
///     A persisted, configurable protection rule entry (an allowlisted movie/person/company, a Radarr
///     tag override, or a manual protection) as edited in the UI. This is distinct from
///     <see cref="ProtectionFinding" />, which is the runtime result of evaluating these rules against a
///     single movie.
/// </summary>
public sealed record ProtectionRuleDefinition
{
    public required Guid Id { get; init; }

    public required ProtectionReason Reason { get; init; }

    /// <summary>The stable external identifier the rule matches: a TMDb movie/person/company ID or a Radarr tag.</summary>
    public required string ExternalId
    {
        get;

        init =>
            field = !string.IsNullOrWhiteSpace(value)
                ? value
                : throw new ArgumentException("External ID must not be empty or whitespace.", nameof(ExternalId));
    } = string.Empty;

    public required string DisplayLabel
    {
        get;

        init =>
            field = !string.IsNullOrWhiteSpace(value)
                ? value
                : throw new ArgumentException("Display label must not be empty or whitespace.", nameof(DisplayLabel));
    } = string.Empty;

    /// <summary>
    ///     The person's role (cast, director, writer, or other crew), only meaningful for
    ///     <see cref="ProtectionReason.AllowlistedPerson" />.
    /// </summary>
    public string? Role { get; init; }

    public required bool IsActive { get; init; }

    public required DateTimeOffset CreatedUtc { get; init; }

    public required DateTimeOffset UpdatedUtc { get; init; }
}
