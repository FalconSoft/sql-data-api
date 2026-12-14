using FalconSoft.SqlData.Models;
using FalconSoft.SqlData.SqlCommands;
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using Microsoft.Data.SqlClient;
using System.Linq;
using System.Security;
using System.Text;

namespace FalconSoft.SqlData.ForSqlServer.SqlCommands
{
    public class SqlServerQueryCommandBuilder : QueryCommandBuilder
    {
        protected override DbParameter CreateDbParameter(string name, object value, ParameterDirection direction = ParameterDirection.Input)
        {
            var param = new SqlParameter(name, (object)value);
            param.Direction = direction;

            // special case when we have to handle xml `<a>`
            if (value is string && !string.IsNullOrWhiteSpace(value.ToString()) && value.ToString().StartsWith("<a>") && value.ToString().EndsWith("</a>"))
            {
                param.SqlDbType = SqlDbType.Xml;
            }

            return param;
        }

        protected override void ProcessInOperation(FilterItem filter, string paramName, object[] items, out string newWhereCondition, out object filterValue)
        {
            // replace it with is null or is not null
            var opStr = (filter.Operation.Value == FilterOperation.In) ? " IN " : " NOT IN ";
            newWhereCondition = $" {WrapFieldName(filter.FieldName)} {opStr} (SELECT T.c.value('./@v', 'nvarchar(MAX)') as value FROM {paramName}.nodes('/a/i') T(c))";
            var valuesXml = string.Join("",
                items.Where(v => v != null).Select(v => $"<i v=\"{ValueToString(v)}\"/>")
            );
            filterValue = $"<a>{valuesXml}</a>";
        }

        private string ValueToString(object value) 
        {
            if (value is DateTime)
            {
                return ((DateTime)value).ToString("yyyy-MM-dd HH:mm:ss.fff");
            }

            return SecurityElement.Escape(value.ToString());
        }

    }
}
