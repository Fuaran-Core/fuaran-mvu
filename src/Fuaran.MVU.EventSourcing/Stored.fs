// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 Diametrical Ltd

namespace Fuaran.MVU.EventSourcing

open Fuaran.Core
open Fuaran.StreamStore

/// Why an aggregate could not be read from its store.
[<RequireQualifiedAccess>]
type LoadFault =
    /// The store could not read, a row did not decode, or the records do not chain.
    | Read of BoundFault
    /// What the store holds does not follow what was read before: rows between were compacted away, or the stream was
    /// retired and begun again. A rehydrate meets it when the stream no longer holds its first rows. Folding what is
    /// left would give a state that never was.
    | Detached of Detached

/// What a command handled over a store came to.
[<RequireQualifiedAccess>]
type StoredOutcome<'event, 'state> =
    /// Its events are stored: the aggregate after them, and the records. No records when it decided no events.
    | Appended of current: Current<'state> * records: OpRecord<Fact<'event>> list
    /// The aggregate as read says this command had landed: the first record it produced. The store was not asked.
    | Duplicate of existing: EntryRef
    /// The store knows this command's key, and the aggregate as read did not: an earlier attempt landed since. Nothing
    /// was stored. `receipt` is the head that attempt left the stream at. Catch up before the next command.
    | AlreadyStored of receipt: Head

/// Why a command's events are not known to be stored.
[<RequireQualifiedAccess>]
type StoredRefusal<'rej> =
    /// The command was rejected, or the stream had moved. This call stored nothing. A rejection is of the aggregate as
    /// read: an old one can reject a command that an earlier attempt landed, and a caller who catches up first is told so.
    | Refused of Refused<'rej>
    /// A retry could not read the stream's tail. Nothing was stored.
    | Unread of LoadFault
    /// The store refused the rows for another reason. Nothing was stored, unless the reason is
    /// `AppendRefusal.Indeterminate`, when the store cannot say: handle the same command again, and it is answered as a
    /// duplicate if it landed.
    | Unstored of BoundRefusal

