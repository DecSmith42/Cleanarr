using Cleanarr.Application.DependencyInjection;
using Cleanarr.E2EHost.Fakes;
using Cleanarr.Seerr;
using Cleanarr.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

namespace Cleanarr.E2EHost.Tests;

/// <summary>
///     The optional Seerr registration, built the way <c>Program.cs</c> builds it: <see cref="SeerrRegistration" />
///     first, then <c>AddCleanarrApplication</c> with its <see cref="UnconfiguredSeerrClient" /> fallback. No host is
///     started, so no live configuration is loaded.
/// </summary>
public sealed class SeerrRegistrationTests
{
    [Fact]
    public void NoSeerrKeys_ResolvesTheUnconfiguredClient()
    {
        using var provider = Build(new Dictionary<string, string?>());

        Assert.Empty(StartupFailures(provider));
        Assert.IsType<UnconfiguredSeerrClient>(provider.GetRequiredService<ISeerrClient>());
    }

    [Fact]
    public void BlankSeerrPlaceholders_ResolveTheUnconfiguredClient()
    {
        // The shape appsettings.json ships with.
        using var provider = Build(new Dictionary<string, string?>
        {
            ["Seerr:BaseUrl"] = "",
            ["Seerr:ApiKey"] = " ",
        });

        Assert.Empty(StartupFailures(provider));
        Assert.IsType<UnconfiguredSeerrClient>(provider.GetRequiredService<ISeerrClient>());
    }

    [Fact]
    public void OnlyTheApiKey_FailsStartupValidation()
    {
        using var provider = Build(new Dictionary<string, string?>
        {
            ["Seerr:ApiKey"] = "seerr-synthetic-key",
        });

        Assert.Equal(["Seerr BaseUrl must be an absolute HTTP or HTTPS URL without a query or fragment."],
            StartupFailures(provider));
    }

    [Fact]
    public void OnlyTheBaseUrl_FailsStartupValidation()
    {
        using var provider = Build(new Dictionary<string, string?>
        {
            ["Seerr:BaseUrl"] = "https://seerr.example",
        });

        Assert.Equal(["Seerr ApiKey must not be blank or contain line breaks."], StartupFailures(provider));
    }

    [Fact]
    public void BothKeys_ResolveTheRealClientDespiteTheFallback()
    {
        using var provider = Build(new Dictionary<string, string?>
        {
            ["Seerr:BaseUrl"] = "https://seerr.example/proxy",
            ["Seerr:ApiKey"] = "seerr-synthetic-key",
            ["Seerr:PageSize"] = "250",
            ["Seerr:Timeout"] = "00:00:45",
        });

        Assert.Empty(StartupFailures(provider));
        Assert.IsType<SeerrClient>(provider.GetRequiredService<ISeerrClient>());

        var options = provider.GetRequiredService<IOptions<SeerrOptions>>().Value;
        Assert.Equal(250, options.PageSize);
        Assert.Equal(TimeSpan.FromSeconds(45), options.Timeout);
    }

    [Theory]
    [InlineData(E2EScenario.Empty, typeof(UnconfiguredSeerrClient))]
    [InlineData(E2EScenario.ProtectedIncomplete, typeof(UnconfiguredSeerrClient))]
    [InlineData(E2EScenario.Populated, typeof(FakeSeerrClient))]
    [InlineData(E2EScenario.IntegrationErrors, typeof(FakeSeerrClient))]
    public async Task E2EHost_StartsWithoutSeerrConfigurationAndUsesTheScenarioClient(
        E2EScenario scenario,
        Type expected)
    {
        await using var host = await CleanarrE2EHostFactory.StartAsync(scenario);

        Assert.IsType(expected, host.Services.GetRequiredService<ISeerrClient>());
    }

    [Fact]
    public async Task E2EHost_RankingReadsTheFullSeerrHistoryOncePerLibrary()
    {
        // The Populated scenario runs the real movie and TV ranking workflows during seeding. Each reads the full
        // history (no since) once, even with its request rule off.
        await using var host = await CleanarrE2EHostFactory.StartAsync(E2EScenario.Populated);

        var seerr = Assert.IsType<FakeSeerrClient>(host.Services.GetRequiredService<ISeerrClient>());

        Assert.Equal([null, null], seerr.HistoryCalls);
    }

    private static ServiceProvider Build(Dictionary<string, string?> values)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(values)
            .Build();

        var services = new ServiceCollection();
        services.AddCleanarrSeerr(configuration);
        services.AddCleanarrApplication();

        return services.BuildServiceProvider(true);
    }

    // Runs the startup validation that the host runs for ValidateOnStart, and returns every failure message.
    private static IReadOnlyList<string> StartupFailures(IServiceProvider provider)
    {
        try
        {
            // Without any ValidateOnStart registration there is nothing to validate.
            var validator = provider.GetService<IAsyncStartupValidator>();

            if (validator is null)
                return [];

            validator
                .ValidateAsync(CancellationToken.None)
                .GetAwaiter()
                .GetResult();

            return [];
        }
        catch (OptionsValidationException exception)
        {
            return exception.Failures.ToArray();
        }
        catch (AggregateException exception)
        {
            return exception
                .InnerExceptions
                .OfType<OptionsValidationException>()
                .SelectMany(static inner => inner.Failures)
                .ToArray();
        }
    }
}
