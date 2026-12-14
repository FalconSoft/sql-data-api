using System.Text.Json.Serialization;

namespace FalconSoft.SqlDataApi.Security;

/// <summary>
/// What a caller may do on one connection. Each level includes the ones below it.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<AccessLevel>))]
public enum AccessLevel
{
    /// <summary>The connection does not exist for the caller.</summary>
    None = 0,

    /// <summary>
    /// Query tables and views and read the schema. The SQL of a request is not trusted: names are checked against
    /// the schema and expressions against a safe grammar (no subqueries, statements or unlisted functions).
    /// </summary>
    Read = 1,

    /// <summary>Also insert, update, merge and delete rows, and call stored procedures. Still no free SQL.</summary>
    Write = 2,

    /// <summary>Also run any SQL and scripts, and create, alter and drop database objects.</summary>
    Admin = 3,
}
