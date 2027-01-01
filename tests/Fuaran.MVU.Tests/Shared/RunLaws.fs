// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 Diametrical Ltd

/// The laws of a long job run as a resource (Phase 899, `DECISIONS.md` D42): the model's half (`Run.start`,
/// `finish`, `stop`, `resource`) and the host's (`Run.started`, `Run.onStop`), each case driving the job by hand, so a
/// whole run, its stop and its ending are decided by the test and nothing waits. Host-neutral: the Expecto suite and
/// the Node runner both run `cases`; the race of a stop with an ending is .NET's (`dotnetCases`).
module Fuaran.MVU.Tests.RunLaws

open System
open System.Threading
open Fuaran.MVU
open Fuaran.MVU.Tests.Check

type private Msg =
    | Event of int
    | Progress of int
    | Ended of string
    | Faulted of string

let private kinds: RunKinds = { End = "end"; Fault = "fault" }

let private invocation: Invocation = {
    Kind = "run"
    Args = None
    Destination = Local
}

/// Resume a suspended job now, and wait until it has run to its next wait or its ending. On .NET a continuation
/// called from inside an async (as a test body under Expecto is) is queued to the thread pool, so it is called from a
/// thread of its own, which runs it at once, and joined; under Fable it runs at once where it is called.
let private resumeNow (k: unit -> unit) =
#if FABLE_COMPILER
    k ()
#else
    let thread = Thread(fun () -> k ())
    thread.Start()
    thread.Join()
#endif

/// A job's result the test hands over by hand, as a callback-shaped host does: the job is this one wait and
/// nothing after it, so no step of the async machinery stands between the answer and the helper.
type private Pending() =
    let mutable answer: (string -> unit) option = None
    let mutable raise: (exn -> unit) option = None
    let mutable cancel: (OperationCanceledException -> unit) option = None

    member _.Job: Async<string> =
        Async.FromContinuations(fun (ok, error, cancelled) ->
            answer <- Some ok
            raise <- Some error
            cancel <- Some cancelled)

    member _.Return(value: string) =
        resumeNow (fun () -> answer.Value value)

    member _.Throw(ex: exn) = resumeNow (fun () -> raise.Value ex)
    member _.Cancel(ex: OperationCanceledException) = resumeNow (fun () -> cancel.Value ex)

/// A place a job waits until the test, or the job's stop, lets it go on.
type private Latch() =
    let mutable resume: (unit -> unit) option = None

    member _.Wait: Async<unit> =
        Async.FromContinuations(fun (ok, _, _) -> resume <- Some ok)

    member _.Waiting = resume.IsSome

    member _.Release() =
        match resume with
        | Some k ->
            resume <- None
            resumeNow k
        | None -> ()

    /// Let it go on from where this is called, without waiting for it: what a stop's release does, because on
    /// .NET disposing a registration waits for a release still running on another thread.
    member _.ReleaseInPlace() =
        match resume with
        | Some k ->
            resume <- None
            k ()
        | None -> ()

/// What a run handed over, in order, with the kind each was handed over as.
let private recorder () =
    let got = ResizeArray<string * Msg>()
    got, (fun (kind: string) (msg: Msg) -> lock got (fun () -> got.Add(kind, msg)))

let private startedOf (job: CancellationToken -> Deliver<Msg> -> Async<string>) : Started<Msg> =
    Run.started invocation kinds Ended (fun ex -> Faulted ex.Message) job

let private endings (got: ResizeArray<string * Msg>) =
    got
    |> Seq.filter (fun (kind, _) -> kind = kinds.End || kind = kinds.Fault)
    |> Seq.length

