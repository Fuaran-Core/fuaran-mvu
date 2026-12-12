// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 Diametrical Ltd

namespace Fuaran.MVU.Remote

open Fuaran.MVU
open Fuaran.MVU.Kernel

/// What the session tells its host as it goes (DECISIONS.md D36.6).
[<RequireQualifiedAccess>]
type Notice<'body> =
    /// The client acknowledged the client effect `id`: it is retired. A performer that answers its runtime when the
    /// client has performed the effect answers here.
    | Acknowledged of id: int64 * body: 'body
    /// The client effect `id` was retired without an acknowledgement: more effects were awaiting one than the
    /// session holds, or the session closed. It is never sent again.
    | Unacknowledged of id: int64 * body: 'body
    /// A call was refused, and the client was sent the same refusal.
    | Refused of sequence: int64 * refusal: Refusal

/// What the session assumes about the host's threads (DECISIONS.md D36.5).
[<RequireQualifiedAccess>]
type Threads =
    /// The host serialises every call into the session and its runtime, as every host of the runtime does (a
    /// single-threaded mailbox, say). Nothing is checked, and nothing is paid.
    | Serialised
    /// The same premise, checked: a call into the session while another thread is inside it throws an
    /// `InvalidOperationException` naming both threads, and changes nothing. A call on the thread already inside is
    /// re-entry and is admitted. .NET only; under Fable, where there is one thread, it checks nothing.
    | Checked

/// What the host supplies: the resolver, the frame bodies, where frames and notices go, and the session's bounds.
type Remote<'event, 'msg, 'view, 'body> = {
    /// An event against the view last sent: the messages it means, or a rejection with its reason. The resolver
    /// sees no principal and returns none; the session stamps the connection's.
    Resolve: 'view -> 'event -> Result<'msg list, string>
    /// The whole view, as a frame body.
    Baseline: 'view -> 'body
    /// The change from the view last sent to the next, as a frame body.
    Patch: 'view -> 'view -> 'body
    /// Send one frame down the stream.
    Send: Frame<'body> -> unit
    /// Hand one notice to the host.
    Notify: Notice<'body> -> unit
    /// The inbound queue's capacity: the runtime's queue is the kernel's fixed ring of this capacity (at least one).
    Capacity: int
    /// How many view frames are held for a resync; a resync from before the oldest held is answered with a baseline.
    /// Zero holds none.
    History: int
    /// How many client effects may await an acknowledgement at once (at least one); beyond it the oldest is retired.
    Pending: int
    /// What the session assumes about the host's threads.
    Threads: Threads
}

