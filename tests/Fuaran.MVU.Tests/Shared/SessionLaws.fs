// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 Diametrical Ltd

/// The session log's laws (Phase 649, DECISIONS.md D28), host-neutral: one list, run under Expecto on .NET and
/// under Node. A replay performs nothing and reads no clock and still reproduces the model, its ids and its times;
/// a withheld value and a secret are searched for in the log's bytes; the log is a Core op-stream, verified,
/// snapshotted and compacted by Core's own functions; a restore sends an idempotent effect again and answers the
/// rest as interrupted. The .NET-only cases (the reference direction, the platform's HMAC, a file) are
/// `dotnetCases`, in `Program.fs`'s host.
module Fuaran.MVU.Tests.SessionLaws

open System
open System.Collections.Generic
open Fuaran.Core
open Fuaran.MVU
open Fuaran.MVU.Session
open Fuaran.MVU.Tests.Check

type Msg =
    | Add of text: string
    | Saved of id: string
    | Pinged of n: int
    | Interrupted of what: string
    | Cancelled
    | Watch of on: bool
    | Tick of n: int

type Effect =
    | Save of id: string * text: string
    | Ping of n: int
    | Note of text: string

type Resource = | Ticker

type Model = {
    Notes: (string * string * int64) list
    Saved: string list
    Pings: int list
    Interrupted: string list
    Cancelled: int
    Watching: bool
    Ticks: int list
}

let private empty = {
    Notes = []
    Saved = []
    Pings = []
    Interrupted = []
    Cancelled = 0
    Watching = false
    Ticks = []
}

/// A component that mints an id and reads the time on every note, emits two call-shaped effects and a signal per
/// note, and holds a resource while it watches.
let journal: Component<unit, Model, Msg, Effect, Resource, Model> = {
    Init = fun () -> empty, []
    Update =
        fun stamp msg model ->
            match msg with
            | Add text ->
                let id = Stamp.freshId 0 stamp

                {
                    model with
                        Notes = model.Notes @ [ id, text, stamp.At ]
                },
                [ Do(Save(id, text)); Do(Ping(List.length model.Notes)); Do(Note text) ]
            | Saved id ->
                {
                    model with
                        Saved = model.Saved @ [ id ]
                },
                []
            | Pinged n ->
                {
                    model with
                        Pings = model.Pings @ [ n ]
                },
                []
            | Interrupted what ->
                {
                    model with
                        Interrupted = model.Interrupted @ [ what ]
                },
                []
            | Cancelled ->
                {
                    model with
                        Cancelled = model.Cancelled + 1
                },
                []
            | Watch on -> { model with Watching = on }, []
            | Tick n ->
                {
                    model with
                        Ticks = model.Ticks @ [ n ]
                },
                []
    Resources =
        fun model ->
            if model.Watching then
                Map.ofList [ ResourceKey.named "ticker" "main", Ticker ]
            else
                Map.empty
    View = id
}

let codec: MessageCodec<Msg> = {
    Fields =
        fun msg ->
            match msg with
            | Add text -> [ "case", "add"; "text", text ]
            | Saved id -> [ "case", "saved"; "id", id ]
            | Pinged n -> [ "case", "pinged"; "n", string n ]
            | Interrupted what -> [ "case", "interrupted"; "what", what ]
            | Cancelled -> [ "case", "cancelled" ]
            | Watch on -> [ "case", "watch"; "on", (if on then "1" else "0") ]
            | Tick n -> [ "case", "tick"; "n", string n ]
    Read =
        fun fields ->
            let f = Map.ofList fields

            let get k =
                Map.tryFind k f |> Option.defaultValue ""

            match get "case" with
            | "add" -> Ok(Add(get "text"))
            | "saved" -> Ok(Saved(get "id"))
            | "pinged" -> Ok(Pinged(int (get "n")))
            | "interrupted" -> Ok(Interrupted(get "what"))
            | "cancelled" -> Ok Cancelled
            | "watch" -> Ok(Watch(get "on" = "1"))
            | "tick" -> Ok(Tick(int (get "n")))
            | other -> Error("not a message: " + other)
}

/// The message kind every scripted answer and event is handed over as, and the one each kind declares.
[<Literal>]
let Replied = "reply"

let private kind (id: string) (shape: Shape) : EffectKind = {
    Id = id
    Shape = shape
    Classes = Set.empty
    Determinism = Set.empty
    Answers = FirstParty
    Replies = [ Replied ]
}

let kinds = [
    kind "save" Shape.Call
    kind "ping" Shape.Call
    kind "note" Shape.Signal
    kind "ticker" Shape.Stream
]

let describe (effect: Effect) : Invocation =
    match effect with
    | Save(id, text) -> {
        Kind = "save"
        Args = Some(id + ":" + text)
        Destination = Local
      }
    | Ping n -> {
        Kind = "ping"
        Args = Some(string n)
        Destination = Local
      }
    | Note text -> {
        Kind = "note"
        Args = Some text
        Destination = Local
      }

let private tickerInvocation: Invocation = {
    Kind = "ticker"
    Args = None
    Destination = Local
}

/// The interpreter a replay is handed: it describes an effect and fails if anything is ever performed or started.
let failing: Interpreter<Msg, Effect, Resource> =
    Interpreter.create
        kinds
        (fun effect -> {
            Invocation = describe effect
            Perform = fun _ -> failwith "a replay asked an effect to be performed"
        })
        (fun _ _ -> {
            Invocation = tickerInvocation
            Start = fun _ -> failwith "a replay asked a resource to start"
        })

/// A live host: a scripted interpreter that holds every reply until the test answers it, the resources it started
/// and the emitters it was handed.
type Live() =
    let performed = ResizeArray<Effect>()
    let placements = ResizeArray<Placement * Effect>()
    let outstanding = ResizeArray<Effect * (Msg -> unit)>()
    let started = ResizeArray<ResourceKey>()
    let emitters = ResizeArray<Msg -> unit>()

    let interpreter =
        let scripted =
            Interpreter.create
                kinds
                (fun effect -> {
                    Invocation = describe effect
                    Perform =
                        fun placement ->
                            performed.Add effect
                            placements.Add((placement, effect))

                            match effect with
                            | Note _ -> Signal ignore
                            | _ -> Reply(fun deliver -> outstanding.Add((effect, deliver Replied)))
                })
                (fun key _ -> {
                    Invocation = tickerInvocation
                    Start =
                        fun emit ->
                            started.Add key
                            emitters.Add(emit Replied)

                            { new IDisposable with
                                member _.Dispose() = ()
                            }
                })

        {
            scripted with
                Refused =
                    fun refusal ->
                        match refusal with
                        | Refusal.Cancelled -> Some Cancelled
                        | _ -> None
        }

    member _.Interpreter: Interpreter<Msg, Effect, Resource> = interpreter

    member _.Performed = List.ofSeq performed

    /// Every effect performed with the placement it was handed, in order.
    member _.Placements = List.ofSeq placements
    member _.Started = List.ofSeq started

    /// Answer the outstanding reply for `effect` with `msg`.
    member _.Answer(effect: Effect, msg: Msg) =
        match Seq.tryFindIndex (fun (e, _) -> e = effect) outstanding with
        | Some i ->
            let _, deliver = outstanding.[i]
            outstanding.RemoveAt i
            deliver msg
        | None -> failwithf "no outstanding reply for %A" effect

    member _.Emit(msg: Msg) = emitters.[emitters.Count - 1] msg

