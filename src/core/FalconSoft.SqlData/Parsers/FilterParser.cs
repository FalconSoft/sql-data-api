using FalconSoft.SqlData.Common;
using FalconSoft.SqlData.Models;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

[assembly: InternalsVisibleTo("FalconSoft.SqlData.Tests")]
namespace FalconSoft.SqlData.Parsers
{
    internal class FilterParser
    {
        private readonly string[] OperationsList = new[] { "==", "=", "!=", "<>", ">", ">=", "<", "<=", "in", "like", "is", "not", "between" };
        private FilterOperation ToFilterOperation(string op)
        {
            switch (op.ToLowerInvariant())
            {
                case "==": return FilterOperation.Equal;
                case "=": return FilterOperation.Equal;
                case "!=": return FilterOperation.NotEqual;
                case "<>": return FilterOperation.NotEqual;
                case ">": return FilterOperation.GreaterThan;
                case ">=": return FilterOperation.GreaterThanOrEqual;
                case "<": return FilterOperation.LessThan;
                case "<=": return FilterOperation.LessThanOrEqual;
                case "between": return FilterOperation.Between;
                case "in": return FilterOperation.In;
                case "like": return FilterOperation.Like;
                case "is": return FilterOperation._Is;
                case "not": return FilterOperation._Not;

                default: throw new NotSupportedException($"Incorrect operation {op}");
            }
        }

        private object ResolveValue(string value, Dictionary<string, object> filterParams = null)
        {
            return ResolveValue(value, filterParams, out _);
        }

        /// <param name="fromParameter">True when the value is the one of a filter parameter (<c>@name</c>).</param>
        private object ResolveValue(string value, Dictionary<string, object> filterParams, out bool fromParameter)
        {
            fromParameter = false;
            if (string.IsNullOrEmpty(value))
            {
                return value;
            }

            filterParams = new Dictionary<string, object>(filterParams ?? new Dictionary<string, object>(), StringComparer.CurrentCultureIgnoreCase);
            if (value.StartsWith("@"))
            {
                var key = value.TrimStart('@');
                fromParameter = filterParams.ContainsKey(key);
                return fromParameter ? filterParams[key] : value;
            }
            else
            {
                if (value == "true") 
                {
                    return true;
                }
                if (value == "false")
                {
                    return false;
                }
                if (value == "null")
                {
                    return null;
                }
                if (value.StartsWith("'") && value.EndsWith("'"))
                {
                    return value.Trim('\'');
                }
                if (value.StartsWith("(") || value.StartsWith("["))
                {
                    // a list for IN / NOT IN, e.g. ('a', 'b') or (1, 2, 3): the query builder splits it
                    return value;
                }
                // a number; anything else unquoted (e.g. `country = UK`, `name not like %abc%`) is a plain string
                return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
                    ? (object)number
                    : value;
            }
        }

        /// <summary>Groups in parentheses may be nested this deep.</summary>
        private const int MaxGroupDepth = 20;

        /// <summary>
        /// Parses <c>field operator value [and|or ...]</c>. Conditions may be grouped with parentheses,
        /// <c>a = 1 and (b = 2 or c = 3)</c>; without them AND binds tighter than OR, as in SQL. Every item
        /// says how it is joined to the one before it (<see cref="FilterItem.AndOr"/>) and how many groups
        /// start and end with it.
        /// </summary>
        public IList<FilterItem> Parse(string filterString, Dictionary<string, object> filterParams = null)
        {
            var filters = new List<FilterItem>();
            ParseConditions(filterString, filterParams, filters, 0);
            return filters;
        }