module Remote =

    /// A host's remote from its resolver, its two frame bodies and where frames go: notices dropped, 64 queued
    /// messages, 64 frames held, 64 effects awaiting acknowledgement, and the host's serialisation assumed.
    let create
        (resolve: 'view -> 'event -> Result<'msg list, string>)
        (baseline: 'view -> 'body)
        (patch: 'view -> 'view -> 'body)
        (send: Frame<'body> -> unit)
        : Remote<'event, 'msg, 'view, 'body> =
        {
            Resolve = resolve
            Baseline = baseline
            Patch = patch
            Send = send
            Notify = ignore
            Capacity = 64
            History = 64
            Pending = 64
            Threads = Threads.Serialised
        }

/// The check `Threads.Checked` makes: the thread inside, and how deeply it has re-entered.
[<Sealed>]
type internal Entry() =
    let owner = ref 0
    let mutable depth = 0

    member _.Enter() =
#if !FABLE_COMPILER
        let me = System.Threading.Thread.CurrentThread.ManagedThreadId
        let inside = System.Threading.Interlocked.CompareExchange(&owner.contents, me, 0)

        if inside = 0 then
            depth <- 1
        elif inside = me then
            depth <- depth + 1
        else
            invalidOp (
                sprintf
                    "thread %d called into a remote session while thread %d was inside it: the host serialises its calls (DECISIONS.md D36.5)"
                    me
                    inside
            )
#else
        ()
#endif

    member _.Exit() =
#if !FABLE_COMPILER
        depth <- depth - 1

        if depth = 0 then
            System.Threading.Volatile.Write(&owner.contents, 0)
#else
        ()
#endif

/// A remote session (DECISIONS.md D36): one connection's runtime, run on a server and shown elsewhere. The client
/// sends calls (`Receive`); the session resolves each event against the view it last sent, dispatches the messages
/// with the connection's principal and no other, and sends each view the runtime renders as a frame. Its runtime's
/// inbound queue is the kernel's fixed ring: a full ring refuses, and the client is sent the refusal.
[<Sealed>]
type Session<'event, 'msg, 'view, 'body>
    private (channel: Channel, principal: Principal, remote: Remote<'event, 'msg, 'view, 'body>) =
    do
        if remote.Pending < 1 then
            invalidArg "remote" (sprintf "Remote.Pending is at least 1; it is %d" remote.Pending)

    let ring = FixedRing<Envelope<'msg>>(remote.Capacity)

    // The view frames held for a resync, each beside its number.
    let history: FixedRing<int64 * Frame<'body>> option =
        if remote.History > 0 then
            Some(FixedRing remote.History)
        else
            None

    let entry: Entry option =
        match remote.Threads with
        | Threads.Checked -> Some(Entry())
        | Threads.Serialised -> None

    let mutable lastView: 'view option = None
    let mutable frame = 0L
    let mutable lastAccepted = 0L
    let mutable lastEffect = 0L
    let mutable pending: Map<int64, 'body> = Map.empty
    let mutable closed = false
    let mutable dispatch: ('msg -> Result<int64, NotAccepted>) option = None
    let mutable terminate: unit -> unit = ignore

    /// Run `f` under the threads check. Called only when there is one: a serialised host calls straight through and
    /// allocates nothing for the check.
    let checkedCall (entry: Entry) (f: unit -> 'result) : 'result =
        entry.Enter()

        try
            f ()
        finally
            entry.Exit()

    /// The frames held with their numbers, oldest first, read by turning the ring once round.
    let held () : (int64 * Frame<'body>) list =
        match history with
        | None -> []
        | Some ring -> [
            for _ in 1 .. ring.Count do
                match ring.Pop() with
                | Some f ->
                    ring.Push f |> ignore
                    f
                | None -> ()
          ]

    let refuse (sequence: int64) (refusal: Refusal) =
        remote.Send(Frame.Refused(sequence, refusal))
        remote.Notify(Notice.Refused(sequence, refusal))

    let retire (id: int64) (body: 'body) =
        pending <- Map.remove id pending
        remote.Notify(Notice.Unacknowledged(id, body))

    /// Each view the runtime renders becomes the next view frame: a baseline first, a patch on the view last sent
    /// after it. A view frame is held for a resync; the oldest held is dropped first.
    let render (view: 'view) =
        frame <- frame + 1L

        let sent =
            match lastView with
            | None -> Frame.Baseline(frame, remote.Baseline view)
            | Some previous -> Frame.Patch(frame, remote.Patch previous view)

        lastView <- Some view

        match history with
        | Some ring when not (ring.Push(frame, sent)) ->
            ring.Pop() |> ignore
            ring.Push(frame, sent) |> ignore
        | _ -> ()

        remote.Send sent

    /// Bring the client from frame `applied` to the current view: the view frames after it, when all of them are
    /// held, and otherwise one baseline of the current view. Never an effect, which is neither held nor numbered.
    let resync (applied: int64) =
        match lastView with
        | None -> ()
        | Some view when applied <> frame ->
            let frames = held ()

            let oldest =
                match frames with
                | (first, _) :: _ -> first
                | [] -> frame + 1L

            if applied >= 0L && applied < frame && applied + 1L >= oldest then
                for number, f in frames do
                    if number > applied then
                        remote.Send f
            else
                remote.Send(Frame.Baseline(frame, remote.Baseline view))
        | Some _ -> ()

    /// Dispatch the event's messages in order, each with the connection's principal; stop at the first the runtime
    /// refuses, and refuse the call saying how many were accepted.
    let dispatchAll (sequence: int64) (dispatch: 'msg -> Result<int64, NotAccepted>) (messages: 'msg list) =
        let rec go accepted messages =
            match messages with
            | [] -> ()
            | msg :: rest ->
                match dispatch msg with
                | Ok _ -> go (accepted + 1) rest
                | Error NotAccepted.QueueFull -> refuse sequence (Refusal.QueueFull accepted)
                | Error why -> refuse sequence (Refusal.NotAccepted(accepted, why))

        go 0 messages

    let acknowledge (ids: int64 list) =
        for id in ids do
            match Map.tryFind id pending with
            | Some body ->
                pending <- Map.remove id pending
                remote.Notify(Notice.Acknowledged(id, body))
            | None -> ()

    let receive (call: Call<'event>) =
        if closed then
            refuse call.Sequence Refusal.Closed
        elif call.Sequence <= lastAccepted then
            refuse call.Sequence (Refusal.OutOfSequence lastAccepted)
        else
            lastAccepted <- call.Sequence

            match call.Request with
            | Request.Event event ->
                match lastView, dispatch with
                | Some view, Some dispatch ->
                    match remote.Resolve view event with
                    | Ok messages -> dispatchAll call.Sequence dispatch messages
                    | Error reason -> refuse call.Sequence (Refusal.Rejected reason)
                | _ -> refuse call.Sequence Refusal.NoView
            | Request.Acknowledge ids -> acknowledge ids
            | Request.Resync -> resync call.Applied

    let effect (body: 'body) : int64 =
        lastEffect <- lastEffect + 1L
        let id = lastEffect

        if closed then
            remote.Notify(Notice.Unacknowledged(id, body))
        else
            pending <- Map.add id body pending

            if pending.Count > remote.Pending then
                let oldest, held = Map.minKeyValue pending
                retire oldest held

            remote.Send(Frame.Effect(id, body))

        id

    let close () =
        if not closed then
            closed <- true
            terminate ()

            for KeyValue(id, body) in pending do
                retire id body

    /// Open a session for one connection: `connection` is the principal the server authenticated it as, or `None` for
    /// an anonymous connection, which is refused unless the channel admits one, and is then stamped with the channel's
    /// `Anonymous` principal. A capacity above the kernel ring's ceiling, or a `Pending` below one, is refused with an
    /// exception.
    static member Open
        (channel: Channel, connection: Principal option, remote: Remote<'event, 'msg, 'view, 'body>)
        : Result<Session<'event, 'msg, 'view, 'body>, Refusal> =
        match connection, channel.Anonymous with
        | Some principal, _
        | None, Some principal -> Ok(Session(channel, principal, remote))
        | None, None -> Error Refusal.Anonymous

    /// The channel the session was opened on.
    member _.Channel = channel

    /// The principal the session stamps on every message it dispatches: the connection's, never one from the wire.
    member _.Principal = principal

    /// The number of the last view frame sent; zero before the first.
    member _.Frame = frame

    /// The sequence number of the last call accepted; zero before the first.
    member _.Sequence = lastAccepted

    /// The client effects awaiting an acknowledgement, oldest first.
    member _.Pending: (int64 * 'body) list = Map.toList pending

    /// The messages accepted and not yet processed, in the runtime's queue.
    member _.Queued = ring.Count

    /// The most messages the runtime's queue holds.
    member _.Capacity = ring.Capacity

    /// Whether the session is closed.
    member _.IsClosed = closed

    /// Build the session's runtime and start it: the host's own, with its queue the session's fixed ring and its
    /// render sending each view as a frame before the host's render sees it. Once per session.
    member _.Run<'flags, 'model, 'effect, 'resource when 'effect: equality and 'resource: equality>
        (
            comp: Component<'flags, 'model, 'msg, 'effect, 'resource, 'view>,
            interpreter: Interpreter<'msg, 'effect, 'resource>,
            host: Host<'model, 'msg, 'effect, 'resource, 'view>,
            flags: 'flags
        ) : Runtime<'flags, 'model, 'msg, 'effect, 'resource, 'view> =
        let run () =
            if dispatch.IsSome || closed then
                invalidOp "Session.Run is called once, on an open session"

            let bound = {
                host with
                    Queue = Bounded ring
                    Render =
                        fun view ->
                            match entry with
                            | None -> render view
                            | Some entry -> checkedCall entry (fun () -> render view)

                            host.Render view
            }

            let runtime = Runtime(comp, interpreter, bound, flags)
            dispatch <- Some(fun msg -> runtime.Dispatch(msg, principal))
            terminate <- runtime.Terminate
            runtime.Start()
            runtime

        match entry with
        | None -> run ()
        | Some entry -> checkedCall entry run

    /// The channel's call: one call from the client. A refused call is answered with a `Frame.Refused`.
    member _.Receive(call: Call<'event>) : unit =
        match entry with
        | None -> receive call
        | Some entry -> checkedCall entry (fun () -> receive call)

    /// Send a client effect: a frame the client performs once and acknowledges. Its id, which the acknowledgement
    /// names. A resync never sends it again; one never acknowledged is retired as `Notice.Unacknowledged`.
    member _.Effect(body: 'body) : int64 =
        match entry with
        | None -> effect body
        | Some entry -> checkedCall entry (fun () -> effect body)

    /// Close the session: its runtime terminates, every effect still awaiting an acknowledgement is retired as
    /// `Notice.Unacknowledged`, and every later call is refused as `Refusal.Closed`.
    member _.Close() : unit =
        match entry with
        | None -> close ()
        | Some entry -> checkedCall entry close
