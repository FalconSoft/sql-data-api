using FalconSoft.SqlData.Common;

namespace FalconSoft.SqlData.Security
{
    /// <summary>How far a data provider trusts the SQL fragments of a request (fields, filters, joins, names).</summary>
    public enum SqlAccessMode
    {
        /// <summary>
        /// The caller may run any SQL on the connection anyway (Admin access):
        /// expressions are passed to the database as written.
        /// </summary>
        Trusted,

        /// <summary>
        /// The caller only reads or writes data: every table is looked up in the metadata, every expression is
        /// parsed against the safe grammar (<see cref="SafeSqlCompiler"/>) and written out again, and free SQL is refused.
        /// </summary>
        Restricted
    }

    /// <summary>An expression, name or list the safe grammar does not accept.</summary>
    public class SqlExpressionException : UiFriendlyException
    {
        public SqlExpressionException(string message) : base(message) { }
    }

    /// <summary>The request needs more than the caller's access level allows. Hosts answer it with 403.</summary>
    public class SqlAccessDeniedException : UiFriendlyException
    {
        public SqlAccessDeniedException(string message) : base(message) { }
    }
}
