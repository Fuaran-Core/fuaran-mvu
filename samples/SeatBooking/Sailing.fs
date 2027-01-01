// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 Diametrical Ltd

namespace SeatBooking

open Fuaran.Core
open Fuaran.MVU
open Fuaran.MVU.EventSourcing

/// What a sailing is asked.
type SeatCommand =
    | Reserve of seat: string * passenger: string * fare: string option
    | Confirm of reservation: string
    | Cancel of reservation: string
    /// Free a reservation that has lapsed. The reaction sends it.
    | Release of reservation: string

/// Why a sailing said no.
type SeatRefusal =
    | NoSuchSeat of seat: string
    | SeatHeld of seat: string
    | NoSuchReservation of reservation: string
    | TooManySeats of passenger: string
    | NotLapsed of until: int64

/// One reservation that holds a seat.
type Reservation = {
    Seat: string
    Passenger: string
    Until: int64
    Confirmed: bool
}

/// A sailing: the reservations that hold a seat, by id. A cancelled or released one is gone.
type Sailing = { Held: Map<string, Reservation> }

/// The rules a sailing is booked under. They decide what may happen next, and change as the business does; no rule is asked
/// about what has happened.
type Rules = {
    Seats: Set<string>
    /// How long a seat is held for a passenger who has not confirmed.
    HoldFor: int64
    /// How many seats one passenger may hold.
    PerPassenger: int option
}

/// The sailing aggregate: one stream per sailing.
module Sailing =

    let streamPrefix = "sailing/"

    let stream (sailing: string) : string = streamPrefix + sailing

    /// How long a seat was held before a reservation carried its own time.
    let private holdBefore = 900000L

    /// Every event as its current case. `SeatTaken` is stored, decodes and encodes as itself for ever, and is read as the
    /// case that replaced it.
    let current (event: SeatEvent) : SeatEvent =
        match event with
        | SeatEvent.SeatTaken(reservation, seat, by, at) ->
            SeatEvent.SeatReserved(reservation, seat, by, at, at + holdBefore, None)
        | event -> event

    let private evolve (sailing: Sailing) (event: SeatEvent) : Sailing =
        match event with
        | SeatEvent.SeatReserved(reservation, seat, passenger, _, until, _) -> {
            Held =
                sailing.Held
                |> Map.add reservation {
                    Seat = seat
                    Passenger = passenger
                    Until = until
                    Confirmed = false
                }
          }
        | SeatEvent.ReservationConfirmed reservation -> {
            Held =
                sailing.Held
                |> Map.change reservation (Option.map (fun held -> { held with Confirmed = true }))
          }
        | SeatEvent.ReservationCancelled reservation
        | SeatEvent.ReservationReleased reservation -> {
            Held = Map.remove reservation sailing.Held
          }
        // `current` leaves none.
        | SeatEvent.SeatTaken _ -> sailing

    let private decide (rules: Rules) (stamp: Stamp) (command: SeatCommand) (sailing: Sailing) =
        let held reservation found =
            match Map.tryFind reservation sailing.Held with
            | Some held -> found held
            | None -> Error(NoSuchReservation reservation)

        match command with
        | Reserve(seat, _, _) when not (rules.Seats.Contains seat) -> Error(NoSuchSeat seat)
        | Reserve(seat, _, _) when sailing.Held |> Map.exists (fun _ held -> held.Seat = seat) -> Error(SeatHeld seat)
        | Reserve(seat, passenger, fare) ->
            let holds =
                sailing.Held
                |> Map.filter (fun _ held -> held.Passenger = passenger)
                |> Map.count

            match rules.PerPassenger with
            | Some most when holds >= most -> Error(TooManySeats passenger)
            | _ ->
                // The id and both times are the stamp's, so the decision is a function of its inputs.
                Ok [
                    SeatEvent.SeatReserved(
                        Stamp.freshId 0 stamp,
                        seat,
                        passenger,
                        stamp.At,
                        stamp.At + rules.HoldFor,
                        fare
                    )
                ]
        | Confirm reservation ->
            held reservation (fun held ->
                if held.Confirmed then
                    Ok []
                else
                    Ok [ SeatEvent.ReservationConfirmed reservation ])
        | Cancel reservation -> held reservation (fun _ -> Ok [ SeatEvent.ReservationCancelled reservation ])
        | Release reservation ->
            match Map.tryFind reservation sailing.Held with
            // Confirmed, cancelled or released since the reaction's timer was set: there is nothing to free.
            | None -> Ok []
            | Some held when held.Confirmed -> Ok []
            | Some held when stamp.At < held.Until -> Error(NotLapsed held.Until)
            | Some _ -> Ok [ SeatEvent.ReservationReleased reservation ]

    let decider (rules: Rules) : Decider<SeatCommand, SeatEvent, Sailing, SeatRefusal> =
        Decider.upcasting current {
            Initial = { Held = Map.empty }
            Decide = decide rules
            Evolve = evolve
        }

    /// The events' codec: the generated one, whose text is canonical JSON.
    let codec: EventCodec<SeatEvent> = {
        Encode = SeatEventText.encodeSeatEvent >> Canonical.write Rendering.CrossHost
        Decode =
            fun text ->
                Canonical.read text
                |> Result.bind SeatEventText.decodeSeatEvent
                |> Result.mapError DecodeError.describe
    }

    let aggregate (rules: Rules) : Aggregate<SeatCommand, SeatEvent, Sailing, SeatRefusal> =
        Aggregate.create (decider rules) codec
