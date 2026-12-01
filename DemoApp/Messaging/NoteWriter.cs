using DemoApp.Data;
using Microsoft.EntityFrameworkCore;
using Wolverine.EntityFrameworkCore;

namespace DemoApp.Messaging;

// Saves a note. Pages call this instead of db.SaveChanges so messaging can be switched off by configuration.
public interface INoteWriter
{
    Task<Note> SaveAsync(string text, CancellationToken ct = default);
}

// No Service Bus configured (local dev, DemoApp.Tests): save only, publish nothing.
public sealed class PlainNoteWriter(AppDbContext db) : INoteWriter
{
    public async Task<Note> SaveAsync(string text, CancellationToken ct = default)
    {
        var note = new Note { Text = text };
        db.Notes.Add(note);
        await db.SaveChangesAsync(ct);
        return note;
    }
}

// Saves the note and records NoteCreated in the Wolverine EF outbox in the same database transaction.
// The message is built only after SaveChanges succeeded (the id is database generated). If the save
// throws, nothing is enqueued and the transaction rolls back.
public sealed class OutboxNoteWriter(IDbContextOutbox<AppDbContext> outbox, IConfiguration config) : INoteWriter
{
    public async Task<Note> SaveAsync(string text, CancellationToken ct = default)
    {
        var db = outbox.DbContext;
        var tenantSlug = config["TenantSlug"] ?? "";
        Note? saved = null;

        // EnableRetryOnFailure needs a user transaction to run inside the execution strategy.
        var strategy = db.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear(); // a retry must not re-use a half-saved entity
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var note = new Note { Text = text };
            db.Notes.Add(note);
            await db.SaveChangesAsync(ct);

            await outbox.PublishAsync(new NoteCreated(note.Id, note.Text, note.CreatedUtc, tenantSlug));
            // Commits Database.CurrentTransaction (the one begun above), then flushes the outbox messages.
            // A second tx.CommitAsync here would throw on an already completed transaction.
            await outbox.SaveChangesAndFlushMessagesAsync(ct);
            saved = note;
        });
        return saved!;
    }
}
