using System.Security.Cryptography;
using System.Text;
using AiDiary.Crypto;
using AiDiary.Mcp;
using AiDiary.Mcp.Api;
using AiDiary.Mcp.Keycloak;
using AiDiary.Mcp.Tests.Support;
using Xunit;

namespace AiDiary.Mcp.Tests;

public class DiaryClientTests : IDisposable
{
    private readonly string _directory = TestOptions.NewTempDirectory();

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private static readonly Guid NoteId = Guid.Parse("0199a4f1-3c2e-7b8a-9d10-4e5f6a7b8c9d");

    private (DiaryClient Client, StubHttpMessageHandler Stub) CreateWithValidToken()
    {
        var options = TestOptions.Create(_directory);
        var store = new TokenStore(options);
        store.Save(new CachedTokens(
            "test-token", "rt", DateTimeOffset.UtcNow.AddHours(1), DateTimeOffset.UtcNow));
        var stub = new StubHttpMessageHandler();
        var http = new HttpClient(stub);
        var tokens = new TokenProvider(new OidcClient(http, options), store, () => TextWriter.Null);
        return (new DiaryClient(http, tokens, options), stub);
    }

    [Fact]
    public async Task ListNotes_SendsBearerAndParsesItems()
    {
        var (client, stub) = CreateWithValidToken();
        stub.Enqueue($$"""
            [{"id":"{{NoteId}}","title":"Rain on the canal","entryDate":"2026-09-14","currentVersion":3,
               "deletedAt":null,"origin":"user","needsIndex":false}]
            """);

        var notes = await client.ListNotesAsync();

        Assert.Single(notes);
        Assert.Equal(NoteId, notes[0].Id);
        Assert.Equal("Rain on the canal", notes[0].Title);
        Assert.Equal(new DateOnly(2026, 9, 14), notes[0].EntryDate);
        Assert.Equal(3, notes[0].CurrentVersion);

        Assert.Equal(HttpMethod.Get, stub.Requests[0].Method);
        Assert.Equal("https://api.test/api/notes?deleted=false", stub.Requests[0].RequestUri!.ToString());
        Assert.Equal("Bearer test-token", stub.Requests[0].Headers.Authorization!.ToString());
    }

    [Fact]
    public async Task ListNotes_Trash_PassesDeletedFlag()
    {
        var (client, stub) = CreateWithValidToken();
        stub.Enqueue("[]");

        await client.ListNotesAsync(deleted: true);

        Assert.Equal("https://api.test/api/notes?deleted=true", stub.Requests[0].RequestUri!.ToString());
    }

    [Fact]
    public async Task Search_PostsCamelCasePayloadAndParsesResults()
    {
        var (client, stub) = CreateWithValidToken();
        stub.Enqueue($$"""
            [{"noteId":"{{NoteId}}","entryDate":"2026-09-01","title":"Canal","excerpt":"rain on the water","score":0.62}]
            """);

        var results = await client.SearchAsync("rain", new DateOnly(2026, 1, 1), new DateOnly(2026, 2, 1), 5);

        Assert.Single(results);
        Assert.Equal(0.62, results[0].Score, 3);
        Assert.Equal("Canal", results[0].Title);

        Assert.Equal(HttpMethod.Post, stub.Requests[0].Method);
        Assert.Equal("https://api.test/api/search", stub.Requests[0].RequestUri!.ToString());
        Assert.Contains("\"query\":\"rain\"", stub.RequestBodies[0]);
        Assert.Contains("\"dateFrom\":\"2026-01-01\"", stub.RequestBodies[0]);
        Assert.Contains("\"dateTo\":\"2026-02-01\"", stub.RequestBodies[0]);
        Assert.Contains("\"limit\":5", stub.RequestBodies[0]);
    }

