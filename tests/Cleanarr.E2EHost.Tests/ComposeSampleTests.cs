using System.Reflection;
using Cleanarr.Authentication;
using Cleanarr.Plex;
using Cleanarr.Radarr;
using Cleanarr.Seerr;
using Cleanarr.Sonarr;
using Cleanarr.Storage;
using Cleanarr.Tautulli;
using Cleanarr.Tmdb;
using Microsoft.Extensions.Configuration;

namespace Cleanarr.E2EHost.Tests;

/// <summary>
///     The Compose sample's configuration template lists only keys the application reads, so a renamed option cannot
///     leave the template pointing at a key that silently does nothing.
/// </summary>
public sealed class ComposeSampleTests
{
    /// <summary>Keys read directly from configuration rather than through an options class.</summary>
    private static readonly string[] DirectlyReadKeys =
    [
        CleanarrAuthConfiguration.UsernameKey,
        CleanarrAuthConfiguration.PasswordHashKey,
        CleanarrAuthConfiguration.RequireSecureCookieKey,
        CleanarrAuthConfiguration.AllowedHostsKey,
        CleanarrReverseProxyConfiguration.TrustedProxiesKey,
        "Ranking:ScheduleInterval",
        "Ranking:RunOnStartup",
        Cleanarr.Services.CleanarrAutomationConfiguration.AllowExecutionKey,
        "OTEL_EXPORTER_OTLP_ENDPOINT",
        Cleanarr.Services.CleanarrNotificationConfiguration.TimeoutKey,
        Cleanarr.Services.CleanarrNotificationConfiguration.LinkBaseUrlKey,
        Cleanarr.Services.CleanarrNotificationConfiguration.AllowTitlesKey,
    ];

    [Fact]
    public void CleanarrEnvTemplate_ListsOnlyKeysTheApplicationReads()
    {
        var known = DirectlyReadKeys
            .Concat(OptionKeys<RadarrOptions>("Radarr"))
            .Concat(OptionKeys<SonarrOptions>("Sonarr"))
            .Concat(OptionKeys<PlexOptions>("Plex"))
            .Concat(OptionKeys<TautulliOptions>("Tautulli"))
            .Concat(OptionKeys<TmdbOptions>("Tmdb"))
            .Concat(OptionKeys<SeerrOptions>("Seerr"))
            .Concat(OptionKeys<Cleanarr.Notifications.NotificationOptions>(Cleanarr.Notifications.NotificationOptions.SectionName))
            .Concat(OptionKeys<Cleanarr.Notifications.TelegramNotificationOptions>(
                Cleanarr.Notifications.TelegramNotificationOptions.SectionName))
            .Concat(OptionKeys<Cleanarr.Notifications.WebhookNotificationOptions>(
                Cleanarr.Notifications.WebhookNotificationOptions.SectionName))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        // Storage keys are indexed and named by the owner, so the storage reader itself decides whether it reads them.
        var keys = TemplateKeys()
            .Where(key => !IsStorageKey(key))
            .ToList();

        Assert.NotEmpty(keys);
        Assert.Contains(CleanarrAuthConfiguration.UsernameKey, keys);
        Assert.Contains(CleanarrAuthConfiguration.PasswordHashKey, keys);
        Assert.Contains(Cleanarr.Services.CleanarrNotificationConfiguration.TelegramBotTokenKey, keys);
        Assert.Contains(Cleanarr.Services.CleanarrNotificationConfiguration.WebhookAuthorizationHeaderKey, keys);
        Assert.All(keys, key => Assert.True(known.Contains(key), $"cleanarr.env.example lists {key}, which nothing reads."));
    }

    [Fact]
    public void CleanarrEnvTemplate_StorageKeysAreAllReadByTheStorageReader()
    {
        var entries = TemplateEntries()
            .Where(entry => IsStorageKey(entry.Key))
            .ToList();

        Assert.NotEmpty(entries);

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(entries.Select(entry => new KeyValuePair<string, string?>(entry.Key, entry.Value)))
            .Build();

        var options = CleanarrStorageConfiguration.Read(configuration);

        Assert.Empty(options.UnrecognisedKeys);
        Assert.NotEmpty(options.PathMappings);
        Assert.All(options.PathMappings,
            mapping => Assert.False(string.IsNullOrEmpty(mapping.Source) || string.IsNullOrEmpty(mapping.RemotePath) ||
                                    string.IsNullOrEmpty(mapping.Volume)));
    }

    [Fact]
    public void CleanarrEnvTemplate_HasNoValuesForSecrets()
    {
        string[] secrets =
        [
            "Auth:Username", "Auth:PasswordHash", "Radarr:ApiKey", "Sonarr:ApiKey", "Plex:Token",
            "Plex:ClientIdentifier", "Tautulli:ApiKey", "Tmdb:AccessToken", "Tmdb:ApiKey", "Seerr:ApiKey",
            "Notifications:Telegram:BotToken", "Notifications:Telegram:ChatId", "Notifications:Webhook:Url",
            "Notifications:Webhook:AuthorizationHeader",
        ];

        foreach (var (key, value) in TemplateEntries())
            if (secrets.Contains(key, StringComparer.OrdinalIgnoreCase))
                Assert.True(value.Length == 0, $"cleanarr.env.example has a value for {key}.");
    }

    /// <summary>Every <c>KEY=value</c> line, commented or not, with <c>__</c> mapped to <c>:</c>.</summary>
    private static IEnumerable<(string Key, string Value)> TemplateEntries()
    {
        foreach (var rawLine in File.ReadAllLines(TemplatePath()))
        {
            var line = rawLine.TrimStart('#', ' ');
            var separator = line.IndexOf('=');

            if (separator <= 0 || line[..separator].Contains(' '))
                continue;

            yield return (line[..separator].Replace("__", ":", StringComparison.Ordinal), line[(separator + 1)..]);
        }
    }

    private static bool IsStorageKey(string key) =>
        key.StartsWith(CleanarrStorageConfiguration.SectionName + ":", StringComparison.OrdinalIgnoreCase);

    private static IEnumerable<string> TemplateKeys() =>
        TemplateEntries().Select(entry => entry.Key);

    private static IEnumerable<string> OptionKeys<TOptions>(string section) =>
        typeof(TOptions)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(property => property.CanWrite)
            .Select(property => $"{section}:{property.Name}");

    private static string TemplatePath()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "deploy", "compose", "cleanarr.env.example");

            if (File.Exists(candidate))
                return candidate;
        }

        throw new FileNotFoundException("deploy/compose/cleanarr.env.example was not found above the test output.");
    }
}
