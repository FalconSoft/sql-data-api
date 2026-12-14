using FalconSoft.SqlDataApi.Connections;
using FalconSoft.SqlDataApi.Security;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace FalconSoft.SqlDataApi.Tests;

internal static class TestSupport
{
    /// <summary>A valid 32-byte key; generated for these tests only.</summary>
    public static readonly string EncryptionKey = SecretProtector.GenerateKey();

    public static IOptions<SqlDataApiOptions> Options(Action<SqlDataApiOptions>? configure = null)
    {
        var options = new SqlDataApiOptions();
        configure?.Invoke(options);
        return Microsoft.Extensions.Options.Options.Create(options);
    }

    public static ConnectionStore Store(IOptions<SqlDataApiOptions> options) =>
        new(options, new SecretProtector(options));

    public static SqlDataApiService Service(IOptions<SqlDataApiOptions> options) =>
        new(Store(options), NullLogger<SqlDataApiService>.Instance);

    public static Caller Key(AccessLevel defaultAccess = AccessLevel.None, bool manage = false, params (string Connection, AccessLevel Level)[] access)
    {
        var key = new ApiKeyOptions { Name = "test", DefaultAccess = defaultAccess, ManageConnections = manage };
        foreach (var (connection, level) in access)
        {
            key.Access[connection] = level;
        }

        return Caller.FromApiKey(key);
    }

    /// <summary>A connection that is never opened: the tests that use it are refused before the database is touched.</summary>
    public static ConnectionOptions Unreachable(AccessLevel anonymous = AccessLevel.None) => new()
    {
        Type = ConnectionType.PostgreSql,
        Server = "db.invalid",
        Database = "none",
        User = "nobody",
        AnonymousAccess = anonymous,
    };
}

/// <summary>A file in a temporary folder of its own, removed with the test.</summary>
internal sealed class TempFile : IDisposable
{
    private readonly string _folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "sql-data-api-tests-" + Guid.NewGuid().ToString("N"));

    public TempFile(string name = "connections.json")
    {
        Directory.CreateDirectory(_folder);
        Path = System.IO.Path.Combine(_folder, name);
    }

    public string Path { get; }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}
