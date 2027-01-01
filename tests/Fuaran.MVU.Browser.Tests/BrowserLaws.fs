// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 Diametrical Ltd

/// The browser package's laws (Phase 719, t5; DECISIONS.md D30.9). Under the scripted interpreter of
/// `Fuaran.MVU.Testing`, each standard effect is a value compared without a browser; against a stand-in for the DOM,
/// each performer does what its kind says, an unregistered or refused kind performs nothing, and the browser host
/// queues, yields and reports as D30.7 says. Host-neutral: the same file runs on .NET and under Fable on Node, and its
/// last lines are the runner.
module Fuaran.MVU.Browser.Tests.BrowserLaws

open System
open System.Collections.Generic
open Fuaran.ClientEffects
open Fuaran.MVU
open Fuaran.MVU.Browser
open Fuaran.MVU.Testing
open Fuaran.MVU.Tests.Check

// ---------------------------------------------------------------------------------------------------------------
// The stand-in. Every DOM call is written to `Calls` as a sentence; a delay and a file read wait in a task queue the
// law runs when it chooses; an interval fires when the law ticks it; elements are addressed by id.
// ---------------------------------------------------------------------------------------------------------------

/// An element of the stand-in's document.
type Element(id: string) =
    member _.Id = id

/// The stand-in for the browser.
type StandIn() =
    let calls = ResizeArray<string>()
    let errors = ResizeArray<string>()
    let tasks = Queue<unit -> unit>()
    let intervals = Dictionary<int, unit -> unit>()
    let storage = Dictionary<string, string>()
    let elements = HashSet<string>()
    let files = Dictionary<string, string>()
    let listeners = Dictionary<int, string -> unit>()
    let everHeard = ResizeArray<string -> unit>()
    let mutable nextInterval = 0
    let mutable nextListener = 0
    let mutable address = "https://app.test/"

    let areaKey (area: StorageArea) (key: string) =
        (match area with
         | StorageArea.Local -> "local:"
         | StorageArea.Session -> "session:")
        + key

    /// What the reader answers a confirmation.
    member val ConfirmAnswer = true with get, set

    /// Every DOM call, in order.
    member _.Calls: string list = List.ofSeq calls

    /// Every sentence written to the error console.
    member _.Errors: string list = List.ofSeq errors

    /// How many intervals are running.
    member _.Intervals = intervals.Count

    /// How many tasks wait.
    member _.Pending = tasks.Count

    /// Add an element; with `file`, it holds a selected file with that body.
    member _.AddElement(id: string, file: string option) =
        elements.Add id |> ignore

        match file with
        | Some body -> files[id] <- body
        | None -> ()

    /// Run every waiting task, including those the tasks queue.
    member _.RunTasks() =
        while tasks.Count > 0 do
            tasks.Dequeue () ()

    /// Fire every running interval once.
    member _.Tick() =
        for callback in List.ofSeq intervals.Values do
            callback ()

    /// How many address listeners are registered.
    member _.Listeners = listeners.Count

    /// The reader moves the address (back, forward, or a fragment link): the address changes, and every registered
    /// listener hears it, as `popstate` or `hashchange` would.
    member _.Move(href: string) =
        address <- href

        for callback in List.ofSeq listeners.Values do
            callback href

    /// Call the `index`th listener ever registered, whether or not it has been removed: a browser event already
    /// queued when the listener was taken away.
    member _.HeardLate(index: int, href: string) = everHeard[index]href

    /// The browser, as the performers and the host use it.
    member this.Dom: Dom = {
        WriteClipboard = fun text -> calls.Add("clipboard " + text)
        Assign = fun url -> calls.Add("assign " + url)
        OpenBlank = fun url -> calls.Add("open " + url)
        PushState = fun route -> calls.Add("push " + route)
        Resolve =
            fun nodeId ->
                if elements.Contains nodeId then
                    Some(box (Element nodeId))
                else
                    None
        Focus = fun element -> calls.Add("focus " + (unbox<Element> element).Id)
        Download = fun url name -> calls.Add("download " + url + " " + name)
        ReadFile =
            fun element encoding deliver ->
                let id = (unbox<Element> element).Id
                calls.Add("read " + id + " " + encoding)

                tasks.Enqueue(fun () ->
                    match files.TryGetValue id with
                    | true, body -> deliver (Ok(encoding + ":" + body))
                    | _ -> deliver (Error NoFile))
        Print = fun () -> calls.Add "print"
        Confirm =
            fun prompt ->
                calls.Add("confirm " + prompt)
                this.ConfirmAnswer
        StorageGet =
            fun area key ->
                match storage.TryGetValue(areaKey area key) with
                | true, value -> Some value
                | _ -> None
        StorageSet = fun area key value -> storage[areaKey area key] <- value
        StorageRemove = fun area key -> storage.Remove(areaKey area key) |> ignore
        Delay =
            fun milliseconds callback ->
                calls.Add(sprintf "delay %d" milliseconds)
                tasks.Enqueue callback
        Repeat =
            fun milliseconds callback ->
                let id = nextInterval
                nextInterval <- nextInterval + 1
                calls.Add(sprintf "repeat %d" milliseconds)
                intervals[id] <- callback

                { new IDisposable with
                    member _.Dispose() =
                        calls.Add(sprintf "clear %d" milliseconds)
                        intervals.Remove id |> ignore
                }
        Href = fun () -> address
        ListenLocation =
            fun callback ->
                let id = nextListener
                nextListener <- nextListener + 1
                calls.Add "listen"
                listeners[id] <- callback
                everHeard.Add callback

                { new IDisposable with
                    member _.Dispose() =
                        calls.Add "unlisten"
                        listeners.Remove id |> ignore
                }
        Error = fun message -> errors.Add message
    }

    /// The DOM calls that are not the host's own scheduling.
    member this.Performed: string list =
        this.Calls |> List.filter (fun call -> call <> "delay 0")

// ---------------------------------------------------------------------------------------------------------------
// A component that runs whatever standard effects it is handed and keeps every answer.
// ---------------------------------------------------------------------------------------------------------------

