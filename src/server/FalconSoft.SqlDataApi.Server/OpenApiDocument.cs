using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace FalconSoft.SqlDataApi.Server;

/// <summary>The OpenAPI document served at <c>/openapi/v1.json</c> and checked in as <c>contracts/openapi.json</c>.</summary>
internal static class OpenApiDocument
{
    private const string SchemeName = "ApiKey";

    public static void Configure(OpenApiOptions options)
    {
        options.AddDocumentTransformer((document, _, _) =>
        {
            document.Info = new OpenApiInfo
            {
                Title = "SQL Data API",
                Version = "v1",
                Description = "Unified database access for applications, developers and AI agents. "
                    + "Send the API key as 'Authorization: Bearer <key>'. Errors are application/problem+json with a 'code'.",
            };
            // The address the document was generated on says nothing about where a server runs.
            document.Servers?.Clear();

            document.Components ??= new OpenApiComponents();
            document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
            document.Components.SecuritySchemes[SchemeName] = new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.Http,
                Scheme = "bearer",
                Description = "An API key of the server.",
            };
            document.Security ??= [];
            document.Security.Add(new OpenApiSecurityRequirement
            {
                [new OpenApiSecuritySchemeReference(SchemeName, document)] = [],
            });
            return Task.CompletedTask;
        });
    }
}
