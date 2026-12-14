using FalconSoft.SqlData.Models;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Data;
using FalconSoft.SqlData.Common;
using System.Text.Json;
using System.Security;
using AdoNetCore.AseClient;
using System.Globalization;
using FalconSoft.SqlData.SqlCommands;
using FalconSoft.SqlData.ForSybaseAse.SqlCommands;
using FalconSoft.SqlData.Security;

namespace FalconSoft.SqlData.ForSybaseAse
{
    public class SybaseAseDataProvider : SqlDataProvider
    {
        public SybaseAseDataProvider(string connectionString) : base(connectionString) { }

        protected override string SelectScopeIdentity(string identityColumnName) => "SELECT @@identity";

        public override SqlDialect Dialect => SqlDialect.SybaseAse;

        protected override ISqlMetadataProvider CreateMetadataProvider()
        {
            return new SybaseAseMetadataProvider(_connectionString);
        }

        protected override DbParameter CreateDbParameter(string paramName, object value, ParameterDirection direction = ParameterDirection.Input)
        {
            var param = new AseParameter('@' + paramName.TrimStart('@'), value);
            param.Direction = direction;
            return param;
        }

        protected override DbConnection CreateConnection()
        {
            return new AseConnection(_connectionString);
        }

        protected override QueryCommandBuilder CreateQueryCommandBuilder()
        {
            return new SybaseAseQueryCommandBuilder();
        }

        protected override IBulkInsertCommand CreateBulkInsertCommand()
        {
            return new SybaseAseBulkInsertCommand();
        }

        protected override MergeDataCommand CreateMergeDataCommand()
        {
            return new SybaseAseMergeDataCommand();
        }

        protected override AppendDataCommand CreateAppendDataCommand()
        {
            return new SybaseAseAppendDataCommand();
        }

        protected override DeleteRowsInTableCommand CreateDeleteRowsInTableCommand()
        {
            return new SybaseAseDeleteRowsInTableCommand();
        }

        // ---- ExecuteScript hooks -------------------------------------------------------------------------

        /// <summary>PRINT and low-severity RAISERROR output.</summary>
        protected override IDisposable? AttachMessageListener(DbConnection connection, Action<SqlMessage> onMessage)
        {
            if (connection is not AseConnection aseConnection)
            {
                return null;
            }

            AseInfoMessageEventHandler handler = (_, e) =>
            {
                try
                {
                    foreach (AseError error in e.Errors)
                    {
                        onMessage(ToMessage(error, error.IsWarning ? SqlMessageKind.Warning : SqlMessageKind.Info));
                    }
                }
                catch
                {
                    // A listener failure must never break the stream parser.
                }
            };

            aseConnection.InfoMessage += handler;
            return new ActionDisposable(() => aseConnection.InfoMessage -= handler);
        }

        protected override IEnumerable<SqlMessage> MapErrorMessages(Exception exception, string batchSql)
        {
            if (exception is AseException aseException && aseException.Errors.Count > 0)
            {
                return aseException.Errors.Cast<AseError>().Select(e => ToMessage(e, SqlMessageKind.Error)).ToList();
            }

            return base.MapErrorMessages(exception, batchSql);
        }

        protected override async Task<int> GetOpenTransactionCount(DbConnection connection, CancellationToken token)
        {
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT @@trancount";
            var value = await command.ExecuteScalarAsync(token);
            return value is null || value is DBNull ? 0 : Convert.ToInt32(value, CultureInfo.InvariantCulture);
        }

        private static SqlMessage ToMessage(AseError error, string kind) => new SqlMessage
        {
            Kind = kind,
            Text = error.Message,
            Number = error.MessageNumber,
            Severity = error.Severity,
            State = error.State,
            Line = error.LineNum,
            SqlState = string.IsNullOrEmpty(error.SqlState) ? null : error.SqlState,
            Procedure = string.IsNullOrEmpty(error.ProcName) ? null : error.ProcName
        };
    }

}
