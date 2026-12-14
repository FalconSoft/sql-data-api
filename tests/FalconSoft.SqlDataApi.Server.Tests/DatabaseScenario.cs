using System.Net.Http.Json;
using System.Text.Json;
using FalconSoft.SqlDataApi.Security;

namespace FalconSoft.SqlDataApi.Server.Tests;

/// <summary>
/// One scenario against a real database, through HTTP, with three keys (Read, Write, Admin). It is the
/// reference for what every client SDK must be able to do (see contracts/README.md).
/// A vendor runs when its connection string is in the environment; otherwise its tests are skipped,
/// or fail when SQLDATAAPI_TEST_REQUIRE_DATABASES=1 (CI).
/// </summary>
public abstract class DatabaseScenario : IAsyncLifetime
{
    private const string Db = "db";

    private readonly string? _connectionString;
    private readonly ApiFactory _factory = new();
    private HttpClient _reader = null!;
    private HttpClient _writer = null!;
    private HttpClient _admin = null!;

    protected DatabaseScenario(string environmentVariable)
    {
        EnvironmentVariable = environmentVariable;
        _connectionString = Environment.GetEnvironmentVariable(environmentVariable);
        if (string.IsNullOrWhiteSpace(_connectionString))
        {
            _connectionString = null;
        }
    }

    protected string EnvironmentVariable { get; }

    protected abstract string ConnectionType { get; }

    protected abstract string Schema { get; }

    /// <summary>A script (GO separators allowed) that creates <c>{t}</c> and <c>{t}_auto</c>.</summary>
    protected abstract string CreateScript(string table);

    protected abstract string DropScript(string table);

    /// <summary>The name of a stored procedure <c>(country) -> id, name</c> the create script made, or null.</summary>
    protected virtual string? ProcedureName(string table) => null;

    protected string TableName { get; } = "sda_" + Guid.NewGuid().ToString("N")[..10];

    private string Table => $"{Schema}.{TableName}";

    private string Url(string operation, string? table = null) =>
        $"/api/v1/connections/{Db}/{operation}/{table ?? Table}";

    private void RequireDatabase()
    {
        if (_connectionString is not null)
        {
            return;
        }

        var required = Environment.GetEnvironmentVariable("SQLDATAAPI_TEST_REQUIRE_DATABASES") == "1";
        Assert.False(required, $"{EnvironmentVariable} is not set but database tests are required.");
        Skip.If(true, $"{EnvironmentVariable} is not set.");
    }

    public async Task InitializeAsync()
    {
        if (_connectionString is null)
        {
            return;
        }

        _factory.AddConnection(Db, ConnectionType, _connectionString);
        // Every key before the first client: the server reads its settings when it starts.
        var reader = _factory.AddKey("reader", AccessLevel.None, false, (Db, AccessLevel.Read));
        var writer = _factory.AddKey("writer", AccessLevel.None, false, (Db, AccessLevel.Write));
        var admin = _factory.AddKey("admin", AccessLevel.None, false, (Db, AccessLevel.Admin));
        _reader = _factory.Client(reader);
        _writer = _factory.Client(writer);
        _admin = _factory.Client(admin);

        var created = await _admin.PostJson($"/api/v1/connections/{Db}/execute-script", new { sql = CreateScript(TableName) }).Ok();
        Assert.True(created.GetProperty("failed").GetInt32() == 0, created.ToString());

        await _writer.PostJson(Url("save"), Rows(
            [1, "Alice", "UK", 10.5, "2024-01-15T10:30:00", true],
            [2, "Bob", "UK", 20, "2024-02-01T00:00:00", false],
            [3, "Carla", "DE", 30, "2024-03-01T00:00:00", true],
            [4, "Dmitri", "US", null, null, null],
            [5, "Eve", "UK", 50.25, "2024-05-01T00:00:00", true])).Ok();
    }

