using System.Net;

namespace DemoApp.Tests;

public class NoteInputTests
{
    [Fact]
    public async Task Note_of_500_chars_is_saved()
    {
        using var factory = new AppFactory();
        using var client = factory.NewClient();
        var tokens = await FormHelper.GetTokensAsync(client);

        using var response = await FormHelper.PostNoteAsync(client, "/", new string('a', 500), tokens);

        Assert.Equal(HttpStatusCode.Found, response.StatusCode);
        Assert.Equal(1, factory.CountNotes());
    }

    [Fact]
    public async Task Note_of_501_chars_shows_a_validation_error_and_is_not_saved()
    {
        using var factory = new AppFactory();
        using var client = factory.NewClient();
        var tokens = await FormHelper.GetTokensAsync(client);

        using var response = await FormHelper.PostNoteAsync(client, "/", new string('a', 501), tokens);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("field-validation-error", await response.Content.ReadAsStringAsync());
        Assert.Equal(0, factory.CountNotes());
    }

    [Fact]
    public async Task Whitespace_only_note_is_rejected_and_not_saved()
    {
        using var factory = new AppFactory();
        using var client = factory.NewClient();
        var tokens = await FormHelper.GetTokensAsync(client);

        using var response = await FormHelper.PostNoteAsync(client, "/", "   ", tokens);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(0, factory.CountNotes());
    }

    [Fact]
    public async Task Body_over_16384_bytes_gets_413_and_is_not_saved()
    {
        using var factory = new AppFactory();
        using var client = factory.NewClient();
        var tokens = await FormHelper.GetTokensAsync(client);

        using var response = await FormHelper.PostNoteAsync(client, "/", new string('a', 20000), tokens);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.Equal(0, factory.CountNotes());
    }
}
