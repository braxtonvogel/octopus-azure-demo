using System.Text.RegularExpressions;

namespace DemoApp.Tests;

public sealed record FormTokens(string Token, string Cookie);

// Antiforgery helper: GET the page, read the hidden token and the antiforgery cookie, then POST both back.
public static partial class FormHelper
{
    [GeneratedRegex("<input[^>]*name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex TokenRegex();

    public static async Task<FormTokens> GetTokensAsync(HttpClient client)
    {
        var response = await client.GetAsync("/");
        response.EnsureSuccessStatusCode();
        var html = await response.Content.ReadAsStringAsync();
        var match = TokenRegex().Match(html);
        Assert.True(match.Success, "The page has no antiforgery token field.");

        var cookie = response.Headers.GetValues("Set-Cookie")
            .FirstOrDefault(c => c.StartsWith(".AspNetCore.Antiforgery", StringComparison.Ordinal));
        Assert.NotNull(cookie);
        return new FormTokens(match.Groups[1].Value, cookie!.Split(';')[0]);
    }

    // POSTs a note. Pass tokens = null to send no token and no cookie.
    // xff is the X-Forwarded-For value, as the ingress would send it.
    public static async Task<HttpResponseMessage> PostNoteAsync(
        HttpClient client, string path, string text, FormTokens? tokens, string? xff = null)
    {
        var fields = new Dictionary<string, string> { ["NewText"] = text };
        if (tokens is not null)
        {
            fields["__RequestVerificationToken"] = tokens.Token;
        }
        var content = new FormUrlEncodedContent(fields);
        _ = content.Headers.ContentLength; // makes sure Content-Length is sent with the request

        var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = content };
        if (tokens is not null)
        {
            request.Headers.Add("Cookie", tokens.Cookie);
        }
        if (xff is not null)
        {
            request.Headers.Add("X-Forwarded-For", xff);
        }
        return await client.SendAsync(request);
    }

    // The note texts inside the notes list, in page order.
    public static List<string> NoteTexts(string html)
    {
        var list = Regex.Match(html, "<ul id=\"notes-list\">(.*?)</ul>", RegexOptions.Singleline);
        Assert.True(list.Success, "The page has no notes list.");
        return Regex.Matches(list.Groups[1].Value, @"<li>(n\d{3})")
            .Select(m => m.Groups[1].Value)
            .ToList();
    }
}
