// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 Diametrical Ltd

/// The sample components the ported laws run on: the prototype's four ports, restated against the real
/// types with their domains cut to what each check needs. Host-neutral. None names a value `component`.
module Fuaran.MVU.Tests.Samples

open Fuaran.MVU

/// Port A: the smallest application. The view carries a message value, so a test can send what a control
/// would.
module Counter =

    type Model = { Count: int }

    type Msg =
        | Increment
        | Decrement

    type View = { Shown: int; OnClick: Msg }

    let counter: Component<unit, Model, Msg, NoEffect, NoResource, View> =
        Component.plain
            (fun () -> { Count = 0 }, [])
            (fun msg m ->
                match msg with
                | Increment -> { Count = m.Count + 1 }, []
                | Decrement -> { Count = m.Count - 1 }, [])
            (fun _ -> Map.empty)
            (fun m -> { Shown = m.Count; OnClick = Increment })

/// Port B: a module with many remote calls, one effect case per call and one reply case per answer; a
/// constant listener resource and a latest-wins search resource whose description is the query.
module Portfolio =

    type Portfolio = { Id: string; Name: string }

    type Section =
        | Overview
        | Parties
        | Tensions

    type Effect =
        | ListPortfolios
        | GetPortfolio of id: string
        | GetTensions of id: string
        | GetParties of id: string
        | SavePortfolio of Portfolio
        | CreatePortfolio of name: string
        | RouteWrite of string

    type Resource =
        | RouteChanges of prefix: string
        | ProjectSearch of query: string

    type Msg =
        | PortfoliosLoaded of Result<Portfolio list, string>
        | PortfolioLoaded of Result<Portfolio, string>
        | TensionsLoaded of Result<string list, string>
        | PartiesLoaded of Result<string list, string>
        | Saved of Result<unit, string>
        | Created of Result<Portfolio, string>
        | ShowSection of Section
        | LoadTensions
        | RouteChanged of string
        | SelectPortfolio of string
        | SearchProjects of string
        | ProjectsFound of query: string * string list
        | Save of Portfolio
        | Create of string

    type Model = {
        Portfolios: Portfolio list
        Selected: Portfolio option
        Section: Section
        Tensions: string list
        Parties: string list
        Refusal: string option
        Notice: string option
        Search: string option
        Projects: string list
        Route: string
    }

    let private sectionOf (route: string) =
        if route.EndsWith "/parties" then Parties
        elif route.EndsWith "/tensions" then Tensions
        else Overview

    /// The id a deep link names: `portfolio/<id>[/section]`.
    let private addressed (route: string) =
        match route.Split '/' |> List.ofArray with
        | "portfolio" :: id :: _ when id <> "" -> Some id
        | _ -> None

    let private loadsFor (id: string) : Step<Msg, Effect> list = [
        Do(GetPortfolio id)
        Do(GetTensions id)
        Do(GetParties id)
        Do(RouteWrite("portfolio/" + id))
    ]

    let init (route: string) : Model * Step<Msg, Effect> list =
        {
            Portfolios = []
            Selected = None
            Section = sectionOf route
            Tensions = []
            Parties = []
            Refusal = None
            Notice = None
            Search = None
            Projects = []
            Route = route
        },
        [ Do ListPortfolios ]
        @ (addressed route |> Option.map (fun id -> loadsFor id) |> Option.defaultValue [])

    let update (msg: Msg) (m: Model) : Model * Step<Msg, Effect> list =
        match msg with
        | PortfoliosLoaded(Ok ps) ->
            let selected =
                addressed m.Route
                |> Option.bind (fun id -> ps |> List.tryFind (fun p -> p.Id = id))

            {
                m with
                    Portfolios = ps
                    Selected = selected
            },
            []
        | PortfolioLoaded(Ok p) -> { m with Selected = Some p }, []
        | TensionsLoaded(Ok ts) -> { m with Tensions = ts }, []
        | PartiesLoaded(Ok ps) -> { m with Parties = ps }, []
        | Saved(Ok()) -> { m with Notice = Some "saved" }, [ Then LoadTensions ]
        | Created(Ok p) ->
            {
                m with
                    Notice = Some("created " + p.Name)
            },
            [ Do ListPortfolios ]
        | PortfoliosLoaded(Error e)
        | PortfolioLoaded(Error e)
        | TensionsLoaded(Error e)
        | PartiesLoaded(Error e)
        | Saved(Error e)
        | Created(Error e) -> { m with Refusal = Some e }, []
        | ShowSection s ->
            let route =
                "portfolio/"
                + (m.Selected |> Option.map (fun p -> p.Id) |> Option.defaultValue "")
                + "/"
                + (string s).ToLower()

            { m with Section = s }, [ Do(RouteWrite route); Then LoadTensions ]
        | LoadTensions ->
            match m.Selected with
            | Some p -> m, [ Do(GetTensions p.Id) ]
            | None -> m, []
        | RouteChanged route ->
            { m with Route = route },
            (addressed route
             |> Option.map (fun id -> [ Then(SelectPortfolio id) ])
             |> Option.defaultValue [])
        | SelectPortfolio id ->
            {
                m with
                    Selected = m.Portfolios |> List.tryFind (fun p -> p.Id = id)
            },
            loadsFor id
        | SearchProjects q -> { m with Search = Some q }, []
        | ProjectsFound(q, projects) ->
            (if m.Search = Some q then
                 {
                     m with
                         Projects = projects
                         Search = None
                 }
             else
                 m),
            []
        | Save p -> m, [ Do(SavePortfolio p) ]
        | Create name -> m, [ Do(CreatePortfolio name) ]

    let resources (m: Model) : Map<ResourceKey, Resource> =
        Map.ofList (
            [ ResourceKey.constant "route", RouteChanges "portfolio" ]
            @ (m.Search
               |> Option.map (fun q -> [ ResourceKey.constant "project-search", ProjectSearch q ])
               |> Option.defaultValue [])
        )

    let portfolio: Component<string, Model, Msg, Effect, Resource, Model> =
        Component.plain init update resources id

