// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 Diametrical Ltd

/// The event-sourcing package's laws (Phase 874, DECISIONS.md D53; Phase 875, D55), over its public surface and the
/// stream-store library's memory store: the decider and its key, the fact's text, the aggregate as a fold and a
/// transaction, the same over a store that takes keys and one that does not, the read model, the event versions and the
/// scenario helper; then the aggregate as a component, its restore, and the reaction.
/// Host-neutral: the Expecto suite and the Node runner both run them. `Ledger` is their subject, and the
/// differential's (`DeciderDifferential.fs`).
module Fuaran.MVU.Tests.EventSourcingLaws

open System
open Fuaran.Core
open Fuaran.MVU
open Fuaran.MVU.EventSourcing
open Fuaran.MVU.Session
open Fuaran.StreamStore
open Fuaran.MVU.Tests.Check
open Fuaran.MVU.Tests.Rand

/// A small aggregate: money paid in and taken out. Its state is sensitive to the order of its events, and one of its
/// event cases is an old one.
module Ledger =

    type Event =
        /// The first form of a payment, before it carried a time and an id. Stored streams hold it, so it stays.
        | PaidV1 of amount: int
        | Taken of amount: int
        | Paid of amount: int * at: int64 * id: string

    type Command =
        | Pay of int
        | Take of int
        /// Several events from one command.
        | Split of int
        /// A command that decides no events.
        | Ponder

    type Short = Short of held: int

    type State = { Total: int; Count: int; Trail: int }

    let initial = { Total = 0; Count = 0; Trail = 7 }

    let private add (amount: int) (code: int) (state: State) = {
        Total = state.Total + amount
        Count = state.Count + 1
        Trail = (state.Trail * 31 + code) % 1000003
    }

    /// Current cases only: an old one reaches it as the case that replaced it.
    let evolve (state: State) (event: Event) : State =
        match event with
        | Paid(amount, at, _) -> add amount (amount * 2 + int (at % 1000L)) state
        | Taken amount -> add -amount (amount * 2 + 1) state
        | PaidV1 _ -> failwith "an old case reached Evolve"

    let current (event: Event) : Event =
        match event with
        | PaidV1 amount -> Paid(amount, 0L, "")
        | event -> event

    let decide (stamp: Stamp) (command: Command) (state: State) : Result<Event list, Short> =
        let paid amount i =
            Paid(amount, stamp.At, Stamp.freshId i stamp)

        match command with
        | Pay amount -> Ok [ paid amount 0 ]
        | Take amount when amount > state.Total -> Error(Short state.Total)
        | Take amount -> Ok [ Taken amount ]
        | Split count -> Ok(List.init count (fun i -> paid (i + state.Total % 5) i))
        | Ponder -> Ok []

    let decider: Decider<Command, Event, State, Short> =
        Decider.upcasting current {
            Initial = initial
            Decide = decide
            Evolve = evolve
        }

    /// The same facts under other rules: nothing above one is paid, nothing is ever taken, and a split pays twice.
    let strict: Decider<Command, Event, State, Short> = {
        decider with
            Decide =
                fun stamp command state ->
                    match command with
                    | Pay amount when amount <= 1 -> decide stamp command state
                    | Split count -> decide stamp (Split(count * 2)) state
                    | Ponder -> decide stamp (Pay 1) state
                    | _ -> Error(Short -1)
    }

    /// Rules that refuse everything, and the count of how often they were asked.
    let counted () : int ref * Decider<Command, Event, State, Short> =
        let asked = ref 0

        asked,
        {
            decider with
                Decide =
                    fun _ _ _ ->
                        asked.Value <- asked.Value + 1
                        Error(Short -1)
        }

    let codec: EventCodec<Event> = {
        Encode =
            fun event ->
                match event with
                | PaidV1 amount -> sprintf "{\"is\":\"paid1\",\"amount\":%d}" amount
                | Taken amount -> sprintf "{\"is\":\"taken\",\"amount\":%d}" amount
                | Paid(amount, at, id) ->
                    sprintf
                        "{\"is\":\"paid\",\"amount\":%d,\"at\":\"%s\",\"id\":%s}"
                        amount
                        (string at)
                        (Jsonl.quote id)
        Decode =
            fun text ->
                let line = Jsonl.parseLine 1 text
                let field read = Result.bind read line

                match field (Jsonl.stringField "is"), field (Jsonl.intField "amount") with
                | Ok "paid1", Ok amount -> Ok(PaidV1 amount)
                | Ok "taken", Ok amount -> Ok(Taken amount)
                | Ok "paid", Ok amount ->
                    match field (Jsonl.stringField "at"), field (Jsonl.stringField "id") with
                    | Ok at, Ok id -> Ok(Paid(amount, int64 at, id))
                    | _ -> Error "a payment with no time or no id"
                | Ok other, Ok _ -> Error("no event is called " + other)
                | Error fault, _
                | _, Error fault -> Error(JsonlFault.toString fault)
    }

    let aggregate = Aggregate.create decider codec

    /// A stamp as the runtime would fix it for its `sequence`th message.
    let stamp (sequence: int) : Stamp = {
        At = 1000L + int64 sequence
        Sequence = int64 sequence
        Seed = Seed.ofSequence 42UL (int64 sequence)
    }

    /// The command a writer sends at that message.
    let ask (writer: string) (sequence: int) (command: Command) =
        Command.create writer 0 (stamp sequence) command

open Ledger

let actor = Human "ada"

