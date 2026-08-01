namespace Cleanarr.Application.Settings;

/// <summary>
///     The editable fields for creating or updating a protection rule from the settings UI. Distinct
///     from <see cref="ProtectionRuleDefinition" /> because audit timestamps are always stamped by
///     <see cref="IProtectionRuleStore" /> and must never be supplied by the caller.
/// </summary>
public sealed record ProtectionRuleInput
{
    /// <summary><see cref="Guid.Empty" /> to create a new rule; otherwise the ID of the existing rule to update.</summary>
    public Guid Id { get; init; } = Guid.Empty;

    public required ProtectionReason Reason { get; init; }

    /// <summary>The stable external identifier the rule matches: a TMDb movie/person/company ID or a Radarr tag ID.</summary>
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
    ///     The person's role name (Cast, Director, Writer, or OtherCrew). Required only for
    ///     <see cref="ProtectionReason.AllowlistedPerson" /> and must be null/empty for every other reason.
    /// </summary>
    public string? Role { get; init; }

    public bool IsActive { get; init; } = true;
}
