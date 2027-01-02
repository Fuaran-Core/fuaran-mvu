# Decisions

The decisions this repository was cut under. Each is dated, and each says what was decided and why.
A later decision that changes an earlier one says so; an entry is never rewritten.

## D1 — The repository: private at the cut, public-destined, Apache-2.0 (2026-11-11)

The library is Apache-2.0 and is meant to be public. The repository is **private** at its cut, for
one reason: the prototype under `spike/` includes ports of existing application code, and at least
one of those applications is private. A public repository cannot carry that (D4).

Private to public is a deliberate later act. The reverse cannot be undone, which is why the
conservative choice was made first.

## D2 — The name is Fuaran.MVU, and it promises no compatibility (2026-11-11)

The library is named for what it is: a model-update-view runtime. It does not use the name of any
other MVU library, and it promises no API compatibility with one. Compatibility was considered and
set aside so that the design could be shaped around the proved kernel and around effects as values,
not around an inherited surface.

`MVU` is capitalised in every package id.

## D3 — The repository keeps a notice crediting the architecture's origin (2026-11-11)

The architecture follows the Elm Architecture as realised for F# by Fable.Elmish. `NOTICE` credits
it, and any file that descends from that code carries its copyright line beside this project's.

This was chosen over judging, file by file, what still derives from earlier code. A notice is
accurate about where the architecture came from, costs nothing, and does not weaken the position
that the design here is its own.

## D4 — The prototype is evidence, and it is not publishable as it stands (2026-11-11)

`spike/` exists to show that the proposed types hold: it type-checks them and runs ports of real
code against them. It is not the implementation and no package is built from it.

Two consequences for publication:

1. **The ports are replaced before this repository is made public.** Each port that derives from
   application code is replaced with a neutral example that exercises the same shapes.
2. **The public repository is a fresh cut.** Replacing files does not remove them from history. When
   the library is published, it is published from a new history that never contained the ports, and
   this repository's history is archived privately.

Until then, files at the top level of this repository are written to public standard: they name no
private application, product or repository.

## D5 — No implementation phase is started from the prototype alone (2026-11-11)

The prototype is single-threaded, has not been compiled to JavaScript, and its gate is a plain
function. It shows the types hold. It does not show the runtime is right. Four questions are
answered before implementation begins:

1. Does the implicit conversion from an effect to a step compile to JavaScript, is equality on a
   boxed union structural there, and how fast is the proposed queue against the present one?
2. What share of the first host's remote API uses only types the interface-definition language can
   express?
3. How many purity violations does an analyzer find in existing `update` functions?
4. How much of the renderer already reaches the runtime seam?

## D6 — The central type is `Component`, not `Program` (2026-11-11)

The record that holds `Init`, `Update`, `Resources` and `View` is named `Component`. An application
is a root component, and a parent is built from children of the same type.

The design first called it `Program`, the name the Elm Architecture's libraries use. Two things
decided against it:

1. **The name is taken where this library will be used first.** `Fuaran.Program` is the
   programs-as-data domain, and its UI adapter declares a type and a module named `Program`. A host
   that runs a bounded program inside its loop would write `Program.handleEvent` and `Program.run`
   in one file, meaning unrelated things.
2. **Children are first-class here.** In the libraries this design descends from, only the root is
   a `Program` and a child has no type. Here parent and child share one type, and "a component made
   of components" says so where "a program made of programs" does not.

The prototype under `spike/` predates this decision and still says `Program`. It is not renamed: it
is evidence for the design as first drawn (D4), and the implementation is written fresh.

## D7 — This library never evaluates behaviour carried as data (2026-11-11)

A component's `update` is compiled code that a developer wrote and a host trusts. This library runs
it. It does not, and will not, interpret behaviour that arrives as data: handlers in a tree, logic
in a document, or a plan a model wrote. That is `Fuaran.Program`'s job. A program there is bounded
and total, and it can be signed, priced and refused before it runs, which compiled code cannot.

The two meet in one place. `Fuaran.Program` has a step and no queue, and this library is a queue
with a proof behind it. So a program placement is hosted on the loop as a component: its step is
the component's `update`, its effects are registered kinds, and an answer returns as a message.
That component is a bridge that lives beside `Fuaran.Program`, on the pattern of the bridges for
remote calls and model calls. Neither library depends on the other.

Why it is written down: a runtime with an `update` function is one short step from growing a small
interpreter "for convenience", and two evaluators of the same behaviour diverge.

## D8 — What this library shares with Fuaran.Program belongs to Fuaran.Core (2026-11-11)

Both runtimes gate effects on their arguments and destinations, check before running that a host
covers everything that can be asked of it, bound their work by a budget, and can keep a journal.
`Fuaran.Program` already has each of these. They are not built a second time here. Each moves into
`Fuaran.Core` once, taken from `Fuaran.Program`, and both runtimes use it from there.

One case is not settled: the standard vocabulary of client effects (clipboard, navigation, focus,
download and the like). Both runtimes need it, and whether it is declared in `Fuaran.Core` is that
library's decision.

## D9 — Fuaran.Core stays generic; the standard client kinds are not declared there (2026-11-11)

This settles the case D8 left open, and it bounds D8.

`Fuaran.Core` holds mechanisms: a registry, a policy over arguments and destinations, a coverage
check, the shape of a budget. It never holds a domain's vocabulary. Clipboard, navigation, focus
and download are a vocabulary, so they are not declared in `Fuaran.Core`, and nothing D8 moves
there is one either. The kinds a registry holds, the classes a host names and the dimensions a
budget counts in are supplied by whoever owns them.

For this library that means `Fuaran.MVU.Browser` declares the standard client kinds and supplies
their performers, as its own. `Fuaran.Program` keeps the client effect vocabulary of its own
specification. How a hosted program's client effects reach a host's registered kinds is the
bridge's design and is recorded when it is decided.

## D10 — A correction to D9: the client effect vocabulary is not Fuaran.Program's (2026-11-11)

D9's last paragraph says `Fuaran.Program` keeps a client effect vocabulary of its own
specification. That is wrong. `Fuaran.Program`'s packages are generic in the effect type and hold
no client vocabulary. The type is declared once, in the UI language's server-driven package, and
`Fuaran.Program`'s client placement is instantiated with it by the UI language's adapters.

D9's decision is unaffected: `Fuaran.Core` stays generic, and the standard client kinds are not
declared there.

What is not decided is where they are declared next: in this library's browser package, or in a
small library of their own that this one and the UI language both reference. The second is
proposed. It keeps one declaration, and a server that only emits effects would not have to take
browser performers and a runtime in order to name them.

## D11 — The standard client kinds are declared in a library of their own (2026-11-11)

This decides what D10 left open. The client effect vocabulary, with its discriminator and its wire
codec, moves into a small library of its own. That library depends on neither this runtime nor the
UI language.

This library's browser package references it, supplies the performers and registers each kind with
its classes. The UI language references it for what it sends to a client and for its own adapters.
`Fuaran.Program`'s packages reference nothing new: they stay generic in the effect type.

The vocabulary is declared once, as it was. Adding a kind to it permits nothing: a host registers
the performers it chooses to, and its gate still decides.

Where the library is published from, and its name, are not decided.

## D12 — D8 is withdrawn: nothing moves into Fuaran.Core for this library (2026-11-11)

D8 said that what this library shares with `Fuaran.Program` moves into `Fuaran.Core`: a policy over
arguments and destinations, a coverage check, a budget and a journal. D9 listed the first three as
mechanisms. Both were written from the names of those things. Reading `Fuaran.Program`'s code shows
that each is a vocabulary, so D8 is withdrawn and D9's list is corrected here. D9's decision, that
`Fuaran.Core` stays generic, is what withdraws it.

| What D8 moved | What it is in `Fuaran.Program` |
|---|---|
| The policy over arguments | A clause language: bounds on a named integer argument, windowed limits, dwell |
| The policy over destinations | The network's vocabulary: hosts, host suffixes, schemes, local and remote |
| The coverage check | A document of what a program demands of its host, in that domain's terms |
| The budget | Counts of actions and of rendered nodes |

What the two libraries share is what `Fuaran.Core` already has, and it is enough:

- **The gate.** It is a function of a declaration and the arguments, and both are type parameters.
  A policy over arguments or destinations is a function a host installs. This library ships none.
- **The registry.** It can already say whether an id is registered, which is all this library's
  coverage check needs. This library makes that check itself.
- **The journal.** `Fuaran.Core`'s op-stream exists, and this library's optional session log is one.

Fuel is this library's own count of messages. It is not `Fuaran.Program`'s budget and is not shared.

The test, for the next time something looks shareable: a mechanism is generic in its type
parameters and names nothing from a domain. Anything that names things is a vocabulary, and stays
with its owner or gets a small library of its own.

## D13 — The libraries this one sits beside are named (2026-11-11)

D11 left the client kinds library unnamed. It is `Fuaran.ClientEffects`. This library's browser
package references it.

Two more are named the same day, and this library depends on neither:

- `Fuaran.Policy` is the effect policy and its evaluator: classes, clauses over arguments, rules
  over destinations and limits over a window. A host installs it as the gate. This library ships no
  policy and takes no reference to one (D12).
- `Fuaran.Transport` is the HTTP transport seam. The libraries for remote calls and for model calls
  use it. This library does not.

## D14 — What a model can reach is a program, in the strict form (2026-11-11)

A governed surface mounts only where what a model can reach is pure. Purity is what makes a preview
match what runs, which an approval and a replay rely on. It is not what keeps a model inside its
ceiling: a model sends messages and never an `update`, effects are performed by the host after the
gate, and limits on destinations and arguments apply to every principal.

The condition has two forms.

- **Strict.** Every message a restricted principal can author is handled by a component whose
  behaviour is a `Fuaran.Program` program, hosted through the bridge (D7). Such a program is bounded
  and total and reaches outside only through named effects, so it is pure by construction. No
  analyzer is involved.
- **Analysed.** The behaviour is a compiled `update` that passes the purity analyzer. This is
  weaker, because a scan cannot be complete, and a surface mounted this way says so.

F# cannot prove an `update` pure, and that was the weakest assumption in this design. The strict
form removes it in the place it matters.

Two things are not decided: which form the first consumer mounts in, and how the route from the
surface to a program-hosted component is kept out of application code.

## D15 — The first consumer mounts in the strict form (2026-11-11)

This decides the first of the two things D14 left open. The first application to mount a governed
surface does so in the strict form.

One consequence is not decided. An agent loop handles messages a model authors, namely its replies,
and D14's strict form is stated over every such message. Two readings are possible:

- The loop is library code, trusted with the runtime, and the strict form governs application
  behaviour.
- The loop is itself a program, and the strict form has no exception.

The first is proposed for the first release and the second as the destination. Which holds is
recorded when it is decided.

## D16 — An agent loop is the host of a placement, and neither reading in D15 (2026-11-11)

D15 offered two readings of an agent loop: library code trusted as an exception, or itself a
program. Both asked the wrong question. A model does not write the loop. It writes a program to a
schema, and the loop accepts it, checks it and runs it.

So an agent loop is the host of a placement, written once as library code. A model's output is
accepted only as data to a schema: a `Fuaran.Program` program, a tree or an op that carries them, a
read-only query, or a typed question. With a reply, the loop decodes it strictly, verifies it
before it loads, gates it under the model's ceiling, and runs it on the bounded interpreter. No
model output is interpreted by compiled application code.

The loop is not an exception to the strict form of D14, because what a model authors is never
compiled behaviour. It also does the waiting, so a program does not have to.

## D17 — A program carries its author (2026-11-11)

A program a model wrote can be triggered by someone else. The effects a program lowers to are
decided under the stricter of two ceilings: its author's, and that of whoever sent the message that
triggered it.

This is how the rule "a click on a control a model drew is the model's" is enforced, and it
extends that rule to any handler a model wrote or edited. It does not cover data: a value a model
wrote, which a program written by someone else later sends, is not decided under the model's
ceiling by this rule.

## D18 — Labels are keyed by node id and state key where behaviour is a tree (2026-11-11)

This covers the data case D17 left. A label is the set of restricted principals that have
influenced a thing, and an effect is decided under the strictest of them.

Where behaviour is a tree, what reads and writes what can be read off it, so the label does not
have to sit on a whole component:

- **Behaviour is labelled by node id.** A handler's author is the author of the node that carries
  it, taken from the attribution every op already has.
- **Data is labelled by state key.** A write gives the key the join of the triggering message's
  author, the writing node's author, and the labels of the keys that handler reads.
- **An effect is decided under the join** of the message's author, its handler's author, and the
  labels of the keys its arguments read.

It is built conservatively first, from the tree's own read and write sets, beside the store and
outside the proved fold. Following a label precisely through the fold comes later.

A label on a whole component stays the rule for compiled components, where nothing can see which
field flowed where. A value that leaves a tree loses its label.

How many keys a real tree ends up labelling is measured before either form is built.

## D19 — The four questions of D5 are answered (2026-11-11)

D5 set four questions to answer before implementation begins. Each was measured on 2026-11-11 and
the result checked.

1. **JavaScript.** The implicit conversion from an effect to a step compiles and runs correctly
   under Fable 5.0.0, at the cost of one call per converted element. One edge is a compile error on
   both hosts: a helper whose list was inferred as a list of effects. Equality on a boxed union is
   structural, with one divergence: Fable ignores type arguments when it compares values, so two
   values that differ only in a type argument are equal in JavaScript and unequal on .NET. The
   proposed queue is 2.3 to 4.1 times faster than the present one under node. The code and how to
   run it are in `spike/fable/`.
2. **The interface-definition language.** Of 350 methods in the first host's remote API, 57% can be
   declared as the language stands and 72% once it is widened. None is ruled out. The rest turn on
   date and time types the language does not yet name; if a date and time without an offset is
   admitted, the share is 94%.
3. **Purity.** In existing code, 13 of 44 `update` functions in the first host are impure, and 1 of
   4 in the browser application. The commonest cause is reading the clock and minting ids, which
   the stamp replaces. One class was not anticipated: an `update` that calls a function carried in
   its model or its configuration.
4. **The renderer.** Of nine things a governed surface needs from the renderer, one is met today,
   three partly and five not. Between 36 and 54 sites would be re-routed.

What follows for this library:

- Existing code does not need a `Do` prefix. Only follow-ups are written `Then`.
- The drain buffer stands as the queue for single-threaded hosts.
- A host that carries effects erased compares the module id with the value, always.
- The purity analyzer refuses a call to a function carried in the model or in configuration.

None of the four answers blocks an implementation phase. They size it.

## D20 — Principals map onto Core's two actors, and Core gains none (2026-11-11)

A message's author is a principal: a user, the host, an agent or a foreign source. Where a session
log is kept it is a Core op-stream, and each record carries Core's `Actor`, which has two cases: a
person, and an automated emitter with a name, a version and the id it acts under.

The principal stays this library's own type. It is recorded in the envelope, which the chain hashes,
and it maps onto the two cases Core has:

| Principal | Actor |
|---|---|
| a user | `Human` of the user's id |
| an agent | `Agent` of its model, version and id |
| the host | `Agent` of the application's name, its version and the host's id |
| a foreign source | `Agent` of the source's name, an empty version and the source's id |

Core is asked for nothing. Three facts decided it. Core documents its second case as an automated
emitter, and existing code already uses it for emitters that are not models. Nothing in Core
branches on the case: outside the type's own file no package matches on it, and the guarded
surface's policy takes the actor as an id string. And host against foreign is a distinction of
trust, which a foreign person shows is independent of person against automation. Trust belongs to
the registry and to this library, and Core holds no domain's vocabulary (D9).

One condition. The mapping from a principal to an actor id is injective, with a prefix per case, so
a foreign source can never share an id with a user or with the host. A law test holds it.

## D21 — The stamp is an argument to `update` (2026-11-11)

`update` takes the stamp as its first argument: a time, a sequence number and a seed for fresh ids.
The alternative was for a component to ask for a time by effect.

The effect form was measured in the prototype at one extra message for each timestamped item. It has
since become dearer. The measurement used a synchronous answer, which the design removed: an answer
is now always a step of its own, decided separately. The purity measurement points the same way.
Most of the impure sites found in existing code read the clock or mint an id, and with the argument
each becomes a read.

Three conditions.

1. **The stamp is fixed when the message is accepted** and travels in the envelope. A preview, the
   computation repeated when an approval arrives, and a replay all read the same one. A timestamp in
   an approved step is therefore the time of acceptance.
2. **The seed is split when a child is lifted.** The helper that lifts a child's steps derives the
   child's seed from the parent's and the child's key. Without that, a parent and a child that mint
   ids in one step mint the same id.
3. **`Init` takes no stamp.** A host that wants one passes it in the flags.

A component that needs no stamp is built with the constructor that ignores it.

**The argument form has never been compiled.** The prototype in `spike/` implements the effect form.
The first act of the implementation is to port one of the prototype's ports to the argument.

## D22 — The date and time question in D19 is settled outside this library (2026-11-11)

D19's second answer left open whether a date and time without an offset joins the interface-definition
language. It does not. A time in a contract is an instant, which the language already has. The
language gains a time of day, a duration and a set, and an enum the host platform defines is declared
by its case names. Every method counted in D19 can then be declared, once the first host's fields that
hold a date and time become instants. The ruling belongs to the contract family and is recorded there.
It changes nothing in this library.

## D23 — The stamp's argument form compiles, and a chain needs a seed rule too (2026-11-11)

D21 said the argument form had never been compiled. It has now. `spike/stamp-argument.fsx` ports the
notes module and the shell of port C to it: 25 checks, all passing, and `core.fsx` unchanged. The
prototype's runtime does not stamp, so the envelope carries the stamp and a small adapter hosts a
stamped component on that runtime.

**What it confirms.** Each condition of D21 holds in running code.

1. *Fixed at acceptance.* A timestamped item is in the model after one message, where port C's
   form takes two. A preview reads no clock. The same envelope commits after the clock has moved,
   and the item carries the time of acceptance. An envelope stamped afresh at approval no longer
   matches what was approved. A replay under a clock that fails when read reproduces the model, ids
   and times included.
2. *The seed is split for a child.* With the split, a parent and a lifted child that mint in one
   call get different ids. Without it they get the same one. The file shows both.
3. *`Init` takes no stamp.* What it needs comes in the flags.

**What it found that D21 did not say.**

- **A chain needs a seed rule as well.** A message's follow-ups belong to its step and read its
  stamp. Two follow-ups to one child therefore mint the same id, split or no split. The file shows
  it. The rule it uses is that the runtime gives each follow-up a seed derived from its step's and
  from its position in the message's steps. This is the runtime's to do, not the author's. It is a
  fourth condition and is put to the operator as one.
- **`Init`'s follow-ups need a stamp.** They are messages, and `update` will read one. The host fixes
  a stamp at boot, and `Init` itself still reads none.
- **A reply is stamped when it is accepted.** Its time is later than its cause's, which a component
  that compares the two will see.
- **The word `component` is reserved by F#.** A value with that name draws warning FS0046, which
  fails a build that treats warnings as errors. The type and module named `Component` are not affected. The
  library's samples and documents should not name a value `component`.

**What it does not show.** The seed derivation is a stand-in, a 64-bit mix: which function the
library uses, and how wide an id is, are not decided. Nothing here ran as JavaScript. The stamping
is done at dispatch by an adapter, not by a runtime that owns acceptance. The erased composition, a
host with a dynamic set of modules, was not ported.

**Amended 2026-12-13 (`fuaran-core#883`, D37).** The erased composition is now library code in
`src/Fuaran.MVU/Composition.fs`. `Samples.fs` builds Port C's erased route on it with its own type
tests and map deleted, and `PortLaws.fs` `port-c 14` to `19` now exercise the library.

## D24 — A follow-up has a seed of its own (2026-11-12)

D23 put a fourth condition to the operator, and it is ruled. It joins the three of D21.

4. **The runtime gives each follow-up a seed of its own.** A message's follow-ups belong to its step
   and read its time and its sequence number. Each reads a seed the runtime derives from two things:
   the seed of the message that emitted it, and the follow-up's position in that message's steps.

An author does nothing for this. The runtime owns the chain, so the rule lives there, as the child's
split lives in the lifting helper.

The alternative was one counter threaded through the whole chain. It was not taken. An id would
then depend on how many ids the earlier messages of the chain happened to mint, so a handler that
started minting one more id would change the ids every later handler in the chain produces.

`spike/stamp-argument.fsx` already runs under this rule and shows the collision without it.

## D25 — The kernel's first parts: two queues and a keyed diff (2026-11-16)

Phase 646 cut `Fuaran.MVU.Kernel` with three parts, each held to an F\* model by a differential test on
.NET and under Fable. Six decisions were taken in cutting them; each records the alternative that lost.

### D25.1 — The three parts' public surface

The two queues are classes with mutable state: `DrainBuffer<'item>` (`Push`, `Pop`, `Take`, `Count`,
`IsEmpty`, `Capacity`) and `FixedRing<'item>` (`Push: bool`, `Pop`, `Count`, `IsEmpty`, `IsFull`,
`Capacity`). The diff is a module of pure functions over F#'s `Map`: `ResourceDiff.plan`,
`ResourceDiff.apply`, `ResourceDiff.isEmpty`, the `Plan` record and `sameInstance`. The surface is in
`STABILITY.md`.

Two alternatives lost. **One queue interface over both queues** was rejected: the two differ in exactly
the thing a caller must handle, the refusal, and an interface would hide it; a host chooses its queue once
(D25.2) and never swaps it at runtime. **Persistent (immutable) queues** were rejected on the prototype's
measurement (D19): the present ring's per-operation allocation is what made it slow under Fable, and the
drain buffer's whole advantage is that a push and a pop allocate nothing.

### D25.2 — Which host uses which queue

The drain buffer is the queue for single-threaded hosts (the browser) and for .NET under the runtime's
lock. The fixed-capacity ring is the queue for a server connection and for a device with a single
producer: hosts that must refuse rather than grow.

The alternative, **one growing queue everywhere with a cap**, lost: a bounded host refuses at acceptance,
where the producer can be told, and a growing queue's refusal would come at memory exhaustion, where
nobody can.

### D25.3 — A refused push changes nothing

`FixedRing.Push` on a full ring answers `false` and leaves the ring exactly as it was: the same slots, the
same heads, the same state (`refused_push_unchanged`). There is no partial write and no side effect.
Telling the producer is the caller's, the step machine's.

Two alternatives lost. **Overwriting the oldest item** (a latest-wins ring) was rejected: it drops an
accepted envelope silently, and every guarantee the runtime makes is about accepted envelopes. **An
exception on a full ring** was rejected: on a bounded host a refusal is an expected outcome, not an error,
and an exception would make the ordinary path the exceptional one.

### D25.4 — The key order the diff walks

The diff walks the running and wanted maps in the host's key order — F#'s `compare` on the key type, the
order `Map` enumerates in — and the plan is applied as every stop, then every start, each in increasing
key order. A restart's stop therefore precedes its start, and the order of effects is the same on every
host (`sequence_shape`).

The alternative, **one merge pass performing stops and starts as it meets each key**, lost: a start met
between two stops could observe a resource not yet stopped, and two hosts whose maps enumerated
differently would perform in different orders.

### D25.5 — What "held" means

A key whose start threw is held under the description that threw. While the model wants that key under
that same description it is not started again (`held_unchanged_not_started`); it is reported once,
through the host's `Lost`. The hold is dropped when the key is no longer wanted, or is wanted under another
description, and the key is then tried again (`apply` and the differential test both show it).

Two alternatives lost. **A hold that persists across the key's absence until its description changes**
was rejected: it keeps state for keys the model no longer lists, which is unbounded, and a key that leaves
and returns is itself a change in what the model asks for. **Retrying a held start with a backoff** was
rejected: a transient failure is the performer's to retry, reporting its state as messages, and the
kernel has no clock.

### D25.6 — The models are pure, tied by the differential; the shipped code is hand-written

The three models are pure list models (`Drain.fst`, `FixedRing.fst`, `KeyedDiff.fst`), extracted through
the prover's F# backend and run beside the hand-written kernel by the differential test on both hosts. The
ring's model is a list model with its refusal stated exactly; it is not itself an array ring in Pulse.

The alternative, **a Pulse array ring extracted and shipped as the implementation**, lost for this cut:
the kernel ships one hand-written F# source to both hosts, and an extracted implementation would be a
second source with a second support library under Fable; the differential already ties the shipped ring
to the model's semantics over every sequence drawn. What the Pulse route would add is the proof that the
array code itself refines the model, closing the gap the differential only samples. That gap is named in
`proofs.json` (`extractor-and-compiler-trusted` and the `tested` rows), and taking the Pulse route is a
decision for a later phase, not a residue of this one.

**Amended 2027-01-01 (Phase 717): the ring is now the Pulse route's extraction.** The drain buffer and the
diff are unchanged: pure models, tied by the differential, hand-written code. For the ring the alternative
above was tried as a spike with its question and its price fixed before the proof was written, and the
answer was yes.

*The question.* Can an array ring written in Pulse, proved to refine `FixedRing.fst`, be the ring the kernel
ships to both hosts? Yes required all of: (1) it verifies under the pinned prover with the leg's own flags,
nothing raised, in at most eight prover iterations; (2) its extraction compiles as F# here and the leg holds
it; (3) that F# compiles under the repository's Fable; (4) the kernel's ring laws and the ring differential
pass against it on .NET and under Node; (5) per push and per pop it costs at most 2.0 times the hand-written
ring's time on each host, and allocates no more than it.

*The model.* `proofs/ArrayRing.fst`: a Pulse vector, two boxed heads, a boxed flag. One abstraction, `is_ring`,
says which model ring a heap ring stands for, and each operation's signature says its diagram commutes with
the model's: `create`, `push`, `pop`, and the observers `count`, `is_empty`, `is_full`, `capacity`. `push` and
`pop` also state outright what happens to the unread contents, so nothing is lost or invented and order is
kept without reading the model. `ring_wf` gives a caller the model's well-formedness, so
`ring_is_bounded_queue` applies over any sequence.

*What happened, condition by condition.*

1. Verified. Two prover iterations of the eight, both green at the first attempt; the second followed a
   redesign, not a failed proof. The leg reports 11 to 12 seconds, every query 3/3 under `--quake 3`. A mutant
   whose refused push writes its item fails to prove `stands_for`, so the statement can fail.
2. The first design did not pass. It used machine sizes for the heads and allocated its own array, and the leg
   refused the extraction at its independence guard: `ArrayRing.fs:21: names 'Array', which is not Prims, an
   FStar module or a module of the oracle's own`. The second design has `create` adopt an array its caller
   makes, and names no library. The extraction is an array, two reference cells and `uint32` arithmetic; the
   oracle project builds as generated and the guard holds.
3. Fable 5.0.0 transpiles it, with an internal signature file over it, and a `uint32` is a plain number there.
4. The ring laws and the ring differential pass on .NET and under Node against a `FixedRing` that is a shell
   over the extraction. A third differential was added: the shipped ring beside the hand-written one.
5. Measured on one machine that was busy with other work, so the ratios are the evidence and the times are not.
   A ring of capacity 1,024, filled and emptied 5,000 times, push and pop phases timed apart, the rings
   interleaved and their order alternated, each run checked by the sum of what it popped.

   | Host | Push, shell over hand-written | Pop, shell over hand-written | Allocation |
   |---|---|---|---|
   | .NET 10, Release (two runs of 11) | 1.03, 1.03 (2.6 to 2.8 ns against 2.5 to 2.7) | 0.75, 0.70 (3.7 to 4.2 ns against 5.3 to 5.6) | Equal: nothing per push, 24 bytes per pop (the `Some`) |
   | Node 24 through Fable (five runs of 31) | 1.65, 1.71, 1.49, 1.72, 1.73: median 1.71 | 1.51, 1.72, 1.45, 2.27, 1.59: median 1.59 | Equal: both at the meter's floor, under 0.3 bytes an operation |

   One Node pop run of the five was above the factor. The rule for the noise was fixed before those runs: the
   median of five. The Node allocation meter is the heap-used delta over a window the collector's trace shows
   no collection in; a loop that allocates nothing read 0.05 to 1.05 bytes a step on it and one that allocates
   read 352.

   The first design failed this condition too, and by a wide margin: a machine size extracts to a 64-bit
   integer, which Fable represents as a BigInt. Under Node it measured 7.65 times the hand-written push and
   5.81 times the pop, and 56 and 78 bytes an operation where the hand-written ring allocates none. On .NET it
   was already within the factor. Hence the 32-bit heads.

