using FalconSoft.SqlData.SqlCommands;
using System.Linq;
using System.Collections.Generic;
using System.Text;

namespace FalconSoft.SqlData.ForSybaseAse.SqlCommands
{
    public class SybaseAseDeleteRowsInTableCommand : DeleteRowsInTableCommand
    {
        public SybaseAseDeleteRowsInTableCommand() : base(new SybaseAseBulkInsertCommand()) { }

        protected override string GetDeleteSql(string tableName, string[] keyFields, string tempTableName)
        {
            var sql = $@"
                DELETE FROM {tableName}
                WHERE EXISTS(
	                SELECT 1 from {tempTableName} d
	                WHERE {string.Join(" AND ", keyFields.Select(k => KeyMatch($"{tableName}.{k}", $"d.{k}"))) }
                )
            ";

            return sql;
        }

    }
}
