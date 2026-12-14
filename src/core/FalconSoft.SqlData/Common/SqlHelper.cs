using System;
using System.Collections;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Runtime.Serialization;
using System.Text.Json;
using static FalconSoft.SqlData.Models.Table;

namespace FalconSoft.SqlData.Common
{

    public static class SqlHelper
    {
        public enum ConnectionStringParts
        {
            [EnumMember(Value = "user id")]
            UserId,

            [EnumMember(Value = "password")]
            Password,

            [EnumMember(Value = "initial catalog")]
            DatabaseName

        }

        private static string GetEnumMemberAttrValue(Type enumType, object enumVal)
        {
            var memInfo = enumType.GetMember(enumVal.ToString());
            var attr = memInfo[0].GetCustomAttributes(false).OfType<EnumMemberAttribute>().FirstOrDefault();
            if (attr != null)
            {
                return attr.Value;
            }

            return null;
        }

        public static string AlterConnectionString(string connectionString, Dictionary<ConnectionStringParts, string> csParts)
        {

            var csDict = new Dictionary<string, string>(
                connectionString.Split(';').Select(t => t.Split('=')).ToDictionary(t => t[0], t => t[1]), StringComparer.OrdinalIgnoreCase
            );

            foreach (var part in csParts.Keys)
            {
                var key = GetEnumMemberAttrValue(typeof(ConnectionStringParts), part) ?? part.ToString();
                csDict[key] = csParts[part];
            }

            return string.Join(";", csDict.Select(kv => kv.Key + "=" + kv.Value));
        }

        public static T GetEnumValue<T>(this IDataReader reader, string fieldName, T defaultValue = default(T))
        {
            var value = reader[fieldName];
            return (value != DBNull.Value) ? (T)Enum.Parse(typeof(T), value.ToString()) : defaultValue;
        }

        public static T GetValueAndDeserialize<T>(this IDataReader reader, string fieldName, T defaultValue = default(T))
        {
            var strValue = reader.GetValue<string>(fieldName);
            return (!string.IsNullOrWhiteSpace(strValue)) ? JsonSerializer.Deserialize<T>(strValue) : defaultValue;
        }

        public static bool? GetBoolValue(this IDataReader reader, string fieldName)
        {
            try
            {
                var index = reader.GetOrdinal(fieldName);
                var value = reader.GetValue(index);

                if (value == DBNull.Value)
                {
                    return null;
                }

                if (value.GetType() == typeof(bool)) { return (bool)value; }

                var strBool = value.ToString().ToLower();

                return strBool == "1" || strBool == "true" || strBool == "on";

            }
            catch (IndexOutOfRangeException)
            {
                throw new KeyNotFoundException($"Field '{fieldName}' not found");
            }
        }

        public static T GetValue<T>(this IDataReader reader, string fieldName, T defaultValue = default(T))
        {
            try
            {
                var index = reader.GetOrdinal(fieldName);
                var value = reader.GetValue(index);

                return (value != DBNull.Value) ? (T)value : defaultValue;
            }
            catch (IndexOutOfRangeException)
            {
                throw new KeyNotFoundException($"Field '{fieldName}' not found");
            }
            catch (InvalidCastException ex)
            {
                throw new InvalidCastException($"Field '{fieldName}' cast failed, {ex.Message}", ex);
            }

        }

        public static ConsolidatedDataTypes ToDataType(this Type type)
        {
            if (type == typeof(DateTime) || type == typeof(DateTime?))
            {
                return ConsolidatedDataTypes.Date;
            }
            if (type == typeof(bool) || type == typeof(bool?))
            {
                return ConsolidatedDataTypes.Boolean;
            }
            if (type == typeof(int) || type == typeof(int?)
                || type == typeof(byte) || type == typeof(byte?)
                || type == typeof(long) || type == typeof(long?))
            {
                return ConsolidatedDataTypes.WholeNumber;
            }

            if (type == typeof(double) || type == typeof(double?)
                || type == typeof(decimal) || type == typeof(decimal?)
                || type == typeof(float) || type == typeof(float?))
            {
                return ConsolidatedDataTypes.FloatNumber;
            }

            return ConsolidatedDataTypes.String;
        }

        /// <summary>
        /// Key of <see cref="DataColumn.ExtendedProperties"/>: the column type the temp table of a save uses for
        /// this column in place of the one derived from its CLR type.
        /// </summary>
        public const string TempColumnTypeProperty = "TempColumnType";

        /// <summary>The temp-table type of a decimal column whose precision is not known.</summary>
        private const string DefaultDecimalType = "decimal(38, 18)";

