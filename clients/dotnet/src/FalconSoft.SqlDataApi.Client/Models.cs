using System.Text.Json;

namespace FalconSoft.SqlDataApi.Client;

/// <summary>A connection of the server, as the calling key sees it.</summary>
/// <param name="Name">The name used in every call.</param>
/// <param name="Type"><c>SqlServer</c>, <c>PostgreSql</c> or <c>SybaseAse</c>.</param>
/// <param name="Description">What the administrator wrote about it.</param>
/// <param name="Access">What the key may do: <c>Read</c>, <c>Write</c> or <c>Admin</c>.</param>
public sealed record ConnectionInfo(string Name, string Type, string? Description, string Access);

/// <summary>How many rows a save inserted, updated and deleted.</summary>
public sealed record SaveStatus(int Inserted, int Updated, int Deleted);

/// <summary>How two tables are joined in a query.</summary>
public enum JoinType
{
    /// <summary>INNER JOIN</summary>
    Inner,
    /// <summary>LEFT JOIN</summary>
    Left,
    /// <summary>RIGHT JOIN</summary>
    Right,
    /// <summary>FULL JOIN</summary>
    Full,
}

/// <summary>A table joined to the main table of a query.</summary>
/// <param name="Type">The kind of join.</param>
/// <param name="Table">The table or view, optionally with an alias: <c>"dbo.Orders o"</c>.</param>
/// <param name="Condition">The join condition: <c>"o.customer_id = c.id"</c>.</param>
public sealed record SqlJoin(JoinType Type, string Table, string Condition);

/// <summary>What to read from a table or view. Everything is optional.</summary>
public sealed class SqlQuery
{
    /// <summary>
    /// Fields, comma-separated; expressions and aggregates are allowed. Prefix a field with <c>groupBy|</c>
    /// to group by it: <c>"groupBy|country, count(*) as n"</c>.
    /// </summary>
    public string? Select { get; set; }

    /// <summary>A filter expression with <c>@name</c> parameters: <c>"country = @c and amount > @min"</c>.</summary>
    public string? Filter { get; set; }

    /// <summary>Values of the filter's parameters: a dictionary, or an object whose properties are the parameters.</summary>
    public object? Parameters { get; set; }

    /// <summary><c>"name"</c>, <c>"amount desc, name"</c>.</summary>
    public string? OrderBy { get; set; }

    /// <summary>The most rows to return.</summary>
    public int? Top { get; set; }

    /// <summary>Rows to skip; needs <see cref="OrderBy"/>.</summary>
    public int? Skip { get; set; }

    /// <summary>Joined tables.</summary>
    public IList<SqlJoin> Joins { get; } = new List<SqlJoin>();
}

/// <summary>How <see cref="SqlDataApiConnection.SaveAsync{T}"/> writes rows.</summary>
public enum SaveMethod
{
    /// <summary>Inserts new rows and updates existing ones by key.</summary>
    Merge,
    /// <summary>Inserts.</summary>
    Append,
    /// <summary>Inserts with the database's bulk loader.</summary>
    BulkInsert,
}

/// <summary>Options of a save.</summary>
public sealed class SaveOptions
{
    /// <summary>Merge, Append or BulkInsert.</summary>
    public SaveMethod Method { get; set; } = SaveMethod.Merge;

    /// <summary>The key fields, for a table that has no primary key. Merge only.</summary>
    public IReadOnlyList<string>? PrimaryKeys { get; set; }

    /// <summary>Rows to delete by key (only key fields are needed). Merge only.</summary>
    public IEnumerable<object>? ItemsToDelete { get; set; }

    /// <summary>Rows per request.</summary>
    public int BatchSize { get; set; } = 10000;

    /// <summary>Called after every request with the rows sent so far and that request's status.</summary>
    public Action<int, SaveStatus>? OnBatch { get; set; }
}

/// <summary>A result set: column names, column types and rows of values.</summary>
public sealed class SqlTable
{
    internal JsonSerializerOptions? SerializerOptions { get; set; }

    /// <summary>Column names.</summary>
    public IReadOnlyList<string> FieldNames { get; set; } = [];

