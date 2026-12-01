namespace Cleanarr.Tautulli;

/// <summary>
///     Reads an optional Tautulli integer that a caller can do without, such as a history row's season or episode
///     index. A missing, empty, negative, or unparsable value reads as null rather than failing the whole response, so a
///     caller that needs the value must treat null as unavailable.
/// </summary>
public sealed class TautulliOptionalIndexConverter : JsonConverter<int?>
{
    public override bool HandleNull => true;

    public override int? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.Number:
                return reader.TryGetInt32(out var number) && number >= 0
                    ? number
                    : null;

            case JsonTokenType.String:
                return int.TryParse(reader.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out var parsed)
                    ? parsed
                    : null;

            default:
                reader.Skip();

                return null;
        }
    }

    public override void Write(Utf8JsonWriter writer, int? value, JsonSerializerOptions options)
    {
        if (value is { } number)
            writer.WriteNumberValue(number);
        else
            writer.WriteNullValue();
    }
}
