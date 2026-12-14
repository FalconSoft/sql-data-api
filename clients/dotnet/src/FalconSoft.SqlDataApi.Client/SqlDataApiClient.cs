using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace FalconSoft.SqlDataApi.Client;

/// <summary>Options of a <see cref="SqlDataApiClient"/>.</summary>
public sealed class SqlDataApiClientOptions
{
    /// <summary>
    /// The API key. It is sent in the <c>Authorization</c> header, never in a URL.
    /// Leave it out for connections the server opened for anonymous reading.
    /// </summary>
    public string? ApiKey { get; set; }

    /// <summary>
    /// How rows are mapped to and from your types. By default property names are column names, matched
    /// ignoring case; set a naming policy (for example <c>JsonNamingPolicy.SnakeCaseLower</c>) to change that.
    /// </summary>
    public JsonSerializerOptions? RowSerializerOptions { get; set; }
}

/// <summary>
/// A client of one SQL Data API server. It is thread-safe; create one and share it.
/// </summary>
public sealed class SqlDataApiClient : IDisposable
{
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly string? _apiKey;
    private readonly Uri _baseUri;

    /// <summary>Creates a client for the server at <paramref name="baseUrl"/>.</summary>
    public SqlDataApiClient(string baseUrl, string? apiKey = null)
        : this(baseUrl, new SqlDataApiClientOptions { ApiKey = apiKey })
    {
    }

    /// <summary>Creates a client for the server at <paramref name="baseUrl"/>.</summary>
    public SqlDataApiClient(string baseUrl, SqlDataApiClientOptions options)
        : this(new HttpClient(), ownsHttp: true, ParseBaseUrl(baseUrl), options)
    {
    }

    /// <summary>
    /// Creates a client on an <see cref="HttpClient"/> you manage (for example from IHttpClientFactory).
    /// Its <see cref="HttpClient.BaseAddress"/> must be the server's address. It is not disposed with the client.
    /// </summary>
    public SqlDataApiClient(HttpClient httpClient, SqlDataApiClientOptions? options = null)
        : this(
            httpClient ?? throw new ArgumentNullException(nameof(httpClient)),
            ownsHttp: false,
            httpClient.BaseAddress ?? throw new ArgumentException("The HttpClient needs a BaseAddress.", nameof(httpClient)),
            options ?? new SqlDataApiClientOptions())
    {
    }

    private SqlDataApiClient(HttpClient http, bool ownsHttp, Uri baseUri, SqlDataApiClientOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!baseUri.IsAbsoluteUri || (baseUri.Scheme != Uri.UriSchemeHttp && baseUri.Scheme != Uri.UriSchemeHttps))
        {
            throw new ArgumentException("The base URL must be an http:// or https:// URL.");
        }

        _http = http;
        _ownsHttp = ownsHttp;
        _baseUri = new Uri(baseUri.GetLeftPart(UriPartial.Path).TrimEnd('/') + "/");
        _apiKey = string.IsNullOrWhiteSpace(options.ApiKey) ? null : options.ApiKey.Trim();
        RowOptions = Json.ForRows(options.RowSerializerOptions);
    }

    internal JsonSerializerOptions RowOptions { get; }

    /// <summary>The connections the key can use, with the access it has on each.</summary>
    public async Task<IReadOnlyList<ConnectionInfo>> GetConnectionsAsync(CancellationToken cancellationToken = default)
        => await SendAsync<List<ConnectionInfo>>(HttpMethod.Get, "api/v1/connections", null, cancellationToken).ConfigureAwait(false) ?? [];

    /// <summary>The operations of one of the server's connections.</summary>
    public SqlDataApiConnection Connection(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return new SqlDataApiConnection(this, name);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_ownsHttp)
        {
            _http.Dispose();
        }
    }

    internal async Task<T?> SendAsync<T>(HttpMethod method, string path, object? body, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, new Uri(_baseUri, path));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (_apiKey is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);
        }

        if (body is not null)
        {
            request.Content = JsonContent.Create(body, body.GetType(), options: Json.Wire);
        }

        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException e)
        {
            throw new SqlDataApiException($"The server could not be reached: {e.Message}", 0, "network_error", e);
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                throw await ToExceptionAsync(response, cancellationToken).ConfigureAwait(false);
            }

            if (response.Content.Headers.ContentLength == 0)
            {
                return default;
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            return await JsonSerializer.DeserializeAsync<T>(stream, Json.Wire, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task<SqlDataApiException> ToExceptionAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var status = (int)response.StatusCode;
        var text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using var problem = JsonDocument.Parse(text);
            if (problem.RootElement.ValueKind == JsonValueKind.Object)
            {
                var message = Text(problem.RootElement, "detail") ?? Text(problem.RootElement, "message") ?? Text(problem.RootElement, "title");
                return new SqlDataApiException(message ?? $"HTTP {status}", status, Text(problem.RootElement, "code"));
            }
        }
        catch (JsonException)
        {
            // not a problem document: a proxy or a gateway answered
        }

        text = text.Trim();
        return new SqlDataApiException(text.Length == 0 ? $"HTTP {status}" : text[..Math.Min(text.Length, 500)], status, null);

        static string? Text(JsonElement element, string name)
            => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }

    private static Uri ParseBaseUrl(string baseUrl)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(baseUrl);
        return Uri.TryCreate(baseUrl.Trim(), UriKind.Absolute, out var uri)
            ? uri
            : throw new ArgumentException("The base URL must be an http:// or https:// URL.", nameof(baseUrl));
    }
}
