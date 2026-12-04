using DemoApp.Worker.Data;
using Wolverine;

namespace DemoApp.Worker.Sagas;

// One saga per note, keyed by NoteId (the saga's Id). Starts on NoteCreated, completes on NoteProcessed.
// Completing deletes the saga row; the durable proof of completion is ProcessedNote.SagaCompletedUtc.
public class NoteCreatedSaga : Saga
{
    public int Id { get; set; }
    public DateTime StartedUtc { get; set; }
    public string TenantSlug { get; set; } = "";

    // Wolverine 6.66.1 does not invoke NoteCreatedHandler for NoteCreated when this saga also
    // starts on that message (confirmed against the emulator, both Separated and Combined:
    // the saga row is stored and ProcessedNote is not). Call the handler from Start and cascade
    // its NoteProcessed. Handle is idempotent if Wolverine later also invokes it.
    public static async Task<(NoteCreatedSaga, NoteSagaTimeout, NoteProcessed)> Start(
        NoteCreated message, WorkerDbContext db, ILogger<NoteCreatedSaga> log, ILogger<NoteCreatedHandler> handlerLog)
    {
        log.LogInformation("Saga started for note {NoteId}.", message.NoteId);
        var processed = await NoteCreatedHandler.Handle(message, db, handlerLog);
        var saga = new NoteCreatedSaga { Id = message.NoteId, StartedUtc = DateTime.UtcNow, TenantSlug = message.TenantSlug };
        return (saga, new NoteSagaTimeout(message.NoteId), processed);
    }

    public async Task Handle(NoteProcessed message, WorkerDbContext db, ILogger<NoteCreatedSaga> log)
    {
        var row = await db.ProcessedNotes.FindAsync(message.NoteId);
        if (row is null)
        {
            // Should not happen (NoteProcessed is sent after the row is committed). Throw so the message is retried.
            log.LogError("Saga for note {NoteId} got NoteProcessed but no ProcessedNote row exists.", message.NoteId);
            throw new InvalidOperationException($"ProcessedNote {message.NoteId} not found.");
        }
        row.SagaCompletedUtc = DateTime.UtcNow;
        log.LogInformation("Saga completed for note {NoteId}.", message.NoteId);
        MarkCompleted();
    }

    // The saga is deleted when it completes. A late NoteProcessed or the scheduled timeout then finds no saga.
    // That is expected: drop it quietly. Do not retry or error (Ultron M5).
    public static void NotFound(NoteProcessed message, ILogger<NoteCreatedSaga> log) =>
        log.LogDebug("NoteProcessed for note {NoteId} ignored: the saga already completed.", message.NoteId);

    public static void NotFound(NoteSagaTimeout message, ILogger<NoteCreatedSaga> log) =>
        log.LogDebug("Timeout for note {NoteId} ignored: the saga already completed.", message.NoteId);

    // Warning, not silence: the note was never confirmed as processed within the timeout.
    public void Handle(NoteSagaTimeout message, ILogger<NoteCreatedSaga> log)
    {
        log.LogWarning("Saga for note {NoteId} timed out after {Seconds}s without NoteProcessed; completing it.",
            message.NoteId, (DateTime.UtcNow - StartedUtc).TotalSeconds);
        MarkCompleted();
    }
}
