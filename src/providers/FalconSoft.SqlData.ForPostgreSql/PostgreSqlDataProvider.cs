using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Linq;
using System.Security;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using FalconSoft.SqlData;
using FalconSoft.SqlData.Common;
using FalconSoft.SqlData.ForPostgreSql.SqlCommands;
using FalconSoft.SqlData.Models;
using FalconSoft.SqlData.Security;
using FalconSoft.SqlData.SqlCommands;
using Npgsql;

namespace FalconSoft.SqlData.ForPostgreSql
{
    public class PostgreSqlDataProvider : SqlDataProvider
    {

        private readonly Dictionary<string, Type> _dbTypeToClrMap = new Dictionary<string, Type>
            {
                { "float4", typeof(float) },
                { "float8", typeof(double) },
                // as an int: a byte, the type used before, holds 0..255 only
                { "int2", typeof(int) },
                { "int4", typeof(int) },
                { "int8", typeof(long) },
                { "date", typeof(DateTime) },
                { "timestamp", typeof(DateTime) },
                { "varchar", typeof(string) },
                { "char", typeof(string) },
                { "bpchar", typeof(string) },
                { "numeric", typeof(decimal) },
                { "bool", typeof(bool) }
        };

        static PostgreSqlDataProvider()
        {
            // Npgsql 6+ maps DateTime to timestamp/timestamptz by DateTimeKind and throws for Kind=Local.
            // The provider was written against the Npgsql 5 rules (Kind is ignored, timestamps round-trip
            // as-is), so keep those until the date handling is reworked explicitly.
            AppContext.SetSwitch("Npgsql.EnableLegacyTimestampBehavior", true);
        }

        public PostgreSqlDataProvider(string connectionString) : base(connectionString)
        {
        }

        protected override Type DbTypeToClrType(string dataType)
        {
            if (_dbTypeToClrMap.ContainsKey(dataType))
            {
                return _dbTypeToClrMap[dataType];
            }

            return base.DbTypeToClrType(dataType);
        }

        protected override string SelectScopeIdentity(string identityColumnName)
            => $"RETURNING {(!string.IsNullOrWhiteSpace(identityColumnName)? identityColumnName : "null")}";
        public override bool UseSquareBrackets => false;

        public override SqlDialect Dialect => SqlDialect.PostgreSql;

        protected override ISqlMetadataProvider CreateMetadataProvider()
        {
            return new PostgreSqlMetadataProvider(_connectionString);
        }


        protected override DbConnection CreateConnection()
        {
            return new NpgsqlConnection(this._connectionString);

        }

        protected override DbParameter CreateDbParameter(string name, object value, ParameterDirection direction = ParameterDirection.Input)
        {
            var param = new NpgsqlParameter(name, (object)value);
            param.Direction = direction;
            return param;
        }

        protected override QueryCommandBuilder CreateQueryCommandBuilder()
        {
            return new PostgreSqlQueryCommandBuilder();
        }

        protected override IBulkInsertCommand CreateBulkInsertCommand()
        {
            return new PostgreSqlBulkInsertCommand();
        }

        protected override MergeDataCommand CreateMergeDataCommand()
        {
            return new PostgreSqlMergeDataCommand();
        }

        protected override AppendDataCommand CreateAppendDataCommand()
        {
            return new PostgreSqlAppendDataCommand();
        }

        protected override DeleteRowsInTableCommand CreateDeleteRowsInTableCommand()
        {
            return new PostgreSqlDeleteRowsInTableCommand();
        }

        // ---- ExecuteScript hooks -------------------------------------------------------------------------

        /// <summary>RAISE NOTICE / WARNING / INFO output.</summary>
        protected override IDisposable AttachMessageListener(DbConnection connection, Action<SqlMessage> onMessage)
        {
            if (!(connection is NpgsqlConnection npgsqlConnection))
            {
                return null;
            }

            NoticeEventHandler handler = (_, e) =>
            {
                try
                {
                    var notice = e.Notice;
                    var kind = string.Equals(notice.InvariantSeverity, "WARNING", StringComparison.OrdinalIgnoreCase)
                        ? SqlMessageKind.Warning
                        : SqlMessageKind.Info;

                    onMessage(new SqlMessage
                    {
                        Kind = kind,
                        Text = FormatText(notice.Severity, notice.MessageText, notice.Detail, notice.Hint, null),
                        SqlState = notice.SqlState
                    });
                }
                catch
                {
                    // A listener failure must never break the stream parser.
                }
            };

            npgsqlConnection.Notice += handler;
            return new ActionDisposable(() => npgsqlConnection.Notice -= handler);
        }

        protected override IEnumerable<SqlMessage> MapErrorMessages(Exception exception, string batchSql)
        {
            if (exception is PostgresException pg)
            {
                return new[]
                {
                    new SqlMessage
                    {
                        Kind = SqlMessageKind.Error,
                        Text = FormatText(pg.Severity, pg.MessageText, pg.Detail, pg.Hint, pg.Where),
                        SqlState = pg.SqlState,
                        // Position is a 1-based character offset in the batch text.
                        Line = LineFromOffset(batchSql, pg.Position)
                    }
                };
            }

            return base.MapErrorMessages(exception, batchSql);
        }

        private static string FormatText(string severity, string message, string detail, string hint, string where)
        {
            var text = new StringBuilder();
            if (!string.IsNullOrEmpty(severity))
            {
                text.Append(severity).Append(": ");
            }

            text.Append(message);

            if (!string.IsNullOrEmpty(detail))
            {
                text.Append("\nDETAIL: ").Append(detail);
            }

            if (!string.IsNullOrEmpty(hint))
            {
                text.Append("\nHINT: ").Append(hint);
            }

            if (!string.IsNullOrEmpty(where))
            {
                text.Append("\nWHERE: ").Append(where);
            }

            return text.ToString();
        }
    }
}
