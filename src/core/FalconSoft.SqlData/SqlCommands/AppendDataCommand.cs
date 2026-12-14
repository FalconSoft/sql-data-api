using System;
using System.Data;
using System.Linq;

namespace FalconSoft.SqlData.SqlCommands
{
    public abstract class AppendDataCommand
    {
        private readonly IBulkInsertCommand _bulkInsert;
        public virtual string TempTablePrefix => "#";

        public AppendDataCommand(IBulkInsertCommand bulkInsert)
        {
            _bulkInsert = bulkInsert;
        }

        public void Execute(IDbConnection connection, DataTable data, string tableName, string[] identityFields)
        {
            var tempTableName = $"{TempTablePrefix}Temp_{Guid.NewGuid().ToString().Replace("-", "")}";

            _bulkInsert.Execute(connection, data, tempTableName, true);

            var allFieldNames = data.Columns
                .OfType<DataColumn>()
                .Select(c => c.ColumnName)
                .ToArray();

            var allButIdentityFields = allFieldNames.Where(k => !identityFields.Contains(k, StringComparer.CurrentCultureIgnoreCase)).ToArray();


            var sql = $@"
            INSERT INTO {tableName}(
            {string.Join("," + Environment.NewLine, allButIdentityFields)}
            )
            select 
            {string.Join("," + Environment.NewLine, allButIdentityFields)}
            from {tempTableName}
                ";

            var cmd = connection.CreateCommand();
            cmd.CommandText = sql;
            cmd.ExecuteNonQuery();
        }

    }
}
