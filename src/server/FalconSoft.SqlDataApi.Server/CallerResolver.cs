using FalconSoft.SqlDataApi.Security;

namespace FalconSoft.SqlDataApi.Server;

/// <summary>
/// The HTTP side of authentication: reads the API key of a request and asks the service layer who it is.
/// The key travels in a header only (<c>Authorization: Bearer &lt;key&gt;</c> or <c>X-API-Key: &lt;key&gt;</c>),
/// never in the URL, where proxies and logs would keep it.
/// </summary>
public static class CallerResolver
{
    public const string ApiKeyHeader = "X-API-Key";
    private const string BearerPrefix = "Bearer ";

    public static Caller Resolve(IServiceProvider services)
    {
        var context = services.GetRequiredService<IHttpContextAccessor>().HttpContext
            ?? throw new InvalidOperationException("There is no current request.");

        var key = ReadKey(context.Request);
        if (key is null)
        {
            return Caller.Anonymous;
        }

        // A wrong key is refused outright: it never falls back to anonymous access.
        return services.GetRequiredService<ApiKeyAuthenticator>().Authenticate(key)
            ?? throw SqlDataApiException.Unauthorized("The API key is not valid.");
    }

    private static string? ReadKey(HttpRequest request)
    {
        var authorization = request.Headers.Authorization.ToString();
        if (authorization.StartsWith(BearerPrefix, StringComparison.OrdinalIgnoreCase))
        {
            var token = authorization[BearerPrefix.Length..].Trim();
            if (token.Length > 0)
            {
                return token;
            }
        }

        var header = request.Headers[ApiKeyHeader].ToString().Trim();
        return header.Length > 0 ? header : null;
    }
}