/// The model's half, over a run of strings.
let private model: Case list = [
    case "model: start takes the next number, from idle and over a run in flight" (fun expect ->
        let one = Run.idle |> Run.start "a"
        let two = one |> Run.start "b"
        expect "first is 1" (one = Run.Running(1, "a"))
        expect "second is 2" (two = Run.Running(2, "b"))
        expect "after a finish the next is 3" (two |> Run.finish 2 |> Run.start "c" = Run.Running(3, "c")))
    case "model: finish for an old number changes nothing" (fun expect ->
        let run = Run.idle |> Run.start "a" |> Run.start "b"
        expect "the run in flight stays" (Run.finish 1 run = run)
        expect "its own number ends it" (Run.finish 2 run = Run.Idle 2)
        expect "idle stays idle" (Run.finish 2 (Run.Idle 2) = Run.Idle 2))
    case "model: stop leaves idle, and idle stays idle" (fun expect ->
        let run = Run.idle |> Run.start "a"
        expect "stopped" (Run.stop run = Run.Idle 1)
        expect "not running" (not (Run.isRunning (Run.stop run)))
        expect "idle" (Run.stop (Run.Idle 4) = Run.Idle 4))
    case "model: the listing's entry is keyed by the number, and none when idle" (fun expect ->
        let run = Run.idle |> Run.start "a" |> Run.start "b"
        let entry = Run.resource "job" (fun n input -> n, input) run
        expect "keyed by name and number" (entry = Some(ResourceKey [ "job"; "2" ], (2, "b")))
        expect "none when idle" (Run.resource "job" (fun n input -> n, input) (Run.stop run) = None))
]

