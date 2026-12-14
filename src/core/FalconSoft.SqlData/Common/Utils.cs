using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FalconSoft.SqlData.Common
{
    /// <summary>
    /// Nullable Enum and Enum member attribute helper
    /// </summary>
    /// <typeparam name="T"></typeparam>
    public class StringNullableEnumConverter<T> : JsonConverter<T>
    {
        private readonly JsonConverter<T> _converter;
        private readonly Type _underlyingType;

        public StringNullableEnumConverter() : this(null) { }

        public StringNullableEnumConverter(JsonSerializerOptions options)
        {
            // for performance, use the existing converter if available
            if (options != null)
            {
                _converter = (JsonConverter<T>)options.GetConverter(typeof(T));
            }

            // cache the underlying type
            _underlyingType = Nullable.GetUnderlyingType(typeof(T));
        }

        public override bool CanConvert(Type typeToConvert)
        {
            return typeof(T).IsAssignableFrom(typeToConvert);
        }

        public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (_converter != null)
            {
                return _converter.Read(ref reader, _underlyingType, options);
            }

            var value = reader.GetString();

            if (String.IsNullOrEmpty(value)) return default;

            // for performance, parse with ignoreCase:false first.
            if (!Enum.TryParse(_underlyingType, value, ignoreCase: false, out object result)
                && !Enum.TryParse(_underlyingType, value, ignoreCase: true, out result))
            {
                // then try to search by enum member attribute
                foreach (var enumValue in Enum.GetValues(_underlyingType))
                {
                    var memInfo = _underlyingType.GetMember(_underlyingType.GetEnumName(enumValue));
                    var enumMemberAttribute = memInfo[0].GetCustomAttributes(typeof(EnumMemberAttribute), false)
                        .FirstOrDefault() as EnumMemberAttribute;

                    if (enumMemberAttribute != null && enumMemberAttribute.Value == value)
                    {
                        return (T)enumValue;
                    }
                }

                throw new JsonException($"Unable to convert \"{value}\" to Enum \"{_underlyingType}\".");
            }

            return (T)result;
        }

        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options)
        {
            writer.WriteStringValue(value?.ToString());
        }
    }

    public static class Utils
    {
        /// <summary>
        /// Parses a date a client sent. Dates travel as wall-clock values: <c>2024-01-15T10:30:00</c> and
        /// <c>2024-01-15T10:30:00Z</c> both mean 10:30, whatever the time zone or culture of the server.
        /// A value with an explicit offset is normalised to UTC.
        /// </summary>
        public static bool TryParseClientDate(string text, out DateTime value)
        {
            if (DateTime.TryParse(text, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AdjustToUniversal, out var parsed))
            {
                value = DateTime.SpecifyKind(parsed, DateTimeKind.Unspecified);
                return true;
            }

            value = default;
            return false;
        }

        /// <inheritdoc cref="TryParseClientDate"/>
        public static DateTime ParseClientDate(string text)
        {
            return TryParseClientDate(text, out var value)
                ? value
                : throw new FormatException($"'{text}' is not a date.");
        }


        /// <param name="quotesInBrackets">
        /// True to copy a quoted text or a <c>[bracketed name]</c> inside parentheses as it is, so that a
        /// parenthesis in it is not counted: <c>(name = 'a)' or x = 1)</c> is one token.
        /// </param>
        public static IList<string> SplitText(string text, char[] delimiters = null, string[] openCloseBrackets = null, char stringQuote = '\'', bool ignoreNewLines = true, bool quotesInBrackets = false)
        {
            delimiters = delimiters ?? new char[] { ',' };
            var braketsDict = (openCloseBrackets ?? new string[0])
                .Where(r => r.Length == 2)
                .ToDictionary(r => r[0], r => r[1]);

            var list = new List<string>();
            if (string.IsNullOrWhiteSpace(text))
            {
                return list;
            }

            var token = "";
            var currentIndex = -1;
            while (++currentIndex < text.Length)
            {
                var chr = text[currentIndex];

                if (ignoreNewLines && (chr == '\n' || chr == '\r')) { continue; }

                if (Array.IndexOf(delimiters, chr) >= 0)
                {
                    if (token.Length > 0)
                    {
                        list.Add(token);
                        token = "";
                    }
                }
                // take into account only quotes at the begining
                else if (chr == stringQuote)
                {
                    // move cursor to the end of string
                    do
                    {
                        token += text[currentIndex];

                        if (currentIndex + 1 >= text.Length)
                        {
                            throw new FormatException("Closing Quote is missing");
                        }
                    }
                    while (text[++currentIndex] != stringQuote);

                    token += text[currentIndex];
                }
                else if (braketsDict.ContainsKey(chr))
                {
                    var openSymbol = chr;
                    var closeSymbol = braketsDict[chr];
                    int nestedCount = 0;
                    // then move till the end of brackets
                    token += openSymbol;
                    while (text[++currentIndex] != closeSymbol || nestedCount != 0)
                    {
                        var inner = text[currentIndex];
                        if (quotesInBrackets && openSymbol == '(' && (inner == stringQuote || inner == '['))
                        {
                            var end = text.IndexOf(inner == '[' ? ']' : stringQuote, currentIndex + 1);
                            if (end < 0)
                            {
                                throw new FormatException(inner == '[' ? "Closing bracket is missing" : "Closing Quote is missing");
                            }

                            token += text.Substring(currentIndex, end - currentIndex + 1);
                            currentIndex = end;
                        }
                        else
                        {
                            if (inner == openSymbol) { nestedCount++; }
                            if (inner == closeSymbol) { nestedCount--; }
                            token += inner;
                        }

                        if (currentIndex + 1 >= text.Length)
                        {
                            throw new FormatException("Incorrect Open/Close symbols. Closing symbol is missing");
                        }
                    }

                    token += closeSymbol;
                }
                else
                {
                    token += chr;
                }
            }

            if (token.Length > 0)
            {
                list.Add(token);
            }

            return list;
        }

        public static string Replace(this string str, string oldValue, string newValue, StringComparison comparison)
        {
            var sb = new StringBuilder();

            int previousIndex = 0;
            int index = str.IndexOf(oldValue, comparison);
            while (index != -1)
            {
                sb.Append(str.Substring(previousIndex, index - previousIndex));
                sb.Append(newValue);
                index += oldValue.Length;

                previousIndex = index;
                index = str.IndexOf(oldValue, index, comparison);
            }
            sb.Append(str.Substring(previousIndex));

            return sb.ToString();
        }

        public static object JsonElementToObject(JsonElement jsonElement)
        {
            if (jsonElement.ValueKind == JsonValueKind.Null || jsonElement.ValueKind == JsonValueKind.Undefined)
            {
                return null;
            }
            if (jsonElement.ValueKind == JsonValueKind.True)
            {
                return true;
            }
            if (jsonElement.ValueKind == JsonValueKind.False)
            {
                return false;
            }

            if (jsonElement.ValueKind == JsonValueKind.Array)
            {
                return jsonElement.EnumerateArray()
                    .Select(r => JsonElementToObject(r))
                    .ToArray();
            }

            if (jsonElement.ValueKind == JsonValueKind.Number)
            {
                return jsonElement.TryGetInt32(out var btValue) ? (object)btValue
                    : jsonElement.TryGetDouble(out var dblValue) ? (object)dblValue
                    : jsonElement.TryGetDecimal(out var dcmValue) ? (object)dcmValue
                    : jsonElement.GetRawText();
            }

            if (jsonElement.ValueKind == JsonValueKind.String)
            {
                var str = jsonElement.GetString();

                if (str.StartsWith("dt(") && str.EndsWith(")"))
                {
                    return ParseClientDate(str.Substring(3, str.Length - 4));
                }

                return (object)str;
            }

            return jsonElement.GetRawText();
        }


    }
}
