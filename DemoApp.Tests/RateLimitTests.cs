using System.Net;

namespace DemoApp.Tests;

public class RateLimitTests
{
    private static string Text(int i) => $"note {i}";

    private static void AssertRetryAfter(HttpResponseMessage response)
    {
        Assert.True(response.Headers.TryGetValues("Retry-After", out var values));
        Assert.True(int.TryParse(values!.Single(), out var seconds));
        Assert.InRange(seconds, 1, 3600);
    }

    [Fact]
    public async Task Fourth_valid_post_gets_429_with_retry_after()
    {
        using var factory = new AppFactory();
        using var client = factory.NewClient();
        var tokens = await FormHelper.GetTokensAsync(client);

        for (var i = 1; i <= 3; i++)
        {
            using var ok = await FormHelper.PostNoteAsync(client, "/", Text(i), tokens);
            Assert.Equal(HttpStatusCode.Found, ok.StatusCode);
        }
        using var limited = await FormHelper.PostNoteAsync(client, "/", Text(4), tokens);
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        AssertRetryAfter(limited);
        Assert.Equal(3, factory.CountNotes());
    }

    [Fact]
    public async Task Post_to_root_and_to_Index_share_one_bucket()
    {
        using var factory = new AppFactory();
        using var client = factory.NewClient();
        var tokens = await FormHelper.GetTokensAsync(client);

        foreach (var path in new[] { "/", "/Index", "/INDEX" })
        {
            using var ok = await FormHelper.PostNoteAsync(client, path, Text(1), tokens);
            Assert.Equal(HttpStatusCode.Found, ok.StatusCode);
        }
        using var limited = await FormHelper.PostNoteAsync(client, "/", Text(2), tokens);
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
    }

    [Fact]
    public async Task Posts_without_a_token_still_use_a_permit()
    {
        using var factory = new AppFactory();
        using var client = factory.NewClient();
        var tokens = await FormHelper.GetTokensAsync(client);

        for (var i = 1; i <= 3; i++)
        {
            using var bad = await FormHelper.PostNoteAsync(client, "/", Text(i), tokens: null);
            Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        }
        using var limited = await FormHelper.PostNoteAsync(client, "/", Text(4), tokens);
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.Equal(0, factory.CountNotes());
    }

    [Fact]
    public async Task Gets_are_never_limited()
    {
        using var factory = new AppFactory();
        using var client = factory.NewClient();

        for (var i = 0; i < 20; i++)
        {
            using var response = await client.GetAsync("/");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
    }

    [Fact]
    public async Task Different_rightmost_ips_get_separate_buckets()
    {
        using var factory = new AppFactory();
        using var client = factory.NewClient();
        var tokens = await FormHelper.GetTokensAsync(client);

        for (var i = 1; i <= 3; i++)
        {
            using var ok = await FormHelper.PostNoteAsync(client, "/", Text(i), tokens, xff: "203.0.113.7");
            Assert.Equal(HttpStatusCode.Found, ok.StatusCode);
        }
        using var limited = await FormHelper.PostNoteAsync(client, "/", Text(4), tokens, xff: "203.0.113.7");
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);

        using var other = await FormHelper.PostNoteAsync(client, "/", Text(5), tokens, xff: "203.0.113.8");
        Assert.Equal(HttpStatusCode.Found, other.StatusCode);
    }

    [Fact]
    public async Task Spoofed_left_xff_values_do_not_avoid_the_limit()
    {
        using var factory = new AppFactory();
        using var client = factory.NewClient();
        var tokens = await FormHelper.GetTokensAsync(client);

        // The ingress appends the real peer (203.0.113.7). The client controls only what is to its left.
        for (var i = 1; i <= 3; i++)
        {
            using var ok = await FormHelper.PostNoteAsync(client, "/", Text(i), tokens, xff: $"198.51.100.{i}, 203.0.113.7");
            Assert.Equal(HttpStatusCode.Found, ok.StatusCode);
        }
        using var limited = await FormHelper.PostNoteAsync(client, "/", Text(4), tokens, xff: "198.51.100.99, 203.0.113.7");
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        AssertRetryAfter(limited);
    }

    [Fact]
    public async Task Ipv6_addresses_in_one_64_share_a_bucket()
    {
        using var factory = new AppFactory();
        using var client = factory.NewClient();
        var tokens = await FormHelper.GetTokensAsync(client);

        var sameBlock = new[] { "2001:db8:1:2::1", "2001:db8:1:2:ffff::9", "2001:db8:1:2:0:0:0:abcd" };
        for (var i = 0; i < sameBlock.Length; i++)
        {
            using var ok = await FormHelper.PostNoteAsync(client, "/", Text(i), tokens, xff: sameBlock[i]);
            Assert.Equal(HttpStatusCode.Found, ok.StatusCode);
        }
        using var limited = await FormHelper.PostNoteAsync(client, "/", Text(9), tokens, xff: "2001:db8:1:2:1::5");
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);

        using var otherBlock = await FormHelper.PostNoteAsync(client, "/", Text(10), tokens, xff: "2001:db8:1:3::1");
        Assert.Equal(HttpStatusCode.Found, otherBlock.StatusCode);
    }
}
