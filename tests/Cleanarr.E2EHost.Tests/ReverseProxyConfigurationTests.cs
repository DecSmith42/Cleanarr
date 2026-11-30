using Cleanarr.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Cleanarr.E2EHost.Tests;

/// <summary>
///     Trusted-proxy validation, the pinned forwarded-headers options, the post-build check, and the scheme guard, with
///     no host involved.
/// </summary>
public sealed class ReverseProxyConfigurationTests
{
    private const string Key = CleanarrReverseProxyConfiguration.TrustedProxiesKey;

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public void Validate_Unset_IsOff(string? trustedProxies) =>
        Assert.True(CleanarrReverseProxyConfiguration
            .Validate(Configuration(trustedProxies))
            .IsEmpty);

    [Theory]
    [InlineData("192.0.2.20", 1)]
    [InlineData("127.0.0.1;::1", 2)]
    [InlineData("::1/128", 1)]
    [InlineData("172.30.0.0/24", 1)]
    [InlineData("2001:db8:1234::/48", 1)]
    [InlineData("10.0.0.0/8", 1)]
    [InlineData("fe80::1", 1)]
    [InlineData("192.0.2.20;198.51.100.0/24;2001:db8::7", 3)]
    public void Validate_SafeEntries_Pass(string trustedProxies, int count)
    {
        var set = CleanarrReverseProxyConfiguration.Validate(Configuration(trustedProxies));

        Assert.Equal(count, set.Count);
    }

    [Theory]
    [InlineData("*")]
    [InlineData("0.0.0.0")]
    [InlineData("::")]
    [InlineData("[::]")]
    [InlineData("0.0.0.0/0")]
    [InlineData("::/0")]
    [InlineData("0.0.0.0/1;128.0.0.0/1")]
    [InlineData("128.0.0.0/1")]
    [InlineData("0.0.0.0/8")]
    [InlineData("10.0.0.0/7")]
    [InlineData("2001:db8::/47")]
    [InlineData("192.0.2.5/24")]
    [InlineData("10.0.0.1/33")]
    [InlineData("2001:db8::/129")]
    [InlineData("192.0.2.0/")]
    [InlineData("192.0.2.0/+24")]
    [InlineData("192.0.2.0/024")]
    [InlineData("192.0.2.0/24/1")]
    [InlineData("fe80::1%3")]
    [InlineData("fe80::1%3/128")]
    [InlineData("fe80::1%eth0")]
    [InlineData("224.0.0.1")]
    [InlineData("239.255.255.255/32")]
    [InlineData("255.255.255.255")]
    [InlineData("255.0.0.0/8")]
    [InlineData("ff02::1")]
    [InlineData("ff00::/48")]
    [InlineData("::ffff:192.0.2.20")]
    [InlineData("::ffff:192.0.2.0/120")]
    [InlineData("::ffff:0:0/96")]
    [InlineData("::ffff:0:0/97")]
    [InlineData("::192.0.2.20")]
    [InlineData("::/96")]
    [InlineData("::/80")]
    [InlineData("::/64")]
    [InlineData("::/48")]
    [InlineData("::/128")]
    [InlineData("proxy.home.example")]
    [InlineData("10.1")]
    [InlineData("010.0.0.1")]
    [InlineData("[::1]")]
    [InlineData("a;;b")]
    [InlineData("192.0.2.20;")]
    [InlineData(";192.0.2.20")]
    [InlineData(" 192.0.2.20")]
    [InlineData("192.0.2.20 ")]
    [InlineData("192.0.2.20;proxy.home.example")]
    public void Validate_UnsafeEntries_Throw(string trustedProxies)
    {
        var exception = Assert.Throws<InvalidOperationException>(() =>
            CleanarrReverseProxyConfiguration.Validate(Configuration(trustedProxies)));

        Assert.StartsWith("Cleanarr will not start:", exception.Message);
        Assert.Contains(Key, exception.Message);
    }

    [Fact]
    public void Validate_ArrayForm_Throws()
    {
        var configuration = Build(new()
        {
            [$"{Key}:0"] = "192.0.2.20",
        });

        var exception = Assert.Throws<InvalidOperationException>(() =>
            CleanarrReverseProxyConfiguration.Validate(configuration));

        Assert.Contains(Key, exception.Message);
    }

