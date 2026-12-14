namespace AiDiary.Mcp.Api;

/// <summary>
/// The slice of the diary API the MCP tools need. Read-only by design: the
/// build specification is emphatic that agents propose, never write, and a
/// diary is not the place to experiment with write paths.
/// </summary>
public interface IDiaryApi
{
    Task<List<NoteListItem>> ListNotesAsync(
        bool deleted = false, CancellationToken cancellationToken = default);

    Task<List<SearchResultItem>> SearchAsync(
        string query,
        DateOnly? dateFrom = null,
        DateOnly? dateTo = null,
        int? limit = null,
        CancellationToken cancellationToken = default);

    /// <summary>Fetches a note's ciphertext, decrypts it and strips frontmatter.</summary>
    Task<(NoteDetail Note, string Body)> ReadNoteAsync(
        Guid noteId, CancellationToken cancellationToken = default);
}