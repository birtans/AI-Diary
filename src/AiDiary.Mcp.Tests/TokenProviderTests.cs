using AiDiary.Mcp;
using AiDiary.Mcp.Keycloak;
using AiDiary.Mcp.Tests.Support;
using Xunit;

namespace AiDiary.Mcp.Tests;

public class TokenProviderTests : IDisposable
{
    private readonly string _directory = TestOptions.NewTempDirectory();

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private const string DeviceCodeJson = """
        {"device_code":"dc-1","user_code":"WQTR-RKLD","verification_uri":"https://kc.test/device","expires_in":600,"interval":1}
        """;

    private const string TokensJson = """
        {"access_token":"login-at","refresh_token":"login-rt","expires_in":300}
        """;

    private (TokenProvider Provider, TokenStore Store, StubHttpMessageHandler Stub, StringWriter Output) Create()
    {
        var options = TestOptions.Create(_directory);
        var store = new TokenStore(options);
        var stub = new StubHttpMessageHandler();
        var http = new HttpClient(stub);
        var output = new StringWriter();
        var provider = new TokenProvider(new OidcClient(http, options), store, () => output);
        return (provider, store, stub, output);
    }

    [Fact]
    public async Task GetAccessToken_FreshCache_SkipsTheNetwork()
    {
        var (provider, store, stub, _) = Create();
        store.Save(new CachedTokens(
            "cached-at", "cached-rt", DateTimeOffset.UtcNow.AddHours(1), DateTimeOffset.UtcNow));

        var token = await provider.GetAccessTokenAsync();

        Assert.Equal("cached-at", token);
        Assert.Empty(stub.Requests);
    }

    [Fact]
    public async Task GetAccessToken_ExpiredAccessToken_RefreshesSilently()
    {
        var (provider, store, stub, output) = Create();
        store.Save(new CachedTokens(
            "old-at", "old-rt", DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddHours(-1)));
        stub.Enqueue("""{"access_token":"new-at","refresh_token":"new-rt","expires_in":300}""");

        var token = await provider.GetAccessTokenAsync();

        Assert.Equal("new-at", token);
        // Keycloak rotated the refresh token; the cache must hold the new pair.
        Assert.Equal("new-rt", store.Load()!.RefreshToken);
        Assert.Contains("grant_type=refresh_token", stub.RequestBodies[0]);
        Assert.Contains("refresh_token=old-rt", stub.RequestBodies[0]);
        // A silent refresh must not print sign-in instructions.
        Assert.Equal("", output.ToString());
    }

    [Fact]
    public async Task GetAccessToken_AccessTokenWithinSkew_TriesRefresh()
    {
        var (provider, store, stub, _) = Create();
        // 30s left is inside the 60s renewal skew.
        store.Save(new CachedTokens(
            "old-at", "old-rt", DateTimeOffset.UtcNow.AddSeconds(30), DateTimeOffset.UtcNow.AddMinutes(-4)));
        stub.Enqueue("""{"access_token":"new-at","refresh_token":"new-rt","expires_in":300}""");

        Assert.Equal("new-at", await provider.GetAccessTokenAsync());
    }

    [Fact]
    public async Task GetAccessToken_NoCache_RunsDeviceLogin()
    {
        var (provider, store, stub, output) = Create();
        stub.Enqueue(DeviceCodeJson);
        stub.Enqueue(TokensJson);

        var token = await provider.GetAccessTokenAsync();

        Assert.Equal("login-at", token);
        Assert.NotNull(store.Load());
        Assert.Contains("https://kc.test/device", output.ToString());
        Assert.Contains("WQTR-RKLD", output.ToString());
    }

    [Fact]
    public async Task GetAccessToken_DeadRefreshToken_FallsBackToDeviceLogin()
    {
        var (provider, store, stub, output) = Create();
        store.Save(new CachedTokens(
            "old-at", "dead-rt", DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddHours(-2)));
        stub.Enqueue("""{"error":"invalid_grant","error_description":"Token is not active."}""",
            System.Net.HttpStatusCode.BadRequest);
        stub.Enqueue(DeviceCodeJson);
        stub.Enqueue(TokensJson);

        var token = await provider.GetAccessTokenAsync();

        Assert.Equal("login-at", token);
        Assert.Equal("login-rt", store.Load()!.RefreshToken);
        Assert.Contains("sign-in", output.ToString(), StringComparison.OrdinalIgnoreCase);
    }
}