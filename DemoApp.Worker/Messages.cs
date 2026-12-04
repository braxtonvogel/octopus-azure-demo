using JasperFx.Core;
using Wolverine;
using Wolverine.Attributes;
using Wolverine.Persistence.Sagas;

namespace DemoApp.Worker;

// Copy of the contract in DemoApp/Messaging/NoteCreated.cs. Same MessageIdentity, same shape. Keep identical.
[MessageIdentity("demoapp.note-created")]
public record NoteCreated(
    [property: SagaIdentity] int NoteId,
    string Text,
    DateTime CreatedUtc,
    string TenantSlug);

// Raised by NoteCreatedHandler once the ProcessedNote row is stored. Completes the saga.
public record NoteProcessed([property: SagaIdentity] int NoteId);

// Scheduled when the saga starts. If it arrives before NoteProcessed, the saga gives up and logs a warning.
public record NoteSagaTimeout([property: SagaIdentity] int NoteId) : TimeoutMessage(5.Minutes());
