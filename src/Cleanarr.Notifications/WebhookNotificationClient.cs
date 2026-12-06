using System.Text.Json.Nodes;

namespace Cleanarr.Notifications;

/// <summary>Posts notifications as JSON to one configured webhook (design 10 sections 3.1 and 9).</summary>
public interface IWebhookNotificationClient
{
    /// <summary>
    ///     Sends one POST and never retries. Takes no cancellation token: the caller checks for shutdown before calling,
    ///     and the configured timeout bounds the send.
    /// </summary>
    Task<NotificationSendResult> SendAsync(NotificationMessage message);
}

/// <summary>
///     The generic JSON webhook client. It posts to the configured URL exactly as given, path and query included, with
///     the optional <c>Authorization</c> header, and classifies the answer by status alone without reading the body.
/// </summary>
internal sealed class WebhookNotificationClient(HttpClient httpClient, WebhookNotificationChannel channel)
    : IWebhookNotificationClient
{
    /// <summary>The versioned schema name every body carries.</summary>
    public const string SchemaName = "cleanarr.notification.v1";

    public Task<NotificationSendResult> SendAsync(NotificationMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);

        return SendCoreAsync(message);
    }

    /// <summary>
    ///     The body: <c>schema</c>, <c>eventType</c> (the kind, as Radarr's webhook names it), <c>latched</c> and
    ///     <c>text</c>, followed by the serialized <see cref="NotificationMessage" />.
    /// </summary>
    internal static byte[] CreateBody(NotificationMessage message)
    {
        var body = new JsonObject
        {
            ["schema"] = SchemaName,
            ["eventType"] = message.Kind.ToString(),
            ["latched"] = NotificationTextFormatter.IsLatched(message),
            ["text"] = NotificationTextFormatter.Format(message),
        };

        // The structured fields carry the same bounded titles as the text, never the caller's full list.
        var bounded = message with
        {
            Runs = message.Runs?
                .Select(static run => run.Titles is null
                    ? run
                    : run with { Titles = NotificationTextFormatter.BoundTitles(run.Titles) })
                .ToList(),
        };

        var fields = JsonSerializer.SerializeToNode(bounded, NotificationHttp.JsonOptions)!.AsObject();

        foreach (var (name, value) in fields.ToList())
        {
            fields.Remove(name);
            body[name] = value;
        }

        return JsonSerializer.SerializeToUtf8Bytes(body, NotificationHttp.JsonOptions);
    }

    private async Task<NotificationSendResult> SendCoreAsync(NotificationMessage message)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, channel.Url)
        {
            Content = new ByteArrayContent(CreateBody(message))
            {
                Headers = { ContentType = new("application/json") { CharSet = "utf-8" } },
            },
        };

        if (channel.AuthorizationHeader is { } authorization)
        {
            // Without validation, so a parse failure can never quote the value; line breaks were refused at startup.
            if (!NotificationConfigurationRules.IsValidHeaderValue(authorization) ||
                !request.Headers.TryAddWithoutValidation("Authorization", authorization))
                return NotificationSendResult.Failure(NotificationFailureCategory.InvalidConfiguration);
        }

        return await NotificationHttp
            .SendAsync(httpClient, request)
            .ConfigureAwait(false);
    }
}
