using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FalconSoft.SqlDataApi.Client;

/// <summary>How the client reads and writes JSON.</summary>
internal static class Json
{
    /// <summary>The wire format of the API itself: camelCase names.</summary>
    public static readonly JsonSerializerOptions Wire = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>Rows, when the caller did not bring options: names as they are, matched ignoring case.</summary>
    public static readonly JsonSerializerOptions Default = ForRows(null);

    public static JsonSerializerOptions ForRows(JsonSerializerOptions? options)
    {
        var result = options is null
            ? new JsonSerializerOptions { PropertyNameCaseInsensitive = true }
            : new JsonSerializerOptions(options);
        result.Converters.Add(new WallClockDateTimeConverter());
        result.Converters.Add(new LenientDateOnlyConverter());
        result.NumberHandling |= JsonNumberHandling.AllowReadingFromString;
        return result;
    }

    public const string DateTimeFormat = "yyyy-MM-dd'T'HH:mm:ss.fff";

    /// <summary>
    /// Dates are wall-clock values on the wire: a DateTime is written as it reads, whatever its Kind,
    /// and is read back with Kind Unspecified.
    /// </summary>
    private sealed class WallClockDateTimeConverter : JsonConverter<DateTime>
    {
        public override DateTime Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            var text = reader.GetString();
            return DateTime.SpecifyKind(
                DateTime.Parse(text!, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal), DateTimeKind.Unspecified);
        }

        public override void Write(Utf8JsonWriter writer, DateTime value, JsonSerializerOptions options)
            => writer.WriteStringValue(value.ToString(DateTimeFormat, CultureInfo.InvariantCulture));
    }

    /// <summary>A date column comes back as <c>2024-01-15T00:00:00</c>; DateOnly takes the date part.</summary>
    private sealed class LenientDateOnlyConverter : JsonConverter<DateOnly>
    {
        public override DateOnly Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            var text = reader.GetString()!;
            return DateOnly.ParseExact(text.Length > 10 ? text[..10] : text, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        public override void Write(Utf8JsonWriter writer, DateOnly value, JsonSerializerOptions options)
            => writer.WriteStringValue(value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
    }
}