        /// <summary>
        /// The temp-table type for a decimal / numeric column of the given precision and scale: it holds every
        /// value the column can hold and keeps as many more decimals as fit (18 where possible), so a value
        /// with more decimals than the column has is rounded by the database when it reaches the column.
        /// </summary>
        public static string ToDecimalSqlType(int? precision, int? scale)
        {
            if (precision == null || scale == null || precision < 1 || precision > 38 || scale < 0 || scale > precision)
            {
                return DefaultDecimalType;
            }

            var integerDigits = precision.Value - scale.Value;
            return $"decimal(38, {Math.Min(38 - integerDigits, Math.Max(scale.Value, 18))})";
        }

        public static string ToSqlType(this Type type, int size = -1)
        {
            if (type == typeof(bool))
                return "bit";

            if (type == typeof(DateTime))
                return "datetime2";

            if (type == typeof(int) || type == typeof(byte))
                return "int";

            // exact: a float column would round a decimal to about 15 digits
            if (type == typeof(decimal))
                return DefaultDecimalType;

            if (type == typeof(float) || type == typeof(double))
                return "float";

            return $"nvarchar({ ((size > 0 && size < 4000) ? size.ToString() : "MAX")})";
        }

        public static string ToSybaseType(this Type type, int size = -1)
        {
            if (type == typeof(bool))
                return "bit";

            if (type == typeof(DateTime))
                return "datetime2";

            if (type == typeof(int) || type == typeof(byte))
                return "int";

            if (type == typeof(decimal))
                return DefaultDecimalType;

            if (type == typeof(float) || type == typeof(double))
                return "float";

            return $"nvarchar({((size > 0 && size < 4000) ? size.ToString() : "8000")})";
        }

        public static string ToPostreSqlType(this Type type, int size = -1)
        {
            if (type == typeof(bool))
                return "bool";

            if (type == typeof(DateTime))
                return "date";

            if (type == typeof(int) || type == typeof(byte))
                return "int";

            if (type == typeof(long))
                return "int8";

            // unconstrained numeric: exact at any precision, and the type a decimal is written as
            if (type == typeof(decimal))
                return "numeric";

            if (type == typeof(float) || type == typeof(double))
                return "float8";

            return $"varchar({ ((size > 0 && size < 4000) ? size.ToString() : "8000")})";
        }


        public static DataTable ToDataTable<T>(this IEnumerable<T> array)
        {
            if (array.Count() == 0)
            {
                return new DataTable();
            }

            var type = typeof(T);
            if (type.IsPrimitive || type == typeof(string))
            {
                var table = new DataTable();
                table.Columns.Add("Value", type);

                foreach (var item in array)
                {
                    if (type == typeof(string) && table.Columns[0].MaxLength < item.ToString().Length)
                        table.Columns[0].MaxLength = item.ToString().Length;

                    table.Rows.Add(item);
                }
                return table;
            }
            else if (array.First() is IDictionary)
            {
                var table = new DataTable();
                var firstRow = array.First() as IDictionary;
                foreach (var column in firstRow.Keys)
                {
                    var value = firstRow[column];

                    if (value is JsonElement) 
                    {
                        value = Utils.JsonElementToObject((JsonElement)value);
                    }
                    table.Columns.Add(column.ToString(), value.GetType());
                }

                foreach (var item in array)
                {
                    var row = table.NewRow();

                    var dict = item as IDictionary;

                    foreach (var column in dict.Keys)
                    {
                        var value = dict[column.ToString()];
                        if (value is JsonElement)
                        {
                            value = Utils.JsonElementToObject((JsonElement)value);
                        }

                        if (value is DateTime)
                        {
                            value = ((DateTime)value).ToString("yyyy-MM-dd'T'HH:mm:ss");
                        }


                        row[column.ToString()] = value;
                    }
                    table.Rows.Add(row);
                }

                return table;
            }
            else
            {
                var pInfos = typeof(T).GetProperties();
                var table = new DataTable();

                foreach (var pInfo in pInfos)
                {
                    table.Columns.Add(pInfo.Name, pInfo.PropertyType);
                }

                foreach (var item in array)
                {
                    var row = table.NewRow();
                    foreach (var pInfo in pInfos)
                    {
                        var column = table.Columns[pInfo.Name];
                        var value = pInfo.GetValue(item);
                        row[column] = value;
                        if (value != null && column.DataType == typeof(string) && column.MaxLength < value.ToString().Length)
                        {
                            column.MaxLength = value.ToString().Length;
                        }
                    }
                    table.Rows.Add(pInfos.Select(p => p.GetValue(item)).ToArray());
                }
                return table;
            }
        }

    }
}
