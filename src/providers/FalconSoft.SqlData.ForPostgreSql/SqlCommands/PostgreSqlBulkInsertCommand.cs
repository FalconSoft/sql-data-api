using FalconSoft.SqlData.Models;
using FalconSoft.SqlData.SqlCommands;
using System;
using System.Linq;
using System.Data;

using FalconSoft.SqlData.Common;
using NpgsqlTypes;
using Npgsql;

namespace FalconSoft.SqlData.ForPostgreSql.SqlCommands
{
    public class PostgreSqlBulkInsertCommand : IBulkInsertCommand
    {
        protected virtual string ColumnToSqlField(DataColumn column)
        {
            return $"{column.ColumnName} {column.DataType.ToPostreSqlType(column.MaxLength)} NULL";
        }

        public ChangeSummary Execute(IDbConnection connection, DataTable data, string tableName, bool createNew = true)
        {
            if (createNew)
            {
                var createTableCmd = connection.CreateCommand();
                createTableCmd.CommandText =
                    $@"CREATE TEMP TABLE {tableName}({string.Join(", ",
                        data.Columns.OfType<DataColumn>().Select(ColumnToSqlField))})";
                createTableCmd.ExecuteNonQuery();
            }

            var fieldNames = string.Join(", ", data.Columns
                .OfType<DataColumn>()
                .Select(f => f.ColumnName));

            using (var writer = (connection as NpgsqlConnection).BeginBinaryImport($"COPY {tableName} ({fieldNames}) FROM STDIN (FORMAT BINARY)"))
            {
                foreach (DataRow row in data.Rows)
                {
                    writer.StartRow();
                    foreach (DataColumn column in data.Columns)
                    {
                        var value = row[column];
                        if (value == DBNull.Value || value == null)
                        {
                            writer.WriteNull();
                        }
                        else if (column.DataType == typeof(long))
                        {
                            value = long.Parse(value.ToString());
                            writer.Write(value, NpgsqlDbType.Bigint);
                        }
                        else if (column.DataType == typeof(int) || column.DataType == typeof(byte))
                        {
                            value = int.Parse(value.ToString());
                            writer.Write(value, NpgsqlDbType.Integer);
                        }
                        else if (column.DataType == typeof(double) || column.DataType == typeof(float))
                        {
                            value = double.Parse(value.ToString());
                            writer.Write(value, NpgsqlDbType.Double);
                        }
                        else if (column.DataType == typeof(DateTime))
                        {
                            value = DateTime.Parse(value.ToString());
                            writer.Write(value, NpgsqlDbType.Date);
                        }
                        else
                        {
                            writer.Write(value);
                        }
                    }
                }

                writer.Complete();
            }

            return new ChangeSummary { Inserted = data.Rows.Count };
        }
    }
}
