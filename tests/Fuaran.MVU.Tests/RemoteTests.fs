// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 Diametrical Ltd

/// The remote session's laws (DECISIONS.md D36, D54): one case per requirement of the package, run under each way the
/// session keeps one thread at a time inside it, then the laws of the queue that is the default. Each is over the
/// shipped session and runtime. .NET only: the threads are .NET's.
module Fuaran.MVU.Tests.RemoteTests

open System
open System.Collections.Concurrent
open System.Reflection
open System.Threading
open Fuaran.MVU
open Fuaran.MVU.Remote
open Fuaran.MVU.Tests.Check

type private Msg = Add of int

/// The host's event: a button pressed, how much it adds, how many times, and a principal the client put on the wire.
type private Event = {
    Button: string
    Amount: int
    Times: int
    Claimed: Principal option
}

type private View = { Total: int; Buttons: string list }

/// The model: a record, so a boot that changes nothing leaves the same instance and the runtime paints once.
type private Model = { Count: int }

let private counter: Component<unit, Model, Msg, unit, unit, View> =
    Component.plain
        (fun () -> { Count = 0 }, [])
        (fun (Add n) model -> { Count = model.Count + n }, [])
        (fun _ -> Map.empty)
        (fun model -> {
            Total = model.Count
            Buttons = [ "add" ]
        })

let private interpreter: Interpreter<Msg, unit, unit> =
    Interpreter.create [] (fun () -> failwith "the counter performs nothing") (fun _ _ -> failwith "no resources")

/// The resolver: an event on a button the view last sent shows means `Times` additions; any other is rejected.
let private resolve (view: View) (event: Event) : Result<Msg list, string> =
    if List.contains event.Button view.Buttons then
        Ok(List.replicate event.Times (Add event.Amount))
    else
        Error("no button " + event.Button)

let private alice = User "alice"

