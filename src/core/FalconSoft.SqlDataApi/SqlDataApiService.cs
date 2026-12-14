using System.Data;
using FalconSoft.SqlData;
using FalconSoft.SqlData.Models;
using FalconSoft.SqlData.Security;
using FalconSoft.SqlDataApi.Connections;
using FalconSoft.SqlDataApi.Security;
using Microsoft.Extensions.Logging;

namespace FalconSoft.SqlDataApi;

/// <summary>
/// Every operation of SQL Data API, for any transport. Each method takes the <see cref="Caller"/> and checks
/// their <see cref="AccessLevel"/> on the connection before it touches the database, so the HTTP server and the
/// future MCP server apply exactly the same rules:
/// <list type="bullet">
/// <item><see cref="AccessLevel.Read"/>: query tables and views, read the schema.</item>
/// <item><see cref="AccessLevel.Write"/>: also change rows and call stored procedures.</item>
/// <item><see cref="AccessLevel.Admin"/>: also run free SQL and scripts and change the schema.</item>
/// </list>
/// Below Admin the engine runs in <see cref="SqlAccessMode.Restricted"/>: no text of the request reaches the
/// database as written.
/// </summary>
public sealed class SqlDataApiService
{
    private static readonly TableLoadingOptions[] FieldsAndKeys = [TableLoadingOptions.Fields, TableLoadingOptions.PrimaryKeys];
    private static readonly char[] ForbiddenFieldNameCharacters =
        [' ', '.', ',', '+', '/', '\\', '?', '@', '#', '!', '%', '*', '"', '\'', '(', ')', '[', ']', '{', '}', '-'];

    private readonly ConnectionStore _connections;
    private readonly ILogger<SqlDataApiService> _logger;

    public SqlDataApiService(ConnectionStore connections, ILogger<SqlDataApiService> logger)
    {
        _connections = connections;
        _logger = logger;
    }

    // ---- connections ------------------------------------------------------------------------------

    /// <summary>
    /// The connections the caller can use, with their level on each. A caller who manages connections sees all
    /// of them (level <see cref="AccessLevel.None"/> where they have no data access).
    /// </summary>
    public IReadOnlyList<ConnectionSummary> ListConnections(Caller caller)
    {
        var list = _connections.GetAll()
            .Select(c => new ConnectionSummary(c.Name, c.Type, c.Description, caller.GetAccess(c)))
            .Where(c => caller.CanManageConnections || c.Access > AccessLevel.None)
            .ToList();

        if (list.Count == 0 && caller.IsAnonymous)
        {
            throw SqlDataApiException.Unauthorized("An API key is required.");
        }

        return list;
    }

    public ConnectionDetails GetConnection(Caller caller, string connectionName)
    {
        RequireManager(caller);
        var connection = _connections.Find(connectionName)
            ?? throw SqlDataApiException.NotFound($"Unknown connection '{connectionName}'.");
        return ConnectionDetails.From(connection);
    }

    public ConnectionDetails SaveConnection(Caller caller, string connectionName, ConnectionInput input)
    {
        RequireManager(caller);
        ArgumentNullException.ThrowIfNull(input);
        var saved = _connections.Save(connectionName, input);
        _logger.LogInformation("{Caller} saved connection {Connection} ({Type})", caller.Name, saved.Name, saved.Type);
        return ConnectionDetails.From(saved);
    }

    public void DeleteConnection(Caller caller, string connectionName)
    {
        RequireManager(caller);
        if (!_connections.Delete(connectionName))
        {
            throw SqlDataApiException.NotFound($"Unknown connection '{connectionName}'.");
        }

        _logger.LogInformation("{Caller} deleted connection {Connection}", caller.Name, connectionName);
    }