    /// <summary>Column types: String, LargeString, WholeNumber, BigIntNumber, FloatNumber, DateTime, Date, Boolean.</summary>
    public IReadOnlyList<string>? FieldDataTypes { get; set; }

    /// <summary>Rows; every row has one value per column.</summary>
    public IReadOnlyList<JsonElement[]> Rows { get; set; } = [];

    /// <summary>
    /// The rows as objects. Columns are matched to properties by name, ignoring case; use
    /// <c>[JsonPropertyName]</c> or the client's serializer options for other mappings.
    /// </summary>
    public List<T> ToList<T>() => RowMapper.ToList<T>(this, SerializerOptions ?? Json.Default);

    /// <summary>The rows as dictionaries of plain values (string, long, decimal, bool, DateTime, null).</summary>
    public List<Dictionary<string, object?>> ToRows() => RowMapper.ToRows(this);
}

/// <summary>A column of a result set.</summary>
public sealed record SqlResultField(string FieldName, string DataType);

/// <summary>One result set of a statement or procedure.</summary>
public class SqlResultSet
{
    /// <summary>The rows.</summary>
    public SqlTable? Table { get; set; }

    /// <summary>Column metadata.</summary>
    public IReadOnlyList<SqlResultField>? Fields { get; set; }
}

/// <summary>The server's answer to an execute call: the first result set, and the rest.</summary>
public sealed class SqlQueryResponse : SqlResultSet
{
    /// <summary>Result sets after the first one.</summary>
    public IReadOnlyList<SqlResultSet>? AdditionalResultSets { get; set; }

    /// <summary>For example "3 records affected."</summary>
    public string? Message { get; set; }

    /// <summary>Values of the procedure's output parameters.</summary>
    public Dictionary<string, JsonElement>? OutputParameters { get; set; }
}

/// <summary>Everything a statement or stored procedure returned.</summary>
public sealed class ExecuteResult
{
    /// <summary>The result sets that have columns, in the order the database returned them.</summary>
    public IReadOnlyList<SqlTable> ResultSets { get; init; } = [];

    /// <summary>For example "3 records affected."</summary>
    public string? Message { get; init; }

    /// <summary>Values of the procedure's output parameters.</summary>
    public IReadOnlyDictionary<string, JsonElement> OutputParameters { get; init; } = new Dictionary<string, JsonElement>();
}

/// <summary>A message the database returned while running a batch.</summary>
public sealed class ScriptMessage
{
    /// <summary><c>info</c>, <c>warning</c>, <c>rowsAffected</c> or <c>error</c>.</summary>
    public string Kind { get; set; } = "";

    /// <summary>The text.</summary>
    public string? Text { get; set; }

    /// <summary>The line of the script it refers to.</summary>
    public int? Line { get; set; }

    /// <summary>The database's error number.</summary>
    public int? Number { get; set; }

    /// <summary>The SQLSTATE code.</summary>
    public string? SqlState { get; set; }

    /// <summary>The database's severity.</summary>
    public int? Severity { get; set; }

    /// <summary>Rows affected, for <c>rowsAffected</c> messages.</summary>
    public long? RowCount { get; set; }
}

/// <summary>Outcome of one batch of a script.</summary>
public sealed class ScriptBatch
{
    /// <summary>Position of the batch in the script, from 0.</summary>
    public int Index { get; set; }

    /// <summary>Which repetition this is, for <c>GO n</c>.</summary>
    public int Iteration { get; set; }

    /// <summary>First line of the batch.</summary>
    public int StartLine { get; set; }

    /// <summary>Last line of the batch.</summary>
    public int EndLine { get; set; }

    /// <summary><c>succeeded</c>, <c>failed</c>, <c>cancelled</c> or <c>skipped</c>.</summary>
    public string Status { get; set; } = "";

    /// <summary>How long it ran.</summary>
    public long ElapsedMs { get; set; }

    /// <summary>What it selected.</summary>
    public IReadOnlyList<SqlResultSet> ResultSets { get; set; } = [];

    /// <summary>What the database said.</summary>
    public IReadOnlyList<ScriptMessage> Messages { get; set; } = [];
}

