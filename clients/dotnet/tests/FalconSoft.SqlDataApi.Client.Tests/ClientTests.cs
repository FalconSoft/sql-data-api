using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FalconSoft.SqlDataApi.Client.Tests;

/// <summary>What the client puts on the wire: API v1 routes, the key in a header only, typed errors.</summary>
public class ClientTests
{
    private static readonly object Table = new
    {
        resultType = "Table",
        table = new
        {
            fieldNames = new[] { "id", "name", "born", "seen", "amount", "is_active" },
            fieldDataTypes = new[] { "WholeNumber", "String", "Date", "DateTime", "FloatNumber", "Boolean" },
            rows = new object?[][]
            {
                [1, "Alice", "2001-02-03T00:00:00", "2024-01-15T10:30:00", 10.5, true],
                [2, null, null, null, null, null],
            },
        },
    };

    private sealed class Customer
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public DateOnly? Born { get; set; }
        public DateTime? Seen { get; set; }
        public decimal? Amount { get; set; }
        [JsonPropertyName("is_active")] public bool? IsActive { get; set; }
    }

    private static readonly JsonSerializerOptions Readable = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static string Compact(JsonElement json) => JsonSerializer.Serialize(json, Readable);

    [Fact]
    public async Task Query_PostsToTheQueryRouteWithTheFilterAndAlias()
    {
        var server = new FakeServer(Table);
        var query = new SqlQuery
        {
            Select = "c.id, c.name",
            Filter = "c.country = @c and c.seen > @since",
            Parameters = new { c = "UK", since = new DateTime(2024, 1, 2, 3, 4, 5, DateTimeKind.Utc) },
            OrderBy = "c.id desc",
            Top = 5,
            Skip = 10,
            Joins = { new SqlJoin(JoinType.Left, "dbo.Orders o", "o.customer_id = c.id") },
        };

        var rows = await server.Connection().QueryAsync<Customer>("dbo.Customers c", query);

        Assert.Equal("POST", server.Last.Method);
        Assert.Equal("http://h/api/v1/connections/sales/query/dbo.Customers", server.Last.Url);
        Assert.Equal(
            """{"select":"c.id, c.name","filterString":"c.country = @c and c.seen > @since","filterParameters":{"c":"UK","since":"dt(2024-01-02T03:04:05.000)"},"orderBy":"c.id desc","top":5,"skip":10,"mainTableAlias":"c","tablesJoin":[{"joinType":"LeftJoin","tableName":"dbo.Orders","tableAlias":"o","joinCondition":"o.customer_id = c.id"}]}""",
            Compact(server.Last.Json));

        Assert.Equal(2, rows.Count);
        Assert.Equal((1, "Alice", new DateOnly(2001, 2, 3), new DateTime(2024, 1, 15, 10, 30, 0), 10.5m, true),
            (rows[0].Id, rows[0].Name, rows[0].Born!.Value, rows[0].Seen!.Value, rows[0].Amount!.Value, rows[0].IsActive!.Value));
        Assert.Equal(DateTimeKind.Unspecified, rows[0].Seen!.Value.Kind);
        Assert.Null(rows[1].Name);
        Assert.Null(rows[1].Seen);
    }

    [Fact]
    public async Task Query_WithoutOptions_SendsAnEmptyQuery_AndReturnsDictionaries()
    {
        var server = new FakeServer(Table);

        var rows = await server.Connection().QueryAsync("dbo.Customers");

        Assert.Equal("{}", Compact(server.Last.Json));
        Assert.Equal(1L, rows[0]["id"]);
        Assert.Equal("Alice", rows[0]["NAME"]);
        Assert.Equal(new DateTime(2024, 1, 15, 10, 30, 0), rows[0]["seen"]);
        Assert.Equal(10.5m, rows[0]["amount"]);
        Assert.Equal(true, rows[0]["is_active"]);
        Assert.Null(rows[1]["born"]);
    }

    [Fact]
    public async Task TheKey_IsSentAsABearerHeader_AndNowhereElse()
    {
        var server = new FakeServer(Table);
        var connection = server.Connection();

        await connection.QueryAsync("dbo.T");
        await connection.SqlExecuteAsync("select 1");
        await connection.SaveAsync("dbo.T", new[] { new { id = 1 } });
        await connection.DbObjectAsync("dbo.T");
        var listing = new FakeServer(Array.Empty<object>());
        await listing.Client().GetConnectionsAsync();

        Assert.Equal(4, server.Requests.Count);
        Assert.All(server.Requests.Concat(listing.Requests), request =>
        {
            Assert.Equal($"Bearer {FakeServer.Key}", request.Authorization);
            Assert.DoesNotContain(FakeServer.Key, request.Url);
            Assert.DoesNotContain(FakeServer.Key, request.Body ?? "");
        });
    }

    [Fact]
    public async Task NoKey_MeansNoAuthorizationHeader()
    {
        var server = new FakeServer(Table);

        await server.Connection(apiKey: null).QueryAsync("dbo.T");

        Assert.Null(server.Last.Authorization);
    }

    [Fact]
    public async Task Names_AreEncodedInTheRoute()
    {
        var server = new FakeServer(Table);

        await server.Connection("my conn").QueryAsync("dbo.Orders#1");

        Assert.Equal("http://h/api/v1/connections/my%20conn/query/dbo.Orders%231", server.Last.Url);
    }

    [Fact]
    public async Task Save_MapsMethodsToRoutes_AndSendsRowsAsATable()
    {
        var server = new FakeServer(new { inserted = 2, updated = 1, deleted = 0 });
        var connection = server.Connection();
        var items = new object[]
        {
            new { id = 1, name = "A", on = new DateTime(2024, 1, 15, 10, 30, 0, DateTimeKind.Local) },
            new Dictionary<string, object?> { ["id"] = 2, ["amount"] = 1.5m, ["day"] = new DateOnly(2024, 2, 3) },
        };

        var status = await connection.SaveAsync("dbo.T", items);
        await connection.SaveAsync("dbo.T", items, new SaveOptions { Method = SaveMethod.Append });
        await connection.SaveAsync("dbo.T", items, new SaveOptions { Method = SaveMethod.BulkInsert });

        Assert.Equal(new SaveStatus(2, 1, 0), status);
        Assert.Equal(["save/dbo.T", "append/dbo.T", "bulk-insert/dbo.T"], server.Requests.Select(r => r.Route));
        Assert.Equal(
            """{"tableData":{"fieldNames":["id","name","on","amount","day"],"rows":[[1,"A","2024-01-15T10:30:00.000",null,null],[2,null,null,1.5,"2024-02-03"]]}}""",
            Compact(server.Requests[0].Json));
    }

    [Fact]
    public async Task Save_SendsBatches_AndDeletionsOnce()
    {
        var server = new FakeServer(new { inserted = 2, updated = 0, deleted = 1 });
        var sent = new List<int>();

        var status = await server.Connection().SaveAsync("dbo.T", Enumerable.Range(0, 5).Select(id => new { id }), new SaveOptions
        {
            BatchSize = 2,
            PrimaryKeys = ["id"],
            ItemsToDelete = [new { id = 9 }],
            OnBatch = (count, _) => sent.Add(count),
        });

        Assert.Equal([2, 2, 1], server.Requests.Select(r => r.Json.GetProperty("tableData").GetProperty("rows").GetArrayLength()));
        Assert.Equal([true, false, false], server.Requests.Select(r => r.Json.TryGetProperty("itemsToDelete", out _)));
        Assert.All(server.Requests, r => Assert.Equal("""["id"]""", Compact(r.Json.GetProperty("primaryKeys"))));
        Assert.Equal([2, 4, 5], sent);
        Assert.Equal(new SaveStatus(6, 0, 3), status);
    }

    [Fact]
    public async Task Save_OfNothing_SendsNothing()
    {
        var server = new FakeServer();

        Assert.Equal(new SaveStatus(0, 0, 0), await server.Connection().SaveAsync("dbo.T", Array.Empty<object>()));
        Assert.Empty(server.Requests);
    }

    [Fact]
    public async Task Save_UsesTheRowNamingPolicy_BothWays()
    {
        var server = new FakeServer(Table);
        var connection = server.Connection(rowOptions: new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
            PropertyNameCaseInsensitive = true,
        });

        await connection.SaveAsync("dbo.T", new[] { new { CustomerId = 1, IsActive = true } });
        var rows = await connection.QueryAsync<Flags>("dbo.T");

        Assert.Equal("""["customer_id","is_active"]""", Compact(server.Requests[0].Json.GetProperty("tableData").GetProperty("fieldNames")));
        Assert.True(rows[0].IsActive);
    }

    private sealed class Flags
    {
        public bool? IsActive { get; set; }
    }

    [Fact]
    public async Task Update_Delete_AndSaveWithAutoId()
    {
        var server = new FakeServer(new { inserted = 0, updated = 3, deleted = 2, id = 42 });
        var connection = server.Connection();

        Assert.Equal(3, await connection.UpdateDataAsync("dbo.T", new { name = "x" }, "id > @id", new { id = 1 }));
        Assert.Equal(2, await connection.DeleteFromAsync("dbo.T", "on < @d", new Dictionary<string, object?> { ["d"] = new DateOnly(2024, 1, 1) }));
        Assert.Equal(2, await connection.DeleteAsync("dbo.T", [new { id = 7 }]));
        Assert.Equal(42, await connection.SaveWithAutoIdAsync("dbo.T", new { name = "x" }));

        Assert.Equal(["update/dbo.T", "delete/dbo.T", "save/dbo.T", "save-item/dbo.T"], server.Requests.Select(r => r.Route));
        Assert.Equal("""{"updateProperties":{"name":"x"},"filter":{"filterString":"id > @id","filterParameters":{"id":1}}}""", Compact(server.Requests[0].Json));
        Assert.Equal("""{"filterString":"on < @d","filterParameters":{"d":"dt(2024-01-01)"}}""", Compact(server.Requests[1].Json));
        Assert.Equal("""{"itemsToDelete":[{"id":7}]}""", Compact(server.Requests[2].Json));
        Assert.Equal("""{"name":"x"}""", Compact(server.Requests[3].Json));
    }

    [Fact]
    public async Task Execute_PicksProcedureOrText_AndReadsEveryResultSet()
    {
        var server = new FakeServer(new
        {
            table = new { fieldNames = new[] { "n" }, rows = new[] { new[] { 1 } } },
            additionalResultSets = new object[]
            {
                new { table = new { fieldNames = Array.Empty<string>(), rows = Array.Empty<int[]>() } },
                new { table = new { fieldNames = new[] { "m" }, rows = new[] { new[] { 2 } } } },
            },
            message = "done",
            outputParameters = new { total = 5 },
        });
        var connection = server.Connection();

        var first = await connection.SqlExecuteAsync<Dictionary<string, object?>>("dbo.MyProcedure", new { a = 1, ids = new[] { 1, 2 } });
        var result = await connection.SqlExecuteMultipleAsync("select\n1", null, new Dictionary<string, string> { ["total"] = "Output" });
        await connection.SqlExecuteScriptAsync("select 1\nGO\nselect 2");

        Assert.Equal("""{"commandType":"StoredProcedure","sql":"dbo.MyProcedure","params":{"a":1,"ids":[1,2]}}""", Compact(server.Requests[0].Json));
        Assert.Equal("""{"commandType":"Text","sql":"select\n1","paramDirections":{"total":"Output"}}""", Compact(server.Requests[1].Json));
        Assert.Equal("http://h/api/v1/connections/sales/execute-script", server.Requests[2].Url);
        Assert.Equal(1L, first[0]["n"]);
        Assert.Equal(2, result.ResultSets.Count);
        Assert.Equal(2L, result.ResultSets[1].ToRows()[0]["m"]);
        Assert.Equal("done", result.Message);
        Assert.Equal(5, result.OutputParameters["total"].GetInt32());
    }

    [Fact]
    public async Task Script_ReportsBatches()
    {
        var server = new FakeServer(new
        {
            batches = new[]
            {
                new
                {
                    index = 0, iteration = 1, startLine = 1, endLine = 1, status = "failed", elapsedMs = 3,
                    resultSets = new[] { new { table = new { fieldNames = new[] { "n" }, rows = new[] { new[] { 7 } } } } },
                    messages = new[] { new { kind = "error", text = "boom", line = 1, number = 208 } },
                },
            },
            batchCount = 1, succeeded = 0, failed = 1, cancelled = false, elapsedMs = 3,
        });

        var result = await server.Connection().SqlExecuteScriptAsync("select 1");

        Assert.Equal((1, 0, 1), (result.BatchCount, result.Succeeded, result.Failed));
        Assert.Equal(("failed", "boom", 208), (result.Batches[0].Status, result.Batches[0].Messages[0].Text, result.Batches[0].Messages[0].Number));
        Assert.Equal(7L, result.Batches[0].ResultSets[0].Table!.ToRows()[0]["n"]);
    }

    [Fact]
    public async Task Metadata_AndConnections_UseGet()
    {
        var connections = new FakeServer(new[] { new { name = "sales", type = "PostgreSql", description = (string?)null, access = "Write" } });
        var objects = new FakeServer(new[] { new { schemaName = "dbo", objectName = "T", objectType = "Table" } });
        var one = new FakeServer(new
        {
            schemaName = "dbo", objectName = "T", objectType = "Table",
            fields = new[] { new { fieldName = "id", dataType = "int", isNullable = false, isIdentity = true, ordinalPosition = 1 } },
            primaryKeys = new[] { new { name = "PK_T", fieldName = "id" } },
        });

        var list = await connections.Client().GetConnectionsAsync();
        var links = await objects.Connection().DbObjectsAsync();
        var info = await one.Connection().DbObjectAsync("dbo.T", ["fields", "sqlText"]);

        Assert.Equal(("GET", "http://h/api/v1/connections"), (connections.Last.Method, connections.Last.Url));
        Assert.Equal(new ConnectionInfo("sales", "PostgreSql", null, "Write"), list[0]);
        Assert.Equal(("GET", "http://h/api/v1/connections/sales/metadata"), (objects.Last.Method, objects.Last.Url));
        Assert.Equal(("dbo", "T", "Table"), (links[0].SchemaName, links[0].ObjectName, links[0].ObjectType));
        Assert.Equal(("GET", "http://h/api/v1/connections/sales/metadata/dbo.T?include=fields%2CsqlText"), (one.Last.Method, one.Last.Url));
        Assert.Equal(("id", "int", true), (info.Fields![0].FieldName, info.Fields[0].DataType, info.Fields[0].IsIdentity));
        Assert.Equal("id", info.PrimaryKeys![0].FieldName);
        Assert.Null(info.SqlText);
    }

    [Fact]
    public async Task ARefusal_ThrowsWithTheStatusAndTheServersCode()
    {
        var server = new FakeServer(new { title = "Forbidden", status = 403, detail = "You have Read.", code = "access_denied" }, HttpStatusCode.Forbidden);

        var error = await Assert.ThrowsAsync<SqlDataApiException>(() => server.Connection().SaveAsync("dbo.T", new[] { new { id = 1 } }));

        Assert.Equal((403, "access_denied", "You have Read."), (error.Status, error.Code, error.Message));
    }

    [Fact]
    public async Task AReplyThatIsNotAProblemDocument_StillThrows()
    {
        var server = new FakeServer("<html>Bad Gateway</html>", HttpStatusCode.BadGateway);

        var error = await Assert.ThrowsAsync<SqlDataApiException>(() => server.Connection().QueryAsync("dbo.T"));

        Assert.Equal((502, null, "<html>Bad Gateway</html>"), (error.Status, error.Code, error.Message));
    }

    [Fact]
    public async Task AnUnreachableServer_IsAStatusZeroError()
    {
        using var client = new SqlDataApiClient("http://127.0.0.1:9", "k");

        var error = await Assert.ThrowsAsync<SqlDataApiException>(() => client.Connection("c").QueryAsync("dbo.T"));

        Assert.Equal((0, "network_error"), (error.Status, error.Code));
        Assert.IsType<HttpRequestException>(error.InnerException);
    }

    [Theory]
    [InlineData("")]
    [InlineData("ftp://h")]
    [InlineData("file:///etc/passwd")]
    [InlineData("h:5000")]
    [InlineData("/relative")]
    public void OnlyHttpUrls_AreAccepted(string url)
    {
        Assert.ThrowsAny<ArgumentException>(() => new SqlDataApiClient(url, "k"));
    }

    [Fact]
    public void ABaseUrlWithAPath_IsKept()
    {
        var server = new FakeServer(Table);
        var client = new SqlDataApiClient(new HttpClient(server) { BaseAddress = new Uri("https://h/data") });

        _ = client.Connection("c").QueryAsync("t");

        Assert.Equal("https://h/data/api/v1/connections/c/query/t", server.Last.Url);
    }

    [Fact]
    public async Task ValuesThatCannotBeSent_AreRefusedBeforeAnyRequest()
    {
        var server = new FakeServer();
        var connection = server.Connection();

        await Assert.ThrowsAsync<ArgumentException>(() => connection.QueryAsync("dbo.T", new SqlQuery { Filter = "a = @a", Parameters = new { a = new object() } }));
        await Assert.ThrowsAsync<ArgumentException>(() => connection.QueryAsync("dbo.T", new SqlQuery { Parameters = "a=1" }));
        await Assert.ThrowsAsync<ArgumentException>(() => connection.SaveAsync("dbo.T", new[] { 1, 2 }));
        await Assert.ThrowsAsync<ArgumentException>(() => connection.DeleteFromAsync("dbo.T", " "));
        await Assert.ThrowsAsync<ArgumentException>(() => connection.SqlExecuteAsync(""));

        Assert.Empty(server.Requests);
    }
}
