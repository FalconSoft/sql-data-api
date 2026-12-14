using FalconSoft.SqlData.Models;
using FalconSoft.SqlDataApi.Security;
using Microsoft.AspNetCore.Mvc;

namespace FalconSoft.SqlDataApi.Server.Endpoints;

/// <summary>Answer of "save one row": the generated identity value, when the table has one.</summary>
public sealed record SaveItemResult(int? Id);

public static class DataEndpoints
{
    public static void MapDataEndpoints(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("/connections/{connection}").WithTags("Data");

        group.MapGet("/query/{tableOrView}", (string connection, string tableOrView,
                    [FromQuery(Name = "$select")] string? select,
                    [FromQuery(Name = "$filter")] string? filter,
                    [FromQuery(Name = "$orderBy")] string? orderBy,
                    [FromQuery(Name = "$top")] int? top,
                    [FromQuery(Name = "$skip")] int? skip,
                    [FromQuery(Name = "$output")] string? output,
                    Caller caller, SqlDataApiService service, CancellationToken cancellationToken) =>
                service.Query(caller, connection, tableOrView,
                    new QueryInfoRequestObject { Select = Clean(select), FilterString = filter, OrderBy = orderBy, Top = top, Skip = skip },
                    ResultType(output), cancellationToken))
            .WithSummary("Queries a table or view. Read access.");

        group.MapPost("/query/{tableOrView}", (string connection, string tableOrView,
                    [FromBody] QueryInfoRequestObject? body,
                    [FromQuery(Name = "$output")] string? output,
                    Caller caller, SqlDataApiService service, CancellationToken cancellationToken) =>
            {
                body ??= new QueryInfoRequestObject();
                body.Select = Clean(body.Select);
                return service.Query(caller, connection, tableOrView, body, ResultType(output), cancellationToken);
            })
            .WithSummary("Queries a table or view with filter parameters and joins in the body. Read access.");

        group.MapPost("/execute", (string connection, ExecuteDto body,
                    [FromQuery(Name = "$output")] string? output,
                    Caller caller, SqlDataApiService service, CancellationToken cancellationToken) =>
                service.Execute(caller, connection, body, ResultType(output), cancellationToken))
            .WithSummary("Calls a stored procedure (Write access) or runs one SQL statement (Admin access).");

        group.MapPost("/execute-script", (string connection, ExecuteScriptDto body,
                    [FromQuery(Name = "$output")] string? output,
                    Caller caller, SqlDataApiService service, CancellationToken cancellationToken) =>
                service.ExecuteScript(caller, connection, body, ResultType(output), cancellationToken))
            .WithSummary("Runs a script with GO separators batch by batch; batch errors are reported in the result. Admin access.");

        group.MapPost("/save/{table}", (string connection, string table, SaveDataDto body,
                    Caller caller, SqlDataApiService service, CancellationToken cancellationToken) =>
                service.Save(caller, connection, table, body, cancellationToken))
            .WithSummary("Merges rows by key: inserts new ones, updates existing ones, deletes itemsToDelete. Write access.");

        group.MapPost("/append/{table}", (string connection, string table, AppendDataDto body,
                    Caller caller, SqlDataApiService service, CancellationToken cancellationToken) =>
                service.Append(caller, connection, table, body, cancellationToken))
            .WithSummary("Inserts rows. Write access.");

        group.MapPost("/bulk-insert/{table}", (string connection, string table, AppendDataDto body,
                    Caller caller, SqlDataApiService service, CancellationToken cancellationToken) =>
                service.BulkInsert(caller, connection, table, body, cancellationToken))
            .WithSummary("Inserts rows with the database's bulk loader. Write access.");

        group.MapPost("/save-item/{table}", async (string connection, string table, Dictionary<string, object> body,
                    Caller caller, SqlDataApiService service, CancellationToken cancellationToken) =>
                new SaveItemResult(await service.SaveItem(caller, connection, table, body, cancellationToken)))
            .WithSummary("Inserts or updates one row and returns the generated identity value. Write access.");

        group.MapPost("/update/{table}", async (string connection, string table, UpdateTableRequestDto body,
                    Caller caller, SqlDataApiService service, CancellationToken cancellationToken) =>
                new SaveInfo { Updated = await service.Update(caller, connection, table, body, cancellationToken) })
            .WithSummary("Sets columns on the rows that match a filter. Write access.");

        group.MapPost("/delete/{table}", async (string connection, string table, FilterRequestObject body,
                    Caller caller, SqlDataApiService service, CancellationToken cancellationToken) =>
                new SaveInfo { Deleted = await service.Delete(caller, connection, table, body, cancellationToken) })
            .WithSummary("Deletes the rows that match a filter. Write access.");
    }

    private static QueryResult.ResultTypes ResultType(string? output)
    {
        if (string.IsNullOrWhiteSpace(output) || output.Equals("table", StringComparison.OrdinalIgnoreCase))
        {
            return QueryResult.ResultTypes.Table;
        }

        return output.Equals("items", StringComparison.OrdinalIgnoreCase)
            ? QueryResult.ResultTypes.Items
            : throw SqlDataApiException.BadRequest("$output is 'table' or 'items'.");
    }

    private static string? Clean(string? select) => select?.Trim(',', ' ');
}
