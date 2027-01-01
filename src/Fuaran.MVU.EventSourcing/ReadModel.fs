// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 Diametrical Ltd

namespace Fuaran.MVU.EventSourcing

open Fuaran.Core
open Fuaran.StreamStore

/// A read model: a view folded from the facts of a store's feed, in the feed's one order across streams. A store offers
/// a feed or does not (`StreamStore.feed`); an aggregate needs none.
type ReadModel<'event, 'view> = {
    /// What a host keeps this read model's checkpoint under.
    Name: string
    /// The streams it reads, by name. A feed carries every stream of its store, those of other event types included;
    /// a row of a stream that is not read is passed over and never decoded.
    Reads: string -> bool
    Initial: 'view
    /// The view after a fact. The entry says which stream it is from and where it lies in the feed.
    Apply: 'view -> FeedEntry -> Fact<'event> -> 'view
}

/// A view and the last position of the feed it has taken: what a catch-up resumes from. The two are one value because they
/// are true only together; a host that keeps them apart has to write them together.
type ReadModelCheckpoint<'view> = { Position: int64; View: 'view }

/// Why a catch-up stopped. It answers no checkpoint; the one it was given still stands.
[<RequireQualifiedAccess>]
type ReadModelFault =
    /// The feed could not be read.
    | Unread of reason: string
    /// The row at a position does not decode to a fact, or its record does not hash to what the row says.
    | Undecodable of position: int64 * reason: string

module ReadModel =

    /// The view before any fact.
    let start (model: ReadModel<'event, 'view>) : ReadModelCheckpoint<'view> = { Position = 0L; View = model.Initial }

    /// The record a feed's row holds, checked as far as one row can be: it is at the row's place, names the row's
    /// links, and hashes to what it says. That the rows of a stream follow one another is what a stream's own reader checks.
    let internal record (binding: Binding<OpRecord<Fact<'event>>>) (row: Row) : Result<OpRecord<Fact<'event>>, string> =
        binding.Decode row
        |> Result.bind (fun record ->
            let anchor = {
                Seq = row.Seq - 1
                PrevHash = row.Prev
            }

            match ChainShape.walk binding.Shape binding.Hash anchor [ record ] with
            | Some broken -> Error(ChainBreakReason.toString broken.Reason)
            | None when record.Hash <> row.Hash -> Error "the record's hash is not the row's"
            | None -> Ok record)

    /// The read model after some entries of the feed, in order. An entry at or before the checkpoint has been taken
    /// already and is passed over, so a run handed twice is folded once.
    let advance
        (model: ReadModel<'event, 'view>)
        (binding: Binding<OpRecord<Fact<'event>>>)
        (from: ReadModelCheckpoint<'view>)
        (entries: FeedEntry list)
        : Result<ReadModelCheckpoint<'view>, ReadModelFault> =
        let rec go (at: ReadModelCheckpoint<'view>) (entries: FeedEntry list) =
            match entries with
            | [] -> Ok at
            | entry :: rest when entry.Position <= at.Position -> go at rest
            | entry :: rest when not (model.Reads entry.Stream) -> go { at with Position = entry.Position } rest
            | entry :: rest ->
                match record binding entry.Row with
                | Error reason -> Error(ReadModelFault.Undecodable(entry.Position, reason))
                | Ok record ->
                    go
                        {
                            Position = entry.Position
                            View = model.Apply at.View entry record.Op
                        }
                        rest

        go from entries

    /// Take at most `count` more entries of the feed, from a checkpoint. The read model has caught up when the answer's
    /// `Position` is the one it was given. Where it stops makes no difference to the view it reaches, so a host takes as
    /// many at a time as suits it, keeps any checkpoint it is answered, and resumes from it later.
    let catchUp
        (model: ReadModel<'event, 'view>)
        (binding: Binding<OpRecord<Fact<'event>>>)
        (feed: Feed)
        (count: int)
        (from: ReadModelCheckpoint<'view>)
        : Reply<Result<ReadModelCheckpoint<'view>, ReadModelFault>> =
        feed.Read from.Position count
        |> Reply.map (fun read ->
            read
            |> Result.mapError ReadModelFault.Unread
            |> Result.bind (advance model binding from))
