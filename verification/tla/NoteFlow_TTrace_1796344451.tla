---- MODULE NoteFlow_TTrace_1796344451 ----
EXTENDS Sequences, NoteFlow_TEConstants, NoteFlow, TLCExt, Toolbox, Naturals, TLC

_expression ==
    LET NoteFlow_TEExpression == INSTANCE NoteFlow_TEExpression
    IN NoteFlow_TEExpression!expression
----

_trace ==
    LET NoteFlow_TETrace == INSTANCE NoteFlow_TETrace
    IN NoteFlow_TETrace!trace
----

_prop ==
    ~<>[](
        saved = ({n1, n2})
        /\
        pending = ({})
        /\
        dead = ({})
        /\
        rows = ((n1 :> 1 @@ n2 :> 0))
        /\
        saga = ((n1 :> "completed" @@ n2 :> "none"))
        /\
        outbox = ({})
        /\
        queue = ((n1 :> 0 @@ n2 :> 1))
        /\
        deliveries = ((n1 :> 1 @@ n2 :> 1))
        /\
        sends = ((n1 :> 2 @@ n2 :> 1))
    )
----

_init ==
    /\ pending = _TETrace[1].pending
    /\ deliveries = _TETrace[1].deliveries
    /\ saga = _TETrace[1].saga
    /\ sends = _TETrace[1].sends
    /\ outbox = _TETrace[1].outbox
    /\ rows = _TETrace[1].rows
    /\ saved = _TETrace[1].saved
    /\ dead = _TETrace[1].dead
    /\ queue = _TETrace[1].queue
----

_next ==
    /\ \E i,j \in DOMAIN _TETrace:
        /\ \/ /\ j = i + 1
              /\ i = TLCGet("level")
        /\ pending  = _TETrace[i].pending
        /\ pending' = _TETrace[j].pending
        /\ deliveries  = _TETrace[i].deliveries
        /\ deliveries' = _TETrace[j].deliveries
        /\ saga  = _TETrace[i].saga
        /\ saga' = _TETrace[j].saga
        /\ sends  = _TETrace[i].sends
        /\ sends' = _TETrace[j].sends
        /\ outbox  = _TETrace[i].outbox
        /\ outbox' = _TETrace[j].outbox
        /\ rows  = _TETrace[i].rows
        /\ rows' = _TETrace[j].rows
        /\ saved  = _TETrace[i].saved
        /\ saved' = _TETrace[j].saved
        /\ dead  = _TETrace[i].dead
        /\ dead' = _TETrace[j].dead
        /\ queue  = _TETrace[i].queue
        /\ queue' = _TETrace[j].queue

\* Uncomment the ASSUME below to write the states of the error trace
\* to the given file in Json format. Note that you can pass any tuple
\* to `JsonSerialize`. For example, a sub-sequence of _TETrace.
    \* ASSUME
    \*     LET J == INSTANCE Json
    \*         IN J!JsonSerialize("NoteFlow_TTrace_1796344451.json", _TETrace)

=============================================================================

 Note that you can extract this module `NoteFlow_TEExpression`
  to a dedicated file to reuse `expression` (the module in the 
  dedicated `NoteFlow_TEExpression.tla` file takes precedence 
  over the module `NoteFlow_TEExpression` below).

---- MODULE NoteFlow_TEExpression ----
EXTENDS Sequences, NoteFlow_TEConstants, NoteFlow, TLCExt, Toolbox, Naturals, TLC

expression == 
    [
        \* To hide variables of the `NoteFlow` spec from the error trace,
        \* remove the variables below.  The trace will be written in the order
        \* of the fields of this record.
        pending |-> pending
        ,deliveries |-> deliveries
        ,saga |-> saga
        ,sends |-> sends
        ,outbox |-> outbox
        ,rows |-> rows
        ,saved |-> saved
        ,dead |-> dead
        ,queue |-> queue
        
        \* Put additional constant-, state-, and action-level expressions here:
        \* ,_stateNumber |-> _TEPosition
        \* ,_pendingUnchanged |-> pending = pending'
        
        \* Format the `pending` variable as Json value.
        \* ,_pendingJson |->
        \*     LET J == INSTANCE Json
        \*     IN J!ToJson(pending)
        
        \* Lastly, you may build expressions over arbitrary sets of states by
        \* leveraging the _TETrace operator.  For example, this is how to
        \* count the number of times a spec variable changed up to the current
        \* state in the trace.
        \* ,_pendingModCount |->
        \*     LET F[s \in DOMAIN _TETrace] ==
        \*         IF s = 1 THEN 0
        \*         ELSE IF _TETrace[s].pending # _TETrace[s-1].pending
        \*             THEN 1 + F[s-1] ELSE F[s-1]
        \*     IN F[_TEPosition - 1]
    ]

=============================================================================



Parsing and semantic processing can take forever if the trace below is long.
 In this case, it is advised to uncomment the module below to deserialize the
 trace from a generated binary file.

\*
\*---- MODULE NoteFlow_TETrace ----
\*EXTENDS IOUtils, NoteFlow_TEConstants, NoteFlow, TLC
\*
\*trace == IODeserialize("NoteFlow_TTrace_1796344451.bin", TRUE)
\*
\*=============================================================================
\*

