using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Text.Json;

namespace FalconSoft.SqlDataApi.Client;

/// <summary>
/// Parameters and key values. Dates are sent as <c>dt(...)</c> so that the server binds them as dates, not text.
/// </summary>
internal static class Parameters
{
    /// <summary>A dictionary, or any object whose public properties are the values.</summary>
    public static Dictionary<string, object?> From(object? source)
    {
        var result = new Dictionary<string, object?>(StringComparer.Ordinal);
        switch (source)
        {
            case null:
                break;
            case string or JsonElement:
                throw new ArgumentException("Pass a dictionary or an object with one property per value.");
            case IEnumerable<KeyValuePair<string, object?>> pairs:
                foreach (var pair in pairs)
                {
                    result[pair.Key] = Encode(pair.Value);
                }

                break;
            case IDictionary dictionary:
                foreach (DictionaryEntry entry in dictionary)
                {
                    result[Convert.ToString(entry.Key, CultureInfo.InvariantCulture)!] = Encode(entry.Value);
                }

                break;
            default:
                foreach (var property in source.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
                {
                    if (property.CanRead && property.GetIndexParameters().Length == 0)
                    {
                        result[property.Name] = Encode(property.GetValue(source));
                    }
                }

                break;
        }

        return result;
    }

    public static object? Encode(object? value) => value switch
    {
        null => null,
        string or bool or byte or sbyte or short or ushort or int or uint or long or ulong or float or double or decimal => value,
        DateTime date => $"dt({date.ToString(Json.DateTimeFormat, CultureInfo.InvariantCulture)})",
        DateOnly date => $"dt({date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)})",
        DateTimeOffset date => $"dt({date.ToString("yyyy-MM-dd'T'HH:mm:ss.fffzzz", CultureInfo.InvariantCulture)})",
        Guid or Enum or TimeOnly or TimeSpan or char => Convert.ToString(value, CultureInfo.InvariantCulture),
        JsonElement => value,
        IEnumerable list => list.Cast<object?>().Select(Encode).ToList(),
        _ => throw new ArgumentException($"Values of type {value.GetType().Name} cannot be sent as a parameter."),
    };
}
