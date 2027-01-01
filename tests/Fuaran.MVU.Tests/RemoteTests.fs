// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 Diametrical Ltd

/// The remote session's laws (Phase 851, DECISIONS.md D36): one case per requirement of the package, each over the
/// shipped session and runtime. .NET only: the threads check is .NET's.
module Fuaran.MVU.Tests.RemoteTests

open System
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

/// A session on a counter: every frame sent and every notice kept, and `OnSend` called after each frame is kept.
type private Rig = {
    Session: Session<Event, Msg, View, string>
    Runtime: Runtime<unit, Model, Msg, unit, unit, View>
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
        |> fun r -> { r with Notify = notices.Add }
        |> configure

    match Session.Open(channel, connection, remote) with
    | Error refusal -> Error refusal
    | Ok session ->
        let host: Host<Model, Msg, unit, unit, View> =
            Host.create Decide.allowAll (fun () -> 0L) 7UL ignore

        let runtime = session.Run(counter, interpreter, host, ())

        let rig = {
            Session = session
            Runtime = runtime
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
let private authors (runtime: Runtime<unit, Model, Msg, unit, unit, View>) : Principal list =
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

let cases: Case list = [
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
]
