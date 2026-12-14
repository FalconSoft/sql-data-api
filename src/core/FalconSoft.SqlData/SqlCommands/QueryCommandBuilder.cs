using FalconSoft.SqlData.Common;
using FalconSoft.SqlData.Models;
using FalconSoft.SqlData.Security;
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Linq;
using System.Text.Json;

namespace FalconSoft.SqlData.SqlCommands
{
    public abstract class QueryCommandBuilder
    {
        protected abstract DbParameter CreateDbParameter(string name, object value, ParameterDirection direction = ParameterDirection.Input);
        protected abstract void ProcessInOperation(FilterItem filter, string paramName, object[] items, out string newWhereCondition, out object? filterValue);

        /// <summary>
        /// How the vendor limits (<c>$top</c>) and skips (<c>$skip</c>) rows: <paramref name="afterSelect"/> is
        /// written right after <c>SELECT [DISTINCT]</c> and <paramref name="atEnd"/> after the sort order. The
        /// default is T-SQL: <c>TOP n</c>, or <c>OFFSET m ROWS [FETCH NEXT n ROWS ONLY]</c> when rows are
        /// skipped. OFFSET belongs to ORDER BY there, so a query without a sort order is given one that changes
        /// nothing; skipping rows is repeatable only when the caller sorts by something unique.
        /// </summary>
        protected virtual void SetPaging(int? limit, int? offset, bool distinct, ref string orderBy, out string afterSelect, out string atEnd)
        {
            afterSelect = "";
            atEnd = "";

            if (offset > 0)
            {
                if (string.IsNullOrWhiteSpace(orderBy))
                {
                    // DISTINCT accepts only items of the select list in ORDER BY, hence its first column
                    orderBy = distinct ? "1" : "(SELECT NULL)";
                }

                atEnd = $"OFFSET {offset.Value} ROWS";
                if (limit > 0)
                {
                    atEnd += $" FETCH NEXT {limit.Value} ROWS ONLY";
                }
            }
            else if (limit > 0)
            {
                afterSelect = $"TOP {limit.Value}";
            }
        }

        protected virtual bool UseSquareBrackets => true;

        protected virtual bool WrapFieldAlias => true;

        protected string OpenSquareBracket => UseSquareBrackets ? "[" : "";

        protected string CloseSquareBracket => UseSquareBrackets ? "]" : "";

        /// <summary>How the vendor quotes names and writes literals.</summary>
        public virtual SqlDialect Dialect => SqlDialect.SqlServer;

        /// <summary>
        /// True while a <see cref="CompiledQuery"/> is built: the field of every filter is finished SQL and is
        /// written as it is, and a value is never read as SQL.
        /// </summary>
        private bool _fieldsAreCompiled;