    [Theory]
    [InlineData("true", null)]
    [InlineData("true", "192.0.2.20")]
    [InlineData("false", null)]
    [InlineData("", "192.0.2.20")]
    public void Validate_FrameworkSwitch_Throws(string value, string? trustedProxies)
    {
        var configuration = Build(new()
        {
            [CleanarrReverseProxyConfiguration.FrameworkSwitchKey] = value,
            [Key] = trustedProxies,
        });

        var exception = Assert.Throws<InvalidOperationException>(() =>
            CleanarrReverseProxyConfiguration.Validate(configuration));

        Assert.Contains(CleanarrReverseProxyConfiguration.FrameworkSwitchKey, exception.Message);
        Assert.Contains("ASPNETCORE_FORWARDEDHEADERS_ENABLED", exception.Message);
    }

    [Fact]
    public void AddCleanarrAuthentication_FrameworkSwitch_Throws()
    {
        var configuration = AuthConfiguration(null, ("FORWARDEDHEADERS_ENABLED", "true"));

        var exception = Assert.Throws<InvalidOperationException>(() =>
            new ServiceCollection().AddCleanarrAuthentication(configuration));

        Assert.Contains(CleanarrReverseProxyConfiguration.FrameworkSwitchKey, exception.Message);
    }

    [Theory]
    [InlineData("synthetic-sentinel.example")]
    [InlineData("10.99.99.99/7")]
    [InlineData("10.99.99.99/24")]
    [InlineData("::ffff:10.99.99.99")]
    [InlineData("10.99.99.99;;10.99.99.98")]
    public void Validate_ExceptionMessage_ContainsNoValues(string trustedProxies)
    {
        var exception = Assert.Throws<InvalidOperationException>(() =>
            CleanarrReverseProxyConfiguration.Validate(Configuration(trustedProxies)));

        Assert.DoesNotContain("sentinel", exception.Message);
        Assert.DoesNotContain("99", exception.Message);
    }

    [Fact]
    public void Options_WithTrustedProxies_AreProtoOnlyAndExact()
    {
        var options = ResolveOptions("192.0.2.20;172.30.0.0/24");

        Assert.Equal(ForwardedHeaders.XForwardedProto, options.ForwardedHeaders);
        Assert.Equal([IPAddress.Parse("192.0.2.20")], options.KnownProxies);
        Assert.Equal([System.Net.IPNetwork.Parse("172.30.0.0/24")], options.KnownIPNetworks);
        Assert.Equal(1, options.ForwardLimit);
        Assert.Empty(options.AllowedHosts);
    }

    [Fact]
    public void Options_WithoutTrustedProxies_ForwardNothing()
    {
        var options = ResolveOptions(null);

        Assert.Equal(ForwardedHeaders.None, options.ForwardedHeaders);
        Assert.Empty(options.KnownProxies);
        Assert.Empty(options.KnownIPNetworks);
    }

    [Fact]
    public void Options_LaterConfigure_IsOverridden()
    {
        var services = new ServiceCollection();

        services.Configure<ForwardedHeadersOptions>(options =>
        {
            options.ForwardedHeaders = ForwardedHeaders.All;
            options.ForwardLimit = null;
        });

        services.AddCleanarrAuthentication(AuthConfiguration("192.0.2.20"));
        services.Configure<ForwardedHeadersOptions>(options => options.KnownProxies.Add(IPAddress.Parse("198.51.100.1")));

        using var provider = services.BuildServiceProvider();

        var options = provider
            .GetRequiredService<IOptions<ForwardedHeadersOptions>>()
            .Value;

        Assert.Equal(ForwardedHeaders.XForwardedProto, options.ForwardedHeaders);
        Assert.Equal([IPAddress.Parse("192.0.2.20")], options.KnownProxies);
        Assert.Equal(1, options.ForwardLimit);
    }

    public static TheoryData<string> UnsafeOptions =>
        ["for", "host", "proto-without-lists", "proto-with-zero-network", "limit-2", "limit-null", "all"];

