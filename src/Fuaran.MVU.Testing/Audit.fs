// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 Diametrical Ltd

namespace Fuaran.MVU.Testing

open System
open Fuaran.MVU

/// What a performer under audit touched, by authority class. A host's test is handed one for each sample and builds
/// its interpreter from capabilities that record here: its send function wrapped under `egress`, its store's write
/// under `writes`, and so on through the classes its kinds use. The recorder knows class names and nothing else, so a
/// capability of any library can be wrapped.
[<Sealed>]
type AuditRecorder internal () =
    let sync = obj ()
    let mutable touched: Set<string> = Set.empty

    /// Record that a capability of class `cls` was used: for one that is not a function, or a stand-in written here.
    member _.Touch(cls: string) : unit =
        lock sync (fun () -> touched <- Set.add cls touched)

    /// `f`, recording `cls` each time it is called, before it runs. A function of several arguments may be
    /// recorded as soon as it is given the first (on .NET it is), and is recorded by the time it is given the last.
    member this.Wrap(cls: string, f: 'a -> 'b) : 'a -> 'b =
        fun argument ->
            this.Touch cls
            f argument

    /// The classes touched so far.
    member _.Touched: Set<string> = lock sync (fun () -> touched)

/// What an audit found of one kind.
type KindAudit = {
    /// The kind's id.
    KindId: string
    /// How many samples were performed under the kind. None is unaudited, which is not clean.
    Samples: int
    /// The classes the kind declares.
    Declared: Set<string>
    /// The classes its performers touched. A declared class missing here is allowed, and worth a look: the samples did
    /// not reach it, or the capability behind it is not wrapped.
    Touched: Set<string>
    /// Why what the samples touched may not be all of it: a performer threw, or the interpreter registers no such kind.
    Faults: string list
} with

    /// The classes its performers touched that the kind does not declare.
    member this.Undeclared: Set<string> = Set.difference this.Touched this.Declared

/// One performed sample: the kind it was described under, its own recorder, what went wrong, and what stops it.
type internal AuditSample = {
    Under: string
    Recorder: AuditRecorder
    Faults: ResizeArray<string>
    mutable Running: IDisposable option
} with

    /// Run a part of the sample. A throw is a fault of the sample and not of the audit: the runtime reports a performer
    /// that throws and goes on.
    member this.Attempt(part: unit -> unit) =
        try
            part ()
        with ex ->
            this.Faults.Add(sprintf "a performer threw, so the audit did not see all of it: %s" ex.Message)

/// An audit whose samples have been performed and whose resources are still running: what `Audit.start` gives, so that
/// a test can let happen what its performers left for later before it asks for the answer.
[<Sealed>]
type AuditRun internal (kinds: EffectKind list, samples: AuditSample list) =

    /// Stop the resources and answer: a line for each kind the interpreter registers, in its order, then one for each
    /// kind a sample named and the interpreter does not register. What a performer touches after this is not in it.
    member _.Finish() : KindAudit list =
        for sample in samples do
            match sample.Running with
            | Some running ->
                sample.Running <- None
                sample.Attempt running.Dispose
            | None -> ()

        let audited (id: string) (declared: Set<string>) (faults: string list) : KindAudit =
            let own = samples |> List.filter (fun sample -> sample.Under = id)

            {
                KindId = id
                Samples = own.Length
                Declared = declared
                Touched = own |> List.map (fun sample -> sample.Recorder.Touched) |> Set.unionMany
                Faults = faults @ List.collect (fun sample -> List.ofSeq sample.Faults) own
            }

        let unregistered =
            samples
            |> List.map (fun sample -> sample.Under)
            |> List.distinct
            |> List.except (kinds |> List.map (fun kind -> kind.Id))

        [
            for kind in kinds do
                audited kind.Id kind.Classes []
            for id in unregistered do
                audited id Set.empty [ "the interpreter registers no such kind" ]
        ]

