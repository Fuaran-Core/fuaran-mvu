// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 Diametrical Ltd

/// The event-sourcing differential (Phase 874): the extracted `Decider` model (proofs/oracle/, compiled from what the
/// prover writes) run beside the shipped `Fuaran.MVU.EventSourcing` over generated command sequences: three writers
/// of one stream, each with its own aggregate, asking commands, asking them again, catching up and retrying while
/// others append between their acts, over a store that takes keys and one that does not; and a read model stopped and
/// resumed as the feed grows. After every operation the answer, the stream, every writer's aggregate and the view must
/// be the model's. The extraction is handed Core's own chain hash, so records are compared whole. The roster at the
/// end is the evidence that the comparison can tell: broken variants of each proved property, each of which it
/// must refuse. Host-neutral: the Expecto suite runs it on .NET under the proof leg's `Proofs.Oracle` filter, and the
/// Node runner runs it under Fable.
module Fuaran.MVU.Tests.DeciderDifferential

open Fuaran.Core
open Fuaran.MVU
open Fuaran.MVU.EventSourcing
open Fuaran.StreamStore
open Fuaran.MVU.Tests.Check
open Fuaran.MVU.Tests.Differential
open Fuaran.MVU.Tests.Rand
open Fuaran.MVU.Tests.EventSourcingLaws
open Fuaran.MVU.Tests.EventSourcingLaws.Ledger

type private Kind = Aggregate<Command, Event, State, Short>
type private Ask = Fuaran.MVU.EventSourcing.Command<Command>
type private Held = Current<State>
type private Told = Reply<Result<StoredOutcome<Event, State>, StoredRefusal<Short>>>
type private View = (string * Event) list

/// The code under test. The roster's variants replace one act each.
type private Subject = {
    Handle: Kind -> StreamStore -> string -> Actor -> Ask -> Held -> Told
    Within: int -> Kind -> StreamStore -> string -> Actor -> Ask -> Held -> Told
    CatchUp: Kind -> StreamStore -> string -> Held -> Reply<Result<Held, LoadFault>>
    Rehydrate: Kind -> StreamStore -> string -> Reply<Result<Held, LoadFault>>
    Page: Feed -> int -> ReadModelCheckpoint<View> -> Reply<Result<ReadModelCheckpoint<View>, ReadModelFault>>
}

/// What both sides answer, in one form.
type private Answer =
    | Appended of Held * OpRecord<Fact<Event>> list
    | Duplicate of EntryRef
    | AlreadyStored of Head
    | Rejected of Short
    | Stale of string * string
    | Other of string

[<Literal>]
let private Stream = "ledger"

let private kind: Kind = {
    Decider = decider
    Codec = codec
    HashFn = OpStream.defaultHash
}

let private binding = Facts.binding kind.HashFn codec

let private seen: ReadModel<Event, View> = {
    Name = "seen"
    Reads = fun stream -> stream = Stream
    Initial = []
    Apply = fun view entry fact -> (entry.Stream, fact.Event) :: view
}

let private shipped: Subject = {
    Handle = Stored.handle
    Within = Stored.handleWithin
    CatchUp = Stored.catchUp
    Rehydrate = Stored.rehydrate
    Page = ReadModel.catchUp seen binding
}

