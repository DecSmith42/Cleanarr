using Microsoft.Extensions.Http;
using Microsoft.Extensions.Logging;

namespace Cleanarr.Integrations.Tests;

public sealed class DependencyInjectionTests
{
    [Fact]
    public void RegistrationsResolveAllClientInterfacesWithValidOptions()
    {
        var services = new ServiceCollection();
        services.AddRadarrClient(options => SetArrOptions(options, "https://radarr.example", "radarr-key"));
        services.AddSonarrClient(options => SetArrOptions(options, "https://sonarr.example", "sonarr-key"));
        services.AddPlexClient(SetValidPlexOptions);

        services.AddTautulliClient(options =>
        {
            options.BaseUrl = "https://tautulli.example";
            options.ApiKey = "tautulli-key";
        });

        services.AddSeerrClient(options => SetSeerrOptions(options, "https://seerr.example", "seerr-key"));

        using var provider = services.BuildServiceProvider(true);

        Assert.IsType<RadarrClient>(provider.GetRequiredService<IRadarrClient>());
        Assert.IsType<SonarrClient>(provider.GetRequiredService<ISonarrClient>());
        Assert.IsType<PlexClient>(provider.GetRequiredService<IPlexClient>());
        Assert.IsType<TautulliClient>(provider.GetRequiredService<ITautulliClient>());
        Assert.IsType<SeerrClient>(provider.GetRequiredService<ISeerrClient>());
    }

    [Theory]
    [InlineData("relative/url")]
    [InlineData("https://seerr.example/?apikey=secret")]
    [InlineData("https://seerr.example/#fragment")]
    [InlineData("ftp://seerr.example")]
    [InlineData("file:///srv/seerr")]
    [InlineData("http:///no-host")]
    [InlineData("")]
    public void SeerrRegistrationRejectsInvalidBaseUrls(string baseUrl)
    {
        var failures = SeerrStartupFailures(options => SetSeerrOptions(options, baseUrl, "seerr-key"));

        Assert.Contains("Seerr BaseUrl must be an absolute HTTP or HTTPS URL without a query or fragment.", failures);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("key\r\ninjected")]
    [InlineData("key\ninjected")]
    public void SeerrRegistrationRejectsBlankOrMultiLineApiKeys(string apiKey)
    {
        var failures = SeerrStartupFailures(options => SetSeerrOptions(options, "https://seerr.example", apiKey));

        Assert.Contains("Seerr ApiKey must not be blank or contain line breaks.", failures);
    }

    [Theory]
    [InlineData("PageSize", 0)]
    [InlineData("PageSize", 501)]
    [InlineData("MaxRequests", 0)]
    [InlineData("MaxRequests", 1_000_001)]
    [InlineData("MaxUsers", 0)]
    [InlineData("MaxUsers", 1_000_001)]
    [InlineData("MaxRateLimitRetries", -1)]
    [InlineData("MaxRateLimitRetries", 6)]
    [InlineData("TimeoutSeconds", 0)]
    [InlineData("TimeoutSeconds", 301)]
    public void SeerrRegistrationRejectsOutOfRangeLimits(string option, int value)
    {
        var failures = SeerrStartupFailures(options =>
        {
            SetSeerrOptions(options, "https://seerr.example", "seerr-key");

            switch (option)
            {
                case "PageSize":
                    options.PageSize = value;

                    break;
                case "MaxRequests":
                    options.MaxRequests = value;

                    break;
                case "MaxUsers":
                    options.MaxUsers = value;

                    break;
                case "MaxRateLimitRetries":
                    options.MaxRateLimitRetries = value;

                    break;
                case "TimeoutSeconds":
                    options.Timeout = TimeSpan.FromSeconds(value);

                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(option), option, null);
            }
        });