*What the kernel now holds.* `ArrayRing.fs`, a byte copy of `proofs/oracle/ArrayRing.fs`, which the
`Proofs.Ladder` family holds to it: the package ships each source under `fable/` by its own name, so the kernel
cannot link the oracle's file. `ArrayRing.fsi` keeps the generated names internal, so the kernel's surface is
what it was. `FStarCustard.fs` is an empty internal module: the extraction opens its support library by name
and uses nothing from it, so the "second support library under Fable" this decision feared is a name.
`Ring.fs` is the shell: the capacity floor and ceiling (D34.3), the backing array, and the conversions between
`int` and the heads.

*What is trusted, and was not before.* Nothing new is trusted about the ring's operations; less is. What
remains outside the proof: the shell, which is not proved (it must hand `create` an array of exactly as many
elements as slots, each the blank, and does so with `Array.create`); the prover's F# backend writing a vector as
an array, a box as a reference cell and a 32-bit machine integer as `uint32`; and each host running that F# as
written. No head can overflow, by proof, so nothing rests on how a host wraps an integer. The differentials
are the evidence for all three, and the hand-written ring is kept in the test tree as their other side and as
nothing else.

*What it costs.* Under Node each operation takes about one and a half to one and three quarter times what the
hand-written ring took: two to four nanoseconds. That was the price named beforehand and it is paid. On .NET
the ring is as fast or faster. A second source is a real cost as well: the model is now the place a change
to the ring is made, through the prover, and the kernel's copy follows the extraction.

*What would reopen it.* A host where the cost is outside the factor; a backend release that changes what a
vector or a 32-bit integer extracts to (the leg's byte-hold on the oracle shows it at once); or a need the
shell cannot meet without logic of its own, which would put unproved code back between the caller and the
proof.

### D25.7 — The proof kit is adopted by pin, not by copy

The phase's shard said "adopt the proof kit by copy". The kit's own rule since its 0.40.0 is that an
adopter copies nothing: the kit arrives as one release asset pinned by sha256 (`proofs/proofs-kit.json`),
its templates are copied once and are the adopter's from then on, and `copies.json` declares no copy of
any kit file. The kit's rule wins, because a copy is what drifts; the shard's phrase predates it.

## D26 — The runtime: the component, the step decided whole, and the step machine's model (2026-11-16)

Phase 647 cut `Fuaran.MVU` and `Fuaran.MVU.Testing` on the kernel, and the step machine's model beside the
kernel's three. Eleven decisions were taken; each records the alternative that lost. Where a premise of the
phase did not hold, the record (D26.12) says what was true instead.

### D26.1 — The public surface of `Fuaran.MVU`

Namespace `Fuaran.MVU`. The step type `Step<'msg, 'effect>` (`Do`, `Then`, the implicit conversion from an
effect, `Step.map`, `mapAll`, `bind`, `effects`, `followUps`) and the two placeholders `NoEffect`,
`NoResource`. The stamp (`Stamp`, `Stamp.freshId`, `forChild`, `forFollowUp`, `forTest`; the `Seed` module).
Envelopes: `Principal` (`User`, `Host`, `Agent`, `Foreign`; `Principal.actorId`), `ResourceKey` (a path;
`constant`, `named`, `prefix`, `segments`), `Source` (`External`, `Answer`, `FromResource`, `FromRuntime`,
`Boot`), `Envelope<'msg>`. The component: `Component<'flags, 'model, 'msg, 'effect, 'resource, 'view>`,
`Component.plain`, `Component.lift`, `Component.liftWith`, `Component.prefixResources`, `Lifted`, and the
legacy effect `LegacyEffect<'msg>` over `LegacySite`. Kinds and the interpreter: `EffectKind`, `Shape`,
`DeterminismSource`, `Trust`, `Invocation`, `Destination`, `Performance<'msg>` (`Reply`, `Signal`),
`Handled<'msg>`, `Started<'msg>`, `Refusal<'effect>`, `NotAccepted`, `Interpreter<'msg, 'effect, 'resource>`
(`Interpreter.create`, `tryKind`; `Handled.mapMsg`, `Started.mapMsg`). The decision seam: `Decision`,
`Proposal<'effect, 'resource>`, `Decide<'effect, 'resource>`, `Decide.allowAll`. The chain: `Chain<'model,
'effect>`, `ChainOutcome`, `Chain.compute`, `Chain.continueFrom`. The runtime: `Fuel` (`Fuel.defaults`),
`Queue<'item>` (`Queue.growing`, `bounded`), `StepOf`, `StepOutcome`, `StepRecord`, `Report`, `Host<…>`
(`Host.create`), `Token`, `Instance`, `ParkedStep`, `Preview`, `Runtime<…>` (`Start`, `Dispatch`, `Preview`,
`Approve`, `Reject`, `Terminate`, and the observables `Model`, `Renders`, `Yields`, `RefusedAtAcceptance`,
`Refusals`, `IsTerminated`, `Running`, `InstanceOf`, `Held`, `Parked`, `Log`, `Sequence`), and `Replay.run`.
The surface is in `STABILITY.md`.

The alternative, **a smaller surface with the runtime's cells private and no observables**, lost: the
differential must read the model installed, the effects handed over, the refusals, the parked steps, the
running keys and the render count after every operation, and an application's tests want the same things
through the harness. Every observable is a read; nothing on the surface mutates the machine but the five
verbs.

### D26.2 — The host premise each kind of host discharges

The runtime ships the re-entrancy latch: a dispatch made while a step runs is queued and processed in the
same drain. It ships no lock. What each host adds:

| Host | What it must do |
|---|---|
| Browser | Nothing beyond the latch, which the runtime owns |
| .NET | One lock around every call into the runtime (`Dispatch`, `Approve`, `Reject`, `Terminate`, and the emitters and reply callbacks the runtime hands out), and the latch as well because the lock is re-entrant. A performer must not block on work that needs the lock |
| A server connection | The lock, and `Queue.bounded`: a push onto a full queue is refused and the producer is told (`NotAccepted.QueueFull`) |
| A device | Mask interrupts around the push, or a single producer into `Queue.bounded` |

The alternative, **a lock inside the runtime**, lost: the browser host would pay for a lock it cannot
need, the kernel's own rule is that it ships no lock (D25), and a .NET host already owns the boundary at
which its threads meet. The premise is on the ladder as `host-serialises-the-queues`, which the step
machine's model inherits: every theorem is about sequences of operations and says nothing about two at once.

Amended 2026-11-20 (Phase 716, operator ruling): the .NET lock wrapper is designed with the remote host (stage V6 of
the runtime plan), the first host that runs the runtime on .NET threads; a browser host needs the latch alone.

### D26.3 — The fuel bounds, and what is reported when one is hit

`Fuel.defaults` is 256 messages per chain and 1,024 steps per drain; a host sets its own in `Host.Fuel`.
A chain over its bound is refused whole: nothing is installed or performed, the interpreter's `Refused`
receives `ChainTooLong limit` and may give the component a message authored by the host, the host's
`Report` receives `StepRefused`, and the step is recorded as refused with the reason. A drain over its bound
yields: it renders once, reports `Yielded steps`, and schedules its own continuation through `Host.Schedule`
after the latch is released; nothing is dropped and order is kept (`machine-yield-drops-nothing`).

Two alternatives lost. **No chain bound** was rejected: a follow-up loop would freeze the host, and a
page that cannot be frozen is the point of the rule. **An exception on either bound** was rejected: on the
drain a yield is the ordinary way a long backlog is processed, not an error; on the chain the author's bug is
reported to the component through the same `Refused` path every other refusal takes.

### D26.4 — The seed function and an id's width

The prototype left both as stand-ins. A seed is a 64-bit word and every derivation is one SplitMix64 mixing
step over a combination distinct per purpose: the message's seed from the root seed and its sequence number,
a child's from its parent's and a hash of the child's key (FNV-1a over the key's characters), a follow-up's
from the emitting message's and the follow-up's position, and the `n`-th fresh id from the seed and `n`. An
id is 64 bits, rendered as sixteen lowercase hexadecimal characters. The mixer is a bijection whose output
bits each depend on every input bit, and 64-bit arithmetic wraps the same way on both hosts (a JavaScript
BigInt under Fable; the stamp laws run under Node).

Two alternatives lost. **A 128-bit id (a UUID)** was rejected: nothing here needs collision resistance
across machines — an id is unique within a session's seed, which the derivation guarantees — and 128-bit
arithmetic has no native form under Fable. **One counter threaded through the chain** was rejected in D24,
and the file that showed the collision (`spike/stamp-argument.fsx`) is now `stamp 24` and `stamp 25` in the
suite.

### D26.5 — The shape of the decision seam, and its allow-all default

The host supplies `Decide: Proposal -> Decision`. A proposal is the step as the decision sees it: who wrote
the message, its sequence number, every effect of the chain with its invocation in emission order, every
start with its invocation, and every stop. The decision is `Allow`, `NeedsApproval` or `Deny reason`, and it
decides the step as a unit (rule 7). This phase ships `Decide.allowAll`; the gate over a registry of kinds,
classes and grants is Phase 648's, and it is one more `Decide`.

The alternative, **the gate built into the runtime with a registry parameter**, lost: the runtime would
then depend on the registry's vocabulary, and the step machine's model would have to carry it; as a function
of the proposal the decision is one parameter of the model (`decision-is-a-function`) and one member of the
host.

Amended 2026-12-30 (Phase 958, operator ruling): `Decide.allowAll` is no longer a default. A host names it (D50).

### D26.6 — A reply is one answer through a callback, not an `Async`

`Performance<'msg>` is `Reply of (('msg -> unit) -> unit)` or `Signal of (unit -> unit)`. A performer that
answers calls the callback once; the runtime accepts the answer as a new envelope through a one-shot token,
authored from the kind's `Answers`, and revokes the token, so a second call is refused at acceptance.

The alternative, the design's **`Reply of Async<'msg>`**, lost: an `Async` needs a scheduler to start it and
decides on which thread the answer lands, which on .NET is inside the host's lock premise; a callback lands
where the performer calls it, the scripted interpreter holds an unanswered one as a value, and a performer
written with `Async` wraps in one line (`Async.StartWithContinuations`).

### D26.7 — `Fuaran.MVU.Testing` takes no test framework

The harness and the laws answer failures as sentences (`string list`), which Expecto, xUnit, a Node runner or
a `main` report in their own way. The stamp a direct `Update` call reads is the test's (`Stamp.forTest at`);
the stamps the runtime fixes come from the harness's clock (1001, 1002, …) and seed, which the options set.
The scripted interpreter registers one kind, `test`, describes every effect and resource under it, and
answers each effect from a table: at once, when the test calls `Answer`, or not at all.

The alternative, **a dependency on Expecto for `test`-shaped helpers**, lost: an application's tests
choose their framework, and the two hosts run the same laws from one list.

### D26.8 — The boot drain paints first and renders again only if a step moved the model

Rule 15 paints the `Init` model before anything runs, so hydration sees it. The boot drain then runs the
boot step (`Init`'s steps under the boot stamp, authored by the host) and whatever it accepts, and renders at
its end only if the model is no longer the instance that was painted. Every later drain renders exactly once
at its end (rule 13; `machine-one-render-per-drain`). A component with no `Init` steps therefore renders
once at boot, as the prototype's first check expects.

The alternative, **the boot drain always rendering a second time**, lost: it paints the same model twice
for every application whose `Init` emits nothing, which is most of them.

### D26.9 — An effect of an unregistered kind refuses the step

The runtime authors a reply from its kind's `Answers` (rule 2), so an effect whose kind the interpreter has
not registered has no author for its reply. The step is refused (`Refusal.Unregistered kind`) before the
decision. This is the runtime's own invariant; the gate's refusal of an unregistered kind (Phase 648) is a
class decision on top of it.

The alternative, **authoring such a reply as the host's**, lost: it would silently grant first-party
authority to a kind nobody registered.

### D26.10 — What the step machine's model represents, and in two modules

The model is two F\* modules: `StepChain` (the chain with fuel) and `StepMachine` over it. The queue is a
list of envelopes, oldest first — `Drain.fst` and `FixedRing.fst` prove each kernel queue is its unread list
over any sequence of operations, so the machine stands on that list and a bounded host refuses at
`capacity`. Resources are keys with descriptions and instances with tokens; the plan is the diff's three
filters over lists (stop what is not wanted under the same description, start what is wanted and not
running), without the held set, which `KeyedDiff.fst` covers. The stamp and the seeds are inputs to `update`
the theorems do not read. Three invariants carry every theorem: accepted = updated ++ queue; every token
below the next to issue; a terminated machine holds nothing. The differential drives the extraction beside
`Runtime` over generated scripts and compares nine observables after every operation.

Two alternatives lost. **One module** was rejected because the chain's theorems (bounded, monotone, whole)
stand on their own and the machine's proofs read better over an abstract `chain`. **Opening `KeyedDiff`
for the plan** was rejected: the machine's theorems are about tokens and traces, not about which keys the
plan names, and the diff's own theorems already hold its plan to its specification; re-stating the plan
over lists kept each module's discharge under six seconds.

### D26.11 — The legacy effect is a class over a non-generic identity

`LegacyEffect<'msg>` is a sealed class inheriting `LegacySite`, whose equality is a type test on the
non-generic base and a comparison of the site labels. The prototype's record with a custom `Equals` needed a
type test naming the generic type, which Fable refuses (it ignores type arguments in a type test and names
the omission as an error under warnings-as-errors); an interface type test on a record it refuses as well.

The alternative, **a non-generic effect carrying `obj -> unit`**, lost: it loses the typed callback the
wrapped code dispatches through.

### D26.12 — Premises that did not hold, and what was built instead

- The shard said `proofs/` and `tests/Fuaran.MVU.Tests/` were new; Phase 646 had landed both, and this
  phase extended them (the opener said as much).
- The design's chain model was to be a module named `Chain`; the proof kit already carries a read-only
  model of that name, which an adopter may open and never shadow, so the module is `StepChain`.
- The prototype's `Stream` performance and synchronous `Now` answer are gone (the design removed them); the
  ported checks that measured them now assert what stands in their place (a reply's token is one-shot; a
  resource stops when delisted; an answer at once is still its own step in the same drain).
- The prototype let an exception in `update` escape to the dispatcher; rule 11 refuses the step, and the
  erased mis-addressed message is now that refusal (`port-c 19`).

## D27 — The gate: a principal's registry, a step decided through Core, and a grant (2026-11-16)

Phase 648 brought Core into the runtime: `Fuaran.MVU` takes its first `Fuaran.Core.*` references, and the decision
seam of D26.5 gains its one more `Decide` — the gate over Core's capability registry — while the runtime keeps no
gate of its own. Twelve decisions were taken; each records the alternative that lost. Where a premise of the phase
did not hold, the record (D27.12) says what was true instead.

### D27.1 — The principal type, and where it is stamped

`Principal` stays this runtime's type (D26.1; the design's P40): `User`, `Host`, `Agent of model * version * id`,
`Foreign of source`. It is stamped on the envelope at acceptance and nowhere else: a dispatch from outside carries
the author the host names; an answer carries the author of its kind's `Answers`, which gains a case — `Trust.FromModel
of model * version * id`, so a reply to a model call is the agent's (`Agent(model, version, id)`), beside
`FirstParty` (the host's) and `Untrusted of who` (foreign); a resource event likewise; a message the runtime authors
and the boot are the host's. A follow-up keeps its author (the chain is one step). So when a user asks and the model
answers, the answer's step is decided under the agent's registry: authority follows authorship, not the cause.

The alternative, **Core's `Actor` as the author type**, lost: Core gains no case (P40), and host against foreign
is a distinction of trust that is this runtime's and the registry's, not Core's. The mapping onto `Actor` is D27.6.

### D27.2 — How a host builds a restricted principal's registry

A host registers its kinds ONCE, in `Gate.create`, and each becomes a Core `Capability`: the kind's id; a signature
of one optional hole for the canonical arguments (`args`, any string) and one required hole for the destination
(`destination`, any string: `local`, or `remote:` and the origin); the kind's determinism carried on Core's axis; the
widest host effect, because a kind states its authority in its classes and nothing here reads Core's host axis; no
result; a placement Core carries and never reads. A kind's classes are fixed at that registration: the class gates
read them from the gate's own kinds by id, and an invocation has no field to state a class.

A principal's registry is the HOST's, tightened by the principal's `Restriction`s in order: `Only kinds` is Core's
`restrict`; `ApprovalFor classes`, `Refusing classes` and `Gated g` are Core's `withGate`. Nothing else builds a
registry, so a restricted registry refuses everything the host's refuses — Core proves a gate added never lowers a
decision (`with_gate_tightens_in_context`) — and no configuration can give an agent more than the user it acts for.
The host's own gates (`Gate.create`'s second argument: an egress allow-list, say) sit on the host's registry and so
on every principal's.

The alternative, **a registry per principal the host builds by hand** (as Core's own guidance suggested before
Phase 638), lost: nothing would hold it to the host's, and the theorem `restricted_never_looser` would be a property
of one host's configuration rather than of the construction.

### D27.3 — The decision context, and the decision through Core

The context the runtime passes to Core's gates is `DecisionContext { Actor; Grant; At; Generation }`: the envelope's
author, the grant presented if any, the host's clock as data, and the gate's registry generation. Every member is a
value, so a gate reading it is total and side-effect free, as Core requires; the proposal carries `At` so the clock
is read by the runtime, never by a gate.

The decision is Core's, over a `StateAwareGuardedWitness` whose operation is the proposal itself: the runtime has
already computed the chain and drawn the plan, so the witness's dry run passes and applies nothing (the step machine
commits), and its effects-of are the step's invocations — each effect's and each start's kind with its bindings. The
surface's `Decide` is the domain's policy over the whole step (`Gate.Policy`, for the principal acting). Without a
grant the step's decision is `Proposals.decideGuardedIn` through the AUTHOR's registry — the policy joined with the
registry's decision for every invocation: an unregistered kind is a denial, a class gate answers as registered. With
a grant it is `Proposals.approveGuardedIn` over a one-step queue built from the parked step: Core refuses an approver
who is the author (`SelfApproval`), reads the policy for the approver, and presents the grant for exactly each
invocation the step makes, so the registry's needs-approval is lifted for those and nothing else and a denial is
lifted by none. The grant verdict (D27.4) is joined once per step. `Gate.decideUnder` joins the author's decision
with each further principal's (D27.10).

Two alternatives lost. **`Proposals.submitGuardedIn` as the decision** was rejected: its park and apply halves are
the step machine's — proved in `StepMachine.fst` — and Core's proposal queue would be a second record of the parked
steps the runtime already holds; `decideGuardedIn` is the decision `submitGuardedIn` decides by, and nothing else of
it is lost (the dry run passes by construction). **A grant check of the runtime's own** was rejected: Core's
approval already refuses the author, reads the approver's ceiling and lifts per invocation; duplicating any of it
would be a second gate.

Amended 2026-12-07 (Phase 778): Core's approval reads the approver's POLICY, through the registry it is handed, and
this gate handed it the author's; the approver's own registry was not read. `Gate.decideUnder` now reads it as one
more ceiling (D34.1).

### D27.4 — The grant's fields and the digest; `Approve` takes a grant

`Grant { Parked; Request; Approver; ExpiresAt; Generation }`. `Request` is `Proposal.request`: the canonical,
INJECTIVE rendering of the step's effect invocations (kind, whether it has arguments and their text, destination),
its starts (key and invocation) and its stops, through Core's field encoding `Hash.canonicalFields` — the encoding
Core proves injective and binds its own grant to (Core's D249). No hash is taken: two steps have one request exactly
when they ask the same kinds the same arguments at the same destinations and plan the same starts and stops. The
author, the sequence and the effect values are not part of it: the identity is what the gate decides on and what the
approver is shown. `Gate.grant gate parked approver expiresAt` mints one for a parked step under the gate's
generation; `Grant.mint` is the general form.

`Runtime.Approve` now takes the grant. The parked step the grant names is resolved at once, whatever follows (single
use); the chain is computed again on the current model with the envelope's own stamp (P41); the request it now makes
must equal the grant's, else the step is refused `Stale`; then the step is decided with the grant presented, through
the host's `Decide`, and commits only on `Allow`. The expiry and the generation are read by `Gate.grantVerdict` as
data from the context, joined into the step's decision once per step — so a step with no invocation is held to them
too — and neither is lifted by the grant itself: a grant lifts a needs-approval and nothing else. Termination resolves
every parked step as cancelled, as before (`StepMachine.terminate_spec`).

Three alternatives lost. **Core's cryptographic digest** (`Hash.sha256Hex` over the pre-image) was rejected: the
pre-image is already injective, short enough to carry, and a hash adds a premise nothing here needs; **the 32-bit
cache hash** was refused outright (Core's D249, the design's §24.5). **Keeping `Approve: int -> bool`** beside the
grant form was rejected: an approval without a grant is the bypass the gate exists to close — Phase 647's `Approve`
committed on equality without a decision. The change is within the unreleased 0.1.0 draft, which nothing pins.

### D27.5 — What raises the registry's generation

`Gate.create` is generation one; `Gate.rebuild previous …` — a kind added or removed, a host gate, a restriction or
the policy changed, a hot reload — is the previous generation plus one. A grant minted under another generation is
refused (`grantVerdict`), so every outstanding grant is invalidated by a rebuild, as the design's §9.5 asks.

The alternative, **a generation inside Core's registry**, lost: Core's registry is a value with no generation, and
the gate value is the unit the host replaces.

### D27.6 — The mapping from a principal to an actor id, and to Core's `Actor`

`Principal.actorId` (D26.1) prefixes per case: `user:<id>`, `host`, `agent:<model>/<version>/<id>`,
`foreign:<source>`. `Principal.toActor name version` maps onto Core's `Actor` with no new case (P40): a user is
`Human "user:<id>"`; the host is `Agent(name, version, "host")` under the application's name and version; an agent is
`Agent(model, version, "agent:<id>")`; a foreign source is `Agent(source, "", "foreign:<source>")`. Both mappings are
injective — the id's prefix tells the cases apart — and tested so (`GateLaws`), so a foreign source can never share an
actor with a user, the host or an agent.

### D27.7 — The mount check

`Gate.mount gate interpreter` hands the decision function over only when every kind the interpreter registers is in
the gate's host registry (`CapabilityRegistry.tryFind`), and otherwise refuses, naming the kinds the host does not
cover (`Gate.uncovered`). The check is the runtime's, against Core's registry, as the design's §10.3 item 7 asks; a
host that bypasses it by taking `Gate.decide` directly still gets D26.9's refusal of an unregistered kind at the
first step that asks for one.

### D27.8 — The two Core pins, one property, and the restore path

`Fuaran.Core.Function` (the registry, the gate, `PolicyDecision`, `Grant`) and `Fuaran.Core.AiSurface` (the guarded
decision and approval), both at the one property `FuaranCoreVersion` (0.43.0) in `Directory.Packages.props`; the
restore path is declared `public` in `Directory.Build.props`, which is what it is: this repository has no
`nuget.config` and restores from nuget.org alone. The kernel references neither; `Fuaran.MVU.Testing` references
neither. Both packages compile under Fable 5 from the sources they ship under `fable/`, and the gate's laws and
differential run under Node.

### D27.9 — What the seam's types gained

`Proposal` gained `At` (the clock as data) and `Grant` (the grant presented, `None` for a step as it is first
decided; only `Runtime.Approve` sets it, no message can). `Trust` gained `FromModel`. `Decide`'s shape is unchanged
and `Decide.allowAll` stays: a host without a registry is legitimate (D26.5), and such a host's `Approve` commits on
the request check alone.

Amended 2026-11-20 (Phase 716, operator ruling): Core removes `Placement` (fuaran-core#711), so the gate stops
declaring one when this repository raises its Core pin.

Amended 2026-12-30 (Phase 958, operator ruling): a host without a registry is still legitimate, and it now says so by
naming `Decide.allowAll`, which stays (D50).

### D27.10 — The decision under several ceilings

`Gate.decideUnder gate ceilings` decides a step through the author's registry joined with each further principal's:
the stricter of them all. It is how an effect a hosted program lowers to is decided under the program's author as
well as the triggering message's (the design's P38, claim 7). This runtime hosts no program yet; the bridge that will
calls it, and `Authority.two_ceilings_never_looser` is its theorem. The alternative, **a second author on the
proposal**, lost: it would fix one shape for every host before any host needs it.

### D27.11 — The gate's model

`Authority.fst`, the sixth extracted module. Core's `PolicyDecision.join` is a PARAMETER of every function, and every
theorem requires `is_join join`: the join is the argument of the larger rank, the left on a tie — Core's own
definition, of which `join_is_max`, `policy_join_monotone_in_context` and `with_gate_tightens_in_context` are Core's
theorems (`Fuaran-Core/proofs/Capability.fst`, v0.43.0). They are hypotheses here, never re-proved: a copied theorem
is a fork, and Core's `Capability.fst` is not in the kit asset to open. The differential hands the extraction Core's
join itself, so the premise is discharged by the join it was stated about. The seven theorems are rank inequalities
over two folds (the gates of a registry, the invocations of a step) and the grant's rules; the model does not carry
the approver (Core's refusal, tested), the guidance text, the destination as a field (it rides in the arguments), or
the runtime's lookup of the parked step (`gparked` is compared).

### D27.12 — Premises that did not hold, and what was built instead

- The shard's key files named `src/Fuaran.MVU/`, `tests/Fuaran.MVU.Tests/` and `proofs/` as new; Phases 646 and
  647 had landed all three, and this phase extended them without restructuring the hosts, the differentials or the
  ladder family.
- Phase 647's `Trust` could make a reply the host's or foreign, never an agent's; "a reply to a model call is the
  agent's" needed the case `FromModel` (D27.1).
- The brief named `submitGuarded` as the decision; the decision it decides by, `decideGuardedIn`, is used, and the
  park and apply halves stay the step machine's (D27.3).
- A grant gate run per invocation, as Core's gates run, would leave a parked step with no invocation ungoverned by
  the grant's expiry and generation; the grant verdict is joined once per step instead (D27.4).
- Phase 647's `Approve` committed on equality of the recomputed effects and plan without a decision; with a gate
  that is the bypass the design's §9.5 closes, so the verb takes a grant and decides again (D27.4).
- Core's approval reads the domain policy for the APPROVER and treats its needs-approval as met; the model's policy
  verdict is therefore lifted by a grant for exactly the request, as the registry's is (`Authority.lifted`); the
  model's first draft left the policy unlifted and would have read stricter than Core at every approved step whose
  policy asked for one.

## D28 — The session log: an optional package over Core's op-stream (2026-11-16)

Phase 649 cut `Fuaran.MVU.Session`, the last package of the first stage. The runtime records nothing unless a host
attaches a sink: deciding, previewing and approving need no log. Replay, restore and attestation do, and a host that
wants none of them takes no code for them. Eleven decisions were taken; each records the alternative that lost.
Where a premise of the phase did not hold, the record (D28.11) says what was true instead. Phase 716 added a twelfth,
the bound on the runtime's in-memory log (D28.12).

### D28.1 — The record's shape and its canonical form

The log is a Core op-stream whose op is an `Entry`: either a decided step (`Entry.Step`) or the bare fact that the
step at a sequence was not recorded, and why (`Entry.Lost of sequence * LostReason`, which carries no field at all).
A step entry holds the stamp (time, sequence, seed), the author (the `Principal` itself), the source (`Fuaran.MVU`'s
`Source` with its strings recorded under disclosure), the cause, the message's fields under disclosure, which boot it
was (a boot only: `Init`'s, or a restore's with what the restore settled, D28.5), the outcome and the grant it was
decided with. The record's actor is the author mapped by `Principal.toActor` (D27.6), which Core folds into the
record's hash, so attribution is as tamper-evident as the op.

The canonical form is one JSON object, `{"f":[…]}`, whose one member is a flat array of strings in a fixed order:
numbers as their decimal text (a non-canonical one is refused on read), the seed as sixteen hexadecimal characters,
a principal as four strings, a recorded field as a tag (`=` clear, `#` committed) and its text, a list as its count
and its items. It is written with Core's string spelling (`Jsonl.quote`) and read with Core's line reader
(`Jsonl.parseLine`, `Jsonl.stringsField`); anything left over is refused. It is the op's `Encode`, so it is what Core
hashes, and Core's JSONL embeds it verbatim.

Two alternatives lost. **A nested JSON object per entry** was rejected: Core's line reader reads flat objects and
string arrays, and a nested reader would be a second JSON parser in this repository. **Core's `Attributed`
envelope** was rejected: it carries the actor and a timestamp as strings inside the op, where the typed actor
already rides in the record and the time is the stamp's, so it would duplicate both.

### D28.2 — What a decision record and a grant record hold

