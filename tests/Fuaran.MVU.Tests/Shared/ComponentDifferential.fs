// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 Diametrical Ltd

/// The component differential (Phase 875): the extracted `DeciderComponent` model (proofs/oracle/, compiled from what the
/// prover writes), its step machine and its store, run beside the shipped component on the shipped `Runtime` over the
/// memory store, through the shipped performers. One generated run is commands, performances and answers in any order,
/// stores that cannot say or will not, another writer, openings, a gate that denies, and restarts with and without the
/// outstanding effects sent again. After every act the component, what is with the store, what it was answered and the
/// stream must be the model's. The roster at the end is the evidence that the comparison can tell. Host-neutral, as
/// `DeciderDifferential` is.
module Fuaran.MVU.Tests.ComponentDifferential

open System
open Fuaran.Core
open Fuaran.MVU
open Fuaran.MVU.EventSourcing
open Fuaran.StreamStore
open Fuaran.MVU.Tests.Check
open Fuaran.MVU.Tests.Differential
open Fuaran.MVU.Tests.Rand
open Fuaran.MVU.Tests.EventSourcingLaws
open Fuaran.MVU.Tests.EventSourcingLaws.Ledger
open Fuaran.MVU.Tests.DeciderDifferential

/// The code under test. The roster's variants replace one act each.
type private Subject = {
    Update: Stamp -> LedgerMsg -> LedgerModel -> LedgerModel * Step<LedgerMsg, StreamEffect<Event>> list
    Effect: StreamStore -> StreamEffect<Event> -> Handled<LedgerMsg>
}

[<Literal>]
let private Retries = 2

let private options: AggregateOptions = {
    Writer = "w"
    Actor = actor
    Retries = Retries
}

let private shipped: Subject = {
    Update = AggregateComponent.update kind options
    Effect = StreamPerformers.effect kind
}

/// An effect that is with the store, and the message that answers it once it is performed.
type private Item = {
    Effect: StreamEffect<Event>
    Deliver: Deliver<LedgerMsg>
    Answer: (string * LedgerMsg) option
}

/// The gate of both sides: it denies a step that appends under one key.
[<Literal>]
let private Denied = "denied"

