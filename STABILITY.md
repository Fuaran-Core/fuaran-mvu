# Fuaran.MVU — API stability

**Status:** pre-1.0. The version is single-sourced from `<Version>` in `Directory.Build.props`; this
document records what each version holds, by class, and what the kernel claims at which level.

## Versioning policy

Every package this repository produces ships at the one `<Version>`. A change to a package's public
contract ships on a version AHEAD of every version that has been tagged. The standing `<Version>` is a
**draft slot** while it is untagged: an additive change rides it (its entry grows here, the number does
not move), and a change of a higher class than the draft already carries advances it. A draft is not
releasable by default: the release is a separate, recorded act. 0.1.0 is the first release.

## 0.7.0 — draft slot (untagged)

**Class: breaking.** 0.6.0 is released as `v0.6.0`. This slot was opened as 0.6.1, which was never tagged, and
advanced to 0.7.0 because an approval that 0.6.0 commits may now be refused. Five entry points that build a host
now take the decision as their first argument (Phase 958), so a call written for 0.6.0 does not compile.

### `Fuaran.MVU` — a supervised approver cannot approve the class it is supervised for (Phase 900, `DECISIONS.md` D34.1) — behavioural

- **A grant is refused when its approver's own restrictions ask approval for any invocation of the step.** `Gate.decide`
  and `Gate.decideUnder` read what `Gate.Restrictions` returns for the approver once more, with no grant in hand and
  the approver as the actor: an `ApprovalFor` a class of the step, or a `Gated` gate that answers needs-approval,
  refuses the approval. The denial's message is prefixed by the existing literal `Gate.ApproverCeilingRefuses`. In
  0.6.0 the grant lifted that ask, so two agents supervised for one class could approve each other's steps of it.
- **Unchanged:** an ask from a host gate or from the domain's `Policy` is lifted by the grant as before; an approver
  with no restriction, or one supervised for a class the step does not use, approves as before; further ceilings are
  decided as before; and the author's own denial is still the one reported first.

**What a consumer does.** Check who approves. A host whose approvers act under `ApprovalFor` a class, or under a
`Gated` gate that asks, has their approvals of that class refused, and the parked step is spent. Name an approver whose
own restrictions do not ask for the class. A host that put `ApprovalFor` on every principal, its human approvers
included, has no one left who can approve: move the ask to a host gate, passed to `Gate.create` in `hostGates`.

### `Fuaran.MVU.Kernel` — the ring is proved code (Phase 717, `DECISIONS.md` D25.6) — no signature moves

- **`FixedRing<'item>` is now a shell over the prover's own extraction.** Its members, their answers, its
  capacity floor and ceiling and the text of its refusal are what they were. The ring inside it is
  `ArrayRing`, extracted from `proofs/ArrayRing.fst`, where `create`, `push` and `pop` are each proved to
  commute with the list model `proofs/FixedRing.fst`. The shell is not proved; two differentials test it on
  .NET and under Fable.
- **The kernel's public surface is unchanged.** `ArrayRing` and the empty `FStarCustard` module are internal.
  The package's `fable/` folder gains `ArrayRing.fs`, `ArrayRing.fsi` and `FStarCustard.fs`.
- **Cost.** On .NET a push costs what it did and a pop less. Under Fable on Node a push or a pop takes about
  1.6 to 1.7 times what it did; neither allocates more than it did.
- **Claim level.** The ring's behaviour moves from tested to proved for its operations
  (`ring-array-refines-model` in `proofs.json`); the shell, the extraction and the hosts stay tested and
  assumed, as those rows say.

**What a consumer does.** Nothing.

### Every package — the step machine's and the gate's differentials refuse broken variants (Phase 955, `DECISIONS.md` D48) — no signature moves

- **Tests and records only.** No source file of any package changed, and no claim changed its level.
- **What the two `tested` rows now rest on.** `step-machine-agrees-with-runtime` and `gate-agrees-with-model` in
  `proofs.json` each name a roster: fourteen runtimes and thirteen gates, each the shipped one with one proved rule
  broken, and each refused by the differential on .NET and under Fable. One proved property has no variant,
  `chain-fuel-monotone`, and the row says why.
- **The step machine's differential runs a second script**, in which envelopes queue behind a drain, fill a bounded
  queue and outlast a drain. Before it, the rules about order within a backlog, yielding and a full queue were
  compared only where no backlog formed.

**What a consumer does.** Nothing. A reader of `proofs.json` finds a new object, `roster`, in the `evidence` of those
two rows.

### `Fuaran.MVU` — a session has an approval budget (Phase 960, `DECISIONS.md` D49) — additive

- **New: `ApprovalLimit`** (`PerSession of asks`, `PerSpan of asks * span`) and **`ApprovalBudget`**, made from a
  function that gives each principal its limit, or none. `Attach` puts the budget on a `Host`; `Decide` bounds a
  decision alone; `Asked` counts one ask, for a host that restores from a log; `Count` reads the count.
- **New: the literal `Gate.ApprovalBudgetSpent`**, the whole reason of the denial a budget gives. A step that needs
  approval past its author's limit is denied with it and is not parked.
- **No existing type or member changes**, and a host that attaches no budget behaves as it did.
- **Claim level: tested**, on .NET and under Fable (`approval-budget-on-both-hosts` and
  `approval-budget-survives-restore` in `proofs.json`). The budget bounds how often a person is asked. It claims
  nothing about whether they read what they approve.

**What a consumer does.** Nothing, unless it wants a budget. A host that has one and also restores sessions counts at
the session's store: `Log.restore` does not call the host's own `Record`. README.md shows the few lines.

### Every host — a host names its decision (Phase 958, `DECISIONS.md` D50) — breaking

- **`Host.create` takes the decision as its first argument**, before the clock. It had filled `Decide.allowAll`, so a
  host that forgot its gate ran every author's steps with no sign of it.
- **So does every other entry point that supplied it unasked:** `BrowserHost.create` and `Live.host` in
  `Fuaran.MVU.Browser`, and `HarnessOptions.defaults` and `Harness.start` in `Fuaran.MVU.Testing`.
- **Unchanged:** `Decide.allowAll` and `Gate.allowAll`; `Host`'s fields; a host written as a record, which names
  `Decide` already; `Harness.startWith`; and every entry point that takes a host (`Live.elements`, `Mount.options`,
  `Session.Run`, `Log.restore`, `ApprovalBudget.Attach`).
- **Behaviour.** A host that names `Decide.allowAll` does what it did in 0.6.0.

**What a consumer does.** Add the decision at each call; a call without one does not compile. A host that set its
gate's decision afterwards passes it here instead. A host that set none was allowing every step: pass
`Decide.allowAll` to keep that, or a gate's decision if its authors include an agent or a foreign source.

```fsharp
// 0.6.0
let host = { Host.create clock seed render with Decide = Gate.decide gate }
let permissive = Host.create clock seed render       // allowed every step, and did not say so
let page = Live.host render
let run = Harness.start counter ()

// 0.7.0
let host = Host.create (Gate.decide gate) clock seed render
let permissive = Host.create Decide.allowAll clock seed render
let page = Live.host Decide.allowAll render
let run = Harness.start Decide.allowAll counter ()   // and `{ HarnessOptions.defaults decide with ... }`
```

### `Fuaran.MVU.Testing` and `Fuaran.MVU.Browser` — a performer is audited against its kind's classes (Phase 957, `DECISIONS.md` D51) — additive

- **New in `Fuaran.MVU.Testing`: the module `Audit`.** `Audit.run` performs a sample of each of a host's effects and
  resources with the host's own interpreter, built over capabilities that record their authority class
  (`AuditRecorder`: `Wrap`, `Touch`, `Touched`), and answers a `KindAudit` for each kind: its samples, the classes it
  declares, the classes its performers touched, and the faults. `Audit.start` leaves the audit open for what a
  performer does later, until `AuditRun.Finish`. `Audit.failures` gives the failures as sentences.
- **New in `Fuaran.MVU.Browser`: `BrowserHost.touching`**, a `Dom` that reports the class of each member as it is used.
- **No existing type or member changes**, and the audit adds no dependency: it knows class names, and no transport or
  store.
- **Claim level: tested**, on .NET and under Fable (`performer-classes-audited`, `standard-kinds-keep-their-classes`).
  What an audit cannot see is assumed (`performer-unwrapped-call`): a call that goes round the wrapped capabilities, and
  a path no sample takes. `performer-is-the-hosts` no longer carries a performer's classes.

**What a consumer does.** Nothing, unless it wants the audit. An application whose gate restricts a principal by class
has a reason to: README.md shows the call.

### `Fuaran.MVU` — a throw while a step is described refuses the step (Phase 901, `DECISIONS.md` D52) — breaking

- **New case: `Refusal.DescriptionThrew of exn`.** The interpreter's `Effect`, or its `Resource` for a resource the step
  would start, threw while the runtime described the step, before it was decided.
- **Behaviour.** That step is refused whole, and recorded, reported and told through `Refused` once; its record's reason
  is `description threw: ` and the exception's message. The next queued envelope runs in the same drain, which renders
  as usual. In 0.6.0 the throw left the call that had opened the drain (`Dispatch`, `Start`, `Approve`, a performer's
  late answer), or `Preview`, and nothing recorded the step.
- **Through `Approve`** the parked step is refused with its grant on the record, and the grant is spent. **`Preview`**
  answers a `Deny` with the same reason and no proposal.
- **Unchanged:** a resource that throws when a committed step starts it is held and reported as `ResourceLost`.
- **Claim level: tested**, on .NET and under Fable (`description-throw-refuses-step` in `proofs.json`).

**What a consumer does.** A match over `Refusal` that names every case adds this one; a match with a wildcard compiles as
it is. A host that caught a handler's throw around `Dispatch`, `Start` or `Approve` reads the refusal instead.

```fsharp
| DescriptionThrew ex -> sprintf "a handler threw while the step was described: %s" ex.Message
```

An interpreter whose `Refused` answers with a message should not answer this case while the model itself wants the
resource whose handler throws: the message's own step is refused for the same reason.

### `Fuaran.MVU.EventSourcing` — a new package: event sourcing, its pure half (Phase 874, `DECISIONS.md` D53) — additive

- **New: the package `Fuaran.MVU.EventSourcing`**, the eighth. It depends on `Fuaran.MVU`, FSharp.Core and the published
  `Fuaran.Core.OpStream`, `Fuaran.StreamStore` and `Fuaran.StreamStore.Bound`. Nothing here references it.
- **The aggregate.** `Decider` (`Initial`, `Decide`, `Evolve`; `Decider.upcasting`), `EventCodec`, `Fact`, `Command`
  (`Command.create` makes its key), `Aggregate` (`create`, `stream`, `initial`, `rehydrate`, `advance`, `handle`),
  `Current`, `Handled`, `Refused`, `Detached`, `Never`.
- **Over a store.** `Facts` (the text, the key index, the stream, the binding) and `Stored` (`rehydrate`, `catchUp`,
  `handle`, `handleWithin`), with `StoredOutcome`, `StoredRefusal` and `LoadFault`.
- **Read models.** `ReadModel` (`start`, `advance`, `catchUp`), `ReadModelCheckpoint`, `ReadModelFault`.
- **For an application's tests.** `Scenario` (`outcome`, `failures`, `deterministic`) and `Corpus` (`events`, `stream`).
- **Stored text is a contract from the first release:** a record line is Core's, and its op is
  `{"key":…,"place":…,"event":…}` with the application's own event text inside.
- **No existing type or member of any package changes.**
- **Claim level: six properties proved** of `proofs/Decider.fst` (`es-state-is-the-fold`, `es-handle-whole-or-nothing`,
  `es-replay-never-decides`, `es-retry-decides-on-what-it-appends-to`, `es-idempotent-command`,
  `es-read-model-catch-up`), held to the package by a differential with nine broken variants on .NET and under Fable
  (`es-agrees-with-model`). Assumed: `es-host-serialises-a-stream`, `es-evolve-is-a-function`.

