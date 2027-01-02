// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 Diametrical Ltd

/// The sample's scenarios, each a named case over a store: two desks and one seat, a retried command, a process that ends
/// between an append and its answer, rules that change, events that change, an agent's reservation, and a reservation
/// that lapses. Every test host runs them on the memory store, on .NET and under Fable; the .NET host runs them on the
/// SQLite store as well. Time is a clock the test moves.
module SeatBooking.Scenarios

open System
open Fuaran.Core
open Fuaran.MVU
open Fuaran.MVU.EventSourcing
open Fuaran.MVU.Session
open Fuaran.StreamStore
open Fuaran.MVU.Tests.Check

/// A store under test: the store, the same storage opened again as another process would open it, and its removal.
type Storage = {
    Name: string
    Open: unit -> StreamStore
    Remove: unit -> unit
}

/// The memory store: another process is another runtime over the one store.
let memory () : Storage =
    let store = MemoryStore.create ()

    {
        Name = "memory"
        Open = fun () -> store
        Remove = ignore
    }

let rules: Rules = {
    Seats = set [ "1A"; "1B"; "2A"; "2B" ]
    HoldFor = 60000L
    PerPassenger = None
}

let private sailing = "dover-0900"
let private stream = Sailing.stream sailing

/// A clock the test moves, and the timers set on it. A timer rings at its time and every second after it.
type Clock() =
    let mutable now = 1000000L
    let mutable next = 0
    let mutable timers: Map<int, int64 * (unit -> unit)> = Map.empty

    member _.Now = now
    member _.Set = timers.Count

    member _.Ring (at: int64) (call: unit -> unit) : IDisposable =
        next <- next + 1
        let id = next
        timers <- Map.add id (at, call) timers

        { new IDisposable with
            member _.Dispose() = timers <- Map.remove id timers
        }

    /// Move the time on, ringing each timer at its own time, in order.
    member this.Advance(span: int64) =
        let target = now + span

        let rec go () =
            let due =
                timers
                |> Map.toList
                |> List.filter (fun (_, (at, _)) -> at <= target)
                |> List.sortBy (fun (id, (at, _)) -> at, id)

            match due with
            | (id, (at, call)) :: _ ->
                now <- max now at
                timers <- Map.add id (now + 1000L, call) timers
                call ()
                go ()
            | [] -> now <- target

        go ()

