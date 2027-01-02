// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 Diametrical Ltd

namespace Fuaran.MVU.Session

open Fuaran.Core
open Fuaran.StreamStore

/// The session log as a Core op-stream: its op is the `Entry`, encoded canonically (`EntryCodec`), hashed under the
/// canonical config by the host's chain hash. This stream reads only the codec, which is all Core's verifiers and
/// line reader need; the replay's stream (`Log.stream`) is the same codec with the component as its reducer.
module LogStream =

    /// The witness Core's verifiers and line reader read: the codec, and a reducer that changes nothing.
    let witness: StreamWitness<Entry, unit, unit> = {
        Apply = fun _ state -> Ok state
        Encode = EntryCodec.encode
        Decode = EntryCodec.decode
    }

    /// The log's stream under `hashFn`.
    let create (hashFn: HashFn) : Stream<Entry, unit, unit> = OpStream.canonical hashFn witness

    /// Whether `records` verify as a chain under `hashFn`: Core's `OpStream.verifyChain`.
    let verify (hashFn: HashFn) (records: OpRecord<Entry> list) : bool =
        OpStream.verifyChain (create hashFn) records

/// Why a record is not known to be in the log (DECISIONS.md D59). Two cases say the log may hold it all the same,
/// `Indeterminate` and `Unanswered`; every other says it was not written (`AppendFault.mayHaveLanded`).
///
/// After `Stale`, `Indeterminate` and `Unanswered` the session must be restored from the log before it goes on: where
/// the log stands is not where the session stands, or nobody knows. After the other three the log stands where the
/// session does, and the session can record again.
[<RequireQualifiedAccess>]
type AppendFault =
    /// Another writer appended first: the log is at `actual`, and the record hangs from `expected`. Not written, and
    /// every later record of this session is refused the same way. Restore.
    | Stale of expected: Head * actual: Head
    /// Another live process holds the log. Not written.
    | Held of detail: string
    /// The store cannot say whether the record landed: its storage failed once the write was asked of it, or it raised
    /// an exception. Restore: what the log holds is what happened.
    | Indeterminate of reason: string
    /// The store answers after the call, and a session records within it. The record may still land. Such a store is no
    /// store for a session: restore over one that answers at once.
    | Unanswered
    /// The store could not do it: its storage failed or could not be reached. Not written.
    | Unavailable of reason: string
    /// This record cannot be written, now or later: its text cannot be kept as it is, or it does not chain from where it
    /// says it hangs, as under another hash than the store's. Not written.
    | Unwritable of reason: string

module AppendFault =

    /// Whether the log may hold the record: `Indeterminate` and `Unanswered`. Every other fault wrote nothing.
    let mayHaveLanded (fault: AppendFault) : bool =
        match fault with
        | AppendFault.Indeterminate _
        | AppendFault.Unanswered -> true
        | AppendFault.Stale _
        | AppendFault.Held _
        | AppendFault.Unavailable _
        | AppendFault.Unwritable _ -> false

    /// The fault in words, for a log or a message: never to be read back.
    let toString (fault: AppendFault) : string =
        match fault with
        | AppendFault.Stale(expected, actual) ->
            sprintf
                "another writer appended first: the record follows %d records, and the log holds %d"
                expected.Seq
                actual.Seq
        | AppendFault.Held detail -> "the log is held by another process: " + detail
        | AppendFault.Indeterminate reason -> "the record may have landed: " + reason
        | AppendFault.Unanswered -> "the record may still land: the store answers after the call"
        | AppendFault.Unavailable reason -> "the store could not append: " + reason
        | AppendFault.Unwritable reason -> "the record cannot be written: " + reason

    let internal ofRefusal (refusal: BoundRefusal) : AppendFault =
        match refusal with
        | BoundRefusal.Store(AppendRefusal.Stale(expected, actual)) -> AppendFault.Stale(expected, actual)
        | BoundRefusal.Store(AppendRefusal.Held detail) -> AppendFault.Held detail
        | BoundRefusal.Store(AppendRefusal.Indeterminate reason) -> AppendFault.Indeterminate reason
        | BoundRefusal.Store(AppendRefusal.Unavailable reason) -> AppendFault.Unavailable reason
        | BoundRefusal.Store(AppendRefusal.Unkeepable detail) -> AppendFault.Unwritable detail
        | BoundRefusal.Store(AppendRefusal.Misplaced(expected, actual)) ->
            AppendFault.Unwritable(sprintf "its row names place %d, and the next is %d" actual expected)
        | BoundRefusal.Broken broken ->
            AppendFault.Unwritable("it does not chain: " + ChainBreakReason.toString broken.Reason)
        | BoundRefusal.Unencodable(_, reason) -> AppendFault.Unwritable reason

