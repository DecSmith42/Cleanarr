namespace Cleanarr.Domain.Storage;

/// <summary>
///     An owner-chosen label for one free-space pool: a lowercase letter followed by up to 31 lowercase letters,
///     digits, or underscores. Configuration keys are case-insensitive, so names are lowercase only, and hyphens are
///     excluded because they are awkward in environment variable names. Names compare ordinally.
/// </summary>
public sealed partial record StorageVolumeName : IComparable<StorageVolumeName>
{
    private StorageVolumeName(string value) =>
        Value = value;

    public string Value { get; }

    public int CompareTo(StorageVolumeName? other) =>
        other is null
            ? 1
            : string.CompareOrdinal(Value, other.Value);

    public static bool IsValid(string? value) =>
        value is not null && NamePattern().IsMatch(value);

    public static bool TryCreate(string? value, out StorageVolumeName? name)
    {
        name = IsValid(value)
            ? new StorageVolumeName(value!)
            : null;

        return name is not null;
    }

    /// <summary>Creates a name, or throws an <see cref="ArgumentException" /> that does not repeat the value.</summary>
    public static StorageVolumeName Create(string value) =>
        TryCreate(value, out var name)
            ? name!
            : throw new ArgumentException("A storage volume name must match ^[a-z][a-z0-9_]{0,31}$.", nameof(value));

    public override string ToString() =>
        Value;

    [GeneratedRegex(@"\A[a-z][a-z0-9_]{0,31}\z", RegexOptions.CultureInvariant)]
    private static partial Regex NamePattern();
}