    public async Task DisposeAsync()
    {
        if (_connectionString is not null)
        {
            await _admin.PostJson($"/api/v1/connections/{Db}/execute-script", new { sql = DropScript(TableName) });
        }

        _factory.Dispose();
    }

    private static object Rows(params object?[][] rows) => new
    {
        tableData = new { fieldNames = new[] { "id", "name", "country", "amount", "created_on", "is_active" }, rows },
    };

    private static List<JsonElement[]> TableRows(JsonElement result) =>
        result.GetProperty("table").GetProperty("rows").EnumerateArray().Select(r => r.EnumerateArray().ToArray()).ToList();

    private static string[] FieldNames(JsonElement result) =>
        result.GetProperty("table").GetProperty("fieldNames").EnumerateArray().Select(f => f.GetString()!).ToArray();

    private async Task<List<JsonElement[]>> Select(string filter, object? parameters = null) =>
        TableRows(await _reader.PostJson(Url("query"), new { select = "id, name, country, amount", filterString = filter, filterParameters = parameters, orderBy = "id" }).Ok());

    // ---- read ---------------------------------------------------------------------------------------

    [SkippableFact]
    public async Task Query_WithUrlParameters()
    {
        RequireDatabase();

        var result = await _reader.GetAsync(Url("query") + "?$select=id,name&$filter=" + Uri.EscapeDataString("country = 'UK'") + "&$orderBy=" + Uri.EscapeDataString("id desc") + "&$top=2").Ok();

        Assert.Equal(["id", "name"], FieldNames(result));
        Assert.Equal([5, 2], TableRows(result).Select(r => r[0].GetInt32()));
        Assert.Equal("Table", result.GetProperty("resultType").GetString());
    }

    [SkippableFact]
    public async Task Query_WithFilterParametersAndPaging()
    {
        RequireDatabase();

        var result = await _reader.PostJson(Url("query"), new
        {
            select = "id, name",
            filterString = "country = @country and amount >= @min",
            filterParameters = new { country = "UK", min = 10 },
            orderBy = "id",
            top = 1,
            skip = 1,
        }).Ok();

        var row = Assert.Single(TableRows(result));
        Assert.Equal(2, row[0].GetInt32());
        Assert.Equal("Bob", row[1].GetString());
    }

    [SkippableFact]
    public async Task Query_AsItems()
    {
        RequireDatabase();

        var result = await _reader.PostJson(Url("query") + "?$output=items", new { filterString = "id = 1" }).Ok();

        var item = Assert.Single(result.GetProperty("items").EnumerateArray());
        Assert.Equal("Alice", item.GetProperty("name").GetString());
        Assert.Equal(10.5m, item.GetProperty("amount").GetDecimal());
        Assert.True(item.GetProperty("is_active").GetBoolean());
        Assert.StartsWith("2024-01-15T10:30:00", item.GetProperty("created_on").GetString());
    }

    [SkippableFact]
    public async Task Query_ValuesThatLookLikeSql_AreData()
    {
        RequireDatabase();

        var rows = await Select("name = @name", new { name = "x' OR '1'='1" });

        Assert.Empty(rows);
    }

