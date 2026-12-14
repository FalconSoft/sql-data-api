using System.Net;
using System.Text;
using System.Text.Json;

namespace FalconSoft.SqlDataApi.Client.Tests;

/// <summary>Records what the client sends and answers with a canned reply.</summary>
internal sealed class FakeServer : HttpMessageHandler
{
    public const string Key = "secret-key";

    private readonly string _reply;
    private readonly HttpStatusCode _status;

    public FakeServer(object? reply = null, HttpStatusCode status = HttpStatusCode.OK)
    {
        _reply = reply as string ?? JsonSerializer.Serialize(reply);
        _status = status;
    }

    public List<Sent> Requests { get; } = [];

    public Sent Last => Requests[^1];

    public SqlDataApiConnection Connection(string name = "sales", string? apiKey = Key, JsonSerializerOptions? rowOptions = null)
        => Client(apiKey, rowOptions).Connection(name);

    public SqlDataApiClient Client(string? apiKey = Key, JsonSerializerOptions? rowOptions = null)
        => new(new HttpClient(this) { BaseAddress = new Uri("http://h/") },
            new SqlDataApiClientOptions { ApiKey = apiKey, RowSerializerOptions = rowOptions });

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        Requests.Add(new Sent(request.Method.Method, request.RequestUri!.AbsoluteUri, request.Headers.Authorization?.ToString(), body));
        return new HttpResponseMessage(_status) { Content = new StringContent(_reply, Encoding.UTF8, "application/json") };
    }

    internal sealed record Sent(string Method, string Url, string? Authorization, string? Body)
    {
        public string Route => Url[(Url.IndexOf("/connections/sales/", StringComparison.Ordinal) + "/connections/sales/".Length)..];

        public JsonElement Json => JsonDocument.Parse(Body!).RootElement;
    }
}
