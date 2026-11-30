using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace Cleanarr.Authentication;

/// <summary>
///     Fail-closed validation of the reverse-proxy configuration. Cleanarr trusts <c>X-Forwarded-Proto</c>, and nothing
///     else, from the addresses in <see cref="TrustedProxiesKey" />. Unset or blank means no proxy is trusted. Like
///     <see cref="CleanarrAuthConfiguration" />, it runs before the host is built, has no bypass in any environment,
///     and its messages name keys only, never configured values.
/// </summary>
public static class CleanarrReverseProxyConfiguration
{
    public const string TrustedProxiesKey = "ReverseProxy:TrustedProxies";

    /// <summary>
    ///     The framework's own switch, set by <c>ASPNETCORE_FORWARDEDHEADERS_ENABLED</c> or
    ///     <c>DOTNET_FORWARDEDHEADERS_ENABLED</c>. It trusts <c>X-Forwarded-For</c> from every client, so it is refused.
    /// </summary>
    public const string FrameworkSwitchKey = "ForwardedHeaders_Enabled";

    /// <summary>The shortest IPv4 prefix accepted, so a pair of halves cannot trust the whole address space.</summary>
    public const int MinimumIPv4PrefixLength = 8;

    /// <summary>The shortest IPv6 prefix accepted.</summary>
    public const int MinimumIPv6PrefixLength = 48;

    private static readonly IPNetwork IPv4MappedBlock = new(IPAddress.Parse("::ffff:0:0"), 96);
    private static readonly IPNetwork IPv4CompatibleBlock = new(IPAddress.IPv6Any, 96);

    /// <summary>
    ///     Returns the trusted proxies, which are empty when none are configured. Throws
    ///     <see cref="InvalidOperationException" /> unless the configuration is safe to start with.
    /// </summary>
    public static TrustedProxySet Validate(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        if (configuration[FrameworkSwitchKey] is not null)
            throw Refusal(
                $"{FrameworkSwitchKey} is set, which would trust forwarded client addresses from anyone. Remove " +
                $"ASPNETCORE_FORWARDEDHEADERS_ENABLED (or DOTNET_FORWARDEDHEADERS_ENABLED) and list the proxy in {TrustedProxiesKey}.");

        var section = configuration.GetSection(TrustedProxiesKey);

        if (section.GetChildren().Any())
            throw Refusal($"{TrustedProxiesKey} must be one semicolon-separated string, not an array.");

        if (string.IsNullOrWhiteSpace(section.Value))
            return TrustedProxySet.Empty;

        var entries = section.Value.Split(';');

        if (entries.Any(entry => entry.Length == 0 || entry != entry.Trim()))
            throw Refusal($"{TrustedProxiesKey} has a blank entry or an entry with surrounding whitespace.");

        var addresses = new List<IPAddress>();
        var networks = new List<IPNetwork>();

        foreach (var entry in entries)
            if (entry.Contains('/'))
                networks.Add(ParseNetwork(entry));
            else
                addresses.Add(ParseAddress(entry));

        return new(addresses, networks);
    }

    private static IPAddress ParseAddress(string entry)
    {
        var address = ParseLiteral(entry);

        if (address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any))
            throw Refusal($"{TrustedProxiesKey} has an unspecified address, which would trust every source.");

        if (IsMulticastOrBroadcast(address))
            throw Refusal($"{TrustedProxiesKey} has a multicast or broadcast address.");

        if (address.AddressFamily == AddressFamily.InterNetworkV6 &&
            !address.Equals(IPAddress.IPv6Loopback) &&
            (IPv4MappedBlock.Contains(address) || IPv4CompatibleBlock.Contains(address)))
            throw Refusal(MappedHelp);