/// Port C: a shell composing two children with different types, typed by wrapping, and erased for a
/// dynamic set of modules. The notes child is also the stamped module of `stamp-argument.fsx`.
module Notes =

    type Note = { Id: string; Text: string; At: int64 }

    type Effect =
        | Persist of Note
        | OpenTeam of teamId: string

    type Msg =
        | Add of string
        | Saved of string

    type Model = {
        Notes: Note list
        Audit: (string * int64) list
    }

    let init () : Model * Step<Msg, Effect> list = { Notes = []; Audit = [] }, []

    /// `update` reads the stamp: the note is created and timestamped in one message, and its id is minted
    /// from the stamp's seed.
    let update (stamp: Stamp) (msg: Msg) (m: Model) : Model * Step<Msg, Effect> list =
        match msg with
        | Add text ->
            let note = {
                Id = Stamp.freshId 0 stamp
                Text = text
                At = stamp.At
            }

            { m with Notes = note :: m.Notes }, [ Do(Persist note) ]
        | Saved id ->
            {
                m with
                    Audit = (id, stamp.At) :: m.Audit
            },
            []

    let notes: Component<unit, Model, Msg, Effect, NoResource, Model> = {
        Init = init
        Update = update
        Resources = fun _ -> Map.empty
        View = id
    }

