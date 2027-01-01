// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 Diametrical Ltd

/// The SQLite store under the sample's scenarios, each run over a database file of its own that it removes; and
/// the check that the generated events are what their declaration generates. .NET only.
module SeatBooking.SqliteStorage

open System
open System.IO
open Fuaran.StreamStore
open Fuaran.MVU.Tests.Check

let sqlite () : Scenarios.Storage =
    let directory =
        Path.Combine(Path.GetTempPath(), "fuaran-mvu-seats-" + Guid.NewGuid().ToString "N")

    {
        Name = "sqlite"
        Open =
            fun () ->
                Directory.CreateDirectory directory |> ignore

                match SqliteStore.create ("Data Source=" + Path.Combine(directory, "seats.db") + ";Pooling=False") with
                | Ok store -> store
                | Error refusal -> failwithf "%A" refusal
        Remove =
            fun () ->
                if Directory.Exists directory then
                    Directory.Delete(directory, true)
    }

/// The committed event type and its text are what the generator writes from the declaration.
let cases: Case list = [
    case "Phase 875: the sample's generated events are what its declaration generates" (fun expect ->
        let rec root (directory: DirectoryInfo) =
            if File.Exists(Path.Combine(directory.FullName, "Fuaran.MVU.slnx")) then
                directory.FullName
            else
                root directory.Parent

        let committed name =
            File
                .ReadAllText(
                    Path.Combine(
                        root (DirectoryInfo AppContext.BaseDirectory),
                        "samples",
                        "SeatBooking",
                        "Generated",
                        name
                    )
                )
                .Replace("\r\n", "\n")

        match SeatBooking.Idl.Vocabulary.generated () with
        | Error reason -> expect reason false
        | Ok files ->
            for name, text in files do
                expect (name + " is not what the generator writes: run it again") (committed name = text))
]
