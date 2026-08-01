namespace Cleanarr.Application.Storage;

/// <summary>
///     A single point-in-time reading of the storage volume Cleanarr is managing, used to decide how
///     much space a recommendation set needs to reclaim.
/// </summary>
public sealed record StorageMeasurement
{
    public required long FreeBytes
    {
        get;

        init =>
            field = value >= 0
                ? value
                : throw new ArgumentOutOfRangeException(nameof(FreeBytes), value, "Free bytes cannot be negative.");
    }

    public required long TotalBytes
    {
        get;

        init =>
            field = value >= 0
                ? value
                : throw new ArgumentOutOfRangeException(nameof(TotalBytes), value, "Total bytes cannot be negative.");
    }

    public required DateTimeOffset AsOfUtc { get; init; }
}
