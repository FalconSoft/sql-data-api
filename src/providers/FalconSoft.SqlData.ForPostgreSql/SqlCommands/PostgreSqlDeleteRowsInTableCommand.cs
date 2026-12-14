using FalconSoft.SqlData.SqlCommands;
using System.Linq;

namespace FalconSoft.SqlData.ForPostgreSql.SqlCommands
{
    public class PostgreSqlDeleteRowsInTableCommand : DeleteRowsInTableCommand
    {
        public PostgreSqlDeleteRowsInTableCommand() : base(new PostgreSqlBulkInsertCommand()) { }

        protected override string TempTablePrefix => "";

        protected override string KeyMatch(string left, string right)
        {
            return $"{left} IS NOT DISTINCT FROM {right}";
        }

        protected override string GetDeleteSql(string tableName, string[] keyFields, string tempTableName)
        {
            var sql = $@"
                DELETE FROM {tableName}
                WHERE EXISTS(
	                SELECT 1 from {tempTableName} d
	                WHERE {string.Join(" AND ", keyFields.Select(k => KeyMatch($"{tableName}.{k}", $"d.{k}")))}
                )
            ";

            return sql;
        }

    }
}
