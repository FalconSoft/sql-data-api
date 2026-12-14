# FalconSoft.SqlDataApi.Client (.NET client)

The .NET client of [SQL Data API](https://github.com/FalconSoft/sql-data-api): query, save and run SQL
against the databases a SQL Data API server exposes, without writing HTTP by hand.

- `net8.0`, no dependencies outside the framework, async throughout.
- The API key travels in the `Authorization` header, never in a URL.
- Works with `IHttpClientFactory`: bring your own `HttpClient` for retries, proxies and logging.

> Version 1 talks to SQL Data API server v1 (`/api/v1`) and is a rewrite: the static, synchronous API of
> 1.0.x on `WebClient` is gone. It does not work with the API that was built into FALCON Data Studio.

## Install

```
dotnet add package FalconSoft.SqlDataApi.Client
```

## Connect

```csharp
using FalconSoft.SqlDataApi.Client;

using var client = new SqlDataApiClient("https://sql-data-api.example.com", Environment.GetEnvironmentVariable("SQLDATAAPI_KEY"));
var sales = client.Connection("sales");

var customers = await sales.QueryAsync<Customer>("dbo.Customers", new SqlQuery
{
    Select = "id, name",
    Filter = "country = @country",
    Parameters = new { country = "UK" },
    Top = 10,
});
```

The client is thread-safe; create one and share it. With dependency injection:

```csharp
services.AddHttpClient("sql-data-api", http => http.BaseAddress = new Uri("https://sql-data-api.example.com"))
    .AddTypedClient(http => new SqlDataApiClient(http, new SqlDataApiClientOptions { ApiKey = configuration["SqlDataApi:Key"] }));
```

What a key may do is decided by the server, per connection:

| Access | Allows |
| --- | --- |
| `Read` | `QueryAsync`, `QueryToTableAsync`, `DbObjectsAsync`, `DbObjectAsync` |
| `Write` | + `SaveAsync`, `SaveWithAutoIdAsync`, `UpdateDataAsync`, `DeleteAsync`, `DeleteFromAsync`, stored procedures |
| `Admin` | + SQL text with `SqlExecute*Async` and `SqlExecuteScriptAsync` |

`client.GetConnectionsAsync()` lists the connections the key can use and the access it has on each.

## Query

```csharp
var totals = await sales.QueryAsync<CustomerTotal>("dbo.Orders o", new SqlQuery
{
    Select = "groupBy|c.name, sum(o.amount) as total",
    Filter = "o.created_on >= @since and c.country = @country",
    Parameters = new { since = new DateOnly(2024, 1, 1), country = "UK" },
    Joins = { new SqlJoin(JoinType.Inner, "dbo.Customers c", "c.id = o.customer_id") },
    OrderBy = "total desc",
    Top = 20,
});
```

- `QueryAsync<T>` maps rows to your type; `QueryAsync` returns `Dictionary<string, object?>` rows;
  `QueryToTableAsync` returns the `SqlTable` (field names, types and rows) as the server sent it.
- Prefix a field with `groupBy|` to group by it in an aggregated query.
- Parameters are a dictionary or any object with one property per parameter.
- Filters, fields and ordering are expressions, not SQL: the server parses them and refuses sub-queries
  and statements. Always pass values as parameters (`@name`), never by building them into the filter.

### Mapping rows to types

Columns are matched to properties by name, ignoring case. For other names use `[JsonPropertyName]`, or
give the client a naming policy that is then used both for reading and for saving:

```csharp
var client = new SqlDataApiClient(url, new SqlDataApiClientOptions
{
    ApiKey = key,
    RowSerializerOptions = new JsonSerializerOptions
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,   // CreatedOn <-> created_on
        PropertyNameCaseInsensitive = true,
    },
});
```

`DateTime` values are wall-clock values: they are sent as they read, whatever their `Kind`, and come
back with `Kind` `Unspecified`. A `DateTimeOffset` parameter is normalised to UTC by the server.

## Save

```csharp
var status = await sales.SaveAsync("dbo.Customers", customers);          // merge by primary key
Console.WriteLine($"{status.Inserted} inserted, {status.Updated} updated");
```

| Call | What it does |
| --- | --- |
| `SaveAsync(table, items)` | Merge: inserts new rows, updates existing ones by primary key |
| `SaveAsync(table, items, new SaveOptions { ItemsToDelete = [new { id = 3 }] })` | The same, and deletes rows by key |
| `SaveAsync(table, items, new SaveOptions { Method = SaveMethod.Append })` | Inserts |
| `SaveAsync(table, items, new SaveOptions { Method = SaveMethod.BulkInsert })` | Inserts with the database's bulk loader |
| `SaveAsync(table, items, new SaveOptions { PrimaryKeys = ["code"] })` | Merge on a table without a primary key |
| `SaveWithAutoIdAsync(table, item)` | Inserts one row and returns the generated identity value |
| `UpdateDataAsync(table, new { status = "closed" }, "id = @id", new { id = 7 })` | Updates the rows a filter selects; returns the count |
| `DeleteAsync(table, [new { id = 7 }])` | Deletes rows by key; returns the count |
| `DeleteFromAsync(table, "created_on < @d", new { d = new DateOnly(2020, 1, 1) })` | Deletes the rows a filter selects; returns the count |

Items are objects or dictionaries. Large lists are sent in batches (`SaveOptions.BatchSize`, 10000 rows by
default); `SaveOptions.OnBatch` reports progress.

## Execute

```csharp
// SQL text needs Admin access
var rows = await sales.SqlExecuteAsync<Order>("select top 10 * from dbo.Orders where country = @c", new { c = "UK" });

// a name without white space is a stored procedure; it needs Write access
var report = await sales.SqlExecuteAsync("dbo.MonthlyReport", new { year = 2024 });

// every result set, the server's message and output parameters
var result = await sales.SqlExecuteMultipleAsync("dbo.Totals", new { year = 2024 },
    new Dictionary<string, string> { ["total"] = "Output" });
var first = result.ResultSets[0].ToList<Total>();
var total = result.OutputParameters["total"].GetDecimal();

// a script, batch by batch (GO separates batches on SQL Server); a failing batch does not throw
var outcome = await sales.SqlExecuteScriptAsync("create table dbo.Notes (id int primary key)\nGO\ninsert into dbo.Notes values (1)");
if (outcome.Failed > 0) { /* look at outcome.Batches[i].Messages */ }
```

## Metadata

```csharp
var objects = await sales.DbObjectsAsync();                                   // tables, views, procedures, functions
var table = await sales.DbObjectAsync("dbo.Customers", ["fields", "primaryKeys"]);   // also foreignKeys, indexes, parameters, sqlText
```

## Errors

A refused call throws `SqlDataApiException` with the HTTP `Status` (0 when the server was not reached)
and the server's `Code`:

```csharp
try
{
    await sales.SaveAsync("dbo.Customers", customers);
}
catch (SqlDataApiException e) when (e.Code == "access_denied")
{
    // e.Status == 403, e.Message == "This needs Write access ..."
}
```

| `Code` | `Status` | Meaning |
| --- | --- | --- |
| `invalid_request` | 400 | The request is malformed, or names something that cannot be used |
| `unauthorized` | 401 | No API key, or a key the server does not know |
| `access_denied` | 403 | The key's access level is too low for this operation |
| `not_found` | 404 | The connection or database object does not exist, or the key has no access to it |
| `conflict` | 409 | The server's configuration does not allow the operation |
| `database_error` | 400 | The database rejected the statement |
| `database_unavailable` | 502, 504 | The server could not reach the database |
| `internal_error` | 500 | An unexpected server error |
| `network_error` | 0 | The server itself could not be reached (`InnerException` has the cause) |

Cancellation and timeouts surface as `OperationCanceledException`, as usual for `HttpClient`.

## Development

```
dotnet test tests/FalconSoft.SqlDataApi.Client.Tests          # unit tests, no server needed
dotnet test tests/FalconSoft.SqlDataApi.Client.Conformance    # the conformance scenario, needs the SQLDATAAPI_* variables
dotnet pack src/FalconSoft.SqlDataApi.Client -c Release
```

The conformance scenario is the one every SQL Data API client has to pass; see
[contracts/README.md](../../contracts/README.md). `contracts/conformance/run.ps1` starts a server and runs it for all clients.

## License

MIT (c) FalconSoft Ltd.
