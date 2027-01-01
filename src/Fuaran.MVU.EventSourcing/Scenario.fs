// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 Diametrical Ltd

namespace Fuaran.MVU.EventSourcing

open Fuaran.Core
open Fuaran.MVU

/// A test of a decider, as data: given these events, when this command is decided, then these events or this refusal.
type Scenario<'cmd, 'event, 'rej> = {
    Name: string
    Given: 'event list
    /// The stamp the command is decided under (`Stamp.forTest` gives one).
    At: Stamp
    When: 'cmd
    Then: Result<'event list, 'rej>
}

/// Scenarios, run. Each check answers the failures it found, as sentences, so a test framework on either host reports
/// them and this package depends on none.
module Scenario =

    let private stateOf (decider: Decider<'cmd, 'event, 'state, 'rej>) (scenario: Scenario<'cmd, 'event, 'rej>) =
        List.fold decider.Evolve decider.Initial scenario.Given

    /// What the command decides after the events given.
    let outcome
        (decider: Decider<'cmd, 'event, 'state, 'rej>)
        (scenario: Scenario<'cmd, 'event, 'rej>)
        : Result<'event list, 'rej> =
        decider.Decide scenario.At scenario.When (stateOf decider scenario)

    /// The scenarios whose command decided something else.
    let failures
        (decider: Decider<'cmd, 'event, 'state, 'rej>)
        (scenarios: Scenario<'cmd, 'event, 'rej> list)
        : string list when 'event: equality and 'rej: equality =
        scenarios
        |> List.choose (fun scenario ->
            let actual = outcome decider scenario

            if actual = scenario.Then then
                None
            else
                Some(sprintf "%s: expected %A, and it was %A" scenario.Name scenario.Then actual))

    /// The determinism law, over the scenarios as inputs: `Evolve` and `Decide` run twice give the same state and the
    /// same decision. Everything here is a function of its arguments or it is nothing, and a test can only look.
    let deterministic
        (decider: Decider<'cmd, 'event, 'state, 'rej>)
        (scenarios: Scenario<'cmd, 'event, 'rej> list)
        : string list when 'event: equality and 'rej: equality and 'state: equality =
        scenarios
        |> List.collect (fun scenario -> [
            if stateOf decider scenario <> stateOf decider scenario then
                sprintf "%s: Evolve gave a different state the second time" scenario.Name
            if outcome decider scenario <> outcome decider scenario then
                sprintf "%s: Decide gave a different decision the second time" scenario.Name
        ])

/// The law of event versions: text once stored is read back and written out the same for ever. An application keeps a line
/// of every event case it has ever stored and runs these over them, so a case that was edited, or a decoder that quietly
/// turns an old event into a new one, fails here and not when a stored stream is next read, as a chain that
/// seems to have been tampered with.
module Corpus =

    /// The stored event texts that do not decode, or do not encode back to their own bytes.
    let events (codec: EventCodec<'event>) (lines: string list) : string list =
        lines
        |> List.indexed
        |> List.choose (fun (i, line) ->
            match codec.Decode line with
            | Error reason -> Some(sprintf "event %d does not decode: %s" (i + 1) reason)
            | Ok event ->
                let written = codec.Encode event

                if written = line then
                    None
                else
                    Some(sprintf "event %d encodes back as %s, and it was stored as %s" (i + 1) written line))

    /// An event as the text it was stored as.
    let private asStored: EventCodec<string> = { Encode = id; Decode = Ok }

    /// What is wrong with a stored stream, given as its record lines. It is verified twice, over the events' stored text
    /// and over the events as the codec decodes them, so a stream that was altered is told from a codec that
    /// changed; then every record must be written back as the line it was read from.
    let stream (hashFn: HashFn) (codec: EventCodec<'event>) (lines: string list) : string list =
        let text = String.concat "\n" lines

        let verified codec =
            Jsonl.readVerified (Facts.stream hashFn codec) text
            |> Result.mapError StreamLoadFault.toString

        match lines, verified asStored, verified codec with
        | [], _, _ -> []
        | _, Error reason, _ -> [ "the stream does not verify from its stored text: " + reason ]
        | _, Ok _, Error reason -> [ "the stream verifies from its stored text and not as decoded: " + reason ]
        | _, Ok _, Ok records ->
            List.zip lines records
            |> List.indexed
            |> List.choose (fun (i, (line, record)) ->
                let written = Jsonl.write (Facts.stream hashFn codec).Witness [ record ]

                if written = line then
                    None
                else
                    Some(sprintf "record %d is written back as %s, and it was stored as %s" (i + 1) written line))