/// A note whose text starts with `ask` needs approval unless a grant is presented; a note `deny` is refused.
let decide: Decide<Effect, Resource> =
    fun proposal ->
        let notes =
            proposal.Effects
            |> List.choose (fun (_, e) ->
                match e with
                | Note t -> Some t
                | _ -> None)

        if notes |> List.contains "deny" then
            Deny "notes of deny are refused"
        elif notes |> List.exists (fun t -> t.StartsWith "ask") && proposal.Grant.IsNone then
            NeedsApproval
        else
            Allow

let key: CommitmentKey =
    match CommitmentKey.OfBytes(Array.init 32 (fun i -> byte (i * 7 + 3))) with
    | Ok k -> k
    | Error e -> failwith e

let otherKey: CommitmentKey =
    match CommitmentKey.OfBytes(Array.init 32 (fun i -> byte (255 - i))) with
    | Ok k -> k
    | Error e -> failwith e

let options: SessionOptions<Msg> = SessionOptions.create "journal" "1.0" codec key

let private openSession (opts: SessionOptions<Msg>) (store: Store) : Session<Msg> =
    match Session.Open(opts, store) with
    | Ok s -> s
    | Error e -> failwith e

/// A host over a clock that counts from 1000 in steps of 10, root seed 42, the test's decision, and the sink.
let hostFor (record: StepRecord<Msg> -> unit) : Host<Model, Msg, Effect, Resource, Model> =
    let mutable now = 1000L

    let clock () =
        now <- now + 10L
        now

    {
        Host.create decide clock 42UL ignore with
            Record = record
    }

/// A started runtime over a live host, recording into a new session over `store` under `opts`.
let start (opts: SessionOptions<Msg>) (store: Store) =
    let live = Live()
    let session = openSession opts store
    let host = hostFor session.Record
    let runtime = Runtime(journal, live.Interpreter, host, ())
    runtime.Start()
    runtime, session, live

let records (session: Session<Msg>) : OpRecord<Entry> list =
    match session.Records with
    | Ok r -> r
    | Error e -> failwith e

/// The log's bytes as Core's JSONL writes them.
let bytesOf (rs: OpRecord<Entry> list) : string = Jsonl.write LogStream.witness rs

let private noReveal: WithheldField -> string option = fun _ -> None

/// An expectation that names what it saw.
let private same (expect: string -> bool -> unit) (label: string) (actual: 'a) (expected: 'a) =
    expect (sprintf "%s: got %A" label actual) (actual = expected)

let private replayed (opts: SessionOptions<Msg>) reveal rs =
    Log.replay journal () failing opts reveal rs

let private contains (needle: string) (haystack: string) =
    haystack.IndexOf(needle, StringComparison.Ordinal) >= 0

let private steps (rs: OpRecord<Entry> list) =
    rs
    |> List.choose (fun r ->
        match r.Op with
        | Entry.Step e -> Some e
        | Entry.Lost _ -> None)

/// A session with notes, answers, a refusal, an approval and a resource event.
let private busy (opts: SessionOptions<Msg>) (store: Store) =
    let runtime, session, live = start opts store
    runtime.Dispatch(Add "first", User "alice") |> ignore
    runtime.Dispatch(Add "second", Agent("model", "7", "helper")) |> ignore

    let saveId =
        match runtime.Model.Notes with
        | (id, _, _) :: _ -> id
        | [] -> ""

    live.Answer(Save(saveId, "first"), Saved saveId)
    live.Answer(Ping 0, Pinged 0)
    runtime.Dispatch(Add "deny", User "alice") |> ignore
    runtime.Dispatch(Add "ask-once", User "alice") |> ignore
    let parked = runtime.Parked.Head

    runtime.Approve(Grant.mint parked.Id parked.Proposal (User "bob") 999_999L 1)
    |> ignore

    runtime.Dispatch(Watch true, User "alice") |> ignore
    live.Emit(Tick 5)
    runtime, session, live

/// Count for `budget` what `store` holds and what is appended to it: each step recorded as parked, under its author.
let private counting (budget: ApprovalBudget) (store: Store) : Store =
    let note (record: OpRecord<Entry>) =
        match record.Op with
        | Entry.Step({ Outcome = EntryOutcome.Parked _ } as step) ->
            budget.Asked(step.Author, step.Stamp.Sequence, step.Stamp.At)
        | _ -> ()

    match store.Records() with
    | Ok held -> List.iter note held
    | Error e -> failwith e

    {
        store with
            Append =
                fun record ->
                    store.Append record
                    note record
    }

/// The canonical text of an entry's items.
let private textOf (items: string list) : string =
    "{\"f\":[" + (items |> List.map Jsonl.quote |> String.concat ",") + "]}"

/// A committed step's canonical text, from the items of its source, its message and its boot.
let private stepText (source: string list) (message: string list) (boot: string list) : string =
    [ "step"; "1000"; "1"; String.replicate 16 "0"; "user"; "alice"; ""; "" ]
    @ source
    @ [ "" ]
    @ message
    @ boot
    @ [ "committed"; "none" ]
    |> textOf

/// Apply one resumed boot that settles `settled` to a fold that holds `parked` parked.
let private settling (parked: (int64 * int) list) (settled: Settled list) =
    let witness = Log.witness journal () failing options noReveal

    let boot =
        Entry.Step {
            Stamp = {
                At = 2_000L
                Sequence = 1_000_000L
                Seed = 1UL
            }
            Author = Host
            Source = EntrySource.Boot
            Cause = None
            Message = []
            Boot = Some(EntryBoot.Resumed settled)
            Outcome = EntryOutcome.Committed
            Grant = None
        }

    witness.Apply boot {
        Log.initial journal () with
            Parked = Map.ofList parked
    }