---- MODULE NoteFlow_TETrace ----
EXTENDS NoteFlow_TEConstants, NoteFlow, TLC

trace == 
    <<
    ([saved |-> {},pending |-> {},dead |-> {},rows |-> (n1 :> 0 @@ n2 :> 0),saga |-> (n1 :> "none" @@ n2 :> "none"),outbox |-> {},queue |-> (n1 :> 0 @@ n2 :> 0),deliveries |-> (n1 :> 0 @@ n2 :> 0),sends |-> (n1 :> 0 @@ n2 :> 0)]),
    ([saved |-> {n1},pending |-> {},dead |-> {},rows |-> (n1 :> 0 @@ n2 :> 0),saga |-> (n1 :> "none" @@ n2 :> "none"),outbox |-> {n1},queue |-> (n1 :> 0 @@ n2 :> 0),deliveries |-> (n1 :> 0 @@ n2 :> 0),sends |-> (n1 :> 0 @@ n2 :> 0)]),
    ([saved |-> {n1},pending |-> {},dead |-> {},rows |-> (n1 :> 0 @@ n2 :> 0),saga |-> (n1 :> "none" @@ n2 :> "none"),outbox |-> {n1},queue |-> (n1 :> 1 @@ n2 :> 0),deliveries |-> (n1 :> 0 @@ n2 :> 0),sends |-> (n1 :> 1 @@ n2 :> 0)]),
    ([saved |-> {n1},pending |-> {},dead |-> {},rows |-> (n1 :> 0 @@ n2 :> 0),saga |-> (n1 :> "none" @@ n2 :> "none"),outbox |-> {n1},queue |-> (n1 :> 1 @@ n2 :> 0),deliveries |-> (n1 :> 1 @@ n2 :> 0),sends |-> (n1 :> 1 @@ n2 :> 0)]),
    ([saved |-> {n1},pending |-> {},dead |-> {},rows |-> (n1 :> 1 @@ n2 :> 0),saga |-> (n1 :> "completed" @@ n2 :> "none"),outbox |-> {n1},queue |-> (n1 :> 0 @@ n2 :> 0),deliveries |-> (n1 :> 1 @@ n2 :> 0),sends |-> (n1 :> 1 @@ n2 :> 0)]),
    ([saved |-> {n1},pending |-> {},dead |-> {},rows |-> (n1 :> 1 @@ n2 :> 0),saga |-> (n1 :> "completed" @@ n2 :> "none"),outbox |-> {},queue |-> (n1 :> 1 @@ n2 :> 0),deliveries |-> (n1 :> 1 @@ n2 :> 0),sends |-> (n1 :> 2 @@ n2 :> 0)]),
    ([saved |-> {n1, n2},pending |-> {},dead |-> {},rows |-> (n1 :> 1 @@ n2 :> 0),saga |-> (n1 :> "completed" @@ n2 :> "none"),outbox |-> {n2},queue |-> (n1 :> 1 @@ n2 :> 0),deliveries |-> (n1 :> 1 @@ n2 :> 0),sends |-> (n1 :> 2 @@ n2 :> 0)]),
    ([saved |-> {n1, n2},pending |-> {},dead |-> {},rows |-> (n1 :> 1 @@ n2 :> 0),saga |-> (n1 :> "completed" @@ n2 :> "none"),outbox |-> {n2},queue |-> (n1 :> 0 @@ n2 :> 0),deliveries |-> (n1 :> 1 @@ n2 :> 0),sends |-> (n1 :> 2 @@ n2 :> 0)]),
    ([saved |-> {n1, n2},pending |-> {},dead |-> {},rows |-> (n1 :> 1 @@ n2 :> 0),saga |-> (n1 :> "completed" @@ n2 :> "none"),outbox |-> {},queue |-> (n1 :> 0 @@ n2 :> 1),deliveries |-> (n1 :> 1 @@ n2 :> 0),sends |-> (n1 :> 2 @@ n2 :> 1)]),
    ([saved |-> {n1, n2},pending |-> {},dead |-> {},rows |-> (n1 :> 1 @@ n2 :> 0),saga |-> (n1 :> "completed" @@ n2 :> "none"),outbox |-> {},queue |-> (n1 :> 0 @@ n2 :> 1),deliveries |-> (n1 :> 1 @@ n2 :> 1),sends |-> (n1 :> 2 @@ n2 :> 1)])
    >>
----


=============================================================================

---- MODULE NoteFlow_TEConstants ----
EXTENDS NoteFlow

CONSTANTS n1, n2

=============================================================================

---- CONFIG NoteFlow_TTrace_1796344451 ----
CONSTANTS
    Notes = { n1 , n2 }
    MaxSends = 2
    MaxDeliveries = 2
    AtomicOutbox = TRUE
    IdempotentHandler = TRUE
    n1 = n1
    n2 = n2

PROPERTY
    _prop

CHECK_DEADLOCK
    \* CHECK_DEADLOCK off because of PROPERTY or INVARIANT above.
    FALSE

INIT
    _init

NEXT
    _next

CONSTANT
    _TETrace <- _trace

ALIAS
    _expression
=============================================================================
\* Generated on Fri Dec 04 00:34:12 UTC 2026