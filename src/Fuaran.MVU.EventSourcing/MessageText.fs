// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 Diametrical Ltd

namespace Fuaran.MVU.EventSourcing

open Fuaran.Core

/// An application's codec for its commands: a command as text, and back.
type CommandCodec<'cmd> = {
    Encode: 'cmd -> string
    Decode: string -> Result<'cmd, string>
}

/// The messages of an aggregate's component as named fields, and back: what a session log's message codec is made of, so a
/// host that records a session writes no codec for them. Records are kept as the lines a store keeps.
///
/// A session's log therefore holds the events its component read. They are written there to replay the session and are
/// never where the aggregate's state comes from (DECISIONS.md D55.4).
module AggregateMessage =

    let private linesOf (events: EventCodec<'event>) (records: OpRecord<Fact<'event>> list) =
        Jsonl.write (Facts.stream OpStream.sha256Hash events).Witness records

    let private recordsOf (events: EventCodec<'event>) (lines: string) =
        // The witness alone reads a line; the hash is the verifier's, which this is not.
        Jsonl.read (Facts.stream OpStream.sha256Hash events).Witness lines
        |> Result.mapError StreamLoadFault.toString

    let private read events (answer: Result<OpRecord<Fact<'event>> list, string>) =
        match answer with
        | Ok records -> [ "records", linesOf events records ]
        | Error reason -> [ "reason", reason ]

    /// A message as its fields, in order, the first its case.
    let fields
        (commands: CommandCodec<'cmd>)
        (events: EventCodec<'event>)
        (msg: AggregateMsg<'cmd, 'event>)
        : (string * string) list =
        let message case fields = ("is", case) :: fields

        match msg with
        | AggregateMsg.Ask command -> message "ask" [ "command", commands.Encode command ]
        | AggregateMsg.AskAs(key, command) -> message "ask-as" [ "key", key; "command", commands.Encode command ]
        | AggregateMsg.Reopen -> message "reopen" []
        | AggregateMsg.Opening -> message "opening" []
        | AggregateMsg.Opened answer -> message "opened" (read events answer)
        | AggregateMsg.TailRead answer -> message "tail" (read events answer)
        | AggregateMsg.Interrupted -> message "interrupted" []
        | AggregateMsg.AppendAnswered(key, answer) ->
            let answer, reason =
                match answer with
                | AppendAnswer.Appended -> "appended", []
                | AppendAnswer.AlreadyStored -> "already-stored", []
                | AppendAnswer.Stale -> "stale", []
                | AppendAnswer.Unknown reason -> "unknown", [ "reason", reason ]
                | AppendAnswer.Refused reason -> "refused", [ "reason", reason ]

            message "answered" ([ "key", key; "answer", answer ] @ reason)

    /// The message some fields are of, or why they are none.
    let ofFields
        (commands: CommandCodec<'cmd>)
        (events: EventCodec<'event>)
        (fields: (string * string) list)
        : Result<AggregateMsg<'cmd, 'event>, string> =
        let names = fields |> List.map fst
        let values = fields |> List.map snd

        let answer (names: string list) (values: string list) =
            match names, values with
            | [ "records" ], [ lines ] -> recordsOf events lines |> Result.map Ok
            | [ "reason" ], [ reason ] -> Ok(Error reason)
            | _ -> Error "an answer holds records or a reason"

        match names, values with
        | [ "is"; "command" ], [ "ask"; command ] -> commands.Decode command |> Result.map AggregateMsg.Ask
        | [ "is"; "key"; "command" ], [ "ask-as"; key; command ] ->
            commands.Decode command
            |> Result.map (fun command -> AggregateMsg.AskAs(key, command))
        | [ "is" ], [ "reopen" ] -> Ok AggregateMsg.Reopen
        | [ "is" ], [ "opening" ] -> Ok AggregateMsg.Opening
        | [ "is" ], [ "interrupted" ] -> Ok AggregateMsg.Interrupted
        | "is" :: names, "opened" :: values -> answer names values |> Result.map AggregateMsg.Opened
        | "is" :: names, "tail" :: values -> answer names values |> Result.map AggregateMsg.TailRead
        | "is" :: "key" :: "answer" :: names, "answered" :: key :: answer :: values ->
            match answer, names, values with
            | "appended", [], [] -> Ok AppendAnswer.Appended
            | "already-stored", [], [] -> Ok AppendAnswer.AlreadyStored
            | "stale", [], [] -> Ok AppendAnswer.Stale
            | "unknown", [ "reason" ], [ reason ] -> Ok(AppendAnswer.Unknown reason)
            | "refused", [ "reason" ], [ reason ] -> Ok(AppendAnswer.Refused reason)
            | _ -> Error(sprintf "%s is no answer to an append" answer)
            |> Result.map (fun answer -> AggregateMsg.AppendAnswered(key, answer))
        | _ -> Error(sprintf "no message of an aggregate has these fields: %s" (String.concat ", " names))
