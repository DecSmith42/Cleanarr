namespace Cleanarr.Telemetry;

internal sealed class PrivacyActivityProcessor : BaseProcessor<Activity>
{
    public override void OnEnd(Activity data)
    {
        foreach (var tag in data.Tags.ToArray())
            if (IsSensitiveTag(tag.Key))
                data.SetTag(tag.Key, null);
    }

    private static bool IsSensitiveTag(string key) =>
        key.Equals("url.full", StringComparison.OrdinalIgnoreCase) ||
        key.Equals("url.path", StringComparison.OrdinalIgnoreCase) ||
        key.Equals("url.query", StringComparison.OrdinalIgnoreCase) ||
        key.Equals("http.url", StringComparison.OrdinalIgnoreCase) ||
        key.Equals("http.target", StringComparison.OrdinalIgnoreCase) ||
        key.Equals("url.template", StringComparison.OrdinalIgnoreCase) ||
        key.Equals("db.statement", StringComparison.OrdinalIgnoreCase) ||
        key.Equals("db.query.text", StringComparison.OrdinalIgnoreCase) ||
        key.Equals("db.connection_string", StringComparison.OrdinalIgnoreCase) ||
        key.Contains("authorization", StringComparison.OrdinalIgnoreCase) ||
        key.Contains("api-key", StringComparison.OrdinalIgnoreCase) ||
        key.Contains("apikey", StringComparison.OrdinalIgnoreCase) ||
        key.Contains("cookie", StringComparison.OrdinalIgnoreCase);
}
