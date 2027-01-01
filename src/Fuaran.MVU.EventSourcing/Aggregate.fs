// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 Diametrical Ltd

namespace Fuaran.MVU.EventSourcing

open Fuaran.Core

/// A kind of aggregate: its logic, its events' codec and the hash its streams are chained under. One value serves every
/// stream of the kind.
type Aggregate<'cmd, 'event, 'state, 'rej> = {
    Decider: Decider<'cmd, 'event, 'state, 'rej>
    Codec: EventCodec<'event>
    HashFn: HashFn
}

/// One aggregate as it stood at one head of its stream: what a command is decided against.
type Current<'state> = {
    /// The fold of `Evolve` over the stream's events up to `Tip`.
    State: 'state
    /// Where the next record hangs: how many records there are, and the hash of the last.
    Tip: Anchor
    /// Every command that has landed up to `Tip`.
    Keys: KeyIndex
}

/// What a handled command came to.
[<RequireQualifiedAccess>]
type Handled<'event, 'state> =
    /// The events it decided, chained: the aggregate after them, and the new records alone. No records when the command
    /// decided no events, and then the aggregate is as it was and the key is not taken.
    | Appended of current: Current<'state> * records: OpRecord<Fact<'event>> list
    /// This command had landed already. `existing` is the first record it produced. Nothing was decided again.
    | Duplicate of existing: EntryRef

/// Why a command chained nothing.
[<RequireQualifiedAccess>]
type Refused<'rej> =
    /// `Decide` said no, of the state it was handed. A caller whose state is old catches up and asks again.
    | Rejected of 'rej
    /// The stream is not where the state was read: the head expected and the head there is. Read the tail and decide
    /// again.
    | Stale of expected: string * actual: string

/// Records that do not follow the aggregate they were handed to: the place they should hang from, and the place they do.
type Detached = { Expected: Anchor; Found: Anchor }

module internal Detached =

    let describe (detached: Detached) : string =
        sprintf
            "the stream does not follow what was read: a record after place %d was expected, and one after place %d was found"
            detached.Expected.Seq
            detached.Found.Seq

