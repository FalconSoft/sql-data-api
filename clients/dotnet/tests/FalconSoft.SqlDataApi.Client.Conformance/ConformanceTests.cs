using System.Text.Json.Serialization;

namespace FalconSoft.SqlDataApi.Client.Conformance;

/// <summary>
/// The client conformance scenario of contracts/README.md against a running server.
/// Every SDK implements the same steps; this one owns the ids 3000-3999.
/// </summary>
[TestCaseOrderer("FalconSoft.SqlDataApi.Client.Conformance.ByName", "FalconSoft.SqlDataApi.Client.Conformance")]
public class ConformanceTests : IClassFixture<ConformanceTests.Rows>
{
    private static readonly string Url = Env("SQLDATAAPI_URL");
    private static readonly string ConnectionName = Env("SQLDATAAPI_CONNECTION");
    private static readonly string Table = Env("SQLDATAAPI_TABLE");
    private static readonly string ReadKey = Env("SQLDATAAPI_KEY_READ");
    private static readonly string WriteKey = Env("SQLDATAAPI_KEY_WRITE");
    private static readonly string AdminKey = Env("SQLDATAAPI_KEY_ADMIN");

    private static readonly bool Configured =
        new[] { Url, ConnectionName, Table, ReadKey, WriteKey, AdminKey }.All(value => value.Length > 0);

    private const string Range = "id >= @from and id < @to";
    private static readonly Dictionary<string, object?> Ids = new() { ["from"] = 3000, ["to"] = 4000 };

    private static string Env(string name) => Environment.GetEnvironmentVariable(name) ?? "";

    private static SqlDataApiConnection Connect(string? key, string? connection = null)
        => new SqlDataApiClient(Url, key).Connection(connection ?? ConnectionName);

    private static Dictionary<string, object?> With(string name, object? value) => new(Ids) { [name] = value };

    private readonly SqlDataApiConnection _reader = Configured ? Connect(ReadKey) : null!;
    private readonly SqlDataApiConnection _writer = Configured ? Connect(WriteKey) : null!;
    private readonly SqlDataApiConnection _admin = Configured ? Connect(AdminKey) : null!;

    /// <summary>Removes this suite's rows before the first step and after the last one.</summary>
    public sealed class Rows : IAsyncLifetime
    {
        public Task InitializeAsync() => Configured ? Connect(WriteKey).DeleteFromAsync(Table, Range, Ids) : Task.CompletedTask;

        public Task DisposeAsync() => Configured ? Connect(WriteKey).DeleteFromAsync(Table, Range, Ids) : Task.CompletedTask;
    }

    private sealed class Customer
    {
        [JsonPropertyName("id")] public int Id { get; set; }
        [JsonPropertyName("name")] public string? Name { get; set; }
        [JsonPropertyName("country")] public string? Country { get; set; }
        [JsonPropertyName("amount")] public decimal? Amount { get; set; }
        [JsonPropertyName("created_on")] public DateTime? CreatedOn { get; set; }
        [JsonPropertyName("is_active")] public bool? IsActive { get; set; }
    }

    private static void Ready() => Skip.IfNot(Configured, "SQLDATAAPI_URL, _CONNECTION, _TABLE and _KEY_READ/_WRITE/_ADMIN are not set");

    private static async Task<SqlDataApiException> Refusal(Func<Task> action) => await Assert.ThrowsAsync<SqlDataApiException>(action);

    [SkippableFact]
    public async Task C01_ListsTheConnectionWithTheKeysAccessLevel()
    {
        Ready();
        using var client = new SqlDataApiClient(Url, WriteKey);

        var connections = await client.GetConnectionsAsync();

        Assert.Equal("Write", connections.Single(c => string.Equals(c.Name, ConnectionName, StringComparison.OrdinalIgnoreCase)).Access);
    }

    [SkippableFact]
    public async Task C02_SavesMerge_InsertsThenUpdatesAndDeletesByKey()
    {
        Ready();

        var first = await _writer.SaveAsync(Table, new[]
        {
            new Customer { Id = 3001, Name = "Alice", Country = "UK", Amount = 10.5m, CreatedOn = new DateTime(2024, 1, 15, 10, 30, 0), IsActive = true },
            new Customer { Id = 3002, Name = "Bob", Country = "UK", Amount = 20, IsActive = false },
            new Customer { Id = 3003, Name = "Carla", Country = "DE" },
        });
        var second = await _writer.SaveAsync(
            Table,
            new[] { new Customer { Id = 3002, Name = "Robert", Country = "UK", Amount = 21, IsActive = true } },
            new SaveOptions { ItemsToDelete = [new { id = 3003 }] });

        Assert.Equal(new SaveStatus(3, 0, 0), first);
        Assert.Equal(new SaveStatus(0, 1, 1), second);
    }

