namespace FalconSoft.SqlDataApi.Client;

/// <summary>A call the server, or the network, refused.</summary>
public sealed class SqlDataApiException : Exception
{
    /// <summary>Creates the exception.</summary>
    public SqlDataApiException(string message, int status, string? code, Exception? innerException = null)
        : base(message, innerException)
    {
        Status = status;
        Code = code;
    }

    /// <summary>The HTTP status; 0 when the server was not reached.</summary>
    public int Status { get; }

    /// <summary>
    /// The server's stable error code: <c>invalid_request</c>, <c>unauthorized</c>, <c>access_denied</c>,
    /// <c>not_found</c>, <c>conflict</c>, <c>database_error</c>, <c>database_unavailable</c>,
    /// <c>internal_error</c>; <c>network_error</c> when the server was not reached.
    /// </summary>
    public string? Code { get; }
}