**What a consumer does.** Nothing, unless it stores events. README.md shows an aggregate, a read model, and what to do when
an event changes.

### `Fuaran.MVU.EventSourcing` — event sourcing on the loop (Phase 875, `DECISIONS.md` D55) — additive

- **The aggregate as a component.** `AggregateComponent` (`create`, `init`, `update`, `resources`), with `AggregateMsg`,
  `AggregateModel`, `AggregateOptions`, `CommandOutcome`, `Settled`, `InFlight`, `Stage`, and what it asks of a store:
  `StreamEffect`, `AppendRequest`, `OpenStream`, `AppendAnswer`.
- **The kinds and their performers.** `StreamKinds` (`es/append`, which `writes`; `es/read`, `es/open` and `es/feed`,
  which `reads`) and `StreamPerformers` (`effect`, `openStream`, `interpreter`) over any `Fuaran.StreamStore` store.
- **Reactions.** `Reaction` (`start`, `resource`, `take`, `again`, `key`, `started`), with `Reading`, `Taken`,
  `Following`, `FeedSubscription`, `FeedMsg` and `Delivered`.
- **For a session's log.** `AggregateMessage` (`fields`, `ofFields`) and `CommandCodec`. A saved log is read by the same version
  of the component. The stream is what outlives a version.
- **No package gains a dependency, and no type or member of any package changes.** This package was not released before, so
  what the phase above lists is unmoved too.
- **Claim level: two properties proved** of `proofs/DeciderComponent.fst`, `es-component-simulates-decider` and
  `es-component-run-keeps-the-fold`, held to the component by a differential with six broken variants on .NET and under
  Fable (`es-component-agrees-with-model`). **Tested:** `es-restore-converges`, `es-component-laws-on-both-hosts`,
  `es-reaction-takes-each-record`, `es-runs-on-each-store`, `es-agents-command-waits`.
- **Not claimed:** that a command is ever settled under contention; delivery to a reaction exactly once across a restore;
  that the last record of a feed, turned away by a full queue, is noticed before another follows it.

**What a consumer does.** Nothing, unless it runs an aggregate on the loop. Then it registers `StreamKinds.all`, declares
`es/append` idempotent at a restore, and admits from outside text only `Ask`, `AskAs` and `Reopen`. README.md has the
component, and `samples/SeatBooking/` an application.

### `Fuaran.MVU.Remote` — a remote session takes every delivery through one queue (Phase 984, `DECISIONS.md` D54) — breaking

- **New default: `Threads.Queued`**, a third case of `Threads`, and what `Remote.create` now gives. The host serialises
  nothing: every call into the session may come from any thread, and every answer, event and continuation may arrive on
  any. They take turns, and one thread at a time is inside. In 0.6.0 the default was `Threads.Serialised`, which took
  the host's word for it.
- **`Session.Run` answers a `SessionRuntime`**, no longer the `Runtime`. It has `Dispatch`, `Approve`, `Reject`,
  `Preview` and `State` (a `RuntimeState`: every member of `Runtime` that is read, taken together), and each hands its
  result, or what it threw, to an `answer` function. The runtime is not reachable any other way, and `Session.Close` is
  what ends it.
- **New case: `Refusal.Overrun of calls: int`.** Under `Threads.Queued` at most `Remote.Capacity` client calls wait for
  a turn. Those beyond it are refused unread, the ones in a row by one frame: the number of the last, and how many.
- **New case: `Notice.Threw of exn`.** Under `Threads.Queued` a throw from the host's own code inside a delivery goes
  to `Notify`, and the next delivery runs. `Remote.create`'s own `Notify` drops every other notice and raises this one,
  from the call that was running the queue. A `Notice` can hold an exception now, so it no longer
  supports comparison; equality stands.
- **`Threads.Checked` sees every way in.** An answer, a resource's event, a yielded drain's continuation and a call of
  the host's on the runtime are refused on a second thread as a client's call is. In 0.6.0 they were not checked.
- **Behaviour under `Threads.Queued` when another thread is inside:** `Receive`, `Effect` and `Close` return at once and
  their work follows. When nobody is inside, a call has done its work when it returns, as before.
- **Claim level: tested**, on .NET (`remote-queue-one-thread-inside`, `remote-queue-order-and-bounds`,
  `remote-queue-throw` in `proofs.json`). Under Fable the new choice compiles to `Threads.Serialised`; no Fable leg
  compiles this package, and that it runs there is still not claimed.

**What a consumer does.**

- A host that gives each session one thread at a time (a mailbox) says so, `Threads = Threads.Serialised`, or takes the
  default and pays for the queue's locks.
- A host that held a lock around its calls takes the lock out.
- A call on what `Run` answers gains an `answer`, and a property read becomes `State`.
- A `Notify` of the host's own handles `Notice.Threw`; one with a wildcard compiles, and drops it. A `try` around
  `Receive` that caught a store's exception moves there.
- A match over `Refusal`, `Notice` or `Threads` that names every case adds the new one. A client that reads `Refused`
  handles `Overrun calls`: its last `calls` calls up to that number were not read, and may be sent again (under new
  numbers, once a later call has been accepted). An acknowledgement or a resync among them is lost with them.

```fsharp
// 0.6.0
let runtime = session.Run(app, interpreter, host, ())
let known = lock gate (fun () -> runtime.Approve grant)

// 0.7.0
let runtime = session.Run(app, interpreter, host, ())
runtime.Approve(grant, function Ok known -> ... | Error ex -> ...)
```

### `Fuaran.MVU.Remote` — a step says which request caused it (Phase 988, `DECISIONS.md` D56) — breaking

- **New member: `Session.ReceiveTraced(call, traceparent: string option)`**, beside `Receive`, for a call whose request
  carried a `traceparent`. `Receive` is unchanged, and is the same call with none. `Call` is unchanged.
- **New member: `Session.TraceparentOf(sequence: int64) : string option`**: the value of the call that caused the step
  of that number. A host asks with a record's number (`StepOf.sequence`), and a performer with its placement's. A step
  started by a resource's event or by the host, the boot, and a step past the bound have none.
- **New field: `Remote.Traces: int`**, how many steps' values are held. `Remote.create` gives 64; zero holds none.
  This is what makes the change breaking: a record expression that names every field of `Remote` does not compile
  without it. The two members are additions.
- **Unchanged:** every type of `Fuaran.MVU`, and the session log. With a value and without one, the log's bytes, the
  frames and the notices are the same.
- **Claim level: tested**, on .NET (`remote-traceparent-by-cause`, `remote-traceparent-held-and-nowhere-else` in
  `proofs.json`). No Fable leg compiles this package, and that it runs there is still not claimed.

**What a consumer does.** A host that builds its `Remote` from `Remote.create` does nothing. One that writes the whole
record adds the field:

```fsharp
// 0.6.0
{ Resolve = resolve; (* ... *) Pending = 64; Threads = Threads.Serialised }

// 0.7.0
{ Resolve = resolve; (* ... *) Pending = 64; Traces = 64; Threads = Threads.Serialised }
```

To use it, call `ReceiveTraced` with the request's value, bounded in length where the request is read.

### `Fuaran.MVU.Session` — a log is read and replayed more strictly (Phase 858, `DECISIONS.md` D57) — breaking

- **New case: `ReplayFault.NotParked of sequence: int64`**, declared last. A resumed boot that cancels a step the log
  does not hold as parked stops the replay there, as one that settles an effect that is not outstanding already did. A
  step cancelled twice in one boot is refused at the second. In 0.6.0 both were accepted in silence. This is what
  makes the change breaking: a match over `ReplayFault` that names every case does not compile under
  warnings-as-errors without the new one. No log this package writes is refused by it.
- **`EntryCodec.decode` refuses a list's count at once** when it is below zero or above the number of items left, and
  the message names the count. In 0.6.0 such a count ended in a message about a later item.
- **A long entry is read and replayed in bounded stack space.** In 0.6.0 an entry of 20,000 fields, or a boot of 20,000
  settlements, overflowed the stack under Node and in a Debug build on .NET.
- **`EntryCodec.decode` reads its integers under the invariant culture.** In 0.6.0 an entry with a negative integer was
  refused on .NET under a culture whose minus sign carries a direction mark, as the Arabic and the Hebrew ones do.
- **Unchanged:** every other signature, the canonical form, and what `encode` writes.
- **Claim level: tested** (`session-log-read-strictly` in `proofs.json`), on .NET and under Fable; the culture on .NET.

**What a consumer does.** A match over `ReplayFault` that names every case adds the new one:

```fsharp
| ReplayFault.NotParked sequence -> sprintf "a restore cancelled step %d, which was not waiting" sequence
```

### `Fuaran.MVU.React` — hot reload sees an edit inside a container (Phase 858, `DECISIONS.md` D57) — behavioural

- **`HotReload.shapeOf` reads an array's elements, a generic type's arguments and a type at any depth.** In 0.6.0 it
  stopped at the name of an array, a tuple and a map, under Fable at an option's and a list's too, and at the seventh
  level. A model edited there kept its shape, and the old model was carried into the new `update`.
- **A reload that carried a model across such an edit now starts fresh.** Nothing else a consumer sees changes, and
  there is nothing to do.
- **Unchanged:** the signature, and that hot reload is compiled only under `DEBUG` (D29.7), which `fable watch` defines.
  Elsewhere `shapeOf` still answers the empty string. The text of a shape is not a format: it is compared, never kept.
- **Claim level: tested**, on .NET and under Fable in Debug (`ReactLaws.fs`).

### `Fuaran.MVU` and `Fuaran.MVU.Session` — work done at every step is done once (Phase 859, `DECISIONS.md` D58) — no signature moves

- **A step that invokes nothing builds no registry**, and the host's `Restrictions` is not called for it. The policy,
  the grant, each ceiling and the approver are decided as before.
- **The function `Gate.decide` answers keeps the registries it builds**, at most eight, each for the list of
  restrictions it was built from, compared by reference. `Restrictions` is still called at every step that invokes
  something, so a restriction the host changes decides the next step. A host has the saving when it answers the same
  list, and not a new one with the same content, for as long as it means the same thing. `Gate.decideUnder` keeps
  nothing between steps.
- **A kind is found by its id in constant time** in a runtime, in the function `Gate.decide` answers and in a replay.
  Of two kinds with one id the first is still the kind.
- **`View` is computed once for each model installed.** A drain that leaves the model as it was hands the host the view
  it was handed before. `Host.Render` is still called once per drain and `Renders` counts as it did. A model that is a
  value, a number or a string, has its view computed again whenever an `update` ran.
- **A chain whose messages emit many follow-ups is linear** in their number, and was quadratic. The order, the fuel,
  the seeds and the effects are the same.
- **`Component.lift` hashes its key once**, a child that wants no resource has none prefixed, `EntryCodec.encode`
  writes into one text, and a `CommitmentKey` makes its two pads once. Every seed, resource key, entry and commitment
  is the one it was.
- **Unchanged:** every public signature, the canonical form, and what a log holds.
- **Claim level: tested** (`gate-registry-by-list`, `view-once-per-model`, `chain-queue-order-and-cost`,
  `lifted-child-reads-its-key-once` and `session-bytes-stored` in `proofs.json`), on .NET and under Fable; what is
  counted in bytes, on .NET.

**What a consumer does.** Nothing, unless one of two functions of its own is not pure. A `View` that reads something
besides the model shows the view it showed before until the model moves. A `Restrictions` that counts its calls, or
throws for a principal it does not know, is not called for a step that invokes nothing: such a step is the policy's to
refuse. To have the registry kept, answer a list held outside the function:

