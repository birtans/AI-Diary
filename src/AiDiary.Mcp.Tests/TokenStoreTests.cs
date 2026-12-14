using AiDiary.Mcp;
using AiDiary.Mcp.Keycloak;
using AiDiary.Mcp.Tests.Support;
using Xunit;

namespace AiDiary.Mcp.Tests;

public sealed class TokenStoreTests : IDisposable
{
    private readonly string _directory = TestOptions.NewTempDirectory();

    public void Dispose()
    {
        Directory.Delete(_directory, recursive: true);
    }

    private TokenStore CreateStore() => new(TestOptions.Create(_directory));

    [Fact]
    public void SaveThenLoad_RoundTrips()
    {
        var store = CreateStore();
        var tokens = new CachedTokens(
            "access", "refresh",
            DateTimeOffset.UtcNow.AddMinutes(5),
            DateTimeOffset.UtcNow);

        store.Save(tokens);
        var loaded = store.Load();

        Assert.NotNull(loaded);
        Assert.Equal(tokens, loaded);
    }

    [Fact]
    public void Load_MissingFile_ReturnsNull()
    {
        Assert.Null(CreateStore().Load());
    }

    [Fact]
    public void Load_CorruptFile_ReturnsNull()
    {
        var store = CreateStore();
        File.WriteAllText(store.FilePath, "{ not json");
        Assert.Null(store.Load());
    }

    [Fact]
    public void Save_CreatesMissingDirectories()
    {
        var options = TestOptions.Create(_directory) with
        {
            TokenFile = Path.Combine(_directory, "nested", "deeper", "token.json"),
        };
        var store = new TokenStore(options);

        store.Save(new CachedTokens("a", "r", DateTimeOffset.UtcNow.AddMinutes(5), DateTimeOffset.UtcNow));

        Assert.True(File.Exists(options.TokenFile));
    }

    [Fact]
    public void Save_SetsOwnerOnlyPermissions_OnUnix()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }
        var store = CreateStore();
        store.Save(new CachedTokens("a", "r", DateTimeOffset.UtcNow.AddMinutes(5), DateTimeOffset.UtcNow));

        var mode = File.GetUnixFileMode(store.FilePath);
        Assert.Equal(0, (int)(mode & ~(UnixFileMode.UserRead | UnixFileMode.UserWrite)));
    }

    [Fact]
    public void Clear_RemovesTheFile()
    {
        var store = CreateStore();
        store.Save(new CachedTokens("a", "r", DateTimeOffset.UtcNow.AddMinutes(5), DateTimeOffset.UtcNow));
        Assert.True(File.Exists(store.FilePath));

        store.Clear();

        Assert.False(File.Exists(store.FilePath));
        Assert.Null(store.Load());
    }
}