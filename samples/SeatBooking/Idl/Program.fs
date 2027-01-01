// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 Diametrical Ltd

/// Writes the toy's event type and its text from their declaration. From the repository's root:
/// `dotnet run --project samples/SeatBooking/Idl -- samples/SeatBooking/Generated`.
module SeatBooking.Idl.Program

open System.IO

[<EntryPoint>]
let main argv =
    match argv, Vocabulary.generated () with
    | [| directory |], Ok files ->
        for name, text in files do
            File.WriteAllText(Path.Combine(directory, name), text)
            printfn "wrote %s" name

        0
    | [| _ |], Error reason ->
        eprintfn "%s" reason
        1
    | _ ->
        eprintfn "the directory to write to is the one argument"
        2
