using FalconSoft.SqlDataApi.Connections;
using FalconSoft.SqlDataApi.Security;

namespace FalconSoft.SqlDataApi;

/// <summary>
/// Everything the service layer is configured with (the <c>SqlDataApi</c> configuration section).
/// Every value can come from a file, an environment variable (<c>SqlDataApi__EncryptionKey</c>) or a secret store.
/// </summary>
public sealed class SqlDataApiOptions
{
    public const string SectionName = "SqlDataApi";

    /// <summary>
    /// Connections defined by the operator, keyed by connection name. They are read-only for the API:
    /// a connection saved through the API cannot take the name of one of these.
    /// </summary>
    public Dictionary<string, ConnectionOptions> Connections { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The JSON file that holds the connections saved through the API. Not set: connections come from the
    /// configuration only and the API cannot create, change or delete any.
    /// </summary>
    public string? ConnectionsFile { get; set; }

    /// <summary>
    /// Base64 32-byte key (<c>openssl rand -base64 32</c>) that encrypts the secrets in
    /// <see cref="ConnectionsFile"/>. Without it the API refuses to store a password or a connection string.
    /// </summary>
    public string? EncryptionKey { get; set; }

    public List<ApiKeyOptions> ApiKeys { get; set; } = [];
}

/// <summary>A connection in the configuration: either <see cref="ConnectionString"/> or the separate fields.</summary>
public sealed class ConnectionOptions
{
    public ConnectionType Type { get; set; } = ConnectionType.SqlServer;

    public string? Description { get; set; }

    /// <summary>A complete connection string of the vendor's driver. When set, the separate fields are ignored.</summary>
    public string? ConnectionString { get; set; }

    /// <summary><c>host</c>, <c>host:port</c> or, for SQL Server, <c>host\instance</c>.</summary>
    public string? Server { get; set; }

    public string? Database { get; set; }

    public string? User { get; set; }

    public string? Password { get; set; }

    /// <summary>Raw <c>key=value;</c> pairs added to the generated connection string; they win over the generated keys.</summary>
    public string? Options { get; set; }

    /// <summary>What a caller without an API key may do. <see cref="AccessLevel.Read"/> at most; higher values are capped.</summary>
    public AccessLevel AnonymousAccess { get; set; } = AccessLevel.None;
}

/// <summary>One API key and what it may do. Give either <see cref="Key"/> or <see cref="KeyHash"/>.</summary>
public sealed class ApiKeyOptions
{
    /// <summary>A label for logs and audit; never the key itself.</summary>
    public string Name { get; set; } = "";

    /// <summary>The key as the client sends it. Keep it in an environment variable or a secret store, not in a file under source control.</summary>
    public string? Key { get; set; }

    /// <summary><c>sha256:&lt;hex&gt;</c> of the key, for configuration files (the server's <c>generate-key</c> command prints both).</summary>
    public string? KeyHash { get; set; }

    /// <summary>The level on every connection that <see cref="Access"/> does not name.</summary>
    public AccessLevel DefaultAccess { get; set; } = AccessLevel.None;

    /// <summary>The level per connection name; an entry here wins over <see cref="DefaultAccess"/>, also when it is lower.</summary>
    public Dictionary<string, AccessLevel> Access { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>May list every connection with its settings and create, change, test and delete the ones in the connections file.</summary>
    public bool ManageConnections { get; set; }
}
