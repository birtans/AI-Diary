namespace AiDiary.Mcp;

/// <summary>
/// Environment-driven configuration for the MCP server. Variable names follow
/// the DIARY_* convention of the API, prefixed DIARY_MCP_. Defaults match the
/// local development stack; production overrides are environment variables.
/// </summary>
public sealed record McpOptions
{
    /// <summary>Keycloak base URL, without the realm path.</summary>
    public string KeycloakUrl { get; init; } = "http://localhost:8082";

    public string Realm { get; init; } = "diary";

    /// <summary>
    /// Public OIDC client used for the device authorization grant. The default
    /// reuses the SPA's client so tokens carry exactly the audience and realm
    /// roles the API already accepts.
    /// </summary>
    public string ClientId { get; init; } = "diary-web";

    /// <summary>Base URL of the AI Diary API.</summary>
    public string ApiBaseUrl { get; init; } = "http://localhost:8080";

    /// <summary>Where the cached Keycloak token pair lives.</summary>
    public string TokenFile { get; init; } = DefaultTokenFile;

    /// <summary>Keycloak's OpenID Connect base path for the configured realm.</summary>
    public string RealmBase =>
        $"{KeycloakUrl.TrimEnd('/')}/realms/{Realm}/protocol/openid-connect";

    public static string DefaultTokenFile => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        ".config", "ai-diary-mcp", "token.json");

    public static McpOptions Load() => new()
    {
        KeycloakUrl = Env("DIARY_MCP_KEYCLOAK_URL", "http://localhost:8082"),
        Realm = Env("DIARY_MCP_REALM", "diary"),
        ClientId = Env("DIARY_MCP_CLIENT_ID", "diary-web"),
        ApiBaseUrl = Env("DIARY_MCP_API_URL", "http://localhost:8080"),
        TokenFile = ExpandHome(Env("DIARY_MCP_TOKEN_FILE", DefaultTokenFile)),
    };

    private static string Env(string name, string fallback)
    {
        var value = Environment.GetEnvironmentVariable(name);
        return string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
    }

    private static string ExpandHome(string path) =>
        path.StartsWith("~/", StringComparison.Ordinal)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), path[2..])
            : path;
}