/// The model's side, at the package's own types.
module private Model =

    type Record = Decider.record<Event, string, string, Actor>
    type Store = Decider.store<Event, string, string, Actor>
    type Current = Decider.current<State, string, string>
    type World = Decider.world<Event, State, string, string, Actor>

    let genesis = (Aggregate.initial kind).Tip.PrevHash

    let fact (f: Decider.fact<Event, string>) : Fact<Event> = {
        Event = f.event
        Key = f.key
        Place = int f.place
    }

    /// Core's own chain hash: the record linked at its anchor.
    let link (seq: bigint) (prev: string) (actor: Actor) (op: Decider.fact<Event, string>) : string =
        let stream = Aggregate.stream kind

        (ChainShape.linkAt
            (ChainShape.records stream.Config stream.Witness.Encode)
            stream.HashFn
            { Seq = int seq; PrevHash = prev }
            {
                Seq = int seq
                Actor = actor
                Op = fact op
                PrevHash = ""
                Hash = ""
            })
            .Hash

    let ofDecider (d: Decider<Command, Event, State, Short>) : Decider.decider<Stamp * Command, Event, State, Short> = {
        Decider.decider.initial = d.Initial
        Decider.decider.decide =
            fun (stamp, command) state ->
                match d.Decide stamp command state with
                | Ok events -> Decider.Events events
                | Error why -> Decider.Rejects why
        Decider.decider.evolve = d.Evolve
    }

    let decider = ofDecider decider

    let handle (keyed: bool) (actor: Actor) (command: Ask) (held: Current) (store: Store) =
        Decider.handle_stored keyed link genesis decider actor command.Key (command.Stamp, command.Body) held store

    let record (r: Record) : OpRecord<Fact<Event>> = {
        Seq = int r.seq
        Actor = r.actor
        Op = fact r.op
        PrevHash = r.prev
        Hash = r.hash
    }

    let held (c: Current) : Held = {
        State = c.state
        Tip = {
            Seq = int c.head.at
            PrevHash = c.head.tip
        }
        Keys =
            (KeyIndex.empty, List.rev c.keys)
            ||> List.fold (fun keys entry ->
                KeyIndex.add
                    entry.first
                    {
                        Seq = int entry.second.first
                        Hash = entry.second.second
                    }
                    keys)
    }

    let private existing (r: Decider.pair<bigint, string>) : EntryRef = { Seq = int r.first; Hash = r.second }

    let answer (a: Decider.stored<Event, State, Short, string, string, Actor>) : Answer =
        match a with
        | Decider.SAppended(now, records) -> Appended(held now, List.map record records)
        | Decider.SDuplicate r -> Duplicate(existing r)
        | Decider.SAlreadyStored receipt ->
            AlreadyStored {
                Seq = int receipt.at
                Hash = receipt.tip
            }
        | Decider.SRejected why -> Rejected why
        | Decider.SStale(expected, actual) -> Stale(expected, actual)
        | Decider.SDetached -> Other "detached"

    let pureAnswer (a: Decider.handled<Event, State, Short, string, string, Actor>) : Answer =
        match a with
        | Decider.Appended(now, records) -> Appended(held now, List.map record records)
        | Decider.Duplicate r -> Duplicate(existing r)
        | Decider.Rejected why -> Rejected why
        | Decider.Stale(expected, actual) -> Stale(expected, actual)

    let readModel: Decider.read_model<string, Event option, View> = {
        Decider.read_model.reads = fun stream -> stream = Stream
        Decider.read_model.first_view = []
        Decider.read_model.apply =
            fun view entry ->
                match entry.body with
                | Some event -> (entry.stream, event) :: view
                | None -> failwith "the model was handed a row of a stream it does not read"
    }

    let entry (e: FeedEntry) : Decider.entry<string, Event option> = {
        Decider.entry.position = bigint (int e.Position)
        Decider.entry.stream = e.Stream
        Decider.entry.body =
            if e.Stream = Stream then
                match binding.Decode e.Row with
                | Ok record -> Some record.Op.Event
                | Error reason -> failwith reason
            else
                None
    }

let private answerOf (told: Result<StoredOutcome<Event, State>, StoredRefusal<Short>>) : Answer =
    match told with
    | Ok(StoredOutcome.Appended(current, records)) -> Appended(current, records)
    | Ok(StoredOutcome.Duplicate existing) -> Duplicate existing
    | Ok(StoredOutcome.AlreadyStored receipt) -> AlreadyStored receipt
    | Error(StoredRefusal.Refused(Refused.Rejected why)) -> Rejected why
    | Error(StoredRefusal.Refused(Refused.Stale(expected, actual))) -> Stale(expected, actual)
    | Error refusal -> Other(sprintf "%A" refusal)

