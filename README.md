# Fuaran.MVU

A model-update-view runtime whose message loop is formally proved, whose components are pure, and
whose effects are values.

[Build and test a counter component](docs/getting-started.md) - A runnable F# example.

**Status: the runtime, its gate, its session log, its React adapter, its browser package, its remote session and event sourcing.** Eight packages. `Fuaran.MVU.Kernel` holds the proved parts
the loop is built from: a drain buffer (the queue for single-threaded hosts), a fixed-capacity ring (the
queue for hosts that must refuse) and a keyed resource diff. `Fuaran.MVU` is the runtime: the component,
the step type with its follow-ups, the stamp, envelopes with their authors, kinds and the interpreter, the
decision seam, the step machine — each message's chain computed whole, decided as a unit, then committed,
parked or refused — and the gate: each principal acts through its own registry, built on the published
`Fuaran.Core.Function` and `Fuaran.Core.AiSurface` packages, a step is decided through Core's guarded decision,
and an approval is a grant bound to one parked step as it was previewed. The step machine and the gate are each
held to an F\* model by a differential test on .NET and under Fable. `Fuaran.MVU.Session` is the optional session log: a host that
attaches it records each decided step in a `Fuaran.Core` op-stream, under its own disclosure function, and can
replay and restore the session; a host that attaches none records nothing and takes no code for it.
`Fuaran.MVU.React` mounts a component in React: one render per drain through a store React subscribes to, hydration, hot reload in development only, a bridge for views that are React elements, and an after-the-next-paint effect kind. `Fuaran.MVU.Browser` performs the standard client kinds (the client effects of `Fuaran.ClientEffects`, storage and the timers), each registered with its classes so the gate decides it, on a browser host. `Fuaran.MVU.Remote` runs a component on a server for a view shown elsewhere: its channel is one call (an event up) and one stream (frames down), generic in the frame body; the client sends events, never messages, which the host's resolver turns into messages against the view last sent; the server stamps the connection's principal; sequence numbers strictly increase; a resync resends view frames or a baseline and never a client effect; the event call is never batched; and the inbound queue is the kernel's fixed ring, whose refusal the client is sent. Its host may call it, and its performers may answer, on any thread: the session queues what it is delivered and runs one thing at a time. `Fuaran.MVU.EventSourcing` is event sourcing as pure functions: an aggregate as a decider, a command handled as one guarded append and stored once however often it is retried, an aggregate rehydrated by a fold that decides nothing, and read models that resume at any record, each proved in F\* and held to the code by a differential test; and the same on the loop, an aggregate as a component whose appends are effects the gate decides, and a reaction whose messages are stored events. `Fuaran.MVU.Testing` is the harness an application's tests run a component on, and the audit that runs its performers against the classes their kinds declare. A host names its decision, and there is no default: the gate's, or `Decide.allowAll` for a host without a registry. The design's
prototype is not part of this repository; see [DECISIONS.md](DECISIONS.md) D4 and D31. What is promised, and at which level, is
[`STABILITY.md`](STABILITY.md) and the claims ladder [`proofs.json`](proofs.json).

## What it is

- **A component is pure.** `init`, `update`, `resources` and `view` are functions from values to
  values. `update` returns the next model and a list of steps: effects to perform, as values, and
  follow-up messages. It never returns a function and never performs anything. A parent is built
  from children of the same type, and an application is a root component
  ([DECISIONS.md](DECISIONS.md) D6).
- **A host interprets.** For each effect the host names a registered kind and supplies a performer.
  An effect is one-shot: it has one answer or none.
- **Anything long-lived is a resource.** A stream, a listener, a cancellable call or a query kept
  fresh exists while the model lists it. A keyed diff starts what appears, stops what vanishes and
  restarts what changed, every stop before every start in key order, so nothing can be started and
  forgotten ([DECISIONS.md](DECISIONS.md) D25).
- **A message is decided before it is applied.** The runtime computes what a message and its
  follow-ups would do, puts that to a gate, and then applies all of it, parks all of it for
  approval, or refuses all of it.
- **Authority follows authorship.** Every message carries the principal that wrote it, and each
  principal acts through its own registry.
- **The kernel is proved.** A queue for each kind of host, a keyed diff, the step machine and the gate, each
  with a model tied to the shipped code by a differential test; the gate's model takes Core's proved join as
  its one premise. What is proved, tested, assumed and not claimed is written down, as data, in
  [`proofs.json`](proofs.json).

## Running an application on the runtime

```fsharp
open Fuaran.MVU

let counter : Component<unit, Model, Msg, NoEffect, NoResource, View> =
    Component.plain init update (fun _ -> Map.empty) view

let interpreter = Interpreter.create kinds effect resource          // the host's kinds and performers
let host = Host.create Decide.allowAll clock seed render            // the decision is named: every step is allowed
let runtime = Runtime(counter, interpreter, host, ())
runtime.Start()                                                     // paints Init's model, runs Init's steps
runtime.Dispatch(Increment, User "alice") |> ignore                 // accepted, decided, committed, rendered
```