```fsharp
let agentRules = [ ApprovalFor(Set.singleton "writes") ]

let restrictions principal =
    match principal with
    | Agent _ -> agentRules
    | _ -> []
```

### `Fuaran.MVU.Session` — a log in any stream store, and the fault of an append is typed (Phase 873, `DECISIONS.md` D59) — breaking

- **New: `Store.ofStreamStore: HashFn -> StreamStore -> string -> Store`.** The log is kept in one stream of any store of
  the `Fuaran.StreamStore` library that answers before its act returns. Every append is made at the head its record
  hangs from: a second writer is refused, and never interleaved. `Records` refuses a stream that lost its first rows.
- **Removed: `Store.file`.** The package touches no file. It wrote with no flush and no hold.
- **Changed: `Store.Append` answers `Result<unit, AppendFault>`**, and answered `unit`. It no longer raises for a record
  the store did not keep. An exception of the function handed to `Store.lines` is answered as `Indeterminate`.
- **New: `AppendFault`**, with the cases `Stale`, `Held`, `Indeterminate`, `Unanswered`, `Unavailable` and `Unwritable`,
  and `AppendFault.mayHaveLanded` and `AppendFault.toString`. Two cases say the log may hold the record; the others say
  it does not.
- **New: `NotRecorded`**, the exception `Session.Record` raises with the `Fault`. In 0.6.0 what left it was whatever
  the store raised. A session whose append failed is as it was: its head, its count, and the settlements a resumed boot
  carries, which 0.6.0 lost.
- **`OnWithheld` is also called for a step that may be in the log**, after `Indeterminate` and `Unanswered`: a restore
  would ask for the value. It is not called for a step that is not in the log.
- **New dependencies:** `Fuaran.StreamStore` and `Fuaran.StreamStore.Bound`, at 0.1.0, and no store package.
- **Unchanged:** `Store.inMemory`, `Store.lines` and the lines it writes, `Session.Open`, the type of `Session.Record`,
  what an entry holds and how it replays. A log written by 0.6.0 reads and continues.
- **Claim level: tested** (`session-log-in-a-stream` and `session-append-fault-typed` in `proofs.json`), on .NET and
  under Fable; the file store and its hold on .NET.

**What a consumer does.** A host that wrapped a store's `Append` maps its answer, and a store of the host's own answers
`Ok()` or a fault:

```fsharp
{ store with Append = fun record -> store.Append record |> Result.map (fun () -> note record) }
```

A host that used `Store.file` chooses one of two. The file it has is Core's JSONL, and the library's file store does not
read that: it refuses it as damaged, and changes nothing in it.

1. **Keep the file**, through `Store.lines` over the host's own two functions, which is what `Store.file` was. It is as
   careless as it was: no flush, and nothing stops a second writer.

   ```fsharp
   let store =
       Store.lines options.HashFn (fun line -> File.AppendAllText(path, line)) (fun () ->
           if File.Exists path then File.ReadAllText path else "")
   ```

2. **Move it**, once, with no session open over it. Each record is appended as it is, so the chain and its head are the
   ones they were. `store` is the one above; the host references `Fuaran.StreamStore.Files`.

   ```fsharp
   let moved = Store.ofStreamStore options.HashFn (FileStore.create "sessions") "session/7"

   for record in store.Records() |> Result.defaultWith failwith do
       moved.Append record |> Result.defaultWith (AppendFault.toString >> failwith)

   let session = Session.Open(options, moved) |> Result.defaultWith failwith
   ```

   Check that `session.Head` is the head of a session opened over the old file, then keep the old file aside.

## 0.6.0 — released 2027-01-01 as `v0.6.0`

**Class: breaking in behaviour.** 0.5.1 is released as `v0.5.1`. This slot was opened as 0.5.2, which was never
tagged, and advanced to 0.6.0 because the URL change below refuses effects that 0.5.1 performed. It is also breaking
by its dependencies, as 0.5.0 was: it is built on `Fuaran.Core` 0.49.2, and Core 0.49.0 is a breaking release. No
existing public signature moves.

### Every package — the Core pin moves from 0.48.0 to 0.49.2 (Phase 1011, `DECISIONS.md` D45) — breaking by its floor

- **Every nuspec of the seven packages that names a `Fuaran.Core.*` package names it at 0.49.2**: `Fuaran.MVU` names
  `Fuaran.Core.AiSurface` and `Fuaran.Core.Function`, and `Fuaran.MVU.Session` names `Fuaran.Core.OpStream`. Each
  restore graph of the repository that holds Core holds one version of it, 0.49.2. No source file changed.
- **What moved in the Core packages this repository references.** No public member was removed or changed. The
  op-stream package gains a batch compare-and-append (additive). The wire reader refuses malformed text that begins
  with `n` and is not the literal `null` as `ExpectedToken`, where it said `NullNotRepresentable` (breaking in Core's
  record): both refuse, so a session line that was read is still read, and one that was refused is still refused,
  with a different sentence. On .NET, SHA-256 is now the platform's, with the same digests. Core's other breaking
  entries are in its interface definition and code generator, which this repository does not reference.

**What a consumer does.** Raise its own `Fuaran.Core.*` pins to 0.49.2 with this release, in the same change, so its
graph holds one Core version; then adapt to Core 0.49.0's breaking entries where its own code meets them (Core's
release notes name each one and its migration). Nothing changes in how it calls this repository's packages. A consumer
on a later Core needs this package raised again, or pins `Fuaran.Core.AiSurface` and `Fuaran.Core.Function` (and
`Fuaran.Core.OpStream` with the session log) at its own Core version until it is.

### `Fuaran.MVU` — a late answer for a child the visitor has left is named as stale — additive

- **New: `exception StaleIncarnation of childId * incarnation`** in `Composition`. A message pinned to a child
  incarnation that was dropped or replaced is refused with it, under `UpdateThrew`, with the same message text as
  before. Composition law 15 asserts the refusal on both hosts.
- **`Fuaran.MVU.Browser`:** the host's report leaves that refusal out of the console's error channel, as it does a
  late answer from a revoked source; every other `UpdateThrew` is still reported. The refusal is still counted and
  kept in the step log.

**What a consumer does.** Nothing. A consumer that matched on the old exception type by its message keeps working:
the text did not change.

### `Fuaran.MVU` and `Fuaran.MVU.Kernel` — three behaviour fixes (Phase 856, `DECISIONS.md` D43) — no signature moves

- **`Gate.decideUnder` reads each further ceiling, and the approver, as itself acting** (D43.1): its registry is
  decided as before and again under a context naming it as `Actor`, with the surface reading its own `Policy`; the two
  are joined. A behaviour change: a step a ceiling's own policy refuses, or a gate keyed on the ceiling acting refuses,
  is now refused. Never looser than before.
- **A reply performer that throws synchronously spends its answer** (D43.2): its token is revoked and leaves the
  in-flight set at once, so an answer through a callback it kept is refused as `Revoked`. The in-flight set is keyed by
  token id.
- **`ResourceDiff.sameInstance` answers `false` for a value one host does not hold by reference** (D43.3): a .NET value
  type or string; under Fable a number, string, boolean or bigint. The boot drain renders again only when a commit ran
  an `update` that left another instance, so a value-type model renders as many times on both hosts, and its resource
  plan is computed at every step on both. `Fuaran.MVU.React`'s store publishes such a model at every render. A struct
  record, union or tuple, a `DateTime`, a `decimal` and an option of a primitive can still differ between the hosts
  (D43.3 names how). That is an accepted host limit: it changes one boot render and how often a pure `Resources` is
  called, never the resource plan, and wrapping such a model in a reference record removes it.

**What a consumer does.** Nothing, unless it relied on one of the defects: a ceiling whose own policy went unread, or
a callback answered after its performer threw.

### `Fuaran.MVU.Browser` — URLs read by `Fuaran.ClientEffects`' classifier (Phase 857, `DECISIONS.md` D44) — behavioural

- **Dependency: `Fuaran.ClientEffects` moves from 0.1.1 to 0.2.0**, an additive release of that package (its `Url`
  module). Its `Fuaran.Core.Wire` floor is unchanged, and each restore graph still holds one Core version (0.49.2,
  above).
- **The navigation and download performers refuse every scheme their policy does not name**, read as the browser's
  URL parser reads it: `Navigate` allows `http`, `https` and `mailto`; `Download` allows `http` and `https`. A
  `javascript:` URL behind a C0 control or split by a tab or newline is refused, as are `data:`, `vbscript:`, `blob:`,
  `file:`, `tel:` and every other unnamed scheme, and a `mailto:` download. The refusal is reported as before
  (`PerformerThrew`), naming the scheme.
- **`Standard.destinationOf`** keeps its signature and reads the URL the same way: a backslash or C0-disguised
  network-path reference and `https:host` are `Remote`, a URL with no authority (`mailto:`) is `Remote "<scheme>:"`,
  and a refused scheme is `Remote "<scheme>:"`, never `Local`. The forms that were already `Remote` or `Local` answer
  as before.

No public signature moves. The change is behavioural, and it is why this slot is 0.6.0.

**What a consumer does.** Nothing, unless it navigated to or downloaded a scheme the policy does not name (a `data:`
or `blob:` download of client-made content, a `tel:` link): that effect is now refused, and the vocabulary's policy is
where such a scheme would be asked for. A host gate keyed on `Local` now sees `mailto:` and refused schemes as
`Remote`.

## 0.5.1 — released 2026-12-16 as `v0.5.1`

**Class: additive.** 0.5.0 is released as `v0.5.0`, so the change opens the next slot, and an
additive change rides a draft, as `0.3.1` did (`DECISIONS.md` D42.6). No existing public signature of the seven
packages moves.

### `Fuaran.MVU` — a long job as a resource: `Run` (Phase 899, `DECISIONS.md` D42) — additive

