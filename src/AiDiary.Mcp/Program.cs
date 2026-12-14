using AiDiary.Mcp;
using AiDiary.Mcp.Api;
using AiDiary.Mcp.Keycloak;
using AiDiary.Mcp.Tools;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

// `login` runs an interactive Keycloak device-flow sign-in in the terminal and
// exits. Anything else starts the MCP stdio server.
if (args.Any(arg => string.Equals(arg, "login", StringComparison.OrdinalIgnoreCase)))
{
    return await RunLoginAsync();
}

var builder = Host.CreateApplicationBuilder(args);

// The stdio transport owns stdout; every log line goes to stderr so the
// protocol stream stays clean.
builder.Logging.AddConsole(options =>
{
    options.LogToStandardErrorThreshold = LogLevel.Trace;
});

var options = McpOptions.Load();
builder.Services.AddSingleton(options);
builder.Services.AddSingleton<HttpClient>(static _ => new HttpClient { Timeout = TimeSpan.FromMinutes(2) });
builder.Services.AddSingleton<TokenStore>();
builder.Services.AddSingleton<OidcClient>();
builder.Services.AddSingleton<TokenProvider>(static sp => new TokenProvider(
    sp.GetRequiredService<OidcClient>(),
    sp.GetRequiredService<TokenStore>(),
    // Never Console.Out in server mode: stdout is the MCP protocol.
    static () => Console.Error));
builder.Services.AddSingleton<DiaryClient>();
builder.Services.AddSingleton<IDiaryApi>(static sp => sp.GetRequiredService<DiaryClient>());

builder.Services
    .AddMcpServer()
    .WithStdioServerTransport()
    .WithTools<DiaryTools>();

await builder.Build().RunAsync();
return 0;

static async Task<int> RunLoginAsync()
{
    var options = McpOptions.Load();
    using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
    var provider = new TokenProvider(
        new OidcClient(http, options),
        new TokenStore(options),
        static () => Console.Out);
    try
    {
        var tokens = await provider.LoginAsync();
        Console.WriteLine($"Signed in. Access token valid until {tokens.ExpiresAtUtc.ToUniversalTime():yyyy-MM-dd HH:mm:ss} UTC.");
        Console.WriteLine($"Token cache: {options.TokenFile}");
        return 0;
    }
    catch (OperationCanceledException)
    {
        Console.Error.WriteLine("Login cancelled.");
        return 130;
    }
    catch (OidcException ex)
    {
        Console.Error.WriteLine($"Sign-in failed: {ex.Message}");
        return 1;
    }
}