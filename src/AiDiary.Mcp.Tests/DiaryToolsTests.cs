using AiDiary.Mcp.Api;
using AiDiary.Mcp.Tests.Support;
using AiDiary.Mcp.Tools;
using Xunit;

namespace AiDiary.Mcp.Tests;

public class DiaryToolsTests
{
    private static readonly Guid NoteId = Guid.Parse("0199a4f1-3c2e-7b8a-9d10-4e5f6a7b8c9d");

    private sealed class FakeApi : IDiaryApi
    {
        public List<NoteListItem> Notes { get; set; } = [];
        public List<SearchResultItem> Results { get; set; } = [];
        public (NoteDetail Note, string Body)? Read { get; set; }
        public Exception? SearchError { get; set; }
        public Exception? ListError { get; set; }
        public Exception? ReadError { get; set; }

        public int SearchCalls { get; private set; }
        public int ListCalls { get; private set; }
        public int ReadCalls { get; private set; }
        public string? LastQuery { get; private set; }
        public DateOnly? LastDateFrom { get; private set; }
        public DateOnly? LastDateTo { get; private set; }
        public int? LastLimit { get; private set; }
        public bool LastDeleted { get; private set; }
        public Guid? LastNoteId { get; private set; }

        public Task<List<NoteListItem>> ListNotesAsync(bool deleted = false, CancellationToken cancellationToken = default)
        {
            ListCalls++;
            LastDeleted = deleted;
            return Task.FromResult(ListError is not null ? throw ListError : Notes);
        }

        public Task<List<SearchResultItem>> SearchAsync(
            string query, DateOnly? dateFrom = null, DateOnly? dateTo = null, int? limit = null,
            CancellationToken cancellationToken = default)
        {
            SearchCalls++;
            LastQuery = query;
            LastDateFrom = dateFrom;
            LastDateTo = dateTo;
            LastLimit = limit;
            return Task.FromResult(SearchError is not null ? throw SearchError : Results);
        }

        public Task<(NoteDetail Note, string Body)> ReadNoteAsync(Guid noteId, CancellationToken cancellationToken = default)
        {
            ReadCalls++;
            LastNoteId = noteId;
            if (ReadError is not null)
            {
                throw ReadError;
            }
            return Task.FromResult(Read!.Value);
        }
    }

    private static NoteDetail MakeNote(NoteLocation? location = null) => new(
        Id: NoteId,
        Title: "Rain on the canal",
        EntryDate: new DateOnly(2026, 9, 14),
        CreatedAt: new DateTimeOffset(2026, 9, 14, 20, 0, 0, TimeSpan.Zero),
        UpdatedAt: new DateTimeOffset(2026, 9, 14, 21, 0, 0, TimeSpan.Zero),
        Timezone: "Europe/Amsterdam",
        Location: location,
        CurrentVersion: 3,
        Revision: "rev",
        Origin: "user",
        DeletedAt: null,
        PresignedUrl: "https://storage.test/x",
        Dek: "ZGVr",
        NeedsIndex: false);

    private static SearchResultItem Hit(string title, double score) => new(
        NoteId: NoteId,
        EntryDate: new DateOnly(2026, 9, 14),
        Title: title,
        Excerpt: "rain on the water at dusk",
        Score: score);

    private static NoteListItem Item(string title, string entryDate) => new(
        Id: NoteId,
        Title: title,
        EntryDate: DateOnly.Parse(entryDate),
        CurrentVersion: 1,
        DeletedAt: null,
        Origin: "user",
        NeedsIndex: false);

    [Fact]
    public async Task SearchNotes_FormatsResults()
    {
        var api = new FakeApi { Results = [Hit("Rain on the canal", 0.62), Hit("Canal walk", 0.44)] };
        var tools = new DiaryTools(api);

        var output = await tools.SearchNotes("rain on the canal");

        Assert.Contains("2 result(s)", output);
        Assert.Contains("2026-09-14 — Rain on the canal  [score 0.62]", output);
        Assert.Contains($"id: {NoteId}", output);
        Assert.Contains("> rain on the water at dusk", output);
        Assert.Contains("read_note", output);
        Assert.Equal("rain on the canal", api.LastQuery);
    }

    [Fact]
    public async Task SearchNotes_NoResults_ExplantsAndSuggests()
    {
        var api = new FakeApi { Results = [] };
        var tools = new DiaryTools(api);

        var output = await tools.SearchNotes("nothing here");

        Assert.Contains("No diary entries matched", output);
        Assert.DoesNotContain("read_note with a note id", output);
    }