let private pureAnswerOf (told: Result<Handled<Event, State>, Refused<Short>>) : Answer =
    match told with
    | Ok(Handled.Appended(current, records)) -> Appended(current, records)
    | Ok(Handled.Duplicate existing) -> Duplicate existing
    | Error(Refused.Rejected why) -> Rejected why
    | Error(Refused.Stale(expected, actual)) -> Stale(expected, actual)

let private unwrap (read: Result<'a, 'e>) : 'a =
    match read with
    | Ok value -> value
    | Error fault -> failwithf "%A" fault

/// A store before each of whose appends and reads `others` may act, told which act it is. Answers the acts so far too.
let private overtaken (others: int -> unit) (store: StreamStore) : StreamStore * (unit -> int) =
    let mutable acts = 0
    let streams = StreamStore.streams store

    let next () =
        others acts
        acts <- acts + 1

    let under =
        StreamStore.create {
            streams with
                Append =
                    fun stream expected rows ->
                        next ()
                        streams.Append stream expected rows
                Read =
                    fun stream from upTo ->
                        next ()
                        streams.Read stream from upTo
        }

    let wrapped =
        match StreamStore.keyed store with
        | None -> under
        | Some keyed ->
            StreamStore.withKeyed
                {
                    Append =
                        fun stream key expected rows ->
                            next ()
                            keyed.Append stream key expected rows
                }
                under

    wrapped, (fun () -> acts)

let private writers = 3

