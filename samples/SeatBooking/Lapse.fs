// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 Diametrical Ltd

namespace SeatBooking

open System
open Fuaran.MVU
open Fuaran.MVU.EventSourcing

type SailingMsg = AggregateMsg<SeatCommand, SeatEvent>
type SailingModel = AggregateModel<SeatCommand, SeatEvent, Sailing, SeatRefusal>

/// A reservation nobody has confirmed: when it lapses, and the place of its event in the feed.
type Unconfirmed = { Until: int64; Position: int64 }

type LapseModel = {
    Sailing: SailingModel
    Reading: Reading
    Unconfirmed: Map<string, Unconfirmed>
}

[<RequireQualifiedAccess>]
type LapseMsg =
    | Sailing of SailingMsg
    | Feed of FeedMsg<SeatEvent>
    /// A reservation's timer rang.
    | Rang of reservation: string

[<RequireQualifiedAccess>]
type LapseResource =
    | Stream of OpenStream
    | Feed of FeedSubscription
    /// A timer that rings at a time, and goes on ringing until the model stops listing it.
    | Alarm of at: int64

/// The reaction: it follows a sailing's events, sets a timer for each reservation that is not confirmed, and when one rings
/// asks the sailing to release it. It is a component like any other, and the sailing it asks is its child.
///
/// It may be told of a reservation twice, and its timer rings until the reservation is settled, so it may ask twice. It asks
/// under the key of the reservation's place in the feed, so the release is stored once.
module Lapse =

    let private child rules options =
        AggregateComponent.create (Sailing.aggregate rules) options id
        |> Component.lift "sailing" LapseMsg.Sailing id LapseResource.Stream

    let private react (event: SeatEvent) (position: int64) (unconfirmed: Map<string, Unconfirmed>) =
        match Sailing.current event with
        | SeatEvent.SeatReserved(reservation, _, _, _, until, _) ->
            unconfirmed |> Map.add reservation { Until = until; Position = position }
        | SeatEvent.ReservationConfirmed reservation
        | SeatEvent.ReservationCancelled reservation
        | SeatEvent.ReservationReleased reservation -> Map.remove reservation unconfirmed
        | SeatEvent.SeatTaken _ -> unconfirmed

    /// The component. Its flags are the sailing's name.
    let create
        (rules: Rules)
        (options: AggregateOptions)
        : Component<string, LapseModel, LapseMsg, StreamEffect<SeatEvent>, LapseResource, LapseModel> =
        let child = child rules options

        {
            Init =
                fun sailing ->
                    let model, steps = child.Init(Sailing.stream sailing)

                    {
                        Sailing = model
                        Reading = Reaction.start ("lapse/" + sailing) 0L
                        Unconfirmed = Map.empty
                    },
                    steps
            Update =
                fun stamp msg model ->
                    let tell msg =
                        let sailing, steps = child.Update stamp msg model.Sailing
                        { model with Sailing = sailing }, steps

                    match msg with
                    | LapseMsg.Sailing msg -> tell msg
                    | LapseMsg.Feed(FeedMsg.Recorded delivered) ->
                        match Reaction.take delivered model.Reading with
                        | Taken.Again -> model, []
                        | Taken.Missed reading -> { model with Reading = reading }, []
                        | Taken.Next reading ->
                            {
                                model with
                                    Reading = reading
                                    Unconfirmed = react delivered.Record.Op.Event delivered.Position model.Unconfirmed
                            },
                            []
                    // The subscription is where it was, and tries again when it is next woken.
                    | LapseMsg.Feed(FeedMsg.Faulted _) -> model, []
                    | LapseMsg.Rang reservation ->
                        match Map.tryFind reservation model.Unconfirmed with
                        | Some due ->
                            tell (AggregateMsg.AskAs(Reaction.key model.Reading due.Position, Release reservation))
                        | None -> model, []
            Resources =
                fun model ->
                    let feed, subscription = Reaction.resource model.Reading

                    (child.Resources model.Sailing |> Map.add feed (LapseResource.Feed subscription), model.Unconfirmed)
                    ||> Map.fold (fun resources reservation due ->
                        resources
                        |> Map.add (ResourceKey.named "alarm" reservation) (LapseResource.Alarm due.Until))
            View = id
        }

    /// The timer's kind. It reads the host's clock and nothing else.
    let alarm: EffectKind = {
        Id = "seats/alarm"
        Shape = Stream
        Classes = Set.singleton StreamKinds.Reads
        Determinism = Set.singleton Clock
        Answers = FirstParty
        Replies = [ "rang" ]
    }

    /// The reaction over a store and its feed. `ring` is the host's timer: call the function at a time, and again every so
    /// often after it, until what is answered is disposed.
    let interpreter
        (rules: Rules)
        (store: Fuaran.StreamStore.StreamStore)
        (following: Following)
        (ring: int64 -> (unit -> unit) -> IDisposable)
        : Interpreter<LapseMsg, StreamEffect<SeatEvent>, LapseResource> =
        let aggregate = Sailing.aggregate rules

        let resource (ResourceKey path) resource =
            match resource with
            | LapseResource.Stream opened ->
                StreamPerformers.openStream aggregate store opened
                |> Started.mapMsg LapseMsg.Sailing
            | LapseResource.Feed subscription ->
                Reaction.started aggregate following subscription
                |> Started.mapMsg LapseMsg.Feed
            | LapseResource.Alarm at -> {
                Invocation = {
                    Kind = alarm.Id
                    Args = Some(string at)
                    Destination = Local
                }
                Start = fun deliver -> ring at (fun () -> deliver "rang" (LapseMsg.Rang(List.last path)))
              }

        Interpreter.create
            (alarm :: StreamKinds.all)
            (StreamPerformers.effect aggregate store >> Handled.mapMsg LapseMsg.Sailing)
            resource