module private Parts =

    type Setup = DeciderComponent.setup<Stamp * Command, Event, State, Short, Actor, string, string, string>

    type World = DeciderComponent.world<Stamp * Command, Event, State, Short, string, string, Actor, string>

    let setup keyed : Setup = {
        DeciderComponent.setup.link = Model.link
        DeciderComponent.setup.genesis = Model.genesis
        DeciderComponent.setup.d = Model.decider
        DeciderComponent.setup.actor = actor
        DeciderComponent.setup.encode = codec.Encode
        DeciderComponent.setup.retries = bigint Retries
        DeciderComponent.setup.keyed = keyed
        DeciderComponent.setup.fuel = 1I
        DeciderComponent.setup.chain_fuel = 1I
        DeciderComponent.setup.resources = fun _ -> []
        DeciderComponent.setup.gate =
            fun proposal ->
                let denied =
                    proposal.effects
                    |> List.exists (fun asked ->
                        match asked with
                        | DeciderComponent.AppendAt(key, _, _) -> key = Denied
                        | DeciderComponent.ReadAfter _ -> false)

                if denied then StepMachine.Deny else StepMachine.Allow
    }

    let started () : World = {
        DeciderComponent.world.shared = {
            Decider.world.shared = {
                Decider.store.rows = []
                Decider.store.receipts = []
            }
            Decider.world.writers = [ Decider.initial_of Model.genesis Model.decider ]
        }
        DeciderComponent.world.machine =
            StepMachine.initial {
                DeciderComponent.``component``.runs = 0I
                DeciderComponent.``component``.held = Decider.Nothing
                DeciderComponent.``component``.in_flight = Decider.Nothing
                DeciderComponent.``component``.last = Decider.Nothing
                DeciderComponent.``component``.faulted = false
            }
        DeciderComponent.world.items = []
        DeciderComponent.world.opening = Decider.Nothing
    }

    let private option (value: Decider.opt<'a>) : 'a option =
        match value with
        | Decider.Nothing -> None
        | Decider.Just value -> Some value

    let private anchor (place: Decider.anchor<string>) : Anchor = {
        Seq = int place.at
        PrevHash = place.tip
    }

    let effect (asked: DeciderComponent.effect_<Event, string, string, Actor>) : StreamEffect<Event> =
        match asked with
        | DeciderComponent.AppendAt(key, after, records) ->
            StreamEffect.Append {
                Stream = Stream
                Key = key
                After = anchor after
                Records = List.map Model.record records
            }
        | DeciderComponent.ReadAfter after -> StreamEffect.Read(Stream, anchor after)

    /// A reason is the store's words, and the model has none.
    let private outcome (what: DeciderComponent.outcome<Event, Short, string, string, Actor>) =
        match what with
        | DeciderComponent.OStored records -> CommandOutcome.Stored(List.map Model.record records)
        | DeciderComponent.OAlreadyStored first ->
            CommandOutcome.AlreadyStored {
                Seq = int first.first
                Hash = first.second
            }
        | DeciderComponent.ONothing -> CommandOutcome.NothingToStore
        | DeciderComponent.ORejected why -> CommandOutcome.Rejected why
        | DeciderComponent.OBusy -> CommandOutcome.Busy
        | DeciderComponent.ONotOpen -> CommandOutcome.NotOpen
        | DeciderComponent.OMoved -> CommandOutcome.Moved
        | DeciderComponent.ONotStored -> CommandOutcome.NotStored ""
        | DeciderComponent.OUnknown -> CommandOutcome.Unknown ""

    let model
        (m: DeciderComponent.``component``<Stamp * Command, Event, State, Short, string, string, Actor, string>)
        : LedgerModel =
        {
            Stream = Stream
            Run = int m.runs
            Current = option m.held |> Option.map Model.held
            InFlight =
                option m.in_flight
                |> Option.map (fun flight -> {
                    Command = {
                        Key = flight.key
                        Stamp = fst flight.command
                        Body = snd flight.command
                    }
                    Stage =
                        match flight.at with
                        | DeciderComponent.Appending records -> Stage.Appending(List.map Model.record records)
                        | DeciderComponent.Reading -> Stage.Reading
                        | DeciderComponent.Waiting -> Stage.Waiting
                    Offered = flight.offered
                    Left = int flight.left
                })
            Last =
                option m.last
                |> Option.map (fun last -> {
                    Key = last.first
                    Outcome = outcome last.second
                })
            Fault = if m.faulted then Some "" else None
        }

    /// An answer as the message it is, its reason left out.
    let answer
        (item: DeciderComponent.item<Stamp * Command, Event, string, string, Actor>)
        (answer: DeciderComponent.reply<Event, string, string, Actor>)
        : LedgerMsg option =
        match item.asked, answer with
        | DeciderComponent.AppendAt(key, _, _), DeciderComponent.Told told ->
            Some(
                AggregateMsg.AppendAnswered(
                    key,
                    match told with
                    | DeciderComponent.WasAppended -> AppendAnswer.Appended
                    | DeciderComponent.WasStored -> AppendAnswer.AlreadyStored
                    | DeciderComponent.WasStale -> AppendAnswer.Stale
                    | DeciderComponent.WasUnknown -> AppendAnswer.Unknown ""
                    | DeciderComponent.WasRefused -> AppendAnswer.Refused ""
                )
            )
        | DeciderComponent.ReadAfter _, DeciderComponent.ReadBack read ->
            Some(
                AggregateMsg.TailRead(
                    match read with
                    | Decider.Just records -> Ok(List.map Model.record records)
                    | Decider.Nothing -> Error ""
                )
            )
        | _ -> None

    let answered (item: DeciderComponent.item<Stamp * Command, Event, string, string, Actor>) : LedgerMsg option =
        option item.answer |> Option.bind (answer item)

/// The shipped side with every reason left out: the model says that there is one.
let private bare (model: LedgerModel) : LedgerModel = {
    model with
        Fault = model.Fault |> Option.map (fun _ -> "")
        Last =
            model.Last
            |> Option.map (fun last -> {
                last with
                    Outcome =
                        match last.Outcome with
                        | CommandOutcome.NotStored _ -> CommandOutcome.NotStored ""
                        | CommandOutcome.Unknown _ -> CommandOutcome.Unknown ""
                        | outcome -> outcome
            })
}

let private bareAnswer (message: LedgerMsg) : LedgerMsg =
    match message with
    | AggregateMsg.AppendAnswered(key, AppendAnswer.Unknown _) ->
        AggregateMsg.AppendAnswered(key, AppendAnswer.Unknown "")
    | AggregateMsg.AppendAnswered(key, AppendAnswer.Refused _) ->
        AggregateMsg.AppendAnswered(key, AppendAnswer.Refused "")
    | AggregateMsg.TailRead(Error _) -> AggregateMsg.TailRead(Error "")
    | message -> message

/// A store that takes an act as `how` says.
let private taking (how: DeciderComponent.manner) (store: StreamStore) : StreamStore =
    let appending (append: (Result<'a, AppendRefusal> -> unit) -> unit) : Reply<Result<'a, AppendRefusal>> =
        fun answer ->
            match how with
            | DeciderComponent.Clearly -> append answer
            | DeciderComponent.Fails -> answer (Error(AppendRefusal.Unavailable "no"))
            | DeciderComponent.Unsure landed ->
                if landed then
                    append ignore

                answer (Error(AppendRefusal.Indeterminate "who knows"))

    let streams = StreamStore.streams store

    let under =
        StreamStore.create {
            streams with
                Append = fun stream head rows -> appending (streams.Append stream head rows)
                Read =
                    fun stream from upTo ->
                        match how with
                        | DeciderComponent.Clearly -> streams.Read stream from upTo
                        | _ -> Reply.now (Error "no")
        }

    match StreamStore.keyed store with
    | None -> under
    | Some keyed ->
        StreamStore.withKeyed
            {
                Append = fun stream key head rows -> appending (keyed.Append stream key head rows)
            }
            under

/// One generated run of `subject` beside the model: what its commands came to, and where the command in flight was seen.
let private agree (subject: Subject) (expect: string -> bool -> unit) (seed: int) : Set<string> =
    let mutable met = Set.empty
    let rand = Rand seed
    let memory = MemoryStore.create ()
    let keyed = rand.Chance(1, 2)
    let store = if keyed then memory else plain memory
    let setup = Parts.setup keyed
    let mutable world = Parts.started ()
    let mutable other = Aggregate.initial kind
    let mutable items: Item list = []

    let mutable openings: (Deliver<LedgerMsg> * (string * LedgerMsg) option) option =
        None

    let mutable stamped = stamp 1
    let mutable clock = 0L
    let mutable counted = 0

    let interpreter: Interpreter<LedgerMsg, StreamEffect<Event>, OpenStream> =
        Interpreter.create
            StreamKinds.all
            (fun effect -> {
                subject.Effect store effect with
                    Perform =
                        fun _ ->
                            Reply(fun deliver ->
                                items <-
                                    items
                                    @ [
                                        {
                                            Effect = effect
                                            Deliver = deliver
                                            Answer = None
                                        }
                                    ])
            })
            (fun _ resource -> {
                StreamPerformers.openStream kind store resource with
                    Start =
                        fun deliver ->
                            deliver "es/opening" AggregateMsg.Opening
                            openings <- Some(deliver, None)

                            { new IDisposable with
                                member _.Dispose() = openings <- None
                            }
            })

    let host = {
        Host.create
            (fun (proposal: Proposal<StreamEffect<Event>, OpenStream>) ->
                let denied =
                    proposal.Effects
                    |> List.exists (fun (_, effect) ->
                        match effect with
                        | StreamEffect.Append request -> request.Key = Denied
                        | StreamEffect.Read _ -> false)

                if denied then Deny "that key" else Allow)
            (fun () ->
                clock <- clock + 1L
                clock)
            (uint64 seed)
            ignore with
            Queue = Queue.growing 8
    }

    /// The component from a model it is given, its boot's steps first: what a restore does with its log's fold.
    let started (from: LedgerModel) (boot: Step<LedgerMsg, StreamEffect<Event>> list) : LedgerRuntime =
        let runtime =
            Runtime(
                {
                    Init = fun _ -> from, boot
                    Update =
                        fun stamp msg model ->
                            stamped <- stamp
                            subject.Update stamp msg model
                    Resources = AggregateComponent.resources
                    View = id
                },
                interpreter,
                host,
                Stream
            )

        runtime.Start()
        runtime

    let happen act =
        world <- DeciderComponent.happen setup world act

    let mutable runtime = started (AggregateComponent.init Stream) []
    happen DeciderComponent.Opens

    let body () =
        match rand.Next 8 with
        | 0 -> Ponder
        | 1
        | 2 -> Take(1 + rand.Next 12)
        | 3 -> Split(1 + rand.Next 3)
        | _ -> Pay(1 + rand.Next 6)

    let key () =
        counted <- counted + 1

        match rand.Next 12 with
        | 0 -> Denied
        | 1
        | 2
        | 3 -> "k" + string (rand.Next(1 + counted))
        | _ -> "k" + string counted

    let manner () =
        match rand.Next 8 with
        | 0 -> DeciderComponent.Fails
        | 1 -> DeciderComponent.Unsure true
        | 2 -> DeciderComponent.Unsure false
        | _ -> DeciderComponent.Clearly

    let elsewhere () =
        if rand.Chance(1, 2) then
            other <- unwrap (now (Stored.catchUp kind store Stream other))
            happen (DeciderComponent.Elsewhere(Decider.Read 0I))

        let command = {
            ask "other" counted (body ()) with
                Key = key ()
        }

        match now (Stored.handle kind store Stream (Human "other") command other) with
        | Ok(StoredOutcome.Appended(current, _)) -> other <- current
        | _ -> ()

        happen (
            DeciderComponent.Elsewhere(
                Decider.Ask(0I, keyed, Human "other", command.Key, (command.Stamp, command.Body))
            )
        )

    // The model's answers and the shipped side's are compared item by item: what was asked, and the answer once there is one.
    let withTheStore () =
        items
        |> List.map (fun item -> item.Effect, item.Answer |> Option.map (snd >> bareAnswer))

    let withTheModel () =
        world.items
        |> List.map (fun item -> Parts.effect item.asked, Parts.answered item)

    /// An item to perform or to answer: mostly one that waits for it, and sometimes one that does not, or none.
    let itemWhere (waits: Item -> bool) =
        match items |> List.indexed |> List.filter (snd >> waits) with
        | [] -> rand.Next(1 + List.length items)
        | waiting ->
            if rand.Chance(4, 5) then
                fst (List.item (rand.Next(List.length waiting)) waiting)
            else
                rand.Next(1 + List.length items)

    for i in 1..80 do
        let pick = rand.Next 24

        let name =
            if pick < 5 then "say"
            elif pick < 10 then "perform"
            elif pick < 15 then "answer"
            elif pick < 17 then "open"
            elif pick < 22 then "elsewhere"
            elif pick = 22 then "reopen"
            else "restart"

        match name with
        | "say" ->
            let body = body ()

            if rand.Chance(1, 2) then
                runtime.Dispatch(AggregateMsg.Ask body, User "ada") |> ignore
                happen (DeciderComponent.Says((Command.create options.Writer 0 stamped body).Key, (stamped, body)))
            else
                let key = key ()
                runtime.Dispatch(AggregateMsg.AskAs(key, body), User "ada") |> ignore
                happen (DeciderComponent.Says(key, (stamped, body)))
        | "perform" ->
            let at = itemWhere (fun item -> item.Answer.IsNone)
            let how = manner ()

            match List.tryItem at items with
            | Some({ Answer = None } as item) ->
                let mutable answer = None

                match (subject.Effect (taking how store) item.Effect).Perform { Sequence = 0L; Position = 0 } with
                | Reply perform -> perform (fun kind message -> answer <- Some(kind, message))
                | Signal _ -> ()

                items <-
                    items
                    |> List.mapi (fun i item -> if i = at then { item with Answer = answer } else item)
            | _ -> ()

            happen (DeciderComponent.Performs(bigint at, how))
        | "answer" ->
            let at = itemWhere (fun item -> item.Answer.IsSome)

            match List.tryItem at items with
            | Some {
                       Answer = Some(kind, message)
                       Deliver = deliver
                   } ->
                items <- items |> List.indexed |> List.filter (fun (i, _) -> i <> at) |> List.map snd
                deliver kind message
            | _ -> ()

            happen (DeciderComponent.Answers(bigint at))
        | "open" ->
            match openings with
            | Some(deliver, None) ->
                let mutable answer = None
                let fails = rand.Chance(1, 5)

                let from = if fails then taking DeciderComponent.Fails store else store

                // The shipped performer's own opening: it says it begins, and then what it read.
                (StreamPerformers.openStream kind from {
                    Stream = Stream
                    Run = runtime.Model.Run
                })
                    .Start(fun kind message ->
                        if kind = "es/opened" then
                            answer <- Some(kind, message))
                |> ignore

                let read = (rowsOf memory Stream).Length

                // Another writer may be there between the reading and its answer.
                if rand.Chance(1, 3) then
                    elsewhere ()

                openings <- Some(deliver, answer)
                answer |> Option.iter (fun (kind, message) -> deliver kind message)

                happen (DeciderComponent.IsOpened(if fails then Decider.Nothing else Decider.Just(bigint read)))
            | _ -> ()
        | "elsewhere" -> elsewhere ()
        | "reopen" ->
            runtime.Dispatch(AggregateMsg.Reopen, User "ada") |> ignore
            happen DeciderComponent.Reopens
            happen DeciderComponent.Opens
        | _ ->
            let again = rand.Chance(1, 2)
            let outstanding = items
            items <- []
            openings <- None

            let boot =
                if again then
                    outstanding |> List.map (fun item -> Do item.Effect)
                else
                    [ Then AggregateMsg.Interrupted ]

            runtime <- started runtime.Model boot
            happen (DeciderComponent.Restarts again)

        let check (what: string) (holds: bool) =
            expect (sprintf "seed %d, act %d (%s): %s" seed i name what) holds

        let model = bare runtime.Model
        check "the component" (model = Parts.model world.machine.model)
        check "what is with the store" (withTheStore () = withTheModel ())

        check
            "the stream"
            (rowsOf memory Stream |> List.map (fun row -> row.Seq - 1, row.Prev, row.Hash) = (world.shared.shared.rows
                                                                                              |> List.map (fun r ->
                                                                                                  int r.seq,
                                                                                                  r.prev,
                                                                                                  r.hash)))

        let meet what = met <- Set.add what met

        match model.Last with
        | Some { Outcome = outcome } ->
            meet (
                match outcome with
                | CommandOutcome.Stored _ -> "stored"
                | CommandOutcome.AlreadyStored _ -> "already stored"
                | CommandOutcome.NothingToStore -> "nothing to store"
                | CommandOutcome.Rejected _ -> "rejected"
                | CommandOutcome.Busy -> "busy"
                | CommandOutcome.NotOpen -> "not open"
                | CommandOutcome.Moved -> "moved"
                | CommandOutcome.NotStored _ -> "not stored"
                | CommandOutcome.Unknown _ -> "unknown"
            )
        | None -> ()

        match model.InFlight with
        | Some {
                   Stage = Stage.Appending _
                   Left = left
               } -> meet (sprintf "appending, %d left" left)
        | Some { Stage = Stage.Reading } -> meet "reading"
        | Some { Stage = Stage.Waiting } -> meet "waiting"
        | None -> ()

        for _, answer in withTheStore () do
            match answer with
            | Some(AggregateMsg.AppendAnswered(_, answer)) ->
                meet (
                    match answer with
                    | AppendAnswer.Appended -> "told appended"
                    | AppendAnswer.AlreadyStored -> "told already stored"
                    | AppendAnswer.Stale -> "told stale"
                    | AppendAnswer.Unknown _ -> "told unknown"
                    | AppendAnswer.Refused _ -> "told refused"
                )
            | Some(AggregateMsg.TailRead read) -> meet (if Result.isOk read then "told a tail" else "told no tail")
            | _ -> ()

    met

// ---- The roster ---------------------------------------------------------------------------------------

let private simulates = "es-component-simulates-decider"
let private everyRun = "es-component-run-keeps-the-fold"

/// The shipped update with its step changed afterwards, given the model before it.
let private after change : Subject = {
    shipped with
        Update =
            fun stamp msg model ->
                let next, steps = shipped.Update stamp msg model
                change msg model next, steps
}

let private variant (row: string) (what: string) (broken: Subject) (caught: string) : string * Case =
    row,
    goesRed
        (sprintf "Proofs.Oracle component go-red, %s: %s" row what)
        60
        (fun subject expect seed -> agree subject expect seed |> ignore)
        shipped
        broken
        caught

let roster: (string * Case) list = [
    variant
        simulates
        "a model that moves when it asks, and not when it is answered"
        (after (fun _ _ next ->
            match next.InFlight, next.Current with
            | Some { Stage = Stage.Appending records }, Some current -> {
                next with
                    Current = Some(Aggregate.advance kind current records |> Result.defaultValue current)
              }
            | _ -> next))
        "the component"
    variant
        simulates
        "an append of some of the events decided"
        {
            shipped with
                Update =
                    fun stamp msg model ->
                        let next, steps = shipped.Update stamp msg model

                        next,
                        steps
                        |> List.map (fun step ->
                            match step with
                            | Do(StreamEffect.Append request) ->
                                Do(
                                    StreamEffect.Append {
                                        request with
                                            Records = List.truncate 1 request.Records
                                    }
                                )
                            | step -> step)
        }
        "what is with the store"
    variant
        simulates
        "an aggregate that an answered append leaves where it was"
        (after (fun msg before next ->
            match msg with
            | AggregateMsg.AppendAnswered(_, AppendAnswer.Appended) -> { next with Current = before.Current }
            | _ -> next))
        "the component"
    variant
        everyRun
        "a performer that appends at whatever head the store has"
        {
            shipped with
                Effect =
                    fun store effect ->
                        match effect with
                        | StreamEffect.Read _ -> shipped.Effect store effect
                        | StreamEffect.Append request ->
                            let handled = shipped.Effect store effect

                            {
                                handled with
                                    Perform =
                                        fun placement ->
                                            let current =
                                                now (Stored.rehydrate kind store Stream)
                                                |> Result.defaultValue (Aggregate.initial kind)

                                            let records =
                                                (current, request.Records)
                                                ||> List.mapFold (fun at record ->
                                                    let linked =
                                                        (Aggregate.handle
                                                            {
                                                                kind with
                                                                    Decider = {
                                                                        kind.Decider with
                                                                            Decide =
                                                                                fun _ _ _ -> Ok [ record.Op.Event ]
                                                                    }
                                                            }
                                                            record.Actor
                                                            {
                                                                Key = request.Key
                                                                Stamp = stamp 1
                                                                Body = Ponder
                                                            }
                                                            { at with Keys = KeyIndex.empty }
                                                            { at with Keys = KeyIndex.empty })

                                                    match linked with
                                                    | Ok(Handled.Appended(next, [ linked ])) -> linked, next
                                                    | _ -> record, at)
                                                |> fst

                                            (shipped.Effect
                                                (StreamStore.create (StreamStore.streams store))
                                                (StreamEffect.Append {
                                                    request with
                                                        After = current.Tip
                                                        Records = records
                                                }))
                                                .Perform
                                                placement
                            }
        }
        "what is with the store"
    variant
        everyRun
        "a component that keeps the state it had when it starts again"
        (after (fun msg before next ->
            match msg with
            | AggregateMsg.Opening -> { next with Current = before.Current }
            | _ -> next))
        "the component"
    variant
        everyRun
        "a component that offers its events without end"
        (after (fun _ _ next -> {
            next with
                InFlight = next.InFlight |> Option.map (fun flight -> { flight with Left = Retries })
        }))
        "the component"
]

let cases: Case list =
    [
        case
            "Proofs.Oracle component: the extracted model and the aggregate's component answer alike over generated runs with other writers, failing stores, openings and restarts"
            (fun expect ->
                let met = [ 1..120 ] |> List.map (agree shipped expect) |> Set.unionMany

                // A comparison of answers that never come up would compare nothing.
                let expected =
                    Set.ofList [
                        "stored"
                        "already stored"
                        "nothing to store"
                        "rejected"
                        "busy"
                        "not open"
                        "moved"
                        "not stored"
                        "unknown"
                        "appending, 2 left"
                        "appending, 1 left"
                        "appending, 0 left"
                        "reading"
                        "waiting"
                        "told appended"
                        "told already stored"
                        "told stale"
                        "told unknown"
                        "told refused"
                        "told a tail"
                        "told no tail"
                    ]

                expect
                    (sprintf
                        "the runs meet everything there is: not %A, and besides %A"
                        (expected - met)
                        (met - expected))
                    (met = expected))
    ]
    @ List.map snd roster
