using FalconSoft.SqlData.Models;
using FalconSoft.SqlData.SqlCommands;
using System;
using System.Data;
using System.Linq;

namespace FalconSoft.SqlData.ForPostgreSql.SqlCommands
{
    public class PostgreSqlMergeDataCommand: MergeDataCommand
    {
        protected override string TempTablePrefix => "";

        public PostgreSqlMergeDataCommand() : base(new PostgreSqlBulkInsertCommand()) { }

        public override ChangeSummary Execute(IDbConnection connection, DataTable data, string tableName, string[] keyFields, string[] identityFields, string[] stringFields)
        {
            // do insert only if no keys provided
            if (keyFields == null || keyFields.Length == 0)
            {
                return _bulkInsert.Execute(connection, data, tableName, false);
                       
            }

            // create temp table
            var tempTableName = $"Temp_{Guid.NewGuid().ToString().Replace("-", "")}";

            _bulkInsert.Execute(connection, data, tempTableName, true);

            var allFieldNames = data.Columns
                .OfType<DataColumn>()
                .Select(c => c.ColumnName)
                .ToArray();
            var allButKeyFields = allFieldNames.Where(k => !keyFields.Contains(k, StringComparer.CurrentCultureIgnoreCase)).ToArray();
            var allButIdentityFields = allFieldNames.Where(k => !identityFields.Contains(k, StringComparer.CurrentCultureIgnoreCase)).ToArray();

            var updateSql = allButKeyFields.Length > 0 ? $@"
                UPDATE {tableName} as t
                SET
                    {string.Join(",\n\t", allButKeyFields.Select(f => $"{f} = u.{f}"))}
                FROM
	                {tempTableName} u
                WHERE {string.Join(" AND ", keyFields.Select(f => $"t.{f} = u.{f} "))}
            " : "";
            var insertSql = $@"

                INSERT INTO {tableName}(
                {string.Join(", ", allButIdentityFields.Select(f => $"{f.Trim(']', '[')}"))}
                )
                select 
                    {string.Join(", ", allButIdentityFields.Select(f => $"u.{f}"))} 
                from {tempTableName} u 
                    left join {tableName} t on {string.Join(" AND ", keyFields.Select(f => $"t.{f} = u.{f} "))} 
                where t.{keyFields[0]} is null
                ";

            var change = new ChangeSummary();

            if (!string.IsNullOrWhiteSpace(updateSql))
            {
                var updateCmd = connection.CreateCommand();
                updateCmd.CommandText = updateSql;
                change.Updated = updateCmd.ExecuteNonQuery();
            }

            // insert 
            var insertCmd = connection.CreateCommand();
            insertCmd.CommandText = insertSql;
            change.Inserted = insertCmd.ExecuteNonQuery();

            return change;
        }


    }
}
