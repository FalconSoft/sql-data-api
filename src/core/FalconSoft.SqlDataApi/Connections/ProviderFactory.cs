using System.Data.Common;
using FalconSoft.SqlData;
using FalconSoft.SqlData.ForPostgreSql;
using FalconSoft.SqlData.ForSqlServer;
using FalconSoft.SqlData.ForSybaseAse;
using FalconSoft.SqlData.Security;

namespace FalconSoft.SqlDataApi.Connections;

/// <summary>Builds connection strings and the per-vendor data / metadata providers of the engine.</summary>
public static class ProviderFactory
{
    public static SqlDataProvider CreateDataProvider(ConnectionDefinition connection, SqlAccessMode accessMode)
    {
        var connectionString = BuildConnectionString(connection);
        SqlDataProvider provider = connection.Type switch
        {
            ConnectionType.SqlServer => new SqlServerDataProvider(connectionString),
            ConnectionType.PostgreSql => new PostgreSqlDataProvider(connectionString),
            ConnectionType.SybaseAse => new SybaseAseDataProvider(connectionString),
            _ => throw SqlDataApiException.BadRequest($"Connection type {connection.Type} is not supported"),
        };
        provider.AccessMode = accessMode;
        return provider;
    }

    public static ISqlMetadataProvider CreateMetadataProvider(ConnectionDefinition connection)
    {
        var connectionString = BuildConnectionString(connection);
        return connection.Type switch
        {
            ConnectionType.SqlServer => new SqlServerMetadataProvider(connectionString),
            ConnectionType.PostgreSql => new PostgreSqlMetadataProvider(connectionString),
            ConnectionType.SybaseAse => new SybaseAseMetadataProvider(connectionString),
            _ => throw SqlDataApiException.BadRequest($"Connection type {connection.Type} is not supported"),
        };
    }

    /// <summary>
    /// The vendor's connection string: <see cref="ConnectionDefinition.ConnectionString"/> as it is, or one built
    /// from the separate fields with the keys of <see cref="ConnectionDefinition.Options"/> applied last. Nothing
    /// weakens the drivers' defaults: SQL Server connections are encrypted and check the server certificate
    /// unless the options say otherwise.
    /// </summary>
    public static string BuildConnectionString(ConnectionDefinition connection)
    {
        if (!string.IsNullOrWhiteSpace(connection.ConnectionString))
        {
            return connection.ConnectionString;
        }

        if (string.IsNullOrWhiteSpace(connection.Server))
        {
            throw SqlDataApiException.BadRequest("A connection needs a connection string or a server name");
        }

        var (host, port) = SplitHostPort(connection.Server.Trim());
        var options = ParseOptions(connection.Options);
        var hasUser = !string.IsNullOrWhiteSpace(connection.User);
        var builder = new DbConnectionStringBuilder();

        switch (connection.Type)
        {
            case ConnectionType.SqlServer:
                builder["Data Source"] = port is null ? host : $"{host},{port}";
                if (!string.IsNullOrWhiteSpace(connection.Database))
                {
                    builder["Initial Catalog"] = connection.Database.Trim();
                }

                if (options is not null && options.ContainsKey("Authentication"))
                {
                    // Microsoft Entra (managed identity, service principal, ...): the driver gets the token itself;
                    // the user name is an optional account hint and a password only exists for some methods.
                    if (hasUser)
                    {
                        builder["User ID"] = connection.User!.Trim();
                    }

                    if (!string.IsNullOrEmpty(connection.Password))
                    {
                        builder["Password"] = connection.Password;
                    }
                }
                else if (hasUser)
                {
                    builder["User ID"] = connection.User!.Trim();
                    builder["Password"] = connection.Password ?? "";
                }
                else
                {
                    builder["Integrated Security"] = "True";
                }

                break;

            case ConnectionType.PostgreSql:
                RequireUser(connection, hasUser);
                builder["Host"] = host;
                if (port is not null)
                {
                    builder["Port"] = port;
                }

                if (!string.IsNullOrWhiteSpace(connection.Database))
                {
                    builder["Database"] = connection.Database.Trim();
                }

                builder["Username"] = connection.User!.Trim();
                builder["Password"] = connection.Password ?? "";
                break;

            case ConnectionType.SybaseAse:
                RequireUser(connection, hasUser);
                builder["Data Source"] = host;
                if (port is not null)
                {
                    builder["Port"] = port;
                }

                if (!string.IsNullOrWhiteSpace(connection.Database))
                {
                    builder["Database"] = connection.Database.Trim();
                }

                builder["UID"] = connection.User!.Trim();
                builder["PWD"] = connection.Password ?? "";
                break;

            default:
                throw SqlDataApiException.BadRequest($"Connection type {connection.Type} is not supported");
        }

        if (options is not null)
        {
            foreach (string key in options.Keys)
            {
                builder[key] = options[key];
            }
        }

        return builder.ConnectionString;
    }

    /// <summary>A statement that returns the server time, used to test a connection.</summary>
    public static string ServerTimeSql(ConnectionType type) =>
        type == ConnectionType.PostgreSql ? "SELECT NOW()" : "SELECT GETDATE()";

    private static DbConnectionStringBuilder? ParseOptions(string? options)
    {
        if (string.IsNullOrWhiteSpace(options))
        {
            return null;
        }

        try
        {
            return new DbConnectionStringBuilder { ConnectionString = options };
        }
        catch (ArgumentException ex)
        {
            throw SqlDataApiException.BadRequest($"The connection options are not a valid connection string fragment: {ex.Message}");
        }
    }

    private static void RequireUser(ConnectionDefinition connection, bool hasUser)
    {
        if (!hasUser)
        {
            throw SqlDataApiException.BadRequest($"{connection.Type} connections need a user name");
        }
    }

    /// <summary><c>host:5432</c> -> (<c>host</c>, <c>5432</c>); anything else is returned as the host.</summary>
    private static (string Host, string? Port) SplitHostPort(string server)
    {
        var colon = server.LastIndexOf(':');
        if (colon > 0 && colon < server.Length - 1 && server[(colon + 1)..].All(char.IsAsciiDigit))
        {
            return (server[..colon], server[(colon + 1)..]);
        }

        return (server, null);
    }
}
