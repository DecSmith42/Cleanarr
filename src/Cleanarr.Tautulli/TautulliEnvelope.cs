namespace Cleanarr.Tautulli;

[method: JsonConstructor]
public sealed class TautulliEnvelope<T>(TautulliResponse<T>? response)
{
    [JsonPropertyName("response")]
    public TautulliResponse<T>? Response { get; } = response;
}

[method: JsonConstructor]
public sealed class TautulliResponse<T>(string? result, string? message, T? data)
{
    [JsonPropertyName("result")]
    public string? Result { get; } = result;

    [JsonPropertyName("message")]
    public string? Message { get; } = message;

    [JsonPropertyName("data")]
    public T? Data { get; } = data;
}
