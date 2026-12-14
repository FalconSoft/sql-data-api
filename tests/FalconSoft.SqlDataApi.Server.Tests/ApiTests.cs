using System.Net;
using System.Net.Http.Headers;
using System.Text;
using FalconSoft.SqlDataApi.Security;

namespace FalconSoft.SqlDataApi.Server.Tests;

/// <summary>Authentication, authorisation and error answers over HTTP. No database is reached.</summary>
public sealed class ApiTests : IDisposable
{
    private const string Unreachable = "Host=db.invalid;Database=none;Username=nobody;Password=the-db-password;Timeout=3";

    private readonly ApiFactory _factory = new();
    private readonly string _reader;
    private readonly string _writer;
    private readonly string _nobody;

    public ApiTests()
    {
        _factory.AddConnection("sales", "PostgreSql", Unreachable);
        _factory.AddConnection("hr", "PostgreSql", Unreachable);
        _factory.AddConnection("open", "PostgreSql", Unreachable, AccessLevel.Read);
        _reader = _factory.AddKey("reader", AccessLevel.None, false, ("sales", AccessLevel.Read));
        _writer = _factory.AddKey("writer", AccessLevel.Write);
        _nobody = _factory.AddKey("nobody");
    }

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task Health_NeedsNoKey_AndIsNotCached()
    {
        var response = await _factory.Client().GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("ok", (await response.ReadJson()).GetProperty("status").GetString());
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.True(response.Headers.CacheControl?.NoStore);
    }

    [Fact]
    public async Task WithoutAKey_APrivateConnectionAnswers401()
    {
        var response = await _factory.Client().GetAsync("/api/v1/connections/sales/metadata");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("Bearer", response.Headers.WwwAuthenticate.Single().Scheme);
        await Task.FromResult(response).Problem(401, "unauthorized");
    }

    [Fact]
    public async Task AWrongKey_IsRefused_EvenWhereAnonymousReadsAreAllowed()
    {
        var client = _factory.Client("sda_this-key-does-not-exist-anywhere-0000");

        await client.GetAsync("/api/v1/connections").Problem(401, "unauthorized");
        await client.GetAsync("/api/v1/connections/open/metadata").Problem(401, "unauthorized");
    }

    [Fact]
    public async Task TheKey_IsAcceptedInEitherHeader_ButNeverInTheUrl()
    {
        var header = _factory.Client();
        header.DefaultRequestHeaders.Add("X-API-Key", _reader);
        Assert.Equal(HttpStatusCode.OK, (await header.GetAsync("/api/v1/connections")).StatusCode);

        var url = _factory.Client();
        foreach (var name in new[] { "$accessToken", "api_key", "apiKey", "access_token", "key" })
        {
            var response = await url.GetAsync($"/api/v1/connections/sales/metadata?{Uri.EscapeDataString(name)}={_reader}");
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }
    }

    [Fact]
    public async Task Connections_ListOnlyWhatTheKeyCanUse_WithoutServerDetails()
    {
        var response = await _factory.Client(_reader).GetAsync("/api/v1/connections");
        var text = await response.Content.ReadAsStringAsync();
        var list = (await response.ReadJson()).EnumerateArray().ToList();

        Assert.Equal(["open", "sales"], list.Select(c => c.GetProperty("name").GetString()));
        Assert.Equal("Read", list[1].GetProperty("access").GetString());
        Assert.DoesNotContain("db.invalid", text);
        Assert.DoesNotContain("the-db-password", text);
        Assert.DoesNotContain("hr", list.Select(c => c.GetProperty("name").GetString()));
    }

    [Fact]
    public async Task AnonymousCallers_SeeOnlyPublicConnections()
    {
        var list = await _factory.Client().GetAsync("/api/v1/connections").Ok();
        Assert.Equal("open", Assert.Single(list.EnumerateArray()).GetProperty("name").GetString());
    }

    [Fact]
    public async Task AConnectionWithoutAccess_LooksLikeOneThatDoesNotExist()
    {
        var client = _factory.Client(_reader);

        var hidden = await client.GetAsync("/api/v1/connections/hr/metadata").Problem(404, "not_found");
        var missing = await client.GetAsync("/api/v1/connections/nope/metadata").Problem(404, "not_found");

        Assert.Equal(hidden.Replace("hr", "x"), missing.Replace("nope", "x"));
        await _factory.Client(_nobody).GetAsync("/api/v1/connections/sales/metadata").Problem(404, "not_found");
    }