    /// <summary>
    /// Opens the connection and asks the database for its time. With <paramref name="unsaved"/> it tests those
    /// settings instead of the saved ones (a null password or connection string means the saved one), which only
    /// a caller who manages connections may do. Only such a caller is told why a connection failed.
    /// </summary>
    public async Task<ConnectionTestResult> TestConnection(Caller caller, string connectionName, ConnectionInput? unsaved,
        CancellationToken cancellationToken)
    {
        ConnectionDefinition connection;
        if (unsaved is not null)
        {
            RequireManager(caller);
            var saved = _connections.Find(connectionName);
            connection = new ConnectionDefinition
            {
                Name = connectionName,
                Type = unsaved.Type,
                ConnectionString = unsaved.ConnectionString ?? saved?.ConnectionString,
                Server = unsaved.Server,
                Database = unsaved.Database,
                User = unsaved.User,
                Password = unsaved.Password ?? saved?.Password,
                Options = unsaved.Options,
            };
        }
        else if (caller.CanManageConnections)
        {
            connection = _connections.Find(connectionName)
                ?? throw SqlDataApiException.NotFound($"Unknown connection '{connectionName}'.");
        }
        else
        {
            connection = Authorize(caller, connectionName, AccessLevel.Read, out _);
        }

        try
        {
            var rows = await ProviderFactory.CreateDataProvider(connection, SqlAccessMode.Trusted)
                .ExecuteReaderAsync(ProviderFactory.ServerTimeSql(connection.Type), r => r.GetDateTime(0), cancellationToken: cancellationToken);
            return new ConnectionTestResult(true, rows.FirstOrDefault(), null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Connection test of {Connection} failed", connectionName);
            var error = caller.CanManageConnections ? ex.Message : ErrorMapper.Describe(ex).Message;
            return new ConnectionTestResult(false, null, error);
        }
    }

    // ---- metadata ---------------------------------------------------------------------------------

    public Task<IList<DbObjectLink>> GetDbObjects(Caller caller, string connectionName) =>
        Metadata(caller, connectionName, AccessLevel.Read).GetDbObjectLinks();

    public Task<DbObjectInfo?> GetDbObject(Caller caller, string connectionName, string dbObjectName, IList<TableLoadingOptions> loadingOptions)
    {
        if (loadingOptions is null || loadingOptions.Count == 0)
        {
            throw SqlDataApiException.BadRequest("Say what to load: fields, primaryKeys, foreignKeys, indexes, parameters, sqlText.");
        }

        return Metadata(caller, connectionName, AccessLevel.Read).GetDbObject(dbObjectName, loadingOptions);
    }

    public Task<IList<TableRelationshipInfo>> GetTableRelationships(Caller caller, string connectionName, string tableName) =>
        Metadata(caller, connectionName, AccessLevel.Read).GetTableRelationships(tableName);

    public Task<IList<TableIndexDefinition>> GetTableIndexes(Caller caller, string connectionName, string tableName) =>
        Metadata(caller, connectionName, AccessLevel.Read).GetTableIndexes(tableName);

    /// <summary>Creates or alters a table, view or stored procedure.</summary>
    public async Task SaveDbObject(Caller caller, string connectionName, string dbObjectName, DbObjectInfo dbObject)
    {
        ArgumentNullException.ThrowIfNull(dbObject);
        ValidateDbObject(dbObject);
        var metadata = Metadata(caller, connectionName, AccessLevel.Admin);
        await metadata.SaveDbObject(dbObjectName, dbObject);
        Audit(caller, connectionName, "save-object", dbObjectName);
    }

    public async Task DeleteDbObject(Caller caller, string connectionName, string dbObjectName)
    {
        var metadata = Metadata(caller, connectionName, AccessLevel.Admin);
        await metadata.DeleteDbObject(dbObjectName);
        Audit(caller, connectionName, "delete-object", dbObjectName);
    }

    /// <summary>Drops then creates foreign keys in one transaction.</summary>
    public async Task SaveTableRelationships(Caller caller, string connectionName, string tableName, TableRelationshipsChanges changes)
    {
        ArgumentNullException.ThrowIfNull(changes);
        var metadata = Metadata(caller, connectionName, AccessLevel.Admin);
        if (IsEmpty(changes.Drop) && IsEmpty(changes.Create))
        {
            return;
        }

        await metadata.SaveTableRelationships(tableName, changes);
        Audit(caller, connectionName, "save-relationships", tableName);
    }

    /// <summary>Drops then creates indexes and unique keys in one transaction.</summary>
    public async Task SaveTableIndexes(Caller caller, string connectionName, string tableName, TableIndexesChanges changes)
    {
        ArgumentNullException.ThrowIfNull(changes);
        var metadata = Metadata(caller, connectionName, AccessLevel.Admin);
        if (IsEmpty(changes.Drop) && IsEmpty(changes.Create))
        {
            return;
        }

        await metadata.SaveTableIndexes(tableName, changes);
        Audit(caller, connectionName, "save-indexes", tableName);
    }

    /// <summary><c>fields,primaryKeys,sqlText</c> -> the engine's loading options. Unknown names are an error.</summary>
    public static IList<TableLoadingOptions> ParseLoadingOptions(string? text)
    {
        var result = new List<TableLoadingOptions>();
        foreach (var token in (text ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            TableLoadingOptions option = token.ToLowerInvariant() switch
            {
                "fields" => TableLoadingOptions.Fields,
                "primarykeys" => TableLoadingOptions.PrimaryKeys,
                "foreignkeys" => TableLoadingOptions.ForeignKeys,
                "indexes" => TableLoadingOptions.Indexes,
                "constraints" => TableLoadingOptions.Constraints,
                "sqltext" => TableLoadingOptions.SqlText,
                "params" or "parameters" => TableLoadingOptions.Params,
                _ => throw SqlDataApiException.BadRequest(
                    $"Unknown loading option '{token}'. Use fields, primaryKeys, foreignKeys, indexes, parameters, sqlText."),
            };
            if (!result.Contains(option))
            {
                result.Add(option);
            }
        }

        return result;
    }

    // ---- data -------------------------------------------------------------------------------------

    public Task<QueryResult> Query(Caller caller, string connectionName, string tableOrViewName, QueryInfoRequestObject query,
        QueryResult.ResultTypes resultType, CancellationToken cancellationToken)
    {
        RequireName(tableOrViewName, "A table or view name is required.");
        return Data(caller, connectionName, AccessLevel.Read).QueryData(tableOrViewName, query ?? new QueryInfoRequestObject(), resultType, cancellationToken);
    }

    /// <summary>
    /// Runs one statement or calls a stored procedure. A procedure call needs <see cref="AccessLevel.Write"/>
    /// (a procedure can change data); anything else needs <see cref="AccessLevel.Admin"/>.
    /// </summary>
    public async Task<QueryResult> Execute(Caller caller, string connectionName, ExecuteDto request,
        QueryResult.ResultTypes resultType, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request?.Sql))
        {
            throw SqlDataApiException.BadRequest("Sql is required: a statement or the name of a stored procedure.");
        }

        request.Sql = request.Sql.Trim();
        request.CommandType ??= request.Sql.Any(char.IsWhiteSpace) ? CommandType.Text : CommandType.StoredProcedure;
        if (request.CommandType is not (CommandType.Text or CommandType.StoredProcedure))
        {
            throw SqlDataApiException.BadRequest("CommandType is Text or StoredProcedure.");
        }

        var isProcedure = request.CommandType == CommandType.StoredProcedure;
        var required = isProcedure ? AccessLevel.Write : AccessLevel.Admin;
        var result = await Data(caller, connectionName, required).ExecuteSql(request, resultType, cancellationToken);
        Audit(caller, connectionName, isProcedure ? "execute-procedure" : "execute-sql", isProcedure ? request.Sql : null);
        return result;
    }

