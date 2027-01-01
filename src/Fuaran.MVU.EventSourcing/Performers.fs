// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 Diametrical Ltd

namespace Fuaran.MVU.EventSourcing

open System
open Fuaran.Core
open Fuaran.MVU
open Fuaran.StreamStore

/// The kinds a host registers for event sourcing (DECISIONS.md D55). An append is `writes`, so a gate that asks approval
/// for a principal's writes parks its command, and this package has no part in it. Every answer is the host's own: a store
/// is the application's.
module StreamKinds =

    /// The class of a kind that reads a store.
    [<Literal>]
    let Reads = "reads"

    /// The class of a kind that stores something.
    [<Literal>]
    let Writes = "writes"

    let private kind id shape cls replies : EffectKind = {
        Id = id
        Shape = shape
        Classes = Set.singleton cls
        Determinism = Set.singleton Network
        Answers = FirstParty
        Replies = replies
    }

    /// Append one command's records: `StreamEffect.Append`. A host declares it idempotent to its session log
    /// (`Log.declareIdempotent`): the command's key makes a second attempt store nothing.
    let append = kind "es/append" Call Writes [ "es/appended" ]

    /// Read what a stream gained: `StreamEffect.Read`. It changes nothing, so a host may declare it idempotent too.
    let read = kind "es/read" Call Reads [ "es/tail" ]

    /// A stream kept open by its aggregate's component: `OpenStream`.
    let opened = kind "es/open" Stream Reads [ "es/opening"; "es/opened" ]

    /// A store's feed, followed from a position: `FeedSubscription`.
    let feed = kind "es/feed" Stream Reads [ "es/record"; "es/feed-fault" ]

    /// Every kind of this package.
    let all = [ append; read; opened; feed ]

/// Why a store did not do an act, in words, as a message carries it. The same words on both hosts.
module internal Reason =

    let private ofAppend (refusal: AppendRefusal) : string =
        match refusal with
        | AppendRefusal.Stale _ -> "the stream had moved"
        | AppendRefusal.Misplaced(expected, actual) ->
            sprintf "a record is at place %d, and place %d was expected" actual expected
        | AppendRefusal.Held detail -> "the stream is held: " + detail
        | AppendRefusal.Unkeepable detail -> "the store cannot keep the text: " + detail
        | AppendRefusal.Unavailable reason -> "the store is unavailable: " + reason
        | AppendRefusal.Indeterminate reason -> "the store cannot say: " + reason

    let private ofBreak (broken: ChainBreak) : string =
        sprintf "the records do not chain at %d: %s" broken.Index (ChainBreakReason.toString broken.Reason)

    let ofBound (refusal: BoundRefusal) : string =
        match refusal with
        | BoundRefusal.Store refusal -> ofAppend refusal
        | BoundRefusal.Broken broken -> ofBreak broken
        | BoundRefusal.Unencodable(index, reason) -> sprintf "record %d has no text: %s" index reason

    let ofLoad (fault: LoadFault) : string =
        match fault with
        | LoadFault.Read(BoundFault.Store reason) -> "the store could not read: " + reason
        | LoadFault.Read(BoundFault.Undecodable(seq, reason)) -> sprintf "row %d does not decode: %s" seq reason
        | LoadFault.Read(BoundFault.Broken broken) -> ofBreak broken
        | LoadFault.Detached detached -> Detached.describe detached