    [Fact]
    public async Task ReadNote_FetchesPresignedWithoutAuth_DecryptsAndStripsFrontmatter()
    {
        var (client, stub) = CreateWithValidToken();
        var dek = RandomNumberGenerator.GetBytes(32);
        var plaintext = $"---\nid: {NoteId}\ntitle: Rain\nentry_date: 2026-09-14\n---\n\nhello body\n";
        var blob = FileEnvelope.Seal(NoteId, 1, dek, Encoding.UTF8.GetBytes(plaintext));
        stub.Enqueue(DetailJson(dek, "https://storage.test/obj.enc?sig=abc"));
        stub.EnqueueBytes(blob);

        var (note, body) = await client.ReadNoteAsync(NoteId);

        Assert.Equal("Rain", note.Title);
        Assert.Equal("https://storage.test/obj.enc?sig=abc", note.PresignedUrl);
        Assert.Equal("hello body\n", body);

        // The API call carries the bearer token; the presigned fetch must not.
        Assert.Equal("Bearer test-token", stub.Requests[0].Headers.Authorization!.ToString());
        Assert.Null(stub.Requests[1].Headers.Authorization);
        Assert.Equal("https://storage.test/obj.enc?sig=abc", stub.Requests[1].RequestUri!.ToString());
    }

    [Fact]
    public async Task ReadNote_NotFound_MapsProblemDetails()
    {
        var (client, stub) = CreateWithValidToken();
        stub.Enqueue(
            """{"type":"urn:ai-diary:error:not-found","title":"Note not found.","status":404}""",
            System.Net.HttpStatusCode.NotFound);

        var ex = await Assert.ThrowsAsync<DiaryApiException>(() => client.ReadNoteAsync(Guid.NewGuid()));

        Assert.Equal(404, ex.StatusCode);
        Assert.Equal("Note not found.", ex.Title);
    }

    [Fact]
    public async Task ReadNote_Unauthorized_MapsStatus()
    {
        var (client, stub) = CreateWithValidToken();
        stub.Enqueue("""{"title":"Authentication required."}""", System.Net.HttpStatusCode.Unauthorized);

        var ex = await Assert.ThrowsAsync<DiaryApiException>(() => client.ReadNoteAsync(NoteId));

        Assert.Equal(401, ex.StatusCode);
    }

    [Fact]
    public async Task ReadNote_GarbageObject_ThrowsDecryptError()
    {
        var (client, stub) = CreateWithValidToken();
        var dek = RandomNumberGenerator.GetBytes(32);
        stub.Enqueue(DetailJson(dek, "https://storage.test/obj.enc"));
        stub.EnqueueBytes(Encoding.UTF8.GetBytes("this is not an envelope"));

        var ex = await Assert.ThrowsAsync<DiaryApiException>(() => client.ReadNoteAsync(NoteId));

        Assert.Equal(500, ex.StatusCode);
        Assert.Contains("Could not decrypt", ex.Message);
    }

    [Fact]
    public async Task ApiError_NonJsonBody_FallsBackToStatusTitle()
    {
        var (client, stub) = CreateWithValidToken();
        stub.Enqueue(_ => new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.BadGateway)
        {
            Content = new StringContent("<html>gateway blew up</html>", Encoding.UTF8, "text/html"),
        });

        var ex = await Assert.ThrowsAsync<DiaryApiException>(() => client.ListNotesAsync());

        Assert.Equal(502, ex.StatusCode);
        Assert.Equal("Request failed (502).", ex.Title);
    }

    private static string DetailJson(byte[] dek, string presignedUrl) => $$"""
        {"id":"{{NoteId}}","title":"Rain","entryDate":"2026-09-14","createdAt":"2026-09-14T20:00:00Z",
         "updatedAt":"2026-09-14T21:00:00Z","timezone":"Europe/Amsterdam","location":null,"currentVersion":1,
         "revision":"cm90","origin":"user","deletedAt":null,"presignedUrl":"{{presignedUrl}}",
         "dek":"{{Convert.ToBase64String(dek)}}","needsIndex":false}
        """;
}