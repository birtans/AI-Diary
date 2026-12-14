using System.Net;
using AiDiary.Mcp;
using AiDiary.Mcp.Keycloak;
using AiDiary.Mcp.Tests.Support;
using Xunit;

namespace AiDiary.Mcp.Tests;

public class OidcClientTests
{
    private const string RealmBase = "https://kc.test/realms/diary/protocol/openid-connect";

    private static readonly DateTimeOffset Start = new(2026, 12, 14, 10, 0, 0, TimeSpan.Zero);

    private sealed class FakeClock(DateTimeOffset start)
    {
        public DateTimeOffset Now { get; set; } = start;
        public Func<DateTimeOffset> AsFunc => () => Now;
    }

    private static (OidcClient Client, StubHttpMessageHandler Stub, FakeClock Clock) Create()
    {
        var clock = new FakeClock(Start);
        var stub = new StubHttpMessageHandler();
        var http = new HttpClient(stub);
        var client = new OidcClient(http, TestOptions.Create(TestOptions.NewTempDirectory()), clock.AsFunc);
        return (client, stub, clock);
    }

    private static DeviceCodeRequest DeviceCode(string interval = "3", string expiresIn = "600") => new(
        DeviceCode: "dc-123",
        UserCode: "WQTR-RKLD",
        VerificationUri: "https://kc.test/device",
        VerificationUriComplete: "https://kc.test/device?uc=WQTR-RKLD",
        ExpiresIn: int.Parse(expiresIn),
        Interval: int.Parse(interval));

    private static Task NoDelay(TimeSpan _, CancellationToken __) => Task.CompletedTask;

    [Fact]
    public async Task RequestDeviceCode_PostsClientIdAndParsesResponse()
    {
        var (client, stub, _) = Create();
        stub.Enqueue("""
            {"device_code":"dc-123","user_code":"WQTR-RKLD","verification_uri":"https://kc.test/device",
             "verification_uri_complete":"https://kc.test/device?uc=WQTR-RKLD","expires_in":600,"interval":3}
            """);

        var request = await client.RequestDeviceCodeAsync();

        Assert.Equal("dc-123", request.DeviceCode);
        Assert.Equal("WQTR-RKLD", request.UserCode);
        Assert.Equal("https://kc.test/device", request.VerificationUri);
        Assert.Equal(600, request.ExpiresIn);
        Assert.Equal(3, request.Interval);

        Assert.Equal($"{RealmBase}/auth/device", stub.Requests[0].RequestUri!.ToString());
        Assert.Contains("client_id=diary-web", stub.RequestBodies[0]);
    }

    [Fact]
    public async Task RequestDeviceCode_Rejected_ThrowsWithDescription()
    {
        var (client, stub, _) = Create();
        stub.Enqueue("""{"error":"unauthorized_client","error_description":"Device grant not enabled for this client."}""", HttpStatusCode.BadRequest);

        var ex = await Assert.ThrowsAsync<OidcException>(() => client.RequestDeviceCodeAsync());

        Assert.Equal("unauthorized_client", ex.Error);
        Assert.Contains("Device grant not enabled", ex.Message);
    }

    [Fact]
    public async Task WaitForTokens_PollsPendingThenSucceeds()
    {
        var (client, stub, clock) = Create();
        stub.Enqueue("""{"error":"authorization_pending"}""", HttpStatusCode.BadRequest);
        stub.Enqueue("""{"access_token":"at-1","refresh_token":"rt-1","expires_in":300,"token_type":"Bearer"}""");

        var delays = new List<TimeSpan>();
        var tokens = await client.WaitForTokensAsync(
            DeviceCode(), (ts, ct) => { delays.Add(ts); return Task.CompletedTask; });

        Assert.Equal("at-1", tokens.AccessToken);
        Assert.Equal("rt-1", tokens.RefreshToken);
        Assert.Equal(Start.AddSeconds(300), tokens.ExpiresAtUtc);
        Assert.Equal(Start, tokens.ObtainedAtUtc);
        Assert.Equal(new[] { TimeSpan.FromSeconds(3) }, delays);
        Assert.Equal(2, stub.Requests.Count);
        Assert.All(stub.Requests, r => Assert.Equal($"{RealmBase}/token", r.RequestUri!.ToString()));
        Assert.Contains("grant_type=device_code", stub.RequestBodies[1]);
        Assert.Contains("device_code=dc-123", stub.RequestBodies[1]);
        Assert.Equal(Start, clock.Now); // The clock only moves when the caller advances it.
    }

