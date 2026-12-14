using FalconSoft.SqlData.Models;
using FalconSoft.SqlData.Security;
using FalconSoft.SqlData.SqlCommands;
using Npgsql;
using System;
using System.Data;
using System.Data.Common;
using System.Linq;
using System.Security;
using System.Text;

namespace FalconSoft.SqlData.ForPostgreSql.SqlCommands
{
    public class PostgreSqlQueryCommandBuilder : QueryCommandBuilder
    {
        protected override bool UseSquareBrackets => false;

        protected override bool WrapFieldAlias => false;

        protected override void SetPaging(int? limit, int? offset, bool distinct, ref string orderBy, out string afterSelect, out string atEnd)
        {
            afterSelect = "";
            atEnd = limit > 0 ? $"LIMIT {limit.Value}" : "";

            if (offset > 0)
            {
                atEnd += $" OFFSET {offset.Value}";
            }
        }

        public override SqlDialect Dialect => SqlDialect.PostgreSql;


        protected override DbParameter CreateDbParameter(string name, object value, ParameterDirection direction = ParameterDirection.Input)
        {
            var param = new NpgsqlParameter(name, (object)value);
            param.Direction = direction;
            return param;
        }

        protected override void ProcessInOperation(FilterItem filter, string paramName, object[] items, out string newWhereCondition, out object? filterValue)
        {
            // The values are written into the statement (an untyped literal takes the column's type, a parameter
            // would not), so each one goes through the dialect: quotes and backslashes cannot end the literal.
            var opStr = (filter.Operation.Value == FilterOperation.In) ? " IN " : " NOT IN ";
            newWhereCondition = $" {WrapFieldName(filter.FieldName)} {opStr} ({string.Join(',', items.Where(v => v != null).Select(Dialect.FormatLiteral))})";

            filterValue = null;
        }

    }
}
