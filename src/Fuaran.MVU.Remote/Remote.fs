// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 Diametrical Ltd

namespace Fuaran.MVU.Remote

open Fuaran.MVU
open Fuaran.MVU.Kernel
#if !FABLE_COMPILER
open System.Runtime.ExceptionServices
#endif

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
    /// Under `Threads.Queued`, a delivery threw: a host function the runtime or the session called in it did (a record
    /// sink that could not write, say), and nobody was waiting for that delivery's answer. What was delivered after it
    /// runs all the same. Under the other two choices the throw leaves the call that was made, and this is never sent.
    | Threw of exn

/// How the session keeps one thread at a time inside it and its runtime (DECISIONS.md D36.5, D54).
[<RequireQualifiedAccess>]
type Threads =
    /// The host serialises every call into the session and its runtime, as every host of the runtime does (a
    /// single-threaded mailbox, say). Nothing is checked, and nothing is paid.
    | Serialised
    /// The same premise, checked: a call into the session while another thread is inside it throws an
    /// `InvalidOperationException` naming both threads, and changes nothing. A call on the thread already inside is
    /// re-entry and is admitted. An effect's answer, a resource's event and a yield's continuation are calls into the
    /// session too. .NET only; under Fable, where there is one thread, it checks nothing.
    | Checked
    /// The session serialises: a host may call from any thread, and its performers and resources may answer on any.
    /// Every delivery (a client's call, an answer, an event, a continuation, a call through `SessionRuntime`, a close)
    /// takes its turn in one queue, and whichever thread finds nobody inside runs the queue until it is empty. A call
    /// made while another thread is inside therefore returns at once, and its work is done by that thread. Under Fable
    /// it is `Serialised`.
    | Queued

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
    /// Under `Threads.Queued` it is also the most client calls that wait for a turn; one more is refused
    /// (`Refusal.Overrun`).
    Capacity: int
    /// How many view frames are held for a resync; a resync from before the oldest held is answered with a baseline.
    /// Zero holds none.
    History: int
    /// How many client effects may await an acknowledgement at once (at least one); beyond it the oldest is retired.
    Pending: int
    /// How many steps' `traceparent`s are held for `Session.TraceparentOf`: those of the most recent steps that have
    /// one. Beyond it the oldest is let go, and a step caused by a step let go has none. Zero holds none.
    Traces: int
    /// How one thread at a time is kept inside.
    Threads: Threads
}

module Remote =

    /// A host's remote from its resolver, its two frame bodies and where frames go: 64 queued messages, 64 frames held,
    /// 64 effects awaiting acknowledgement, 64 steps' `traceparent`s, and deliveries queued, so that the host serialises
    /// nothing. Every notice is dropped but `Notice.Threw`, whose exception is raised again, from the call that was
    /// running the queue.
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
            Notify =
                function
                | Notice.Threw ex -> raise ex
                | _ -> ()
            Capacity = 64
            History = 64
            Pending = 64
            Traces = 64
            Threads = Threads.Queued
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

/// Who deliveries come from: the client, one resource, one effect's answer, the host's own calls. What one source
/// delivers runs in the order it was delivered.
[<Sealed; AllowNullLiteral>]
type internal Source() =
    /// How many of its deliveries wait for a turn. The inbox's lock guards it.
    member val Waiting = 0 with get, set

/// Client calls refused because too many waited, told to the client as one refusal: the last one's number and how many.
[<Sealed; AllowNullLiteral>]
type internal Overrun(sequence: int64) =
    member val Last = sequence with get, set
    member val Calls = 1 with get, set

#if !FABLE_COMPILER
/// One delivery waiting for its turn.
type internal Waiting = {
    Source: Source
    /// Whether it is a client's call, which the inbox bounds.
    IsCall: bool
    /// The refusals it will tell the client of, or null.
    Overrun: Overrun
    Run: unit -> unit
}

/// What a thread does about the delivery it made: runs it there, leaves it to the thread inside, or runs the queue.
[<RequireQualifiedAccess; Struct>]
type internal Admission =
    | Nests
    | Waits
    | Runs
