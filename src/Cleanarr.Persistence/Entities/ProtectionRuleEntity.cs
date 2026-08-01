namespace Cleanarr.Persistence.Entities;

/// <summary>
///     EF Core entity for a single configurable protection rule: an allowlisted movie/person/company, a
///     Radarr tag override, or a manual protection. <see cref="Reason" /> is stored as its enum member
///     name for readability and migration stability.
/// </summary>
public sealed class ProtectionRuleEntity
{
    public Guid Id { get; set; }

    public string Reason { get; set; } = string.Empty;

    public string ExternalId { get; set; } = string.Empty;

    public string DisplayLabel { get; set; } = string.Empty;

    public string? Role { get; set; }

    public bool IsActive { get; set; }

    public DateTimeOffset CreatedUtc { get; set; }

    public DateTimeOffset UpdatedUtc { get; set; }
}
