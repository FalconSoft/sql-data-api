using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace FalconSoft.SqlData.Models
{
    /// <summary>Body of <c>POST sql-data-api/{connection}/execute-script</c>: a script that may contain <c>GO</c> separators.</summary>
    public class ExecuteScriptDto
    {
        public string Sql { get; set; }

        /// <summary>
        /// Optional values for <c>@parameters</c> the script references, keyed by name (with or without the
        /// <c>@</c>). Each batch binds only the parameters its text mentions; batches without any run unchanged.
        /// </summary>
        public Dictionary<string, object> Params { get; set; }
    }

    /// <summary>Values of <see cref="SqlMessage.Kind"/> (lower-camel on the wire, hence strings rather than an enum).</summary>
    public static class SqlMessageKind
    {
        public const string Info = "info";
        public const string Warning = "warning";
        public const string RowsAffected = "rowsAffected";
        public const string Error = "error";
    }

    /// <summary>Values of <see cref="BatchExecuteResult.Status"/>.</summary>
    public static class BatchStatus
    {
        public const string Succeeded = "succeeded";
        public const string Failed = "failed";
        public const string Cancelled = "cancelled";
        public const string Skipped = "skipped";
    }

    /// <summary>One message the database returned while running a batch: PRINT / RAISERROR / NOTICE output, a row count or an error.</summary>
    public class SqlMessage
    {
        public string Kind { get; set; }

        public string Text { get; set; }

        /// <summary>
        /// 1-based line in the submitted script. Providers report the line relative to the batch they are
        /// running; the script runner converts it to the absolute line before the message is returned.
        /// </summary>
        public int? Line { get; set; }

        /// <summary>Server message number (SQL Server / Sybase).</summary>
        public int? Number { get; set; }

        /// <summary>SQLSTATE code (PostgreSQL / Sybase).</summary>
        public string? SqlState { get; set; }

        public int? Severity { get; set; }

        public int? State { get; set; }

        public string? Procedure { get; set; }

        /// <summary>Set for <see cref="SqlMessageKind.RowsAffected"/> messages.</summary>
        public long? RowCount { get; set; }
    }

    /// <summary>Outcome of one batch (one iteration of it when <c>GO n</c> was used).</summary>
    public class BatchExecuteResult
    {
        /// <summary>0-based ordinal of the batch in the script.</summary>
        public int Index { get; set; }

        /// <summary>1-based iteration when the batch runs several times (<c>GO n</c>).</summary>
        public int Iteration { get; set; }

        public int RepeatCount { get; set; }

        public int StartLine { get; set; }

        public int EndLine { get; set; }

        /// <summary>One of <see cref="BatchStatus"/>.</summary>
        public string Status { get; set; }

        public long ElapsedMs { get; set; }

        public IList<QueryResultSet> ResultSets { get; set; } = new List<QueryResultSet>();

        public IList<SqlMessage> Messages { get; set; } = new List<SqlMessage>();
    }

    /// <summary>Outcome of a whole script: every batch in order plus script-level messages.</summary>
    public class ScriptExecuteResult
    {
        [JsonConverter(typeof(JsonStringEnumConverter))]
        public QueryResult.ResultTypes ResultType { get; set; }

        public IList<BatchExecuteResult> Batches { get; set; } = new List<BatchExecuteResult>();

        /// <summary>Messages that do not belong to a batch (open transaction rolled back, connection lost).</summary>
        public IList<SqlMessage> Messages { get; set; } = new List<SqlMessage>();

        public int BatchCount { get; set; }

        public int Succeeded { get; set; }

        public int Failed { get; set; }

        public bool Cancelled { get; set; }

        public long ElapsedMs { get; set; }
    }
}
