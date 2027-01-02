// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 Diametrical Ltd

/// The runtime's laws, one per numbered rule of the design's runtime semantics (Phase 647, t5): acceptance
/// (rules 1 to 3), the step (4 to 11), the drain (12 to 15), resources (16 to 22) and termination (23 to
/// 25), each named for the rule it is about. Over the shipped code alone, with a probing interpreter that
/// records what the runtime asked of it, in order. Host-neutral: the Expecto suite and the Node runner
/// both run them.
module Fuaran.MVU.Tests.RuntimeLaws

#nowarn "3391"

open System
open Fuaran.MVU
open Fuaran.MVU.Testing
open Fuaran.MVU.Tests.Check

/// The probe's component: integer messages, effects and resources, so each case writes its own `update`.
type Msg =
    | M of int
    | Reply of int
    | Loop
    | Refusal of string
    | Lost of int

type Model = {
    Seen: int list
    Wants: (int * int) list
    Same: bool
}

type Eff =
    | E of int
    | Boom

type Res = R of int

let private key (k: int) = ResourceKey.constant (string k)

/// The message kind every probe answer and event is handed over as, and the one each registered kind declares.
[<Literal>]
let private Replied = "reply"

let private registered: EffectKind list = [
    {
        Id = "first-party"
        Shape = Call
        Classes = Set.empty
        Determinism = Set.empty
        Answers = FirstParty
        Replies = [ Replied ]
    }
    {
        Id = "model-call"
        Shape = Call
        Classes = Set.empty
        Determinism = Set.empty
        Answers = Untrusted "model"
        Replies = [ Replied ]
    }
    {
        Id = "silent"
        Shape = Call
        Classes = Set.empty
        Determinism = Set.empty
        Answers = FirstParty
        Replies = []
    }
]

let private invocation (kind: string) : Invocation = {
    Kind = kind
    Args = None
    Destination = Local
}

/// A probe: the interpreter records every call in `Log` and every placement it is handed in `Placements`, performs
/// effects as the test says, and lets the test emit through started instances (under `Replied`) or throw: from a start,
/// or while an effect or a resource is described.
type Probe
    (
        ?answer: int -> Performance<Msg>,
        ?startThrows: int -> bool,
        ?kindOf: int -> string,
        ?effectThrows: int -> bool,
        ?resourceThrows: int -> bool
    ) =
    let log = ResizeArray<string>()
    let told = ResizeArray<Refusal<Eff>>()
    let placements = ResizeArray<int * Placement>()
    let emitters = ResizeArray<int * Deliver<Msg>>()
    let mutable drainEnded: (unit -> unit) = ignore

    member _.Log: string list = List.ofSeq log

    /// Every effect `E n` handed over, as `n` with the placement it was handed, in order.
    member _.Placements: (int * Placement) list = List.ofSeq placements

    /// Every refusal the interpreter's `Refused` was handed, in order.
    member _.Told: Refusal<Eff> list = List.ofSeq told

    member _.Clear() = log.Clear()

    /// Emit through the last instance started for key `k`, as the message kind `reply`.
    member _.EmitAs(k: int, reply: string, msg: Msg) =
        match Seq.tryFindBack (fun (rk, _) -> rk = k) emitters with
        | Some(_, emit) -> emit reply msg
        | None -> invalidOp "no instance for that key was started"

    member this.Emit(k: int, msg: Msg) = this.EmitAs(k, Replied, msg)

    member _.LastEmitter(k: int) : Msg -> unit =
        match Seq.tryFindBack (fun (rk, _) -> rk = k) emitters with
        | Some(_, emit) -> emit Replied
        | None -> invalidOp "no instance for that key was started"

    member _.OnDrainEnded(f: unit -> unit) = drainEnded <- f

    member _.Interpreter: Interpreter<Msg, Eff, Res> = {
        Kinds = registered
        Effect =
            fun e ->
                match e, effectThrows with
                | E n, Some throws when throws n -> failwith "the description threw"
                | _ -> ()

                {
                    Invocation =
                        invocation (
                            match e with
                            | E n -> (defaultArg kindOf (fun _ -> "first-party")) n
                            | Boom -> "first-party"
                        )
                    Perform =
                        fun placement ->
                            match e with
                            | Boom -> failwith "the performer threw"
                            | E n ->
                                log.Add(sprintf "perform %d" n)
                                placements.Add((n, placement))

                                match answer with
                                | Some f -> f n
                                | None -> Signal ignore
                }
        Resource =
            fun k (R d) ->
                let kn = int (List.head (ResourceKey.segments k))

                if (defaultArg resourceThrows (fun _ -> false)) kn then
                    failwith "the description threw"

                {
                    Invocation = invocation "first-party"
                    Start =
                        fun emit ->
                            if (defaultArg startThrows (fun _ -> false)) kn then
                                failwith "the start threw"

                            log.Add(sprintf "start %d/%d" kn d)
                            emitters.Add((kn, emit))

                            { new IDisposable with
                                member _.Dispose() = log.Add(sprintf "stop %d/%d" kn d)
                            }
                }
        Refused =
            fun refusal ->
                log.Add "refused"
                told.Add refusal

                match refusal with
                | Denied reason -> Some(Refusal reason)
                | Refusal.PerformerThrew _ -> Some(Refusal "performer")
                | _ -> None
        Lost = fun k _ _ -> Some(Lost(int (List.head (ResourceKey.segments k))))
        DrainEnded = fun () -> drainEnded ()
    }

let private empty = { Seen = []; Wants = []; Same = false }

/// A component whose `update` appends the message code to `Seen` and emits the steps `steps` names, and
/// whose `Resources` are the model's `Wants`.
let private subject (steps: Msg -> Model -> Step<Msg, Eff> list) (want: Msg -> Model -> (int * int) list) = {
    Init = fun () -> empty, []
    Update =
        fun _ msg m ->
            let code =
                match msg with
                | M n -> n
                | Reply n -> 1000 + n
                | Loop -> -1
                | Refusal _ -> -2
                | Lost k -> -100 - k

            let m' = { m with Seen = m.Seen @ [ code ] }
            { m' with Wants = want msg m' }, steps msg m'
    Resources = fun m -> m.Wants |> List.map (fun (k, d) -> key k, R d) |> Map.ofList
    View = fun m -> m.Seen
}

let private noWants _ (m: Model) = m.Wants

/// The component most laws run: `M n` emits `E n`, and no message changes what it wants.
let private echo =
    subject
        (fun msg _ ->
            match msg with
            | M n -> [ Do(E n) ]
            | _ -> [])
        noWants

/// A runtime over the probe with the host tweaked.
let private start
    (comp: Component<unit, Model, Msg, Eff, Res, int list>)
    (probe: Probe)
    (tweak: Host<Model, Msg, Eff, Res, int list> -> Host<Model, Msg, Eff, Res, int list>)
    =
    let views = ResizeArray<int list>()
    let reports = ResizeArray<Report<Msg, Eff, Res>>()

    let host =
        tweak {
            Host.create Decide.allowAll (fun () -> 1L) 1UL views.Add with
                Report = reports.Add
        }

    let runtime = Runtime(comp, probe.Interpreter, host, ())
    runtime.Start()
    runtime, views, reports

let private user = User "u"

/// An expectation that names what it saw.
let private same (expect: string -> bool -> unit) (label: string) (actual: 'a) (expected: 'a) =
    expect (sprintf "%s: got %A" label actual) (actual = expected)

/// The helpers of the public surface the ported checks and the rules do not reach, each exercised once.
let private surface: Case list = [
    case "surface: Step.map, mapAll and followUps project a step list" (fun expect ->
        let steps: Step<int, string> list = [ Do "a"; Then 1; Do "b"; Then 2 ]
        let mapped = Step.mapAll (fun n -> n * 10) (fun (s: string) -> s + "!") steps
        expect "mapped" (mapped = [ Do "a!"; Then 10; Do "b!"; Then 20 ])

        expect
            "map is mapAll on one"
            (Step.map (fun n -> n * 10) (fun (s: string) -> s + "!") (List.head steps) = List.head mapped)

        expect "effects" (Step.effects steps = [ "a"; "b" ])
        expect "followUps" (Step.followUps steps = [ 1; 2 ]))
    case "surface: Interpreter.create's hooks do nothing, and tryKind finds a kind by id" (fun expect ->
        let interp: Interpreter<Msg, Eff, Res> =
            Interpreter.create registered (fun _ -> failwith "unused") (fun _ _ -> failwith "unused")

        expect "Refused gives nothing" ((interp.Refused Stale).IsNone)
        expect "Lost gives nothing" ((interp.Lost (key 1) (R 0) (exn "x")).IsNone)
        interp.DrainEnded()

        expect
            "tryKind"
            ((Interpreter.tryKind "model-call" interp |> Option.map (fun k -> k.Answers)) = Some(Untrusted "model")
             && (Interpreter.tryKind "none" interp).IsNone))
    case
        "surface: Handled.mapMsg and Started.mapMsg lift a child's performers into the parent's message type"
        (fun expect ->
            let handled: Handled<int> = {
                Invocation = invocation "first-party"
                Perform = fun placement -> Fuaran.MVU.Reply(fun deliver -> deliver "seven" (7 + placement.Position))
            }

            let delivered = ResizeArray<string * string>()

            match (Handled.mapMsg string handled).Perform { Sequence = 4L; Position = 0 } with
            | Fuaran.MVU.Reply run -> run (fun kind msg -> delivered.Add((kind, msg)))
            | Signal _ -> ()

            expect
                "the reply is mapped, under its kind, and the placement reaches the child"
                (List.ofSeq delivered = [ "seven", "7" ])

            let started: Started<int> = {
                Invocation = invocation "first-party"
                Start =
                    fun emit ->
                        emit "eight" 8

                        { new IDisposable with
                            member _.Dispose() = ()
                        }
            }

            let emitted = ResizeArray<string * string>()

            (Started.mapMsg string started).Start(fun kind msg -> emitted.Add((kind, msg)))
            |> ignore

            expect "the event is mapped, under its kind" (List.ofSeq emitted = [ "eight", "8" ])
            expect "the invocation is kept" ((Handled.mapMsg string handled).Invocation = handled.Invocation))
    case
        "surface: ResourceKey.named and prefix build paths; Principal.actorId is injective with a prefix per case"
        (fun expect ->
            expect "named" (ResourceKey.segments (ResourceKey.named "search" "q7") = [ "search"; "q7" ])

            expect
                "prefixed"
                (ResourceKey.segments (ResourceKey.prefix "child" (ResourceKey.named "search" "q7")) = [
                    "child"
                    "search"
                    "q7"
                ])

            let ids =
                [
                    User "x"
                    Host
                    Agent("m", "1", "x")
                    Foreign "x"
                    Foreign "host"
                    User "host"
                ]
                |> List.map Principal.actorId

            expect "six principals, six ids" (List.length (List.distinct ids) = 6)

            expect
                "a prefix per case"
                (ids = [ "user:x"; "host"; "agent:m/1/x"; "foreign:x"; "foreign:host"; "user:host" ]))
    case
        "surface: Law.replayReproduces answers nothing for a faithful log and one sentence for a wrong model"
        (fun expect ->
            let probe = Probe()
            let comp = subject (fun _ _ -> []) noWants
            let runtime, _, _ = start comp probe id
            runtime.Dispatch(M 1, user) |> ignore
            runtime.Dispatch(M 2, user) |> ignore
            expect "faithful" ((Law.replayReproduces comp () runtime.Log runtime.Model).IsEmpty)
            expect "a wrong model is named" (List.length (Law.replayReproduces comp () runtime.Log empty) = 1))
]