        return address;
    }

    private static IPNetwork ParseNetwork(string entry)
    {
        var slash = entry.IndexOf('/');
        var address = ParseLiteral(entry[..slash]);
        var prefix = entry[(slash + 1)..];
        var maximum = address.AddressFamily == AddressFamily.InterNetwork ? 32 : 128;

        if (prefix.Length is 0 or > 3 ||
            (prefix.Length > 1 && prefix[0] == '0') ||
            !prefix.All(char.IsAsciiDigit) ||
            !int.TryParse(prefix, NumberStyles.None, CultureInfo.InvariantCulture, out var prefixLength) ||
            prefixLength > maximum)
            throw Refusal($"{TrustedProxiesKey} has a range whose prefix length is not valid.");

        if (prefixLength == 0)
            throw Refusal($"{TrustedProxiesKey} has a range that would trust every source.");

        // IPv6 ranges starting at :: are refused below, because they overlap the IPv4-compatible block.
        if (address.Equals(IPAddress.Any))
            throw Refusal($"{TrustedProxiesKey} has a range that starts at the unspecified address.");

        var minimum = address.AddressFamily == AddressFamily.InterNetwork
            ? MinimumIPv4PrefixLength
            : MinimumIPv6PrefixLength;

        if (prefixLength < minimum)
            throw Refusal(
                $"{TrustedProxiesKey} has a range that is too broad. IPv4 ranges must be /{MinimumIPv4PrefixLength} " +
                $"or narrower, and IPv6 ranges /{MinimumIPv6PrefixLength} or narrower.");

        // IPNetwork.TryParse would quietly clear host bits and trust a wider range than the one written.
        if (!IPNetwork.TryParse(entry, out var network) || !network.BaseAddress.Equals(address))
            throw Refusal(
                $"{TrustedProxiesKey} has a range with host bits set. Write the range's first address, such as 192.0.2.0/24.");

        if (IsMulticastOrBroadcast(address) || network.Contains(IPAddress.Broadcast))
            throw Refusal($"{TrustedProxiesKey} has a multicast or broadcast range.");

        if (address.AddressFamily == AddressFamily.InterNetworkV6 &&
            !(prefixLength == 128 && address.Equals(IPAddress.IPv6Loopback)) &&
            (Overlaps(network, IPv4MappedBlock) || Overlaps(network, IPv4CompatibleBlock)))
            throw Refusal(MappedHelp);

        return network;
    }

    /// <summary>
    ///     Parses one address as written. IPv4 must be four plain decimal parts, because the parser also accepts forms
    ///     such as <c>10.1</c> or <c>010.0.0.1</c> that do not mean what they appear to. Scope IDs are refused, because
    ///     matching would then depend on the interface index.
    /// </summary>
    private static IPAddress ParseLiteral(string text)
    {
        if (text.Contains('%'))
            throw Refusal($"{TrustedProxiesKey} has an address with a scope ID, such as fe80::1%3.");

        if (!IPAddress.TryParse(text, out var address) ||
            (address.AddressFamily == AddressFamily.InterNetwork && address.ToString() != text) ||
            (address.AddressFamily == AddressFamily.InterNetworkV6 && text.Contains('[')))
            throw Refusal(
                $"{TrustedProxiesKey} has an entry that is not an IP address or range. Host names and wildcards are refused.");

        return address;
    }

    private static bool IsMulticastOrBroadcast(IPAddress address) =>
        address.AddressFamily == AddressFamily.InterNetwork
            ? address.GetAddressBytes()[0] is >= 224 and <= 239 || address.Equals(IPAddress.Broadcast)
            : address.IsIPv6Multicast;

    private static bool Overlaps(IPNetwork first, IPNetwork second) =>
        first.Contains(second.BaseAddress) || second.Contains(first.BaseAddress);

    private const string MappedHelp =
        TrustedProxiesKey + " has an IPv4-mapped or IPv4-compatible IPv6 entry, or a range that overlaps those blocks. " +
        "Write IPv4 proxies in plain IPv4 form.";

    private static InvalidOperationException Refusal(string reason) =>
        new($"Cleanarr will not start: {reason}");
}

/// <summary>The validated proxy addresses and ranges whose <c>X-Forwarded-Proto</c> Cleanarr honors.</summary>
public sealed class TrustedProxySet
{
    internal static readonly TrustedProxySet Empty = new([], []);

    internal TrustedProxySet(IReadOnlyList<IPAddress> addresses, IReadOnlyList<IPNetwork> networks)
    {
        Addresses = addresses;
        Networks = networks;
    }

    public IReadOnlyList<IPAddress> Addresses { get; }

    public IReadOnlyList<IPNetwork> Networks { get; }

    public bool IsEmpty =>
        Count == 0;

    public int Count =>
        Addresses.Count + Networks.Count;
}