/// Where a session's records go (DECISIONS.md D28.7, D59). The session appends each record as it is chained, and the
/// answer says whether it is in the log; `Records` reads the log back. A store raises nothing for a record it did not
/// keep: it answers the fault.
type Store = {
    Append: OpRecord<Entry> -> Result<unit, AppendFault>
    Records: unit -> Result<OpRecord<Entry> list, string>
}

module Store =

    /// An append through code that may raise. An exception says nothing of whether the record landed.
    let private attempted (append: unit -> Result<unit, AppendFault>) : Result<unit, AppendFault> =
        try
            append ()
        with ex ->
            Error(AppendFault.Indeterminate ex.Message)

    /// The default, and the only store in a browser unless the host declares one of its own: the records in memory,
    /// gone with the page.
    let inMemory () : Store =
        let records = ResizeArray<OpRecord<Entry>>()

        {
            Append = fun record -> Ok(records.Add record)
            Records = fun () -> Ok(List.ofSeq records)
        }

    /// Line persistence through Core's JSONL: each record is written as one line (`Jsonl.tryWrite`) through
    /// `append`, and `read` hands back the whole text, which Core's verified reader (`Jsonl.readVerified`) reads and
    /// checks as a chain. The text goes wherever the host's two functions put it. Nothing guards an append: two
    /// sessions over one text both write to it, and it no longer reads. `ofStreamStore` is guarded.
    let lines (hashFn: HashFn) (append: string -> unit) (read: unit -> string) : Store =
        let stream = LogStream.create hashFn

        {
            Append =
                fun record ->
                    match Jsonl.tryWrite stream.Witness [ record ] with
                    | Ok line -> attempted (fun () -> Ok(append (line + "\n")))
                    | Error fault -> Error(AppendFault.Unwritable(JsonlWriteFault.toString fault))
            Records =
                fun () ->
                    let text = read ()

                    if text.Length = 0 then
                        Ok []
                    else
                        Jsonl.readVerified stream (text.TrimEnd('\n'))
                        |> Result.mapError StreamLoadFault.toString
        }

    let private readFault (fault: BoundFault) : string =
        match fault with
        | BoundFault.Store reason -> reason
        | BoundFault.Undecodable(seq, reason) -> sprintf "row %d is not a record of the log: %s" seq reason
        | BoundFault.Broken broken ->
            sprintf "the records do not chain at index %d: %s" broken.Index (ChainBreakReason.toString broken.Reason)

    /// A session log in the stream `stream` of any store of the `Fuaran.StreamStore` library, under `hashFn`, the chain
    /// hash of the session's options. The store must answer before its act returns, as the library's memory, file and
    /// SQLite stores do.
    ///
    /// Every append is made at the head the record itself hangs from, so a second writer is refused (`AppendFault.Stale`)
    /// and never interleaved; none is tried again. The record is walked as a chain before it is written
    /// (`Admission.Full`), so a log that could not be read back is refused at its first step and not at a restore.
    let ofStreamStore (hashFn: HashFn) (store: StreamStore) (stream: string) : Store =
        let binding = Bound.ofStream (LogStream.create hashFn)

        let headBefore (record: OpRecord<Entry>) : Head =
            if record.Seq = 0 then
                Head.empty
            else
                {
                    Seq = record.Seq
                    Hash = record.PrevHash
                }

        /// The whole log: what the stream holds, when that is every row it was ever appended. A stream whose first rows
        /// were compacted away is refused, for a session replays from the first record.
        let whole: Reply<Result<OpRecord<Entry> list, string>> =
            (StreamStore.streams store).Head stream
            |> Reply.bind (fun head ->
                match head with
                | Error reason -> Reply.now (Error reason)
                | Ok head when head = Head.empty -> Reply.now (Ok [])
                | Ok head ->
                    Bound.read binding store stream 1 head.Seq
                    |> Reply.map (fun read ->
                        match read with
                        | Error fault -> Error(readFault fault)
                        | Ok records when records.Length <> head.Seq ->
                            Error(
                                sprintf
                                    "the stream '%s' holds %d of its %d rows: a session log is read from its first"
                                    stream
                                    records.Length
                                    head.Seq
                            )
                        | Ok records -> Ok records))

        {
            Append =
                fun record ->
                    attempted (fun () ->
                        match Reply.tryNow (Bound.append binding store stream (headBefore record) [ record ]) with
                        | Some(Ok _) -> Ok()
                        | Some(Error refusal) -> Error(AppendFault.ofRefusal refusal)
                        | None -> Error AppendFault.Unanswered)
            Records =
                fun () ->
                    Reply.tryNow whole
                    |> Option.defaultValue (
                        Error "the store answers after the call, and a session log is read within it"
                    )
        }
