// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 Diametrical Ltd

namespace Fuaran.MVU.EventSourcing

open Fuaran.Core
open Fuaran.MVU

/// The records of one command, to be appended after one place in one stream.
type AppendRequest<'event> = {
    Stream: string
    /// The command's key: what the store, and every later reader of the stream, knows the command by.
    Key: string
    /// Where the first record hangs: the place the command was decided at.
    After: Anchor
    Records: OpRecord<Fact<'event>> list
}

/// What an aggregate's component asks of a store (DECISIONS.md D55). A value with equality, so a test compares the
/// effects a step asked for with no store.
[<RequireQualifiedAccess>]
type StreamEffect<'event> =
    /// Append a command's records, every one or none. The kind is `es/append`.
    | Append of AppendRequest<'event>
    /// Read what the stream has gained after a place. The kind is `es/read`.
    | Read of stream: string * after: Anchor

/// What an aggregate's component keeps open: its stream, which every start of the component reads whole. `run` counts the
/// times it was asked to read it again. The kind is `es/open`.
type OpenStream = { Stream: string; Run: int }

/// What a store answered an append.
[<RequireQualifiedAccess>]
type AppendAnswer =
    /// The records are stored, where they were decided.
    | Appended
    /// The store knows the command's key: an earlier attempt landed. Nothing was stored now.
    | AlreadyStored
    /// The stream had moved. Nothing was stored.
    | Stale
    /// The store cannot say whether the records landed.
    | Unknown of reason: string
    /// The store did not take the records, for another reason. Nothing was stored.
    | Refused of reason: string

/// The messages of an aggregate's component. An application dispatches `Ask`, `AskAs` and `Reopen`; the others are the
/// store's, and the performers' to send: a host that turns outside text into messages admits the first three alone.
[<RequireQualifiedAccess>]
type AggregateMsg<'cmd, 'event> =
    /// A command, known by the key its stamp gives (`Command.create`).
    | Ask of command: 'cmd
    /// A command known by a key the sender chose, so the same request made twice is one command: a caller's own retry, or a
    /// reaction's command, keyed on the record it reacts to (`Reaction.key`).
    | AskAs of key: string * command: 'cmd
    /// Read the whole stream again, after a fault.
    | Reopen
    /// The component has started, and its stream is being read. Whatever state the model held is dropped.
    | Opening
    /// The whole stream, or why it could not be read.
    | Opened of Result<OpRecord<Fact<'event>> list, string>
    /// The answer to the append under `key`.
    | AppendAnswered of key: string * AppendAnswer
    /// What the stream gained, or why it could not be read.
    | TailRead of Result<OpRecord<Fact<'event>> list, string>
    /// A restore found an effect unanswered and did not send it again. The command it was for is taken up once the
    /// stream is open, which every start does. It is for a restore alone.
    | Interrupted

/// What a command came to.
[<RequireQualifiedAccess>]
type CommandOutcome<'event, 'rej> =
    /// Its events are stored, by the append this component asked for.
    | Stored of records: OpRecord<Fact<'event>> list
    /// Its events had been stored already, `first` the first of them. Nothing was decided again.
    | AlreadyStored of first: EntryRef
    /// It decided no events, of the state as for `Rejected`. Its key is not taken.
    | NothingToStore
    /// `Decide` refused it, of the state as of the last record the stream held when it was read for this command.
    | Rejected of 'rej
    /// Another command was being stored, so this one was not taken. Ask again.
    | Busy
    /// The stream had not been read, so this one was not taken. Ask again.
    | NotOpen
    /// The stream had moved, and its events are not stored: it moved as often as they may be offered, or what the command
    /// decides now is not what its sender's step was admitted with. The model has read the stream since. Ask again.
    | Moved
    /// The store did not take its events. They are not stored.
    | NotStored of reason: string
    /// Whether its events are stored is not known. Ask again under the same key.
    | Unknown of reason: string

