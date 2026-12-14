using FalconSoft.SqlDataApi.Connections;
using FalconSoft.SqlDataApi.Security;
using Microsoft.AspNetCore.Mvc;

namespace FalconSoft.SqlDataApi.Server.Endpoints;

public static class ConnectionEndpoints
{
    public static void MapConnectionEndpoints(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("/connections").WithTags("Connections");

        group.MapGet("", (Caller caller, SqlDataApiService service) => service.ListConnections(caller))
            .WithSummary("The connections the API key can use, with its access level on each.");

        group.MapGet("/{connection}", (string connection, Caller caller, SqlDataApiService service) =>
                service.GetConnection(caller, connection))
            .WithSummary("The settings of a connection, without its secrets. Needs a key that manages connections.");

        group.MapPut("/{connection}", (string connection, ConnectionInput body, Caller caller, SqlDataApiService service) =>
                service.SaveConnection(caller, connection, body))
            .WithSummary("Creates or replaces a saved connection. A null password keeps the stored one. Needs a key that manages connections.");

        group.MapDelete("/{connection}", (string connection, Caller caller, SqlDataApiService service) =>
            {
                service.DeleteConnection(caller, connection);
                return Results.NoContent();
            })
            .WithSummary("Deletes a saved connection. Needs a key that manages connections.");

        group.MapPost("/{connection}/test", (string connection, [FromBody] ConnectionInput? body, Caller caller,
                    SqlDataApiService service, CancellationToken cancellationToken) =>
                service.TestConnection(caller, connection, body, cancellationToken))
            .WithSummary("Opens the connection and returns the database time. With a body it tests those settings instead of the saved ones.");
    }
}