/// A reply of a store that answers before its act returns, as the memory store does.
let now (reply: Reply<'a>) : 'a =
    match Reply.tryNow reply with
    | Some answer -> answer
    | None -> failwith "the store did not answer at once"

/// A store's own acts with no capability beyond them but the feed: what a store that takes no keys looks like.
let plain (store: StreamStore) : StreamStore =
    let bare = StreamStore.create (StreamStore.streams store)

    match StreamStore.feed store with
    | Some feed -> StreamStore.withFeed feed bare
    | None -> bare

/// Both kinds of store, each fresh.
let private stores () = [
    "a keyed store", MemoryStore.create ()
    "a store with no keys", plain (MemoryStore.create ())
]

let rowsOf (store: StreamStore) (stream: string) : Row list =
    match now ((StreamStore.streams store).Read stream 1 System.Int32.MaxValue) with
    | Ok rows -> rows
    | Error reason -> failwith reason

let recordsOf (store: StreamStore) (stream: string) : OpRecord<Fact<Event>> list =
    match now (Bound.read (Facts.binding aggregate.HashFn codec) store stream 1 System.Int32.MaxValue) with
    | Ok records -> records
    | Error fault -> failwithf "%A" fault

let private load (store: StreamStore) (stream: string) =
    match now (Stored.rehydrate aggregate store stream) with
    | Ok current -> current
    | Error fault -> failwithf "%A" fault

/// Handle a command as the stream stands.
let private tell (store: StreamStore) (stream: string) command =
    now (Stored.handle aggregate store stream actor command (load store stream))

/// A stream of a few commands, and the aggregate after them.
let private seeded (store: StreamStore) (stream: string) =
    for sequence, command in [ 1, Pay 10; 2, Split 3; 3, Take 4 ] do
        tell store stream (ask "w" sequence command) |> ignore

    load store stream

let private isAppended answer =
    match answer with
    | Ok(StoredOutcome.Appended _) -> true
    | _ -> false

/// A whole generated stream's records, from commands that are mostly taken.
let private generated (seed: int) : OpRecord<Fact<Event>> list =
    let rand = Rand seed
    let store = MemoryStore.create ()

    for sequence in 1 .. 5 + rand.Next 15 do
        let command =
            match rand.Next 4 with
            | 0 -> Take(rand.Next 9)
            | 1 -> Split(rand.Next 4)
            | _ -> Pay(rand.Next 9)

        tell store "s" (ask "w" sequence command) |> ignore

    recordsOf store "s"

let private deciding = [
    case
        "Phase 874: a decision reads the stamp, and its events are a function of the command and the stamp"
        (fun expect ->
            let decided = decider.Decide (stamp 3) (Pay 5) initial

            expect
                "the event carries the stamp's time and id"
                (decided = Ok [ Paid(5, 1003L, Stamp.freshId 0 (stamp 3)) ])

            expect "another stamp, another event" (decider.Decide (stamp 4) (Pay 5) initial <> decided))
    case
        "Phase 874: a command's key is its writer, its stamp and its place, and never an id the decision mints"
        (fun expect ->
            let key writer position sequence =
                (Command.create writer position (stamp sequence) Ponder).Key

            expect "the same command under a restored stamp has the same key" (key "a" 0 1 = key "a" 0 1)

            let keys = [
                for writer in [ "a"; "b"; "a/b" ] do
                    for position in 0..2 do
                        for sequence in 1..3 -> key writer position sequence
            ]

            expect
                "every writer, position and stamp gives its own"
                (List.length (List.distinct keys) = List.length keys)

            let minted = [
                for sequence in 1..3 do
                    for counter in 0..5 -> Stamp.freshId counter (stamp sequence)
            ]

            expect
                "no key ends in an id of the same stamp"
                (keys
                 |> List.forall (fun key -> minted |> List.forall (fun id -> not (key.EndsWith id)))))
    case "Phase 874: a fact's text holds its event's text as the codec wrote it, and reads back" (fun expect ->
        for event in [ PaidV1 3; Taken 4; Paid(5, 9007199254740993L, "a\"b\\c\u00e9\n") ] do
            let fact = {
                Event = event
                Key = "w \"1\"/\u00fc"
                Place = 2
            }

            let text = Facts.encode codec fact
            expect (sprintf "%A: the event's own text is inside" event) (text.Contains(codec.Encode event))
            expect (sprintf "%A: reads back" event) (Facts.decode codec text = Ok fact)

        for text in
            [
                ""
                "{}"
                "{\"key\":\"k\",\"place\":0}"
                "{\"key\":\"k\",\"place\":0,\"event\":{\"is\":\"x\",\"amount\":1}}"
            ] do
            expect (sprintf "%A is refused" text) (Result.isError (Facts.decode codec text)))
]

let private folding = [
    case "Phase 874: a rehydrate never calls Decide" (fun expect ->
        for name, store in stores () do
            let held = seeded store "s"
            let asked, rules = counted ()
            let counted = Aggregate.create rules codec
            expect (name + ": the same aggregate") (now (Stored.rehydrate counted store "s") = Ok held)

            expect
                (name + ": by a catch-up too")
                (now (Stored.catchUp counted store "s" (Aggregate.initial counted)) = Ok held)

            expect (name + ": and the rules were never asked") (asked.Value = 0))
    case "Phase 874: two deciders with one Evolve rehydrate every generated stream to the same state" (fun expect ->
        let strict = Aggregate.create strict codec
        let mutable differs = 0

        for seed in 1..40 do
            let records = generated seed
            let held = Aggregate.rehydrate aggregate records
            expect (sprintf "seed %d: the same aggregate" seed) (Aggregate.rehydrate strict records = held)

            if
                strict.Decider.Decide (stamp 1) (Pay 5) held.State
                <> decider.Decide (stamp 1) (Pay 5) held.State
            then
                differs <- differs + 1

        expect "and the two decide differently" (differs = 40))
    case "Phase 874: the stream alone rebuilds the aggregate, in any split, with its tip and its keys" (fun expect ->
        for seed in 1..20 do
            let records = generated seed
            let whole = Aggregate.rehydrate aggregate records
            let config = (Aggregate.stream aggregate).Config

            expect
                (sprintf "seed %d: the state is Core's replay" seed)
                (OpStream.replay (Aggregate.stream aggregate).Witness initial records = Ok whole.State)

            expect
                (sprintf "seed %d: the tip is the stream's" seed)
                (whole.Tip = {
                                 Seq = List.length records
                                 PrevHash = OpStream.head config records
                             })

            expect
                (sprintf "seed %d: the keys are Core's index of the stream" seed)
                (whole.Keys = KeyIndex.ofStream (fun (fact: Fact<Event>) -> fact.Key) records)

            for at in 0 .. List.length records do
                let before, after = List.splitAt at records

                expect
                    (sprintf "seed %d: split at %d" seed at)
                    (Aggregate.advance aggregate (Aggregate.rehydrate aggregate before) after = Ok whole))
    case "Phase 874: records that do not follow the aggregate are refused" (fun expect ->
        let records = generated 3
        let held = Aggregate.rehydrate aggregate (List.take 2 records)
        expect "a gap" (Result.isError (Aggregate.advance aggregate held (List.skip 3 records)))
        expect "a repeat" (Result.isError (Aggregate.advance aggregate held (List.skip 1 records)))

        expect
            "another history of the same length"
            (Result.isError (Aggregate.advance aggregate held (List.skip 2 (generated 4))))

        expect "none at all is no change" (Aggregate.advance aggregate held [] = Ok held))
]

let private handling = [
    case
        "Phase 874: a handled command stores every event it decided, under its key and numbered, in one append"
        (fun expect ->
            for name, memory in stores () do
                let mutable appends = []
                let streams = StreamStore.streams memory

                // The appends the store is asked for, whichever way it is asked.
                let noting expected rows =
                    appends <- (expected, List.length rows) :: appends

                let store =
                    StreamStore.create {
                        streams with
                            Append =
                                fun stream expected rows ->
                                    noting expected rows
                                    streams.Append stream expected rows
                    }

                let store =
                    match StreamStore.keyed memory with
                    | None -> store
                    | Some keyed ->
                        StreamStore.withKeyed
                            {
                                Append =
                                    fun stream key expected rows ->
                                        noting expected rows
                                        keyed.Append stream key expected rows
                            }
                            store

                let held = seeded store "s"
                appends <- []
                let command = ask "w" 9 (Split 4)

                match now (Stored.handle aggregate store "s" actor command held) with
                | Ok(StoredOutcome.Appended(after, records)) ->
                    expect (name + ": one append of four rows") (appends |> List.map snd = [ 4 ])

                    expect
                        (name + ": the whole decision, in order")
                        (Ok(records |> List.map (fun r -> r.Op.Event)) = decider.Decide
                            command.Stamp
                            command.Body
                            held.State)

                    expect
                        (name + ": keyed and numbered from zero")
                        (records |> List.map (fun r -> r.Op.Key, r.Op.Place) = List.init 4 (fun i -> command.Key, i))

                    expect
                        (name + ": they are the stream's last")
                        (recordsOf store "s" |> List.skip held.Tip.Seq = records)

                    expect (name + ": the answer is what a rehydrate reads") (load store "s" = after)
                | answer -> expect (sprintf "%s: appended, and it was %A" name answer) false)
    case "Phase 874: a rejected command and a stale head store nothing" (fun expect ->
        for name, store in stores () do
            let held = seeded store "s"
            let before = rowsOf store "s"

            expect
                (name + ": rejected, with the decider's reason")
                (now (Stored.handle aggregate store "s" actor (ask "w" 8 (Take 1000)) held) = Error(
                    StoredRefusal.Refused(Refused.Rejected(Short held.State.Total))
                ))

            expect (name + ": nothing stored by it") (rowsOf store "s" = before)
            expect (name + ": another writer appends") (isAppended (tell store "s" (ask "v" 1 (Pay 1))))
            let moved = rowsOf store "s"

            match now (Stored.handle aggregate store "s" actor (ask "w" 9 (Split 3)) held) with
            | Error(StoredRefusal.Refused(Refused.Stale(expected, actual))) ->
                expect (name + ": the head expected") (expected = held.Tip.PrevHash)
                expect (name + ": the head there is") (actual = (List.last moved).Hash)
            | answer -> expect (sprintf "%s: stale, and it was %A" name answer) false

            expect (name + ": nothing stored by that either") (rowsOf store "s" = moved)
            let after = load store "s"

            expect
                (name + ": over values alone, stale as well")
                (Aggregate.handle aggregate actor (ask "w" 9 (Split 3)) held after = Error(
                    Refused.Stale(held.Tip.PrevHash, after.Tip.PrevHash)
                )))
    case "Phase 874: a command handled twice under one key stores its events once" (fun expect ->
        for name, store in stores () do
            let held = seeded store "s"
            let command = ask "w" 9 (Split 3)

            let handle read =
                now (Stored.handle aggregate store "s" actor command read)

            expect (name + ": the first is stored") (isAppended (handle held))
            let stored = rowsOf store "s"

            match handle (load store "s") with
            | Ok(StoredOutcome.Duplicate existing) ->
                expect (name + ": a duplicate, of the command's first record") (existing.Seq = held.Tip.Seq)
            | answer -> expect (sprintf "%s: a duplicate, and it was %A" name answer) false

            expect (name + ": once, for a caller who has read it") (rowsOf store "s" = stored)

            // A caller who has not: a keyed store knows the key, and another refuses the head.
            match StreamStore.keyed store, handle held with
            | Some _, Ok(StoredOutcome.AlreadyStored receipt) ->
                expect (name + ": the receipt is the head it left") (receipt = Head.ofRow (List.last stored))
            | None, Error(StoredRefusal.Refused(Refused.Stale _)) -> ()
            | _, answer -> expect (sprintf "%s: known or stale, and it was %A" name answer) false

            expect (name + ": once, for a caller who has not") (rowsOf store "s" = stored)

            match now (Stored.handleWithin 1 aggregate store "s" actor command held) with
            | Ok(StoredOutcome.Duplicate _)
            | Ok(StoredOutcome.AlreadyStored _) -> ()
            | answer -> expect (sprintf "%s: a bounded retry finds it, and it was %A" name answer) false

            expect (name + ": and once after all three") (rowsOf store "s" = stored))
    case
        "Phase 874: a retry of a command that landed is not decided again, whatever the state has become"
        (fun expect ->
            for name, store in stores () do
                seeded store "s" |> ignore
                let total = (load store "s").State.Total
                let command = ask "w" 9 (Take total)
                expect (name + ": everything is taken") (isAppended (tell store "s" command))
                let asked, rules = counted ()

                match now (Stored.handle (Aggregate.create rules codec) store "s" actor command (load store "s")) with
                | Ok(StoredOutcome.Duplicate _) -> expect (name + ": the rules were not asked") (asked.Value = 0)
                | answer -> expect (sprintf "%s: a duplicate, and it was %A" name answer) false)
    case "Phase 874: a command that decides no events stores nothing and leaves its key free" (fun expect ->
        for name, store in stores () do
            let held = seeded store "s"
            let command = ask "w" 9 Ponder

            expect
                (name + ": appended, with no records")
                (now (Stored.handle aggregate store "s" actor command held) = Ok(StoredOutcome.Appended(held, [])))

            expect (name + ": the aggregate is as it was") (load store "s" = held)

            expect
                (name + ": the key was not taken")
                (isAppended (tell store "s" { command with Body = Pay 1 })
                 && List.length (rowsOf store "s") = held.Tip.Seq + 1))
    case
        "Phase 874: a bounded retry decides again on the stream it appends to, and no more often than it may"
        (fun expect ->
            for name, memory in stores () do
                let held = seeded memory "s"
                let streams = StreamStore.streams memory
                let mutable overtakings = 0
                let mutable asked = 0
                let mutable sequence = 0

                // Another writer's payment lands before each append this writer asks for, while any are left.
                let overtake () =
                    if overtakings > 0 then
                        overtakings <- overtakings - 1
                        sequence <- sequence + 1
                        tell memory "s" (ask "v" sequence (Pay 7)) |> ignore

                let store =
                    StreamStore.create {
                        streams with
                            Append =
                                fun stream expected rows ->
                                    overtake ()
                                    streams.Append stream expected rows
                    }

                let counting = {
                    aggregate with
                        Decider = {
                            decider with
                                Decide =
                                    fun stamp command state ->
                                        asked <- asked + 1
                                        decide stamp command state
                        }
                }

                let within retries others =
                    overtakings <- others
                    asked <- 0
                    sequence <- sequence + 1
                    let before = List.length (rowsOf memory "s")

                    let answer =
                        now (
                            Stored.handleWithin
                                retries
                                counting
                                store
                                "s"
                                actor
                                (ask "w" (100 + sequence) (Split 2))
                                held
                        )

                    answer, List.length (rowsOf memory "s") - before

                match within 2 2 with
                | Ok(StoredOutcome.Appended(after, records)), added ->
                    expect (name + ": three decisions for two overtakings") (asked = 3)
                    expect (name + ": stored once, after the others") (added = 4)

                    let before =
                        recordsOf memory "s"
                        |> List.take (after.Tip.Seq - 2)
                        |> Aggregate.rehydrate aggregate

                    expect
                        (name + ": decided on the state of the stream it follows")
                        (Ok(records |> List.map (fun r -> r.Op.Event)) = decide
                            (stamp (100 + sequence - 2))
                            (Split 2)
                            before.State)
                | answer -> expect (sprintf "%s: appended, and it was %A" name answer) false

                match within 1 5 with
                | Error(StoredRefusal.Refused(Refused.Stale _)), added ->
                    expect (name + ": the bound is the bound") (asked = 2)
                    expect (name + ": nothing of its own is stored") (added = 2)
                | answer -> expect (sprintf "%s: stale, and it was %A" name answer) false)
    case "Phase 874: a store's failure is not an answer about the command, and the retry is safe" (fun expect ->
        for name, memory in stores () do
            let held = seeded memory "s"
            let streams = StreamStore.streams memory

            // The rows are written and the answer is lost.
            let lossy =
                StreamStore.create {
                    streams with
                        Append =
                            fun stream expected rows ->
                                streams.Append stream expected rows
                                |> Reply.map (fun _ -> Error(AppendRefusal.Indeterminate "the answer was lost"))
                }

            let command = ask "w" 9 (Pay 2)

            match now (Stored.handle aggregate lossy "s" actor command held) with
            | Error(StoredRefusal.Unstored(BoundRefusal.Store(AppendRefusal.Indeterminate _))) -> ()
            | answer -> expect (sprintf "%s: the store cannot say, and it was %A" name answer) false

            match now (Stored.handleWithin 1 aggregate memory "s" actor command held) with
            | Ok(StoredOutcome.Duplicate _) -> ()
            | answer -> expect (sprintf "%s: it had landed, and it was %A" name answer) false

            expect (name + ": it is there once") (List.length (rowsOf memory "s") = held.Tip.Seq + 1))
]

let private reading = [
    case "Phase 874: an altered row, and a stream that lost its first rows, are refused and never folded" (fun expect ->
        let store = MemoryStore.create ()
        let held = seeded store "s"
        let streams = StreamStore.streams store

        let altered =
            StreamStore.create {
                streams with
                    Read =
                        fun stream from upTo ->
                            streams.Read stream from upTo
                            |> Reply.map (
                                Result.map (
                                    List.map (fun row -> {
                                        row with
                                            Body = row.Body.Replace("\"amount\":4", "\"amount\":5")
                                    })
                                )
                            )
            }

        match now (Stored.rehydrate aggregate altered "s") with
        | Error(LoadFault.Read(BoundFault.Broken _)) -> ()
        | answer -> expect (sprintf "the chain does not hold, and it was %A" answer) false

        let checkpoints = (StreamStore.checkpoints store).Value

        let compactThrough (at: int) =
            let row =
                List.item (at - 1) (now (streams.Read "s" 1 System.Int32.MaxValue) |> Result.defaultValue [])

            now (checkpoints.Save "s" { Seq = at; Hash = row.Hash; Body = "" }) |> ignore
            now (checkpoints.Compact "s" at) |> ignore

        let early = Aggregate.rehydrate aggregate (List.take 1 (recordsOf store "s"))
        compactThrough 2

        match now (Stored.rehydrate aggregate store "s") with
        | Error(LoadFault.Detached detached) ->
            expect
                "it says where it should begin and where it does"
                (detached.Expected.Seq = 0 && detached.Found.Seq = 2)
        | answer -> expect (sprintf "compacted: refused, and it was %A" answer) false

        expect
            "a holder the compaction overtook is refused"
            (Result.isError (now (Stored.catchUp aggregate store "s" early)))

        expect "a holder past it is not" (now (Stored.catchUp aggregate store "s" held) = Ok held)

        // Every row gone, and the head still there: no rows to read is not an aggregate with no event.
        now (
            checkpoints.Save "s" {
                Seq = held.Tip.Seq
                Hash = held.Tip.PrevHash
                Body = ""
            }
        )
        |> ignore

        now (checkpoints.Compact "s" held.Tip.Seq) |> ignore
        expect "no rows are left" (now (streams.Read "s" 1 System.Int32.MaxValue) = Ok [])

        match now (Stored.rehydrate aggregate store "s") with
        | Error(LoadFault.Detached detached) -> expect "it names the head" (detached.Found = held.Tip)
        | answer -> expect (sprintf "compacted whole: refused, and it was %A" answer) false

        expect "a holder at the head is not" (now (Stored.catchUp aggregate store "s" held) = Ok held)

        now ((StreamStore.retire store).Value.Retire "s") |> ignore

        expect
            "a holder of a retired stream is refused"
            (Result.isError (now (Stored.catchUp aggregate store "s" held)))

        expect
            "a stream never appended to is an aggregate with no event"
            (now (Stored.rehydrate aggregate store "s") = Ok(Aggregate.initial aggregate)))
    case "Phase 874: a row that lands while a reader asks for the head is read" (fun expect ->
        let store = MemoryStore.create ()
        let held = seeded store "s"
        let streams = StreamStore.streams store
        let mutable landed = false

        let racing =
            StreamStore.create {
                streams with
                    Head =
                        fun stream ->
                            if not landed then
                                landed <- true
                                tell store "s" (ask "v" 1 (Pay 3)) |> ignore

                            streams.Head stream
            }

        let read = now (Stored.catchUp aggregate racing "s" held)
        expect "the aggregate after it" (read = Ok(load store "s") && read <> Ok held))
    case "Phase 874: the stream's rows are Core's record lines, and Core's reader takes them" (fun expect ->
        let store = MemoryStore.create ()
        seeded store "s" |> ignore
        let text = rowsOf store "s" |> List.map (fun row -> row.Body) |> String.concat "\n"
        expect "read and verified" (Jsonl.readVerified (Aggregate.stream aggregate) text = Ok(recordsOf store "s")))
]

/// What a read model sees, in order: the stream, and the event as it was stored.
let private seen: ReadModel<Event, (string * Event) list> = {
    Name = "seen"
    Reads = fun stream -> stream.StartsWith "ledger/"
    Initial = []
    Apply = fun view entry fact -> view @ [ entry.Stream, fact.Event ]
}

let private binding = Facts.binding aggregate.HashFn codec

/// Two ledgers' facts and another kind's rows, interleaved in one store.
let private shared () =
    let store = MemoryStore.create ()
    let streams = StreamStore.streams store
    let mutable head = Head.empty

    for sequence in 1..6 do
        tell store "ledger/a" (ask "w" sequence (Split(sequence % 3))) |> ignore
        tell store "ledger/b" (ask "w" sequence (Pay sequence)) |> ignore

        let row = {
            Seq = head.Seq + 1
            Prev = head.Hash
            Hash = sprintf "h%d" sequence
            Body = "not a fact"
        }

        now (streams.Append "other" head [ row ]) |> ignore
        head <- Head.ofRow row

    store

let private viewing = [
    case
        "Phase 874: a read model stopped and resumed at every record folds each of its facts once, in order"
        (fun expect ->
            let store = shared ()
            let feed = (StreamStore.feed store).Value

            let rec run count (from: ReadModelCheckpoint<_>) =
                match now (ReadModel.catchUp seen binding feed count from) with
                | Ok at when at.Position = from.Position -> at
                | Ok at -> run count at
                | Error fault -> failwithf "%A" fault

            let whole = run System.Int32.MaxValue (ReadModel.start seen)

            for stream in [ "ledger/a"; "ledger/b" ] do
                expect
                    (stream + ": its events, each once, in its own order")
                    (whole.View |> List.filter (fun (s, _) -> s = stream) |> List.map snd = (recordsOf store stream
                                                                                             |> List.map (fun r ->
                                                                                                 r.Op.Event)))

            expect "the last position of the feed" (whole.Position = 18L)

            for count in 1..19 do
                expect (sprintf "%d at a time" count) (run count (ReadModel.start seen) = whole)

            for first in 0..18 do
                let stopped = now (ReadModel.catchUp seen binding feed first (ReadModel.start seen))
                expect (sprintf "stopped after %d, then the rest" first) (stopped |> Result.map (run 100) = Ok whole))
    case "Phase 874: a run of the feed handed to a read model twice is folded once" (fun expect ->
        let store = shared ()

        let entries =
            now ((StreamStore.feed store).Value.Read 0L 100) |> Result.defaultValue []

        let start = ReadModel.start seen
        let once = ReadModel.advance seen binding start entries

        expect
            "the same view"
            (once |> Result.bind (fun at -> ReadModel.advance seen binding at entries) = once
             && once <> Ok start))
    case
        "Phase 874: a row a read model cannot read stops it by position, and the checkpoint given still stands"
        (fun expect ->
            let store = shared ()

            let entries =
                now ((StreamStore.feed store).Value.Read 0L 100) |> Result.defaultValue []

            let start = ReadModel.start seen

            let everything = { seen with Reads = fun _ -> true }

            match ReadModel.advance everything binding start entries with
            | Error(ReadModelFault.Undecodable(position, _)) ->
                expect
                    "the first row of another kind"
                    (position = (entries |> List.find (fun e -> e.Stream = "other")).Position)
            | answer -> expect (sprintf "undecodable, and it was %A" answer) false

            let altered =
                entries
                |> List.map (fun entry ->
                    if entry.Position = 5L then
                        {
                            entry with
                                Row = {
                                    entry.Row with
                                        Body = entry.Row.Body.Replace("\"amount\":", "\"amount\":1")
                                }
                        }
                    else
                        entry)

            expect "the row altered is one the model reads" (altered <> entries)

            match ReadModel.advance seen binding start altered with
            | Error(ReadModelFault.Undecodable(5L, _)) -> ()
            | answer -> expect (sprintf "altered: refused at its position, and it was %A" answer) false

            let failing = {
                Read = fun _ _ -> Reply.now (Error "down")
            }

            expect
                "a feed that cannot be read says so"
                (now (ReadModel.catchUp seen binding failing 1 start) = Error(ReadModelFault.Unread "down")))
]

/// One stored line of every event case there has ever been.
let private corpus = [
    "{\"is\":\"paid1\",\"amount\":3}"
    "{\"is\":\"taken\",\"amount\":2}"
    "{\"is\":\"paid\",\"amount\":5,\"at\":\"1001\",\"id\":\"00000000000000ff\"}"
]

/// A stream written before the old case was replaced, and carried on after.
let private oldStream () : string list =
    let store = MemoryStore.create ()

    let before = {
        aggregate with
            Decider = {
                decider with
                    Decide = fun _ _ _ -> Ok [ PaidV1 3; PaidV1 4 ]
            }
    }

    now (Stored.handle before store "s" actor (ask "w" 1 (Split 2)) (Aggregate.initial before))
    |> ignore

    tell store "s" (ask "w" 2 (Take 2)) |> ignore
    rowsOf store "s" |> List.map (fun row -> row.Body)

/// The decoder an application is told not to write: it turns an old event into a new one as it reads.
let private upcastingCodec: EventCodec<Event> = {
    codec with
        Decode = codec.Decode >> Result.map current
}

let private versions = [
    case "Phase 874: every stored event line decodes, and encodes back to its own bytes" (fun expect ->
        expect "the corpus holds" (Corpus.events codec corpus = [])

        for what, codec in
            [
                "a decoder that upcasts", upcastingCodec
                "a case removed",
                {
                    codec with
                        Decode =
                            fun text ->
                                match codec.Decode text with
                                | Ok(PaidV1 _) -> Error "no such event"
                                | other -> other
                }
                "a case respelled",
                {
                    codec with
                        Encode = fun event -> (codec.Encode event).Replace("\"amount\"", "\"sum\"")
                }
            ] do
            expect (what + " is found") (Corpus.events codec corpus <> []))
    case
        "Phase 874: a stream holding an old case verifies from its text and as decoded alike, and folds as the new one"
        (fun expect ->
            let lines = oldStream ()
            expect "it holds the old case" ((List.head lines).Contains "paid1")
            expect "the stored text and the decoded events agree" (Corpus.stream aggregate.HashFn codec lines = [])

            let records =
                Jsonl.readVerified (Aggregate.stream aggregate) (String.concat "\n" lines)
                |> Result.defaultValue []

            expect
                "folded as the case that replaced it"
                ((Aggregate.rehydrate aggregate records).State = List.fold evolve initial [
                    Paid(3, 0L, "")
                    Paid(4, 0L, "")
                    Taken 2
                ])

            match Corpus.stream aggregate.HashFn upcastingCodec lines with
            | first :: _ ->
                expect
                    "a decoder that upcasts verifies the stored text and not what it decodes"
                    (first.Contains "verifies from its stored text and not as decoded")
            | [] -> expect "a decoder that upcasts is found" false

            let altered =
                lines |> List.map (fun line -> line.Replace("\"amount\":4", "\"amount\":5"))

            match Corpus.stream aggregate.HashFn codec altered with
            | [ failure ] ->
                expect
                    "an altered line is found, and is no codec's doing"
                    (failure.Contains "does not verify from its stored text")
            | failures -> expect (sprintf "an altered line is found, and it was %A" failures) false

            expect "a stream of no lines holds" (Corpus.stream aggregate.HashFn codec [] = []))
]

let private scenarios = [
    {
        Name = "a payment is recorded"
        Given = []
        At = Stamp.forTest 5L
        When = Pay 2
        Then = Ok [ Paid(2, 5L, Stamp.freshId 0 (Stamp.forTest 5L)) ]
    }
    {
        Name = "no more is taken than is held"
        Given = [ PaidV1 3; Taken 1 ]
        At = Stamp.forTest 5L
        When = Take 3
        Then = Error(Short 2)
    }
]

let private helper = [
    case "Phase 874: a scenario is given events, a command, and the events or the refusal it must decide" (fun expect ->
        expect "both hold" (Scenario.failures decider scenarios = [])

        let broken = {
            decider with
                Decide = fun stamp command state -> decide stamp command { state with Total = 100 }
        }

        match Scenario.failures broken scenarios with
        | [ failure ] -> expect "the failure names its scenario" (failure.StartsWith "no more is taken than is held: ")
        | failures -> expect (sprintf "one fails, and they were %A" failures) false)
    case "Phase 874: a decider that reads something else is found by running it twice" (fun expect ->
        expect "the ledger is a function" (Scenario.deterministic decider scenarios = [])
        let mutable count = 0

        let counting () =
            count <- count + 1
            count

        expect
            "a decision that reads a counter"
            (Scenario.deterministic
                {
                    decider with
                        Decide = fun _ _ _ -> Ok [ Taken(counting ()) ]
                }
                scenarios
             |> List.length = 2)

        expect
            "a fold that reads a counter"
            (Scenario.deterministic
                {
                    decider with
                        Evolve = fun s _ -> { s with Count = counting () }
                }
                scenarios
             |> List.exists (fun failure -> failure.Contains "Evolve")))
]

/// A store that keeps every answer back until it is let go, one at a time in the order they were asked for: a store that
/// answers later, moved by hand.
type Slow(store: StreamStore) =
    let waiting = Collections.Generic.Queue<unit -> unit>()

    let later (reply: Reply<'a>) : Reply<'a> =
        fun answer -> reply (fun value -> waiting.Enqueue(fun () -> answer value))

    let streams = StreamStore.streams store

    let bare =
        StreamStore.create {
            streams with
                Append = fun stream head rows -> later (streams.Append stream head rows)
                Read = fun stream from upTo -> later (streams.Read stream from upTo)
                Head = fun stream -> later (streams.Head stream)
        }

    member _.Store =
        match StreamStore.keyed store with
        | Some keyed ->
            StreamStore.withKeyed
                {
                    Append = fun stream key head rows -> later (keyed.Append stream key head rows)
                }
                bare
        | None -> bare

    member _.Waiting = waiting.Count

    /// Let the oldest answer go, if there is one: a law that waits for one that never came fails on what it expects next.
    member _.Next() =
        if waiting.Count > 0 then
            waiting.Dequeue () ()

    /// Let every answer go, those that follow from them included.
    member this.Settle() =
        while this.Waiting > 0 do
            this.Next()

type LedgerMsg = AggregateMsg<Command, Event>
type LedgerModel = AggregateModel<Command, Event, State, Short>
type LedgerRuntime = Runtime<string, LedgerModel, LedgerMsg, StreamEffect<Event>, OpenStream, LedgerModel>

let private optionsOf writer retries : AggregateOptions = {
    Writer = writer
    Actor = actor
    Retries = retries
}

let private hostOf decide seed record : Host<LedgerModel, LedgerMsg, StreamEffect<Event>, OpenStream, LedgerModel> =
    let mutable clock = 1000L

    {
        Host.create
            decide
            (fun () ->
                clock <- clock + 10L
                clock)
            seed
            ignore with
            Record = record
    }

let private componentOf aggregate options =
    AggregateComponent.create aggregate options id

/// A started component over a store.
let private running aggregate writer retries (store: StreamStore) : LedgerRuntime =
    let runtime =
        Runtime(
            componentOf aggregate (optionsOf writer retries),
            StreamPerformers.interpreter aggregate store,
            hostOf Decide.allowAll 7UL ignore,
            "s"
        )

    runtime.Start()
    runtime

let private say (runtime: LedgerRuntime) command =
    runtime.Dispatch(AggregateMsg.Ask command, User "ada") |> ignore

let private sayAs (runtime: LedgerRuntime) key command =
    runtime.Dispatch(AggregateMsg.AskAs(key, command), User "ada") |> ignore

let private outcome (runtime: LedgerRuntime) =
    runtime.Model.Last |> Option.map (fun settled -> settled.Outcome)

let private wasStored (runtime: LedgerRuntime) =
    match outcome runtime with
    | Some(CommandOutcome.Stored _) -> true
    | _ -> false

/// The component holds the fold of the stream, its place in it, and every key there.
let private agrees (runtime: LedgerRuntime) (store: StreamStore) =
    runtime.Model.Current = Some(load store "s")

let private commandCodec: CommandCodec<Command> = {
    Encode =
        fun command ->
            match command with
            | Pay amount -> "pay " + string amount
            | Take amount -> "take " + string amount
            | Split count -> "split " + string count
            | Ponder -> "ponder"
    Decode =
        fun text ->
            match List.ofArray (text.Split ' ') with
            | [ "pay"; amount ] -> Ok(Pay(int amount))
            | [ "take"; amount ] -> Ok(Take(int amount))
            | [ "split"; count ] -> Ok(Split(int count))
            | [ "ponder" ] -> Ok Ponder
            | _ -> Error("no command is " + text)
}

let private sessionOptions: SessionOptions<LedgerMsg> =
    SessionOptions.create
        "ledger"
        "1"
        {
            Fields = AggregateMessage.fields commandCodec codec
            Read = AggregateMessage.ofFields commandCodec codec
        }
        (match CommitmentKey.OfBytes(Array.init 32 (fun i -> byte (i + 1))) with
         | Ok key -> key
         | Error reason -> failwith reason)

let private session (log: Store) =
    match Session.Open(sessionOptions, log) with
    | Ok session -> session
    | Error reason -> failwith reason

/// A started component that records its session.
let private recorded writer (store: StreamStore) : LedgerRuntime * Store =
    let log = Store.inMemory ()

    let runtime =
        Runtime(
            componentOf aggregate (optionsOf writer 3),
            StreamPerformers.interpreter aggregate store,
            hostOf Decide.allowAll 7UL (session log).Record,
            "s"
        )

    runtime.Start()
    runtime, log

/// A runtime restored from a session's log over a store, not started, with what the log folded to. `idempotent` names the
/// kinds sent again; the others are told to the component as interrupted.
let private restored writer idempotent (store: StreamStore) (log: Store) =
    let comp = componentOf aggregate (optionsOf writer 3)
    let interpreter = StreamPerformers.interpreter aggregate store
    let session = session log

    let records =
        match session.Records with
        | Ok records -> records
        | Error reason -> failwith reason

    let idempotent =
        match Log.declareIdempotent interpreter idempotent with
        | Ok ids -> ids
        | Error ids -> failwithf "%A" ids

    match Log.replay comp "s" interpreter sessionOptions (fun _ -> None) records with
    | Error(index, fault) -> failwithf "the log stopped at %d: %A" index fault
    | Ok folded ->
        folded,
        Log.restore
            comp
            "s"
            interpreter
            (hostOf Decide.allowAll 7UL ignore)
            {
                Idempotent = idempotent
                Interrupted = fun _ -> Some AggregateMsg.Interrupted
            }
            session
            folded

let private looping = [
    case
        "Phase 875: the component asks for one append, and its model moves when the store answers and not before"
        (fun expect ->
            for what, store in stores () do
                let slow = Slow store
                let runtime = running aggregate "w" 3 slow.Store
                expect (what + ": nothing is known before the stream is read") runtime.Model.Current.IsNone
                say runtime (Pay 9)
                expect (what + ": and no command is taken") (outcome runtime = Some CommandOutcome.NotOpen)
                slow.Settle()
                expect (what + ": an empty stream") (agrees runtime store)

                for command in [ Pay 10; Split 3; Take 4 ] do
                    let before = runtime.Model.Current
                    say runtime command
                    expect (sprintf "%s: one append for %A" what command) (slow.Waiting = 1)
                    expect (sprintf "%s: the model has not moved for %A" what command) (runtime.Model.Current = before)

                    // One command at a time: another is turned away, and is not kept to be sent later.
                    say runtime (Pay 1)
                    expect (what + ": busy") (outcome runtime = Some CommandOutcome.Busy && slow.Waiting = 1)
                    slow.Next()
                    expect (sprintf "%s: stored %A" what command) (wasStored runtime && slow.Waiting = 0)
                    expect (sprintf "%s: the model is the fold after %A" what command) (agrees runtime store)

                expect (what + ": five records") ((recordsOf store "s").Length = 5))
    case "Phase 875: a stale head is read up to and the command decided again, on what is there" (fun expect ->
        for what, store in stores () do
            let slow = Slow store
            let runtime = running aggregate "w" 3 slow.Store
            slow.Settle()
            tell store "s" (ask "other" 1 (Pay 5)) |> ignore
            say runtime (Take 3)
            // On the empty stream it read, nothing can be taken. That is not final: it reads first.
            expect (what + ": no refusal yet") (outcome runtime = None && slow.Waiting = 1)
            slow.Settle()
            // Now five are there and it could be taken, but an answer's step does not ask for what the sender's did not.
            expect (what + ": ask again") (outcome runtime = Some CommandOutcome.Moved)
            say runtime (Take 3)
            slow.Settle()
            expect (what + ": taken") (wasStored runtime && agrees runtime store)

            tell store "s" (ask "other" 2 (Pay 50)) |> ignore
            say runtime (Take 2)
            slow.Next()
            expect (what + ": stale, and reading on") (slow.Waiting = 1 && not (agrees runtime store))
            slow.Settle()
            expect (what + ": decided again and stored") (wasStored runtime && agrees runtime store)

            let last = List.last (recordsOf store "s")
            expect (what + ": after the other's record") (last.Op.Event = Taken 2 && last.Seq = 3)

            // A command that no longer holds is refused of the state that is there.
            tell store "s" (ask "other" 3 (Take 50)) |> ignore
            say runtime (Take 10)
            slow.Settle()
            expect (what + ": refused of what is left") (outcome runtime = Some(CommandOutcome.Rejected(Short 0))))
    case "Phase 875: a stream that moves every time is tried as often as the host allows, and no more" (fun expect ->
        for retries in [ 0; 2 ] do
            let store = MemoryStore.create ()
            let mutable appends = 0
            let mutable rival = 100
            let keyed = (StreamStore.keyed store).Value

            // Another writer gets in before every append of the component's.
            let contested =
                store
                |> StreamStore.withKeyed {
                    Append =
                        fun stream key head rows ->
                            appends <- appends + 1
                            rival <- rival + 1
                            tell store "s" (ask "other" rival (Pay 1)) |> ignore
                            keyed.Append stream key head rows
                }

            let runtime = running aggregate "w" retries contested
            say runtime (Pay 9)
            expect (sprintf "%d retries: moved" retries) (outcome runtime = Some CommandOutcome.Moved)
            expect (sprintf "%d retries: %d appends" retries appends) (appends = retries + 1)

            expect
                "nothing of it is stored"
                (recordsOf store "s"
                 |> List.forall (fun record -> record.Op.Key.StartsWith "other/"))

            expect "and the component has read the stream" (agrees runtime store))
    case "Phase 875: deciding again offers only the events the sender's step was admitted with" (fun expect ->
        // `Split` pays amounts that depend on the total, so decided on another total it is other events.
        let store = MemoryStore.create ()
        let slow = Slow store
        let runtime = running aggregate "w" 3 slow.Store
        slow.Settle()
        tell store "s" (ask "other" 1 (Pay 1)) |> ignore
        say runtime (Split 2)
        slow.Settle()
        expect "moved" (outcome runtime = Some CommandOutcome.Moved)
        expect "and not stored" ((recordsOf store "s").Length = 1)
        say runtime (Split 2)
        slow.Settle()
        expect "asked again, it is stored" (wasStored runtime && (recordsOf store "s").Length = 3))
    case
        "Phase 875: an agent's command turned down on an old state is not stored for it once the state is read"
        (fun expect ->
            let store = MemoryStore.create ()
            let slow = Slow store

            let gate =
                match
                    Gate.create
                        StreamKinds.all
                        []
                        (fun principal ->
                            match principal with
                            | Principal.Agent _ -> [ ApprovalFor(Set.singleton StreamKinds.Writes) ]
                            | _ -> [])
                        Gate.allowAll
                with
                | Ok gate -> gate
                | Error reason -> failwith reason

            let runtime: LedgerRuntime =
                Runtime(
                    componentOf aggregate (optionsOf "w" 3),
                    StreamPerformers.interpreter aggregate slow.Store,
                    hostOf (Gate.decide gate) 7UL ignore,
                    "s"
                )

            runtime.Start()
            slow.Settle()
            let agent = Principal.Agent("m", "1", "a")
            tell store "s" (ask "other" 1 (Pay 5)) |> ignore

            // Refused on the empty stream the component knows, allowed on the one that is there. Its read needs no approval,
            // and the read's answer is the host's own step: an append from there would pass the gate under the host's name.
            runtime.Dispatch(AggregateMsg.Ask(Take 3), agent) |> ignore
            slow.Settle()
            expect "not stored" ((recordsOf store "s").Length = 1)
            expect "ask again" (outcome runtime = Some CommandOutcome.Moved)
            runtime.Dispatch(AggregateMsg.Ask(Take 3), agent) |> ignore
            slow.Settle()
            expect "asked again, it waits for a person" (runtime.Parked.Length = 1 && (recordsOf store "s").Length = 1)

            for parked in runtime.Parked do
                expect "it is approved" (runtime.Approve(Gate.grant gate parked (User "ada") 100000L))

            slow.Settle()
            expect "and is then stored" (wasStored runtime && (recordsOf store "s").Length = 2))
    case
        "Phase 875: a store that cannot say, and one that refuses, are told apart, and neither stores twice"
        (fun expect ->
            for what, landed in [ "it landed", true; "it did not", false ] do
                let store = MemoryStore.create ()
                let keyed = (StreamStore.keyed store).Value
                let mutable first = true

                let unsure =
                    store
                    |> StreamStore.withKeyed {
                        Append =
                            fun stream key head rows ->
                                if first then
                                    first <- false

                                    if landed then
                                        now (keyed.Append stream key head rows) |> ignore

                                    Reply.now (Error(AppendRefusal.Indeterminate "the line dropped"))
                                else
                                    keyed.Append stream key head rows
                    }

                let runtime = running aggregate "w" 3 unsure
                say runtime (Pay 3)
                expect (what + ": once") ((recordsOf store "s").Length = 1)
                expect (what + ": and the component knows") (agrees runtime store)

                let expected =
                    match outcome runtime with
                    | Some(CommandOutcome.AlreadyStored _) -> landed
                    | Some(CommandOutcome.Stored _) -> not landed
                    | _ -> false

                expect (sprintf "%s: %A" what (outcome runtime)) expected

            let down =
                MemoryStore.create ()
                |> StreamStore.withKeyed {
                    Append = fun _ _ _ _ -> Reply.now (Error(AppendRefusal.Unavailable "the disk is full"))
                }

            let runtime = running aggregate "w" 3 down
            say runtime (Pay 3)

            expect
                (sprintf "a refusal is told: %A" (outcome runtime))
                (outcome runtime = Some(CommandOutcome.NotStored "the store is unavailable: the disk is full"))

            expect "and nothing is in flight" runtime.Model.InFlight.IsNone)
    case "Phase 875: a stream that cannot be read opens nothing, and opens when it is asked for again" (fun expect ->
        let store = MemoryStore.create ()
        seeded store "s" |> ignore
        let mutable down = true
        let streams = StreamStore.streams store

        let failing =
            StreamStore.create {
                streams with
                    Read =
                        fun stream from upTo ->
                            if down then
                                Reply.now (Error "no line")
                            else
                                streams.Read stream from upTo
            }

        let runtime = running aggregate "w" 3 failing

        expect (sprintf "why: %A" runtime.Model.Fault) (runtime.Model.Fault = Some "the store could not read: no line")

        say runtime (Pay 1)
        expect "no command is taken" (outcome runtime = Some CommandOutcome.NotOpen)
        down <- false
        runtime.Dispatch(AggregateMsg.Reopen, User "ada") |> ignore
        expect "open" (runtime.Model.Fault = None && agrees runtime store)

        // The tail cannot be read: whether the command landed is not known, and the component goes on.
        tell store "s" (ask "other" 9 (Pay 1)) |> ignore
        down <- true
        sayAs runtime "k" (Pay 1)

        expect
            (sprintf "not known: %A" (outcome runtime))
            (outcome runtime = Some(CommandOutcome.Unknown "the store could not read: no line"))

        down <- false
        sayAs runtime "k" (Pay 1)
        expect "asked again under its key, it is stored" (wasStored runtime && agrees runtime store))
    case "Phase 875: a restore reads the stream, and settles the command that was in flight, once" (fun expect ->
        let appending = [ StreamKinds.append.Id ]

        for what, store in stores () do
            for sent, idempotent in
                [
                    "the append sent again", appending
                    "both sent again", [ StreamKinds.append.Id; StreamKinds.read.Id ]
                    "nothing sent again", []
                ] do
                for landed in [ true; false ] do
                    for rival in [ false; true ] do
                        let what = sprintf "%s, %s, landed %b, another writer %b" what sent landed rival

                        let stream = MemoryStore.create ()

                        let store =
                            if (StreamStore.keyed store).IsSome then
                                stream
                            else
                                plain stream

                        seeded store "s" |> ignore

                        // The store this process writes to: its appends land or are lost, and are never answered.
                        let dying =
                            let streams = StreamStore.streams store

                            let bare =
                                StreamStore.create {
                                    streams with
                                        Append =
                                            fun stream head rows _ ->
                                                if landed then
                                                    streams.Append stream head rows ignore
                                }

                            match StreamStore.keyed store with
                            | Some keyed ->
                                bare
                                |> StreamStore.withKeyed {
                                    Append =
                                        fun stream key head rows _ ->
                                            if landed then
                                                keyed.Append stream key head rows ignore
                                }
                            | None -> bare

                        let runtime, log = recorded "w" dying
                        say runtime (Pay 2)
                        expect (what + ": in flight") runtime.Model.InFlight.IsSome

                        if rival then
                            tell store "s" (ask "other" 9 (Pay 1)) |> ignore

                        let before = (recordsOf store "s").Length
                        let folded, again = restored "w" idempotent store log
                        expect (what + ": outstanding") (folded.Outstanding.Count = 1)
                        again.Start()

                        let count =
                            recordsOf store "s"
                            |> List.filter (fun record -> record.Op.Key.StartsWith "w/" && record.Seq >= 5)
                            |> List.length

                        expect (sprintf "%s: stored %d times" what count) (count = 1)

                        expect
                            (what + ": and nothing else")
                            ((recordsOf store "s").Length = before + (if landed then 0 else 1))

                        expect (what + ": the component knows the stream") (agrees again store)
                        expect (what + ": and nothing is in flight") again.Model.InFlight.IsNone

                        let settled =
                            match outcome again with
                            | Some(CommandOutcome.AlreadyStored _) -> landed
                            | Some(CommandOutcome.Stored _) -> not landed
                            | _ -> false

                        expect (sprintf "%s: %A" what (outcome again)) settled)
    case
        "Phase 875: a restored component has no state until it has read the stream, whatever its session says"
        (fun expect ->
            let store = MemoryStore.create ()
            let runtime, log = recorded "w" store
            say runtime (Pay 8)
            // The stream goes on without this session.
            tell store "s" (ask "other" 1 (Take 7)) |> ignore

            let slow = Slow store
            let folded, again = restored "w" [] slow.Store log
            expect "the session's replay ends with a state" (folded.Model.Current.IsSome)
            again.Start()
            expect "the restored component has none" again.Model.Current.IsNone
            say again (Take 5)
            expect "and decides nothing on the session's" (outcome again = Some CommandOutcome.NotOpen)
            slow.Settle()
            expect "its state is the stream's" (agrees again store && again.Model.Current <> folded.Model.Current)
            say again (Take 5)
            slow.Settle()
            expect "and it decides on that" (outcome again = Some(CommandOutcome.Rejected(Short 1))))
    case "Phase 875: every message of the component is read back from its fields as itself" (fun expect ->
        let records =
            let store = MemoryStore.create ()
            seeded store "s" |> ignore
            recordsOf store "s"

        let messages: LedgerMsg list = [
            AggregateMsg.Ask(Pay 3)
            AggregateMsg.AskAs("k \"1\"", Split 2)
            AggregateMsg.Reopen
            AggregateMsg.Opening
            AggregateMsg.Interrupted
            AggregateMsg.Opened(Ok records)
            AggregateMsg.Opened(Ok [])
            AggregateMsg.Opened(Error "why\nnot")
            AggregateMsg.TailRead(Ok records)
            AggregateMsg.TailRead(Error "")
            AggregateMsg.AppendAnswered("k", AppendAnswer.Appended)
            AggregateMsg.AppendAnswered("k", AppendAnswer.AlreadyStored)
            AggregateMsg.AppendAnswered("k", AppendAnswer.Stale)
            AggregateMsg.AppendAnswered("k", AppendAnswer.Unknown "x")
            AggregateMsg.AppendAnswered("k", AppendAnswer.Refused "y")
        ]

        for message in messages do
            let fields = AggregateMessage.fields commandCodec codec message
            let read = AggregateMessage.ofFields commandCodec codec fields
            expect (sprintf "%A is read as %A" fields read) (read = Ok message)

        for fields in
            [
                []
                [ "is", "nothing" ]
                [ "is", "opened" ]
                [ "is", "answered"; "key", "k"; "answer", "maybe" ]
                [ "is", "ask"; "command", "dance" ]
            ] do
            expect
                (sprintf "%A is no message" fields)
                (Result.isError (AggregateMessage.ofFields commandCodec codec fields)))
]

/// A component that is nothing but a reading of the feed: what it took, in order, and what it was told.
type private Seen = {
    Reading: Reading
    Took: (int64 * Event) list
    Faults: int
    Repeats: int
}

/// A started reaction that keeps what it takes, over a feed it is handed. `queue` bounds what may wait for it.
let private followingFrom (reading: Reading) (feed: Feed) batch queue (wake: (unit -> unit) -> IDisposable) =
    let comp: Component<Reading, Seen, FeedMsg<Event>, int, FeedSubscription, Seen> =
        Component.plain
            (fun reading ->
                {
                    Reading = reading
                    Took = []
                    Faults = 0
                    Repeats = 0
                },
                [])
            (fun msg model ->
                match msg with
                | FeedMsg.Faulted _ -> { model with Faults = model.Faults + 1 }, []
                | FeedMsg.Recorded delivered ->
                    match Reaction.take delivered model.Reading with
                    | Taken.Again ->
                        {
                            model with
                                Repeats = model.Repeats + 1
                        },
                        []
                    | Taken.Missed reading -> { model with Reading = reading }, []
                    | Taken.Next reading ->
                        {
                            model with
                                Reading = reading
                                Took = model.Took @ [ delivered.Position, delivered.Record.Op.Event ]
                        },
                        [])
            (fun model -> Map.ofList [ Reaction.resource model.Reading ])
            id

    let interpreter =
        Interpreter.create StreamKinds.all (fun _ -> failwith "it has no effect") (fun _ subscription ->
            Reaction.started
                aggregate
                {
                    Feed = feed
                    Reads = fun stream -> stream.StartsWith "s"
                    Batch = batch
                    Wake = wake
                }
                subscription)

    let host = {
        Host.create Decide.allowAll (fun () -> 1L) 1UL ignore with
            Queue = queue
    }

    Runtime(comp, interpreter, host, reading)

let private following feed batch queue wake =
    followingFrom (Reaction.start "seen" 0L) feed batch queue wake

let private noQueue () = Queue.growing 16

let private reacting = [
    case
        "Phase 875: a reaction takes every record of the streams it follows, once and in order, however it is delivered"
        (fun expect ->
            for batch in [ 1; 2; 100 ] do
                let store = MemoryStore.create ()
                let feed = (StreamStore.feed store).Value
                let mutable wakes: (unit -> unit) list = []

                let wake call =
                    wakes <- call :: wakes

                    { new IDisposable with
                        member _.Dispose() = ()
                    }

                let expected () =
                    match now (feed.Read 0L 1000) with
                    | Ok entries ->
                        entries
                        |> List.filter (fun entry -> entry.Stream <> "elsewhere")
                        |> List.map (fun entry -> entry.Position)
                    | Error reason -> failwith reason

                tell store "s1" (ask "w" 1 (Split 3)) |> ignore
                tell store "elsewhere" (ask "w" 2 (Pay 1)) |> ignore
                tell store "s2" (ask "w" 3 (Pay 2)) |> ignore
                let runtime = following feed batch (noQueue ()) wake
                runtime.Start()
                let took () = runtime.Model.Took |> List.map fst

                expect
                    (sprintf "batch %d: what was there: %A" batch (took ()))
                    (took () = expected () && took().Length = 4)

                tell store "s1" (ask "w" 4 (Pay 5)) |> ignore
                expect (sprintf "batch %d: nothing until it is woken" batch) (took().Length = 4)
                wakes |> List.iter (fun call -> call ())
                expect (sprintf "batch %d: and then the rest" batch) (took () = expected () && took().Length = 5)
                wakes |> List.iter (fun call -> call ())
                expect (sprintf "batch %d: nothing twice" batch) (took () = expected () && runtime.Model.Repeats = 0)
                runtime.Terminate()
                tell store "s1" (ask "w" 5 (Pay 5)) |> ignore
                wakes |> List.iter (fun call -> call ())
                expect (sprintf "batch %d: nothing once it is stopped" batch) (took().Length = 5))
    case "Phase 875: a record a full queue turned away is found missing, and read again" (fun expect ->
        let store = MemoryStore.create ()
        let feed = (StreamStore.feed store).Value

        for sequence in 1..9 do
            tell store "s" (ask "w" sequence (Pay sequence)) |> ignore

        let mutable wakes: (unit -> unit) list = []

        let wake call =
            wakes <- call :: wakes

            { new IDisposable with
                member _.Dispose() = wakes <- []
            }

        // Three fit, and the rest of the run is turned away. The next record to come shows that some are missing.
        let runtime = following feed 100 (Queue.bounded 3) wake
        runtime.Start()
        expect "not all of them" (runtime.Model.Took.Length = 3)

        for sequence in 10..13 do
            tell store "s" (ask "w" sequence (Pay sequence)) |> ignore
            wakes |> List.iter (fun call -> call ())

        for _ in 1..4 do
            tell store "s" (ask "w" (20 + int (Seq.length (recordsOf store "s"))) (Pay 1))
            |> ignore

            wakes |> List.iter (fun call -> call ())

        let took = runtime.Model.Took |> List.map fst

        expect
            (sprintf "each once, in order, and none passed over: %A" took)
            (took = [ 1L .. int64 took.Length ] && took.Length > 9))
    case "Phase 875: a restored reaction is handed what it took before, and takes none of it again" (fun expect ->
        let store = MemoryStore.create ()
        let feed = (StreamStore.feed store).Value
        tell store "s" (ask "w" 1 (Split 3)) |> ignore

        let nothing _ =
            { new IDisposable with
                member _.Dispose() = ()
            }

        let first = following feed 100 (noQueue ()) nothing
        first.Start()
        expect "three taken" (first.Model.Took.Length = 3)
        tell store "s" (ask "w" 2 (Pay 1)) |> ignore

        // A restore lists the same resource over the model it folded, and the resource starts where it always did.
        let again = followingFrom first.Model.Reading feed 100 (noQueue ()) nothing
        again.Start()
        expect "three handed over again" (again.Model.Repeats = 3)
        expect (sprintf "the fourth taken: %A" again.Model.Took) (again.Model.Took |> List.map fst = [ 4L ]))
    case
        "Phase 875: a record that cannot be read, and a feed that cannot, are passed over by no reaction"
        (fun expect ->
            let store = MemoryStore.create ()
            let feed = (StreamStore.feed store).Value
            tell store "s" (ask "w" 1 (Split 3)) |> ignore
            let mutable spoilt = true
            let mutable down = false

            let bad = {
                Read =
                    fun position count ->
                        if down then
                            Reply.now (Error "down")
                        else
                            feed.Read position count
                            |> Reply.map (
                                Result.map (
                                    List.map (fun entry ->
                                        if spoilt && entry.Position = 2L then
                                            {
                                                entry with
                                                    Row = { entry.Row with Body = "{}" }
                                            }
                                        else
                                            entry)
                                )
                            )
            }

            let mutable call = ignore

            let runtime =
                following bad 100 (noQueue ()) (fun read ->
                    call <- read

                    { new IDisposable with
                        member _.Dispose() = ()
                    })

            runtime.Start()

            expect
                "it stops before the record"
                (runtime.Model.Took |> List.map fst = [ 1L ] && runtime.Model.Faults = 1)

            call ()
            expect "and stays there" (runtime.Model.Took.Length = 1 && runtime.Model.Faults = 2)
            spoilt <- false
            down <- true
            call ()
            expect "a feed that is down is told" (runtime.Model.Faults = 3)
            down <- false
            call ()
            expect "and it goes on from where it was" (runtime.Model.Took |> List.map fst = [ 1L; 2L; 3L ]))
    case "Phase 875: a reaction's command is keyed on the record, so a second delivery stores it once" (fun expect ->
        let store = MemoryStore.create ()
        let reading = Reaction.start "fee" 0L
        let runtime = running aggregate "w" 3 store
        say runtime (Pay 10)

        for delivery in 1..2 do
            sayAs runtime (Reaction.key reading 1L) (Take 1)

            expect
                (sprintf "delivery %d: %A" delivery (outcome runtime))
                (match outcome runtime with
                 | Some(CommandOutcome.Stored _) -> delivery = 1
                 | Some(CommandOutcome.AlreadyStored _) -> delivery = 2
                 | _ -> false)

        expect "one fee" ((recordsOf store "s").Length = 2)
        expect "another record has another key" (Reaction.key reading 1L <> Reaction.key reading 2L))
]

let cases: Case list =
    deciding
    @ folding
    @ handling
    @ reading
    @ viewing
    @ versions
    @ helper
    @ looping
    @ reacting
