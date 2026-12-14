using FalconSoft.SqlData.Models;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Data;
using Microsoft.Data.SqlClient;
using FalconSoft.SqlData.Common;
using System.Text.Json;
using System.Security;
using FalconSoft.SqlData.SqlCommands;
using FalconSoft.SqlData.ForSqlServer.SqlCommands;

namespace FalconSoft.SqlData.ForSqlServer
{
    public class SqlServerDataProvider : SqlDataProvider
    {

        public SqlServerDataProvider(string connectionString) : base(connectionString) { }

        protected override DbParameter CreateDbParameter(string paramName, object value, ParameterDirection direction = ParameterDirection.Input)
        {
            var param = new SqlParameter('@' + paramName.TrimStart('@'), value);
            param.Direction = direction;
            return param;
        }

        protected override DbConnection CreateConnection()
        {
            return new SqlConnection(_connectionString);
        }

        /// <summary>
        /// A <c>bit</c> column travels as a boolean. As a string ("1" / "0", the default for unlisted types) it only
        /// works through a temp table, where SQL Server converts it; a bulk insert writes straight into the table
        /// and SqlBulkCopy refuses the string.
        /// </summary>
        protected override Type DbTypeToClrType(string dataType)
        {
            return string.Equals(dataType, "bit", StringComparison.OrdinalIgnoreCase)
                ? typeof(bool)
                : base.DbTypeToClrType(dataType);
        }


        protected override QueryCommandBuilder CreateQueryCommandBuilder()
        {
            return new SqlServerQueryCommandBuilder();
        }

        protected override ISqlMetadataProvider CreateMetadataProvider()
        {
            return new SqlServerMetadataProvider(_connectionString);
        }

        protected override IBulkInsertCommand CreateBulkInsertCommand()
        {
           return new SqlServerBulkInsertCommand();
        }

        protected override MergeDataCommand CreateMergeDataCommand()
        {
            return new SqlServerMergeDataCommand();
        }

        protected override AppendDataCommand CreateAppendDataCommand()
        {
            return new SqlServerAppendDataCommand();
        }

        protected override DeleteRowsInTableCommand CreateDeleteRowsInTableCommand()
        {
            return new SqlServerDeleteRowsInTableCommand();
        }

        // ---- ExecuteScript hooks -------------------------------------------------------------------------

        /// <summary>PRINT (number 0) and RAISERROR with severity 10 or lower arrive as info messages.</summary>
        protected override IDisposable AttachMessageListener(DbConnection connection, Action<SqlMessage> onMessage)
        {
            if (!(connection is SqlConnection sqlConnection))
            {
                return null;
            }

            SqlInfoMessageEventHandler handler = (_, e) =>
            {
                try
                {
                    foreach (SqlError error in e.Errors)
                    {
                        onMessage(ToMessage(error, SqlMessageKind.Info));
                    }
                }
                catch
                {
                    // A listener failure must never break the stream parser.
                }
            };

            sqlConnection.InfoMessage += handler;
            return new ActionDisposable(() => sqlConnection.InfoMessage -= handler);
        }

        /// <summary>Fires once per statement with a DONE row count, i.e. the "(N rows affected)" lines of SSMS (nothing under SET NOCOUNT ON).</summary>
        protected override IDisposable AttachStatementCompleted(DbCommand command, Action<long> onRowsAffected)
        {
            if (!(command is SqlCommand sqlCommand))
            {
                return null;
            }

            StatementCompletedEventHandler handler = (_, e) =>
            {
                try
                {
                    onRowsAffected(e.RecordCount);
                }
                catch
                {
                    // see AttachMessageListener
                }
            };

            sqlCommand.StatementCompleted += handler;
            return new ActionDisposable(() => sqlCommand.StatementCompleted -= handler);
        }

        /// <summary>Every error of the batch, not only the first one SqlException.Message shows.</summary>
        protected override IEnumerable<SqlMessage> MapErrorMessages(Exception exception, string batchSql)
        {
            if (exception is SqlException sqlException && sqlException.Errors.Count > 0)
            {
                return sqlException.Errors.Cast<SqlError>().Select(e => ToMessage(e, SqlMessageKind.Error)).ToList();
            }

            return base.MapErrorMessages(exception, batchSql);
        }

        protected override async Task<int> GetOpenTransactionCount(DbConnection connection, CancellationToken token)
        {
            using (var command = connection.CreateCommand())
            {
                command.CommandText = "SELECT @@TRANCOUNT";
                var value = await command.ExecuteScalarAsync(token);
                return value is null || value is DBNull ? 0 : Convert.ToInt32(value);
            }
        }

        private static SqlMessage ToMessage(SqlError error, string kind) => new SqlMessage
        {
            Kind = kind,
            Text = error.Message,
            Number = error.Number,
            Severity = error.Class,
            State = error.State,
            Line = error.LineNumber,
            Procedure = string.IsNullOrEmpty(error.Procedure) ? null : error.Procedure
        };
    }

}