- **New: `Run<'input>`** (`Idle of last` | `Running of number * input`, qualified access) and **`RunKinds`** (`End`,
  `Fault`: the message kinds a run's end and its fault are handed over as; the job names the kind of each event).
- **New: the `Run` module.** The model's half: `idle`, `number`, `isRunning`, `start` (the next number), `finish` (ends
  the run it names and leaves any other alone), `stop` and `resource` (the listing's entry, keyed `<name>/<number>`,
  or none when idle). The host's half: `started`, from an `Invocation`, the kinds, the end and fault messages and a job
  `CancellationToken -> Deliver<'msg> -> Async<'result>` (its emitter takes each event with its message kind, as a
  resource's does), to a `Started<'msg>`; and `onStop`, which releases what a job waits on once, at once if the signal
  is already raised, alike on .NET and under Fable.
- **What it guarantees** (laws in `tests/Fuaran.MVU.Tests/Shared/RunLaws.fs`, on both hosts): each start has its own
  signal; each event arrives under the kind the job named, in order, before the end; one ending per run, an end when
  the job returns, a fault when it throws or is cancelled by something of its own, neither once it was stopped; no
  event after the stop, whatever its kind; an event of a kind the host did not declare is refused as
  `ReplyUndeclared` and the run goes on; a stop after the end does nothing; on .NET a stop racing the end gives at most
  one ending.
- **What it does not do.** It registers no kind and widens no `Replies`: the host declares the end, the fault and
  every event kind on the kind it describes the run under. No queue, retry, progress type or scheduling of several
  jobs. A timer, a listener or a subscription has no end and stays a plain resource.

**What a consumer does.** Nothing, unless it wants the helper. One that does may move a hand-written run (a resource
keyed by a run number, a shared stop flag, an end and a fault message) onto `Run`.

## 0.5.0 — released 2026-12-15 as `v0.5.0`

**Class: breaking**, by its dependencies alone, as 0.2.0 was. Every `Fuaran.Core.*` package
the repository pins moves from 0.47.1 to 0.48.0, at the one property `FuaranCoreVersion` (`DECISIONS.md` D41). 0.4.0
is released as `v0.4.0`, so the raise cannot ride it. No source file changed and no public signature of the seven
packages moved. The class comes from the floor: `Fuaran.MVU` and `Fuaran.MVU.Session` name Core's types in their
surface, and Core 0.48.0 is a breaking release on the `0.x` line, so taking this version takes a breaking Core with
it. Through the `0.x` line a breaking class advances the minor.

- **Every package — the Core pin moves from 0.47.1 to 0.48.0** (D41). Every nuspec of the seven packages that names a
  `Fuaran.Core.*` package names it at 0.48.0, and each restore graph of the repository holds one Core version, 0.48.0.
  Of Core 0.48.0's entries, two reach the packages this repository references, and neither moves what it uses: the
  function package and the op-stream package gain encoding-parameterised twins of existing entries (additive), and
  the wire readers are total over a null input and keep their depth cap on an explicit stack (breaking in Core's
  record, behavioural only; no answer to a non-null input moves). Core's other breaking entries are in packages this
  repository does not reference (the interface definition and its code generator, the column model, the op-stream
  DAG). `Fuaran.ClientEffects` stays at 0.1.1: its `Fuaran.Core.Wire` dependency is a floor, which the rest of the
  browser package's closure lifts to 0.48.0.

**What a consumer does.** Raise its own `Fuaran.Core.*` pins to 0.48.0 with this release, in the same change, so its
graph holds one Core version; then adapt to Core 0.48.0's breaking entries where its own code meets them (Core's
release notes name each one and what a consumer writes instead). Nothing changes in how it calls this repository's
packages. A consumer on a later Core still needs this package raised, or pins `Fuaran.Core.AiSurface` and
`Fuaran.Core.Function` at its own Core version until it is.

## 0.4.0 — released 2026-12-13 as `v0.4.0`

**Class: breaking.** Opened on `0.3.1` as an additive draft (Phase 851) and promoted to
`0.4.0` by Phase 831 (`DECISIONS.md` D34.3): `DrainBuffer.Push` changes from `unit` to `bool`, and through the `0.x`
line a breaking change advances the minor. Phase 886 (`DECISIONS.md` D39) rides the same number with the second break,
in `Fuaran.MVU.Browser`: the browser's address as a resource.

- **`Fuaran.MVU.Kernel` — `DrainBuffer.Push` refuses at its ceiling with `bool`, and clamps non-power-of-two growth**
  (Phase 831, `DECISIONS.md` D34.3). `DrainBuffer.Push` now returns `bool` (`true` on accept, `false` when at the
  ceiling with every slot live and changing nothing), matching `FixedRing.Push` instead of throwing
  `InvalidOperationException` (`Take` on an empty buffer stays an exception). Growth past half the ceiling clamps to
  the ceiling rather than refusing early when `capacity * 2 > ceiling`. `DrainBuffer` gains a `(capacity, ceiling)`
  constructor (bounded between `MinimumCapacity` and `MaximumCapacity`, defaulting to `MaximumCapacity`) and `Ceiling`;
  the pure decision helper `DrainGrowth` / `DrainGrowth.decide` is exposed beside it so tests reach `MaximumCapacity`
  without allocating it.
- **`Fuaran.MVU` — `Queue.push` forwards a growing queue's refusal** (Phase 831). `Queue.push` now returns
  `buffer.Push item` for `Growing`, so a dispatch past `DrainBuffer`'s ceiling returns `Error QueueFull` and reports
  `EnvelopeNotAccepted(QueueFull, _, _)` instead of throwing inside a step.
- **`Fuaran.MVU.Browser` — the `Fuaran.ClientEffects` dependency is 0.1.1.** `Fuaran.ClientEffects` 0.1.0 names its
  Fable sources `fable//<name>` in the package; restore extracts them into `fable/` all the same, and this
  repository's Fable leg has compiled against 0.1.0 on Windows and Linux. 0.1.1 names them `fable/<name>`, with the
  same public surface and wire form. The floor moves so that the package a consumer restores is the well-formed one;
  nothing a consumer compiles changes.
- **Attribution.** `NOTICE`, the two READMEs, the decision record and the comments in the sources and the F* models no longer name an
  earlier library as a source; Fable.Elmish is still credited, and every copyright line is unchanged. No code, no
  signature and no proof moved.
- **`Fuaran.MVU.Remote` — new** (Phase 851, `DECISIONS.md` D36). The remote session; its surface is below. The
  publishing workflow packs and pushes it with the other six.
- **`Fuaran.MVU` — erased composition (`Composition.fs`)** (Phase 883, `DECISIONS.md` D37, additive). New types and
  helpers for composing children whose model, message, effect and resource types the host does not know; no
  existing signature in `Fuaran.MVU` or the kernel moved.
- **`Fuaran.MVU` — a child's body loaded on demand (`Composition.fs`)** (Phase 884, `DECISIONS.md` D38, additive). A
  write-once table, one load kind with its performer, and a `Linking` composition beside Phase 883's that reads bodies
  through the table; no 883 type changed shape and no 883 signature moved (the surface guard reads it as additive).
- **`Fuaran.MVU.Browser` — the browser's address is a resource (breaking)** (Phase 886, `DECISIONS.md` D39). Two
  closed unions gain a case and a record gains two fields; the section below is the migration.
- **`Fuaran.MVU` — a live child's resources, listed under its id (`Composition.fs`)** (Phase 885, `DECISIONS.md` D40,
  additive). One listing function per route and a resource line in the composed interpreter; no 883 or 884 type
  changed shape and no signature moved.

### `Fuaran.MVU.Browser` — the browser's address (Phase 886, `DECISIONS.md` D39) — breaking

| Surface | What it is |
|---|---|
| `StandardResource.Location of label: string` | New case. While listed, reports each `popstate` and `hashchange`; never the first value, never a `PushState` the component made |
| `StandardAnswer.LocationChanged of href: string` | New case. The new address, authored `Foreign "location"` |
| `Dom.Href: unit -> string`, `Dom.ListenLocation: (string -> unit) -> IDisposable` | New fields. The current address, and a listener for both events whose answer removes it |
| `Standard.LocationKind` | `fuaran.mvu.browser/Location`: a stream, class `reads`, answers `Untrusted "location"`, replies `LocationChanged` |
| `Live.href ()` | The current address, read once for a host to pass as the component's flags |

**Migration, one line each.** A host that builds a `Dom` by hand (a test stand-in, a custom binding) supplies `Href`
and `ListenLocation`; one that uses `Live.dom ()` changes nothing. An exhaustive match on `StandardAnswer` gains a
`LocationChanged` case, and one on `StandardResource` gains a `Location` case (`StandardResource` was a single-case
union, so a `let (Every(label, ms)) = resource` pattern becomes a `match`). The surface guard reads this as breaking;
the `0.4.0` draft already carries the class, so `<Version>` does not move. Tested on .NET and under Fable/Node
(`BrowserLaws`), not proved.

### `Fuaran.MVU` — erased composition (Phase 883, `DECISIONS.md` D37) — additive

| Surface | What it is |
|---|---|
| `ChildManifest` | `{ Id: string; Kinds: EffectKind list; Uses: string list }`; `ChildManifest.usingHost`, `ChildManifest.permits` |
| `ChildBody<'flags, 'view>` | `{ Init; Update; Resources; View; Effect; Resource }` over erased `obj` state, steps, handled effects and started resources; `ChildBody.mapView`, `eraseWith`, and inlined `erase`, `eraseEffects`, `erasePlain` (demanding equality on child effect and resource types) |
| `ChildValue`, `ChildCases<'msg, 'effect, 'resource>` | `{ Id: string; Incarnation: int; Value: obj }`; host prisms `{ Msg; TryMsg; Effect; TryEffect; Resource; TryResource }` |
| `UninitialisedPolicy`, `ChildStatus`, `ChildSlot`, `ChildrenState` | `Refuse \| InitialiseAndDeliver`; `Uninitialised \| Ready of obj \| Failed of string`; `{ Incarnation; Status }`; `{ Slots: Map<string, ChildSlot> }` and `ChildrenState.empty`, `trySlot`, `status`, `incarnation`, `model`, `isReady`, `drop`, `reset` |
| `ChildRegistration<'flags, 'msg, 'effect, 'view>` | `{ Manifest; Body: ChildBody option; Intercept: obj -> Step option }`; `ofBody`, `manifestOnly`, `withIntercept`, inlined `intercept`, `mapView`, and inlined `erase`, `eraseEffects`, `erasePlain`, `usingHost`, `usingHostEffects` |
| `CompositionConfig`, `Composition` | `{ Cases; Registrations; Get; Set; Flags; Admit; OnUninitialised; OnInitFailed }` and indexed `Composition`; `Composition.create`, `toChild`, `toIncarnation`, `kinds`, `initChild`, `deliver`, `step`, `drop`, `reset`, `view`, `status`, `incarnation`, `interpreter` |

Tested on .NET (`CompositionLaws`, `PortLaws` `port-c 14` to `19`) and under Fable/Node (`tests/Fuaran.MVU.Tests/Node`).
No proved model is added (`DECISIONS.md` D37.3).

### `Fuaran.MVU` — a child's body loaded on demand (Phase 884, `DECISIONS.md` D38) — additive

| Surface | What it is |
|---|---|
| `ChildLoad` | The answer to a load, carrying the id and never the body: `Loaded of id` / `LoadFailed of id * reason` / `AlreadyLinked of id` (the table held a body for the id and kept it) |
| `ChildLink`, `ChildLinks` | Where a manifest-only child's body stands in the host's model: `Requested of held: ChildValue list` / `Linked` / `LinkFailed of reason`; `{ Links: Map<string, ChildLink> }` and `ChildLinks.empty`, `tryFind` |
| `ChildTable<'flags, 'view>` | The write-once table the host owns: `ChildTable()`, `TryFind`, `Contains`, `Link: id * body -> bool` (`false`, and the table unchanged, when the id has a body) |
| `LoadCases<'msg, 'effect>`, `ChildLoader<'flags, 'view>` | Host prisms `{ Msg; TryMsg; Effect: string -> 'effect; TryEffect }`; the loader `string -> (Result<ChildBody, string> -> unit) -> unit` (an abbreviation) |
| `Linking<'flags, 'model, 'msg, 'effect, 'resource, 'view>` | `{ Composition; Table; Cases; Get; Set }`; `Linking.kind` (`fuaran.mvu/load-child`, a call, `Network`, replies `loaded` / `load-failed` / `already-linked`), `create`, `status`, `initChild`, `deliver`, `receive`, `step`, `view`, `interpreter` (registers the kind and installs its performer) |

The rules, as the laws hold them on .NET and under Fable/Node (`CompositionLaws` laws 8, 9 and 10 and the two
manifest-only cases):

- A second body for a linked id is refused by the table; the refusal reaches the host as `AlreadyLinked`, and the
  running child is unchanged. A body given at registration is linked when `Linking.create` runs.
- A failed load, or a loader that throws, reaches the host as `LoadFailed` with the id and the reason; the messages
  held for that child are dropped, the host's other children are unchanged, and the next demand asks again.
- `update` reads a body only for an id the host's model says is linked, so the same messages against the same table
  give the same models and the same effects. A `Loaded` replayed against a table without the body is refused
  (`UpdateThrew`) rather than answered with other code.
- A message for a child whose body is not linked follows `OnUninitialised`: `Refuse` refuses it and asks for nothing;
  `InitialiseAndDeliver` holds it and asks for the body once, and when the body is linked the child is initialised and
  handed its held messages in order. A throw while they are delivered, or a held message that is not the child's,
  fails that child as a throwing `Init` does (`Failed`, `OnInitFailed`), and the step commits with the link recorded.
