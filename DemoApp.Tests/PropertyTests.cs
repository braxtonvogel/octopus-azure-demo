using System.Net;
using System.Text.RegularExpressions;
using FsCheck;
using FsCheck.Fluent;
using FsCheck.Xunit;

namespace DemoApp.Tests;

// Property-based tests: instead of a few hand-picked examples, FsCheck generates many inputs and checks
// a rule that must hold for every one of them. When a rule fails it shrinks the input to a small case
// and prints the seed, so the failure can be replayed. Each property boots the real app in memory.
public class PropertyTests
{
    // Characters that survive form encoding: letters, digits, spaces, tab, markup characters, accents, CJK.
    private const string Pool = "abcXYZ019 \t<>&\"'/\\%+=#é日ß-_.";

    private static Gen<string> TextOfLength(Gen<int> length) =>
        length.SelectMany(n => Gen.ArrayOf(Gen.Elements(Pool.ToCharArray()), n).Select(cs => new string(cs)));

    // Mostly short, with extra weight right at the 500-character limit.
    private static readonly Gen<string> NoteText = TextOfLength(
        Gen.OneOf(Gen.Choose(0, 20), Gen.Choose(495, 505), Gen.Choose(0, 700)));

    private static readonly Gen<string> PageValue = TextOfLength(Gen.Choose(0, 12));

    private static readonly Regex OlderLink = new(">Older</a>", RegexOptions.Compiled);
    private static readonly Regex NewerLink = new(">Newer</a>", RegexOptions.Compiled);

    // Rule: walking the pages from 1 shows every note exactly once, newest first, never more than one page
    // of notes on a page, with an "Older" link exactly when more notes remain and a "Newer" link after page 1.
    [Property(MaxTest = 15)]
    public Property Paging_walks_every_note_exactly_once_newest_first() =>
        Prop.ForAll(Gen.Choose(0, 200).ToArbitrary(), Gen.Choose(1, 60).ToArbitrary(), (count, size) =>
        {
            using var factory = new AppFactory().With("Notes:PageSize", size.ToString());
            factory.SeedNotes(count);
            using var client = factory.NewClient();

            var seen = new List<string>();
            for (var page = 1; ; page++)
            {
                var html = client.GetStringAsync($"/?p={page}").GetAwaiter().GetResult();
                var texts = FormHelper.NoteTexts(html);
                var consumed = seen.Count + texts.Count;
                var expectOlder = consumed < count;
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
                    break;
                }
            }
            var expected = Enumerable.Range(1, count).Reverse().Select(i => $"n{i:000}").ToList();
            return seen.SequenceEqual(expected);
        });

    // Rule: a note is saved (trimmed) exactly when it is not blank and at most 500 characters.
    // Otherwise nothing is saved and the form is shown again. A saved note never reaches the page as markup.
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
            return shown.Length > 0 && shown.IndexOfAny(['<', '>', '"']) < 0;
        });

    // Rule: whatever the "p" query value is, the page answers 200 and shows a list of at most 50 notes.
    [Property(MaxTest = 40)]
    public Property Any_page_value_gives_a_normal_page() =>
        Prop.ForAll(PageValue.ToArbitrary(), p =>
        {
            using var factory = new AppFactory();
            factory.SeedNotes(60);
            using var client = factory.NewClient();

            using var response = client.GetAsync("/?p=" + Uri.EscapeDataString(p)).GetAwaiter().GetResult();
            var html = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();

            return response.StatusCode == HttpStatusCode.OK && FormHelper.NoteTexts(html).Count <= 50;
        });
}
