namespace AiDiary.Mcp;

/// <summary>
/// Strips the YAML frontmatter the API writes in front of every note body.
/// Mirrors AiDiary.Api.Services.NoteContent.Split: unescapes a guarded leading
/// "---" line, and on any parse failure treats the whole content as body —
/// metadata comes from the API response anyway, so a parse failure must never
/// lose content.
/// </summary>
public static class Frontmatter
{
    public static (string Frontmatter, string Body) Split(string content)
    {
        if (!content.StartsWith("---\n", StringComparison.Ordinal))
        {
            return ("", content);
        }
        var lines = content.Replace("\r\n", "\n").Split('\n');
        for (var i = 1; i < lines.Length; i++)
        {
            if (lines[i].TrimEnd() == "---")
            {
                var frontmatter = string.Join('\n', lines[..(i + 1)]);
                var body = string.Join('\n', lines[(i + 1)..]);
                // Unescape the guarded first line back to a literal "---".
                if (body.StartsWith("\\---", StringComparison.Ordinal))
                {
                    body = body[1..];
                }
                return (frontmatter, body);
            }
        }
        return ("", content);
    }
}