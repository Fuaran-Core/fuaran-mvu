// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 Diametrical Ltd

namespace Fuaran.MVU.EventSourcing

open Fuaran.Core
open Fuaran.MVU
open Fuaran.StreamStore

/// An application's codec for its events: an event as one JSON value, and back. `Encode (Decode text)` must be `text` for
/// every text ever stored, old cases included, because Core verifies a stream by encoding its decoded events
/// again; `Corpus` holds a codec to that.
type EventCodec<'event> = {
    Encode: 'event -> string
    Decode: string -> Result<'event, string>
}

/// What a stream stores for each event: the event, the key of the command that decided it, and its place in that
/// decision, from zero. A stream alone therefore says which command caused each event, and which commands have landed.
type Fact<'event> = {
    Event: 'event
    Key: string
    Place: int
}

/// A command as it is handed to an aggregate: what is asked, the stamp it was accepted under, and the key it is known by.
/// A retry is the same value again.
type Command<'cmd> = {
    /// What a retry is known by, within one stream. `Command.create` makes it from the stamp.
    Key: string
    Stamp: Stamp
    Body: 'cmd
}

module Command =

    /// Derives the seed of a command's key from its stamp, so a key never repeats an id the decision mints from it.
    let private purpose = "Fuaran.MVU.EventSourcing/command"

    /// A command under the key of `writer`, the stamp and the command's position among those sent under that stamp,
    /// from zero. The key is the writer's name and a fresh id of the stamp: a restored session recomputes the stamp, so a
    /// command it sends again carries the key it first carried.
    ///
    /// A stamp's ids are unique within one session's seed and no further, so the writer's name, which the host gives, is
    /// what tells two runtimes that write one stream apart. Two writers under one name and one seed are one writer
    /// to the store, and so are two commands under one stamp and one position: the second is answered as a duplicate of
    /// the first, and its events are not stored.
    let create (writer: string) (position: int) (stamp: Stamp) (body: 'cmd) : Command<'cmd> = {
        Key = writer + "/" + Stamp.freshId position (Stamp.forChild purpose stamp)
        Stamp = stamp
        Body = body
    }

/// A stream of facts: its text, its chain, its keys and its binding to a store.
module Facts =

    /// A fact's text: `{"key":<key>,"place":<place>,"event":<the codec's text>}`.
    let encode (codec: EventCodec<'event>) (fact: Fact<'event>) : string =
        "{\"key\":"
        + Jsonl.quote fact.Key
        + ",\"place\":"
        + string fact.Place
        + ",\"event\":"
        + codec.Encode fact.Event
        + "}"

    /// The fact a text holds; the codec is handed the event's own text, exactly as it was stored.
    let decode (codec: EventCodec<'event>) (text: string) : Result<Fact<'event>, string> =
        Jsonl.parseLine 1 text
        |> Result.bind (fun line ->
            Jsonl.stringField "key" line
            |> Result.bind (fun key ->
                Jsonl.intField "place" line
                |> Result.bind (fun place ->
                    Jsonl.rawField "event" line |> Result.map (fun event -> key, place, event))))
        |> Result.mapError JsonlFault.toString
        |> Result.bind (fun (key, place, event) ->
            codec.Decode event
            |> Result.map (fun event -> {
                Event = event
                Key = key
                Place = place
            }))

    /// The facts of one decision, in order, under its command's key.
    let ofDecision (key: string) (events: 'event list) : Fact<'event> list =
        events
        |> List.mapi (fun place event -> {
            Event = event
            Key = key
            Place = place
        })

    /// The commands a run of records landed, added to an index already held: each key at the first record it
    /// produced. From `KeyIndex.empty` over a whole stream it is the stream's index, rebuilt from the stream alone.
    let index (keys: KeyIndex) (records: OpRecord<Fact<'event>> list) : KeyIndex =
        (keys, records)
        ||> List.fold (fun keys record -> KeyIndex.add record.Op.Key { Seq = record.Seq; Hash = record.Hash } keys)

    /// The stream of facts under `hashFn` with no state of its own: what Core's verifiers and line reader take.
    /// `Aggregate.stream` is the same stream with the decider as its reducer.
    let stream (hashFn: HashFn) (codec: EventCodec<'event>) : Stream<Fact<'event>, unit, Never> =
        OpStream.canonical hashFn {
            Apply = fun _ state -> Ok state
            Encode = encode codec
            Decode = decode codec
        }

    /// The binding of a stream of facts to a store: `Bound.ofStream`, whose rows are Core's own record lines, checked
    /// whole when they are appended and when they are read.
    let binding (hashFn: HashFn) (codec: EventCodec<'event>) : Binding<OpRecord<Fact<'event>>> =
        Bound.ofStream (stream hashFn codec)
