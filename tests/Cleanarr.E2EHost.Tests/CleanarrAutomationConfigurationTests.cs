using Cleanarr.Application.Automation;
using Cleanarr.Services;
using Microsoft.Extensions.Configuration;

namespace Cleanarr.E2EHost.Tests;

/// <summary>
///     The automation master switch, <c>Automation:AllowExecution</c>, read and registered the way <c>Program.cs</c>
///     does it (design 08 D4, section 13): off unless set to a boolean, refused when it is anything else, and pinned for
///     the life of the process.
/// </summary>
public sealed class CleanarrAutomationConfigurationTests
{
    private const string Key = CleanarrAutomationConfiguration.AllowExecutionKey;

    [Fact]
    public async Task DefaultHost_ResolvesTheSwitchOff()
    {
        await using var host = await CleanarrE2EHostFactory.StartAsync(E2EScenario.Empty);

        Assert.False(host
            .Services
            .GetRequiredService<IAutomationMasterSwitch>()
            .AllowExecution);
    }

    [Fact]
    public void Unset_IsOff() =>
        Assert.False(CleanarrAutomationConfiguration.ReadAllowExecution(Configuration(null)));

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Blank_IsOff(string value) =>
        Assert.False(CleanarrAutomationConfiguration.ReadAllowExecution(Configuration(value)));

    [Theory]
    [InlineData("true", true)]
    [InlineData("True", true)]
    [InlineData("TRUE", true)]
    [InlineData(" true ", true)]
    [InlineData("false", false)]
    [InlineData("False", false)]
    [InlineData("FALSE", false)]
    public void Boolean_IsReadInAnyCase(string value, bool expected) =>
        Assert.Equal(expected, CleanarrAutomationConfiguration.ReadAllowExecution(Configuration(value)));

    [Theory]
    [InlineData("yes")]
    [InlineData("1")]
    [InlineData("on")]
    public void NonBoolean_ThrowsNamingTheKeyButNotTheValue(string value)
    {
        var error = Assert.Throws<InvalidOperationException>(() =>
            CleanarrAutomationConfiguration.ReadAllowExecution(Configuration(value)));

        Assert.Contains(Key, error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain($" {value}", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain($"'{value}'", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void NonBoolean_StopsRegistration()
    {
        var services = new ServiceCollection();

        Assert.Throws<InvalidOperationException>(() => services.AddCleanarrAutomation(Configuration("sometimes")));
        Assert.DoesNotContain(services, descriptor => descriptor.ServiceType == typeof(IAutomationMasterSwitch));
    }

    [Fact]
    public void Switch_IsPinnedAgainstAConfigurationReload()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [Key] = "false",
            })
            .Build();

        var services = new ServiceCollection();
        services.AddCleanarrAutomation(configuration);

        using var provider = services.BuildServiceProvider();
        var masterSwitch = provider.GetRequiredService<IAutomationMasterSwitch>();

        Assert.False(masterSwitch.AllowExecution);

        configuration[Key] = "true";
        configuration.Reload();

        // The configuration now says true; the registered switch still holds the value read before the build.
        Assert.True(CleanarrAutomationConfiguration.ReadAllowExecution(configuration));
        Assert.False(masterSwitch.AllowExecution);
        Assert.False(provider
            .GetRequiredService<IAutomationMasterSwitch>()
            .AllowExecution);
    }

    private static IConfiguration Configuration(string? value)
    {
        var values = new Dictionary<string, string?>();

        if (value is not null)
            values[Key] = value;

        return new ConfigurationBuilder()
            .AddInMemoryCollection(values)
            .Build();
    }
}