Nothing supplies a decision the host did not name (`DECISIONS.md` D50). `Decide.allowAll` runs every author's steps, an
agent's included; a host whose authors differ names a gate's decision instead, as in
[A registry per principal, and a grant](#a-registry-per-principal-and-a-grant).

A test runs the same component on the harness: `let run = Harness.start Decide.allowAll counter ()`, then
`run.Send`, `run.Performed`, `run.Answer`, `run.Model`. A component's `Update` reads a stamp the runtime fixed when it
accepted the message; a test supplies one with `Stamp.forTest`.

### A kind, its performer and its replies

A kind declares the message kinds its answers may be, and a performer names the kind of each message it hands over;
the runtime refuses, at acceptance, a message its kind does not declare (`NotAccepted.ReplyUndeclared`). A performer is
handed its placement: the sequence number of the step that emitted the effect and the effect's position in it, the
same on every attempt, a restore's included, so it can key idempotency on it.

```fsharp
let saveKind =
    { Id = "notes/save"; Shape = Call; Classes = set [ "writes" ]; Determinism = Set.empty
      Answers = FirstParty; Replies = [ "Saved" ] }

let effect (Save note) : Handled<Msg> =
    { Invocation = { Kind = "notes/save"; Args = Some note.Id; Destination = Local }
      Perform =
        fun placement ->
            let key = sprintf "%d/%d" placement.Sequence placement.Position     // stable across a restore
            Reply(fun deliver -> store.Save(key, note, fun () -> deliver "Saved" (Saved note.Id))) }
```

The runtime calls `effect` to describe the step before it decides it, and performs nothing until the step commits. If
`effect` itself throws there, or the function that describes a resource does, the step is refused whole as
`Refusal.DescriptionThrew`: it is recorded and reported, the interpreter's `Refused` may answer it with a message, and the
next queued message runs.

### A long job that streams and then ends

An effect has one answer or none, so a job that reports as it goes (a model call, an import, a cell of code) is a
resource: the model holds the run, the listing names it, its events arrive as messages, and its last message clears
it. `Run` is that pattern written once (`DECISIONS.md` D42). In the model, `Run.start` takes the next number,
`Run.finish` ends the run it names and leaves any other alone, `Run.stop` ends the one in flight, and `Run.resource`
lists it under its number. At the host, `Run.started` turns a job into a resource: each start hands the job its own
stop signal (a `CancellationToken`) and an emitter that takes each event with its message kind, as a resource's own
emitter does, and sends one end when the job returns, one fault when it throws, and neither once it was stopped.

```fsharp
type Msg =
    | Ask of string | Stop | Token of int * string | Asked of int * string
    | Answered of int * string | Failed of int * string
type Resource = Generation of number: int * prompt: string

let update msg model =
    match msg with
    | Ask prompt -> { model with Job = Run.start prompt model.Job }, []      // the button: a new run, a new number
    | Stop -> { model with Job = Run.stop model.Job }, []                     // the run leaves the listing
    | Token(_, text) -> { model with Text = model.Text + text }, []
    | Asked(_, question) -> { model with Question = Some question }, []
    | Answered(n, _) | Failed(n, _) -> { model with Job = Run.finish n model.Job }, []

let resources model =
    Run.resource "generation" (fun n prompt -> Generation(n, prompt)) model.Job |> Option.toList |> Map.ofList

let kinds = { End = "answered"; Fault = "failed" }   // the kind's Replies declares these and every event kind

let resource _ (Generation(n, prompt)) : Started<Msg> =
    Run.started { Kind = "model/generate"; Args = Some prompt; Destination = Local } kinds
        (fun answer -> Answered(n, answer)) (fun ex -> Failed(n, ex.Message))
        (fun stop emit ->
            async {
                let! stream = client.Generate(prompt, stop)                 // pass the signal on where it is taken
                for token in stream do
                    if not stop.IsCancellationRequested then emit "token" (Token(n, token))
                emit "asked" (Asked(n, "Keep this answer?"))               // each event names its own kind
                use _ = Run.onStop stop (fun () -> review.Decline())       // a stop releases what the job waits on
                return! review.Wait()                                    // the answer, once a person has read it
            })
```

Pressing Stop makes the model idle, so the run's entry leaves the listing and the runtime stops its resource, which
raises that run's signal and no other's. Stopping is asked, not forced: a job that cannot stop part-way runs on, and
nothing it sends after the stop is delivered, whatever its kind. An event of a kind the run's kind does not declare in
`Replies` is refused as `ReplyUndeclared`, as any resource's is, and the run goes on. Use `Run.onStop` to release a wait rather than registering on the token
yourself: under Fable a registration made after the stop is never called. Do not use `Run` for a timer, a listener
or a subscription: those have no end, and a resource listed while the model wants it is already the whole pattern.

### A registry per principal, and a grant

The gate registers the host's kinds once in Core's capability registry, tightens it per principal, and decides
each step through Core; a person's approval is a grant the host mints for one parked step.

```fsharp
let restrictions principal =
    match principal with
    | Agent _ -> [ ApprovalFor(set [ "writes" ]); Refusing(set [ "egress" ]) ]   // an agent asks before it writes
    | Foreign _ -> [ Only Set.empty ]                                            // a foreign source may do nothing
    | User _ | Host -> []                                                        // the host's registry as it is

let gate = Gate.create kinds [ egressAllowList ] restrictions Gate.allowAll |> Result.defaultWith failwith
let decide = Gate.mount gate interpreter |> Result.defaultWith (fun missing -> failwithf "uncovered kinds: %A" missing)
let host = Host.create decide clock seed render                         // the gate's decision, named
let runtime = Runtime(app, interpreter, host, ())

// A model's reply parks: the person who reads the preview on the host's controls approves it.
let parked = runtime.Parked.Head
let grant = Gate.grant gate parked (User "alice") (clock () + 60_000L)   // one step, as previewed, for a minute
runtime.Approve grant |> ignore                                          // commits, or refuses as stale
```

No message can carry a grant, the author of a step cannot approve it, a grant is spent the moment it is
presented, and every refusal of the host's registry stands for every principal.

A principal who would need approval for a step cannot be the one who approves it: an agent under `ApprovalFor` a class
cannot approve another agent's step of that class, and neither can a principal whose own `Gated` gate asks. So a host
that puts `ApprovalFor` on every principal, its human approvers included, leaves no one able to approve. To ask approval
of everyone, ask through a host gate (`Gate.create`'s second argument): the grant lifts a host gate's ask, and a
principal whose own restrictions neither ask nor refuse can approve.

An approver who is asked too often stops reading, so a host can bound how often one principal's steps are put to a
person. The budget counts asks, not steps: a step allowed outright costs nothing, and so does a preview. Past the
limit a step that needs approval is denied whole, with the fixed reason `Gate.ApprovalBudgetSpent`, and is not parked.

```fsharp
let budget =
    ApprovalBudget(fun principal ->
        match principal with
        | Agent _ -> Some(ApprovalLimit.PerSpan(10, 3_600_000L))   // ten asks in any hour; or PerSession 10
        | _ -> None)                                               // no limit

let runtime = Runtime(app, interpreter, budget.Attach host, ())   // one budget per session
```

A budget bounds how often a person is asked. It does not make them read what they approve, and it does not show that
they did. The best way to keep asks rare is a policy that allows the common case. A limit is per principal as the host
names it, so an agent given a new id starts a new count. To carry the count across a restore, see
[A session log, replayed and restored](#a-session-log-replayed-and-restored).

### Auditing a performer against its kind's classes

The gate decides a step from the classes its kinds declare. Nothing in the runtime checks that a kind's performer keeps
to them: a kind registered without `egress` whose performer makes a call out is decided wrongly, and every proof still
holds. `Audit`, in `Fuaran.MVU.Testing`, lets an application's tests check it. The test wraps each capability the
performers use under its class, builds the application's own interpreter over them, and gives a sample of each effect
and each resource.

```fsharp
open Fuaran.MVU.Testing

// `interpreterOver` is the application's own; `send` and `save` are a test's stand-ins for what it calls.
let audited =
    Audit.run
        (fun recorder ->
            interpreterOver { Send = recorder.Wrap("egress", send); Save = recorder.Wrap("writes", save) })
        [ SaveNote "n1"; Publish "n1" ]                  // a sample of each effect
        [ ResourceKey.constant "feed", Feed ]            // and of each resource, with its key

Audit.failures audited   // empty is a pass
// "notes/save: its performer touched the class egress, which the kind does not declare"
// "notes/share: unaudited, no sample of it was performed"
```

A kind with no sample is reported as unaudited, never as clean. A performer that makes its later calls after it has
returned, as one built on promises does, is audited with `Audit.start`: let those calls happen, then call `Finish`.

**What the audit cannot see.** It sees a call only through a capability the test wrapped. A performer that opens its own
connection, or holds the store itself, passes. So does one whose samples do not take the path that makes the call. And
the audit believes the class a capability was wrapped under. A capability left unwrapped shows as a class the kind
declares and its performer never touched, which is no failure: compare `Touched` with `Declared` in the answer to find
it. A clean audit is evidence about the samples, not a proof
about the performer. `proofs.json` keeps the two apart: `performer-classes-audited` is tested, and
`performer-unwrapped-call` is assumed.

The kinds of `Fuaran.MVU.Browser` are audited in this repository. An application that embeds them wraps its DOM in one
call, `BrowserHost.touching recorder.Touch dom`, which knows the class of each of the DOM's members.

### A session log, replayed and restored

Nothing is recorded unless the host attaches a sink. The log is a Core op-stream; the host decides what each field
discloses, and a withheld value is recorded as a keyed commitment. The runtime itself keeps only the recent steps in
memory: `Runtime.Log` is a ring of `Fuel.Log` records (1,024 by default; zero keeps none), and `Runtime.LogDropped`
says how many it dropped, so the whole history is the sink's. Two more holdings are bounded by the
fuel: at most `Fuel.Parked` steps await approval (256 by default; a step beyond it is denied), and `Runtime.Refusals`
keeps the most recent `Fuel.Refusals` refusals (1,024 by default), counting the rest in `Runtime.RefusalsDropped`.
An `ApprovalBudget`, where a host uses one, holds two numbers for each step it counted, for as long as the host keeps it.
The rest grow with the host's own work, and no fuel limits them. The runtime holds one token for each effect whose
reply is outstanding, until the reply arrives, its performer throws or the runtime terminates. It holds one entry for
each resource the model asks for, whether running or held because its start threw. The queue of waiting messages is
the host's choice: `Queue.bounded` refuses a message beyond its capacity, and the default, `Queue.growing`, grows with
what is waiting, up to 2^30 slots.

```fsharp
open Fuaran.MVU.Session

let options =
    { SessionOptions.create "notes" "1.0" codec key with                 // key: a CommitmentKey the host holds
        Disclose = fun path _ -> if path = Paths.message "body" then Withheld else Shown
        OnWithheld = fun field value -> vault.[field.Commitment] <- value } // the host's vault, for a later replay
let session = Session.Open(options, Store.inMemory ()) |> Result.defaultWith failwith
let runtime = Runtime(app, interpreter, { host with Record = session.Record }, ())

// Later, over the same store (a durable one, to outlive the process: below): replay performs nothing,
// then restore resumes the runtime and the log.
let reveal (field: WithheldField) = match vault.TryGetValue field.Commitment with | true, v -> Some v | _ -> None
let records = session.Records |> Result.defaultWith failwith
let folded = Log.replay app () interpreter options reveal records |> Result.defaultWith (failwithf "%A")
let idempotent = Log.declareIdempotent interpreter [ "save" ] |> Result.defaultWith (failwithf "%A")
let restored =
    Log.restore app () interpreter host { Idempotent = idempotent; Interrupted = fun e -> Some(Interrupted e) } session folded
restored.Start()   // re-sends each outstanding save under its first placement; every other is answered `Interrupted`
```

**Where the log is kept is the host's choice.** `Store.inMemory` is gone with the process. `Store.ofStreamStore` keeps
the log in a stream of any store of the `Fuaran.StreamStore` library, and a host that wants files passes the one in
`Fuaran.StreamStore.Files`. This package references the library's port and no store, and touches no file. A browser
host that keeps its log in storage of its own passes `Store.lines` two functions, one that appends a line and one that
reads the text back.

```fsharp
open Fuaran.StreamStore                                                  // the host references Fuaran.StreamStore.Files

let store = Store.ofStreamStore options.HashFn (FileStore.create "sessions") "session/7"
let session = Session.Open(options, store) |> Result.defaultWith failwith
```

Over a stream, every append is made at the head its record hangs from. A second session over the same log is refused at
its next step and is never interleaved, and while the file store holds a stream no other process reads or writes it. The
store must answer before its act returns, as the library's memory, file and SQLite stores do.

A step the store did not take raises `NotRecorded` from `Session.Record`, and so out of the call that ran the step. Its
`Fault` says why, as a case and not as a text, and `AppendFault.mayHaveLanded` whether the log may hold the step all the
same:

| Fault | In the log? | The session |
|---|---|---|
| `Stale` | no: another writer appended first | must be restored |
| `Indeterminate` | nobody knows: the storage failed after the write was asked for | must be restored |
| `Unanswered` | not yet: the store answers after the call | must be restored, over a store that answers at once |
| `Held` | no: another live process holds the log | can record again |
| `Unavailable` | no: the store could not do it | can record again |
| `Unwritable` | no: the record cannot be kept as it is | can record again, but not that step |

The **runtime** is another matter. It installs a step before it records it, so after any of the six its model is a step
ahead of the log. Drop it, and restore from the log.

An approval budget's count is in the log: it is the steps recorded as parked. `Log.restore` puts the session's sink in
place of the host's own `Record`, so a host with both counts at the store, where every record arrives. A new budget over
the same store then holds the count the session had, and a restore gives an agent no fresh one. It is safe to count a
step at the store and through `Attach` too: a step is counted once. Hand `Log.restore` the attached host, whose
decision the budget bounds.

```fsharp
/// The store a session with a budget is opened over, before a restore and after it.
let counting (budget: ApprovalBudget) (store: Store) =
    let note (record: OpRecord<Entry>) =
        match record.Op with
        | Entry.Step({ Outcome = EntryOutcome.Parked _ } as step) ->
            budget.Asked(step.Author, step.Stamp.Sequence, step.Stamp.At)
        | _ -> ()

    store.Records() |> Result.defaultWith failwith |> List.iter note     // what the log already holds
    { store with Append = fun record -> store.Append record |> Result.map (fun () -> note record) }

let session = Session.Open(options, counting budget store) |> Result.defaultWith failwith
```

### An aggregate whose events are stored

`Fuaran.MVU.EventSourcing` is the pure half of event sourcing (`DECISIONS.md` D53). An aggregate's logic is a
**decider**, three values: an initial state, a decision, and a total `Evolve`. What a stream stores is the events
decided, and every later reading folds them. It never decides them again.

```fsharp
open Fuaran.Core
open Fuaran.MVU
open Fuaran.MVU.EventSourcing
open Fuaran.StreamStore

type Event = | Paid of amount: int * at: int64 | Taken of amount: int
type Command = | Pay of int | Take of int
type Refusal = | Short of held: int

let decider: Decider<Command, Event, int, Refusal> = {
    Initial = 0
    Decide =
        fun stamp command held ->
            match command with
            | Pay amount -> Ok [ Paid(amount, stamp.At) ]   // the time and any fresh id come from the stamp
            | Take amount when amount > held -> Error(Short held)
            | Take amount -> Ok [ Taken amount ]
    Evolve =
        fun held event ->
            match event with
            | Paid(amount, _) -> held + amount
            | Taken amount -> held - amount
}

let ledger = Aggregate.create decider codec     // codec: an event as one JSON value, and back
```

A command is handled as one transaction: decided against the aggregate as it was read, then stored by one guarded
append, every event or none. `store` is any `Fuaran.StreamStore` store; this package defines none.

```fsharp
let pay (stamp: Stamp) =
    let command = Command.create "till-3" 0 stamp (Pay 5)   // who sends it, its place under the stamp, the stamp

    Stored.rehydrate ledger store "ledger/7"                // one verified read and the fold
    |> Reply.bind (fun read ->
        match read with
        | Error fault -> Reply.now (Error(StoredRefusal.Unread fault))
        | Ok current -> Stored.handleWithin 3 ledger store "ledger/7" (Human "ada") command current)
```

- **A retry is the same command again.** It carries the same key, so its events are stored once. A store that takes keys
  is given it; for one that does not, the stream's own index of keys is the guard. Give each runtime that writes one
  stream a writer's name of its own: a stamp's ids are unique within one session's seed and no further.
- **`handleWithin` decides again when the stream has moved**, at most as often as it is told. `handle` answers `Stale`.
- **A command that decides no events stores nothing** and takes no key, so a retry of it is decided again.
- **A stream that lost its first rows is refused**, not folded from where it now starts. Resuming from a stored state is
  Core's `Snapshots`, over `Aggregate.stream`.

A **read model** is a view folded from the store's feed, across the streams it says it reads. It takes as many entries
at a time as the host asks for, and stopping makes no difference to where it arrives:

```fsharp
let takings: ReadModel<Event, int> = {
    Name = "takings"
    Reads = fun stream -> stream.StartsWith "ledger/"
    Initial = 0
    Apply = fun total _ fact -> match fact.Event with Paid(amount, _) -> total + amount | Taken _ -> total
}

let next = ReadModel.catchUp takings (Facts.binding ledger.HashFn codec) feed 100   // from a checkpoint to the next
```

The host keeps the checkpoint, its view and position together, under the read model's `Name`.

A decider is tested as data, with no test framework and no store: given these events, when this command, then these events
or this refusal.

```fsharp
Scenario.failures decider [
    { Name = "no more is taken than is held"
      Given = [ Paid(3, 0L) ]; At = Stamp.forTest 5L; When = Take 4; Then = Error(Short 3) }
]   // the scenarios that decided something else, as sentences; [] when all hold
```

#### An aggregate on the loop

`AggregateComponent` is an aggregate as an ordinary component (`DECISIONS.md` D55). A command is a message. Deciding it
asks for one effect, the append, and **the model moves when the store answers and not before**. The worked example is
[`samples/SeatBooking/`](samples/SeatBooking/), a sailing whose seats are reserved, confirmed, cancelled and released:

```fsharp
let sailing = Sailing.aggregate rules                       // the decider and its codec, as above

let desk =
    AggregateComponent.create
        sailing
        { Writer = "desk-1"; Actor = Actor.Agent("seat-booking", "1", "desk-1"); Retries = 3 }
        id                                                  // the view: the model as it is

let interpreter = StreamPerformers.interpreter sailing store
let runtime = Runtime(desk, interpreter, host, Sailing.stream "dover-0900")

runtime.Start()                                             // reads the stream, and then takes commands
runtime.Dispatch(AggregateMsg.Ask(Reserve("1A", "ada", None)), User "ada") |> ignore
runtime.Model.Current                                       // the aggregate, as of the last record known to be stored
runtime.Model.Last                                          // what the last command came to
```

- **It takes one command at a time.** One asked while another is being stored is answered `Busy`, and one asked before the
  stream is read `NotOpen`. Neither is kept and sent later: ask again.
- **When the stream has moved**, it reads what was added, folds it and decides again, as often as `Retries` allows. It
  offers events again only if they are the very events the sender's step was admitted with. Otherwise the command is `Moved`.
- **An agent's command waits for a person, with no code here for it.** `es/append` is registered as a kind that `writes`. A
  gate that asks approval for an agent's writes parks the step, with the records it would store in the approver's sight.
  `Desk.gate` in the sample is that rule, in one line.
- **The stream is the state's one source.** A component restored from its session's log drops the state the log gives it and reads
  the stream. Declare `es/append` idempotent (`Log.declareIdempotent interpreter [ "es/append"; "es/read" ]`), and an
  append the process did not live to see answered is sent again under its first key and stored once. Restore with
  `Interrupted = fun _ -> Some AggregateMsg.Interrupted` for a kind not declared.
- **From outside text, admit `Ask`, `AskAs` and `Reopen` alone.** The other messages are the store's answers.

A **reaction** is a component whose messages are events. It lists a subscription to the store's feed as a resource, and
takes each record of the streams it follows once and in order:

```fsharp
| Feed(FeedMsg.Recorded delivered) ->
    match Reaction.take delivered model.Reading with
    | Taken.Again -> model, []                              // handed over before: a restored reaction is handed its records again
    | Taken.Missed reading -> { model with Reading = reading }, []   // a full queue turned one away: read again from there
    | Taken.Next reading -> react delivered { model with Reading = reading }
```

Delivery is at least once, and never exactly once across a restore. So a reaction that sends a command keys it on the record,
`AggregateMsg.AskAs(Reaction.key model.Reading position, command)`, and the command is stored once however often the record
comes. In the sample, `Lapse.fs` follows a sailing's reservations, sets a timer for each, and frees a seat nobody confirmed.

The sample's events are declared once, in `Idl/Vocabulary.fs`, and the F# types and their text are generated from it:
`dotnet run --project samples/SeatBooking/Idl -- samples/SeatBooking/Generated`. Its scenarios run with the suite over the
memory store on .NET and under Fable, and over a SQLite file on .NET. It is built here and not packed.

#### When an event changes

**A stored event is a fact, and its case is never edited or removed.** Renaming the F# case is nothing
while its text stays as it was. A breaking change is a **new case beside the old**, and a function that maps the old case to the new one
before `Evolve`:

```fsharp
type Event =
    | PaidV1 of amount: int                 // stored streams hold it, so it stays, and encodes as it always did
    | Paid of amount: int * at: int64
    | Taken of amount: int

let current = function PaidV1 amount -> Paid(amount, 0L) | event -> event
let decider = Decider.upcasting current { Initial = 0; Decide = decide; Evolve = evolve }   // evolve sees current cases
```

The upcast is never in the codec. Core checks a stream's hashes over its events encoded again, so a decoder that turned
an old event into a new one would make every stream that holds it read as tampered with. Keep one stored line of every
case there has ever been in the application's tests, and run `Corpus.events` over them, and `Corpus.stream` over a stored
stream: each says what no longer decodes, or no longer encodes to the bytes it was stored as.

That a command through the loop comes to what one handled command comes to, and that no run of a component breaks the fold,
are proved of a second model and held to the code the same way.

Other writers are free to append between every two acts, and the models have them do so; what they do not have is a store
that lets two appends at one head both land. That a store serialises a stream, and that an application's `Evolve` and
`Decide` are functions, are assumed, each with a row in [`proofs.json`](proofs.json).

### Mounting in React

`Fuaran.MVU.React` mounts a component in a React application. The runtime renders once per drain, and each render is
published to a store React reads through `useSyncExternalStore`. A component whose view is a React element (a Feliz
view, today) runs through the element-view bridge. Hot reload carries the model across a development reload and is
compiled out of a production build.

```fsharp
open Fuaran.MVU.React

let app : Component<unit, Model, Msg, Effect, Resource, ElementView<Msg>> =
    Component.plain init update resources (ElementView.ofView view)   // view: Model -> (Msg -> unit) -> ReactElement

// The interpreter registers "after the next paint" and routes the application's case to its performer.
let interpreter =
    Interpreter.create (AfterPaint.kind :: kinds) (function
        | WaitForPaint answer -> AfterPaint.handle (Live.timing ()) answer
        | other -> effect other) resource

let mounted = Live.elements "app" Fresh host app interpreter ()       // `Hydrate` over server-rendered markup
mounted.Dispatch Increment |> ignore
mounted.Unmount()                                                     // nothing from it is accepted after
```

A view that reads slices of the model takes a store made before the mount (`MountOptions.Store`) and
`ModelStore.useSelector`. A component whose view is an element view cannot mount a governed surface:
`Governed.admit` does not compile for it.

### The standard client kinds in the browser

`Fuaran.MVU.Browser` performs the effects nearly every browser application needs: the client effects of
`Fuaran.ClientEffects` (clipboard, navigation, history, focus, download, file read, print, confirm), storage, a one-shot
timer, and a repeating timer and the address as resources. Each kind is registered once with its classes (`reads`,
`writes`, `navigation`, `user-visible`), so a gate decides it; registering a performer permits nothing. An application
embeds the vocabulary as one case of its effect type, and maps the standard answers into its messages with one
function.

```fsharp
open Fuaran.ClientEffects
open Fuaran.MVU.Browser

type Effect =
    | Browser of StandardEffect
    | Save of Document

let update msg model =
    match msg with
    | Copy -> model, [ Do(Browser(Client(WriteToClipboard model.Text))) ]
    | AskDelete -> model, [ Do(Browser(Client(Confirm("Delete this?", "delete")))) ]
    | Answered(Confirmed("delete", true)) -> { model with Deleted = true }, []
    | _ -> model, []

// The standard kinds are registered before the application's own; the projection is the whole line for them.
let interpreter dom =
    StandardInterpreter.embed dom Answered (function Browser e -> Some e | _ -> None) (fun _ -> None) own

// `decide` is the gate's decision, or `Decide.allowAll` by name.
let host = Live.host decide render           // the growing queue, a continuation in a task of its own, console reports
let runtime = BrowserHost.mount host app (interpreter (Live.dom ())) ()
```

An application whose effects are only the standard ones uses `StandardEffect` as its effect type and
`StandardInterpreter.create dom Answered` as its interpreter. Its tests compare the standard effects as values under
`Fuaran.MVU.Testing`, and run the performers against a stand-in for `Dom` with no browser. A node address (`Focus`,
`ReadFileBody`) is an element id by default; a view that addresses its nodes another way replaces `Dom.Resolve`.

#### The browser's address

The address is read once as flags and observed as a resource (`DECISIONS.md` D39), so a host that routes by it writes
no listener of its own. `Live.href ()` gives the first value without an effect; while the model lists
`Location label`, each `popstate` and `hashchange` arrives as `LocationChanged href`. A push the component made itself
is not reported, since the component already knows it. The address is foreign content (kind
`fuaran.mvu.browser/Location`, class `reads`): parse it, never trust it.

```fsharp
let init (href: string) = { Route = Route.parse href }, []

let update msg model =
    match msg with
    | Answered(LocationChanged href) -> { model with Route = Route.parse href }, []
    | _ -> model, []

let resources model = Map.ofList [ ResourceKey.constant "address", Location "address" ]

let runtime = BrowserHost.mount (Live.host decide render) app (StandardInterpreter.create (Live.dom ()) Answered) (Live.href ())
```

### A remote session, from any thread

`Fuaran.MVU.Remote` runs a component on a server for a view shown elsewhere. A server has many threads, and a runtime
takes one at a time. The session sees to that itself (`Threads.Queued`, the default, [DECISIONS.md](DECISIONS.md) D54):
a client's call, an effect's answer, a resource's event, the host's own calls and the close each wait for a turn in one
queue, and whichever thread finds nobody inside runs the queue until it is empty. **The host serialises nothing.**

```fsharp
open Fuaran.MVU.Remote

let remote =
    { Remote.create resolve baseline patch outgoing.Enqueue with       // `Send` hands the frame on, and returns
        Notify = function
            | Notice.Threw ex -> log.Error ex                          // a step's own code threw: a store, say
            | _ -> () }

let session =
    match Session.Open(Channel.named "app", principal, remote) with
    | Ok session -> session
    | Error refusal -> failwithf "%A" refusal

let runtime = session.Run(app, interpreter, host, ())

session.Receive call        // from the connection's thread, whichever it is
session.Close()             // from any other
```

`session.Run` answers a `SessionRuntime`, not the runtime, so that no call can go round the queue. It carries the
host's `Dispatch`, `Approve`, `Reject` and `Preview`, and `State`, which reads the runtime whole. Each hands its result
to a function, since another thread may be inside when it is asked:

```fsharp
let approve (grant: Grant) : Task<bool> =
    let told = TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
    runtime.Approve(grant, function Ok known -> told.SetResult known | Error ex -> told.SetException ex)
    told.Task
```

What a host on a thread pool must do:

- **Take `Notice.Threw`.** A throw from the host's own code inside a step (a record that cannot be written) goes there,
  whichever thread ran the step, and the next delivery runs. A host that leaves `Notify` as `Remote.create` makes it has
  the exception raised instead, from whichever call was running the queue.
- **Keep what it supplies short.** `Send`, `Notify`, `Render`, `Record`, `Decide` and an `answer` run inside the
  session, and everything else waits for them. `Send` hands the frame to the transport and returns.
- **Bound its own resources.** Client calls that wait are bounded by `Remote.Capacity`, and the client is told of those
  refused (`Refusal.Overrun`). An answer or an event is never refused for waiting, so a resource that emits faster than
  the session can step is held in memory.

What it must not do:

- **Wait, inside the session, for the session.** A performer or a host function that blocks until another delivery has
  run waits for ever: that delivery's turn comes after its own.
- **Take a return for an end.** When another thread is inside, `Receive` and `Close` return before their work is done.
  The `answer`, a notice, a frame and the host's `OnTerminated` say when it is.
- **Read the caller's surroundings.** A delivery may run on another caller's thread, so an `AsyncLocal`, a culture or a
  request's ambient context inside it is that thread's.
- **Take "one at a time" across sessions.** Each session has its own queue, so a store, a clock or a gate that two
  sessions share is called by two threads at once.

A host that already gives each session one thread at a time, a mailbox say, sets `Threads = Threads.Serialised` and pays
for no queue. `Threads.Checked` is that premise checked: a second thread is refused with an exception.

#### Which request caused a step

A server that traces its requests has a `traceparent` for the one that carried a client's call. Hand it over with the
call, and the session says which request caused a step, to the host and to its performers
([DECISIONS.md](DECISIONS.md) D56):

```fsharp
session.ReceiveTraced(call, traceparent)            // a `string option`: what the request carried, if anything

let host =
    { host with
        Record = fun record ->
            store.Write(record, session.TraceparentOf(StepOf.sequence record.Of)) }

// in the performer of a call to another service
Perform = fun placement -> Reply(fun deliver -> api.Send(request, session.TraceparentOf placement.Sequence, deliver "sent"))
```

Every step the call causes reports its value: the steps of its messages, those of their effects' answers, and so on,
whichever delivery they are run in and however late. The `Record` and `Report` hooks and a performer can ask from inside
the step, and a host from any thread afterwards. The decision (`Decide`) cannot: a step has no value until it is decided.

These steps have none, and `TraceparentOf` answers `None`:

- **A step started by a resource's event**, and everything it goes on to cause. The runtime records no cause for an
  event. One that arrives while a client's call is being run is not given that call's value.
- **A step the host dispatches** (`SessionRuntime.Dispatch`), from inside a client's call too, and the boot. A step the
  host approves keeps the value of the call that made it.
- **A step past the bound.** `Remote.Traces` is how many steps' values are held, 64 as `Remote.create` makes it. Only a
  step that has a value takes a place. Beyond the bound the oldest goes, and so does the value of what that step causes
  afterwards: an answer that comes later, or a parked step approved later, has none. Raise it where effects are slow and
  steps are many; zero holds none.
- **A step of another session.** The values are in this session's memory and nowhere else. The session log does not hold
  them, so a session started over an existing log begins with none, and a step replayed from a log has none.

The value is text the session holds and does not read. Nothing checks that it is a `traceparent`, **nothing bounds its
length**, and it is in no stamp, grant, record, frame or notice. A host that takes it from a request bounds it there: a
session holds up to `Traces` of them, and one for each message and call that waits.

### Composing children whose types the host does not know

Where a host composes a dynamic set of children whose model, message, effect and resource types it does not name
(`DECISIONS.md` D37), `Composition` erases each child at an `inline` registration boundary behind a manifest (`Kinds`
and host `Uses`) and a `ChildBody`:

```fsharp
type Msg = | ChildMsg of ChildValue | ...
type Effect = | ChildEffect of ChildValue | ...
type Resource = | ChildResource of ChildValue | ...
type Model = { Children: ChildrenState; ... }

let comp =
    Composition.create {
        Cases =
            { Msg = ChildMsg; TryMsg = (function ChildMsg v -> Some v | _ -> None)
              Effect = ChildEffect; TryEffect = (function ChildEffect v -> Some v | _ -> None)
              Resource = ChildResource; TryResource = (function ChildResource v -> Some v | _ -> None) }
        Registrations = [
            ChildRegistration.erasePlain { Id = "counter"; Kinds = []; Uses = [] } counterComp
            ChildRegistration.eraseEffects { Id = "notes"; Kinds = [ saveKind ]; Uses = [] } notesEffect notesComp
        ]
        Get = (fun m -> m.Children); Set = (fun s m -> { m with Children = s })
        Flags = (fun _ _ -> ()); Admit = (fun _ _ -> true)
        OnUninitialised = InitialiseAndDeliver; OnInitFailed = (fun _ _ -> [])
    }

let interpreter = Composition.interpreter comp ownInterpreter
// In update: `Composition.step comp stamp msg model` routes `ChildMsg`; `Composition.drop` / `reset` advance incarnations.
```

Every registration wrapper calling `ChildBody.erase` must stay `inline` down to the concrete message type so Fable's
type test recovers child messages without warnings, and each child value carries its `Id` and `Incarnation` so
dropped incarnations never receive late answers.

#### Loading a child's body on demand

A host with many children need not have every child's code at start (`DECISIONS.md` D38). It registers a child by
its manifest alone and links the body into a write-once table the first time the child is needed. The answer to a
load is a message carrying the child's id, never the body:

```fsharp
type Msg = | ChildMsg of ChildValue | Load of ChildLoad | ...
type Effect = | ChildEffect of ChildValue | LoadChild of string | ...
type Model = { Children: ChildrenState; Links: ChildLinks; ... }

let comp =
    Composition.create {
        // ...as above, with `ChildRegistration.manifestOnly chartManifest` among the registrations
        OnUninitialised = InitialiseAndDeliver
    }

let table = ChildTable<unit, View>()   // the host owns it; nothing in it is ever replaced

let linking =
    Linking.create
        { Msg = Load; TryMsg = (function Load l -> Some l | _ -> None)
          Effect = LoadChild; TryEffect = (function LoadChild id -> Some id | _ -> None) }
        (fun m -> m.Links) (fun l m -> { m with Links = l }) table comp

// The loader is the host's: it fetches the code however it likes and hands back a body erased where the child's
// types are concrete, or a reason it could not.
let loader: ChildLoader<unit, View> =
    fun id reply -> fetchChunk id (fun chart -> reply (Ok(ChildBody.erasePlain chart))) (Error >> reply)

let interpreter = Linking.interpreter linking loader ownInterpreter
// In update: `Linking.step linking stamp msg model` routes `ChildMsg` and `Load`. A message for `chart` before its
// body is linked is held and the body asked for; when `Load (Loaded "chart")` arrives the child is initialised and
// handed the held messages, in order. `Load (LoadFailed (id, reason))` records the failure; the next demand asks again.
```

`update` reads a body only for an id the host's own model says is linked, so the same messages against the same table
give the same models and the same effects. A replay therefore needs the bodies it ran against in the table first.

#### A live child's resources

A child lists its own resources from its own model, as any component does: a timer, a listener, a stream. The host
lists them for the children that are live (`DECISIONS.md` D40). Which children are live is the host's pure function of
its model, passed to the listing; a child that leaves the live set lists nothing, so the next diff stops every key it
held, and its model is kept:

```fsharp
type Model = { Visible: Set<string>; Children: ChildrenState; Links: ChildLinks; ... }

let live (m: Model) (id: string) = m.Visible.Contains id

let resources (m: Model) =
    Linking.resources linking live m   // or `Composition.resources comp live m` for bodies given at registration
    |> Map.fold (fun acc key r -> Map.add key r acc) (ownResources m)

// A child erased with its own handler starts its resources through it:
//   ChildBody.erase clockEffect clockTimer clock   // clockTimer: ResourceKey -> Clock.Resource -> Started<Clock.Msg>
```

Each child's key is listed under its id (`ResourceKey.prefix "clock" (ResourceKey.constant "timer")`, segments
`clock`, `timer`) and each description is wrapped with the child's id and incarnation (`Cases.Resource`), so two
children's equal descriptions are two instances, and a child initialised again restarts what it lists. The composed
interpreter (`Composition.interpreter` or `Linking.interpreter`) starts each one through its child's own handler,
handed the child's own key; an event from it reaches the incarnation that listed it, and one from a stopped instance
is refused. A handler that throws when it is asked for its resource has that step refused, and the other children's
resources run on. A throw in one child's `Resources` is not contained: the host's plan for that step is empty, as for any
`Resources` that throws (`STABILITY.md`).

## Running

```
pwsh ./run.ps1
```

Needs PowerShell 7, the .NET SDK that `global.json` pins, and Node. Seven stages: tools, format, build,
pack (the eight packages, which the package tests read), tests (the Expecto suite — the kernel's laws, the prototype's checks ported, the runtime's rules and the
ladder — then the prototype scripts), proofs (the pinned proof kit verifies the nine models, holds the
committed oracle to a fresh extraction and runs the differential hosts on .NET and under Node) and fable
(every law, the session log's included, and all five differentials under Node, then the React adapter's laws
under Node and the check that a production transpile of it carries no hot reload, then the browser package's laws
under Node). The tests stage also runs the React adapter's laws on .NET and requires its negative build to fail, and
runs the browser package's laws on .NET. `-SkipFormat`, `-SkipBuild`, `-SkipTests`,
`-SkipProofs` and `-SkipFable` skip a stage while iterating; a skipped stage is reported as skipped,
never as passed. `-ProofRuns 3 -Strict` is the recorded form of the proof leg; `-KitAsset <file>` takes
the kit's release asset from a local file (its sha256 is verified all the same).

## Layout

| Path | What it is |
|---|---|
| `src/Fuaran.MVU.Kernel/` | The kernel: `Drain.fs`, `Ring.fs` (a shell over `ArrayRing.fs`, the prover's extraction of the proved array ring, with its signature and the name it opens), `Diff.fs`. FSharp.Core only |
| `src/Fuaran.MVU/` | The runtime: `Step.fs`, `Stamp.fs`, `Envelope.fs`, `Component.fs`, `Interpreter.fs`, `Composition.fs` (erased child composition), `Decision.fs` (the seam, the grant), `Chain.fs`, `Runtime.fs`, `Gate.fs` (the gate over Core's registry, the approval budget). The kernel, FSharp.Core, and the published `Fuaran.Core.Function` and `Fuaran.Core.AiSurface` packages |
| `src/Fuaran.MVU.Session/` | The optional session log: `Commitment.fs` (the keyed commitment), `Entry.fs` (the record and its canonical form), `Store.fs` (the log's stream, the faults of an append, and the stores: in memory, as lines, in any stream store), `Session.fs` (the sink, replay, restore). `Fuaran.MVU`, FSharp.Core, and the published `Fuaran.Core.OpStream`, `Fuaran.StreamStore` and `Fuaran.StreamStore.Bound` packages |
| `src/Fuaran.MVU.React/` | The React adapter: `ElementView.fs` (the bridge, the governed mark), `Store.fs` (the slice of React it calls, the model store, the root, the slice hook), `Scheduler.fs` (timing, the continuation, after the next paint), `Hydration.fs`, `HotReload.fs` (DEBUG only), `Mount.fs` (the mount, the inline live binding). `Fuaran.MVU`, FSharp.Core, Fable.Core and Fable.React.Types |
| `src/Fuaran.MVU.Browser/` | The browser package: `Kinds.fs` (the standard vocabulary, its kinds and classes, the invocations), `Performers.fs` (the DOM as a value, a performer per kind, the interpreter's line and `embed`), `Host.fs` (the browser host, the inline live binding). `Fuaran.MVU`, FSharp.Core, `Fuaran.ClientEffects` and Fable.Core |
| `src/Fuaran.MVU.Remote/` | The remote session: `Channel.fs` (the call, the frames, the refusals, the channel's two methods), `Remote.fs` (the session over a runtime it builds on the kernel's fixed ring, the queue its deliveries take turns in, the threads check, the `traceparent`s of its steps). `Fuaran.MVU` and FSharp.Core |
| `src/Fuaran.MVU.EventSourcing/` | Event sourcing: `Decider.fs` (the three values, the upcast), `Fact.fs` (the stored envelope, a command's key, the binding), `Aggregate.fs` (rehydrate, handle), `Stored.fs` (the same over a store, the bounded retry), `ReadModel.fs`, `AggregateComponent.fs` (an aggregate as a component), `Performers.fs` (its kinds, and the store behind them), `Reaction.fs` (a feed followed), `MessageText.fs` (its messages as a session log keeps them), `Scenario.fs` (given, when, then; the corpus law). `Fuaran.MVU`, FSharp.Core, and the published `Fuaran.Core.OpStream`, `Fuaran.StreamStore` and `Fuaran.StreamStore.Bound` packages |
| `src/Fuaran.MVU.Testing/` | The harness over a scripted interpreter (`Harness.fs`), the laws (`Law.fs`) and the audit of a host's performers against their kinds' classes (`Audit.fs`). No test framework |
| `samples/SeatBooking/` | The worked example of event sourcing on the loop: `Idl/` (the events' declaration and the generator), `Generated/` (what it writes), `Sailing.fs`, `Availability.fs` (a read model), `Lapse.fs` (a reaction), `Desk.fs`, `StoredLines.fs`, and the scenarios the test hosts compile. Built and not packed |
| `tests/Fuaran.MVU.Tests/` | The Expecto host: the kernel's laws, the prototype's checks (`Shared/PortLaws.fs`), the runtime's rules (`Shared/RuntimeLaws.fs`), the gate's laws (`Shared/GateLaws.fs`), the session log's laws (`Shared/SessionLaws.fs`), the performer audit's laws (`Shared/AuditLaws.fs`), the event-sourcing laws (`Shared/EventSourcingLaws.fs`), the remote session's laws (`RemoteTests.fs`, .NET only), the five differentials against the extracted models (`Shared/`, host-neutral), the claims ladder held to the tree |
| `tests/Fuaran.MVU.React.Tests/` | The React adapter's laws against a stand-in for React and the DOM, on .NET and under Node; and the negative build a governed admission of an element view must fail |
| `tests/Fuaran.MVU.Browser.Tests/` | The browser package's laws: the standard effects as values, each performer against a stand-in for the DOM, each audited against its kind's classes, the gate's refusals and the browser host, on .NET and under Node; under Node, the live binding against stubbed globals |
| `tests/Fuaran.MVU.Tests/Node/` | The same laws and differentials, transpiled with Fable and run under Node |
| `tests/Fuaran.MVU.Tests/Fable/` | The proof leg's Fable oracle: the extracted models over the derived support stand-in, fingerprinted across hosts |
| `proofs/` | The models (`Drain.fst`, `FixedRing.fst`, `KeyedDiff.fst`, `StepChain.fst`, `StepMachine.fst`, `Authority.fst`, `ArrayRing.fst`, `Decider.fst`, `DeciderComponent.fst`), the proof leg (`check.ps1`, `modules.json`, `proofs-kit.json`) and the committed oracle the prover writes (`oracle/`) |
| `proofs.json` | The claims ladder: proved, tested, assumed, policy |
| `run.ps1` | The one entry point; `verify.ps1` forwards to it |
| `gate-reads.json` | What the gate reads and builds |
| `copies.json` | What this repository copies from elsewhere: nothing |
| `STABILITY.md` | The public surface, its version, and what is proved, tested, assumed and not claimed |
| `DECISIONS.md` | The decisions this repository was cut under |

## Licence

Apache-2.0. See [LICENSE](LICENSE) and [NOTICE](NOTICE). The ring and the diff descend from the ring
buffer and the subscription diff of Fable.Elmish, Apache-2.0; the files that descend from it carry its
copyright line.
