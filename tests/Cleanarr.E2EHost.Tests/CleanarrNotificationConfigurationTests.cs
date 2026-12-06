using Cleanarr.Notifications;
using Cleanarr.Services;
using Microsoft.Extensions.Configuration;

namespace Cleanarr.E2EHost.Tests;

/// <summary>
///     Design 10 sections 8.2 and 13.4: the <c>Notifications</c> keys validated before the host is built, the way
///     <c>Program.cs</c> does it. Every failure names the key and never the value, and a configured channel only
///     validates and registers.
/// </summary>
public sealed class CleanarrNotificationConfigurationTests
{
    private const string Token = "987654321:CLEANARR-TEST-TOKEN_zz9q";
    private const string ChatId = "-1009876543210123";
    private const string WebhookUrl = "https://receiver.cleanarr-hook-host.example/CLEANARR-HOOK-PATH-q7x?key=CLEANARR-HOOK-QUERY-k3v";
    private const string Authorization = "Bearer CLEANARR-HOOK-AUTH-w8m";

    [Fact]
    public void NoKeys_RegisterNoClient()
    {
        using var provider = Register([], out var warnings);

        Assert.Empty(warnings);
        Assert.Null(provider.GetService<ITelegramNotificationClient>());
        Assert.Null(provider.GetService<IWebhookNotificationClient>());

        var configuration = provider.GetRequiredService<NotificationConfiguration>();
        Assert.False(configuration.AnyChannel);
        Assert.Equal(TimeSpan.FromSeconds(10), configuration.Timeout);
        Assert.Null(configuration.LinkBaseUrl);
        Assert.False(configuration.AllowTitles);
    }

    [Fact]
    public void BlankPlaceholders_ConfigureNothing()
    {
        // The shape of empty lines in cleanarr.env.
        using var provider = Register(new()
        {
            [CleanarrNotificationConfiguration.TelegramBotTokenKey] = "",
            [CleanarrNotificationConfiguration.TelegramChatIdKey] = " ",
            [CleanarrNotificationConfiguration.WebhookUrlKey] = "",
            [CleanarrNotificationConfiguration.WebhookAuthorizationHeaderKey] = "",
            [CleanarrNotificationConfiguration.TimeoutKey] = "",
            [CleanarrNotificationConfiguration.LinkBaseUrlKey] = "",
            [CleanarrNotificationConfiguration.AllowTitlesKey] = "",
        }, out _);

        Assert.False(provider.GetRequiredService<NotificationConfiguration>().AnyChannel);
        Assert.Null(provider.GetService<ITelegramNotificationClient>());
    }

    [Fact]
    public void BothChannels_RegisterTheirClientsAndPinTheValues()
    {
        using var provider = Register(new()
        {
            [CleanarrNotificationConfiguration.TelegramBotTokenKey] = Token,
            [CleanarrNotificationConfiguration.TelegramChatIdKey] = ChatId,
            [CleanarrNotificationConfiguration.WebhookUrlKey] = WebhookUrl,
            [CleanarrNotificationConfiguration.WebhookAuthorizationHeaderKey] = Authorization,
            [CleanarrNotificationConfiguration.TimeoutKey] = "15",
            [CleanarrNotificationConfiguration.LinkBaseUrlKey] = "https://cleanarr.home.example/prefix",
            [CleanarrNotificationConfiguration.AllowTitlesKey] = "True",
        }, out var warnings);

        Assert.Empty(warnings);
        Assert.NotNull(provider.GetService<ITelegramNotificationClient>());
        Assert.NotNull(provider.GetService<IWebhookNotificationClient>());

        var configuration = provider.GetRequiredService<NotificationConfiguration>();
        Assert.True(configuration.IsConfigured(NotificationChannelKind.Telegram));
        Assert.True(configuration.IsConfigured(NotificationChannelKind.Webhook));
        Assert.False(configuration.Webhook!.UsesPlainHttp);
        Assert.Equal(TimeSpan.FromSeconds(15), configuration.Timeout);
        Assert.Equal("https://cleanarr.home.example/prefix/", configuration.LinkBaseUrl!.AbsoluteUri);
        Assert.True(configuration.AllowTitles);
    }

