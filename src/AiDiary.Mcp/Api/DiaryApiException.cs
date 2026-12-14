namespace AiDiary.Mcp.Api;

/// <summary>A non-success response from the diary API, with its Problem Details payload.</summary>
public sealed class DiaryApiException(int statusCode, string title, string? detail = null)
    : Exception(detail is { Length: > 0 } ? $"{title} — {detail}" : title)
{
    public int StatusCode { get; } = statusCode;
    public string Title { get; } = title;
    public string? Detail { get; } = detail;
}