    [Fact]
    public async Task SearchNotes_InvalidDate_RejectsWithoutCallingApi()
    {
        var api = new FakeApi();
        var tools = new DiaryTools(api);

        var output = await tools.SearchNotes("rain", dateFrom: "14/09/2026");

        Assert.Contains("dateFrom", output);
        Assert.Contains("not an ISO date", output);
        Assert.Equal(0, api.SearchCalls);
    }

    [Fact]
    public async Task SearchNotes_ForwardsParsedDatesAndLimit()
    {
        var api = new FakeApi { Results = [] };
        var tools = new DiaryTools(api);

        await tools.SearchNotes("rain", dateFrom: "2026-01-01", dateTo: "2026-03-01", limit: 4);

        Assert.Equal(new DateOnly(2026, 1, 1), api.LastDateFrom);
        Assert.Equal(new DateOnly(2026, 3, 1), api.LastDateTo);
        Assert.Equal(4, api.LastLimit);
    }

    [Fact]
    public async Task SearchNotes_AuthError_MentionsRelogin()
    {
        var api = new FakeApi { SearchError = new DiaryApiException(401, "Authentication required.") };
        var tools = new DiaryTools(api);

        var output = await tools.SearchNotes("rain");

        Assert.Contains("401", output);
        Assert.Contains("ai-diary-mcp login", output);
    }

    [Fact]
    public async Task ReadNote_InvalidGuid_HintsWithoutCallingApi()
    {
        var api = new FakeApi();
        var tools = new DiaryTools(api);

        var output = await tools.ReadNote("not-a-guid");

        Assert.Contains("not a valid note id", output);
        Assert.Equal(0, api.ReadCalls);
    }

    [Fact]
    public async Task ReadNote_FormatsHeaderBodyAndLocation()
    {
        var api = new FakeApi
        {
            Read = (MakeNote(new NoteLocation(52.1749, 5.0009, "Breukelen")), "Rain\non the canal\n"),
        };
        var tools = new DiaryTools(api);

        var output = await tools.ReadNote(NoteId.ToString());

        Assert.Contains("# Rain on the canal", output);
        Assert.Contains("Entry date: 2026-09-14", output);
        Assert.Contains("version 3", output);
        Assert.Contains("origin: user", output);
        Assert.Contains("updated: 2026-09-14 21:00 UTC", output);
        Assert.Contains("Location: Breukelen (52.1749, 5.0009)", output);
        Assert.Contains("on the canal", output);
        Assert.Equal(NoteId, api.LastNoteId);
    }

    [Fact]
    public async Task ReadNote_EmptyBody_ShowsPlaceholder()
    {
        var api = new FakeApi { Read = (MakeNote(), "") };
        var tools = new DiaryTools(api);

        var output = await tools.ReadNote(NoteId.ToString());

        Assert.Contains("(empty note)", output);
    }

    [Fact]
    public async Task ReadNote_NotFound_ForwardsIdAndFormatsError()
    {
        var api = new FakeApi { ReadError = new DiaryApiException(404, "Note not found.") };
        var tools = new DiaryTools(api);

        var output = await tools.ReadNote(NoteId.ToString());

        Assert.Equal(NoteId, api.LastNoteId);
        Assert.Contains("404", output);
        Assert.Contains("Note not found.", output);
    }

    [Fact]
    public async Task ListNotes_FormatsAndAppliesLimit()
    {
        var api = new FakeApi
        {
            Notes =
            [
                Item("Newest", "2026-09-14"),
                Item("Middle", "2026-09-13"),
                Item("Oldest", "2026-09-12"),
            ],
        };
        var tools = new DiaryTools(api);

        var output = await tools.ListNotes(limit: 2);

        Assert.Contains("2 of 3 note(s)", output);
        Assert.Contains("2026-09-14 — Newest", output);
        Assert.Contains("1 more not shown", output);
        Assert.DoesNotContain("Oldest", output);
    }

    [Fact]
    public async Task ListNotes_EmptyMessages()
    {
        var api = new FakeApi();
        var tools = new DiaryTools(api);

        Assert.Equal("No notes yet.", await tools.ListNotes());

        api.ListError = null;
        Assert.Equal("The trash is empty.", await tools.ListNotes(deleted: true));
        Assert.True(api.LastDeleted);
    }
}