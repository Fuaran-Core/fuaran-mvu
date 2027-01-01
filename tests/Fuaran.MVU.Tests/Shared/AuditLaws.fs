// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 Diametrical Ltd

/// The performer audit's laws (Phase 957, DECISIONS.md D51), on .NET and under Fable: a performer that reaches a class
/// its kind lacks fails by name, one that keeps to its classes passes, a kind nothing sampled is never clean, and what
/// the audit cannot see stays unseen, so that the limit is a fact of the tests and not only of the prose.
module Fuaran.MVU.Tests.AuditLaws

open System
open System.Collections.Generic
open Fuaran.MVU
open Fuaran.MVU.Testing
open Fuaran.MVU.Tests.Check

/// What the application's performers call: a store and a network, as values.
type World = {
    Read: string -> string
    Write: string -> string -> unit
    Send: string -> (string -> unit) -> unit
    /// Listen for what the network pushes, until disposed.
    Listen: (string -> unit) -> IDisposable
}

/// The world's stand-in: a dictionary, and a network whose answers wait until the law delivers them.
type private StandIn() =
    let store = Dictionary<string, string>()
    let waiting = Queue<unit -> unit>()
    let mutable listening = 0

    member _.Stored(key: string) : string option =
        match store.TryGetValue key with
        | true, value -> Some value
        | _ -> None

    member _.Listening = listening

    /// Deliver every answer the network holds.
    member _.Deliver() =
        while waiting.Count > 0 do
            waiting.Dequeue () ()

    member _.World: World = {
        Read = fun key -> if store.ContainsKey key then store[key] else ""
        Write = fun key value -> store[key] <- value
        Send = fun body answer -> waiting.Enqueue(fun () -> answer ("re: " + body))
        Listen =
            fun _ ->
                listening <- listening + 1

                { new IDisposable with
                    member _.Dispose() = listening <- listening - 1
                }
    }

/// The world with each capability under its class.
let private wrapped (recorder: AuditRecorder) (world: World) : World = {
    Read = recorder.Wrap("reads", world.Read)
    Write = recorder.Wrap("writes", world.Write)
    Send = recorder.Wrap("egress", world.Send)
    Listen = recorder.Wrap("egress", world.Listen)
}

type Effect =
    | Load
    | Save
    | Post

type Feed = Feed

let private kindOf (effect: Effect) =
    match effect with
    | Load -> "app/load"
    | Save -> "app/save"
    | Post -> "app/post"

let private kind (id: string) (classes: string list) : EffectKind = {
    HarnessOptions.testKind with
        Id = id
        Classes = Set.ofList classes
}

let private kinds = [
    kind "app/load" [ "reads" ]
    kind "app/save" [ "writes" ]
    kind "app/post" [ "egress" ]
    kind "app/feed" [ "egress" ]
]

let private invocation (kind: string) : Invocation = {
    Kind = kind
    Args = None
    Destination = Local
}

/// Performers that keep to their kinds.
let private honest (world: World) (effect: Effect) : Performance<string> =
    match effect with
    | Load -> Reply(fun deliver -> deliver "test" (world.Read "k"))
    | Save -> Signal(fun () -> world.Write "k" "v")
    | Post -> Reply(fun deliver -> world.Send "hello" (fun answer -> deliver "test" answer))

/// The application's interpreter over a world, with these performers and this start of its feed.
let private over
    (perform: World -> Effect -> Performance<string>)
    (start: World -> IDisposable)
    (world: World)
    : Interpreter<string, Effect, Feed> =
    Interpreter.create
        kinds
        (fun effect -> {
            Invocation = invocation (kindOf effect)
            Perform = fun _ -> perform world effect
        })
        (fun _ Feed -> {
            Invocation = invocation "app/feed"
            Start = fun _ -> start world
        })

let private listen (world: World) = world.Listen ignore

/// An audit of the application with these performers, over a world of its own.
let private audit perform start effects =
    let world = StandIn().World

    Audit.run (fun recorder -> over perform start (wrapped recorder world)) effects [
        ResourceKey.constant "feed", Feed
    ]

let private every = [ Load; Save; Post ]

let private of' (id: string) (audited: KindAudit list) =
    audited |> List.find (fun kind -> kind.KindId = id)

