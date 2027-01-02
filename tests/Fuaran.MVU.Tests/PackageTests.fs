// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 Diametrical Ltd

/// The eight packages as they ship, read from the nupkg files `run.ps1`'s pack stage writes to `artifacts/pack/`, and
/// the build settings they ship from (Phase 789, DECISIONS.md D35; the seventh, Phase 851, D36; the eighth,
/// Phase 874, D53; Phase 875, D55). .NET only: it reads files.
module Fuaran.MVU.Tests.PackageTests

open System
open System.IO
open System.IO.Compression
open System.Reflection
open System.Text.RegularExpressions
open System.Xml.Linq
open Fuaran.MVU.Tests.Check

/// Every package this repository ships, each from `src/<id>/<id>.fsproj`.
let private ids = [
    "Fuaran.MVU.Kernel"
    "Fuaran.MVU"
    "Fuaran.MVU.Testing"
    "Fuaran.MVU.Session"
    "Fuaran.MVU.React"
    "Fuaran.MVU.Browser"
    "Fuaran.MVU.Remote"
    "Fuaran.MVU.EventSourcing"
]

let private file (relative: string) : string = Path.Combine(Ladder.repoRoot, relative)

/// The value of the one property `name` a props file at the root declares.
let private property (props: string) (name: string) : string =
    XDocument.Load(file props).Descendants(XName.Get name)
    |> Seq.map _.Value.Trim()
    |> Seq.exactlyOne

let private version () =
    property "Directory.Build.props" "Version"

/// The package of this id the pack stage wrote. Absent, the case fails: `pwsh ./run.ps1` packs before it tests.
let private nupkg (id: string) : string =
    let path = file (Path.Combine("artifacts", "pack", $"{id}.{version ()}.nupkg"))

    if not (File.Exists path) then
        failwith $"no package at {path}: run the pack stage first (pwsh ./run.ps1 packs before it tests)"

    path

let private entries (path: string) : string list =
    use zip = ZipFile.OpenRead path
    [ for entry in zip.Entries -> entry.FullName ]

let private nuspec (id: string) : XDocument =
    use zip = ZipFile.OpenRead(nupkg id)

    match zip.Entries |> Seq.tryFind (fun e -> e.FullName = $"{id}.nuspec") with
    | Some entry ->
        use stream = entry.Open()
        XDocument.Load stream
    | None -> failwith $"the package {id} holds no {id}.nuspec"

/// Every dependency a nuspec declares, in any target group: its id and its version as written.
let private dependencies (spec: XDocument) : (string * string) list =
    spec.Descendants()
    |> Seq.filter (fun e -> e.Name.LocalName = "dependency")
    |> Seq.map (fun e -> e.Attribute(XName.Get "id").Value, e.Attribute(XName.Get "version").Value)
    |> List.ofSeq

/// The one character a package path or an entry name must not hold.
let private backslash = char 92

