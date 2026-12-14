using FalconSoft.SqlData.Models;
using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Text;

namespace FalconSoft.SqlData.SqlCommands
{
    public abstract class MergeDataCommand
    {
        protected readonly IBulkInsertCommand _bulkInsert;
        public MergeDataCommand(IBulkInsertCommand bulkInsert)
        {
            _bulkInsert = bulkInsert;
        }

        protected virtual string TempTablePrefix => "#";
        protected virtual string AddCollateText => "";

        protected virtual bool UseSquareBrackets => true;

        protected string OpenSquareBracket => UseSquareBrackets ? "[" : "";

        protected string CloseSquareBracket => UseSquareBrackets ? "]" : "";

        public virtual ChangeSummary Execute(IDbConnection connection, DataTable data, string tableName, string[] keyFields, string[] identityFields, string[] stringFields)
        {
            // do insert only if no keys provided
            if (keyFields == null || keyFields.Length == 0)
            {
                return _bulkInsert.Execute(connection, data, tableName, false);
            }

            var tempTableName = $"{TempTablePrefix}Temp_{Guid.NewGuid().ToString().Replace("-", "")}";
            var bulkInsert = _bulkInsert.Execute(connection, data, tempTableName, true);

            var allFieldNames = data.Columns
                .OfType<DataColumn>()
                .Select(c => c.ColumnName)
                .ToArray();
            var allButKeyFields = allFieldNames.Where(k => !keyFields.Contains(k, StringComparer.CurrentCultureIgnoreCase)).ToArray();
            var allButIdentityFields = allFieldNames.Where(k => !identityFields.Contains(k, StringComparer.CurrentCultureIgnoreCase)).ToArray();

            Func<string, string> addCollate = (fName) => stringFields.Contains(fName, StringComparer.CurrentCultureIgnoreCase) ? AddCollateText : "";

            var updateSql = allButKeyFields.Length > 0 ? $@"
                UPDATE {tableName}
                SET
                    {string.Join(",\n\t", allButKeyFields.Select(f => $"{tableName}.[{f}] = u.[{f}]"))}
                FROM
	                {tableName} t 
		                inner join {tempTableName} u on {string.Join(" AND ", keyFields.Select(f => $"t.[{f}] {addCollate(f)} = u.[{f}] {addCollate(f)} "))} 
                set @updated = @@ROWCOUNT
            " : "";
            var mergeSql = $@"
                declare @updated int
                declare @inserted int

                set @updated = 0
                set @inserted = 0

                -- update
                {updateSql}


                -- insert
                INSERT INTO {tableName}(
                {string.Join(", ", allButIdentityFields.Select(f => $"[{f.Trim(']', '[')}]"))}
                )
                select 
                    {string.Join(", ", allButIdentityFields.Select(f => $"u.[{f}]"))} 
                from {tempTableName} u 
                    left join {tableName} t on {string.Join(" AND ", keyFields.Select(f => $"t.[{f}] {addCollate(f)} = u.[{f}] {addCollate(f)} "))} 
                where t.[{keyFields[0]}] is null
                
                set @inserted = @@ROWCOUNT

                select @updated as UPDATED, @inserted as inserted
                ";

            var mergeCmd = connection.CreateCommand();
            mergeCmd.CommandText = mergeSql;

            var change = new ChangeSummary();
            using (var reader = mergeCmd.ExecuteReader())
            {
                while (reader.Read())
                {
                    change.Inserted = reader.GetInt32(1);
                    change.Updated = reader.GetInt32(0);
                }
            }

            return change;

        }
    }
}
