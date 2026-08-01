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

        using var provider = services.BuildServiceProvider(true);

        Assert.IsType<RadarrClient>(provider.GetRequiredService<IRadarrClient>());
        Assert.IsType<SonarrClient>(provider.GetRequiredService<ISonarrClient>());
        Assert.IsType<PlexClient>(provider.GetRequiredService<IPlexClient>());
        Assert.IsType<TautulliClient>(provider.GetRequiredService<ITautulliClient>());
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
