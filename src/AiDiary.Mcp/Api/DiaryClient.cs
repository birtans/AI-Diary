using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AiDiary.Crypto;
using AiDiary.Mcp.Keycloak;

namespace AiDiary.Mcp.Api;

/// <summary>
/// HTTP client for the AI Diary API. Every API request carries the Keycloak
/// bearer token; the user scope is derived server-side from the token's sub
/// claim, so there is nothing user-identifying to send here. The presigned
/// object fetch is deliberately made without an Authorization header — the
/// URL signature is that request's only credential.
/// </summary>
public sealed class DiaryClient(HttpClient http, TokenProvider tokens, McpOptions options) : IDiaryApi
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private string Api => options.ApiBaseUrl.TrimEnd('/');

    public async Task<List<NoteListItem>> ListNotesAsync(
        bool deleted = false, CancellationToken cancellationToken = default)
    {
        using var response = await SendAsync(
            HttpMethod.Get, $"{Api}/api/notes?deleted={deleted.ToString().ToLowerInvariant()}",
            content: null, cancellationToken);
        return await ReadAsync<List<NoteListItem>>(response, cancellationToken);
    }

    public async Task<List<SearchResultItem>> SearchAsync(
        string query,
        DateOnly? dateFrom = null,
        DateOnly? dateTo = null,
        int? limit = null,
        CancellationToken cancellationToken = default)
    {
        var payload = JsonSerializer.Serialize(
            new SearchPayload(query, dateFrom, dateTo, limit), JsonOptions);
        using var response = await SendAsync(
            HttpMethod.Post, $"{Api}/api/search",
            new StringContent(payload, Encoding.UTF8, "application/json"),
            cancellationToken);
        return await ReadAsync<List<SearchResultItem>>(response, cancellationToken);
    }

    public async Task<(NoteDetail Note, string Body)> ReadNoteAsync(
        Guid noteId, CancellationToken cancellationToken = default)
    {
        NoteDetail note;
        {
            using var response = await SendAsync(
                HttpMethod.Get, $"{Api}/api/notes/{noteId}", content: null, cancellationToken);
            note = await ReadAsync<NoteDetail>(response, cancellationToken);
        }

        byte[] blob;
        {
            // Presigned URL: never attach the bearer token to this request.
            using var response = await http.GetAsync(
                note.PresignedUrl, HttpCompletionOption.ResponseContentRead, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                throw new DiaryApiException(
                    (int)response.StatusCode, "Could not fetch the encrypted note object from storage.");
            }
            blob = await response.Content.ReadAsByteArrayAsync(cancellationToken);
        }

        byte[] dek;
        try
        {
            dek = Convert.FromBase64String(note.Dek);
        }
        catch (FormatException)
        {
            throw new DiaryApiException(500, "The API returned a malformed data key.");
        }

        byte[] plaintext;
        try
        {
            plaintext = FileEnvelope.Open(blob, dek);
        }
        catch (CryptographicException ex)
        {
            throw new DiaryApiException(500, $"Could not decrypt the note: {ex.Message}");
        }

        var (_, body) = Frontmatter.Split(Encoding.UTF8.GetString(plaintext));
        return (note, body.TrimStart('\r', '\n', ' '));
    }

    private sealed record SearchPayload(string Query, DateOnly? DateFrom, DateOnly? DateTo, int? Limit);

    private async Task<HttpResponseMessage> SendAsync(
        HttpMethod method, string url, HttpContent? content, CancellationToken cancellationToken)
    {
        var token = await tokens.GetAccessTokenAsync(cancellationToken);
        var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (content is not null)
        {
            request.Content = content;
        }
        return await http.SendAsync(request, cancellationToken);
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, CancellationToken cancellationToken)
        where T : class
    {
        if (response.IsSuccessStatusCode)
        {
            return await response.Content.ReadFromJsonAsync<T>(JsonOptions, cancellationToken)
                ?? throw new DiaryApiException((int)response.StatusCode, "The API returned an empty body.");
        }

        var problem = await TryReadProblemAsync(response, cancellationToken);
        var title = problem?.Title is { Length: > 0 }
            ? problem.Title
            : $"Request failed ({(int)response.StatusCode}).";
        throw new DiaryApiException((int)response.StatusCode, title, problem?.Detail);
    }

    private static async Task<ProblemDetailsResponse?> TryReadProblemAsync(
        HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            return await response.Content.ReadFromJsonAsync<ProblemDetailsResponse>(JsonOptions, cancellationToken);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}