module Aggregate =

    /// An aggregate kind whose streams are chained under SHA-256 (`OpStream.sha256Hash`).
    let create
        (decider: Decider<'cmd, 'event, 'state, 'rej>)
        (codec: EventCodec<'event>)
        : Aggregate<'cmd, 'event, 'state, 'rej> =
        {
            Decider = decider
            Codec = codec
            HashFn = OpStream.sha256Hash
        }

    /// The aggregate's stream as Core takes one, so Core's verbs (the line reader, snapshots, compaction,
    /// attestation) apply to it unchanged. Its reducer is `Evolve`, and never refuses.
    let stream (aggregate: Aggregate<'cmd, 'event, 'state, 'rej>) : Stream<Fact<'event>, 'state, Never> =
        let facts = Facts.stream aggregate.HashFn aggregate.Codec

        OpStream.ofConfig facts.Config facts.HashFn {
            Apply = fun fact state -> Ok(aggregate.Decider.Evolve state fact.Event)
            Encode = facts.Witness.Encode
            Decode = facts.Witness.Decode
        }

    /// An aggregate with no event.
    let initial (aggregate: Aggregate<'cmd, 'event, 'state, 'rej>) : Current<'state> = {
        State = aggregate.Decider.Initial
        Tip = Anchor.genesis (stream aggregate).Config
        Keys = KeyIndex.empty
    }

    /// Where the next record hangs after `records`, which hang from `tip`.
    let private after
        (stream: Stream<Fact<'event>, 'state, Never>)
        (tip: Anchor)
        (records: OpRecord<Fact<'event>> list)
        =
        ChainShape.tip (ChainShape.records stream.Config stream.Witness.Encode) tip records

    let private fold
        (aggregate: Aggregate<'cmd, 'event, 'state, 'rej>)
        (from: Current<'state>)
        (records: OpRecord<Fact<'event>> list)
        : Current<'state> =
        let stream = stream aggregate

        {
            State =
                match OpStream.replay stream.Witness from.State records with
                | Ok state -> state
                | Error(_, never) -> Never.absurd never
            Tip = after stream from.Tip records
            Keys = Facts.index from.Keys records
        }

    /// The aggregate a whole stream holds: Core's replay of `Evolve` from `Initial`. It never calls `Decide`, so a stream
    /// reads the same whatever the rules are now. The records are taken as given: verifying them is their reader's
    /// act (`Stored.rehydrate`, or Core's `OpStream.verifyChain`).
    let rehydrate
        (aggregate: Aggregate<'cmd, 'event, 'state, 'rej>)
        (records: OpRecord<Fact<'event>> list)
        : Current<'state> =
        fold aggregate (initial aggregate) records

    /// The aggregate after the records that follow it. Refused when the first of them does not hang from the
    /// aggregate's `Tip`: they belong to another history, or some between are missing.
    let advance
        (aggregate: Aggregate<'cmd, 'event, 'state, 'rej>)
        (current: Current<'state>)
        (tail: OpRecord<Fact<'event>> list)
        : Result<Current<'state>, Detached> =
        match tail with
        | first :: _ when first.Seq <> current.Tip.Seq || first.PrevHash <> current.Tip.PrevHash ->
            Error {
                Expected = current.Tip
                Found = {
                    Seq = first.Seq
                    PrevHash = first.PrevHash
                }
            }
        | _ -> Ok(fold aggregate current tail)

    /// Handle one command, as one transaction over values: decide it against the aggregate as it was `read`, and chain the
    /// events onto the stream as it stands `now`, every one or none. A caller who has just read passes the one value
    /// twice.
    ///
    /// The command's key is looked for first, so a retry of a command that landed answers `Duplicate` whatever the state
    /// has become, and is not decided again. Then `Decide`; then Core's batch compare-and-append, which refuses when the
    /// stream is not at the head the state was read at.
    let handle
        (aggregate: Aggregate<'cmd, 'event, 'state, 'rej>)
        (actor: Actor)
        (command: Command<'cmd>)
        (read: Current<'state>)
        (now: Current<'state>)
        : Result<Handled<'event, 'state>, Refused<'rej>> =
        match KeyIndex.tryFind command.Key now.Keys with
        | Some existing -> Ok(Handled.Duplicate existing)
        | None ->
            match aggregate.Decider.Decide command.Stamp command.Body read.State with
            | Error rejection -> Error(Refused.Rejected rejection)
            | Ok events ->
                let stream = stream aggregate

                // The stream as Core's batch verb takes one whose earlier records are not in hand: sealed at its tip,
                // by the chain alone (the state is this fold's, and no one reads the seal).
                let standing: Compacted<Fact<'event>, 'state> = {
                    Snapshot =
                        Sealed.seal SnapshotMode.ChainOnly stream.HashFn (fun _ -> "") now.Tip now.State
                        |> Sealed.toSnapshot
                    Tail = []
                    Keys = now.Keys
                }

                match
                    Compacted.appendManyIdempotentIfTo
                        stream
                        command.Key
                        read.Tip.PrevHash
                        actor
                        (Facts.ofDecision command.Key events)
                        read.State
                        now.Keys
                        standing
                with
                | Ok(CompactedOutcome.Appended(state, extended, keys)) ->
                    Ok(
                        Handled.Appended(
                            {
                                State = state
                                Tip = after stream now.Tip extended.Tail
                                Keys = keys
                            },
                            extended.Tail
                        )
                    )
                | Ok(CompactedOutcome.Duplicate existing) -> Ok(Handled.Duplicate existing)
                | Error(AppendRejection.StaleHead(expected, actual)) -> Error(Refused.Stale(expected, actual))
                | Error(AppendRejection.Domain(_, never)) -> Never.absurd never
