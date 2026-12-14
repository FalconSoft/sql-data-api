using Microsoft.AspNetCore.Mvc;

namespace FalconSoft.SqlDataApi.Server;

/// <summary>
/// Answers every failure as RFC 9457 <c>application/problem+json</c> with a stable <c>code</c>. What the caller
/// may read is decided by <see cref="ErrorMapper"/>; the rest goes to the log.
/// </summary>
public sealed class ApiErrorMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<ApiErrorMiddleware> _logger;

    public ApiErrorMiddleware(RequestDelegate next, ILogger<ApiErrorMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await _next(context);
        }
        catch (Exception ex)
        {
            var error = ex is BadHttpRequestException bad
                ? new ErrorDescription(bad.StatusCode, ErrorCodes.InvalidRequest, bad.Message)
                : ErrorMapper.Describe(ex);

            if (error.IsUnexpected)
            {
                _logger.LogError(ex, "{Method} {Path} failed", context.Request.Method, context.Request.Path);
            }

            if (context.Response.HasStarted || context.RequestAborted.IsCancellationRequested)
            {
                return;
            }

            context.Response.Clear();
            if (error.Status == StatusCodes.Status401Unauthorized)
            {
                context.Response.Headers.WWWAuthenticate = "Bearer";
            }

            context.Response.Headers.XContentTypeOptions = "nosniff";
            context.Response.Headers.CacheControl = "no-store";

            var problem = new ProblemDetails
            {
                Status = error.Status,
                Title = Title(error.Status),
                Detail = error.Message,
            };
            problem.Extensions["code"] = error.Code;

            context.Response.StatusCode = error.Status;
            await context.Response.WriteAsJsonAsync(problem, options: null, contentType: "application/problem+json");
        }
    }

    private static string Title(int status) => status switch
    {
        400 => "Bad Request",
        401 => "Unauthorized",
        403 => "Forbidden",
        404 => "Not Found",
        409 => "Conflict",
        499 => "Client Closed Request",
        502 => "Bad Gateway",
        504 => "Gateway Timeout",
        _ => status >= 500 ? "Internal Server Error" : "Error",
    };
}