    [Fact]
    public async Task WaitForTokens_SlowDown_GrowsIntervalByFiveSeconds()
    {
        var (client, stub, _) = Create();
        stub.Enqueue("""{"error":"slow_down"}""", HttpStatusCode.BadRequest);
        stub.Enqueue("""{"error":"slow_down"}""", HttpStatusCode.BadRequest);
        stub.Enqueue("""{"access_token":"at","refresh_token":"rt","expires_in":60}""");

        var delays = new List<TimeSpan>();
        await client.WaitForTokensAsync(
            DeviceCode(interval: "5"), (ts, ct) => { delays.Add(ts); return Task.CompletedTask; });

        // RFC 8628: the first slow_down already adds 5s to the base interval.
        Assert.Equal(new[] { TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(15) }, delays);
    }

    [Fact]
    public async Task WaitForTokens_ExpiredToken_Throws()
    {
        var (client, stub, _) = Create();
        stub.Enqueue("""{"error":"expired_token"}""", HttpStatusCode.BadRequest);

        var ex = await Assert.ThrowsAsync<OidcException>(
            () => client.WaitForTokensAsync(DeviceCode(), NoDelay));

        Assert.Equal("expired_token", ex.Error);
    }

    [Fact]
    public async Task WaitForTokens_AccessDenied_Throws()
    {
        var (client, stub, _) = Create();
        stub.Enqueue("""{"error":"access_denied","error_description":"User declined."}""", HttpStatusCode.BadRequest);

        var ex = await Assert.ThrowsAsync<OidcException>(
            () => client.WaitForTokensAsync(DeviceCode(), NoDelay));

        Assert.Equal("access_denied", ex.Error);
        Assert.Contains("User declined", ex.Message);
    }

    [Fact]
    public async Task WaitForTokens_DeviceCodeExpiry_StopsPolling()
    {
        var (client, stub, clock) = Create();
        // Always pending; the fake clock jumps past expires_in on every delay.
        for (var i = 0; i < 10; i++)
        {
            stub.Enqueue("""{"error":"authorization_pending"}""", HttpStatusCode.BadRequest);
        }

        var ex = await Assert.ThrowsAsync<OidcException>(async () =>
            await client.WaitForTokensAsync(
                DeviceCode(interval: "5", expiresIn: "10"),
                async (ts, ct) =>
                {
                    await Task.CompletedTask;
                    clock.Now += ts; // Pretend the polling interval really elapsed.
                }));

        Assert.Equal("expired_token", ex.Error);
        Assert.Equal(2, stub.Requests.Count); // Two polls, then the deadline stops it.
    }

    [Fact]
    public async Task Refresh_ReturnsRotatedPair()
    {
        var (client, stub, clock) = Create();
        stub.Enqueue("""{"access_token":"at-2","refresh_token":"rt-2","expires_in":120}""");

        var tokens = await client.RefreshAsync("rt-1");

        Assert.Equal("at-2", tokens.AccessToken);
        Assert.Equal("rt-2", tokens.RefreshToken);
        Assert.Equal(Start.AddSeconds(120), tokens.ExpiresAtUtc);
        Assert.Contains("grant_type=refresh_token", stub.RequestBodies[0]);
        Assert.Contains("refresh_token=rt-1", stub.RequestBodies[0]);
    }

    [Fact]
    public async Task Refresh_InvalidGrant_ThrowsTokenRefreshException()
    {
        var (client, stub, _) = Create();
        stub.Enqueue("""{"error":"invalid_grant","error_description":"Token is not active."}""", HttpStatusCode.BadRequest);

        var ex = await Assert.ThrowsAsync<TokenRefreshException>(() => client.RefreshAsync("stale"));

        Assert.Equal("invalid_grant", ex.Error);
        Assert.Contains("not active", ex.Message);
    }

    [Fact]
    public async Task Refresh_NonJsonError_StillThrowsTokenRefreshException()
    {
        var (client, stub, _) = Create();
        stub.Enqueue(_ => new HttpResponseMessage(HttpStatusCode.BadGateway)
        {
            Content = new StringContent("<html>proxy blew up</html>", System.Text.Encoding.UTF8, "text/html"),
        });

        await Assert.ThrowsAsync<TokenRefreshException>(() => client.RefreshAsync("rt"));
    }
}