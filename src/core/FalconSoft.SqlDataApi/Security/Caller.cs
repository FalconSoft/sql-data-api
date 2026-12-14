using FalconSoft.SqlDataApi.Connections;

namespace FalconSoft.SqlDataApi.Security;

/// <summary>
/// Who a request comes from and what they may do. Every transport (HTTP today, MCP later) turns its own
/// credentials into a caller and passes it to <see cref="SqlDataApiService"/>, which is the only place that
/// decides what is allowed.
/// </summary>
public sealed class Caller
{
    private readonly AccessLevel _defaultAccess;
    private readonly IReadOnlyDictionary<string, AccessLevel> _access;

    private Caller(string name, bool isAnonymous, bool canManageConnections, AccessLevel defaultAccess,
        IReadOnlyDictionary<string, AccessLevel>? access)
    {
        Name = name;
        IsAnonymous = isAnonymous;
        CanManageConnections = canManageConnections;
        _defaultAccess = defaultAccess;
        _access = access ?? new Dictionary<string, AccessLevel>();
    }

    /// <summary>A request without credentials: reaches only connections that allow anonymous reads.</summary>
    public static Caller Anonymous { get; } = new("anonymous", true, false, AccessLevel.None, null);

    /// <summary>The label of the API key (never the key), or "anonymous".</summary>
    public string Name { get; }

    public bool IsAnonymous { get; }

    public bool CanManageConnections { get; }

    public static Caller FromApiKey(ApiKeyOptions key) => new(
        string.IsNullOrWhiteSpace(key.Name) ? "api-key" : key.Name.Trim(),
        isAnonymous: false,
        key.ManageConnections,
        key.DefaultAccess,
        new Dictionary<string, AccessLevel>(key.Access, StringComparer.OrdinalIgnoreCase));

    /// <summary>
    /// A caller that may do everything, for a host that embeds the service for its own single user
    /// (a desktop application). Never hand this to a request that came over the network.
    /// </summary>
    public static Caller Unrestricted(string name) => new(name, false, true, AccessLevel.Admin, null);

    /// <summary>
    /// The caller's level on a connection: the API key's entry for it, else the key's default; never below what
    /// an anonymous caller gets on the same connection.
    /// </summary>
    public AccessLevel GetAccess(ConnectionDefinition connection)
    {
        var anonymous = connection.AnonymousAccess >= AccessLevel.Read ? AccessLevel.Read : AccessLevel.None;
        if (IsAnonymous)
        {
            return anonymous;
        }

        var own = _access.TryGetValue(connection.Name, out var level) ? level : _defaultAccess;
        return own > anonymous ? own : anonymous;
    }
}
