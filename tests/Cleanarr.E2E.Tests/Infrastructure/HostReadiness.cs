using System.Net;
using Cleanarr.E2EHost;

namespace Cleanarr.E2E.Tests.Infrastructure;

/// <summary>
///     Polls the E2E host's readiness endpoint until the scenario's synthetic data is fully seeded, so no
///     test ever drives the UI against a half-seeded database.
/// </summary>
internal static class HostReadiness
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(100);

    /// <summary>Waits for <c>/_e2e/ready</c> to report 200, or throws once <paramref name="timeout" /> elapses.</summary>
    public static async Task WaitAsync(
        CleanarrE2EHost host,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(host);

        using var client = new HttpClient
        {
            BaseAddress = host.BaseAddress,
            Timeout = TimeSpan.FromSeconds(10),
        };

        using var timeoutSource = new CancellationTokenSource(timeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutSource.Token);

        while (true)
        {
            try
            {
                using var response = await client
                    .GetAsync(CleanarrE2EHost.ReadinessPath, linked.Token)
                    .ConfigureAwait(false);

                if (response.StatusCode == HttpStatusCode.OK)
                    return;
            }
            catch (HttpRequestException)
            {
                // The listener may not have accepted connections yet; retry until the timeout elapses.
            }
            catch (OperationCanceledException) when (timeoutSource.IsCancellationRequested)
            {
                throw new TimeoutException(
                    $"The E2E host for scenario '{host.Scenario}' did not become ready within {timeout}.");
            }

            try
            {
                await Task
                    .Delay(PollInterval, linked.Token)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (timeoutSource.IsCancellationRequested)
            {
                throw new TimeoutException(
                    $"The E2E host for scenario '{host.Scenario}' did not become ready within {timeout}.");
            }
        }
    }
}