/// The performer audit (DECISIONS.md D51). The gate decides a step from the classes its kinds declare, and nothing in
/// the runtime checks that a kind's performer keeps to them: one registered without `egress` whose performer makes a
/// call out is decided wrongly. The audit runs the host's own performers over capabilities that record their class, and
/// answers what each kind's performers touched against what the kind declares. It calls no gate and no runtime.
///
/// It sees what passes through a wrapped capability, and nothing else. It cannot see:
///
/// - a call that goes round the wrapped capabilities: a performer that opens its own connection, or holds the store
///   itself, passes;
/// - a path the samples do not take, in a performer that branches on its arguments or on what it is answered;
/// - a call made after the audit is finished;
/// - whether the class a capability was wrapped under is the right one.
///
/// So a clean audit is evidence about the samples performed, and no proof that a performer keeps to its kind.
module Audit =

    /// Perform every sample once, and leave the audit open. `build` makes the host's interpreter from capabilities
    /// wrapped by the recorder it is given; it is called once for each sample, and once more to read the kinds. Each
    /// sample is performed as the runtime would perform it, with the drain ended after it, and every answer and event is
    /// discarded. A resource is started here and stopped by `Finish`.
    ///
    /// A performer built on promises makes its later calls after this returns, so let them happen (await them, run the
    /// stand-in's queue, fire its events) and then call `Finish`.
    ///
    /// A wrapped capability used while the interpreter is being built is charged to every sample, since the audit cannot
    /// tell which performer it was for.
    let start
        (build: AuditRecorder -> Interpreter<'msg, 'effect, 'resource>)
        (effects: 'effect list)
        (resources: (ResourceKey * 'resource) list)
        : AuditRun =
        let perform
            (interpreter: Interpreter<'msg, 'effect, 'resource>)
            (recorder: AuditRecorder)
            (kind: string)
            (run: AuditSample -> unit)
            =
            let sample = {
                Under = kind
                Recorder = recorder
                Faults = ResizeArray()
                Running = None
            }

            sample.Attempt(fun () -> run sample)
            sample.Attempt interpreter.DrainEnded
            sample

        let effect (index: int) (effect: 'effect) =
            let recorder = AuditRecorder()
            let interpreter = build recorder
            let handled = interpreter.Effect effect

            perform interpreter recorder handled.Invocation.Kind (fun _ ->
                // A placement of its own, so a performer that keys on it takes no two samples for one.
                match
                    handled.Perform {
                        Sequence = int64 index + 1L
                        Position = 0
                    }
                with
                | Reply run -> run (fun _ _ -> ())
                | Signal run -> run ())

        let resource (key: ResourceKey, resource: 'resource) =
            let recorder = AuditRecorder()
            let interpreter = build recorder
            let started = interpreter.Resource key resource

            perform interpreter recorder started.Invocation.Kind (fun sample ->
                sample.Running <- Some(started.Start(fun _ _ -> ())))

        let kinds = (build (AuditRecorder())).Kinds
        AuditRun(kinds, List.mapi effect effects @ List.map resource resources)

    /// `start` and then `Finish`, with nothing between: for performers whose every call is made before they return, as
    /// over a stand-in that answers at once.
    let run
        (build: AuditRecorder -> Interpreter<'msg, 'effect, 'resource>)
        (effects: 'effect list)
        (resources: (ResourceKey * 'resource) list)
        : KindAudit list =
        (start build effects resources).Finish()

    /// The audit's failures, as sentences; none is a pass. Each class a kind's performers touched and the kind does not
    /// declare, each kind with no sample, and each fault, by the kind's id. A host that knowingly leaves a kind
    /// unsampled reads the audit itself.
    let failures (audited: KindAudit list) : string list = [
        for kind in audited do
            for cls in kind.Undeclared do
                sprintf "%s: its performer touched the class %s, which the kind does not declare" kind.KindId cls

            if kind.Samples = 0 then
                sprintf "%s: unaudited, no sample of it was performed" kind.KindId

            for fault in kind.Faults do
                sprintf "%s: %s" kind.KindId fault
    ]