    [SkippableFact]
    public async Task Metadata_DescribesTheTable()
    {
        RequireDatabase();

        var objects = await _reader.GetAsync($"/api/v1/connections/{Db}/metadata").Ok();
        var table = await _reader.GetAsync($"/api/v1/connections/{Db}/metadata/{Table}?include=fields,primaryKeys").Ok();
        var indexes = await _reader.GetAsync($"/api/v1/connections/{Db}/metadata/{Table}/indexes").Ok();
        var relationships = await _reader.GetAsync($"/api/v1/connections/{Db}/metadata/{Table}/relationships").Ok();

        Assert.Contains(objects.EnumerateArray(), o => string.Equals(o.GetProperty("objectName").GetString(), TableName, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(["id", "name", "country", "amount", "created_on", "is_active"],
            table.GetProperty("fields").EnumerateArray().Select(f => f.GetProperty("fieldName").GetString()));
        Assert.Equal("id", Assert.Single(table.GetProperty("primaryKeys").EnumerateArray()).GetProperty("fieldName").GetString());
        Assert.Contains(indexes.EnumerateArray(), i => i.GetProperty("kind").GetString() == "PrimaryKey");
        Assert.Empty(relationships.EnumerateArray());
        await _reader.GetAsync($"/api/v1/connections/{Db}/metadata/{Schema}.no_such_table_here").Problem(404, "not_found");
    }

    [SkippableFact]
    public async Task TestConnection_ReturnsTheDatabaseTime()
    {
        RequireDatabase();

        var result = await _reader.PostAsync($"/api/v1/connections/{Db}/test", null).Ok();

        Assert.True(result.GetProperty("ok").GetBoolean());
        Assert.True(result.GetProperty("serverTime").GetDateTime().Year >= 2024);
    }

    // ---- write --------------------------------------------------------------------------------------

    [SkippableFact]
    public async Task Save_InsertsUpdatesAndDeletes()
    {
        RequireDatabase();

        var first = await _writer.PostJson(Url("save"), Rows(
            [100, "New", "FR", 1, null, null],
            [101, "Temp", "FR", 2, null, null])).Ok();
        var second = await _writer.PostJson(Url("save"), new
        {
            tableData = new { fieldNames = new[] { "id", "name", "country", "amount", "created_on", "is_active" }, rows = new[] { new object?[] { 100, "Renamed", "FR", 1.5, null, true }, [102, "Another", "FR", 3, null, null] } },
            itemsToDelete = new[] { new { id = 101 } },
        }).Ok();

        Assert.Equal(2, first.GetProperty("inserted").GetInt32());
        Assert.Equal(1, second.GetProperty("inserted").GetInt32());
        Assert.Equal(1, second.GetProperty("updated").GetInt32());
        Assert.Equal(1, second.GetProperty("deleted").GetInt32());
        Assert.Equal(["Renamed", "Another"], (await Select("country = 'FR'")).Select(r => r[1].GetString()));
    }

    [SkippableFact]
    public async Task Append_And_BulkInsert_AddRows()
    {
        RequireDatabase();

        var appended = await _writer.PostJson(Url("append"), Rows([200, "A1", "IT", 1, null, null], [201, "A2", "IT", 2, null, null])).Ok();
        var loaded = await _writer.PostJson(Url("bulk-insert"), Rows([300, "B1", "IT", 3, "2024-06-01T12:00:00", true], [301, "B2", "IT", null, null, false], [302, "B3", "IT", 5, null, null])).Ok();

        Assert.Equal(2, appended.GetProperty("inserted").GetInt32());
        Assert.Equal(3, loaded.GetProperty("inserted").GetInt32());
        Assert.Equal([200, 201, 300, 301, 302], (await Select("country = 'IT'")).Select(r => r[0].GetInt32()));
    }

    [SkippableFact]
    public async Task Update_And_Delete_ByFilter()
    {
        RequireDatabase();
        await _writer.PostJson(Url("append"), Rows([400, "U1", "ES", 1, null, null], [401, "U2", "ES", 2, null, null], [402, "U3", "ES", 3, null, null])).Ok();

        var updated = await _writer.PostJson(Url("update"), new
        {
            filter = new { filterString = "country = @c and id >= @from", filterParameters = new { c = "ES", from = 401 } },
            updateProperties = new { name = "Changed", amount = 9.5 },
        }).Ok();
        var deleted = await _writer.PostJson(Url("delete"), new { filterString = "id = @id", filterParameters = new { id = 400 } }).Ok();

        Assert.Equal(2, updated.GetProperty("updated").GetInt32());
        Assert.Equal(1, deleted.GetProperty("deleted").GetInt32());
        var rows = await Select("country = 'ES'");
        Assert.Equal([401, 402], rows.Select(r => r[0].GetInt32()));
        Assert.All(rows, r => Assert.Equal("Changed", r[1].GetString()));
        Assert.All(rows, r => Assert.Equal(9.5m, r[3].GetDecimal()));
    }

    [SkippableFact]
    public async Task UpdateAndDelete_WithoutAFilter_AreRefused()
    {
        RequireDatabase();

        await _writer.PostJson(Url("delete"), new { }).Problem(400, "invalid_request");
        await _writer.PostJson(Url("update"), new { updateProperties = new { name = "x" } }).Problem(400, "invalid_request");
        Assert.Equal(3, (await Select("country = 'UK'")).Count);
    }

    [SkippableFact]
    public async Task SaveItem_ReturnsTheGeneratedId()
    {
        RequireDatabase();

        var first = await _writer.PostJson(Url("save-item", $"{Table}_auto"), new { title = "first" }).Ok();
        var second = await _writer.PostJson(Url("save-item", $"{Table}_auto"), new { title = "second" }).Ok();

        Assert.True(first.GetProperty("id").GetInt32() > 0);
        Assert.True(second.GetProperty("id").GetInt32() > first.GetProperty("id").GetInt32());
    }

    [SkippableFact]
    public async Task Writing_AMissingTable_Is404()
    {
        RequireDatabase();

        await _writer.PostJson(Url("append", $"{Schema}.no_such_table_here"), Rows([1, "x", null, null, null, null])).Problem(404, "not_found");
    }

    // ---- restricted access --------------------------------------------------------------------------

    [SkippableTheory]
    [InlineData("id in (select id from other_table)")]
    [InlineData("id = 1; drop table x")]
    [InlineData("id = 1 --")]
    [InlineData("id = 1 /* c */")]
    [InlineData("1 = 1 union select 1")]
    public async Task ReadAndWriteKeys_CannotSmuggleSqlThroughAFilter(string filter)
    {
        RequireDatabase();

        foreach (var client in new[] { _reader, _writer })
        {
            var response = await client.PostJson(Url("query"), new { filterString = filter });
            Assert.True((int)response.StatusCode is 400 or 403, $"{filter} -> {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        }
    }

    [SkippableTheory]
    [InlineData("id, (select count(*) from other_table) as n")]
    [InlineData("id; drop table x")]
    [InlineData("*, @@version")]
    public async Task ReadKeys_CannotSmuggleSqlThroughSelect(string select)
    {
        RequireDatabase();

        var response = await _reader.PostJson(Url("query"), new { select });
        Assert.True((int)response.StatusCode is 400 or 403, $"{select} -> {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
    }

    [SkippableFact]
    public async Task ReadKeys_CannotQueryObjectsOutsideTheSchemaCatalog()
    {
        RequireDatabase();

        foreach (var name in new[] { "no_such_table_here", $"{Schema}.no_such_table_here", $"{TableName}; drop table x", $"{Table} t cross join {Table} u" })
        {
            var response = await _reader.GetAsync(Url("query", Uri.EscapeDataString(name)));
            Assert.True((int)response.StatusCode is 400 or 403 or 404, $"{name} -> {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        }
    }

    [SkippableFact]
    public async Task TheTableSurvivesEveryAttempt()
    {
        RequireDatabase();

        await _reader.PostJson(Url("query"), new { filterString = $"id = 1; drop table {Table}" });
        await _writer.PostJson(Url("delete"), new { filterString = "id = 1 or 1 = 1; --" });
        await _writer.PostJson($"/api/v1/connections/{Db}/execute", new { sql = $"drop table {Table}" });
        await _writer.PostJson($"/api/v1/connections/{Db}/execute", new { sql = $"{Table}; drop table {Table}", commandType = "StoredProcedure" });

        Assert.Equal(3, (await Select("country = 'UK'")).Count);
    }

    // ---- execute ------------------------------------------------------------------------------------

    [SkippableFact]
    public async Task Admin_RunsSqlWithParameters()
    {
        RequireDatabase();

        var result = await _admin.PostJson($"/api/v1/connections/{Db}/execute",
            new { sql = $"select count(*) as n from {Table} where country = @country", @params = new { country = "UK" } }).Ok();

        Assert.Equal(3, TableRows(result).Single()[0].GetInt32());
    }

    [SkippableFact]
    public async Task ADatabaseError_IsA400WithTheDatabaseMessage()
    {
        RequireDatabase();

        var detail = await _admin.PostJson($"/api/v1/connections/{Db}/execute", new { sql = "select * from no_such_table_here" }).Problem(400, "database_error");

        Assert.Contains("no_such_table_here", detail);
    }

    [SkippableFact]
    public async Task Script_ReportsEachBatch()
    {
        RequireDatabase();

        var result = await _admin.PostJson($"/api/v1/connections/{Db}/execute-script",
            new { sql = $"select 1 as a\nGO\nselect * from no_such_table_here\nGO\nselect count(*) as n from {Table}" }).Ok();

        Assert.Equal(3, result.GetProperty("batchCount").GetInt32());
        Assert.Equal(2, result.GetProperty("succeeded").GetInt32());
        Assert.Equal(1, result.GetProperty("failed").GetInt32());
        Assert.Equal(["succeeded", "failed", "succeeded"], result.GetProperty("batches").EnumerateArray().Select(b => b.GetProperty("status").GetString()));
    }

    [SkippableFact]
    public async Task StoredProcedure_NeedsWrite_AndRunsForAWriteKey()
    {
        RequireDatabase();
        var procedure = ProcedureName(TableName);
        Skip.If(procedure is null, "No stored procedure with a result set on this vendor.");

        var body = new { sql = $"{Schema}.{procedure}", @params = new { country = "UK" } };
        await _reader.PostJson($"/api/v1/connections/{Db}/execute", body).Problem(403, "access_denied");
        var result = await _writer.PostJson($"/api/v1/connections/{Db}/execute", body).Ok();

        Assert.Equal([1, 2, 5], TableRows(result).Select(r => r[0].GetInt32()));
    }
}

public sealed class SqlServerScenarioTests() : DatabaseScenario("SQLDATAAPI_TEST_SQLSERVER")
{
    protected override string ConnectionType => "SqlServer";

    protected override string Schema => "dbo";

    protected override string? ProcedureName(string table) => $"{table}_by_country";

    protected override string CreateScript(string t) => $"""
        CREATE TABLE dbo.{t} (id int NOT NULL PRIMARY KEY, name nvarchar(100) NOT NULL, country nvarchar(50) NULL, amount decimal(18,2) NULL, created_on datetime2 NULL, is_active bit NULL);
        CREATE TABLE dbo.{t}_auto (id int IDENTITY(1,1) NOT NULL PRIMARY KEY, title nvarchar(100) NULL);
        GO
        CREATE PROCEDURE dbo.{t}_by_country @country nvarchar(50) AS SELECT id, name FROM dbo.{t} WHERE country = @country ORDER BY id;
        """;

    protected override string DropScript(string t) => $"""
        DROP PROCEDURE IF EXISTS dbo.{t}_by_country;
        DROP TABLE IF EXISTS dbo.{t}_auto;
        DROP TABLE IF EXISTS dbo.{t};
        """;
}

public sealed class PostgreSqlScenarioTests() : DatabaseScenario("SQLDATAAPI_TEST_POSTGRES")
{
    protected override string ConnectionType => "PostgreSql";

    protected override string Schema => "public";

    protected override string CreateScript(string t) => $"""
        CREATE TABLE public.{t} (id int NOT NULL PRIMARY KEY, name varchar(100) NOT NULL, country varchar(50), amount numeric(18,2), created_on timestamp, is_active boolean);
        CREATE TABLE public.{t}_auto (id serial PRIMARY KEY, title varchar(100));
        """;

    protected override string DropScript(string t) => $"""
        DROP TABLE IF EXISTS public.{t}_auto;
        DROP TABLE IF EXISTS public.{t};
        """;
}
