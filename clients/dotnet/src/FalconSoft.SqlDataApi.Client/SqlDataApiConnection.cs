using System.Text.Json;

namespace FalconSoft.SqlDataApi.Client;

/// <summary>
/// The operations of one connection. Get one from <see cref="SqlDataApiClient.Connection"/>.
/// What the key may do is decided by the server: Read (query, metadata), Write (+ row changes and
/// stored procedures) or Admin (+ SQL text and scripts).
/// </summary>
public sealed class SqlDataApiConnection
{
    private const int MaxBatchBytes = 1_500_000;

    private readonly SqlDataApiClient _client;

    internal SqlDataApiConnection(SqlDataApiClient client, string name)
    {
        _client = client;
        Name = name;
    }

    /// <summary>The connection's name.</summary>
    public string Name { get; }

    // ------------------------------------------------------------------ query

    /// <summary>Reads rows of a table or view as objects of <typeparamref name="T"/>. Needs Read access.</summary>
    /// <param name="table">The table or view, optionally with an alias: <c>"dbo.Customers c"</c>.</param>
    /// <param name="query">Fields, filter, ordering, paging and joins.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    public async Task<List<T>> QueryAsync<T>(string table, SqlQuery? query = null, CancellationToken cancellationToken = default)
        => (await QueryToTableAsync(table, query, cancellationToken).ConfigureAwait(false)).ToList<T>();

    /// <summary>Reads rows of a table or view as dictionaries. Needs Read access.</summary>
    public async Task<List<Dictionary<string, object?>>> QueryAsync(string table, SqlQuery? query = null, CancellationToken cancellationToken = default)
        => (await QueryToTableAsync(table, query, cancellationToken).ConfigureAwait(false)).ToRows();

    /// <summary>Reads rows of a table or view as the table the server sent. Needs Read access.</summary>
    public async Task<SqlTable> QueryToTableAsync(string table, SqlQuery? query = null, CancellationToken cancellationToken = default)
    {
        var (name, alias) = NameAndAlias(table);
        query ??= new SqlQuery();
        var parameters = Parameters.From(query.Parameters);
        var body = new Dictionary<string, object?>
        {
            ["select"] = NullIfEmpty(query.Select),
            ["filterString"] = NullIfEmpty(query.Filter),
            ["filterParameters"] = parameters.Count > 0 ? parameters : null,
            ["orderBy"] = NullIfEmpty(query.OrderBy),
            ["top"] = query.Top,
            ["skip"] = query.Skip,
            ["mainTableAlias"] = alias,
            ["tablesJoin"] = query.Joins.Count > 0 ? query.Joins.Select(JoinDto).ToList() : null,
        };

        var response = await PostAsync<SqlQueryResponse>("query", name, body, cancellationToken).ConfigureAwait(false);
        return Own(response?.Table);
    }

    // ------------------------------------------------------------------- save

