using DemoApp.Messaging;
using Microsoft.Extensions.DependencyInjection;

namespace DemoApp.Tests;

// With no Service Bus configured the app must not need Wolverine or an emulator.
public class NoteWriterTests
{
    [Fact]
    public async Task Without_service_bus_config_notes_are_saved_by_the_plain_writer()
    {
        using var factory = new AppFactory();
        using (var scope = factory.Services.CreateScope())
        {
            Assert.IsType<PlainNoteWriter>(scope.ServiceProvider.GetRequiredService<INoteWriter>());
        }

        var client = factory.NewClient();
        var tokens = await FormHelper.GetTokensAsync(client);
        var response = await FormHelper.PostNoteAsync(client, "/", "hello", tokens);

        Assert.Equal(System.Net.HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal(1, factory.CountNotes());
    }
}