        private void ParseConditions(string filterString, Dictionary<string, object> filterParams, List<FilterItem> filters, int depth)
        {
            // a line break or a tab separates tokens as a space does (inside quotes and brackets they are kept)
            var parts = Utils.SplitText(filterString, new[] { ' ', '\t', '\r', '\n' }, new[] { "()", "[]" }, ignoreNewLines: false, quotesInBrackets: true);
            var index = -1;
            AndOr? connector = null;

            while (index < parts.Count - 1)
            {
                var first = filters.Count;

                if (IsGroup(parts, index + 1))
                {
                    if (depth >= MaxGroupDepth)
                    {
                        throw new FormatException("The filter has too many nested parentheses");
                    }

                    var groupText = parts[++index];
                    ParseConditions(groupText.Substring(1, groupText.Length - 2), filterParams, filters, depth + 1);

                    if (filters.Count == first)
                    {
                        throw new FormatException("Empty parentheses in the filter");
                    }

                    filters[first].OpenGroups++;
                    filters[filters.Count - 1].CloseGroups++;
                }
                else
                {
                    index = ParseCondition(parts, index, filterParams, filters);
                }

                // the connector read after the previous condition says how this one is joined to it
                filters[first].AndOr = connector;
                connector = null;

                if (index + 1 < parts.Count)
                {
                    connector = ToConnector(parts[++index]);
                }
            }
        }

        /// <summary>
        /// True when the token is a group of conditions: a text in parentheses that is followed by
        /// <c>and</c> / <c>or</c> or ends the filter. A text in parentheses followed by an operator is a field
        /// expression, e.g. <c>(First + ' ' + Last) = 'John Doe'</c>.
        /// </summary>
        private static bool IsGroup(IList<string> parts, int index)
        {
            var token = parts[index];
            if (token.Length < 2 || token[0] != '(' || token[token.Length - 1] != ')')
            {
                return false;
            }

            // the last parenthesis must be the one that closes the first: `(a)+(b)` is not a group
            var depth = 0;
            for (var i = 0; i < token.Length - 1; i++)
            {
                var chr = token[i];
                if (chr == '\'' || chr == '[')
                {
                    // a parenthesis inside a quoted text or a [bracketed name] is not one
                    var end = token.IndexOf(chr == '[' ? ']' : '\'', i + 1);
                    if (end < 0) { return false; }
                    i = end;
                    continue;
                }

                if (chr == '(') { depth++; }
                if (chr == ')') { depth--; }
                if (depth == 0) { return false; }
            }

            return index == parts.Count - 1 || IsConnector(parts[index + 1]);
        }

        private static bool IsConnector(string token)
        {
            return string.Equals(token, "and", StringComparison.OrdinalIgnoreCase)
                || string.Equals(token, "or", StringComparison.OrdinalIgnoreCase);
        }

        private static AndOr ToConnector(string token)
        {
            if (string.Equals(token, "or", StringComparison.OrdinalIgnoreCase))
            {
                return AndOr.Or;
            }
            if (string.Equals(token, "and", StringComparison.OrdinalIgnoreCase))
            {
                return AndOr.And;
            }

            throw new FormatException($"'and' or 'or' is expected between two conditions of the filter, but '{token}' was found. A text value with spaces needs quotes.");
        }

        private static string NextPart(IList<string> parts, ref int index, string fieldName)
        {
            if (index + 1 >= parts.Count)
            {
                throw new FormatException($"A value is missing in the filter condition on '{fieldName}'");
            }

            return parts[++index];
        }

