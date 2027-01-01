// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 Diametrical Ltd

namespace SeatBooking

open Fuaran.MVU.EventSourcing

/// The seats taken on every sailing: for each stream, the seat each reservation holds.
type SeatsTaken = Map<string, Map<string, string>>

/// The read model of availability, folded from the store's feed across every sailing.
module Availability =

    let private seatOf (event: SeatEvent) (seats: Map<string, string>) =
        match Sailing.current event with
        | SeatEvent.SeatReserved(reservation, seat, _, _, _, _) -> Map.add reservation seat seats
        | SeatEvent.ReservationCancelled reservation
        | SeatEvent.ReservationReleased reservation -> Map.remove reservation seats
        | SeatEvent.ReservationConfirmed _
        | SeatEvent.SeatTaken _ -> seats

    let model: ReadModel<SeatEvent, SeatsTaken> = {
        Name = "availability"
        Reads = fun stream -> stream.StartsWith Sailing.streamPrefix
        Initial = Map.empty
        Apply =
            fun taken entry fact ->
                let seats = taken |> Map.tryFind entry.Stream |> Option.defaultValue Map.empty
                taken |> Map.add entry.Stream (seatOf fact.Event seats)
    }

    /// The seats of a sailing that no reservation holds.
    let free (rules: Rules) (sailing: string) (taken: SeatsTaken) : Set<string> =
        let held =
            taken
            |> Map.tryFind (Sailing.stream sailing)
            |> Option.map (Map.toList >> List.map snd >> Set.ofList)
            |> Option.defaultValue Set.empty

        rules.Seats - held
