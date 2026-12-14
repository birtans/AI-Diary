namespace AiDiary.Mcp.Api;

// Mirrors of the API contracts (Contracts.cs), deserialized from camelCase
// JSON. Note bodies never appear here: they arrive as ciphertext over a
// presigned URL and are decrypted locally.

public sealed record NoteLocation(double Lat, double Lon, string? Label);

public sealed record NoteListItem(
    Guid Id,
    string Title,
    DateOnly EntryDate,
    int CurrentVersion,
    DateTimeOffset? DeletedAt,
    string Origin,
    bool NeedsIndex);

public sealed record NoteDetail(
    Guid Id,
    string Title,
    DateOnly EntryDate,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    string Timezone,
    NoteLocation? Location,
    int CurrentVersion,
    string Revision,
    string Origin,
    DateTimeOffset? DeletedAt,
    string PresignedUrl,
    string Dek,
    bool NeedsIndex);

public sealed record SearchResultItem(
    Guid NoteId,
    DateOnly EntryDate,
    string Title,
    string Excerpt,
    double Score);

/// <summary>RFC 9457 Problem Details, which the API returns for every error.</summary>
public sealed record ProblemDetailsResponse(
    string? Type,
    string? Title,
    int? Status,
    string? Detail,
    string? Instance);