namespace Cleanarr.Application.Storage;

/// <summary>
///     The <c>Storage</c> configuration section as plain values, read by the host and validated by
///     <see cref="StorageLayoutFactory" />. Nothing here has been checked yet.
/// </summary>
public sealed record StorageLayoutOptions
{
    /// <summary>The legacy movie measurement path, <c>Storage:Path</c>.</summary>
    public string? Path { get; init; }

    /// <summary>The legacy TV measurement path, <c>Storage:TvPath</c>.</summary>
    public string? TvPath { get; init; }

    /// <summary>Each child of <c>Storage:Volumes</c>, by its configuration key.</summary>
    public IReadOnlyList<StorageVolumeOptions> Volumes { get; init; } = [];

    /// <summary>Each child of <c>Storage:PathMappings</c>, by its configuration index.</summary>
    public IReadOnlyList<StoragePathMappingOptions> PathMappings { get; init; } = [];

    /// <summary>The raw <c>Storage:MeasurementTimeout</c> text, parsed in volume mode only.</summary>
    public string? MeasurementTimeout { get; init; }

    /// <summary>
    ///     Keys under <c>Storage</c> that no setting reads. The host refuses them in volume mode, so this holds entries
    ///     only in legacy mode, where they are logged as warnings.
    /// </summary>
    public IReadOnlyList<string> UnrecognisedKeys { get; init; } = [];
}

/// <summary>One <c>Storage:Volumes:&lt;Name&gt;</c> entry. <see cref="Name" /> is the configuration key as written.</summary>
public sealed record StorageVolumeOptions(string Name, string? Path);

/// <summary>
///     One <c>Storage:PathMappings:&lt;Index&gt;</c> entry. <see cref="Index" /> is the configuration index, which may be
///     sparse, so messages name the real key.
/// </summary>
public sealed record StoragePathMappingOptions(int Index, string? Source, string? RemotePath, string? Volume);