    [Theory]
    [MemberData(nameof(UnsafeOptions))]
    public void EnsureForwardedHeaders_UnsafeOptions_Throw(string variant)
    {
        using var host = HostWithOptions(options =>
        {
            options.ForwardedHeaders = ForwardedHeaders.XForwardedProto;
            options.KnownProxies.Add(IPAddress.Parse("192.0.2.20"));
            options.ForwardLimit = 1;

            switch (variant)
            {
                case "for":
                    options.ForwardedHeaders |= ForwardedHeaders.XForwardedFor;

                    break;
                case "host":
                    options.ForwardedHeaders |= ForwardedHeaders.XForwardedHost;

                    break;
                case "proto-without-lists":
                    // The framework defaults also trust ::1 and 127.0.0.0/8; both lists must be empty here.
                    options.KnownProxies.Clear();
                    options.KnownIPNetworks.Clear();

                    break;
                case "proto-with-zero-network":
                    options.KnownIPNetworks.Add(System.Net.IPNetwork.Parse("0.0.0.0/0"));

                    break;
                case "limit-2":
                    options.ForwardLimit = 2;

                    break;
                case "limit-null":
                    options.ForwardLimit = null;

                    break;
                case "all":
                    options.ForwardedHeaders = ForwardedHeaders.All;

                    break;
            }
        });

        Assert.Throws<InvalidOperationException>(() => host.EnsureCleanarrForwardedHeaders());
    }

    [Fact]
    public void EnsureForwardedHeaders_ProxyAddedAfterValidation_Throws()
    {
        using var host = new HostBuilder()
            .ConfigureServices(services =>
            {
                services.AddCleanarrAuthentication(AuthConfiguration("192.0.2.20"));

                services.PostConfigure<ForwardedHeadersOptions>(options =>
                    options.KnownIPNetworks.Add(System.Net.IPNetwork.Parse("10.0.0.0/8")));
            })
            .Build();

        Assert.Throws<InvalidOperationException>(() => host.EnsureCleanarrForwardedHeaders());
    }

    [Fact]
    public void EnsureForwardedHeaders_None_Passes()
    {
        using var host = HostWithOptions(options =>
        {
            options.ForwardedHeaders = ForwardedHeaders.None;
            options.ForwardLimit = 1;
        });

        host.EnsureCleanarrForwardedHeaders();
    }

    [Fact]
    public void EnsureForwardedHeaders_FrameworkDefaults_Pass()
    {
        // The defaults forward nothing, so a host that never configured the options is not refused.
        using var host = HostWithOptions(_ => { });

        host.EnsureCleanarrForwardedHeaders();
    }

    [Fact]
    public void EnsureForwardedHeaders_PinnedOptions_Pass()
    {
        using var host = new HostBuilder()
            .ConfigureServices(services => services.AddCleanarrAuthentication(AuthConfiguration("192.0.2.20;172.30.0.0/24")))
            .Build();

        host.EnsureCleanarrForwardedHeaders();
    }

    [Theory]
    [InlineData("192.0.2.20", "https", "https")]
    [InlineData("192.0.2.21", "https", "http")]
    [InlineData("::ffff:192.0.2.20", "https", "https")]
    [InlineData(null, "https", "http")]
    [InlineData("::ffff:172.30.0.10", "https", "https")]
    [InlineData("172.30.0.10", "HTTPS", "HTTPS")]
    [InlineData("192.0.2.20", "ftp", "http")]
    [InlineData("192.0.2.20", "https, http", "http")]
    [InlineData("192.0.2.20", "http, https", "https")]
    [InlineData("192.0.2.20", "http, ftp", "http")]
    [InlineData("192.0.2.20", "", "http")]
    public async Task Pipeline_AppliesOnlyTrustedHttpOrHttps(string? peer, string forwardedProto, string expectedScheme)
    {
        var context = await RunPipelineAsync(peer, ("X-Forwarded-Proto", forwardedProto));

        Assert.Equal(expectedScheme, context.Request.Scheme);
    }

