---------------------------- MODULE NoteFlow ----------------------------
(***************************************************************************)
(* The path of a note from the Notes App to the worker:                     *)
(*   app saves the note and records NoteCreated in the outbox (one DB       *)
(*   transaction) -> outbox flush sends it to the Service Bus queue ->      *)
(*   worker handles it (stores a ProcessedNote row, completes the saga).    *)
(* Service Bus is at-least-once: a send can be repeated, a handler can      *)
(* fail and the message is redelivered, and after MaxDeliveries it is       *)
(* dead-lettered.                                                           *)
(*                                                                          *)
(* The two switches turn the design decisions into things TLC can break:    *)
(*   AtomicOutbox      TRUE  = note row and outbox row commit together      *)
(*                     FALSE = the app saves, then publishes later and can  *)
(*                             die in between                               *)
(*   IdempotentHandler TRUE  = the handler skips a note it already stored   *)
(*                     FALSE = every delivery adds a row                    *)
(* Abstraction: a queue holds a count of copies per note, not individual    *)
(* messages; delivery attempts are counted per note.                        *)
(***************************************************************************)
EXTENDS Naturals

CONSTANTS Notes, MaxSends, MaxDeliveries, AtomicOutbox, IdempotentHandler

VARIABLES
    saved,       \* notes committed in the app database
    pending,     \* saved but not yet in the outbox (only when AtomicOutbox = FALSE)
    outbox,      \* NoteCreated rows waiting in the outbox
    sends,       \* how many times each note was sent to the queue
    queue,       \* copies of each note's message in the queue
    deliveries,  \* failed handling attempts per note
    rows,        \* ProcessedNote rows per note in the worker database
    saga,        \* saga state per note
    dead         \* notes with a dead-lettered message

vars == <<saved, pending, outbox, sends, queue, deliveries, rows, saga, dead>>

Init ==
    /\ saved = {} /\ pending = {} /\ outbox = {}
    /\ sends = [n \in Notes |-> 0]
    /\ queue = [n \in Notes |-> 0]
    /\ deliveries = [n \in Notes |-> 0]
    /\ rows = [n \in Notes |-> 0]
    /\ saga = [n \in Notes |-> "none"]
    /\ dead = {}

\* The app saves a note.
AppSave(n) ==
    /\ n \notin saved
    /\ saved' = saved \cup {n}
    /\ IF AtomicOutbox
         THEN /\ outbox' = outbox \cup {n}
              /\ pending' = pending
         ELSE /\ pending' = pending \cup {n}
              /\ outbox' = outbox
    /\ UNCHANGED <<sends, queue, deliveries, rows, saga, dead>>

\* Only without the atomic outbox: the app records the message in a second step...
AppPublish(n) ==
    /\ n \in pending
    /\ pending' = pending \ {n}
    /\ outbox' = outbox \cup {n}
    /\ UNCHANGED <<saved, sends, queue, deliveries, rows, saga, dead>>

\* ...or dies before it does, and the message is never recorded.
AppCrash(n) ==
    /\ n \in pending
    /\ pending' = pending \ {n}
    /\ UNCHANGED <<saved, outbox, sends, queue, deliveries, rows, saga, dead>>

\* The outbox sends a message. The send can succeed and the delete from the outbox fail,
\* so the same message is sent again later (at-least-once). The last allowed send always deletes.
Flush(n) ==
    /\ n \in outbox
    /\ sends[n] < MaxSends
    /\ queue' = [queue EXCEPT ![n] = @ + 1]
    /\ sends' = [sends EXCEPT ![n] = @ + 1]
    /\ \/ outbox' = outbox \ {n}
       \/ /\ sends[n] + 1 < MaxSends
          /\ outbox' = outbox
    /\ UNCHANGED <<saved, pending, deliveries, rows, saga, dead>>

\* The worker handles a message and succeeds.
HandleOk(n) ==
    /\ queue[n] > 0
    /\ queue' = [queue EXCEPT ![n] = @ - 1]
    /\ rows' = [rows EXCEPT ![n] = IF IdempotentHandler /\ @ > 0 THEN @ ELSE @ + 1]
    /\ saga' = [saga EXCEPT ![n] = "completed"]
    /\ UNCHANGED <<saved, pending, outbox, sends, deliveries, dead>>

\* The worker fails. The message comes back, until MaxDeliveries, then it is dead-lettered.
HandleFail(n) ==
    /\ queue[n] > 0
    /\ IF deliveries[n] + 1 >= MaxDeliveries
         THEN /\ queue' = [queue EXCEPT ![n] = @ - 1]
              /\ dead' = dead \cup {n}
              /\ deliveries' = [deliveries EXCEPT ![n] = 0]
         ELSE /\ deliveries' = [deliveries EXCEPT ![n] = @ + 1]
              /\ UNCHANGED <<queue, dead>>
    /\ UNCHANGED <<saved, pending, outbox, sends, rows, saga>>

Quiescent ==
    /\ saved = Notes /\ pending = {} /\ outbox = {}
    /\ \A n \in Notes : queue[n] = 0

\* Nothing left to do: stay in this state (so a finished run is not reported as a deadlock).
Done == Quiescent /\ UNCHANGED vars

Next ==
    \/ \E n \in Notes : AppSave(n) \/ AppPublish(n) \/ AppCrash(n) \/ Flush(n) \/ HandleOk(n) \/ HandleFail(n)
    \/ Done

Fairness ==
    \A n \in Notes : WF_vars(AppSave(n)) /\ WF_vars(AppPublish(n)) /\ WF_vars(Flush(n)) /\ WF_vars(HandleOk(n))

Spec == Init /\ [][Next]_vars /\ Fairness

\* The same behaviours without any fairness: a worker that never gets scheduled is allowed. Used only to show
\* that EventuallyResolved really depends on fairness (NoteFlow.unfair.cfg is expected to fail).
SpecUnfair == Init /\ [][Next]_vars

(***************************** What must hold *****************************)

TypeOK ==
    /\ saved \subseteq Notes /\ pending \subseteq saved /\ outbox \subseteq saved /\ dead \subseteq saved
    /\ \A n \in Notes :
         /\ sends[n] \in 0..MaxSends /\ queue[n] \in 0..MaxSends
         /\ deliveries[n] \in 0..MaxDeliveries /\ rows[n] \in 0..MaxSends
         /\ saga[n] \in {"none", "completed"}

\* A saved note is always somewhere: still being recorded, in the outbox, in the queue,
\* stored by the worker, or dead-lettered. Never nowhere.
NoLostNote ==
    \A n \in saved :
        n \in pending \/ n \in outbox \/ queue[n] > 0 \/ rows[n] > 0 \/ n \in dead

\* The worker never stores the same note twice, however often the message arrives.
NoDuplicateRows == \A n \in Notes : rows[n] <= 1

\* A completed saga always has its row.
SagaMatchesRows == \A n \in Notes : saga[n] = "completed" => rows[n] >= 1

\* Reachability probes, not requirements. the two NoteFlow.reach-*.cfg files expect each to be violated, which proves the model
\* can dead-letter a note and can store one (a model that cannot reach a state proves nothing about it).
NeverDeadLettered == dead = {}
NeverStored == \A n \in Notes : rows[n] = 0

\* Every saved note ends up stored or dead-lettered (needs the fairness above).
EventuallyResolved == \A n \in Notes : (n \in saved) ~> (rows[n] >= 1 \/ n \in dead)

=============================================================================
