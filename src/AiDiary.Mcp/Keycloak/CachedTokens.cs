namespace AiDiary.Mcp.Keycloak;

/// <summary>
/// A cached Keycloak token pair. Keycloak rotates refresh tokens by default,
/// so a fresh pair replaces the cache on every renewal.
/// </summary>
public sealed record CachedTokens(
    string AccessToken,
    string? RefreshToken,
    DateTimeOffset ExpiresAtUtc,
    DateTimeOffset ObtainedAtUtc);