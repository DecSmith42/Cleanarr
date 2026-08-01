namespace Cleanarr.Domain.Movies;

/// <summary>
///     Application-owned storage/file-presence inputs for a movie, used for eligibility (no file cannot
///     free storage) and for storage-impact factors.
/// </summary>
public sealed record MovieFileState
{
    public required bool HasFile { get; init; }

    public long? FileSizeBytes
    {
        get;

        init =>
            field = value is null || value >= 0
                ? value
                : throw new ArgumentOutOfRangeException(nameof(FileSizeBytes), value, "File size cannot be negative.");
    }

    public DateTimeOffset? AddedUtc { get; init; }
}