        Assert.Single(failures);
        Assert.StartsWith($"Seerr {option.Replace("Seconds", string.Empty, StringComparison.Ordinal)} must be between",
            failures[0],
            StringComparison.Ordinal);
    }

    [Fact]
    public void SeerrRegistrationAcceptsTheBoundaryLimits()
    {
        var failures = SeerrStartupFailures(options =>
        {
            SetSeerrOptions(options, "https://seerr.example", "seerr-key");
            options.PageSize = 500;
            options.MaxRequests = 1_000_000;
            options.MaxUsers = 1_000_000;
            options.MaxRateLimitRetries = 5;
            options.Timeout = TimeSpan.FromMinutes(5);
        });

        Assert.Empty(failures);
    }

    [Fact]
    public async Task SeerrClientHasNoLoggingHandlers()
    {
        // The same check finds the default logging handlers on Sonarr, which keeps them, so it is not vacuous.
        var sonarr = await CapturedHttpLogCategoriesAsync(services =>
                services.AddSonarrClient(options => SetArrOptions(options, "https://sonarr.example", "sonarr-key")),
            static provider => provider.GetRequiredService<ISonarrClient>().GetSystemStatusAsync());

        Assert.Contains(sonarr, static category => category.StartsWith("System.Net.Http.HttpClient.", StringComparison.Ordinal));

        var seerr = await CapturedHttpLogCategoriesAsync(services =>
                services.AddSeerrClient(options => SetSeerrOptions(options, "https://seerr.example", "seerr-key")),
            static provider => provider.GetRequiredService<ISeerrClient>().GetStatusAsync());

        Assert.DoesNotContain(seerr, static category => category.StartsWith("System.Net.Http.HttpClient.", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("radarr")]
    [InlineData("sonarr")]
    [InlineData("plex")]
    [InlineData("tautulli")]
    public void RegistrationsRejectInvalidUrls(string service)
    {
        Action<IServiceCollection> registration = service switch
        {
            "radarr" => services => services.AddRadarrClient(options => SetArrOptions(options, "relative/url", "key")),
            "sonarr" => services => services.AddSonarrClient(options => SetArrOptions(options, "relative/url", "key")),
            "plex" => services => services.AddPlexClient(options =>
            {
                SetValidPlexOptions(options);
                options.BaseUrl = "relative/url";
            }),
            "tautulli" => services => services.AddTautulliClient(options =>
            {
                options.BaseUrl = "relative/url";
                options.ApiKey = "key";
            }),
            _ => throw new ArgumentOutOfRangeException(nameof(service), service, null),
        };

        AssertOptionsValidation(registration, service);
    }

    [Theory]
    [InlineData("radarr")]
    [InlineData("sonarr")]
    [InlineData("plex")]
    [InlineData("tautulli")]
    public void RegistrationsRejectBlankCredentials(string service)
    {
        Action<IServiceCollection> registration = service switch
        {
            "radarr" => services =>
                services.AddRadarrClient(options => SetArrOptions(options, "https://radarr.example", " ")),
            "sonarr" => services =>
                services.AddSonarrClient(options => SetArrOptions(options, "https://sonarr.example", " ")),
            "plex" => services => services.AddPlexClient(options =>
            {
                SetValidPlexOptions(options);
                options.Token = " ";
            }),
            "tautulli" => services => services.AddTautulliClient(options =>
            {
                options.BaseUrl = "https://tautulli.example";
                options.ApiKey = " ";
            }),
            _ => throw new ArgumentOutOfRangeException(nameof(service), service, null),
        };

        AssertOptionsValidation(registration, service);
    }

    [Theory]
    [InlineData("radarr")]
    [InlineData("sonarr")]
    [InlineData("plex")]
    public void HeaderCredentialsRejectLineBreaks(string service)
    {
        const string invalidCredential = "key\r\ninjected";

        Action<IServiceCollection> registration = service switch
        {
            "radarr" => services =>
                services.AddRadarrClient(options =>
                    SetArrOptions(options, "https://radarr.example", invalidCredential)),
            "sonarr" => services =>
                services.AddSonarrClient(options =>
                    SetArrOptions(options, "https://sonarr.example", invalidCredential)),
            "plex" => services => services.AddPlexClient(options =>
            {
                SetValidPlexOptions(options);
                options.Token = invalidCredential;
            }),
            _ => throw new ArgumentOutOfRangeException(nameof(service), service, null),
        };

        AssertOptionsValidation(registration, service);
    }

    [Theory]
    [InlineData("ClientIdentifier")]
    [InlineData("Product")]
    [InlineData("Version")]
    public void PlexRegistrationRejectsBlankIdentityOptions(string optionName)
    {
        Action<IServiceCollection> registration = services => services.AddPlexClient(options =>
        {
            SetValidPlexOptions(options);
            SetPlexIdentityOption(options, optionName, " ");
        });

        AssertOptionsValidation(registration, "plex");
    }

    [Theory]
    [InlineData("ClientIdentifier")]
    [InlineData("Product")]
    [InlineData("Version")]
    public void PlexRegistrationRejectsLineBreaksInIdentityOptions(string optionName)
    {
        Action<IServiceCollection> registration = services => services.AddPlexClient(options =>
        {
            SetValidPlexOptions(options);
            SetPlexIdentityOption(options, optionName, "value\ninjected");
        });

        AssertOptionsValidation(registration, "plex");
    }

    private static void AssertOptionsValidation(Action<IServiceCollection> registration, string service)
    {
        var services = new ServiceCollection();
        registration(services);
        using var provider = services.BuildServiceProvider(true);

        _ = service switch
        {
            "radarr" => Assert.Throws<OptionsValidationException>(provider.GetRequiredService<IRadarrClient>),
            "sonarr" => Assert.Throws<OptionsValidationException>(provider.GetRequiredService<ISonarrClient>),
            "plex" => Assert.Throws<OptionsValidationException>(provider.GetRequiredService<IPlexClient>),
            "tautulli" => Assert.Throws<OptionsValidationException>(provider.GetRequiredService<ITautulliClient>),
            _ => throw new ArgumentOutOfRangeException(nameof(service), service, null),
        };
    }

    private static void SetArrOptions(RadarrOptions options, string baseUrl, string apiKey)
    {
        options.BaseUrl = baseUrl;
        options.ApiKey = apiKey;
    }

    private static void SetArrOptions(SonarrOptions options, string baseUrl, string apiKey)
    {
        options.BaseUrl = baseUrl;
        options.ApiKey = apiKey;
    }

    private static void SetSeerrOptions(SeerrOptions options, string baseUrl, string apiKey)
    {
        options.BaseUrl = baseUrl;
        options.ApiKey = apiKey;
    }

    // Runs the startup validation that the host runs for ValidateOnStart, and returns every failure message.
    private static IReadOnlyList<string> SeerrStartupFailures(Action<SeerrOptions> configure)
    {
        var services = new ServiceCollection();
        services.AddSeerrClient(configure);
        using var provider = services.BuildServiceProvider(true);

        try
        {
            provider.GetRequiredService<IAsyncStartupValidator>().ValidateAsync(CancellationToken.None).GetAwaiter().GetResult();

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

    private static async Task<IReadOnlyList<string>> CapturedHttpLogCategoriesAsync(
        Action<IServiceCollection> register,
        Func<IServiceProvider, Task> call)
    {
        var logs = new CategoryCapturingLoggerProvider();
        var services = new ServiceCollection();
        services.AddLogging(builder => builder.AddProvider(logs));
        register(services);

        // Every client name gets the same handler, so the call never leaves the process.
        services.ConfigureAll<HttpClientFactoryOptions>(options => options.HttpMessageHandlerBuilderActions.Add(
            static builder => builder.PrimaryHandler = SnapshotHttpMessageHandler.Returning(HttpStatusCode.Forbidden)));

        await using var provider = services.BuildServiceProvider(true);

        await Assert.ThrowsAnyAsync<HttpRequestException>(() => call(provider));

        return logs.Categories;
    }

    private sealed class CategoryCapturingLoggerProvider : ILoggerProvider
    {
        private readonly List<string> _categories = [];

        public IReadOnlyList<string> Categories
        {
            get
            {
                lock (_categories)
                {
                    return _categories.ToArray();
                }
            }
        }

        public ILogger CreateLogger(string categoryName) => new CategoryLogger(this, categoryName);

        public void Dispose() { }

        private void Record(string category)
        {
            lock (_categories)
            {
                _categories.Add(category);
            }
        }

        private sealed class CategoryLogger(CategoryCapturingLoggerProvider owner, string category) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull =>
                null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(
                LogLevel logLevel,
                EventId eventId,
                TState state,
                Exception? exception,
                Func<TState, Exception?, string> formatter) =>
                owner.Record(category);
        }
    }

    private static void SetValidPlexOptions(PlexOptions options)
    {
        options.BaseUrl = "https://plex.example";
        options.Token = "plex-token";
        options.ClientIdentifier = "cleanarr-tests";
        options.Product = "Cleanarr Tests";
        options.Version = "1.0.0";
    }

    private static void SetPlexIdentityOption(PlexOptions options, string optionName, string value)
    {
        switch (optionName)
        {
            case "ClientIdentifier":
                options.ClientIdentifier = value;

                break;
            case "Product":
                options.Product = value;

                break;
            case "Version":
                options.Version = value;

                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(optionName), optionName, null);
        }
    }
}
