using Wolverine.Attributes;

namespace DemoApp.Messaging;

// Published after a note is saved. DemoApp.Worker has its own copy of this contract with the same
// MessageIdentity, so the two apps share no project reference (the existing Dockerfile restores DemoApp.csproj alone).
// Keep both copies identical.
[MessageIdentity("demoapp.note-created")]
public record NoteCreated(int NoteId, string Text, DateTime CreatedUtc, string TenantSlug);
