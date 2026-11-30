using System.Text.RegularExpressions;

namespace Cleanarr.Seerr;

/// <summary>
///     Reads an ISO-8601 timestamp that carries an explicit offset (<c>Z</c> or <c>±hh:mm</c> at the end) and converts
///     it to UTC. A value without an offset is rejected, because System.Text.Json would otherwise read it with the
///     host's local offset, silently.
/// </summary>
internal sealed partial class SeerrUtcDateTimeOffsetConverter : JsonConverter<DateTimeOffset?>
{
    public override DateTimeOffset? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String)
            throw new JsonException("Expected a timestamp string.");

        var value = reader.GetString();

        if (value is null ||
            !TimestampWithOffset().IsMatch(value) ||
            !DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
            throw new JsonException("Expected a timestamp with an explicit offset.");

        return parsed.ToUniversalTime();
    }

    public override void Write(Utf8JsonWriter writer, DateTimeOffset? value, JsonSerializerOptions options) =>
        throw new NotSupportedException("Seerr timestamps are only read.");

    // A full date and time, then Z or a ±hh:mm offset at the very end. The hyphens inside the date are not offsets.
    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}(:\d{2}(\.\d{1,7})?)?(Z|z|[+-]\d{2}:\d{2})$",
        RegexOptions.CultureInvariant,
        matchTimeoutMilliseconds: 1000)]
    private static partial Regex TimestampWithOffset();
}
