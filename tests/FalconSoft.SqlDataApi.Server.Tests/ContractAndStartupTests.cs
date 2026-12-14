using System.Text.Json;
using System.Text.Json.Nodes;
using FalconSoft.SqlDataApi.Security;

namespace FalconSoft.SqlDataApi.Server.Tests;

public sealed class ContractAndStartupTests
{
    /// <summary>
    /// contracts/openapi.json is what the client SDKs are written against. This fails when the server's API
    /// changes without the contract; run with UPDATE_CONTRACTS=1 to rewrite the file, then review the diff.
    /// </summary>
    [Fact]
    public async Task OpenApiDocument_MatchesTheCheckedInContract()
    {
        using var factory = new ApiFactory();
        var served = await factory.Client().GetStringAsync("/openapi/v1.json");
        var actual = JsonNode.Parse(served)!.ToJsonString(new JsonSerializerOptions { WriteIndented = true }).ReplaceLineEndings("\n") + "\n";
        var path = Path.Combine(RepositoryRoot(), "contracts", "openapi.json");

        if (Environment.GetEnvironmentVariable("UPDATE_CONTRACTS") == "1")
        {
            File.WriteAllText(path, actual);
            return;
        }

        Assert.True(File.Exists(path), "contracts/openapi.json is missing. Run the tests with UPDATE_CONTRACTS=1.");
        var expected = File.ReadAllText(path).ReplaceLineEndings("\n");
        Assert.True(expected == actual, "The API no longer matches contracts/openapi.json. Run the tests with UPDATE_CONTRACTS=1 and review the diff.");
    }

    [Fact]
    public async Task OpenApiDocument_DeclaresTheApiKeyScheme_AndEveryDataRoute()
    {
        using var factory = new ApiFactory();
        var document = JsonDocument.Parse(await factory.Client().GetStringAsync("/openapi/v1.json")).RootElement;
        var paths = document.GetProperty("paths").EnumerateObject().Select(p => p.Name).ToList();

        Assert.Equal("bearer", document.GetProperty("components").GetProperty("securitySchemes").GetProperty("ApiKey").GetProperty("scheme").GetString());
        foreach (var operation in new[] { "query/{tableOrView}", "execute", "execute-script", "save/{table}", "append/{table}", "bulk-insert/{table}", "save-item/{table}", "update/{table}", "delete/{table}", "metadata", "test" })
        {
            Assert.Contains($"/api/v1/connections/{{connection}}/{operation}", paths);
        }
    }

    [Fact]
    public void AWeakApiKey_StopsTheServerFromStarting()
    {
        using var factory = new ApiFactory();
        factory.Set("ApiKeys:0:Name", "weak");
        factory.Set("ApiKeys:0:Key", "changeme");

        var ex = Assert.ThrowsAny<Exception>(() => factory.Client());
        Assert.Contains("weak", Flatten(ex));
    }

    [Fact]
    public void AMalformedEncryptionKey_StopsTheServerFromStarting()
    {
        using var factory = new ApiFactory();
        factory.Set("EncryptionKey", "not-a-key");

        Assert.ThrowsAny<Exception>(() => factory.Client());
    }

    [Fact]
    public async Task AServerWithNoKeysAndNoPublicConnections_RefusesEverything()
    {
        using var factory = new ApiFactory();
        factory.AddConnection("db", "PostgreSql", "Host=db.invalid;Username=u;Password=p");

        await factory.Client().GetAsync("/api/v1/connections").Problem(401, "unauthorized");
        await factory.Client().GetAsync("/api/v1/connections/db/metadata").Problem(401, "unauthorized");
        await factory.Client(ApiKeyAuthenticator.GenerateKey()).GetAsync("/api/v1/connections").Problem(401, "unauthorized");
    }

    private static string Flatten(Exception? ex)
    {
        var text = "";
        for (; ex is not null; ex = ex.InnerException)
        {
            text += ex.Message + "\n";
        }

        return text;
    }

    private static string RepositoryRoot()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "SqlDataApi.slnx")))
            {
                return folder.FullName;
            }
        }

        throw new InvalidOperationException("SqlDataApi.slnx was not found above the test folder.");
    }
}