#endif

/// The queue of `Threads.Queued` (DECISIONS.md D54). `capacity` is the most client calls that wait; `overrun` tells the
/// client of those refused beyond it; `threw` is handed what a delivery throws. Under Fable, where there is one thread,
/// every delivery runs where it is made.
[<Sealed>]
type internal Inbox(capacity: int, overrun: int64 -> int -> unit, threw: exn -> unit) =
#if FABLE_COMPILER
    member _.Post(_source: Source, run: unit -> unit) : unit = run ()
    member _.PostCall(_sequence: int64, run: unit -> unit) : unit = run ()
    member _.PostClose(run: unit -> unit) : unit = run ()
    member _.PostYield(run: unit -> unit) : unit = run ()

    member _.PostNumbered(_source: Source, number: unit -> int64, run: int64 -> unit) : int64 =
        let id = number ()
        run id
        id

    member _.Now(run: unit -> 'result) : 'result = run ()
#else
    // The lock is held to add a delivery or to take one, and never while one runs. Everything below it is read and
    // written under it. `runner` is the thread running the queue, zero for none: it is given up in the same hold that
    // finds the queue empty, so a delivery added as the runner stops either is taken by it or finds nobody running.
    let gate = obj ()
    let waiting = System.Collections.Generic.Queue<Waiting>()
    let mutable runner = 0
    let client = Source()
    let mutable calls = 0
    let closing = Source()
    // The overrun the next refused call joins: none once a call has been admitted since, or its turn has come.
    let mutable joining: Overrun = null

    let me () =
        System.Threading.Thread.CurrentThread.ManagedThreadId

    /// Add a delivery. Under the lock.
    let add (source: Source) (isCall: bool) (overrun: Overrun) (run: unit -> unit) : Admission =
        source.Waiting <- source.Waiting + 1

        waiting.Enqueue {
            Source = source
            IsCall = isCall
            Overrun = overrun
            Run = run
        }

        if runner = 0 then
            runner <- me ()
            Admission.Runs
        else
            Admission.Waits

    /// Whether a delivery from `source` runs where it is made: on the thread already inside, as re-entry, when nothing
    /// it has to follow waits. Under the lock.
    let nests (source: Source) =
        runner = me () && source.Waiting = 0 && closing.Waiting = 0

    /// The next delivery, or nothing, and then nobody is running.
    let take () : (unit -> unit) option =
        lock gate (fun () ->
            if waiting.Count = 0 then
                runner <- 0
                None
            else
                let next = waiting.Dequeue()
                next.Source.Waiting <- next.Source.Waiting - 1

                if next.IsCall then
                    calls <- calls - 1

                if not (isNull next.Overrun) && obj.ReferenceEquals(next.Overrun, joining) then
                    joining <- null

                Some next.Run)

    /// Run the queue until it is empty. A throw goes to `threw` and the next delivery runs; what `threw` itself raises
    /// is raised from here once the queue is empty.
    let runAll () =
        let raised = ResizeArray<ExceptionDispatchInfo>()

        let keep (ex: exn) =
            raised.Add(ExceptionDispatchInfo.Capture ex)

        let mutable next = take ()

        while next.IsSome do
            try
                next.Value()
            with ex ->
                let thrown = ExceptionDispatchInfo.Capture ex

                try
                    threw ex
                with again ->
                    raised.Add thrown

                    if not (obj.ReferenceEquals(again, ex)) then
                        keep again

            next <- take ()

        if raised.Count = 1 then
            raised.[0].Throw()
        elif raised.Count > 1 then
            raise (System.AggregateException(raised |> Seq.map _.SourceException))

    let follow (admission: Admission) (run: unit -> unit) =
        match admission with
        | Admission.Nests -> run ()
        | Admission.Waits -> ()
        | Admission.Runs -> runAll ()

    /// A delivery from `source`.
    member _.Post(source: Source, run: unit -> unit) : unit =
        let admission =
            lock gate (fun () ->
                if nests source then
                    Admission.Nests
                else
                    add source false null run)

        follow admission run

    /// The client's call of this number: refused when `capacity` calls wait already. Consecutive refusals share one
    /// place in the queue, and a new one begins only after a call was admitted, so what waits stays bounded.
    member _.PostCall(sequence: int64, run: unit -> unit) : unit =
        let admission =
            lock gate (fun () ->
                if nests client then
                    Admission.Nests
                elif calls < capacity then
                    calls <- calls + 1
                    joining <- null
                    add client true null run
                elif isNull joining then
                    let refused = Overrun sequence
                    joining <- refused
                    add client false refused (fun () -> overrun refused.Last refused.Calls)
                else
                    joining.Last <- sequence
                    joining.Calls <- joining.Calls + 1
                    Admission.Waits)

        follow admission run

    /// A delivery from `source` that takes the next number, which the caller is told at once. Numbers are given in the
    /// order the deliveries run.
    member _.PostNumbered(source: Source, number: unit -> int64, run: int64 -> unit) : int64 =
        let id, admission =
            lock gate (fun () ->
                let id = number ()

                id,
                if nests source then
                    Admission.Nests
                else
                    add source false null (fun () -> run id))

        follow admission (fun () -> run id)
        id

    /// The close: it runs after everything that waits, and everything delivered while it waits runs after it.
    member _.PostClose(run: unit -> unit) : unit =
        let admission =
            lock gate (fun () ->
                if runner = me () && waiting.Count = 0 then
                    Admission.Nests
                else
                    add closing false null run)

        follow admission run

    /// A yielded drain's continuation: it never runs where it is made, so a yield gives its turn to what waits.
    member _.PostYield(run: unit -> unit) : unit =
        let admission = lock gate (fun () -> add (Source()) false null run)
        follow admission run

    /// Take a turn and answer with what it made: the caller waits for it when another thread is inside.
    member inbox.Now(run: unit -> 'result) : 'result =
        if lock gate (fun () -> runner = me ()) then
            run ()
        else
            use finished = new System.Threading.ManualResetEventSlim(false)

            let result: Result<'result, ExceptionDispatchInfo> option ref = ref None

            inbox.Post(
                Source(),
                fun () ->
                    result.Value <-
                        Some(
                            try
                                Ok(run ())
                            with ex ->
                                Error(ExceptionDispatchInfo.Capture ex)
                        )

                    finished.Set()
            )

            finished.Wait()

            match result.Value with
            | Some(Ok made) -> made
            | Some(Error thrown) ->
                thrown.Throw()
                Unchecked.defaultof<'result>
            | None -> invalidOp "the turn ended without an answer"
#endif

/// How a session keeps one thread at a time inside: nothing, the check, or the queue.
[<RequireQualifiedAccess>]
type internal Guard =
    | Free
    | Watched of Entry
    | Turns of Inbox

/// A session's runtime as it stood when the question's turn came: every member of `Runtime` that is read, taken
/// together.
[<RequireQualifiedAccess>]
type RuntimeState<'model, 'msg, 'effect, 'resource> = {
    Model: 'model
    /// The sequence number of the last accepted envelope.
    Sequence: int64
    Renders: int
    Yields: int
    RefusedAtAcceptance: int
    Refusals: Fuaran.MVU.Refusal<'effect> list
    RefusalsDropped: int64
    IsTerminated: bool
    Running: Map<ResourceKey, 'resource>
    /// The token id of each running instance (`Runtime.InstanceOf`).
    Instances: Map<ResourceKey, int>
    Held: Map<ResourceKey, 'resource>
    /// The steps awaiting an approval, oldest first.
    Parked: ParkedStep<'model, 'msg, 'effect, 'resource> list
    Log: StepRecord<'msg> list
    LogDropped: int64
}

/// The host's way to the runtime `Session.Run` built, which is never handed out: each call is a delivery, and takes its
/// turn like any other, so no call of the host's puts a second thread inside (DECISIONS.md D54). What a call answers
/// goes to its `answer`, which is called inside the session, on the thread that ran it: once, with the call's result,
/// or with what it threw. `Session.Close` ends the runtime.
[<Sealed>]
type SessionRuntime<'flags, 'model, 'msg, 'effect, 'resource, 'view when 'effect: equality and 'resource: equality>
    internal
    (
        runtime: Runtime<'flags, 'model, 'msg, 'effect, 'resource, 'view>,
        dispatch: 'msg -> Principal -> Result<int64, NotAccepted>,
        deliver: (unit -> unit) -> unit
    ) =

    let ask (call: unit -> 'answer) (answer: Result<'answer, exn> -> unit) =
        deliver (fun () ->
            answer (
                try
                    Ok(call ())
                with ex ->
                    Error ex
            ))

    /// Dispatch a message the host authors, or authors for another (`Runtime.Dispatch`): its sequence number, or why it
    /// was not accepted.
    member _.Dispatch(msg: 'msg, author: Principal, answer: Result<Result<int64, NotAccepted>, exn> -> unit) : unit =
        ask (fun () -> dispatch msg author) answer

    /// Present a grant for a parked step (`Runtime.Approve`): whether it named a step still parked.
    member _.Approve(grant: Grant, answer: Result<bool, exn> -> unit) : unit =
        ask (fun () -> runtime.Approve grant) answer

    /// Reject a parked step (`Runtime.Reject`): whether `id` was parked.
    member _.Reject(id: int, answer: Result<bool, exn> -> unit) : unit =
        ask (fun () -> runtime.Reject id) answer

    /// What a message would do on the model as it stands then (`Runtime.Preview`).
    member _.Preview
        (
            stamp: Stamp,
            msg: 'msg,
            author: Principal,
            answer: Result<Preview<'model, 'msg, 'effect, 'resource>, exn> -> unit
        ) : unit =
        ask (fun () -> runtime.Preview(stamp, msg, author)) answer

    /// The runtime's state.
    member _.State(answer: Result<RuntimeState<'model, 'msg, 'effect, 'resource>, exn> -> unit) : unit =
        ask
            (fun () ->
                let running = runtime.Running

                {
                    RuntimeState.Model = runtime.Model
                    RuntimeState.Sequence = runtime.Sequence
                    RuntimeState.Renders = runtime.Renders
                    RuntimeState.Yields = runtime.Yields
                    RuntimeState.RefusedAtAcceptance = runtime.RefusedAtAcceptance
                    RuntimeState.Refusals = runtime.Refusals
                    RuntimeState.RefusalsDropped = runtime.RefusalsDropped
                    RuntimeState.IsTerminated = runtime.IsTerminated
                    RuntimeState.Running = running
                    RuntimeState.Instances =
                        Map.ofList [
                            for KeyValue(key, _) in running do
                                match runtime.InstanceOf key with
                                | Some token -> key, token
                                | None -> ()
                        ]
                    RuntimeState.Held = runtime.Held
                    RuntimeState.Parked = runtime.Parked
                    RuntimeState.Log = runtime.Log
                    RuntimeState.LogDropped = runtime.LogDropped
                })
            answer

/// A remote session (DECISIONS.md D36): one connection's runtime, run on a server and shown elsewhere. The client
/// sends calls (`Receive`); the session resolves each event against the view it last sent, dispatches the messages
/// with the connection's principal and no other, and sends each view the runtime renders as a frame. Its runtime's
/// inbound queue is the kernel's fixed ring: a full ring refuses, and the client is sent the refusal. One thread at a
/// time is inside it and its runtime, as `Remote.Threads` says: by default every member may be called from any thread,
/// and every function the host supplied is called by one thread at a time.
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

    let mutable lastView: 'view option = None
    let mutable frame = 0L
    let mutable lastAccepted = 0L
    let mutable lastEffect = 0L
    let mutable pending: Map<int64, 'body> = Map.empty
    let mutable closed = false

    let mutable dispatch: (string option -> 'msg -> Result<int64, NotAccepted>) option =
        None

    let mutable terminate: unit -> unit = ignore

    // The `traceparent` of each step that has one (DECISIONS.md D56). `accepted` holds a message's own until its step is
    // decided. `traces` holds the decided steps', and `traced` their numbers, oldest first: none at a bound of zero. A
    // map is a value, so a reader on another thread sees a whole one.
    let mutable accepted: Map<int64, string> = Map.empty
    let mutable traces: Map<int64, string> = Map.empty

    let traced: FixedRing<int64> option =
        if remote.Traces > 0 then
            Some(FixedRing remote.Traces)
        else
            None

    // Who the client effects and the host's own calls are from.
    let effects = Source()
    let hosts = Source()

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

    /// Keep `entry` in a ring that lets its oldest go when it is full: what it let go.
    let keepNewest (ring: FixedRing<'entry>) (entry: 'entry) : 'entry option =
        if ring.Push entry then
            None
        else
            let oldest = ring.Pop()
            ring.Push entry |> ignore
            oldest

    /// Dispatch a message from outside with its own `traceparent`, or with none. Its step takes the runtime's next
    /// number, and is noted under it before the dispatch, which may run the step. Every message from outside comes this
    /// way, so what a refused one left under the number is replaced by the next.
    let dispatchWith
        (runtime: Runtime<'flags, 'model, 'msg, 'effect, 'resource, 'view>)
        (traceparent: string option)
        (msg: 'msg)
        (author: Principal)
        =
        let next = runtime.Sequence + 1L

        accepted <-
            match traceparent with
            | Some value when traced.IsSome ->
                let held = Map.add next value accepted

                // At most the queue's messages, the step that is running and this one are still to be decided. Any more
                // are the oldest, each of a step that threw before it was.
                if held.Count > ring.Capacity + 2 then
                    Map.remove (fst (Map.minKeyValue held)) held
                else
                    held
            | _ -> Map.remove next accepted

        runtime.Dispatch(msg, author)

    /// Note the `traceparent` of a step the runtime has decided: its own, for a message from outside, and its cause's
    /// for any other. A step decided again, once parked, keeps what it has.
    let trace (step: StepOf<'msg>) =
        match step, traced with
        | Step envelope, Some ring ->
            let value =
                match envelope.Source with
                | External -> Map.tryFind envelope.Sequence accepted
                | _ -> envelope.Cause |> Option.bind (fun cause -> Map.tryFind cause traces)

            accepted <- Map.remove envelope.Sequence accepted

            match value with
            | Some value when not (Map.containsKey envelope.Sequence traces) ->
                let held =
                    match keepNewest ring envelope.Sequence with
                    | Some oldest -> Map.remove oldest traces
                    | None -> traces

                traces <- Map.add envelope.Sequence value held
            | _ -> ()
        | _ -> ()

    let refuse (sequence: int64) (refusal: Refusal) =
        remote.Send(Frame.Refused(sequence, refusal))
        remote.Notify(Notice.Refused(sequence, refusal))

    let guard: Guard =
        match remote.Threads with
        | Threads.Serialised -> Guard.Free
        | Threads.Checked -> Guard.Watched(Entry())
        | Threads.Queued ->
            Guard.Turns(
                Inbox(
                    ring.Capacity,
                    (fun sequence calls -> refuse sequence (Refusal.Overrun calls)),
                    (fun ex -> remote.Notify(Notice.Threw ex))
                )
            )

    /// A delivery from `source`, under the guard.
    let deliver (source: Source) (run: unit -> unit) =
        match guard with
        | Guard.Free -> run ()
        | Guard.Watched entry -> checkedCall entry run
        | Guard.Turns inbox -> inbox.Post(source, run)

    /// What a performer or a resource is handed in place of the runtime's own callback: each message is a delivery.
    let through (accept: Deliver<'msg>) : Deliver<'msg> =
        let source = Source()
        fun reply msg -> deliver source (fun () -> accept reply msg)

    /// The host's interpreter with every answer and every event a delivery.
    let delivering (interpreter: Interpreter<'msg, 'effect, 'resource>) : Interpreter<'msg, 'effect, 'resource> = {
        interpreter with
            Effect =
                fun effect ->
                    let handled = interpreter.Effect effect

                    {
                        handled with
                            Perform =
                                fun placement ->
                                    match handled.Perform placement with
                                    | Reply run -> Reply(fun accept -> run (through accept))
                                    | Signal run -> Signal run
                    }
            Resource =
                fun key resource ->
                    let started = interpreter.Resource key resource

                    {
                        started with
                            Start = fun accept -> started.Start(through accept)
                    }
    }

    /// A yielded drain's continuation, when the host's scheduler runs it.
    let resume (continuation: unit -> unit) =
        match guard with
        | Guard.Free -> continuation ()
        | Guard.Watched entry -> checkedCall entry continuation
        | Guard.Turns inbox -> inbox.PostYield continuation

    /// What a reader on any thread is owed: a value no older than the last delivery that had ended.
    let fresh () =
#if !FABLE_COMPILER
        match guard with
        | Guard.Turns _ -> System.Threading.Interlocked.MemoryBarrier()
        | _ -> ()
#else
        ()
#endif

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

        history |> Option.iter (fun ring -> keepNewest ring (frame, sent) |> ignore)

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

    let receive (traceparent: string option) (call: Call<'event>) =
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
                    | Ok messages -> dispatchAll call.Sequence (dispatch traceparent) messages
                    | Error reason -> refuse call.Sequence (Refusal.Rejected reason)
                | _ -> refuse call.Sequence Refusal.NoView
            | Request.Acknowledge ids -> acknowledge ids
            | Request.Resync -> resync call.Applied

    /// A client's call, under the guard.
    let deliverCall (traceparent: string option) (call: Call<'event>) =
        match guard with
        | Guard.Free -> receive traceparent call
        | Guard.Watched entry -> checkedCall entry (fun () -> receive traceparent call)
        | Guard.Turns inbox -> inbox.PostCall(call.Sequence, (fun () -> receive traceparent call))

    let nextEffect () : int64 =
        lastEffect <- lastEffect + 1L
        lastEffect

    let effect (id: int64) (body: 'body) : unit =
        if closed then
            remote.Notify(Notice.Unacknowledged(id, body))
        else
            pending <- Map.add id body pending

            if pending.Count > remote.Pending then
                let oldest, held = Map.minKeyValue pending
                retire oldest held

            remote.Send(Frame.Effect(id, body))

    let numberedEffect (body: 'body) () : int64 =
        let id = nextEffect ()
        effect id body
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

    // The members below may be read from any thread under `Threads.Queued`. Each answers a value no older than the last
    // delivery that had ended, and perhaps one from inside the delivery that is running; two reads are two moments.
    // Nothing that still waits for its turn shows in any of them.

    /// The number of the last view frame sent; zero before the first.
    member _.Frame: int64 =
        fresh ()
        frame

    /// The sequence number of the last call accepted; zero before the first.
    member _.Sequence: int64 =
        fresh ()
        lastAccepted

    /// The client effects sent and awaiting an acknowledgement, oldest first.
    member _.Pending: (int64 * 'body) list =
        fresh ()
        Map.toList pending

    /// The messages accepted and not yet processed, in the runtime's queue. Read while another thread is inside, it is
    /// an estimate, from zero to `Capacity`.
    member _.Queued: int =
        fresh ()
        ring.Count

    /// The most messages the runtime's queue holds.
    member _.Capacity = ring.Capacity

    /// Whether the session is closed.
    member _.IsClosed: bool =
        fresh ()
        closed

    /// Build the session's runtime and start it: the host's own, with its queue the session's fixed ring and its
    /// render sending each view as a frame before the host's render sees it. Once per session. The runtime is reached
    /// through what this answers, and a throw while it boots leaves this call.
    member _.Run<'flags, 'model, 'effect, 'resource when 'effect: equality and 'resource: equality>
        (
            comp: Component<'flags, 'model, 'msg, 'effect, 'resource, 'view>,
            interpreter: Interpreter<'msg, 'effect, 'resource>,
            host: Host<'model, 'msg, 'effect, 'resource, 'view>,
            flags: 'flags
        ) : SessionRuntime<'flags, 'model, 'msg, 'effect, 'resource, 'view> =
        let run () =
            if dispatch.IsSome || closed then
                invalidOp "Session.Run is called once, on an open session"

            let interpreter, schedule =
                match guard with
                | Guard.Free -> interpreter, host.Schedule
                | _ -> delivering interpreter, (fun continuation -> host.Schedule(fun () -> resume continuation))

            let bound = {
                host with
                    Queue = Bounded ring
                    Render =
                        fun view ->
                            render view
                            host.Render view
                    // Noted before the host is told of the step, so what it is told with can ask. A refused step is
                    // reported before it is recorded.
                    Report =
                        fun report ->
                            match report with
                            | StepRefused(step, _) -> trace step
                            | _ -> ()

                            host.Report report
                    Record =
                        fun record ->
                            trace record.Of
                            host.Record record
                    Schedule = schedule
            }

            let runtime = Runtime(comp, interpreter, bound, flags)
            dispatch <- Some(fun traceparent msg -> dispatchWith runtime traceparent msg principal)
            terminate <- runtime.Terminate
            runtime.Start()
            SessionRuntime(runtime, dispatchWith runtime None, deliver hosts)

        match guard with
        | Guard.Free -> run ()
        | Guard.Watched entry -> checkedCall entry run
        | Guard.Turns inbox -> inbox.Now run

    /// The channel's call: one call from the client. A refused call is answered with a `Frame.Refused`.
    member _.Receive(call: Call<'event>) : unit = deliverCall None call

    /// `Receive`, with the `traceparent` of the request the call came in, if it had one: every step the call causes
    /// reports it (`TraceparentOf`). The session holds the text, and neither reads it nor bounds its length. It is in
    /// no stamp, grant, record, frame or notice, and nothing is decided on it.
    member _.ReceiveTraced(call: Call<'event>, traceparent: string option) : unit = deliverCall traceparent call

    /// The `traceparent` of the call that caused the step of this sequence number: the step its message made, a step
    /// made by the answer of an effect of such a step, and so on. A host asks with the number of the record or of the
    /// refusal it is handed, and a performer with its placement's (`Placement.Sequence`), both from inside the step or
    /// later, and from any thread as `Frame` is read. None for a step with no such call at its root (the boot, a
    /// resource's event, the host's own dispatch), for one not decided yet, and for one that `Remote.Traces` has let
    /// go, with every step it goes on to cause.
    member _.TraceparentOf(sequence: int64) : string option =
        fresh ()
        Map.tryFind sequence traces

    /// Send a client effect: a frame the client performs once and acknowledges. Its id, which the acknowledgement
    /// names. A resync never sends it again; one never acknowledged is retired as `Notice.Unacknowledged`. Under
    /// `Threads.Queued` the id is the effect's whether or not its frame has been sent yet, ids rise in the order the
    /// frames are sent, and a caller outside the session's own steps may be told of the acknowledgement before this
    /// returns.
    member _.Effect(body: 'body) : int64 =
        match guard with
        | Guard.Free -> numberedEffect body ()
        | Guard.Watched entry -> checkedCall entry (numberedEffect body)
        | Guard.Turns inbox -> inbox.PostNumbered(effects, nextEffect, (fun id -> effect id body))

    /// Close the session: its runtime terminates, every effect still awaiting an acknowledgement is retired as
    /// `Notice.Unacknowledged`, and every later call is refused as `Refusal.Closed`. Under `Threads.Queued` what was
    /// waiting runs first, so the session may still be open when this returns: the host's `OnTerminated` says when.
    member _.Close() : unit =
        match guard with
        | Guard.Free -> close ()
        | Guard.Watched entry -> checkedCall entry close
        | Guard.Turns inbox -> inbox.PostClose close