/// A command that is settled, and what it came to.
type Settled<'event, 'rej> = {
    Key: string
    Outcome: CommandOutcome<'event, 'rej>
}

/// Where the command in flight is.
[<RequireQualifiedAccess>]
type Stage<'event> =
    /// Its records are with the store.
    | Appending of records: OpRecord<Fact<'event>> list
    /// What the stream gained is being read: to see whether the command landed, and to decide it against what is there.
    | Reading
    /// Nothing is being asked for it: it waits for the stream to be open.
    | Waiting

/// The one command in flight.
type InFlight<'cmd, 'event> = {
    Command: Command<'cmd>
    Stage: Stage<'event>
    /// The text of the events its sender's step asked to store, and was admitted with; none when it has asked for nothing.
    Offered: string list
    /// How many more times events it decides may be offered to the store.
    Left: int
}

/// An aggregate's component: its state is as of the last record the store has said is stored.
type AggregateModel<'cmd, 'event, 'state, 'rej> = {
    Stream: string
    /// How often the stream was asked to be read again.
    Run: int
    /// The aggregate, folded from the stream; none until this start of the component has read it.
    Current: Current<'state> option
    InFlight: InFlight<'cmd, 'event> option
    /// The last command that was settled.
    Last: Settled<'event, 'rej> option
    /// Why the stream is not open, when it could not be read.
    Fault: string option
}

/// What a host fixes about an aggregate's component.
type AggregateOptions = {
    /// The name its commands' keys begin with. It tells two runtimes that write one stream apart (`Command.create`).
    Writer: string
    /// The actor its records name: the writer. `update` is not told who sent a message, so who asked is in the session's log
    /// and not in the stream; a command type that carries a person's id puts it in the event.
    Actor: Actor
    /// How many more times a command's events are offered to the store after the stream moved under them, decided again each
    /// time. At none they are offered once, and the command is then answered `Moved`: what is stored is exactly what the
    /// step that asked for it proposed.
    Retries: int
}

