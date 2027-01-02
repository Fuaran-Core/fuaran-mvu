// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 Diametrical Ltd

namespace Fuaran.MVU

open System

/// What an effect kind is: one answer, none, or a resource.
type Shape =
    | Call
    | Signal
    | Stream

/// What a kind's performer reads that a replay must record.
type DeterminismSource =
    | Clock
    | Random
    | Network

/// Whose content a kind's answer is: the runtime authors the reply from it (rule 2), so nothing a
/// performer or a client sends can set the author. A reply to a model call is the agent's (`FromModel`: the
/// model, its version and the id it acts under), a reply from outside the trust boundary is foreign
/// (`Untrusted`), and a reply from the application's own contract is the host's (`FirstParty`).
type Trust =
    | FirstParty
    | Untrusted of who: string
    | FromModel of model: string * version: string * id: string

/// A kind, registered once by the host. Its classes are fixed here: an effect names its kind and cannot
/// state its own class per call.
type EffectKind = {
    /// Minted by the host, namespaced by module.
    Id: string
    Shape: Shape
    /// Authority classes, from the host's vocabulary.
    Classes: Set<string>
    Determinism: Set<DeterminismSource>
    /// Whose content an answer is.
    Answers: Trust
    /// The message kinds an answer may be: a call's reply, or an event of a resource started under the kind. A
    /// performer names the kind of each message it hands over, and the runtime refuses, at acceptance, a message
    /// whose kind this list does not name (`NotAccepted.ReplyUndeclared`). An empty list declares no answer at all.
    Replies: string list
}

/// Where an invocation goes.
type Destination =
    | Local
    | Remote of origin: string

/// What a performer is asked to do, as the gate sees it: the kind, the arguments in their canonical text,
/// and the destination.
type Invocation = {
    Kind: string
    Args: string option
    Destination: Destination
}

/// Where a committed effect sits: the sequence number of the step that emitted it, and its position among that
/// step's effects in emission order, from zero. No two effects of a session share a placement, and a restore that
/// sends an outstanding effect again hands it the placement it was first emitted under, so a performer can make a
/// key from it that is the same on every attempt (DECISIONS.md D35).
type Placement = { Sequence: int64; Position: int }

/// How a performer hands a message over: with the message kind it is, which the runtime checks against the
/// `Replies` of the kind it answers for, and the message itself.
type Deliver<'msg> = string -> 'msg -> unit

/// How a performed effect answers: exactly one message, delivered through the callback it is handed, or
/// none. An answer is a new message, accepted and decided on its own; a performer never answers into the
/// step that emitted it.
type Performance<'msg> =
    | Reply of (Deliver<'msg> -> unit)
    | Signal of (unit -> unit)

/// An effect, interpreted: its invocation and its performer, from one function so the two cannot disagree.
/// `Perform` is handed the effect's placement when the committed step hands it over.
type Handled<'msg> = {
    Invocation: Invocation
    Perform: Placement -> Performance<'msg>
}

/// A resource, interpreted: its invocation and how to start it. `Start` is handed the emitter for its
/// instance, which takes each event with its message kind, and returns what stops it.
type Started<'msg> = {
    Invocation: Invocation
    Start: Deliver<'msg> -> IDisposable
}

