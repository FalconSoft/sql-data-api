using System.Net;
using System.Net.Http.Json;
using FalconSoft.SqlDataApi.Security;

namespace FalconSoft.SqlDataApi.Server.Tests;

/// <summary>Saving, reading and deleting connections through the API, with the connections file on disk.</summary>
public sealed class ConnectionManagementTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "sql-data-api-tests-" + Guid.NewGuid().ToString("N"));
    private readonly ApiFactory _factory = new();
    private readonly string _manager;
    private readonly string _reader;

    public ConnectionManagementTests()
    {
        Directory.CreateDirectory(_folder);
        _factory.Set("ConnectionsFile", FilePath);
        _factory.Set("EncryptionKey", SecretProtector.GenerateKey());
        _factory.AddConnection("fixed", "PostgreSql", "Host=db.invalid;Username=u;Password=fixed-password");
        _manager = _factory.AddKey("manager", AccessLevel.None, manage: true);
        _reader = _factory.AddKey("reader", AccessLevel.Read);
    }

    private string FilePath => Path.Combine(_folder, "connections.json");

    public void Dispose()
    {
        _factory.Dispose();
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private static object Definition(string? password = "saved-password") => new
    {
        type = "PostgreSql", server = "pg.internal:5432", database = "sales", user = "app", password, description = "Sales",
    };

    [Fact]
    public async Task ASavedConnection_IsEncryptedOnDisk_AndItsPasswordIsNeverReturned()
    {
        var client = _factory.Client(_manager);

        var saved = await client.PutAsJsonAsync("/api/v1/connections/sales", Definition());
        var savedText = await saved.Content.ReadAsStringAsync();
        var read = await client.GetAsync("/api/v1/connections/sales");
        var readText = await read.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.DoesNotContain("saved-password", savedText);
        Assert.DoesNotContain("saved-password", readText);
        Assert.True((await read.ReadJson()).GetProperty("hasPassword").GetBoolean());
        Assert.Equal("pg.internal:5432", (await read.ReadJson()).GetProperty("server").GetString());

        var onDisk = File.ReadAllText(FilePath);
        Assert.DoesNotContain("saved-password", onDisk);
        Assert.Contains("enc:v1:", onDisk);
    }

    [Fact]
    public async Task ASavedConnection_IsUsableByKeysWithAccess_AndListedWithoutDetails()
    {
        await _factory.Client(_manager).PutAsJsonAsync("/api/v1/connections/sales", Definition());

        var list = await _factory.Client(_reader).GetAsync("/api/v1/connections");
        var text = await list.Content.ReadAsStringAsync();

        Assert.Contains("sales", (await list.ReadJson()).EnumerateArray().Select(c => c.GetProperty("name").GetString()));
        Assert.DoesNotContain("pg.internal", text);
        await _factory.Client(_reader).GetAsync("/api/v1/connections/sales").Problem(403, "access_denied");
    }

    [Fact]
    public async Task Delete_RemovesIt_AndASecondDeleteIs404()
    {
        var client = _factory.Client(_manager);
        await client.PutAsJsonAsync("/api/v1/connections/temp", Definition());

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync("/api/v1/connections/temp")).StatusCode);
        await client.DeleteAsync("/api/v1/connections/temp").Problem(404, "not_found");
        await client.GetAsync("/api/v1/connections/temp").Problem(404, "not_found");
    }

    [Fact]
    public async Task AConfiguredConnection_IsReadOnly_AndItsDetailsHideTheConnectionString()
    {
        var client = _factory.Client(_manager);

        var details = await client.GetAsync("/api/v1/connections/fixed");
        var text = await details.Content.ReadAsStringAsync();

        Assert.True((await details.ReadJson()).GetProperty("hasConnectionString").GetBoolean());
        Assert.DoesNotContain("fixed-password", text);
        await client.PutAsJsonAsync("/api/v1/connections/fixed", Definition()).Problem(409, "conflict");
        await client.DeleteAsync("/api/v1/connections/fixed").Problem(409, "conflict");
    }

    [Theory]
    [InlineData("bad%20name")]
    [InlineData("..%2Fescape")]
    [InlineData("-x")]
    public async Task InvalidNames_AreRefused(string name)
    {
        await _factory.Client(_manager).PutAsJsonAsync($"/api/v1/connections/{name}", Definition()).Problem(400, "invalid_request");
        Assert.False(File.Exists(FilePath));
    }

    [Fact]
    public async Task WithoutAnEncryptionKey_APasswordIsNotStored()
    {
        using var factory = new ApiFactory();
        factory.Set("ConnectionsFile", Path.Combine(_folder, "plain.json"));
        var manager = factory.AddKey("manager", manage: true);

        await factory.Client(manager).PutAsJsonAsync("/api/v1/connections/sales", Definition()).Problem(409, "conflict");
        Assert.False(File.Exists(Path.Combine(_folder, "plain.json")));
    }
}