let cases: Case list = [
    case
        "t1: a replay under an interpreter that fails if asked to perform, and no clock, reproduces the model, its ids and its times"
    <| fun expect ->
        let runtime, session, _ = busy options (Store.inMemory ())

        match replayed options noReveal (records session) with
        | Ok folded ->
            expect "the model" (folded.Model = runtime.Model)

            expect
                "the ids and times are in it"
                (runtime.Model.Notes
                 |> List.forall (fun (id, _, at) -> id.Length = 16 && at > 1000L))
        | Error(i, fault) -> expect (sprintf "the replay stopped at %d: %A" i fault) false

    case "t1: a withheld value is not in the log's bytes, and two equal withheld values do not record equally"
    <| fun expect ->
        let opts = {
            options with
                Disclose = fun path _ -> if path = Paths.message "text" then Withheld else Shown
        }

        let runtime, session, _ = start opts (Store.inMemory ())
        runtime.Dispatch(Add "private-note-31337", User "alice") |> ignore
        runtime.Dispatch(Add "private-note-31337", User "alice") |> ignore
        let rs = records session
        let bytes = bytesOf rs
        expect "the value is absent" (not (contains "private-note-31337" bytes))
        expect "its bare digest is absent" (not (contains (Hash.sha256Hex "private-note-31337") bytes))

        let commitments =
            steps rs
            |> List.collect (fun e ->
                e.Message
                |> List.choose (fun (path, r) ->
                    match r with
                    | Recorded.Committed c when path = "text" -> Some(e.Stamp.Sequence, c)
                    | _ -> None))

        expect "both are committed" (List.length commitments = 2)
        expect "the two commitments differ" (List.length (List.distinct (List.map snd commitments)) = 2)

        expect
            "each opens to the value under the host's key and not under another"
            (commitments
             |> List.forall (fun (sequence, c) ->
                 Commitment.opens key sequence (Paths.message "text") "private-note-31337" c
                 && not (Commitment.opens otherKey sequence (Paths.message "text") "private-note-31337" c)))

    case
        "t1: a value declared secret appears nowhere: not in the bytes, not in the vault, and the step is recorded as lost"
    <| fun expect ->
        let vault = ResizeArray<string>()

        let opts = {
            options with
                Disclose = fun _ value -> if value.StartsWith "tok-" then Secret else Shown
                OnWithheld = fun _ value -> vault.Add value
        }

        let runtime, session, _ = start opts (Store.inMemory ())
        runtime.Dispatch(Add "tok-5ecret-99", User "alice") |> ignore
        let rs = records session
        expect "the value is absent from the bytes" (not (contains "tok-5ecret-99" (bytesOf rs)))
        expect "the vault never saw it" (vault.Count = 0)

        expect
            "the step is lost, by its sequence"
            (rs |> List.exists (fun r -> r.Op = Entry.Lost(1L, LostReason.Secret)))

        match replayed opts noReveal rs with
        | Error(_, ReplayFault.Lost(1L, LostReason.Secret)) -> ()
        | other -> expect (sprintf "a replay past it stops at the lost step, not %A" other) false

    case "t1: a runtime with no sink attached writes nothing"
    <| fun expect ->
        let store = Store.inMemory ()
        let _session = openSession options store
        let live = Live()
        let host = hostFor ignore
        let runtime = Runtime(journal, live.Interpreter, host, ())
        runtime.Start()
        runtime.Dispatch(Add "kept nowhere", User "alice") |> ignore
        live.Answer(Ping 0, Pinged 0)
        expect "the runtime ran" (runtime.Model.Pings = [ 0 ])
        expect "the store holds nothing" (store.Records() = Ok [])

    case
        "t5: the disclosure function is handed every field: the message's, an answer's kind, a resource key, a reason and a grant's request"
    <| fun expect ->
        let seen = HashSet<string>()

        let opts = {
            options with
                Disclose =
                    fun path _ ->
                        seen.Add path |> ignore
                        Shown
        }

        busy opts (Store.inMemory ()) |> ignore

        for path in
            [
                Paths.message "case"
                Paths.message "text"
                Paths.message "id"
                Paths.answerKind
                Paths.resourceKey 0
                Paths.resourceKey 1
                Paths.reason
                Paths.grantRequest
            ] do
            expect (sprintf "%s was disclosed" path) (seen.Contains path)

    case "t5: a withheld field replays through the host's vault, and only to the value its commitment opens to"
    <| fun expect ->
        let vault = Dictionary<string, string>()

        let opts = {
            options with
                Disclose = fun path _ -> if path.StartsWith "msg/" then Withheld else Shown
                OnWithheld = fun field value -> vault.[field.Commitment] <- value
        }

        let runtime, session, _ = busy opts (Store.inMemory ())
        let rs = records session
        expect "the notes are absent" (not (contains "second" (bytesOf rs)))

        let fromVault (field: WithheldField) =
            match vault.TryGetValue field.Commitment with
            | true, v -> Some v
            | _ -> None

        match replayed opts fromVault rs with
        | Ok folded -> expect "the vault's replay reproduces the model" (folded.Model = runtime.Model)
        | Error(i, f) -> expect (sprintf "the vault's replay stopped at %d: %A" i f) false

        match replayed opts noReveal rs with
        | Error(_, ReplayFault.Withheld _) -> ()
        | other -> expect (sprintf "without the vault the replay stops at a withheld field, not %A" other) false

        match replayed opts (fun f -> fromVault f |> Option.map (fun v -> v + "!")) rs with
        | Error(_, ReplayFault.RevealMismatch _) -> ()
        | other -> expect (sprintf "a wrong reveal is refused, not %A" other) false

    case "t2: every decision and every grant is recorded, and a replay replays them without deciding"
    <| fun expect ->
        let runtime, session, _ = busy options (Store.inMemory ())
        let es = steps (records session)

        expect
            "the denied step is recorded refused"
            (es
             |> List.exists (fun e ->
                 e.Message |> List.contains ("text", Recorded.Clear "deny")
                 && (match e.Outcome with
                     | EntryOutcome.Refused _ -> true
                     | _ -> false)))

        let asked =
            es
            |> List.filter (fun e -> e.Message |> List.contains ("text", Recorded.Clear "ask-once"))

        expect
            "the step needing approval is recorded parked, then committed with its grant"
            (match asked with
             | [ first; second ] ->
                 first.Outcome = EntryOutcome.Parked 1
                 && first.Grant.IsNone
                 && second.Outcome = EntryOutcome.Committed
                 && (match second.Grant with
                     | Some g -> g.Parked = 1 && g.Approver = User "bob" && g.ExpiresAt = 999_999L
                     | None -> false)
             | _ -> false)

        // The replay has no decision to consult: the witness takes none.
        match replayed options noReveal (records session) with
        | Ok folded ->
            expect "the replay reproduces the model" (folded.Model = runtime.Model)
            expect "nothing is left parked" (folded.Parked.IsEmpty)
        | Error(i, f) -> expect (sprintf "stopped at %d: %A" i f) false

    case
        "t3: the log is a Core op-stream: verified by Core, each record attributed by the principal's mapping, tampering detected"
    <| fun expect ->
        let text = Text.StringBuilder()

        let store =
            Store.lines options.HashFn (fun line -> text.Append line |> ignore) (fun () -> string text)

        let _, session, _ = busy options store
        let rs = records session
        expect "Core verifies the chain" (LogStream.verify options.HashFn rs)
        expect "the head is the last record's hash" (session.Head = (List.last rs).Hash)

        let authors =
            rs
            |> List.map (fun r ->
                match r.Op with
                | Entry.Step e -> Principal.toActor "journal" "1.0" e.Author = r.Actor
                | Entry.Lost _ -> false)

        expect "every actor is its author's mapping" (List.forall id authors)

        expect
            "an agent's step carries the agent's actor"
            (rs
             |> List.exists (fun r -> r.Actor = Fuaran.Core.Actor.Agent("model", "7", "agent:helper")))

        let tampered =
            rs
            |> List.mapi (fun i r ->
                if i = 1 then
                    {
                        r with
                            Actor = Fuaran.Core.Actor.Human "user:mallory"
                    }
                else
                    r)

        expect "a re-attributed record breaks the chain" (not (LogStream.verify options.HashFn tampered))

        match Jsonl.readVerified (LogStream.create options.HashFn) (string text) with
        | Ok read -> expect "the lines read back as the same records" (read = rs)
        | Error f -> expect (StreamLoadFault.toString f) false

    case "t3: the entry's canonical form reads back exactly, and refuses anything left over"
    <| fun expect ->
        let _, session, _ = busy options (Store.inMemory ())

        for r in records session do
            let text = EntryCodec.encode r.Op
            expect (sprintf "record %d reads back" r.Seq) (EntryCodec.decode text = Ok r.Op)

        expect
            "a trailing item is refused"
            (match EntryCodec.decode "{\"f\":[\"lost\",\"3\",\"secret\",\"x\"]}" with
             | Error _ -> true
             | Ok _ -> false)

    case "t3: snapshots and compaction are Core's: a compacted log replays from its snapshot to the same model"
    <| fun expect ->
        let runtime, session, _ = busy options (Store.inMemory ())
        let rs = records session
        let stream = Log.stream journal () failing options noReveal
        let encodeState (_: Folded<Model, Effect>) = "null"

        match
            Compacted.compactAt SnapshotMode.ChainOnly stream encodeState (fun _ -> None) (Log.initial journal ()) rs 5
        with
        | Error f -> expect (sprintf "compaction refused: %A" f) false
        | Ok compacted ->
            expect "Core verifies the compacted log" (Compacted.verify stream encodeState compacted)
            expect "the tail is what is left" (List.length compacted.Tail = List.length rs - 5)

            match Compacted.replayFrom stream.Witness compacted with
            | Ok folded -> expect "the snapshot and the tail reproduce the model" (folded.Model = runtime.Model)
            | Error f -> expect (sprintf "replay from the snapshot refused: %A" f) false

    case
        "t4: restore sends an idempotent effect again under the same key, answers the rest as interrupted, lists the resources again, and continues the log"
    <| fun expect ->
        let store = Store.inMemory ()
        let runtime, session, live = start options store
        runtime.Dispatch(Watch true, User "alice") |> ignore
        runtime.Dispatch(Add "x", User "alice") |> ignore
        let xId, _, _ = List.head runtime.Model.Notes
        expect "before: the save, the ping and the note were performed" (List.length live.Performed = 3)

        // The session stops with both replies outstanding. A new process folds the log and restores.
        match replayed options noReveal (records session) with
        | Error(i, f) -> expect (sprintf "stopped at %d: %A" i f) false
        | Ok folded ->
            expect
                "two effects are outstanding"
                (Map.toList folded.Outstanding |> List.map snd = [ Save(xId, "x"); Ping 0 ])

            let idempotent =
                match Log.declareIdempotent failing [ "save" ] with
                | Ok ids -> ids
                | Error e -> failwithf "%A" e

            let restoreOptions: RestoreOptions<Msg, Effect> = {
                Idempotent = idempotent
                Interrupted =
                    fun effect ->
                        match effect with
                        | Ping n -> Some(Interrupted("ping " + string n))
                        | _ -> Some(Interrupted "other")
            }

            let live2 = Live()
            let resumedSession = openSession options store
            let host = hostFor ignore

            let restored =
                Log.restore journal () live2.Interpreter host restoreOptions resumedSession folded

            restored.Start()
            expect "the save is sent again, the same value under the same key" (live2.Performed = [ Save(xId, "x") ])
            expect "the ping is answered as interrupted" (restored.Model.Interrupted = [ "ping 0" ])
            expect "the resource is listed and started again" (live2.Started = [ ResourceKey.named "ticker" "main" ])
            expect "the sequence continues past the log's last" (restored.Sequence = folded.Last + 1L)

            live2.Answer(Save(xId, "x"), Saved xId)
            restored.Dispatch(Add "y", User "alice") |> ignore
            let yId, _, _ = List.last restored.Model.Notes
            expect "an id minted after the restore is fresh" (yId <> xId)
            live2.Answer(Ping 1, Pinged 1)
            live2.Answer(Save(yId, "y"), Saved yId)
            let all = records resumedSession
            expect "the log continues as one chain" (LogStream.verify options.HashFn all)

            match replayed options noReveal all with
            | Ok again ->
                expect
                    "the whole log, the restore included, replays to the restored model"
                    (again.Model = restored.Model)

                expect "nothing is outstanding once everything was answered" again.Outstanding.IsEmpty
            | Error(i, f) -> expect (sprintf "the whole log stopped at %d: %A" i f) false

    case
        "t4: an effect sent again on restore is handed the placement it was first emitted under, its answer names it, and a restore of the restored log keeps it (Phase 789)"
    <| fun expect ->
        let store = Store.inMemory ()
        let runtime, session, live = start options store
        runtime.Dispatch(Add "x", User "alice") |> ignore
        let xId, _, _ = List.head runtime.Model.Notes

        let placedFirst =
            live.Placements |> List.find (fun (_, e) -> e = Save(xId, "x")) |> fst

        let idempotent =
            match Log.declareIdempotent failing [ "save" ] with
            | Ok ids -> ids
            | Error e -> failwithf "%A" e

        let restoreOptions: RestoreOptions<Msg, Effect> = {
            Idempotent = idempotent
            Interrupted = fun _ -> Some(Interrupted "other")
        }

        let key (p: Placement) = p.Sequence, p.Position

        /// Fold the store's whole log and restore it into a fresh live host, started.
        let restore () =
            match replayed options noReveal (records (openSession options store)) with
            | Error(i, f) -> failwithf "stopped at %d: %A" i f
            | Ok folded ->
                let again = Live()

                let restored =
                    Log.restore
                        journal
                        ()
                        again.Interpreter
                        (hostFor ignore)
                        restoreOptions
                        (openSession options store)
                        folded

                restored.Start()
                folded, again, restored

        let folded1, live2, restored1 = restore ()

        expect
            "the save is outstanding under the placement it was first handed"
            (folded1.Outstanding.ContainsKey(key placedFirst))

        expect "the restore boots past the log" (restored1.Sequence > placedFirst.Sequence)

        same expect "the save sent again is handed its first placement" live2.Placements [ placedFirst, Save(xId, "x") ]

        // The restored process stops before the save is answered; a second restore folds the longer log.
        let folded2, live3, restored2 = restore ()

        expect
            "the save is still outstanding under its first placement, and under no other"
            (folded2.Outstanding
             |> Map.filter (fun _ e -> e = Save(xId, "x"))
             |> Map.toList
             |> List.map fst = [ key placedFirst ])

        same expect "the second restore hands it the same placement" live3.Placements [ placedFirst, Save(xId, "x") ]

        live3.Answer(Save(xId, "x"), Saved xId)

        let answered =
            records (openSession options store)
            |> steps
            |> List.choose (fun e ->
                match e.Source with
                | EntrySource.Answer(_, effect) -> Some(effect, e.Cause)
                | _ -> None)

        same expect "the answer names the first placement" answered [ placedFirst.Position, Some placedFirst.Sequence ]

        match replayed options noReveal (records (openSession options store)) with
        | Ok folded3 ->
            expect "answered, it is outstanding no more" (not (folded3.Outstanding.ContainsKey(key placedFirst)))
            expect "the whole log replays to the twice-restored model" (folded3.Model = restored2.Model)
        | Error(i, f) -> expect (sprintf "the whole log stopped at %d: %A" i f) false

    case "t4: a step left parked when the session stopped is cancelled on restore, and the component is told"
    <| fun expect ->
        let store = Store.inMemory ()
        let runtime, session, _ = start options store
        runtime.Dispatch(Add "ask-later", User "alice") |> ignore
        expect "parked" (runtime.Parked.Length = 1)

        match replayed options noReveal (records session) with
        | Error(i, f) -> expect (sprintf "stopped at %d: %A" i f) false
        | Ok folded ->
            expect "the log holds it parked" (folded.Parked = Map.ofList [ 1L, 1 ])

            let restoreOptions: RestoreOptions<Msg, Effect> = {
                Idempotent = Set.empty
                Interrupted = fun _ -> None
            }

            let live2 = Live()
            let resumed = openSession options store
            let host = hostFor ignore

            let restored =
                Log.restore journal () live2.Interpreter host restoreOptions resumed folded

            restored.Start()
            expect "the component was told" (restored.Model.Cancelled = 1)
            expect "nothing is parked" restored.Parked.IsEmpty

            match replayed options noReveal (records resumed) with
            | Ok again ->
                expect "the log replays to the restored model" (again.Model = restored.Model && again.Parked.IsEmpty)
            | Error(i, f) -> expect (sprintf "stopped at %d: %A" i f) false

    case
        "t4: an idempotency declaration is checked against the registration: a kind not registered, or not call-shaped, is refused"
    <| fun expect ->
        expect "save is declarable" (Log.declareIdempotent failing [ "save" ] = Ok(set [ "save" ]))

        expect
            "a signal and an unknown kind are refused, by name"
            (Log.declareIdempotent failing [ "save"; "note"; "nope" ] = Error [ "note"; "nope" ])

    case "t5: the commitment's HMAC-SHA-256 meets RFC 4231, and a short key is refused"
    <| fun expect ->
        let ascii (s: string) = s |> Seq.map byte |> Array.ofSeq
        let mac k m = Hmac.hex (Hmac.sha256 k m)

        expect
            "test case 1"
            (mac (Array.create 20 0x0buy) (ascii "Hi There") = "b0344c61d8db38535ca8afceaf0bf12b881dc200c9833da726e9376c2e32cff7")

        expect
            "test case 2"
            (mac (ascii "Jefe") (ascii "what do ya want for nothing?") = "5bdcc146bf60754e6a042426089575c75a003f089d2739839dec58b964ec3843")

        expect
            "test case 6 (a key longer than the block)"
            (mac (Array.create 131 0xaauy) (ascii "Test Using Larger Than Block-Size Key - Hash Key First") = "60e431591ee0b67f0d8a26aacbf5b77f8e0bc6213728c5140546040f0ee37f54")

        expect
            "a key shorter than 32 bytes is refused"
            (match CommitmentKey.OfBytes(Array.create 31 1uy) with
             | Error _ -> true
             | Ok _ -> false)

        expect "the key prints nothing of itself" (not (contains "3" (string key)))

    case "t5: a commitment opens only as `take` wrote it, compared as bytes (Phase 778)"
    <| fun expect ->
        let path = Paths.message "text"
        let c = Commitment.take key 7L path "value"

        let flip (i: int) =
            let swapped = if c.[i] = '0' then '1' else '0'
            c.Substring(0, i) + string swapped + c.Substring(i + 1)

        expect "its own commitment opens" (Commitment.opens key 7L path "value" c)
        expect "another value does not" (not (Commitment.opens key 7L path "other" c))
        expect "another sequence does not" (not (Commitment.opens key 8L path "value" c))

        for i in [ 0; 31; 63 ] do
            expect
                (sprintf "one character changed at %d does not" i)
                (not (Commitment.opens key 7L path "value" (flip i)))

        for presented in
            [
                c.ToUpperInvariant()
                c.Substring 1
                c + "0"
                ""
                String.replicate 64 "g"
                null
            ] do
            expect
                (sprintf "a malformed commitment %A does not" presented)
                (not (Commitment.opens key 7L path "value" presented))

    case "Phase 960: a session restored from its log holds the approval count it had, and goes on counting from it"
    <| fun expect ->
        let helper = Agent("model", "7", "helper")
        let other = Agent("model", "7", "other")

        let limitOf principal =
            if principal = helper then
                Some(ApprovalLimit.PerSession 3)
            elif principal = other then
                Some(ApprovalLimit.PerSpan(2, 1_000L))
            else
                None

        // Every field withheld: what the count is read from passes no disclosure.
        let vault = Dictionary<string, string>()

        let opts = {
            options with
                Disclose = fun _ _ -> Withheld
                OnWithheld = fun field value -> vault.[field.Commitment] <- value
        }

        let reveal (field: WithheldField) =
            match vault.TryGetValue field.Commitment with
            | true, value -> Some value
            | _ -> None

        let durable = Store.inMemory ()
        let budget = ApprovalBudget limitOf
        let session = openSession opts (counting budget durable)
        // Attached to the host as well as counted at the store: each step is noted twice and counted once.
        let runtime =
            Runtime(journal, Live().Interpreter, budget.Attach(hostFor session.Record), ())

        runtime.Start()
        runtime.Dispatch(Add "ask-1", helper) |> ignore
        runtime.Dispatch(Add "plain", helper) |> ignore
        runtime.Dispatch(Add "ask-2", other) |> ignore
        runtime.Dispatch(Add "ask-3", helper) |> ignore
        runtime.Dispatch(Add "ask-4", User "alice") |> ignore
        runtime.Dispatch(Add "deny", helper) |> ignore
        // One of the three is answered before the session stops; the rest are still waiting.
        runtime.Reject runtime.Parked.Head.Id |> ignore

        let counts (b: ApprovalBudget) (at: int64) =
            [ helper; other; User "alice"; Host ] |> List.map (fun p -> b.Count(p, at))

        same expect "the count before the stop" (counts budget 1_100L) [ 2; 1; 1; 0 ]

        // A new process: a new budget over the same log, and a restore.
        let again = ApprovalBudget limitOf
        let store = counting again durable
        same expect "the count from the log alone" (counts again 1_100L) (counts budget 1_100L)

        same
            expect
            "and its times, for a span that has passed"
            (counts again 5_000L, (counts again 5_000L).[1])
            (counts budget 5_000L, 0)

        match replayed opts reveal (records session) with
        | Error(i, f) -> expect (sprintf "stopped at %d: %A" i f) false
        | Ok folded ->
            let resumed = openSession opts store

            let restored =
                Log.restore
                    journal
                    ()
                    (Live().Interpreter)
                    (again.Attach(hostFor ignore))
                    {
                        Idempotent = Set.empty
                        Interrupted = fun _ -> None
                    }
                    resumed
                    folded

            restored.Start()
            expect "the steps left waiting were cancelled" (restored.Model.Cancelled = 3)
            same expect "a step cancelled by the restore was still asked" (counts again 1_100L) [ 2; 1; 1; 0 ]

            restored.Dispatch(Add "ask-5", helper) |> ignore
            expect "the one ask left parks" (restored.Parked.Length = 1)
            restored.Dispatch(Add "ask-6", helper) |> ignore

            expect
                "the next is denied: the restore handed out no fresh budget"
                (restored.Parked.Length = 1
                 && List.last restored.Refusals = Denied Gate.ApprovalBudgetSpent)

            // A third process reads the log the restore continued.
            let third = ApprovalBudget limitOf
            counting third durable |> ignore
            same expect "the whole log, the restore included, gives the count" (counts third 1_100L) [ 3; 1; 1; 0 ]

            match replayed opts reveal (records resumed) with
            | Ok folded ->
                expect "and it replays, the denial with it, to the restored model" (folded.Model = restored.Model)
            | Error(i, f) -> expect (sprintf "the whole log stopped at %d: %A" i f) false

    case "a list's count below zero, or above what the entry has left, is refused at once, and the refusal names it"
    <| fun expect ->
        let none = [ "0" ]
        let answered = [ "resumed"; "1"; "cancelled"; "1"; "some" ]

        for n in [ -1; -100; Int32.MinValue; 1_000; Int32.MaxValue ] do
            let count = string n

            for where, text in
                [
                    "the message's fields", stepText [ "external" ] [ count ] [ "none" ]
                    "a resource key's segments", stepText [ "resource"; count ] none [ "none" ]
                    "a boot's settlements", stepText [ "boot" ] none [ "resumed"; count ]
                    "a settlement's answer", stepText [ "boot" ] none (answered @ [ count ])
                ] do
                match EntryCodec.decode text with
                | Ok _ -> expect (sprintf "%s: a count of %s is refused" where count) false
                | Error e ->
                    expect (sprintf "%s: the refusal names the count %s, and is %A" where count e) (contains count e)

        expect
            "the same text with a true count is read"
            (match EntryCodec.decode (stepText [ "external" ] [ "1"; "p"; "="; "v" ] [ "none" ]) with
             | Ok(Entry.Step e) -> e.Message = [ "p", Recorded.Clear "v" ]
             | _ -> false)

    case "an entry of 20,000 fields, key segments or settlements decodes in bounded stack space"
    <| fun expect ->
        let many = 20_000
        let count = string many

        let fields = [
            for i in 1..many do
                "p" + string i
                "="
                "v"
        ]

        for what, text in
            [
                "fields", stepText [ "external" ] (count :: fields) [ "none" ]
                "key segments",
                stepText
                    ("resource" :: count :: List.collect (fun _ -> [ "="; "k" ]) [ 1..many ]
                     @ [ "0" ]) [ "0" ] [ "none" ]
                "settlements",
                stepText
                    [ "boot" ]
                    [ "0" ]
                    ("resumed"
                     :: count
                     :: List.collect (fun i -> [ "cancelled"; string i; "none" ]) [ 1..many ])
                "an answer's fields",
                stepText [ "boot" ] [ "0" ] ([ "resumed"; "1"; "cancelled"; "1"; "some"; count ] @ fields)
            ] do
            expect
                (sprintf "%d %s read back to the same text" many what)
                ((EntryCodec.decode text |> Result.map EntryCodec.encode) = Ok text)

    case
        "a resumed boot that cancels a step the log does not hold as parked is refused, and so is its second cancelling"
    <| fun expect ->
        let cancelled sequence = Settled.Cancelled(sequence, None)

        let refused label sequence result =
            match result with
            | Error(ReplayFault.NotParked s) -> expect (sprintf "%s: the refusal names %d" label s) (s = sequence)
            | Error other -> expect (sprintf "%s: refused as not parked, and not as %A" label other) false
            | Ok _ -> expect (sprintf "%s: refused" label) false

        refused "nothing parked" 7L (settling [] [ cancelled 7L ])
        refused "another parked" 7L (settling [ 1L, 1 ] [ cancelled 7L ])
        refused "cancelled twice" 1L (settling [ 1L, 1; 2L, 2 ] [ cancelled 1L; cancelled 1L ])

        refused
            "and before its answer is read"
            7L
            (settling [] [ Settled.Cancelled(7L, Some [ "case", Recorded.Clear "no such message" ]) ])

        match settling [ 1L, 1; 2L, 2 ] [ cancelled 1L ] with
        | Ok folded -> expect "a parked step is cancelled, and it alone" (folded.Parked = Map.ofList [ 2L, 2 ])
        | Error f -> expect (sprintf "a parked step is cancelled, and not refused as %A" f) false

    case "a resumed boot that settles 20,000 steps replays in bounded stack space"
    <| fun expect ->
        let parked = [ for i in 1..20_000 -> int64 i, i ]

        match settling parked (parked |> List.map (fun (s, _) -> Settled.Cancelled(s, None))) with
        | Ok folded -> expect "every one is settled" folded.Parked.IsEmpty
        | Error f -> expect (sprintf "refused as %A" f) false

    case "an entry of every form is written as it always was, byte for byte"
    <| fun expect ->
        // The texts below are stored, and not computed here. A record hashes its text, so a byte that moves breaks every
        // log written before it moved.
        let stamp = {
            At = -5L
            Sequence = 3L
            Seed = 0x0123456789ABCDEFUL
        }

        let plain = {
            Stamp = stamp
            Author = User "alice"
            Source = EntrySource.External
            Cause = None
            Message = []
            Boot = None
            Outcome = EntryOutcome.Committed
            Grant = None
        }

        for name, entry, text in
            [
                "nothing to spell",
                Entry.Step plain,
                "{\"f\":[\"step\",\"-5\",\"3\",\"0123456789abcdef\",\"user\",\"alice\",\"\",\"\",\"external\",\"\",\"0\",\"none\",\"committed\",\"none\"]}"
                "every character that is escaped, and some that are not",
                Entry.Step {
                    plain with
                        Author = Agent("model \"7\"", "", "a\\b")
                        Source = EntrySource.Answer(Recorded.Clear "save", 2)
                        Cause = Some 9L
                        Message = [
                            "", Recorded.Clear ""
                            "text", Recorded.Clear "\u0000\b\t\n\u000b\f\r\u001f\u007f\u2028/\"\\caf\u00e9 \U0001F600"
                            "\"", Recorded.Committed "00ff"
                        ]
                },
                "{\"f\":[\"step\",\"-5\",\"3\",\"0123456789abcdef\",\"agent\",\"model \\\"7\\\"\",\"\",\"a\\\\b\",\"answer\",\"=\",\"save\",\"2\",\"9\",\"3\",\"\",\"=\",\"\",\"text\",\"=\",\"\\u0000\\u0008\\u0009\\u000a\\u000b\\u000c\\u000d\\u001f\u007f\u2028/\\\"\\\\caf\u00e9 \U0001F600\",\"\\\"\",\"#\",\"00ff\",\"none\",\"committed\",\"none\"]}"
                "a resource's event, parked",
                Entry.Step {
                    plain with
                        Author = Foreign "feed"
                        Source = EntrySource.Resource([ Recorded.Clear "ticker"; Recorded.Committed "ab" ], -2)
                        Outcome = EntryOutcome.Parked 4
                },
                "{\"f\":[\"step\",\"-5\",\"3\",\"0123456789abcdef\",\"foreign\",\"feed\",\"\",\"\",\"resource\",\"2\",\"=\",\"ticker\",\"#\",\"ab\",\"-2\",\"\",\"0\",\"none\",\"parked\",\"4\",\"none\"]}"
                "a boot, and what a restore settled",
                Entry.Step {
                    plain with
                        Author = Host
                        Source = EntrySource.Boot
                        Boot =
                            Some(
                                EntryBoot.Resumed [
                                    Settled.Resent(1L, 0)
                                    Settled.Interrupted(2L, 1, None)
                                    Settled.Cancelled(3L, Some [ "case", Recorded.Clear "cancelled" ])
                                ]
                            )
                },
                "{\"f\":[\"step\",\"-5\",\"3\",\"0123456789abcdef\",\"host\",\"\",\"\",\"\",\"boot\",\"\",\"0\",\"resumed\",\"3\",\"resent\",\"1\",\"0\",\"interrupted\",\"2\",\"1\",\"none\",\"cancelled\",\"3\",\"some\",\"1\",\"case\",\"=\",\"cancelled\",\"committed\",\"none\"]}"
                "the runtime's own, refused under a grant",
                Entry.Step {
                    plain with
                        Author = Host
                        Source = EntrySource.Runtime
                        Boot = Some EntryBoot.Init
                        Outcome = EntryOutcome.Refused(Recorded.Clear "denied: \"no\"")
                        Grant =
                            Some {
                                Parked = 1
                                Request = Recorded.Committed "cd"
                                Approver = User "bob"
                                ExpiresAt = 5000L
                                Generation = 2
                            }
                },
                "{\"f\":[\"step\",\"-5\",\"3\",\"0123456789abcdef\",\"host\",\"\",\"\",\"\",\"runtime\",\"\",\"0\",\"init\",\"refused\",\"=\",\"denied: \\\"no\\\"\",\"grant\",\"1\",\"#\",\"cd\",\"user\",\"bob\",\"\",\"\",\"5000\",\"2\"]}"
                "a step not recorded", Entry.Lost(7L, LostReason.Secret), "{\"f\":[\"lost\",\"7\",\"secret\"]}"
            ] do
            same expect name (EntryCodec.encode entry) text
            same expect (name + ", read back") (EntryCodec.decode text) (Ok entry)

        let long =
            Entry.Step {
                plain with
                    Message = [
                        for i in 1..5_000 ->
                            sprintf "path/%d" i,
                            (if i % 2 = 0 then
                                 Recorded.Clear(sprintf "a \"value\" %d\n" i)
                             else
                                 Recorded.Committed(string i))
                    ]
            }

        let text = EntryCodec.encode long

        same
            expect
            "5,000 fields, by length and digest"
            (text.Length, Hash.sha256Hex text)
            (157_896, "feb347fa6ddb4d04d794c5bb176b746ecf36e8ff92a98843263b2d23d671757c")

        expect "and read back" (EntryCodec.decode text = Ok long)

    case "a commitment is the one it always was, whatever the length of its key, and a key serves any number of them"
    <| fun expect ->
        // The commitments below are stored, and not computed here. A log holds them, and a vault is keyed by them.
        let keyOf (length: int) =
            match CommitmentKey.OfBytes(Array.init length (fun i -> byte (i * 5 + 1))) with
            | Ok key -> key
            | Error e -> failwith e

        for length, short, long in
            [
                32,
                "c286466d1046c83783f5ac80f13e9d142cf28f4fdee271f705196bfb4451e80d",
                "50cc77b3edee9d130847220245f220b94d87e208415b8d570aebef77e7da2ce0"
                63,
                "ea55fc67a40b7cde097098a50c8de94115e8265002a716e807f017a4c7c8420f",
                "22d4b77b103ef95987d0448976d844cc4de49583d63316e53830af98985f9314"
                64,
                "bffe770ae7ca0b11b61c36f909db04a843058983c7528d8e77ee45d3fa14acef",
                "59aca125acd8ac67a9a5cbebf27d98f5670d7dc37434047e2437a4ad5a854d35"
                65,
                "5aeaca402a1da7a92bca3fb1fe32fb2d178fc51e0d789a0feec755454bb6b3fe",
                "97756068ea55676040e7af1144de8af1b5e38d20aada71206aa40168f8344e08"
                200,
                "e4d9d136e912a4b0097f302f070f09031f27ad05c4a4fa344aceffac2505a6ab",
                "5893417acd5afa6358e8db4585278135f2a5ae2e8cbe88c4eee6bd41435f83c5"
            ] do
            let key = keyOf length
            let value = String.replicate 100 "caf\u00e9 "

            // Twice each, in turn: one commitment leaves nothing behind that the next would read.
            for round in 1..2 do
                same expect (sprintf "%d bytes, round %d" length round) (Commitment.take key 7L "msg/a" "") short
                same expect (sprintf "%d bytes, long, round %d" length round) (Commitment.take key -1L "" value) long

                expect
                    "it opens"
                    (Commitment.opens key 7L "msg/a" "" short
                     && Commitment.opens key -1L "" value long)

                expect "and the other does not" (not (Commitment.opens key 7L "msg/a" "" long))

        let bytes = Array.init 32 (fun i -> byte (i * 5 + 1))

        match CommitmentKey.OfBytes bytes with
        | Error e -> expect e false
        | Ok key ->
            let before = Commitment.take key 1L "p" "v"
            Array.fill bytes 0 32 0uy
            same expect "the host's array is its own again once the key is made" (Commitment.take key 1L "p" "v") before
            let printed = sprintf "%A %O" key key

            same
                expect
                "and the key prints nothing"
                printed
                "CommitmentKey(held by the host) CommitmentKey(held by the host)"

    case
        "a replay reads a kind registered twice as the first registered, so an effect of it is owed an answer or is not"
    <| fun expect ->
        let runtime, session, _ = start options (Store.inMemory ())
        runtime.Dispatch(Add "x", User "alice") |> ignore

        let owed (registered: EffectKind list) =
            let interpreter = { failing with Kinds = registered }

            match Log.replay journal () interpreter options noReveal (records session) with
            | Ok folded -> folded.Outstanding |> Map.toList |> List.map snd
            | Error(_, fault) -> failwithf "%A" fault

        let id = (List.head runtime.Model.Notes) |> fun (id, _, _) -> id
        let save, ping, note = Save(id, "x"), Ping 0, Note "x"
        let twice = [ kind "save" Shape.Signal; kind "ping" Shape.Call; kind "note" Shape.Call ]
        same expect "as registered" (owed kinds) [ save; ping ]
        same expect "registered again behind" (owed (kinds @ twice)) [ save; ping ]
        same expect "and before" (owed (twice @ kinds)) [ ping; note ]
        same expect "and not at all" (owed []) []

    case "a session of 3,000 steps under commitments ends at the head it always did, and replays"
    <| fun expect ->
        let vault = Dictionary<string, string>()

        let opts = {
            options with
                Disclose = fun _ path -> if path = Paths.message "text" then Withheld else Shown
                OnWithheld = fun field value -> vault.[field.Commitment] <- value
        }

        let counter: Component<unit, int, Msg, Effect, Resource, int> =
            Component.plain
                (fun () -> 0, [])
                (fun msg count ->
                    (match msg with
                     | Add text -> count + text.Length
                     | _ -> count),
                    [])
                (fun _ -> Map.empty)
                id

        let session = openSession opts (Store.inMemory ())
        let mutable now = 0L

        let host = {
            Host.create
                Decide.allowAll
                (fun () ->
                    now <- now + 1L
                    now)
                7UL
                ignore with
                Record = session.Record
        }

        let runtime = Runtime(counter, failing, host, ())
        runtime.Start()

        for i in 1..3_000 do
            runtime.Dispatch(Add(sprintf "note %d" i), User "alice") |> ignore

        same
            expect
            "the records and the head"
            (session.Count, session.Head)
            (3_001, "67130c93eac85542ad321606ef6c3d126fbad4db919bf2061eadb7312e9ba89c")

        match Log.replay counter () failing opts (fun field -> Some vault.[field.Commitment]) (records session) with
        | Ok folded -> same expect "the replayed model" folded.Model runtime.Model
        | Error(i, fault) -> expect (sprintf "stopped at %d: %A" i fault) false
]