module Handled =

    /// A child's handled effect in the parent's message type.
    let mapMsg (f: 'a -> 'b) (handled: Handled<'a>) : Handled<'b> = {
        Invocation = handled.Invocation
        Perform =
            fun placement ->
                match handled.Perform placement with
                | Reply perform -> Reply(fun deliver -> perform (fun kind msg -> deliver kind (f msg)))
                | Signal perform -> Signal perform
    }

module Started =

    /// A child's started resource in the parent's message type.
    let mapMsg (f: 'a -> 'b) (started: Started<'a>) : Started<'b> = {
        Invocation = started.Invocation
        Start = fun emit -> started.Start(fun kind msg -> emit kind (f msg))
    }

/// Why a step was refused, handed to the interpreter's `Refused`, which may give the component a message.
type Refusal<'effect> =
    /// The decision was deny.
    | Denied of reason: string
    /// `update` threw while the chain was computed.
    | UpdateThrew of exn
    /// The chain reached its fuel bound: a follow-up loop, refused whole.
    | ChainTooLong of limit: int
    /// An effect of the step names a kind the interpreter has not registered, so its reply could not be
    /// authored.
    | Unregistered of kind: string
    /// A performer threw when the committed step's effect was handed over.
    | PerformerThrew of effect: 'effect * exn
    /// An approval arrived, the chain was computed again, and its effects or plan no longer matched.
    | Stale
    /// A parked step was rejected.
    | Rejected
    /// A parked step was resolved as cancelled by termination.
    | Cancelled
    /// The interpreter threw while it described the step: its `Effect`, for an effect of the chain, or its `Resource`,
    /// for a resource the step would start. The step had not committed, so nothing of it was performed or started.
    | DescriptionThrew of exn

/// Why the runtime did not accept an envelope; the producer is told.
type NotAccepted =
    | Terminated
    /// The source's liveness token is revoked: a stopped resource instance, a one-shot effect answering
    /// twice, an in-flight reply after termination.
    | Revoked
    /// The bounded queue is full.
    | QueueFull
    /// A performer handed over a message of a kind that the `Replies` of the kind it answers for does not list:
    /// that kind's id, and the message kind the performer named. The message is never dispatched; an effect's one
    /// answer is spent.
    | ReplyUndeclared of kind: string * reply: string

/// The host's interpreter: the kinds it registers, one function per effect and per resource returning the
/// invocation and the performer, and the three hooks. The runtime calls `Effect` and `Resource` to describe a step
/// before it is decided, and a throw from either refuses that step (`Refusal.DescriptionThrew`); it calls `Resource`
/// once more to start what a committed step starts, where a throw holds the key (`Lost`).
type Interpreter<'msg, 'effect, 'resource> = {
    Kinds: EffectKind list
    Effect: 'effect -> Handled<'msg>
    Resource: ResourceKey -> 'resource -> Started<'msg>
    /// The step was refused: the gate said no, `update` or the step's description threw, the chain was too long; or a
    /// performer of a committed step threw. The message returned is authored by the host.
    Refused: Refusal<'effect> -> 'msg option
    /// A resource's start threw; the key is held under that description until it changes.
    Lost: ResourceKey -> 'resource -> exn -> 'msg option
    /// The drain found the queue empty; a performer that batches flushes here, and may accept more.
    DrainEnded: unit -> unit
}

module Interpreter =

    /// An interpreter from its kinds and its two functions, with the hooks doing nothing.
    let create
        (kinds: EffectKind list)
        (effect: 'effect -> Handled<'msg>)
        (resource: ResourceKey -> 'resource -> Started<'msg>)
        : Interpreter<'msg, 'effect, 'resource> =
        {
            Kinds = kinds
            Effect = effect
            Resource = resource
            Refused = fun _ -> None
            Lost = fun _ _ _ -> None
            DrainEnded = ignore
        }

    /// A kind by its id.
    let tryKind (id: string) (interpreter: Interpreter<'msg, 'effect, 'resource>) : EffectKind option =
        interpreter.Kinds |> List.tryFind (fun k -> k.Id = id)

    /// A list of kinds by id, read once into an index: what `tryKind` answers, the first of two kinds with one id
    /// included, for a caller that asks at every step.
    let internal indexKinds (kinds: EffectKind list) : string -> EffectKind option =
        let byId = Collections.Generic.Dictionary<string, EffectKind option>()

        for kind in kinds do
            // A dictionary takes no null for a key.
            if not (isNull kind.Id || byId.ContainsKey kind.Id) then
                byId.Add(kind.Id, Some kind)

        fun id ->
            if isNull id then
                kinds |> List.tryFind (fun k -> isNull k.Id)
            else
                match byId.TryGetValue id with
                | true, kind -> kind
                | _ -> None