type Msg =
    | Run of StandardEffect list
    | Answered of StandardAnswer
    | Ticking of bool
    | Watching of labels: string list
    | Noop

type Model = {
    Answers: StandardAnswer list
    Ticking: bool
    Watching: string list
}

let private runner: Component<unit, Model, Msg, StandardEffect, StandardResource, Model> =
    Component.plain
        (fun () ->
            {
                Answers = []
                Ticking = false
                Watching = []
            },
            [])
        (fun msg model ->
            match msg with
            | Run effects -> model, List.map Do effects
            | Answered answer ->
                {
                    model with
                        Answers = model.Answers @ [ answer ]
                },
                []
            | Ticking on -> { model with Ticking = on }, []
            | Watching labels -> { model with Watching = labels }, []
            | Noop -> model, [])
        (fun model ->
            Map.ofList [
                if model.Ticking then
                    ResourceKey.constant "tick", Every("tick", 1000)
                for label in model.Watching do
                    ResourceKey.constant ("location " + label), Location label
            ])
        id

/// The runner mounted on the browser host over the stand-in, with `decide` and `fuel`.
let private mountWith
    (s: StandIn)
    (fuel: Fuel)
    (decide: Interpreter<Msg, StandardEffect, StandardResource> -> Decide<StandardEffect, StandardResource>)
    (interpreter: Interpreter<Msg, StandardEffect, StandardResource>)
    =
    let host = {
        BrowserHost.create (decide interpreter) s.Dom (HarnessOptions.countingClock ()) 7UL ignore with
            Fuel = fuel
    }

    BrowserHost.mount host runner interpreter ()

let private mountOn (s: StandIn) =
    mountWith s Fuel.defaults (fun _ -> Decide.allowAll) (StandardInterpreter.create s.Dom Answered)

let private run (effects: StandardEffect list) =
    let s = StandIn()
    let r = mountOn s
    r.Dispatch(Run effects, User "test") |> ignore
    s, r

/// The author of the envelope that carried `answer`.
let private authorOf (r: Runtime<_, Model, Msg, _, _, _>) (answer: StandardAnswer) : Principal option =
    r.Log
    |> List.tryPick (fun record ->
        match record.Of with
        | Step envelope when envelope.Msg = Answered answer -> Some envelope.Author
        | _ -> None)

let private every: StandardEffect list = [
    Client(WriteToClipboard "copied")
    Client(Navigate("/here", NavigateTarget.Self))
    Client(PushState "/state")
    Client(Focus "name")
    Client(Download("/report.csv", "report.csv"))
    Client(ReadFileBody("upload", "Text"))
    Client Print
    Client(Confirm("Sure?", "t1"))
    ReadStorage(StorageArea.Local, "k")
    WriteStorage(StorageArea.Session, "k", "v")
    RemoveStorage(StorageArea.Local, "k")
    After("soon", 50)
]

let private resources: (ResourceKey * StandardResource) list = [
    ResourceKey.constant "tick", Every("tick", 1000)
    ResourceKey.constant "address", Location "address"
]

/// An audit of the standard performers over the stand-in, as `change` leaves the interpreter, held open until every
/// task has run, every interval has ticked and the address has moved.
let private auditing (change: Dom -> Interpreter<Msg, StandardEffect, StandardResource> -> Interpreter<Msg, _, _>) =
    let s = StandIn()
    s.AddElement("name", None)
    s.AddElement("upload", Some "body")

    let running =
        Audit.start
            (fun recorder ->
                let dom = BrowserHost.touching recorder.Touch s.Dom
                change dom (StandardInterpreter.create dom Answered))
            (Client(Navigate("https://example.com/", NavigateTarget.Blank)) :: every)
            resources

    s.RunTasks()
    s.Tick()
    s.Move "https://app.test/moved"
    s, running.Finish()

let private kindNamed (name: string) =
    Standard.kinds |> List.find (fun k -> k.Id = Standard.Prefix + name)

// ---------------------------------------------------------------------------------------------------------------
// The laws.
// ---------------------------------------------------------------------------------------------------------------