    [Fact]
    public async Task AReadKey_IsForbiddenToWriteOrRunSql()
    {
        var client = _factory.Client(_reader);
        var rows = new { tableData = new { fieldNames = new[] { "id" }, rows = new[] { new object[] { 1 } } } };

        await client.PostJson("/api/v1/connections/sales/save/public.t", rows).Problem(403, "access_denied");
        await client.PostJson("/api/v1/connections/sales/append/public.t", rows).Problem(403, "access_denied");
        await client.PostJson("/api/v1/connections/sales/bulk-insert/public.t", rows).Problem(403, "access_denied");
        await client.PostJson("/api/v1/connections/sales/save-item/public.t", new { id = 1 }).Problem(403, "access_denied");
        await client.PostJson("/api/v1/connections/sales/delete/public.t", new { filterString = "id = 1" }).Problem(403, "access_denied");
        await client.PostJson("/api/v1/connections/sales/update/public.t",
            new { filter = new { filterString = "id = 1" }, updateProperties = new { name = "x" } }).Problem(403, "access_denied");
        await client.PostJson("/api/v1/connections/sales/execute", new { sql = "select 1" }).Problem(403, "access_denied");
        await client.PostJson("/api/v1/connections/sales/execute", new { sql = "public.some_procedure" }).Problem(403, "access_denied");
        await client.PostJson("/api/v1/connections/sales/execute-script", new { sql = "select 1" }).Problem(403, "access_denied");
        await client.DeleteAsync("/api/v1/connections/sales/metadata/public.t").Problem(403, "access_denied");
    }

    [Fact]
    public async Task AWriteKey_IsForbiddenToRunSqlOrChangeTheSchema()
    {
        var client = _factory.Client(_writer);

        await client.PostJson("/api/v1/connections/sales/execute", new { sql = "drop table public.t" }).Problem(403, "access_denied");
        await client.PostJson("/api/v1/connections/sales/execute-script", new { sql = "select 1" }).Problem(403, "access_denied");
        await client.PostJson("/api/v1/connections/sales/metadata/public.v",
            new { objectType = "View", schemaName = "public", objectName = "v", sqlText = "select 1" }).Problem(403, "access_denied");
        await client.PostJson("/api/v1/connections/sales/metadata/public.t/indexes", new { drop = Array.Empty<object>() }).Problem(403, "access_denied");
    }

    [Fact]
    public async Task ManagingConnections_NeedsItsOwnPermission()
    {
        var client = _factory.Client(_writer);

        await client.GetAsync("/api/v1/connections/sales").Problem(403, "access_denied");
        await client.PutAsync("/api/v1/connections/new", Json(new { type = "PostgreSql", server = "h", user = "u" })).Problem(403, "access_denied");
        await client.DeleteAsync("/api/v1/connections/sales").Problem(403, "access_denied");
        await _factory.Client().GetAsync("/api/v1/connections/sales").Problem(401, "unauthorized");
    }

    [Fact]
    public async Task ABodyThatIsNotJson_IsA400Problem()
    {
        var client = _factory.Client(_writer);
        var content = new StringContent("{ not json", Encoding.UTF8, "application/json");

        await client.PostAsync("/api/v1/connections/sales/execute", content).Problem(400, "invalid_request");
    }

    [Fact]
    public async Task InvalidParameters_AreA400Problem()
    {
        var client = _factory.Client(_reader);

        await client.GetAsync("/api/v1/connections/sales/query/public.t?$output=xml").Problem(400, "invalid_request");
        await client.GetAsync("/api/v1/connections/sales/metadata/public.t?include=everything").Problem(400, "invalid_request");
    }

    [Fact]
    public async Task ADatabaseThatCannotBeReached_IsA502_ThatDoesNotSayWhereItIs()
    {
        var client = _factory.Client(_reader);

        var detail = await client.GetAsync("/api/v1/connections/sales/query/public.t").Problem(502, "database_unavailable");
        var test = await client.PostAsync("/api/v1/connections/sales/test", null).Ok();

        Assert.DoesNotContain("db.invalid", detail);
        Assert.False(test.GetProperty("ok").GetBoolean());
        Assert.DoesNotContain("db.invalid", test.GetProperty("error").GetString());
        Assert.DoesNotContain("nobody", test.GetProperty("error").GetString());
    }

    [Fact]
    public async Task UnknownRoutes_Are404()
    {
        Assert.Equal(HttpStatusCode.NotFound, (await _factory.Client(_reader).GetAsync("/api/v1/nothing-here")).StatusCode);
        // The former route prefix is gone.
        Assert.Equal(HttpStatusCode.NotFound, (await _factory.Client(_reader).GetAsync("/sql-data-api/sales/query/public.t")).StatusCode);
    }

    [Fact]
    public async Task CrossOriginRequests_AreNotAllowedByDefault()
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/connections");
        request.Headers.Add("Origin", "https://evil.example");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _reader);

        var response = await _factory.Client().SendAsync(request);

        Assert.False(response.Headers.Contains("Access-Control-Allow-Origin"));
    }

    [Fact]
    public async Task ConfiguredOrigins_AreAllowed_OthersAreNot()
    {
        using var factory = new ApiFactory();
        factory.AddConnection("open", "PostgreSql", Unreachable, AccessLevel.Read);
        factory.Set("Cors:AllowedOrigins:0", "https://app.example");

        async Task<bool> Allowed(string origin)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/connections");
            request.Headers.Add("Origin", origin);
            return (await factory.Client().SendAsync(request)).Headers.Contains("Access-Control-Allow-Origin");
        }

        Assert.True(await Allowed("https://app.example"));
        Assert.False(await Allowed("https://evil.example"));
    }

    private static StringContent Json(object body) =>
        new(System.Text.Json.JsonSerializer.Serialize(body, HttpExtensions.Json), Encoding.UTF8, "application/json");
}
