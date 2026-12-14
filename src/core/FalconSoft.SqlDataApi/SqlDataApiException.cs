using System.Data.Common;
using FalconSoft.SqlData.Common;
using FalconSoft.SqlData.Security;

namespace FalconSoft.SqlDataApi;

/// <summary>A refusal by the service layer, with the HTTP-like status a transport answers it with.</summary>
public sealed class SqlDataApiException : Exception
{
    private SqlDataApiException(int status, string code, string message) : base(message)
    {
        Status = status;
        Code = code;
    }

    public int Status { get; }

    /// <summary>A stable machine-readable reason (<c>not_found</c>, <c>access_denied</c>, ...).</summary>
    public string Code { get; }

    public static SqlDataApiException BadRequest(string message) => new(400, ErrorCodes.InvalidRequest, message);

    public static SqlDataApiException Unauthorized(string message) => new(401, ErrorCodes.Unauthorized, message);

    public static SqlDataApiException Forbidden(string message) => new(403, ErrorCodes.AccessDenied, message);

    public static SqlDataApiException NotFound(string message) => new(404, ErrorCodes.NotFound, message);

    public static SqlDataApiException Conflict(string message) => new(409, ErrorCodes.Conflict, message);
}

public static class ErrorCodes
{
    public const string InvalidRequest = "invalid_request";
    public const string Unauthorized = "unauthorized";
    public const string AccessDenied = "access_denied";
    public const string NotFound = "not_found";
    public const string Conflict = "conflict";
    public const string DatabaseError = "database_error";
    public const string DatabaseUnavailable = "database_unavailable";
    public const string Cancelled = "cancelled";
    public const string InternalError = "internal_error";
}

/// <summary>What a transport tells the caller about a failure.</summary>
/// <param name="Status">HTTP-like status.</param>
/// <param name="Code">One of <see cref="ErrorCodes"/>.</param>
/// <param name="Message">Safe to show to the caller.</param>
/// <param name="IsUnexpected">True when the details belong in the server log, not in the answer.</param>
public sealed record ErrorDescription(int Status, string Code, string Message, bool IsUnexpected = false);

/// <summary>
/// The one place that decides how much of an exception a caller gets to see, shared by every transport.
/// A caller sees what they did wrong and what the database said about their SQL; they never see where the
/// database is, how the server reaches it, or a stack trace.
/// </summary>
public static class ErrorMapper
{
    public static ErrorDescription Describe(Exception exception)
    {
        switch (exception)
        {
            case SqlDataApiException e:
                return new ErrorDescription(e.Status, e.Code, e.Message);
            case SqlAccessDeniedException e:
                return new ErrorDescription(403, ErrorCodes.AccessDenied, e.Message);
            case UiFriendlyException e:
                return new ErrorDescription(400, ErrorCodes.InvalidRequest, e.Message);
            case OperationCanceledException:
                return new ErrorDescription(499, ErrorCodes.Cancelled, "The request was cancelled.");
            // The filter / order-by parsers and the providers ("not supported on Sybase") report bad input this way.
            case FormatException or NotSupportedException:
                return new ErrorDescription(400, ErrorCodes.InvalidRequest, exception.Message);
            case DbException e:
                return DescribeDatabaseError(e);
            case TimeoutException:
                return new ErrorDescription(504, ErrorCodes.DatabaseUnavailable, "The database did not answer in time.", IsUnexpected: true);
        }

        return new ErrorDescription(500, ErrorCodes.InternalError, "The server could not process the request.", IsUnexpected: true);
    }

    private static ErrorDescription DescribeDatabaseError(DbException exception)
    {
        // A refusal raised inside a driver callback arrives wrapped in the driver's own exception.
        for (var inner = exception.InnerException; inner is not null; inner = inner.InnerException)
        {
            if (inner is UiFriendlyException or SqlDataApiException)
            {
                return Describe(inner);
            }
        }

        if (!IsReportedByDatabase(exception))
        {
            // Could not connect, login failed, connection dropped: the message names hosts, ports and logins.
            return new ErrorDescription(502, ErrorCodes.DatabaseUnavailable, "The database of this connection could not be reached.", IsUnexpected: true);
        }

        var message = exception.Message;
        if (exception is Microsoft.Data.SqlClient.SqlException { LineNumber: > 0 } sqlServer)
        {
            message = $"Line {sqlServer.LineNumber}: {message}";
        }

        return new ErrorDescription(400, ErrorCodes.DatabaseError, message);
    }

    /// <summary>True for an error the database raised about the statement; false for a failure to talk to it.</summary>
    private static bool IsReportedByDatabase(DbException exception) => exception switch
    {
        // Severity 20 and above ends the connection; login failures (18456 and friends) are severity 14 but
        // come without a server-side statement, which shows as a zero line number and a network / login number.
        Microsoft.Data.SqlClient.SqlException e => e.Class is > 0 and < 20 && !IsSqlServerLoginError(e.Number),
        Npgsql.PostgresException e => !e.SqlState.StartsWith("08", StringComparison.Ordinal) && !e.SqlState.StartsWith("28", StringComparison.Ordinal),
        Npgsql.NpgsqlException => false,
        _ => true,
    };

    private static bool IsSqlServerLoginError(int number) =>
        number is 4060 or 18452 or 18456 or 18470 or 18486 or 18487 or 18488;
}
