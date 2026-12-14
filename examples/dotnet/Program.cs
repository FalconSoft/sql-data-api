// A tour of the .NET client. Needs SQLDATAAPI_URL, SQLDATAAPI_KEY and SQLDATAAPI_CONNECTION.
using System.Text.Json;
using FalconSoft.SqlDataApi.Client;

static string Env(string name) =>
    Environment.GetEnvironmentVariable(name) is { Length: > 0 } value ? value : throw new InvalidOperationException($"Set {name}");

static string Show(object? value) => JsonSerializer.Serialize(value);

var (url, key, connection) = (Env("SQLDATAAPI_URL"), Env("SQLDATAAPI_KEY"), Env("SQLDATAAPI_CONNECTION"));

using var client = new SqlDataApiClient(url, key);
var db = client.Connection(connection);

Console.WriteLine($"connections: {Show(await client.GetConnectionsAsync())}");

// total per customer of one country: fields, join, filter with a parameter, ordering
var totals = await db.QueryAsync<CustomerTotal>("orders o", new SqlQuery
{
    Select = "groupBy|c.name, sum(o.amount) as total",
    Joins = { new SqlJoin(JoinType.Inner, "customers c", "c.id = o.customer_id") },
    Filter = "c.country = @country",
    Parameters = new { country = "UK" },
    OrderBy = "total desc",
});
Console.WriteLine($"totals: {Show(totals)}");

// merge two rows by primary key, change them, delete them
const string inRange = "id >= @from and id <= @to";
var ids = new Dictionary<string, object?> { ["from"] = 9301, ["to"] = 9302 };
Console.WriteLine($"saved: {await db.SaveAsync("customers", new[]
{
    new { id = 9301, name = "Example One", country = "NL", created_on = DateTime.Now },
    new { id = 9302, name = "Example Two", country = "NL", created_on = DateTime.Now },
})}");
Console.WriteLine($"updated: {await db.UpdateDataAsync("customers", new { country = "BE" }, inRange, ids)}");
Console.WriteLine($"now: {Show(await db.QueryAsync("customers", new SqlQuery { Select = "id, name, country, created_on", Filter = inRange, Parameters = ids }))}");
Console.WriteLine($"deleted: {await db.DeleteFromAsync("customers", inRange, ids)}");

// arbitrary SQL needs Admin access
var byCountry = await db.SqlExecuteAsync("select country, count(*) as customers from customers group by country order by country");
Console.WriteLine($"by country: {Show(byCountry)}");

// what a refusal looks like
try
{
    using var anonymous = new SqlDataApiClient(url);
    await anonymous.Connection(connection).QueryAsync("customers");
}
catch (SqlDataApiException e)
{
    Console.WriteLine($"without a key: {e.Status} {e.Code} - {e.Message}");
}

internal sealed record CustomerTotal(string Name, decimal Total);