    [Fact]
    public void APlainHttpWebhook_IsAllowedWithAWarningNamingTheKey()
    {
        using var provider = Register(new()
        {
            [CleanarrNotificationConfiguration.WebhookUrlKey] = "http://receiver.cleanarr-hook-host.example/CLEANARR-HOOK-PATH-q7x",
            [CleanarrNotificationConfiguration.WebhookAuthorizationHeaderKey] = Authorization,
        }, out var warnings);

        Assert.True(provider.GetRequiredService<NotificationConfiguration>().Webhook!.UsesPlainHttp);

        var warning = Assert.Single(warnings);
        Assert.Contains(CleanarrNotificationConfiguration.WebhookUrlKey, warning, StringComparison.Ordinal);
        AssertNoValue(warning);
    }

    [Fact]
    public void ALinkBaseMatchingASubdomainWildcardInAllowedHosts_IsAccepted()
    {
        using var provider = Register(new()
        {
            ["AllowedHosts"] = "localhost;*.home.example",
            [CleanarrNotificationConfiguration.LinkBaseUrlKey] = "https://cleanarr.home.example:8443/",
        }, out _);

        Assert.Equal("https://cleanarr.home.example:8443/",
            provider.GetRequiredService<NotificationConfiguration>().LinkBaseUrl!.AbsoluteUri);
    }

    public static TheoryData<string, string, string?> Invalid() =>
        new()
        {
            { CleanarrNotificationConfiguration.TelegramBotTokenKey, CleanarrNotificationConfiguration.TelegramBotTokenKey, null },
            { CleanarrNotificationConfiguration.TelegramChatIdKey, CleanarrNotificationConfiguration.TelegramChatIdKey, null },
            { CleanarrNotificationConfiguration.TelegramBotTokenKey, CleanarrNotificationConfiguration.TelegramBotTokenKey, Token + "/x" },
            { CleanarrNotificationConfiguration.TelegramBotTokenKey, CleanarrNotificationConfiguration.TelegramBotTokenKey, Token + ".x" },
            { CleanarrNotificationConfiguration.TelegramBotTokenKey, CleanarrNotificationConfiguration.TelegramBotTokenKey, "telegram://" + Token + "@telegram?chats=" + ChatId },
            { CleanarrNotificationConfiguration.TelegramBotTokenKey, CleanarrNotificationConfiguration.TelegramBotTokenKey, "https://api.telegram.org/bot" + Token },
            { CleanarrNotificationConfiguration.TelegramChatIdKey, CleanarrNotificationConfiguration.TelegramChatIdKey, "@cleanarrchannel" },
            { CleanarrNotificationConfiguration.TelegramChatIdKey, CleanarrNotificationConfiguration.TelegramChatIdKey, "0" },
            { CleanarrNotificationConfiguration.TelegramChatIdKey, CleanarrNotificationConfiguration.TelegramChatIdKey, "+1009876543210123" },
            { CleanarrNotificationConfiguration.WebhookAuthorizationHeaderKey, CleanarrNotificationConfiguration.WebhookUrlKey, null },
            { CleanarrNotificationConfiguration.WebhookUrlKey, CleanarrNotificationConfiguration.WebhookUrlKey, WebhookUrl + "#frag" },
            { CleanarrNotificationConfiguration.WebhookUrlKey, CleanarrNotificationConfiguration.WebhookUrlKey, "ftp://receiver.cleanarr-hook-host.example/CLEANARR-HOOK-PATH-q7x" },
            { CleanarrNotificationConfiguration.WebhookUrlKey, CleanarrNotificationConfiguration.WebhookUrlKey, "https://user:CLEANARR-HOOK-AUTH-w8m@receiver.cleanarr-hook-host.example/" },
            { CleanarrNotificationConfiguration.WebhookAuthorizationHeaderKey, CleanarrNotificationConfiguration.WebhookAuthorizationHeaderKey, Authorization + "\r\nX-Injected: CLEANARR-HOOK-AUTH-w8m" },
            { CleanarrNotificationConfiguration.TimeoutKey, CleanarrNotificationConfiguration.TimeoutKey, "21" },
            { CleanarrNotificationConfiguration.TimeoutKey, CleanarrNotificationConfiguration.TimeoutKey, "CLEANARR-HOOK-PATH-q7x" },
            { CleanarrNotificationConfiguration.LinkBaseUrlKey, CleanarrNotificationConfiguration.LinkBaseUrlKey, "https://receiver.cleanarr-hook-host.example/?q=CLEANARR-HOOK-QUERY-k3v" },
            { CleanarrNotificationConfiguration.LinkBaseUrlKey, CleanarrNotificationConfiguration.LinkBaseUrlKey, "https://receiver.cleanarr-hook-host.example/" },
            { CleanarrNotificationConfiguration.AllowTitlesKey, CleanarrNotificationConfiguration.AllowTitlesKey, "CLEANARR-HOOK-PATH-q7x" },
        };