let private answered (reply: Reply<'a>) : 'a =
    match Reply.tryNow reply with
    | Some answer -> answer
    | None -> failwith "the store did not answer at once"

let private sessionKey: CommitmentKey =
    match CommitmentKey.OfBytes(Array.init 32 (fun i -> byte (i * 5 + 1))) with
    | Ok key -> key
    | Error reason -> failwith reason

let private sessionOptions: SessionOptions<SailingMsg> =
    SessionOptions.create
        "desk"
        "1"
        {
            Fields = AggregateMessage.fields Desk.commands Sailing.codec
            Read = AggregateMessage.ofFields Desk.commands Sailing.codec
        }
        sessionKey

let private openSession (log: Store) =
    match Session.Open(sessionOptions, log) with
    | Ok session -> session
    | Error reason -> failwith reason

let private gate =
    match Desk.gate () with
    | Ok gate -> gate
    | Error reason -> failwith reason

/// A desk: a runtime over a store, with its session's log.
type Desk = {
    Runtime: Runtime<string, SailingModel, SailingMsg, StreamEffect<SeatEvent>, OpenStream, SailingModel>
    Log: Store
}

let private hostOf (clock: Clock) (seed: uint64) record = {
    Host.create (Gate.decide gate) (fun () -> clock.Now) seed ignore with
        Record = record
}

let private openDesk (rules: Rules) (clock: Clock) (name: string) (seed: uint64) (store: StreamStore) : Desk =
    let log = Store.inMemory ()
    let session = openSession log
    let interpreter = StreamPerformers.interpreter (Sailing.aggregate rules) store

    let runtime =
        Runtime(Desk.create rules name, interpreter, hostOf clock seed session.Record, stream)

    runtime.Start()
    { Runtime = runtime; Log = log }

/// The desk another process opens from a desk's saved log: the log replayed, and a runtime resumed from it.
let private restoreDesk (rules: Rules) (clock: Clock) (name: string) (seed: uint64) (store: StreamStore) (log: Store) =
    let interpreter = StreamPerformers.interpreter (Sailing.aggregate rules) store
    let desk = Desk.create rules name
    let session = openSession log

    let records =
        match session.Records with
        | Ok records -> records
        | Error reason -> failwith reason

    let idempotent =
        match Log.declareIdempotent interpreter [ StreamKinds.append.Id; StreamKinds.read.Id ] with
        | Ok ids -> ids
        | Error ids -> failwithf "%A" ids

    match Log.replay desk stream interpreter sessionOptions (fun _ -> None) records with
    | Error(index, fault) -> failwithf "the log stopped at %d: %A" index fault
    | Ok folded ->
        let runtime =
            Log.restore
                desk
                stream
                interpreter
                (hostOf clock seed ignore)
                {
                    Idempotent = idempotent
                    Interrupted = fun _ -> Some AggregateMsg.Interrupted
                }
                session
                folded

        folded, { Runtime = runtime; Log = log }

let private tell (desk: Desk) who command =
    desk.Runtime.Dispatch(AggregateMsg.Ask command, who) |> ignore

let private ada = User "ada"
let private reserve seat passenger = Reserve(seat, passenger, None)

let private stateOf (desk: Desk) : Map<string, Reservation> option =
    desk.Runtime.Model.Current |> Option.map (fun current -> current.State.Held)

let private outcomeOf (desk: Desk) =
    desk.Runtime.Model.Last |> Option.map (fun settled -> settled.Outcome)

/// The sailing's stored events, in order, read back through the store and verified.
let private storedEvents (store: StreamStore) : SeatEvent list =
    match answered (Bound.read (Facts.binding OpStream.sha256Hash Sailing.codec) store stream 1 Int32.MaxValue) with
    | Ok records -> records |> List.map (fun record -> record.Op.Event)
    | Error fault -> failwithf "%A" fault

/// The state the store's stream folds to.
let private folded (rules: Rules) (store: StreamStore) : Map<string, Reservation> =
    match answered (Stored.rehydrate (Sailing.aggregate rules) store stream) with
    | Ok current -> current.State.Held
    | Error fault -> failwithf "%A" fault

/// A store whose appends reach it and whose answers are kept back until they are released: the process that waits for one
/// may end first.
let private holdingAnswers (store: StreamStore) : StreamStore * (unit -> unit) =
    let held = ResizeArray<unit -> unit>()
    let streams = StreamStore.streams store

    let keep (reply: Reply<'a>) : Reply<'a> =
        fun answer -> reply (fun value -> held.Add(fun () -> answer value))

    let bare =
        StreamStore.create {
            streams with
                Append = fun stream head rows -> keep (streams.Append stream head rows)
        }

    let keyed =
        match StreamStore.keyed store with
        | Some keyed ->
            StreamStore.withKeyed
                {
                    Append = fun stream key head rows -> keep (keyed.Append stream key head rows)
                }
                bare
        | None -> bare

    keyed,
    fun () ->
        let waiting = List.ofSeq held
        held.Clear()

        for release in waiting do
            release ()

let private over (storage: unit -> Storage) (name: string) body : Case =
    let label = (storage ()).Name

    case (sprintf "Phase 875: %s [%s]" name label) (fun expect ->
        let storage = storage ()

        try
            body expect storage
        finally
            storage.Remove())

let private isStored outcome =
    match outcome with
    | Some(CommandOutcome.Stored _) -> true
    | _ -> false

/// The reaction over a store, started.
let private openLapse (clock: Clock) (store: StreamStore) wake =
    let feed =
        match StreamStore.feed store with
        | Some feed -> feed
        | None -> failwith "the store has no feed"

    let following = {
        Feed = feed
        Reads = (=) stream
        Batch = 2
        Wake = wake
    }

    let runtime =
        Runtime(
            Lapse.create rules (Desk.options "lapse"),
            Lapse.interpreter rules store following clock.Ring,
            Host.create Decide.allowAll (fun () -> clock.Now) 99UL ignore,
            sailing
        )

    runtime.Start()
    runtime

/// What holds of the sample with no store: its stored lines, and its rules as given, when, then.
let storeless: Case list = [
    case "Phase 875: every stored line of the sample decodes, and is written back as its own bytes" (fun expect ->
        expect "the events" (Corpus.events Sailing.codec StoredLines.events = [])
        expect "the stream" (Corpus.stream OpStream.sha256Hash Sailing.codec StoredLines.stream = [])

        // Every case is there, so a case added with no line of its own is found.
        let caseOf (line: string) = line.Split('"') |> Array.item 3

        expect
            "a line of every case"
            (StoredLines.events |> List.map caseOf |> List.distinct = [
                "SeatTaken"
                "SeatReserved"
                "ReservationConfirmed"
                "ReservationCancelled"
                "ReservationReleased"
            ])

        // The decoder an application is told not to write.
        let upcasting = {
            Sailing.codec with
                Decode = Sailing.codec.Decode >> Result.map Sailing.current
        }

        expect "a decoder that upcasts is found" (Corpus.events upcasting StoredLines.events <> []))
    case "Phase 875: a sailing's rules, as what is given, asked and decided" (fun expect ->
        let at = Stamp.forTest 2000000L

        let held until =
            SeatEvent.SeatReserved("r", "1A", "ada", 1000000L, until, None)

        let scenario name given asked decided = {
            Name = name
            Given = given
            At = at
            When = asked
            Then = decided
        }

        let scenarios = [
            scenario
                "a free seat is reserved"
                []
                (Reserve("1A", "ada", None))
                (Ok [
                    SeatEvent.SeatReserved(Stamp.freshId 0 at, "1A", "ada", 2000000L, 2060000L, None)
                ])
            scenario "a held one is not" [ held 1L ] (Reserve("1A", "bob", None)) (Error(SeatHeld "1A"))
            scenario "nor one there is none of" [] (Reserve("9Z", "bob", None)) (Error(NoSuchSeat "9Z"))
            scenario
                "a lapsed reservation is released"
                [ held 2000000L ]
                (Release "r")
                (Ok [ SeatEvent.ReservationReleased "r" ])
            scenario "one that has not lapsed is not" [ held 2000001L ] (Release "r") (Error(NotLapsed 2000001L))
            scenario
                "a confirmed one is left alone"
                [ held 1L; SeatEvent.ReservationConfirmed "r" ]
                (Release "r")
                (Ok [])
            scenario
                "a cancelled one is gone"
                [ held 1L; SeatEvent.ReservationCancelled "r" ]
                (Confirm "r")
                (Error(NoSuchReservation "r"))
        ]

        let decider = Sailing.decider rules
        expect (String.concat "; " (Scenario.failures decider scenarios)) (Scenario.failures decider scenarios = [])
        expect "and decided the same twice" (Scenario.deterministic decider scenarios = []))
]

/// The scenarios over one kind of storage.
let cases (storage: unit -> Storage) : Case list = [
    over storage "two desks race for one seat, and it is sold once" (fun expect storage ->
        let clock = Clock()
        let store = storage.Open()
        let slow, release = holdingAnswers (storage.Open())
        // Both have read the empty stream. The first desk's append is with the store, which has not answered.
        let dover = openDesk rules clock "dover" 1UL slow
        let calais = openDesk rules clock "calais" 2UL store
        tell dover ada (reserve "1A" "ada")
        expect "the first desk's model has not moved before the answer" (stateOf dover = Some Map.empty)
        tell calais (User "bob") (reserve "1A" "bob")

        // The second desk's append met a stale head; it read the tail, decided again, and the seat was held.
        expect
            (sprintf "the second is told the seat is held: %A" (outcomeOf calais))
            (outcomeOf calais = Some(CommandOutcome.Rejected(SeatHeld "1A")))

        release ()
        expect "the first has the seat" (isStored (outcomeOf dover))

        match storedEvents store with
        | [ SeatEvent.SeatReserved(_, "1A", "ada", _, _, None) ] -> ()
        | events -> expect (sprintf "one reservation is stored, and it was %A" events) false

        expect "both desks hold the stream's state" (stateOf dover = stateOf calais)
        expect "which is its fold" (stateOf dover = Some(folded rules store))

        // For another seat the loser of the race is decided again and stored.
        let rome = openDesk rules clock "rome" 3UL store
        tell dover ada (reserve "1B" "ada")
        release ()
        tell rome (User "cal") (reserve "2A" "cal")
        expect (sprintf "decided again, and stored: %A" (outcomeOf rome)) (isStored (outcomeOf rome))
        expect "after what it had not read" (stateOf rome = Some(folded rules store) && (folded rules store).Count = 3))

    over storage "a command sent again under its key is stored once" (fun expect storage ->
        let clock = Clock()
        let store = storage.Open()
        let dover = openDesk rules clock "dover" 1UL store

        let ask (desk: Desk) =
            desk.Runtime.Dispatch(AggregateMsg.AskAs("web/order-17", reserve "1A" "ada"), ada)
            |> ignore

        // Two desks are open before the order arrives, so the second has not read the first's record when it is asked.
        let calais = openDesk rules clock "calais" 2UL store
        ask dover
        expect "stored" (isStored (outcomeOf dover))
        ask dover

        let isAlready outcome =
            match outcome with
            | Some(CommandOutcome.AlreadyStored first) -> first.Seq = 0
            | _ -> false

        expect (sprintf "the same desk says so: %A" (outcomeOf dover)) (isAlready (outcomeOf dover))
        ask calais
        expect (sprintf "and so does another: %A" (outcomeOf calais)) (isAlready (outcomeOf calais))
        expect "one event" ((storedEvents store).Length = 1)
        expect "and the other desk has read it" (stateOf calais = Some(folded rules store))

        // A command that decides no events takes no key, so its retry is decided again and may come out another way.
        let reservation = folded rules store |> Map.toList |> List.head |> fst

        let confirm (desk: Desk) =
            desk.Runtime.Dispatch(AggregateMsg.AskAs("web/confirm-17", Confirm reservation), ada)
            |> ignore

        tell dover ada (Confirm reservation)
        confirm dover
        expect "it is confirmed already" (outcomeOf dover = Some CommandOutcome.NothingToStore)
        tell dover ada (SeatCommand.Cancel reservation)
        confirm dover

        expect
            "the retry is decided against what is there now"
            (outcomeOf dover = Some(CommandOutcome.Rejected(NoSuchReservation reservation))))

    over
        storage
        "a process ends between an append and its answer, and the next one stores nothing twice"
        (fun expect storage ->
            let clock = Clock()
            let store = storage.Open()
            let slow, _ = holdingAnswers (storage.Open())
            let dover = openDesk rules clock "dover" 1UL slow
            tell dover ada (reserve "1A" "ada")
            expect "the event is stored" ((storedEvents store).Length = 1)
            expect "and the desk was never told" (stateOf dover = Some Map.empty && (outcomeOf dover).IsNone)

            // The process is gone. Before another opens the log, a second desk books a seat.
            let calais = openDesk rules clock "calais" 2UL store
            tell calais (User "bob") (reserve "1B" "bob")
            let folded', again = restoreDesk rules clock "dover" 1UL (storage.Open()) dover.Log

            expect
                (sprintf "the log holds the append outstanding: %A" folded'.Outstanding)
                (folded'.Outstanding.Count = 1 && folded'.Model.InFlight.IsSome)

            again.Runtime.Start()
            expect "still one reservation each" ((storedEvents store).Length = 2)

            match outcomeOf again with
            | Some(CommandOutcome.AlreadyStored first) -> expect "the command landed first" (first.Seq = 0)
            | outcome -> expect (sprintf "the command is settled as stored, and it was %A" outcome) false

            expect "nothing is in flight" again.Runtime.Model.InFlight.IsNone
            expect "the state is the stream's, and not the session's" (stateOf again = Some(folded rules store))
            tell again ada (reserve "2A" "ada")
            expect "and the desk goes on" (isStored (outcomeOf again) && (storedEvents store).Length = 3)

            // The other half: the process ends before its append reached the store, which then takes it once.
            let unreached =
                let streams = StreamStore.streams store

                StreamStore.create {
                    streams with
                        Append = fun _ _ _ -> ignore
                }

            let ghent = openDesk rules clock "ghent" 4UL unreached
            tell ghent (User "cal") (reserve "2B" "cal")
            expect "nothing reached the store" ((storedEvents store).Length = 3)
            let _, ghent' = restoreDesk rules clock "ghent" 4UL (storage.Open()) ghent.Log
            ghent'.Runtime.Start()
            expect (sprintf "stored once: %A" (outcomeOf ghent')) (isStored (outcomeOf ghent'))
            expect "once" ((storedEvents store).Length = 4))

    over storage "the rules change, and what was stored under the old ones still reads" (fun expect storage ->
        let clock = Clock()
        let store = storage.Open()
        let dover = openDesk rules clock "dover" 1UL store
        tell dover ada (reserve "1A" "ada")
        tell dover ada (reserve "1B" "ada")
        let before = folded rules store
        expect "two seats for one passenger" (before.Count = 2)

        // One seat each, and row 1 is taken out of service.
        let strict = {
            rules with
                PerPassenger = Some 1
                Seats = set [ "2A"; "2B" ]
        }

        let calais = openDesk strict clock "calais" 2UL store
        expect "the old stream folds to the same state" (stateOf calais = Some before)
        tell calais ada (reserve "2A" "ada")

        expect
            "and the new rule holds from here"
            (outcomeOf calais = Some(CommandOutcome.Rejected(TooManySeats "ada")))

        tell calais (User "bob") (reserve "1A" "bob")
        expect "for seats too" (outcomeOf calais = Some(CommandOutcome.Rejected(NoSuchSeat "1A")))
        expect "nothing stored changed" ((storedEvents store).Length = 2))

    over
        storage
        "an event gains an optional field, another is replaced, and the stored ones still read"
        (fun expect storage ->
            let clock = Clock()
            let store = storage.Open()

            // The stream as an older build stored it: the old case, and a reservation from before fares.
            let records =
                match
                    Jsonl.readVerified
                        (Facts.stream OpStream.sha256Hash Sailing.codec)
                        (String.concat "\n" StoredLines.stream)
                with
                | Ok records -> records
                | Error fault -> failwith (StreamLoadFault.toString fault)

            let rows =
                List.map2
                    (fun line (record: OpRecord<Fact<SeatEvent>>) -> {
                        Seq = record.Seq + 1
                        Prev = record.PrevHash
                        Hash = record.Hash
                        Body = line
                    })
                    StoredLines.stream
                    records

            match answered ((StreamStore.streams store).Append stream Head.empty rows) with
            | Ok _ -> ()
            | Error refusal -> failwithf "%A" refusal

            let dover = openDesk rules clock "dover" 1UL store

            match stateOf dover with
            | Some held ->
                expect
                    (sprintf "the old case is read as the one that replaced it: %A" held)
                    (held.TryFind "r-0001" = Some {
                        Seat = "1A"
                        Passenger = "ada"
                        Until = 1900000L
                        Confirmed = true
                    })

                expect "a line with no fare reads" (held.ContainsKey "r-0002")
            | None -> expect "the stream opens" false

            tell dover ada (Reserve("2B", "cal", Some "saver"))

            match List.last (storedEvents store) with
            | SeatEvent.SeatReserved(_, "2B", "cal", _, _, Some "saver") -> ()
            | event -> expect (sprintf "the new field is stored, and it was %A" event) false

            let bodies =
                match answered ((StreamStore.streams store).Read stream 1 Int32.MaxValue) with
                | Ok rows -> rows |> List.map (fun row -> row.Body)
                | Error reason -> failwith reason

            expect
                "the old lines are the bytes they were"
                (List.take StoredLines.stream.Length bodies = StoredLines.stream)

            // The read model takes old and new alike, through the one upcast.
            match StreamStore.feed store with
            | None -> expect "the store has a feed" false
            | Some feed ->
                match
                    answered (
                        ReadModel.catchUp
                            Availability.model
                            (Facts.binding OpStream.sha256Hash Sailing.codec)
                            feed
                            100
                            (ReadModel.start Availability.model)
                    )
                with
                | Ok checkpoint ->
                    expect
                        (sprintf "what is free: %A" (Availability.free rules sailing checkpoint.View))
                        (Availability.free rules sailing checkpoint.View = set [ "2A" ])
                | Error fault -> expect (sprintf "%A" fault) false)

    over
        storage
        "an agent's reservation waits for a person, and stores nothing until one approves"
        (fun expect storage ->
            let clock = Clock()
            let store = storage.Open()
            let dover = openDesk rules clock "dover" 1UL store
            let agent = Principal.Agent("a-model", "1", "assistant")
            tell dover agent (reserve "1A" "ada")
            expect "it is parked" (dover.Runtime.Parked.Length = 1)
            expect "nothing is stored" (storedEvents store = [])

            expect
                "and the model has not moved"
                (stateOf dover = Some Map.empty && dover.Runtime.Model.InFlight.IsNone)

            // The approver sees the record that would be stored, and the desk serves others meanwhile.
            match dover.Runtime.Parked with
            | [ parked ] ->
                match Proposal.invocations parked.Proposal with
                | [ invocation ] ->
                    expect
                        (sprintf "an append, with its event: %A" invocation)
                        (invocation.Kind = StreamKinds.append.Id
                         && (invocation.Args
                             |> Option.exists (fun args -> args.Contains "SeatReserved" && args.Contains "1A")))
                | invocations -> expect (sprintf "one invocation, and they were %A" invocations) false

                let grant = Gate.grant gate parked (User "supervisor") (clock.Now + 5000L)
                expect "the approval is taken" (dover.Runtime.Approve grant)
                expect (sprintf "and the reservation is stored: %A" (outcomeOf dover)) (isStored (outcomeOf dover))
                expect "once" ((storedEvents store).Length = 1)
                expect "and the model has moved" (stateOf dover = Some(folded rules store))
            | parked -> expect (sprintf "one step is parked, and there were %d" parked.Length) false

            // What was approved is that record at that place: if the stream moves first, the approval is for something else.
            tell dover agent (reserve "1B" "ada")

            let grants =
                dover.Runtime.Parked
                |> List.map (fun parked -> Gate.grant gate parked (User "supervisor") (clock.Now + 5000L))

            tell dover (User "bob") (reserve "2A" "bob")

            for grant in grants do
                dover.Runtime.Approve grant |> ignore

            expect "it is not stored" ((storedEvents store).Length = 2)
            expect "and the host is told why" (List.contains Refusal.Stale dover.Runtime.Refusals))

    over storage "a reservation nobody confirms lapses, and its seat is free" (fun expect storage ->
        let clock = Clock()
        let store = storage.Open()
        let dover = openDesk rules clock "dover" 1UL store
        let mutable wakes: (unit -> unit) list = []

        let wake call =
            wakes <- call :: wakes

            { new IDisposable with
                member _.Dispose() = ()
            }

        let lapse = openLapse clock store wake

        let woken () =
            wakes |> List.iter (fun call -> call ())

        tell dover ada (reserve "1A" "ada")
        tell dover (User "bob") (reserve "1B" "bob")
        woken ()
        expect "two timers are set" (clock.Set = 2 && lapse.Model.Unconfirmed.Count = 2)

        let kept =
            folded rules store
            |> Map.toList
            |> List.find (fun (_, held) -> held.Seat = "1B")
            |> fst

        tell dover (User "bob") (Confirm kept)
        woken ()
        expect "a confirmed one has none" (clock.Set = 1)
        clock.Advance 59999L
        expect "not before its time" ((folded rules store).Count = 2)
        clock.Advance 1L

        // The reaction's own sailing was read before the seat was reserved, so the first ring finds that out and stores
        // nothing. The timer rings until the reservation is settled.
        expect
            (sprintf "the first ring reads: %A" lapse.Model.Sailing.Last)
            (lapse.Model.Sailing.Last |> Option.map (fun settled -> settled.Outcome) = Some CommandOutcome.Moved)

        clock.Advance 1000L
        woken ()

        expect
            (sprintf "released: %A" (lapse.Model.Sailing.Last))
            (folded rules store |> Map.toList |> List.map fst = [ kept ])

        expect "the timer is gone" (clock.Set = 0)

        let released =
            storedEvents store
            |> List.filter (fun event ->
                match event with
                | SeatEvent.ReservationReleased _ -> true
                | _ -> false)
            |> List.length

        expect "once" (released = 1)
        clock.Advance 10000L

        // A second reaction of the same name, as a process started again with no memory: it is delivered every record again.
        let second = openLapse clock store wake
        clock.Advance 120000L
        expect "it has nothing to do" (second.Model.Unconfirmed.IsEmpty && (storedEvents store).Length = 4)

        // The desk has not read the release. Its refusal is not final until it has, and then the seat is not held after all.
        tell dover (User "cal") (reserve "1A" "cal")
        expect (sprintf "asked too soon: %A" (outcomeOf dover)) (outcomeOf dover = Some CommandOutcome.Moved)
        tell dover (User "cal") (reserve "1A" "cal")
        expect (sprintf "the seat is sold again: %A" (outcomeOf dover)) (isStored (outcomeOf dover)))
]
