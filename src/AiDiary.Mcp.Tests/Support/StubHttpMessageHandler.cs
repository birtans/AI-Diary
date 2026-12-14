using System.Text;

namespace AiDiary.Mcp.Tests.Support;

/// <summary>
/// An HttpMessageHandler stub that records every request and replays queued
/// responses, so the OIDC and API clients can be tested without a network.
/// </summary>
public sealed class StubHttpMessageHandler : HttpMessageHandler
{
    private readonly Queue<Func<HttpRequestMessage, HttpResponseMessage>> _responses = new();

    public List<HttpRequestMessage> Requests { get; } = [];
    public List<string> RequestBodies { get; } = [];

    public StubHttpMessageHandler Enqueue(string jsonBody, System.Net.HttpStatusCode status = System.Net.HttpStatusCode.OK)
        => Enqueue(_ => new HttpResponseMessage(status)
        {
            Content = new StringContent(jsonBody, Encoding.UTF8, "application/json"),
        });

    public StubHttpMessageHandler EnqueueBytes(byte[] body, System.Net.HttpStatusCode status = System.Net.HttpStatusCode.OK)
        => Enqueue(_ => new HttpResponseMessage(status)
        {
            Content = new ByteArrayContent(body),
        });

    public StubHttpMessageHandler Enqueue(Func<HttpRequestMessage, HttpResponseMessage> responder)
    {
        _responses.Enqueue(responder);
        return this;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        RequestBodies.Add(request.Content is null
            ? ""
            : await request.Content.ReadAsStringAsync(cancellationToken));

        if (_responses.Count == 0)
        {
            throw new InvalidOperationException(
                $"StubHttpMessageHandler: no queued response for {request.Method} {request.RequestUri}");
        }
        return _responses.Dequeue()(request);
    }
}

/// <summary>Test configuration pointing at throwaway paths and fake hosts.</summary>
public static class TestOptions
{
    public static McpOptions Create(string tempDirectory, string apiBaseUrl = "https://api.test") => new()
    {
        KeycloakUrl = "https://kc.test",
        Realm = "diary",
        ClientId = "diary-web",
        ApiBaseUrl = apiBaseUrl,
        TokenFile = Path.Combine(tempDirectory, "token.json"),
    };

    public static string NewTempDirectory()
    {
        var path = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "ai-diary-mcp-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}