let cases: Case list = [
    case "t6: every PackagePath the build props write uses forward slashes" (fun expect ->
        let paths =
            Regex.Matches(File.ReadAllText(file "Directory.Build.props"), "PackagePath=\"([^\"]*)\"")
            |> Seq.map _.Groups[1].Value
            |> List.ofSeq

        expect "the props write a package path" (not paths.IsEmpty)

        for path in paths do
            expect $"the package path {path} holds a backslash" (not (path.Contains backslash)))

    case "t6: each package ships its project file and sources under fable/, every entry named with forward slashes"
    <| fun expect ->
        for id in ids do
            let shipped = entries (nupkg id)

            for entry in shipped do
                expect
                    $"{id}: the entry {entry} holds a backslash or an empty segment"
                    (not (entry.Contains backslash || entry.Contains "//"))

            let compiled =
                XDocument.Load(file (Path.Combine("src", id, $"{id}.fsproj"))).Descendants(XName.Get "Compile")
                |> Seq.map (fun e -> e.Attribute(XName.Get "Include").Value)
                |> List.ofSeq

            expect $"{id}: the project compiles sources" (not compiled.IsEmpty)

            for source in $"{id}.fsproj" :: compiled do
                expect $"{id}: fable/{source} is missing" (List.contains $"fable/{source}" shipped)

    case
        "t5: every package names each Fuaran.Core package at FuaranCoreVersion, each Fuaran.StreamStore package at FuaranStreamStoreVersion, its own at the repository's version, and FSharp.Core at the pin"
    <| fun expect ->
        let core = property "Directory.Packages.props" "FuaranCoreVersion"
        let streamStore = property "Directory.Packages.props" "FuaranStreamStoreVersion"
        let fsharpCore = property "Directory.Build.props" "FSharpCoreVersion"

        for id in ids do
            for dependency, at in dependencies (nuspec id) do
                if dependency.StartsWith "Fuaran.Core." then
                    expect $"{id}: {dependency} at {at}, not {core}" (at = core)
                elif dependency.StartsWith "Fuaran.StreamStore" then
                    expect $"{id}: {dependency} at {at}, not {streamStore}" (at = streamStore)
                elif dependency.StartsWith "Fuaran.MVU" then
                    expect $"{id}: {dependency} at {at}, not {version ()}" (at = version ())
                elif dependency = "FSharp.Core" then
                    expect $"{id}: FSharp.Core at {at}, not {fsharpCore}" (at = fsharpCore)

    case "t5: Fuaran.MVU depends on the two Core packages its gate uses, the kernel and FSharp.Core, and nothing else"
    <| fun expect ->
        let named = dependencies (nuspec "Fuaran.MVU") |> List.map fst |> Set.ofList

        expect
            $"the dependencies are {named}"
            (named = set [
                "FSharp.Core"
                "Fuaran.MVU.Kernel"
                "Fuaran.Core.Function"
                "Fuaran.Core.AiSurface"
            ])

    case
        "851: Fuaran.MVU.Remote depends on the runtime and FSharp.Core, and on nothing outside the kernel, the runtime and Core"
    <| fun expect ->
        let named = dependencies (nuspec "Fuaran.MVU.Remote") |> List.map fst

        // Exactly the runtime and FSharp.Core: the kernel and Core come through the runtime, and nothing of a UI
        // language, a renderer or a transport is reached.
        expect $"the dependencies are {named}" (Set.ofList named = set [ "FSharp.Core"; "Fuaran.MVU" ])

    case
        "874: Fuaran.MVU.EventSourcing depends on the runtime, Core's op-stream, the stream-store library's two packages and FSharp.Core, and on nothing else"
    <| fun expect ->
        let named =
            dependencies (nuspec "Fuaran.MVU.EventSourcing") |> List.map fst |> Set.ofList

        expect
            $"the dependencies are {named}"
            (named = set [
                "FSharp.Core"
                "Fuaran.MVU"
                "Fuaran.Core.OpStream"
                "Fuaran.StreamStore"
                "Fuaran.StreamStore.Bound"
            ])

    case
        "the session log depends on the runtime, Core's op-stream, the stream-store library's port and binding and FSharp.Core, and on no store package"
    <| fun expect ->
        let named = dependencies (nuspec "Fuaran.MVU.Session") |> List.map fst |> Set.ofList

        expect
            $"the dependencies are {named}"
            (named = set [
                "FSharp.Core"
                "Fuaran.MVU"
                "Fuaran.Core.OpStream"
                "Fuaran.StreamStore"
                "Fuaran.StreamStore.Bound"
            ])

    case
        "874: no other package of this repository depends on Fuaran.MVU.EventSourcing, and none but it and the session log on the stream-store library"
    <| fun expect ->
        for id in ids |> List.except [ "Fuaran.MVU.EventSourcing" ] do
            for dependency, _ in dependencies (nuspec id) do
                expect
                    $"{id} depends on {dependency}"
                    (dependency <> "Fuaran.MVU.EventSourcing"
                     && (id = "Fuaran.MVU.Session" || not (dependency.StartsWith "Fuaran.StreamStore")))

    case "875: the sample is built and never packed, and no package references it"
    <| fun expect ->
        let samples =
            Directory.GetFiles(file "samples", "*.fsproj", SearchOption.AllDirectories)

        expect "a sample's project is found" (samples.Length = 2)

        for path in samples do
            expect
                $"{Path.GetFileName path} says it is not packable"
                (XDocument.Load(path).Descendants(XName.Get "IsPackable")
                 |> Seq.exists (fun packable -> packable.Value.Trim() = "false"))

        for id in ids do
            expect
                $"{id} references a sample"
                (not ((File.ReadAllText(file $"src/{id}/{id}.fsproj")).Contains "samples/"))

    case "t4: the test host, which references the proof oracle, runs on the FSharp.Core the repository pins"
    <| fun expect ->
        let pinned = property "Directory.Build.props" "FSharpCoreVersion"

        let informational =
            typeof<option<int>>.Assembly
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
                .InformationalVersion

        expect
            $"FSharp.Core {informational} is not {pinned}"
            (informational = pinned
             || informational.StartsWith(pinned + "-", StringComparison.Ordinal)
             || informational.StartsWith(pinned + "+", StringComparison.Ordinal))
]