    /// <summary>
    /// Saves rows into a table: merges by default, or appends or bulk-inserts (<see cref="SaveOptions.Method"/>).
    /// Needs Write access.
    /// </summary>
    /// <param name="table">The table.</param>
    /// <param name="items">Rows: objects whose properties are the columns, or dictionaries.</param>
    /// <param name="options">The save method, key fields, rows to delete, batch size.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    public async Task<SaveStatus> SaveAsync<T>(string table, IEnumerable<T> items, SaveOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(items);
        options ??= new SaveOptions();
        if (options.BatchSize < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "BatchSize must be positive.");
        }

        var operation = options.Method switch
        {
            SaveMethod.Append => "append",
            SaveMethod.BulkInsert => "bulk-insert",
            _ => "save",
        };
        var deletions = options.ItemsToDelete?.Select(Parameters.From).ToList();
        if (deletions is { Count: 0 })
        {
            deletions = null;
        }

        var (fieldNames, rows) = RowMapper.ToTable(items, _client.RowOptions);
        var total = new SaveStatus(0, 0, 0);
        if (rows.Count == 0)
        {
            return deletions is null
                ? total
                : await PostAsync<SaveStatus>(operation, table, new Dictionary<string, object?> { ["itemsToDelete"] = deletions }, cancellationToken)
                    .ConfigureAwait(false) ?? total;
        }

        var batch = new List<JsonElement[]>();
        var size = 0;
        for (var index = 0; index < rows.Count; index++)
        {
            batch.Add(rows[index]);
            size += rows[index].Sum(value => value.GetRawText().Length + 1);
            if (batch.Count < options.BatchSize && size <= MaxBatchBytes && index < rows.Count - 1)
            {
                continue;
            }

            var body = new Dictionary<string, object?>
            {
                ["tableData"] = new Dictionary<string, object?> { ["fieldNames"] = fieldNames, ["rows"] = batch },
                ["primaryKeys"] = options.PrimaryKeys is { Count: > 0 } ? options.PrimaryKeys : null,
                // deletions travel once, with the first batch
                ["itemsToDelete"] = deletions,
            };
            deletions = null;

            var status = await PostAsync<SaveStatus>(operation, table, body, cancellationToken).ConfigureAwait(false) ?? new SaveStatus(0, 0, 0);
            total = new SaveStatus(total.Inserted + status.Inserted, total.Updated + status.Updated, total.Deleted + status.Deleted);
            options.OnBatch?.Invoke(index + 1, status);
            batch = [];
            size = 0;
        }

        return total;
    }

    /// <summary>Inserts one row and returns the identity value the database generated. Needs Write access.</summary>
    public async Task<int?> SaveWithAutoIdAsync(string table, object item, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        var result = await PostAsync<SaveItemResult>("save-item", table, Parameters.From(item), cancellationToken).ConfigureAwait(false);
        return result?.Id;
    }

    /// <summary>Sets <paramref name="values"/> on the rows the filter selects; returns how many were updated. Needs Write access.</summary>
    /// <param name="table">The table.</param>
    /// <param name="values">The new values: a dictionary, or an object with one property per column.</param>
    /// <param name="filter">Which rows: <c>"id = @id"</c>.</param>
    /// <param name="parameters">Values of the filter's parameters.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    public async Task<int> UpdateDataAsync(string table, object values, string filter, object? parameters = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(values);
        var body = new Dictionary<string, object?>
        {
            ["updateProperties"] = Parameters.From(values),
            ["filter"] = FilterDto(filter, parameters),
        };
        return (await PostAsync<SaveStatus>("update", table, body, cancellationToken).ConfigureAwait(false))?.Updated ?? 0;
    }

    /// <summary>Deletes rows by key (only key fields are needed); returns how many were deleted. Needs Write access.</summary>
    public async Task<int> DeleteAsync(string table, IEnumerable<object> keys, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(keys);
        var status = await SaveAsync(table, Array.Empty<object>(), new SaveOptions { ItemsToDelete = keys }, cancellationToken).ConfigureAwait(false);
        return status.Deleted;
    }

    /// <summary>Deletes the rows the filter selects; returns how many were deleted. Needs Write access.</summary>
    public async Task<int> DeleteFromAsync(string table, string filter, object? parameters = null, CancellationToken cancellationToken = default)
        => (await PostAsync<SaveStatus>("delete", table, FilterDto(filter, parameters), cancellationToken).ConfigureAwait(false))?.Deleted ?? 0;

    // ---------------------------------------------------------------- execute

    /// <summary>
    /// Runs a SQL statement, or a stored procedure when <paramref name="sql"/> is a name without white space,
    /// and returns the first result set. A procedure needs Write access, SQL text needs Admin.
    /// </summary>
    public async Task<List<T>> SqlExecuteAsync<T>(string sql, object? parameters = null, CancellationToken cancellationToken = default)
    {
        var result = await SqlExecuteMultipleAsync(sql, parameters, null, cancellationToken).ConfigureAwait(false);
        return result.ResultSets.Count > 0 ? result.ResultSets[0].ToList<T>() : [];
    }

    /// <summary>Like <see cref="SqlExecuteAsync{T}"/>, returning dictionaries.</summary>
    public async Task<List<Dictionary<string, object?>>> SqlExecuteAsync(string sql, object? parameters = null, CancellationToken cancellationToken = default)
    {
        var result = await SqlExecuteMultipleAsync(sql, parameters, null, cancellationToken).ConfigureAwait(false);
        return result.ResultSets.Count > 0 ? result.ResultSets[0].ToRows() : [];
    }

    /// <summary>Like <see cref="SqlExecuteAsync{T}"/>, with every result set, the server's message and output parameters.</summary>
    /// <param name="sql">SQL text or a procedure name.</param>
    /// <param name="parameters">Parameter values.</param>
    /// <param name="parameterDirections">For output parameters: <c>{ ["total"] = "Output" }</c>.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    public async Task<ExecuteResult> SqlExecuteMultipleAsync(string sql, object? parameters = null,
        IReadOnlyDictionary<string, string>? parameterDirections = null, CancellationToken cancellationToken = default)
    {
        var response = await SqlExecuteRawAsync(sql, parameters, parameterDirections, cancellationToken).ConfigureAwait(false);
        var sets = new List<SqlTable>();
        foreach (var set in new[] { (SqlResultSet)response }.Concat(response.AdditionalResultSets ?? []))
        {
            // a statement without rows (UPDATE, DELETE) comes back as a table with no columns
            if (set.Table is { FieldNames.Count: > 0 })
            {
                sets.Add(Own(set.Table));
            }
        }

        return new ExecuteResult
        {
            ResultSets = sets,
            Message = response.Message,
            OutputParameters = response.OutputParameters ?? [],
        };
    }

    /// <summary>Like <see cref="SqlExecuteAsync{T}"/>, returning the server's response as it is.</summary>
    public async Task<SqlQueryResponse> SqlExecuteRawAsync(string sql, object? parameters = null,
        IReadOnlyDictionary<string, string>? parameterDirections = null, CancellationToken cancellationToken = default)
    {
        sql = RequireSql(sql);
        var values = Parameters.From(parameters);
        var body = new Dictionary<string, object?>
        {
            ["commandType"] = sql.Any(char.IsWhiteSpace) ? "Text" : "StoredProcedure",
            ["sql"] = sql,
            ["params"] = values.Count > 0 ? values : null,
            ["paramDirections"] = parameterDirections is { Count: > 0 } ? parameterDirections : null,
        };
        var response = await PostAsync<SqlQueryResponse>("execute", null, body, cancellationToken).ConfigureAwait(false) ?? new SqlQueryResponse();
        Own(response.Table);
        return response;
    }

    /// <summary>
    /// Runs a script batch by batch (<c>GO</c> separates batches on SQL Server). A failing batch does not throw:
    /// every batch reports its own status, result sets and messages. Needs Admin access.
    /// </summary>
    public async Task<ScriptResult> SqlExecuteScriptAsync(string sql, object? parameters = null, CancellationToken cancellationToken = default)
    {
        sql = RequireSql(sql);
        var values = Parameters.From(parameters);
        var body = new Dictionary<string, object?> { ["sql"] = sql, ["params"] = values.Count > 0 ? values : null };
        var result = await PostAsync<ScriptResult>("execute-script", null, body, cancellationToken).ConfigureAwait(false) ?? new ScriptResult();
        foreach (var set in result.Batches.SelectMany(batch => batch.ResultSets))
        {
            Own(set.Table);
        }

        return result;
    }

    // --------------------------------------------------------------- metadata

    /// <summary>The tables, views, procedures and functions of the connection. Needs Read access.</summary>
    public async Task<IReadOnlyList<DbObjectLink>> DbObjectsAsync(CancellationToken cancellationToken = default)
        => await _client.SendAsync<List<DbObjectLink>>(HttpMethod.Get, Path("metadata", null), null, cancellationToken).ConfigureAwait(false) ?? [];

    /// <summary>One table, view or procedure. Needs Read access.</summary>
    /// <param name="name">The object, for example <c>"dbo.Customers"</c>.</param>
    /// <param name="include">The parts to load: fields, primaryKeys, foreignKeys, indexes, parameters, sqlText. Fields and primary keys by default.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    public async Task<DbObjectInfo> DbObjectAsync(string name, IEnumerable<string>? include = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var parts = string.Join(',', include ?? ["fields", "primaryKeys"]);
        var path = $"{Path("metadata", name)}?include={Uri.EscapeDataString(parts)}";
        return await _client.SendAsync<DbObjectInfo>(HttpMethod.Get, path, null, cancellationToken).ConfigureAwait(false) ?? new DbObjectInfo();
    }

    // -------------------------------------------------------------- internals

    private sealed record SaveItemResult(int? Id);

    private string Path(string operation, string? target)
    {
        var path = $"api/v1/connections/{Uri.EscapeDataString(Name)}/{operation}";
        return string.IsNullOrEmpty(target) ? path : $"{path}/{Uri.EscapeDataString(target)}";
    }

    private Task<T?> PostAsync<T>(string operation, string? target, object body, CancellationToken cancellationToken)
    {
        if (target is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(target, "table");
        }

        // what was not asked for is left out of the request, as the other clients do
        if (body is Dictionary<string, object?> values)
        {
            body = values.Where(pair => pair.Value is not null).ToDictionary(pair => pair.Key, pair => pair.Value);
        }

        return _client.SendAsync<T>(HttpMethod.Post, Path(operation, target?.Trim()), body, cancellationToken);
    }

    private SqlTable Own(SqlTable? table)
    {
        table ??= new SqlTable();
        table.SerializerOptions = _client.RowOptions;
        return table;
    }

    private static Dictionary<string, object?> FilterDto(string filter, object? parameters)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filter);
        return new Dictionary<string, object?> { ["filterString"] = filter, ["filterParameters"] = Parameters.From(parameters) };
    }

    private static Dictionary<string, object?> JoinDto(SqlJoin join)
    {
        var (name, alias) = NameAndAlias(join.Table);
        return new Dictionary<string, object?>
        {
            ["joinType"] = join.Type + "Join",
            ["tableName"] = name,
            ["tableAlias"] = alias,
            ["joinCondition"] = join.Condition,
        };
    }

    private static (string Name, string? Alias) NameAndAlias(string table)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        table = table.Trim();
        var space = table.IndexOf(' ');
        return space < 0 ? (table, null) : (table[..space], table[(table.LastIndexOf(' ') + 1)..]);
    }

    private static string RequireSql(string sql)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sql);
        return sql.Trim();
    }

    private static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