/// The step log is a ring the host sizes (Phase 716, DECISIONS.md D28.12): `Fuel.Log` bounds what `Runtime.Log`
/// keeps, the oldest record is dropped first and counted in `LogDropped`, and the sink receives every record.
let private stepLog: Case list =
    // A runtime whose log holds `capacity` records, with a sink attached, after `messages` dispatches: the boot
    // step and one committed step per message, so `messages + 1` records are made.
    let run (capacity: int) (messages: int) (each: Runtime<unit, Model, Msg, Eff, Res, int list> -> unit) =
        let sink = ResizeArray<StepRecord<Msg>>()

        let runtime, _, _ =
            start (subject (fun _ _ -> []) noWants) (Probe()) (fun h -> {
                h with
                    Fuel = { Fuel.defaults with Log = capacity }
                    Record = sink.Add
            })

        each runtime

        for n in 1..messages do
            runtime.Dispatch(M n, user) |> ignore
            each runtime

        runtime, List.ofSeq sink

    let sequences (records: StepRecord<Msg> list) =
        records |> List.map (fun r -> StepOf.sequence r.Of)

    [
        case "t2: the log never holds more records than its bound, over a long run" (fun expect ->
            let mutable most = 0
            let runtime, _ = run 8 500 (fun r -> most <- max most (List.length r.Log))
            same expect "the most records ever held" most 8
            same expect "held at the end" (List.length runtime.Log) 8)
        case "t2: the log keeps the most recent records, oldest first" (fun expect ->
            let runtime, made = run 8 100 ignore
            same expect "the last eight records made, in order" runtime.Log (List.skip (List.length made - 8) made)
            same expect "sequences ascend" (sequences runtime.Log) [ 93L .. 100L ])
        case "t2: the dropped count is every record made and not held" (fun expect ->
            let mutable counts = []

            let runtime, made =
                run 8 100 (fun r -> counts <- (List.length r.Log, r.LogDropped) :: counts)

            same expect "dropped at the end" runtime.LogDropped (int64 (List.length made - 8))

            expect
                (sprintf "held + dropped = made, after every step: %A" (List.rev counts))
                (List.rev counts
                 |> List.mapi (fun i (held, dropped) -> int64 held + dropped = int64 (i + 1))
                 |> List.forall id)

            let short, _ = run 8 5 ignore
            same expect "a short history drops nothing" (short.LogDropped, List.length short.Log) (0L, 6))
        case "t2: the sink receives every record as it is made, whatever the log drops" (fun expect ->
            let runtime, made = run 4 200 ignore
            same expect "every record reached the sink" (sequences made) [ 0L .. 200L ]
            expect "the log dropped some" (runtime.LogDropped > 0L))
        case
            "t3: a log bound of zero keeps no log, counts every record dropped, and the sink still receives them"
            (fun expect ->
                for capacity in [ 0; -1 ] do
                    let runtime, made = run capacity 20 (fun r -> expect "nothing held" r.Log.IsEmpty)
                    same expect "every record dropped" runtime.LogDropped 21L
                    same expect "the sink missed nothing" (sequences made) [ 0L .. 20L ]
                    same expect "the runtime still runs" (List.length runtime.Model.Seen) 20)
        case "t2: the default bound is stated: the last 1024 records" (fun expect ->
            same expect "Fuel.defaults.Log" Fuel.defaults.Log 1024)
    ]

/// The runtime's other bounds (Phase 778): a drain bound below one is refused when the runtime is made, and the
/// parked steps and the refusals it holds are bounded by the host's fuel.
let private bounds: Case list =
    // Make a runtime, or answer the message it was refused with.
    let made (tweak: Host<Model, Msg, Eff, Res, int list> -> Host<Model, Msg, Eff, Res, int list>) =
        try
            let runtime, _, _ = start echo (Probe()) tweak
            Ok runtime
        with ex ->
            Error ex.Message

    [
        case "fuel: a drain bound below one is refused when the runtime is made, on a deferred scheduler" (fun expect ->
            for bound in [ 0; -1 ] do
                let scheduled = ResizeArray<unit -> unit>()

                match
                    made (fun h -> {
                        h with
                            Fuel = { Fuel.defaults with Drain = bound }
                            Schedule = scheduled.Add
                    })
                with
                | Error why -> expect (sprintf "bound %d: names the bound: %s" bound why) (why.Contains "Fuel.Drain")
                | Ok runtime ->
                    runtime.Dispatch(M 1, user) |> ignore
                    let mutable ran = 0

                    while scheduled.Count > 0 && ran < 50 do
                        let continuation = scheduled.[0]
                        scheduled.RemoveAt 0
                        continuation ()
                        ran <- ran + 1

                    expect
                        (sprintf
                            "bound %d: made; then %d continuations ran, %d yields, nothing drained: %A"
                            bound
                            ran
                            runtime.Yields
                            runtime.Model.Seen)
                        false)
        case
            "fuel: a drain bound below one is refused when the runtime is made, on a scheduler that runs at once"
            (fun expect ->
                for bound in [ 0; -1 ] do
                    let mutable depth = 0

                    match
                        made (fun h -> {
                            h with
                                Fuel = { Fuel.defaults with Drain = bound }
                                // The default scheduler runs the continuation at once; stopped at 50 here, so a
                                // recursion is counted rather than overflowing the stack.
                                Schedule =
                                    fun continuation ->
                                        if depth < 50 then
                                            depth <- depth + 1
                                            continuation ()
                        })
                    with
                    | Error why ->
                        expect (sprintf "bound %d: names the bound: %s" bound why) (why.Contains "Fuel.Drain")
                    | Ok runtime ->
                        runtime.Dispatch(M 1, user) |> ignore

                        expect
                            (sprintf
                                "bound %d: made; then the drain re-entered itself %d deep, %d yields, nothing drained: %A"
                                bound
                                depth
                                runtime.Yields
                                runtime.Model.Seen)
                            false)
        case "fuel: the parked steps are bounded at the default fuel, and the step beyond it is refused" (fun expect ->
            match
                made (fun h -> {
                    h with
                        Decide = fun p -> if p.Effects = [] then Allow else NeedsApproval
                })
            with
            | Error why -> expect why false
            | Ok runtime ->
                for n in 1..300 do
                    runtime.Dispatch(M n, user) |> ignore

                same expect "parked" (List.length runtime.Parked) 256
                same expect "refused" (List.length runtime.Refusals) 44)
        case "fuel: the refusals held are bounded at the default fuel" (fun expect ->
            match
                made (fun h -> {
                    h with
                        Decide = fun p -> if p.Effects = [] then Allow else Deny "no"
                })
            with
            | Error why -> expect why false
            | Ok runtime ->
                for n in 1..1100 do
                    runtime.Dispatch(M n, user) |> ignore

                same expect "refusals held" (List.length runtime.Refusals) 1024
                same expect "refusals dropped" runtime.RefusalsDropped 76L)
        case
            "fuel: at the parked bound a step is refused, the waiting steps stay, and a resolved one makes room"
            (fun expect ->
                let reports = ResizeArray<Report<Msg, Eff, Res>>()

                match
                    made (fun h -> {
                        h with
                            Decide = fun p -> if p.Effects = [] then Allow else NeedsApproval
                            Fuel = { Fuel.defaults with Parked = 2 }
                            Report = reports.Add
                    })
                with
                | Error why -> expect why false
                | Ok runtime ->
                    for n in 1..3 do
                        runtime.Dispatch(M n, user) |> ignore

                    same expect "the first two wait" (runtime.Parked |> List.map (fun p -> p.Envelope.Msg)) [
                        M 1
                        M 2
                    ]

                    same expect "the third is refused" runtime.Refusals [
                        Denied "2 steps already await approval, the most the host allows"
                    ]

                    expect
                        "and reported"
                        (reports
                         |> Seq.exists (fun r ->
                             match r with
                             | StepRefused(Step e, Denied _) -> e.Msg = M 3
                             | _ -> false))

                    expect "rejected" (runtime.Reject runtime.Parked.Head.Id)
                    runtime.Dispatch(M 4, user) |> ignore

                    same
                        expect
                        "a resolved step makes room for the next"
                        (runtime.Parked |> List.map (fun p -> p.Envelope.Msg))
                        [ M 2; M 4 ])
        case
            "fuel: a parked bound of zero parks nothing, and a refusal bound of zero keeps none and counts each"
            (fun expect ->
                for bound in [ 0; -1 ] do
                    match
                        made (fun h -> {
                            h with
                                Decide = fun p -> if p.Effects = [] then Allow else NeedsApproval
                                Fuel = {
                                    Fuel.defaults with
                                        Parked = bound
                                        Refusals = bound
                                }
                        })
                    with
                    | Error why -> expect why false
                    | Ok runtime ->
                        for n in 1..5 do
                            runtime.Dispatch(M n, user) |> ignore

                        same expect (sprintf "bound %d: nothing parked" bound) runtime.Parked []
                        same expect (sprintf "bound %d: nothing held" bound) runtime.Refusals []
                        same expect (sprintf "bound %d: every refusal counted" bound) runtime.RefusalsDropped 5L)
        case "fuel: the refusals held are the most recent, oldest first" (fun expect ->
            let mutable verdict = "a"

            match
                made (fun h -> {
                    h with
                        Decide = fun p -> if p.Effects = [] then Allow else Deny verdict
                        Fuel = { Fuel.defaults with Refusals = 3 }
                })
            with
            | Error why -> expect why false
            | Ok runtime ->
                for n, v in [ 1, "a"; 2, "b"; 3, "c"; 4, "d"; 5, "e" ] do
                    verdict <- v
                    runtime.Dispatch(M n, user) |> ignore

                same expect "the last three" runtime.Refusals [ Denied "c"; Denied "d"; Denied "e" ]
                same expect "two dropped" runtime.RefusalsDropped 2L)
        case "fuel: the default bounds are stated" (fun expect ->
            same expect "Fuel.defaults.Parked" Fuel.defaults.Parked 256
            same expect "Fuel.defaults.Refusals" Fuel.defaults.Refusals 1024)
    ]

/// The kind's `Replies` is enforced at acceptance (Phase 789, DECISIONS.md D35): an answer, or a resource event, of a
/// message kind its kind does not declare is refused, reported with the typed refusal and never dispatched.
let private replies: Case list =
    let replyAs (reply: string) =
        Probe(answer = (fun n -> Fuaran.MVU.Reply(fun deliver -> deliver reply (Reply n))))

    let undeclared (reports: ResizeArray<Report<Msg, Eff, Res>>) =
        reports
        |> Seq.choose (fun r ->
            match r with
            | EnvelopeNotAccepted(ReplyUndeclared(kind, reply), author, source) -> Some(kind, reply, author, source)
            | _ -> None)
        |> List.ofSeq

    [
        case "Replies: an answer of a message kind its kind declares is accepted and decided" (fun expect ->
            let runtime, _, reports = start echo (replyAs Replied) id
            runtime.Dispatch(M 1, user) |> ignore
            same expect "the reply reached update" runtime.Model.Seen [ 1; 1001 ]
            expect "nothing refused" (runtime.RefusedAtAcceptance = 0 && (undeclared reports).IsEmpty))
        case
            "Replies: an answer of a message kind its kind does not declare is refused at acceptance, reported, never dispatched, and spends the answer"
            (fun expect ->
                let mutable answer: Deliver<Msg> option = None

                let probe =
                    Probe(answer = (fun _ -> Fuaran.MVU.Reply(fun deliver -> answer <- Some deliver)))

                let runtime, _, reports = start echo probe id
                runtime.Dispatch(M 1, user) |> ignore
                let sequence = runtime.Sequence
                answer.Value "other" (Reply 1)
                same expect "update never saw it" runtime.Model.Seen [ 1 ]
                same expect "no envelope was accepted for it" runtime.Sequence sequence
                expect "counted at acceptance" (runtime.RefusedAtAcceptance = 1)

                same expect "the refusal names the kind, the reply, the author and the effect" (undeclared reports) [
                    "first-party", "other", Host, Answer("first-party", 0)
                ]

                answer.Value Replied (Reply 1)
                same expect "the one answer was spent: a second, well-labelled, is revoked" runtime.Model.Seen [ 1 ]
                expect "refused as revoked" (runtime.RefusedAtAcceptance = 2))
        case "Replies: a kind that declares no reply refuses every answer" (fun expect ->
            let probe =
                Probe(
                    answer = (fun n -> Fuaran.MVU.Reply(fun deliver -> deliver Replied (Reply n))),
                    kindOf = (fun _ -> "silent")
                )

            let runtime, _, reports = start echo probe id
            runtime.Dispatch(M 1, user) |> ignore
            same expect "update never saw it" runtime.Model.Seen [ 1 ]
            same expect "refused" (undeclared reports |> List.map (fun (k, r, _, _) -> k, r)) [ "silent", Replied ])
        case
            "Replies: a resource event of a message kind its kind does not declare is refused; the instance stays live"
            (fun expect ->
                let probe = Probe()

                let comp =
                    subject (fun _ _ -> []) (fun msg m ->
                        match msg with
                        | M 1 -> [ 1, 0 ]
                        | _ -> m.Wants)

                let runtime, _, reports = start comp probe id
                runtime.Dispatch(M 1, user) |> ignore
                probe.EmitAs(1, "other", M 5)
                same expect "update never saw it" runtime.Model.Seen [ 1 ]

                same
                    expect
                    "the refusal names the kind and the reply"
                    (undeclared reports |> List.map (fun (k, r, _, _) -> k, r))
                    [ "first-party", "other" ]

                probe.Emit(1, M 6)
                same expect "a declared event from the same instance is accepted" runtime.Model.Seen [ 1; 6 ])
    ]

