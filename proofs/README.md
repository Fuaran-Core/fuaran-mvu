# The proof leg

The kernel's three parts, the runtime's step machine, its gate and the event-sourcing package are each held to an F\* model: `Drain.fst` (the
drain buffer), `FixedRing.fst` (the fixed-capacity ring), `KeyedDiff.fst` (the keyed resource diff),
`StepChain.fst` (the chain of a step, with its fuel), `StepMachine.fst` (the step machine over it:
acceptance, the step decided whole, the drain with its one render, resources with their tokens,
termination) and `Authority.fst` (the gate: a principal's registry as the host's tightened, the step decided as
the join of the policy, the grant verdict and every invocation's registry verdict, and the grant presented — with
Core's join as a parameter under Core's own definition as the premise). A seventh model, `ArrayRing.fst`, is the
fixed-capacity ring as array code, written in Pulse and proved against `FixedRing.fst`; its extraction is the ring
the kernel ships (see [the ring the kernel ships](#the-ring-the-kernel-ships)). The eighth, `Decider.fst`, is event
sourcing: an aggregate's fold, a command handled over a store with and without keys, the bounded retry with other writers
between its acts, a run of interleaved writers, and a read model caught up as its feed grows. The ninth,
`DeciderComponent.fst`, is that on the loop: the aggregate's component run through the step machine over the event-sourcing
model's store, one command at a time and then any run with other writers, openings and restarts. What each proves, what is only tested, what
is assumed and what is policy is the claims ladder, [`../proofs.json`](../proofs.json), one row per claim, held to
this tree by the `Proofs.Ladder` test family.

## How the leg runs

`pwsh ./proofs/check.ps1` is the leg; `pwsh ./run.ps1` runs it as its `proofs` stage. The leg is the
Fuaran.Core proof kit, on its **custard** leg: `proofs-kit.json` pins ONE release asset of that kit by
sha256, `check.ps1` (copied once from the kit's template and edited at its three declarations) downloads
it into the gitignored `.kit/`, refuses any other bytes, unpacks it fresh and runs the kit's engine from
it. The engine installs the pinned prover (F\* `v2026.10.11`, Z3 4.13.3, hash-pinned per operating
system) under the gitignored `.fstar/v2026.10.11/`, then:

1. **Checks** every model in `modules.json`'s roster from a cold cache, under `--z3rlimit 40 --quake 3
   --report_assumes error`, and measures each against its declared budget (the six list models of the kernel, the
   step machine and the gate together take about twenty seconds on the development machine; the step machine is the largest
   of them at five, the gate's model at about one; the array ring was seeded at twelve on a contended machine, and the
   event-sourcing model at thirty-eight; the component's model, the largest here, at a hundred and four on a busy one). `-Runs 3` (`run.ps1
   -ProofRuns 3`) repeats it; `-Strict` makes an incomplete budget declaration red.
2. **Extracts** every model in ONE Custard run (`--codegen FSharp --custard_split`), and holds
   `oracle/` byte for byte to what the prover writes: `Drain.fs`, `FixedRing.fs`, `KeyedDiff.fs`,
   `StepChain.fs`, `StepMachine.fs`, `Authority.fs`, `ArrayRing.fs`, `Decider.fs`, `DeciderComponent.fs`, the support library `FStarCustard.fs` and
   `Custard.fsproj`, and nothing else. `oracle/` is never edited
   and never formatted; a model edit without `-Extract` is a red leg. The oracle project is built as
   generated and checked for independence: it reaches FSharp.Core, Prims and its own modules, and no
   production code, so a differential can never compare production with itself. One extraction is also
   production code: the kernel compiles a byte copy of `ArrayRing.fs`, and no differential runs that
   extraction beside the kernel's ring, because the two are one text.
3. **The Fable side** (`../tests/Fuaran.MVU.Tests/Fable/`): the leg cuts the stand-in for the support
   library from the generated file, holds it byte for byte, transpiles the project with the repository's
   `fable` tool and runs its runner under Node. The runner checks the models' answers outright and holds
   their fingerprint over a fixed corpus to the value the .NET host computes.
4. **The host step**: `dotnet run --project tests/Fuaran.MVU.Tests -- --filter Proofs.Oracle` (the
   differentials: the extracted kernel models beside the shipped kernel over generated sequences, the
   extracted step machine beside the shipped `Runtime` over generated envelope scripts, the extracted gate beside the
   shipped `Gate`, the extracted event-sourcing model beside the shipped package over the memory store, the extracted component model beside the shipped component on the shipped
   `Runtime`, and the fingerprint) and `--filter Proofs.Ladder` (the ladder held to the tree, and the kernel's copy of
   `ArrayRing.fs` held to the extraction byte for byte).

The differential also runs under Fable, with the kernel's laws, from `../tests/Fuaran.MVU.Tests/Node/`
(`run.ps1`'s `fable` stage) — a test host, which may reach production; the Fable oracle directory
above may not.

## The rosters of broken variants

A theorem is about the code that ships only as far as a differential ties the two, so each differential has to be one
that could fail. Four of them hold a roster for that: `StepDifferential.roster` (fourteen broken runtimes),
`GateDifferential.roster` (thirteen broken gates, eight asked alone and five under the runtime),
`DeciderDifferential.roster` (nine broken aggregates and read models) and `ComponentDifferential.roster` (six broken
components and performers), in `../tests/Fuaran.MVU.Tests/Shared/`. Each variant is the shipped code with one proved rule broken, and its case passes
when the differential refuses it. Four things hold of every variant:

- **It is broken from outside.** A step machine variant changes the component, the interpreter or the host the shipped
  `Runtime` is given, or stands in front of its members; a gate variant changes what the shipped gate reads or its
  answer; an event-sourcing variant changes what the shipped functions are given, the store among it, or what they answer. The library has no switch for one.
- **It is refused for its rule.** The case names the comparison that must disagree, and looks for it among those of
  the first operation that differs. A variant that goes red for another reason fails.
- **The shipped code is green at the same seed**, by the same comparison.
- **It runs on both hosts**, in the same lists as the differentials themselves.

The ladder names every variant: the rows `step-machine-agrees-with-runtime`, `gate-agrees-with-model`,
`es-agrees-with-model` and `es-component-agrees-with-model` list each case under the proved row whose rule it breaks, with the count, and name each proved property that has no variant,
with the reason. There is one, `chain-fuel-monotone`. `Proofs.Ladder` holds the lists to the tree both ways, so a new
proved row of these models is red until it has a variant or a reason. A model edit that adds a theorem adds one of the
two in the same change.

The step machine is driven by two scripts. In the first each envelope is drained before the next arrives, so no backlog
forms; the second offers bursts behind one drain to a queue of five, in drains of two, because the rules about order,
yielding and a full queue cannot be broken where there is never more than one envelope waiting.

A variant shows that the comparison sees one way of breaking a rule. It does not show that it sees every way, and it
proves nothing about the model. The kernel's differentials (the drain, the ring, the diff) have a control of another
kind: a wrong reference that the model must disagree with.

## The ring the kernel ships

`ArrayRing.fst` is the ring as heap code: a Pulse vector, two boxed heads and a boxed flag. One abstraction,
`is_ring`, says which model ring (`FixedRing.ring`) a heap ring stands for, and each operation's own signature
says its diagram commutes: `create` with `FixedRing.create`, `push` with `FixedRing.push`, `pop` with
`FixedRing.pop`, and the four observers with the model's unread contents and capacity. `ring_wf` hands a caller
the model's well-formedness, so every theorem of `FixedRing.fst` is about the array ring too.

The kernel compiles the extraction itself: `../src/Fuaran.MVU.Kernel/ArrayRing.fs` is a byte copy of
`oracle/ArrayRing.fs` (the package ships each source by its own name, so it cannot be a link), held to it by the
`Proofs.Ladder` family; after a model edit and `-Extract`, copy the new extraction over it. `Ring.fs` is the shell:
it holds the capacity floor and ceiling, makes the backing array and converts between `int` and the heads. The
shell is not proved. It is tested by the ring differentials: the extracted list model beside the shipped ring, and
the shipped ring beside the hand-written ring it replaced (`../tests/Fuaran.MVU.Tests/Shared/HandWrittenRing.fs`),
on .NET and under Fable.

Two choices in the model are there for the hosts, and each was measured or refused before it was made
(DECISIONS.md D25.6 has the numbers):

- **The heads are 32-bit machine integers, not machine sizes.** A machine size extracts to a 64-bit integer, which
  Fable represents as a BigInt: six to eight times the time per operation under Node, and an allocation on every
  one. A 32-bit integer is a plain number there. Only the array access converts a head to a size.
- **`create` adopts its backing array instead of allocating it.** A Pulse allocation extracts to a call into
  FSharp.Core's `Array` module, which the leg's independence guard refuses in an extracted file. So the shell
  makes the array, and `create` requires what it must hold.

## What is in each model

Every list model opens nothing but a sibling model (`StepMachine` opens `StepChain`; `DeciderComponent` opens `Decider`, `StepChain` and `StepMachine`; `Authority` and
`Decider` open nothing): its list
helpers are its own, so the extraction references `Prims` and the sibling and nothing else, and the Fable stand-in
needs the `Prims` block alone. The step machine's model takes `update`, `resources` and `decide` as
parameters, so the differential drives the extraction with the same functions it drives the runtime with. The gate's model takes
Core's `join` as a parameter under the premise that it is Core's definition (`is_join`), the host's gates as one
function and the policy's verdict as a value, so the differential hands it Core's own `PolicyDecision.join` and
the fingerprint the one-line join written out; what it does NOT model — the approver (Core's self-approval refusal,
tested), the guidance text, the destination as a field, the runtime's lookup of the parked step — is its header's
last section and the ladder's `gate-grant-covers-one-step` boundary. `ArrayRing` is the exception to the first
sentence: it opens Pulse's library and F\*'s machine integers beside `FixedRing`, and its extraction names none of
them (an array, two reference cells, `uint32`), so the stand-in is unchanged.
The event-sourcing model takes `decide`, `evolve` and the chain's hash as functions, and assumes nothing of the hash, so
the differential hands it Core's own and compares records whole; what other writers do between a retry's acts is a function
too, under the hypothesis that it only appends. What it does NOT model — a record's text, a store that fails, a row that
does not decode, a stream compacted under its reader — is its header's last section and the `es-laws-on-both-hosts` row.
The component's model takes the decider, the event's text and the gate as functions, and its acts are a list: what is said, which
effect is performed and how the store answers, which answer is delivered, what another writer does, and a restart. It does
NOT model who sent a message, the texts, the feed or the resource plan; its header says so, and the rows
`es-component-laws-on-both-hosts` and `es-reaction-takes-each-record` test them.
What the step machine's model does NOT cover — the boot, the identity skip, `Resources` throwing, a throw while a
step is described (`description-throw-refuses-step`), a held start, the `DrainEnded` hook, envelopes accepted
synchronously inside a step, approval and rejection of
parked steps, the stamp, the check of a reply's message kind against its kind's `Replies` (a refusal as
`ReplyUndeclared`) and the placement a performer is handed — is the ladder's `step-machine-boundary` row, and
each is a case of the `RuntimeLaws` family. The model has no performer, no reply delivery, no message kinds and
no reply tokens, so the last two are tested, not proved (`runtime-replies-and-placement`, and
`session-restore-keeps-placement` for the placement kept across a restore). Every model sets `--fuel 0 --ifuel
0` and raises them per section. The theorems and what each requires are in the models' headers and in
the ladder's rows; the headers of the models that descend from Fable.Elmish
code also say what each takes from it and what is new.

## Budgets

`modules.json` declares each module's cold-run budget, seeded from the slowest cold run observed at two
times the measurement and floored at twenty seconds. The leg prints the measurement beside the budget
on every green line; an overshoot is a recorded cost finding, never a red leg.
