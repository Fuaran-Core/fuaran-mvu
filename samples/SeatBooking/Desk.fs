// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 Diametrical Ltd

namespace SeatBooking

open Fuaran.Core
open Fuaran.MVU
open Fuaran.MVU.EventSourcing

/// A booking desk: a sailing's component, with the gate its host decides under and the codec its session log is kept with.
module Desk =

    /// A desk under its own name: its commands' keys begin with it, and its records name it.
    let options (desk: string) : AggregateOptions = {
        Writer = desk
        Actor = Actor.Agent("seat-booking", "1", desk)
        Retries = 3
    }

    let create (rules: Rules) (desk: string) =
        AggregateComponent.create (Sailing.aggregate rules) (options desk) id

    /// The host's rule, and the whole of it: what an agent asks that writes waits for a person. An append's kind is a
    /// writing kind, so an agent's reservation is parked.
    let gate () : Result<Gate<StreamEffect<SeatEvent>, OpenStream>, string> =
        Gate.create
            StreamKinds.all
            []
            (fun principal ->
                match principal with
                | Principal.Agent _ -> [ ApprovalFor(Set.singleton StreamKinds.Writes) ]
                | _ -> [])
            Gate.allowAll

    /// A command as text, for the session log.
    let commands: CommandCodec<SeatCommand> = {
        Encode =
            fun command ->
                match command with
                | Reserve(seat, passenger, fare) ->
                    String.concat "," [
                        yield "{\"is\":\"reserve\",\"seat\":" + Jsonl.quote seat
                        yield "\"passenger\":" + Jsonl.quote passenger
                        match fare with
                        | Some fare -> yield "\"fare\":" + Jsonl.quote fare
                        | None -> ()
                    ]
                    + "}"
                | Confirm reservation -> "{\"is\":\"confirm\",\"reservation\":" + Jsonl.quote reservation + "}"
                | Cancel reservation -> "{\"is\":\"cancel\",\"reservation\":" + Jsonl.quote reservation + "}"
                | Release reservation -> "{\"is\":\"release\",\"reservation\":" + Jsonl.quote reservation + "}"
        Decode =
            fun text ->
                Jsonl.parseLine 1 text
                |> Result.bind (fun line ->
                    let text name = Jsonl.stringField name line

                    Jsonl.stringField "is" line
                    |> Result.bind (fun case ->
                        match case with
                        | "reserve" ->
                            let fare =
                                match text "fare" with
                                | Ok fare -> Some fare
                                | Error _ -> None

                            text "seat"
                            |> Result.bind (fun seat ->
                                text "passenger"
                                |> Result.map (fun passenger -> Ok(Reserve(seat, passenger, fare))))
                        | "confirm" -> text "reservation" |> Result.map (Confirm >> Ok)
                        | "cancel" -> text "reservation" |> Result.map (Cancel >> Ok)
                        | "release" -> text "reservation" |> Result.map (Release >> Ok)
                        | other -> Ok(Error("no command is called " + other))))
                |> Result.mapError JsonlFault.toString
                |> Result.bind id
    }
