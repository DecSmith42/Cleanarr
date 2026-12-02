namespace Cleanarr.Integrations.Tests;

internal sealed record HttpRequestSnapshot(
    HttpMethod Method,
    Uri Uri,
    IReadOnlyDictionary<string, string[]> Headers,
    CancellationToken CancellationToken,
    string? Body = null
)
{
    public string Header(string name) =>
        Assert.Single(Headers[name]);

    public IReadOnlyDictionary<string, string> Query()
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var pair in Uri
                     .Query
                     .TrimStart('?')
                     .Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = pair.Split('=', 2);

            values.Add(Uri.UnescapeDataString(parts[0]),
                parts.Length == 2
                    ? Uri.UnescapeDataString(parts[1])
                    : string.Empty);
        }

        return values;
    }
}

internal sealed class SnapshotHttpMessageHandler(
    Func<HttpRequestSnapshot, CancellationToken, Task<HttpResponseMessage>> responseFactory
) : HttpMessageHandler
{
    private readonly List<HttpRequestSnapshot> requests = [];

    public IReadOnlyList<HttpRequestSnapshot> Requests
    {
        get
        {
            lock (requests)
            {
                return requests.ToArray();
            }
        }
    }

    public static SnapshotHttpMessageHandler Returning(string json, HttpStatusCode statusCode = HttpStatusCode.OK) =>
        new((_, _) => Task.FromResult(JsonResponse(json, statusCode)));

    public static SnapshotHttpMessageHandler Returning(HttpStatusCode statusCode) =>
        new((_, _) => Task.FromResult(new HttpResponseMessage(statusCode)));

    public static SnapshotHttpMessageHandler Throwing(HttpRequestException exception) =>
        new((_, _) => Task.FromException<HttpResponseMessage>(exception));

    public static SnapshotHttpMessageHandler WaitingForCancellation() =>
        new(async (_, cancellationToken) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);

            throw new InvalidOperationException("The cancellation delay unexpectedly completed.");
        });

    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        var uri = request.RequestUri ?? throw new InvalidOperationException("The request did not have a URI.");

        if (!uri.IsAbsoluteUri)
            throw new InvalidOperationException("The request URI was not absolute.");

        var headers = request
            .Headers
            .Concat(request.Content?.Headers ?? Enumerable.Empty<KeyValuePair<string, IEnumerable<string>>>())
            .ToDictionary(static header => header.Key,
                static header => header.Value.ToArray(),
                StringComparer.OrdinalIgnoreCase);

        // The content is buffered, so reading it here leaves it readable for nothing else that needs it.
        var body = request.Content?.ReadAsStringAsync(cancellationToken)
            .GetAwaiter()
            .GetResult();

        var snapshot = new HttpRequestSnapshot(request.Method, uri, headers, cancellationToken, body);

        lock (requests)
        {
            requests.Add(snapshot);
        }

        return responseFactory(snapshot, cancellationToken);
    }

    private static HttpResponseMessage JsonResponse(string json, HttpStatusCode statusCode)
    {
        var response = new HttpResponseMessage(statusCode)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };

        response.Content.Headers.ContentType = new("application/json");

        return response;
    }
}

internal static class IntegrationTestServices
{
    public static ServiceProvider Build<TClient>(
        SnapshotHttpMessageHandler handler,
        Action<IServiceCollection> register)
        where TClient : class
    {
        var services = new ServiceCollection();
        register(services);

        services
            .AddHttpClient(typeof(TClient).Name)
            .ConfigurePrimaryHttpMessageHandler(() => handler);

        return services.BuildServiceProvider(true);
    }

    public static void AssertJsonGet(HttpRequestSnapshot request, string absoluteUri)
    {
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal(absoluteUri, request.Uri.AbsoluteUri);

        Assert.Contains(request.Headers["Accept"],
            static value => value.Equals("application/json", StringComparison.OrdinalIgnoreCase));
    }
}