/// The performers of this package's kinds, over a store the host passes. A store may answer at once or later, and hands
/// its answers over on the thread the runtime runs on, as every performer does.
module StreamPerformers =

    let private local kind args : Invocation = {
        Kind = kind
        Args = Some args
        Destination = Local
    }

    let private place (anchor: Anchor) =
        "{\"seq\":"
        + string anchor.Seq
        + ",\"hash\":"
        + Jsonl.quote anchor.PrevHash
        + "}"

    /// An append's arguments as a gate and an approver see them: the stream, the key, the place, and each record as the
    /// line that would be stored. A grant is therefore for these records at this place, and for no others.
    let private appendArgs (binding: Binding<OpRecord<Fact<'event>>>) (request: AppendRequest<'event>) =
        let line record =
            match binding.Encode record with
            | Ok text -> text
            // The append itself is refused for it, and stores nothing.
            | Error reason -> "{\"unencodable\":" + Jsonl.quote reason + "}"

        "{\"stream\":"
        + Jsonl.quote request.Stream
        + ",\"key\":"
        + Jsonl.quote request.Key
        + ",\"after\":"
        + place request.After
        + ",\"records\":["
        + (request.Records |> List.map line |> String.concat ",")
        + "]}"

    let private answerOf (appended: Result<KeyedOutcome, BoundRefusal>) : AppendAnswer =
        match appended with
        | Ok(KeyedOutcome.Appended _) -> AppendAnswer.Appended
        | Ok(KeyedOutcome.Duplicate _) -> AppendAnswer.AlreadyStored
        | Error(BoundRefusal.Store(AppendRefusal.Stale _)) -> AppendAnswer.Stale
        | Error(BoundRefusal.Store(AppendRefusal.Indeterminate reason)) -> AppendAnswer.Unknown reason
        | Error refusal -> AppendAnswer.Refused(Reason.ofBound refusal)

    /// A stream effect, interpreted over a store: its invocation, and the act.
    let effect
        (aggregate: Aggregate<'cmd, 'event, 'state, 'rej>)
        (store: StreamStore)
        (effect: StreamEffect<'event>)
        : Handled<AggregateMsg<'cmd, 'event>> =
        let binding = Stored.binding aggregate

        match effect with
        | StreamEffect.Append request -> {
            Invocation = local StreamKinds.append.Id (appendArgs binding request)
            Perform =
                fun _ ->
                    Reply(fun deliver ->
                        Stored.append
                            binding
                            store
                            request.Stream
                            request.Key
                            request.After
                            request.Records
                            (fun appended ->
                                deliver "es/appended" (AggregateMsg.AppendAnswered(request.Key, answerOf appended))))
          }
        | StreamEffect.Read(stream, after) -> {
            Invocation =
                local StreamKinds.read.Id ("{\"stream\":" + Jsonl.quote stream + ",\"after\":" + place after + "}")
            Perform =
                fun _ ->
                    Reply(fun deliver ->
                        Stored.tail binding store stream after (fun read ->
                            deliver "es/tail" (AggregateMsg.TailRead(Result.mapError Reason.ofLoad read))))
          }

    /// An open stream, interpreted over a store: each start says so at once, before the host can hand the component
    /// another message, and then reads the stream whole.
    let openStream
        (aggregate: Aggregate<'cmd, 'event, 'state, 'rej>)
        (store: StreamStore)
        (opened: OpenStream)
        : Started<AggregateMsg<'cmd, 'event>> =
        {
            Invocation =
                local
                    StreamKinds.opened.Id
                    ("{\"stream\":"
                     + Jsonl.quote opened.Stream
                     + ",\"run\":"
                     + string opened.Run
                     + "}")
            Start =
                fun deliver ->
                    deliver "es/opening" AggregateMsg.Opening

                    Stored.tail
                        (Stored.binding aggregate)
                        store
                        opened.Stream
                        (Aggregate.initial aggregate).Tip
                        (fun read -> deliver "es/opened" (AggregateMsg.Opened(Result.mapError Reason.ofLoad read)))

                    // The runtime takes nothing more from a stopped instance, so a late answer is no one's.
                    { new IDisposable with
                        member _.Dispose() = ()
                    }
        }

    /// The interpreter of an aggregate's component on its own. An application that embeds the component calls `effect` and
    /// `openStream` from its own, with `Handled.mapMsg` and `Started.mapMsg`, and registers `StreamKinds.all`.
    let interpreter
        (aggregate: Aggregate<'cmd, 'event, 'state, 'rej>)
        (store: StreamStore)
        : Interpreter<AggregateMsg<'cmd, 'event>, StreamEffect<'event>, OpenStream> =
        Interpreter.create StreamKinds.all (effect aggregate store) (fun _ opened -> openStream aggregate store opened)