/// <summary>Outcome of a whole script. A failing batch does not throw: look at <see cref="Failed"/>.</summary>
public sealed class ScriptResult
{
    /// <summary>Every batch, in order.</summary>
    public IReadOnlyList<ScriptBatch> Batches { get; set; } = [];

    /// <summary>Messages that belong to no batch.</summary>
    public IReadOnlyList<ScriptMessage> Messages { get; set; } = [];

    /// <summary>Batches in the script.</summary>
    public int BatchCount { get; set; }

    /// <summary>Batches that succeeded.</summary>
    public int Succeeded { get; set; }

    /// <summary>Batches that failed.</summary>
    public int Failed { get; set; }

    /// <summary>Whether the script was cancelled.</summary>
    public bool Cancelled { get; set; }

    /// <summary>How long it ran.</summary>
    public long ElapsedMs { get; set; }
}

/// <summary>A table, view, procedure or function of a connection.</summary>
public class DbObjectLink
{
    /// <summary>The schema.</summary>
    public string? SchemaName { get; set; }

    /// <summary>The name.</summary>
    public string ObjectName { get; set; } = "";

    /// <summary><c>Table</c>, <c>View</c>, <c>Procedure</c> or <c>Function</c>.</summary>
    public string? ObjectType { get; set; }
}

/// <summary>A column of a table or view.</summary>
public sealed class DbFieldInfo
{
    /// <summary>The column name.</summary>
    public string FieldName { get; set; } = "";

    /// <summary>The database's type name.</summary>
    public string? DataType { get; set; }

    /// <summary>Length or precision.</summary>
    public int? Size { get; set; }

    /// <summary>Scale of a decimal.</summary>
    public int? Scale { get; set; }

    /// <summary>Whether NULL is allowed.</summary>
    public bool IsNullable { get; set; }

    /// <summary>Whether the database generates the value.</summary>
    public bool IsIdentity { get; set; }

    /// <summary>Position in the table.</summary>
    public int OrdinalPosition { get; set; }
}

/// <summary>A column of a key or an index.</summary>
public sealed class DbKeyInfo
{
    /// <summary>The constraint or index name.</summary>
    public string? Name { get; set; }

    /// <summary>The column.</summary>
    public string FieldName { get; set; } = "";

    /// <summary>For example CLUSTERED.</summary>
    public string? IndexType { get; set; }

    /// <summary>ASC or DESC.</summary>
    public string? SortOrder { get; set; }

    /// <summary>For a foreign key: the table it points to.</summary>
    public string? PrimaryTableName { get; set; }

    /// <summary>For a foreign key: the column it points to.</summary>
    public string? PrimaryFieldName { get; set; }
}

/// <summary>A parameter of a procedure or function.</summary>
public sealed class DbParameterInfo
{
    /// <summary>The parameter name.</summary>
    public string ParameterName { get; set; } = "";

    /// <summary>The database's type name.</summary>
    public string? DataType { get; set; }

    /// <summary>Length or precision.</summary>
    public int? Size { get; set; }

    /// <summary><c>Input</c>, <c>Output</c>, <c>InputOutput</c> or <c>ReturnValue</c>.</summary>
    public string? ParameterDirection { get; set; }

    /// <summary>Whether NULL is allowed.</summary>
    public bool IsNullable { get; set; }
}

/// <summary>A database object with the parts that were asked for; the others are null.</summary>
public sealed class DbObjectInfo : DbObjectLink
{
    /// <summary>Columns.</summary>
    public IReadOnlyList<DbFieldInfo>? Fields { get; set; }

    /// <summary>Primary key columns.</summary>
    public IReadOnlyList<DbKeyInfo>? PrimaryKeys { get; set; }

    /// <summary>Foreign key columns.</summary>
    public IReadOnlyList<DbKeyInfo>? ForeignKeys { get; set; }

    /// <summary>Index columns.</summary>
    public IReadOnlyList<DbKeyInfo>? Indexes { get; set; }

    /// <summary>Parameters of a procedure or function.</summary>
    public IReadOnlyList<DbParameterInfo>? Parameters { get; set; }

    /// <summary>The definition of a view, procedure or function.</summary>
    public string? SqlText { get; set; }
}
