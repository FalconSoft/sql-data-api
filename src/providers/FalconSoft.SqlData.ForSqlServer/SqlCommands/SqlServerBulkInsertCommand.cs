using FalconSoft.SqlData.Models;
using FalconSoft.SqlData.SqlCommands;
using System;
using System.Linq;
using System.Data;
using System.Text;
using Microsoft.Data.SqlClient;
using FalconSoft.SqlData.Common;

namespace FalconSoft.SqlData.ForSqlServer.SqlCommands
{
    public class SqlServerBulkInsertCommand : IBulkInsertCommand
    {
        private string ColumnToSqlField(DataColumn column)
        {
            // a decimal column carries the type that fits its table column (SqlDataProvider.DtoTableToTable)
            var type = column.ExtendedProperties[SqlHelper.TempColumnTypeProperty] as string
                ?? column.DataType.ToSqlType(column.MaxLength);

            return $"[{column.ColumnName}] {type}";
        }

        public ChangeSummary Execute(IDbConnection connection, DataTable data, string tableName, bool createNew = true)
        {
            if (createNew)
            {
                var createTableCmd = connection.CreateCommand();
                createTableCmd.CommandText =
                    $@"create table {tableName}({string.Join(", ",
                        data.Columns.OfType<DataColumn>().Select(ColumnToSqlField))})";
                createTableCmd.ExecuteNonQuery();
            }

            // write data
            using (var sqlBulk = new SqlBulkCopy((SqlConnection)connection))
            {
                sqlBulk.DestinationTableName = tableName;
                foreach (DataColumn column in data.Columns)
                {
                    sqlBulk.ColumnMappings.Add(column.ColumnName, column.ColumnName);
                }
                sqlBulk.WriteToServer(data);
            }

            return new ChangeSummary { Inserted = data.Rows.Count };
        }
    }
}
