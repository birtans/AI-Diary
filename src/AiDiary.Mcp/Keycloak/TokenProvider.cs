namespace AiDiary.Mcp.Keycloak;

/// <summary>
/// Hands out a valid Keycloak access token: the cached token while it is
/// fresh, a silent refresh when the access token lapsed but the refresh token
/// lives, and an interactive device-flow sign-in otherwise. All of it behind
/// one semaphore so concurrent tool calls cannot trigger overlapping logins.
/// </summary>
public sealed class TokenProvider(OidcClient oidc, TokenStore store, Func<TextWriter> promptOutput)
{
    /// <summary>Renew the access token this long before it actually expires.</summary>
    private static readonly TimeSpan ExpirySkew = TimeSpan.FromSeconds(60);

    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task<string> GetAccessTokenAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var cached = store.Load();
            if (cached is not null && cached.ExpiresAtUtc - ExpirySkew > DateTimeOffset.UtcNow)
            {
                return cached.AccessToken;
            }

            if (cached?.RefreshToken is { Length: > 0 } refreshToken)
            {
                try
                {
                    var refreshed = await oidc.RefreshAsync(refreshToken, cancellationToken);
                    store.Save(refreshed);
                    return refreshed.AccessToken;
                }
                catch (TokenRefreshException)
                {
                    // The refresh token is dead; fall through to interactive sign-in.
                }
            }

            return (await LoginAsync(cancellationToken)).AccessToken;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Runs the device authorization grant interactively: writes the
    /// verification URI and user code to the prompt output, then polls until
    /// the user finishes signing in on another device.
    /// </summary>
    public async Task<CachedTokens> LoginAsync(CancellationToken cancellationToken = default)
    {
        var output = promptOutput();
        var request = await oidc.RequestDeviceCodeAsync(cancellationToken);

        output.WriteLine();
        output.WriteLine("AI Diary MCP needs a Keycloak sign-in (device flow).");
        output.WriteLine($"  1. Open  {request.VerificationUri}");
        if (request.VerificationUriComplete is { Length: > 0 } complete)
        {
            output.WriteLine($"     or   {complete}");
        }
        output.WriteLine($"  2. Enter code  {request.UserCode}");
        output.WriteLine("Waiting for sign-in to complete...");
        output.Flush();

        var tokens = await oidc.WaitForTokensAsync(
            request, static (timespan, ct) => Task.Delay(timespan, ct), cancellationToken);
        store.Save(tokens);

        output.WriteLine("Sign-in complete — token cached.");
        output.Flush();
        return tokens;
    }
}