The decision is the step's `Outcome` as the runtime took it: committed, parked with its id, or refused with the
reason (under disclosure). The grant is the one the step was decided with, carried on the runtime's `StepRecord`,
which gains `Grant: Grant option`: `Some` for a parked step decided again by `Runtime.Approve`, committed or refused
(stale, denied, or not lifted), and `None` for a step as it is first decided and for a rejection. A grant record
holds the parked id, the request (under disclosure: it carries the invocations' arguments), the approver, the expiry
and the generation. A step parked and later approved is recorded twice, once at each decision, in the order the
decisions were taken; the replay commits it at the second, on the model of that moment, as the runtime did.

The alternative, **decisions and grants as ops of their own beside the steps**, lost: a decision is about exactly one
step and is taken at exactly one moment, which is the moment the runtime hands the step to the sink; two ops would
need a link between them that one op has by construction.

### D28.3 — Disclosure, the commitment, its key, and secrets

The host passes a function from a field's path and value to `Shown`, `Withheld` or `Secret`, and a codec that names
its message's fields. The function is applied to EVERY string field the log holds: each message field
(`msg/<path>`), an answer's kind (`source/kind`), each segment of a resource event's key (`source/key/<i>`), a
refusal's reason (`outcome/reason`), a grant's request (`grant/request`) and each field of a message a restore gave
the component (`settled/<i>/<path>`). The principal is the exception: it is the record's attribution, which is the
log's point; a host that must not record a person's identity maps it to a pseudonymous id before it dispatches.

A withheld value is recorded as its commitment: HMAC-SHA-256 under the host's key over Core's injective field
encoding of a domain tag, the step's sequence, the field's path and the value. The sequence and the path make every
occurrence distinct, so two equal values at two places commit differently and a reader without the key learns
neither value nor that they are equal; the key makes a guessable value uncheckable by anyone but its holder. HMAC is
this package's (`Hmac.sha256`, over Core's portable `Hash.sha256Bytes`; Core ships no keyed construction and says so),
held to RFC 4231's vectors on both hosts and to the platform's HMAC on .NET. The key is a `CommitmentKey` of at least
32 bytes: the host holds it, it is never in an entry or a record, and it prints nothing of itself. The host's vault
(`OnWithheld`) receives each withheld value of a step that is recorded, with its place; a replay asks it back through
`reveal`, and the value is accepted only if its commitment opens to it.