    /// <summary>
    ///     Sets <paramref name="key" /> to <paramref name="value" />, or, with no value, sets only the channel's other
    ///     key, and expects a failure naming <paramref name="expectedKey" /> with no configured value in it.
    /// </summary>
    [Theory]
    [MemberData(nameof(Invalid))]
    public void AnInvalidValue_StopsStartupNamingTheKeyButNotTheValue(string key, string expectedKey, string? value)
    {
        var values = new Dictionary<string, string?>();

        if (value is not null)
        {
            values[key] = value;

            // Completes the channel so the failure is about this key.
            if (key == CleanarrNotificationConfiguration.TelegramBotTokenKey)
                values[CleanarrNotificationConfiguration.TelegramChatIdKey] = ChatId;
            else if (key == CleanarrNotificationConfiguration.TelegramChatIdKey)
                values[CleanarrNotificationConfiguration.TelegramBotTokenKey] = Token;
            else if (key == CleanarrNotificationConfiguration.WebhookAuthorizationHeaderKey)
                values[CleanarrNotificationConfiguration.WebhookUrlKey] = WebhookUrl;
        }
        else if (key == CleanarrNotificationConfiguration.TelegramBotTokenKey)
            values[CleanarrNotificationConfiguration.TelegramChatIdKey] = ChatId;
        else if (key == CleanarrNotificationConfiguration.TelegramChatIdKey)
            values[CleanarrNotificationConfiguration.TelegramBotTokenKey] = Token;
        else
            values[key] = Authorization;

        var error = Assert.Throws<InvalidOperationException>(() => Register(values, out _));

        Assert.StartsWith("Cleanarr will not start: ", error.Message, StringComparison.Ordinal);
        Assert.Contains(expectedKey, error.Message, StringComparison.Ordinal);
        AssertNoValue(error.ToString());
    }

    private static void AssertNoValue(string text)
    {
        foreach (var secret in new[]
                 {
                     "CLEANARR-TEST-TOKEN", "987654321", "1009876543210123", "cleanarr-hook-host", "CLEANARR-HOOK-PATH",
                     "CLEANARR-HOOK-QUERY", "CLEANARR-HOOK-AUTH", "cleanarrchannel",
                 })
            Assert.DoesNotContain(secret, text, StringComparison.OrdinalIgnoreCase);
    }

    private static ServiceProvider Register(Dictionary<string, string?> values, out IReadOnlyList<string> warnings)
    {
        values.TryAdd("AllowedHosts", "localhost;cleanarr.home.example");

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(values)
            .Build();

        var services = new ServiceCollection();
        warnings = services.AddCleanarrNotifications(configuration);

        return services.BuildServiceProvider(true);
    }
}