let cases: Case list = [
    case "every standard effect has a kind, registered once under the package's prefix" (fun expect ->
        let ids = Standard.kinds |> List.map (fun k -> k.Id)
        expect "fourteen kinds" (List.length ids = 14)
        expect "every id is distinct" (List.length (List.distinct ids) = 14)
        expect "every id is under the prefix" (ids |> List.forall (fun id -> id.StartsWith Standard.Prefix))

        for effect in every do
            expect (sprintf "%s is registered" (Standard.kindOf effect)) (List.contains (Standard.kindOf effect) ids)

        expect "the repeating timer is registered" (List.contains Standard.EveryKind ids)
        expect "the address is registered" (List.contains Standard.LocationKind ids)

        let registered: Result<Gate<StandardEffect, StandardResource>, string> =
            Gate.create Standard.kinds [] (fun _ -> []) Gate.allowAll

        expect "Core's registry takes every kind" registered.IsOk)

    case "the client kinds are named by the vocabulary's discriminator" (fun expect ->
        for effect in every do
            match effect with
            | Client clientEffect ->
                expect
                    (sprintf "%A" clientEffect)
                    (Standard.kindOf effect = Standard.Prefix + ClientEffect.kind clientEffect)
            | _ -> ())

    case "each kind registers with the classes D30.2 decides" (fun expect ->
        let classes name = (kindNamed name).Classes

        let is name (expected: string list) =
            expect name (classes name = Set.ofList expected)

        is "WriteToClipboard" [ Standard.Writes ]
        is "Navigate" [ Standard.Navigation ]
        is "PushState" [ Standard.Navigation ]
        is "Focus" [ Standard.UserVisible ]
        is "Download" [ Standard.Writes; Standard.UserVisible ]
        is "ReadFileBody" [ Standard.Reads ]
        is "Print" [ Standard.UserVisible ]
        is "Confirm" [ Standard.UserVisible ]
        is "ReadStorage" [ Standard.Reads ]
        is "WriteStorage" [ Standard.Writes ]
        is "RemoveStorage" [ Standard.Writes ]
        is "After" []
        is "Every" []
        is "Location" [ Standard.Reads ])

    case "a kind that answers is a call, one that does not is a signal, the repeating timer is a stream" (fun expect ->
        for name in [ "ReadFileBody"; "Confirm"; "ReadStorage"; "After" ] do
            expect (name + " is a call") ((kindNamed name).Shape = Call)

        for name in
            [
                "WriteToClipboard"
                "Navigate"
                "PushState"
                "Focus"
                "Download"
                "Print"
                "WriteStorage"
                "RemoveStorage"
            ] do
            expect (name + " is a signal") ((kindNamed name).Shape = Shape.Signal)

        expect "Every is a stream" ((kindNamed "Every").Shape = Stream)
        expect "Location is a stream" ((kindNamed "Location").Shape = Stream)
        expect "an address is foreign content" ((kindNamed "Location").Answers = Untrusted "location")
        expect "an address change is its one event" ((kindNamed "Location").Replies = [ "LocationChanged" ])
        expect "a file's body is foreign content" ((kindNamed "ReadFileBody").Answers = Untrusted "file")
        expect "storage is foreign content" ((kindNamed "ReadStorage").Answers = Untrusted "storage")
        expect "a confirmation is the host's" ((kindNamed "Confirm").Answers = FirstParty)
        expect "the timers read the clock" ((kindNamed "After").Determinism = Set.ofList [ Clock ]))

    case "an invocation carries the wire encoding and goes where its URL goes" (fun expect ->
        let copy = Client(WriteToClipboard "x")
        let i = Standard.invocation copy

        expect
            "a client effect's arguments are its encoding"
            (i.Args = Some(ClientEffect.encode (WriteToClipboard "x")))

        expect "the clipboard is local" (i.Destination = Local)

        let away =
            Standard.invocation (Client(Navigate("HTTPS://Example.com:8443/a?b#c", NavigateTarget.Blank)))

        expect "an absolute URL goes to its origin" (away.Destination = Remote "https://example.com:8443")

        let relative = Standard.invocation (Client(Navigate("/a/b", NavigateTarget.Self)))
        expect "a route goes nowhere" (relative.Destination = Local)

        let cdn = Standard.invocation (Client(Download("//cdn.example/f.csv", "f.csv")))
        expect "a scheme-relative URL goes to its host" (cdn.Destination = Remote "//cdn.example")

        let read = Standard.invocation (ReadStorage(StorageArea.Local, "k"))
        expect "storage's arguments are canonical" (read.Args = Some """{"area":"Local","key":"k"}""")

        let timer = Standard.invocation (After("t", 5))
        expect "the timer's arguments are canonical" (timer.Args = Some """{"label":"t","milliseconds":5}"""))

    // Phase 857, DECISIONS.md D43: the destination is the WHATWG parser's reading (Fuaran.ClientEffects' `Url`), not a
    // prefix match, so a URL the browser takes off-origin is never decided as local.
    case "a URL goes where the browser's parser takes it, and a refused scheme is never local" (fun expect ->
        let goes url = Standard.destinationOf url

        expect "a network-path reference is remote" (goes "//evil.example/path" = Remote "//evil.example")
        expect "behind a C0 control" (goes "\u0001//evil.example/path" = Remote "//evil.example")
        expect "behind a space and a tab" (goes " \t//evil.example/path" = Remote "//evil.example")
        expect "with backslashes" (goes "\\\\evil.example/path" = Remote "//evil.example")
        expect "with a slash and a backslash" (goes "/\\evil.example/path" = Remote "//evil.example")
        expect "with a tab inside the slashes" (goes "/\t/evil.example/path" = Remote "//evil.example")
        expect "a special scheme with no slashes" (goes "https:evil.example/x" = Remote "https://evil.example")
        expect "mailto leaves the page" (goes "mailto:a@b.example" = Remote "mailto:")
        expect "a script URL split by a tab" (goes "java\tscript:alert(1)" = Remote "javascript:")
        expect "a script URL behind a C0 control" (goes "\u0000javascript:alert(1)" = Remote "javascript:")
        expect "a data URL" (goes "data:text/html,x" = Remote "data:")
        expect "a vbscript URL" (goes "vbscript:msgbox(1)" = Remote "vbscript:")
        expect "a blob URL" (goes "blob:https://app.test/0" = Remote "blob:")
        expect "a path" (goes "/a/b" = Local)
        expect "a relative path" (goes "a/b" = Local)
        expect "a query" (goes "?q" = Local)
        expect "a fragment" (goes "#h" = Local)
        expect "the empty reference" (goes "" = Local)

        let away =
            Standard.invocation (Client(Navigate("\\\\evil.example/p", NavigateTarget.Self)))

        expect "an invocation reads the same" (away.Destination = Remote "//evil.example"))

    case "under the scripted interpreter each standard effect is a value compared without a browser" (fun expect ->
        // An application's own effect type, with the standard vocabulary as one case.
        let comp: Component<unit, string list, Msg, Choice<StandardEffect, string>, NoResource, unit> =
            Component.plain
                (fun () -> [], [])
                (fun msg log ->
                    match msg with
                    | Run effects -> log, effects |> List.map (fun e -> Do(Choice1Of2 e))
                    | Answered(Confirmed(token, yes)) ->
                        log @ [ sprintf "%s %b" token yes ], [ Do(Choice2Of2 "save") ]
                    | _ -> log, [])
                (fun _ -> Map.empty)
                ignore

        let options = {
            HarnessOptions.defaults Decide.allowAll with
                Kinds = Standard.kinds @ [ HarnessOptions.testKind ]
                Describe =
                    function
                    | Choice1Of2 standard -> Standard.invocation standard
                    | Choice2Of2 _ -> {
                        Kind = "test"
                        Args = None
                        Destination = Local
                      }
                Answers =
                    function
                    | Choice1Of2(Client(Confirm _)) -> Outstanding
                    | _ -> NoAnswer
                // A confirmation's answer is handed over as the message kind its kind declares.
                ReplyKind =
                    function
                    | Answered(Confirmed _) -> "Confirmed"
                    | _ -> HarnessOptions.TestReply
        }

        let h = Harness.startWith options comp ()

        h.Send(Run [ Client(WriteToClipboard "hello"); Client(Confirm("Delete?", "del")) ])
        |> ignore

        expect
            "the effects are the values the step asked for"
            (h.Performed = [
                Choice1Of2(Client(WriteToClipboard "hello"))
                Choice1Of2(Client(Confirm("Delete?", "del")))
            ])

        expect
            "the confirmation waits for its answer"
            (h.Outstanding = [ Choice1Of2(Client(Confirm("Delete?", "del"))) ])

        h.Answer(Answered(Confirmed("del", true)))
        expect "the answer is a new step" (h.Model = [ "del true" ])
        expect "the answer's own effect is the application's" (List.last h.Performed = Choice2Of2 "save"))

    case
        "the vocabulary embeds as one case: standard kinds first, the application's effects to its own interpreter"
        (fun expect ->
            let s = StandIn()
            let saved = ResizeArray<string>()

            let saveKind = {
                HarnessOptions.testKind with
                    Id = "app/save"
            }

            let own: Interpreter<Msg, Choice<StandardEffect, string>, NoResource> =
                Interpreter.create
                    [ saveKind ]
                    (fun effect -> {
                        Invocation = {
                            Kind = "app/save"
                            Args = None
                            Destination = Local
                        }
                        Perform =
                            fun _ ->
                                Signal(fun () ->
                                    match effect with
                                    | Choice2Of2 what -> saved.Add what
                                    | Choice1Of2 _ -> ())
                    })
                    (fun _ _ -> invalidOp "no resource")

            let embedded =
                StandardInterpreter.embed
                    s.Dom
                    Answered
                    (function
                    | Choice1Of2 e -> Some e
                    | _ -> None)
                    (fun _ -> None)
                    own

            expect "the standard kinds come first" (embedded.Kinds = Standard.kinds @ [ saveKind ])

            let comp: Component<unit, unit, Msg, Choice<StandardEffect, string>, NoResource, unit> =
                Component.plain
                    (fun () -> (), [])
                    (fun msg () ->
                        match msg with
                        | Run effects ->
                            (), (effects |> List.map (fun e -> Do(Choice1Of2 e))) @ [ Do(Choice2Of2 "doc") ]
                        | _ -> (), [])
                    (fun _ -> Map.empty)
                    ignore

            let r =
                BrowserHost.mount
                    (BrowserHost.create Decide.allowAll s.Dom (HarnessOptions.countingClock ()) 1UL ignore)
                    comp
                    embedded
                    ()

            r.Dispatch(Run [ Client Print ], User "test") |> ignore
            expect "the standard effect reached the standard performer" (s.Performed = [ "print" ])
            expect "the application's effect reached its own" (List.ofSeq saved = [ "doc" ]))

    case "each signal performer does what its kind says" (fun expect ->
        let s = StandIn()
        s.AddElement("name", None)
        let r = mountOn s

        r.Dispatch(
            Run [
                Client(WriteToClipboard "copied")
                Client(Navigate("/here", NavigateTarget.Self))
                Client(Navigate("https://example.com/", NavigateTarget.Blank))
                Client(PushState "/state")
                Client(Focus "name")
                Client(Focus "missing")
                Client(Download("/report.csv", "report.csv"))
                Client Print
            ],
            User "test"
        )
        |> ignore

        expect
            "the DOM calls, in emission order"
            (s.Performed = [
                "clipboard copied"
                "assign /here"
                "open https://example.com/"
                "push /state"
                "focus name"
                "download /report.csv report.csv"
                "print"
            ])

        expect "nothing was answered" (r.Model.Answers = [])
        expect "nothing went wrong" (s.Errors = []))

    // Phase 857, DECISIONS.md D43: a navigation and a download refuse every scheme their policy does not name, read
    // as the browser reads it, so a control character, a tab or a newline does not smuggle one past.
    case "a navigation or a download refuses a scheme its policy does not name, however it is written" (fun expect ->
        let hostile = [
            "\u0000javascript:alert(1)"
            "\u001fjavascript:alert(1)"
            "java\tscript:alert(1)"
            "java\nscript:alert(1)"
            "java\rscript:alert(1)"
            "data:text/html,x"
            "vbscript:msgbox(1)"
            "blob:https://app.test/0"
        ]

        let s, _ =
            run [
                for url in hostile do
                    Client(Navigate(url, NavigateTarget.Self))
                    Client(Navigate(url, NavigateTarget.Blank))
                    Client(Download(url, "x"))
                Client(Download("mailto:a@b.example", "x"))
                Client(Navigate("mailto:a@b.example", NavigateTarget.Self))
                Client(Download("//cdn.example/f.csv", "f.csv"))
            ]

        expect
            "only the allowed ones reached the DOM"
            (s.Performed = [ "assign mailto:a@b.example"; "download //cdn.example/f.csv f.csv" ])

        expect "each refusal was reported" (List.length s.Errors = 3 * List.length hostile + 1)
        expect "each names the refusal" (s.Errors |> List.forall (fun e -> e.Contains "URL is refused"))

        expect
            "each names the scheme as the parser reads it"
            (s.Errors
             |> List.forall (fun e ->
                 [ "javascript:"; "data:"; "vbscript:"; "blob:"; "mailto:" ]
                 |> List.exists (fun scheme -> e.Contains scheme))))

    case "a confirmation asks once and answers once, with its token, authored by the host" (fun expect ->
        let s = StandIn()
        s.ConfirmAnswer <- false
        let r = mountOn s
        r.Dispatch(Run [ Client(Confirm("Sure?", "t1")) ], User "test") |> ignore
        expect "it asked" (s.Performed = [ "confirm Sure?" ])
        expect "it answered" (r.Model.Answers = [ Confirmed("t1", false) ])
        expect "the host wrote the answer" (authorOf r (Confirmed("t1", false)) = Some Host))

    case "a file read answers once with the body, or with why not, authored as foreign" (fun expect ->
        let s = StandIn()
        s.AddElement("upload", Some "body")
        s.AddElement("empty", None)
        let r = mountOn s

        r.Dispatch(
            Run [
                Client(ReadFileBody("upload", "Base64"))
                Client(ReadFileBody("missing", "Text"))
                Client(ReadFileBody("upload", "Hex"))
                Client(ReadFileBody("empty", "Text"))
            ],
            User "test"
        )
        |> ignore

        expect
            "an unresolved address and an unknown encoding answer at once"
            (r.Model.Answers = [
                FileBody("missing", "Text", Error NoNode)
                FileBody("upload", "Hex", Error UnknownEncoding)
            ])

        s.RunTasks()
        let body = FileBody("upload", "Base64", Ok "Base64:body")
        expect "the body arrives when the reader finishes" (List.contains body r.Model.Answers)

        expect
            "a node with no file answers so"
            (List.contains (FileBody("empty", "Text", Error NoFile)) r.Model.Answers)

        expect "four answers, one each" (List.length r.Model.Answers = 4)
        expect "the body is foreign" (authorOf r body = Some(Foreign "file")))

    case "storage reads what was written and answers as foreign content" (fun expect ->
        let s, r =
            run [
                WriteStorage(StorageArea.Local, "k", "v")
                ReadStorage(StorageArea.Local, "k")
                ReadStorage(StorageArea.Session, "k")
                RemoveStorage(StorageArea.Local, "k")
                ReadStorage(StorageArea.Local, "k")
            ]

        expect
            "the reads, in order"
            (r.Model.Answers = [
                Stored(StorageArea.Local, "k", Some "v")
                Stored(StorageArea.Session, "k", None)
                Stored(StorageArea.Local, "k", None)
            ])

        expect
            "the answer is foreign"
            (authorOf r (Stored(StorageArea.Local, "k", Some "v")) = Some(Foreign "storage"))

        expect "no DOM call beyond storage" (s.Performed = []))

    case "the one-shot timer answers once, after its delay" (fun expect ->
        let s, r = run [ After("soon", 50) ]
        expect "it waits" (s.Calls = [ "delay 50" ] && r.Model.Answers = [])
        s.RunTasks()
        expect "it answered" (r.Model.Answers = [ Elapsed "soon" ]))

    case
        "the repeating timer is a resource: it ticks while the model lists it, and stops when it does not"
        (fun expect ->
            let s = StandIn()
            let r = mountOn s
            r.Dispatch(Ticking true, User "test") |> ignore
            expect "started" (s.Intervals = 1 && s.Calls = [ "repeat 1000" ])
            s.Tick()
            s.Tick()
            expect "two ticks" (r.Model.Answers = [ Ticked "tick"; Ticked "tick" ])
            r.Dispatch(Ticking false, User "test") |> ignore
            expect "stopped" (s.Intervals = 0 && List.last s.Calls = "clear 1000")
            s.Tick()
            expect "no tick after the stop" (List.length r.Model.Answers = 2))

    case "the address is a resource: listing it starts one listener, and a change is delivered" (fun expect ->
        let s = StandIn()
        let r = mountOn s
        r.Dispatch(Watching [ "here" ], User "test") |> ignore
        expect "one listener" (s.Listeners = 1 && s.Calls = [ "listen" ])
        expect "no first value: the host reads it as flags" (r.Model.Answers = [])
        s.Move "https://app.test/b"
        s.Move "https://app.test/b#part"

        expect
            "each change, with the new address"
            (r.Model.Answers = [
                LocationChanged "https://app.test/b"
                LocationChanged "https://app.test/b#part"
            ])

        expect "the address is foreign" (authorOf r (LocationChanged "https://app.test/b") = Some(Foreign "location")))

    case "a push the component made itself is not reported" (fun expect ->
        let s = StandIn()
        let r = mountOn s
        r.Dispatch(Watching [ "here" ], User "test") |> ignore
        r.Dispatch(Run [ Client(PushState "/pushed") ], User "test") |> ignore
        expect "pushed" (List.last s.Calls = "push /pushed")
        expect "not reported" (r.Model.Answers = []))

    case "the address stops when the model stops listing it, and an event after the stop is refused" (fun expect ->
        let s = StandIn()
        let r = mountOn s
        r.Dispatch(Watching [ "here" ], User "test") |> ignore
        s.Move "https://app.test/a"
        r.Dispatch(Watching [], User "test") |> ignore
        expect "the listener is removed" (s.Listeners = 0 && List.tryLast s.Calls = Some "unlisten")
        s.Move "https://app.test/b"
        expect "nothing after the stop" (r.Model.Answers = [ LocationChanged "https://app.test/a" ])
        let refused = r.RefusedAtAcceptance
        s.HeardLate(0, "https://app.test/late")
        expect "a late event is refused at acceptance" (r.RefusedAtAcceptance = refused + 1)
        expect "and changes nothing" (r.Model.Answers = [ LocationChanged "https://app.test/a" ]))

    case "two labels are two listeners" (fun expect ->
        let s = StandIn()
        let r = mountOn s
        r.Dispatch(Watching [ "a"; "b" ], User "test") |> ignore
        expect "two listeners" (s.Listeners = 2)
        s.Move "https://app.test/x"

        expect
            "each reports"
            (r.Model.Answers = [ LocationChanged "https://app.test/x"; LocationChanged "https://app.test/x" ])

        r.Dispatch(Watching [ "a" ], User "test") |> ignore
        expect "one left" (s.Listeners = 1)
        s.Move "https://app.test/y"

        expect
            "one report"
            (List.last r.Model.Answers = LocationChanged "https://app.test/y"
             && List.length r.Model.Answers = 3))

    case "the address is decided as its kind, with its label" (fun expect ->
        let i = Standard.resourceInvocation (ResourceKey.constant "l") (Location "here")
        expect "its kind" (i.Kind = Standard.LocationKind)
        expect "its label" (i.Args = Some "{\"label\":\"here\"}")
        expect "local" (i.Destination = Local))

    case "a kind the gate refuses for the author performs nothing, and the step is refused whole" (fun expect ->
        let s = StandIn()

        let restrictions principal =
            match principal with
            | User _ -> [ Refusing(Set.ofList [ Standard.Navigation ]) ]
            | _ -> []

        let decide interpreter =
            match Gate.create Standard.kinds [] restrictions Gate.allowAll with
            | Error why -> failwith why
            | Ok gate ->
                match Gate.mount gate interpreter with
                | Ok d -> d
                | Error missing -> failwithf "uncovered: %A" missing

        let r = mountWith s Fuel.defaults decide (StandardInterpreter.create s.Dom Answered)

        r.Dispatch(Run [ Client(WriteToClipboard "a"); Client(Navigate("/x", NavigateTarget.Self)) ], User "u")
        |> ignore

        expect "nothing was performed" (s.Performed = [])
        expect "the step was refused" (List.length r.Refusals = 1)
        r.Dispatch(Run [ Client(WriteToClipboard "b") ], User "u") |> ignore
        expect "an allowed kind is performed" (s.Performed = [ "clipboard b" ])
        r.Dispatch(Run [ Client(PushState "/y") ], Host) |> ignore
        expect "the host is not restricted" (List.last s.Performed = "push /y"))

    case
        "a kind the gate does not hold for the author, or the interpreter does not register, performs nothing"
        (fun expect ->
            let s = StandIn()
            let clipboard = Standard.Prefix + "WriteToClipboard"

            let only principal =
                match principal with
                | User _ -> [
                    Only(
                        Standard.kinds
                        |> List.map (fun k -> k.Id)
                        |> List.filter ((<>) clipboard)
                        |> Set.ofList
                    )
                  ]
                | _ -> []

            let decide interpreter =
                match Gate.create Standard.kinds [] only Gate.allowAll with
                | Error why -> failwith why
                | Ok gate -> Gate.decide gate

            let r = mountWith s Fuel.defaults decide (StandardInterpreter.create s.Dom Answered)

            r.Dispatch(Run [ Client Print; Client(WriteToClipboard "a") ], User "u")
            |> ignore

            expect "outside the author's registry: nothing performed" (s.Performed = [])

            let unregistered = {
                StandardInterpreter.create s.Dom Answered with
                    Kinds = Standard.kinds |> List.filter (fun k -> k.Id <> clipboard)
            }

            let r2 = mountWith s Fuel.defaults (fun _ -> Decide.allowAll) unregistered

            r2.Dispatch(Run [ Client Print; Client(WriteToClipboard "a") ], User "u")
            |> ignore

            expect "unregistered: nothing performed" (s.Performed = [])

            expect
                "unregistered: refused as such"
                (r2.Refusals
                 |> List.exists (fun refusal ->
                     match refusal with
                     | Refusal.Unregistered kind -> kind = clipboard
                     | _ -> false)))

    case
        "the browser host queues on the kernel's growing queue, and an answer during a step runs in the same drain"
        (fun expect ->
            let s = StandIn()

            let host =
                BrowserHost.create Decide.allowAll s.Dom (HarnessOptions.countingClock ()) 1UL ignore

            expect
                "a growing queue"
                (match host.Queue with
                 | Growing _ -> true
                 | Bounded _ -> false)

            let r = BrowserHost.mount host runner (StandardInterpreter.create s.Dom Answered) ()
            let before = r.Renders

            r.Dispatch(Run [ Client(Confirm("a", "1")); Client(Confirm("b", "2")) ], User "test")
            |> ignore

            expect "both answers were processed" (r.Model.Answers = [ Confirmed("1", true); Confirmed("2", true) ])
            expect "in one drain, with one render" (r.Renders = before + 1)
            expect "nothing was scheduled" (s.Pending = 0))

    case "the browser host asks the decision its caller names" (fun expect ->
        let s = StandIn()
        let agent = Agent("model", "1", "a1")

        let host =
            BrowserHost.create
                (fun proposal ->
                    if proposal.Author = agent then
                        Deny "not an agent"
                    else
                        Allow)
                s.Dom
                (HarnessOptions.countingClock ())
                1UL
                ignore

        let r = BrowserHost.mount host runner (StandardInterpreter.create s.Dom Answered) ()
        r.Dispatch(Run [ Client Print ], agent) |> ignore
        expect "the agent's step performed nothing" (s.Performed = [])
        expect "it was refused with the decision's reason" (r.Refusals = [ Denied "not an agent" ])
        r.Dispatch(Run [ Client Print ], User "test") |> ignore
        expect "the user's ran" (s.Performed = [ "print" ]))

    case "a yielded drain continues in a task of its own, after the latch is released" (fun expect ->
        let s = StandIn()
        let fuel = { Fuel.defaults with Drain = 2 }

        let r =
            mountWith s fuel (fun _ -> Decide.allowAll) (StandardInterpreter.create s.Dom Answered)

        let confirms = [ for i in 1..4 -> Client(Confirm("q", string i)) ]
        r.Dispatch(Run confirms, User "test") |> ignore
        expect "the drain yielded at its fuel" (r.Yields = 1)
        expect "one answer was processed before the yield" (List.length r.Model.Answers = 1)
        expect "one continuation waits" (s.Pending = 1)
        s.RunTasks()
        expect "the continuations took the rest" (List.length r.Model.Answers = 4)
        expect "in order" (r.Model.Answers = [ for i in 1..4 -> Confirmed(string i, true) ]))

    case "a continuation that finds the queue empty opens no drain and renders nothing" (fun expect ->
        let s = StandIn()
        let fuel = { Fuel.defaults with Drain = 3 }

        let r =
            mountWith s fuel (fun _ -> Decide.allowAll) (StandardInterpreter.create s.Dom Answered)

        r.Dispatch(Run [ for i in 1..4 -> Client(Confirm("q", string i)) ], User "test")
        |> ignore

        expect "the drain yielded" (r.Yields = 1 && s.Pending = 1)
        r.Dispatch(Noop, User "test") |> ignore
        expect "a dispatch took the rest" (List.length r.Model.Answers = 4)
        let renders = r.Renders
        s.RunTasks()
        expect "the continuation rendered nothing" (r.Renders = renders))

    case "a performer that throws is reported, and the step's other effects keep their order" (fun expect ->
        let s, r =
            run [
                Client(WriteToClipboard "a")
                Client(Navigate("  JavaScript:alert(1)", NavigateTarget.Self))
                Client(Download("javascript:void(0)", "x"))
                Client(WriteToClipboard "b")
                Client(Confirm("c", "t"))
            ]

        expect "the others ran, in order" (s.Performed = [ "clipboard a"; "clipboard b"; "confirm c" ])
        expect "the confirmation still answered" (r.Model.Answers = [ Confirmed("t", true) ])
        expect "two reports reached the console" (List.length s.Errors = 2)

        expect
            "each names the throw"
            (s.Errors
             |> List.forall (fun e -> e.Contains "threw" && e.Contains "javascript:"))

        expect
            "the runtime counts both"
            (r.Refusals
             |> List.filter (fun refusal ->
                 match refusal with
                 | Refusal.PerformerThrew _ -> true
                 | _ -> false)
             |> List.length = 2))

    case "the host words what went wrong, and nothing that is the runtime working as designed" (fun expect ->
        let yielded: Report<Msg, StandardEffect, StandardResource> = Yielded 3
        expect "a yield is not an error" (BrowserHost.describe yielded = None)

        let late: Report<Msg, StandardEffect, StandardResource> =
            EnvelopeNotAccepted(Revoked, Host, External)

        expect "a late answer is not an error" (BrowserHost.describe late = None)

        let lost: Report<Msg, StandardEffect, StandardResource> =
            ResourceLost(ResourceKey.constant "tick", Every("tick", 1), exn "no timers")

        expect "a lost resource is" ((BrowserHost.describe lost).IsSome))

    case
        "an answer for an incarnation already left is stale, not an error; any other refused update is still worded"
        (fun expect ->
            let step: StepOf<Msg> = BootStep(Stamp.forTest 0L)

            let stale: Report<Msg, StandardEffect, StandardResource> =
                StepRefused(step, UpdateThrew(StaleIncarnation("w", 1)))

            expect "a stale incarnation is not reported as an error" (BrowserHost.describe stale = None)

            let threw: Report<Msg, StandardEffect, StandardResource> =
                StepRefused(step, UpdateThrew(exn "update bug"))

            expect "an update that threw otherwise is" ((BrowserHost.describe threw).IsSome))

    case "Phase 957: every standard kind's performer touches the classes the kind declares, and no other" (fun expect ->
        let s, audited = auditing (fun _ interpreter -> interpreter)

        expect
            "every kind is audited"
            (audited |> List.map (fun k -> k.KindId) = (Standard.kinds |> List.map (fun k -> k.Id)))

        for failure in Audit.failures audited do
            expect failure false

        // More than the audit asks: a class declared and never touched would be a kind refused for what it cannot do.
        for kind in audited do
            expect (sprintf "%s touches what it declares" kind.KindId) (kind.Touched = kind.Declared)

        expect "the performers ran: the browser was called" (List.contains "focus name" s.Calls)
        expect "the audit stopped the resources it started" (s.Intervals = 0 && s.Listeners = 0))

    case "Phase 957: the audit fails when any one class is taken from any one standard kind" (fun expect ->
        let declared = [
            for kind in Standard.kinds do
                for cls in kind.Classes -> kind.Id, cls
        ]

        expect "there are classes to take" (List.length declared = 13)

        for id, cls in declared do
            let _, audited =
                auditing (fun _ interpreter -> {
                    interpreter with
                        Kinds =
                            interpreter.Kinds
                            |> List.map (fun kind ->
                                if kind.Id = id then
                                    {
                                        kind with
                                            Classes = Set.remove cls kind.Classes
                                    }
                                else
                                    kind)
                })

            expect
                (sprintf "%s without %s" id cls)
                (Audit.failures audited = [
                    sprintf "%s: its performer touched the class %s, which the kind does not declare" id cls
                ]))

    case "Phase 957: a standard kind's performer that reaches another class fails, by name" (fun expect ->
        // A history entry that also remembers where the reader was.
        let _, audited =
            auditing (fun dom interpreter -> {
                interpreter with
                    Effect =
                        fun effect ->
                            match effect with
                            | Client(PushState route) -> {
                                interpreter.Effect effect with
                                    Perform =
                                        fun _ ->
                                            Signal(fun () ->
                                                dom.PushState route
                                                dom.StorageSet StorageArea.Local "last" route)
                              }
                            | other -> interpreter.Effect other
            })

        expect
            "the kind and the class are named"
            (Audit.failures audited = [
                "fuaran.mvu.browser/PushState: its performer touched the class writes, which the kind does not declare"
            ]))

    case "Phase 957: a DOM that reports its classes answers as the one it was given" (fun expect ->
        let s = StandIn()
        let touched = ResizeArray<string>()
        let dom = BrowserHost.touching touched.Add s.Dom
        expect "the address" (dom.Href() = "https://app.test/")
        dom.StorageSet StorageArea.Session "k" "v"
        expect "storage" (dom.StorageGet StorageArea.Session "k" = Some "v")
        expect "a confirmation" (dom.Confirm "q")
        expect "an id nobody has" (dom.Resolve "nobody" = None)
        dom.Delay 5 ignore
        dom.Error "e"
        expect "each is reported as it is used" (List.ofSeq touched = [ "reads"; "writes"; "reads"; "user-visible" ])
        expect "and reaches the browser" (s.Calls = [ "confirm q"; "delay 5" ] && s.Errors = [ "e" ]))
]

