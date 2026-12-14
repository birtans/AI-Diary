using System.Text.Json;

namespace AiDiary.Mcp.Keycloak;

/// <summary>
/// Persists the cached token pair to a single file. On Unix the file is
/// owner-read/write only, so other local accounts cannot read the bearer
/// token. A missing or corrupt cache means "not signed in", never a crash.
/// </summary>
public sealed class TokenStore(McpOptions options)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public string FilePath => options.TokenFile;

    public CachedTokens? Load()
    {
        try
        {
            if (!File.Exists(FilePath))
            {
                return null;
            }
            return JsonSerializer.Deserialize<CachedTokens>(File.ReadAllText(FilePath), JsonOptions);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public void Save(CachedTokens tokens)
    {
        var directory = System.IO.Path.GetDirectoryName(FilePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }
        File.WriteAllText(FilePath, JsonSerializer.Serialize(tokens, JsonOptions));
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(FilePath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    public void Clear()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                File.Delete(FilePath);
            }
        }
        catch (IOException)
        {
            // Best effort: a cache we cannot delete must not wedge the server.
        }
    }
}