using AdoNetCore.AseClient;
using FalconSoft.SqlData.Common;
using FalconSoft.SqlData.Models;
using FalconSoft.SqlData.Security;
using FalconSoft.SqlData.SqlCommands;
using System;
using System.Data;
using System.Data.Common;
using System.Linq;
using System.Security;
using System.Text;

namespace FalconSoft.SqlData.ForSybaseAse.SqlCommands
{
    public class SybaseAseQueryCommandBuilder : QueryCommandBuilder
    {
        public override SqlDialect Dialect => SqlDialect.SybaseAse;

        protected override void SetPaging(int? limit, int? offset, bool distinct, ref string orderBy, out string afterSelect, out string atEnd)
        {
            if (offset > 0)
            {
                // ASE has no OFFSET before 16.0 SP02; better a clear answer than rows that were not skipped
                throw new UiFriendlyException("$skip is not supported on Sybase ASE connections.");
            }

            base.SetPaging(limit, offset, distinct, ref orderBy, out afterSelect, out atEnd);
        }

        protected override DbParameter CreateDbParameter(string paramName, object value, ParameterDirection direction = ParameterDirection.Input)
        {
            var param = new AseParameter('@' + paramName.TrimStart('@'), value);
            param.Direction = direction;
            return param;
        }

        protected override void ProcessInOperation(FilterItem filter, string paramName, object[] items, out string newWhereCondition, out object? filterValue)
        {
            // The values are written into the statement, so each one goes through the dialect: a quote inside
            // a value cannot end the literal.
            var opStr = (filter.Operation == FilterOperation.In) ? " IN " : " NOT IN ";
            newWhereCondition = $" {WrapFieldName(filter.FieldName)} {opStr} ({string.Join(',', items.Where(v => v != null).Select(Dialect.FormatLiteral))})";

            filterValue = null;

        }

    }
}
