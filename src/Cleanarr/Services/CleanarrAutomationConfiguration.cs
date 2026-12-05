using Cleanarr.Application.Automation;

namespace Cleanarr.Services;

/// <summary>
///     Reads the automation master switch, <c>Automation:AllowExecution</c>, once before the host is built, and registers
///     it pinned (design 08 D4, section 13). It defaults to off. A value that is not a boolean stops startup, naming
///     the key and never the value. A configuration reload cannot change it; a change needs a restart.
/// </summary>
public static class CleanarrAutomationConfiguration
{
    /// <summary>The configuration key of the master switch.</summary>
    public const string AllowExecutionKey = "Automation:AllowExecution";

    /// <summary>Registers the pinned switch. <c>Program.cs</c> calls this before the host is built.</summary>
    public static IServiceCollection AddCleanarrAutomation(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddSingleton<IAutomationMasterSwitch>(new ConfiguredAutomationMasterSwitch(ReadAllowExecution(configuration)));

        return services;
    }

    /// <summary>
    ///     Reads the switch: unset or blank is off, and anything other than <c>true</c> or <c>false</c> (any case,
    ///     surrounding whitespace allowed) throws.
    /// </summary>
    public static bool ReadAllowExecution(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var value = configuration[AllowExecutionKey];

        if (string.IsNullOrWhiteSpace(value))
            return false;

        return bool.TryParse(value.Trim(), out var allowed)
            ? allowed
            : throw new InvalidOperationException($"Cleanarr will not start: {AllowExecutionKey} must be true or false.");
    }
}

/// <summary>The master switch as read at startup. It never changes for the life of the process.</summary>
public sealed class ConfiguredAutomationMasterSwitch(bool allowExecution) : IAutomationMasterSwitch
{
    public bool AllowExecution { get; } = allowExecution;
}
