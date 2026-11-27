using System.Net;
using System.Net.Sockets;
using System.Threading.RateLimiting;

namespace Cleanarr.Authentication;

/// <summary>Marks the endpoint that <see cref="LoginRateLimiter" /> applies to.</summary>
public sealed class LoginEndpointMarker;

/// <summary>
///     Throttles login attempts. The per-address limit comes first in the chain so that attempts it rejects never
///     reach the global limit, and one host cannot exhaust that for everyone. Every other endpoint is unlimited.
///     Addresses come from the connection only: <c>X-Forwarded-For</c> is client-controlled here.
/// </summary>
public static class LoginRateLimiter
{
    /// <summary>Login attempts allowed per address, per window.</summary>
    public const int PerAddressPermits = 5;

    /// <summary>Login attempts allowed in total, per window.</summary>
    public const int GlobalPermits = 20;

    private const string UnlimitedPartition = "unlimited";
    private const string GlobalPartition = "global";

    private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    /// <summary>Creates the chained limiter.</summary>
    public static PartitionedRateLimiter<HttpContext> Create() =>
        PartitionedRateLimiter.CreateChained(
            PartitionedRateLimiter.Create<HttpContext, string>(context => Partition(context,
                PerAddressKey(context.Connection.RemoteIpAddress),
                PerAddressPermits)),
            PartitionedRateLimiter.Create<HttpContext, string>(context =>
                Partition(context, GlobalPartition, GlobalPermits)));

    private static RateLimitPartition<string> Partition(HttpContext context, string key, int permits) =>
        context
            .GetEndpoint()
            ?.Metadata
            .GetMetadata<LoginEndpointMarker>() is null
            ? RateLimitPartition.GetNoLimiter(UnlimitedPartition)
            : RateLimitPartition.GetFixedWindowLimiter(key,
                _ => new()
                {
                    PermitLimit = permits,
                    Window = Window,
                    QueueLimit = 0,
                });

    private static string PerAddressKey(IPAddress? address)
    {
        if (address is null)
            return "unknown";

        if (address.IsIPv4MappedToIPv6)
            return address
                .MapToIPv4()
                .ToString();

        if (address.AddressFamily != AddressFamily.InterNetworkV6)
            return address.ToString();

        // One host normally controls a whole /64.
        var bytes = address.GetAddressBytes();
        Array.Clear(bytes, 8, 8);

        return new IPAddress(bytes).ToString();
    }
}
