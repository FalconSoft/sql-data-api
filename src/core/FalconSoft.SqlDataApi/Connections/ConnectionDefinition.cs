using System.Text.Json.Serialization;
using FalconSoft.SqlDataApi.Security;

namespace FalconSoft.SqlDataApi.Connections;

/// <summary>Database vendors with a provider under <c>src/providers</c>.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ConnectionType>))]
public enum ConnectionType
{
    SqlServer,
    PostgreSql,
    SybaseAse,
}

/// <summary>Where a connection is defined.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ConnectionSource>))]
public enum ConnectionSource
{
    /// <summary>The server's configuration: read-only for the API.</summary>
    Configuration,

    /// <summary>The connections file: managed through the API.</summary>
    Store,
}

/// <summary>
/// One database connection with its secrets in the clear. It never leaves the server: callers get
/// <see cref="ConnectionSummary"/> or <see cref="ConnectionDetails"/>.
/// </summary>
public sealed class ConnectionDefinition
{
    /// <summary>Unique, case-insensitive; part of every data URL.</summary>
    public string Name { get; set; } = "";

    public ConnectionType Type { get; set; } = ConnectionType.SqlServer;

    public string? Description { get; set; }

    /// <summary>A complete connection string of the vendor's driver. When set, the separate fields are ignored.</summary>
    public string? ConnectionString { get; set; }

    /// <summary><c>host</c>, <c>host:port</c> or, for SQL Server, <c>host\instance</c>.</summary>
    public string? Server { get; set; }

    public string? Database { get; set; }

    /// <summary>Empty means integrated authentication, which only SQL Server supports.</summary>
    public string? User { get; set; }

    public string? Password { get; set; }

    /// <summary>Raw <c>key=value;</c> pairs added to the generated connection string; they win over the generated keys.</summary>
    public string? Options { get; set; }

    public AccessLevel AnonymousAccess { get; set; } = AccessLevel.None;

    [JsonIgnore]
    public ConnectionSource Source { get; set; } = ConnectionSource.Store;

    public ConnectionDefinition Clone() => (ConnectionDefinition)MemberwiseClone();
}

/// <summary>What any caller with access learns about a connection: nothing about where the database is.</summary>
public sealed record ConnectionSummary(string Name, ConnectionType Type, string? Description, AccessLevel Access);

/// <summary>A connection as its administrator sees it: the settings, and whether secrets are stored, never the secrets.</summary>
public sealed class ConnectionDetails
{
    public string Name { get; set; } = "";

    public ConnectionType Type { get; set; }

    public string? Description { get; set; }

    public string? Server { get; set; }

    public string? Database { get; set; }

    public string? User { get; set; }

    public string? Options { get; set; }

    public AccessLevel AnonymousAccess { get; set; }

    public bool HasPassword { get; set; }

    /// <summary>True when the connection is one complete connection string (not shown: it contains the password).</summary>
    public bool HasConnectionString { get; set; }

    public ConnectionSource Source { get; set; }

    public static ConnectionDetails From(ConnectionDefinition c) => new()
    {
        Name = c.Name,
        Type = c.Type,
        Description = c.Description,
        Server = c.Server,
        Database = c.Database,
        User = c.User,
        Options = c.Options,
        AnonymousAccess = c.AnonymousAccess,
        HasPassword = !string.IsNullOrEmpty(c.Password),
        HasConnectionString = !string.IsNullOrEmpty(c.ConnectionString),
        Source = c.Source,
    };
}

/// <summary>
/// Body of "save connection". For an existing connection a null <see cref="Password"/> or
/// <see cref="ConnectionString"/> keeps the stored one; an empty string clears it.
/// </summary>
public sealed class ConnectionInput
{
    public ConnectionType Type { get; set; } = ConnectionType.SqlServer;

    public string? Description { get; set; }

    public string? ConnectionString { get; set; }

    public string? Server { get; set; }

    public string? Database { get; set; }

    public string? User { get; set; }

    public string? Password { get; set; }

    public string? Options { get; set; }

    public AccessLevel AnonymousAccess { get; set; } = AccessLevel.None;
}

/// <summary>Result of "test connection".</summary>
public sealed record ConnectionTestResult(bool Ok, DateTime? ServerTime, string? Error);
