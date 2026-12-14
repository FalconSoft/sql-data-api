
using System;
using System.Collections.Generic;
using System.Data;
using System.Text.Json;
using System.Text.Json.Serialization;
using static FalconSoft.SqlData.Models.Table;

namespace FalconSoft.SqlData.Models
{
    [AttributeUsage(AttributeTargets.Property, Inherited = false)]
    public class SqlParameterAttribute : Attribute
    {
        public ParameterDirection Direction { get; set; }
    }

    /// <summary>
    /// A single result set produced by a SQL statement or batch.
    /// Exactly one of <see cref="Table"/> / <see cref="Items"/> is populated, depending on the requested output type.
    /// </summary>
    public class QueryResultSet
    {
        public Table Table { get; set; }

        public IList<Dictionary<string, object>> Items { get; set; }

        public IList<QueryResult.ResultFieldInfo> Fields { get; set; }
    }

    public class QueryResult : QueryResultSet
    {
        [JsonConverter(typeof(JsonStringEnumConverter))]
        public ResultTypes ResultType { get; set; }

        public string Message { get; set; }

        /// <summary>
        /// Result sets after the first one, in the order the database returned them.
        /// The first result set stays in <see cref="QueryResultSet.Table"/> / <see cref="QueryResultSet.Items"/>
        /// so existing clients keep working. Empty when the batch produced at most one result set.
        /// </summary>
        public IList<QueryResultSet> AdditionalResultSets { get; set; } = new List<QueryResultSet>();

        public Dictionary<string, object> OutputParameters { get; internal set; }

        public class ResultFieldInfo
        {
            public string FieldName { get; set; }

            [JsonConverter(typeof(JsonStringEnumConverter))]
            public ConsolidatedDataTypes DataType { get; set; }
        }

        public enum ResultTypes { Items, Table }
    }

    public class Table
    {
        [JsonConverter(typeof(JsonStringEnumConverter))]
        public enum ConsolidatedDataTypes { String, LargeString, WholeNumber, BigIntNumber, FloatNumber, DateTime, Date, Boolean, Text, Binary}

        [JsonPropertyName("fieldDataTypes")]
        public ConsolidatedDataTypes[] FieldDataTypes { get; set; }

        public string[] FieldNames { get; set; }

        public IList<object[]> Rows { get; set; }
    }

    public class ExecuteDto
    {
        [JsonConverter(typeof(JsonStringEnumConverter))]
        public CommandType? CommandType { get; set; }

        public string Sql { get; set; }

        public Dictionary<string, object> Params { get; set; }

        public Dictionary<string, string> ParamDirections { get; set; }
    }

}