/// One generated run of `subject` beside the model: the kinds of answer it was given, each after the operation's name.
let private agree (subject: Subject) (expect: string -> bool -> unit) (seed: int) : Set<string> =
    let mutable met = Set.empty

    let meet (name: string) (answer: Answer) =
        let kind =
            match answer with
            | Appended(_, []) -> "nothing to store"
            | Appended _ -> "appended"
            | Duplicate _ -> "duplicate"
            | AlreadyStored _ -> "already stored"
            | Rejected _ -> "rejected"
            | Stale _ -> "stale"
            | Other _ -> "other"

        met <- Set.add (name + ": " + kind) met

    let rand = Rand seed
    let memory = MemoryStore.create ()
    let bare = plain memory
    let feed = (StreamStore.feed memory).Value
    let held = Array.create writers (Aggregate.initial kind)

    let mutable world: Model.World = {
        Decider.world.shared = {
            Decider.store.rows = []
            Decider.store.receipts = []
        }
        Decider.world.writers = List.init writers (fun _ -> Decider.initial_of Model.genesis Model.decider)
    }

    let mutable view = ReadModel.start seen

    let mutable modelView: Decider.checkpoint<View> = {
        Decider.checkpoint.upto = 0I
        Decider.checkpoint.view = []
    }

    let mutable sequence = 0
    let mutable asked: Ask list = []
    let mutable noise = Head.empty
    let actorOf writer = Human("w" + string writer)

    let fresh (writer: string) : Ask =
        sequence <- sequence + 1

        let body =
            match rand.Next 8 with
            | 0 -> Ponder
            | 1
            | 2 -> Take(1 + rand.Next 12)
            | 3
            | 4 -> Split(1 + rand.Next 3)
            | _ -> Pay(1 + rand.Next 6)

        ask writer sequence body

    let command writer =
        if not asked.IsEmpty && rand.Chance(1, 3) then
            List.item (rand.Next(List.length asked)) asked
        else
            let command = fresh ("w" + string writer)
            asked <- command :: asked
            command

    let entries () =
        unwrap (now (feed.Read 0L System.Int32.MaxValue))

    for i in 1..40 do
        let writer = rand.Next writers
        let keyed = rand.Chance(1, 2)
        let store = if keyed then memory else bare
        let choice = rand.Next 12

        let name =
            match choice with
            | 0
            | 1
            | 2
            | 3 -> "ask"
            | 4
            | 5 -> "read"
            | 6
            | 7 -> "retry"
            | 8 -> "values"
            | 9 -> "noise"
            | _ -> "page"

        let check (what: string) (holds: bool) =
            expect (sprintf "seed %d, operation %d (%s): %s" seed i name what) holds

        match name with
        | "ask" ->
            let command = command writer

            let answer =
                answerOf (now (subject.Handle kind store Stream (actorOf writer) command held[writer]))

            match answer with
            | Appended(current, _) -> held[writer] <- current
            | _ -> ()

            let modelled =
                Model.handle keyed (actorOf writer) command (List.item writer world.writers) world.shared

            meet name answer
            check "the answer" (answer = Model.answer modelled.first)

            world <-
                Decider.perform
                    Model.link
                    Model.genesis
                    Model.decider
                    world
                    (Decider.Ask(bigint writer, keyed, actorOf writer, command.Key, (command.Stamp, command.Body)))
        | "read" ->
            match now (subject.CatchUp kind store Stream held[writer]) with
            | Ok current -> held[writer] <- current
            | Error _ -> check "the catch-up is answered" false

            world <- Decider.perform Model.link Model.genesis Model.decider world (Decider.Read(bigint writer))
        | "retry" ->
            let command = command writer
            let retries = rand.Next 3

            let plan = [
                for _ in 0 .. 2 * retries -> if rand.Chance(1, 2) then Some(fresh "other") else None
            ]

            let other = Human "other"

            let others act =
                match List.tryItem act plan with
                | Some(Some command) ->
                    let current = unwrap (now (Stored.rehydrate kind bare Stream))
                    now (Stored.handle kind bare Stream other command current) |> ignore
                | _ -> ()

            let overtaken, acts = overtaken others store

            let answer =
                answerOf (now (subject.Within retries kind overtaken Stream (actorOf writer) command held[writer]))

            // The model lets the others act before every decision; here they wait for the store to be asked, and a
            // decision that stores nothing never asks it.
            if acts () % 2 = 0 then
                others (acts ())

            match answer with
            | Appended(current, _) -> held[writer] <- current
            | _ -> ()

            let othersModel (act: bigint) (store: Model.Store) : Model.Store =
                match List.tryItem (int act) plan with
                | Some(Some command) ->
                    (Model.handle false other command (Decider.rehydrate Model.genesis Model.decider store.rows) store)
                        .second
                | _ -> store

            let modelled =
                Decider.handle_within
                    keyed
                    Model.link
                    Model.genesis
                    Model.decider
                    othersModel
                    0I
                    (bigint retries)
                    (actorOf writer)
                    command.Key
                    (command.Stamp, command.Body)
                    (List.item writer world.writers)
                    world.shared

            meet name answer
            check "the answer" (answer = Model.answer modelled.first)

            world <- {
                Decider.world.shared = modelled.second
                Decider.world.writers =
                    match modelled.first with
                    | Decider.SAppended(current, _) -> Decider.set (bigint writer) current world.writers
                    | _ -> world.writers
            }
        | "values" ->
            // The transaction over values alone, decided on one writer's aggregate against another's.
            let command = command writer
            let against = rand.Next writers

            let modelled =
                Decider.handle
                    Model.link
                    Model.decider
                    actor
                    command.Key
                    (command.Stamp, command.Body)
                    (List.item writer world.writers)
                    (List.item against world.writers)

            let answer =
                pureAnswerOf (Aggregate.handle kind actor command held[writer] held[against])

            meet name answer
            check "the answer" (answer = Model.pureAnswer modelled)
        | "noise" ->
            let row = {
                Seq = noise.Seq + 1
                Prev = noise.Hash
                Hash = "h" + string i
                Body = "not a fact"
            }

            now ((StreamStore.streams memory).Append "noise" noise [ row ]) |> ignore
            noise <- Head.ofRow row
        | _ ->
            let count = rand.Next 5
            view <- unwrap (now (subject.Page feed count view))

            modelView <-
                Decider.catch_up_view Model.readModel (List.map Model.entry (entries ())) (bigint count) modelView

        check
            "the stream"
            (rowsOf memory Stream |> List.map (fun row -> row.Seq - 1, row.Prev, row.Hash) = (world.shared.rows
                                                                                              |> List.map (fun r ->
                                                                                                  int r.seq,
                                                                                                  r.prev,
                                                                                                  r.hash)))

        check "the aggregates held" (List.ofArray held = List.map Model.held world.writers)
        check "the view" (view.Position = int64 (int modelView.upto) && view.View = modelView.view)

    let finally' (what: string) (holds: bool) =
        expect (sprintf "seed %d, at the end (): %s" seed what) holds

    finally'
        "the stream's records, whole"
        (unwrap (now (Bound.read binding memory Stream 1 System.Int32.MaxValue)) = List.map
            Model.record
            world.shared.rows)

    // The stream under this decider, and under another with the same Evolve.
    for name, rules in [ "its own rules", decider; "other rules", strict ] do
        finally'
            ("the aggregate rehydrated under " + name)
            (now (subject.Rehydrate { kind with Decider = rules } memory Stream) = Ok(
                Model.held (Decider.rehydrate Model.genesis (Model.ofDecider rules) world.shared.rows)
            ))

    // The whole feed in pages of every size, and the model's as the feed grew by as many.
    let all = List.map Model.entry (entries ())
    let size = 1 + seed % 4

    let paged =
        (ReadModel.start seen, List.chunkBySize size all)
        ||> List.fold (fun at _ -> unwrap (now (subject.Page feed size at)))

    let modelled =
        Decider.catch_ups
            Model.readModel
            []
            {
                Decider.checkpoint.upto = 0I
                Decider.checkpoint.view = []
            }
            [
                for grown in List.chunkBySize size all ->
                    {
                        Decider.page.grown = grown
                        Decider.page.count = bigint size
                    }
            ]

    finally' "the view of the whole feed" (paged.View = modelled.second.view)
    met

