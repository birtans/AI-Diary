using System.Text.Json;
using System.Text.Json.Serialization;

namespace AiDiary.Mcp.Keycloak;

/// <summary>A Keycloak OIDC endpoint refused or failed the request.</summary>
public class OidcException(string error, string message) : Exception(message)
{
    public string Error { get; } = error;
}

/// <summary>
/// The stored refresh token is no longer valid (expired, revoked, or already
/// rotated). The caller should fall back to an interactive sign-in.
/// </summary>
public sealed class TokenRefreshException(string error, string message)
    : OidcException(error, message);

/// <summary>The RFC 8628 device authorization response.</summary>
public sealed record DeviceCodeRequest(
    string DeviceCode,
    string UserCode,
    string VerificationUri,
    string? VerificationUriComplete,
    int ExpiresIn,
    int Interval);

/// <summary>
/// Minimal Keycloak OIDC client: the device authorization grant (RFC 8628) and
/// refresh-token renewal. Deliberately not a full OIDC stack — one realm, two
/// flows, no secret (public client).
/// </summary>
public sealed class OidcClient(HttpClient http, McpOptions options, Func<DateTimeOffset>? utcNow = null)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly Func<DateTimeOffset> _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);

    public async Task<DeviceCodeRequest> RequestDeviceCodeAsync(CancellationToken cancellationToken = default)
    {
        var (status, body) = await PostFormAsync(
            $"{options.RealmBase}/auth/device", cancellationToken,
            ("client_id", options.ClientId));

        var response = Deserialize<DeviceCodeResponse>(body);
        if (status is < 200 or >= 300 || response is null)
        {
            throw new OidcException(
                response?.Error ?? $"http_{status}",
                response?.ErrorDescription
                    ?? $"Keycloak rejected the device code request (HTTP {status}).");
        }

        return new DeviceCodeRequest(
            response.DeviceCode,
            response.UserCode,
            response.VerificationUri,
            response.VerificationUriComplete,
            response.ExpiresIn > 0 ? response.ExpiresIn : 300,
            response.Interval > 0 ? response.Interval : 5);
    }

    /// <summary>
    /// Polls the token endpoint until the user completes sign-in. Handles
    /// <c>authorization_pending</c> and <c>slow_down</c> per RFC 8628 and gives
    /// up when the device code's own expiry passes.
    /// </summary>
    public async Task<CachedTokens> WaitForTokensAsync(
        DeviceCodeRequest request,
        Func<TimeSpan, CancellationToken, Task> delay,
        CancellationToken cancellationToken = default)
    {
        var interval = TimeSpan.FromSeconds(Math.Max(request.Interval, 1));
        var deadline = _utcNow().AddSeconds(Math.Max(request.ExpiresIn, 1));

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_utcNow() >= deadline)
            {
                throw new OidcException(
                    "expired_token",
                    "The login code expired before sign-in completed. Run the login again.");
            }

            var (status, body) = await PostFormAsync(
                $"{options.RealmBase}/token", cancellationToken,
                ("grant_type", "device_code"),
                ("device_code", request.DeviceCode),
                ("client_id", options.ClientId));

            var tokens = Deserialize<TokenResponse>(body);
            if (status is >= 200 and < 300 && tokens?.AccessToken is { Length: > 0 } accessToken)
            {
                var now = _utcNow();
                return new CachedTokens(
                    accessToken,
                    tokens.RefreshToken,
                    now.AddSeconds(Math.Max(tokens.ExpiresIn, 0)),
                    now);
            }

            if (tokens?.Error is not { Length: > 0 } error)
            {
                throw new OidcException(
                    $"http_{status}",
                    $"Keycloak returned HTTP {status} while waiting for sign-in: {Truncate(body)}");
            }

            switch (error)
            {
                case "authorization_pending":
                    break; // Keep polling at the current interval.
                case "slow_down":
                    interval += TimeSpan.FromSeconds(5);
                    break;
                case "expired_token":
                    throw new OidcException(error, "The login code expired. Run the login again.");
                case "access_denied":
                    throw new OidcException(
                        error,
                        tokens.ErrorDescription is { Length: > 0 } description
                            ? $"Sign-in was denied: {description}"
                            : "Sign-in was denied.");
                default:
                    throw new OidcException(
                        error,
                        tokens.ErrorDescription ?? $"Keycloak returned '{error}' while waiting for sign-in.");
            }

            await delay(interval, cancellationToken);
        }
    }

    /// <summary>
    /// Exchanges a refresh token for a fresh pair. Keycloak rotates refresh
    /// tokens, so the returned pair must replace the cached one.
    /// </summary>
    public async Task<CachedTokens> RefreshAsync(string refreshToken, CancellationToken cancellationToken = default)
    {
        var (status, body) = await PostFormAsync(
            $"{options.RealmBase}/token", cancellationToken,
            ("grant_type", "refresh_token"),
            ("refresh_token", refreshToken),
            ("client_id", options.ClientId));

        var tokens = Deserialize<TokenResponse>(body);
        if (status is < 200 or >= 300 || tokens?.AccessToken is not { Length: > 0 } accessToken)
        {
            throw new TokenRefreshException(
                tokens?.Error ?? $"http_{status}",
                $"Token refresh failed: {tokens?.ErrorDescription ?? $"Keycloak returned HTTP {status}."}");
        }

        var now = _utcNow();
        return new CachedTokens(
            accessToken,
            tokens.RefreshToken ?? refreshToken,
            now.AddSeconds(Math.Max(tokens.ExpiresIn, 0)),
            now);
    }

    private async Task<(int Status, string Body)> PostFormAsync(
        string url, CancellationToken cancellationToken, params (string Name, string Value)[] form)
    {
        using var content = new FormUrlEncodedContent(
            form.Select(f => new KeyValuePair<string, string>(f.Name, f.Value)));
        using var response = await http.PostAsync(url, content, cancellationToken);
        return ((int)response.StatusCode, await response.Content.ReadAsStringAsync(cancellationToken));
    }

    private static T? Deserialize<T>(string body)
        where T : class
    {
        try
        {
            return JsonSerializer.Deserialize<T>(body, JsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string Truncate(string value) =>
        value.Length <= 200 ? value : value[..200] + "…";

    private sealed record DeviceCodeResponse(
        [property: JsonPropertyName("device_code")] string DeviceCode,
        [property: JsonPropertyName("user_code")] string UserCode,
        [property: JsonPropertyName("verification_uri")] string VerificationUri,
        [property: JsonPropertyName("verification_uri_complete")] string? VerificationUriComplete,
        [property: JsonPropertyName("expires_in")] int ExpiresIn,
        [property: JsonPropertyName("interval")] int Interval,
        [property: JsonPropertyName("error")] string? Error,
        [property: JsonPropertyName("error_description")] string? ErrorDescription);

    private sealed record TokenResponse(
        [property: JsonPropertyName("access_token")] string? AccessToken,
        [property: JsonPropertyName("refresh_token")] string? RefreshToken,
        [property: JsonPropertyName("expires_in")] int ExpiresIn,
        [property: JsonPropertyName("error")] string? Error,
        [property: JsonPropertyName("error_description")] string? ErrorDescription);
}