using System.Net;
using System.Text;

namespace VoiceFlow.AI.Tests;

internal sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
{
    public List<RequestRecord> Requests { get; } = new();

    public Func<HttpRequestMessage, HttpResponseMessage> Responder { get; set; } = responder;

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        var body = request.Content is null
            ? null
            : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

        Requests.Add(new RequestRecord(
            request.Method,
            request.RequestUri!.ToString(),
            request.Headers.ToDictionary(
                header => header.Key,
                header => string.Join(",", header.Value),
                StringComparer.OrdinalIgnoreCase),
            body));

        return Responder(request);
    }

    public static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };

    public static StubHttpHandler Responding(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(_ => Json(json, status));
}

internal sealed record RequestRecord(
    HttpMethod Method,
    string Url,
    IReadOnlyDictionary<string, string> Headers,
    string? Body)
{
    public bool HasHeader(string name) => Headers.ContainsKey(name);

    public string Header(string name) => Headers.TryGetValue(name, out var value) ? value : string.Empty;
}
