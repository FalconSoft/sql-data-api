using System.Data.Common;
using FalconSoft.SqlDataApi.Connections;

namespace FalconSoft.SqlDataApi.Tests;

public class ProviderFactoryTests
{
    private static DbConnectionStringBuilder Build(ConnectionDefinition connection) =>
        new() { ConnectionString = ProviderFactory.BuildConnectionString(connection) };

    [Fact]
    public void ConnectionString_IsUsedAsItIs()
    {
        var connection = new ConnectionDefinition { ConnectionString = "Host=h;Database=d", Server = "ignored" };
        Assert.Equal("Host=h;Database=d", ProviderFactory.BuildConnectionString(connection));
    }

    [Fact]
    public void SqlServer_WithUser_HasNoWeakenedEncryption()
    {
        var built = Build(new ConnectionDefinition
        {
            Type = ConnectionType.SqlServer, Server = "sql.example:1444", Database = "Sales", User = "app", Password = "p;w=d",
        });

        Assert.Equal("sql.example,1444", built["Data Source"]);
        Assert.Equal("Sales", built["Initial Catalog"]);
        Assert.Equal("app", built["User ID"]);
        Assert.Equal("p;w=d", built["Password"]);
        Assert.False(built.ContainsKey("Encrypt"));
        Assert.False(built.ContainsKey("TrustServerCertificate"));
    }

    [Fact]
    public void SqlServer_WithoutUser_IsIntegratedSecurity()
    {
        var built = Build(new ConnectionDefinition { Type = ConnectionType.SqlServer, Server = @"host\instance" });

        Assert.Equal(@"host\instance", built["Data Source"]);
        Assert.Equal("True", built["Integrated Security"]);
        Assert.False(built.ContainsKey("Password"));
    }

    [Fact]
    public void Options_OverrideGeneratedKeys()
    {
        var built = Build(new ConnectionDefinition
        {
            Type = ConnectionType.PostgreSql, Server = "pg:5433", Database = "d", User = "u", Password = "p",
            Options = "SSL Mode=Require;Port=6000",
        });

        Assert.Equal("pg", built["Host"]);
        Assert.Equal("6000", built["Port"]);
        Assert.Equal("Require", built["SSL Mode"]);
    }

    [Theory]
    [InlineData(ConnectionType.PostgreSql)]
    [InlineData(ConnectionType.SybaseAse)]
    public void OtherVendors_NeedAUser(ConnectionType type)
    {
        var ex = Assert.Throws<SqlDataApiException>(() =>
            ProviderFactory.BuildConnectionString(new ConnectionDefinition { Type = type, Server = "h" }));
        Assert.Equal(400, ex.Status);
    }

    [Fact]
    public void NoServerAndNoConnectionString_IsRefused()
    {
        Assert.Throws<SqlDataApiException>(() => ProviderFactory.BuildConnectionString(new ConnectionDefinition()));
    }

    [Fact]
    public void MalformedOptions_AreRefused()
    {
        Assert.Throws<SqlDataApiException>(() => ProviderFactory.BuildConnectionString(
            new ConnectionDefinition { Server = "h", Options = "this is not ; a = = fragment;;=x" }));
    }
}