    /// <summary>Runs a script with <c>GO</c> separators batch by batch; batch errors are part of the result.</summary>
    public async Task<ScriptExecuteResult> ExecuteScript(Caller caller, string connectionName, ExecuteScriptDto request,
        QueryResult.ResultTypes resultType, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request?.Sql))
        {
            throw SqlDataApiException.BadRequest("Sql is required.");
        }

        var result = await Data(caller, connectionName, AccessLevel.Admin).ExecuteScript(request.Sql, resultType, cancellationToken, request.Params);
        Audit(caller, connectionName, "execute-script", null);
        return result;
    }

    /// <summary>Merge: inserts new rows, updates existing ones by key, deletes <c>ItemsToDelete</c>.</summary>
    public async Task<SaveInfo> Save(Caller caller, string connectionName, string tableName, SaveDataDto request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var connection = Authorize(caller, connectionName, AccessLevel.Write, out var granted);

        // A table without a primary key can still be saved when the client names the key columns.
        var table = request.PrimaryKeys is { Length: > 0 }
            ? RequireColumns(await RequireTable(connection, tableName), tableName, request.PrimaryKeys)
            : await RequireTableWithKeys(connection, tableName);

        var result = await Data(connection, granted).SaveData(tableName, request, table, request.PrimaryKeys, cancellationToken);
        Audit(caller, connectionName, "save", tableName);
        return result;
    }

    public async Task<SaveInfo> Append(Caller caller, string connectionName, string tableName, AppendDataDto request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var connection = Authorize(caller, connectionName, AccessLevel.Write, out var granted);
        var table = await RequireTable(connection, tableName);
        await Data(connection, granted).AppendData(tableName, request, table, cancellationToken);
        Audit(caller, connectionName, "append", tableName);
        return new SaveInfo { Inserted = CountRows(request) };
    }

    public async Task<SaveInfo> BulkInsert(Caller caller, string connectionName, string tableName, AppendDataDto request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var connection = Authorize(caller, connectionName, AccessLevel.Write, out var granted);
        var table = await RequireTable(connection, tableName);
        await Data(connection, granted).BulkInsert(tableName, request, table, cancellationToken);
        Audit(caller, connectionName, "bulk-insert", tableName);
        return new SaveInfo { Inserted = CountRows(request) };
    }

    /// <summary>Inserts or updates one row and returns the generated identity value, if any.</summary>
    public async Task<int?> SaveItem(Caller caller, string connectionName, string tableName, Dictionary<string, object> item, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(item);
        var connection = Authorize(caller, connectionName, AccessLevel.Write, out var granted);
        var table = await RequireTableWithKeys(connection, tableName);
        var id = await Data(connection, granted).SaveItem(tableName, item, table, cancellationToken: cancellationToken);
        Audit(caller, connectionName, "save-item", tableName);
        return id;
    }

    /// <summary>Deletes the rows that match the filter. A filter is required: there is no "delete everything".</summary>
    public async Task<int> Delete(Caller caller, string connectionName, string tableName, FilterRequestObject filter, CancellationToken cancellationToken)
    {
        RequireFilter(filter, "delete");
        var connection = Authorize(caller, connectionName, AccessLevel.Write, out var granted);
        var table = await RequireTable(connection, tableName);
        var deleted = await Data(connection, granted).DeleteFrom(tableName, filter, table, cancellationToken);
        Audit(caller, connectionName, "delete", tableName);
        return deleted;
    }

    /// <summary>Sets columns on the rows that match the filter. A filter is required.</summary>
    public async Task<int> Update(Caller caller, string connectionName, string tableName, UpdateTableRequestDto request, CancellationToken cancellationToken)
    {
        if (request?.UpdateProperties is not { Count: > 0 })
        {
            throw SqlDataApiException.BadRequest("UpdateProperties is required: the columns to set.");
        }

        RequireFilter(request.Filter, "update");
        var connection = Authorize(caller, connectionName, AccessLevel.Write, out var granted);
        var table = await RequireTable(connection, tableName);
        var updated = await Data(connection, granted).UpdateTable(tableName, request.UpdateProperties, request.Filter, table, cancellationToken);
        Audit(caller, connectionName, "update", tableName);
        return updated;
    }

    // ---- authorisation ----------------------------------------------------------------------------

    /// <summary>
    /// The connection, when the caller has at least <paramref name="required"/> on it. A connection the caller
    /// has no access to is indistinguishable from one that does not exist.
    /// </summary>
    private ConnectionDefinition Authorize(Caller caller, string connectionName, AccessLevel required, out AccessLevel granted)
    {
        var connection = _connections.Find(connectionName);
        granted = connection is null ? AccessLevel.None : caller.GetAccess(connection);

        if (granted == AccessLevel.None)
        {
            throw caller.IsAnonymous
                ? SqlDataApiException.Unauthorized("An API key is required.")
                : SqlDataApiException.NotFound($"Unknown connection '{connectionName}'.");
        }

        if (granted < required)
        {
            _logger.LogWarning("{Caller} was refused on {Connection}: has {Granted}, needs {Required}", caller.Name, connectionName, granted, required);
            throw SqlDataApiException.Forbidden(
                $"This needs {required} access to connection '{connectionName}'; you have {granted}.");
        }

        return connection!;
    }

    private static void RequireManager(Caller caller)
    {
        if (!caller.CanManageConnections)
        {
            throw caller.IsAnonymous
                ? SqlDataApiException.Unauthorized("An API key is required.")
                : SqlDataApiException.Forbidden("This needs an API key that may manage connections.");
        }
    }

    private SqlDataProvider Data(Caller caller, string connectionName, AccessLevel required)
    {
        var connection = Authorize(caller, connectionName, required, out var granted);
        return Data(connection, granted);
    }

    /// <summary>Only an Admin's SQL is passed to the database as written.</summary>
    private static SqlDataProvider Data(ConnectionDefinition connection, AccessLevel granted) =>
        ProviderFactory.CreateDataProvider(connection, granted >= AccessLevel.Admin ? SqlAccessMode.Trusted : SqlAccessMode.Restricted);

    private ISqlMetadataProvider Metadata(Caller caller, string connectionName, AccessLevel required) =>
        ProviderFactory.CreateMetadataProvider(Authorize(caller, connectionName, required, out _));

    private void Audit(Caller caller, string connectionName, string operation, string? target) =>
        _logger.LogInformation("{Caller} {Operation} on {Connection} {Target}", caller.Name, operation, connectionName, target ?? "");

    // ---- helpers ----------------------------------------------------------------------------------

    private static async Task<DbObjectInfo> RequireTable(ConnectionDefinition connection, string tableName)
    {
        RequireName(tableName, "A table name is required.");
        var table = await ProviderFactory.CreateMetadataProvider(connection).GetDbObject(tableName, FieldsAndKeys);
        return table ?? throw SqlDataApiException.NotFound($"Table '{tableName}' does not exist.");
    }

    private static async Task<DbObjectInfo> RequireTableWithKeys(ConnectionDefinition connection, string tableName)
    {
        var table = await RequireTable(connection, tableName);
        if (table.PrimaryKeys is null || table.PrimaryKeys.Count == 0)
        {
            throw SqlDataApiException.BadRequest($"Table '{tableName}' has no primary key. Name the key columns in PrimaryKeys to save into it.");
        }

        return table;
    }

    private static DbObjectInfo RequireColumns(DbObjectInfo table, string tableName, IEnumerable<string> columnNames)
    {
        foreach (var column in columnNames)
        {
            if (table.Fields?.Any(f => string.Equals(f.FieldName, column, StringComparison.OrdinalIgnoreCase)) != true)
            {
                throw SqlDataApiException.BadRequest($"Key column '{column}' does not exist in table '{tableName}'.");
            }
        }

        return table;
    }

    private static void RequireName(string? name, string message)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw SqlDataApiException.BadRequest(message);
        }
    }

    private static void RequireFilter(FilterRequestObject? filter, string operation)
    {
        if (string.IsNullOrWhiteSpace(filter?.FilterString))
        {
            throw SqlDataApiException.BadRequest($"A filter is required to {operation} rows.");
        }
    }

    private static int CountRows(AppendDataDto request) =>
        request.TableData?.Rows?.Count ?? request.Items?.Length ?? 0;

    private static bool IsEmpty<T>(ICollection<T>? list) => list is null || list.Count == 0;

    private static void ValidateDbObject(DbObjectInfo dbObject)
    {
        if (dbObject.ObjectType == DataObjectTypes.Table)
        {
            if (string.IsNullOrWhiteSpace(dbObject.ObjectName) || !dbObject.ObjectName.All(c => char.IsLetterOrDigit(c) || c == '_'))
            {
                throw SqlDataApiException.BadRequest("A table name has letters, digits and '_' only.");
            }

            if (string.IsNullOrWhiteSpace(dbObject.SchemaName) || !dbObject.SchemaName.All(c => char.IsLetterOrDigit(c) || c == '_'))
            {
                throw SqlDataApiException.BadRequest("A schema name has letters, digits and '_' only.");
            }

            if (dbObject.Fields is null || dbObject.Fields.Count == 0)
            {
                throw SqlDataApiException.BadRequest("A table needs at least one field.");
            }

            if (dbObject.Fields.Any(f => string.IsNullOrWhiteSpace(f.FieldName)))
            {
                throw SqlDataApiException.BadRequest("Every field needs a name.");
            }

            if (dbObject.Fields.Count != dbObject.Fields.Select(f => f.FieldName.ToLowerInvariant()).Distinct().Count())
            {
                throw SqlDataApiException.BadRequest("Field names must be unique.");
            }

            var invalid = dbObject.Fields.Where(f => f.FieldName.IndexOfAny(ForbiddenFieldNameCharacters) >= 0).Select(f => f.FieldName).ToArray();
            if (invalid.Length > 0)
            {
                throw SqlDataApiException.BadRequest($"Field names with characters that are not allowed: {string.Join(", ", invalid)}.");
            }
        }
        else if (dbObject.ObjectType is DataObjectTypes.View or DataObjectTypes.Procedure && string.IsNullOrWhiteSpace(dbObject.SqlText))
        {
            throw SqlDataApiException.BadRequest("SqlText is required for a view or a stored procedure.");
        }
    }
}
