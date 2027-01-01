// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 Diametrical Ltd

namespace Fuaran.MVU.EventSourcing

open System
open Fuaran.Core
open Fuaran.MVU
open Fuaran.StreamStore

/// A store's feed, followed: what a reaction lists as a resource (DECISIONS.md D55). `From` is where this run of the
/// subscription starts, and does not move as records are taken, because a resource whose description changes is started
/// again. `Run` counts the times it was started again.
type FeedSubscription = { Name: string; From: int64; Run: int }

/// One record of the feed, as it is delivered.
type Delivered<'event> = {
    Stream: string
    /// Its place in the feed, which no other record of the store ever has.
    Position: int64
    /// The place of the record delivered before it, or where the subscription started. A receiver that has not taken that
    /// one has missed something.
    After: int64
    Record: OpRecord<Fact<'event>>
}

/// The messages of a feed subscription.
[<RequireQualifiedAccess>]
type FeedMsg<'event> =
    | Recorded of Delivered<'event>
    /// The feed could not be read, or a record of it could not. Nothing is passed over: the subscription stays where it is
    /// and tries again the next time it is woken.
    | Faulted of ReadModelFault

/// How far a reaction has read. Part of its model.
type Reading = {
    Subscription: FeedSubscription
    /// The place of the last record taken.
    Taken: int64
}

/// What a delivered record is to a reaction.
[<RequireQualifiedAccess>]
type Taken =
    /// The next one: act on it, and keep this.
    | Next of Reading
    /// One it has taken already. Delivery is at least once.
    | Again
    /// One before it never arrived (a bounded queue turned it away). Keep this, and the subscription starts again from the
    /// last record taken.
    | Missed of Reading

/// What a host gives a subscription: what to follow, and when to look again.
type Following = {
    Feed: Feed
    /// The streams followed, by name. A record of another stream is passed over and never decoded.
    Reads: string -> bool
    /// How many records are asked for at a time.
    Batch: int
    /// Call the function whenever the feed may have grown, until what is answered is disposed: a timer, or a notice from
    /// whoever appends. A feed is read and does not push, so a subscription never woken reads once.
    Wake: (unit -> unit) -> IDisposable
}

/// Where one start of a subscription stands.
type private Follow = {
    /// The place read up to, other streams' records included.
    mutable At: int64
    mutable Delivered: int64
    mutable Stopped: bool
    /// Whether a read is in flight.
    mutable Reading: bool
    /// Whether the feed may have grown since that read was asked for.
    mutable Woken: bool
}

/// A reaction (DECISIONS.md D55): a component whose messages are events. Delivery is at least once. A reaction's own model
/// says what it has taken; what it then asks for is known by the record's place in the feed, so a second delivery asks for
/// the same thing.
module Reaction =

    /// A reading that starts after `from`: zero for the whole feed.
    let start (name: string) (from: int64) : Reading = {
        Subscription = { Name = name; From = from; Run = 0 }
        Taken = from
    }

    /// The resource a reaction lists while it reads.
    let resource (reading: Reading) : ResourceKey * FeedSubscription =
        ResourceKey.named "es/feed" reading.Subscription.Name, reading.Subscription

    /// Read again from the last record taken.
    let again (reading: Reading) : Reading = {
        reading with
            Subscription = {
                reading.Subscription with
                    From = reading.Taken
                    Run = reading.Subscription.Run + 1
            }
    }

    /// What a delivered record is to this reading.
    let take (delivered: Delivered<'event>) (reading: Reading) : Taken =
        if delivered.Position <= reading.Taken then
            Taken.Again
        elif delivered.After > reading.Taken then
            Taken.Missed(again reading)
        else
            Taken.Next {
                reading with
                    Taken = delivered.Position
            }

    /// The key of the command a reaction sends for a record: its name and the record's place. `AggregateMsg.AskAs` takes it,
    /// and however often the record is delivered the command is stored once.
    let key (reading: Reading) (position: int64) : string =
        reading.Subscription.Name + "@" + string position

    /// A subscription, interpreted: it reads the feed from where it starts to its end, hands over each record in order, and
    /// reads on when it is woken. One read is in flight at a time.
    let started
        (aggregate: Aggregate<'cmd, 'event, 'state, 'rej>)
        (following: Following)
        (subscription: FeedSubscription)
        : Started<FeedMsg<'event>> =
        {
            Invocation = {
                Kind = StreamKinds.feed.Id
                Args =
                    Some(
                        "{\"name\":"
                        + Jsonl.quote subscription.Name
                        + ",\"from\":\""
                        + string subscription.From
                        + "\"}"
                    )
                Destination = Local
            }
            Start =
                fun deliver ->
                    let binding = Stored.binding aggregate

                    let state = {
                        At = subscription.From
                        Delivered = subscription.From
                        Stopped = false
                        Reading = false
                        Woken = false
                    }

                    let fault reason =
                        deliver "es/feed-fault" (FeedMsg.Faulted reason)
                        false

                    // Hand over a run of entries. Whether to read on at once: not after a fault, whose record stays the
                    // next one.
                    let rec hand (entries: FeedEntry list) =
                        match entries with
                        | [] -> true
                        | _ when state.Stopped -> false
                        | entry :: rest when not (following.Reads entry.Stream) ->
                            state.At <- entry.Position
                            hand rest
                        | entry :: rest ->
                            match ReadModel.record binding entry.Row with
                            | Error reason -> fault (ReadModelFault.Undecodable(entry.Position, reason))
                            | Ok record ->
                                let after = state.Delivered
                                state.At <- entry.Position
                                state.Delivered <- entry.Position

                                deliver
                                    "es/record"
                                    (FeedMsg.Recorded {
                                        Stream = entry.Stream
                                        Position = entry.Position
                                        After = after
                                        Record = record
                                    })

                                hand rest

                    // What an answer comes to, and whether to read on: after a full run, and when woken meanwhile.
                    let taken (answer: Result<FeedEntry list, string>) =
                        let more =
                            match answer with
                            | _ when state.Stopped -> false
                            | Error reason -> fault (ReadModelFault.Unread reason)
                            | Ok [] -> false
                            | Ok entries -> hand entries

                        state.Reading <- false
                        (more || state.Woken) && not state.Stopped

                    // A store that answers at once is read in this loop, so a long feed takes no stack; one that answers
                    // later comes back through `read`.
                    let rec read () =
                        if state.Reading then
                            state.Woken <- true
                        elif not state.Stopped then
                            let mutable onward = true

                            while onward do
                                state.Reading <- true
                                state.Woken <- false
                                let inside = ref true
                                let more = ref false

                                following.Feed.Read state.At following.Batch (fun answer ->
                                    let goOn = taken answer

                                    if inside.Value then
                                        more.Value <- goOn
                                    elif goOn then
                                        read ())

                                inside.Value <- false
                                onward <- more.Value

                    let wake = following.Wake read
                    read ()

                    { new IDisposable with
                        member _.Dispose() =
                            state.Stopped <- true
                            wake.Dispose()
                    }
        }
