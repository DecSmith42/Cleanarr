namespace Cleanarr.Services;

/// <summary>
///     Registers the optional Seerr client from the <c>Seerr</c> configuration section. <c>Program.cs</c> calls this
///     before <c>AddCleanarrApplication</c>, so the application layer's <see cref="UnconfiguredSeerrClient" /> fallback
///     applies only when Seerr is not configured.
/// </summary>
public static class SeerrRegistration
{
    /// <summary>The configuration section that holds the Seerr options.</summary>
    public const string SectionName = "Seerr";

    /// <summary>
    ///     Registers the real client when <c>Seerr:BaseUrl</c> or <c>Seerr:ApiKey</c> is set. Once either is set, both
    ///     are validated at startup, so a half-configured Seerr stops the host instead of being silently ignored.
    /// </summary>
    public static IServiceCollection AddCleanarrSeerr(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var section = configuration.GetSection(SectionName);

        if (!string.IsNullOrWhiteSpace(section["BaseUrl"]) || !string.IsNullOrWhiteSpace(section["ApiKey"]))
            services.AddSeerrClient(options => section.Bind(options));

        return services;
    }
}