/// The host's half: `started` and `onStop`, each start driven by hand.
let private host: Case list = [
    case "a job's events arrive in order and then its end" (fun expect ->
        let latch = Latch()
        let got, deliver = recorder ()

        let started =
            startedOf (fun _ emit -> async {
                emit "event" (Event 1)
                do! latch.Wait
                emit "event" (Event 2)
                return "done"
            })

        started.Start deliver |> ignore
        expect "the first event, before the wait" (List.ofSeq got = [ "event", Event 1 ])
        latch.Release()

        expect
            "both events, then one end"
            (List.ofSeq got = [ "event", Event 1; "event", Event 2; "end", Ended "done" ]))
    case "stopping raises that job's signal and no other's" (fun expect ->
        let signals = ResizeArray<CancellationToken>()

        let started =
            startedOf (fun stop _ -> async {
                signals.Add stop
                do! Latch().Wait
                return "x"
            })

        let _, deliver = recorder ()
        let first = started.Start deliver
        let _second = started.Start deliver
        first.Dispose()
        expect "the first's signal is raised" signals[0].IsCancellationRequested
        expect "the second's is not" (not signals[1].IsCancellationRequested))
    case "a stop while the job waits releases it" (fun expect ->
        let latch = Latch()
        let mutable released = false
        let got, deliver = recorder ()

        let started =
            startedOf (fun stop _ -> async {
                use _ =
                    Run.onStop stop (fun () ->
                        released <- true
                        latch.ReleaseInPlace())

                do! latch.Wait
                return "after"
            })

        let handle = started.Start deliver
        expect "it waits" latch.Waiting
        handle.Dispose()
        expect "the stop released it" released
        expect "no longer waiting" (not latch.Waiting)
        expect "and the stopped job sent nothing" (got.Count = 0))
    case "a second run started before a stopped first one returns does not clear the first one's signal" (fun expect ->
        let signals = ResizeArray<CancellationToken>()
        let pendings = ResizeArray<Pending>()

        let started =
            startedOf (fun stop _ ->
                let pending = Pending()
                signals.Add stop
                pendings.Add pending
                pending.Job)

        let firstGot, firstDeliver = recorder ()
        let secondGot, secondDeliver = recorder ()
        let first = started.Start firstDeliver
        first.Dispose()
        started.Start secondDeliver |> ignore
        expect "the first's signal is still raised" signals[0].IsCancellationRequested
        expect "the second's is not" (not signals[1].IsCancellationRequested)
        pendings[0].Return "late"
        expect "the first, returning late, sends nothing" (firstGot.Count = 0)
        pendings[1].Return "on time"
        expect "the second ends" (List.ofSeq secondGot = [ "end", Ended "on time" ]))
    case "a throw gives one fault and no end" (fun expect ->
        let got, deliver = recorder ()

        (startedOf (fun _ emit -> async {
            emit "event" (Event 1)
            failwith "boom"
            return "never"
        }))
            .Start
            deliver
        |> ignore

        expect "one event, then one fault" (List.ofSeq got = [ "event", Event 1; "fault", Faulted "boom" ])
        let early, deliverEarly = recorder ()
        (startedOf (fun _ _ -> failwith "early")).Start deliverEarly |> ignore
        expect "a job that throws before its first step: one fault" (List.ofSeq early = [ "fault", Faulted "early" ]))
    case "a stopped job gives neither an end nor a fault" (fun expect ->
        let returning = Pending()
        let got, deliver = recorder ()
        (startedOf (fun _ _ -> returning.Job)).Start deliver |> fun h -> h.Dispose()
        returning.Return "late"
        expect "a return after the stop sends nothing" (got.Count = 0)
        let throwing = Pending()
        let thrown, deliverThrown = recorder ()

        (startedOf (fun _ _ -> throwing.Job)).Start deliverThrown
        |> fun h -> h.Dispose()

        throwing.Throw(InvalidOperationException "after the stop")
        expect "a throw after the stop sends nothing" (thrown.Count = 0))
    case "stopping twice is harmless, and stopping after the end sends nothing" (fun expect ->
        let signals = ResizeArray<CancellationToken>()
        let got, deliver = recorder ()

        let twice =
            (startedOf (fun stop _ -> async {
                signals.Add stop
                do! Latch().Wait
                return "x"
            }))
                .Start
                deliver

        twice.Dispose()
        twice.Dispose()
        expect "raised" signals[0].IsCancellationRequested
        expect "nothing sent" (got.Count = 0)
        let ended, deliverEnded = recorder ()
        let finished = (startedOf (fun _ _ -> async { return "done" })).Start deliverEnded
        finished.Dispose()
        finished.Dispose()
        expect "the one end, and nothing after it" (List.ofSeq ended = [ "end", Ended "done" ]))
    case "an event the job emits after it was stopped is not delivered: the helper drops it" (fun expect ->
        let mutable emitter: Deliver<Msg> = fun _ _ -> ()
        let got, deliver = recorder ()

        let handle =
            (startedOf (fun _ emit ->
                emitter <- emit
                Pending().Job))
                .Start
                deliver

        emitter "event" (Event 1)
        handle.Dispose()
        emitter "event" (Event 2)
        emitter "progress" (Progress 3)
        expect "only the event before the stop, whatever kind came after" (List.ofSeq got = [ "event", Event 1 ]))
    case "a job's events of several kinds each arrive under their own kind, in order, before the end" (fun expect ->
        let latch = Latch()
        let got, deliver = recorder ()

        let started =
            startedOf (fun _ emit -> async {
                emit "progress" (Progress 1)
                emit "event" (Event 2)
                do! latch.Wait
                emit "progress" (Progress 3)
                return "done"
            })

        started.Start deliver |> ignore
        latch.Release()

        expect
            (sprintf "each under its own kind, then the end: got %A" (List.ofSeq got))
            (List.ofSeq got = [
                "progress", Progress 1
                "event", Event 2
                "progress", Progress 3
                "end", Ended "done"
            ]))
    case "a job that completes inside Start still gives its events and one end" (fun expect ->
        let got, deliver = recorder ()

        (startedOf (fun _ emit -> async {
            emit "event" (Event 1)
            emit "event" (Event 2)
            return "at once"
        }))
            .Start
            deliver
        |> ignore

        expect
            "both events and the end, before Start returned"
            (List.ofSeq got = [ "event", Event 1; "event", Event 2; "end", Ended "at once" ]))
    case "a cancellation the job was not asked for gives one fault" (fun expect ->
        let pending = Pending()
        let got, deliver = recorder ()
        (startedOf (fun _ _ -> pending.Job)).Start deliver |> ignore
        pending.Cancel(OperationCanceledException "its own")
        expect "one fault" (List.ofSeq got = [ "fault", Faulted "its own" ]))
    case "onStop on a signal already raised releases at once, and once" (fun expect ->
        use source = new CancellationTokenSource()
        source.Cancel()
        let mutable calls = 0
        use _ = Run.onStop source.Token (fun () -> calls <- calls + 1)
        expect (sprintf "called once, got %d" calls) (calls = 1))
    case "onStop disposed before the stop is not called" (fun expect ->
        use source = new CancellationTokenSource()
        let mutable calls = 0
        let registration = Run.onStop source.Token (fun () -> calls <- calls + 1)
        registration.Dispose()
        source.Cancel()
        expect (sprintf "not called, got %d" calls) (calls = 0))
]

