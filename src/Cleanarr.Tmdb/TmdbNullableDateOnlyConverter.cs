namespace Cleanarr.Tmdb;

/// <summary>
///     Converts TMDb date fields, which are absent as an empty string rather than a JSON null, into
///     a nullable <see cref="DateOnly" />.
/// </summary>
public sealed class TmdbNullableDateOnlyConverter : JsonConverter<DateOnly?>
{
    public override DateOnly? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null)
            return null;

        if (reader.TokenType != JsonTokenType.String)
            throw new JsonException($"Unexpected token {reader.TokenType} for a TMDb date.");

        var value = reader.GetString();

        if (string.IsNullOrWhiteSpace(value))
            return null;

        if (DateOnly.TryParseExact(value,
                "yyyy-MM-dd",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var date))
            return date;

        throw new JsonException("The TMDb date was not in the expected yyyy-MM-dd format.");
    }

    public override void Write(Utf8JsonWriter writer, DateOnly? value, JsonSerializerOptions options)
    {
        if (value is { } date)
            writer.WriteStringValue(date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        else
            writer.WriteNullValue();
    }
}
