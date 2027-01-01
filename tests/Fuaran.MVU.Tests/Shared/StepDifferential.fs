// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 Diametrical Ltd

/// The step machine's differential (Phase 647, t6 and t8): the extracted `StepMachine` model
/// (proofs/oracle/, compiled from what the prover writes) run beside the shipped `Runtime` over generated
/// envelope sequences — dispatches, events from instances live and revoked, terminations — and required to
/// agree on the model installed, the effects handed over and their order, the refusals, the parked steps,
/// the running instances and the render count. One script queues an envelope at a time; a second queues several
/// behind one drain, over a bounded queue and a small drain bound, so a backlog, a full queue and a yield occur.
/// The roster at the end is the evidence that the comparison can tell: one broken runtime per proved property,
/// each of which it must refuse. Host-neutral: the Expecto suite runs it on .NET under the
/// proof leg's `Proofs.Oracle` filter, and the Node runner runs it under Fable.
module Fuaran.MVU.Tests.StepDifferential

open Fuaran.MVU
open Fuaran.MVU.Tests.Check
open Fuaran.MVU.Tests.Rand

/// The test component, in integers: a deterministic update with a few effects and follow-ups per message,
/// one message that loops (and so runs over the chain's fuel), resources read off the model's bits, and a
/// decision read off the proposal's sums. Both sides compute from these same functions.
module private Subject =

    let chainFuel = 8

    /// `update`: the next model and the steps, as plain integers.
    let next (m: int) (x: int) : int * (Choice<int, int> list) =
        let m' = (m * 31 + x + 7) % 1000
        let h = (m' * 17 + x) % 10
        let effects = [ for i in 0 .. (h % 3) - 1 -> Choice1Of2(m' + i) ]

        let follows =
            if x = 42 then
                [ Choice2Of2 42 ]
            elif h = 4 then
                [ Choice2Of2((x + 1) % 50) ]
            elif h = 9 && x < 25 then
                [ Choice2Of2(x + 1); Choice2Of2(x + 2) ]
            else
                []

        m', effects @ follows

    /// The wanted resources of a model: keys 0 to 2 by the bits of `m / 7`, each under a description.
    let wanted (m: int) : (int * int) list = [
        for k in 0..2 do
            if ((m / 7) >>> k) &&& 1 = 1 then
                yield k, (m / 50) % 2
    ]

    /// The decision, from the effects' sum and the plan's size.
    let decide (effects: int list) (starts: int) (stops: int) : int =
        (List.sum effects + starts + stops + 3) % 11

/// The shipped side.
module private Shipped =

    let subject: Component<unit, int, int, int, int, int> = {
        Init = fun () -> 0, []
        Update =
            fun _ x m ->
                let m', steps = Subject.next m x

                m',
                steps
                |> List.map (fun s ->
                    match s with
                    | Choice1Of2 e -> Do e
                    | Choice2Of2 f -> Then f)
        Resources =
            fun m ->
                Subject.wanted m
                |> List.map (fun (k, d) -> ResourceKey.constant (string k), d)
                |> Map.ofList
        View = id
    }

    let decide: Decide<int, int> =
        fun proposal ->
            match
                Subject.decide
                    (List.map snd proposal.Effects)
                    (List.length proposal.Starts)
                    (List.length proposal.Stops)
            with
            | 0 -> Deny "scripted"
            | 1 -> NeedsApproval
            | _ -> Allow

/// The model side, through the extraction.
module private Modelled =

    let update (m: bigint) (x: bigint) : StepChain.pair<bigint, StepChain.step<bigint, bigint> list> =
        let m', steps = Subject.next (int m) (int x)

        {
            StepChain.pair.first = bigint m'
            StepChain.pair.second =
                steps
                |> List.map (fun s ->
                    match s with
                    | Choice1Of2 e -> StepChain.Do(bigint e)
                    | Choice2Of2 f -> StepChain.Then(bigint f))
        }

    let resources (m: bigint) : StepMachine.want list =
        Subject.wanted (int m)
        |> List.map (fun (k, d) -> {
            StepMachine.want.wkey = bigint k
            StepMachine.want.wdesc = bigint d
        })

    let decide (p: StepMachine.proposal<bigint>) : StepMachine.decision =
        match Subject.decide (List.map int p.effects) (List.length p.starts) (List.length p.stops) with
        | 0 -> StepMachine.Deny
        | 1 -> StepMachine.Park
        | _ -> StepMachine.Allow

/// One operation of a generated script.
type private Op =
    | Dispatch of msg: int
    /// `first` is dispatched, and `rest` while the drain it opened renders: they queue behind that drain.
    | Burst of first: int * rest: int list
    | EmitToken of token: int * msg: int
    | Terminate

let private script (seed: int) (steps: int) : Op list =
    let rand = Rand seed

    List.init steps (fun _ ->
        let r = rand.Next 100

        if r < 70 then Dispatch(rand.Next 50)
        elif r < 96 then EmitToken(1 + rand.Next 6, rand.Next 50)
        else Terminate)

/// What a script runs under: the most steps a drain processes, the queue's bound (`None` grows), and the script.
type private Setup = {
    DrainFuel: int
    Capacity: int option
    Script: int -> Op list
}

/// One envelope at a time over a growing queue, with a drain bound nothing reaches.
let private oneAtATime = {
    DrainFuel = 100000
    Capacity = None
    Script = fun seed -> script seed 60
}

/// Bursts behind one drain: up to seven envelopes offered to a queue of five, in drains of two.
let private inBursts = {
    DrainFuel = 2
    Capacity = Some 5
    Script =
        fun seed ->
            let rand = Rand seed

            List.init 40 (fun _ ->
                let r = rand.Next 100

                if r < 70 then
                    Burst(rand.Next 50, [ for _ in 1 .. rand.Next 8 -> rand.Next 50 ])
                elif r < 98 then
                    EmitToken(1 + rand.Next 12, rand.Next 50)
                else
                    Terminate)
}

/// What a runtime is assembled from: every seam a variant can break a rule through, from outside.
type private Parts = {
    Component: Component<unit, int, int, int, int, int>
    Interpreter: Interpreter<int, int, int>
    Host: Host<int, int, int, int, int>
}

/// A runtime as the comparison drives it: the runtime, and the three members a variant answers for itself.
type private Driven = {
    Runtime: Runtime<unit, int, int, int, int, int>
    InstanceOf: ResourceKey -> int option
    Terminate: unit -> unit
    IsTerminated: unit -> bool
}

/// The shipped runtime over its parts, nothing changed.
let private shipped (parts: Parts) : Driven =
    let runtime = Runtime(parts.Component, parts.Interpreter, parts.Host, ())

    {
        Runtime = runtime
        InstanceOf = runtime.InstanceOf
        Terminate = runtime.Terminate
        IsTerminated = fun () -> runtime.IsTerminated
    }

/// Drive a runtime and the model over one script, comparing after every operation.
let private run (setup: Setup) (assemble: Parts -> Driven) (expect: string -> bool -> unit) (seed: int) =
    // The shipped runtime over a scripted interpreter whose effects are signals (so only resource starts
    // issue tokens) and whose resource emitters are kept by the token the runtime issued.
    let handed = ResizeArray<int>()
    let emitters = System.Collections.Generic.Dictionary<int, int -> unit>()
    let pendingEmitters = ResizeArray<ResourceKey * (int -> unit)>()

    let kind = {
        Fuaran.MVU.Testing.HarnessOptions.testKind with
            Id = "test"
    }

    let interpreter: Interpreter<int, int, int> = {
        Kinds = [ kind ]
        Effect =
            fun e -> {
                Invocation = {
                    Kind = "test"
                    Args = None
                    Destination = Local
                }
                Perform = fun _ -> Signal(fun () -> handed.Add e)
            }
        Resource =
            fun key _ -> {
                Invocation = {
                    Kind = "test"
                    Args = None
                    Destination = Local
                }
                Start =
                    fun emit ->
                        pendingEmitters.Add((key, emit "test"))

                        { new System.IDisposable with
                            member _.Dispose() = ()
                        }
            }
        Refused = fun _ -> None
        Lost = fun _ _ _ -> None
        DrainEnded = ignore
    }

    let mutable renders = 0
    // The rest of a burst, dispatched from inside the next render.
    let mutable pending: int list = []
    let mutable onRender: unit -> unit = ignore

    let host: Host<int, int, int, int, int> = {
        Host.create (fun () -> 0L) 1UL (fun _ ->
            renders <- renders + 1
            onRender ()) with
            Decide = Shipped.decide
            Fuel = {
                Fuel.defaults with
                    Chain = Subject.chainFuel
                    Drain = setup.DrainFuel
            }
            Queue =
                match setup.Capacity with
                | Some capacity -> Queue.bounded capacity
                | None -> Queue.growing 16
    }

    let driven =
        assemble {
            Component = Shipped.subject
            Interpreter = interpreter
            Host = host
        }

    let runtime = driven.Runtime

    onRender <-
        fun () ->
            let queued = pending
            pending <- []

            for msg in queued do
                runtime.Dispatch(msg, User "u") |> ignore

    runtime.Start()
    let bootRenders = renders

    // Bind every emitter issued during the last operation to the token the runtime gave its instance.
    let bindEmitters () =
        for key, emit in pendingEmitters do
            match driven.InstanceOf key with
            | Some token -> emitters.[token] <- emit
            | None -> ()

        pendingEmitters.Clear()

    // The model.
    let mutable st: StepMachine.st<bigint, bigint, bigint> = StepMachine.initial 0I
    let mutable modelRefusedAtAcceptance = 0

    let bounded = setup.Capacity.IsSome
    let capacity = setup.Capacity |> Option.defaultValue 0 |> bigint
    let drainFuel = bigint setup.DrainFuel

    /// The model's answer to an offer: the state after it, and whether the envelope was accepted.
    let took (answer: StepChain.pair<StepMachine.st<bigint, bigint, bigint>, bool>) =
        st <- answer.first

        if not answer.second then
            modelRefusedAtAcceptance <- modelRefusedAtAcceptance + 1

    let modelDispatch (msg: bigint) (src: StepMachine.source) =
        took (
            StepMachine.dispatch
                bounded
                capacity
                drainFuel
                (bigint Subject.chainFuel)
                Modelled.update
                Modelled.resources
                Modelled.decide
                st
                msg
                src
        )

    /// What queued behind an open drain: each message accepted or refused, then the drains that follow, one after
    /// another until nothing waits, as the host runs a yield's continuation at once.
    let modelQueue (msgs: int list) =
        for msg in msgs do
            took (StepMachine.accept bounded capacity st (bigint msg) StepMachine.External)

        while not st.queue.IsEmpty do
            st <-
                StepMachine.drain
                    drainFuel
                    (bigint Subject.chainFuel)
                    Modelled.update
                    Modelled.resources
                    Modelled.decide
                    st

    let compare (i: int) (op: string) =
        let where = sprintf "seed %d op %d (%s)" seed i op
        expect (where + ": the same model") (bigint runtime.Model = st.model)
        expect (where + ": the same effects handed over, in order") (List.ofSeq handed |> List.map bigint = st.handed)
        expect (where + ": the same render count") (bigint (renders - bootRenders) = st.renders)
        expect (where + ": the same acceptances") (runtime.Sequence = int64 (st.next_seq - 1I))
        expect (where + ": the same acceptance refusals") (runtime.RefusedAtAcceptance = modelRefusedAtAcceptance)

        let runtimeRefused =
            runtime.Log
            |> List.choose (fun r ->
                match r.Of, r.Outcome with
                | Step envelope, Refused _ -> Some(bigint envelope.Sequence)
                | _ -> None)

        expect (where + ": the same refused steps") (runtimeRefused = st.refused)

        expect
            (where + ": the same parked steps")
            (runtime.Parked |> List.map (fun p -> bigint p.Envelope.Sequence) = (st.parked |> List.map (fun e -> e.seq)))

        let runtimeKeys =
            runtime.Running
            |> Map.toList
            |> List.map (fun (k, _) -> bigint (int (List.head (ResourceKey.segments k))))

        // The model appends a started instance to its list; the runtime's map is in key order: compare as sets.
        let modelKeys = st.running |> List.map (fun r -> r.ikey) |> List.sort

        expect
            (sprintf "%s: the same running keys (runtime %A, model %A)" where runtimeKeys modelKeys)
            (runtimeKeys = modelKeys)

        expect (where + ": the same termination") (driven.IsTerminated() = st.terminated)

    setup.Script seed
    |> List.iteri (fun i op ->
        match op with
        | Dispatch msg ->
            runtime.Dispatch(msg, User "u") |> ignore
            bindEmitters ()
            modelDispatch (bigint msg) StepMachine.External
            compare i (sprintf "dispatch %d" msg)
        | Burst(first, rest) ->
            pending <- rest
            runtime.Dispatch(first, User "u") |> ignore
            // A terminated runtime accepts nothing and renders nothing, so the rest is never offered.
            pending <- []
            bindEmitters ()
            modelDispatch (bigint first) StepMachine.External

            if not st.terminated then
                modelQueue rest

            compare i (sprintf "burst %d then %A" first rest)
        | EmitToken(token, msg) ->
            // A token the runtime never issued cannot be emitted through on either side: skip it.
            if emitters.ContainsKey token then
                emitters.[token] msg
                bindEmitters ()
                modelDispatch (bigint msg) (StepMachine.FromInstance(bigint token))
                compare i (sprintf "emit through token %d" token)
        | Terminate ->
            driven.Terminate()
            st <- StepMachine.terminate st
            compare i "terminate")

(* The roster: one runtime per proved property with that one rule broken, each refused by the comparison above. Every
   variant is the shipped runtime with one of its parts changed from outside (the component, the interpreter, the host
   and its queue) or one member answered in its place; none needed a runtime of its own, and nothing in the library
   has a switch for one. *)

/// The shipped runtime over a changed component.
let private overComponent
    (change: Component<unit, int, int, int, int, int> -> Component<unit, int, int, int, int, int>)
    =
    fun (parts: Parts) ->
        shipped {
            parts with
                Component = change parts.Component
        }

/// The shipped runtime over a changed `update`.
let private overUpdate (change: (int * Step<int, int> list) -> int * Step<int, int> list) =
    overComponent (fun subject -> {
        subject with
            Update = fun stamp msg model -> change (subject.Update stamp msg model)
    })

/// The shipped runtime over an interpreter whose effects are performed otherwise: `change` is handed the effect's
/// position in its step and what performs it.
let private overPerforming (change: int -> (unit -> unit) -> unit) =
    fun (parts: Parts) ->
        shipped {
            parts with
                Interpreter = {
                    parts.Interpreter with
                        Effect =
                            fun e ->
                                let handled = parts.Interpreter.Effect e

                                {
                                    handled with
                                        Perform =
                                            fun placement ->
                                                match handled.Perform placement with
                                                | Signal perform -> Signal(fun () -> change placement.Position perform)
                                                | reply -> reply
                                }
                }
        }

/// The shipped runtime over a changed host.
let private overHost (change: Parts -> Host<int, int, int, int, int>) =
    fun (parts: Parts) -> shipped { parts with Host = change parts }

/// Everything waiting in a queue, oldest first, taken out of it.
let private takeAll (queue: Queue<'item>) : 'item list =
    List.unfold (fun () -> Queue.pop queue |> Option.map (fun item -> item, ())) ()

/// A chain that runs on past its bound, to three times as long, and is then cut short and committed. The messages of
/// one chain are counted by the sequence their stamp carries.
let private pastTheChainBound: Parts -> Driven =
    fun parts ->
        let most = 3 * Subject.chainFuel
        let mutable step = -1L
        let mutable messages = 0

        shipped {
            Interpreter = parts.Interpreter
            Host = {
                parts.Host with
                    Fuel = {
                        parts.Host.Fuel with
                            Chain = most + 1
                    }
            }
            Component = {
                parts.Component with
                    Update =
                        fun stamp msg model ->
                            if stamp.Sequence <> step then
                                step <- stamp.Sequence
                                messages <- 0

                            messages <- messages + 1
                            let model', steps = parts.Component.Update stamp msg model

                            model',
                            (if messages < most then
                                 steps
                             else
                                 Step.effects steps |> List.map Do)
            }
        }

/// An instance that is stopped and whose emitter still gets in: its messages are dispatched as if from outside.
let private revokedStillHeard: Parts -> Driven =
    fun parts ->
        let mutable fromOutside: int -> unit = ignore

        let driven =
            shipped {
                parts with
                    Interpreter = {
                        parts.Interpreter with
                            Resource =
                                fun key description ->
                                    let started = parts.Interpreter.Resource key description

                                    {
                                        started with
                                            Start =
                                                fun emit ->
                                                    let mutable stopped = false

                                                    let handle =
                                                        started.Start(fun reply msg ->
                                                            if stopped then fromOutside msg else emit reply msg)

                                                    { new System.IDisposable with
                                                        member _.Dispose() =
                                                            stopped <- true
                                                            handle.Dispose()
                                                    }
                                    }
                    }
            }

        fromOutside <- fun msg -> driven.Runtime.Dispatch(msg, User "u") |> ignore
        driven

/// A runtime that gives a started instance the lowest token no running instance holds, so a stopped instance's token
/// is issued again.
let private tokensReissued: Parts -> Driven =
    fun parts ->
        let driven = shipped parts
        let issued = System.Collections.Generic.Dictionary<int, int>()

        {
            driven with
                InstanceOf =
                    fun key ->
                        driven.InstanceOf key
                        |> Option.map (fun token ->
                            if not (issued.ContainsKey token) then
                                let held =
                                    driven.Runtime.Running
                                    |> Map.toList
                                    |> List.choose (fun (k, _) -> driven.InstanceOf k)
                                    |> List.filter issued.ContainsKey
                                    |> List.map (fun t -> issued.[t])

                                issued.[token] <-
                                    Seq.initInfinite ((+) 1) |> Seq.find (fun t -> not (List.contains t held))

                            issued.[token])
        }

/// The variants, each beside the row of `proofs.json` whose rule it breaks; `Ladder.fs` holds that row's list to this.
let roster: (string * Case) list =
    let refused setup (row: string) (what: string) (caught: string) (broken: Parts -> Driven) =
        row,
        Differential.goesRed
            (sprintf "Proofs.Oracle step machine go-red, %s: a runtime that %s" row what)
            40
            (run setup)
            shipped
            broken
            caught

    [
        refused
            oneAtATime
            "chain-messages-bounded"
            "runs a chain past its bound, cuts it short and commits it"
            "the same model"
            pastTheChainBound
        refused
            oneAtATime
            "chain-whole"
            "drops a chain's follow-ups"
            "the same model"
            (overUpdate (fun (model, steps) -> model, Step.effects steps |> List.map Do))
        refused
            inBursts
            "machine-exactly-once-in-order"
            "takes its backlog newest first"
            "the same model"
            (overHost (fun parts -> {
                parts.Host with
                    Render =
                        fun view ->
                            parts.Host.Render view

                            for envelope in takeAll parts.Host.Queue |> List.rev do
                                Queue.push envelope parts.Host.Queue |> ignore
            }))
        refused
            oneAtATime
            "machine-exactly-once-in-order"
            "takes an envelope through update twice"
            "the same model"
            (overComponent (fun subject -> {
                subject with
                    Update = fun stamp msg model -> subject.Update stamp msg (fst (subject.Update stamp msg model))
            }))
        refused
            oneAtATime
            "machine-step-whole-or-nothing"
            "hands over the effects of a step it refuses"
            "the same effects handed over, in order"
            (overHost (fun parts -> {
                parts.Host with
                    Decide =
                        fun proposal ->
                            let decision = parts.Host.Decide proposal

                            match decision with
                            | Deny _ ->
                                for position, (_, effect) in List.indexed proposal.Effects do
                                    match
                                        (parts.Interpreter.Effect effect).Perform {
                                            Sequence = proposal.Sequence
                                            Position = position
                                        }
                                    with
                                    | Signal perform -> perform ()
                                    | Reply _ -> ()
                            | _ -> ()

                            decision
            }))
        refused
            oneAtATime
            "machine-step-whole-or-nothing"
            "commits a step and hands over its first effect alone"
            "the same effects handed over, in order"
            (overPerforming (fun position perform ->
                if position = 0 then
                    perform ()))
        refused
            oneAtATime
            "machine-revoked-instance-refused"
            "accepts a message from an instance it stopped"
            "the same acceptances"
            revokedStillHeard
        refused
            oneAtATime
            "machine-effects-handed-once-in-order"
            "hands every effect over twice"
            "the same effects handed over, in order"
            (overPerforming (fun _ perform ->
                perform ()
                perform ()))
        refused
            oneAtATime
            "machine-effects-handed-once-in-order"
            "hands a message's effects over last first"
            "the same effects handed over, in order"
            (overUpdate (fun (model, steps) ->
                model,
                (Step.effects steps |> List.rev |> List.map Do)
                @ (Step.followUps steps |> List.map Then)))
        refused
            oneAtATime
            "machine-one-render-per-drain"
            "renders twice at the end of a drain"
            "the same render count"
            (overHost (fun parts -> {
                parts.Host with
                    Render =
                        fun view ->
                            parts.Host.Render view
                            parts.Host.Render view
            }))
        refused
            inBursts
            "machine-yield-drops-nothing"
            "drops its backlog when a drain yields"
            "the same model"
            (overHost (fun parts -> {
                parts.Host with
                    Schedule =
                        fun continuation ->
                            takeAll parts.Host.Queue |> ignore
                            parts.Host.Schedule continuation
            }))
        refused
            oneAtATime
            "machine-terminated-absorbing"
            "says it terminated and goes on"
            "the same running keys"
            (fun parts ->
                let driven = shipped parts
                let mutable terminated = false

                {
                    driven with
                        Terminate = fun () -> terminated <- true
                        IsTerminated = fun () -> terminated
                })
        refused
            inBursts
            "machine-full-queue-refuses"
            "takes every envelope offered to a full queue"
            "the same acceptances"
            (overHost (fun parts -> {
                parts.Host with
                    Queue = Queue.growing 16
            }))
        refused
            oneAtATime
            "machine-invariants-from-initial"
            "issues a stopped instance's token again"
            "the same acceptances"
            tokensReissued
    ]

/// Every differential case over the step machine, each named for the proof leg's `Proofs.Oracle` filter.
let cases: Case list = [
    case
        "Proofs.Oracle step machine: the extracted model and Runtime answer alike over generated envelope sequences"
        (fun expect ->
            for seed in 1..40 do
                run oneAtATime shipped expect seed)
    case
        "Proofs.Oracle step machine: the extracted model and Runtime answer alike over bursts that fill a bounded queue and outlast a drain"
        (fun expect ->
            for seed in 1..40 do
                run inBursts shipped expect seed)
    case
        "Proofs.Oracle step machine: a revoked instance is refused by the model (go-red control: a live one is not)"
        (fun expect ->
            let st0 = StepMachine.initial 0I
            // Dispatch a message whose model lists a resource and whose step is allowed, so a token is issued.
            let r1 =
                StepMachine.dispatch
                    false
                    0I
                    100I
                    8I
                    Modelled.update
                    Modelled.resources
                    Modelled.decide
                    st0
                    3I
                    StepMachine.External

            let st1 = r1.first

            match st1.running with
            | inst :: _ ->
                let live = StepMachine.accept false 0I st1 1I (StepMachine.FromInstance inst.tok)
                expect "a live token is accepted" live.second

                let revoked =
                    StepMachine.accept false 0I (StepMachine.terminate st1) 1I (StepMachine.FromInstance inst.tok)

                expect "a revoked token is refused" (not revoked.second)
            | [] -> expect "the first dispatch started an instance (the script relies on it)" false)
    case "Proofs.Oracle step machine: a chain over its fuel is refused whole by the model" (fun expect ->
        let st0 = StepMachine.initial 0I

        let r =
            StepMachine.dispatch
                false
                0I
                100I
                8I
                Modelled.update
                Modelled.resources
                Modelled.decide
                st0
                42I
                StepMachine.External

        expect "refused step 1" (r.first.refused = [ 1I ])
        expect "the model is untouched" (r.first.model = 0I)
        expect "nothing handed" (r.first.handed = [])
        expect "one render" (r.first.renders = 1I))
    yield! List.map snd roster
]