// ---- The roster ---------------------------------------------------------------------------------------

/// A handle whose store keeps what `keep` leaves of each batch.
let private storing (keep: Row list -> Row list) : Subject =
    let through (store: StreamStore) =
        let streams = StreamStore.streams store

        StreamStore.create {
            streams with
                Append = fun stream expected rows -> streams.Append stream expected (keep rows)
        }

    {
        shipped with
            Handle = fun kind store -> Stored.handle kind (through store)
    }

let private mapAppended (f: Held -> Held) (told: Told) : Told =
    told
    |> Reply.map (
        Result.map (fun outcome ->
            match outcome with
            | StoredOutcome.Appended(current, records) -> StoredOutcome.Appended(f current, records)
            | other -> other)
    )

/// A run of the variant is red at the disagreement named, and the shipped code is green at the same seed.
let private variant (row: string) (what: string) (broken: Subject) (caught: string) : string * Case =
    row,
    goesRed
        (sprintf "Proofs.Oracle decider go-red, %s: %s" row what)
        40
        (fun subject expect seed -> agree subject expect seed |> ignore)
        shipped
        broken
        caught

let roster: (string * Case) list = [
    variant
        "es-state-is-the-fold"
        "an append that answers the aggregate as it was before it"
        {
            shipped with
                Handle =
                    fun kind store stream actor command read ->
                        Stored.handle kind store stream actor command read
                        |> mapAppended (fun _ -> read)
        }
        "the answer"
    variant
        "es-state-is-the-fold"
        "a catch-up that forgets the keys of the tail"
        {
            shipped with
                CatchUp =
                    fun kind store stream read ->
                        Stored.catchUp kind store stream read
                        |> Reply.map (Result.map (fun current -> { current with Keys = read.Keys }))
        }
        "the aggregates held"
    variant "es-handle-whole-or-nothing" "a store that keeps part of a batch" (storing (List.truncate 1)) "the stream"
    variant
        "es-handle-whole-or-nothing"
        "an append at whatever head the store has"
        {
            shipped with
                Handle =
                    fun kind store stream actor command read ->
                        // The state read, at the head there is.
                        Stored.catchUp kind store stream read
                        |> Reply.bind (fun current ->
                            Stored.handle kind store stream actor command {
                                unwrap current with
                                    State = read.State
                            })
        }
        "the answer"
    variant
        "es-replay-never-decides"
        "a rehydrate that asks the rules whether each event may still happen"
        {
            shipped with
                Rehydrate =
                    fun kind ->
                        let asking state event =
                            let allowed =
                                match event with
                                | Paid(amount, _, _) -> kind.Decider.Decide (stamp 1) (Pay amount) state |> Result.isOk
                                | _ -> true

                            if allowed then kind.Decider.Evolve state event else state

                        Stored.rehydrate {
                            kind with
                                Decider = { kind.Decider with Evolve = asking }
                        }
        }
        "the aggregate rehydrated under other rules"
    variant
        "es-retry-decides-on-what-it-appends-to"
        "a retry that appends what it decided the first time"
        {
            shipped with
                Within =
                    fun retries kind store stream actor command read ->
                        let mutable first = None

                        let remembering stamp command state =
                            match first with
                            | Some decided -> decided
                            | None ->
                                let decided = kind.Decider.Decide stamp command state
                                first <- Some decided
                                decided

                        Stored.handleWithin
                            retries
                            {
                                kind with
                                    Decider = {
                                        kind.Decider with
                                            Decide = remembering
                                    }
                            }
                            store
                            stream
                            actor
                            command
                            read
        }
        "the answer"
    variant
        "es-idempotent-command"
        "a retry that stores the command's events a second time"
        {
            shipped with
                Handle =
                    fun kind store stream actor command read ->
                        let whole = unwrap (now (Stored.catchUp kind store stream read))
                        let keyless = StreamStore.create (StreamStore.streams store)

                        let again () =
                            Stored.handle kind keyless stream actor command { whole with Keys = KeyIndex.empty }

                        match
                            KeyIndex.tryFind command.Key whole.Keys,
                            kind.Decider.Decide command.Stamp command.Body whole.State
                        with
                        | Some _, Ok _ -> again ()
                        | _ -> Stored.handle kind store stream actor command read
        }
        "the stream"
    variant
        "es-read-model-catch-up"
        "a catch-up that passes over the record after its checkpoint"
        {
            shipped with
                Page =
                    fun feed count from ->
                        ReadModel.catchUp seen binding feed count {
                            from with
                                Position = from.Position + 1L
                        }
        }
        "the view"
    variant
        "es-read-model-catch-up"
        "a catch-up that takes the record at its checkpoint again"
        {
            shipped with
                Page =
                    fun feed count from ->
                        ReadModel.catchUp seen binding feed count {
                            from with
                                Position = max 0L (from.Position - 1L)
                        }
        }
        "the view"
]

let cases: Case list =
    [
        case
            "Proofs.Oracle decider: the extracted model and the event-sourcing package answer alike over generated command sequences with interleaved writers"
            (fun expect ->
                let met = [ 1..80 ] |> List.map (agree shipped expect) |> Set.unionMany

                // A comparison of answers that never come up would compare nothing.
                let answers = [
                    for name in [ "ask"; "retry" ] do
                        for kind in
                            [
                                "nothing to store"
                                "appended"
                                "duplicate"
                                "already stored"
                                "rejected"
                                "stale"
                            ] -> name + ": " + kind
                    for kind in [ "nothing to store"; "appended"; "duplicate"; "rejected"; "stale" ] ->
                        "values: " + kind
                ]

                expect
                    (sprintf "the sequences meet every answer there is, and no other: %A" met)
                    (met = Set.ofList answers))
    ]
    @ List.map snd roster