/// A performer is handed its placement (Phase 789, DECISIONS.md D35): the sequence number of the step that emitted
/// the effect and its position among that step's effects; the effect's answer names the same placement.
let private placements: Case list = [
    case "placement: each effect is handed its step's sequence number and its position in emission order" (fun expect ->
        let probe = Probe(answer = (fun _ -> Signal ignore))

        let comp =
            subject
                (fun msg _ ->
                    match msg with
                    | M 1 -> [ Do(E 10); Then(M 2); Do(E 11) ]
                    | M 2 -> [ Do(E 12) ]
                    | M 3 -> [ Do(E 13) ]
                    | _ -> [])
                noWants

        let runtime, _, _ = start comp probe id
        runtime.Dispatch(M 1, user) |> ignore
        let first = runtime.Sequence
        runtime.Dispatch(M 3, user) |> ignore
        let second = runtime.Sequence
        expect "two steps, two sequence numbers" (second > first)

        same expect "the follow-up's effect is the step's third, after the step's own two" probe.Placements [
            10, { Sequence = first; Position = 0 }
            11, { Sequence = first; Position = 1 }
            12, { Sequence = first; Position = 2 }
            13, { Sequence = second; Position = 0 }
        ])
    case "placement: an answer names its effect's placement, as its source's position and its cause" (fun expect ->
        let probe =
            Probe(
                answer =
                    (fun n ->
                        Fuaran.MVU.Reply(fun deliver ->
                            if n = 11 then
                                deliver Replied (Reply n)))
            )

        let comp =
            subject
                (fun msg _ ->
                    match msg with
                    | M 1 -> [ Do(E 10); Do(E 11) ]
                    | _ -> [])
                noWants

        let runtime, _, _ = start comp probe id
        runtime.Dispatch(M 1, user) |> ignore
        let placed = probe.Placements |> List.find (fun (n, _) -> n = 11) |> snd

        let answers =
            runtime.Log
            |> List.choose (fun record ->
                match record.Of with
                | Step envelope when envelope.Msg = Reply 11 -> Some(envelope.Source, envelope.Cause)
                | _ -> None)

        same expect "the answer's source and cause" answers [
            Answer("first-party", placed.Position), Some placed.Sequence
        ])
    case
        "placement: a resumed boot hands an effect sent again the placement it was first emitted under, and a fresh one the boot's"
        (fun expect ->
            let probe =
                Probe(answer = (fun n -> Fuaran.MVU.Reply(fun deliver -> deliver Replied (Reply n))))

            let views = ResizeArray<int list>()
            let comp = subject (fun _ _ -> []) noWants
            let original = { Sequence = 3L; Position = 2 }

            let runtime =
                Runtime.Resume(
                    comp,
                    probe.Interpreter,
                    Host.create Decide.allowAll (fun () -> 1L) 1UL views.Add,
                    empty,
                    [
                        ResumedStep.Fresh(Then(M 7))
                        ResumedStep.Again(original, E 20)
                        ResumedStep.Fresh(Do(E 21))
                    ],
                    9L
                )

            runtime.Start()

            same
                expect
                "the effect sent again keeps its placement; the fresh one is the boot's second effect"
                probe.Placements
                [ 20, original; 21, { Sequence = 10L; Position = 1 } ]

            let causes =
                runtime.Log
                |> List.choose (fun record ->
                    match record.Of with
                    | Step envelope ->
                        match envelope.Msg with
                        | Reply n -> Some(n, envelope.Source, envelope.Cause)
                        | _ -> None
                    | BootStep _ -> None)

            same expect "each answer names the placement its effect was handed" causes [
                20, Answer("first-party", 2), Some 3L
                21, Answer("first-party", 1), Some 10L
            ])
]

/// A performer that throws after taking its reply callback (Phase 856): the throw is the effect's one outcome, so the
/// reply's token is revoked and dropped from the in-flight set at once, and the callback it kept answers nothing.
let private throwingReplies: Case list = [
    case
        "Phase 856: a reply performer that throws synchronously spends its answer; a later call of its callback is refused as revoked"
        (fun expect ->
            let mutable kept: Deliver<Msg> option = None

            let probe =
                Probe(
                    answer =
                        (fun n ->
                            if n = 1 then
                                Fuaran.MVU.Reply(fun deliver ->
                                    kept <- Some deliver
                                    failwith "the performer threw after taking its callback")
                            else
                                Fuaran.MVU.Reply(fun deliver -> deliver Replied (Reply n)))
                )

            let runtime, _, reports = start echo probe id
            runtime.Dispatch(M 1, user) |> ignore
            same expect "the throw is refused and the interpreter's message decided" runtime.Model.Seen [ 1; -2 ]

            expect
                "the throw is reported under the step that handed the effect over"
                (reports
                 |> Seq.exists (fun r ->
                     match r with
                     | Report.PerformerThrew(1L, E 1, _) -> true
                     | _ -> false))

            expect "the performer kept its callback" kept.IsSome
            let before = runtime.RefusedAtAcceptance
            kept.Value Replied (Reply 1)
            same expect "a late answer from the thrown performer never reaches update" runtime.Model.Seen [ 1; -2 ]
            expect "refused at acceptance" (runtime.RefusedAtAcceptance = before + 1)

            expect
                "refused as revoked"
                (reports
                 |> Seq.exists (fun r ->
                     match r with
                     | EnvelopeNotAccepted(Revoked, _, Answer("first-party", 0)) -> true
                     | _ -> false))

            runtime.Dispatch(M 2, user) |> ignore
            same expect "a later reply is accounted as before" runtime.Model.Seen [ 1; -2; 2; 1002 ])
]