A value declared secret is never written: the step that carried it is recorded as `Entry.Lost(sequence, Secret)`,
the vault never sees it, and a replay stops there. A secret is a reference (the design's rule): a message carrying one
is the application's defect, and a log that cannot be replayed past it says so rather than hiding it.

Three alternatives lost. **A bare hash** was rejected outright: a hash of a guessable value reveals it. **A random
salt per value** was rejected: it needs randomness the recorder would have to read, and a salt stored beside the
commitment lets anyone with the log brute-force a guessable value. **Recording a secret as an empty field** was
rejected: the log would then read as complete while it could not reproduce the step.

### D28.4 — The component as a stream witness; replay

`Log.witness` is the component as Core's `StreamWitness`: the op is a recorded step, the state is the model (with what
a restore needs: the effects owed an answer and the steps left parked, `Folded`), and apply is `update` under the
step's recorded stamp, for a step the runtime committed — `Chain.compute` on the message, `Chain.continueFrom` on a
boot's steps. A parked or refused step changes nothing. `Log.replay` is Core's `OpStream.replay` of that witness:
it performs nothing, reads no clock and consults no decision, so it replays the recorded decisions and does not take
them again; ids and times come from the recorded stamps (D26.4). It reads the interpreter's description of an effect
(its invocation's kind) to know which effects owe an answer, and never asks it to perform. Core's snapshots and
compaction take `Log.stream`, the same witness under the session's hash; this package reimplements none of them.

The alternative, **the model alone as the state, and a second fold for restore**, lost: the outstanding effects and
the parked steps are functions of the same records in the same order, and a second fold would recompute every chain.

### D28.5 — Restore, the idempotency declaration, and the interrupted answer

`Log.restore` resumes the runtime from a replayed log: it boots from the folded model, its boot step lists the
resources again (the runtime starts what the model wants), sends again every outstanding effect of a kind declared
idempotent, gives the component the host's `Interrupted` message for every other outstanding effect, and gives it the
interpreter's `Refused Cancelled` message for every step left parked, as termination would (D27.4). The boot records
what it settled, so a replay of the whole log, the restore included, reproduces the restored model.

An effect is outstanding when a committed step emitted it, its kind is call-shaped (one answer is owed), and no
recorded step is its answer. An answer names its effect: `Source.Answer` gains the effect's position in its step's
emission order, so a step that emits one kind twice and has one answer says which. A signal-shaped kind owes nothing
and is never outstanding; a stream-shaped one is a resource, and the resources are listed again.

The idempotency declaration is the host's, at the session's registration: `Log.declareIdempotent` takes kind ids and
refuses, by name, one the interpreter does not register or one that is not call-shaped. "The same key" is the effect
itself: it is recomputed from the recorded stamp, so its value — and any key the application minted into it with
`Stamp.freshId` — is the one first sent, and an idempotent kind's performer deduplicates by it. The interrupted
answer reaches the component as a follow-up of the restore's boot step, authored by the host, as every message the
runtime gives the component is.

`Runtime.Resume` (in `Fuaran.MVU`) boots at the sequence after the log's last, so every stamp and fresh id after a
restore derives from a sequence no earlier step used; a restored runtime never mints an id the model already holds.

Three alternatives lost. **A field on `EffectKind`** for idempotency was rejected: only a restore reads it, and a host
without a session would carry a declaration nothing of its reads, in every kind literal. **A `Refusal` case for the
interrupted answer** was rejected for the same reason: a closed union every host matches would gain a case only the
session raises. **A fresh root seed after a restore** was rejected: ids would then be unique only with high
probability, where D26.4 makes them unique by derivation. The restore's boot is decided like any boot, under the
host's decision; a re-sent effect the host's registry would not allow refuses the boot, and the next restore settles
it again.

One limit, stated: a performer that threw when its effect was handed over (`Report.PerformerThrew`) is not a step and
is not recorded, so a restore cannot tell it from an interrupted one and treats it so; the component may hear of that
effect twice.

### D28.6 — The sink seam in `Fuaran.MVU`

`Host.Record: StepRecord -> unit` (Phase 647) is the seam: the session's `Session.Record` is attached there, and
`Host.create` leaves it `ignore`, so a host that attaches none records nothing. Nothing in `Fuaran.MVU` references the
session package (a .NET law reads the assembly's references). The phase changed the seam only where the log could not
be complete without it: the grant on the step record (D28.2), the answer's position (D28.5), `Runtime.Resume` and
`StepOf.sequence` of a boot reading the boot stamp's sequence (zero, as before, for a fresh boot). All four are within
the unreleased 0.1.0 draft. `Replay.run` replays a log from a fresh boot; a resumed boot is the session's to replay.

The alternative, **a sink interface of its own in `Fuaran.MVU`**, lost: the record hook already hands over every step
as it is decided, which is all a sink needs, and a second hook would be a second place the runtime reports a step.

### D28.7 — The store seam, and the browser's default

`Store { Append; Records }`. `Store.inMemory` is the default, and the only store in a browser unless the host declares
one of its own (an encrypted store is the host's to declare; none is built here). `Store.lines` persists through Core's
JSONL — each record one line (`Jsonl.tryWrite`), the text read back through Core's verified reader
(`Jsonl.readVerified`), which checks the chain — over two functions the host supplies. `Store.file` is `lines` over a
file, compiled on .NET only. `Session.Open` refuses a store whose records do not verify, and continues the chain the
store holds. A store that cannot write throws to the runtime's caller rather than drop a step silently.

_`Store.file` is removed, and a store answers a fault where it threw: D59._

The alternative, **the line store behind `#if` as a whole**, lost: Core's JSONL compiles and runs under Fable, so the
format is host-neutral; only the file is not.

### D28.8 — What "attestable" requires

A chain a client holds and can recompute proves nothing against that client: it can rewrite the log and rehash it.
Tamper-evidence of a client-held log is therefore not claimed (the design's not-claimed item 7). An attestable log
needs its head anchored outside the client: `Session.Head` (the last record's hash) signed through Core's attestation
sink (`IAttestationSink`, or an `AttestationDescriptor` sealed over a segment), countersigned or anchored by a party
the client does not control. That is a requirement on a host that wants evidence; no attestation service or anchoring
scheme is built here.

### D28.9 — Snapshots and compaction write no model

Snapshots and compaction are Core's (`Snapshots.take`, `Compacted.compactAt`, `Compacted.replayFrom`) over
`Log.stream`; a law compacts a log and replays it from its snapshot. This package writes no snapshot: a model holds
withheld values in the clear, so encoding one would put on disk what disclosure kept out of the log. A host that
persists a snapshot encodes the model itself, outside the disclosure function, and a chain-only snapshot binds no
state; the boundary is stated rather than hidden.

### D28.10 — The dependencies

`Fuaran.MVU.Session` references `Fuaran.MVU` by project, FSharp.Core and `Fuaran.Core.OpStream` at the one property
`FuaranCoreVersion` (0.43.0), as the design's dependency graph has it, and nothing else: no disclosure library (the
host passes a function), no `Fuaran.Core.ContentAddress` (the commitment uses the text kernel's SHA-256, which
OpStream already references), no program library and no Fable package. Its sources compile under Fable 5 with Core's
own, and its laws run under Node in the memory store.

### D28.11 — Premises that did not hold, and what was built instead

- The phase's brief allowed for a sink seam to be added to `Fuaran.MVU` if Phases 647 and 648 left none. Phase 647
  left one, `Host.Record`; what it lacked was the grant, the answer's position and a resume (D28.6).
- The brief described Core's JSONL as .NET-only. It is host-neutral (its writer and its verified reader run under
  Fable, and this package's laws use them under Node); only a file is .NET's (D28.7).
- The shard's "restore folds to the model, lists the resources again" needed the restored runtime to continue the
  sequence, or ids minted after a restore could repeat ids minted before it; `Runtime.Resume` was added (D28.5).
- The runtime keeps every step record in memory (`Runtime.Log`, Phase 647) whether or not a sink is attached. It
  writes nothing anywhere, so "a runtime with no sink attached writes nothing" holds; that the in-memory log grows
  for the runtime's life is outside this phase and is put to the operator. The operator ruled a ring (D28.12).

### D28.12 — The step log is a ring the host sizes (Phase 716, 2026-11-20)

`Runtime.Log` kept every step record for the runtime's whole life, with or without a sink, so a long-lived browser
session grew it without bound. It is now a ring of fixed capacity: the host sets it as `Fuel.Log`, the third of the
bounds it sets beside the chain and the drain (`Fuel.defaults.Log` is 1,024, one drain's worth). When the ring is full
the oldest record is dropped and counted: `Runtime.LogDropped` is every record made and not held, so zero means `Log`
is the whole history and a reader can tell a short history from a truncated one. The sink is unchanged: `Host.Record`
receives every record as it is decided, whatever the ring drops, and the whole history is the sink's to keep. A bound
of zero (or less) keeps no log at all: `Log` is empty, every record counts as dropped, and the sink still receives
each one. The ring is the kernel's `FixedRing` (D25), a push onto a full one being refused, so the runtime pops the
oldest and pushes again; its storage is allocated at boot at the bound, so the bound is a reservation as well as a
ceiling. `Log` reads the ring by turning it once round, so a read leaves it as it was.

Premises at take. What read `Runtime.Log`: the session package does not (it is the sink, `Session.Record`, and its
`Log` module replays the session's own op-stream); `Replay.run` and the testing package's `Law.replayReproduces` fold
a log from a fresh boot and need every record, which the in-memory log now is only while `LogDropped` is zero, so a
host that replays a long session replays the session log (D28.4); the step and gate differentials and the ported checks read
it over short runs, well within the default. No reader needed every record from the in-memory log beyond a test.

The ruling is the operator's (2026-11-20): of the three options put, the ring is the only one that bounds memory in
every configuration, sink or none, and it keeps the recent steps available. The phase that carried the ruling did not
record the other two, so they are not restated here. The ring is ordinary code over the kernel's proved ring; if
fuaran-core#717's proved ring replaces the kernel's, this log may use it.

## D29 — The React adapter: a store, one publish per drain, and a bridge a governed surface refuses (2026-11-20)

Phase 720 cut `Fuaran.MVU.React`, the package a React application mounts a component with (the design's §14; stage
V2). It holds the mount, the model store, the scheduler, hydration, hot reload, the element-view bridge and the
after-the-next-paint kind. It depends on `Fuaran.MVU`, FSharp.Core, Fable.Core and Fable.React.Types, and not on
`Fuaran.MVU.Browser` (Phase 719): the two are siblings over the runtime, and an application that wants the standard
kinds takes both. Nine decisions were taken; each records the alternative that lost.

### D29.1 — The public surface

Six modules, in compile order:

- `ElementView.fs`: `IGovernedView`, `ElementView<'msg>` (`ofElement`, `ofView`, `toElement`) and `Governed.admit`.
- `Store.fs`: `Ref`, `Root`, `ReactApi`, `StoreSnapshot`, `ModelStore<'model, 'view>`, `RootProps`, `StoreRoot.root`
  and `ModelStore.useSelector` / `refEquals`.
- `Scheduler.fs`: `Timing`, `Scheduler` and `AfterPaint` (`Kind`, `kind`, `handle`).
- `Hydration.fs`: `Attach` (`Fresh` / `Hydrate`) and `Hydration.choose` / `attach`.
- `HotReload.fs`: `Carried` and `HotReload` (`enabled`, `shapeOf`, `take`, `register`, `forget`, and `Marker` under
  `DEBUG`).
- `Mount.fs`: `Binding`, `MountOptions`, `Mounted`, `Mount.options` / `mount`, and `Live`.

The mount is one function over values: `Mount.mount binding options comp interpreter flags`. The options carry the
host the application builds (clock, seed, decision, fuel, queue, reports, record sink). The mount replaces only that
host's `Render` and `Schedule`, which are the adapter's. The options also carry:

- the container, and how the root attaches;
- how a view becomes an element;
- the principal a view's dispatch is attributed to (`User "local"` by default);
- the store, which a view can read slices of when it is made before the mount (forge's sliced shell, D29.9);
- the hot-reload key and the model's shape.

`Mounted` answers the runtime, the store, the scheduler, `Dispatch` and `Unmount`.

The alternative that lost was **a mount per view kind** (`Mount.elements`, `Mount.trees`, …) as the primary surface:
the Fuaran-UI renderer adapter (V4) brings its own view type and its own `toElement`, so the mount takes the function
and stays one. `Live.elements` is the one convenience, for the bridge, because it is what forge's shell needs.

### D29.2 — The React binding: React's types, a slice of React as a value, and an inline live binding

The package compiles against **Fable.React.Types** 18.4.0, the package of React's own F# types. It is not Feliz.
Feliz 3 is built on the same package, so an element Feliz builds IS this package's `ReactElement`. Forge's Feliz-built
views therefore cross the bridge with no conversion until the Feliz exit's flip (M6), and after the flip the bridge
still compiles against React's types alone. Fable.Core is pinned at 5.0.0, which the published `Fuaran.Core.*` packages
already require (pinning it lower is a restore downgrade error).

The adapter calls React through `ReactApi`, a record of the five things it uses: `createElement`,
`useSyncExternalStore`, `useRef`, `createRoot` and `hydrateRoot`. It is a value, so the laws run against a stand-in.
The live value, `Live.react ()`, and the browser's timing, `Live.timing ()`, are `inline`. Fable emits an import, or a
global's use, in the module that calls an inline function and not in the one that declares it. So the package's own
modules import nothing (checked: the transpiled package and laws carry no `react` import), and the laws load under
Node with no React installed.

Two alternatives lost. **Import-attributed bindings in a module** (forge's shape) were rejected: the declaring module
imports `react`, so loading the package under Node without React fails, and the laws could not run there. **Depending
on Fable.ReactDom.Types for the root type** was rejected: two members (`render`, `unmount`) do not justify a second
package. `Root` is the adapter's own two-field record.

### D29.3 — How the store and the drain agree: React renders once per drain

The runtime already renders once per drain: its `Render` hook is called once at the end of each drain, with the view
of the model the drain ended on (D26, `machine-one-render-per-drain`). The mount's hook publishes that render to the
`ModelStore`, synchronously, as a new snapshot (model, view, number). React's root reads the store through
`useSyncExternalStore`. One drain is therefore one publish and at most one React render, and React's own batching
merges the publishes of one task. A render whose model is the same instance as the last one published is not
published. The test is the kernel's `ResourceDiff.sameInstance`, the runtime's own test for "the model moved", so
React is never asked to draw a model it has drawn.

A yielded drain renders what it did and schedules its continuation through the host's `Schedule`, which the mount
gives to `Scheduler`. At most one continuation is pending. It runs in a task of its own (`Timing.Task`, a zero-delay
timeout), so React renders the yielded drain's publish before the rest runs. When it runs, it opens a drain only if
the queue still holds work.

The work check is what keeps the continuation from rendering twice. A dispatch after the yield opens a drain of its
own, which may take everything. A continuation that then ran anyway would open an empty drain, and the runtime renders
at the end of every drain, so it would render the model it had just rendered. The law checks this on the runtime's
render count, not only React's, because the store's identity check would hide it from React. An unmount closes the
scheduler, and nothing pending runs.

The view is built when React renders, not when the runtime does: an `ElementView` is a function of the dispatch, and
the root calls it inside its render. A view that only closes over the model costs nothing to publish.

Two alternatives lost:

- **Coalescing publishes per task, or per frame** (forge's `RenderScheduler`, Phase 851). Forge built its F# view
  outside React, so coalescing saved F# work. Here the element is built inside React's render, and React already
  batches the publishes of one task. A second coalescing layer would make "once per drain" "at most once per several
  drains" and save nothing. A per-frame mode for high-rate streams is left to a measured need.
- **Rendering through `root.render` per drain** (a push binding). React answers a render that arrives before
  hydration completes by discarding the server's markup (forge found this, its Phase 931).

### D29.4 — Hydration without a second initial render, and Init once

The first publish is the boot paint: the runtime paints the `Init` model before the boot step runs (rule 15). The mount
attaches the root on that first publish, so the root's first read is the `Init` model. `Init` runs once, in the
runtime's constructor, and the adapter never calls it. With `Hydrate`, the root is attached with `hydrateRoot` and
never rendered again.

The store keeps its first snapshot as the server snapshot (`getServerSnapshot`). A boot step that moves the model
before React hydrates therefore does not mismatch the server's markup. React hydrates the server's model, then renders
the moved one once, which is the behaviour `useSyncExternalStore` specifies. A mount that replaces a hot-reloaded
instance never hydrates, because the unmount emptied the container (`Hydration.choose`).

The alternative that lost was **`getServerSnapshot` reading the current snapshot** (forge's store binding passes
`getSnapshot` for both). Under a boot step that moves the model, React would hydrate the moved model over the server's
markup and report a mismatch. A probe with that line put back fails the boot-step hydration law.

### D29.5 — The element-view bridge, and the mark a governed surface demands

`ElementView<'msg>` is a sealed class over `('msg -> unit) -> ReactElement`: a view that is a React element, built
against the mount's dispatch. `ElementView.ofView` takes forge's present shape, `model -> dispatch -> element`.

`IGovernedView` is the mark a governed surface demands of a view: a value a model can read and a gate can check before
anything is drawn. `Governed.admit` is the admission a governed-surface mount makes: a constraint
`'view :> IGovernedView`, and nothing at run time. `ElementView` is sealed and does not carry the mark, so a component
whose view is an element view does not compile there. The gate builds that case (`-p:FuaranMvuNegative=governed`) and
requires the refusal: the compiler's FS0001, naming `ElementView<Msg>` and `IGovernedView`. This is the same shape as
the gate's requirement that `equality-fails.fsx` fail. A view type that carries the mark is admitted (the laws compile
one).

Two alternatives lost:

- **Equality as the mark** (`'view : equality`, which no element carrying a function has). Equality says nothing
  about whether a model can read the view, and an unrelated record would pass.
- **A phantom surface parameter on the mount.** It marks the mount rather than the view, and the design's sentence is
  about the view ("a component using it cannot mount a governed surface").

The mark lives here because the governed surface does not exist yet (stage V7). When V7 lands, it either adopts
`IGovernedView` and `Governed.admit`, or moves them into `Fuaran.MVU` beside the component if a tree view must carry
the mark without depending on this package. That move is additive and is V7's to make: this phase cannot know the
tree's package graph.

### D29.6 — "After the next paint" as a kind with a performer

`AfterPaint.kind` is a call (`fuaran.mvu.react/after-paint`), answered by the host because its one answer is the
application's own message. `AfterPaint.handle timing answer` is the interpreter's line for it. It is the invocation,
and a performer that asks `Timing.AfterPaint` to call back once the next frame is painted, then delivers `answer` once.
A timing that calls back twice still answers once, and the runtime's one-shot reply token would refuse a second answer
anyway.

The live timing schedules a zero-delay timeout from the next animation frame's callback. That callback runs before the
frame is painted, so the timeout runs after it. The kernel knows nothing about painting: an application registers the
kind and routes its own effect case to `AfterPaint.handle`.

The alternative that lost was **a resource that emits on every frame**: an agent loop waits for one paint, and a
resource it had to start and stop around each wait would be a stream used as a call.

### D29.7 — Hot reload, and how a production build drops it

A mount that names a `HotKey` registers its dispose under it. A later mount under the same key is the application's
entry module evaluated again by the bundler. It unmounts the registered instance and takes its model and last
sequence. It resumes from that model (`Runtime.Resume`, D28.5) when the model's type has the shape it had, and runs
`Init` fresh when it does not.

The shape is `HotReload.shapeOf typeof<'model>`: the type's name, and its record fields or union cases with their
types, recursively to a fixed depth. It is read through FSharp.Reflection, which both hosts carry. Resources restart
from the model at the resumed boot, and the old instance's resources stopped at its unmount, so a reload leaks no
listener (forge's HMR existed to stop that leak, and kept no model). In the browser the registry lives on
`globalThis`, so it survives the reload evaluating this module again.

Everything that does this is compiled only under `DEBUG`, and Fable defines `DEBUG` only in a Debug build. Its CLI
uses Debug in watch mode, which is the development server, and Release otherwise, which is a production build. Without
`DEBUG` the module is the inert one: `enabled` is false, nothing is registered or carried, and no reflection is read.
The surface is the same in both, so an application compiles the same calls either way.

The check that fails the build is in the gate's fable stage. It transpiles the package in Release and fails if any of
its JavaScript carries `Marker` (`fuaran-mvu-react:hot-reload`, the registry's name). It also transpiles the package
in Debug and fails if that does NOT carry it, so the check can fail. An application can run the same search over its
own bundle.

Two alternatives lost:

- **Detecting HMR at run time** (forge's `import.meta.hot` probe). The code ships in every production bundle and is
  merely inert there, where the phase asks for it to be compiled out.
- **Keeping the model whatever its shape** (Fable.Elmish's HMR). A model of the old shape handed to the new `update`
  fails in ways the reload hides.

### D29.8 — The laws, the stand-in, and what was not run in a real browser

`tests/Fuaran.MVU.React.Tests/ReactLaws.fs` holds ten laws against a stand-in for React and the DOM, on .NET and under
Fable on Node (transpiled in Debug, so hot reload is in). They cover:

- render counts per drain, including none for a drain that left the model as it was;
- a yielded drain's continuation, run or skipped;
- unmount revocation;
- hydration with no second initial render and `Init` once, and hydration under a boot step that moves the model;
- the stand-in's own discard check, held to be able to fail;
- the after-paint kind's one answer;
- hot reload, kept and fresh;
- the bridge, and the slice hook.

Four probes each put one line back, and each failed the law it should: the continuation's work check, the first
snapshot as the server snapshot, the performer's one-answer flag, and the store's identity check.

The stand-in models what the adapter relies on:

- A root renders in a task of its own, as a concurrent root does.
- `useSyncExternalStore` subscribes once per component and renders again only when `getSnapshot` answers something
  other than what the component last read.
- A hydrating root reads `getServerSnapshot`, compares what it draws with the markup it adopts, and renders again if
  the store moved past the server snapshot.
- A fresh root over existing markup is reported as a discard.
- A paint runs the callbacks waiting for it.

**Not run in a real browser, and not shown by any law here:**

- the live binding itself (`Live.react`, `Live.timing`, `Live.container`, `Live.elements`);
- React's own scheduling, batching and concurrent rendering;
- that a frame is actually painted before the after-paint timeout runs;
- `hydrateRoot` against real server-rendered HTML;
- a real bundler's hot reload (Vite evaluating the entry module again);
- a production bundle built by an application's bundler (the gate checks the package's Release transpile, not a
  minified bundle).

### D29.9 — What forge's shell asks of the adapter, and §26 question 11

Read at the shell's commit `b57d90b57` (2026-11-17):

- `SDK.Client.fs`: `programWith`, `runStoreBound`, `programLifetimeEffects` and `viewSlicedOver`;
- `AIClientConfig.fs`: `run` and `composerProgram`;
- the fork's React binding and HMR: `Elmish/React.fs` and `Elmish/HMR.fs`.

Each need, and where it is met:

| Forge's shell | Under the adapter |
|---|---|
| `Program.withReactStore store "elmish-app"`, with `ModelStore.create` before the program so the sliced view closes over it | `MountOptions.Store` (a store made before the mount), and `ModelStore.useSelector` ported with its reference semantics; met here |
| `Program.withReactStoreHydrate` (prerendered routes) | `Attach.Hydrate`; met here |
| `ModelStore.useSelector` over a projection (`Client.shellStore store _.Shell`) | the selector composes with the projection; the `ShellStore` type is the shell's, spillover to forge#1355 |
| `Program.withStableDispatch build view`: dispatchers built once per loop | the mount's dispatch is one function for the mount's life, so the shell builds its `Dispatchers` once from it inside its `ElementView`; spillover to forge#1355 |
| `Program.withDispatcherHandle` (`IDispatcher`: `Dispatch`, `IsActive`, `Terminate`) | `Mounted.Dispatch`, `Mounted.Runtime.IsTerminated` and `Mounted.Unmount`; the shell's capture is spillover to forge#1355 |
| the nine `EffectHandle.programLifetime` effects | resources in the component's `Resources`, started by the runtime at boot after the paint and stopped at unmount; the runtime's, with no adapter gap; their rewrite is forge#1355 |
| `withErrorReporter`, `withTrace` | the host's `Report` and `Record` (the runtime's); forge#1355 |
| the fork's `beforeunload` listener that calls `Terminate` | not installed by the adapter: the shell calls `Mounted.Unmount` from its own listener; spillover to forge#1355 |
| the fork's last good element when a view throws (`buildHoldingLastGood`) | not in the adapter: a view that throws inside React's render unmounts the root unless an error boundary holds it; spillover to forge#1355 (an error boundary in the shell, or a later task here if a second consumer needs it) |
| `withReactBatched` (per-frame coalescing) | no call site in the shell; not built (D29.3) |
| the HMR teardown of the previous build | `HotKey`: the adapter's hot reload unmounts the previous instance and keeps the model where the shape allows; met here |

**§26 question 11: does forge's `Prefetch` survive?** As far as the adapter is concerned, no. `Prefetching` is a phase
of the shell's model (`InitPhase`), and its only use is a boolean gate in `update` and the view, which shows the
loading indicator. The adapter needs nothing to support it. The boot paint draws the `Init` model, whatever phase it is
in, before `Init`'s effects run (rule 15), which is the order the present loop keeps and the loading indicator relies
on. Whether the phase survives in the shell's model is the shell's half, forge#1355.

**Premises checked at take:**

- The runtime renders once per drain and exposes no drain hook beyond `Render` and `Schedule`. This held
  (`Runtime.fs`), and the adapter needed no change to the runtime.
- A yielded drain's continuation could render twice. This is true of the runtime as it stands: a continuation opened
  on an empty queue renders. The adapter's scheduler prevents it, and the runtime is unchanged.
- Fable's default configuration drops `DEBUG`. This held for a build and not for watch mode, and that split is exactly
  the development/production line the phase asks for.

## D30 — The browser package: the standard vocabulary as one case, a performer per kind, and the browser host (2026-11-21)

Phase 719 cut `Fuaran.MVU.Browser`, the browser's host package for the runtime (the design's §7.3, §7.4 and §8.6;
stage V2). It holds the standard kinds with their classes, a performer per kind, the interpreter's line for the
vocabulary, and the browser host. It depends on `Fuaran.MVU`, FSharp.Core, `Fuaran.ClientEffects` 0.1.0 (from
nuget.org, one version property) and Fable.Core. It does not depend on `Fuaran.MVU.React`, and the adapter does not
depend on it (D29): an application that wants both takes both. Ten decisions were taken; each records the alternative
that lost.

### D30.1 — The public surface

Namespace `Fuaran.MVU.Browser`, three files in compile order:

- `Kinds.fs`: `StorageArea` (`Local` / `Session`), `StandardEffect` (`Client of ClientEffect`, `ReadStorage`,
  `WriteStorage`, `RemoveStorage`, `After`), `StandardResource` (`Every`), `FileReadFailure`, `StandardAnswer`
  (`Confirmed`, `FileBody`, `Stored`, `Elapsed`, `Ticked`), and the module `Standard`: `Prefix`, the four class names
  (`Reads`, `Writes`, `Navigation`, `UserVisible`), `kinds`, `kindOf`, `EveryKind`, `destinationOf`, `invocation`,
  `resourceInvocation`.
- `Performers.fs`: `Dom` (the browser as a value, D30.5), the module `Performers` (a performer per kind, `handle` and
  `start`) and the module `StandardInterpreter` (`create`, `embed`).
- `Host.fs`: the module `BrowserHost` (`describe`, `create`, `mount`) and the module `Live` (`dom`, `host`).

**The eight client arms are not declared here.** `Client` carries a `ClientEffect` of `Fuaran.ClientEffects` whole,
so the vocabulary is declared once (P27, D11) and this package adds only what is its own: storage and the timers. A
step asks for `Do(Client(WriteToClipboard text))`.

**Considered: a flat union re-declaring the eight arms beside storage and the timer.** It reads one constructor
shorter at a call site and lost on the rule it breaks: a second declaration of the vocabulary, which every change to the
library would have to follow by hand.

**Considered: storage and the timers in `Fuaran.ClientEffects`.** Lost for the reason §7.4 gives the library its own
home: a server emits client effects, and has no business naming a client's storage or its timers. They are this
package's kinds.

**A repeating timer is a resource, not an effect.** An effect is one-shot (§7.2, rules 2 and 3), and a timer that ticks
until it is stopped has many answers and must be cancellable. The model lists `Every(label, milliseconds)` while it
wants the ticks, and the runtime's diff stops the interval when it stops listing it. The one-shot `After` is an
effect.

### D30.2 — The classes each standard kind registers with

Four classes, named by `Standard`:

- `reads`: the kind reads state the model does not hold;
- `writes`: it writes state that outlives the page or leaves it;
- `navigation`: it changes the document or its address;
- `user-visible`: it acts on what the reader sees or is asked outside the view the model draws.

A kind carries every class that applies, so a host's `Refusing` or `ApprovalFor` restriction (D27.2) names what it
means and no more.

| Kind (`fuaran.mvu.browser/…`) | Shape | Classes | Answer authored as | Determinism |
|---|---|---|---|---|
| `WriteToClipboard` | signal | `writes` | — | — |
| `Navigate` | signal | `navigation` | — | — |
| `PushState` | signal | `navigation` | — | — |
| `Focus` | signal | `user-visible` | — | — |
| `Download` | signal | `writes`, `user-visible` | — | — |
| `ReadFileBody` | call | `reads` | foreign (`Untrusted "file"`) | — |
| `Print` | signal | `user-visible` | — | — |
| `Confirm` | call | `user-visible` | the host (`FirstParty`) | — |
| `ReadStorage` | call | `reads` | foreign (`Untrusted "storage"`) | — |
| `WriteStorage`, `RemoveStorage` | signal | `writes` | — | — |
| `After` | call | none | the host | clock |
| `Every` | stream | none | the host | clock |

The client kinds' names are the vocabulary's discriminator (`ClientEffect.kind`), so the kind an effect is decided
under follows from the library's own naming. An invocation's arguments are canonical text. For a client effect, that
text is its wire encoding (`ClientEffect.encode`). For storage and the timer, it is Core's canonical rendering of the
effect's members. A navigation and a download go where their URL goes (`destinationOf`): `Remote` of the origin for an
absolute `http`/`https` URL or a scheme-relative one, and `Local` for a route. A host's egress gate therefore reads a
navigation off-origin as it reads any other.

**Who writes an answer.** A file's body is content from outside the trust boundary, so its answer is foreign. Storage
is too: every script of the origin, and the reader, can write it. A host that restricts what a foreign author's step
may do restricts what follows these reads. A confirmation's answer is the host's. It is a yes or a no from the
browser's own dialogue, carrying no content anyone else wrote. `Trust` has no user case, and Core gains no actor for
one (D20).

Two alternatives lost:

- **`Untrusted "reader"` for a confirmation.** It would put the follow-up of every confirmation under the foreign
  registry, so a host that restricts foreign content would refuse the very thing the reader just confirmed.
- **One class per kind.** A policy naming single kinds is what `Only` already is, and a class is worth having only
  where it groups.

### D30.3 — The performers: one answer or none, and what a performer refuses

Each performer is a one-shot answer (`Reply`, for a call) or none (`Signal`). The runtime revokes a reply's token
after its first answer (D26.6). The two performers that answer later, the file read and `After`, also deliver through a
once-only callback, so a reader or a timer that called back twice does not reach the runtime a second time.

A signal reports nothing, as the vocabulary says. A clipboard write the browser rejects (no permission) is dropped.

**A navigation or a download to a `javascript:` URL is refused.** Such a URL would run script in the page. The
performer throws; the runtime reports it and goes on with the step's next effect. Nothing in the vocabulary needs a
script URL.

### D30.4 — Confirm and ReadFileBody's one answer, and node addresses off a Fuaran-UI tree

**The answer goes through the runtime's reply, not a round trip.** On the wire, a confirmation's token says which
confirmation an answer belongs to, because the wire has no other channel. Here, a performer's answer is accepted as a
new envelope. Its source names the answered kind and the effect's position in its step (`Answer(kind, position)`),
and its cause is that step's sequence. So the runtime delivers the answer to the component that asked, and needs no
token to route it.

**The token is kept, as a label.** `Confirmed(token, yes)` carries the token back unchanged, as `Fuaran.ClientEffects`
D5 says an in-process performer may. A component that raises two confirmations in one step tells the answers apart by
its own label rather than by emission order. `ReadFileBody` has no token on the wire. Its answer carries the node
address and the encoding back, so two reads in one step are told apart the same way.

**A node address is resolved by the host's `Dom.Resolve`.** The live binding looks the address up as an element id
(`document.getElementById`), which is what a React view gives its elements with an `id`. A view that addresses its
nodes another way supplies its own: a renderer's map from node id to element, or a registry of refs the view fills.
The address stays opaque to this package, as `Fuaran.ClientEffects` D4 says it is to the vocabulary. An address that
resolves to nothing makes `Focus` do nothing, and makes `ReadFileBody` answer `Error NoNode`. A node with no selected
file answers `Error NoFile`. An in-process effect is never decoded, so the file read checks the closed encoding set
itself (`ClientEffect.readEncodings`) and answers `Error UnknownEncoding` outside it.

Two alternatives lost:

- **A selector for the address.** It would admit a selector language as input, which D4 of the library rejects.
- **A ref registry owned by this package.** It reaches into the view's world. The resolver is the seam, and the
  Fuaran-UI renderer adapter (V4) supplies its own.

### D30.5 — The DOM as a value, and an inline live binding

The performers call the browser through `Dom`, a record of every call they make. The laws run them against a stand-in
on .NET and under Node, and an application passes `Live.dom ()`. `Live` is `inline`, as the React adapter's live
binding is (D29.2): Fable emits a global's use in the module that calls an inline function, so this package's own
modules use none, and the laws load under Node with no DOM.

**Considered: performers that call the DOM directly, compiled under Fable only.** Lost: nothing could run them
without a browser, so no law could show what a performer does, and the vocabulary-facing half would not be testable
on .NET.

### D30.6 — The interpreter's line, and the design's §26 question 10

`StandardInterpreter.create dom answer` is the whole interpreter of an application whose effect type is
`StandardEffect`. `StandardInterpreter.embed dom answer effectCase resourceCase own` embeds the vocabulary as one case
of an application's own effect type, and of its resource type if it wants the repeating timer. It registers the
standard kinds before the application's own, hands a standard effect to the standard performers and everything else
to the application's interpreter, and keeps that interpreter's hooks. `answer` maps a `StandardAnswer` into the
application's message type, so a performer answers in the application's type (M1).

**§26 question 10: can the line be derived, so that a plain-tier application writes nothing for standard effects?**

- **Yes, for an application whose effects are only the standard ones.** It uses `StandardEffect` as its effect type,
  and `create` is its interpreter. It writes the answer mapping and nothing else, and no derivation could remove that
  mapping, because the message type is the application's.
- **No, for an application with effects of its own.** The line is one projection per case:
  `function Browser e -> Some e | _ -> None`. It is not derived, because deriving it needs the inverse of a union case
  constructor, and F# gives that only through reflection. Fable's reflection over unions is partial, and a reflected
  route is checked by no compiler. One match arm costs less than either.

**Considered: a union owned by this package, `Effect<'own> = Standard of StandardEffect | Own of 'own`.** It makes the
projection derivable. It lost because it fixes the shape of every application's effect type and puts every
application effect one constructor deeper. An application that wants that shape declares it in one line and passes
the projection.

### D30.7 — The browser host

`BrowserHost.create dom clock seed render` is `Host.create` with three of its members replaced:

- **The queue** is the kernel's growing queue (`Queue.growing`, a `DrainBuffer`): the browser's premise is the latch
  alone (D26.2, as amended), so a dispatch made while a step runs is queued and processed in the same drain.
- **`Schedule`** runs a yielded drain's continuation in a task of its own (`Dom.Delay 0`). The runtime schedules it
  once its latch is released. At most one is pending, and it opens a drain only if the queue still holds work. A
  dispatch since the yield may have taken that work, and the runtime renders at the end of every drain, so a
  continuation on an empty queue would render a model it had just rendered (D29.9's finding).
- **`Report`** writes every report that `BrowserHost.describe` words to `Dom.Error` (`console.error` live): a
  performer that threw, a refused step, a resource that could not start or stop, resources that threw. A yield and an
  envelope refused at acceptance are the runtime working as designed, and are not written.

The runtime already hands each committed effect to its performer in emission order and catches a throw per effect, so a
performer that throws is reported and the step's other effects still run, in order; the host decides where the report
goes. `BrowserHost.mount` builds the runtime and starts it. `Live.host render` is the browser host over the live DOM,
with `Date.now()` as the clock and a seed from `crypto.getRandomValues`.

**The continuation's work check repeats the React adapter's `Scheduler`.** It was kept as a second copy for three
reasons:

- The two packages are siblings with no dependency between them (D29).
- The React mount replaces `Schedule` with its own, so in a React application only one runs.
- The check's proper home is the runtime: a continuation that opens a drain only when the queue holds work. That
  changes `Runtime.fs`, which is held to the step machine's model, and it is not this phase's change.

If a third host needs the check, the runtime takes it (the rule of three), and both copies go.

### D30.8 — Fable only where it touches the DOM

`Kinds.fs`, `Performers.fs` and `BrowserHost` touch no DOM: they compile, and are tested, on .NET and under Fable.
`Live` is the only code that touches the DOM. It compiles on .NET because it is inline over Fable's emit, and calling
it there fails, since .NET has no DOM. So it is Fable-only by use, not by a compile symbol. `STABILITY.md` records the
split.

**Considered: `Live` under `#if FABLE_COMPILER`.** Lost: an application module shared by a .NET server and a Fable
client, whose browser entry point calls `Live`, would not compile on .NET. The React adapter's `Live` made the same
choice (D29.2).

### D30.9 — The laws, the stand-in, and what was not run in a real browser

`tests/Fuaran.MVU.Browser.Tests/BrowserLaws.fs` holds twenty laws on .NET and under Fable on Node, and one more under
Fable only. They cover:

- every kind registered once, named by the vocabulary's discriminator, with the classes and shapes of D30.2;
- the invocations' arguments and destinations;
- the standard effects as values under `Fuaran.MVU.Testing`'s scripted interpreter, embedded as one case of an
  application's effect type;
- `embed`'s routing and its kinds;
- each performer against the stand-in, and each answer with its author;
- the repeating timer started and stopped by the diff;
- a kind the gate refuses for the author, outside the author's registry, or not registered by the interpreter,
  performing nothing;
- the host's queue, a yielded drain's continuation run and skipped, and a throwing performer reported with the step's
  other effects in order;
- under Fable only, the live binding against stubbed globals.

Two probes each put one line back: `Navigate` registered as `writes`, and the `javascript:` refusal removed. They
failed the three laws they should (the class table, the gate's refusal by class, the throwing performer).

**Not run in a real browser, and not shown by any law here:**

- the live binding against a real DOM (the Fable-only law shows only that the emitted calls reach stubbed globals with
  their arguments in place);
- the clipboard's permission prompt and its promise;
- `FileReader` on a real selected file;
- real timer timing;
- `window.open`'s handling of `noopener,noreferrer`;
- a download's save prompt;
- the print dialogue.

### D30.10 — The Core pin moves to 0.44.1, and the premises checked at take

`Fuaran.ClientEffects` 0.1.0 references `Fuaran.Core.Wire` 0.44.1, and this repository pinned Core at 0.43.0. The
browser package's closure would therefore have mixed Wire 0.44.1 with Function, Ops, Tree and OpStream 0.43.0, which
were compiled against Wire 0.43.0. Wire's `Json.fs` changed substantially between the two. The one property,
`FuaranCoreVersion`, moved to 0.44.1, so the closure holds one Core version.

- The whole existing suite passed on 0.44.1: the Expecto host, the React laws, and the gate and session laws.
- The two Core theorem files the ladder inherits are byte-identical at v0.44.1: `git diff v0.43.0 v0.44.1` over
  `proofs/Capability.fst` and `proofs/Chain.fst` is empty. So `core-join-is-max` and `session-chain-inherited` stand as
  they state, at v0.43.0.
- The proof kit's pin (`proofs/proofs-kit.json`, 0.43.0) is a separate pin, and is unchanged.

**Premises checked at take:**

- **`Fuaran.ClientEffects` 0.1.0 restores from nuget.org.** It held.
- **The runtime already reports a throwing performer and goes on with the next effect.** It held: `Runtime.perform`
  catches per effect. The host adds only where the report goes.
- **A continuation on an empty queue renders again.** It held, as D29.9 found, so the host checks for work.
- **The design's "the token is unnecessary off the wire".** This held for routing: the runtime's reply routes the
  answer. It did not hold for telling two confirmations apart, so the token rides back in the answer (D30.4).

## D31 — The public repository is a fresh cut without the prototype (2026-11-22)

D1 kept the repository private at its cut because the design prototype under `spike/` carried ports of existing
application code, and D4 said the public repository would be a fresh history that never contained them. This
repository is that cut: one commit of the library, its tests, its proofs and its documents as they stood after
Phase 719, with `spike/` left out rather than rewritten. The prototype was evidence for the design, not part of the
implementation; no package was built from it, and the earlier history that holds it is archived privately.

What changes with it:

1. **The gate no longer runs the prototype's scripts.** `run.ps1`'s test stage ran each `spike/*.fsx` with `dotnet
   fsi` and checked that one of them failed to compile; that step is gone, and the format stage checks `src/` and
   `tests/` only. Every law, differential and proof the library is held to is unchanged.
2. **Earlier entries still name `spike/` files.** D1, D4, D6, D19, D21, D23, D24 and D26 cite the prototype or its
   scripts as the evidence for a finding. Those citations are kept as written: they record where the evidence was when the decision was made, and
   the finding each one supports is carried by the tests and the proofs in this repository.
3. **Publication is a `v*` tag.** `.github/workflows/publish-packages.yml` gates the tagged commit (with the proof
   leg, which needs the prover, run in the release's local gate instead), packs the six packages at the one
   `<Version>`, and pushes them to nuget.org through Trusted Publishing.

## D32 — The view's dispatch is one function value per mount, in every configuration (2026-11-25)

`Mounted` documents the dispatch a view is handed as the mount's one dispatch, and a view may rely on that: it may key
a memo, an effect's dependencies or a handler cache on the dispatch's identity. In 0.1.0 the mount bound it as a local
function, used once, inside the function the root calls per render. On .NET that is one closure for the mount's life,
and so it is in a Debug transpile. A Release transpile by Fable 5 inlined the function at its one use, so the root
built a new dispatch on every render, and a view keyed on it ran again on every render. A consumer found it in the
0.1.0 package's `Mount.fs.js`.

The mount now makes the dispatch once and holds it in a reference cell, and each render reads the cell. That is a
guarantee of the language, not of one compiler's choices: a cell's contents are read where they are used, never
substituted, so neither compiler may rebuild the function at a render. The other function values React or a view
keys on were checked in the Release transpile and were already one object each: the store's `Subscribe`,
`GetSnapshot` and `GetServerSnapshot` are fields set in its constructor and answered by its getters; the root
component `StoreRoot.root` is a module value; the root's props, `Render` among them, are built once, at the first
publish; the hot-reload `dispose` that `forget` compares by reference is one binding used at two sites (the hot-reload
law holds it, in Debug, the only configuration that carries hot reload). `Mounted.Dispatch` is a method, not a value:
its identity is promised nowhere.

The law `the view is handed one dispatch, the same function value on every render` renders three times and requires
the identical dispatch each time. The fable stage now runs the React laws transpiled in Release as well as in Debug,
because the defect shows only in Release: the law passed against the 0.1.0 mount in Debug and on .NET, and failed in
Release.

Two alternatives lost. **A field on `RootProps` carrying the dispatch** would have held it as surely, but a record
gaining a field is a breaking change to a released surface, and the cell needs no surface. **A `let mutable` binding**
is read, not substituted, for the same reason a cell is, but it reads as a value that changes, and this one never does.

## D33 — The Core pin moves to 0.46.0, and the release it takes is breaking (2026-12-01)

A downstream consumer raised to `Fuaran.Core` 0.46.0 found its restore graphs still holding Core 0.44.1, pulled in by
`Fuaran.MVU` 0.1.1's floor on `Fuaran.Core.AiSurface` and `Fuaran.Core.Function`. Two Core versions in one graph is
the state D30.10 removed from this repository's own closure, met again one level up. The one property,
`FuaranCoreVersion`, moves to 0.46.0, and the six packages release at 0.2.0.

1. **The measurement, taken before any change.** With the pin raised and nothing else moved, the solution built with
   no error and no warning, and every test passed: the Expecto host (200), the React laws and their negative build,
   and the browser laws on .NET, and the kernel's laws, the differential, the runtime, gate and session laws, the
   React laws (Debug and Release) and the browser laws under Node. Every project's restore graph holds nine Core
   packages, each at 0.46.0. So the raise needs no source change, and none was made.
2. **The one Core change that reaches the gate is inert here.** Core 0.45.0 keys a capability invocation's arguments
   by qualified hole name where it keyed them by address (Core's Phase 712). `Gate.capabilityOf` names each of its two
   holes as its address, `args` and `destination`, and `Gate.bindings` binds by that one string, so a name and an
   address are the same key and the gate decides as it did. The gate laws on both hosts hold it.
3. **The inherited proofs still stand as stated.** `core-join-is-max` cites `join_is_max`,
   `policy_join_monotone_in_context` and `with_gate_tightens_in_context` in Core's `proofs/Capability.fst` at
   v0.43.0. That file moved between v0.44.1 and v0.46.0 (the same Phase 712, over the capability and invocation
   models), but the passage from the decision type through the third lemma is byte-identical at v0.43.0 and v0.46.0,
   and the lemmas are parametric over the capability and the invocation. `session-chain-inherited` cites
   `proofs/Chain.fst`, unchanged between v0.44.1 and v0.46.0. Both rows keep their v0.43.0 citation, which is still
   true. The proof kit's pin (`proofs/proofs-kit.json`, 0.43.0) is a separate pin, and is unchanged.
4. **The class is breaking, though no signature moved.** The surface guard renders four of the six packages
   identically to their published 0.1.1 (or, for the browser package, 0.1.0) assemblies, and the other two have no
   source change. But `Fuaran.MVU` and `Fuaran.MVU.Session` name Core's types in their own surface, and Core 0.45.0
   and 0.46.0 are each breaking. A consumer that takes this release takes a breaking Core with it, whether it wanted
   one or not, and on the `0.x` line that is the definition of a breaking change to this repository's contract. A
   patch would have let a consumer's floating patch range pull a breaking Core into a graph that had not asked for
   one. So the version advances the minor, 0.1.1 to 0.2.0, one version for all six packages.
5. **`Fuaran.ClientEffects` is not raised.** It is its own repository's, at 0.1.0, and references
   `Fuaran.Core.Wire` 0.44.1 as a floor. The browser package's closure reaches Wire 0.46.0 through `Fuaran.MVU`'s Core
   references, and a restore takes the higher floor, so the graph still holds one Core version. A later release of the
   vocabulary that raises its own floor moves `FuaranClientEffectsVersion`, not this property.

**Premises checked at take:** `<Version>` was 0.1.1 with `v0.1.1` tagged and nuget.org serving it, so 0.1.1 was a
released contract and could not be ridden; it held. `FuaranCoreVersion` was 0.44.1, one property for every Core package
pinned; it held. Every Core package pinned restores from nuget.org at 0.46.0; it held.

## D34 — The approver's ceiling, a fixed-time commitment check, the kernel's ceilings and the runtime's bounds (2026-12-07)

A security review of the runtime found four places where a value a host or a caller supplies could carry the runtime
past what it promises. Phase 778 pins each red, then closes it. Each decision records the alternative that lost.

### D34.1 — A grant is decided under the approver's registry as well as the author's

D27.3 says Core's approval "reads the approver's ceiling", and `Runtime.Approve`'s documentation says so too. It did
not: `Proposals.approveGuardedIn` decides through the registry it is handed, and `Gate.decideFor` handed it the
AUTHOR's. Core reads the domain policy for the approver (`Gate.Policy`, through `acting`) and refuses an approver who is
the author, and nothing else of the approver: an approver whose own registry refuses a kind — a foreign source whose
registry holds no kind, a principal restricted from a class — could approve a step of that kind. The gate law and the
differential, with approvers drawn from every principal, were red on the tree before the change.

`Gate.decideUnder` (and so `Gate.decide`) now reads the approver's registry as one more ceiling whenever a grant is
presented: the step is decided through it by the same `decideFor`, so Core lifts its needs-approval for exactly the
step, as it does the author's, and its denial refuses the approval, its message prefixed
`Gate.ApproverCeilingRefuses`. The author's decision comes first in the join, so a denial both share (the policy, the
grant's expiry or generation, a self-approval) is reported as before. This is D27.10's construction with one more
principal, so the model needs no new theorem: the differential compares an approval by any principal with
`Authority.two_ceilings` over the author's and the approver's restrictions, and agrees.

Three alternatives lost. **The approver must be allowed the step unsupervised** (its registry decided with no grant)
would make every approval impossible under a host gate that asks approval of every principal, which is a legitimate
host's configuration. **A new `Refusal` case for the approver's denial** would widen the runtime's refusal type for a
denial the gate already types by its message, and every host's exhaustive match with it. **Reading the approver inside
`decideFor`** would change what that function means — one principal's registry — for every caller that composes it.

**A principal who would need approval to take a step cannot be the one who approves it** (Phase 900). This record
first left open whether an approver whose own registry only ASKS approval of a class, an agent under `ApprovalFor`,
may approve another principal's step of that class. It could, because the grant lifts the approver's needs-approval
as it lifts the author's: two agents supervised for one class could approve each other's steps of it, and of the
approvers whose registries only ask, the author alone was refused. The rule closes that. When a grant is presented,
the approver's OWN restrictions are read once more, with no grant in hand and the approver as the actor. If they ask
approval for any invocation of the step, the approval is refused, the message prefixed `Gate.ApproverCeilingRefuses`.

- **The approver's own** is everything `Gate.Restrictions` returns for it: `ApprovalFor`, and a `Gated` gate that
  answers needs-approval. `Only` and `Refusing` never ask; they refuse already.
- **An ask from a gate on `Gate.Host`, or from the domain's `Policy`, is not the approver's own.** The grant lifts
  those as it did, so a host gate that asks approval of every principal still has approvers. That is the
  configuration the first alternative above would have broken, and why this rule reads the restrictions alone and not
  the approver's whole registry.
- **Each restriction is read alone, not through the registry's join.** The join reports a denial over an ask, so a
  `Gated` restriction that refuses an ungranted step and admits a granted one would hide an `ApprovalFor` beside it.
- **The author's decision still comes first in the join**, and a denial of the approver's registry before its ask, so
  each denial already given is reported as before. Further ceilings are decided as they were: the rule is about who
  approves, not about whose authority the step runs under.

There is no setting: a host that wants agents to approve each other's steps does not put them under `ApprovalFor` for
the class. A host that puts `ApprovalFor` on every principal, its human approvers included, leaves no one able to
approve, and asks through a host gate instead. No `Refusal` case is added, for the reason above. The model needs no
change: the approver's own verdict is `Authority.decide_step`, which presents no grant, over the approver's
restrictions with a host gate and a policy that permit, and the differential refuses an approval where that is
`Parked`, for approvers drawn from every principal.

### D34.2 — A commitment is compared as bytes, in fixed time, on both hosts

`Commitment.opens` compared the recomputed commitment with the presented one as strings. Ordinal string equality stops
at the first difference: a probe on .NET measured a difference at the last of 64 characters slower than one at the
first in seven rounds of seven (by 2 to 7 ns a comparison), which is the position-dependent timing a fixed-time check
exists to remove. A host that opens commitments for a caller who chooses them would leak, byte by byte, the commitment
to a guessed value.

`opens` now decodes the presented commitment as `take` writes it (64 lowercase hexadecimal characters; anything else
does not open, as before) and compares its 32 bytes with the recomputed MAC in fixed time: on .NET by
`CryptographicOperations.FixedTimeEquals`; under Fable, which has no such primitive, by reading every byte and
accumulating the differences with no early exit. The split is a `#if FABLE_COMPILER` in `Commitment.fs`, and is the
reason that file is conditional. The decoding reads only the presented commitment, never the key or the value, so its
timing tells a caller nothing the caller did not send.

The alternative, **the accumulating loop on both hosts**, lost: on .NET the platform's primitive is the one whose
fixed time is a promise the runtime keeps against the JIT, and a hand loop has no such promise.

### D34.3 — The kernel's queues refuse a capacity above 2^30

The models (`proofs/FixedRing.fst`, `proofs/Drain.fst`) are over unbounded integers; the code's are 32-bit. Which
arithmetic can overflow, for a capacity the code accepts:

- `FixedRing`: `cap + 1` slots, at a capacity of `Int32.MaxValue`, wraps negative, and the ring fails inside the
  allocation with a message about something else. `succ` never overflows (`i < items.Length`), and `Count`'s
  `wix + items.Length - rix` wraps only past 2^30 slots and wraps back to the right answer.
- `DrainBuffer`: `live * 2` wraps when 2^30 items are live, and `items.Length * 2` when the array is 2^30 slots. A
  probe filled a buffer of 2^30 one-byte slots and pushed once more: the compaction test read the wrapped product as
  room, and the push failed with `IndexOutOfRangeException` (it changed nothing, but it named nothing either).

So each is bounded rather than checked: `MaximumCapacity` is 2^30, a capacity above it is refused when the queue is
made (`ArgumentException`, naming the ceiling) before anything is allocated, and the drain buffer grows by doubling
only while the doubled array is within the ceiling, refusing (`InvalidOperationException`) a push that would need a
longer one, before anything moves. Its compaction test is written `live <= items.Length - live`, the same inequality as
the model's without the product. Below the ceiling nothing these classes compute can overflow, so no checked
arithmetic is added; wherever the code answers it answers as its model does, and a refusal at the ceiling is outside
every theorem, which each model's header now says. The extraction does not move. fuaran-core#717 will replace the ring
with a proved array ring; this change is kept to the bound.

The alternative, **checked arithmetic throughout**, lost: below the bound it can never fire, and above it the error it
raises names an overflow rather than the bound.

**Amended 2026-12-13 (fuaran-core#831):** `DrainBuffer.Push` now returns `bool` (`false` at the ceiling when every slot
is live, leaving the buffer unchanged), matching `FixedRing.Push` instead of throwing `InvalidOperationException`, and
`Queue.push` in `Fuaran.MVU` forwards that refusal so the runtime answers `Error QueueFull` and
`EnvelopeNotAccepted(QueueFull, _, _)` rather than failing with a host exception (`Take` on an empty buffer stays a
caller's defect). Growth when `capacity < ceiling` and `capacity * 2 > ceiling` now clamps to `ceiling` instead of
refusing early, and at `capacity = ceiling` with `live < ceiling` (`read > 0`) compacts in place so the buffer still
admits up to `ceiling` items. To reach the ceiling in tests without allocating `2^30` slots, the growth decision is
extracted into the pure `DrainGrowth.decide` function (tested directly against `MaximumCapacity` = `2^30` and
non-power-of-two capacities such as `100` and `600_000_000`) AND `DrainBuffer` adds a `(capacity, ceiling)` constructor
(bounded to `MinimumCapacity .. MaximumCapacity`, defaulting `ceiling` to `MaximumCapacity`) so `DrainBuffer` laws
and runtime dispatch laws exercise real clamping and ceiling refusal end to end. `BrowserHost` (`Host.fs`) uses
`Queue.growing 16` and `Queue.isEmpty` and delegates pushes to `Runtime`, so it needs no change (`BrowserHost.describe`
silences `QueueFull` as an acceptance refusal per D30.7). `proofs/Drain.fst` models unbounded integers and cannot state a
refusal at the ceiling, so its header comment states the `bool` refusal and the model/extraction stay unchanged; the
`0.3.1` draft slot promotes to `0.4.0` (breaking).

### D34.4 — The runtime's drain bound, parked steps and refusals are bounded by its fuel

Three of the runtime's quantities had no bound a host could rely on:

1. **`Fuel.Drain` below one.** The drain yields as soon as it has processed `Fuel.Drain` steps, so at zero or less it
   yields before processing any, and schedules itself again. Through a scheduler that runs the continuation at once —
   `Host.create`'s default — that is a recursion with no end (the law counted 50 re-entries before stopping it);
   through a deferred one it is a livelock that never drains (50 continuations, 51 yields, nothing processed). The
   runtime is now refused when it is made, naming `Fuel.Drain`: there is no meaning of "process at most none" that a
   host could want.
2. **Parked steps.** Every step needing approval parked, and nothing bounded how many waited. `Fuel.Parked` (default
   256) bounds them: a step that would park beyond it is REFUSED — denied, reported and recorded as any refusal, so the
   component may be told — and the steps already waiting stay as they are. Dropping the oldest instead would cancel a
   step an approver may be reading; refusing the newest fails closed, and a resolved step makes room. A bound of zero
   or less parks nothing.
3. **Refusals held.** `Runtime.Refusals` held every refusal ever made. It is now the kernel's ring at `Fuel.Refusals`
   (default 1,024), the oldest dropped first and counted in `Runtime.RefusalsDropped`, as the step log is (D28.12),
   through the same two helpers; every refusal still reaches the host's reports. A bound of zero or less keeps none.

`Fuel` gains `Parked` and `Refusals`, which is a breaking change to a record (a full literal stops compiling); every
host in this repository builds its fuel from `Fuel.defaults`, which carries both. The step machine's model
(`proofs/StepMachine.fst`) parks without a bound; at the defaults no rule test or differential reaches the bound, and a
refusal at it is outside that model, as a refused acceptance is.

**Premises checked at take**, at 65fde0b: the approver's registry was never read (held, red); the comparison was
string equality (held), and the file is compiled by Fable too (sharpened: the fix is conditional); `FixedRing` and
`DrainBuffer` are the kernel's, not the runtime's (sharpened), and the overflows above are the reachable ones; a drain
bound below one is both a recursion and a livelock, by the scheduler (decided by test); `refusals` and `parked` were
unbounded (held, red).

## D35 — The kind's replies are enforced, a performer is handed its placement, and the oracle's FSharp.Core is held (2026-12-07)

An effect kind declared the message kinds its performers may hand over (`EffectKind.Replies`), and nothing read the
declaration; a performer was handed nothing about the step it served, so a performer that needed a stable identity for
an effect counted steps itself, and that count did not survive a restore. Phase 789 closes both, and holds the proof
oracle's FSharp.Core to the version the packages ship. Each decision records the alternative that lost.

### D35.1 — A performer names each message's kind, and the runtime refuses one its kind does not declare

The check sits where a message enters the runtime, at acceptance, so it is made once for every performer. To make it
the runtime needs the message's kind, and the application's message type is the host's, often wrapping a child's:
an interpreter-level function from message to kind cannot see through the wrapper to the kind a performer meant. So the
performer names it: `Deliver<'msg> = string -> 'msg -> unit`, the message kind first, is what `Performance.Reply` and
`Started.Start` are handed. A message whose kind the effect kind's `Replies` does not name is refused as
`NotAccepted.ReplyUndeclared(kind, reply)`, reported through the host's `EnvelopeNotAccepted` and never dispatched; it
is checked after termination and revocation, so a revoked instance is refused as revoked whatever it names.

The check covers a resource's events as well as a call's answers: a declaration enforced for one and not the other
would be half a rule, and a performer library that checks its own replies can then drop its check for both. A refused
answer spends the effect's one answer, as an accepted one does: a performer that answered wrongly does not get a second
attempt at the same effect, and the step's record stays the one the runtime saw. A refused event leaves the instance
live, since a stream's next event may be well-formed. An empty `Replies` declares no answer at all, so a kind that
answered while declaring nothing — `AfterPaint`'s, until now — declares the kind it hands over.

The alternatives that lost: **a function from message to kind on the interpreter**, for the wrapper above; **checking
in each performer**, which is the duplication the declaration exists to remove; and **reporting without refusing**,
which leaves the declaration advisory.

### D35.2 — A performer is handed its step's sequence number and its effect's position

`Handled.Perform` takes a `Placement = { Sequence: int64; Position: int }`: the sequence number of the step that
emitted the effect, and the effect's position in that step's emission order (the order a chain's effects are handed
over, D26). The pair identifies an effect within a session, and an answer names it: it is accepted with
`Source.Answer(kind, Position)` and `Sequence` as its cause, so the record of an answer points at its effect. A
performer that keys idempotency on the placement needs no count of its own. A performer's signature is part of the
contract, so the change is breaking and rides the 0.3.0 draft, which already carries that class.

The alternative, **handing a performer an opaque id**, lost: the runtime already holds both numbers, an answer already
records the position, and an opaque id would need its own record to survive a restore.

### D35.3 — A restore hands an effect sent again the placement it was first emitted under

A restore sends an idempotent effect again (D28). It now hands that effect the placement the log recorded for it — the
step that emitted it and its position — not the placement of the boot that sends it again: `Runtime.Resume` takes
`ResumedStep.Again(placement, effect)` beside `ResumedStep.Fresh step`, and the boot's own effects are placed as any
boot's are. The replay keeps a re-sent effect outstanding under its first key, so a restore of a restored log hands it
the same placement again. The boot's order of steps is kept as the log gives it, because the chain records a boot's
effects first, in order, and the follow-ups depend on the steps' positions.

### D35.4 — Neither property is on the proved rung

`proofs/StepMachine.fst` has no performer, no reply delivery, no message kinds and no reply tokens: a step's effects
are handed over as values and an answer arrives as an envelope like any other. The refusal and the placement are
therefore tested (the ladder's `runtime-replies-and-placement` and `session-restore-keeps-placement`, on both hosts)
and named in `step-machine-boundary`; the model is not extended, since modelling performers would add a layer it was
cut without, for two properties the rule tests state directly.

### D35.5 — The oracle's FSharp.Core is held to the packages' pin; the Core floor is not floated

The proof oracle project takes its FSharp.Core from the SDK unless told otherwise, and so does the test host that
references it, which has no FSharp.Core reference of its own. Under a simulated newer SDK (`FSCorePackageVersion`
10.1.404) both floated, and restore and build both passed with no downgrade warning: nothing refused it. The oracle now
takes `FSharpCoreImplicitPackageVersion` from the repository's `FSharpCoreVersion`, the same property
`Directory.Packages.props` pins for the packages, so the differential runs on the FSharp.Core the packages ship; a test
reads the test host's FSharp.Core and compares it with the pin, and is red when the oracle's line is removed under the
newer SDK. The oracle is not packable.

The phase also asked that a consumer on a newer Core be able to hold one Core version without pinning the AI surface
itself. Both mechanisms offered were measured and refused. `Fuaran.MVU`'s gate uses `Proposals` and
`StateAwareGuardedWitness` from `Fuaran.Core.AiSurface`, which the package must therefore reference. A dependency range
with an open ceiling does not help: a library packed with `[0.46.0, 1.0.0)` on the AI surface, consumed beside a newer
Core function package, resolved the AI surface at the range's floor, 0.46.0, because restore takes the lowest version a
range admits. The remedy is to raise `FuaranCoreVersion` itself, which D35.6 does.

Each package's Fable sources are packed under `fable/`, written with forward slashes, so a package built on one system
lists the same entries as one built on another; a package test reads each package's entries.

**Premises checked at take**, at 910348d: `Replies` was declared and read nowhere (held); a performer was handed
nothing (held); the oracle's FSharp.Core floats with the SDK (held for the oracle; sharpened: the test host floats with
it and nothing warns); the AI surface is used by the gate (held), so it cannot be dropped, and a floating floor does not
lift it (refuted by measurement).

### D35.6 — The Core pin moves to 0.47.1

The measurement in D35.5 leaves one route to a consumer on a newer Core holding one Core version: raise the pin. So
`FuaranCoreVersion` moves from 0.46.0 to 0.47.1, the newest Core on nuget.org and the version the RPC packages are on.
No source file changed. Between v0.46.0 and v0.47.1 Core's source changes are in its column, conformance-vector,
interface-definition, content-address and text-profile code, and its public-surface baselines moved for the column
package alone; the build, every law and the differential pass on 0.47.1 unchanged. The two Core proof
files the ladder cites at v0.43.0 (`proofs/Capability.fst` and `proofs/Chain.fst`) did not change between v0.46.0 and
v0.47.1, so both rows keep their citation, as D33 kept them. Every nuspec that names a Core package names it at 0.47.1,
and every restore graph in the repository holds Core at that one version; the package test that reads the nuspecs
holds each Core dependency to the property.

The raise fixes the version for a consumer on 0.47.1 only. A dependency's version is a floor, so a consumer on a
later Core that does not pin `Fuaran.Core.AiSurface` and `Fuaran.Core.Function` itself is still handed 0.47.1 through
this package. Keeping one Core version on a moving Core therefore means raising this property with each Core release
a consumer takes, which is the version rule's cohort raise; an open range would not do it (D35.5).

## D36 — The remote session: an event channel, a stamped principal and the kernel's ring (2026-12-12)

Phase 851 adds a seventh package, `Fuaran.MVU.Remote`: a runtime run on a server for a view shown elsewhere, a
browser say. The client sends events and the server sends what changed. A naive generic version would be weaker
than a host that checks what a client names before it acts, so six properties are requirements of the package, not
options: the client sends an event and never a message, which the host's resolver turns into messages against the
view the server last sent; the server stamps the principal from the connection, and an anonymous connection is
refused unless the channel admits one; event sequence numbers strictly increase, and a repeat is refused; a resync
resends what the view needs and never an effect, and a client effect is delivered once and acknowledged; the event
call is never batched; and each connection has a bounded queue that refuses, and the client is told. Each decision
records the alternative that lost.

### D36.1 — The premise: the kernel and the runtime are enough, and nothing here was a remote session

At `0c3be64` the repository held six packages (the kernel, the runtime, the session log, the testing library, the
React adapter and the browser package) and none of them carried a remote session. The runtime's present surface is
enough to build one, and nothing in the kernel or the runtime changed: `Host.Queue` takes `Queue.Bounded` over a
`FixedRing` the session owns; `Runtime.Dispatch(msg, author)` takes the principal and answers
`NotAccepted.QueueFull` when the ring is full; `Host.Render` is handed every view the runtime renders;
`Runtime.Terminate` ends it; `Host.Fuel` is the host's. No renderer adapter and no bridge to another placement is
needed: the view's lowering to a frame body is the host's (`Remote.Baseline`, `Remote.Patch`).

### D36.2 — The channel: one call and one stream, generic in the frame body

The call carries `Call<'event> = { Sequence; Applied; Request }`: its sequence number, the number of the last view
frame the client applied, and what it asks, `Request.Event` of the host's own event type, `Request.Acknowledge` of
client effect ids, or `Request.Resync`. The stream carries `Frame<'body>`: `Patch` and `Baseline` (view frames,
numbered from one), `Effect` (a client effect and its id) and `Refused` (a call's sequence number and why). `'body`
is the host's own type, used for views and effects alike: it is the host's wire form, which this package never
reads.

Two alternatives lost. **An acknowledgement and a resync as methods of their own** would make the channel three
calls with one ordering obligation between them; as requests of the one call they are sequenced like events and a
replayed one is refused like one. **A second type parameter for an effect's body** would make the host name two wire
forms where it has one.

### D36.3 — The principal is the connection's, and the resolver neither sees nor returns one

`Session.Open(channel, connection, remote)` takes the principal the server authenticated the connection as, or
`None`. A connection with none is refused as `Refusal.Anonymous` unless the channel admits one: `Channel.Anonymous`
is the principal an anonymous connection is stamped with, and `None`, the default (`Channel.named`), refuses it.
Every message the session dispatches carries that principal and no other; no function in the package takes a
principal from a call. The resolver is `'view -> 'event -> Result<'msg list, string>`: it is handed no principal and
returns none, and the gate, which decides by author, is where authority is judged.

A call's sequence number is spent before the resolver runs, so a call that is refused, rejected or that throws in
the resolver cannot be sent again. A number not above the last accepted is refused as
`Refusal.OutOfSequence last`, whether it repeats one or is lower. The alternative, **handing the resolver the
principal**, lost: a resolver that reads it is a second place authority is decided, and one that could return it is
a way to set it from the wire.

### D36.4 — Never batched: the channel's methods as the data a binding reads

The RPC specification's contract method has a member `alone`: a caller never batches such a call. That member is
the form a binding of this channel reads. Core's `IdlMethod` at the pinned 0.47.1 has no member for it (a slot for a
profile's own method members is fuaran-core#814, unreleased), so the package states its two methods as
data: `ChannelMethod = { Id; Shape; Alone }`, `Channel.event` (`event`, a call, `Alone = true`), `Channel.frames`
(`frames`, a stream, opened once per connection, `Alone = true`) and `Channel.methods`. A test fails when the event
call is not alone.

The alternative, **referencing `Fuaran.Core.Idl` and stating the channel as an `IdlContract`**, lost: at the pin it
cannot carry `alone`, and the frame body is the host's type, which the package cannot name there. The binding,
a later phase, lowers this declaration into a contract when Core carries the slot.

### D36.5 — The .NET threads question: the host serialises, with a check a host can turn on

D26.2's amendment left the .NET lock wrapper to be designed with this host. The package ships **no lock wrapper**.
It states D26.2's premise, that the host serialises every call into the runtime, and offers a check:
`Remote.Threads = Threads.Checked` makes every call into the session (`Run`, `Receive`, `Effect`, `Close`) and the
session's render hook, which the runtime calls from inside every drain, check that no other thread is inside the
session. A second thread is refused with an `InvalidOperationException` naming both threads, and changes nothing; a
call on the thread already inside is re-entry and is admitted. The check is of overlap, not of thread identity: a
host that serialises through a mailbox may run consecutive calls on different threads, and that is serialised.
`Threads.Serialised`, the default, creates no check, and each member calls straight through: a host that
serialises pays nothing for the answer. Under Fable, with one thread, the check is compiled out.

A lock wrapper lost for three reasons. The boundary at which a .NET host's threads meet the runtime includes the
emitters and reply callbacks the runtime hands to the interpreter, which this package does not own, so a lock
around the session's members would cover part of the boundary and read as covering all of it. A re-entrant lock held
by a performer that waits on work needing the lock deadlocks (D26.2's table already says a performer must not). And
the first host this package serves serialises through a single-threaded mailbox, where a lock is pure cost. A host
that does run the runtime on free threads holds one lock around every call, as D26.2's table says, and can turn the
check on to find a call that escaped it. The check covers the session's members and its render hook, and not a call
the host makes on the runtime directly.

### D36.6 — A resync resends view frames or a baseline; a client effect is delivered at most once

The session holds the last `Remote.History` view frames in the kernel's fixed ring, the oldest dropped first. A
resync from frame `n` sends every view frame after `n` when all of them are held, one `Frame.Baseline` of the
current view under the current frame's number otherwise, and nothing when `n` is the current frame. A client effect
is neither held as a frame nor numbered as one, so no resync can send it.

`Session.Effect(body)` sends a client effect once, as `Frame.Effect(id, body)`, ids from one, and holds it until it
is acknowledged: an acknowledgement retires it and tells the host (`Notice.Acknowledged`), which is where a performer
answers its runtime. An effect never acknowledged is never sent again. It stays pending until more than
`Remote.Pending` effects are pending, when the oldest is retired, or until the session closes; either way the host is
told (`Notice.Unacknowledged`) and decides what that means for its runtime, an interruption, say. Delivery is at most
once. The alternative, **resending an unacknowledged effect at a resync**, lost: the client may have performed it and
lost only the acknowledgement, and a navigation or a download performed twice is the failure the requirement exists
to prevent.

### D36.7 — The queue is the kernel's ring by construction, and a refusal is a frame

`Session.Run(component, interpreter, host, flags)` builds the runtime itself, on the host's own `Host` with its
`Queue` the session's `FixedRing` of `Remote.Capacity`, and its `Render` sending each view as a frame before the
host's render sees it. A host cannot hand the session's runtime another queue. An event's messages are dispatched in
order; the first the runtime refuses stops the event, and the call is refused with a frame:
`Refusal.QueueFull accepted` names how many of the event's messages were accepted before the ring was full, and
`Refusal.NotAccepted(accepted, why)` any other refusal of the runtime's. The host is sent the same refusal as a
notice.

The alternative, **counting room for every message before dispatching any**, lost: the drain the first dispatch
opens can put host-authored messages and performers' answers into the same ring, so the room counted before is not
the room after, and the refusal would be a guess.

### D36.8 — The version: additive, on the 0.3.1 draft

A new package changes no existing package's surface, so the change is additive and rides the untagged 0.3.1 draft:
on the `0.x` line only a breaking change advances the minor, and 0.3.1 is already ahead of every tag. The draft's
class moves from a fix to additive. The publish workflow packs the seventh package by name; the publishing policy on
nuget.org names its package ids, so the new id is added to it before the tag that first publishes it.

### D36.9 — Tested on .NET; Fable not claimed

`tests/Fuaran.MVU.Tests/RemoteTests.fs` holds nine cases over the six requirements and the threads check, each over the shipped session and runtime,
each seen red once with its requirement removed; the package test asserts the seventh package and that it depends
on nothing outside the kernel, the runtime and Core. The sources are written to compile under Fable and are packed
under `fable/` as every package's are, but no Fable leg compiles them in this phase: that the package runs under
Fable is not claimed.

**Premises checked**, at `0c3be64`: no package carried a remote session (held); the kernel's queue, fuel, principal
and runtime surface is enough without a renderer adapter or a placement bridge (held, D36.1); the event call can be
marked never batched in the form a binding reads (sharpened: Core's contract method cannot carry the mark at the
pin, so the package states it as data, D36.4).

## D37 — The erased composition: child manifests, inlined message recovery and incarnation identity (2026-12-13)

Phase 883 (`fuaran-core#883`) adds `src/Fuaran.MVU/Composition.fs` so a host with many children whose
model, message, effect and resource types it does not know can compose them through library code rather
than writing unchecked boxing of its own. `Component.lift` covers children whose types the parent names;
`Composition` covers children addressed by id whose types are erased behind `ChildBody<'flags, 'view>`,
registered through `ChildRegistration` with `ChildManifest`.

### D37.1 — Identity as id, incarnation and value, and the two host divergences

Two probes on .NET 10 and Fable 5.0.0 under Node (captured as the 21 cases of Law 1 in
`tests/Fuaran.MVU.Tests/Shared/CompositionLaws.fs`) establish how erased values compare on the two
hosts:

- **19 of 21 boxed-equality cases agree across hosts.** Named union and record types keep distinct
  runtime identities on both hosts even when two types share identical shapes and fields, and `ResourceDiff.plan`
  keeps or restarts erased descriptions consistently on both hosts when keyed with the child's id.
- **Two cases diverge between .NET and Fable:** `box 1 = box 1.0` is `false` on .NET and `true` under
  Fable, and one generic value instantiated at two type arguments (`EqGeneric<int>.Marker "k"` against
  `EqGeneric<string>.Marker "k"`) is `false` on .NET and `true` under Fable. In addition, a generic
  label-compared effect type (Law 11) compares equal across distinct child message types on both hosts.

Because of those divergences, an erased value is never compared bare: the host's message, effect and
resource cases carry `ChildValue = { Id: string; Incarnation: int; Value: obj }`. Two children or two
incarnations with identical boxed payloads always compare unequal on both hosts, and child effect and
resource types must be unions, records or other non-numeric equality types (enforced with
`when 'ceffect: equality and 'cresource: equality` at erasure).

`ChildrenState` keeps each child's `Incarnation` monotonically increasing across `ChildrenState.drop` and
`ChildrenState.reset` while clearing its model (`Status = Uninitialised`) and keeping its body. A
message carrying an explicit incarnation (`Incarnation > 0`, emitted by `Init`, `Update` follow-ups,
effect answers or resource events) must match a `Ready` slot at that exact incarnation; an answer arriving
for an earlier incarnation after drop or re-initialisation is refused (`UpdateThrew`), never reaching the
new incarnation and never re-initialising a dropped child (Law 15).

### D37.2 — The inlining rule and the Fable warning text

Under Fable 5.0.0, a runtime type test (`:? 'cmsg`) succeeds only when `'cmsg` is concrete at the test.
When a type test reaches `'cmsg` inside a non-inlined generic function, or inside an `inline` function
called through a generic function that is not inlined, Fable emits:

```text
warning FABLE: Cannot type test (evals to false): generic parameters
```

(an error in this repository under `TreatWarningsAsErrors`) and compiles the test to `false`, causing
every message delivery to fail on the Node leg while still passing on .NET. Furthermore, testing `:? 'ceffect`
when `'ceffect` is itself a generic type emits `warning FABLE: Generic args are ignored in type testing`.

**Rule:** `ChildBody.erase` and every public registration wrapper (`ChildBody.eraseEffects`,
`ChildBody.erasePlain`, `ChildRegistration.erase`, `ChildRegistration.eraseEffects`,
`ChildRegistration.erasePlain`, `ChildRegistration.usingHost`, `ChildRegistration.usingHostEffects`) are
`inline` and build the concrete `(fun o -> match o with :? 'cmsg as m -> Some m | _ -> None)` closure at
the concrete call boundary, passing it into `ChildBody.eraseWith`. Every caller between the concrete child
message type and the erase function must likewise be `inline` (or pass the recovery function explicitly
via `ChildBody.eraseWith`). `Effect` and `Resource` unbox within the child's own slot without running
generic type tests.

### D37.3 — Manifests, containment, admission and lifecycle

- **Kinds are fixed at interpreter creation:** `Composition.kinds` collects the host's kinds and every
  registered `ChildManifest.Kinds`. `Composition.interpreter` checks each child effect invocation against
  the emitting child's `Kinds` and `Uses` and maps anything outside the manifest to an unregistered
  kind so `Runtime.fs` refuses the step whole (`Refusal.Unregistered`) with nothing performed (Law 7).
  `Runtime.fs`, `Gate.fs`, `Component.fs` and the kernel are unchanged.
- **Lazy flags and admission:** `Flags` is evaluated from the host's current model at the moment a child
  is initialised (Law 13). `Admit` guards external/unpinned messages (`Incarnation = 0`) and explicit
  `initChild`: a message from outside for an unadmitted child is not delivered and initialises nothing
  (Law 16).
- **Uninitialised policy and contained `Init`:** `UninitialisedPolicy` lets a host choose between
  refusing a message for an uninitialised child (`Refuse`) or initialising then delivering
  (`InitialiseAndDeliver`, only when `Body` is present, Law 12). A throwing `Init` marks only that child
  `Failed` with its error message, emits the host's `OnInitFailed` steps and commits the host's step
  (Law 14); a throw inside a child's `Update` keeps the runtime's existing `UpdateThrew` rule.
- **No proved model:** `Composition.fs` sits above `Component` and `Runtime`, so its claims are laws on
  .NET and Fable/Node (`CompositionLaws.fs` and `PortLaws.fs` `port-c 14` to `19`), not proved kernel
  models.

**Premises checked**, at `b7d3d91`: `<Version>` 0.3.1 is the untagged additive draft above `v0.3.0`
(held); `Samples.fs` held the only erased route in `Shell` and `PortLaws.fs` `port-c 14` to `19` are
pinned by exact name in `proofs.json` (held, sharpened on keeping those case names on `Ladder.fs`); the
21 boxed-equality cases agree in 19 and diverge in `box 1 = box 1.0` and generic type arguments (held);
Fable's non-inlined type-test failure and warning text held, sharpened to keep generic type tests off
`Effect` and `Resource` so generic shared effect types compile with zero warnings.

## D38 — A child's body loaded on demand: loading is linking, through a write-once table (2026-12-13)

Phase 884 (`fuaran-core#884`) lets a host with many children register a child by its manifest alone and fetch the
child's code the first time it is needed, with `update` still a function of its arguments. Phase 883 shipped
`ChildRegistration.manifestOnly`, but nothing could fill it: `Composition.deliver` refused a message for such a child,
and law 12 pins that refusal for a composition without a table.

### D38.1 — Loading is linking, and the answer carries the id only

Loading code is an effect, and a body is a record of functions. Carrying the body in the answering message and
holding it in the model was the alternative; it is declined because a message holding functions cannot be compared,
encoded or logged, and the runtime needs all three of a message (D7: this library never evaluates behaviour carried
as data). So the load kind's performer links the body into a table the host owns, and the message that answers
carries the child's id and nothing else (`ChildLoad`): `Loaded of id`, `LoadFailed of id * reason`, or
`AlreadyLinked of id`.

The table (`ChildTable`) is **write-once**: `Link` adds a body under an id that has none and refuses one that has
(`false`, the table unchanged), and nothing is ever removed or replaced. So the body an id resolves to never changes
once linked, and reading it is reading code, as calling any function is. A refused second body reaches the host as
a message, `AlreadyLinked`, and changes nothing (law 8). A failed load, and a loader that throws, reach it as
`LoadFailed` with the id and the reason (law 9).

**`update` reads a body only for an id the host's own model says is linked.** The table is written by the performer,
outside the step, before the answer is delivered; the model records the link when the answer is received. A step
that read the table for an id the model had not recorded would depend on when a fetch completed, not on the messages.
Reading only recorded ids is what makes the same messages against the same table give the same models and the same
effects (law 10). Its falsifier is in the law: the recorded messages replayed against a table that never held the
bodies are refused at the first answer (`UpdateThrew`), never answered with other code. A replay therefore needs the
bodies it ran against in the table first; a host that keeps a log with children loaded on demand owns that.

`Loaded` and `AlreadyLinked` say the same thing about the table (it holds a body for the id), so both record the link.
That is why the performer answers `AlreadyLinked` straight from the table, without calling the loader, when the id is
already linked, and why an answer for an id the model already records as linked changes nothing.

### D38.2 — Beside Phase 883's composition, not inside it

The link state is held in the host's model (`ChildLinks`, through the host's `Get` and `Set`) and the table beside it
(`Linking`, built by `Linking.create` over a `Composition`). Phase 883's records and unions do not change: the surface
guard reads a field added to a record or a case added to a closed union as breaking, and this phase is additive on
883's surface. So `ChildStatus` does not gain a loading case, `ChildrenState` does not gain a loaded set, and
`CompositionConfig` does not gain a table. 883's `deliver` and `interpreter` are now `deliverWith` and
`interpreterWith` over a body resolver (internal), with the public functions passing the registration's body exactly
as before; `Linking.deliver` and `Linking.interpreter` pass the table's.

A body given at registration is linked when `Linking.create` runs, so a host whose children are all present at start
never loads, and the rest of the contract is the same for both paths. A table that already holds another body under a
registered id is refused at creation.

### D38.3 — One kind, its performer, and the host's choice for a child not yet linked

- **The kind** is `Linking.kind`: `fuaran.mvu/load-child`, a call answered by exactly one `ChildLoad`, determinism
  `Network` (the answer depends on the host's loader), replies `loaded`, `load-failed`, `already-linked`.
  `Linking.interpreter` registers it beside the host's kinds and the manifests', so the interpreter's kinds are still
  fixed when it is created. Its performer is handed the host's loader (`ChildLoader`: an id, and a callback taking
  the body or a reason) and does not know how code is fetched. A load for an id no registration names is refused
  whole as an unregistered kind.
- **The host's choice from Phase 883 holds.** Under `Refuse`, a message for a child that is not initialised is refused
  and nothing is asked for; `Linking.initChild` asks for the body and initialises the child when it is linked. Under
  `InitialiseAndDeliver`, the message is held in the model (`Requested of held`) and the body asked for once; later
  demands join the held messages and ask nothing more. When the body is linked the child is initialised with flags
  read from the host's model at that moment (D37.3) and handed the held messages in order, each with a stamp split
  from the answer's by its position.
- **Delivering the held messages is part of starting the child.** A throw while they are delivered, or a held message
  that is not the child's, fails that child as a throwing `Init` does (`Failed`, the host's `OnInitFailed` steps,
  none of the child's own steps), and the host's step commits with the link recorded. Refusing the whole step instead,
  the runtime's rule for a throw in `update`, would leave the child `Requested` with the same held messages and the
  body in the table, and every later answer would meet the same throw. The rule for a ready child is unchanged.
- **A failed load is retried on demand.** `LoadFailed` records the reason (`LinkFailed`) and drops the held
  messages; the next message or `initChild` for that child asks again. A late failure for an id already linked
  changes nothing.
- **Admission** is read again when the body is linked: a child the host no longer admits is linked and not
  initialised, and its held messages are dropped (D37.3).

No message type gains a function, and nothing in the kernel, `Runtime.fs` or `Gate.fs` changed. As in D37.3, the
claims are laws on .NET and under Fable/Node (`CompositionLaws` laws 8, 9, 10 and the two manifest-only cases, one of
which delivers a message through a body erased at its concrete site and linked through the table), not proved models.

**Premises checked**, at `6e59d48`: `<Version>` 0.4.0 is the untagged draft above `v0.3.0` and already carries the
breaking class (held); Phase 883 gave the body-at-registration path, `manifestOnly` and the not-ready choice (held,
sharpened: `manifestOnly` exists and is refused without a table); laws 8 to 10 were absent and no `CompositionLaws`
case is pinned in `proofs.json`, so no registration outside the law file was needed (held, sharpened); the surface
guard over 883's and this phase's builds reads 55 additions and no removal (held).

## D39 — The browser's address is a resource for its changes and a host read for its first value (2026-12-13)

Phase 886 (`fuaran-core#886`) lets a component read the browser's address when it starts and be told when it changes,
through the loop. The standard kinds could push an address (`PushState`, `Navigate`) and could not observe one, so a
host that routes by the address installed its own `popstate` listener outside the loop, which is the pattern a
resource exists to replace (D30.1). The consumer it was shaped for is a host with many children that routes between
them by the address.

### D39.1 — Changes are a resource; the first value is flags

`StandardResource` gains `Location of label: string` and `StandardAnswer` gains `LocationChanged of href: string`.
While the model lists `Location label`, each `popstate` and `hashchange` arrives as `LocationChanged` with the new
address; when the model stops listing it the runtime's diff stops it, and an event the browser had already queued
for it is refused at acceptance (`Revoked`), as for every resource. Two labels at two keys are two listeners. The
description is a plain union case, so the runtime's diff compares it by structural equality on .NET and under Fable
alike.

**The resource reports changes only.** It emits nothing when it starts. The first value is read by the host with
`Live.href ()` and passed as the component's flags, so `init` has the address before the boot render, with no effect
and no step. **Considered: emitting the current address on start.** Lost: the first value would arrive one step after
boot, so the boot render would have no route, and a resource re-listed under a new key would emit an address that had
not changed.

**A push the component made itself is not reported**, since the component already knows it: `PushState` fires neither
event in a browser, and the resource adds nothing of its own. The resource does not filter what the browser reports,
so a `Navigate` to the same document that changes only the fragment is reported, because the browser fires
`hashchange` for it.

### D39.2 — The kind: a stream that reads, and foreign content

The kind is `fuaran.mvu.browser/Location` (`Standard.LocationKind`): shape `Stream`, class `reads` (it reads state the
model does not hold, as storage and a selected file do, D30.2), no determinism source, and replies `LocationChanged`.
**Its answer is untrusted content** (`Untrusted "location"`): an address is chosen by whoever wrote the link that led
here, so the runtime authors each change `Foreign "location"`, and an application parses it and never trusts it. The
invocation's arguments are the label in canonical text (`{"label":...}`), with a local destination.

### D39.3 — Two `Dom` fields and one `Live` read

`Dom` gains `Href: unit -> string` (the current address) and `ListenLocation: (string -> unit) -> IDisposable` (a
listener for both events, called back with `window.location.href`, whose answer removes both). `Live.dom ()` binds
them to `window.location.href` and `window.addEventListener` / `removeEventListener`; `Live.href ()` is the flags read,
inline as every `Live` function is (D30.5). `IFuaranRuntime`, the kernel and `Runtime.fs` are unchanged.

### D39.4 — The break, and its laws

`StandardResource` and `StandardAnswer` are closed unions that each gain a case, and `Dom` is a record that gains two
fields: the surface guard reads all three as breaking. The line already carries the breaking `0.4.0` draft (D34.3,
Phase 831), so `<Version>` does not move. The migration is one line each: a host that builds a `Dom` by hand supplies
`Href` and `ListenLocation`, and an exhaustive match on `StandardAnswer` or `StandardResource` gains a case.

The laws, against the stand-in on .NET and under Node (`BrowserLaws`): listing the resource starts one listener and
emits no first value; a scripted change delivers `LocationChanged` with the new address, authored as foreign; a push
the component made is not reported; removing the resource from the listing removes the listener; an event after the
stop is refused at acceptance and changes nothing; two labels are two listeners, and dropping one removes one. Under
Node alone, the live binding is held against stubbed globals: `Live.href` and `Dom.Href` read `location.href`, and the
listener is added for and removed from both events. What a real browser fires is not run here (D30.9).

## D40 — A live child's resources are listed under its id, and leaving the live set stops them (2026-12-13)

Phase 885 (`fuaran-core#885`) lets a child of a host with many children hold a timer, a listener or a stream as a
resource it lists from its own model, and has that resource stop when the child stops being live. The runtime's
resource rules already do this work for one component: a resource is a value under a key, and the keyed diff starts,
keeps, restarts and stops it (D25, D26). What was missing is the listing across children
whose types the host does not know, and the line that starts each one through its child's handler. Nothing in the
runtime, the kernel or the gate changes.

### D40.1 — The live set is the host's pure function of its model, passed to the listing

Which children are live is a function `'model -> string -> bool` the host supplies, the same shape as `Admit`. It is an
ARGUMENT of the listing (`Composition.resources comp live`, `Linking.resources linking live`), not a field on
`CompositionConfig`. A field was considered and declined: liveness is read in exactly one place, the listing, and a
field would oblige every host to state it whether or not any of its children holds a resource; and the surface guard
reads a field added to a record as breaking, where an argument of a new function is additive. Because the live set is a
function of the model, the same model lists the same resources, and the identity skip of the diff stays sound.

A child is listed while it is live and `Ready`. One that is not live, not initialised, `Failed`, or (through
`Linking`) live but not yet linked lists nothing, so the runtime's next diff stops every key it held. Leaving the live
set does not touch the child's model: it is kept until the host drops it (`Composition.drop`, `reset`), and when the
child is live again its keys start from that kept model. So the planning decision that liveness is the host's and that
a child's model outlives its liveness stands, and so does D37's incarnation rule: a child initialised again is a new
incarnation, and an event for an earlier one is refused.

### D40.2 — Keyed `<id>/<key>`, valued with the id and the incarnation

Each key is `ResourceKey.prefix <id> <key>`: the child's own key under its id, the same prefix rule `Component.lift`
uses for a typed child, so two children cannot collide. Each description is `Cases.Resource { Id; Incarnation; Value }`,
the child's own description boxed with its id and incarnation, through the prism the host already supplied in Phase
883. The diff therefore never compares two bare erased values. That matters on both hosts: boxed equality differs
between .NET and Fable in two documented cases (D37, law 1), and a child's identity is its id, its incarnation and its
value, never the value alone. Two consequences are pinned by law: the same description under the same key in two
children is two instances whose descriptions do not compare equal (law 5), and a child dropped and initialised again
restarts every key it lists, because its incarnation changed (law 6).

### D40.3 — One resource line in the composed interpreter, for both routes

`Composition.interpreterWith`, which both `Composition.interpreter` and `Linking.interpreter` call with their own body
resolver (D38.2), gains a `Resource` line beside its `Effect` line. A resource the host's `TryResource` recognises as a
child's is started through that child's own handler, found by the key's first segment and handed the key without it;
the started instance's events are wrapped as the child's messages, addressed to the incarnation that listed it, so an
event that outlives a re-initialisation is refused by D37's incarnation check even before the runtime's token refuses
it. Every other resource goes to the host's own handler, as before. So the two routes share one line, and the listing
and the line read a child's body the same way: `Composition.resources` and `Composition.interpreter` from the
registration, `Linking.resources` and `Linking.interpreter` from the table, once the host's model says it is linked.

A child resource listed under a key whose first segment is not its id, for a child not registered or whose body is not
present, or whose handler names a kind outside its child's manifest, is returned under a kind no interpreter
registers, so the runtime refuses the whole step (`Refusal.Unregistered`) and nothing starts. That is the rule law 7
already holds for effects, applied to resources; the refusal is chosen over a throw because the runtime describes a
plan's starts through the interpreter before it commits, outside the guard its `start` has.

No new erasure site is added. `ChildBody.Resources` and `ChildBody.Resource` were erased in Phase 883, inside the
inlined `ChildBody.erase*` chain, where the child's resource type is concrete; the listing and the line only read
them, and recover nothing by a type test.

### D40.4 — A throw in one child's `Resources` is not contained

The listing calls each live child's `Resources` inside the host's `Resources`. A throw there is the runtime's existing
rule for a throwing `Resources`: reported as `ResourcesThrew`, the step committed with an empty plan (nothing stops,
nothing starts, for every child), and the plan computed again on the next step. Containing it to the child was
considered and declined: the runtime's rule is that a plan is computed whole or not at all, and a listing that
swallowed one child's throw would stop that child's running keys as though it had listed nothing, which is a
different claim from "the listing failed". A host that wants one child contained catches the throw in that child's
`Resources`. The rule is stated in `STABILITY.md` and pinned by its own case.

### D40.5 — Laws and the sample

`CompositionLaws` laws 3 to 6, each on both routes (a child registered with its body, and one linked through the table),
on .NET and under Fable/Node: (3) a live child's resource starts under `<id>/<key>`, through its handler handed its own
key, and a changed description restarts that key only, while a child that is live and not yet linked lists nothing
until its body is linked; (4) a child that leaves the live set has all of its keys stopped and no other child's, and
its kept model lists them again when it returns; (5) the same description under the same key in two children is two
instances; (6) an event from a stopped instance is refused, and so is one from an earlier incarnation's instance. The
resource half of law 7 and the throw rule have a case each. The worked sample is `Samples.Desk`: a host with three
children loaded on demand, a clock holding a repeating timer, a canvas holding a pointer listener only while its model
says a drag is in progress, and a label holding nothing; case `t3` drives them into and out of the live set and asserts
the started, restarted and stopped keys at each step. Tested, not proved: no model is added (D37.3).

The surface is additive: two new functions and a changed behaviour of an unchanged signature, on a draft whose
`Composition` is itself unreleased. `<Version>` stays at the `0.4.0` draft.

## D41 — The Core pin moves to 0.48.0, on the 0.5.0 draft (2026-12-15)

A consumer holds one `Fuaran.Core` version per restore graph, and a consumer on Core 0.48.0 that takes this
repository's 0.4.0 is handed 0.47.1 beside it (D35.5, D35.6). So `FuaranCoreVersion` moves from 0.47.1 to 0.48.0, the
newest Core on nuget.org. No source file changed. Of the Core packages this repository references, the public-surface
baselines between v0.47.1 and v0.48.0 moved for the function and op-stream packages alone, each by additions (the
encoding-parameterised twins of existing entries); the AI surface and the wire package did not move, and the wire
readers' change is behavioural for a null input and a deep nesting only. The build, every law and the differential
pass on 0.48.0 unchanged. The two Core proof files the ladder cites at v0.43.0 (`proofs/Capability.fst` and
`proofs/Chain.fst`) did not change between v0.47.1 and v0.48.0, and nothing under Core's `proofs/kit/` moved, so both
rows keep their citation and the proof-kit pin stays where it is.

0.4.0 is released as `v0.4.0`, so the raise opens a slot. It is `0.5.0`, not `0.4.1`: Core 0.48.0 is a breaking
release, and taking this package takes it, which is the class 0.2.0 carried by its dependencies alone; through the
`0.x` line a breaking class advances the minor. A consumer on a later Core still needs this property raised again,
for the reason D35.6 gives.

## D42 — A long job is a resource with a start, a stop and an end: `Run`, over resources (2026-12-16)

Phase 899 (`fuaran-core#899`) gives a component one way to run a long job that reports as it goes and then ends (a
model call, an import, a cell of code). Such a job already works with no extension: the model holds the run, the
listing names it, its events arrive as messages, and a last message clears it. Every application wrote those steps by
hand, though, and the two written so far each had a gap: one shared a single stop flag between runs, so starting a
second run cleared the flag a stopped first run was still reading, and neither stopped cleanly on every path. `Run`
(`src/Fuaran.MVU/Run.fs`) is the pattern written once. `Interpreter`, `Performance`, `Started` and the runtime do not
change.

### D42.1 — A helper over resources, not a new performance

An effect answers once or not at all (`Performance` is `Reply` or `Signal`); the prototype's stream performance was
removed on purpose by the design, and the checks that measured it now assert what stands in its place, a one-shot reply
and a resource that stops when it is no longer listed (D26.12). A third performance would put it back. A job that
streams is therefore a resource, and the runtime already does the hard part: a resource exists while the model lists
it, the keyed diff stops it when it leaves, and a message from a stopped instance is refused (`Revoked`). What was left
to each application was bookkeeping, so the answer is a helper, not a mechanism. It registers no kind and widens no
`Replies`: the host declares the run's end, its fault and every event kind on the kind it describes the run under, as
for any resource, and a message kind it did not declare is refused as before (D42.7). There is no queue, retry, progress type or scheduling of several jobs; an application that needs two runs at
once holds two `Run` values.

### D42.2 — The stop signal is a `CancellationToken`, and `Run.onStop` releases a wait alike on both hosts

The job is an `Async` started with its own token, so the signal is the one F# and .NET already pass on: `Async`
honours it at each step on both hosts, and a .NET job hands it to whatever it calls. A type of our own was considered:
it would behave alike by construction, but a job would have to translate it at every call that takes a token. The
token was chosen, and its behaviour under Fable 5 was measured, by running it, before the choice was recorded:

- **Registration on a token already cancelled.** .NET calls the callback at once; Fable never calls it (a probe case
  run on both hosts: one call on .NET, none under Fable). A job that registers its release after a stop it raced would
  wait for ever under Fable. `Run.onStop` registers, then checks, and calls its release once either way; its laws hold
  on both hosts.
- **Disposing a registration.** `CancellationTokenRegistration.Dispose` does not compile under Fable ("not supported
  by Fable"), while the same registration used as an `IDisposable` does, and unregisters. `Run.onStop` answers an
  `IDisposable`, so a job written once compiles on both.
- **Cancellation inside `Async`.** Under Fable every step of an `Async` checks the token, a `return` included; on .NET
  a `return` after a resumed wait does not. So the helper never relies on the machinery to keep a stopped job quiet:
  it decides the ending itself (D42.3).
- **Waiting.** A token's wait handle has no Fable counterpart; a job waits on its own continuation and releases it
  with `Run.onStop`. On .NET, disposing a registration while its callback is still running on another thread waits
  for that callback, so a release should let the job go on, never wait for it.
- **`lock`** compiles under Fable and runs its body; on .NET it is a monitor.

The source behind each start is not disposed. It holds no timer and no wait handle unless a job asks for one, and the
helper cannot know when a job that runs on past its ending has let go of it: on .NET a disposed source throws when its
`Token` is read (the same probe), and under Fable disposing it does nothing.

### D42.3 — One ending, decided by the helper

Each start has one state, running, then stopped or ended, changed once under a lock. Whichever comes first is the
run's only ending: a job that returns sends one end; a job that throws sends one fault; a job that was stopped sends
neither, whatever it does afterwards; and a stop after the end does nothing, not even raise the signal. A job
cancelled by something of its own (a token it was handed elsewhere, an awaited task cancelled) sends one fault, so the
model is never left holding a run that will not end. An event the job emits after its stop, of whatever kind, is
dropped by the helper itself, not left to the runtime: the laws hold over `Started` alone, and the runtime is not handed a message it would
only refuse. On .NET the check and the delivery can still race a stop on another thread; the runtime's token, revoked
before the instance is disposed, refuses that message, so the backstop is the runtime's existing rule. A job that
completes inside `Start` delivers its events and its end before `Start` returns; the runtime issues the instance's
token before it calls `Start`, so they are accepted.

### D42.4 — The model's half: a number per run

`Run<'input>` is `Idle of last` or `Running of number * input`. `Run.start` takes the next number, so the listing's
entry (`Run.resource`, keyed `<name>/<number>`) is a new resource instance per start, and a start over a run in flight
replaces it: its entry leaves the listing and the runtime stops it. `Run.finish n` ends the run numbered `n` and leaves
any other alone, so a late end or fault from an older run cannot end a newer one. `Run.stop` ends the run in flight;
it is what the Stop button sends, and the runtime then stops the resource, which raises that run's signal and no
other's. The type is `RequireQualifiedAccess`, so its case names do not enter a consumer's scope with the namespace.

### D42.5 — The laws, red first

`tests/Fuaran.MVU.Tests/Shared/RunLaws.fs` holds them, on .NET and under Fable, with a stop racing the end on two
threads on .NET alone. They were run first against a naive helper that shared one stop source between a resource's
runs and cleared it on the next start, delivered every message the job sent and ignored the job's own cancellation.
Six went red on both hosts: stopping one run raised another's signal; a stopped run that returned late sent its end;
a stop followed by a return or a throw sent an end or a fault; an event after the stop was delivered; a cancellation
the job was not asked for sent no ending; and, through the runtime, the end of a run raised its own signal when the
runtime stopped its finished resource. The model's laws, the order of events, synchronous completion, stopping twice,
`onStop` and the race held against it. When the emitter came to take the kind (D42.7), the laws were run again first
against a helper that delivered every event under one kind, the run's own: seven went red on both hosts, among them
events of several kinds arriving each under its own kind, and, through the runtime, an undeclared event kind refused
as `ReplyUndeclared` while the run's declared kinds arrive (with one kind, every event was refused).

### D42.6 — The version

The change is additive: a new module and two new types in `Fuaran.MVU`, and no existing signature moves. 0.5.0 is
released as `v0.5.0`, so it opens the next slot, 0.5.1, as a draft; an additive change rides a draft, as 0.3.1 did.

### D42.7 — The job names the kind of each event

The job's emitter is `Deliver<'msg>`, the message kind and then the message, the type a resource's own `Start` is
handed, and `RunKinds` names only the end and the fault. A run's events are not all of one kind: the agent loop this
was written for sends four (a timeline entry, a session advance, a panel change and a question) before its end, and a
cell of code sends its progress lines. A kind is how a host declares what a resource may answer with and what the
runtime checks at acceptance (D35.1), so a helper that collapsed every event to one kind would make the declaration say
less than the job does, and a host could no longer declare, nor the runtime refuse, one event kind apart from another.
Taking the kind from the job keeps `Run` a thin layer over a resource: what a performer could say before, a run says
now. A single-kind overload was not added: one kind is the same call with the same string at each emit, and a second
shape of the same helper would be a choice with nothing to choose.

## D43 — A further ceiling read as itself acting, a reply performer's throw spends its answer, and identity a value cannot have on both hosts (2026-12-18)

Phase 856 fixes three defects in `Fuaran.MVU`. Each was pinned by a law that went red before the change, on .NET and
under Fable, where the defect reaches that host: `GateLaws` (the ceiling), `RuntimeLaws` (the throwing performer, the
value-type models) and the kernel's `Laws` (the identity rule).

### D43.1 — A further ceiling is read as itself acting, beside the reading that names the author

`Gate.decideUnder` decided each further ceiling through that principal's registry (D27.10), but under the context
naming the step's AUTHOR as `Actor` and with the surface reading the policy of the principal acting on the step (the
author, or the approver with a grant). A ceiling principal's own `Policy` was never read, and a gate keyed on who acts
read the author: a user's ceiling whose policy refuses a save, or a host gate refusing that user a send, let the step
through. The red law put an author who is allowed everything under three such ceilings and saw all three allowed.

Each further ceiling, and the approver (D34.1), is now decided twice through its registry and the two readings are
joined: as before, and as the principal itself acting, the context's `Actor` being the principal and the surface
reading the principal's own policy. With a grant presented, Core's approval lifts a needs-approval from either reading
for exactly the step, as it does the author's, and a denial from either stands. The author's own reading is unchanged.
`DecisionContext.Actor` is now documented as who is acting.

Two alternatives lost. **Replacing the old reading with the new** (the context's `Actor` set to the principal in place
of the author) would LOOSEN a gate on the ceiling's registry that reads who wrote the step, such as "no agent acts
through this user": a law keeps that gate read. **Reading the ceiling's policy alone**, with the author left as `Actor`,
would leave a gate keyed on the ceiling acting unread. The join of both is never looser than the decision before the
change, nor than the ceiling deciding the step as its own author, which the red law asserts for every step and
ceiling it draws.

The gate's model (D27.11) takes one policy verdict and a context with no actor. The differential's policy reads the
request alone and its gates read no actor, so each new reading equals one the model already makes, the join is
idempotent, and the differential agrees unchanged. A model with a policy per principal and an actor in the context
would state as a theorem what the laws test here; it is not part of this change. Before this decision every further
ceiling's context, the approver's included, named the author as `Actor`. The question D34.1 then left open was not
touched here; Phase 900 settled it, in D34.1.

### D43.2 — A reply performer's synchronous throw spends its answer

`Runtime.perform` added a reply's token to the in-flight set before calling the performer, and a performer that threw
was reported as `PerformerThrew` and its refusal handed to the interpreter, but the token stayed live and in the set.
The set grew by one for every such throw until termination, and a callback the performer had kept was still accepted
later: a second outcome for an effect the runtime had already refused. The red law saw the late answer reach `update`.

The throw is the effect's one outcome. The token is revoked and removed from the in-flight set before the throw is
reported, so a later answer through the kept callback is refused at acceptance as `Revoked`. The set is a dictionary
keyed by the token's id, so an answer, a throw and termination each remove a token in one step, where the list was
searched. The throw is not raised again: the report and the interpreter's refusal message are the runtime's
established path for a performer that throws (rule 8), and raising would leave the commit's remaining effects unhanded.

### D43.3 — Identity a value cannot have on both hosts

`ResourceDiff.sameInstance` was `obj.ReferenceEquals`. On .NET a value type is boxed afresh for each comparison, so a
value-type model was never the same instance, even unchanged; under Fable a number, a string, a boolean or a bigint is
compared by value, so it was the same instance whenever equal. The runtime reads the answer in two places, the boot
drain's second render (D26.8) and the resource plan's identity skip (rule 22), and `Fuaran.MVU.React`'s store reads it
before it publishes. An `int` model with no `Init` steps rendered twice at boot on .NET and once under Fable; one whose
boot ran an `update` that left it equal rendered twice on .NET and once under Fable, and its resource plan was computed
at every step on .NET and once under Fable.

`sameInstance` now answers `false` for a value one host does not hold by reference, on both hosts: on .NET a value type
or a string, under Fable a number, a string, a boolean or a bigint. Otherwise it is identity, as before. The runtime
tracks whether a commit moved the model: a commit moves it when its chain ran an `update` and left an instance other
than the one installed. The boot drain renders again only when a commit moved the model and the model is not the
instance painted. A boot whose `Init` sends nothing therefore renders once whatever the model's type, as D26.8 says;
a value-type or string model whose `update` ran renders again, on both hosts; a reference model left the same instance
renders once, as before. The plan's skip reads the same rule, so a value-type model's plan is computed at every step on
both hosts. The store publishes a value-type model at every render under Fable, where it skipped an equal one.

Two alternatives lost. **Comparing a value type by its equality** would skip work on .NET that identity never skipped,
answer differently on the two hosts for a float that is not a number, and trust an equality a type may define loosely.
**Rendering at the end of every boot drain** is D26.8's lost alternative.

What it does not close, measured: a type the two hosts represent differently beyond those primitives. Fable compiles a
struct record, union or tuple, a `DateTime` and a `decimal` to objects, so when `update` hands back the object it was
given Fable answers "the same instance" where .NET never does; and Fable erases an option to its payload, so `Some 5`
held unchanged is the same instance on .NET and not under Fable. For such a model one render at the end of a boot
drain, and how often a pure `Resources` is called, still depend on the host; the plan does not. Closing it needs the
model's representation known where `sameInstance` is called, which no value carries at run time under Fable.

**Accepted as a host limit (2026-12-18).** The difference stands, and is documented, not closed. What it costs is one
render and some calls of a pure function; what the application is told to hold, the resource plan, is the same on both
hosts. Closing it would add a public way to declare the model's type to the runtime, a larger change than the
difference it removes. A model of one of those types that must render and plan alike on both hosts is wrapped in a
reference record. The question reopens if a consumer shows an effect beyond the two named here.

### D43.4 — Premises, and the version

The registry was already the ceiling principal's: the policy and the actor were not (D43.1). The performer's call was
already guarded and its throw reported; the token was what leaked, and removal was a linear search, not a scan of every
entry (D43.2). The drain compares no models itself; `sameInstance` is read at the boot render and the plan skip (D43.3).
A diff over value-type keys and descriptions was suspected of the same divergence; it compares keys through the map's
ordering and descriptions with `=`, never by identity, and a law now pins the same plan on both hosts.

No public signature moves. The three changes are behaviour, and ride the `0.5.2` draft, whose class stays additive.

## D44 — A navigation's and a download's URL is read by `Fuaran.ClientEffects`' classifier (2026-12-18)

Phase 857 (`fuaran-core#857`). The browser package read a URL with two prefix matches of its own: the performers
refused a URL that, trimmed and lower-cased, started with `javascript:` (D30.3), and `Standard.destinationOf` gave
`Remote` to a URL that started with `https://`, `http://` or `//` and `Local` to everything else (D30.2). A browser
does not read a URL that way. The WHATWG URL parser strips C0 controls and spaces from both ends and removes every
tab and newline from anywhere before it reads the scheme, and it reads a backslash as a slash under a special scheme
and under the document's own. So `java\tscript:alert(1)` and `\u0000javascript:alert(1)` ran script past the refusal,
and `\\evil.example/p`, `/\evil.example/p` and `https:evil.example` left the origin while the gate was told `Local`.
`Fuaran.ClientEffects` 0.2.0 (`fuaran-core#853`) carries one classifier, `Url`, written for both hosts, that reads a
URL as the parser does. This package now asks it, and its own heuristics are gone.

### D44.1 — The performers refuse every scheme the policy does not name

`Navigate` (either target) asks `Url.classifyNavigation`, which allows `http`, `https` and `mailto`; `Download` asks
`Url.classifyDownload`, which allows `http` and `https`. A `RefusedScheme` throws, as the `javascript:` refusal did,
naming the scheme as the parser read it (`Navigate: a javascript: URL is refused`); the runtime reports it and goes on
with the step's next effect. So `data:`, `vbscript:`, `blob:`, `file:`, `tel:` and every other unnamed scheme are
refused with `javascript:`, and a download of a `mailto:` URL is refused. The allow-list is the classifier's, not
this package's: a scheme the vocabulary allows is a change to `Fuaran.ClientEffects`, decided once for every client
that performs these effects, which is why this package keeps no list of its own.

Lost: **refuse only script-running schemes here** (`javascript:`, `vbscript:`, `data:`), and let any other scheme
through. It keeps a second list that a host classifying the same effect with `Url` would not share, so a performer
and a host could disagree about one URL, which is the disagreement the shared classifier exists to end. A client
that needs a scheme the policy does not name asks for it in the vocabulary.

### D44.2 — Where a URL goes, and a refused scheme is never `Local`

`destinationOf` keeps its signature, `string -> Destination`, and maps the navigation policy's answer:

| `Url.classifyNavigation` | `Destination` |
|---|---|
| `SafeLocal` | `Local` |
| `SafeRemote(Some scheme, Some authority)` | `Remote "<scheme>://<authority>"`, lower-cased |
| `SafeRemote(None, Some authority)`, a network-path reference | `Remote "//<authority>"`, lower-cased |
| `SafeRemote(Some scheme, None)`, as `mailto:` | `Remote "<scheme>:"` |
| `RefusedScheme scheme` | `Remote "<scheme>:"` |

The forms D30.2 named read as before (`Remote "https://example.com:8443"`, `Remote "//cdn.example"`, `Local` for a
route). `SafeRemote(None, None)` is a case the classifier never answers (a network-path reference always has an
authority, possibly empty); it maps to `Remote "//"` so the match is total without a throw.

A refused scheme is `Remote` of its scheme, not `Local`. `destinationOf` cannot refuse, and changing it to answer a
refusal would move a public signature for a case the performer already refuses. What it must not do is tell a host's
gate that a `javascript:` or `data:` URL stays on the origin, as it did, so a gate that admits `Local` and refuses
what is off-origin refuses such an effect before it is performed, and the performer's refusal is the second line, not
the only one. `mailto:` is `Remote "mailto:"` for the same reason: it leaves the page for another handler.

Lost: **`Local` for a refused scheme**, on the ground that the performer refuses it anyway. It tells the gate
something false, and a step decided on a false destination is decided wrongly whatever the performer does after.

### D44.3 — The laws, and the Fable leg

Two laws in `tests/Fuaran.MVU.Browser.Tests/BrowserLaws.fs`, run on .NET and, through the gate's Fable stage, under
Node. They were committed red first against the prefix matches: the destination law failed on the network-path
references behind a C0 control, split by a tab or written with backslashes (the one behind a space and a tab, which
`Trim` removed, passed), on `https:evil.example`, `mailto:` and each refused scheme; the performer law failed on `data:`, `vbscript:`, `blob:`, the `mailto:` download and the C0-prefixed and tab- and newline-split
`javascript:`. The classifier's own suite runs on .NET only, so this package's Node leg is the first to run it as
JavaScript; it passes there unchanged.

### D44.4 — The version

`FuaranClientEffectsVersion` moves from 0.1.1 to 0.2.0, an additive release of that package (a new module, two
documentation comments; its wire form and its dependencies are 0.1.1's). Its `Fuaran.Core.Wire` floor is still
0.44.1, which the closure lifts to 0.48.0, so each restore graph of the repository still holds one Core version. No
public signature of this repository moves. The behaviour does move: a URL the
prefix matches let through, or called `Local`, is now refused or `Remote`, and STABILITY.md says what a consumer does.

Because effects that 0.5.1 performed are now refused, the draft slot advances from 0.5.2, which was never tagged, to
0.6.0, and carries what 0.5.2 held (D43 included).

## D45 — The Core pin moves to 0.49.2, on the 0.6.0 draft (2027-01-01)

A consumer holds one `Fuaran.Core` version per restore graph, and a consumer on Core 0.49.2 that takes this
repository's 0.5.1 is handed `Fuaran.Core.AiSurface` 0.48.0 beside it unless it pins that package itself (D35.5,
D35.6). So `FuaranCoreVersion` moves from 0.48.0 to 0.49.2, the newest Core on nuget.org. No source file changed: the
build, every law and the differential pass on 0.49.2 unchanged. The floor D44.4 names as 0.48.0 is 0.49.2 from here;
`Fuaran.ClientEffects` stays at 0.2.0, whose `Fuaran.Core.Wire` floor of 0.44.1 the closure lifts.

Of the Core packages this repository references, the public-surface baselines between v0.48.0 and v0.49.2 moved for the
op-stream package alone, by four additions (the batch compare-and-append, plain and idempotent, over a whole and a
compacted stream). The AI surface and function packages' sources did not move at all. Two changes are behavioural: the
wire reader names malformed text that begins with `n` as `ExpectedToken` and not as a null, and the digest on .NET is
the platform's SHA-256, equal to the one it replaces.

The two Core proof files the ladder cites at v0.43.0 were compared again. `proofs/Capability.fst` did not change between
v0.48.0 and v0.49.2. `proofs/Chain.fst` did, by additions: new theorems, and new cases at the end of its list of
sampled checks. The four theorems the session row names stand in it unchanged, so both rows keep their citation. The
proof-kit pin is its own pin and does not move with this one.

The raise rides the draft and `<Version>` stays 0.6.0. Core 0.49.0 is a breaking release, and taking this package takes
it, which is the class 0.5.0 carried by its dependencies alone (D41); the draft is already a breaking slot over
`v0.5.1`, so nothing advances.

## D48 — Each proved rule of the step machine and of the gate has a broken variant its differential refuses (2027-01-01)

The theorems over `proofs/StepMachine.fst`, `proofs/StepChain.fst` and `proofs/Authority.fst` are about the models. What
ties them to the code that ships is two differentials, and a differential that cannot fail ties nothing. Each had one
go-red control. The step machine's asked the model alone, so nothing had shown that the comparison with the runtime
could go red at all. Phase 955 gives each differential a roster: the shipped code with one proved rule broken, theorem by
theorem, and the differential has to refuse it.

### D48.1 — What a variant is, and what its red has to say

A variant is made from outside the library: through the component, the interpreter and the host a `Runtime` is given,
in front of its members, or through what a `Gate` reads and answers. `src/` has no switch for any of them and no file
there changed. Every rule could be broken this way, so no stand-in runtime was written.

The case passes when three things hold: some seed turns the differential red; the comparison the variant names is among
those that disagree at the first operation that differs; and the shipped code is green at the same seed. The second is
what ties the red to the rule. Without it a variant that broke something else, or that threw, would pass.

Lost:

- **A stand-in runtime with a fault switch.** It would test a copy of the runtime, and the differential's subject has
  to be the one that ships.
- **A fault switch in `src/`, internal to the tests.** It puts a way to break the rules into the package.
- **Any red counts.** See above.
- **Mutating the source text and rebuilding.** It reaches more faults, but each is a build per host, so it could not run
  in the lists that run on both.

### D48.2 — The step machine is driven by a second script

The first script drains each envelope before the next arrives. In it no backlog forms, the queue is never full and no
drain yields, so a runtime that took its backlog newest first, dropped it on a yield or accepted past its bound agreed
with the model. The second script offers up to seven envelopes behind one drain, to a queue of five, in drains of two.
It is a second case and not a change to the first, whose inputs are the ones the row already stood on. The rows'
boundaries say what each draws.

### D48.3 — The gate is also asked one decision at a time

The gate's first comparison draws the grant and a second ceiling inside one larger check. The roster's comparison asks
one question for each generated step, under one ceiling or two, with no grant or one, so that a red is about one
decision. It is run over the shipped gate as a case of its own. Folding the two into one is left for later: the older
one is being changed by other work.

### D48.4 — What has no variant

`chain-fuel-monotone`. It compares one chain under two bounds and the differential runs under one; a runtime that broke
it would disagree with the model at one of the two bounds, and there it is a variant of `chain-messages-bounded` or
`chain-whole`. Two rules a reader may look for are not theorems of these models and so have no variant: that what stops
is stopped before what starts is started is the plan's (`diff-sequence-shape`), and that a grant is spent once is the
runtime's, tested (`step-machine-boundary`).

### D48.5 — The ladder holds the roster

`proofs.json` names each variant under the proved row whose rule it breaks, with the count, and each property without
one with the reason. `Proofs.Ladder` holds that to the tree in both directions, with a go-red fixture per clause. So a
theorem added to these models as a proved row is red until it has a variant or a reason. The lists are in the row's
`evidence.roster` and not in `cases`, which keeps what the two sides agree on apart from what shows they could have
disagreed.

Two step machine cases were named as comparing both sides and ask the model alone. Their names now say so. The ring's
differential had no go-red control, where the drain's and the diff's have one; it has one now.

The change is tests and records, so it rides the draft and `<Version>` does not move.

## D49 — A session's approval budget: asks counted from the record, read by a wrapper around the decision (2027-01-01)

An approval is worth what the approver's attention is worth, and an agent whose steps often need approval trains its
user to approve. `Fuel.Parked` bounds how many steps wait at once and says nothing about how many a person is asked over
a session. Phase 960 adds that bound: a limit per principal, and a denial by name past it.

**An ask is a step recorded as parked.** The count is of `StepOutcome.Parked` records, under the step's author, at the
time the step was accepted. So a step allowed or denied outright costs nothing, and neither does a step refused at
`Fuel.Parked` or a boot step, which are put to nobody. What became of the ask does not matter: a step approved,
rejected, found stale or cancelled by a restore was asked. The author is counted, as the host names it, and not a
ceiling or the approver: authority follows authorship (D27.1).

**The decision reads the count and the record moves it.** `ApprovalBudget.Decide` wraps the host's decision and changes
one answer: a needs-approval, with no grant presented, past the author's limit, becomes `Deny Gate.ApprovalBudgetSpent`.
The host's own denial is reported first, with its own reason, and a parked step is approved as before however much has
been spent since. The runtime records a parked step before it decides the next, so the count is never one behind. The
clock is the proposal's `At`, so a span is measured in the host's clock and no clock is read.

**The count is the log's.** A session log already holds what is counted: each `Entry.Step` whose outcome is `Parked`,
with its author and its stamp. None of the three passes the disclosure function, so a log that withholds every field
still gives the count. `Asked` takes one of them. It is keyed by the step's sequence number, which a restore never uses
again (D28.5), so a host may feed it the log, the store's appends and its own record in any combination and a step is one
ask. `Log.restore` puts the session's sink in place of the host's `Record`, so after a restore `Attach` alone would count
nothing: a host with a session counts at the store, as README.md shows and the session law does. Two limits follow. A
step recorded as `Lost` names no outcome, and no replay passes it. A host that drops records by compacting them counts
them first.

**Consequences stated.** A budgeted decision is a function of the proposal and the count, not of the proposal alone, so
it does not meet the premise `decision-is-a-function`, and no model carries the budget; its rows are `tested`, and the
premise's row says so. A replay retakes no decision (D28.4), so the count changes no replay. A limit is read at each
decision, so a host may change it, and every ask is kept rather than only those a limit needs: two numbers for each step
put to a person. A limit of zero or less asks nobody, as a `Fuel.Parked` of zero parks nothing; a span of zero or less
never passes, because reading it as a span that is always over would turn a mistake in a limit into no limit.

What lost:

- **Counting in the decision.** `Runtime.Preview` calls the same function with a proposal nothing tells from a real one,
  so a preview would spend the budget, and the count would not be the one the log gives.
- **A field on `Fuel`, `Host` or `Gate`.** Each is a record a host may write in full, so a field is a breaking change,
  and the two hooks the budget needs are fields of `Host` already.
- **A policy in `Gate.Policy`.** A policy's answer is joined with the registry's and cannot see it, so it could not tell
  a step that will park from one that is allowed.
- **Cancelling the oldest waiting step to make room.** It would take away what an approver may be reading, as D34.4 found
  for `Fuel.Parked`.

The change is additive and rides the 0.7.0 draft. The laws were seen red first on .NET and under Fable against a budget
that counts and denies nothing; the law that a host with no budget sees no change passed before and after, as its control.

## D50 — A host names its decision: nothing supplies the permissive one unasked (2027-01-01)

`Host.create` filled `Decide = Decide.allowAll`. A host that forgot the gate therefore ran every principal's steps, an
agent's included, with no refusal and nothing to show that anything was left out. Phase 958 takes the default away. The
operator ruled it on 2026-12-30.

**This amends D26.5 and D27.9.** Both kept the allow-all default on the ground that a host without a registry is
legitimate. It still is, and `Decide.allowAll` and `Gate.allowAll` stay public and unchanged. What changes is that the
host says so.

**Every entry point that builds a host, or a host's options, takes the decision.** `Host.create` is one of five. The
other four supplied the same permissive decision, so a rule about `Host.create` alone would have left the gap open one
call away: `BrowserHost.create` and `Live.host` in the browser package, `HarnessOptions.defaults` and `Harness.start` in
the testing library. A harness that hid the choice would let an application's tests pass on a decision its host never
runs under. `Harness.startWith` takes options, which hold a decision already, and is unchanged. The React adapter, the
remote session and `Log.restore` take a host and build none.

**The decision is the first argument.** Given last, it could be left off: F# reads the shorter call as a partial
application, so `let host = Host.create clock seed render` in a function would compile, and the error would appear
where the value is used, or not at all. Given first, the arguments of a call written for 0.6.0 each land one place out
and the call itself does not type-check. A call of each of the five as 0.6.0 had it was compiled, and the compiler
refused every one.

What lost:

- **A default that denies.** A host built with it could not run a step, and the first fix anyone reaches for is the
  permissive constant. No such value is added; a host that wants everything refused writes the function.
- **`Host.create` left alone, with a second constructor that takes the decision.** The call that says nothing would
  still compile.
- **A report, or a log line, when the permissive decision was not named.** It is seen at run time, by whoever reads the
  console, and a compiler error is seen by whoever wrote the call.
- **Refusing a host with no registry.** That is the case D26.5 allows.

A host written as a record already names `Decide` and does not change. `Decide`'s shape, the gate and the models are
untouched, so no claim moves. The change is breaking and rides the 0.7.0 draft. Two laws hold it on .NET and under
Fable: a host that names `Decide.allowAll` is, in everything it performs, renders, records and reports, the host
0.6.0 built; and the decision given is the one the runtime asks, once for each step. Each was seen red first against a
`Host.create`, or an `allowAll`, that breaks it.

## D51 — A performer is audited against its kind's classes, by running it over capabilities that record them (2027-01-01)

The gate decides a step from the classes its kinds declare (D27.2), and the ladder assumed, in one row, that a performer
behaves as its kind declares. So a kind registered without `egress` whose performer makes a call out was decided
wrongly, with every theorem still true and nothing to show it. Phase 957 gives an application's tests a way to find it.

**The audit runs the host's own performers.** The harness cannot do it: it records an effect as a value and answers from
a table, and no performer runs. `Audit` takes a function that builds the host's interpreter from a recorder, performs one
sample of each effect and resource as the runtime would, and compares the classes recorded with the classes declared. It
knows class names, so the testing package gains no dependency and a capability of any library can be wrapped.

**Each sample has a recorder and an interpreter of its own.** A call is charged to the sample that made it even when it is
made later, and a batch flushed when the drain ends is charged to the effect that was batched. The price is that a
wrapped capability used while the interpreter is being built is charged to every sample, since nothing says which
performer it was for. That errs toward a failure. Each sample also has its own placement, so a performer that keys
idempotency on it (D35) does not take the second sample for a retry of the first.

**The audit can be held open.** A performer built on promises returns before its second call, always under Fable. An
audit that answered as soon as the samples were performed would call it clean. `Audit.start` performs and `Finish`
answers, and `run` is the two together.

**The kinds are read from the interpreter.** They could have been an argument beside it. A second list could declare more
than the runtime registers, and the audit would then pass a kind the gate decides on other classes.

**Nothing uncertain is clean.** A kind with no sample, a sample that throws part-way, and a sample described under a kind
nobody registers are each a failure with its own sentence. A declared class that was never touched is not: declaring too
much is safe for the gate. It is in the answer (`Touched` beside `Declared`), because it is also what a capability left
unwrapped looks like.

**The browser package says what class each member of its DOM is.** The performers already took the `Dom` as an argument, so
no signature had to change. `BrowserHost.touching` writes out every member, and the compiler refuses a new one until it
is classed. It takes a function and not a recorder, so the package does not depend on the testing package. Finding an
element, a delay, an interval and the developer's console have no class, as the timers' kinds have none (D30.2). The
fourteen standard kinds are held to touching exactly what they declare, which is stricter than the audit asks.

**What it cannot see is an assumption with a row.** A call that goes round the wrapped capabilities, a path no sample
takes, a call after the audit is finished, and a capability wrapped under the wrong class. `performer-is-the-hosts` is
split: the classes are `performer-classes-audited`, tested; the limits are `performer-unwrapped-call`, assumed; and that
a performer answers at most once, never into its own step, and does its kind's work stays where it was. One of the laws
performs an unwrapped call and shows the audit passing it, so the limit cannot quietly become a claim.

What lost:

- **Classes checked in the runtime, by capabilities the host registers.** It would put every host's capabilities behind
  the runtime's own interface, to check at each effect what a test can check once.
- **One recorder for the whole audit, told which sample is current.** A call made later is charged to whichever sample is
  current then, which is a wrong kind or none.
- **A recording transport and a recording store.** Each ties the package to one library, and an application has others.
- **An audit that throws, or takes a test framework's assertion.** The laws of this package answer sentences (D26.7), and
  an application may read the audit for more than its failures.
- **Auditing determinism sources as well.** They are declared beside the classes and nothing checks them either, but no
  decision reads them. The ladder names them as the host's.

The change is additive and rides the 0.7.0 draft. The laws were seen red first on .NET and under Fable, against an audit
that performs every sample and reports every kind clean.

## D52 — A throw while a step is described refuses the step (2027-01-01)

The runtime describes a step before it decides it: it calls the interpreter's `Effect` for each effect of the chain, and
its `Resource` for each resource the step would start, and reads the kind and the invocation each answers with. Neither
call was guarded. A throw left `Dispatch` by way of the drain: the envelope was gone from the queue with no record and
no refusal, the drain ended without its render, and what was queued behind it waited for the next dispatch. Through
`Approve` the parked step and its grant were both spent, again with no record. The handler may not be the host's own
code, since a child loaded on demand brings one (D38, D40). The same call made again in `start` was already held, and
reported as `ResourceLost`. The operator ruled on 2026-12-16 that the description is held as well; Phase 901 does it.

**The step is refused whole, by one rule on every path.** `describe` answers a throw from either function with a refusal
of its own, `Refusal.DescriptionThrew of exn`. Nothing of the step is performed, started, stopped or installed; the
refusal is held, reported, recorded and told through `Refused`, once each; and the drain goes on to the next envelope
and its one render. A dispatched step, the boot step (a resumed one included) and an approval take that path. An
approval's record carries the grant that was presented, as every refusal under a grant does. A preview answers a denial
with the same words the record would have, and no proposal, and records nothing, as it does for an unregistered kind.

**What is thrown in `start` is still a held start.** There the step has committed and its other effects and resources
stand, so there is no step left to refuse. A resource that describes well for the step and throws when it is started is
held and told through `Lost` (rule 19), and a law keeps the two apart.

**The case carries the exception and nothing else.** Which effect or resource threw is in the exception if the handler
put it there. The type has a parameter for the effect and none for the resource, so naming the resource would change the
type's arity and break every mention of it, not only the matches. It is declared last, so no other case's tag moves.

**The model.** The step machine's model stands outside the throw and covers what follows it. It takes no interpreter: the
decision is a function of the effects, the starts and the stops, so nothing in it can throw, as with `update`
(`update-is-total`). A step refused for its description makes the transition the model gives a denied one, in which one
sequence number joins the refused and nothing else moves, so no theorem and no extraction changes. That the runtime
turns the throw into that transition is tested on .NET and under Fable and not proved: `description-throw-refuses-step`
is the row, and `step-machine-boundary` names it.

**A `Refused` that answers can be refused again.** The refused step leaves the model as it was. If the model already wants
the resource whose description throws, each later step plans the same start and is refused for it, and that includes
the step of a message `Refused` answers with. A host that answers every refusal therefore goes round for as long as the
handler throws, one drain's fuel at a time. This is what an unregistered kind already does (D26.9), and it was measured
to be the same.

**What it does not reach.** A throw from the host's own `Decide`, `Report`, `Record` or `Render`, or from the hooks
`Refused` and `Lost`, still leaves the runtime: those are the host's code, called where a refusal could not be told. The
session log reads an effect's kind through the interpreter outside the runtime, in the fold and before a restore, and a
performer's audit describes its samples itself. Neither is changed.

What lost:

- **`Unregistered`, with the throw's text as the kind.** It names another fault, and a host that matches on it reads a
  kind's id.
- **`PerformerThrew`.** It says that a committed step's effect was handed over. Here nothing committed.
- **Leaving out the effect or resource that threw and committing the rest.** A step is decided as a unit (rule 7), and
  the decision would be asked about a step that is not the one the component made.
- **Holding the resource's key, as `start` does.** The decision has to see the start's invocation, and there is none.
- **A guard in the composed interpreter.** It would hold a child's handler and not the host's own.

D40.3 chose to refuse a child's misfiled resource under an unregistered kind partly because a throw there would have
left the runtime. That reason is gone. The rule stays: the kind it names says what was wrong.

`Refusal` is a closed union, so a case is a breaking change, and it rides the 0.7.0 draft, which is breaking already. The
laws were seen red first on .NET and under Fable, with the case declared and the calls unguarded. The law for a throw in
`start` passed throughout, as the control, and was seen red against a `start` that raises.

## D53 — Event sourcing is a decider over the stream-store library: its pure half (2027-01-01)

An application whose history matters stores the events and folds them. The parts were there, in Core's op-stream and in
the stream-store library, and every application had to put them together itself: which key makes a retry safe, what a
refused append means, when it may decide again. Phase 874 puts them together once, as pure functions with a model.
Running them as effects of a component is a later phase's.

**A package of its own, `Fuaran.MVU.EventSourcing`, which nothing else here references.** The session log (D28) records
the steps of one runtime. This records the facts of an application's own aggregates, which outlive any runtime and have
more than one writer. It defines no store and no port: it takes a `Fuaran.StreamStore` store, and is the first package
here to depend on that library.

**An aggregate is three values, and `Evolve` is total.** `Decide` may refuse, and is asked once, when the command is
handled. `Evolve` may not, because an event is a fact. Core's reducer may refuse, so the package's is given a
rejection type with no value (`Never`): a replay cannot fail, and the compiler knows it. `Decide` takes the stamp, as
`update` does, so a time or an id in an event comes from the runtime's one reading of the clock.

**Rehydrating never decides.** It is the whole point of storing the decision. A rehydrate that ran commands again would
change its answer with the rules. It is proved of the model and the laws count the calls.

**The key is looked for before the decision is taken.** A retry of a withdrawal that landed would be refused if it were
decided again on the balance it left. So a command that landed is answered as a duplicate first, whatever the state is now.
Core's batch verb looks the key up again; the order there is the same.

**The key is made, and not left to the caller's ingenuity.** It is a writer's name, and an id minted from the stamp at the
command's position. A restored session recomputes its stamps, so it sends the same key. Two facts about it had to
be said. A stamp's ids are unique within one seed only (D26.4), so the writer's name is what tells two runtimes apart,
and the host gives it. And one stamp can send two commands: without the position they would share a key and the second would be
answered as a duplicate and lost. The id is derived from the stamp by a purpose of its own, so it is never one that
`Decide` mints.

**Every stored fact carries its key and its place.** The index of keys is therefore rebuilt from the stream, and the
guard against a repeated command does not rest on a second table. Where the store takes keys the key goes with the
append, and a retry whose writer has not read the first attempt is answered at once; where it does not, that retry is stale,
catches up, and finds the key. Both are in the model, and mixing them on one stream is too.

**A stale head is not retried unless the caller says how often.** `handle` answers `Stale`. `handleWithin` reads the
tail and decides again, on the state it will append to. Appending the first decision to the new head would be simpler
and wrong: it is what the optimistic check exists to prevent.

**A stream that lost its first rows is refused.** The store's reader hangs what it reads from the first row it is given, which
is right for a window and wrong for a whole aggregate: after a compaction the fold would start from `Initial` in the
middle of the history. No rows at all needs the store's head to tell an empty stream from one compacted whole.

**They are read models.** The word projection is taken, in this family, by what a view is of a model. A read model names
the streams it reads, because a store's feed carries every stream it holds, other event types included.

**An event changes by a new case, upcast before `Evolve`, never in the codec.** Core checks the hash of a decoded event over
its encoding. An upcast in the decoder makes every old stream read as tampered with. `Corpus` is the law an
application runs over lines it keeps, and verifies over the stored text as well, so it can say whether the stream or the
codec changed.

**The model assumes nothing of the hash.** The first statement of the retry's theorem needed the chain's hash to be injective.
It does not: a store's head is a count and a hash, and a writer's history is a prefix of the store's, so a writer whose count
is the stream's has read the stream. What is assumed has two rows: that a store serialises a stream
(`es-host-serialises-a-stream`), and that an application's functions are functions (`es-evolve-is-a-function`).

What lost:

- **An event store port in this package.** The library has one, with a law kit and stores that pass it. A second would be
  the first thing an adopter had to adapt.
- **Snapshots in `rehydrate`.** Core seals and verifies them, over `Aggregate.stream`. Choosing when to take one, and
  trusting it, is a policy with its own failure modes, and no application here has a stream long enough to need it.
- **Storing the command beside its events.** It may hold what the events were written to leave out, and nothing that folds
  a stream reads it.
- **An empty decision that takes its key.** It would have to store a record that says nothing happened. A retry of a
  command that decided nothing is decided again, which is stated.
- **`Decide` returning its next state.** Two places would say what an event does, and they would come to differ.

The change is additive and rides the 0.7.0 draft. The laws and the differential were seen red first on .NET and under Fable:
against a rehydrate that asks the rules, a batch written in part, a retried key stored twice, a stale head accepted, a
catch-up that skips a record and one that repeats it, and an event whose text is not kept.

## D54 — A remote session takes every delivery through one queue (2027-01-01)

A runtime assumes one thread (D26.2), and a server has many. D36.5 left the assumption with the host and offered a check.
Phase 984 gives the session a third choice, makes it the default, and takes the assumption off a host that uses it.

**What was true.** Code enters a session's runtime in more ways than the session had members. A client's call and a
close come through the session. An effect's answer and a resource's event go straight to the runtime, on the thread that
completed them; a yielded drain's continuation comes on whatever thread the host's `Schedule` uses; and `Run` handed the
runtime out, so a host called `Dispatch`, `Approve`, `Reject` and `Terminate` on it directly, and read its `Log`, which
turns a ring round to read it. `Threads.Checked` saw none of these, unless the second thread went on to render. On the
default, two answers released together 3000 times ran two `update`s at once in 44 runs and lost an answer in 125.

### D54.1 — `Threads.Queued`: one queue, run by whoever finds nobody inside

Every delivery is added to one queue: a client's call, an answer, an event, a continuation, a client effect, a call of
the host's, the close. A thread that adds one and finds nobody running the queue runs it until it is empty; a thread
that finds somebody running it returns at once, and its delivery is run by that thread. A lock guards the queue and the
mark of who is running. It is held to add a delivery or to take one and never while one runs, and the mark is given up
in the same hold that finds the queue empty. So a delivery added as the runner stops is either taken by it or finds
nobody running, and cannot be left behind.

The session wraps what it hands the runtime: the interpreter, so that every answer and event is a delivery, and the
host's `Schedule`. `Runtime` itself is not changed.

**A delivery made by the thread already inside is re-entry, and runs where it is made,** unless something it has to
follow is waiting: an earlier delivery from its own source, or a close. A performer that answers at once therefore
answers into the drain that asked, as it does on every other host, with one render for both. Queued instead, it would
open a drain and send a frame of its own, and the frames a component sends would depend on the threading choice. Each
resource, each effect's answer, the client, the client effects and the host's calls are a source each, and a source's
deliveries run in the order they were made in either case.

**A yield is the exception: its continuation always waits its turn.** A yield exists to let something else run. Run
where it was made, as the default `Schedule` would have it, a component that never stops answering itself would keep
every other delivery out, a close included, and go one call deeper at each yield.

### D54.2 — It is the default

A host that is wrong about its threads is not told: an answer is missing now and then. That is the worst kind of fault to
leave to a default. The queue costs three short locks a delivery, and nobody contends for them when one thread delivers.
`Threads.Serialised` stays for a host that does give a session one thread at a time, and pays nothing. **This amends
D36.5:** its two choices stand, and its default does not. Its reasons against a lock wrapper still hold, and the queue
answers each. A lock around the session's members covers part of the boundary; the queue covers the callbacks as well,
because the session wraps the interpreter. A lock held by a performer that waits for work needing it deadlocks; no lock
is held here while a performer runs, and a resource whose `Dispose` waits for its own emitting thread is safe. A mailbox
would pay for a lock it does not need; it says `Serialised`.

**`Threads.Checked` now sees every way in**, by the same wrapping. It had refused a second thread's client call and let
its answer through.

### D54.3 — The runtime is not handed out

`Session.Run` answers a `SessionRuntime`: `Dispatch`, `Approve`, `Reject`, `Preview` and `State`, each a delivery with
the result given to a function. Nothing else in the package answers, or is handed, a `Runtime`. So the claim is about
every schedule and not about hosts that remember a rule. What lost: **handing out the runtime and naming a direct call
as outside the claim**, because an approval is the call a host makes from another thread; **a check inside `Runtime`**,
which would change the package every host uses for the sake of one; **members that wait for their result**, which would
hold a thread for as long as another's step takes, and for ever if it is called from inside.

`State` reads everything `Runtime` shows, on the session's turn, so the values belong together and no read moves the log
under a drain. `Terminate` is not carried: a session whose runtime had ended and which was not closed would hold its
client effects for nobody.

`Run` itself has to answer, so it is the one call that waits. Only something delivered before it, a client's call that is
refused for want of a view, can make it.

### D54.4 — What waits, and its bound

At most `Remote.Capacity` client calls wait for a turn. One more is refused unread, as a full ring refuses a message
(D36.7), and the client is sent a frame. The frame takes a turn too, since `Send` may not be called by two threads, so
refusals have to be bounded as well: refused calls in a row share one frame, `Refusal.Overrun calls`, with the last one's
number, and a new one is begun only after a call was admitted. For a client that sends in order they are its last
`calls` calls up to that number. Their numbers are not spent.

An answer or an event is never refused for waiting, and nothing bounds them. An effect has one answer, and dropping it
would leave the component waiting for good. A resource is the host's own code, and bounding it is the host's.
Those that arrive after the runtime has ended are refused there and reported, as always.

### D54.5 — Who receives a throw

A delivery throws when the host's own code does (D52 names the places). The thread that is running it may have nothing to
do with it, so the throw does not go to that thread. It goes to whoever is owed the delivery's answer: the `answer` of a
host's call, or the caller of `Run`. Where nobody is owed one it goes to the host's `Notify` as `Notice.Threw`, by the
same rule when nobody else was inside, so that where an exception surfaces does not turn on timing. The next delivery
then runs. `Remote.create`'s own `Notify` drops notices and would have dropped this one too; it raises it instead, and
what a `Notify` raises is kept until the queue is empty and then leaves the call that was running it. What lost:
**raising it always from the running call**, which hands a store's failure to a timer's thread or to another request.

### D54.6 — Effects, readers and a close

**An effect's id is the next number, taken under the queue's lock as the effect is added,** so it is told at once, no two
are the same, and the frames are sent in the order of their ids. A caller outside the session may hear of the
acknowledgement before its own call has returned.

**`Frame`, `Sequence`, `Pending`, `Queued` and `IsClosed` may be read from any thread.** Each answers a value no older
than the last delivery that had ended, and may show one that is half done. Two reads are two moments. What still waits
shows in none of them. `Queued`, read while another thread is inside, is an estimate between zero and the capacity. The
numbers are whole on a 64-bit process.

**A close is a delivery.** What was waiting runs before it. What is delivered after it, even by the thread inside, runs
after it, and is refused as `Closed` or reported as not accepted. `Close` may return before the session has closed; the
host's `OnTerminated` says when.

### D54.7 — What is claimed, and what is not

The laws are in `RemoteTests.fs`, on .NET. Their steps detect an overlap by themselves, and a control shows the detector
at work under `Serialised`. Each law over threads runs 20 times, is bounded, and ends in a failure and not in a hang.
The thirteen about the queue were each seen red on `Threads.Serialised`, and again over queues with one rule taken out;
the other two were seen red with the old default and with the runtime handed out. They are tests, and nothing here is
proved: the step machine's theorems are about one operation at a time, and that the queue delivers them so is tested.

Under Fable there is one thread, and the queue compiles to a direct call: `Threads.Queued` is `Threads.Serialised`, a
throw included. That is read from the sources. No Fable leg compiles this package (D36.9), and it was not run there.

The queue is one session's. A store, a clock or a gate that two sessions share is still called by two threads, and a
delivery runs under the ambient context of the thread that runs it. README.md says what a host must and must not do.

What lost, for the whole:

- **A lock around the session and its callbacks.** A thread of the pool's would be held for every delivery that waits,
  and a performer that waits for another thread's answer would deadlock.
- **A thread or a task of the session's own that runs the queue.** A call made with nobody inside would no longer have
  done its work when it returns, which every test and every single-threaded host relies on. What it would have bought is
  that a caller never runs another's delivery; a caller here may, and one session's calls are one client's.
- **The ring as the queue.** It holds messages, and an answer's token, a close and a continuation are not messages; and
  the kernel ships no lock (D25).

`Threads`, `Refusal` and `Notice` are closed unions, and `Run` answers another type, so the change is breaking. It rides
the 0.7.0 draft, which is breaking already.

## D55 — Event sourcing on the loop: an aggregate is a component, and its state is the stream's (2027-01-02)

Phase 874 made event sourcing pure functions over a store (D53). An application on this runtime then had to write the same
component around them: ask for the append as an effect, keep the command while it is away, read on when the stream moved,
know a landed command from a lost one after a restart, and follow a feed. Phase 875 writes it once. Each piece is small, and
each has an order that is easy to get wrong in a way no error shows.

### D55.1 — A command is a message, and the model moves when the store answers

`update` decides, and hands over one effect: the append of every event decided, at the place it was decided at, under the
command's key. The aggregate in the model does not move until the store says the records are stored. A model that moved at
once would show a seat as sold that the store then refuses, and would decide the next command on it.

**One command is in flight.** A second is answered `Busy`, and is not queued. A queue inside the model would decide the second
command in the step of the first one's answer, whose author is the host: see D55.5. An application that wants a queue keeps
it in its own model, where who asked is known.

### D55.2 — Two kinds of effect and two of resource; the append is a write and nothing more

`es/append` is of class `writes`, `es/read` of class `reads`. The gate reads the class. So an agent's command is parked, denied or let
through by the host's own rule, and this package has no code for it: a test over the sample shows a command parked with its
records in the proposal and nothing stored until a person approves.

`es/open` reads the whole stream, and is a resource and not an effect, for one reason: a restore does not run `Init`, and it does
start the resources the model lists. A stream opened by an effect of `Init` would not be read by a restored component.
`es/feed` is the reaction's.

The host declares `es/append` idempotent. This package cannot: the declaration is the session package's (D28), which it does not
reference. The append is idempotent because it carries its key.

### D55.3 — A stale answer, a lost answer and a landed one are told apart by reading

On stale, already stored and unknown alike, the component reads what the stream gained. Then the key is in the index, and the
command landed; or it is not, and it is decided again on what is there. There is no case in which it sends the same records
again and hopes.

A refusal, or a decision of no events, is not final on the state the component happens to hold: an append has the head to guard
it and a refusal has nothing. So before such an answer is given the stream is read. The sample found this: the command that frees a
lapsed seat was dismissed by a component that had not yet read of the reservation. What lost: answering at once and calling the answer "as of what I had read", which is
true and useless.

### D55.4 — The state is the stream's, and a session's replay does not give one

A session log replays the component's messages, so it gives a restored component the aggregate it had. Other writers may have
appended since. Each start therefore says `Opening` before the host can hand the component anything else, which drops the
aggregate, and then reads the stream. Two sources for one state would have to be reconciled. One of them is not a source.

A command in flight when the process ended is settled by the same read. If the kind was declared idempotent the append is sent
again under its first key. If not, the component is told `Interrupted` and waits for the stream. Both end with the
events stored once, landed or not, with or without a store that takes keys, and with another writer between.

### D55.5 — An answer's step offers only what the sender's step was admitted with

The store's answers are authored by the host, as every first party's are. So when a stale command is decided again, the gate
sees the host asking, and allows it. If the second decision could differ from the first, an agent whose command was
approved for one thing, or was refused and never asked approval at all, would have another thing stored in the host's name.

So the component keeps the text of the events its sender's step offered. An answer's step offers again only events with that
same text. Anything else settles the command as `Moved`, and whoever asked asks again, under their own name. A
command that decided nothing in its sender's step has offered nothing, so an answer's step stores nothing for it.

What lost: carrying the author in the message, which would let a message claim one; and letting a second decision stand
because the command is the same, which is the gap itself. This is tested on both hosts
(`es-component-laws-on-both-hosts`) and not proved: the model has no principals.

### D55.6 — A reaction counts positions, and its commands are keyed on them

A reaction's messages are the feed's records, and a bounded queue may turn one away. Each delivery therefore says which
position was delivered before it. A gap is seen when the next record arrives, and the subscription starts again from the last one
taken. A record that cannot be decoded is told and not passed over, and the reader stays before it, as D53's read models do.

Delivery is at least once. A restored reaction is handed what it took before, and takes none of it again because its model has the
position. What makes its command's effect single is the key, made of the reaction's name and the record's position. A
checkpoint written beside each effect was the alternative: it needs a transaction over two stores to mean more than this does.

One gap is left and stated: a record turned away with none after it is not noticed until one comes.

### D55.7 — The model joins two that exist, and restates neither

`proofs/DeciderComponent.fst` is `update`, clause for clause, run through `StepMachine`'s own dispatch over `Decider`'s own
store. What it proves of a command is that the store and the aggregate end as `Decider.handle_stored` leaves them, so D53's
theorems hold of the component without being proved again; and of every run, that the aggregate held is the fold of a
prefix of the stream. In the run, answers come in any order or never, other writers append between any two acts, a restart
resends or does not, and the gate is any function.

What an opening reads is read after it began, and an effect is answered once at most: the runtime's tokens give both, and the
model takes them as the shape of a run. A copy of the model that lets an opening read before it began is refused by the
prover: the requirement is real, and is why `Opening` is sent before the read.

### D55.8 — The sample is an application, and is not packed

`samples/SeatBooking/` is the worked example, and the evidence that the parts go together. Its events are declared in the
`Fuaran.Core` interface-definition language and generated, so the text it stores is not written by hand. Its scenarios are
one list, run over the memory store on .NET and under Fable and over SQLite on .NET. A process that ends is a second runtime over
the same store and the first one's saved log.

It is built by the solution, is marked as not packable, and no package references it. SQLite, the generator and the
test kit are the sample's and the tests' alone. The package's own dependencies are the four D53 chose.

Known limits, and no claim is made about them. A gate that denies the host's own answer leaves the command in flight until the
next start. Nothing bounds the time a contended command takes, except `Retries`. A stream is read whole at each start.

The change is additive to D53's package, whose existing surface did not have to move, and rides the 0.7.0 draft. Its laws were
seen red first on .NET and under Fable, against ten broken components, performers and reactions.

## D56 — A step's `traceparent` is found through the cause the runtime already records (2027-01-01)

A server wants to say which request caused a step, and a performer wants to send that request's `traceparent` on the
call it makes. Phase 988 gives the remote session both, and changes no type of the runtime.

**What was true.** Every accepted envelope holds the number of the step that caused it, a performer is handed the number
of the step that emitted its effect (D35), and the host is handed a record of every step. So a step's request is the one
at the root of its chain of causes, and no value has to travel with the step. A record is what a replay reads and what
the theorems are about, and a value that changes no decision does not belong in it.

Three things the phase assumed were not so:

- **A resource's event has no cause.** The runtime accepts it with none.
- **A step is not always recorded in the delivery that caused it.** A yield leaves accepted messages for a later
  delivery, an effect answers when it answers, and a parked step is decided when somebody approves it.
- **A refused step is reported before it is recorded**, so a host that logs refusals would have asked too early.

### D56.1 — The value goes with the message, and never with the moment

The session hands each message its own delivery's value as it dispatches it, and keeps the value under the number the
message takes. When the step is decided, a message from outside is given its own, and any other step its cause's. There
is no "value of the delivery being run" anywhere. So a message a yield left behind is not given the value of the
delivery that ran it; a delivery made inside another has nothing to put back, whether it returns or throws; and a
resource's event, or a host's call, cannot pick up the value of a client's call it happened to arrive in.

What lost: **a variable holding the current delivery's value**, set as a delivery begins and restored as it ends. It is
shorter, and wrong in each of those cases. Three laws fail on it.

**Every message from outside passes one function**, the host's `SessionRuntime.Dispatch` included, because a message that
is refused leaves its value under a number that the next message takes. That one replaces it, or clears it.

### D56.2 — What has no value

**A step started by a resource's event has none**, and nor has what it causes. This was ruled on 2027-01-01. What lost:
**the value of the call that started the resource**. A subscription opened by a page's first request emits for as long as
the page is open, and every step of it would name that request.

**A step the host dispatches has none**, inside a client's call too. The host's call is not the client's, the two are
different sources (D54.1), and the host knows which it meant. A host that has a value for its own dispatch cannot give
it: nobody has asked for that, and a member can be added.

**A step the host approves keeps the value it had.** It is the client's step, and is recorded again under the same
number.

### D56.3 — The table, and its bound

`Remote.Traces` is how many steps' values are held, 64 by default, and the oldest goes first. A step that has no value
takes no place, so a resource that emits all day pushes nothing out, and a host that uses none of this holds nothing.
When a step has gone from the table, what it causes afterwards has no value. What lost: **keeping the value with each
effect in flight**, which would outlast the table. What is held would then be bounded by the effects in flight, which
nothing bounds, and the setting would not say what it says.

The values of accepted messages are held apart until their steps are decided, so that a small bound does not drop the
value of a step that has not run. They are bounded by the runtime's queue. A step whose host code throws is never
decided, so the oldest beyond that bound is dropped.

**The bound is a field of `Remote`**, where every other bound of the session is, so the change is breaking: a record
gained a field. The phase was written as additive. What lost: **an overload of `Session.Open` that takes it**, which is
additive, and leaves one of the session's bounds in a different place from the rest for good. The 0.7.0 draft is
breaking already.

The value is a string nobody here reads. Its length is the host's to bound, where it reads the request.

### D56.4 — Asking

`Session.TraceparentOf` takes a step's number, which a host and a performer both have. It is known before the host's
`Report` of a refusal or its `Record` is called, and before the step's effects are performed. The first `Decide` of a
step runs before that, and is answered `None`. The table is one immutable map, replaced whole, so a reader on another
thread never sees one half changed; otherwise it is answered as D54.6 says of the session's other members.

**`ReceiveTraced` is a member of its own.** An overload of `Receive` would have made `session.Receive`, passed as a
function, ambiguous in places that compile today. `Call` would have been the wrong place: it is what the client wrote,
and the value is the request's.

### D56.5 — What is claimed, and what is not

The laws are in `RemoteTests.fs`, on .NET, and each that does not need two threads runs under all three choices of
`Threads`. Each was seen red with both members doing nothing, and again with one rule broken at a time. They are tests,
and nothing is proved. The same run with a value and without one writes the same bytes to a session log.

A remote session cannot be restored: `Session.Run` always boots, and `Runtime.Resume` answers a runtime, which no
session takes. So "a restored session has no values" is shown by a second session that continues the first's log and has
none of its values. That shows they are not in the log and not shared between sessions; it does not show a restore.

Under Fable nothing is claimed (D36.9). The sources use what the rest of the package uses, and no leg compiles them.

## D57 — A session log is read strictly, and a model's shape is read through its containers (2027-01-02)

Phase 858. The entry codec trusted a count it read and the thread's culture; a replay let a restore cancel a step that
was never waiting; and a hot reload compared two models' types by name where an array, a tuple or a map held them.

### D57.1 — A list's count is checked before the list is read

`EntryCodec.decode` refuses a count below zero, and one above the number of strings left, before it reads an item, and
the message names the count. Every item takes at least one string, so the second check refuses nothing that could have
been read, and a count of two thousand million costs nothing. The items are then read in a loop.

Before, a count of -1 never met the zero that ended the recursion, and read past its list until something did not
parse. A long list took a stack frame or more for each item: on .NET in Release the calls were turned into jumps, and
in Debug and under Node 20,000 items overflowed. So the law for it says nothing when it is run on .NET in Release
alone. What lost: **a limit on a list's length**. The log is the host's own, and its entries are as long as its
messages.

`Log.witness` settles a boot's list with the same recursion, and had the same overflow one step later, so an entry that
decoded could still not be replayed. It is a loop too.

### D57.2 — Integers are read under the invariant culture

F#'s `string` writes an integer the same under every culture. `TryParse` without a culture reads it under the thread's.
.NET forgives a culture whose minus sign is another dash (U+2212, the Nordic ones), and does not forgive one with a
direction mark before its hyphen, which the Arabic and the Hebrew cultures have. An entry with a negative integer
was then refused. The sequences and times of an ordinary log are not negative, so it took a clock before 1970 or a
damaged entry to see it. Fable has no cultures, and refuses to compile the call with one, so there it is made without.

### D57.3 — A step cancelled by a restore must have been waiting

A resumed boot settles three things. Sending an effect again and interrupting one both asked whether the effect was
outstanding, and answered `ReplayFault.NotOutstanding` when it was not. Cancelling a parked step asked nothing. It now
asks, before it reads the component's answer, as the other two do, and answers `ReplayFault.NotParked` with the step's
sequence. Each settlement is checked against what the ones before it left, so a second cancelling of one step is
refused.

**It is a new case, and so a breaking one.** What lost: **`NotOutstanding` with the step's sequence and some position**.
It is additive, and it says a thing that is not so: no effect is meant, and a host that reads the two numbers would look
for one. The 0.7.0 draft is breaking already.

`Log.restore` cancels what the fold holds as parked, once each, so no log this package wrote is refused.

### D57.4 — The `DEBUG` guard on hot reload stays

The phase was written to remove the guard, on the ground that a package compiled from source by a consumer's Fable
never sees `DEBUG`. It does: `fable watch`, the development server, defines it for the packages it compiles as for the
application. A project that takes the published 0.6.0 and runs under `dotnet fable watch` has hot reload on. Where it
is off, nothing is registered and nothing is carried, so there is no model to mismatch. And D29.7 decided that a
production bundle carries none of this code, which the gate checks. What lost: **`shapeOf` outside the guard and the
rest within it**. It would put reflection over every model's type in a production bundle, to answer a question that
only the guarded code asks.

### D57.5 — What a shape reads, and what it does not see

A shape is the type's name, then an array's element type, a generic type's arguments, a record's fields and a union's
cases with theirs, each type in turn. A tuple, a list, an option, a set, a map and a function are generic types, so one
rule reads all of them, on both hosts.

**A type is read where it is first met, and named wherever it is met again.** That ends a type that refers to itself and
two that refer to each other, and it keeps the cost to one reading of each type, however many ways lead to it. The
fixed depth of D29.7, six, is gone: it hid whatever was edited below it. What lost: **a set of the types on the way down only**,
as before. It ends the same recursions, and without the depth limit it reads a type once for each way to it.

**The set holds a name built here, and not `FullName`.** Under Fable an anonymous record's `FullName` is empty, so two of
them would be one type, and the second would never be read. Its name here is its fields.

**One limit remains.** `Nest<'a> = Flat of 'a | Deeper of Nest<'a * 'a>` is a new type at every level, and no set ends it.
So below four instantiations of one generic type, a fifth is named and its arguments are read, and its definition is
not read again. By then the definition has been read with four arguments.

What a shape does not see, so that an edit to it carries the old model:

- **What is inside a type that is neither a record nor a union:** a class's or an interface's members, and an enum's
  names and values.
- **On .NET, a record or a union whose representation is private**, which reflection answers as a class. Under Fable it
  is read.
- **What the compiled program does not hold:** a unit of measure, and under Fable the difference between a tuple and a
  struct tuple.
- **A change of meaning** in a field that keeps its name and its type.
- **Below the limit,** whether a field of a generic type is its first argument or its second, where all four
  instantiations read were given the same type for both.

### D57.6 — What is claimed

The laws are in `SessionLaws.fs` and `ReactLaws.fs`, and each was seen red on the unchanged code: the codec's and the
replay's on .NET and under Node, the two long lists as an overflow in Debug and under Node, the culture's on .NET, and
the shape's on both hosts. They are tests, and nothing is proved. A shape is compared across two modules that hold the
same types before and after an edit, with the module's name taken out, because one program cannot hold two builds of one
type.

## D58 — A decision keeps the registry it built from a list of restrictions, for that list and no other (2027-01-02)

Phase 859. A step cost the same work whether it asked for anything or not, and some of that work was the same work at
every step. This entry records what is kept between steps, why none of it can go stale, and what was looked at and left
alone.

### D58.1 — The registry is kept for the list it was built from

A gate asks the host for a principal's restrictions at every step (`Gate.Restrictions`), and builds the principal's
registry from the host's and that list. The build walks every kind when a restriction is `Only`. Keeping the registry
is the obvious saving, and a kept permission is the obvious danger: the host's function may answer differently at the
next step, and a restriction it adds must decide that step.

**The rule.** The function `Gate.decide` answers still asks the host at every step that invokes something. It uses a
registry it holds only when the list it was handed is the very list that registry was built from: the same object,
compared by reference and not by content. Otherwise it builds one.

**Why that is safe.** A registry is a function of two things: the gate, which is a record of immutable fields and one
for the life of the decision function; and the list, which is an immutable list of immutable restrictions. The same
list therefore gives the same registry, and a changed answer is a different list. It is not a function of the
principal, so the principal is not part of the key, and two principals handed one list share one registry. A `Gated`
restriction holds a function of the host's own, which may read anything: the registry holds that function and calls it
at every step, so nothing it answers is kept. An empty list is the host's registry itself.

**At most eight are kept, the newest.** A host may have any number of principals. One that makes a new list at each
call gets no saving and holds eight lists it has done with.

**What a host does to have the saving:** answer one list for as long as it means one thing, from a value and not from a
list expression inside the function. And apply `Gate.decide` once to its gate: what is kept belongs to the function it
answers.

What lost:

- **A cache keyed by the principal.** It is stale at the first change. A law changes the host's answer between two
  steps, and was seen red against it.
- **Comparing lists by content.** A `Gated` restriction holds a function, and functions have no equality.
- **A field on `Gate` to hold what is kept.** `Gate` is a public record, and a new field breaks every construction of
  it.
- **Keeping registries across the calls of `Gate.decideUnder`.** Given its gate, its ceilings and a step it answers at
  once, and it has nowhere to keep anything without a new public function. Within one decision it builds a registry for
  each list once, where a ceiling took two and an approver two.

### D58.2 — A step that invokes nothing builds no registry, and the host is not asked for one

Core reads a registry once for each invocation, so with none there is nothing to read. The step is given an empty
registry, which refuses whatever is asked of it. Everything else is decided as it was: the policy for the author and
for each ceiling, the grant's expiry and generation, the staging and the approval, and the approver's own policy.

**One consequence.** `Gate.Restrictions` is not called for such a step. A host whose function also counts, or throws
for a principal it does not know, no longer does so for a step that invokes nothing. Who may take such a step is the
policy's to say, and the policy is asked.

### D58.3 — The view is kept for the model it was computed from

`View` is a pure function of the model, so the runtime computes it once for each model installed, and hands the host
the same view at every drain until a commit moves the model. Moved is what D43.3 says: an `update` ran, and what it
left is not the instance installed. A model that is a value has no identity to compare on both hosts, so it counts as
moved whenever an `update` ran, and its view is computed again. A view that throws leaves nothing kept. A terminated
runtime keeps none. `Host.Render` is still called once for each drain, which is what `machine-one-render-per-drain` is
about.

**One consequence.** A `View` that reads something besides the model, or a model changed in place, shows the old view
until the model moves. A component was never allowed either (its members are pure functions), and this is the first
place it shows.

### D58.4 — The rest is work done once

None of these keeps anything that could change. A runtime, a decision function and a replay index the kinds they were
given, and the first of two with one id is the kind. A chain's follow-ups wait in two lists, so each is moved once. A
lifted child's key is hashed at the lift. A child that wants no resource has none prefixed. An entry is written into
one text. A commitment key holds its two padded blocks in place of its bytes. They are key material as the bytes were.

### D58.5 — Four claims not acted on

- **`ModelStore.useSelector` subscribes again at each render.** It does not: `Subscribe` is one function for the
  store's life. Nothing was changed, and a law now counts the subscriptions.
- **An empty prefix needs no work in `prefixResources`.** It does: an empty prefix is a segment of the key, and leaving
  it out would change every key under it.
- **The interpreter walks a step's effects twice, and the gate decides in batches over a host's kinds.** There is no
  such code.
- **A long chain is quadratic.** It was linear. A wide one was not (D58.4).

### D58.6 — What is claimed

The laws are in `GateLaws.fs`, `RuntimeLaws.fs`, `SessionLaws.fs` and `ReactLaws.fs`. They count: calls of
`Restrictions` and of `View`, subscriptions, and on .NET the bytes allocated. None reads a clock. Each that counts a
saving was seen red on the unchanged code. Each that holds a behaviour as it was is green there, and was seen red
against a wrong version. They are tests, and nothing is proved: no model changed, and the differentials agree as they
did. Finding a kind by its index and hashing a key once leave nothing to count, so the laws hold only what they answer.

## D59 — A session log is kept in any stream store, and an append that fails says how (2027-01-02)

Phase 873. The session's own store over a file appended text with no flush, held nothing, and let two processes write one
log. The stream-store library has a file store that does all three properly, and it has a port a host's own store can
stand behind. This entry records how the session log uses it. What a session records and how it replays is D28's, and
is unchanged.

### D59.1 — One function, `Store.ofStreamStore`, and no file here

A log is one stream, bound by the library's own binding for a Core op-stream (`Bound.ofStream`), so a row's body is the
line `Store.lines` writes and the chain is the one a log in memory has. The package references the port and the binding.
It references no store: which one is trusted with a log is the host's to say. `Store.file` is deleted and not kept
beside the library's, since a second file store is a second set of promises about a crash.

### D59.2 — Every append is made at the head its record hangs from

The head is in the record: the empty head for the first, and otherwise the record's place and its previous hash. So the
store holds no state, and no append is unguarded. A refused append is not tried again and not rebuilt against the head
it was told. A record hangs from a head because the step was taken on the model that head stands for, and after another
writer's step that model is no longer the log's.

`Records` asks for the head first, and then for every row up to it. A stream whose first rows were compacted away would
otherwise read as a shorter log, and one compacted to its head as an empty one, over which a session would have opened.

### D59.3 — The fault is a closed union, and two cases say nobody knows

`AppendFault` has six cases. The line that matters runs between the cases that wrote nothing (`Stale`, `Held`,
`Unavailable`, `Unwritable`) and those after which the log may hold the record (`Indeterminate`, `Unanswered`), and
`AppendFault.mayHaveLanded` draws it. `Unanswered` is the session's own: the library's replies come through a callback,
a session records within a call, and a store that answers after it may still write. It is kept apart from
`Indeterminate` because the remedy differs: that store serves no session at all. An exception out of a store or of a
host's function is `Indeterminate`, for it says nothing of what was written first.

`Store.Append` answers the fault. `Host.Record` still answers nothing, so `Session.Record` raises it, as the one
exception `NotRecorded`. That is a class and not an F# exception: under Fable the message an F# exception overrides is not
the one JavaScript shows, and a law saw it empty.

**A failed append leaves the session as it was:** its head, its count, and the settlements a resumed boot carries. What a
step withheld is handed to the host's vault when the log may hold the step, and not otherwise. A restore over a row that
landed unseen asks for those values, and without them the log cannot be replayed.

What lost:

- **A text, or the library's own refusal, as the fault.** A host cannot act on a text. `BoundRefusal` has no case for a
  store that answers later, and puts the storage's faults and the record's own side by side.
- **Waiting for a store that answers later.** Nothing waits under JavaScript.

### D59.4 — The record is walked before it is written

`Bound.append` under `Admission.Full` hashes the record again. Counted for each step: in memory one encoding and one
hash, as lines two and one, in a stream three and two; with `Admission.Off` a stream would cost what lines do.

**`Full` is chosen.** What it buys is a fault at the first step instead of at the restore. The chain hash is given twice,
in the session's options and to the store. Where the two differ, every record is at the head the store expects, so the
guard passes it, and the log is refused as broken only when it is next opened, which is when it is needed. A law opens
a session over such a store, and was seen red under `Off`. The price is one encoding and one hash of one entry.

### D59.5 — `Store.inMemory` and `Store.lines` stay as they are

- **`Store.inMemory`** is a list. Over the library's memory store it would encode, hash and decode every entry to keep it
  in the same memory, and it would need the chain hash, which its signature does not take. Nobody else can reach it, so
  there is no second writer to guard against.
- **`Store.lines`** is how a browser host keeps its log in storage of its own, and how a host with a log written by
  `Store.file` goes on with it. It guards nothing, and says so.

### D59.6 — What is claimed

The laws are in `SessionLaws.fs`. Those that need a store run twice, over `Store.inMemory` and over a stream of the
library's memory store, on .NET and under Node. The guard, each fault and the hold have laws of their own on both hosts;
the memory store claims no hold, so there it is wrapped in one. On .NET the library's file store is run for real, with
its lock file held by another open, which is what another process has. Each was seen red against a wrong version. They
are tests, and nothing is proved.

**What this does not settle.** The runtime installs a step before it records it. After any fault its model is a step
ahead of the log, and the host drops it and restores.
