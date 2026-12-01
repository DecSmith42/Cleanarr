namespace Cleanarr.Storage;

/// <summary>
///     Reads the <c>Storage</c> configuration section, builds the validated <see cref="StorageLayout" />, and registers
///     the storage services for its mode. Runs during composition, before the host is built, as
///     <see cref="CleanarrAuthConfiguration.Validate" /> does, so a structurally wrong storage section never migrates a
///     database or starts the scheduler. Messages name keys only and never include configured values.
/// </summary>
public static class CleanarrStorageConfiguration
{
    public const string SectionName = "Storage";

    private static readonly HashSet<string> SectionKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "Path",
        "TvPath",
        "Volumes",
        "PathMappings",
        "MeasurementTimeout",
    };

    // Recognised keys whose entries are read and checked separately.
    private static readonly HashSet<string> SectionContainers = new(StringComparer.OrdinalIgnoreCase)
    {
        "Volumes",
        "PathMappings",
    };

    private static readonly HashSet<string> NoContainers = [];

    private static readonly HashSet<string> VolumeKeys = new(StringComparer.OrdinalIgnoreCase) { "Path" };

    private static readonly HashSet<string> MappingKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "Source",
        "RemotePath",
        "Volume",
    };

    /// <summary>
    ///     Reads the section into <see cref="StorageLayoutOptions" />. Volume mode is any entry under
    ///     <c>Storage:Volumes</c>. In volume mode an unrecognised key throws, so a misspelt setting cannot be silently
    ///     ignored. In legacy mode it is returned in <see cref="StorageLayoutOptions.UnrecognisedKeys" /> to be logged,
    ///     so a configuration that started before volumes existed keeps starting.
    /// </summary>
    public static StorageLayoutOptions Read(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var section = configuration.GetSection(SectionName);
        var volumesSection = section.GetSection("Volumes");
        var mappingsSection = section.GetSection("PathMappings");

        RequireSection(volumesSection);
        RequireSection(mappingsSection);

        var volumeSections = volumesSection
            .GetChildren()
            .ToList();

        var unrecognised = new List<string>();
        CollectUnrecognised(section, SectionKeys, SectionContainers, unrecognised);

        var volumes = new List<StorageVolumeOptions>(volumeSections.Count);

        foreach (var volume in volumeSections)
        {
            RequireSection(volume);
            CollectUnrecognised(volume, VolumeKeys, NoContainers, unrecognised);
            volumes.Add(new(volume.Key, volume["Path"]));
        }

        var mappings = new List<StoragePathMappingOptions>();

        foreach (var mapping in mappingsSection.GetChildren())
        {
            // Only a plain index, so a message that names Storage:PathMappings:<index> names the key as written.
            if (!int.TryParse(mapping.Key, NumberStyles.None, CultureInfo.InvariantCulture, out var index) ||
                index.ToString(CultureInfo.InvariantCulture) != mapping.Key)
            {
                unrecognised.Add(mapping.Path);

                continue;
            }

            RequireSection(mapping);
            CollectUnrecognised(mapping, MappingKeys, NoContainers, unrecognised);
            mappings.Add(new(index, mapping["Source"], mapping["RemotePath"], mapping["Volume"]));
        }

        if (volumes.Count > 0 && unrecognised.Count > 0)
            throw new InvalidOperationException(
                $"Cleanarr will not start: {unrecognised[0]} is not a recognised storage setting.");

        return new()
        {
            Path = section["Path"],
            TvPath = section["TvPath"],
            Volumes = volumes,
            PathMappings = mappings,
            MeasurementTimeout = section["MeasurementTimeout"],
            UnrecognisedKeys = unrecognised,
        };
    }

    /// <summary>
    ///     Validates the section and registers the <see cref="StorageLayout" /> singleton. A legacy layout registers
    ///     exactly what single-path configuration always has: one measurement provider per non-blank
    ///     <c>Storage:Path</c> or <c>Storage:TvPath</c>. Volume mode registers no single-path provider; it registers the
    ///     <see cref="IStorageVolumeMeasurementService" /> that measures every volume for the per-volume recommendations.
    ///     Must run before <c>AddCleanarrApplication</c>, whose fallbacks register a legacy layout and a measurement
    ///     service that fails closed.
    /// </summary>
    /// <returns>The startup warnings to log once the host is built, each naming keys only.</returns>
    public static IReadOnlyList<string> AddCleanarrStorage(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var options = Read(configuration);
        var layout = StorageLayoutFactory.Create(options);

        services.AddSingleton(layout);
        services.AddSingleton<IStorageVolumeSource, HostStorageVolumeSource>();

        if (layout.IsLegacy)
        {
            var storagePath = options.Path;

            if (!string.IsNullOrWhiteSpace(storagePath))
                services.AddSingleton<IStorageMeasurementProvider>(provider =>
                    new FileSystemStorageMeasurementProvider(storagePath,
                        provider.GetRequiredService<IStorageVolumeSource>(),
                        provider.GetRequiredService<IClock>()));

            var tvStoragePath = options.TvPath;

            if (!string.IsNullOrWhiteSpace(tvStoragePath))
                services.AddSingleton<ITvStorageMeasurementProvider>(provider =>
                    new FileSystemTvStorageMeasurementProvider(tvStoragePath,
                        provider.GetRequiredService<IStorageVolumeSource>(),
                        provider.GetRequiredService<IClock>()));
        }
        else
            services.AddSingleton<IStorageVolumeMeasurementService, StorageVolumeMeasurementService>();

        return StorageLayoutFactory.GetStartupWarnings(options, layout);
    }

    /// <summary>A list or entry written as a single value cannot be a misspelling to warn about, so it always stops startup.</summary>
    private static void RequireSection(IConfigurationSection section)
    {
        if (!string.IsNullOrEmpty(section.Value))
            throw new InvalidOperationException(
                $"Cleanarr will not start: {section.Path} must be a section of settings, not a single value.");
    }

    private static void CollectUnrecognised(
        IConfigurationSection section,
        IReadOnlySet<string> known,
        IReadOnlySet<string> containers,
        List<string> unrecognised)
    {
        foreach (var child in section.GetChildren())
        {
            if (!known.Contains(child.Key))
                unrecognised.Add(child.Path);
            else if (!containers.Contains(child.Key))
                // A recognised value has no settings beneath it.
                unrecognised.AddRange(Descendants(child));
        }
    }

    private static IEnumerable<string> Descendants(IConfigurationSection section) =>
        section
            .GetChildren()
            .SelectMany(child => Descendants(child).Prepend(child.Path));
}