#if !FABLE_COMPILER
/// The .NET-only cases: what reflection and the platform can check, and a file.
let dotnetCases: Case list = [
    case "t1: Fuaran.MVU references no session code: a host without a sink takes none"
    <| fun expect ->
        let runtimeAssembly = typedefof<Runtime<_, _, _, _, _, _>>.Assembly

        expect
            "Fuaran.MVU does not reference Fuaran.MVU.Session"
            (runtimeAssembly.GetReferencedAssemblies()
             |> Array.forall (fun a -> a.Name <> "Fuaran.MVU.Session"))

        expect
            "and the session package is a separate assembly that references Fuaran.MVU"
            (typedefof<Session<_>>.Assembly <> runtimeAssembly
             && (typedefof<Session<_>>.Assembly.GetReferencedAssemblies()
                 |> Array.exists (fun a -> a.Name = "Fuaran.MVU")))

    case "t5: the commitment's HMAC agrees with the platform's HMAC-SHA-256"
    <| fun expect ->
        let rand = System.Random 649

        for n in [ 0; 1; 55; 64; 65; 200 ] do
            let k = Array.zeroCreate<byte> (32 + n)
            let m = Array.zeroCreate<byte> (n * 3)
            rand.NextBytes k
            rand.NextBytes m
            use platform = new System.Security.Cryptography.HMACSHA256(k)
            expect (sprintf "length %d" n) (Hmac.sha256 k m = platform.ComputeHash m)

    // .NET only: a thread's culture is .NET's, and Fable's integers have one spelling.
    case "an entry's integers are written and read the same whatever the thread's culture"
    <| fun expect ->
        let entry =
            Entry.Step {
                Stamp = { At = -5L; Sequence = 3L; Seed = 9UL }
                Author = Host
                Source = EntrySource.Resource([ Recorded.Clear "ticker" ], -2)
                Cause = Some -7L
                Message = [ "n", Recorded.Clear "1" ]
                Boot = None
                Outcome = EntryOutcome.Parked -4
                Grant = None
            }

        let text = EntryCodec.encode entry
        let before = Globalization.CultureInfo.CurrentCulture

        try
            // The minus sign of most cultures that have one of their own, which .NET reads a hyphen for; the marked
            // hyphens of the Arabic and the Hebrew cultures, and a sign of nobody's, for which it does not.
            for sign in [ "\u2212"; "\u061c-"; "\u200e-"; "~" ] do
                let culture =
                    Globalization.CultureInfo.InvariantCulture.Clone() :?> Globalization.CultureInfo

                culture.NumberFormat.NegativeSign <- sign
                Globalization.CultureInfo.CurrentCulture <- culture
                expect (sprintf "%A is in force" sign) ((-5L).ToString() = sign + "5")
                expect (sprintf "under %A the text is the one written before" sign) (EntryCodec.encode entry = text)
                let read = EntryCodec.decode text
                expect (sprintf "under %A it reads back, and not as %A" sign read) (read = Ok entry)

                expect
                    (sprintf "%A is no sign of a canonical integer" sign)
                    (Result.isError (EntryCodec.decode (text.Replace("\"-5\"", "\"" + sign + "5\""))))
        finally
            Globalization.CultureInfo.CurrentCulture <- before

    case "t3: the line store persists to a file on .NET and reads back verified"
    <| fun expect ->
        let path =
            IO.Path.Combine(IO.Path.GetTempPath(), sprintf "fuaran-mvu-session-%d.jsonl" (System.Random().Next()))

        try
            let store = Store.file options.HashFn path
            let runtime, session, _ = start options store
            runtime.Dispatch(Add "on disk", User "alice") |> ignore
            let fromFile = Store.file options.HashFn path

            match fromFile.Records() with
            | Ok rs ->
                expect "the file holds the log" (rs = records session && not rs.IsEmpty)

                match replayed options noReveal rs with
                | Ok folded -> expect "and replays to the model" (folded.Model = runtime.Model)
                | Error(i, f) -> expect (sprintf "stopped at %d: %A" i f) false
            | Error e -> expect e false
        finally
            if IO.File.Exists path then
                IO.File.Delete path

    case "an entry is written into one text: writing it allocates a few times its length, and no text for each string"
    <| fun expect ->
        // .NET only: what is counted is the bytes the codec allocates, which Node does not report.
        let entry =
            Entry.Step {
                Stamp = { At = 1L; Sequence = 1L; Seed = 1UL }
                Author = Host
                Source = EntrySource.Runtime
                Cause = None
                Message = [ for i in 1..5_000 -> string i, Recorded.Clear "\"" ]
                Boot = None
                Outcome = EntryOutcome.Committed
                Grant = None
            }

        let length = int64 (EntryCodec.encode entry).Length
        let before = GC.GetAllocatedBytesForCurrentThread()
        EntryCodec.encode entry |> ignore
        let allocated = GC.GetAllocatedBytesForCurrentThread() - before

        // Two bytes to a character, once in the builder and once in the text it answers, and room for both to grow.
        expect (sprintf "%d characters allocate %d bytes" length allocated) (allocated < 6L * length)

    case "a key's two pads are made with the key: a commitment under it allocates none of them"
    <| fun expect ->
        // .NET only, as above. The same commitment is taken by hand, from the key's bytes and with `Hmac.sha256`, which
        // makes the pads anew.
        let bytes = Array.init 32 (fun i -> byte (i * 5 + 1))

        match CommitmentKey.OfBytes bytes with
        | Error e -> expect e false
        | Ok key ->
            let byHand () =
                Hash.canonicalFields [ Commitment.tag; string 7L; "msg/a"; "v" ]
                |> Hash.utf8Bytes
                |> Hmac.sha256 bytes
                |> Hmac.hex

            let allocatedBy (take: unit -> string) =
                take () |> ignore
                let before = GC.GetAllocatedBytesForCurrentThread()

                for _ in 1..100 do
                    take () |> ignore

                (GC.GetAllocatedBytesForCurrentThread() - before) / 100L

            let underKey () = Commitment.take key 7L "msg/a" "v"
            same expect "they are one commitment" (underKey ()) (byHand ())
            let held, anew = allocatedBy underKey, allocatedBy byHand
            expect (sprintf "%d bytes under the key, and %d by hand" held anew) (held + 192L <= anew)
]
#endif
