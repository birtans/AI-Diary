using System.ComponentModel;
using System.Globalization;
using System.Text;
using AiDiary.Mcp.Api;
using ModelContextProtocol.Server;

namespace AiDiary.Mcp.Tools;

/// <summary>
/// The MCP tool surface: semantic search, listing and full-note reads.
/// Read-only by design (see IDiaryApi). Every method returns formatted text
/// and converts API failures into readable messages, so the calling model can
/// react instead of facing a raw stack trace.
/// </summary>
[McpServerToolType]
public sealed class DiaryTools(IDiaryApi api)
{
    [McpServerTool(Name = "search_notes"), Description(
        "Semantic search over the user's private diary. Meaning-based, not keyword-based: " +
        "describe what you are looking for in natural language. Returns matching notes with " +
        "id, entry date, title, excerpt and similarity score. Pass a returned id to read_note " +
        "to fetch the full entry.")]
    public async Task<string> SearchNotes(
        [Description("What to look for, in natural language.")] string query,
        [Description("Optional earliest entry date, ISO format yyyy-mm-dd.")] string? dateFrom = null,
        [Description("Optional latest entry date, ISO format yyyy-mm-dd.")] string? dateTo = null,
        [Description("Maximum number of notes to return (1-50). Defaults to 8.")] int? limit = null,
        CancellationToken cancellationToken = default)
    {
        if (!TryParseDate(dateFrom, "dateFrom", out var from, out var error))
        {
            return error!;
        }
        if (!TryParseDate(dateTo, "dateTo", out var to, out error))
        {
            return error!;
        }

        try
        {
            var results = await api.SearchAsync(query.Trim(), from, to, limit, cancellationToken);
            return FormatSearchResults(query, results);
        }
        catch (DiaryApiException ex)
        {
            return FormatError(ex);
        }
    }

    [McpServerTool(Name = "list_notes"), Description(
        "Lists the user's diary notes, newest entry date first, with id, title and entry date. " +
        "Use a listed id with read_note to fetch a note's full text.")]
    public async Task<string> ListNotes(
        [Description("Set to true to list trashed notes instead of active ones.")] bool deleted = false,
        [Description("Maximum number of notes to show (1-500). Defaults to 50.")] int? limit = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var notes = await api.ListNotesAsync(deleted, cancellationToken);
            if (notes.Count == 0)
            {
                return deleted ? "The trash is empty." : "No notes yet.";
            }

            var shown = notes.Take(Math.Clamp(limit ?? 50, 1, 500)).ToList();
            var builder = new StringBuilder();
            builder.AppendLine($"{shown.Count} of {notes.Count} note(s){(deleted ? " in the trash" : "")}, newest first:");
            foreach (var note in shown)
            {
                builder.AppendLine($"{note.EntryDate:yyyy-MM-dd} — {note.Title}  (id {note.Id}, v{note.CurrentVersion})");
            }
            if (notes.Count > shown.Count)
            {
                builder.AppendLine($"... {notes.Count - shown.Count} more not shown; raise the limit parameter.");
            }
            return builder.ToString();
        }
        catch (DiaryApiException ex)
        {
            return FormatError(ex);
        }
    }

    [McpServerTool(Name = "read_note"), Description(
        "Reads one diary note in full: a metadata header followed by the decrypted Markdown body. " +
        "Requires the note id (UUID) from list_notes or search_notes.")]
    public async Task<string> ReadNote(
        [Description("The note id (UUID), as returned by search_notes or list_notes.")] string id,
        CancellationToken cancellationToken = default)
    {
        if (!Guid.TryParse(id, out var noteId))
        {
            return $"'{id}' is not a valid note id. Use list_notes or search_notes to find note ids.";
        }

        try
        {
            var (note, body) = await api.ReadNoteAsync(noteId, cancellationToken);
            var builder = new StringBuilder();
            builder.AppendLine($"# {note.Title}");
            builder.AppendLine();
            builder.AppendLine(
                $"Entry date: {note.EntryDate:yyyy-MM-dd} · version {note.CurrentVersion} · " +
                $"origin: {note.Origin} · updated: {note.UpdatedAt.ToUniversalTime():yyyy-MM-dd HH:mm} UTC");
            if (note.Location is { } location)
            {
                var coordinates = $"{location.Lat.ToString("0.####", CultureInfo.InvariantCulture)}, " +
                                  $"{location.Lon.ToString("0.####", CultureInfo.InvariantCulture)}";
                builder.AppendLine(
                    string.IsNullOrWhiteSpace(location.Label)
                        ? $"Location: {coordinates}"
                        : $"Location: {location.Label} ({coordinates})");
            }
            builder.AppendLine();
            builder.Append(body.Length == 0 ? "(empty note)" : body);
            return builder.ToString();
        }
        catch (DiaryApiException ex)
        {
            return FormatError(ex);
        }
    }

    // ---------------------------------------------------------------- helpers

    private static bool TryParseDate(string? value, string paramName, out DateOnly? result, out string? error)
    {
        result = null;
        error = null;
        if (string.IsNullOrWhiteSpace(value))
        {
            return true;
        }
        if (DateOnly.TryParseExact(value.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
        {
            result = parsed;
            return true;
        }
        error = $"Invalid {paramName}: '{value}' is not an ISO date (expected yyyy-mm-dd).";
        return false;
    }

    private static string FormatSearchResults(string query, List<SearchResultItem> results)
    {
        if (results.Count == 0)
        {
            return $"No diary entries matched \"{query}\". Try different wording or widen the date range. " +
                   "Note: recently edited entries stay unindexed until they are saved & indexed, " +
                   "so the newest text may not be searchable yet.";
        }

        var builder = new StringBuilder();
        builder.AppendLine($"{results.Count} result(s) for \"{query}\":");
        var index = 1;
        foreach (var item in results)
        {
            builder.AppendLine();
            builder.AppendLine($"{index}. {item.EntryDate:yyyy-MM-dd} — {item.Title}  [score {item.Score.ToString("0.00", CultureInfo.InvariantCulture)}]");
            builder.AppendLine($"   id: {item.NoteId}");
            if (!string.IsNullOrWhiteSpace(item.Excerpt))
            {
                builder.AppendLine($"   > {item.Excerpt}");
            }
            index++;
        }
        builder.AppendLine();
        builder.Append("Use read_note with a note id to fetch the full entry.");
        return builder.ToString();
    }

    private static string FormatError(DiaryApiException ex)
    {
        var builder = new StringBuilder($"Diary API error ({ex.StatusCode}): {ex.Title}");
        if (ex.Detail is { Length: > 0 } detail)
        {
            builder.Append(' ').Append(detail);
        }
        if (ex.StatusCode is 401 or 403)
        {
            builder.Append(". The Keycloak session is no longer valid — run `ai-diary-mcp login` " +
                         "(or delete the token cache) and retry.");
        }
        return builder.ToString();
    }
}