    [Fact]
    public async Task Pipeline_SeveralHeaderLines_UsesTheLastValue()
    {
        var context = await RunPipelineAsync("192.0.2.20", ("X-Forwarded-Proto", "https"), ("X-Forwarded-Proto", "ftp"));

        Assert.Equal("http", context.Request.Scheme);
    }

    [Fact]
    public async Task Pipeline_TrustedPeer_NeverRewritesAddressOrHost()
    {
        var context = await RunPipelineAsync("192.0.2.20",
            ("X-Forwarded-Proto", "https"),
            ("X-Forwarded-For", "203.0.113.9"),
            ("X-Forwarded-Host", "evil.example"),
            ("X-Forwarded-Prefix", "/evil"));

        Assert.Equal("https", context.Request.Scheme);
        Assert.Equal(IPAddress.Parse("192.0.2.20"), context.Connection.RemoteIpAddress);
        Assert.Equal("cleanarr.home.example", context.Request.Host.Value);
        Assert.Equal("", context.Request.PathBase.Value);
    }

    [Fact]
    public void UseCleanarrAuthentication_WithoutForwardedHeaders_Throws()
    {
        using var provider = AuthServices(null).BuildServiceProvider();

        var app = new ApplicationBuilder(provider);

        var exception = Assert.Throws<InvalidOperationException>(() => app.UseCleanarrAuthentication());

        Assert.Contains(nameof(CleanarrAuthenticationExtensions.UseCleanarrForwardedHeaders), exception.Message);
    }

    [Fact]
    public void UseCleanarrAuthentication_AfterForwardedHeaders_Passes()
    {
        using var provider = AuthServices(null).BuildServiceProvider();

        var app = new ApplicationBuilder(provider);

        app.UseCleanarrForwardedHeaders();
        app.UseCleanarrAuthentication();
    }

    private static async Task<DefaultHttpContext> RunPipelineAsync(
        string? peer,
        params (string Name, string Value)[] headers)
    {
        using var provider = AuthServices("192.0.2.20;172.30.0.0/24").BuildServiceProvider();

        var forwarded = new ForwardedHeadersMiddleware(_ => Task.CompletedTask,
            NullLoggerFactory.Instance,
            provider.GetRequiredService<IOptions<ForwardedHeadersOptions>>());

        var guard = new ForwardedProtoGuardMiddleware(forwarded.Invoke);

        var context = new DefaultHttpContext();
        context.Request.Scheme = "http";
        context.Request.Host = new("cleanarr.home.example");
        context.Connection.RemoteIpAddress = peer is null ? null : IPAddress.Parse(peer);

        foreach (var group in headers.GroupBy(header => header.Name))
            context.Request.Headers[group.Key] = group
                .Select(header => header.Value)
                .ToArray();

        await guard.InvokeAsync(context);

        return context;
    }

    private static ForwardedHeadersOptions ResolveOptions(string? trustedProxies)
    {
        using var provider = AuthServices(trustedProxies).BuildServiceProvider();

        return provider
            .GetRequiredService<IOptions<ForwardedHeadersOptions>>()
            .Value;
    }

    private static ServiceCollection AuthServices(string? trustedProxies)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAntiforgery();
        services.AddCleanarrAuthentication(AuthConfiguration(trustedProxies));

        return services;
    }

    private static IHost HostWithOptions(Action<ForwardedHeadersOptions> configure) =>
        new HostBuilder()
            .ConfigureServices(services => services.Configure(configure))
            .Build();

    private static IConfiguration Configuration(string? trustedProxies) =>
        Build(new()
        {
            [Key] = trustedProxies,
        });

    private static IConfiguration AuthConfiguration(string? trustedProxies, params (string Key, string Value)[] extra)
    {
        var values = new Dictionary<string, string?>
        {
            [CleanarrAuthConfiguration.UsernameKey] = "admin",
            [CleanarrAuthConfiguration.PasswordHashKey] = AdminPasswordHash.Hash("synthetic-password-1234"),
            [CleanarrAuthConfiguration.AllowedHostsKey] = "localhost",
            [Key] = trustedProxies,
        };

        foreach (var (key, value) in extra)
            values[key] = value;

        return Build(values);
    }

    private static IConfiguration Build(Dictionary<string, string?> values) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(values)
            .Build();
}
