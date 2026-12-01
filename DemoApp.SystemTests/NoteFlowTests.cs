using System.Net;
using Microsoft.EntityFrameworkCore;

namespace DemoApp.SystemTests;

// DOCKER-ONLY tests: both apps run in-process against the compose stack (SQL Server + Service Bus emulator).
public class NoteFlowTests : IClassFixture<SystemStack>
{
    private readonly SystemStack stack;

    public NoteFlowTests(SystemStack stack) => this.stack = stack;

    [DockerFact]
    public async Task Posted_note_becomes_a_ProcessedNote_and_the_saga_completes()
    {
        var text = "system test " + Guid.NewGuid().ToString("N");

        var response = await stack.PostNoteAsync(text);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var noteId = stack.FindNoteId(text);

        // The message travels outbox -> emulator -> worker, so poll instead of sleeping a fixed time.
        var deadline = DateTime.UtcNow.AddSeconds(60);
        Worker.Data.ProcessedNote? row = null;
        while (DateTime.UtcNow < deadline)
        {
            await using var db = stack.OpenWorkerDb();
            row = await db.ProcessedNotes.AsNoTracking().SingleOrDefaultAsync(x => x.NoteId == noteId);
            if (row?.SagaCompletedUtc is not null)
            {
                break;
            }
            await Task.Delay(500);
        }

        Assert.NotNull(row);
        Assert.Equal(text, row!.Text);
        Assert.Equal("system-tests", row.TenantSlug);
        Assert.NotNull(row.SagaCompletedUtc); // saga completed after processing

        await using var check = stack.OpenWorkerDb();
        Assert.False(await check.NoteSagas.AnyAsync(s => s.Id == noteId), "The completed saga row should be deleted.");
    }

    [DockerFact]
    public async Task Rejected_note_publishes_nothing()
    {
        // 501 characters fails validation (500-char cap), so nothing is saved and nothing is published.
        var text = new string('x', 501);
        var before = await CountProcessedAsync();

        var response = await stack.PostNoteAsync(text);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode); // the page is shown again with the validation error

        await Task.Delay(TimeSpan.FromSeconds(5));
        Assert.Equal(before, await CountProcessedAsync());
    }

    private async Task<int> CountProcessedAsync()
    {
        await using var db = stack.OpenWorkerDb();
        return await db.ProcessedNotes.CountAsync();
    }
}