// ---------------------------------------------------------------------------------------------------------------
// Under Fable only: the live binding against stubbed globals. Node has no DOM, so the globals the binding names are
// stubbed here in JavaScript; the law shows the emitted calls reach them with the arguments in place, not that a real
// browser does what the stubs do (D30.9).
// ---------------------------------------------------------------------------------------------------------------

#if FABLE_COMPILER
open Fable.Core.JsInterop

let private liveCases: Case list = [
    case "under Node, the live binding calls the globals it names" (fun expect ->
        emitJsStatement
            ()
            """
                const calls = [];
                globalThis.__liveCalls = calls;
                const store = () => { const m = new Map(); return { getItem: k => m.has(k) ? m.get(k) : null, setItem: (k, v) => { m.set(k, String(v)); }, removeItem: k => { m.delete(k); } }; };
                globalThis.localStorage = store();
                globalThis.sessionStorage = store();
                Object.defineProperty(globalThis, 'navigator', { value: { clipboard: { writeText: t => { calls.push('clipboard ' + t); return Promise.resolve(); } } }, configurable: true, writable: true });
                globalThis.window = {
                    location: { assign: u => calls.push('assign ' + u) },
                    open: (u, t, f) => calls.push('open ' + u + ' ' + t + ' ' + f),
                    history: { pushState: (s, t, u) => calls.push('push ' + u) },
                    print: () => calls.push('print'),
                    confirm: q => { calls.push('confirm ' + q); return false; }
                };
                globalThis.document = {
                    getElementById: id => id === 'x' ? { focus: () => calls.push('focus x') } : null,
                    createElement: tag => { const a = { click: () => calls.push('download ' + a.href + ' ' + a.download + ' ' + a.rel), remove: () => {} }; return a; },
                    body: { appendChild: () => {} }
                };
                """

        let dom = Live.dom ()
        dom.WriteClipboard "t"
        dom.Assign "/a"
        dom.OpenBlank "/b"
        dom.PushState "/c"

        match dom.Resolve "x" with
        | Some element -> dom.Focus element
        | None -> expect "the element resolved" false

        expect "an unknown id resolves to nothing" (dom.Resolve "y" = None)
        dom.Print()
        expect "the reader's answer" (not (dom.Confirm "q"))
        dom.StorageSet StorageArea.Local "k" "v"
        expect "storage reads back" (dom.StorageGet StorageArea.Local "k" = Some "v")
        expect "the areas are apart" (dom.StorageGet StorageArea.Session "k" = None)
        dom.StorageRemove StorageArea.Local "k"
        expect "a removed key reads nothing" (dom.StorageGet StorageArea.Local "k" = None)
        dom.Download "/f.csv" "f.csv"
        let calls: string[] = emitJsExpr () "globalThis.__liveCalls"

        expect
            "the calls, in order"
            (List.ofArray calls = [
                "clipboard t"
                "assign /a"
                "open /b _blank noopener,noreferrer"
                "push /c"
                "focus x"
                "print"
                "confirm q"
                "download /f.csv f.csv noopener"
            ])

        let host: Host<Model, Msg, StandardEffect, StandardResource, Model> =
            Live.host (fun _ -> Deny "named") ignore

        expect "the live host reads the browser's clock" (host.Clock() > 0L)

        let proposal: Proposal<StandardEffect, StandardResource> = {
            Author = User "test"
            Sequence = 1L
            At = 1L
            Effects = []
            Starts = []
            Stops = []
            Grant = None
        }

        expect "the live host holds the decision its caller names" (host.Decide proposal = Deny "named"))

    case "under Node, the live address reads `location.href` and listens to popstate and hashchange" (fun expect ->
        emitJsStatement
            ()
            """
                const calls = [];
                const listeners = [];
                globalThis.__addressCalls = calls;
                globalThis.window = {
                    location: { href: 'https://app.test/start' },
                    addEventListener: (t, f) => { calls.push('add ' + t); listeners.push([t, f]); },
                    removeEventListener: (t, f) => {
                        calls.push('remove ' + t);
                        const i = listeners.findIndex(l => l[0] === t && l[1] === f);
                        if (i >= 0) { listeners.splice(i, 1); }
                    }
                };
                globalThis.__addressFire = (t, href) => {
                    globalThis.window.location.href = href;
                    for (const [type, f] of listeners.slice()) { if (type === t) { f(); } }
                };
                globalThis.__addressListeners = () => listeners.length;
                """

        expect "the flags read" (Live.href () = "https://app.test/start")
        let dom = Live.dom ()
        expect "the Dom's read" (dom.Href() = "https://app.test/start")
        let heard = ResizeArray<string>()
        let listening = dom.ListenLocation heard.Add
        expect "two listeners" (emitJsExpr<int> () "globalThis.__addressListeners()" = 2)
        emitJsStatement () "globalThis.__addressFire('popstate', 'https://app.test/back')"
        emitJsStatement () "globalThis.__addressFire('hashchange', 'https://app.test/back#x')"

        expect
            "each change, with the new address"
            (List.ofSeq heard = [ "https://app.test/back"; "https://app.test/back#x" ])

        listening.Dispose()
        expect "both removed" (emitJsExpr<int> () "globalThis.__addressListeners()" = 0)
        emitJsStatement () "globalThis.__addressFire('popstate', 'https://app.test/after')"
        expect "nothing after the removal" (heard.Count = 2)
        let calls: string[] = emitJsExpr () "globalThis.__addressCalls"

        expect
            "the calls, in order"
            (List.ofArray calls = [ "add popstate"; "add hashchange"; "remove popstate"; "remove hashchange" ]))
]
#else
let private liveCases: Case list = []
#endif

// ---------------------------------------------------------------------------------------------------------------
// The runner.
// ---------------------------------------------------------------------------------------------------------------

let private failed = runAll "browser-laws" (cases @ liveCases)

if failed > 0 then
    failwithf "%d browser law(s) failed" failed

printfn "browser: every law passed"