module Shell =

    type Msg =
        | Navigate of string
        | TokenAcquired of string
        | TokenLost
        | Notification of string
        | SetTeam of string
        | NotesMsg of Notes.Msg
        | CounterMsg of Counter.Msg
        | FeedEvent of string
        | ModuleMsg of ChildValue

    type Effect =
        | NotesEffect of Notes.Effect
        | ModuleEffect of ChildValue

    type Resource =
        | NavListener
        | BusListener
        | KeyListener
        | Notifications of token: string
        | NotesFeed
        | ModuleResource of ChildValue

    type Model = {
        Active: string
        Token: string option
        Toasts: string list
        Team: string option
        Notes: Notes.Model
        Counter: Counter.Model
        Events: string list
        Modules: ChildrenState
    }

    let private notesSaveKind: EffectKind = {
        Id = "notes/save"
        Shape = Call
        Classes = Set.empty
        Determinism = Set.empty
        Answers = FirstParty
        Replies = []
    }

    let private notesTeamKind: EffectKind = {
        Id = "notes/team"
        Shape = Call
        Classes = Set.empty
        Determinism = Set.empty
        Answers = FirstParty
        Replies = []
    }

    let private notesEffect (e: Notes.Effect) : Handled<Notes.Msg> =
        match e with
        | Notes.Persist note -> {
            Invocation = {
                Kind = "notes/save"
                Args = Some note.Id
                Destination = Local
            }
            Perform = fun _ -> Signal ignore
          }
        | Notes.OpenTeam team -> {
            Invocation = {
                Kind = "notes/team"
                Args = Some team
                Destination = Local
            }
            Perform = fun _ -> Signal ignore
          }

    let composition: Composition<unit, Model, Msg, Effect, Resource, obj> =
        Composition.create {
            Cases = {
                Msg = ModuleMsg
                TryMsg =
                    function
                    | ModuleMsg v -> Some v
                    | _ -> None
                Effect = ModuleEffect
                TryEffect =
                    function
                    | ModuleEffect v -> Some v
                    | _ -> None
                Resource = ModuleResource
                TryResource =
                    function
                    | ModuleResource v -> Some v
                    | _ -> None
            }
            Registrations = [
                ChildRegistration.erasePlain
                    {
                        Id = "counter"
                        Kinds = []
                        Uses = []
                    }
                    Counter.counter
                |> ChildRegistration.mapView box
                ChildRegistration.eraseEffects
                    {
                        Id = "notes"
                        Kinds = [ notesSaveKind; notesTeamKind ]
                        Uses = []
                    }
                    notesEffect
                    Notes.notes
                |> ChildRegistration.mapView box
                |> ChildRegistration.withIntercept (
                    ChildRegistration.intercept (fun (e: Notes.Effect) ->
                        match e with
                        | Notes.OpenTeam team -> Some(Then(SetTeam team))
                        | Notes.Persist _ -> None)
                )
            ]
            Get = fun m -> m.Modules
            Set = fun s m -> { m with Modules = s }
            Flags = fun _ _ -> ()
            Admit = fun _ _ -> true
            OnUninitialised = InitialiseAndDeliver
            OnInitFailed = fun _ _ -> []
        }

    let interpreter: Interpreter<Msg, Effect, Resource> =
        let own =
            Interpreter.create
                [
                    {
                        Id = "notes"
                        Shape = Call
                        Classes = Set.empty
                        Determinism = Set.empty
                        Answers = FirstParty
                        Replies = []
                    }
                ]
                (fun e ->
                    match e with
                    | NotesEffect _ -> {
                        Invocation = {
                            Kind = "notes"
                            Args = None
                            Destination = Local
                        }
                        Perform = fun _ -> Signal ignore
                      }
                    | ModuleEffect _ -> invalidOp "erased effects are routed through Composition.interpreter")
                (fun _ _ -> invalidOp "no resources in shell sample interpreter")

        Composition.interpreter composition own

    /// The notes child, lifted under `notes`: its `OpenTeam` effect is an up-call the shell intercepts into
    /// `SetTeam`, every other effect is wrapped.
    let liftedNotes =
        Component.liftWith
            (fun stamp key -> Stamp.forChild key stamp)
            "notes"
            NotesMsg
            (fun e ->
                match e with
                | Notes.OpenTeam team -> Then(SetTeam team)
                | other -> Do(NotesEffect other))
            (fun (_: NoResource) -> NotesFeed)
            Notes.notes

    let liftedCounter =
        Component.lift
            "counter"
            CounterMsg
            (fun (_: NoEffect) -> ModuleEffect(Composition.toIncarnation "counter" 1 (box ())))
            (fun (_: NoResource) -> ModuleResource(Composition.toIncarnation "counter" 1 (box ())))
            Counter.counter

    let init () : Model * Step<Msg, Effect> list =
        let notes, notesSteps = liftedNotes.Init()
        let counter, counterSteps = liftedCounter.Init()

        let baseModel = {
            Active = "home"
            Token = None
            Toasts = []
            Team = None
            Notes = notes
            Counter = counter
            Events = []
            Modules = ChildrenState.empty
        }

        let model1, counterChildSteps =
            Composition.initChild composition "counter" baseModel

        let model2, notesChildSteps = Composition.initChild composition "notes" model1

        model2, notesSteps @ counterSteps @ counterChildSteps @ notesChildSteps

    let update (stamp: Stamp) (msg: Msg) (m: Model) : Model * Step<Msg, Effect> list =
        match msg with
        | Navigate page -> { m with Active = page }, []
        | TokenAcquired t -> { m with Token = Some t }, [ Then(FeedEvent "token") ]
        | TokenLost -> { m with Token = None }, []
        | Notification text -> { m with Toasts = text :: m.Toasts }, []
        | SetTeam team -> { m with Team = Some team }, []
        | NotesMsg inner ->
            let notes, steps = liftedNotes.Update stamp inner m.Notes
            { m with Notes = notes }, steps
        | CounterMsg inner ->
            let counter, steps = liftedCounter.Update stamp inner m.Counter
            { m with Counter = counter }, steps
        | FeedEvent e -> { m with Events = e :: m.Events }, [ Then(NotesMsg(Notes.Add("event:" + e))) ]
        | ModuleMsg _ ->
            match Composition.step composition stamp msg m with
            | Some stepped -> stepped
            | None -> m, []

    let resources (m: Model) : Map<ResourceKey, Resource> =
        Map.ofList (
            [
                ResourceKey.constant "nav", NavListener
                ResourceKey.constant "bus", BusListener
                ResourceKey.constant "keys", KeyListener
            ]
            @ (m.Token
               |> Option.map (fun t -> [ ResourceKey.constant "notifications", Notifications t ])
               |> Option.defaultValue [])
            @ (if m.Active = "notes" then
                   [ ResourceKey.prefix "notes" (ResourceKey.constant "feed"), NotesFeed ]
               else
                   [])
        )

    let shell: Component<unit, Model, Msg, Effect, Resource, Model> = {
        Init = init
        Update = update
        Resources = resources
        View = id
    }

