using DemoApp.Worker.Data;
using Microsoft.EntityFrameworkCore;

namespace DemoApp.Worker;

public class NoteCreatedHandler
{
    // Stores the note in the worker's own database, then tells the saga it is done (cascaded NoteProcessed).
    // AutoApplyTransactions commits the row and the outgoing NoteProcessed together.
    // Idempotent: a redelivered NoteCreated does not add a second row.
    public static async Task<NoteProcessed> Handle(NoteCreated message, WorkerDbContext db, ILogger<NoteCreatedHandler> log)
    {
        try
        {
            var exists = await db.ProcessedNotes.AnyAsync(x => x.NoteId == message.NoteId);
            if (!exists)
            {
                db.ProcessedNotes.Add(new ProcessedNote
                {
                    NoteId = message.NoteId,
                    Text = message.Text,
                    CreatedUtc = message.CreatedUtc,
                    TenantSlug = message.TenantSlug,
                    ProcessedUtc = DateTime.UtcNow,
                });
                await db.SaveChangesAsync();
            }
            log.LogInformation("Processed note {NoteId} for tenant '{TenantSlug}'.", message.NoteId, message.TenantSlug);
            return new NoteProcessed(message.NoteId);
        }
        catch (Exception ex)
        {
            // Logged, then rethrown so Wolverine retries and eventually dead-letters. Never swallowed.
            log.LogError(ex, "Failed to process note {NoteId}.", message.NoteId);
            throw;
        }
    }
}
