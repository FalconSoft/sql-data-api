using System.Buffers;
using System.Globalization;
using System.Text.Json;

namespace FalconSoft.SqlDataApi.Client;

/// <summary>Turns tables into objects and objects into tables.</summary>
internal static class RowMapper
{
    public static List<T> ToList<T>(SqlTable table, JsonSerializerOptions options)
    {
        if (typeof(T) == typeof(Dictionary<string, object?>))
        {
            return (List<T>)(object)ToRows(table);
        }

        // rows are rewritten as an array of JSON objects, so that the serializer does the mapping
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartArray();
            foreach (var row in table.Rows)
            {
                writer.WriteStartObject();
                for (var i = 0; i < table.FieldNames.Count && i < row.Length; i++)
                {
                    writer.WritePropertyName(table.FieldNames[i]);
                    row[i].WriteTo(writer);
                }

                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        }

        return JsonSerializer.Deserialize<List<T>>(buffer.WrittenSpan, options) ?? [];
    }

    public static List<Dictionary<string, object?>> ToRows(SqlTable table)
    {
        var types = table.FieldDataTypes;
        var result = new List<Dictionary<string, object?>>(table.Rows.Count);
        foreach (var row in table.Rows)
        {
            var item = new Dictionary<string, object?>(table.FieldNames.Count, StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < table.FieldNames.Count && i < row.Length; i++)
            {
                var isDate = types is not null && i < types.Count && types[i] is "Date" or "DateTime";
                item[table.FieldNames[i]] = ToClr(row[i], isDate);
            }

            result.Add(item);
        }

        return result;
    }

    private static object? ToClr(JsonElement value, bool isDate)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Null or JsonValueKind.Undefined:
                return null;
            case JsonValueKind.True:
                return true;
            case JsonValueKind.False:
                return false;
            case JsonValueKind.Number:
                return value.TryGetInt64(out var whole) ? (object)whole : value.GetDecimal();
            case JsonValueKind.String:
                var text = value.GetString();
                return isDate && DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out var date)
                    ? DateTime.SpecifyKind(date, DateTimeKind.Unspecified)
                    : text;
            default:
                return value.Clone();
        }
    }

    /// <summary>Objects (or dictionaries) as a table: the union of their properties, one row each.</summary>
    public static (List<string> FieldNames, List<JsonElement[]> Rows) ToTable<T>(IEnumerable<T> items, JsonSerializerOptions options)
    {
        var names = new List<string>();
        var positions = new Dictionary<string, int>(StringComparer.Ordinal);
        var objects = new List<JsonElement>();
        foreach (var item in items)
        {
            var element = JsonSerializer.SerializeToElement(item, options);
            if (element.ValueKind != JsonValueKind.Object)
            {
                throw new ArgumentException("Every item must be an object or a dictionary.", nameof(items));
            }

            foreach (var property in element.EnumerateObject())
            {
                if (positions.TryAdd(property.Name, names.Count))
                {
                    names.Add(property.Name);
                }
            }

            objects.Add(element);
        }

        var nothing = JsonSerializer.SerializeToElement<object?>(null);
        var rows = new List<JsonElement[]>(objects.Count);
        foreach (var element in objects)
        {
            var row = new JsonElement[names.Count];
            Array.Fill(row, nothing);
            foreach (var property in element.EnumerateObject())
            {
                row[positions[property.Name]] = property.Value;
            }

            rows.Add(row);
        }

        return (names, rows);
    }
}
