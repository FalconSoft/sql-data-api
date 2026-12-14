using FalconSoft.SqlData.Models;
using FalconSoft.SqlDataApi.Security;

namespace FalconSoft.SqlDataApi.Server.Endpoints;

public static class MetadataEndpoints
{
    public static void MapMetadataEndpoints(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("/connections/{connection}/metadata").WithTags("Metadata");

        group.MapGet("", (string connection, Caller caller, SqlDataApiService service) =>
                service.GetDbObjects(caller, connection))
            .WithSummary("The tables, views, procedures and functions of the connection. Read access.");

        group.MapGet("/{dbObject}", async (string connection, string dbObject, string? include,
                    Caller caller, SqlDataApiService service) =>
            {
                var options = SqlDataApiService.ParseLoadingOptions(include ?? "fields,primaryKeys");
                return await service.GetDbObject(caller, connection, dbObject, options)
                    ?? throw SqlDataApiException.NotFound($"'{dbObject}' does not exist.");
            })
            .WithSummary("One database object. 'include' is a list of fields, primaryKeys, foreignKeys, indexes, parameters, sqlText. Read access.");

        group.MapPost("/{dbObject}", async (string connection, string dbObject, DbObjectInfo body,
                    Caller caller, SqlDataApiService service) =>
            {
                await service.SaveDbObject(caller, connection, dbObject, body);
                return Results.NoContent();
            })
            .WithSummary("Creates or alters a table, view or stored procedure. Admin access.");

        group.MapDelete("/{dbObject}", async (string connection, string dbObject, Caller caller, SqlDataApiService service) =>
            {
                await service.DeleteDbObject(caller, connection, dbObject);
                return Results.NoContent();
            })
            .WithSummary("Drops a database object. Admin access.");

        group.MapGet("/{table}/relationships", (string connection, string table, Caller caller, SqlDataApiService service) =>
                service.GetTableRelationships(caller, connection, table))
            .WithSummary("Every foreign key that references or is referenced by the table. Read access.");

        group.MapPost("/{table}/relationships", async (string connection, string table, TableRelationshipsChanges body,
                    Caller caller, SqlDataApiService service) =>
            {
                await service.SaveTableRelationships(caller, connection, table, body);
                return Results.NoContent();
            })
            .WithSummary("Drops then creates foreign keys in one transaction. Admin access.");

        group.MapGet("/{table}/indexes", (string connection, string table, Caller caller, SqlDataApiService service) =>
                service.GetTableIndexes(caller, connection, table))
            .WithSummary("The primary key, unique keys and indexes of the table. Read access.");

        group.MapPost("/{table}/indexes", async (string connection, string table, TableIndexesChanges body,
                    Caller caller, SqlDataApiService service) =>
            {
                await service.SaveTableIndexes(caller, connection, table, body);
                return Results.NoContent();
            })
            .WithSummary("Drops then creates indexes and unique keys in one transaction. Admin access.");
    }
}
