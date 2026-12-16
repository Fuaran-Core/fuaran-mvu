// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 Diametrical Ltd

namespace Fuaran.MVU

open System
open System.Threading

/// A long job as the model holds it (DECISIONS.md D42): idle, or running under a number with its input. The number
/// is the run's identity. Each start takes the next one, so the listing's entry keyed by it is a new resource
/// instance per start, and every message a run sends can name the run it came from.
[<RequireQualifiedAccess>]
type Run<'input> =
    /// No run in flight; the number of the last one, zero before the first.
    | Idle of last: int
    /// The run numbered `number`, started on `input`.
    | Running of number: int * input: 'input

/// The message kinds a run's ending is handed over as: its one end and its one fault. The job names the kind of each
/// event itself. The kind the run's resource is described under declares every one of them in its `Replies`, as for
/// any resource.
type RunKinds = { End: string; Fault: string }

/// Where one start of a run stands: running, then stopped or ended, once.
type private RunState =
    | Running
    | Stopped
    | Ended

/// A long job as a resource (DECISIONS.md D42): the model's half (`start`, `finish`, `stop`, `resource`) and the
/// host's half (`started`, `onStop`).
[<RequireQualifiedAccess>]
module Run =

    /// No run yet.
    let idle<'input> : Run<'input> = Run.Idle 0

    /// The number of the run in flight, or of the last one.
    let number (run: Run<'input>) : int =
        match run with
        | Run.Idle last -> last
        | Run.Running(number, _) -> number

    /// Whether a run is in flight.
    let isRunning (run: Run<'input>) : bool =
        match run with
        | Run.Idle _ -> false
        | Run.Running _ -> true

    /// Start a run of `input` under the next number. A run already in flight is replaced, and the runtime stops its
    /// resource, because its entry leaves the listing.
    let start (input: 'input) (run: Run<'input>) : Run<'input> = Run.Running(number run + 1, input)

    /// The run numbered `finished` sent its end or its fault: idle if it is the run in flight, and otherwise
    /// unchanged, so a late message from an older run leaves a newer one alone.
    let finish (finished: int) (run: Run<'input>) : Run<'input> =
        match run with
        | Run.Running(number, _) when number = finished -> Run.Idle number
        | _ -> run

    /// Stop the run in flight: idle, so its entry leaves the listing and the runtime stops its resource, which
    /// raises the job's stop signal. Idle stays idle.
    let stop (run: Run<'input>) : Run<'input> =
        match run with
        | Run.Running(number, _) -> Run.Idle number
        | Run.Idle _ -> run

    /// The listing's entry for the run in flight, keyed by `name` and the run's number, with the resource `make`
    /// builds from the number and the input; none when idle.
    let resource
        (name: string)
        (make: int -> 'input -> 'resource)
        (run: Run<'input>)
        : (ResourceKey * 'resource) option =
        match run with
        | Run.Running(number, input) -> Some(ResourceKey [ name; string number ], make number input)
        | Run.Idle _ -> None

    /// Run `release` once when `stop` is raised, and at once if it already is: the way a job releases something it
    /// waits on. Disposing the answer before the stop removes it. It behaves alike on .NET and under Fable, where a
    /// registration made on a token that is already cancelled is never called.
    let onStop (stop: CancellationToken) (release: unit -> unit) : IDisposable =
        let gate = obj ()
        let mutable fired = false

        let once () =
            let first =
                lock gate (fun () ->
                    let first = not fired
                    fired <- true
                    first)

            if first then
                release ()

        let registration = stop.Register(fun () -> once ())

        if stop.IsCancellationRequested then
            once ()

        registration :> IDisposable

    /// A run's resource, from its invocation, the kinds its ending is handed over as, the message its result ends
    /// with, the message a fault becomes, and the job. Each start hands the job a stop signal of its own and an
    /// emitter that takes each event with its message kind, as a resource's own emitter does (DECISIONS.md D42.7).
    /// One ending: a job that returns sends one end, a job that throws (or is cancelled without being asked) sends
    /// one fault, and a job that was stopped sends neither, nor any event of any kind after the stop. Stopping is
    /// asked, not forced: the job polls the signal, or releases what it waits on with `onStop`, or passes it on; a job
    /// that cannot stop part-way runs on, and nothing it sends after the stop is delivered.
    let started
        (invocation: Invocation)
        (kinds: RunKinds)
        (ended: 'result -> 'msg)
        (faulted: exn -> 'msg)
        (job: CancellationToken -> Deliver<'msg> -> Async<'result>)
        : Started<'msg> =
        {
            Invocation = invocation
            Start =
                fun deliver ->
                    let stop = new CancellationTokenSource()
                    let gate = obj ()
                    // Running, then Stopped or Ended, once: whichever comes first is the run's only ending, so a stop
                    // racing the end on .NET gives at most one, and nothing is sent after either.
                    let mutable state = Running

                    let leave next =
                        lock gate (fun () ->
                            let wasRunning = state = Running

                            if wasRunning then
                                state <- next

                            wasRunning)

                    let emit kind msg =
                        if lock gate (fun () -> state = Running) then
                            deliver kind msg

                    let finishWith kind msg =
                        if leave Ended then
                            deliver kind msg

                    Async.StartWithContinuations(
                        async.Delay(fun () -> job stop.Token emit),
                        (fun result -> finishWith kinds.End (ended result)),
                        (fun ex -> finishWith kinds.Fault (faulted ex)),
                        // Cancelled: by its stop, when the stop came first and nothing is sent; otherwise by something
                        // of its own, which is a fault, so the run still has its one ending.
                        (fun cancelled -> finishWith kinds.Fault (faulted cancelled)),
                        stop.Token
                    )

                    { new IDisposable with
                        member _.Dispose() =
                            if leave Stopped then
                                stop.Cancel()
                    }
        }
