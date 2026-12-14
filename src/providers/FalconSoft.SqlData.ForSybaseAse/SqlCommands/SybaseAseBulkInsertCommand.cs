using FalconSoft.SqlData.Models;
using FalconSoft.SqlData.SqlCommands;
using System;
using System.Linq;
using System.Data;

using FalconSoft.SqlData.Common;
using AdoNetCore.AseClient;

namespace FalconSoft.SqlData.ForSybaseAse.SqlCommands
{
    public class SybaseAseBulkInsertCommand : IBulkInsertCommand
    {
        private string ColumnToSqlField(DataColumn column)
        {
            return $"[{column.ColumnName}] {column.DataType.ToSybaseType(column.MaxLength)} NULL";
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


            foreach (DataRow row in data.Rows)
            {
                var command = new AseCommand(
                $@"
                    insert into {tableName} 
                        ({string.Join(", ", data.Columns.OfType<DataColumn>().Select(c => c.ColumnName))})
                    values ({string.Join(", ", data.Columns.OfType<DataColumn>().Select(c => $"@{c.ColumnName}"))})
                    ",
                (AseConnection)connection);

                foreach (DataColumn column in data.Columns)
                {
                    command.Parameters.Add(new AseParameter("@" + column.ColumnName, row[column]));
                }
                command.ExecuteNonQuery();

            }

            return new ChangeSummary { Inserted = data.Rows.Count };
        }
    }
}
