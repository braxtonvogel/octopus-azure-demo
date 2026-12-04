using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using FsCheck;
using FsCheck.Fluent;
using FsCheck.Xunit;

namespace DemoApp.Tests;

// Property-based tests: instead of a few hand-picked examples, FsCheck generates many inputs and checks
// a rule that must hold for every one of them. When a rule fails it shrinks the input to a small case
// and prints the seed, so the failure can be replayed. Each property boots the real app in memory.
public sealed class PropertyTests : IDisposable
{
    // Characters that survive form encoding: letters, digits, spaces, tab, markup characters, accents, CJK.
    private const string Pool = "abcXYZ019 \t<>&\"'/\\%+=#é日ß-_.";

    private static Gen<string> TextOfLength(Gen<int> length) =>
        length.SelectMany(n => Gen.ArrayOf(Gen.Elements(Pool.ToCharArray()), n).Select(cs => new string(cs)));

    // Mostly short, with extra weight right at the 500-character limit and on blank notes.
    private static readonly Gen<string> NoteText = Gen.OneOf(
        TextOfLength(Gen.OneOf(Gen.Choose(0, 20), Gen.Choose(495, 505), Gen.Choose(0, 700))),
        Gen.ArrayOf(Gen.Elements(' ', '\t'), 3).Select(cs => new string(cs)));

    // What the "p" query value can be: ints across the whole range (so the clamps and overflow are reached),
    // the numbers around the 1..1000 clamp, numbers too big for an int, and text that is not a number.
    private static readonly Gen<string> PageValue = Gen.OneOf(
        Gen.Choose(int.MinValue, int.MaxValue).Select(n => n.ToString(CultureInfo.InvariantCulture)),
        Gen.Choose(-3, 1003).Select(n => n.ToString(CultureInfo.InvariantCulture)),
        Gen.Elements("2147483647", "-2147483648", "2147483648", "99999999999", "1e3", "1.5", "", " 2", "+3", "abc"),
        TextOfLength(Gen.Choose(0, 12)));

    private static readonly Regex OlderLink = new(">Older</a>", RegexOptions.Compiled);
    private static readonly Regex NewerLink = new(">Newer</a>", RegexOptions.Compiled);

    // One app per test, shared by all generated cases that only read.
    private readonly Lazy<AppFactory> shared = new(() =>
    {
        var factory = new AppFactory();
        factory.SeedNotes(120);
        return factory;
    });

    public void Dispose()
    {
        if (shared.IsValueCreated)
        {
            shared.Value.Dispose();
        }
    }

    // Counts and page sizes with weight on the edges: 0 notes, and exactly k pages, one more, one fewer.
    private static readonly Gen<(int Count, int Size, bool Tied)> Shapes = Gen.Choose(1, 40).SelectMany(size =>
        Gen.OneOf(
            Gen.Choose(0, 200),
            Gen.Choose(0, 4).SelectMany(k => Gen.Elements(-1, 0, 1).Select(d => Math.Clamp(k * size + d, 0, 200))))
        .SelectMany(count => Gen.Elements(false, true).Select(tied => (count, size, tied))));

    // Rule: walking the pages from 1 shows every note exactly once, newest first (ties broken by Id), never more
    // than one page of notes on a page, with an "Older" link exactly when more notes remain and a "Newer" link
    // after page 1. The walk is capped, so a page that wrongly keeps offering "Older" fails instead of looping.
    [Property(MaxTest = 25)]
    public Property Paging_walks_every_note_exactly_once_newest_first() =>
        Prop.ForAll(Shapes.ToArbitrary(), shape =>
        {
            var (count, size, tied) = shape;
            using var factory = new AppFactory().With("Notes:PageSize", size.ToString(CultureInfo.InvariantCulture));
            factory.SeedNotes(count, sameTimestamp: tied);
            using var client = factory.NewClient();

            var seen = new List<string>();
            var maxPages = count / size + 2;
            for (var page = 1; page <= maxPages; page++)
            {
                var html = client.GetStringAsync($"/?p={page}").GetAwaiter().GetResult();
                var texts = FormHelper.NoteTexts(html);
                var expectOlder = seen.Count + texts.Count < count;
                var ok = texts.Count <= size
                    && OlderLink.IsMatch(html) == expectOlder
                    && NewerLink.IsMatch(html) == (page > 1);
                seen.AddRange(texts);
                if (!ok)
                {
                    return false;
                }
                if (!expectOlder)
                {
                    var expected = Enumerable.Range(1, count).Reverse().Select(i => $"n{i:000}").ToList();
                    return seen.SequenceEqual(expected);
                }
            }
            return false; // still offering "Older" after every note was shown
        });

    // Rule: a note is saved (trimmed) exactly when it is not blank and at most 500 characters.
    // Otherwise nothing is saved and the form is shown again. A saved note reaches the page as its own text,
    // escaped: decoding the page's HTML gives back exactly the saved text, with no markup left in it.
    [Property(MaxTest = 40)]
    public Property Posting_saves_exactly_the_valid_notes_and_escapes_them() =>
        Prop.ForAll(NoteText.ToArbitrary(), text =>
        {
            using var factory = new AppFactory();
            using var client = factory.NewClient();
            var tokens = FormHelper.GetTokensAsync(client).GetAwaiter().GetResult();

            using var response = FormHelper.PostNoteAsync(client, "/", text, tokens).GetAwaiter().GetResult();

            var valid = !string.IsNullOrWhiteSpace(text) && text.Length <= 500;
            var stored = factory.StoredTexts();
            if (!valid)
            {
                return response.StatusCode == HttpStatusCode.OK && stored.Count == 0;
            }
            if (response.StatusCode != HttpStatusCode.Found || !stored.SequenceEqual([text.Trim()]))
            {
                return false;
            }

            var html = client.GetStringAsync("/").GetAwaiter().GetResult();
            var shown = Regex.Match(html, "<li>(.*?) <small", RegexOptions.Singleline).Groups[1].Value;
            return shown.IndexOfAny(['<', '>', '"']) < 0 && WebUtility.HtmlDecode(shown) == text.Trim();
        });

    // Rule: for any "p" value the page answers 200 and shows exactly the notes the spec says. The spec: a missing,
    // non-numeric or int-overflowing value means page 1, anything else is clamped to 1..1000, 50 notes per page.
    [Property(MaxTest = 60)]
    public Property Any_page_value_shows_the_clamped_page() =>
        Prop.ForAll(PageValue.ToArbitrary(), p =>
        {
            var newestFirst = Enumerable.Range(1, 120).Reverse().Select(i => $"n{i:000}").ToList();
            var page = int.TryParse(p, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? Math.Clamp(n, 1, 1000) : 1;
            var expected = newestFirst.Skip((page - 1) * 50).Take(50).ToList();

            using var client = shared.Value.NewClient();
            using var response = client.GetAsync("/?p=" + Uri.EscapeDataString(p)).GetAwaiter().GetResult();
            var html = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();

            return response.StatusCode == HttpStatusCode.OK && FormHelper.NoteTexts(html).SequenceEqual(expected);
        });
}
