using System.Net;

namespace DemoApp.Tests;

public class PagingTests
{
    private static async Task<(HttpStatusCode Status, string Html)> GetAsync(AppFactory factory, string url)
    {
        using var client = factory.NewClient();
        using var response = await client.GetAsync(url);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task First_page_has_50_newest_first_with_older_only()
    {
        using var factory = new AppFactory();
        factory.SeedNotes(120);

        var (status, html) = await GetAsync(factory, "/");

        Assert.Equal(HttpStatusCode.OK, status);
        var texts = FormHelper.NoteTexts(html);
        Assert.Equal(50, texts.Count);
        Assert.Equal("n120", texts[0]);
        Assert.Equal("n071", texts[^1]);
        Assert.Contains(">Older</a>", html);
        Assert.DoesNotContain(">Newer</a>", html);
    }

    [Fact]
    public async Task Third_page_has_20_with_newer_only()
    {
        using var factory = new AppFactory();
        factory.SeedNotes(120);

        var (status, html) = await GetAsync(factory, "/?p=3");

        Assert.Equal(HttpStatusCode.OK, status);
        var texts = FormHelper.NoteTexts(html);
        Assert.Equal(20, texts.Count);
        Assert.Equal("n020", texts[0]);
        Assert.Equal("n001", texts[^1]);
        Assert.Contains(">Newer</a>", html);
        Assert.DoesNotContain(">Older</a>", html);
    }

    // Bad values fall back to page 1.
    [Theory]
    [InlineData("0")]
    [InlineData("-5")]
    [InlineData("abc")]
    [InlineData("99999999999")]
    public async Task Bad_page_values_show_page_1(string p)
    {
        using var factory = new AppFactory();
        factory.SeedNotes(120);

        var (status, html) = await GetAsync(factory, $"/?p={p}");

        Assert.Equal(HttpStatusCode.OK, status);
        var texts = FormHelper.NoteTexts(html);
        Assert.Equal(50, texts.Count);
        Assert.Equal("n120", texts[0]);
        Assert.DoesNotContain(">Newer</a>", html);
    }

    // Too-large values are clamped to page 1000, which is empty here.
    [Fact]
    public async Task Page_1001_is_clamped_and_returns_200()
    {
        using var factory = new AppFactory();
        factory.SeedNotes(120);

        var (status, html) = await GetAsync(factory, "/?p=1001");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Empty(FormHelper.NoteTexts(html));
    }
}
