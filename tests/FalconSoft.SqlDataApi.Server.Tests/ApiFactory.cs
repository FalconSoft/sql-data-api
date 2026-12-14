using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using FalconSoft.SqlDataApi.Security;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace FalconSoft.SqlDataApi.Server.Tests;

/// <summary>
/// The real server in memory, configured through settings as an operator would. API keys are generated for
/// each run; nothing here is a real credential.
/// </summary>
public sealed class ApiFactory : WebApplicationFactory<Program>
{
    private readonly Dictionary<string, string?> _settings = new();
    private int _keyCount;

    public ApiFactory Set(string key, string? value)
    {
        _settings[$"SqlDataApi:{key}"] = value;
        return this;
    }

    /// <summary>Adds an API key and returns it.</summary>
    public string AddKey(string name, AccessLevel defaultAccess = AccessLevel.None, bool manage = false,
        params (string Connection, AccessLevel Level)[] access)
    {
        var key = ApiKeyAuthenticator.GenerateKey();
        var prefix = $"ApiKeys:{_keyCount++}";
        Set($"{prefix}:Name", name);
        // Alternate between the two ways a key can be configured.
        if (_keyCount % 2 == 0)
        {
            Set($"{prefix}:Key", key);
        }
        else
        {
            Set($"{prefix}:KeyHash", ApiKeyAuthenticator.HashKey(key));
        }

        Set($"{prefix}:DefaultAccess", defaultAccess.ToString());
        Set($"{prefix}:ManageConnections", manage.ToString());
        foreach (var (connection, level) in access)
        {
            Set($"{prefix}:Access:{connection}", level.ToString());
        }

        return key;
    }

    public ApiFactory AddConnection(string name, string type, string connectionString, AccessLevel anonymous = AccessLevel.None)
    {
        Set($"Connections:{name}:Type", type);
        Set($"Connections:{name}:ConnectionString", connectionString);
        Set($"Connections:{name}:AnonymousAccess", anonymous.ToString());
        return this;
    }

    public HttpClient Client(string? apiKey = null)
    {
        var client = CreateClient();
        if (apiKey is not null)
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        }

        return client;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        foreach (var (key, value) in _settings)
        {
            builder.UseSetting(key, value);
        }
    }
}

internal static class HttpExtensions
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static Task<HttpResponseMessage> PostJson(this HttpClient client, string url, object? body) =>
        client.PostAsJsonAsync(url, body, Json);

    public static async Task<JsonElement> ReadJson(this HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(text.Length > 0, $"Empty body, status {(int)response.StatusCode}");
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    /// <summary>The body of a successful answer; a failure shows the server's problem details.</summary>
    public static async Task<JsonElement> Ok(this Task<HttpResponseMessage> pending)
    {
        var response = await pending;
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {text}");
        return text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone();
    }

    /// <summary>Asserts a problem+json answer with the status and code, and returns its detail.</summary>
    public static async Task<string> Problem(this Task<HttpResponseMessage> pending, int status, string code)
    {
        var response = await pending;
        var text = await response.Content.ReadAsStringAsync();
        Assert.True((int)response.StatusCode == status, $"Expected {status}, got {(int)response.StatusCode}: {text}");
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = JsonDocument.Parse(text).RootElement;
        Assert.Equal(status, problem.GetProperty("status").GetInt32());
        Assert.Equal(code, problem.GetProperty("code").GetString());
        return problem.GetProperty("detail").GetString() ?? "";
    }
}
