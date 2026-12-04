# State chart: the life of a note

A note's life as the Notes App and the worker see it. Review this next to the TLA+ model (`tla/NoteFlow.tla`): each arrow is
annotated with the model action it stands for, and `check-statechart.py` fails if the chart and the model's actions differ.

```mermaid
stateDiagram-v2
    [*] --> InOutbox: AppSave
    %% tla: AppSave
    InOutbox --> InQueue: Flush
    %% tla: Flush
    InOutbox --> InOutbox: Flush, delete failed so it is sent again
    InQueue --> Stored: HandleOk
    %% tla: HandleOk
    InQueue --> InQueue: HandleFail, redelivered
    InQueue --> DeadLettered: HandleFail, MaxDeliveries reached
    %% tla: HandleFail
    Stored --> Stored: HandleOk, repeat delivery is ignored
    DeadLettered --> [*]
    Stored --> [*]: saga completed

    state "Rejected design: save, then publish" as Rejected {
        [*] --> Pending: AppSave
        Pending --> InOutbox: AppPublish
        %% tla: AppPublish
        Pending --> Lost: AppCrash
        %% tla: AppCrash
    }
```

Reading it:
- **InOutbox**: the note row and its `NoteCreated` message were committed in one database transaction (Wolverine EF outbox).
- **InQueue**: the message is on the Service Bus queue. A send can be repeated, so a note can be queued twice.
- **Stored**: the worker wrote the `ProcessedNote` row and the saga completed. A repeat delivery changes nothing.
- **DeadLettered**: the handler kept failing. In the model that is `MaxDeliveries` failures; the real worker retries three times and then moves the message to the error queue (`WorkerHost.cs`). Someone has to look.
- **Rejected design**: if the app saved first and published after, a crash between the two loses the note. `NoteFlow.nonatomic.cfg` makes the model checker find exactly that.