- Phase 883's `Composition` functions are unchanged: without a table, a manifest-only child is still refused.

### `Fuaran.MVU` — a live child's resources, listed under its id (Phase 885, `DECISIONS.md` D40) — additive

| Surface | What it is |
|---|---|
| `Composition.resources: Composition -> ('model -> string -> bool) -> 'model -> Map<ResourceKey, 'resource>` | The resources of every live child whose body was given at registration, for the host's `Resources` |
| `Linking.resources: Linking -> ('model -> string -> bool) -> 'model -> Map<ResourceKey, 'resource>` | The same, with each body read as `Linking` reads it: from the table once the host's model says the id is linked |
| `Composition.interpreter`, `Linking.interpreter` | Unchanged signatures; their `Resource` line now starts a child's listed resource through the child's own handler. Before, it passed every resource to the host's own handler |

The rules, as the laws hold them on .NET and under Fable/Node (`CompositionLaws` laws 3 to 6, the resource half of law
7, the throw case and the three-child sample `t3`):

- The middle argument is the live set, the host's pure function of its model. A child is listed while it is live and
  ready; a child that is not live, not initialised, failed, or (through `Linking`) not yet linked lists nothing, so the
  runtime's next diff stops every key it held. Leaving the live set changes nothing in the child's model: it is kept
  until the host drops it, and listed again from that model when the child is live again.
- Each key is the child's own key under its id, `ResourceKey.prefix <id> <key>` (segments `<id>`, then the child's).
  Each description is `Cases.Resource { Id; Incarnation; Value }`: the child's own description, boxed, with its id and
  incarnation. The diff compares that whole value, so the same description under the same key in two children is two
  instances, and a child initialised again (a new incarnation) restarts every key it lists.
- The composed interpreter finds the child by the key's first segment, hands the child's handler the key without it,
  and addresses every event of the instance to the incarnation that listed it. A late event from a stopped instance is
  refused at acceptance by the runtime, as for any resource.
- A child resource listed under a key whose first segment is not its id, for a child not registered or whose body is
  not present, or whose handler names a kind outside the child's manifest, refuses the whole step under a kind no
  interpreter registers (`Refusal.Unregistered`), and nothing starts: the effect rule of law 7, applied to resources.
- **A throw in one child's `Resources` is not contained to that child.** The listing calls each live child's
  `Resources` inside the host's `Resources`, so a throw there is the runtime's existing rule for a throwing
  `Resources`: it is reported (`ResourcesThrew`), the step commits with an empty plan, nothing stops and nothing
  starts for ANY child, and the plan is computed again on the next step. A host that wants one child's throw contained
  catches it in that child's `Resources`.
- The host lists these beside its own resources. A key of the host's own whose first segment is a child's id is the
  host's to avoid: the two maps are the host's to merge.

### `Fuaran.MVU.Remote` (Phase 851, `DECISIONS.md` D36) — new

References `Fuaran.MVU` and FSharp.Core. Nothing in `Fuaran.MVU` references it. Namespace `Fuaran.MVU.Remote`.