        /// <summary><c>[name]</c> with a closing bracket inside the name doubled; the name as it is where the vendor has no brackets.</summary>
        protected string WrapName(string name)
        {
            name = (name ?? "").Trim(']', '[');
            return UseSquareBrackets ? $"[{name.Replace("]", "]]")}]" : name;
        }

        protected string FormatTableName(string tableName, bool useSquareBrackets = true)
        {
            var tokens = tableName.Split('.');
            var schema = tokens.Length == 2 ? tokens[0] : "dbo";
            var name = (tokens.Length == 2 ? tokens[1] : tokens[0]).Trim(']', '[');
            return $"{schema}.{(useSquareBrackets ? "[" + name.Replace("]", "]]") + "]" : name)}";
        }

        private string JoinString(JoinTypes join)
        {
            if (join == JoinTypes.InnerJoin) return "INNER JOIN";
            if (join == JoinTypes.LeftJoin) return "LEFT JOIN";
            if (join == JoinTypes.RightJoin) return "RIGHT JOIN";
            if (join == JoinTypes.FullJoin) return "FULL JOIN";

            throw new NotSupportedException("This type of join is NotSupportedException supported yet");
        }

        protected string WrapFieldName(string fieldName)
        {
            if (_fieldsAreCompiled)
            {
                return fieldName;
            }

            if (fieldName.IndexOf(' ') > 0 || fieldName.IndexOf('(') > 0)
            {
                // this field is more complex so no need for any transformation
                return fieldName;
            }

            var ind = fieldName.IndexOf('.');
            if (ind > 0)
            {
                return fieldName.Substring(0, ind) + "." + WrapName(fieldName.Substring(ind + 1));
            }
            else
            {
                return WrapName(fieldName);
            }
        }

        protected string GetSqlOperation(FilterOperation filterOperation)
        {
            switch (filterOperation)
            {
                case FilterOperation.Equal:
                    return "=";
                case FilterOperation.NotEqual:
                    return "<>";
                case FilterOperation.GreaterThan:
                    return ">";
                case FilterOperation.GreaterThanOrEqual:
                    return ">=";
                case FilterOperation.LessThan:
                    return "<";
                case FilterOperation.LessThanOrEqual:
                    return "<=";
                case FilterOperation.Between:
                    return "BETWEEN";
                case FilterOperation.Like:
                    return "LIKE";
                case FilterOperation.NotLike:
                    return "NOT LIKE";
                case FilterOperation.In:
                    return "IN";
                case FilterOperation.NotIn:
                    return "NOT IN";
                case FilterOperation.IsNull:
                    return "IS NULL";
                case FilterOperation.IsNotNull:
                    return "IS NOT NULL";
                default:
                    throw new ApplicationException("Unknown FilterOperation");
            }
        }

        private string SelectFieldToFieldString(FieldItem sField)
        {
            var quote = WrapFieldAlias ? "'" : "";

            var field = $"{WrapFieldName(sField.FieldExpression)} ";

            if (field.Split('.').Last().Trim() != sField.FieldName) {
                field += $" {quote}{(WrapFieldAlias ? sField.FieldName.Replace("'", "''") : sField.FieldName)}{quote}";
            }
            return field;
        }

        public string CreateWhereCondition(IList<FilterItem> filters, DbParameterCollection dbParameters)
        {
            var whereConditions = "";

            int cc = 0;
            bool isFirst = true;
            int openGroups = 0;
            foreach (var filter in filters)
            {
                bool skipParameter = false;
                bool isComplex = false;
                bool isValueSqlExpression = false;

                if (filter.Value == null && filter.Operation.Value != FilterOperation.IsNull && filter.Operation.Value != FilterOperation.IsNotNull)
                {
                    throw new ApplicationException("Filter Value is not provided. Please use IsNull / IsNotNull operator. Or alternatively operation IN with 'value': [null]");
                }

                if (!isFirst)
                {
                    // how this condition is joined to the one before it
                    whereConditions += $" {(filter.AndOr == AndOr.Or ? "OR" : "AND")} ";
                }
                isFirst = false;

                // the groups that start with this condition; those that end with it are closed after it
                openGroups += Math.Max(0, filter.OpenGroups);
                var closeGroups = Math.Max(0, filter.CloseGroups);
                if (openGroups > 100 || closeGroups > openGroups)
                {
                    throw new FormatException("The parentheses of the filter do not match");
                }
                openGroups -= closeGroups;
                whereConditions += new string('(', Math.Max(0, filter.OpenGroups));
                var closing = new string(')', closeGroups);

                var paramName = $"@Value_{cc++}";

                object filterValue = filter.Value ?? "";
                if (filterValue is JsonElement && ((JsonElement)filterValue).ValueKind != JsonValueKind.Array)
                {
                    filterValue = Utils.JsonElementToObject((JsonElement)filterValue);
                }

                var newWhereCondition = $"{WrapFieldName(filter.FieldName)} {GetSqlOperation(filter.Operation.Value)} {paramName}";

                if (filter.Operation.Value == FilterOperation.In || filter.Operation.Value == FilterOperation.NotIn)
                {
                    var items = new object[0];
                    if (filter.Value is IEnumerable<object>)
                    {
                        items = ((IEnumerable<object>)filter.Value)
                            .Select(v => (v is JsonElement) ? Utils.JsonElementToObject((JsonElement)v) : v)
                            // .Where(v => v != null)
                            .ToArray();
                    }
                    else if (filter.Value is JsonElement && ((JsonElement)filterValue).ValueKind == JsonValueKind.Array)
                    {
                        items = ((JsonElement)filterValue).EnumerateArray()
                            .Select(r => Utils.JsonElementToObject(r))
                            .ToArray();
                    }
                    else if (
                        // a query written into the filter itself; the value of a filter parameter is always data
                        !filter.IsParameterValue
                        && (filter.Value.ToString().Trim().StartsWith("(select", StringComparison.OrdinalIgnoreCase)
                            || filter.Value.ToString().Trim().StartsWith("( select", StringComparison.OrdinalIgnoreCase))
                        )
                    {
                        if (_fieldsAreCompiled)
                        {
                            throw new SqlAccessDeniedException("A query inside a filter needs Admin access to the connection.");
                        }

                        isValueSqlExpression = true;
                        skipParameter = true;
                    }
                    else
                    {
                        items = Utils.SplitText(filter.Value.ToString(), new[] { ',' }, new[] { "''" })
                                .Select(s =>
                                {
                                    s = s.Trim();
                                    if (s.StartsWith("'")) s = s.Substring(1);
                                    if (s.EndsWith("'")) s = s.Substring(0, s.Length - 1);
                                    if (s.StartsWith("('")) s = s.Substring(2);
                                    if (s.EndsWith("')")) s = s.Substring(0, s.Length - 2);
                                    return s;
                                })
                                .ToArray();
                    }

                    var count = items.Length;


                    if (items.Length < count)
                    {
                        // there were some null values. So, we need to add some 
                        var substituteOps = (filter.Operation.Value == FilterOperation.In) ? FilterOperation.IsNull : FilterOperation.IsNotNull;
                        newWhereCondition = $"{WrapFieldName(filter.FieldName)} {GetSqlOperation(substituteOps)} ";
                        isComplex = true;
                    }
                    if (!isValueSqlExpression && items.Length == 0)
                    {
                        whereConditions += newWhereCondition + closing;
                        continue;
                    }

                    if (isComplex)
                    {
                        whereConditions += $" ({newWhereCondition} OR ";
                    }

                    if (isValueSqlExpression)
                    {
                        var opStr = (filter.Operation.Value == FilterOperation.In) ? " IN " : " NOT IN ";
                        newWhereCondition = $"{WrapFieldName(filter.FieldName)} {opStr} {filter.Value} ";
                    }
                    else if (items.Length == 1)
                    {
                        filterValue = items[0];


                        if (filterValue != null)
                        {
                            // if only one item, then IN (NOT IN) is substituted with Equal (Not Equal)
                            var substituteOps = (filter.Operation.Value == FilterOperation.In) ? FilterOperation.Equal : FilterOperation.NotEqual;
                            newWhereCondition = $"{WrapFieldName(filter.FieldName)} {GetSqlOperation(substituteOps)} {paramName}";
                        }
                        else
                        {
                            var substituteOps = (filter.Operation.Value == FilterOperation.In) ? " IS " : " IS NOT ";
                            newWhereCondition = $"{WrapFieldName(filter.FieldName)} {substituteOps} NULL";
                        }
                    }
                    else
                    {
                        ProcessInOperation(filter, paramName, items, out newWhereCondition, out filterValue);
                        skipParameter = filterValue == null;

                        if (items.Count(v => v == null) > 0)
                        {
                            // Since we excluded nulls, we need to filter for nulls as well
                            var substituteOps = (filter.Operation.Value == FilterOperation.In) ? " IS " : " IS NOT ";
                            newWhereCondition = $" ({newWhereCondition} OR {WrapFieldName(filter.FieldName)} {substituteOps} NULL) ";
                        }
                    }
                }

                if (filter.Operation.Value == FilterOperation.IsNull || filter.Operation.Value == FilterOperation.IsNotNull)
                {
                    newWhereCondition = $"{WrapFieldName(filter.FieldName)} {GetSqlOperation(filter.Operation.Value)}";
                    skipParameter = true;
                }

                whereConditions += newWhereCondition;
                if (isComplex)
                {
                    whereConditions += ") ";
                }
                whereConditions += closing;
                if (!skipParameter && filterValue != null)
                {
                    dbParameters.Add(CreateDbParameter(paramName, filterValue));
                }
            }

            if (openGroups != 0)
            {
                throw new FormatException("The parentheses of the filter do not match");
            }

            return whereConditions;
        }

        public virtual void Build(DbCommand command, QueryInfo queryInfo)
        {
            queryInfo.Filters = queryInfo.Filters ?? new FilterItem[0];
            queryInfo.OrderBy = queryInfo.OrderBy ?? new SortItem[0];

            var selectFields = queryInfo.Fields ?? new List<FieldItem>();
            var fields = (selectFields != null && selectFields.Count > 0) ? string.Join(", ", selectFields.Select(SelectFieldToFieldString)) : " * ";
            var tableName = $"{queryInfo.SchemaName}.{WrapName(queryInfo.TableOrViewName)}";
            string whereConditions = CreateWhereCondition(queryInfo.Filters, command.Parameters);

            var groupBy = selectFields.Any(f => f.isGroupByField) ?
                string.Join(", ", selectFields.Where(f => f.isGroupByField).Select(s => $"{WrapFieldName(s.FieldExpression)}"))
                : "";

            // A sort item is a column (`name` or `alias.name`) and nothing else: it is checked and quoted here
            var columns = new SafeSqlCompiler(Dialect);
            var orderBy = string.Join(" , ", queryInfo.OrderBy.Select(r =>
                $"{columns.CompileColumn(r.FieldName)} {(r.Direction == SortDirection.DESC ? "DESC" : "ASC")}"));

            var joins = "";
            foreach (var join in queryInfo.TableJoins ?? new List<TableJoin>())
            {
                var joinCondition = join.JoinCondition;

                if (!string.IsNullOrWhiteSpace(join.JoinCondition2))
                {
                    joinCondition = $"{join.JoinCondition} AND {join.JoinCondition2}";
                }

                joins += $" {JoinString(join.JoinType)} {FormatTableName(join.TableName)} {join.TableAlias} on {joinCondition} {Environment.NewLine}";
            }

            SetSelectCommand(command, queryInfo.Distinct, queryInfo.LimitRowsCount, queryInfo.OffsetRowsCount, fields,
                $"{tableName} {queryInfo.MainTableAlias}", joins, whereConditions, groupBy, orderBy);
        }

        /// <summary>Builds a query whose parts were all checked and written by <see cref="RestrictedQueryCompiler"/>.</summary>
        internal void Build(DbCommand command, CompiledQuery query)
        {
            _fieldsAreCompiled = true;
            try
            {
                var whereConditions = CreateWhereCondition(query.Filters ?? new FilterItem[0], command.Parameters);
                var joins = string.Join(Environment.NewLine, query.Joins ?? new string[0]);

                SetSelectCommand(command, query.Distinct, query.Top, query.Skip, query.Fields, query.From, joins, whereConditions,
                    query.GroupBy, query.OrderBy);
            }
            finally
            {
                _fieldsAreCompiled = false;
            }
        }

        /// <summary>Builds the WHERE condition of filters whose fields were compiled by <see cref="RestrictedQueryCompiler"/>.</summary>
        internal string CreateCompiledWhereCondition(IList<FilterItem> filters, DbParameterCollection dbParameters)
        {
            _fieldsAreCompiled = true;
            try
            {
                return CreateWhereCondition(filters, dbParameters);
            }
            finally
            {
                _fieldsAreCompiled = false;
            }
        }

        private void SetSelectCommand(DbCommand command, bool distinct, int? limitRowsCount, int? offsetRowsCount, string fields,
            string from, string joins, string whereConditions, string groupBy, string orderBy)
        {
            SetPaging(limitRowsCount, offsetRowsCount, distinct, ref orderBy, out var afterSelect, out var atEnd);

            var sql = $@"
                select {(distinct ? " DISTINCT " : "")}
                    {afterSelect}
                    {fields}
                from {from}
                {(string.IsNullOrWhiteSpace(joins) ? "" : joins)} 

                {(string.IsNullOrWhiteSpace(whereConditions) ? "" : "where " + whereConditions)} 
                {(string.IsNullOrWhiteSpace(groupBy) ? "" : "group by " + groupBy)} 
                {(string.IsNullOrWhiteSpace(orderBy) ? "" : "order by " + orderBy)} 
                {atEnd}
                ";

            command.CommandType = CommandType.Text;
            command.CommandText = sql;
        }

    }
}