/// Port D: an agent loop as a component. The provider call is a cancellable resource keyed by request id,
/// the active clock a resource listed only while the loop runs, tools are effects, the budget is model
/// state.
module Agent =

    type Request = { Id: int; Messages: string list }

    type Reply = {
        Text: string
        Tools: (string * string) list
        Usage: int
    }

    type Phase =
        | Idle
        | Calling of Request
        | Painting of pendingTool: string
        | Asking of question: string
        | Halted of string

    type Effect =
        | AwaitPaint
        | ReadDom of tool: string

    type Resource =
        | ProviderCall of Request
        | ActiveClock

    type Msg =
        | Ask of string
        | ProviderReplied of requestId: int * Reply
        | Painted
        | DomRead of tool: string * result: string
        | Tick
        | AskAnswered of string
        | Stop

    type Model = {
        Phase: Phase
        Turns: string list
        Tokens: int
        MaxTokens: int
        ActiveSeconds: int
        NextRequest: int
    }

    let init (maxTokens: int) : Model * Step<Msg, Effect> list =
        {
            Phase = Idle
            Turns = []
            Tokens = 0
            MaxTokens = maxTokens
            ActiveSeconds = 0
            NextRequest = 1
        },
        []

    let private call (m: Model) (turn: string) =
        let request = {
            Id = m.NextRequest
            Messages = m.Turns @ [ turn ]
        }

        {
            m with
                Phase = Calling request
                Turns = m.Turns @ [ turn ]
                NextRequest = m.NextRequest + 1
        }

    let update (msg: Msg) (m: Model) : Model * Step<Msg, Effect> list =
        match msg with
        | Ask text when m.Tokens >= m.MaxTokens -> { m with Phase = Halted "max tokens" }, []
        | Ask text -> call m ("user:" + text), []
        | ProviderReplied(id, reply) ->
            match m.Phase with
            | Calling request when request.Id = id ->
                let m = {
                    m with
                        Tokens = m.Tokens + reply.Usage
                }

                if m.Tokens >= m.MaxTokens then
                    { m with Phase = Halted "max tokens" }, []
                else
                    match reply.Tools with
                    | [] when reply.Text = "" -> call m "assistant:broken", []
                    | [] ->
                        {
                            m with
                                Phase = Halted "completed"
                                Turns = m.Turns @ [ "assistant:" + reply.Text ]
                        },
                        []
                    | ("askUser", question) :: _ -> { m with Phase = Asking question }, []
                    | (tool, _) :: _ -> { m with Phase = Painting tool }, [ Do AwaitPaint ]
            | _ -> m, []
        | Painted ->
            match m.Phase with
            | Painting tool -> m, [ Do(ReadDom tool) ]
            | _ -> m, []
        | DomRead(tool, result) -> call m ("tool:" + tool + "=" + result), []
        | Tick ->
            {
                m with
                    ActiveSeconds = m.ActiveSeconds + 1
            },
            []
        | AskAnswered answer -> call m ("user:" + answer), []
        | Stop -> { m with Phase = Halted "aborted" }, []

    let resources (m: Model) : Map<ResourceKey, Resource> =
        match m.Phase with
        | Calling request ->
            Map.ofList [
                ResourceKey.constant "provider", ProviderCall request
                ResourceKey.constant "active-clock", ActiveClock
            ]
        | Painting _ -> Map.ofList [ ResourceKey.constant "active-clock", ActiveClock ]
        | _ -> Map.empty

    let agent: Component<int, Model, Msg, Effect, Resource, Model> =
        Component.plain init update resources id

