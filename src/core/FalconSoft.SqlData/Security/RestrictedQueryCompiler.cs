using FalconSoft.SqlData.Models;
using FalconSoft.SqlData.Parsers;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace FalconSoft.SqlData.Security
{
    /// <summary>A query whose every part has been checked and written for the target database.</summary>
    internal sealed class CompiledQuery
    {
        public bool Distinct { get; set; }

        /// <summary>The select list; <c>*</c> when the request names no fields.</summary>
        public string Fields { get; set; }

        /// <summary>The main table with its alias.</summary>
        public string From { get; set; }

        public IList<string> Joins { get; set; } = new List<string>();

        /// <summary>Filters whose <see cref="FilterItem.FieldName"/> is finished SQL; the values stay parameters.</summary>
        public IList<FilterItem> Filters { get; set; } = new List<FilterItem>();

        public string GroupBy { get; set; }

        public string OrderBy { get; set; }

        public int? Top { get; set; }

        /// <summary>The number of rows to skip before the first one returned.</summary>
        public int? Skip { get; set; }
    }

    /// <summary>
    /// Turns the request of a caller below Admin into a <see cref="CompiledQuery"/>: tables are looked up
    /// in the connection's metadata and written with the names found there, everything else goes through
    /// <see cref="SafeSqlCompiler"/>. Anything it cannot accept is a <see cref="SqlAccessDeniedException"/>.
    /// </summary>
    internal sealed class RestrictedQueryCompiler
    {
        /// <summary>Looks a table up by schema (null = the default one) and name; null when there is none.</summary>
        public delegate Task<DbObjectLink> ObjectResolver(string schemaName, string objectName);

        private const string Hint = " Your access level accepts plain expressions only; free SQL needs Admin access to the connection.";

        private readonly SqlDialect _dialect;
        private readonly ObjectResolver _resolve;
        private readonly SafeSqlCompiler _compiler;

        public RestrictedQueryCompiler(SqlDialect dialect, ObjectResolver resolve)
        {
            _dialect = dialect;
            _resolve = resolve;
            _compiler = new SafeSqlCompiler(dialect);
        }

        public async Task<CompiledQuery> Compile(string tableOrViewName, QueryInfoRequestObject request)
        {
            request = request ?? new QueryInfoRequestObject();

            var query = new CompiledQuery
            {
                From = await ResolveTable(tableOrViewName, "table name"),
                Top = request.Top,
                Skip = request.Skip,
                Filters = CompileFilters(request)
            };

            if (!string.IsNullOrWhiteSpace(request.MainTableAlias))
            {
                query.From += " " + Checked("table alias", () => _compiler.CompileName(request.MainTableAlias));
            }

            var select = Checked("field list", () => _compiler.CompileSelectList(request.Select));
            query.Distinct = select.Distinct;
            query.Fields = select.Items.Count > 0 ? string.Join(", ", select.Items.Select(i => i.Sql + i.AliasSql)) : "*";
            query.GroupBy = string.Join(", ", select.Items.Where(i => i.IsGroupBy).Select(i => i.Sql));
            query.OrderBy = string.Join(", ", Checked("sort order", () => _compiler.CompileOrderBy(request.OrderBy)));

            foreach (var join in request.TablesJoin ?? new List<TableJoin>())
            {
                var table = await ResolveTable(join.TableName, "joined table name");
                if (!string.IsNullOrWhiteSpace(join.TableAlias))
                {
                    table += " " + Checked("joined table alias", () => _compiler.CompileName(join.TableAlias));
                }

                var condition = Checked("join condition", () => _compiler.CompileExpression(join.JoinCondition));
                if (!string.IsNullOrWhiteSpace(join.JoinCondition2))
                {
                    condition = $"({condition} AND {Checked("join condition", () => _compiler.CompileExpression(join.JoinCondition2))})";
                }

                query.Joins.Add($"{JoinKeyword(join.JoinType)} {table} ON {condition}");
            }

            return query;
        }

        /// <summary>
        /// The filter string in the data API's own syntax (<c>field operator value [and|or ...]</c>): the field of
        /// every condition is compiled, the values stay values.
        /// </summary>
        public IList<FilterItem> CompileFilters(FilterRequestObject filter)
        {
            var filters = new FilterParser().Parse(filter?.FilterString, filter?.FilterParameters);
            foreach (var item in filters)
            {
                item.FieldName = Checked("filter", () => _compiler.CompileExpression(item.FieldName));
            }

            return filters;
        }

        /// <summary>The quoted <c>schema.name</c> of a table or view of the connection, as the metadata spells it.</summary>
        public async Task<string> ResolveTable(string tableName, string what)
        {
            var name = Checked(what, () => _compiler.ParseObjectName(tableName));
            var link = await _resolve(name.SchemaName, name.ObjectName);

            if (link == null || (link.ObjectType != DataObjectTypes.Table && link.ObjectType != DataObjectTypes.View))
            {
                throw new SqlAccessDeniedException($"'{tableName}' is not a table or view of this connection.");
            }

            return Checked(what, () => _dialect.QuoteObjectName(link.SchemaName, link.ObjectName));
        }

        private static string JoinKeyword(JoinTypes join)
        {
            switch (join)
            {
                case JoinTypes.InnerJoin: return "INNER JOIN";
                case JoinTypes.LeftJoin: return "LEFT JOIN";
                case JoinTypes.RightJoin: return "RIGHT JOIN";
                case JoinTypes.FullJoin: return "FULL JOIN";
                default: throw new SqlAccessDeniedException("This type of join is not supported.");
            }
        }

        private static T Checked<T>(string what, Func<T> compile)
        {
            try
            {
                return compile();
            }
            catch (SqlExpressionException ex)
            {
                throw new SqlAccessDeniedException($"The {what} is not accepted: {ex.Message}.{Hint}");
            }
        }
    }
}