    [SkippableFact]
    public async Task C03_QueriesWithFilterParametersOrderingAndPaging_AndReturnsTypedValues()
    {
        Ready();

        var rows = await _reader.QueryAsync<Customer>(Table, new SqlQuery
        {
            Select = "id, name, amount, created_on, is_active",
            Filter = $"{Range} and country = @country",
            Parameters = With("country", "UK"),
            OrderBy = "id desc",
            Top = 10,
        });

        Assert.Equal([3002, 3001], rows.Select(r => r.Id));
        Assert.Equal("Robert", rows[0].Name);
        Assert.Equal(10.5m, rows[1].Amount);
        Assert.True(rows[1].IsActive);
        // dates are wall-clock values: what was saved is what comes back, whatever the time zones
        Assert.Equal(new DateTime(2024, 1, 15, 10, 30, 0), rows[1].CreatedOn);
    }

    [SkippableFact]
    public async Task C04_AppendsAndBulkInserts()
    {
        Ready();

        var appended = await _writer.SaveAsync(Table, new[]
        {
            new { id = 3010, name = "A1", country = "IT" }, new { id = 3011, name = "A2", country = "IT" },
        }, new SaveOptions { Method = SaveMethod.Append });
        var loaded = await _writer.SaveAsync(Table, new[]
        {
            new { id = 3020, name = "B1", country = "IT", is_active = true }, new { id = 3021, name = "B2", country = "IT", is_active = false },
        }, new SaveOptions { Method = SaveMethod.BulkInsert });

        Assert.Equal(2, appended.Inserted);
        Assert.Equal(2, loaded.Inserted);
        Assert.Equal(4, (await _reader.QueryAsync(Table, new SqlQuery { Select = "id", Filter = $"{Range} and country = 'IT'", Parameters = Ids })).Count);
    }

    [SkippableFact]
    public async Task C05_UpdatesAndDeletesByFilter()
    {
        Ready();

        var updated = await _writer.UpdateDataAsync(Table, new { name = "Changed" }, $"{Range} and country = @c", With("c", "IT"));
        var deleted = await _writer.DeleteFromAsync(Table, "id = @id", new { id = 3010 });

        Assert.Equal((4, 1), (updated, deleted));
    }

    [SkippableFact]
    public async Task C06_AReadKeyCannotWrite()
    {
        Ready();

        var error = await Refusal(() => _reader.SaveAsync(Table, new[] { new { id = 3500, name = "x" } }));

        Assert.Equal((403, "access_denied"), (error.Status, error.Code));
    }

    [SkippableFact]
    public async Task C07_OnlyAnAdminKeyRunsSql()
    {
        Ready();
        var sql = $"select count(*) as n from {Table} where id >= @from and id < @to";

        var error = await Refusal(() => _writer.SqlExecuteAsync(sql, Ids));
        var rows = await _admin.SqlExecuteAsync(sql, Ids);

        Assert.Equal((403, "access_denied"), (error.Status, error.Code));
        Assert.Equal(5L, Convert.ToInt64(rows[0]["n"]));
    }

    [SkippableFact]
    public async Task C08_NoKeyIs401_AndAnUnknownConnectionIs404()
    {
        Ready();

        var anonymous = await Refusal(() => Connect(null).QueryAsync(Table));
        var unknown = await Refusal(() => Connect(ReadKey, "no-such-connection").QueryAsync(Table));

        Assert.Equal((401, "unauthorized"), (anonymous.Status, anonymous.Code));
        Assert.Equal((404, "not_found"), (unknown.Status, unknown.Code));
    }

    [SkippableFact]
    public async Task C09_ReadsTheTablesMetadata()
    {
        Ready();

        var info = await _reader.DbObjectAsync(Table, ["fields", "primaryKeys"]);

        Assert.Equal(["id", "name", "country", "amount", "created_on", "is_active"], info.Fields!.Select(f => f.FieldName));
        Assert.Equal(["id"], info.PrimaryKeys!.Select(k => k.FieldName));
    }

    [SkippableFact]
    public async Task C10_SqlInAFilterIsRefusedForAReadKey()
    {
        Ready();

        var error = await Refusal(() => _reader.QueryAsync(Table, new SqlQuery { Select = "id", Filter = "id in (select id from other_table)" }));

        Assert.Contains(error.Status, new[] { 400, 403 });
    }
}

/// <summary>The steps build on each other, so they run in the order of their names.</summary>
public sealed class ByName : Xunit.Sdk.ITestCaseOrderer
{
    public IEnumerable<TTestCase> OrderTestCases<TTestCase>(IEnumerable<TTestCase> testCases) where TTestCase : Xunit.Abstractions.ITestCase
        => testCases.OrderBy(testCase => testCase.TestMethod.Method.Name, StringComparer.Ordinal);
}
