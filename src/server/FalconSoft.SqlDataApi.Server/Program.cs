using System.Reflection;
using FalconSoft.SqlDataApi;
using FalconSoft.SqlDataApi.Connections;
using FalconSoft.SqlDataApi.Security;
using FalconSoft.SqlDataApi.Server;
using FalconSoft.SqlDataApi.Server.Endpoints;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.Options;

if (CommandLine.TryRun(args))
{
    return;
}

var builder = WebApplication.CreateBuilder(args);

builder.Services.Configure<SqlDataApiOptions>(builder.Configuration.GetSection(SqlDataApiOptions.SectionName));
builder.Services.AddSqlDataApi();

builder.Services.AddHttpContextAccessor();
// The caller of the current request, resolved from its API key; endpoints take it as a parameter.
builder.Services.AddScoped<Caller>(CallerResolver.Resolve);

// A body that cannot be read is an exception (and so a problem+json answer) in every environment.
builder.Services.Configure<RouteHandlerOptions>(options => options.ThrowOnBadRequest = true);
builder.Services.AddOpenApi("v1", OpenApiDocument.Configure);

var allowedOrigins = builder.Configuration.GetSection($"{SqlDataApiOptions.SectionName}:Cors:AllowedOrigins").Get<string[]>() ?? [];
if (allowedOrigins.Length > 0)
{
    builder.Services.AddCors(options => options.AddDefaultPolicy(policy =>
    {
        if (allowedOrigins.Contains("*"))
        {
            policy.AllowAnyOrigin();
        }
        else
        {
            policy.WithOrigins(allowedOrigins);
        }

        policy.AllowAnyMethod().AllowAnyHeader();
    }));
}

var app = builder.Build();

Startup.Validate(app);

app.UseMiddleware<ApiErrorMiddleware>();
app.Use(async (context, next) =>
{
    // Answers are data for a program, never a page, and may hold sensitive rows.
    context.Response.Headers.XContentTypeOptions = "nosniff";
    context.Response.Headers.CacheControl = "no-store";
    await next(context);
});

if (allowedOrigins.Length > 0)
{
    app.UseCors();
}

var version = BuildInfo.Version;
app.MapGet("/", () => new ServerInfo("SQL Data API", version, "/openapi/v1.json")).ExcludeFromDescription();
app.MapGet("/health", () => new HealthStatus("ok", version)).WithTags("Server").WithSummary("Liveness probe; does not touch any database.");
app.MapOpenApi();

var api = app.MapGroup("/api/v1");
api.MapConnectionEndpoints();
api.MapDataEndpoints();
api.MapMetadataEndpoints();

app.Run();

namespace FalconSoft.SqlDataApi.Server
{
    public sealed record ServerInfo(string Name, string Version, string OpenApi);

    public static class BuildInfo
    {
        public static string Version { get; } = ReadVersion();

        private static string ReadVersion()
        {
            var informational = typeof(BuildInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";
            var plus = informational.IndexOf('+');
            return plus >= 0 ? informational[..plus] : informational;
        }
    }

    public sealed record HealthStatus(string Status, string Version);

    internal static class Startup
    {
        /// <summary>Fails the start on configuration the server cannot run safely with, and says what it found.</summary>
        public static void Validate(WebApplication app)
        {
            var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("SqlDataApi.Startup");
            var options = app.Services.GetRequiredService<IOptions<SqlDataApiOptions>>().Value;

            // Each of these throws on a malformed key, hash, connection name or encryption key.
            var protector = app.Services.GetRequiredService<SecretProtector>();
            var authenticator = app.Services.GetRequiredService<ApiKeyAuthenticator>();
            var store = app.Services.GetRequiredService<ConnectionStore>();

            var connections = store.GetAll();
            logger.LogInformation("SQL Data API {Version}: {Connections} connection(s), {Keys} API key(s), connections file {Writable}",
                BuildInfo.Version, connections.Count, authenticator.Count, store.IsWritable ? "enabled" : "not configured");

            if (store.IsWritable && !protector.Enabled)
            {
                logger.LogWarning("{Key} is not set: connections with a password or a connection string cannot be saved through the API.",
                    SecretProtector.ConfigurationKey);
            }

            if (authenticator.Count == 0 && !connections.Any(c => c.AnonymousAccess >= AccessLevel.Read))
            {
                logger.LogWarning("No API key is configured and no connection allows anonymous reads: every request will be refused.");
            }

            foreach (var connection in connections.Where(c => c.AnonymousAccess >= AccessLevel.Read))
            {
                logger.LogWarning("Connection {Connection} can be read without an API key.", connection.Name);
            }

            foreach (var name in options.ApiKeys.SelectMany(k => k.Access.Keys).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!store.IsWritable && connections.All(c => !string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase)))
                {
                    logger.LogWarning("An API key grants access to connection {Connection}, which is not configured.", name);
                }
            }
        }
    }

    /// <summary>Helper commands: <c>sql-data-api generate-key</c>, <c>generate-encryption-key</c>, <c>hash-key</c>, <c>healthcheck</c>.</summary>
    internal static class CommandLine
    {
        public static bool TryRun(string[] args)
        {
            switch (args.FirstOrDefault())
            {
                case "generate-key":
                    var key = ApiKeyAuthenticator.GenerateKey();
                    Console.WriteLine($"Key (give it to the client, shown once): {key}");
                    Console.WriteLine($"KeyHash (for the server configuration):   {ApiKeyAuthenticator.HashKey(key)}");
                    return true;

                case "hash-key":
                    var value = args.Length > 1 ? args[1] : Console.In.ReadLine();
                    if (string.IsNullOrWhiteSpace(value))
                    {
                        Console.Error.WriteLine("Usage: sql-data-api hash-key <key>   (or pipe the key to standard input)");
                        Environment.ExitCode = 1;
                        return true;
                    }

                    Console.WriteLine(ApiKeyAuthenticator.HashKey(value.Trim()));
                    return true;

                case "generate-encryption-key":
                    Console.WriteLine(SecretProtector.GenerateKey());
                    return true;

                case "healthcheck":
                    // For container health checks: the runtime image has no curl or wget.
                    Environment.ExitCode = IsHealthy(args.Length > 1 ? args[1] : DefaultHealthUrl()) ? 0 : 1;
                    return true;

                default:
                    return false;
            }
        }

        private static string DefaultHealthUrl()
        {
            var port = (Environment.GetEnvironmentVariable("ASPNETCORE_HTTP_PORTS") ?? "8080").Split(';', ',')[0].Trim();
            return $"http://127.0.0.1:{port}/health";
        }

        private static bool IsHealthy(string url)
        {
            try
            {
                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
                using var response = http.GetAsync(url).GetAwaiter().GetResult();
                return response.IsSuccessStatusCode;
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or InvalidOperationException or UriFormatException)
            {
                Console.Error.WriteLine($"{url}: {e.Message}");
                return false;
            }
        }
    }
}

public partial class Program;