/// A host with many children loaded on demand (fuaran-core#885): each child lists its resources from its own model,
/// and the host lists them for the children it shows. The clock holds a repeating timer, the canvas holds a pointer
/// listener only while its model says a drag is in progress, and the label holds nothing. Which children are live is
/// the host's pure function of its model (`Visible`); a hidden child keeps its model. The handlers here record what
/// they start and stop, where a browser host would set an interval and add an event listener.
module Desk =

    /// What the handlers did: each start and stop, and each running instance's emitter under its label.
    type Probe = {
        Log: ResizeArray<string>
        Pulses: ResizeArray<string * (unit -> unit)>
    }

    /// A stand-in for a started instance: its start and stop are logged under `label`, and `pulse` is what an event
    /// from it would emit.
    let private started (probe: Probe) (kind: string) (label: string) (pulse: Deliver<'msg> -> unit) : Started<'msg> = {
        Invocation = {
            Kind = kind
            Args = None
            Destination = Local
        }
        Start =
            fun emit ->
                probe.Log.Add("start " + label)
                probe.Pulses.Add(label, (fun () -> pulse emit))

                { new System.IDisposable with
                    member _.Dispose() = probe.Log.Add("stop " + label)
                }
    }

    module Clock =

        type Msg =
            | SetInterval of int
            | Tick

        type Model = { IntervalMs: int; Ticks: int }

        type Resource = Every of intervalMs: int

        let kind: EffectKind = {
            Id = "clock/timer"
            Shape = Stream
            Classes = Set.empty
            Determinism = Set.singleton DeterminismSource.Clock
            Answers = FirstParty
            Replies = [ "tick" ]
        }

        let clock: Component<unit, Model, Msg, NoEffect, Resource, string> =
            Component.plain
                (fun () -> { IntervalMs = 1000; Ticks = 0 }, [])
                (fun msg m ->
                    match msg with
                    | SetInterval ms -> { m with IntervalMs = ms }, []
                    | Tick -> { m with Ticks = m.Ticks + 1 }, [])
                (fun m -> Map.ofList [ ResourceKey.constant "timer", Every m.IntervalMs ])
                (fun m -> sprintf "ticks %d" m.Ticks)

        /// The timer's handler: handed the clock's own key.
        let timer (probe: Probe) (key: ResourceKey) (Every ms) : Started<Msg> =
            let label =
                sprintf "clock/%s every %d" (String.concat "/" (ResourceKey.segments key)) ms

            started probe kind.Id label (fun emit -> emit "tick" Tick)

    module Canvas =

        type Msg =
            | DragStart
            | DragEnd
            | Moved

        type Model = { Dragging: bool; Moves: int }

        type Resource = PointerMoves

        let kind: EffectKind = {
            Id = "canvas/pointer"
            Shape = Stream
            Classes = Set.empty
            Determinism = Set.empty
            Answers = FirstParty
            Replies = [ "moved" ]
        }

        let canvas: Component<unit, Model, Msg, NoEffect, Resource, string> =
            Component.plain
                (fun () -> { Dragging = false; Moves = 0 }, [])
                (fun msg m ->
                    match msg with
                    | DragStart -> { m with Dragging = true }, []
                    | DragEnd -> { m with Dragging = false }, []
                    | Moved -> { m with Moves = m.Moves + 1 }, [])
                (fun m ->
                    if m.Dragging then
                        Map.ofList [ ResourceKey.constant "pointer", PointerMoves ]
                    else
                        Map.empty)
                (fun m -> sprintf "%s, moves %d" (if m.Dragging then "dragging" else "idle") m.Moves)

        /// The listener's handler: handed the canvas's own key.
        let listener (probe: Probe) (key: ResourceKey) (PointerMoves) : Started<Msg> =
            let label = "canvas/" + String.concat "/" (ResourceKey.segments key)
            started probe kind.Id label (fun emit -> emit "moved" Moved)

    module Label =

        type Msg = SetText of string

        type Model = { Text: string }

        let label: Component<unit, Model, Msg, NoEffect, NoResource, string> =
            Component.plain
                (fun () -> { Text = "" }, [])
                (fun (SetText text) _ -> { Text = text }, [])
                (fun _ -> Map.empty)
                _.Text

    type Msg =
        | Show of string
        | Hide of string
        | ChildMsg of ChildValue
        | Load of ChildLoad

    type Effect =
        | ChildEffect of ChildValue
        | LoadChild of string

    type Resource = ChildResource of ChildValue

    type Model = {
        Visible: Set<string>
        Children: ChildrenState
        Links: ChildLinks
    }

    /// The live set: the children shown.
    let live (m: Model) (id: string) : bool = m.Visible.Contains id

    /// The three children, registered by manifest alone, over `table`.
    let linking (table: ChildTable<unit, string>) : Linking<unit, Model, Msg, Effect, Resource, string> =
        Composition.create {
            Cases = {
                Msg = ChildMsg
                TryMsg =
                    function
                    | ChildMsg v -> Some v
                    | _ -> None
                Effect = ChildEffect
                TryEffect =
                    function
                    | ChildEffect v -> Some v
                    | LoadChild _ -> None
                Resource = ChildResource
                TryResource =
                    function
                    | ChildResource v -> Some v
            }
            Registrations = [
                ChildRegistration.manifestOnly {
                    Id = "clock"
                    Kinds = [ Clock.kind ]
                    Uses = []
                }
                ChildRegistration.manifestOnly {
                    Id = "canvas"
                    Kinds = [ Canvas.kind ]
                    Uses = []
                }
                ChildRegistration.manifestOnly { Id = "label"; Kinds = []; Uses = [] }
            ]
            Get = fun m -> m.Children
            Set = fun s m -> { m with Children = s }
            Flags = fun _ _ -> ()
            Admit = fun _ _ -> true
            OnUninitialised = InitialiseAndDeliver
            OnInitFailed = fun _ _ -> []
        }
        |> Linking.create
            {
                Msg = Load
                TryMsg =
                    function
                    | Load answer -> Some answer
                    | _ -> None
                Effect = LoadChild
                TryEffect =
                    function
                    | LoadChild id -> Some id
                    | ChildEffect _ -> None
            }
            (fun m -> m.Links)
            (fun links m -> { m with Links = links })
            table

    /// The loader: each body erased here, where its types are concrete. A real host fetches the child's code.
    let loader (probe: Probe) : ChildLoader<unit, string> =
        fun id reply ->
            match id with
            | "clock" ->
                reply (
                    Ok(ChildBody.erase (fun (_: NoEffect) -> invalidOp "no effects") (Clock.timer probe) Clock.clock)
                )
            | "canvas" ->
                reply (
                    Ok(
                        ChildBody.erase
                            (fun (_: NoEffect) -> invalidOp "no effects")
                            (Canvas.listener probe)
                            Canvas.canvas
                    )
                )
            | "label" -> reply (Ok(ChildBody.erasePlain Label.label))
            | other -> reply (Error(sprintf "no child %s" other))

    /// The host: showing a child initialises it the first time, loading its body; hiding it keeps its model. Its
    /// resources are its live children's, listed under their ids.
    let desk
        (linking: Linking<unit, Model, Msg, Effect, Resource, string>)
        : Component<unit, Model, Msg, Effect, Resource, string list> =
        {
            Init =
                fun () ->
                    {
                        Visible = Set.empty
                        Children = ChildrenState.empty
                        Links = ChildLinks.empty
                    },
                    []
            Update =
                fun stamp msg m ->
                    match msg with
                    | Show id ->
                        let shown = {
                            m with
                                Visible = Set.add id m.Visible
                        }

                        if ChildrenState.isReady id shown.Children then
                            shown, []
                        else
                            Linking.initChild linking id shown
                    | Hide id ->
                        {
                            m with
                                Visible = Set.remove id m.Visible
                        },
                        []
                    | ChildMsg _
                    | Load _ ->
                        match Linking.step linking stamp msg m with
                        | Some stepped -> stepped
                        | None -> m, []
            Resources = Linking.resources linking live
            View = fun m -> m.Visible |> Set.toList |> List.choose (fun id -> Linking.view linking id m)
        }

    /// The host's interpreter: the children's lines, and the loader.
    let interpreter
        (linking: Linking<unit, Model, Msg, Effect, Resource, string>)
        (loader: ChildLoader<unit, string>)
        : Interpreter<Msg, Effect, Resource> =
        Linking.interpreter
            linking
            loader
            (Interpreter.create [] (fun _ -> invalidOp "no host effects") (fun _ _ -> invalidOp "no host resources"))