/// An aggregate over a store of the `Fuaran.StreamStore` library: one stream each, named by the caller. This package
/// defines no store. A host passes the one it trusts.
module Stored =

    let private binding (aggregate: Aggregate<'cmd, 'event, 'state, 'rej>) =
        Facts.binding aggregate.HashFn aggregate.Codec

    /// The head a store holds for a stream that stands where the aggregate does.
    let private headOf (current: Current<'state>) : Head =
        if current.Tip.Seq = 0 then
            Head.empty
        else
            {
                Seq = current.Tip.Seq
                Hash = current.Tip.PrevHash
            }

    /// The aggregate after whatever the stream has gained since it was read: one verified read of the tail, folded on. When
    /// the read answers no rows the store is asked for its head as well, because a stream compacted or retired
    /// under the reader answers no rows either, and that is not the same as having gained none.
    let catchUp
        (aggregate: Aggregate<'cmd, 'event, 'state, 'rej>)
        (store: StreamStore)
        (stream: string)
        (current: Current<'state>)
        : Reply<Result<Current<'state>, LoadFault>> =
        let binding = binding aggregate

        // A row may land between the read and the question, so a head further on is read for once more.
        let rec read (again: bool) =
            Bound.read binding store stream (current.Tip.Seq + 1) System.Int32.MaxValue
            |> Reply.bind (fun tail ->
                match tail with
                | Error fault -> Reply.now (Error(LoadFault.Read fault))
                | Ok [] ->
                    (StreamStore.streams store).Head stream
                    |> Reply.bind (fun head ->
                        match head with
                        | Error reason -> Reply.now (Error(LoadFault.Read(BoundFault.Store reason)))
                        | Ok head when head = headOf current -> Reply.now (Ok current)
                        | Ok head when again && head.Seq > current.Tip.Seq -> read false
                        | Ok head ->
                            Reply.now (
                                Error(
                                    LoadFault.Detached {
                                        Expected = current.Tip
                                        Found = Bound.anchorOf binding stream head
                                    }
                                )
                            ))
                | Ok records ->
                    Aggregate.advance aggregate current records
                    |> Result.mapError LoadFault.Detached
                    |> Reply.now)

        read true

    /// The aggregate a stream holds: one verified read of the whole stream, and the fold (`Aggregate.rehydrate`). It never
    /// calls `Decide`. A stream never appended to is an aggregate with no event.
    let rehydrate
        (aggregate: Aggregate<'cmd, 'event, 'state, 'rej>)
        (store: StreamStore)
        (stream: string)
        : Reply<Result<Current<'state>, LoadFault>> =
        catchUp aggregate store stream (Aggregate.initial aggregate)

    /// The store as `Bound.append` is handed it for one command: its append is the store's keyed append under the
    /// command's key, and `duplicate` is told when that answers with an earlier call's receipt.
    let private under (key: string) (duplicate: Head -> unit) (keyed: Keyed) (store: StreamStore) : StreamStore =
        StreamStore.create {
            StreamStore.streams store with
                Append =
                    fun stream expected rows ->
                        keyed.Append stream key expected rows
                        |> Reply.map (
                            Result.map (fun outcome ->
                                match outcome with
                                | KeyedOutcome.Appended head -> head
                                | KeyedOutcome.Duplicate receipt ->
                                    duplicate receipt
                                    receipt)
                        )
        }

    /// Handle one command against the aggregate as read: `Aggregate.handle`, then one guarded append of the events it
    /// decided, every one or none, at the head the aggregate was read at. Where the store offers keyed append the
    /// command's key goes with it; where it does not, the aggregate's own index is the guard, and it misses nothing,
    /// because an append lands only if the stream is still where that index was read.
    let handle
        (aggregate: Aggregate<'cmd, 'event, 'state, 'rej>)
        (store: StreamStore)
        (stream: string)
        (actor: Actor)
        (command: Command<'cmd>)
        (read: Current<'state>)
        : Reply<Result<StoredOutcome<'event, 'state>, StoredRefusal<'rej>>> =
        match Aggregate.handle aggregate actor command read read with
        | Error refused -> Reply.now (Error(StoredRefusal.Refused refused))
        | Ok(Handled.Duplicate existing) -> Reply.now (Ok(StoredOutcome.Duplicate existing))
        | Ok(Handled.Appended(current, records)) ->
            fun answer ->
                let binding = binding aggregate

                let hashOf head =
                    (Bound.anchorOf binding stream head).PrevHash
                // Set by this reply's own append, before its answer arrives.
                let landed = ref None

                let target =
                    match StreamStore.keyed store with
                    | Some keyed -> under command.Key (fun receipt -> landed.Value <- Some receipt) keyed store
                    | None -> store

                Bound.append binding target stream (headOf read) records (fun appended ->
                    match appended, landed.Value with
                    | Ok _, Some receipt -> answer (Ok(StoredOutcome.AlreadyStored receipt))
                    | Ok _, None -> answer (Ok(StoredOutcome.Appended(current, records)))
                    | Error(BoundRefusal.Store(AppendRefusal.Stale(expected, actual))), _ ->
                        answer (Error(StoredRefusal.Refused(Refused.Stale(hashOf expected, hashOf actual))))
                    | Error refusal, _ -> answer (Error(StoredRefusal.Unstored refusal)))

    /// `handle`, and when the stream had moved, catch up and decide again, at most `retries` times: what is stored was
    /// decided against the state of the head it is stored after. The last answer is given when they are spent, so a stream
    /// that moves every time answers `Stale`. Only a stale head is tried again.
    let rec handleWithin
        (retries: int)
        (aggregate: Aggregate<'cmd, 'event, 'state, 'rej>)
        (store: StreamStore)
        (stream: string)
        (actor: Actor)
        (command: Command<'cmd>)
        (read: Current<'state>)
        : Reply<Result<StoredOutcome<'event, 'state>, StoredRefusal<'rej>>> =
        handle aggregate store stream actor command read
        |> Reply.bind (fun answer ->
            match answer with
            | Error(StoredRefusal.Refused(Refused.Stale _)) when retries > 0 ->
                catchUp aggregate store stream read
                |> Reply.bind (fun tail ->
                    match tail with
                    | Error fault -> Reply.now (Error(StoredRefusal.Unread fault))
                    | Ok current -> handleWithin (retries - 1) aggregate store stream actor command current)
            | _ -> Reply.now answer)
