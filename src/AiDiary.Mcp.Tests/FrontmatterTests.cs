using AiDiary.Mcp;
using Xunit;

namespace AiDiary.Mcp.Tests;

public class FrontmatterTests
{
    [Fact]
    public void Split_WithoutFrontmatter_ReturnsWholeContentAsBody()
    {
        var (frontmatter, body) = Frontmatter.Split("hello\nworld\n");
        Assert.Equal("", frontmatter);
        Assert.Equal("hello\nworld\n", body);
    }

    [Fact]
    public void Split_ClosedFrontmatter_StripsTheHeader()
    {
        var content = "---\nid: 0199\ntitle: Rain\nentry_date: 2026-09-14\n---\n\nBody text here\n";
        var (frontmatter, body) = Frontmatter.Split(content);
        Assert.StartsWith("---\n", frontmatter);
        Assert.EndsWith("---", frontmatter.TrimEnd());
        Assert.Contains("title: Rain", frontmatter);
        Assert.Equal("\nBody text here\n", body);
    }

    [Fact]
    public void Split_EscapedLeadingDashes_AreUnescapedInBody()
    {
        var content = "---\ntitle: t\n---\n\\---\nreal body\n";
        var (_, body) = Frontmatter.Split(content);
        Assert.Equal("---\nreal body\n", body);
    }

    [Fact]
    public void Split_UnclosedDelimiter_TreatsEverythingAsBody()
    {
        var content = "---\ntitle: never closed\nbody text\n";
        var (frontmatter, body) = Frontmatter.Split(content);
        Assert.Equal("", frontmatter);
        Assert.Equal(content, body);
    }

    [Fact]
    public void Split_LeadingBlankLine_IsNotFrontmatter()
    {
        var content = "\n---\ntitle: t\n---\nbody\n";
        var (frontmatter, body) = Frontmatter.Split(content);
        Assert.Equal("", frontmatter);
        Assert.Equal(content, body);
    }
}