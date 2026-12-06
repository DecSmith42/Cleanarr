namespace Cleanarr.Tautulli;

/// <summary>
///     Reads a required Tautulli integer that may arrive as a JSON number or as a string of digits, such as a user's
///     <c>user_id</c>. Anything else, including null, an empty string, a sign, whitespace, or a fraction, throws
///     <see cref="JsonException" />, so the whole response fails rather than reading a default.
/// </summary>
internal sealed class TautulliStrictIntegerConverter : JsonConverter<long>
{
    public override long Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.TokenType switch
        {
            JsonTokenType.Number when reader.TryGetInt64(out var number) => number,
            JsonTokenType.String when long.TryParse(reader.GetString(),
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var parsed) => parsed,
            _ => throw new JsonException("Tautulli returned an invalid integer."),
        };

    public override void Write(Utf8JsonWriter writer, long value, JsonSerializerOptions options) =>
        writer.WriteNumberValue(value);
}