        /// <summary>Reads the condition that starts after <paramref name="index"/> and returns the index of its last token.</summary>
        private int ParseCondition(IList<string> parts, int index, Dictionary<string, object> filterParams, List<FilterItem> filters)
        {
            var fieldName = "";
            do
            {
                fieldName += " " + parts[++index];

                if (index + 1 >= parts.Count)
                {
                    throw new FormatException($"An operator is expected after '{fieldName.Trim()}' in the filter");
                }
            }
            while (!OperationsList.Contains(parts[index + 1], StringComparer.OrdinalIgnoreCase));

            var fItem = new FilterItem
            {
                FieldName = fieldName.Trim(),
                Operation = ToFilterOperation(parts[++index])
            };

            var value = NextPart(parts, ref index, fItem.FieldName);
            if (fItem.Operation == FilterOperation._Is)
            {
                var afterIs = value.ToLowerInvariant();
                if (afterIs == "null")
                {
                    fItem.Operation = FilterOperation.IsNull;
                }
                else if (afterIs == "not")
                {
                    var afterIsNot = NextPart(parts, ref index, fItem.FieldName).ToLowerInvariant();

                    if (afterIsNot == "null")
                    {
                        fItem.Operation = FilterOperation.IsNotNull;
                    }
                    else
                    {
                        throw new FormatException("Only 'null' can follow 'is not'");
                    }
                }
                else
                {
                    throw new FormatException("Only 'null' or 'not null' can follow 'is'");
                }
            }
            else if (fItem.Operation == FilterOperation._Not)
            {
                var afterNot = value.ToLowerInvariant();

                if (afterNot == "in")
                {
                    fItem.Operation = FilterOperation.NotIn;
                    fItem.Value = ResolveValue(NextPart(parts, ref index, fItem.FieldName), filterParams, out var fromParameter);
                    fItem.IsParameterValue = fromParameter;
                }
                else if (afterNot == "like")
                {
                    fItem.Operation = FilterOperation.NotLike;
                    fItem.Value = ResolveValue(NextPart(parts, ref index, fItem.FieldName), filterParams);
                }
                else
                {
                    throw new FormatException("Only 'In' or 'Like' should follow 'Not'");
                }
            }
            else if (fItem.Operation == FilterOperation.Between)
            {
                SetBetween(fItem, value, filterParams, filters);
            }
            else
            {
                fItem.Value = ResolveValue(value, filterParams, out var fromParameter);
                fItem.IsParameterValue = fromParameter;
            }

            filters.Add(fItem);
            return index;
        }

        /// <summary>
        /// Turns <c>field between [from, to]</c> into one or two comparisons; either bound may be left empty.
        /// The lower bound is always included. The upper bound is included when it is a number
        /// (<c>quantity between [2, 10]</c> is 2 to 10, as SQL's BETWEEN) and excluded for any other value, so
        /// a date range <c>[2026-01-01, 2026-02-01]</c> is the whole of January whatever the precision of the
        /// column: the caller passes the first moment that is no longer wanted.
        /// </summary>
        private void SetBetween(FilterItem fItem, string value, Dictionary<string, object> filterParams, List<FilterItem> filters)
        {
            var values = value
                .Trim('[', ']', '(', ')')
                .Split(',')
                .Select(t => ResolveValue(t.Trim(), filterParams))
                .ToArray();

            if (values.Length != 2)
            {
                throw new ArgumentException("The 'between' operation must have 2 arguments. e.g. `quantity between [2, 10]` or use filter parameters `quantity between [@p1, @p2]`");
            }

            var min = values[0];
            var max = values[1];
            var hasMin = !string.IsNullOrWhiteSpace(min?.ToString());
            var hasMax = !string.IsNullOrWhiteSpace(max?.ToString());

            if (!hasMin && !hasMax)
            {
                throw new FormatException($"The 'between' operation on '{fItem.FieldName}' needs at least one of its two values");
            }

            var upperBound = IsNumber(max) ? FilterOperation.LessThanOrEqual : FilterOperation.LessThan;

            if (hasMin && hasMax)
            {
                // the lower bound comes first and takes the connector of the whole condition; the upper one is joined to it
                filters.Add(new FilterItem { FieldName = fItem.FieldName, Operation = FilterOperation.GreaterThanOrEqual, Value = min });

                fItem.AndOr = AndOr.And;
                fItem.Operation = upperBound;
                fItem.Value = max;
            }
            else if (hasMin)
            {
                fItem.Operation = FilterOperation.GreaterThanOrEqual;
                fItem.Value = min;
            }
            else
            {
                fItem.Operation = upperBound;
                fItem.Value = max;
            }
        }

        private static bool IsNumber(object value)
        {
            if (value is JsonElement json)
            {
                return json.ValueKind == JsonValueKind.Number;
            }

            return value is sbyte || value is byte || value is short || value is ushort || value is int || value is uint
                || value is long || value is ulong || value is float || value is double || value is decimal;
        }

    }
}