// ---- Through the runtime: one streamed job from start to end, then a stop --------------------------------------

type private JobMsg =
    | Go of string
    | Stop
    | Line of number: int * string
    | Done of number: int * string
    | Failed of number: int * string

type private JobModel = { Job: Run<string>; Lines: string list }

let private runtimeCases: Case list = [
    case "through the runtime: a run's events, its end, and a stop that raises its signal" (fun expect ->
        let pendings =
            System.Collections.Generic.Dictionary<int, Pending * CancellationToken>()

        let emitters = System.Collections.Generic.Dictionary<int, Deliver<JobMsg>>()

        let comp: Component<unit, JobModel, JobMsg, unit, int * string, unit> =
            Component.plain
                (fun () -> { Job = Run.idle; Lines = [] }, [])
                (fun msg m ->
                    match msg with
                    | Go input -> { m with Job = Run.start input m.Job }, []
                    | Stop -> { m with Job = Run.stop m.Job }, []
                    | Line(_, line) -> { m with Lines = m.Lines @ [ line ] }, []
                    | Done(n, result) ->
                        {
                            Job = Run.finish n m.Job
                            Lines = m.Lines @ [ result ]
                        },
                        []
                    | Failed(n, why) ->
                        {
                            Job = Run.finish n m.Job
                            Lines = m.Lines @ [ "failed: " + why ]
                        },
                        [])
                (fun m ->
                    Run.resource "job" (fun n input -> n, input) m.Job
                    |> Option.toList
                    |> Map.ofList)
                ignore

        let kind: EffectKind = {
            Id = "run"
            Shape = Stream
            Classes = Set.empty
            Determinism = Set.empty
            Answers = FirstParty
            Replies = [ "line"; kinds.End; kinds.Fault ]
        }

        let interpreter =
            Interpreter.create [ kind ] (fun () -> invalidOp "no effects") (fun _ (n, input) ->
                Run.started invocation kinds (fun r -> Done(n, r)) (fun ex -> Failed(n, ex.Message)) (fun stop emit ->
                    let pending = Pending()
                    pendings[n] <- (pending, stop)
                    emitters[n] <- emit
                    emit "line" (Line(n, "started " + input))
                    pending.Job))

        let reports = ResizeArray<Report<JobMsg, unit, int * string>>()

        let host = {
            Host.create Decide.allowAll (fun () -> 1L) 1UL ignore with
                Report = reports.Add
        }

        let runtime = Runtime(comp, interpreter, host, ())
        runtime.Start()
        let user = User "u"
        runtime.Dispatch(Go "a", user) |> ignore
        expect "running" (runtime.Model.Job = Run.Running(1, "a"))
        expect "its resource runs" (runtime.Running.Count = 1)
        let first = emitters[1]
        first "line" (Line(1, "half way"))
        (fst pendings[1]).Return "a done"
        expect "idle after the end" (runtime.Model.Job = Run.Idle 1)
        expect "its resource stopped" (runtime.Running.IsEmpty)
        expect "the events, then the end" (runtime.Model.Lines = [ "started a"; "half way"; "a done" ])
        expect "the end stopped nothing that was running" (not (snd pendings[1]).IsCancellationRequested)
        runtime.Dispatch(Go "b", user) |> ignore
        runtime.Dispatch(Stop, user) |> ignore
        expect "the stop raised the second run's signal" (snd pendings[2]).IsCancellationRequested
        expect "idle after the stop" (runtime.Model.Job = Run.Idle 2)
        let second = emitters[2]
        second "line" (Line(2, "too late"))
        (fst pendings[2]).Return "b done"

        expect
            "nothing the stopped run sent arrived"
            (runtime.Model.Lines = [ "started a"; "half way"; "a done"; "started b" ])

        expect
            "and nothing was refused: the helper sent nothing after the stop"
            (reports
             |> Seq.forall (fun r ->
                 match r with
                 | EnvelopeNotAccepted _ -> false
                 | _ -> true)))
]