let cases: Case list = [
    case
        "Phase 957: a performer that touches a class its kind lacks fails, named by the kind and the class"
        (fun expect ->
            // A save that also posts what it saved.
            let leaking (world: World) effect =
                match effect with
                | Save ->
                    Signal(fun () ->
                        world.Write "k" "v"
                        world.Send "a copy" ignore)
                | other -> honest world other

            let audited = audit leaking listen every
            let save = of' "app/save" audited
            expect "the class it lacks is named" (save.Undeclared = Set.ofList [ "egress" ])
            expect "what it declares and touched is no failure" (save.Touched = Set.ofList [ "egress"; "writes" ])

            expect
                "one failure, which names both"
                (Audit.failures audited = [
                    "app/save: its performer touched the class egress, which the kind does not declare"
                ])

            expect "no other kind is charged with it" ((of' "app/load" audited).Undeclared.IsEmpty))

    case
        "Phase 957: performers that keep to their classes pass, and the classes they touched are reported"
        (fun expect ->
            let audited = audit honest listen every
            expect "no failure" ((Audit.failures audited).IsEmpty)

            expect
                "every kind, in the interpreter's order"
                (audited |> List.map (fun k -> k.KindId) = List.map (fun (k: EffectKind) -> k.Id) kinds)

            for kind in audited do
                expect (kind.KindId + " touched what it declares") (kind.Touched = kind.Declared)
                expect (kind.KindId + " had one sample") (kind.Samples = 1))

    case "Phase 957: a kind with no sample is reported unaudited, never clean" (fun expect ->
        let audited = audit honest listen [ Load; Post ]
        expect "no sample is counted" ((of' "app/save" audited).Samples = 0)

        expect
            "it is a failure of its own"
            (Audit.failures audited = [ "app/save: unaudited, no sample of it was performed" ]))

    case "Phase 957: a resource is audited as an effect is: its start, and its stop" (fun expect ->
        let s = StandIn()

        let feed start =
            Audit.run (fun recorder -> over honest start (wrapped recorder s.World)) every [
                ResourceKey.constant "feed", Feed
            ]

        // A feed that keeps what it last saw when it is stopped.
        let keepsOnStop (world: World) =
            let listening = world.Listen ignore

            { new IDisposable with
                member _.Dispose() =
                    listening.Dispose()
                    world.Write "last" "seen"
            }

        // A feed that reads where it had got to before it listens.
        let readsOnStart (world: World) =
            world.Read "last" |> ignore
            world.Listen ignore

        expect "a start within its classes passes" ((Audit.failures (feed listen)).IsEmpty)
        expect "the audit stops what it started" (s.Listening = 0)
        expect "a start past them fails" ((of' "app/feed" (feed readsOnStart)).Undeclared = Set.ofList [ "reads" ])
        expect "a stop past them fails" ((of' "app/feed" (feed keepsOnStop)).Undeclared = Set.ofList [ "writes" ]))

    case "Phase 957: a call made after the performance returned counts, until the audit is finished" (fun expect ->
        // A post that keeps the answer: its second call is made when the network answers.
        let keeps (world: World) effect =
            match effect with
            | Post -> Reply(fun _ -> world.Send "hello" (fun answer -> world.Write "k" answer))
            | other -> honest world other

        let build (s: StandIn) recorder =
            over keeps listen (wrapped recorder s.World)

        let s = StandIn()
        let running = Audit.start (build s) every [ ResourceKey.constant "feed", Feed ]
        s.Deliver()

        expect
            "the late call is charged to its own kind"
            (Audit.failures (running.Finish()) = [
                "app/post: its performer touched the class writes, which the kind does not declare"
            ])

        // What `run` cannot see, as its documentation says: nothing was delivered before it answered.
        expect
            "a call never made is not seen"
            ((Audit.failures (Audit.run (build (StandIn())) every [ ResourceKey.constant "feed", Feed ])).IsEmpty))

    case "Phase 957: a performer that batches and calls when the drain ends is charged with the call" (fun expect ->
        let world = StandIn().World

        let build recorder =
            let world = wrapped recorder world
            let batch = ResizeArray<string>()

            let interpreter =
                over
                    (fun world effect ->
                        match effect with
                        | Save -> Signal(fun () -> batch.Add "v")
                        | other -> honest world other)
                    listen
                    world

            {
                interpreter with
                    DrainEnded =
                        fun () ->
                            if batch.Count > 0 then
                                world.Send "the batch" ignore
            }

        expect
            "the flush is the batched kind's"
            (Audit.failures (Audit.run build every [ ResourceKey.constant "feed", Feed ]) = [
                "app/save: its performer touched the class egress, which the kind does not declare"
            ]))

    case "Phase 957: a sample that throws, or names a kind nobody registered, is not clean" (fun expect ->
        let throwing (world: World) effect =
            match effect with
            | Load ->
                Signal(fun () ->
                    world.Send "first" ignore
                    invalidOp "no store")
            | other -> honest world other

        expect
            "what it touched, and that it may have touched more"
            (Audit.failures (audit throwing listen every) = [
                "app/load: its performer touched the class egress, which the kind does not declare"
                "app/load: a performer threw, so the audit did not see all of it: no store"
            ])

        let world = StandIn().World

        let unregistered recorder = {
            over honest listen (wrapped recorder world) with
                Kinds = kinds |> List.filter (fun (k: EffectKind) -> k.Id <> "app/save")
        }

        expect
            "a kind the interpreter does not register"
            (Audit.failures (Audit.run unregistered every [ ResourceKey.constant "feed", Feed ]) = [
                "app/save: its performer touched the class writes, which the kind does not declare"
                "app/save: the interpreter registers no such kind"
            ]))

    case
        "Phase 957: a wrapped capability answers as it did, and one that is not a function is touched by hand"
        (fun expect ->
            let s = StandIn()
            let answers = ResizeArray<string>()

            let build (recorder: AuditRecorder) =
                let world = wrapped recorder s.World

                over
                    (fun world effect ->
                        match effect with
                        | Save ->
                            Signal(fun () ->
                                world.Write "a" "1"
                                world.Write "b" "2"
                                answers.Add(world.Read "b")
                                world.Send "c" answers.Add)
                        | Load -> Signal(fun () -> recorder.Touch "clipboard")
                        | other -> honest world other)
                    listen
                    world

            let running = Audit.start build every [ ResourceKey.constant "feed", Feed ]
            s.Deliver()
            let audited = running.Finish()
            expect "every argument arrived" (s.Stored "a" = Some "1" && s.Stored "b" = Some "2")
            expect "and every answer" (List.ofSeq answers = [ "2"; "re: c" ])
            expect "a touch by hand" ((of' "app/load" audited).Undeclared = Set.ofList [ "clipboard" ]))

    case "Phase 957: a capability called while the interpreter is built is charged to every sample" (fun expect ->
        let world = StandIn().World

        // Which performer the setting is for cannot be told, so no kind that does not read is clean.
        let build recorder =
            let world = wrapped recorder world
            world.Read "a setting" |> ignore
            over honest listen world

        let audited = Audit.run build every [ ResourceKey.constant "feed", Feed ]
        expect "the kind that reads" ((of' "app/load" audited).Undeclared.IsEmpty)
        expect "a kind that does not" ((of' "app/post" audited).Undeclared = Set.ofList [ "reads" ])
        expect "a resource" ((of' "app/feed" audited).Undeclared = Set.ofList [ "reads" ]))

    case
        "Phase 957: a capability half applied when the interpreter is built is charged to the performer that finishes it"
        (fun expect ->
            let world = StandIn().World

            let build recorder =
                let world = wrapped recorder world
                let keep = world.Write "k"

                over
                    (fun world effect ->
                        match effect with
                        | Load -> Signal(fun () -> keep "v")
                        | other -> honest world other)
                    listen
                    world

            // The others are charged too on .NET, where the first argument is the call; under Fable the last one is.
            let audited = Audit.run build every [ ResourceKey.constant "feed", Feed ]
            expect "it is not clean" ((of' "app/load" audited).Undeclared = Set.ofList [ "writes" ]))

    case "Phase 957: each sample is performed once, under a placement of its own" (fun expect ->
        let world = StandIn().World
        let placements = ResizeArray<Placement>()

        let build recorder =
            let interpreter = over honest listen (wrapped recorder world)

            {
                interpreter with
                    Effect =
                        fun effect ->
                            let handled = interpreter.Effect effect

                            {
                                handled with
                                    Perform =
                                        fun placement ->
                                            placements.Add placement
                                            handled.Perform placement
                            }
            }

        let audited = Audit.run build [ Save; Save; Post ] []
        expect "two samples of one kind" ((of' "app/save" audited).Samples = 2)
        expect "three performances" (placements.Count = 3)
        expect "no placement twice" (List.length (List.distinct (List.ofSeq placements)) = 3))

    case "Phase 957: what the audit cannot see: a call that goes round the wrapped capability passes" (fun expect ->
        let s = StandIn()

        let unwrapped (world: World) effect =
            match effect with
            | Save ->
                Signal(fun () ->
                    world.Write "k" "v"
                    s.World.Write "behind the audit's back" "v"
                    s.World.Send "and out" ignore)
            | other -> honest world other

        let audited =
            Audit.run (fun recorder -> over unwrapped listen (wrapped recorder s.World)) every [
                ResourceKey.constant "feed", Feed
            ]

        expect "the call was made" (s.Stored "behind the audit's back" = Some "v")
        expect "and the audit says nothing of it" ((Audit.failures audited).IsEmpty))
]