/// A throw while a step is described (Phase 901, DECISIONS.md D52): the interpreter's `Effect`, or its `Resource` for a
/// start, is called before the step commits. A throw there refuses that step whole and nothing else, on every path that
/// describes a step: a dispatch, the boot, an approval and a preview.
let private descriptions: Case list =
    // What an action let out, if anything: each law asserts that it is nothing.
    let escaped (act: unit -> unit) : string option =
        try
            act ()
            None
        with ex ->
            Some ex.Message

    // `M 1`'s step holds an effect and a start that are described well beside the ones that may throw.
    let comp =
        subject
            (fun msg _ ->
                match msg with
                | M 1 -> [ Do(E 5); Do(E 1) ]
                | M n -> [ Do(E n) ]
                | _ -> [])
            (fun msg m ->
                match msg with
                | M 1 -> [ 1, 0; 2, 0 ]
                | Lost _ -> m.Wants
                | _ -> [])

    // The two descriptions, each thrown on alone while `throws` answers true. The performer of `E 0` is the test's.
    let sides (throws: unit -> bool) (performed: int -> unit) : (string * Probe) list =
        let answer n = Signal(fun () -> performed n)

        [
            "an effect", Probe(answer = answer, effectThrows = (fun n -> n = 1 && throws ()))
            "a resource", Probe(answer = answer, resourceThrows = (fun k -> k = 1 && throws ()))
        ]

    let always () = true

    let reason = "description threw: the description threw"

    let isThrow (refusal: Refusal<Eff>) =
        match refusal with
        | DescriptionThrew ex -> ex.Message = "the description threw"
        | _ -> false

    // The one refusal, told once, held once and reported once, for the step `step` picks.
    let refusedOnce
        (same': string -> int -> int -> unit)
        (probe: Probe)
        (runtime: Runtime<unit, Model, Msg, Eff, Res, int list>)
        (reports: ResizeArray<Report<Msg, Eff, Res>>)
        (step: StepOf<Msg> -> bool)
        =
        let refused =
            reports
            |> Seq.choose (fun r ->
                match r with
                | StepRefused(of', refusal) -> Some(of', refusal)
                | _ -> None)
            |> List.ofSeq

        same' "refusals reported" (List.length refused) 1
        same' "of this step" (refused |> List.filter (fun (s, r) -> step s && isThrow r) |> List.length) 1
        same' "refusals told to the interpreter" (probe.Told |> List.filter isThrow |> List.length) 1
        same' "refusals told in all" (List.length probe.Told) 1
        same' "refusals held" (runtime.Refusals |> List.filter isThrow |> List.length) 1
        same' "refusals held in all" (List.length runtime.Refusals) 1

    let isMsg (msg: Msg) (step: StepOf<Msg>) =
        match step with
        | Step envelope -> envelope.Msg = msg
        | BootStep _ -> false

    // Each record as its step's message (none for the boot), its outcome and its grant.
    let recorded (records: StepRecord<Msg> seq) =
        records
        |> Seq.map (fun r ->
            (match r.Of with
             | Step envelope -> Some envelope.Msg
             | BootStep _ -> None),
            r.Outcome,
            r.Grant)
        |> List.ofSeq

    [
        case
            "Phase 901: a description that throws refuses its step alone: recorded, reported and told once, and the envelope queued behind it runs in the same drain, which renders once"
            (fun expect ->
                let mutable inStep: unit -> unit = ignore

                for what, probe in
                    sides always (fun n ->
                        if n = 0 then
                            inStep ()) do
                    let expect label = expect (what + ": " + label)
                    let records = ResizeArray<StepRecord<Msg>>()

                    let runtime, views, reports =
                        start comp probe (fun h -> { h with Record = records.Add })

                    // Both are queued while the step of `M 0` runs, so one drain holds all three.
                    inStep <-
                        fun () ->
                            runtime.Dispatch(M 1, user) |> ignore
                            runtime.Dispatch(M 2, user) |> ignore

                    let renders = runtime.Renders

                    same expect "escaped" (escaped (fun () -> runtime.Dispatch(M 0, user) |> ignore)) None
                    same expect "the model is the other steps' alone" runtime.Model.Seen [ 0; 2 ]

                    same expect "nothing of it was performed or started" probe.Log [
                        "perform 0"
                        "refused"
                        "perform 2"
                    ]

                    expect "nothing of it runs or is held" (runtime.Running.IsEmpty && runtime.Held.IsEmpty)
                    refusedOnce (same expect) probe runtime reports (isMsg (M 1))

                    same expect "each step is recorded once, in order" (recorded records) [
                        None, Committed, None
                        Some(M 0), Committed, None
                        Some(M 1), Refused reason, None
                        Some(M 2), Committed, None
                    ]

                    same expect "renders in the drain" (runtime.Renders - renders) 1
                    same expect "the last view" (Seq.last views) [ 0; 2 ])
        case
            "Phase 901: a description that throws when a parked step is approved refuses it with its grant on the record, and the grant is spent"
            (fun expect ->
                let mutable throwing = false

                for what, probe in sides (fun () -> throwing) ignore do
                    let expect label = expect (what + ": " + label)
                    throwing <- false
                    let records = ResizeArray<StepRecord<Msg>>()

                    let runtime, _, reports =
                        start comp probe (fun h -> {
                            h with
                                Record = records.Add
                                Decide =
                                    fun p ->
                                        if List.length p.Effects = 2 && p.Grant.IsNone then
                                            NeedsApproval
                                        else
                                            Allow
                        })

                    runtime.Dispatch(M 1, user) |> ignore
                    same expect "parked" (List.length runtime.Parked) 1
                    let parked = runtime.Parked.Head
                    let grant = Grant.mint parked.Id parked.Proposal (User "approver") 10L 0
                    let renders = runtime.Renders
                    throwing <- true
                    let mutable named = false
                    same expect "escaped" (escaped (fun () -> named <- runtime.Approve grant)) None
                    expect "the grant named a parked step" named
                    expect "the model is unmoved" (obj.ReferenceEquals(runtime.Model, empty))
                    same expect "nothing was performed or started" probe.Log [ "refused" ]
                    same expect "nothing waits" (List.length runtime.Parked) 0
                    refusedOnce (same expect) probe runtime reports (isMsg (M 1))

                    same expect "parked, then refused under the grant" (recorded records) [
                        None, Committed, None
                        Some(M 1), Parked parked.Id, None
                        Some(M 1), Refused reason, Some grant
                    ]

                    same expect "renders in the drain" (runtime.Renders - renders) 1
                    throwing <- false
                    expect "the grant is single use" (not (runtime.Approve grant))
                    runtime.Dispatch(M 2, user) |> ignore
                    same expect "the next step runs" runtime.Model.Seen [ 2 ])
        case
            "Phase 901: a preview of a step whose description throws answers a denial, and records, reports and tells nothing"
            (fun expect ->
                for what, probe in sides always ignore do
                    let expect label = expect (what + ": " + label)
                    let records = ResizeArray<StepRecord<Msg>>()

                    let runtime, _, reports =
                        start comp probe (fun h -> { h with Record = records.Add })

                    let before = runtime.Model
                    let renders = runtime.Renders
                    let mutable preview = None

                    same
                        expect
                        "escaped"
                        (escaped (fun () -> preview <- Some(runtime.Preview(Stamp.forTest 1L, M 1, user))))
                        None

                    expect
                        "a denial with the refusal's reason, the chain and no proposal"
                        (match preview with
                         | Some {
                                    Outcome = Computed chain
                                    Proposal = None
                                    Decision = Some(Deny why)
                                } -> chain.Effects = [ E 5; E 1 ] && why = reason
                         | _ -> false)

                    expect
                        "nothing refused, reported or told"
                        (runtime.Refusals = [] && reports.Count = 0 && probe.Told = [])

                    same expect "only the boot is recorded" (recorded records) [ None, Committed, None ]

                    expect
                        "nothing installed, performed or rendered"
                        (obj.ReferenceEquals(before, runtime.Model)
                         && probe.Log = []
                         && runtime.Renders = renders))
        case
            "Phase 901: a boot step whose description throws is refused, not thrown, on a fresh boot and a resumed one: the model stays painted and the next step runs"
            (fun expect ->
                let wanting = { empty with Wants = [ 1, 0; 2, 0 ] }

                let fresh interpreter host =
                    Runtime(
                        {
                            comp with
                                Init = fun () -> wanting, [ Do(E 5); Do(E 1) ]
                        },
                        interpreter,
                        host,
                        ()
                    )

                let resumed interpreter host =
                    let again position effect =
                        ResumedStep.Again({ Sequence = 3L; Position = position }, effect)

                    Runtime.Resume(comp, interpreter, host, wanting, [ again 0 (E 5); again 1 (E 1) ], 9L)

                for boot, make in [ "fresh", fresh; "resumed", resumed ] do
                    for what, probe in sides always ignore do
                        let expect label =
                            expect (sprintf "%s, %s: %s" boot what label)

                        let records = ResizeArray<StepRecord<Msg>>()
                        let views = ResizeArray<int list>()
                        let reports = ResizeArray<Report<Msg, Eff, Res>>()

                        let runtime =
                            make probe.Interpreter {
                                Host.create Decide.allowAll (fun () -> 1L) 1UL views.Add with
                                    Report = reports.Add
                                    Record = records.Add
                            }

                        same expect "escaped" (escaped runtime.Start) None
                        same expect "painted once" (List.ofSeq views) [ [] ]
                        same expect "nothing was performed or started" probe.Log [ "refused" ]

                        refusedOnce (same expect) probe runtime reports (fun step ->
                            match step with
                            | BootStep _ -> true
                            | Step _ -> false)

                        same expect "the boot is recorded as refused" (recorded records) [ None, Refused reason, None ]
                        runtime.Dispatch(M 2, user) |> ignore
                        same expect "the next step runs" (runtime.Model.Seen, views.Count) ([ 2 ], 2))
        case
            "Phase 901: a resource described before the commit and throwing in its start is still a held start, reported as lost, and no refusal"
            (fun expect ->
                // The first call describes the step; the second is the start's own.
                let mutable calls = 0

                let probe =
                    Probe(
                        resourceThrows =
                            (fun k ->
                                if k = 1 then
                                    calls <- calls + 1

                                k = 1 && calls > 1)
                    )

                let runtime, _, reports = start comp probe id
                same expect "escaped" (escaped (fun () -> runtime.Dispatch(M 1, user) |> ignore)) None
                same expect "calls for the key" calls 2

                expect
                    "held, and the other key runs"
                    (runtime.Held = Map.ofList [ key 1, R 0 ] && runtime.Running.Count = 1)

                same expect "the step committed and the component was told of the loss" runtime.Model.Seen [ 1; -101 ]
                expect "no step was refused" (runtime.Refusals = [] && probe.Told = [])

                same
                    expect
                    "reported as lost, once, and nothing else"
                    (reports
                     |> Seq.map (fun r ->
                         match r with
                         | ResourceLost(k, d, ex) -> k = key 1 && d = R 0 && ex.Message = "the description threw"
                         | _ -> false)
                     |> List.ofSeq)
                    [ true ])
    ]

/// A value-type or string model (Phase 856, DECISIONS.md D43): the boot drain renders a second time only when an
/// `update` ran and the model is not the instance painted, and a value both hosts do not hold by reference is never
/// that instance; the resource plan's identity skip reads the same rule. One count on .NET and under Fable.
let private valueModels: Case list =
    let probe () = Probe()

    let runModel (comp: Component<unit, 'model, Msg, Eff, Res, int>) =
        let views = ResizeArray<int>()
        let host = Host.create Decide.allowAll (fun () -> 1L) 1UL views.Add
        let runtime = Runtime(comp, (probe ()).Interpreter, host, ())
        runtime.Start()
        runtime, views

    /// An `int` model whose `Init` sends `boot` messages and whose `update` leaves the model as it is; `Resources` is
    /// counted.
    let counting (boot: Msg list) (resources: ResizeArray<int>) : Component<unit, int, Msg, Eff, Res, int> =
        Component.plain
            (fun () -> 7, boot |> List.map Then)
            (fun _ model -> model, [])
            (fun model ->
                resources.Add model
                Map.empty)
            id

    [
        case "Phase 856: an int model with no Init steps renders once at boot" (fun expect ->
            let runtime, views = runModel (counting [] (ResizeArray()))
            same expect "one paint, no second render" (List.ofSeq views) [ 7 ]
            expect "the model" (runtime.Model = 7))
        case
            "Phase 856: an int model whose boot ran update renders again, though update left the value as it was"
            (fun expect ->
                let _, views = runModel (counting [ M 0 ] (ResizeArray()))
                same expect "the paint, then the boot drain's render" (List.ofSeq views) [ 7; 7 ])
        case "Phase 856: an int model's resource plan is computed at every step that ran update" (fun expect ->
            let resources = ResizeArray<int>()
            let runtime, _ = runModel (counting [] resources)

            for n in 1..3 do
                runtime.Dispatch(M n, user) |> ignore

            same expect "the boot's plan and one per step" resources.Count 4)
        case "Phase 856: a string model rebuilt equal by update is moved on both hosts" (fun expect ->
            let comp: Component<unit, string, Msg, Eff, Res, int> =
                Component.plain
                    (fun () -> "ab", [ Then(M 0) ])
                    (fun _ model -> (model + "x").Substring(0, model.Length), [])
                    (fun _ -> Map.empty)
                    String.length

            let _, views = runModel comp
            same expect "the paint, then the boot drain's render" (List.ofSeq views) [ 2; 2 ])
        case
            "Phase 856: a record model left the same instance by update is not moved: the identity skip holds"
            (fun expect ->
                let resources = ResizeArray<int>()

                let comp: Component<unit, Model, Msg, Eff, Res, int> =
                    Component.plain
                        (fun () -> empty, [ Then(M 0) ])
                        (fun _ model -> model, [])
                        (fun _ ->
                            resources.Add 0
                            Map.empty)
                        (fun m -> m.Seen.Length)

                let runtime, views = runModel comp

                for n in 1..3 do
                    runtime.Dispatch(M n, user) |> ignore

                same expect "one paint at boot, then one render per drain" views.Count 4
                same expect "the plan computed once, at boot" resources.Count 1)
    ]

/// The decision a host names (Phase 958, DECISIONS.md D50): `Host.create` supplies none. A host that names the
/// permissive one is the host `Host.create` built unasked in 0.6.0, and what a host names is what the runtime asks.
let private namedDecisions: Case list =
    let agent = Agent("model", "1", "a1")

    /// A session of four authors over a host: effects, an answer, a resource started and stopped, and a performer that
    /// throws. What it returns is all the host and the interpreter were told, in order.
    let sessionOn (hostFor: (int list -> unit) -> Host<Model, Msg, Eff, Res, int list>) =
        let probe =
            Probe(
                answer =
                    fun n ->
                        if n = 1 then
                            Fuaran.MVU.Reply(fun deliver -> deliver Replied (Reply 1))
                        else
                            Signal ignore
            )

        let comp =
            subject
                (fun msg _ ->
                    match msg with
                    | M 4 -> [ Do Boom ]
                    | M n -> [ Do(E n) ]
                    | _ -> [])
                (fun msg m ->
                    match msg with
                    | M 2 -> [ 1, 0 ]
                    | M 3 -> []
                    | _ -> m.Wants)

        let views = ResizeArray<int list>()
        let records = ResizeArray<int64 * Principal * StepOutcome>()
        let reports = ResizeArray<string>()

        let runtime =
            Runtime(
                comp,
                probe.Interpreter,
                {
                    hostFor views.Add with
                        Record = fun r -> records.Add(StepOf.sequence r.Of, StepOf.author r.Of, r.Outcome)
                        Report =
                            fun report ->
                                reports.Add(
                                    match report with
                                    | Report.PerformerThrew(cause, effect, _) -> sprintf "%d %A threw" cause effect
                                    | other -> sprintf "%A" other
                                )
                },
                ()
            )

        runtime.Start()
        runtime.Dispatch(M 1, user) |> ignore
        runtime.Dispatch(M 2, agent) |> ignore
        runtime.Dispatch(M 3, Foreign "feed") |> ignore
        runtime.Dispatch(M 4, agent) |> ignore
        runtime, probe.Log, List.ofSeq views, List.ofSeq records, List.ofSeq reports

    /// A decision that answers by author and keeps each proposal it was asked about, as its sequence and author.
    let byAuthor () =
        let asked = ResizeArray<int64 * Principal>()

        let decide (proposal: Proposal<'effect, 'resource>) =
            asked.Add((proposal.Sequence, proposal.Author))

            match proposal.Author with
            | User _
            | Host -> Allow
            | Agent _ -> NeedsApproval
            | Foreign _ -> Deny "not from a feed"

        asked, decide

    [
        case "a host that names Decide.allowAll is the host 0.6.0 built unasked" (fun expect ->
            let named, log, views, records, reports =
                sessionOn (Host.create Decide.allowAll (fun () -> 1L) 1UL)

            // Every field 0.6.0's `Host.create` filled, its decision included, written out.
            let before, logBefore, viewsBefore, recordsBefore, reportsBefore =
                sessionOn (fun render -> {
                    Clock = fun () -> 1L
                    Seed = 1UL
                    Render = render
                    Schedule = fun continuation -> continuation ()
                    Report = ignore
                    Record = ignore
                    Decide = fun _ -> Allow
                    Fuel = Fuel.defaults
                    Queue = Queue.growing 16
                    OnTerminated = ignore
                })

            same expect "what was performed, started and stopped" log logBefore
            same expect "what was rendered" views viewsBefore
            same expect "what was recorded" records recordsBefore
            same expect "what was reported" reports reportsBefore
            same expect "the model" named.Model before.Model

            same expect "every author's effects ran" (log |> List.filter (fun line -> line.StartsWith "perform")) [
                "perform 1"
                "perform 2"
                "perform 3"
            ]

            expect
                "every step committed"
                (not records.IsEmpty
                 && records |> List.forall (fun (_, _, outcome) -> outcome = Committed)
                 && named.Parked.IsEmpty))

        case "the decision given to Host.create is the one the runtime asks, once for each step" (fun expect ->
            let asked, decide = byAuthor ()

            let runtime, log, _, records, _ = sessionOn (Host.create decide (fun () -> 1L) 1UL)

            same
                expect
                "asked about each step recorded, in order"
                (List.ofSeq asked)
                (records |> List.map (fun (sequence, author, _) -> sequence, author))

            let outcomesOf (author: Principal) =
                records
                |> List.choose (fun (_, by, outcome) -> if by = author then Some outcome else None)

            same expect "the user's steps committed" (outcomesOf user) [ Committed ]

            expect
                "the agent's steps parked"
                (runtime.Parked |> List.map (fun p -> p.Envelope.Author) = [ agent; agent ])

            expect
                "the feed's step refused, with the decision's reason"
                (runtime.Refusals
                 |> List.exists (function
                     | Denied "not from a feed" -> true
                     | _ -> false))

            expect
                "only the user's effect ran"
                (log |> List.filter (fun line -> line.StartsWith "perform") = [ "perform 1" ]))

        case "the harness asks the decision its caller names, by either entry point" (fun expect ->
            let comp = subject (fun _ _ -> [ Do(E 1) ]) noWants

            let under (label: string) (start: Decide<Eff, Res> -> Harness<unit, Model, Msg, Eff, Res, int list>) =
                let asked, decide = byAuthor ()
                let run = start decide
                run.Send(M 1) |> ignore
                run.SendAs(M 2, agent) |> ignore

                same expect (label + ": asked about each author's step") [
                    for _, author in asked do
                        if author <> Host then
                            author
                ] [ User "test"; agent ]

                expect (label + ": the agent's step parked") (run.Runtime.Parked.Length = 1)
                expect (label + ": the user's alone ran") (run.Performed = [ E 1 ] && run.Model.Seen = [ 1 ])

            under "start" (fun decide -> Harness.start decide comp ())
            under "startWith" (fun decide -> Harness.startWith (HarnessOptions.defaults decide) comp ()))
    ]

/// Of two kinds registered with one id the first is the kind, for every question the runtime asks of it.
let private repeatedKinds: Case list = [
    case "of two kinds registered with one id, the runtime reads the first" (fun expect ->
        let first = {
            registered.[1] with
                Id = "twice"
                Answers = Untrusted "first"
        }

        let second = {
            first with
                Answers = Untrusted "second"
                Replies = [ "other" ]
        }

        for name, kinds, author, accepted in
            [
                "first then second", [ first; second ], "first", true
                "second then first", [ second; first ], "second", false
            ] do
            let interpreter = {
                Probe(
                    answer = (fun n -> Fuaran.MVU.Reply(fun deliver -> deliver Replied (Reply n))),
                    kindOf = (fun _ -> "twice")
                )
                    .Interpreter with
                    Kinds = registered @ kinds
            }

            let records = ResizeArray<StepRecord<Msg>>()
            let reports = ResizeArray<Report<Msg, Eff, Res>>()

            let host = {
                Host.create Decide.allowAll (fun () -> 1L) 1UL ignore with
                    Record = records.Add
                    Report = reports.Add
            }

            let runtime = Runtime(echo, interpreter, host, ())
            runtime.Start()
            runtime.Dispatch(M 1, user) |> ignore

            same expect (name + ": the model") runtime.Model.Seen (if accepted then [ 1; 1001 ] else [ 1 ])

            let refusedAuthors =
                reports
                |> Seq.choose (fun r ->
                    match r with
                    | EnvelopeNotAccepted(ReplyUndeclared _, who, _) -> Some who
                    | _ -> None)
                |> List.ofSeq

            let authors =
                refusedAuthors
                @ (records |> Seq.map (fun r -> StepOf.author r.Of) |> List.ofSeq)

            expect
                (sprintf "%s: the answer's author is %s's, among %A" name author authors)
                (List.contains (Foreign author) authors)

            expect
                (sprintf "%s: and as Interpreter.tryKind reads it" name)
                ((Interpreter.tryKind "twice" interpreter |> Option.map (fun k -> k.Answers)) = Some(Untrusted author)))
]

/// What the host is shown, and how often it is computed: `View` is a pure function of the model, so it is asked once for
/// each model installed, and the host is still handed a view at every drain.
type private Shown = { Of: int list }

let private views: Case list =
    /// A runtime whose views are counted, over a host that keeps each view it is handed.
    let counted
        (comp: Component<unit, Model, Msg, Eff, Res, int list>)
        (tweak: Host<Model, Msg, Eff, Res, Shown> -> Host<Model, Msg, Eff, Res, Shown>)
        (make:
            Component<unit, Model, Msg, Eff, Res, Shown>
                -> Host<Model, Msg, Eff, Res, Shown>
                -> Runtime<_, _, _, _, _, _>)
        =
        let computed = ref 0
        let handed = ResizeArray<Shown>()

        let watched: Component<unit, Model, Msg, Eff, Res, Shown> = {
            Init = comp.Init
            Update = comp.Update
            Resources = comp.Resources
            View =
                fun model ->
                    computed.Value <- computed.Value + 1
                    { Of = model.Seen }
        }

        let host = tweak (Host.create Decide.allowAll (fun () -> 1L) 1UL handed.Add)
        let runtime = make watched host
        runtime.Start()
        runtime, computed, handed

    let fresh (interpreter: Interpreter<Msg, Eff, Res>) comp host = Runtime(comp, interpreter, host, ())

    /// `M n` with `n` negative leaves the model the instance it was; every other message moves it.
    let moving: Component<unit, Model, Msg, Eff, Res, int list> = {
        echo with
            Update =
                fun stamp msg model ->
                    match msg with
                    | M n when n < 0 -> model, []
                    | M 13 -> failwith "update threw"
                    | _ -> echo.Update stamp msg model
    }

    [
        case
            "the view is computed once for each model installed, and the host is handed one at every drain"
            (fun expect ->
                let decide (proposal: Proposal<Eff, Res>) =
                    match proposal.Effects with
                    | (_, E 7) :: _ -> Deny "no sevens"
                    | (_, E 8) :: _ when proposal.Grant.IsNone -> NeedsApproval
                    | _ -> Allow

                let runtime, computed, handed =
                    counted moving (fun h -> { h with Decide = decide }) (fresh (Probe()).Interpreter)

                // The count of views computed, the renders the runtime counts and the views the host was handed.
                let after what (wanted: int) (renders: int) =
                    same expect (what + ": views computed") computed.Value wanted
                    same expect (what + ": renders") (runtime.Renders, handed.Count) (renders, renders)

                    same
                        expect
                        (what + ": the host holds the model's view")
                        handed.[handed.Count - 1].Of
                        runtime.Model.Seen

                after "at boot" 1 1
                runtime.Dispatch(M -1, user) |> ignore
                after "a message that left the model as it was" 1 2

                expect
                    "the host is handed the view it was handed before, and not an equal one"
                    (obj.ReferenceEquals(handed.[0], handed.[1]))

                runtime.Dispatch(M 1, user) |> ignore
                after "a message that moved it" 2 3
                runtime.Dispatch(M 13, user) |> ignore
                after "a throwing update" 2 4
                runtime.Dispatch(M 8, user) |> ignore
                after "a step that parks" 2 5
                runtime.Reject runtime.Parked.Head.Id |> ignore
                after "a rejection" 2 6
                runtime.Dispatch(M 8, user) |> ignore
                after "a step that parks again" 2 7

                runtime.Approve(Grant.mint runtime.Parked.Head.Id runtime.Parked.Head.Proposal (User "v") 9L 1)
                |> ignore

                after "an approval that commits" 3 8
                // The refusal's own message moves the model: one drain, one view.
                runtime.Dispatch(M 7, user) |> ignore
                after "a step denied, and the message that says so" 4 9)
        case
            "a drain that yields is handed a view at each part, and a view is computed only for a model that moved"
            (fun expect ->
                let pending = ResizeArray<unit -> unit>()
                let mutable self = fun (_: int) -> ()

                let bursting =
                    Probe(
                        answer =
                            fun _ ->
                                Signal(fun () ->
                                    for n in [ -1; -2; -3; -4; 2 ] do
                                        self n)
                    )

                let runtime, computed, handed =
                    counted
                        {
                            moving with
                                Update =
                                    fun stamp msg model ->
                                        match msg with
                                        | M 1 -> model, [ Do(E 1) ]
                                        | M 2 -> fst (moving.Update stamp msg model), []
                                        | _ -> moving.Update stamp msg model
                        }
                        (fun h -> {
                            h with
                                Schedule = pending.Add
                                Fuel = { h.Fuel with Drain = 2 }
                        })
                        (fresh bursting.Interpreter)

                self <- fun n -> runtime.Dispatch(M n, user) |> ignore
                runtime.Dispatch(M 1, user) |> ignore

                while pending.Count > 0 do
                    let next = pending.[0]
                    pending.RemoveAt 0
                    next ()

                same expect "six messages, two to a part" (runtime.Yields, runtime.Renders, handed.Count) (2, 4, 4)
                same expect "the boot's view and the moved model's" computed.Value 2
                same expect "the model" runtime.Model.Seen [ 2 ])
        case "a model that is a value has its view computed again whenever an update ran" (fun expect ->
            // Identity is no question to ask of a value on both hosts, so an equal one counts as moved; a step that ran no
            // update to its end leaves what was installed.
            let computed = ResizeArray<int>()

            let comp: Component<unit, int, Msg, Eff, Res, int> =
                Component.plain
                    (fun () -> 7, [])
                    (fun msg model -> if msg = M 13 then failwith "update threw" else model, [])
                    (fun _ -> Map.empty)
                    (fun model ->
                        computed.Add model
                        model)

            let handed = ResizeArray<int>()

            let runtime =
                Runtime(comp, (Probe()).Interpreter, Host.create Decide.allowAll (fun () -> 1L) 1UL handed.Add, ())

            runtime.Start()
            runtime.Dispatch(M 1, user) |> ignore
            same expect "an equal value, computed again" (computed.Count, handed.Count) (2, 2)
            runtime.Dispatch(M 13, user) |> ignore
            same expect "a refused step computes none" (computed.Count, handed.Count) (2, 3))
        case
            "a view that throws is not kept: it is computed again, and the view before it is never shown for it"
            (fun expect ->
                let mutable broken = false
                let mutable computed = 0
                let handed = ResizeArray<int list>()

                let comp = {
                    moving with
                        View =
                            fun model ->
                                computed <- computed + 1

                                if broken then
                                    failwith "the view threw"

                                model.Seen
                }

                let runtime =
                    Runtime(comp, (Probe()).Interpreter, Host.create Decide.allowAll (fun () -> 1L) 1UL handed.Add, ())

                runtime.Start()
                broken <- true

                let throws (msg: Msg) =
                    try
                        runtime.Dispatch(msg, user) |> ignore
                        false
                    with _ ->
                        true

                expect "the throw reaches the producer" (throws (M 1))
                expect "and again at a drain that left the model as it was" (throws (M -1))
                same expect "nothing was shown for it" (List.ofSeq handed) [ [] ]
                same expect "each attempt was a render, and asked the view" (runtime.Renders, computed) (3, 3)
                broken <- false
                runtime.Dispatch(M -1, user) |> ignore
                same expect "the model's view, once it can be computed" (List.ofSeq handed) [ []; [ 1 ] ]
                runtime.Dispatch(M -1, user) |> ignore
                same expect "which is then kept" (computed, handed.Count) (4, 3))
        case "a resumed runtime computes the view of the model it was given" (fun expect ->
            let model = { empty with Seen = [ 5 ] }

            let runtime, computed, handed =
                counted moving id (fun comp host ->
                    Runtime.Resume(comp, (Probe()).Interpreter, host, model, [ ResumedStep.Fresh(Then(M -1)) ], 9L))

            same expect "its first paint" (computed.Value, handed.[0].Of) (1, [ 5 ])
            runtime.Dispatch(M -1, user) |> ignore
            same expect "then once, until the model moves" (computed.Value, handed.Count) (1, runtime.Renders)
            runtime.Dispatch(M 6, user) |> ignore
            same expect "and again when it does" (computed.Value, handed.[handed.Count - 1].Of) (2, [ 5; 6 ]))
#if !FABLE_COMPILER
        // .NET only: whether an object is still held is a question for its garbage collector.
        case "a terminated runtime holds no view" (fun expect ->
            let run () =
                let mutable last = WeakReference null

                let host =
                    Host.create Decide.allowAll (fun () -> 1L) 1UL (fun (view: Shown) -> last <- WeakReference view)

                let comp: Component<unit, Model, Msg, Eff, Res, Shown> = {
                    Init = echo.Init
                    Update = echo.Update
                    Resources = echo.Resources
                    View = fun model -> { Of = model.Seen }
                }

                let runtime = Runtime(comp, (Probe()).Interpreter, host, ())
                runtime.Start()
                runtime.Dispatch(M 1, user) |> ignore
                runtime, last

            let collect () =
                for _ in 1..3 do
                    GC.Collect()
                    GC.WaitForPendingFinalizers()

            let runtime, last = run ()
            collect ()
            let whileLive = last.IsAlive
            runtime.Terminate()
            collect ()
            expect "the last view is held while the runtime may show it again" whileLive
            expect "and by nothing once it has terminated" (not last.IsAlive)
            same expect "the model is kept" runtime.Model.Seen [ 1 ])
#endif
    ]

/// A lifted child's seed is in every id it minted, and a log is replayed from it: it is the one its key always gave.
let private lifts: Case list = [
    case
        "a lifted child reads the seed Stamp.forChild gives for its key, and its parent's time and sequence"
        (fun expect ->
            let child: Component<unit, Stamp option, int, NoEffect, int, unit> = {
                Init = fun () -> None, []
                Update = fun stamp _ _ -> Some stamp, []
                Resources =
                    fun model ->
                        match model with
                        | None -> Map.empty
                        | Some _ -> Map.ofList [ ResourceKey.named "timer" "1", 5; ResourceKey.constant "feed", 6 ]
                View = ignore
            }

            for key, id in
                [
                    "", "02bd0b4f191757fa"
                    "notes", "022c3ec7e35746b3"
                    "settings/portfolio-analytics", "a74d9ceedeab61f4"
                    "caf\u00e9 \U0001F600", "8f649d43992dadef"
                ] do
                let lifted =
                    Component.lift key (fun (m: int) -> m) (fun (e: NoEffect) -> e) (fun (r: int) -> r + 1) child

                for sequence in [ 1L; 2L; 900L ] do
                    let stamp = {
                        At = 1000L + sequence
                        Sequence = sequence
                        Seed = Seed.ofSequence 42UL sequence
                    }

                    let model, _ = lifted.Update stamp 0 None

                    same expect (sprintf "under %A at %d" key sequence) model (Some(Stamp.forChild key stamp))

                let first = Stamp.freshId 0 (Stamp.forChild key (Stamp.forTest 1L))
                same expect (sprintf "the first id under %A is the one it always was" key) first id
                expect "no resource is none under any key" (lifted.Resources None).IsEmpty

                same
                    expect
                    (sprintf "the resources under %A, each below the key" key)
                    (lifted.Resources(Some(Stamp.forTest 1L)))
                    (Map.ofList [
                        ResourceKey.prefix key (ResourceKey.named "timer" "1"), 6
                        ResourceKey.prefix key (ResourceKey.constant "feed"), 7
                    ]))
]

/// What a lifted child with no resources costs its parent at a diff, counted.
let private liftedResources: Case list =
#if FABLE_COMPILER
    []
#else
    [
        // .NET only: what is counted is the bytes the lift allocates, which Node does not report.
        case "a lifted child with no resources is asked for them, and nothing is built from none" (fun expect ->
            let child: Component<unit, int, int, NoEffect, int, unit> =
                Component.plain (fun () -> 0, []) (fun _ model -> model, []) (fun _ -> Map.empty) ignore

            let lifted = Component.lift "child" id id id child
            lifted.Resources 0 |> ignore
            let before = GC.GetAllocatedBytesForCurrentThread()

            for model in 1..1000 do
                lifted.Resources model |> ignore

            let allocated = GC.GetAllocatedBytesForCurrentThread() - before
            expect (sprintf "a thousand diffs allocate %d bytes" allocated) (allocated < 1000L))
    ]
#endif

/// The order a chain runs in, held to the rule as it is written: a queue, and nothing else.
let private chains: Case list =
    /// The rule with a list for its queue: take the first message, and put what it emits behind the rest.
    let rule
        (update: Stamp -> int -> int list -> int list * Step<int, int> list)
        (stamp: Stamp)
        (fuel: int)
        (model: int list)
        (msg: int)
        : ChainOutcome<int list, int> =
        let rec go (queue: (int * uint64) list) effects count model =
            match queue with
            | [] ->
                Computed {
                    Model = model
                    Effects = effects
                    Messages = count
                }
            | _ when count >= fuel -> TooLong fuel
            | (msg, seed) :: rest ->
                let model', steps = update { stamp with Seed = seed } msg model

                let emitted =
                    steps
                    |> List.indexed
                    |> List.collect (fun (position, step) ->
                        match step with
                        | Then next -> [ next, Seed.forFollowUp seed position ]
                        | Do _ -> [])

                go (rest @ emitted) (effects @ Step.effects steps) (count + 1) model'

        go [ msg, stamp.Seed ] [] 0 model

    /// The first message sends `width` more, and each of those one.
    let wide (width: int) (_: Stamp) (msg: int) (count: int) : int * Step<int, int> list =
        count + 1,
        (if msg = 2 then List.init width (fun _ -> Then 1)
         elif msg = 1 then [ Then 0; Do 1 ]
         else [])

    [
        case "a chain runs each message after every one sent before it, under the seed of its place" (fun expect ->
            for round in 1..200 do
                let rand = Rand.Rand(round * 7919)

                // What each message sends, fixed before the run: the same message sends the same again, so some end and
                // some meet their fuel.
                let sends = [|
                    for _ in 0..9 ->
                        [
                            for _ in 1 .. rand.Next 4 ->
                                if rand.Chance(1, 3) then
                                    Do(rand.Next 100)
                                else
                                    Then(rand.Next 14)
                        ]
                |]

                // The model is the seeds read and the messages run, newest first.
                let update (stamp: Stamp) (msg: int) (model: int list) =
                    int (stamp.Seed &&& 0xFFFFFUL) :: msg :: model, (if msg < 10 then sends.[msg] else [])

                let stamp = {
                    At = 1L
                    Sequence = 1L
                    Seed = Seed.mix (uint64 round)
                }

                for fuel in [ 1; 5; 40 ] do
                    let ran = Chain.compute update stamp fuel [] (round % 10)
                    let ruled = rule update stamp fuel [] (round % 10)

                    expect
                        (sprintf "round %d under a fuel of %d: %A, and the rule %A" round fuel ran ruled)
                        (ran = ruled))
        case "a chain of thousands runs to its end, long or wide, in bounded stack space" (fun expect ->
            let stamp = Stamp.forTest 1L

            match Chain.compute (wide 4000) stamp 8001 0 2 with
            | Computed chain ->
                same expect "wide" (chain.Model, chain.Messages, chain.Effects.Length) (8001, 8001, 4000)
            | other -> expect (sprintf "wide: %A" other) false

            same expect "wide, one message past the fuel" (Chain.compute (wide 4000) stamp 8000 0 2) (TooLong 8000)

            let long (_: Stamp) (msg: int) (count: int) : int * Step<int, int> list =
                count + 1, (if msg > 0 then [ Then(msg - 1) ] else [])

            match Chain.compute long stamp 20_001 0 20_000 with
            | Computed chain -> same expect "long" (chain.Model, chain.Messages) (20_001, 20_001)
            | other -> expect (sprintf "long: %A" other) false)
#if !FABLE_COMPILER
        // .NET only: what is counted is the bytes a chain allocates, which Node does not report.
        case "a chain twice as wide copies twice as much, and not four times" (fun expect ->
            let allocatedBy (width: int) =
                let before = GC.GetAllocatedBytesForCurrentThread()

                Chain.compute (wide width) (Stamp.forTest 1L) Int32.MaxValue 0 2 |> ignore

                GC.GetAllocatedBytesForCurrentThread() - before

            allocatedBy 10 |> ignore
            let once, twice = allocatedBy 1000, allocatedBy 2000
            expect (sprintf "%d bytes at 1000 wide, and %d at 2000" once twice) (twice < once * 5L / 2L))
#endif
    ]

let cases: Case list =
    surface
    @ namedDecisions
    @ stepLog
    @ bounds
    @ replies
    @ throwingReplies
    @ descriptions
    @ valueModels
    @ placements
    @ repeatedKinds
    @ views
    @ lifts
    @ liftedResources
    @ chains
    @ [
        // ---- 8.1 Envelopes and acceptance -----------------------------------------------------------------
        case "rule 1-2: a reply is authored from its kind's Answers, never by the performer" (fun expect ->
            let authors = ResizeArray<Principal>()

            let probe =
                Probe(
                    answer = (fun n -> Fuaran.MVU.Reply(fun deliver -> deliver Replied (Reply n))),
                    kindOf = (fun n -> if n = 1 then "model-call" else "first-party")
                )

            let runtime, _, _ =
                start echo probe (fun h -> {
                    h with
                        Decide =
                            fun p ->
                                authors.Add p.Author
                                Allow
                })

            runtime.Dispatch(M 1, user) |> ignore
            runtime.Dispatch(M 2, user) |> ignore

            expect
                "the user's step, the model's reply, the user's step, the host's reply"
                (List.ofSeq authors = [ Host; user; Foreign "model"; user; Host ]))
        case
            "rule 3: an envelope is refused when terminated, from a revoked instance, or by a full bounded queue - and the producer is told"
            (fun expect ->
                let probe = Probe()

                let comp =
                    subject (fun _ _ -> []) (fun msg m ->
                        match msg with
                        | M 1 -> [ 1, 0 ]
                        | M 2 -> []
                        | _ -> m.Wants)

                let runtime, _, reports = start comp probe id
                runtime.Dispatch(M 1, user) |> ignore
                let emitter = probe.LastEmitter 1
                runtime.Dispatch(M 2, user) |> ignore
                emitter (M 3)

                expect
                    "revoked"
                    (reports
                     |> Seq.exists (fun r ->
                         match r with
                         | EnvelopeNotAccepted(Revoked, _, _) -> true
                         | _ -> false))

                runtime.Terminate()
                expect "terminated is told" (runtime.Dispatch(M 4, user) = Error Terminated)
                // A bounded queue of one: two dispatches from inside a step overflow it.
                let probe2 = Probe(answer = (fun _ -> Signal ignore))
                let mutable inner: Runtime<unit, Model, Msg, Eff, Res, int list> option = None

                let probe2 =
                    Probe(
                        answer =
                            (fun n ->
                                Signal(fun () ->
                                    inner.Value.Dispatch(M(n + 10), user) |> ignore
                                    inner.Value.Dispatch(M(n + 20), user) |> ignore))
                    )

                let comp2 =
                    subject
                        (fun msg _ ->
                            match msg with
                            | M 1 -> [ Do(E 1) ]
                            | _ -> [])
                        noWants

                let runtime2, _, reports2 =
                    start comp2 probe2 (fun h -> { h with Queue = Queue.bounded 1 })

                inner <- Some runtime2
                runtime2.Dispatch(M 1, user) |> ignore

                expect
                    "one refused as full"
                    (reports2
                     |> Seq.filter (fun r ->
                         match r with
                         | EnvelopeNotAccepted(QueueFull, _, _) -> true
                         | _ -> false)
                     |> Seq.length = 1)

                expect "the other landed" (runtime2.Model.Seen = [ 1; 11 ])
                // A growing queue at its ceiling: clamping admits up to the ceiling, and a push beyond it answers
                // QueueFull as a bounded ring does, never throwing a host exception.
                let mutable innerGrowing: Runtime<unit, Model, Msg, Eff, Res, int list> option =
                    None

                let mutable dispatchResults: Result<int64, NotAccepted> list = []

                let probe3 =
                    Probe(
                        answer =
                            (fun n ->
                                Signal(fun () ->
                                    dispatchResults <- [
                                        innerGrowing.Value.Dispatch(M(n + 10), user)
                                        innerGrowing.Value.Dispatch(M(n + 20), user)
                                        innerGrowing.Value.Dispatch(M(n + 30), user)
                                        innerGrowing.Value.Dispatch(M(n + 40), user)
                                    ]))
                    )

                let runtime3, _, reports3 =
                    start comp2 probe3 (fun h -> {
                        h with
                            Queue = Queue.Growing(Fuaran.MVU.Kernel.DrainBuffer(2, 3))
                    })

                innerGrowing <- Some runtime3
                expect "initial dispatch accepted" (Result.isOk (runtime3.Dispatch(M 1, user)))

                expect
                    "three accepted up to the clamped ceiling, fourth refused with QueueFull"
                    (List.map Result.isOk dispatchResults = [ true; true; true; false ]
                     && List.last dispatchResults = Error QueueFull)

                expect
                    "one growing refusal reported as QueueFull"
                    (reports3
                     |> Seq.filter (fun r ->
                         match r with
                         | EnvelopeNotAccepted(QueueFull, _, _) -> true
                         | _ -> false)
                     |> Seq.length = 1)

                expect "the accepted messages drained in order" (runtime3.Model.Seen = [ 1; 11; 21; 31 ]))
        // ---- 8.2 A step --------------------------------------------------------------------------------------
        case
            "rule 4: a chain is first-in first-out: a message, then its follow-ups, each follow-up's own behind them"
            (fun expect ->
                let probe = Probe()

                let comp =
                    subject
                        (fun msg _ ->
                            match msg with
                            | M 1 -> [ Then(M 2); Then(M 3) ]
                            | M 2 -> [ Then(M 4) ]
                            | _ -> [])
                        noWants

                let runtime, _, _ = start comp probe id
                runtime.Dispatch(M 1, user) |> ignore
                expect "1, 2, 3, then 2's follow-up 4" (runtime.Model.Seen = [ 1; 2; 3; 4 ])

                expect
                    "one step"
                    (runtime.Log
                     |> List.filter (fun r ->
                         r.Outcome = Committed
                         && (match r.Of with
                             | Step _ -> true
                             | _ -> false))
                     |> List.length = 1))
        case
            "rule 5: a chain over its fuel is refused whole and reported; a follow-up loop cannot freeze the host"
            (fun expect ->
                let probe = Probe()

                let comp =
                    subject
                        (fun msg _ ->
                            match msg with
                            | Loop -> [ Do(E 9); Then Loop ]
                            | _ -> [])
                        noWants

                let runtime, _, reports =
                    start comp probe (fun h -> {
                        h with
                            Fuel = {
                                Fuel.defaults with
                                    Chain = 5
                                    Drain = 100
                            }
                    })

                runtime.Dispatch(Loop, user) |> ignore
                expect "refused as too long" (runtime.Refusals = [ ChainTooLong 5 ])
                expect "the model is untouched" (runtime.Model = empty)
                expect "nothing performed" (not (List.exists (fun (l: string) -> l.StartsWith "perform") probe.Log))

                expect
                    "reported"
                    (reports
                     |> Seq.exists (fun r ->
                         match r with
                         | StepRefused(_, ChainTooLong 5) -> true
                         | _ -> false)))
        case
            "rule 6: computing a chain performs and installs nothing: a preview leaves the runtime as it was"
            (fun expect ->
                let probe = Probe()

                let comp =
                    subject
                        (fun msg _ ->
                            match msg with
                            | M 1 -> [ Do(E 1); Then(M 2) ]
                            | M 2 -> [ Do(E 2) ]
                            | _ -> [])
                        (fun _ _ -> [ 1, 0 ])

                let runtime, _, _ = start comp probe id
                let before = runtime.Model
                let preview = runtime.Preview(Stamp.forTest 1L, M 1, user)

                expect
                    "the chain was computed"
                    (match preview.Outcome with
                     | Computed c -> c.Effects = [ E 1; E 2 ] && c.Messages = 2
                     | _ -> false)

                same expect "nothing performed" probe.Log []
                expect "nothing installed" (obj.ReferenceEquals(before, runtime.Model) && runtime.Running.IsEmpty))
        case
            "rule 7: the step is decided as a unit: the proposal holds every effect of the chain and the whole plan"
            (fun expect ->
                let proposals = ResizeArray<Proposal<Eff, Res>>()
                let probe = Probe()

                let comp =
                    subject
                        (fun msg _ ->
                            match msg with
                            | M 1 -> [ Do(E 1); Then(M 2) ]
                            | M 2 -> [ Do(E 2) ]
                            | _ -> [])
                        (fun msg m ->
                            match msg with
                            | M 1 -> [ 1, 0 ]
                            | M 2 -> [ 2, 0 ]
                            | _ -> m.Wants)

                let runtime, _, _ =
                    start comp probe (fun h -> {
                        h with
                            Decide =
                                fun p ->
                                    proposals.Add p
                                    Allow
                    })

                runtime.Dispatch(M 1, user) |> ignore
                let p = proposals.[proposals.Count - 1]
                expect "both effects, in order" (List.map snd p.Effects = [ E 1; E 2 ])

                expect
                    "the plan of the FINAL model: key 2 starts, key 1 never did"
                    (List.map (fun (k, _, _) -> k) p.Starts = [ key 2 ] && p.Stops = []))
        case
            "rule 8: allow commits: the model, then every stop, then every start, then each effect once in emission order"
            (fun expect ->
                let probe = Probe()

                let comp =
                    subject
                        (fun msg _ ->
                            match msg with
                            | M 1 -> [ Do(E 1); Then(M 2) ]
                            | M 2 -> [ Do(E 2) ]
                            | M 3 -> [ Do(E 3) ]
                            | _ -> [])
                        (fun msg m ->
                            match msg with
                            | M 1 -> [ 1, 0; 2, 0 ]
                            | M 2 -> [ 2, 1; 3, 0 ]
                            | M 3 -> [ 1, 0; 2, 0 ]
                            | _ -> m.Wants)

                let runtime, _, _ = start comp probe id
                runtime.Dispatch(M 1, user) |> ignore

                same expect "starts (of the FINAL model), then performs" probe.Log [
                    "start 2/1"
                    "start 3/0"
                    "perform 1"
                    "perform 2"
                ]

                probe.Clear()
                runtime.Dispatch(M 3, user) |> ignore

                same expect "every stop (a restart's first), then every start, in key order, then the effect" probe.Log [
                    "stop 2/1"
                    "stop 3/0"
                    "start 1/0"
                    "start 2/0"
                    "perform 3"
                ])
        case
            "rule 9: needs approval parks: the model is untouched and the step waits; approval commits it on its own stamp"
            (fun expect ->
                let probe = Probe()

                let mutable gate = NeedsApproval

                let runtime, _, _ =
                    start echo probe (fun h -> {
                        h with
                            Decide = fun p -> if p.Effects = [] then Allow else gate
                    })

                runtime.Dispatch(M 1, user) |> ignore
                expect "parked" (List.length runtime.Parked = 1 && runtime.Model = empty && probe.Log = [])
                gate <- Allow
                let parked = runtime.Parked.Head
                expect "approved" (runtime.Approve(Grant.mint parked.Id parked.Proposal (User "approver") 10L 0))
                expect "committed" (runtime.Model.Seen = [ 1 ] && probe.Log = [ "perform 1" ] && runtime.Parked = []))
        case "rule 9: a rejected parked step is refused and the model untouched" (fun expect ->
            let probe = Probe()

            let runtime, _, _ =
                start echo probe (fun h -> {
                    h with
                        Decide = fun p -> if p.Effects = [] then Allow else NeedsApproval
                })

            runtime.Dispatch(M 1, user) |> ignore
            expect "rejected" (runtime.Reject runtime.Parked.Head.Id)
            expect "refused" (runtime.Refusals = [ Rejected ] && runtime.Model = empty && runtime.Parked = []))
        case
            "rule 10: deny refuses: the model is untouched, and Refused may give the component a message authored by the host"
            (fun expect ->
                let probe = Probe()
                let authors = ResizeArray<Principal * Source>()

                let runtime, _, _ =
                    start echo probe (fun h -> {
                        h with
                            Decide = fun p -> if p.Effects = [] then Allow else Deny "no"
                            Record =
                                fun r ->
                                    match r.Of with
                                    | Step e -> authors.Add((e.Author, e.Source))
                                    | _ -> ()
                    })

                runtime.Dispatch(M 1, user) |> ignore
                expect "the step was refused" (runtime.Refusals = [ Denied "no" ])

                expect
                    "the component got the refusal, authored by the host from the runtime"
                    (runtime.Model.Seen = [ -2 ]
                     && List.ofSeq authors = [ user, External; Host, FromRuntime ])

                same expect "nothing performed" probe.Log [ "refused" ])
        case "rule 11: a throw in update refuses the step, reports it and records it with a marker" (fun expect ->
            let probe = Probe()

            let comp = {
                subject (fun _ _ -> []) noWants with
                    Update =
                        fun _ msg m ->
                            match msg with
                            | M 7 -> failwith "seven"
                            | _ -> { m with Seen = m.Seen @ [ 1 ] }, []
            }

            let runtime, _, reports = start comp probe id
            runtime.Dispatch(M 7, user) |> ignore

            expect
                "refused"
                (match runtime.Refusals with
                 | [ UpdateThrew _ ] -> true
                 | _ -> false)

            expect
                "reported"
                (reports
                 |> Seq.exists (fun r ->
                     match r with
                     | StepRefused(_, UpdateThrew _) -> true
                     | _ -> false))

            expect
                "recorded with a marker"
                (runtime.Log
                 |> List.exists (fun r ->
                     match r.Outcome with
                     | Refused reason -> reason.StartsWith "update threw"
                     | _ -> false))

            runtime.Dispatch(M 8, user) |> ignore
            expect "the next step proceeds" (runtime.Model.Seen = [ 1 ]))
        case
            "rule 2 and 3: an effect of an unregistered kind refuses the step, because its reply could not be authored"
            (fun expect ->
                let probe = Probe(kindOf = (fun _ -> "nobody-registered-this"))

                let runtime, _, _ = start echo probe id
                runtime.Dispatch(M 1, user) |> ignore

                expect
                    "refused"
                    (runtime.Refusals = [ Unregistered "nobody-registered-this" ]
                     && runtime.Model = empty))
        case
            "rule 8: a performer that throws is reported and the component may be told; the step stays committed"
            (fun expect ->
                let probe = Probe()

                let comp =
                    subject
                        (fun msg _ ->
                            match msg with
                            | M 1 -> [ Do Boom; Do(E 2) ]
                            | _ -> [])
                        noWants

                let runtime, _, reports = start comp probe id
                runtime.Dispatch(M 1, user) |> ignore

                expect
                    "committed, the later effect still performed"
                    (runtime.Model.Seen = [ 1; -2 ] && List.contains "perform 2" probe.Log)

                expect
                    "reported"
                    (reports
                     |> Seq.exists (fun r ->
                         match r with
                         | Report.PerformerThrew(1L, Boom, _) -> true
                         | _ -> false)))
        // ---- 8.3 A drain -------------------------------------------------------------------------------------
        case
            "rule 12: a drain processes until the queue is empty; DrainEnded runs then and may accept more, which join the drain"
            (fun expect ->
                let probe = Probe()
                let comp = subject (fun _ _ -> []) noWants
                let mutable runtimeRef: Runtime<unit, Model, Msg, Eff, Res, int list> option = None
                let mutable once = true

                probe.OnDrainEnded(fun () ->
                    match runtimeRef with
                    | Some r when once ->
                        once <- false
                        r.Dispatch(M 99, user) |> ignore
                    | _ -> ())

                let runtime, views, _ = start comp probe id
                runtimeRef <- Some runtime
                let renders = views.Count
                runtime.Dispatch(M 1, user) |> ignore
                expect "99 joined the drain" (runtime.Model.Seen = [ 1; 99 ])
                expect "one render for the drain" (views.Count = renders + 1))
        case "rule 13: render once at the end of a drain; a render that dispatches opens a new drain" (fun expect ->
            let probe = Probe()
            let comp = subject (fun _ _ -> []) noWants
            let mutable runtimeRef: Runtime<unit, Model, Msg, Eff, Res, int list> option = None
            let mutable fired = false
            let views = ResizeArray<int list>()

            let render (v: int list) =
                views.Add v

                if not fired && v = [ 1 ] then
                    fired <- true
                    runtimeRef.Value.Dispatch(M 2, user) |> ignore

            let host = Host.create Decide.allowAll (fun () -> 1L) 1UL render
            let runtime = Runtime(comp, probe.Interpreter, host, ())
            runtime.Start()
            runtimeRef <- Some runtime
            runtime.Dispatch(M 1, user) |> ignore

            expect
                "the boot paint, the drain's render, then the new drain's render"
                (List.ofSeq views = [ []; [ 1 ]; [ 1; 2 ] ]))
        case
            "rule 14: a drain has fuel in steps; at the bound it renders and continues, dropping nothing and keeping order"
            (fun expect ->
                let probe = Probe()
                let mutable runtimeRef: Runtime<unit, Model, Msg, Eff, Res, int list> option = None

                let probe =
                    Probe(
                        answer =
                            (fun n ->
                                Signal(fun () ->
                                    for i in 1..6 do
                                        runtimeRef.Value.Dispatch(M(n * 10 + i), user) |> ignore))
                    )

                let comp =
                    subject
                        (fun msg _ ->
                            match msg with
                            | M 1 -> [ Do(E 1) ]
                            | _ -> [])
                        noWants

                let runtime, views, reports =
                    start comp probe (fun h -> {
                        h with
                            Fuel = {
                                Fuel.defaults with
                                    Chain = 8
                                    Drain = 2
                            }
                    })

                runtimeRef <- Some runtime
                let renders = views.Count
                runtime.Dispatch(M 1, user) |> ignore
                same expect "every message, in order" runtime.Model.Seen [ 1; 11; 12; 13; 14; 15; 16 ]
                same expect "three yields" runtime.Yields 3
                same expect "one render per drain: the first, then one per continuation" views.Count (renders + 4)

                expect
                    "each yield reported"
                    (reports
                     |> Seq.filter (fun r ->
                         match r with
                         | Yielded _ -> true
                         | _ -> false)
                     |> Seq.length = 3))
        case
            "rule 15: boot paints the Init model, then performs Init's steps authored by the host, then starts the resources"
            (fun expect ->
                let probe = Probe()
                let authors = ResizeArray<Principal>()

                let comp = {
                    subject (fun _ _ -> []) noWants with
                        Init = fun () -> { empty with Wants = [ 1, 0 ] }, [ Do(E 1); Then(M 2) ]
                }

                let runtime, views, _ =
                    start comp probe (fun h -> {
                        h with
                            Decide =
                                fun p ->
                                    authors.Add p.Author
                                    Allow
                    })

                expect "the Init model was painted first" (views.[0] = [])

                expect
                    "Init's follow-up ran and the model moved, then it was painted again"
                    (runtime.Model.Seen = [ 2 ] && views.Count = 2 && views.[1] = [ 2 ])

                expect "the boot step is the host's" (List.ofSeq authors = [ Host ])

                same expect "the resources started at boot, after the paint and the effect" probe.Log [
                    "start 1/0"
                    "perform 1"
                ])
        // ---- 8.4 Resources -----------------------------------------------------------------------------------
        case
            "rule 16-17: the plan is start, stop, keep or restart per key; every stop precedes every start, in key order"
            (fun expect ->
                let probe = Probe()

                let comp =
                    subject (fun _ _ -> []) (fun msg m ->
                        match msg with
                        | M 1 -> [ 1, 0; 2, 0; 3, 0 ]
                        | M 2 -> [ 2, 1; 3, 0; 4, 0 ]
                        | _ -> m.Wants)

                let runtime, _, _ = start comp probe id
                runtime.Dispatch(M 1, user) |> ignore
                probe.Clear()
                runtime.Dispatch(M 2, user) |> ignore

                same expect "stop 1 (gone), stop 2 (changed), start 2, start 4; 3 kept" probe.Log [
                    "stop 1/0"
                    "stop 2/0"
                    "start 2/1"
                    "start 4/0"
                ])
        case
            "rule 18: a start is issued its token before it is called, so a message it emits at once is accepted; a stop revokes before disposing"
            (fun expect ->
                let probe = Probe()

                let comp =
                    subject (fun _ _ -> []) (fun msg m ->
                        match msg with
                        | M 1 -> [ 1, 0 ]
                        | M 2 -> []
                        | _ -> m.Wants)

                let eager: Interpreter<Msg, Eff, Res> = {
                    probe.Interpreter with
                        Resource =
                            fun k r ->
                                let started = probe.Interpreter.Resource k r

                                {
                                    started with
                                        Start =
                                            fun emit ->
                                                let handle = started.Start emit
                                                emit Replied (M 50)
                                                handle
                                }
                }

                let views = ResizeArray<int list>()

                let runtime =
                    Runtime(comp, eager, Host.create Decide.allowAll (fun () -> 1L) 1UL views.Add, ())

                runtime.Start()
                runtime.Dispatch(M 1, user) |> ignore
                expect "the eager event was accepted and processed in the same drain" (runtime.Model.Seen = [ 1; 50 ])
                let emitter = probe.LastEmitter 1
                runtime.Dispatch(M 2, user) |> ignore
                let before = runtime.RefusedAtAcceptance
                emitter (M 51)

                expect
                    "a late event through the stopped instance is refused"
                    (runtime.RefusedAtAcceptance = before + 1 && runtime.Model.Seen = [ 1; 50; 2 ]))
        case
            "rule 19: a start that throws is held, reported through Lost, and not tried again until its description changes"
            (fun expect ->
                let probe = Probe(startThrows = (fun k -> k = 1))

                let comp =
                    subject (fun _ _ -> []) (fun msg m ->
                        match msg with
                        | M 1 -> [ 1, 0 ]
                        | M 2 -> [ 1, 0 ]
                        | M 3 -> [ 1, 1 ]
                        | _ -> m.Wants)

                let runtime, _, reports = start comp probe id
                runtime.Dispatch(M 1, user) |> ignore
                expect "held" (runtime.Held = Map.ofList [ key 1, R 0 ] && runtime.Running.IsEmpty)
                expect "the component was told" (runtime.Model.Seen = [ 1; -101 ])

                expect
                    "reported"
                    (reports
                     |> Seq.exists (fun r ->
                         match r with
                         | ResourceLost _ -> true
                         | _ -> false))

                let lost =
                    reports
                    |> Seq.filter (fun r ->
                        match r with
                        | ResourceLost _ -> true
                        | _ -> false)
                    |> Seq.length

                runtime.Dispatch(M 2, user) |> ignore

                expect
                    "not tried again under the same description"
                    (reports
                     |> Seq.filter (fun r ->
                         match r with
                         | ResourceLost _ -> true
                         | _ -> false)
                     |> Seq.length = lost)

                runtime.Dispatch(M 3, user) |> ignore

                expect
                    "tried again when the description changed"
                    (reports
                     |> Seq.filter (fun r ->
                         match r with
                         | ResourceLost _ -> true
                         | _ -> false)
                     |> Seq.length = lost + 1))
        case
            "rule 20: if Resources throws nothing changes and it is tried again at the next step; a throw is never read as an empty map"
            (fun expect ->
                let probe = Probe()
                let mutable throwOnce = true

                let comp = {
                    subject (fun _ _ -> []) (fun _ _ -> [ 1, 0 ]) with
                        Resources =
                            fun m ->
                                if throwOnce then
                                    throwOnce <- false
                                    failwith "resources threw"

                                m.Wants |> List.map (fun (k, d) -> key k, R d) |> Map.ofList
                }

                let runtime, _, reports = start comp probe id
                // The boot threw: nothing started, and the step still committed.
                same
                    expect
                    "reported, nothing started, nothing stopped"
                    (reports
                     |> Seq.exists (fun r ->
                         match r with
                         | ResourcesThrew _ -> true
                         | _ -> false),
                     probe.Log)
                    (true, [])

                runtime.Dispatch(M 1, user) |> ignore
                same expect "tried again at the next step" (probe.Log, runtime.Model.Seen) ([ "start 1/0" ], [ 1 ]))
        case
            "rule 21: resources are level-triggered: a key present only in the middle of a chain is never started"
            (fun expect ->
                let probe = Probe()

                let comp =
                    subject
                        (fun msg _ ->
                            match msg with
                            | M 1 -> [ Then(M 2) ]
                            | _ -> [])
                        (fun msg m ->
                            match msg with
                            | M 1 -> [ 1, 0 ]
                            | M 2 -> []
                            | _ -> m.Wants)

                let runtime, _, _ = start comp probe id
                runtime.Dispatch(M 1, user) |> ignore
                same expect "never started" (probe.Log, runtime.Running.IsEmpty) ([], true))
        case "rule 22: the diff is skipped when the model is the same instance as at the last diff" (fun expect ->
            let probe = Probe()
            let mutable calls = 0

            let comp = {
                subject (fun _ _ -> []) noWants with
                    Update =
                        fun _ msg m ->
                            (match msg with
                             | M 1 -> m
                             | _ -> { m with Seen = m.Seen @ [ 2 ] }),
                            []
                    Resources =
                        fun m ->
                            calls <- calls + 1
                            Map.empty
            }

            let runtime, _, _ = start comp probe id
            let afterBoot = calls
            runtime.Dispatch(M 1, user) |> ignore
            expect "the same instance: no diff" (calls = afterBoot)
            runtime.Dispatch(M 2, user) |> ignore
            expect "a new instance: diffed" (calls = afterBoot + 1))
        // ---- 8.5 Termination ----------------------------------------------------------------------------------
        case "rule 23: a termination requested during a step takes effect when the step ends" (fun expect ->
            let mutable runtimeRef: Runtime<unit, Model, Msg, Eff, Res, int list> option = None

            let probe =
                Probe(
                    answer =
                        (fun n ->
                            Signal(fun () ->
                                if n = 1 then
                                    runtimeRef.Value.Terminate()))
                )

            let comp =
                subject
                    (fun msg _ ->
                        match msg with
                        | M 1 -> [ Do(E 1); Do(E 2); Then(M 9) ]
                        | _ -> [])
                    noWants

            let runtime, views, _ = start comp probe id
            runtimeRef <- Some runtime
            let renders = views.Count
            runtime.Dispatch(M 1, user) |> ignore
            runtime.Dispatch(M 2, user) |> ignore

            same
                expect
                "the step completed: both effects handed over, the whole chain installed"
                (probe.Log, runtime.Model.Seen)
                ([ "perform 1"; "perform 2" ], [ 1; 9 ])

            expect "then terminated: no render, nothing more" (runtime.IsTerminated && views.Count = renders))
        case
            "rule 24: teardown stops every resource, cancels every parked step, refuses what was in flight, and hands the final model to the host"
            (fun expect ->
                let probe =
                    Probe(
                        answer =
                            (fun n -> Fuaran.MVU.Reply(fun deliver -> if n = 3 then () else deliver Replied (Reply n)))
                    )

                let mutable final: Model option = None
                let mutable gate = Allow

                let comp =
                    subject
                        (fun msg _ ->
                            match msg with
                            | M 3 -> [ Do(E 3) ]
                            | M n -> [ Do(E n) ]
                            | _ -> [])
                        (fun msg m ->
                            match msg with
                            | M 1 -> [ 1, 0; 2, 0 ]
                            | _ -> m.Wants)

                let runtime, _, _ =
                    start comp probe (fun h -> {
                        h with
                            Decide = fun p -> if p.Effects = [] then Allow else gate
                            OnTerminated = fun m -> final <- Some m
                    })

                runtime.Dispatch(M 1, user) |> ignore
                gate <- NeedsApproval
                runtime.Dispatch(M 2, user) |> ignore
                expect "one parked" (List.length runtime.Parked = 1)
                probe.Clear()
                runtime.Terminate()

                expect
                    "every running instance stopped"
                    (probe.Log = [ "stop 1/0"; "stop 2/0" ] && runtime.Running.IsEmpty)

                expect
                    "the parked step resolved as cancelled"
                    (runtime.Parked = [] && List.contains Cancelled runtime.Refusals)

                expect "the final model handed to the host" (final = Some runtime.Model))
        case "rule 25: after termination nothing is accepted, performed, started or rendered" (fun expect ->
            let mutable late: (Msg -> unit) option = None

            let probe =
                Probe(answer = (fun n -> Fuaran.MVU.Reply(fun deliver -> late <- Some(deliver Replied))))

            let comp =
                subject
                    (fun msg _ ->
                        match msg with
                        | M n -> [ Do(E n) ]
                        | _ -> [])
                    (fun msg m ->
                        match msg with
                        | M 1 -> [ 1, 0 ]
                        | _ -> m.Wants)

            let runtime, views, _ = start comp probe id
            runtime.Dispatch(M 1, user) |> ignore
            let emitter = probe.LastEmitter 1
            runtime.Terminate()
            let renders = views.Count
            probe.Clear()
            expect "a dispatch is refused" (runtime.Dispatch(M 2, user) = Error Terminated)
            let before = runtime.RefusedAtAcceptance
            late.Value(Reply 1)
            emitter (M 3)
            expect "an in-flight reply and a late event are refused" (runtime.RefusedAtAcceptance = before + 2)

            expect
                "nothing rendered, performed or started"
                (views.Count = renders && probe.Log = [] && runtime.Running.IsEmpty)

            runtime.Terminate()
            expect "idempotent" (runtime.IsTerminated && views.Count = renders))
    ]