/// What a call through the session's runtime answers, when nobody else is inside: it has answered when it returns.
let private answered (ask: (Result<'answer, exn> -> unit) -> unit) : 'answer =
    let told: Result<'answer, exn> option ref = ref None
    ask (fun answer -> told.Value <- Some answer)

    match told.Value with
    | Some(Ok answer) -> answer
    | Some(Error ex) -> raise ex
    | None -> failwith "the call had not answered when it returned"

/// The counter's runtime as the cases read it.
type private Seen(runtime: SessionRuntime<unit, Model, Msg, unit, unit, View>) =
    let state () = answered runtime.State
    member _.Model = (state ()).Model
    member _.Sequence = (state ()).Sequence
    member _.Log = (state ()).Log
    member _.IsTerminated = (state ()).IsTerminated

/// The threading choice the requirement cases run under, on the thread that runs them.
let private chosen =
    new ThreadLocal<Threads>(fun () -> (Remote.create resolve ignore (fun _ _ -> ()) ignore).Threads)

/// A session on a counter: every frame sent and every notice kept, and `OnSend` called after each frame is kept.
type private Rig = {
    Session: Session<Event, Msg, View, string>
    Runtime: Seen
    Sent: ResizeArray<Frame<string>>
    Notices: ResizeArray<Notice<string>>
    mutable OnSend: Frame<string> -> unit
}

let private open'
    (channel: Channel)
    (connection: Principal option)
    (configure: Remote<Event, Msg, View, string> -> Remote<Event, Msg, View, string>)
    : Result<Rig, Refusal> =
    let sent = ResizeArray<Frame<string>>()
    let notices = ResizeArray<Notice<string>>()
    let onSend: (Frame<string> -> unit) ref = ref ignore

    let remote =
        Remote.create
            resolve
            (fun view -> sprintf "B%d" view.Total)
            (fun before after -> sprintf "P%d>%d" before.Total after.Total)
            (fun frame ->
                sent.Add frame
                onSend.Value frame)
        |> fun r -> {
            r with
                Notify = notices.Add
                Threads = chosen.Value
        }
        |> configure

    match Session.Open(channel, connection, remote) with
    | Error refusal -> Error refusal
    | Ok session ->
        let host: Host<Model, Msg, unit, unit, View> =
            Host.create Decide.allowAll (fun () -> 0L) 7UL ignore

        let runtime = session.Run(counter, interpreter, host, ())

        let rig = {
            Session = session
            Runtime = Seen runtime
            Sent = sent
            Notices = notices
            OnSend = ignore
        }

        onSend.Value <- fun frame -> rig.OnSend frame
        Ok rig

let private rigWith (configure: Remote<Event, Msg, View, string> -> Remote<Event, Msg, View, string>) : Rig =
    match open' (Channel.named "counter") (Some alice) configure with
    | Ok rig -> rig
    | Error refusal -> failwithf "the session was refused: %A" refusal

let private rig () = rigWith id

let private press (sequence: int64) (applied: int64) (event: Event) : Call<Event> = {
    Sequence = sequence
    Applied = applied
    Request = Request.Event event
}

let private add: Event = {
    Button = "add"
    Amount = 1
    Times = 1
    Claimed = None
}

/// The authors of every step the runtime decided after its boot.
let private authors (runtime: Seen) : Principal list =
    runtime.Log
    |> List.choose (fun record ->
        match record.Of with
        | Step envelope -> Some envelope.Author
        | BootStep _ -> None)

let private refusals (sent: Frame<string> seq) : (int64 * Refusal) list = [
    for frame in sent do
        match frame with
        | Frame.Refused(sequence, refusal) -> sequence, refusal
        | _ -> ()
]

let private effectIds (sent: Frame<string> seq) : int64 list = [
    for frame in sent do
        match frame with
        | Frame.Effect(id, _) -> id
        | _ -> ()
]

/// Whether `t` is the message type, or a list, an option or an envelope of it.
let rec private carriesMessage (t: Type) : bool =
    t = typeof<Msg>
    || (t.IsGenericType
        && [
            typedefof<Msg list>
            typedefof<Msg option>
            typedefof<Envelope<Msg>>
            typedefof<Call<Msg>>
            typedefof<Request<Msg>>
           ]
           |> List.contains (t.GetGenericTypeDefinition())
        && t.GetGenericArguments() |> Array.exists carriesMessage)

let private requirements: Case list = [
    case
        "requirement 1: a message has no way in: the session takes events only, and a rejected event dispatches nothing"
    <| fun expect ->
        let members =
            typeof<Session<Event, Msg, View, string>>
                .GetMembers(BindingFlags.Public ||| BindingFlags.Instance ||| BindingFlags.Static)

        for m in members do
            let parameters =
                match m with
                | :? MethodBase as mb -> mb.GetParameters() |> Array.map _.ParameterType
                | _ -> [||]

            for p in parameters do
                expect $"the public member {m.Name} takes {p.Name}, which carries a message" (not (carriesMessage p))

        let r = rig ()
        r.Session.Receive(press 1L 1L { add with Button = "delete" })
        expect "the rejected event dispatched nothing" (r.Runtime.Sequence = 0L && r.Runtime.Model.Count = 0)

        expect
            "the client is told the event was rejected"
            (refusals r.Sent = [ 1L, Refusal.Rejected "no button delete" ])

        r.Session.Receive(press 2L 1L add)
        expect "a resolved event dispatches its message" (r.Runtime.Model.Count = 1)

    case
        "requirement 2: a principal placed on the wire is ignored; every message carries the connection's"
        (fun expect ->
            let r = rig ()
            r.Session.Receive(press 1L 1L { add with Claimed = Some Host })

            r.Session.Receive(
                press 2L 2L {
                    add with
                        Claimed = Some(Agent("m", "1", "a"))
                }
            )

            expect "both events were dispatched" (r.Runtime.Model.Count = 2)
            expect $"the authors are {authors r.Runtime}" (authors r.Runtime = [ alice; alice ])
            expect "the session stamps the connection's principal" (r.Session.Principal = alice))

    case "requirement 2: an anonymous connection is refused unless the channel admits it" (fun expect ->
        match open' (Channel.named "counter") None id with
        | Error refusal -> expect "refused as anonymous" (refusal = Refusal.Anonymous)
        | Ok _ -> expect "a channel that admits no anonymous connection opened one" false

        let guest = Foreign "anonymous"

        match open' (Channel.named "counter" |> Channel.admitAnonymous guest) None id with
        | Error refusal -> expect $"an admitting channel refused: {refusal}" false
        | Ok r ->
            r.Session.Receive(press 1L 1L add)
            expect "the anonymous connection's message carries the channel's principal" (authors r.Runtime = [ guest ]))

    case "requirement 3: a repeated and a lower sequence number are refused, and the refusal is typed" (fun expect ->
        let r = rig ()
        r.Session.Receive(press 0L 1L add)
        r.Session.Receive(press 1L 1L add)
        r.Session.Receive(press 1L 2L add)
        r.Session.Receive(press 3L 2L add)
        r.Session.Receive(press 2L 3L add)
        expect $"only calls 1 and 3 were dispatched: the total is {r.Runtime.Model.Count}" (r.Runtime.Model.Count = 2)
        expect "the last accepted is 3" (r.Session.Sequence = 3L)

        expect
            $"the refusals are {refusals r.Sent}"
            (refusals r.Sent = [
                0L, Refusal.OutOfSequence 0L
                1L, Refusal.OutOfSequence 1L
                2L, Refusal.OutOfSequence 3L
            ]))

    case "requirement 4: a resync resends the view frames after the one applied, or a baseline, and never an effect"
    <| fun expect ->
        let r = rigWith (fun remote -> { remote with History = 2 })
        r.Session.Effect "focus" |> ignore
        r.Session.Receive(press 1L 1L add)
        r.Session.Receive(press 2L 2L add)
        r.Session.Receive(press 3L 3L add)
        expect "four view frames were sent" (r.Session.Frame = 4L)
        r.Sent.Clear()

        r.Session.Receive(
            {
                Sequence = 4L
                Applied = 2L
                Request = Request.Resync
            }
        )

        expect
            $"from frame 2, frames 3 and 4 are resent: {List.ofSeq r.Sent}"
            (List.ofSeq r.Sent = [ Frame.Patch(3L, "P1>2"); Frame.Patch(4L, "P2>3") ])

        r.Sent.Clear()

        r.Session.Receive(
            {
                Sequence = 5L
                Applied = 1L
                Request = Request.Resync
            }
        )

        expect
            $"from frame 1, which is no longer held, a baseline: {List.ofSeq r.Sent}"
            (List.ofSeq r.Sent = [ Frame.Baseline(4L, "B3") ])

        r.Sent.Clear()

        r.Session.Receive(
            {
                Sequence = 6L
                Applied = 4L
                Request = Request.Resync
            }
        )

        expect "from the current frame, nothing" (r.Sent.Count = 0)
        expect "the effect is still awaiting its acknowledgement" (List.map fst r.Session.Pending = [ 1L ])

    case
        "requirement 4: an effect is delivered once and retired when acknowledged; one never acknowledged is not delivered twice"
    <| fun expect ->
        let r = rig ()
        let first = r.Session.Effect "focus"
        let second = r.Session.Effect "scroll"

        r.Session.Receive(
            {
                Sequence = 1L
                Applied = 1L
                Request = Request.Acknowledge [ first ]
            }
        )

        r.Session.Receive(
            {
                Sequence = 2L
                Applied = 0L
                Request = Request.Resync
            }
        )

        r.Session.Receive(press 3L 1L add)

        r.Session.Receive(
            {
                Sequence = 4L
                Applied = 0L
                Request = Request.Resync
            }
        )

        r.Session.Receive(
            {
                Sequence = 5L
                Applied = 1L
                Request = Request.Acknowledge [ first ]
            }
        )

        expect $"each effect was sent once: {effectIds r.Sent}" (effectIds r.Sent = [ first; second ])
        expect "the unacknowledged effect still awaits" (r.Session.Pending = [ second, "scroll" ])
        r.Session.Close()

        expect
            $"the notices are {List.ofSeq r.Notices}"
            (List.ofSeq r.Notices = [ Notice.Acknowledged(first, "focus"); Notice.Unacknowledged(second, "scroll") ])

        expect "nothing awaits after the close" r.Session.Pending.IsEmpty
        expect "the runtime terminated with the session" r.Runtime.IsTerminated
        r.Session.Receive(press 6L 1L add)
        expect "a call after the close is refused" (refusals r.Sent = [ 6L, Refusal.Closed ])

        let bounded = rigWith (fun remote -> { remote with Pending = 1 })
        let older = bounded.Session.Effect "focus"
        bounded.Session.Effect "scroll" |> ignore

        expect
            "beyond the bound the oldest is retired, unacknowledged"
            (List.ofSeq bounded.Notices = [ Notice.Unacknowledged(older, "focus") ])

    case "requirement 5: the event call is marked as never batched" (fun expect ->
        expect
            "the call is `event`, called once"
            (Channel.event.Id = "event" && Channel.event.Shape = MethodShape.Call)

        expect "the event call is alone" Channel.event.Alone
        expect "the stream is `frames`" (Channel.frames.Id = "frames" && Channel.frames.Shape = MethodShape.Stream)
        expect "the channel is one call and one stream" (Channel.methods = [ Channel.event; Channel.frames ]))

    case "requirement 6: the inbound queue is the kernel's fixed ring; a full ring refuses, and the client is told"
    <| fun expect ->
        let r = rigWith (fun remote -> { remote with Capacity = 1 })
        expect "the ring holds one" (r.Session.Capacity = 1)
        let reentered = ref false

        // A call that arrives while the runtime drains is queued: the frame sent from the drain's render calls in again.
        r.OnSend <-
            fun frame ->
                match frame with
                | Frame.Patch _ when not reentered.Value ->
                    reentered.Value <- true
                    r.Session.Receive(press 2L 2L { add with Times = 2; Amount = 10 })
                    expect "one message waits in the ring" (r.Session.Queued = 1)
                | _ -> ()

        r.Session.Receive(press 1L 1L add)
        expect "the call re-entered" reentered.Value
        expect $"the second message was refused: {refusals r.Sent}" (refusals r.Sent = [ 2L, Refusal.QueueFull 1 ])
        expect "the host was told too" (Seq.contains (Notice.Refused(2L, Refusal.QueueFull 1)) r.Notices)
        expect $"the accepted one was processed: the total is {r.Runtime.Model.Count}" (r.Runtime.Model.Count = 11)
]

/// The requirement cases again, under another threading choice.
let private requirementsUnder (threads: Threads) : Case list =
    requirements
    |> List.map (fun c -> {
        Name = sprintf "%s [%A]" c.Name threads
        Run =
            fun () ->
                let before = chosen.Value
                chosen.Value <- threads

                try
                    c.Run()
                finally
                    chosen.Value <- before
    })

// ---- The crew: a session many threads deliver to, which reports an overlap itself ----

/// Who is inside the session and its runtime. Every function of the host's and of the component's runs `Within` it; a
/// thread that finds another there is an overlap, whatever the step goes on to compute.
type private Occupancy() =
    let owner = ref 0
    let overlaps = ConcurrentQueue<string>()
    member _.Overlaps = List.ofSeq overlaps

    member _.Within (what: string) (run: unit -> 'result) : 'result =
        let me = Environment.CurrentManagedThreadId
        let inside = Interlocked.CompareExchange(&owner.contents, me, 0)

        if inside = 0 then
            try
                // Long enough inside for another thread to arrive.
                Thread.SpinWait 20
                run ()
            finally
                Volatile.Write(&owner.contents, 0)
        else
            if inside <> me then
                overlaps.Enqueue(sprintf "%s on thread %d while thread %d was inside" what me inside)

            run ()

/// A source and the number of its delivery.
type private Mark = string * int

type private Work =
    /// Note the mark.
    | Note of Mark
    /// Run the crew's `OnHold` inside the step.
    | Hold
    /// Perform the effect of this mark, whose answer is a note of it.
    | Ask of Mark
    /// Perform the effect and do it again when it answers, for ever.
    | Forever
    /// Start the resource of this name.
    | Listen of string
    /// A step whose record cannot be written.
    | Unwritable

type private Job =
    | Answer of Mark
    | Again

type private Diary = {
    Marks: Mark list
    Listening: string list
}

type private Crew = {
    Session: Session<Work, Work, Diary, string>
    Runtime: SessionRuntime<unit, Diary, Work, Job, string, Diary>
    Occupancy: Occupancy
    Sent: ConcurrentQueue<Frame<string>>
    Notices: ConcurrentQueue<Notice<string>>
    Reports: ConcurrentQueue<Report<Work, Job, string>>
    /// Each running resource's emitter, by name.
    Emitters: ConcurrentDictionary<string, Mark -> unit>
    /// What a `Hold` step does.
    OnHold: (unit -> unit) ref
    /// The marks noted so far, oldest first, read without a delivery.
    Noted: unit -> Mark list
    Terminated: ManualResetEventSlim
}

/// The longest a law waits for anything before it fails.
let private patience = TimeSpan.FromSeconds 20.0

let private arrives (signal: ManualResetEventSlim) = signal.Wait patience

let private until (holds: unit -> bool) = SpinWait.SpinUntil(holds, patience)

/// A thread of its own, never one the process waits for, and what it threw.
type private Worker = {
    Thread: Thread
    Thrown: exn option ref
}

let private started (run: unit -> unit) : Worker =
    let thrown: exn option ref = ref None

    let thread =
        Thread(
            ThreadStart(fun () ->
                try
                    run ()
                with ex ->
                    thrown.Value <- Some ex),
            IsBackground = true
        )

    thread.Start()
    { Thread = thread; Thrown = thrown }

/// Whether the worker ended in time and threw nothing.
let private ends (worker: Worker) =
    worker.Thread.Join patience && worker.Thrown.Value.IsNone

/// How an effect answers, given the crew's way to note its mark.
type private Performer = Mark -> (unit -> unit) -> unit

let private atOnce: Performer = fun _ answer -> answer ()

/// Run on a thread of the pool's. A throw there would end the process: it is dropped, and the law misses the delivery.
let private pooled (run: unit -> unit) =
    ThreadPool.UnsafeQueueUserWorkItem(
        (fun _ ->
            try
                run ()
            with _ ->
                ()),
        null
    )
    |> ignore

let private onThePool: Performer = fun _ answer -> pooled answer

let private crewWith
    (threads: Threads)
    (performer: Performer)
    (remoteOf: Remote<Work, Work, Diary, string> -> Remote<Work, Work, Diary, string>)
    (hostOf: Host<Diary, Work, Job, string, Diary> -> Host<Diary, Work, Job, string, Diary>)
    : Crew =
    let occupancy = Occupancy()
    let sent = ConcurrentQueue<Frame<string>>()
    let notices = ConcurrentQueue<Notice<string>>()
    let reports = ConcurrentQueue<Report<Work, Job, string>>()
    let emitters = ConcurrentDictionary<string, Mark -> unit>()
    let onHold: (unit -> unit) ref = ref ignore
    let noted: Mark list ref = ref []
    let terminated = new ManualResetEventSlim(false)

    let note mark diary =
        Volatile.Write(&noted.contents, mark :: diary.Marks)

        {
            diary with
                Marks = mark :: diary.Marks
        },
        []

    let crew: Component<unit, Diary, Work, Job, string, Diary> =
        Component.plain
            (fun () -> { Marks = []; Listening = [] }, [])
            (fun work diary ->
                occupancy.Within "update" (fun () ->
                    match work with
                    | Note mark -> note mark diary
                    | Hold ->
                        onHold.Value()
                        diary, []
                    | Ask mark -> diary, [ Do(Answer mark) ]
                    | Forever -> diary, [ Do Again ]
                    | Listen name ->
                        {
                            diary with
                                Listening = name :: diary.Listening
                        },
                        []
                    | Unwritable -> diary, []))
            (fun diary ->
                Map.ofList [
                    for name in diary.Listening do
                        ResourceKey.constant name, name
                ])
            (fun diary -> occupancy.Within "view" (fun () -> diary))

    let kind: EffectKind = {
        Id = "work"
        Shape = Call
        Classes = Set.empty
        Determinism = Set.empty
        Answers = FirstParty
        Replies = [ "noted" ]
    }

    let invocation: Invocation = {
        Kind = "work"
        Args = None
        Destination = Destination.Local
    }

    let interpreter: Interpreter<Work, Job, string> =
        Interpreter.create
            [ kind ]
            (fun job -> {
                Invocation = invocation
                Perform =
                    fun _ ->
                        Reply(fun deliver ->
                            occupancy.Within "performer" (fun () ->
                                match job with
                                | Answer mark -> performer mark (fun () -> deliver "noted" (Note mark))
                                | Again -> deliver "noted" Forever))
            })
            (fun _ name -> {
                Invocation = invocation
                Start =
                    fun deliver ->
                        emitters.[name] <- fun mark -> deliver "noted" (Note mark)

                        { new IDisposable with
                            member _.Dispose() = ()
                        }
            })

    let remote =
        Remote.create
            (fun _ work -> occupancy.Within "resolve" (fun () -> Ok [ work ]))
            (fun _ -> "view")
            (fun _ _ -> "view")
            (fun frame -> occupancy.Within "send" (fun () -> sent.Enqueue frame))
        |> fun r ->
            {
                r with
                    Notify = fun notice -> occupancy.Within "notify" (fun () -> notices.Enqueue notice)
                    Threads = threads
                    Capacity = 1024
                    Pending = 1024
            }
            |> remoteOf

    let session =
        match Session.Open(Channel.named "crew", Some alice, remote) with
        | Ok session -> session
        | Error refusal -> failwithf "the session was refused: %A" refusal

    let host =
        {
            Host.create
                (fun _ -> occupancy.Within "decide" (fun () -> Allow))
                (fun () -> occupancy.Within "clock" (fun () -> 0L))
                7UL
                ignore with
                Report = fun report -> occupancy.Within "report" (fun () -> reports.Enqueue report)
                Record =
                    fun record ->
                        occupancy.Within "record" (fun () ->
                            match record.Of with
                            | Step envelope when envelope.Msg = Unwritable -> failwith "the store cannot write"
                            | _ -> ())
                OnTerminated = fun _ -> terminated.Set()
        }
        |> hostOf

    {
        Session = session
        Runtime = session.Run(crew, interpreter, host, ())
        Occupancy = occupancy
        Sent = sent
        Notices = notices
        Reports = reports
        Emitters = emitters
        OnHold = onHold
        Noted = fun () -> List.rev (Volatile.Read(&noted.contents))
        Terminated = terminated
    }

let private crew (threads: Threads) = crewWith threads atOnce id id

let private call (sequence: int64) (work: Work) : Call<Work> = {
    Sequence = sequence
    Applied = 0L
    Request = Request.Event work
}

/// Run `meanwhile` while another thread is held inside a step of the crew's, then let the step end. `inside` is run by
/// that thread, in the step, once `meanwhile` is done. Whether everything ended in time.
let private whileHeld (crew: Crew) (sequence: int64) (meanwhile: unit -> unit) (inside: unit -> unit) : bool =
    use entered = new ManualResetEventSlim(false)
    use release = new ManualResetEventSlim(false)

    crew.OnHold.Value <-
        fun () ->
            entered.Set()
            arrives release |> ignore
            inside ()

    let holder = started (fun () -> crew.Session.Receive(call sequence Hold))
    let held = arrives entered

    // On a thread of its own: one that waits for the step to end is a failure, never a hang.
    let other = started meanwhile
    let returned = ends other
    release.Set()
    ends holder && held && returned

/// A law over threads, twenty times, or until a round fails: each failure names its round.
let private rounds (body: (string -> bool -> unit) -> unit) (expect: string -> bool -> unit) =
    let mutable round = 1
    let failed = ref false

    while round <= 20 && not failed.Value do
        let current = round

        body (fun what holds ->
            if not holds then
                failed.Value <- true

            expect (sprintf "round %d: %s" current what) holds)

        round <- round + 1

let private noOverlap (expect: string -> bool -> unit) (crew: Crew) =
    match crew.Occupancy.Overlaps with
    | [] -> ()
    | overlaps -> expect $"{overlaps.Length} overlaps, the first: {overlaps.Head}" false

/// The choice the queue's laws run under.
let private queue = Threads.Queued

let private threw (crew: Crew) : string list = [
    for notice in crew.Notices do
        match notice with
        | Notice.Threw ex -> ex.Message
        | _ -> ()
]

let private threading: Case list = [
    case
        "threads: a checked session refuses a second thread inside it, admits re-entry, and a serialised one checks nothing"
    <| fun expect ->
        let entered (threads: Threads) : exn option * Rig =
            let r = rigWith (fun remote -> { remote with Threads = threads })
            let caught: exn option ref = ref None
            let once = ref false

            r.OnSend <-
                fun frame ->
                    match frame with
                    | Frame.Patch _ when not once.Value ->
                        once.Value <- true
                        // Re-entry on the thread already inside.
                        r.Session.Receive(
                            {
                                Sequence = 2L
                                Applied = 1L
                                Request = Request.Acknowledge []
                            }
                        )

                        let other =
                            Thread(
                                ThreadStart(fun () ->
                                    try
                                        r.Session.Receive(
                                            {
                                                Sequence = 3L
                                                Applied = 1L
                                                Request = Request.Acknowledge []
                                            }
                                        )
                                    with ex ->
                                        caught.Value <- Some ex)
                            )

                        other.Start()
                        other.Join()
                    | _ -> ()

            r.Session.Receive(press 1L 1L add)
            caught.Value, r

        match entered Threads.Checked with
        | Some(:? InvalidOperationException), r ->
            expect "the refused call changed nothing" (r.Session.Sequence = 2L)
            r.Session.Receive(press 4L 2L add)
            expect "the check is released when the call returns" (r.Runtime.Model.Count = 2)
        | other, _ -> expect $"a checked session admitted a second thread: {other}" false

        match entered Threads.Serialised with
        | None, r -> expect "a serialised session checks nothing" (r.Session.Sequence = 3L)
        | Some ex, _ -> expect $"a serialised session checked: {ex.Message}" false

    case
        "threads: a serialised session takes a second thread inside, and a checked one refuses it on every way in"
        (fun expect ->
            expect
            |> rounds (fun expect ->
                // The control for the laws below: the crew does see an overlap when there is one. An answer and an event
                // are the ways in that do not pass through a member of the session.
                let ways (crew: Crew) (answer: unit -> unit) : (string * (unit -> unit)) list = [
                    "a call", (fun () -> crew.Session.Receive(call 9L (Note("client", 1))))
                    "an answer", answer
                    "an event", (fun () -> crew.Emitters.["r"]("r", 1))
                    "a host's dispatch", (fun () -> crew.Runtime.Dispatch(Note("host", 1), Host, ignore))
                ]

                let attempt (threads: Threads) (way: int) =
                    let kept: (unit -> unit) ref = ref ignore
                    let crew = crewWith threads (fun _ answer -> kept.Value <- answer) id id
                    crew.Session.Receive(call 1L (Listen "r"))
                    crew.Session.Receive(call 2L (Ask("answer", 1)))
                    let name, enter = (ways crew kept.Value).[way]
                    let refused: exn option ref = ref None

                    let ended =
                        whileHeld
                            crew
                            3L
                            (fun () ->
                                try
                                    enter ()
                                with ex ->
                                    refused.Value <- Some ex)
                            ignore

                    expect $"{name} under {threads} ended" ended
                    crew, name, refused.Value

                for way in 0..3 do
                    let crew, name, _ = attempt Threads.Serialised way
                    expect $"{name} under Serialised overlaps" (not crew.Occupancy.Overlaps.IsEmpty)
                    let crew, name, refused = attempt Threads.Checked way

                    expect
                        $"{name} under Checked is refused: {refused}"
                        (match refused with
                         | Some(:? InvalidOperationException) -> true
                         | _ -> false)

                    noOverlap expect crew))

    case "queue: the default is the queue" (fun expect ->
        let remote = Remote.create resolve ignore (fun _ _ -> ()) ignore
        expect $"the default is {remote.Threads}" (remote.Threads = Threads.Queued))

    case
        "queue: calls, events, answers, effects, continuations and the host's calls on many threads never overlap inside"
    <| fun expect ->
        let each = 40
        let resources = [ "r1"; "r2"; "r3" ]

        expect
        |> rounds (fun expect ->
            let crew =
                crewWith queue onThePool id (fun host -> {
                    host with
                        // Two steps to a drain, and its continuation on a thread of the pool's.
                        Fuel = { host.Fuel with Drain = 2 }
                        Schedule = pooled
                })

            resources
            |> List.iteri (fun i name -> crew.Session.Receive(call (int64 (i + 1)) (Listen name)))

            let ids = ConcurrentQueue<int64>()

            let deliveries: (unit -> unit) list = [
                yield
                    fun () ->
                        for n in 1..each do
                            crew.Session.Receive(call (int64 (10 + 2 * n)) (Note("client", n)))
                            crew.Session.Receive(call (int64 (11 + 2 * n)) (Ask(sprintf "answer %d" n, 1)))
                for name in resources do
                    yield
                        fun () ->
                            for n in 1..each do
                                crew.Emitters.[name](name, n)
                yield
                    fun () ->
                        for n in 1..each do
                            crew.Runtime.Dispatch(Note("host", n), Host, ignore)
                for _ in 1..2 do
                    yield
                        fun () ->
                            for _ in 1..each do
                                ids.Enqueue(crew.Session.Effect "focus")
            ]

            use together = new Barrier(deliveries.Length)

            let threads =
                deliveries
                |> List.map (fun deliver ->
                    started (fun () ->
                        if together.SignalAndWait patience then
                            deliver ()))

            expect "every delivering thread ended" (threads |> List.forall ends)
            let expected = each * (2 + resources.Length + 1)
            expect "every delivery ran" (until (fun () -> crew.Noted().Length = expected))
            expect $"{crew.Noted().Length} of {expected} were noted" (crew.Noted().Length = expected)
            noOverlap expect crew
            expect $"nothing threw: {threw crew}" (threw crew).IsEmpty

            for source, marks in crew.Noted() |> List.groupBy fst do
                let numbers = List.map snd marks
                expect $"{source} kept its order: {numbers}" (numbers = List.sort numbers)

            let sent = effectIds crew.Sent

            expect
                "each effect has an id of its own, told to its caller"
                (List.sort (List.ofSeq ids) = [ 1L .. int64 (2 * each) ])

            expect "the ids rise in the order the frames were sent" (sent = [ 1L .. int64 (2 * each) ]))

    case "queue: a source is not overtaken by what it delivers later from the thread inside" (fun expect ->
        expect
        |> rounds (fun expect ->
            let crew = crew queue
            crew.Session.Receive(call 1L (Listen "r"))
            crew.Session.Receive(call 2L (Listen "s"))

            let ended =
                whileHeld crew 3L (fun () -> crew.Emitters.["r"]("r", 1)) (fun () ->
                    crew.Emitters.["r"]("r", 2)
                    crew.Emitters.["s"]("s", 1))

            expect "ended" ended
            // `s` has nothing waiting, so its event is re-entry and joins the drain that is open; `r` waits for its turn.
            expect $"noted {crew.Noted()}" (crew.Noted() = [ "s", 1; "r", 1; "r", 2 ])
            noOverlap expect crew))

    case "queue: a delivery made as the thread inside stops still runs" (fun expect ->
        expect
        |> rounds (fun expect ->
            let crew = crew queue
            crew.Session.Receive(call 1L (Listen "r"))
            let mutable lost = 0

            for turn in 1..200 do
                // The second delivery leaves once the first's last frame is sent, `turn` spins later: about when the
                // first thread finds the queue empty. Nothing is delivered afterwards that could run it instead.
                let before = crew.Session.Frame
                let goes = ref false

                let second =
                    started (fun () ->
                        while not (Volatile.Read(&goes.contents)) && crew.Session.Frame = before do
                            ()

                        Thread.SpinWait(turn % 50)
                        crew.Emitters.["r"]("r", turn))

                crew.Session.Receive(call (int64 (turn + 1)) (Note("client", turn)))
                Volatile.Write(&goes.contents, true)

                if not (ends second) || crew.Noted().Length <> 2 * turn then
                    lost <- lost + 1

            expect $"{lost} of 200 turns left a delivery waiting" (lost = 0)
            noOverlap expect crew))

    case "queue: an answer given at once joins the drain that asked, whatever waits: one frame" (fun expect ->
        for threads in [ Threads.Serialised; queue ] do
            let crew = crew threads
            crew.Session.Receive(call 1L (Ask("answer", 1)))
            expect $"{threads}: noted {crew.Noted()}" (crew.Noted() = [ "answer", 1 ])
            expect $"{threads}: a baseline and one patch: {crew.Session.Frame}" (crew.Session.Frame = 2L)

        expect
        |> rounds (fun expect ->
            let crew = crew queue
            crew.Session.Receive(call 1L (Listen "r"))
            let before = crew.Session.Frame

            // The step held asks nothing; the call behind it asks, and is answered at once with an event waiting.
            let ended =
                whileHeld
                    crew
                    2L
                    (fun () ->
                        crew.Session.Receive(call 3L (Ask("answer", 1)))
                        crew.Emitters.["r"]("r", 1))
                    ignore

            expect "ended" ended
            expect $"noted {crew.Noted()}" (crew.Noted() = [ "answer", 1; "r", 1 ])
            expect "one frame each for the step held, the call and the event" (crew.Session.Frame = before + 3L)))

    case "queue: client calls that wait are bounded, and the client is told how many were refused" (fun expect ->
        expect
        |> rounds (fun expect ->
            let crew = crewWith queue atOnce (fun remote -> { remote with Capacity = 2 }) id

            let ended =
                whileHeld
                    crew
                    1L
                    (fun () ->
                        for n in 2..9 do
                            crew.Session.Receive(call (int64 n) (Note("client", n))))
                    ignore

            expect "ended" ended
            expect $"two waited and ran: {crew.Noted()}" (crew.Noted() = [ "client", 2; "client", 3 ])

            expect
                $"one refusal, for calls 4 to 9: {refusals crew.Sent}"
                (refusals crew.Sent = [ 9L, Refusal.Overrun 6 ])

            expect "the host is told the same" (Seq.contains (Notice.Refused(9L, Refusal.Overrun 6)) crew.Notices)
            expect "a refused call's number is not spent" (crew.Session.Sequence = 3L)
            crew.Session.Receive(call 9L (Note("client", 9)))
            expect "and the call can be made again" (List.last (crew.Noted()) = ("client", 9))))

    case "queue: an answer and an event are never refused for waiting, however many client calls do" (fun expect ->
        expect
        |> rounds (fun expect ->
            let crew = crewWith queue atOnce (fun remote -> { remote with Capacity = 1 }) id
            crew.Session.Receive(call 1L (Listen "r"))

            let ended =
                whileHeld
                    crew
                    2L
                    (fun () ->
                        for n in 1..100 do
                            crew.Session.Receive(call (int64 (n + 2)) (Note("client", n)))
                            crew.Emitters.["r"]("r", n))
                    ignore

            expect "ended" ended

            expect
                "every event ran, in order"
                (crew.Noted() |> List.filter (fun (source, _) -> source = "r") = [ for n in 1..100 -> "r", n ])

            expect $"nothing was refused at acceptance: {List.ofSeq crew.Reports}" crew.Reports.IsEmpty))

    case "queue: a delivery that throws is told to the host, and what waits behind it runs" (fun expect ->
        expect
        |> rounds (fun expect ->
            let crew = crew queue
            crew.Session.Receive(call 1L (Listen "r"))
            let raised: exn option ref = ref None

            let ended =
                whileHeld
                    crew
                    2L
                    (fun () ->
                        try
                            crew.Session.Receive(call 3L Unwritable)
                            crew.Emitters.["r"]("r", 1)
                        with ex ->
                            raised.Value <- Some ex)
                    ignore

            expect "ended" ended
            expect $"the host is told once: {threw crew}" (threw crew = [ "the store cannot write" ])
            expect $"the thread that delivered it is not: {raised.Value}" raised.Value.IsNone
            expect $"the event behind it ran: {crew.Noted()}" (crew.Noted() = [ "r", 1 ])

            // The same for a delivery nobody else is inside for: who receives the throw does not turn on timing.
            crew.Session.Receive(call 4L Unwritable)
            expect "told again" (threw crew = List.replicate 2 "the store cannot write")
            crew.Session.Receive(call 5L (Note("client", 1)))
            expect "nobody is left inside: the next delivery runs" (List.last (crew.Noted()) = ("client", 1))
            noOverlap expect crew))

    case "queue: with no Notify of the host's, what was thrown is raised from the call that ran the queue, at its end"
    <| fun expect ->
        expect
        |> rounds (fun expect ->
            let silent: Remote<Work, Work, Diary, string> =
                Remote.create (fun _ work -> Ok [ work ]) (fun _ -> "") (fun _ _ -> "") ignore

            let withDefault =
                crewWith queue atOnce (fun remote -> { remote with Notify = silent.Notify }) id

            withDefault.Session.Receive(call 1L (Listen "r"))

            let raised =
                try
                    withDefault.Session.Receive(call 2L Unwritable)
                    None
                with ex ->
                    Some ex.Message

            expect $"raised: {raised}" (raised = Some "the store cannot write")
            use entered = new ManualResetEventSlim(false)
            use release = new ManualResetEventSlim(false)

            withDefault.OnHold.Value <-
                fun () ->
                    entered.Set()
                    arrives release |> ignore

            let together: exn option ref = ref None

            let holder =
                started (fun () ->
                    try
                        withDefault.Session.Receive(call 3L Hold)
                    with ex ->
                        together.Value <- Some ex)

            expect "held" (arrives entered)
            withDefault.Session.Receive(call 4L Unwritable)
            withDefault.Session.Receive(call 5L Unwritable)
            withDefault.Emitters.["r"]("r", 1)
            release.Set()
            expect "ended" (ends holder)
            expect "what waited ran first" (withDefault.Noted() = [ "r", 1 ])

            match together.Value with
            | Some(:? AggregateException as all) -> expect "both are raised" (all.InnerExceptions.Count = 2)
            | other -> expect $"both were raised from the call that ran the queue: {other}" false)

    case "queue: a close runs after what waited, and refuses or reports what came after it" (fun expect ->
        expect
        |> rounds (fun expect ->
            let crew = crew queue
            crew.Session.Receive(call 1L (Listen "r"))
            crew.Session.Receive(call 2L (Listen "s"))

            let ended =
                whileHeld
                    crew
                    3L
                    (fun () ->
                        crew.Session.Receive(call 4L (Note("client", 1)))
                        crew.Session.Close()
                        crew.Session.Receive(call 5L (Note("client", 2)))
                        crew.Emitters.["r"]("r", 1))
                    // On the thread inside, and after the close all the same.
                    (fun () ->
                        crew.Session.Receive(call 6L (Note("client", 3)))
                        crew.Emitters.["s"]("s", 1))

            expect "ended" ended
            expect $"what waited before it ran, and no more: {crew.Noted()}" (crew.Noted() = [ "client", 1 ])
            expect "the session is closed and its runtime ended" (crew.Session.IsClosed && crew.Terminated.IsSet)

            expect
                $"the calls after it are refused as closed: {refusals crew.Sent}"
                (refusals crew.Sent = [ 5L, Refusal.Closed; 6L, Refusal.Closed ])

            let unaccepted = [
                for report in crew.Reports do
                    match report with
                    | EnvelopeNotAccepted(why, _, _) -> why
                    | _ -> ()
            ]

            expect
                $"the events after it are reported: {unaccepted}"
                (unaccepted = List.replicate 2 NotAccepted.Terminated)

            noOverlap expect crew))

    case "queue: a drain that would go on for ever lets what waits, and a close, in where it yields" (fun expect ->
        expect
        |> rounds (fun expect ->
            // The host's scheduler is the default: it runs the continuation at once, on the thread that yielded.
            let crew =
                crewWith queue atOnce id (fun host -> {
                    host with
                        Fuel = { host.Fuel with Drain = 4 }
                })

            let worker = started (fun () -> crew.Session.Receive(call 1L Forever))
            expect "it is going" (until (fun () -> crew.Session.Frame > 5L))
            crew.Session.Receive(call 2L (Note("client", 1)))
            expect "a call that waited ran" (until (fun () -> crew.Noted() = [ "client", 1 ]))
            expect "the close returned" (ends (started crew.Session.Close))
            expect "the runtime ended" (arrives crew.Terminated)
            expect "the call that ran it returned" (ends worker)
            noOverlap expect crew))

    case "queue: an effect's id is told at once, while another thread is inside" (fun expect ->
        expect
        |> rounds (fun expect ->
            let crew = crew queue
            let inside = crew.Session.Effect "first"
            let ids = ResizeArray<int64>()
            let pending: (int64 * string) list ref = ref []

            let ended =
                whileHeld
                    crew
                    1L
                    (fun () ->
                        ids.Add(crew.Session.Effect "second")
                        ids.Add(crew.Session.Effect "third")
                        // What a reader sees from here: what has been sent, and not what waits.
                        pending.Value <- crew.Session.Pending)
                    (fun () -> ids.Add(crew.Session.Effect "fourth"))

            expect "ended" ended
            expect $"the ids are {inside} and {List.ofSeq ids}" (inside = 1L && List.ofSeq ids = [ 2L; 3L; 4L ])
            expect "the frames were sent in that order" (effectIds crew.Sent = [ 1L; 2L; 3L; 4L ])
            expect $"one was pending while they waited: {pending.Value}" (List.map fst pending.Value = [ 1L ])
            expect "and all four now" (List.map fst crew.Session.Pending = [ 1L; 2L; 3L; 4L ])))

    case "queue: the host's approvals, rejections and questions take their turn, and a throw answers the asker"
    <| fun expect ->
        expect
        |> rounds (fun expect ->
            let parks: Host<Diary, Work, Job, string, Diary> -> _ =
                fun host -> {
                    host with
                        Decide =
                            fun proposal ->
                                match proposal.Author, proposal.Grant with
                                | User _, None -> NeedsApproval
                                | _ -> Allow
                }

            let crew = crewWith queue atOnce id parks
            crew.Session.Receive(call 1L (Note("client", 1)))
            crew.Session.Receive(call 2L (Note("client", 2)))
            crew.Session.Receive(call 3L Unwritable)
            let parked = (answered crew.Runtime.State).Parked
            // `Unwritable` could not be recorded as parked, and is parked all the same.
            expect $"three are parked: {parked.Length}" (parked.Length = 3)

            let grant (n: int) =
                Grant.mint parked.[n].Id parked.[n].Proposal (User "approver") 1L 0

            let answers = ConcurrentQueue<string>()

            let keep label answer =
                answers.Enqueue(sprintf "%s %s" label answer)

            let brief (answer: Result<bool, exn>) =
                match answer with
                | Ok known -> string known
                | Error ex -> ex.Message

            use entered = new ManualResetEventSlim(false)
            use release = new ManualResetEventSlim(false)

            crew.OnHold.Value <-
                fun () ->
                    entered.Set()
                    arrives release |> ignore

            let holder = started (fun () -> crew.Runtime.Dispatch(Hold, Host, ignore))
            expect "held" (arrives entered)

            let asking =
                started (fun () ->
                    crew.Runtime.Approve(grant 0, brief >> keep "approve")
                    crew.Runtime.Reject(parked.[1].Id, brief >> keep "reject")
                    crew.Runtime.Approve(grant 0, brief >> keep "approve")
                    crew.Runtime.Approve(grant 2, brief >> keep "approve"))

            expect "asking did not wait" (ends asking)
            expect $"nothing is answered while another thread is inside: {List.ofSeq answers}" answers.IsEmpty
            release.Set()
            expect "ended" (ends holder)

            expect
                $"the answers, in the order asked: {List.ofSeq answers}"
                (List.ofSeq answers = [
                    "approve True"
                    "reject True"
                    "approve False"
                    "approve the store cannot write"
                ])

            expect $"only the approved step was noted: {crew.Noted()}" (crew.Noted() = [ "client", 1 ])

            expect
                $"a throw that answers an asker is not told twice: {threw crew}"
                (threw crew = [ "the store cannot write" ])

            noOverlap expect crew)

    case "queue: a session started while another thread is inside waits for it, and is answered with its runtime"
    <| fun expect ->
        expect
        |> rounds (fun expect ->
            use entered = new ManualResetEventSlim(false)
            use release = new ManualResetEventSlim(false)
            let occupancy = Occupancy()

            let remote = {
                Remote.create resolve (fun _ -> "B") (fun _ _ -> "P") (fun frame ->
                    occupancy.Within "send" (fun () ->
                        match frame with
                        | Frame.Refused _ ->
                            entered.Set()
                            arrives release |> ignore
                        | _ -> ())) with
                    Threads = queue
            }

            match Session.Open(Channel.named "counter", Some alice, remote) with
            | Error refusal -> expect $"refused: {refusal}" false
            | Ok session ->
                // A call before the session has a runtime is refused, and its thread is inside while it is.
                let early = started (fun () -> session.Receive(press 1L 0L add))
                expect "the early call is inside" (arrives entered)
                use booted = new ManualResetEventSlim(false)

                let running =
                    started (fun () ->
                        let host: Host<Model, Msg, unit, unit, View> =
                            Host.create Decide.allowAll (fun () -> occupancy.Within "clock" (fun () -> 0L)) 7UL ignore

                        let runtime = session.Run(counter, interpreter, host, ())

                        runtime.State(fun answer ->
                            match answer with
                            | Ok state when state.Renders = 1 -> booted.Set()
                            | _ -> ()))

                expect "the session has not started" (session.Frame = 0L)
                release.Set()
                expect "both ended" (ends early && ends running)
                expect "the caller was answered with the runtime, which has booted" (arrives booted)

                expect $"nobody overlapped: {occupancy.Overlaps}" (occupancy.Overlaps.IsEmpty && session.Frame = 1L))

    case "queue: the runtime itself is never handed out" (fun expect ->
        let runtime = typedefof<Runtime<_, _, _, _, _, _>>

        let rec names (t: Type) =
            (t.IsGenericType && t.GetGenericTypeDefinition() = runtime)
            || (t.IsGenericType && t.GetGenericArguments() |> Array.exists names)

        for t in
            [
                typedefof<Session<_, _, _, _>>
                typedefof<SessionRuntime<_, _, _, _, _, _>>
                typedefof<RuntimeState<_, _, _, _>>
            ] do
            let everything =
                BindingFlags.Public ||| BindingFlags.Instance ||| BindingFlags.Static

            for m in t.GetMethods everything do
                expect $"{t.Name}.{m.Name} answers a runtime" (not (names m.ReturnType))

                for p in m.GetParameters() do
                    expect $"{t.Name}.{m.Name} is handed something of a runtime" (not (names p.ParameterType))

        expect
            "nobody outside the package makes a session's runtime"
            (typedefof<SessionRuntime<_, _, _, _, _, _>>.GetConstructors().Length = 0))
]

let cases: Case list =
    requirements
    @ requirementsUnder Threads.Serialised
    @ requirementsUnder Threads.Checked
    @ threading