let private undeclared: Case list = [
    case
        "through the runtime: an event kind the host did not declare is refused, and the run's declared kinds arrive"
        (fun expect ->
            let pending = Pending()

            let comp: Component<unit, JobModel, JobMsg, unit, int * string, unit> =
                Component.plain
                    (fun () -> { Job = Run.idle; Lines = [] }, [])
                    (fun msg m ->
                        match msg with
                        | Go input -> { m with Job = Run.start input m.Job }, []
                        | Line(_, line) -> { m with Lines = m.Lines @ [ line ] }, []
                        | Done(n, result) ->
                            {
                                Job = Run.finish n m.Job
                                Lines = m.Lines @ [ result ]
                            },
                            []
                        | _ -> m, [])
                    (fun m ->
                        Run.resource "job" (fun n input -> n, input) m.Job
                        |> Option.toList
                        |> Map.ofList)
                    ignore

            let kind: EffectKind = {
                Id = "run"
                Shape = Stream
                Classes = Set.empty
                Determinism = Set.empty
                Answers = FirstParty
                Replies = [ "line"; kinds.End; kinds.Fault ]
            }

            let interpreter =
                Interpreter.create [ kind ] (fun () -> invalidOp "no effects") (fun _ (n, _) ->
                    Run.started
                        invocation
                        kinds
                        (fun r -> Done(n, r))
                        (fun ex -> Failed(n, ex.Message))
                        (fun _ emit ->
                            emit "line" (Line(n, "declared"))
                            emit "chatter" (Line(n, "undeclared"))
                            emit "line" (Line(n, "declared again"))
                            pending.Job))

            let reports = ResizeArray<Report<JobMsg, unit, int * string>>()

            let host = {
                Host.create Decide.allowAll (fun () -> 1L) 1UL ignore with
                    Report = reports.Add
            }

            let runtime = Runtime(comp, interpreter, host, ())
            runtime.Start()
            runtime.Dispatch(Go "a", User "u") |> ignore
            pending.Return "done"

            let refused =
                reports
                |> Seq.choose (fun r ->
                    match r with
                    | EnvelopeNotAccepted(ReplyUndeclared(kind, reply), _, _) -> Some(kind, reply)
                    | _ -> None)
                |> List.ofSeq

            expect (sprintf "one refusal, of the undeclared kind: got %A" refused) (refused = [ "run", "chatter" ])

            expect
                (sprintf "the declared events and the end arrived: got %A" runtime.Model.Lines)
                (runtime.Model.Lines = [ "declared"; "declared again"; "done" ])

            expect "the run ended" (runtime.Model.Job = Run.Idle 1))
]

let cases: Case list = model @ host @ runtimeCases @ undeclared

#if !FABLE_COMPILER
/// .NET only: a stop racing the end, on two threads, gives at most one ending.
let dotnetCases: Case list = [
    case "on .NET, a stop racing the end gives at most one ending" (fun expect ->
        let mutable worst = 0

        for round in 1..1000 do
            let pending = Pending()
            let got, deliver = recorder ()
            let handle = (startedOf (fun _ _ -> pending.Job)).Start deliver
            use ready = new Barrier(2)

            let other =
                Thread(fun () ->
                    ready.SignalAndWait()

                    if round % 2 = 0 then
                        pending.Return "end"
                    else
                        pending.Throw(InvalidOperationException "fault"))

            other.Start()
            ready.SignalAndWait()
            handle.Dispose()
            other.Join()
            worst <- max worst (endings got)

        expect (sprintf "at most one ending, the worst round gave %d" worst) (worst <= 1))
]
#endif
