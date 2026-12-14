using FalconSoft.SqlData.Models;
using System;
using System.Data;
using System.Linq;

namespace FalconSoft.SqlData.SqlCommands
{
    public abstract class DeleteRowsInTableCommand
    {
        private readonly IBulkInsertCommand _bulkInsert;
        public DeleteRowsInTableCommand(IBulkInsertCommand bulkInsert)
        {
            _bulkInsert = bulkInsert;
        }

        protected virtual string TempTablePrefix => "#";

        /// <summary>
        /// Row match on one key column. NULL-safe, because a table without a primary key is
        /// deleted by all its columns and any of them may be NULL.
        /// </summary>
        protected virtual string KeyMatch(string left, string right)
        {
            return $"({left} = {right} OR ({left} IS NULL AND {right} IS NULL))";
        }

        protected virtual string GetDeleteSql(string tableName, string[] keyFields, string tempTableName)
        {
            return $@"
                    DELETE t FROM {tableName} t
                    INNER JOIN {tempTableName} d 
                    ON {string.Join(" AND ", keyFields.Select(k => KeyMatch($"t.[{k}]", $"d.[{k}]")))}
                ";
        }

        public ChangeSummary Execute(IDbConnection connection, DataTable data, string tableName, string[] keyFields)
        {
            // do insert only if no keys provided
            if (keyFields == null || keyFields.Length == 0)
            {
                return new ChangeSummary();
            }

            var tempTableName = $"{TempTablePrefix}Temp_{Guid.NewGuid().ToString().Replace("-", "")}";
            _bulkInsert.Execute(connection, data, tempTableName, true);


            var allFieldNames = data.Columns
                .OfType<DataColumn>()
                .Select(c => c.ColumnName)
                .ToArray();
            var allButKeyFields = allFieldNames.Where(k => !keyFields.Contains(k));

            string sql = GetDeleteSql(tableName, keyFields, tempTableName);

            var cmd = connection.CreateCommand();
            cmd.CommandText = sql;
            var deleted = cmd.ExecuteNonQuery();

            return new ChangeSummary { Deleted = deleted };
        }

    }
}