/// An aggregate as a component (DECISIONS.md D55). `update` decides a command against the model and asks for one append;
/// the model moves when the store answers and not before. It takes one command at a time.
module AggregateComponent =

    let private settle key outcome (model: AggregateModel<'cmd, 'event, 'state, 'rej>) =
        {
            model with
                InFlight = None
                Last = Some { Key = key; Outcome = outcome }
        },
        []

    /// Answer a command that was not taken. The one in flight stays.
    let private turnAway key outcome (model: AggregateModel<'cmd, 'event, 'state, 'rej>) =
        {
            model with
                Last = Some { Key = key; Outcome = outcome }
        },
        []

    /// Whether the command in flight landed is not known, or it has to be decided against what is there: read what the stream
    /// gained, or wait for the stream to be open.
    let private readOn (flight: InFlight<'cmd, 'event>) (model: AggregateModel<'cmd, 'event, 'state, 'rej>) =
        let at stage = {
            model with
                InFlight = Some { flight with Stage = stage }
        }

        match model.Current with
        | Some current -> at Stage.Reading, [ Do(StreamEffect.Read(model.Stream, current.Tip)) ]
        | None -> at Stage.Waiting, []

    /// Decide the command in flight against the aggregate as read, and ask for its append.
    ///
    /// `asked` says this is its sender's own step; otherwise the step is the answer of a read made for it, and the host is
    /// its author. So two things hold here. A decision to append nothing, on a state that may be old, is not final until
    /// the stream has been read: an append has the head to guard it, and that has not. And an answer's step offers no
    /// events but those the sender's step was admitted with: others would reach the gate under the host's name
    /// (DECISIONS.md D55.5).
    let private decide
        (aggregate: Aggregate<'cmd, 'event, 'state, 'rej>)
        (options: AggregateOptions)
        (asked: bool)
        (flight: InFlight<'cmd, 'event>)
        (current: Current<'state>)
        (model: AggregateModel<'cmd, 'event, 'state, 'rej>)
        =
        let key = flight.Command.Key

        let nothing outcome =
            if asked then
                readOn flight model
            else
                settle key outcome model

        match Aggregate.handle aggregate options.Actor flight.Command current current with
        | Ok(Handled.Duplicate existing) -> settle key (CommandOutcome.AlreadyStored existing) model
        | Ok(Handled.Appended(_, [])) -> nothing CommandOutcome.NothingToStore
        | Error(Refused.Rejected rejection) -> nothing (CommandOutcome.Rejected rejection)
        | Ok(Handled.Appended(_, records)) ->
            let offer =
                records |> List.map (fun record -> aggregate.Codec.Encode record.Op.Event)

            if asked || (flight.Left > 0 && offer = flight.Offered) then
                {
                    model with
                        InFlight =
                            Some {
                                flight with
                                    Stage = Stage.Appending records
                                    Offered = offer
                                    Left = if asked then flight.Left else flight.Left - 1
                            }
                },
                [
                    Do(
                        StreamEffect.Append {
                            Stream = model.Stream
                            Key = key
                            After = current.Tip
                            Records = records
                        }
                    )
                ]
            else
                settle key CommandOutcome.Moved model
        // The aggregate is both what was read and what is there, so this is never answered.
        | Error(Refused.Stale _) -> settle key CommandOutcome.Moved model

    let private ask aggregate options (command: Command<'cmd>) (model: AggregateModel<'cmd, 'event, 'state, 'rej>) =
        match model.Current, model.InFlight with
        | None, _ -> turnAway command.Key CommandOutcome.NotOpen model
        | Some _, Some _ -> turnAway command.Key CommandOutcome.Busy model
        | Some current, None ->
            decide
                aggregate
                options
                true
                {
                    Command = command
                    Stage = Stage.Waiting
                    Offered = []
                    Left = options.Retries
                }
                current
                model

    /// The aggregate after records the store holds, those it has folded already passed over.
    let private absorb aggregate (current: Current<'state>) (records: OpRecord<Fact<'event>> list) =
        records
        |> List.skipWhile (fun record -> record.Seq < current.Tip.Seq)
        |> Aggregate.advance aggregate current

    let private opened
        aggregate
        (read: Result<OpRecord<Fact<'event>> list, string>)
        (model: AggregateModel<'cmd, 'event, 'state, 'rej>)
        =
        let folded =
            read
            |> Result.bind (fun records ->
                Aggregate.advance aggregate (Aggregate.initial aggregate) records
                |> Result.mapError Detached.describe)

        match folded with
        | Error reason ->
            {
                model with
                    Current = None
                    Fault = Some reason
            },
            []
        | Ok current ->
            let model = {
                model with
                    Current = Some current
                    Fault = None
            }

            match model.InFlight with
            | None -> model, []
            | Some flight ->
                match KeyIndex.tryFind flight.Command.Key current.Keys, flight.Stage with
                | Some existing, _ -> settle flight.Command.Key (CommandOutcome.AlreadyStored existing) model
                | None, Stage.Waiting -> readOn flight model
                // Its effect is with a performer, and answers.
                | None, (Stage.Appending _ | Stage.Reading) -> model, []

    let private answered
        aggregate
        (key: string)
        (answer: AppendAnswer)
        (model: AggregateModel<'cmd, 'event, 'state, 'rej>)
        =
        match model.InFlight with
        | Some({ Stage = Stage.Appending records } as flight) when flight.Command.Key = key ->
            match answer, model.Current with
            | AppendAnswer.Refused reason, _ -> settle key (CommandOutcome.NotStored reason) model
            | AppendAnswer.Appended, Some current ->
                match absorb aggregate current records with
                | Ok current -> settle key (CommandOutcome.Stored records) { model with Current = Some current }
                | Error _ -> readOn flight model
            // Not open yet, or the stream holds records the model has not read.
            | AppendAnswer.Appended, None
            | (AppendAnswer.AlreadyStored | AppendAnswer.Stale | AppendAnswer.Unknown _), _ -> readOn flight model
        // The answer of an append whose command is settled: the stream, once read, held it.
        | _ -> model, []

    let private tailRead
        aggregate
        options
        (read: Result<OpRecord<Fact<'event>> list, string>)
        (model: AggregateModel<'cmd, 'event, 'state, 'rej>)
        =
        match model.Current, model.InFlight with
        // Nothing waits for it, and the next command finds out what the stream gained.
        | _, None
        | _, Some { Stage = Stage.Appending _ }
        | _, Some { Stage = Stage.Waiting } -> model, []
        | None, Some flight -> readOn flight model
        | Some current, Some flight ->
            let key = flight.Command.Key

            match
                read
                |> Result.bind (absorb aggregate current >> Result.mapError Detached.describe)
            with
            | Error reason -> settle key (CommandOutcome.Unknown reason) model
            | Ok current -> decide aggregate options false flight current { model with Current = Some current }

    /// What a message does to the model, and what it asks of the store.
    let update
        (aggregate: Aggregate<'cmd, 'event, 'state, 'rej>)
        (options: AggregateOptions)
        (stamp: Stamp)
        (msg: AggregateMsg<'cmd, 'event>)
        (model: AggregateModel<'cmd, 'event, 'state, 'rej>)
        : AggregateModel<'cmd, 'event, 'state, 'rej> * Step<AggregateMsg<'cmd, 'event>, StreamEffect<'event>> list =
        match msg with
        // One step takes one command at most, so a stamp's first position is the only one used.
        | AggregateMsg.Ask command -> ask aggregate options (Command.create options.Writer 0 stamp command) model
        | AggregateMsg.AskAs(key, command) ->
            ask
                aggregate
                options
                {
                    Key = key
                    Stamp = stamp
                    Body = command
                }
                model
        | AggregateMsg.Reopen ->
            {
                model with
                    Run = model.Run + 1
                    Current = None
            },
            []
        // The state is the stream's: a session's replay gave the model one, and it is not used (DECISIONS.md D55.4).
        | AggregateMsg.Opening ->
            {
                model with
                    Current = None
                    Fault = None
            },
            []
        | AggregateMsg.Opened read -> opened aggregate read model
        | AggregateMsg.AppendAnswered(key, answer) -> answered aggregate key answer model
        | AggregateMsg.TailRead read -> tailRead aggregate options read model
        | AggregateMsg.Interrupted ->
            match model.InFlight with
            | Some flight ->
                {
                    model with
                        InFlight = Some { flight with Stage = Stage.Waiting }
                },
                []
            | None -> model, []

    /// An aggregate's model before its stream is read.
    let init (stream: string) : AggregateModel<'cmd, 'event, 'state, 'rej> = {
        Stream = stream
        Run = 0
        Current = None
        InFlight = None
        Last = None
        Fault = None
    }

    /// The stream, kept open. A restored component lists it again and so reads it again, which is how its state comes
    /// from the stream on every start.
    let resources (model: AggregateModel<'cmd, 'event, 'state, 'rej>) : Map<ResourceKey, OpenStream> =
        Map.ofList [
            ResourceKey.named "es/open" model.Stream,
            {
                Stream = model.Stream
                Run = model.Run
            }
        ]

    /// The component of an aggregate kind. Its flags are the stream's name.
    let create
        (aggregate: Aggregate<'cmd, 'event, 'state, 'rej>)
        (options: AggregateOptions)
        (view: AggregateModel<'cmd, 'event, 'state, 'rej> -> 'view)
        : Component<
              string,
              AggregateModel<'cmd, 'event, 'state, 'rej>,
              AggregateMsg<'cmd, 'event>,
              StreamEffect<'event>,
              OpenStream,
              'view
           >
        =
        {
            Init = fun stream -> init stream, []
            Update = update aggregate options
            Resources = resources
            View = view
        }