| Surface | What it is |
|---|---|
| `Request<'event>`, `Call<'event>` | The channel's call: `Request.Event of 'event` / `Request.Acknowledge of ids: int64 list` / `Request.Resync`; `{ Sequence: int64; Applied: int64; Request }`. No principal anywhere |
| `Frame<'body>` | The channel's stream, generic in the host's body: `Patch of number * body` / `Baseline of number * body` (view frames, numbered from one) / `Effect of id * body` / `Refused of sequence * Refusal` |
| `Refusal` | `Anonymous` / `OutOfSequence of last` / `Rejected of reason` / `NoView` / `QueueFull of accepted` / `NotAccepted of accepted * NotAccepted` / `Closed` |
| `MethodShape`, `ChannelMethod`, `Channel` | `Call` / `Stream`; `{ Id; Shape; Alone }`; `{ Name; Anonymous: Principal option }`. `Channel.event` (`event`, a call, alone: never batched), `Channel.frames` (`frames`, a stream), `Channel.methods`, `Channel.named` (refuses an anonymous connection), `Channel.admitAnonymous: Principal -> Channel -> Channel` |
| `Remote<'event, 'msg, 'view, 'body>` | `{ Resolve: 'view -> 'event -> Result<'msg list, string>; Baseline: 'view -> 'body; Patch: 'view -> 'view -> 'body; Send: Frame -> unit; Notify: Notice -> unit; Capacity; History; Pending; Threads }`; `Remote.create resolve baseline patch send` (notices dropped, 64 each, `Threads.Serialised`) |
| `Notice<'body>`, `Threads` | `Acknowledged of id * body` / `Unacknowledged of id * body` / `Refused of sequence * Refusal`; `Serialised` (nothing checked) / `Checked` (a second thread inside the session throws `InvalidOperationException`; .NET only) |
| `Session<'event, 'msg, 'view, 'body>` | `Session.Open: Channel * Principal option * Remote -> Result<Session, Refusal>` (a `Pending` below one is refused with an exception); `Run: Component * Interpreter * Host * 'flags -> Runtime` (once: builds and starts the runtime with the session's fixed ring as its queue and its render sending frames); `Receive: Call -> unit`; `Effect: 'body -> int64`; `Close`; `Channel`, `Principal`, `Frame`, `Sequence`, `Pending`, `Queued`, `Capacity`, `IsClosed` |

Tested on .NET (`tests/Fuaran.MVU.Tests/RemoteTests.fs`, nine cases over the six requirements and the threads check).
It has no model of its own; its `remote-*` rows on the claims ladder are tested, not proved, and that it compiles
under Fable is not claimed (D36.9).

## 0.3.0 — released 2026-12-07 as `v0.3.0`

**Class: breaking.** Opened by Phase 778 (`DECISIONS.md` D34), which changes what `Fuaran.MVU` decides and holds:
0.2.0 is released as `v0.2.0`, so a change to the packed surface cannot ride it, and through the `0.x` line a
breaking class advances the minor. Each change below closes a finding of a security review.

- **`Fuaran.MVU` — `Fuel` gains `Parked` and `Refusals`** (breaking: a record gaining fields stops a full literal
  compiling; `Fuel.defaults` carries both, 256 and 1,024). At the parked bound a step that needs approval is refused
  (`Denied`, reported and recorded) and the steps already waiting stay; `Runtime.Refusals` keeps the most recent
  `Fuel.Refusals` refusals and counts the rest in the new `Runtime.RefusalsDropped`; a bound of zero or less parks,
  or keeps, nothing (D34.4).
- **`Fuaran.MVU` — a `Fuel.Drain` below one is refused** when the runtime is made (`ArgumentException`, naming
  `Fuel.Drain`). It used to recurse without end through a scheduler that runs at once, or never drain through a
  deferred one (D34.4).
- **`Fuaran.MVU` — a grant is decided under the approver's registry too.** `Gate.decide` and `Gate.decideUnder` read
  the approver's registry as one more ceiling; a step the approver's registry refuses is denied, its message prefixed
  by the new literal `Gate.ApproverCeilingRefuses` (D34.1). A behaviour change: an approval that committed may now be
  refused.
- **`Fuaran.MVU.Kernel` — `FixedRing` and `DrainBuffer` gain `MaximumCapacity`** (2^30). A capacity above it is
  refused when the queue is made (`ArgumentException`), and a `DrainBuffer` push that would need an array longer than
  it is refused (`InvalidOperationException`); `DrainBuffer.Push` is no longer "never refused" (D34.3). Both used to
  fail inside the allocation or the index past this size, naming nothing.
- **`Fuaran.MVU.Session` — `Commitment.opens` compares in fixed time**, as bytes. Its answers are unchanged: a
  commitment opens only as `take` wrote it (D34.2).

Phase 789 (`DECISIONS.md` D35) rides the same draft: every change below is breaking, which the draft already carries,
so the number does not move. A performer's signature is part of the contract: a change to what a performer is handed,
or to what it hands back, is breaking.

- **`Fuaran.MVU` — the kind's `Replies` is enforced.** A message a performer hands over is now named with its message
  kind, and the runtime refuses, at acceptance, one whose kind its effect kind's `Replies` does not declare: the new
  case `NotAccepted.ReplyUndeclared of kind * reply`, reported through `EnvelopeNotAccepted` and never dispatched. The
  check covers a call's answers and a resource's events alike, and a refused answer spends the effect's one answer.
  An empty `Replies` declares no answer at all (D35.1).
- **`Fuaran.MVU` — a performer is handed its placement.** The new record `Placement = { Sequence: int64; Position:
  int }`: the sequence number of the step that emitted the effect, and the effect's position in that step's emission
  order. `Handled.Perform` is `Placement -> Performance<'msg>` (was `unit -> Performance<'msg>`). An answer is accepted
  with `Source.Answer(kind, placement.Position)` and `placement.Sequence` as its cause (D35.2).
- **`Fuaran.MVU` — a performer names what it hands over.** The new alias `Deliver<'msg> = string -> 'msg -> unit`, the
  message kind first. `Performance.Reply` takes `Deliver<'msg> -> unit` and `Started.Start` takes `Deliver<'msg> ->
  IDisposable` (each was `('msg -> unit)`); `Handled.mapMsg` and `Started.mapMsg` carry the kind through (D35.1).
- **`Fuaran.MVU` — `Runtime.Resume` takes `ResumedStep<'msg, 'effect> list`** for its boot, in place of a step list:
  `ResumedStep.Again(placement, effect)` sends an effect again under the placement it was first emitted under, and
  `ResumedStep.Fresh step` is a step of the resumed boot's own, placed as the boot places it (D35.3).
- **`Fuaran.MVU.Session` — a restore keeps an effect's placement.** `Log.restore` hands an effect it sends again the
  step and the position the log recorded for it, and a replay keeps a re-sent effect at its first key, so a restore of
  a restored log hands it the same placement again (D35.3).
- **`Fuaran.MVU.Testing` — `HarnessOptions` gains `ReplyKind: 'msg -> string`** (breaking: a record gaining a field),
  defaulting to the new literal `HarnessOptions.TestReply`, which the harness's test kind declares in its `Replies`.
  The harness gains `Placements`, each effect with the placement it was handed, which `ClearPerformed` clears too.
- **`Fuaran.MVU.Browser` — each standard performer names its answer** by the `StandardAnswer` case it hands over
  (`Confirmed`, `FileBody`, `Stored`, …), which the standard kinds declare; a host's report names a `ReplyUndeclared`
  refusal in a sentence.
- **`Fuaran.MVU.React` — `AfterPaint.kind` declares its answer** as the new literal `AfterPaint.Painted` (its
  `Replies` was empty, so under enforcement its one answer would be refused).
- **Build — the proof oracle's FSharp.Core is pinned** to the repository's `FSharpCoreVersion` (10.1.300), the version
  `Directory.Packages.props` pins for every package, so a newer SDK does not float the test host's FSharp.Core; the
  oracle project is not packable. Each package's Fable sources are packed under `fable/` with forward slashes.
- **Every package — the Core pin moves from 0.46.0 to 0.47.1**, at the one property `FuaranCoreVersion` (D35.6). Every
  nuspec of the six packages that names a `Fuaran.Core.*` package names it at 0.47.1, and each restore graph of the
  repository holds one Core version, 0.47.1. No source file changed: what this repository uses of Core is the same at
  both versions. A Core dependency is a floor, so a consumer on Core 0.47.1 holds one Core version without a pin of
  its own, and a consumer on a LATER Core still needs this package raised: restore takes the lowest version a
  dependency admits, and a consumer that does not pin `Fuaran.Core.AiSurface` itself is handed 0.47.1 beside its newer
  Core.

**What a consumer does.** A host that builds `Fuel` by full literal adds `Parked` and `Refusals` (or starts from
`Fuel.defaults`); a host that reads `Runtime.Refusals` as the whole history reads `RefusalsDropped` beside it, or its
reports; a host whose approvers act through restricted registries expects their approvals of steps those registries
refuse to be denied. From Phase 789: an interpreter declares in each kind's `Replies` every message kind its
performers hand over; a performer takes its `Placement` (`fun placement -> …`, or `fun _ -> …` where it needs none)
and names the kind of each message it delivers or emits (`deliver "Kind" msg`); a performer that keyed idempotency on
its own count of steps may key it on the placement, which a restore keeps; a caller of `Runtime.Resume` wraps its
boot steps in `ResumedStep`; a harness whose messages are not all one kind sets `ReplyKind`; a consumer raises its own
`Fuaran.Core.*` pins to 0.47.1 with this release, or, on a later Core, pins `Fuaran.Core.AiSurface` and
`Fuaran.Core.Function` at its own Core version until this package is raised to it. Nothing else moves.

## 0.2.0 — released 2026-12-01 as `v0.2.0`

**Class: breaking**, by its dependencies alone. Every `Fuaran.Core.*` package the repository pins moves from 0.44.1
to 0.46.0, at the one property `FuaranCoreVersion` (Phase 768, `DECISIONS.md` D33). No source file changed and no
public signature of the six packages moved: the surface guard renders `Fuaran.MVU`, `Fuaran.MVU.Kernel`,
`Fuaran.MVU.React` and `Fuaran.MVU.Browser` identically to the published packages. The class comes from the floor:
`Fuaran.MVU` and `Fuaran.MVU.Session` name Core's types in their surface (`Fuaran.Core.Actor`, the capability
registry, the policy gate and decision, the op-stream's records, witness and hash function), and Core 0.45.0 and
0.46.0 are each a breaking release on the `0.x` line, so taking this version takes a breaking Core with it. Through
the `0.x` line a breaking class advances the minor.

Every nuspec of the six packages that names a Core package names it at 0.46.0, and each restore graph of the
repository holds one Core version, 0.46.0. `Fuaran.ClientEffects` stays at 0.1.0: its `Fuaran.Core.Wire` 0.44.1 is a
floor, which the rest of the browser package's closure lifts to 0.46.0.

**What a consumer does.** Raise its own `Fuaran.Core.*` pins to 0.46.0 with this release, in the same change, so its
graph holds one Core version; then adapt to Core 0.45.0's and 0.46.0's breaking entries where its own code meets them
(their release notes name each one and what a consumer writes instead). Nothing changes in how it calls this
repository's packages. One Core change reaches the gate and is inert here: from 0.45.0 Core keys a capability
invocation's arguments by qualified hole name rather than address, and every capability the gate registers names
each hole as its address (`args`, `destination`), so the gate binds and decides exactly as it did.

## 0.1.1 — released 2026-11-25 as `v0.1.1`

A fix, with no change of contract. The React adapter hands its view one dispatch function for the life of the
mount in a Release transpile too, as `Mounted` documents; in 0.1.0 a Release transpile built a new one on every
render (`DECISIONS.md` D32). No public signature moved.

## 0.1.0 — released 2026-11-22 as `v0.1.0`

The first slot. Nothing before it was released. Phase 646 opened it with one package; Phase 647 added two
(an additive change, which rides the draft). Phase 648 extended `Fuaran.MVU` with the gate over Core's registry,
the grant and the principal-to-actor mapping, and took the package's first `Fuaran.Core.*` references; the one
verb whose shape changed within the draft, `Runtime.Approve`, is recorded in `DECISIONS.md` D27.4 (the slot is
untagged and unpinned, so there is no consumer contract it breaks). Phase 649 added a fourth package,
`Fuaran.MVU.Session` (additive, riding the draft), and changed `Fuaran.MVU`'s record seam within the draft: an
answer names its effect's position, a step record carries the grant it was decided with, and a runtime can resume
from a restored log (`DECISIONS.md` D28.6). Phase 720 added a fifth package, `Fuaran.MVU.React` (additive, riding
the draft), and touched no existing package's surface. Phase 719 added a sixth, `Fuaran.MVU.Browser` (additive, riding
the draft), touched no existing package's surface, and moved the one Core pin from 0.43.0 to 0.44.1, the Core version
`Fuaran.ClientEffects` references (`DECISIONS.md` D30.10).

### `Fuaran.MVU.Kernel` (Phase 646, `DECISIONS.md` D25) — new

FSharp.Core only. Namespace `Fuaran.MVU.Kernel`.

| Surface | What it is |
|---|---|
| `DrainBuffer<'item>(capacity: int)` | The queue for single-threaded hosts and for .NET under the runtime's lock. `Push: 'item -> unit` (never refused; grows), `Pop: unit -> 'item option`, `Take: unit -> 'item` (refuses an empty buffer with an exception), `Count`, `IsEmpty`, `Capacity` (the slots held now), `static MinimumCapacity = 2` |
| `FixedRing<'item>(capacity: int)` | The queue for a host that must refuse: a server connection, a device. `Push: 'item -> bool` (`false` when full, and nothing changed), `Pop: unit -> 'item option`, `Count`, `IsEmpty`, `IsFull`, `Capacity` (the configured capacity, floored), `static MinimumCapacity = 1` |
| `ResourceDiff.Plan<'k, 'd>` | `{ Stops: 'k list; Keeps: 'k list; Starts: ('k * 'd) list }`, each in key order; a key in both `Stops` and `Starts` is a restart |
| `ResourceDiff.isEmpty` | `Plan -> bool`: nothing to stop and nothing to start |
| `ResourceDiff.plan` | `running: Map<'k, 'd * 'h> -> held: Map<'k, 'd> -> wanted: Map<'k, 'd> -> Plan<'k, 'd>` when `'k: comparison` and `'d: equality` |
| `ResourceDiff.apply` | `stop: ('k -> 'h -> unit) -> start: ('k -> 'd -> 'h option) -> running -> held -> wanted -> Plan -> Map<'k, 'd * 'h> * Map<'k, 'd>`: every stop, then every start, each in key order; a start answering `None` holds the key |
| `ResourceDiff.sameInstance` | `'model -> 'model -> bool`: reference equality, the one condition under which a host may skip the diff |

Neither queue is thread-safe: one operation at a time is the host's premise.

### `Fuaran.MVU` (Phase 647, `DECISIONS.md` D26; the gate Phase 648, D27) — new

References `Fuaran.MVU.Kernel`, FSharp.Core, and the published `Fuaran.Core.Function` and `Fuaran.Core.AiSurface`
packages (one pin, `FuaranCoreVersion`, 0.44.1). Namespace `Fuaran.MVU`.

| Surface | What it is |
|---|---|
| `Step<'msg, 'effect>` | `Do of 'effect` or `Then of 'msg`, with `op_Implicit` from an effect; `Step.map`, `mapAll`, `bind`, `effects`, `followUps`. `NoEffect`, `NoResource` are the placeholders |
| `Stamp` | `{ At: int64; Sequence: int64; Seed: uint64 }`; `Stamp.freshId: int -> Stamp -> string` (16 hex characters), `forChild: string -> Stamp -> Stamp`, `forFollowUp: int -> Stamp -> Stamp`, `forTest: int64 -> Stamp`; the `Seed` module (`mix`, `ofSequence`, `forChild`, `forFollowUp`, `fresh`) |
| `Principal` | `User of id` / `Host` / `Agent of model * version * id` / `Foreign of source`; `Principal.actorId` (injective, a prefix per case); `Principal.toActor: string -> string -> Principal -> Fuaran.Core.Actor` (a user is `Human`; the host, an agent and a foreign source are `Agent`, ids prefixed per case; injective) |
| `ResourceKey` | `ResourceKey of string list`; `constant`, `named`, `prefix`, `segments` |
| `Source`, `Envelope<'msg>` | `External` / `Answer of kind * effect` (the answered effect's position in its step's emission order, Phase 649) / `FromResource of key * instance` / `FromRuntime` / `Boot`; `{ Sequence; Msg; Author; Source; Cause; Stamp }` |
| `Component<'flags, 'model, 'msg, 'effect, 'resource, 'view>` | `{ Init: 'flags -> 'model * Step list; Update: Stamp -> 'msg -> 'model -> 'model * Step list; Resources: 'model -> Map<ResourceKey, 'resource>; View: 'model -> 'view }`; `Component.plain` (no stamp), `lift`, `liftWith`, `prefixResources`; `Lifted<…>` |
| `LegacyEffect<'msg>` | A sealed class over `LegacySite(site)`: equal by site label; `Run: ('msg -> unit) -> unit` |
| `EffectKind` and friends | `{ Id; Shape; Classes; Determinism; Answers; Replies }`, `Shape` (`Call` / `Signal` / `Stream`), `DeterminismSource`, `Trust` (`FirstParty` / `Untrusted of who` / `FromModel of model * version * id` — a reply to a model call is the agent's), `Invocation { Kind; Args: string option; Destination }`, `Destination` (`Local` / `Remote of origin`) |
| `Performance<'msg>` | `Reply of (('msg -> unit) -> unit)` (one answer) or `Signal of (unit -> unit)` (none) |
| `Handled<'msg>`, `Started<'msg>` | `{ Invocation; Perform }`, `{ Invocation; Start: ('msg -> unit) -> IDisposable }`; `Handled.mapMsg`, `Started.mapMsg` |
| `Refusal<'effect>`, `NotAccepted` | `Denied` / `UpdateThrew` / `ChainTooLong` / `Unregistered` / `PerformerThrew` / `Stale` / `Rejected` / `Cancelled`; `Terminated` / `Revoked` / `QueueFull` |
| `Interpreter<'msg, 'effect, 'resource>` | `{ Kinds; Effect; Resource; Refused; Lost; DrainEnded }`; `Interpreter.create`, `tryKind` |
| `Decision`, `Proposal<'effect, 'resource>`, `Decide<…>` | `Allow` / `NeedsApproval` / `Deny of reason`; `{ Author; Sequence; At: int64; Effects: (Invocation * 'effect) list; Starts: (ResourceKey * Invocation * 'resource) list; Stops; Grant: Grant option }` (`At` and `Grant` Phase 648); `Proposal.invocations`, `Proposal.request` (the injective request identity, Core's field encoding); `Decide.allowAll` |
| `Grant` | `{ Parked: int; Request: string; Approver: Principal; ExpiresAt: int64; Generation: int }`; `Grant.mint: int -> Proposal -> Principal -> int64 -> int -> Grant`. Single use; presented through `Runtime.Approve` only |
| `DecisionContext`, `Restriction` | `{ Actor; Grant: Grant option; At; Generation }` — what Core's gates read; `Only of kinds` / `ApprovalFor of classes` / `Refusing of classes` / `Gated of PolicyGate<DecisionContext, Capability, (string * string) list>` |
| `Gate<'effect, 'resource>` | `{ Kinds; Host: CapabilityRegistry<DecisionContext>; Restrictions: Principal -> Restriction list; Policy: Principal -> Proposal -> PolicyDecision; Generation }`; `Gate.create kinds hostGates restrictions policy` (generation one; a repeated kind id refused), `Gate.rebuild previous …` (generation plus one), `Gate.allowAll`, `Gate.capabilityOf`, `Gate.bindings`, `Gate.classesOf`, `Gate.grantVerdict`, `Gate.registryOf`, `Gate.uncovered`, `Gate.decideFor`, `Gate.decide: Gate -> Decide`, `Gate.decideUnder: Gate -> Principal list -> Decide`, `Gate.mount: Gate -> Interpreter -> Result<Decide, string list>`, `Gate.grant: Gate -> ParkedStep -> Principal -> int64 -> Grant`; `Gate.ArgsAddress`, `Gate.DestinationAddress` |
| `Chain<'model, 'effect>`, `ChainOutcome`, `Chain.compute`, `Chain.continueFrom` | The chain as a pure function: `{ Model; Effects; Messages }`, `Computed` / `TooLong of limit` / `Threw of exn` |
| `Fuel`, `Queue<'item>` | `{ Chain: int; Drain: int; Log: int }` (`Fuel.defaults` = 256 / 1024 / 1024; Phase 716 added `Log`, the step log's ring bound, zero keeping none); `Growing of DrainBuffer` / `Bounded of FixedRing` (`Queue.growing`, `bounded`) |
| `Host<'model, 'msg, 'effect, 'resource, 'view>` | `{ Clock; Seed; Render; Schedule; Report; Record; Decide; Fuel; Queue; OnTerminated }`; `Host.create clock seed render` (`Record` is `ignore`: no sink, nothing written). `Record` is the session seam |
| `StepOf<'msg>`, `StepOutcome`, `StepRecord<'msg>`, `Report<…>` | `BootStep of Stamp` / `Step of Envelope` (`StepOf.sequence` of a boot is its stamp's); `Committed` / `Parked of id` / `Refused of reason`; `{ Of; Outcome; Grant: Grant option }` (`Grant` Phase 649: the grant a step was decided with); the reports |
| `Runtime<'flags, 'model, 'msg, 'effect, 'resource, 'view>(comp, interpreter, host, flags)` | `Start`, `Dispatch: 'msg * Principal -> Result<int64, NotAccepted>`, `Preview: Stamp * 'msg * Principal -> Preview`, `Approve: Grant -> bool` (Phase 648, was `int -> bool`: the parked step the grant names is resolved once, the chain recomputed, the request checked against the grant's — `Stale` otherwise — and the step decided again with the grant presented), `Reject: int -> bool`, `Terminate`; `Runtime.Resume(comp, interpreter, host, model, steps, after)` (Phase 649: boots from a restored model with `steps`, at sequence `after + 1`); observables `Model`, `Renders`, `Yields`, `RefusedAtAcceptance`, `Refusals`, `IsTerminated`, `Running`, `InstanceOf`, `Held`, `Parked`, `Log` (Phase 716: the most recent `Fuel.Log` records, oldest first), `LogDropped` (Phase 716: records dropped to stay within the bound), `Sequence` |
| `Replay.run` | `Component -> 'flags -> StepRecord list -> 'model`, nothing performed; a log from a fresh boot (a resumed boot is the session's) |

Not thread-safe: the host premise per kind of host is `DECISIONS.md` D26.2.

### `Fuaran.MVU.Session` (Phase 649, `DECISIONS.md` D28) — new

References `Fuaran.MVU`, FSharp.Core and the published `Fuaran.Core.OpStream` package (the one pin,
`FuaranCoreVersion`, 0.44.1). Nothing in `Fuaran.MVU` references it. Namespace `Fuaran.MVU.Session`.

| Surface | What it is |
|---|---|
| `Disclosure`, `Recorded`, `WithheldField`, `MessageCodec<'msg>` | `Shown` / `Withheld` / `Secret`; `Recorded.Clear of value` / `Recorded.Committed of commitment`; `{ Sequence: int64; Path; Commitment }`; `{ Fields: 'msg -> (string * string) list; Read: (string * string) list -> Result<'msg, string> }` |
| `Entry` and its parts | `Entry.Step of StepEntry` / `Entry.Lost of sequence * LostReason` (`Secret` / `Codec`); `StepEntry { Stamp; Author; Source: EntrySource; Cause; Message: (string * Recorded) list; Boot: EntryBoot option; Outcome: EntryOutcome; Grant: GrantEntry option }`; `EntrySource`, `EntryOutcome`, `EntryBoot` (`Init` / `Resumed of Settled list`), `Settled` (`Resent` / `Interrupted` / `Cancelled`), `GrantEntry` |
| `EntryCodec.encode`, `EntryCodec.decode` | The canonical form `{"f":[…]}`, written with Core's string spelling and read with Core's line reader |
| `Hmac.sha256`, `Hmac.hex`, `CommitmentKey`, `Commitment` | HMAC-SHA-256 over Core's SHA-256; `CommitmentKey.OfBytes: byte[] -> Result<CommitmentKey, string>` (at least 32 bytes; never printed); `Commitment.take: CommitmentKey -> int64 -> string -> string -> string`, `Commitment.opens`, `Commitment.tag` |
| `LogStream` | `witness: StreamWitness<Entry, unit, unit>`, `create: HashFn -> Stream<Entry, unit, unit>`, `verify: HashFn -> OpRecord<Entry> list -> bool` (Core's `OpStream.verifyChain`) |
| `Store` | `{ Append: OpRecord<Entry> -> Result<unit, AppendFault>; Records: unit -> Result<OpRecord<Entry> list, string> }`; `Store.inMemory` (the default; the browser's), `Store.lines: HashFn -> (string -> unit) -> (unit -> string) -> Store` (Core's JSONL, read back verified), `Store.ofStreamStore: HashFn -> StreamStore -> string -> Store` (a stream of any `Fuaran.StreamStore` store, each append guarded by the head). `Append` answered `unit` until 0.7.0, which also removed `Store.file` |
| `AppendFault`, `NotRecorded` (0.7.0) | `Stale of expected: Head * actual: Head` / `Held of detail` / `Indeterminate of reason` / `Unanswered` / `Unavailable of reason` / `Unwritable of reason`; `AppendFault.mayHaveLanded`, `AppendFault.toString`; the exception `Session.Record` raises, with its `Fault` |
| `SessionOptions<'msg>` | `{ Name; Version; Codec; Disclose: string -> string -> Disclosure; Key; OnWithheld: WithheldField -> string -> unit; HashFn }`; `SessionOptions.create name version codec key` (every field shown, no vault, SHA-256) |
| `Session<'msg>` | `Session.Open: SessionOptions * Store -> Result<Session, string>` (continues the store's chain; refuses one that does not verify); `Record: StepRecord -> unit` (the sink: `{ host with Record = session.Record }`; raises `NotRecorded`), `Records`, `Head`, `Count`, `Options` |
| `Paths` | The paths the disclosure function is handed: `message`, `answerKind`, `resourceKey`, `reason`, `grantRequest`, `settled` |
| `Folded<'model, 'effect>`, `ReplayFault` | `{ Model; Outstanding: Map<int64 * int, 'effect>; Parked: Map<int64, int>; Last: int64 }`; `Lost` / `Withheld` / `RevealMismatch` / `Unreadable` / `UpdateThrew` / `NotOutstanding` |
| `RestoreOptions<'msg, 'effect>` | `{ Idempotent: Set<string>; Interrupted: 'effect -> 'msg option }` |
| `Log` | `initial`, `witness` (the component as Core's stream witness), `stream` (for Core's snapshots and compaction), `replay: Component -> 'flags -> Interpreter -> SessionOptions -> (WithheldField -> string option) -> OpRecord<Entry> list -> Result<Folded, int * ReplayFault>` (Core's `OpStream.replay`; performs nothing, reads no clock, decides nothing), `declareIdempotent: Interpreter -> string list -> Result<Set<string>, string list>`, `restore: Component -> 'flags -> Interpreter -> Host -> RestoreOptions -> Session -> Folded -> Runtime` |

### `Fuaran.MVU.Testing` (Phase 647, `DECISIONS.md` D26.7) — new

References `Fuaran.MVU` and FSharp.Core; no test framework. Namespace `Fuaran.MVU.Testing`.

| Surface | What it is |
|---|---|
| `Answer<'msg>` | `Immediate of 'msg` / `Outstanding` / `NoAnswer`: how the scripted interpreter answers an effect |
| `HarnessOptions<'msg, 'effect, 'resource>` | `{ Kinds; Describe; DescribeResource; Answers; Decide; Clock; Seed; Fuel }`; `HarnessOptions.defaults`, `testKind`, `countingClock` |
| `Harness<…>` | `Harness.start comp flags`, `Harness.startWith options comp flags`; `Runtime`, `Model`, `Send`, `SendAs`, `Performed`, `ClearPerformed`, `Outstanding`, `Answer`, `AnswerWhere`, `Started`, `Stopped`, `Emit`, `EmitterOf`, `Views`, `Reports`, `ClockReads`, `Preview` |
| `Law.deterministic` | `Component -> (Stamp * 'msg * 'model) list -> string list`: `Update` twice on each input gives the same result |
| `Law.replayReproduces` | `Component -> 'flags -> StepRecord list -> 'model -> string list` |

### `Fuaran.MVU.React` (Phase 720, `DECISIONS.md` D29) — new

References `Fuaran.MVU`, FSharp.Core, Fable.Core 5.0.0 and Fable.React.Types 18.4.0 (React's types; not Feliz).
Namespace `Fuaran.MVU.React`.

| Surface | What it is |
|---|---|
| `IGovernedView`, `Governed.admit` | The mark a governed surface demands of a view; `admit: Component<…, 'view> -> Component<…, 'view>` when `'view :> IGovernedView`, so a component whose view is an `ElementView` does not compile there (D29.5) |
| `ElementView<'msg>` | Sealed; `Build: ('msg -> unit) -> ReactElement`. `ElementView.ofElement`, `ofView: ('model -> ('msg -> unit) -> ReactElement) -> 'model -> ElementView<'msg>`, `toElement` |
| `ReactApi`, `Ref`, `Root` | The slice of React the adapter calls: `{ CreateElement; UseSyncExternalStore; UseRef; CreateRoot; HydrateRoot }`; `Ref = { mutable current: obj }`; `Root = { Render; Unmount }` |
| `StoreSnapshot<'model, 'view>`, `ModelStore<'model, 'view>` | `{ Model; View; Version }`; the store: `Snapshot`, `First` (the server snapshot), `Published`, `Subscribers`, `IsClosed`, `Subscribe`, `GetSnapshot`, `GetServerSnapshot`, `Publish: 'model * 'view -> bool` (not after `Close`, not for the same model instance), `Close` |
| `RootProps`, `StoreRoot.root` | The root component (`Func<obj, ReactElement>`) and its props |
| `ModelStore.useSelector`, `ModelStore.refEquals` | `ReactApi -> ModelStore -> ('model -> 'slice) -> ('slice -> 'slice -> bool) -> 'slice`: a hook answering the previous slice while `equals` holds |
| `Timing` | `{ Task: (unit -> unit) -> unit; AfterPaint: (unit -> unit) -> unit }` |
| `Scheduler` | `Scheduler(timing)`: `Schedule: (unit -> bool) -> (unit -> unit) -> unit` (one pending; skipped when the check fails), `Close`, `Ran`, `Skipped`, `Pending` |
| `AfterPaint` | `Kind = "fuaran.mvu.react/after-paint"`, `kind: EffectKind` (a call, answered by the host), `handle: Timing -> 'msg -> Handled<'msg>` (one answer, after the next paint) |
| `Attach`, `Hydration` | `Fresh` / `Hydrate`; `Hydration.choose: Attach -> bool -> Attach`, `Hydration.attach: ReactApi -> obj -> Attach -> ReactElement -> Root` |
| `Carried`, `HotReload` | `{ Model: obj; Sequence; Shape }`; `enabled`, `shapeOf: Type -> string`, `take`, `register`, `forget`, and `Marker` in a `DEBUG` build only; inert in any other (D29.7) |
| `Binding`, `MountOptions<…>`, `Mounted<…>`, `Mount` | `{ React; Timing }`; `{ Container; Attach; ToElement; Author; Host; Store; HotKey; Shape }`; `Runtime`, `Store`, `Scheduler`, `Resumed`, `Dispatch: 'msg -> Result<int64, NotAccepted>`, `Unmount`; `Mount.options`, `Mount.mount: Binding -> MountOptions -> Component -> Interpreter -> 'flags -> Mounted` |
| `Live` | Inline, for Fable only: `react`, `timing`, `binding`, `container`, `shapeOf<'model>`, `elements` (mount a bridged component by element id) |

### `Fuaran.MVU.Browser` (Phase 719, `DECISIONS.md` D30) — new

References `Fuaran.MVU`, FSharp.Core, `Fuaran.ClientEffects` 0.1.0 (its own pin, `FuaranClientEffectsVersion`) and
Fable.Core 5.0.0. Not `Fuaran.MVU.React`, and the adapter does not reference it. Namespace `Fuaran.MVU.Browser`.

| Surface | What it is |
|---|---|
| `StandardEffect` | `Client of ClientEffect` (the eight client arms, declared only in `Fuaran.ClientEffects`) / `ReadStorage of StorageArea * key` / `WriteStorage of StorageArea * key * value` / `RemoveStorage of StorageArea * key` / `After of label * milliseconds`; equality, so a test compares effects as values |
| `StandardResource` | `Every of label * milliseconds`: the repeating timer, a resource |
| `StorageArea`, `FileReadFailure` | `Local` / `Session`; `NoNode` / `NoFile` / `UnknownEncoding` / `ReadFailed of reason` |
| `StandardAnswer` | `Confirmed of token * yes` / `FileBody of nodeId * encoding * Result<string, FileReadFailure>` / `Stored of StorageArea * key * string option` / `Elapsed of label` / `Ticked of label` |
| `Standard` | `Prefix = "fuaran.mvu.browser/"`; the classes `Reads`, `Writes`, `Navigation`, `UserVisible`; `kinds: EffectKind list` (thirteen, each with its classes, D30.2); `kindOf: StandardEffect -> string`; `EveryKind`; `destinationOf: string -> Destination`; `invocation: StandardEffect -> Invocation`; `resourceInvocation: ResourceKey -> StandardResource -> Invocation` |
| `Dom` | `{ WriteClipboard; Assign; OpenBlank; PushState; Resolve; Focus; Download; ReadFile; Print; Confirm; StorageGet; StorageSet; StorageRemove; Delay; Repeat; Error }`: the browser as the performers and the host use it |
| `Performers` | One performer per kind (`writeToClipboard`, `navigate`, `pushState`, `focus`, `download`, `readFileBody`, `print`, `confirm`, `readStorage`, `writeStorage`, `removeStorage`, `after`), each answering `Performance<'msg>`; `handle: Dom -> (StandardAnswer -> 'msg) -> StandardEffect -> Handled<'msg>`; `start: Dom -> (StandardAnswer -> 'msg) -> ResourceKey -> StandardResource -> Started<'msg>` |
| `StandardInterpreter` | `create: Dom -> (StandardAnswer -> 'msg) -> Interpreter<'msg, StandardEffect, StandardResource>`; `embed: Dom -> (StandardAnswer -> 'msg) -> ('effect -> StandardEffect option) -> ('resource -> StandardResource option) -> Interpreter<'msg, 'effect, 'resource> -> Interpreter<'msg, 'effect, 'resource>` (the standard kinds first) |
| `BrowserHost` | `describe: Report -> string option`; `create: Dom -> (unit -> int64) -> uint64 -> ('view -> unit) -> Host` (the growing queue, a continuation in a task of its own when work remains, reports to `Dom.Error`); `mount: Host -> Component -> Interpreter -> 'flags -> Runtime` (built and started) |
| `Live` | Inline, for Fable only: `dom` (a node address is an element id), `host` (the browser's clock and a random seed) |

**Where it runs (D30.8).** `Kinds.fs`, `Performers.fs` and `BrowserHost` touch no DOM: they compile and are tested on
.NET and under Fable, so an application's tests compare its standard effects as values and run its performers against
a stand-in with no browser. `Live` is the only code that touches the DOM. It compiles on .NET, being inline over
Fable's emit, but runs only under Fable in a browser.

## What is proved, tested, assumed and not claimed

The ladder is [`proofs.json`](proofs.json), one row per claim; this table is its summary and names the
rows. The `Proofs.Ladder` test family holds every row to the tree.

| Part | Proved (`proofs.json` rows) | Tested | Assumed | Not claimed |
|---|---|---|---|---|
| Drain buffer | `drain-fifo`, `drain-reset-agrees-with-empty`, `drain-yield-drops-nothing`, `drain-cleared-outside-window`, `drain-placeholder-unobserved`, `drain-take-is-pop` | `drain-agrees-with-kernel`, `kernel-laws-on-both-hosts`, `models-fingerprint-across-hosts` | `extractor-and-compiler-trusted`, `host-serialises-the-queues` | Anything about two operations at once; what the host does while yielded |
| Fixed ring | `ring-bounded-fifo`, `ring-push-refused-iff-full`, `ring-refused-push-unchanged`, `ring-placeholder-unobserved`, `ring-cleared-outside-window` | `ring-agrees-with-kernel`, `kernel-laws-on-both-hosts`, `models-fingerprint-across-hosts` | the same two | Anything about two operations at once; what a host tells a refused producer |
| Keyed diff | `diff-start-spec`, `diff-stop-spec`, `diff-keep-spec`, `diff-restart-spec`, `diff-keys-after-are-wanted`, `diff-held-unchanged-not-started`, `diff-plan-twice-empty`, `diff-sequence-shape`, `diff-identity-skip-agrees`, `diff-sorted-is-a-map` | `diff-agrees-with-kernel`, `kernel-laws-on-both-hosts`, `models-fingerprint-across-hosts` | `extractor-and-compiler-trusted`, `start-outcome-is-a-function`, `key-order-is-irreflexive` | Liveness tokens, level-triggering and when the skip is taken are the step machine's |
| The chain | `chain-messages-bounded`, `chain-fuel-monotone`, `chain-whole` | `step-machine-agrees-with-runtime`, `runtime-rules-on-both-hosts`, `models-fingerprint-across-hosts` | `update-is-total` | Which seed each follow-up reads (the stamp laws test it, `prototype-laws-on-both-hosts`) |
| The step machine | `machine-exactly-once-in-order`, `machine-step-whole-or-nothing`, `machine-revoked-instance-refused`, `machine-effects-handed-once-in-order`, `machine-one-render-per-drain`, `machine-yield-drops-nothing`, `machine-terminated-absorbing`, `machine-full-queue-refuses`, `machine-invariants-from-initial` | `step-machine-agrees-with-runtime`, `runtime-rules-on-both-hosts`, `prototype-laws-on-both-hosts`, `models-fingerprint-across-hosts` | `update-is-total`, `decision-is-a-function` (realised by the gate), `performer-is-the-hosts`, `host-serialises-the-queues` | The boot, the identity skip, `Resources` throwing, a description that throws (`description-throw-refuses-step`), a held start, `DrainEnded`, synchronous acceptances inside a step, rejection, the approval's lookup and single use, the stamp: tested, not proved (`step-machine-boundary`) |
| The gate | `gate-permitted-or-granted`, `gate-restricted-never-looser`, `gate-unregistered-refused`, `gate-two-ceilings`, `gate-grant-covers-one-step` | `gate-agrees-with-model`, `gate-laws-on-both-hosts`, `performer-classes-audited`, `models-fingerprint-across-hosts` | `performer-unwrapped-call`, `core-join-is-max` (Core's `join_is_max`, `policy_join_monotone_in_context`, `with_gate_tightens_in_context` at v0.43.0), `grant-identity-injective` (Core's D249) | The approver (Core's self-approval refusal, tested), the guidance text, the destination as a field (it rides in the arguments), the runtime's lookup of the parked step; anything about a host's own `Decide`; that an approver understands what they approve |
| The session log | — (no model of its own: the chain is Core's) | `session-laws-on-both-hosts` (replay performs nothing and reproduces the model, ids and times; the withheld and secret values absent from the log's bytes; no sink, nothing written; decisions and grants replayed; restore) | `session-chain-inherited` (INHERITED from Core's proved chain at v0.43.0: integrity and attribution, `intact_verifies`, `tamper_detected`, `tamper_actor_detected`, `compact_preserves_verify`), `update-is-total` | Tamper-evidence of a log held only by the client (an attestable log needs an anchored head, `DECISIONS.md` D28.8); a snapshot's disclosure (none is written, D28.9); telling a performer that threw from an interrupted one at restore (D28.5) |
| The React adapter | — (no model: it decides nothing the runtime decides) | the React laws (`tests/Fuaran.MVU.React.Tests`, on .NET and under Node, transpiled in Debug and in Release): one publish per drain, a yielded drain's continuation, unmount revocation, hydration with `Init` once, the after-paint kind's one answer, hot reload, the bridge, one dispatch per mount handed to every render (`DECISIONS.md` D32), the slice hook; the negative build (a governed admission of an element view must not compile); a Release transpile carries no hot reload | the runtime's `machine-one-render-per-drain`; React honours `useSyncExternalStore`'s contract | Anything run in a real browser: the live binding, React's scheduling, the paint, real server markup, a bundler's hot reload, an application's minified bundle (`DECISIONS.md` D29.8) |
| The browser package | — (no model: it decides nothing the gate decides) | the browser laws (`tests/Fuaran.MVU.Browser.Tests`, on .NET and under Node): every kind registered once with its classes, the invocations, the standard effects as values under the scripted interpreter, each performer against a DOM stand-in, each kind's performer audited against its classes (`standard-kinds-keep-their-classes`), a refused or unregistered kind performing nothing, the host's queue, continuation and reports; under Node only, the live binding against stubbed globals | the gate's rows; the runtime's `machine-effects-handed-once-in-order`; the browser honours the DOM calls `Live` makes | Anything run in a real browser: the live binding against a real DOM, the clipboard's permission, `FileReader`, timer timing, `window.open`'s `noopener`, a save prompt, the print dialogue (`DECISIONS.md` D30.9) |
| The remote session | — (no model: it decides nothing the runtime and the gate decide) | `remote-events-not-messages`, `remote-principal-is-the-connections`, `remote-sequence-strictly-increases`, `remote-resync-and-effects-at-most-once`, `remote-event-call-never-batched`, `remote-bounded-queue-refuses`, `remote-threads-check`, `remote-queue-one-thread-inside`, `remote-queue-order-and-bounds`, `remote-queue-throw`, `remote-traceparent-by-cause`, `remote-traceparent-held-and-nowhere-else` (`tests/Fuaran.MVU.Tests/RemoteTests.fs`, on .NET) | `host-serialises-the-queues` under `Threads.Serialised` (the default, `Threads.Queued`, sees to it, tested; `Threads.Checked` finds an overlap, it does not serialise); the ring's `ring-push-refused-iff-full` and the runtime's `machine-full-queue-refuses` | Anything under Fable (`DECISIONS.md` D36.9); a binding that honours the never-batched mark; that a client performs an effect it was sent (delivery is at most once, D36.6); authenticating the connection; that what is handed over as a `traceparent` is one (D56) |
| Event sourcing | `es-state-is-the-fold`, `es-handle-whole-or-nothing`, `es-replay-never-decides`, `es-retry-decides-on-what-it-appends-to`, `es-idempotent-command`, `es-read-model-catch-up` | `es-agrees-with-model`, `es-laws-on-both-hosts`, `es-stored-events-keep-their-bytes`, `models-fingerprint-across-hosts` | `es-host-serialises-a-stream`, `es-evolve-is-a-function` | That two commands have two keys (the writer's name is the host's); once across two streams; progress under contention (a bounded retry may answer stale); an application's own event texts (it runs `Corpus` over them); any store but the memory store |

The prover, its pin and the leg's posture are the `proof-leg` row and [`proofs/README.md`](proofs/README.md).
