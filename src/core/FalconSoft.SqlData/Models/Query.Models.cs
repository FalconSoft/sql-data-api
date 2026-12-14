using FalconSoft.SqlData.Common;
using System;
using System.Collections.Generic;
using System.Runtime.Serialization;
using System.Text;
using System.Text.Json.Serialization;

namespace FalconSoft.SqlData.Models
{

    public enum SortDirection { ASC, DESC }

    public enum JoinTypes { InnerJoin, RightJoin, LeftJoin, FullJoin }

    public enum FilterOperation
    {
        [EnumMember(Value = "Equal")]
        Equal,

        [EnumMember(Value = "Not Equal")]
        NotEqual,

        [EnumMember(Value = "Greater Than")]
        GreaterThan,

        [EnumMember(Value = "Greater Or Equal")]
        GreaterThanOrEqual,

        [EnumMember(Value = "Less Than")]
        LessThan,

        [EnumMember(Value = "Less Or Equal")]
        LessThanOrEqual,

        [EnumMember(Value = "Between")]
        Between,

        [EnumMember(Value = "Like")]
        Like,

        [EnumMember(Value = "Not Like")]
        NotLike,

        [EnumMember(Value = "In")]
        In,

        [EnumMember(Value = "Not In")]
        NotIn,

        [EnumMember(Value = "Is Null")]
        IsNull,

        [EnumMember(Value = "Is Not Null")]
        IsNotNull,

        [EnumMember(Value = "_Is_")]
        _Is,

        [EnumMember(Value = "_Not_")]
        _Not
    }

    public class UpdateTableRequestDto
    { 
        public FilterRequestObject Filter { get; set; }

        public Dictionary<string, object> UpdateProperties { get; set; }
    }

    public class FilterRequestObject
    {
        public string? FilterString { get; set; }

        public Dictionary<string, object>? FilterParameters { get; set; }
    }

    public class QueryInfoRequestObject : FilterRequestObject
    {
        public string? Select { get; set; }

        public int? Skip { get; set; }

        public int? Top { get; set; }

        public string? OrderBy { get; set; }

        public string? MainTableAlias { get; set; }

        public IList<TableJoin>? TablesJoin { get; set; }
    }

    public enum AndOr
    {
        And, Or
    }

    public class FieldItem
    {
        public string TableAlias { get; set; }

        public string FieldName { get; set; }

        public string FieldExpression { get; set; }

        public bool isGroupByField { get; set; }
    }

    public class FilterItem
    {
        public string FieldName { get; set; }

        public object Value { get; set; }


        [JsonConverter(typeof(StringNullableEnumConverter<FilterOperation?>))]
        public FilterOperation? Operation { get; set; }

        /// <summary>How this condition is joined to the one before it (AND when not set); not used on the first one.</summary>
        [JsonConverter(typeof(StringNullableEnumConverter<AndOr?>))]
        public AndOr? AndOr { get; set; }

        /// <summary>The number of groups (opening parentheses) that start with this condition.</summary>
        public int OpenGroups { get; set; }

        /// <summary>The number of groups (closing parentheses) that end with this condition.</summary>
        public int CloseGroups { get; set; }

        /// <summary>
        /// Set by the filter parser when <see cref="Value"/> came from a filter parameter: such a value is data
        /// and is never read as SQL, whatever it looks like.
        /// </summary>
        [JsonIgnore]
        public bool IsParameterValue { get; set; }
    }

    public enum DataObjectTypes { Table, View, Procedure, Function }

    public class TableJoin
    {
        public string TableName { get; set; }

        public string TableAlias { get; set; }

        [JsonConverter(typeof(JsonStringEnumConverter))]
        public JoinTypes JoinType { get; set; }

        public string JoinCondition { get; set; }

        public string JoinCondition2 { get; set; }
    }

    public class SortItem
    {
        public string FieldName { get; set; }

        [JsonConverter(typeof(StringNullableEnumConverter<SortDirection?>))]
        public SortDirection? Direction { get; set; }
    }

    public class QueryInfoBase
    {
        public IList<FieldItem> Fields { get; set; }

        public IList<FilterItem> Filters { get; set; }

        public IList<SortItem> OrderBy { get; set; }

        public IList<TableJoin> TableJoins { get; set; }

        public int? OffsetRowsCount { get; set; }

        public int? LimitRowsCount { get; set; }
        
        public bool Distinct { get; set; }

        public string MainTableAlias { get; set; }
    }

    public class QueryInfo : QueryInfoBase
    {
        public QueryInfo() { }

        public QueryInfo(QueryInfoBase qi, string schemaName, string tableOrViewName)
        {
            this.Distinct = qi.Distinct;
            this.Fields = qi.Fields;
            this.Filters = qi.Filters;
            this.OrderBy = qi.OrderBy;
            this.OffsetRowsCount = qi.OffsetRowsCount;
            this.LimitRowsCount = qi.LimitRowsCount;
            this.TableJoins = qi.TableJoins;
            this.TableOrViewName = tableOrViewName;
            this.MainTableAlias = qi.MainTableAlias;
            this.SchemaName = schemaName;
        }

        public string SchemaName { get; set; }

        public string TableOrViewName { get; set; }
    }
}
