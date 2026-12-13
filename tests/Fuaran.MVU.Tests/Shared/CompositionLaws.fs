// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 Diametrical Ltd

/// Laws for the erased composition (`Composition.fs`, Phase 883): message recovery on every registration path
/// on both hosts, the 21 boxed-equality cases with the two documented divergences, isolation, manifest containment,
/// label-compared generic effects across children, uninitialised policy, lazy flags, contained `Init` throws,
/// drop/reset with incarnation checks, and admission. Host-neutral: Expecto on .NET and Node under Fable run the
/// same list.
module Fuaran.MVU.Tests.CompositionLaws

#nowarn "3391"

open System
open Fuaran.MVU
open Fuaran.MVU.Kernel
open Fuaran.MVU.Tests.Check

// ---- Law 1 types: the 21 boxed-equality cases ----------------------------------------------------------

type private EqUnion1 =
    | Tag of int
    | Text of string

type private EqUnion2 =
    | Tag of int
    | Text of string

type private EqRecord1 = { Value: int }
type private EqRecord2 = { Value: int }

type private EqGeneric<'a> = Marker of string

// ---- Shared test fixtures ------------------------------------------------------------------------------

module private RegPaths =

    type Model = { Value: int }
    type Msg = Set of int
    type Eff = Ping of int
    type Res = Watch of int

    let makeComp () : Component<int, Model, Msg, Eff, Res, int> =
        Component.plain
            (fun seed -> { Value = seed }, [])
            (fun (Set n) _ -> { Value = n }, [])
            (fun _ -> Map.empty)
            (fun m -> m.Value)

    let makeEffectComp () : Component<int, Model, Msg, Eff, NoResource, int> =
        Component.plain
            (fun seed -> { Value = seed }, [])
            (fun (Set n) _ -> { Value = n }, [])
            (fun _ -> Map.empty)
            (fun m -> m.Value)

    let makePlainComp () : Component<int, Model, Msg, NoEffect, NoResource, int> =
        Component.plain
            (fun seed -> { Value = seed }, [])
            (fun (Set n) _ -> { Value = n }, [])
            (fun _ -> Map.empty)
            (fun m -> m.Value)

    let effHandler (_: Eff) : Handled<Msg> = {
        Invocation = {
            Kind = "reg/ping"
            Args = None
            Destination = Local
        }
        Perform = fun _ -> Signal ignore
    }

    let resHandler (_: ResourceKey) (_: Res) : Started<Msg> = {
        Invocation = {
            Kind = "reg/ping"
            Args = None
            Destination = Local
        }
        Start =
            fun _ ->
                { new IDisposable with
                    member _.Dispose() = ()
                }
    }

    let pingKind: EffectKind = {
        Id = "reg/ping"
        Shape = Call
        Classes = Set.empty
        Determinism = Set.empty
        Answers = FirstParty
        Replies = []
    }

    type HostMsg =
        | ChildMsg of ChildValue
        | HostNoop

    type HostEffect = ChildEffect of ChildValue
    type HostResource = ChildResource of ChildValue
    type HostModel = { Children: ChildrenState }

    let cases: ChildCases<HostMsg, HostEffect, HostResource> = {
        Msg = ChildMsg
        TryMsg =
            function
            | ChildMsg v -> Some v
            | HostNoop -> None
        Effect = ChildEffect
        TryEffect =
            function
            | ChildEffect v -> Some v
        Resource = ChildResource
        TryResource =
            function
            | ChildResource v -> Some v
    }

// ---- Law 2: isolation & mis-addressed messages ---------------------------------------------------------

module private Isolation =

    type AlphaMsg = Step of int
    type BetaMsg = Step of int
    type ChildModel = { Total: int }

    let alphaComp: Component<unit, ChildModel, AlphaMsg, NoEffect, NoResource, int> =
        Component.plain
            (fun () -> { Total = 0 }, [])
            (fun (AlphaMsg.Step n) m -> { Total = m.Total + n }, [])
            (fun _ -> Map.empty)
            (fun m -> m.Total)

    let betaComp: Component<unit, ChildModel, BetaMsg, NoEffect, NoResource, int> =
        Component.plain
            (fun () -> { Total = 0 }, [])
            (fun (BetaMsg.Step n) m -> { Total = m.Total + n }, [])
            (fun _ -> Map.empty)
            (fun m -> m.Total)

// ---- Law 7: manifest containment -----------------------------------------------------------------------

module private Containment =

    type Eff =
        | Own
        | Shared
        | HostSecret
        | SiblingWork
        | Unknown

    type Msg =
        | Run of Eff
        | Done

    let kindOf (id: string) : EffectKind = {
        Id = id
        Shape = Call
        Classes = Set.empty
        Determinism = Set.empty
        Answers = FirstParty
        Replies = [ "done" ]
    }

    let handle (e: Eff) : Handled<Msg> =
        let kindId =
            match e with
            | Own -> "a/work"
            | Shared -> "host/shared"
            | HostSecret -> "host/secret"
            | SiblingWork -> "b/work"
            | Unknown -> "unknown/kind"

        {
            Invocation = {
                Kind = kindId
                Args = None
                Destination = Local
            }
            Perform = fun _ -> Signal ignore
        }

    let childComp: Component<unit, int, Msg, Eff, NoResource, int> =
        Component.plain
            (fun () -> 0, [])
            (fun msg count ->
                match msg with
                | Run eff -> count + 1, [ Do eff ]
                | Done -> count + 100, [])
            (fun _ -> Map.empty)
            id

    type HostMsg =
        | ChildMsg of ChildValue
        | Sequence of ChildValue list

    type HostEffect = ChildEffect of ChildValue
    type HostResource = ChildResource of ChildValue
    type HostModel = { Children: ChildrenState }

    let hostCases: ChildCases<HostMsg, HostEffect, HostResource> = {
        Msg = ChildMsg
        TryMsg =
            function
            | ChildMsg v -> Some v
            | Sequence _ -> None
        Effect = ChildEffect
        TryEffect =
            function
            | ChildEffect v -> Some v
        Resource = ChildResource
        TryResource =
            function
            | ChildResource v -> Some v
    }

// ---- Law 11: generic label-compared effect across children ---------------------------------------------

module private SharedLabelEffect =

    [<AllowNullLiteral>]
    type LabelSite(label: string) =
        member _.Label = label

        override _.Equals(other: obj) =
            match other with
            | :? LabelSite as that -> label = that.Label
            | _ -> false

        override _.GetHashCode() = hash label

    [<Sealed>]
    type SharedEffect<'msg>(label: string, onReply: string -> 'msg) =
        inherit LabelSite(label)
        member _.OnReply = onReply

    type LeftMsg =
        | Ask of string
        | Got of string

    type RightMsg =
        | Ask of string
        | Got of string

    let leftComp: Component<unit, string list, LeftMsg, SharedEffect<LeftMsg>, NoResource, string list> =
        Component.plain
            (fun () -> [], [])
            (fun msg m ->
                match msg with
                | LeftMsg.Ask label -> m, [ Do(SharedEffect(label, LeftMsg.Got)) ]
                | LeftMsg.Got reply -> m @ [ reply ], [])
            (fun _ -> Map.empty)
            id

    let rightComp: Component<unit, string list, RightMsg, SharedEffect<RightMsg>, NoResource, string list> =
        Component.plain
            (fun () -> [], [])
            (fun msg m ->
                match msg with
                | RightMsg.Ask label -> m, [ Do(SharedEffect(label, RightMsg.Got)) ]
                | RightMsg.Got reply -> m @ [ reply ], [])
            (fun _ -> Map.empty)
            id

    let hostEffect (delivered: ResizeArray<string * (string -> unit)>) (e: SharedEffect<'msg>) : Handled<'msg> = {
        Invocation = {
            Kind = "shared/call"
            Args = Some e.Label
            Destination = Local
        }
        Perform =
            fun placement ->
                Reply(fun deliver ->
                    delivered.Add(
                        sprintf "%d/%d:%s" placement.Sequence placement.Position e.Label,
                        (fun reply -> deliver "replied" (e.OnReply reply))
                    ))
    }

    let sharedKind: EffectKind = {
        Id = "shared/call"
        Shape = Call
        Classes = Set.empty
        Determinism = Set.empty
        Answers = FirstParty
        Replies = [ "replied" ]
    }

    type HostMsg =
        | ChildMsg of ChildValue
        | AskBoth of string

    type HostEffect = ChildEffect of ChildValue
    type HostResource = ChildResource of ChildValue
    type HostModel = { Children: ChildrenState }

    let hostCases: ChildCases<HostMsg, HostEffect, HostResource> = {
        Msg = ChildMsg
        TryMsg =
            function
            | ChildMsg v -> Some v
            | AskBoth _ -> None
        Effect = ChildEffect
        TryEffect =
            function
            | ChildEffect v -> Some v
        Resource = ChildResource
        TryResource =
            function
            | ChildResource v -> Some v
    }

// ---- Laws 12-16: lifecycle, lazy flags, init containment, drop/incarnation, admission --------------------

module private Lifecycle =

    type ChildEff =
        | EmitInit of string
        | EmitCall of int

    type ChildMsg =
        | Add of int
        | Answered of int

    type ChildModel = {
        Banner: string
        Total: int
        Log: string list
    }

    let callKind: EffectKind = {
        Id = "child/call"
        Shape = Call
        Classes = Set.empty
        Determinism = Set.empty
        Answers = FirstParty
        Replies = [ "answer" ]
    }

    let makeChild (onInit: unit -> unit) (onUpdate: unit -> unit) (throwOnInit: bool) =
        Component.plain
            (fun (banner: string) ->
                onInit ()

                if throwOnInit then
                    failwith "init boom"

                { Banner = banner; Total = 0; Log = [] }, [ Do(EmitInit banner) ])
            (fun msg m ->
                onUpdate ()

                match msg with
                | Add n ->
                    {
                        m with
                            Total = m.Total + n
                            Log = m.Log @ [ sprintf "add:%d" n ]
                    },
                    [ Do(EmitCall n) ]
                | Answered n ->
                    {
                        m with
                            Total = m.Total + n
                            Log = m.Log @ [ sprintf "ans:%d" n ]
                    },
                    [])
            (fun _ -> Map.empty)
            id

    type HostMsg =
        | ChildMsg of ChildValue
        | SetBanner of string
        | Open of string
        | OpenWithNote of id: string * note: string
        | Drop of string
        | ResetAll
        | Allow of string
        | Disallow of string
        | InitFailedNotice of id: string * reason: string

    type HostEffect =
        | ChildEffect of ChildValue
        | HostInitFailed of id: string * reason: string

    type HostResource = ChildResource of ChildValue

    type HostModel = {
        Banner: string
        LastNote: string
        Allowed: Set<string>
        FailedNotices: (string * string) list
        Children: ChildrenState
    }

    let hostCases: ChildCases<HostMsg, HostEffect, HostResource> = {
        Msg = ChildMsg
        TryMsg =
            function
            | ChildMsg v -> Some v
            | _ -> None
        Effect = ChildEffect
        TryEffect =
            function
            | ChildEffect v -> Some v
            | HostInitFailed _ -> None
        Resource = ChildResource
        TryResource =
            function
            | ChildResource v -> Some v
    }

// ---- Laws 8-10: bodies loaded on demand through a write-once table (fuaran-core#884) ----------------------

module private Linked =

    type Msg =
        | Add of int
        | Boom

    /// A second message type of `Msg`'s shape: a body recovers its own and refuses this one.
    type Twin =
        | Add of int
        | Boom

    type Model = { Flag: string; Total: int }

    type Eff = Noted of int

    /// A child over `Msg` whose `Add n` adds `scale * n` and emits `Noted n`, and whose `Boom` throws.
    let child (scale: int) : Component<string, Model, Msg, Eff, NoResource, Model> =
        Component.plain
            (fun flag -> { Flag = flag; Total = 0 }, [])
            (fun msg m ->
                match msg with
                | Msg.Add n -> { m with Total = m.Total + scale * n }, [ Do(Noted n) ]
                | Msg.Boom -> failwith "boom")
            (fun _ -> Map.empty)
            id

    /// The same child over `Twin`.
    let twin: Component<string, Model, Twin, Eff, NoResource, Model> =
        Component.plain
            (fun flag -> { Flag = flag; Total = 0 }, [])
            (fun msg m ->
                match msg with
                | Twin.Add n -> { m with Total = m.Total + n }, [ Do(Noted n) ]
                | Twin.Boom -> failwith "boom")
            (fun _ -> Map.empty)
            id

    let noteKind (id: string) : EffectKind = {
        Id = id + "/note"
        Shape = Shape.Signal
        Classes = Set.empty
        Determinism = Set.empty
        Answers = FirstParty
        Replies = []
    }

    let manifest (id: string) : ChildManifest = {
        Id = id
        Kinds = [ noteKind id ]
        Uses = []
    }

    /// The child's effect handler: a performed note is logged as `<id>:<n>`.
    let handle (performed: ResizeArray<string>) (id: string) (Noted n) : Handled<'m> = {
        Invocation = {
            Kind = id + "/note"
            Args = Some(string n)
            Destination = Local
        }
        Perform = fun _ -> Signal(fun () -> performed.Add(sprintf "%s:%d" id n))
    }

    /// The body a loader hands back, erased here, where the child's message type is concrete.
    let body (performed: ResizeArray<string>) (id: string) (scale: int) : ChildBody<string, Model> =
        ChildBody.eraseEffects (handle performed id) (child scale)

    /// The `Twin` child's body, erased here.
    let twinBody (performed: ResizeArray<string>) (id: string) : ChildBody<string, Model> =
        ChildBody.eraseEffects (handle performed id) twin

    type HostMsg =
        | ChildMsg of ChildValue
        | Load of ChildLoad
        | Open of string
        | Fetch of string
        | Drop of string

    type HostEffect =
        | ChildEffect of ChildValue
        | LoadChild of string

    type HostResource = ChildResource of ChildValue

    type HostModel = {
        Children: ChildrenState
        Links: ChildLinks
        Answers: ChildLoad list
    }

    let childCases: ChildCases<HostMsg, HostEffect, HostResource> = {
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

    let loadCases: LoadCases<HostMsg, HostEffect> = {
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

    let compose
        (policy: UninitialisedPolicy)
        (registrations: ChildRegistration<string, HostMsg, HostEffect, Model> list)
        =
        Composition.create {
            Cases = childCases
            Registrations = registrations
            Get = fun (m: HostModel) -> m.Children
            Set = fun s (m: HostModel) -> { m with Children = s }
            Flags = fun _ id -> "flag-" + id
            Admit = fun _ _ -> true
            OnUninitialised = policy
            OnInitFailed = fun _ _ -> []
        }

    let link (table: ChildTable<string, Model>) comp =
        Linking.create
            loadCases
            (fun (m: HostModel) -> m.Links)
            (fun l (m: HostModel) -> { m with Links = l })
            table
            comp

    /// The host: its own messages first; every answer to a load logged in its model, then everything else through
    /// `Linking.step`.
    let host
        (linking: Linking<string, HostModel, HostMsg, HostEffect, HostResource, Model>)
        : Component<unit, HostModel, HostMsg, HostEffect, HostResource, int> =
        {
            Init =
                fun () ->
                    {
                        Children = ChildrenState.empty
                        Links = ChildLinks.empty
                        Answers = []
                    },
                    []
            Update =
                fun stamp msg model ->
                    match msg with
                    | Open id -> Linking.initChild linking id model
                    | Fetch id -> model, [ Do(LoadChild id) ]
                    | Drop id -> Composition.drop linking.Composition id model, []
                    | Load _
                    | ChildMsg _ ->
                        let logged =
                            match msg with
                            | Load answer -> {
                                model with
                                    Answers = model.Answers @ [ answer ]
                              }
                            | _ -> model

                        match Linking.step linking stamp msg logged with
                        | Some stepped -> stepped
                        | None -> logged, []
            Resources = fun _ -> Map.empty
            View = fun _ -> 0
        }

    let own: Interpreter<HostMsg, HostEffect, HostResource> =
        Interpreter.create [] (fun _ -> invalidOp "no host effects") (fun _ _ -> invalidOp "no resources")

    let run
        (linking: Linking<string, HostModel, HostMsg, HostEffect, HostResource, Model>)
        (loader: ChildLoader<string, Model>)
        =
        let rt =
            Runtime(host linking, Linking.interpreter linking loader own, Host.create (fun () -> 1L) 1UL ignore, ())

        rt.Start()
        rt

    /// A loader that holds every request until the law answers it.
    let holding
        (held: ResizeArray<string * (Result<ChildBody<string, Model>, string> -> unit)>)
        : ChildLoader<string, Model> =
        fun id reply -> held.Add(id, reply)

    let total
        (linking: Linking<string, HostModel, HostMsg, HostEffect, HostResource, Model>)
        (id: string)
        (model: HostModel)
        =
        Linking.view linking id model |> Option.map _.Total

    let send (id: string) (msg: obj) : HostMsg = ChildMsg(Composition.toChild id msg)

let cases: Case list = [
    case "t1: every registration path recovers a typed child's message on both hosts" (fun expect ->
        let manifest id = {
            Id = id
            Kinds = [
                {
                    RegPaths.pingKind with
                        Id = id + "/ping"
                }
            ]
            Uses = []
        }

        let r1 =
            ChildRegistration.ofBody
                (manifest "body-erase")
                (ChildBody.erase RegPaths.effHandler RegPaths.resHandler (RegPaths.makeComp ()))

        let r2 =
            ChildRegistration.ofBody
                (manifest "body-effects")
                (ChildBody.eraseEffects RegPaths.effHandler (RegPaths.makeEffectComp ()))

        let r3 =
            ChildRegistration.ofBody (manifest "body-plain") (ChildBody.erasePlain (RegPaths.makePlainComp ()))

        let r4 =
            ChildRegistration.erase
                (manifest "reg-erase")
                RegPaths.effHandler
                RegPaths.resHandler
                (RegPaths.makeComp ())

        let r5 =
            ChildRegistration.eraseEffects (manifest "reg-effects") RegPaths.effHandler (RegPaths.makeEffectComp ())

        let r6 =
            ChildRegistration.erasePlain (manifest "reg-plain") (RegPaths.makePlainComp ())

        let r7 =
            ChildRegistration.usingHost
                "reg-host"
                [ "host/shared" ]
                RegPaths.effHandler
                RegPaths.resHandler
                (RegPaths.makeComp ())

        let r8 =
            ChildRegistration.usingHostEffects
                "reg-host-effects"
                [ "host/shared" ]
                RegPaths.effHandler
                (RegPaths.makeEffectComp ())

        let registrations = [ r1; r2; r3; r4; r5; r6; r7; r8 ]

        let comp =
            Composition.create {
                Cases = RegPaths.cases
                Registrations = registrations
                Get = fun (m: RegPaths.HostModel) -> m.Children
                Set = fun s (m: RegPaths.HostModel) -> { m with Children = s }
                Flags = fun _ _ -> 0
                Admit = fun _ _ -> true
                OnUninitialised = InitialiseAndDeliver
                OnInitFailed = fun _ _ -> []
            }

        let hostComp
            : Component<unit, RegPaths.HostModel, RegPaths.HostMsg, RegPaths.HostEffect, RegPaths.HostResource, int> = {
            Init = fun () -> { Children = ChildrenState.empty }, []
            Update =
                fun stamp msg model ->
                    match Composition.step comp stamp msg model with
                    | Some stepped -> stepped
                    | None -> model, []
            Resources = fun _ -> Map.empty
            View = fun _ -> 0
        }

        let sharedKind: EffectKind = {
            Id = "host/shared"
            Shape = Call
            Classes = Set.empty
            Determinism = Set.empty
            Answers = FirstParty
            Replies = []
        }

        let ownInterp =
            Interpreter.create [ sharedKind ] (fun _ -> invalidOp "no host effects") (fun _ _ ->
                invalidOp "no resources")

        let interp = Composition.interpreter comp ownInterp
        let host = Host.create (fun () -> 1L) 1UL ignore
        let rt = Runtime(hostComp, interp, host, ())
        rt.Start()

        for index, reg in List.indexed registrations do
            let target = (index + 1) * 10

            let accepted =
                rt.Dispatch(
                    RegPaths.ChildMsg(Composition.toChild reg.Manifest.Id (box (RegPaths.Set target))),
                    User "t"
                )

            expect (sprintf "%s accepted" reg.Manifest.Id) (Result.isOk accepted)

            expect
                (sprintf "%s updated to %d" reg.Manifest.Id target)
                (Composition.view comp reg.Manifest.Id rt.Model = Some target))

    case "law 1: the 21 boxed-equality cases match on 19 and record the 2 host divergences" (fun expect ->
        let divergeOnFable =
#if FABLE_COMPILER
            true
#else
            false
#endif

        // 1-2: same union
        expect "1: same union boxed twice" (box (EqUnion1.Tag 1) = box (EqUnion1.Tag 1))
        expect "2: same union different payload" (box (EqUnion1.Tag 1) <> box (EqUnion1.Tag 2))
        // 3-4: same record
        expect "3: same record boxed twice" (box { EqRecord1.Value = 1 } = box { EqRecord1.Value = 1 })
        expect "4: same record different field" (box { EqRecord1.Value = 1 } <> box { EqRecord1.Value = 2 })
        // 5-7: distinct types with identical shapes
        expect "5: two union types of same shape" (box (EqUnion1.Tag 1) <> box (EqUnion2.Tag 1))
        expect "6: two record types with same fields" (box { EqRecord1.Value = 1 } <> box { EqRecord2.Value = 1 })
        expect "7: record vs anonymous record" (box { EqRecord1.Value = 1 } <> box {| Value = 1 |})
        // 8-11: primitives, tuples and generic types
        expect "8: int 1 vs float 1.0 (host-divergent)" ((box 1 = box 1.0) = divergeOnFable)
        expect "9: int 1 vs int64 1L" (box 1 <> box 1L)
        expect "10: tuples with same members" (box (1, "a") = box (1, "a"))

        expect
            "11: generic value at two type arguments (host-divergent)"
            ((box (EqGeneric<int>.Marker "k") = box (EqGeneric<string>.Marker "k")) = divergeOnFable)
        // 12-13: tagged ChildValue identity
        expect
            "12: ChildValue one id, two unions of same shape"
            (Composition.toIncarnation "m1" 1 (box (EqUnion1.Tag 1))
             <> Composition.toIncarnation "m1" 1 (box (EqUnion2.Tag 1)))

        expect
            "13: ChildValue two ids, same value"
            (Composition.toIncarnation "m1" 1 (box (EqUnion1.Tag 1))
             <> Composition.toIncarnation "m2" 1 (box (EqUnion1.Tag 1)))
        // 14-17: type tests on concrete unions and records
        let isU1 (o: obj) =
            match o with
            | :? EqUnion1 -> true
            | _ -> false

        let isR1 (o: obj) =
            match o with
            | :? EqRecord1 -> true
            | _ -> false

        let isU2 (o: obj) =
            match o with
            | :? EqUnion2 -> true
            | _ -> false

        let isR2 (o: obj) =
            match o with
            | :? EqRecord2 -> true
            | _ -> false

        expect "14: type test own union" (isU1 (box (EqUnion1.Tag 1)))
        expect "15: type test own record" (isR1 (box { EqRecord1.Value = 1 }))
        expect "16: type test union vs other union" (not (isU2 (box (EqUnion1.Tag 1))))
        expect "17: type test record vs other record" (not (isR2 (box { EqRecord1.Value = 1 })))
        // 18-21: ResourceDiff.plan on boxed ChildValue descriptions
        let key = ResourceKey.constant "res"
        let d1 = Composition.toIncarnation "m1" 1 (box { EqRecord1.Value = 1 })
        let d2 = Composition.toIncarnation "m1" 1 (box { EqRecord1.Value = 2 })
        let d3 = Composition.toIncarnation "m1" 1 (box { EqRecord2.Value = 1 })
        let d4 = Composition.toIncarnation "m2" 1 (box { EqRecord1.Value = 1 })

        let pSame =
            ResourceDiff.plan (Map.ofList [ key, (d1, 1) ]) Map.empty (Map.ofList [ key, d1 ])

        expect "18: diff same resource is keep" (ResourceDiff.isEmpty pSame && pSame.Keeps = [ key ])

        let pChanged =
            ResourceDiff.plan (Map.ofList [ key, (d1, 1) ]) Map.empty (Map.ofList [ key, d2 ])

        expect "19: diff changed payload is restart" (pChanged.Stops = [ key ] && pChanged.Starts = [ key, d2 ])

        let pOtherType =
            ResourceDiff.plan (Map.ofList [ key, (d1, 1) ]) Map.empty (Map.ofList [ key, d3 ])

        expect
            "20: diff one id, other record type is restart"
            (pOtherType.Stops = [ key ] && pOtherType.Starts = [ key, d3 ])

        let pOtherId =
            ResourceDiff.plan (Map.ofList [ key, (d1, 1) ]) Map.empty (Map.ofList [ key, d4 ])

        expect
            "21: diff different id, same value is restart"
            (pOtherId.Stops = [ key ] && pOtherId.Starts = [ key, d4 ]))

    case "law 2: no delivery across children, and a mis-addressed message is refused" (fun expect ->
        let comp =
            Composition.create {
                Cases = RegPaths.cases
                Registrations = [
                    ChildRegistration.erasePlain { Id = "alpha"; Kinds = []; Uses = [] } Isolation.alphaComp
                    ChildRegistration.erasePlain { Id = "beta"; Kinds = []; Uses = [] } Isolation.betaComp
                ]
                Get = fun (m: RegPaths.HostModel) -> m.Children
                Set = fun s (m: RegPaths.HostModel) -> { m with Children = s }
                Flags = fun _ _ -> ()
                Admit = fun _ _ -> true
                OnUninitialised = InitialiseAndDeliver
                OnInitFailed = fun _ _ -> []
            }

        let hostComp
            : Component<unit, RegPaths.HostModel, RegPaths.HostMsg, RegPaths.HostEffect, RegPaths.HostResource, int> = {
            Init = fun () -> { Children = ChildrenState.empty }, []
            Update =
                fun stamp msg model ->
                    match Composition.step comp stamp msg model with
                    | Some stepped -> stepped
                    | None -> model, []
            Resources = fun _ -> Map.empty
            View = fun _ -> 0
        }

        let own =
            Interpreter.create [] (fun _ -> invalidOp "no effects") (fun _ _ -> invalidOp "no resources")

        let rt =
            Runtime(hostComp, Composition.interpreter comp own, Host.create (fun () -> 1L) 1UL ignore, ())

        rt.Start()

        rt.Dispatch(RegPaths.ChildMsg(Composition.toChild "alpha" (box (Isolation.AlphaMsg.Step 7))), User "u")
        |> ignore

        rt.Dispatch(RegPaths.ChildMsg(Composition.toChild "beta" (box (Isolation.BetaMsg.Step 9))), User "u")
        |> ignore

        expect "alpha updated to 7" (Composition.view comp "alpha" rt.Model = Some 7)
        expect "beta updated to 9" (Composition.view comp "beta" rt.Model = Some 9)

        let beforeWrongType = rt.Model

        rt.Dispatch(RegPaths.ChildMsg(Composition.toChild "beta" (box (Isolation.AlphaMsg.Step 99))), User "u")
        |> ignore

        expect "wrong child type refused whole" (rt.Refusals.Length = 1)
        expect "model physically untouched after wrong type" (obj.ReferenceEquals(beforeWrongType, rt.Model))
        expect "alpha unchanged" (Composition.view comp "alpha" rt.Model = Some 7)
        expect "beta unchanged" (Composition.view comp "beta" rt.Model = Some 9)

        let beforeUnknown = rt.Model

        rt.Dispatch(RegPaths.ChildMsg(Composition.toChild "unknown" (box (Isolation.AlphaMsg.Step 1))), User "u")
        |> ignore

        expect "unknown child id refused whole" (rt.Refusals.Length = 2)
        expect "model physically untouched after unknown child" (obj.ReferenceEquals(beforeUnknown, rt.Model))

        let beforeBadInc = rt.Model

        rt.Dispatch(RegPaths.ChildMsg(Composition.toIncarnation "beta" 1 (box (Isolation.AlphaMsg.Step 5))), User "u")
        |> ignore

        expect "wrong child type with explicit incarnation refused whole" (rt.Refusals.Length = 3)
        expect "model physically untouched after wrong incarnation type" (obj.ReferenceEquals(beforeBadInc, rt.Model)))

    case "law 7: a kind outside a child's manifest is refused without performing anything" (fun expect ->
        let kindA = Containment.kindOf "a/work"
        let kindB = Containment.kindOf "b/work"
        let hostShared = Containment.kindOf "host/shared"
        let hostSecret = Containment.kindOf "host/secret"

        let performed = ResizeArray<string>()

        let wrapHandle (e: Containment.Eff) : Handled<Containment.Msg> =
            let h = Containment.handle e

            {
                Invocation = h.Invocation
                Perform = fun _ -> Signal(fun () -> performed.Add h.Invocation.Kind)
            }

        let comp =
            Composition.create {
                Cases = Containment.hostCases
                Registrations = [
                    ChildRegistration.eraseEffects
                        {
                            Id = "a"
                            Kinds = [ kindA ]
                            Uses = [ "host/shared" ]
                        }
                        wrapHandle
                        Containment.childComp
                    ChildRegistration.eraseEffects
                        {
                            Id = "b"
                            Kinds = [ kindB ]
                            Uses = []
                        }
                        wrapHandle
                        Containment.childComp
                ]
                Get = fun (m: Containment.HostModel) -> m.Children
                Set = fun s (m: Containment.HostModel) -> { m with Children = s }
                Flags = fun _ _ -> ()
                Admit = fun _ _ -> true
                OnUninitialised = InitialiseAndDeliver
                OnInitFailed = fun _ _ -> []
            }

        let hostComp
            : Component<
                  unit,
                  Containment.HostModel,
                  Containment.HostMsg,
                  Containment.HostEffect,
                  Containment.HostResource,
                  int
               > = {
            Init = fun () -> { Children = ChildrenState.empty }, []
            Update =
                fun stamp msg model ->
                    match msg with
                    | Containment.ChildMsg target -> Composition.deliver comp stamp target model
                    | Containment.Sequence items ->
                        items
                        |> List.fold
                            (fun (accModel, accSteps) target ->
                                let next, steps = Composition.deliver comp stamp target accModel
                                next, accSteps @ steps)
                            (model, [])
            Resources = fun _ -> Map.empty
            View = fun _ -> 0
        }

        let own =
            Interpreter.create [ hostShared; hostSecret ] (fun _ -> invalidOp "no host effects") (fun _ _ ->
                invalidOp "no resources")

        let interp = Composition.interpreter comp own

        // Confirm Gate coverage succeeds over Composition.kinds.
        let gateResult =
            Gate.create (Composition.kinds [ hostShared; hostSecret ] comp) [] (fun _ -> []) Gate.allowAll
            |> Result.bind (fun g -> Gate.mount g interp |> Result.mapError (String.concat ", "))

        expect "gate mounts cleanly with Composition.kinds" (Result.isOk gateResult)

        let rt = Runtime(hostComp, interp, Host.create (fun () -> 1L) 1UL ignore, ())
        rt.Start()

        // Permitted: own kind and listed host kind.
        rt.Dispatch(Containment.ChildMsg(Composition.toChild "a" (box (Containment.Run Containment.Own))), User "u")
        |> ignore

        rt.Dispatch(Containment.ChildMsg(Composition.toChild "a" (box (Containment.Run Containment.Shared))), User "u")
        |> ignore

        expect "permitted effects ran" (List.ofSeq performed = [ "a/work"; "host/shared" ])
        expect "child count = 2" (Composition.view comp "a" rt.Model = Some 2)

        performed.Clear()

        // A step emitting BOTH an own effect and a host secret outside manifest refuses WHOLE: nothing performs.
        rt.Dispatch(
            Containment.Sequence [
                Composition.toChild "a" (box (Containment.Run Containment.Own))
                Composition.toChild "a" (box (Containment.Run Containment.HostSecret))
            ],
            User "u"
        )
        |> ignore

        expect
            "host secret outside manifest refused as Unregistered"
            (match rt.Refusals with
             | [ Unregistered _ ] -> true
             | _ -> false)

        expect "nothing performed on refused step" (performed.Count = 0)
        expect "child model rolled back to 2" (Composition.view comp "a" rt.Model = Some 2)

        // Sibling's kind outside a's manifest is also refused.
        rt.Dispatch(
            Containment.ChildMsg(Composition.toChild "a" (box (Containment.Run Containment.SiblingWork))),
            User "u"
        )
        |> ignore

        expect
            "sibling kind refused as Unregistered"
            (rt.Refusals.Length = 2
             && match rt.Refusals.[1] with
                | Unregistered _ -> true
                | _ -> false)

        expect "nothing performed for sibling kind" (performed.Count = 0)

        // Unknown kind refused.
        rt.Dispatch(
            Containment.ChildMsg(Composition.toChild "a" (box (Containment.Run Containment.Unknown))),
            User "u"
        )
        |> ignore

        expect
            "unknown kind refused as Unregistered"
            (rt.Refusals.Length = 3
             && match rt.Refusals.[2] with
                | Unregistered k -> k = "unknown/kind"
                | _ -> false))

    case
        "law 11: two children with one generic label-compared effect type and same label emit two effects"
        (fun expect ->
            let eLeft =
                SharedLabelEffect.SharedEffect("same-label", SharedLabelEffect.LeftMsg.Got)

            let eRight =
                SharedLabelEffect.SharedEffect("same-label", SharedLabelEffect.RightMsg.Got)

            expect "bare boxed generic effects compare equal" (box eLeft = box eRight)

            let delivered = ResizeArray<string * (string -> unit)>()

            let comp =
                Composition.create {
                    Cases = SharedLabelEffect.hostCases
                    Registrations = [
                        ChildRegistration.usingHostEffects
                            "left"
                            [ "shared/call" ]
                            (SharedLabelEffect.hostEffect delivered)
                            SharedLabelEffect.leftComp
                        ChildRegistration.usingHostEffects
                            "right"
                            [ "shared/call" ]
                            (SharedLabelEffect.hostEffect delivered)
                            SharedLabelEffect.rightComp
                    ]
                    Get = fun (m: SharedLabelEffect.HostModel) -> m.Children
                    Set = fun s (m: SharedLabelEffect.HostModel) -> { m with Children = s }
                    Flags = fun _ _ -> ()
                    Admit = fun _ _ -> true
                    OnUninitialised = InitialiseAndDeliver
                    OnInitFailed = fun _ _ -> []
                }

            let hostComp
                : Component<
                      unit,
                      SharedLabelEffect.HostModel,
                      SharedLabelEffect.HostMsg,
                      SharedLabelEffect.HostEffect,
                      SharedLabelEffect.HostResource,
                      int
                   > = {
                Init = fun () -> { Children = ChildrenState.empty }, []
                Update =
                    fun stamp msg model ->
                        match msg with
                        | SharedLabelEffect.AskBoth label ->
                            let m1, s1 =
                                Composition.deliver
                                    comp
                                    stamp
                                    (Composition.toChild "left" (box (SharedLabelEffect.LeftMsg.Ask label)))
                                    model

                            let m2, s2 =
                                Composition.deliver
                                    comp
                                    stamp
                                    (Composition.toChild "right" (box (SharedLabelEffect.RightMsg.Ask label)))
                                    m1

                            m2, s1 @ s2
                        | SharedLabelEffect.ChildMsg target -> Composition.deliver comp stamp target model
                Resources = fun _ -> Map.empty
                View = fun _ -> 0
            }

            let own =
                Interpreter.create [ SharedLabelEffect.sharedKind ] (fun _ -> invalidOp "no host effects") (fun _ _ ->
                    invalidOp "no resources")

            let rt =
                Runtime(hostComp, Composition.interpreter comp own, Host.create (fun () -> 1L) 1UL ignore, ())

            rt.Start()

            rt.Dispatch(SharedLabelEffect.AskBoth "same-label", User "u") |> ignore

            expect "both children's effects performed (count = 2)" (delivered.Count = 2)
            expect "distinct placement 0" ((fst delivered.[0]).EndsWith "/0:same-label")
            expect "distinct placement 1" ((fst delivered.[1]).EndsWith "/1:same-label")

            snd delivered.[0] "for-left"
            snd delivered.[1] "for-right"

            expect "left received only its reply" (Composition.view comp "left" rt.Model = Some [ "for-left" ])
            expect "right received only its reply" (Composition.view comp "right" rt.Model = Some [ "for-right" ]))

    case "law 12: initialise-then-deliver where chosen and refusal where not (and when body is absent)" (fun expect ->
        let makeHost (policy: UninitialisedPolicy) (withBody: bool) =
            let performed = ResizeArray<string>()

            let handle (e: Lifecycle.ChildEff) : Handled<Lifecycle.ChildMsg> =
                match e with
                | Lifecycle.EmitInit label -> {
                    Invocation = {
                        Kind = "child/call"
                        Args = Some("init:" + label)
                        Destination = Local
                    }
                    Perform = fun _ -> Signal(fun () -> performed.Add("init:" + label))
                  }
                | Lifecycle.EmitCall n -> {
                    Invocation = {
                        Kind = "child/call"
                        Args = Some(sprintf "call:%d" n)
                        Destination = Local
                    }
                    Perform = fun _ -> Signal(fun () -> performed.Add(sprintf "call:%d" n))
                  }

            let manifest = {
                Id = "c"
                Kinds = [ Lifecycle.callKind ]
                Uses = []
            }

            let reg =
                if withBody then
                    ChildRegistration.eraseEffects manifest handle (Lifecycle.makeChild ignore ignore false)
                else
                    ChildRegistration.manifestOnly manifest

            let comp =
                Composition.create {
                    Cases = Lifecycle.hostCases
                    Registrations = [ reg ]
                    Get = fun (m: Lifecycle.HostModel) -> m.Children
                    Set = fun s (m: Lifecycle.HostModel) -> { m with Children = s }
                    Flags = fun m _ -> m.Banner
                    Admit = fun m id -> m.Allowed.Contains id
                    OnUninitialised = policy
                    OnInitFailed = fun _ _ -> []
                }

            let hostComp
                : Component<
                      unit,
                      Lifecycle.HostModel,
                      Lifecycle.HostMsg,
                      Lifecycle.HostEffect,
                      Lifecycle.HostResource,
                      int
                   > = {
                Init =
                    fun () ->
                        {
                            Banner = "flag-1"
                            LastNote = ""
                            Allowed = set [ "c" ]
                            FailedNotices = []
                            Children = ChildrenState.empty
                        },
                        []
                Update =
                    fun stamp msg model ->
                        match msg with
                        | Lifecycle.Open id -> Composition.initChild comp id model
                        | Lifecycle.ChildMsg target -> Composition.deliver comp stamp target model
                        | _ -> model, []
                Resources = fun _ -> Map.empty
                View = fun _ -> 0
            }

            let own =
                Interpreter.create [] (fun _ -> invalidOp "no host effects") (fun _ _ -> invalidOp "no resources")

            let rt =
                Runtime(hostComp, Composition.interpreter comp own, Host.create (fun () -> 1L) 1UL ignore, ())

            rt.Start()
            comp, rt, performed

        // InitialiseAndDeliver with body present: initialises and delivers in one step.
        let comp1, rt1, perf1 = makeHost InitialiseAndDeliver true

        rt1.Dispatch(Lifecycle.ChildMsg(Composition.toChild "c" (box (Lifecycle.Add 5))), User "u")
        |> ignore

        expect "auto-init: ready" (ChildrenState.isReady "c" rt1.Model.Children)
        expect "auto-init: total = 5" (Composition.view comp1 "c" rt1.Model |> Option.map _.Total = Some 5)
        expect "auto-init: init then update effects ran" (List.ofSeq perf1 = [ "init:flag-1"; "call:5" ])

        // Refuse policy: refuses whole while uninitialised, succeeds after explicit Open.
        let comp2, rt2, perf2 = makeHost Refuse true

        rt2.Dispatch(Lifecycle.ChildMsg(Composition.toChild "c" (box (Lifecycle.Add 5))), User "u")
        |> ignore

        expect "refuse policy: uninitialised refused" (rt2.Refusals.Length = 1)
        expect "refuse policy: stays uninitialised" (Composition.status comp2 "c" rt2.Model = Uninitialised)
        expect "refuse policy: nothing performed" (perf2.Count = 0)
        rt2.Dispatch(Lifecycle.Open "c", User "u") |> ignore

        rt2.Dispatch(Lifecycle.ChildMsg(Composition.toChild "c" (box (Lifecycle.Add 5))), User "u")
        |> ignore

        expect
            "refuse policy: explicit open then deliver works"
            (Composition.view comp2 "c" rt2.Model |> Option.map _.Total = Some 5)

        // InitialiseAndDeliver without body present: refused.
        let comp3, rt3, perf3 = makeHost InitialiseAndDeliver false

        rt3.Dispatch(Lifecycle.ChildMsg(Composition.toChild "c" (box (Lifecycle.Add 5))), User "u")
        |> ignore

        expect "manifest-only without body refused" (rt3.Refusals.Length = 1)
        expect "manifest-only stays uninitialised" (Composition.status comp3 "c" rt3.Model = Uninitialised)
        expect "manifest-only performs nothing" (perf3.Count = 0))

    case "law 13: flags are read from the host's model at initialisation, not at start" (fun expect ->
        let handle (_: Lifecycle.ChildEff) : Handled<Lifecycle.ChildMsg> = {
            Invocation = {
                Kind = "child/call"
                Args = None
                Destination = Local
            }
            Perform = fun _ -> Signal ignore
        }

        let comp =
            Composition.create {
                Cases = Lifecycle.hostCases
                Registrations = [
                    ChildRegistration.eraseEffects
                        {
                            Id = "explicit"
                            Kinds = [ Lifecycle.callKind ]
                            Uses = []
                        }
                        handle
                        (Lifecycle.makeChild ignore ignore false)
                    ChildRegistration.eraseEffects
                        {
                            Id = "lazy"
                            Kinds = [ Lifecycle.callKind ]
                            Uses = []
                        }
                        handle
                        (Lifecycle.makeChild ignore ignore false)
                ]
                Get = fun (m: Lifecycle.HostModel) -> m.Children
                Set = fun s (m: Lifecycle.HostModel) -> { m with Children = s }
                Flags = fun m _ -> m.Banner
                Admit = fun _ _ -> true
                OnUninitialised = InitialiseAndDeliver
                OnInitFailed = fun _ _ -> []
            }

        let hostComp
            : Component<unit, Lifecycle.HostModel, Lifecycle.HostMsg, Lifecycle.HostEffect, Lifecycle.HostResource, int> = {
            Init =
                fun () ->
                    {
                        Banner = "at-start"
                        LastNote = ""
                        Allowed = Set.empty
                        FailedNotices = []
                        Children = ChildrenState.empty
                    },
                    []
            Update =
                fun stamp msg model ->
                    match msg with
                    | Lifecycle.SetBanner b -> { model with Banner = b }, []
                    | Lifecycle.Open id -> Composition.initChild comp id model
                    | Lifecycle.ChildMsg target -> Composition.deliver comp stamp target model
                    | _ -> model, []
            Resources = fun _ -> Map.empty
            View = fun _ -> 0
        }

        let own =
            Interpreter.create [] (fun _ -> invalidOp "no host effects") (fun _ _ -> invalidOp "no resources")

        let rt =
            Runtime(hostComp, Composition.interpreter comp own, Host.create (fun () -> 1L) 1UL ignore, ())

        rt.Start()

        rt.Dispatch(Lifecycle.SetBanner "at-explicit-init", User "u") |> ignore
        rt.Dispatch(Lifecycle.Open "explicit", User "u") |> ignore

        rt.Dispatch(Lifecycle.SetBanner "at-lazy-init", User "u") |> ignore

        rt.Dispatch(Lifecycle.ChildMsg(Composition.toChild "lazy" (box (Lifecycle.Add 2))), User "u")
        |> ignore

        expect
            "explicit init read current flags"
            (Composition.view comp "explicit" rt.Model |> Option.map _.Banner = Some "at-explicit-init")

        expect
            "lazy init read current flags"
            (Composition.view comp "lazy" rt.Model |> Option.map _.Banner = Some "at-lazy-init"))

    case "law 14: a throwing Init fails its child and the host's step is committed" (fun expect ->
        let handle (_: Lifecycle.ChildEff) : Handled<Lifecycle.ChildMsg> = {
            Invocation = {
                Kind = "child/call"
                Args = None
                Destination = Local
            }
            Perform = fun _ -> Signal ignore
        }

        let comp =
            Composition.create {
                Cases = Lifecycle.hostCases
                Registrations = [
                    ChildRegistration.eraseEffects
                        {
                            Id = "bad"
                            Kinds = [ Lifecycle.callKind ]
                            Uses = []
                        }
                        handle
                        (Lifecycle.makeChild ignore ignore true)
                    ChildRegistration.eraseEffects
                        {
                            Id = "badLazy"
                            Kinds = [ Lifecycle.callKind ]
                            Uses = []
                        }
                        handle
                        (Lifecycle.makeChild ignore ignore true)
                    ChildRegistration.eraseEffects
                        {
                            Id = "good"
                            Kinds = [ Lifecycle.callKind ]
                            Uses = []
                        }
                        handle
                        (Lifecycle.makeChild ignore ignore false)
                ]
                Get = fun (m: Lifecycle.HostModel) -> m.Children
                Set = fun s (m: Lifecycle.HostModel) -> { m with Children = s }
                Flags = fun m _ -> m.Banner
                Admit = fun _ _ -> true
                OnUninitialised = InitialiseAndDeliver
                OnInitFailed =
                    fun id ex -> [
                        Do(Lifecycle.HostEffect.HostInitFailed(id, ex.Message))
                        Then(Lifecycle.InitFailedNotice(id, ex.Message))
                    ]
            }

        let failuresLogged = ResizeArray<string * string>()

        let hostComp
            : Component<unit, Lifecycle.HostModel, Lifecycle.HostMsg, Lifecycle.HostEffect, Lifecycle.HostResource, int> = {
            Init =
                fun () ->
                    {
                        Banner = "ok"
                        LastNote = ""
                        Allowed = Set.empty
                        FailedNotices = []
                        Children = ChildrenState.empty
                    },
                    []
            Update =
                fun stamp msg model ->
                    match msg with
                    | Lifecycle.OpenWithNote(id, note) ->
                        let m' = { model with LastNote = note }
                        Composition.initChild comp id m'
                    | Lifecycle.InitFailedNotice(id, reason) ->
                        {
                            model with
                                FailedNotices = model.FailedNotices @ [ id, reason ]
                        },
                        []
                    | Lifecycle.ChildMsg target -> Composition.deliver comp stamp target model
                    | _ -> model, []
            Resources = fun _ -> Map.empty
            View = fun _ -> 0
        }

        let own =
            Interpreter.create
                [
                    {
                        Id = "host/init-failed"
                        Shape = Shape.Signal
                        Classes = Set.empty
                        Determinism = Set.empty
                        Answers = FirstParty
                        Replies = []
                    }
                ]
                (fun e ->
                    match e with
                    | Lifecycle.HostEffect.HostInitFailed(id, reason) -> {
                        Invocation = {
                            Kind = "host/init-failed"
                            Args = Some id
                            Destination = Local
                        }
                        Perform = fun _ -> Signal(fun () -> failuresLogged.Add(id, reason))
                      }
                    | Lifecycle.HostEffect.ChildEffect _ -> invalidOp "handled by Composition.interpreter")
                (fun _ _ -> invalidOp "no resources")

        let rt =
            Runtime(hostComp, Composition.interpreter comp own, Host.create (fun () -> 1L) 1UL ignore, ())

        rt.Start()

        rt.Dispatch(Lifecycle.OpenWithNote("bad", "navigated"), User "u") |> ignore
        expect "host's own model update committed" (rt.Model.LastNote = "navigated")
        expect "bad child marked Failed" (Composition.status comp "bad" rt.Model = Failed "init boom")
        expect "no runtime step refusal" (rt.Refusals = [])
        expect "OnInitFailed step ran" (List.ofSeq failuresLogged = [ "bad", "init boom" ])
        expect "OnInitFailed follow-up ran" (rt.Model.FailedNotices = [ "bad", "init boom" ])

        // Throwing Init during InitialiseAndDeliver also commits failure rather than crashing host.
        rt.Dispatch(Lifecycle.ChildMsg(Composition.toChild "badLazy" (box (Lifecycle.Add 1))), User "u")
        |> ignore

        expect "lazy bad child marked Failed" (Composition.status comp "badLazy" rt.Model = Failed "init boom")

        expect
            "second OnInitFailed step ran"
            (List.ofSeq failuresLogged = [ "bad", "init boom"; "badLazy", "init boom" ])

        expect
            "second OnInitFailed follow-up ran"
            (rt.Model.FailedNotices = [ "bad", "init boom"; "badLazy", "init boom" ])

        // Sibling child stays unaffected.
        rt.Dispatch(Lifecycle.ChildMsg(Composition.toChild "good" (box (Lifecycle.Add 3))), User "u")
        |> ignore

        expect "sibling good child still runs" (Composition.view comp "good" rt.Model |> Option.map _.Total = Some 3))

    case
        "law 15: a child dropped and re-initialised rejects an answer emitted by its earlier incarnation"
        (fun expect ->
            let callbacks = ResizeArray<int -> unit>()

            let handle (e: Lifecycle.ChildEff) : Handled<Lifecycle.ChildMsg> =
                match e with
                | Lifecycle.EmitInit _ -> {
                    Invocation = {
                        Kind = "child/call"
                        Args = None
                        Destination = Local
                    }
                    Perform = fun _ -> Signal ignore
                  }
                | Lifecycle.EmitCall _ -> {
                    Invocation = {
                        Kind = "child/call"
                        Args = None
                        Destination = Local
                    }
                    Perform =
                        fun _ -> Reply(fun deliver -> callbacks.Add(fun n -> deliver "answer" (Lifecycle.Answered n)))
                  }

            let comp =
                Composition.create {
                    Cases = Lifecycle.hostCases
                    Registrations = [
                        ChildRegistration.eraseEffects
                            {
                                Id = "w"
                                Kinds = [ Lifecycle.callKind ]
                                Uses = []
                            }
                            handle
                            (Lifecycle.makeChild ignore ignore false)
                        ChildRegistration.eraseEffects
                            {
                                Id = "other"
                                Kinds = [ Lifecycle.callKind ]
                                Uses = []
                            }
                            handle
                            (Lifecycle.makeChild ignore ignore false)
                    ]
                    Get = fun (m: Lifecycle.HostModel) -> m.Children
                    Set = fun s (m: Lifecycle.HostModel) -> { m with Children = s }
                    Flags = fun m _ -> m.Banner
                    Admit = fun _ _ -> true
                    OnUninitialised = InitialiseAndDeliver
                    OnInitFailed = fun _ _ -> []
                }

            let hostComp
                : Component<
                      unit,
                      Lifecycle.HostModel,
                      Lifecycle.HostMsg,
                      Lifecycle.HostEffect,
                      Lifecycle.HostResource,
                      int
                   > = {
                Init =
                    fun () ->
                        {
                            Banner = "v1"
                            LastNote = ""
                            Allowed = Set.empty
                            FailedNotices = []
                            Children = ChildrenState.empty
                        },
                        []
                Update =
                    fun stamp msg model ->
                        match msg with
                        | Lifecycle.Open id -> Composition.initChild comp id model
                        | Lifecycle.Drop id -> Composition.drop comp id model, []
                        | Lifecycle.ResetAll -> Composition.reset comp model, []
                        | Lifecycle.ChildMsg target -> Composition.deliver comp stamp target model
                        | _ -> model, []
                Resources = fun _ -> Map.empty
                View = fun _ -> 0
            }

            let own =
                Interpreter.create [] (fun _ -> invalidOp "no host effects") (fun _ _ -> invalidOp "no resources")

            let rt =
                Runtime(hostComp, Composition.interpreter comp own, Host.create (fun () -> 1L) 1UL ignore, ())

            rt.Start()

            rt.Dispatch(Lifecycle.Open "w", User "u") |> ignore
            expect "incarnation 1" (Composition.incarnation comp "w" rt.Model = 1)

            rt.Dispatch(Lifecycle.ChildMsg(Composition.toChild "w" (box (Lifecycle.Add 5))), User "u")
            |> ignore

            rt.Dispatch(Lifecycle.ChildMsg(Composition.toChild "w" (box (Lifecycle.Add 2))), User "u")
            |> ignore

            expect "two callbacks captured" (callbacks.Count = 2)

            // Drop w: model cleared, body kept, incarnation counter preserved at 1.
            rt.Dispatch(Lifecycle.Drop "w", User "u") |> ignore
            expect "dropped child is Uninitialised" (Composition.status comp "w" rt.Model = Uninitialised)
            expect "incarnation counter stays 1 across drop" (Composition.incarnation comp "w" rt.Model = 1)

            // First stale callback arrives while w is dropped: refused, and must NOT re-initialise w.
            callbacks.[0] 100
            expect "stale reply while dropped refused" (rt.Refusals.Length = 1)
            expect "dropped child was not re-initialised" (Composition.status comp "w" rt.Model = Uninitialised)

            // Re-initialise w: becomes incarnation 2.
            rt.Dispatch(Lifecycle.Open "w", User "u") |> ignore
            expect "re-initialised child is incarnation 2" (Composition.incarnation comp "w" rt.Model = 2)
            expect "fresh model starts at 0" (Composition.view comp "w" rt.Model |> Option.map _.Total = Some 0)

            // Second stale callback from incarnation 1 arrives now that incarnation 2 is live: refused.
            callbacks.[1] 200
            expect "stale reply against incarnation 2 refused" (rt.Refusals.Length = 2)
            expect "incarnation 2 model untouched" (Composition.view comp "w" rt.Model |> Option.map _.Total = Some 0)

            // An effect emitted by incarnation 2 delivers cleanly to incarnation 2.
            rt.Dispatch(Lifecycle.ChildMsg(Composition.toChild "w" (box (Lifecycle.Add 3))), User "u")
            |> ignore

            expect "incarnation 2 callback captured" (callbacks.Count = 3)
            callbacks.[2] 4

            expect
                "incarnation 2 received its own reply"
                (Composition.view comp "w" rt.Model |> Option.map _.Total = Some 7)

            // Reset clears all children while preserving incarnation counters.
            rt.Dispatch(Lifecycle.Open "other", User "u") |> ignore
            rt.Dispatch(Lifecycle.ResetAll, User "u") |> ignore
            expect "reset clears w" (Composition.status comp "w" rt.Model = Uninitialised)
            expect "reset clears other" (Composition.status comp "other" rt.Model = Uninitialised)
            rt.Dispatch(Lifecycle.Open "w", User "u") |> ignore
            rt.Dispatch(Lifecycle.Open "other", User "u") |> ignore
            expect "w bumped to incarnation 3" (Composition.incarnation comp "w" rt.Model = 3)
            expect "other bumped to incarnation 2" (Composition.incarnation comp "other" rt.Model = 2))

    case
        "law 16: a message from outside for a child the host does not admit is not delivered and initialises nothing"
        (fun expect ->
            let mutable inits = 0
            let mutable updates = 0

            let handle (_: Lifecycle.ChildEff) : Handled<Lifecycle.ChildMsg> = {
                Invocation = {
                    Kind = "child/call"
                    Args = None
                    Destination = Local
                }
                Perform = fun _ -> Signal ignore
            }

            let comp =
                Composition.create {
                    Cases = Lifecycle.hostCases
                    Registrations = [
                        ChildRegistration.eraseEffects
                            {
                                Id = "guarded"
                                Kinds = [ Lifecycle.callKind ]
                                Uses = []
                            }
                            handle
                            (Lifecycle.makeChild
                                (fun () -> inits <- inits + 1)
                                (fun () -> updates <- updates + 1)
                                false)
                    ]
                    Get = fun (m: Lifecycle.HostModel) -> m.Children
                    Set = fun s (m: Lifecycle.HostModel) -> { m with Children = s }
                    Flags = fun m _ -> m.Banner
                    Admit = fun m id -> m.Allowed.Contains id
                    OnUninitialised = InitialiseAndDeliver
                    OnInitFailed = fun _ _ -> []
                }

            let hostComp
                : Component<
                      unit,
                      Lifecycle.HostModel,
                      Lifecycle.HostMsg,
                      Lifecycle.HostEffect,
                      Lifecycle.HostResource,
                      int
                   > = {
                Init =
                    fun () ->
                        {
                            Banner = "b"
                            LastNote = ""
                            Allowed = Set.empty
                            FailedNotices = []
                            Children = ChildrenState.empty
                        },
                        []
                Update =
                    fun stamp msg model ->
                        match msg with
                        | Lifecycle.Allow id ->
                            {
                                model with
                                    Allowed = Set.add id model.Allowed
                            },
                            []
                        | Lifecycle.Disallow id ->
                            {
                                model with
                                    Allowed = Set.remove id model.Allowed
                            },
                            []
                        | Lifecycle.Open id -> Composition.initChild comp id model
                        | Lifecycle.ChildMsg target -> Composition.deliver comp stamp target model
                        | _ -> model, []
                Resources = fun _ -> Map.empty
                View = fun _ -> 0
            }

            let own =
                Interpreter.create [] (fun _ -> invalidOp "no host effects") (fun _ _ -> invalidOp "no resources")

            let rt =
                Runtime(hostComp, Composition.interpreter comp own, Host.create (fun () -> 1L) 1UL ignore, ())

            rt.Start()

            // External dispatch while not admitted: neither initialises nor delivers.
            rt.Dispatch(Lifecycle.ChildMsg(Composition.toChild "guarded" (box (Lifecycle.Add 10))), User "outside")
            |> ignore

            expect
                "not admitted: status still Uninitialised"
                (Composition.status comp "guarded" rt.Model = Uninitialised)

            expect "not admitted: Init never ran" (inits = 0)
            expect "not admitted: Update never ran" (updates = 0)
            expect "not admitted: no refusal recorded" (rt.Refusals = [])

            // Explicit Open while not admitted also initialises nothing.
            rt.Dispatch(Lifecycle.Open "guarded", User "outside") |> ignore

            expect
                "explicit open while not admitted: still Uninitialised"
                (Composition.status comp "guarded" rt.Model = Uninitialised)

            expect "explicit open while not admitted: Init never ran" (inits = 0)

            // Admit the child, then deliver from outside.
            rt.Dispatch(Lifecycle.Allow "guarded", User "admin") |> ignore

            rt.Dispatch(Lifecycle.ChildMsg(Composition.toChild "guarded" (box (Lifecycle.Add 10))), User "outside")
            |> ignore

            expect "admitted: Init ran once" (inits = 1)
            expect "admitted: Update ran once" (updates = 1)
            expect "admitted: total = 10" (Composition.view comp "guarded" rt.Model |> Option.map _.Total = Some 10)

            // Revoke admission: a further message from outside is not delivered.
            rt.Dispatch(Lifecycle.Disallow "guarded", User "admin") |> ignore

            rt.Dispatch(Lifecycle.ChildMsg(Composition.toChild "guarded" (box (Lifecycle.Add 5))), User "outside")
            |> ignore

            expect "revoked admission: Update did not run again" (updates = 1)

            expect
                "revoked admission: total stayed 10"
                (Composition.view comp "guarded" rt.Model |> Option.map _.Total = Some 10))

    case
        "manifest-only path: a body erased at its concrete site and linked through the table recovers its child's message on both hosts"
        (fun expect ->
            let performed = ResizeArray<string>()

            let loader: ChildLoader<string, Linked.Model> =
                fun id reply ->
                    match id with
                    | "plain" -> reply (Ok(Linked.body performed id 1))
                    | _ -> reply (Ok(Linked.twinBody performed id))

            let comp =
                Linked.compose InitialiseAndDeliver [
                    ChildRegistration.manifestOnly (Linked.manifest "plain")
                    ChildRegistration.manifestOnly (Linked.manifest "twin")
                ]

            let linking = Linked.link (ChildTable()) comp
            let rt = Linked.run linking loader
            rt.Dispatch(Linked.Open "plain", User "u") |> ignore
            rt.Dispatch(Linked.Open "twin", User "u") |> ignore
            expect "both linked" (rt.Model.Answers = [ Loaded "plain"; Loaded "twin" ])

            expect
                "both initialised from the host's flags"
                (Linking.view linking "plain" rt.Model |> Option.map _.Flag = Some "flag-plain")

            rt.Dispatch(Linked.send "plain" (box (Linked.Msg.Add 3)), User "u") |> ignore
            rt.Dispatch(Linked.send "twin" (box (Linked.Twin.Add 4)), User "u") |> ignore
            expect "plain recovered its own message" (Linked.total linking "plain" rt.Model = Some 3)
            expect "twin recovered its own message" (Linked.total linking "twin" rt.Model = Some 4)
            expect "both children's effects performed" (List.ofSeq performed = [ "plain:3"; "twin:4" ])
            expect "nothing refused yet" (rt.Refusals = [])

            rt.Dispatch(Linked.send "plain" (box (Linked.Twin.Add 100)), User "u") |> ignore
            rt.Dispatch(Linked.send "twin" (box (Linked.Msg.Add 100)), User "u") |> ignore
            expect "a message of the same shape and another type is refused, each time" (rt.Refusals.Length = 2)
            expect "plain unchanged" (Linked.total linking "plain" rt.Model = Some 3)
            expect "twin unchanged" (Linked.total linking "twin" rt.Model = Some 4))

    case
        "law 8: a second body for a linked id is refused, the refusal is a message, and the running child is unchanged"
        (fun expect ->
            let performed = ResizeArray<string>()

            let held =
                ResizeArray<string * (Result<ChildBody<string, Linked.Model>, string> -> unit)>()

            let table = ChildTable<string, Linked.Model>()

            let comp =
                Linked.compose InitialiseAndDeliver [
                    ChildRegistration.manifestOnly (Linked.manifest "a")
                    ChildRegistration.eraseEffects (Linked.manifest "r") (Linked.handle performed "r") (Linked.child 1)
                ]

            let linking = Linked.link table comp
            let rt = Linked.run linking (Linked.holding held)
            let first = Linked.send "a" (box (Linked.Msg.Add 5))

            // A message for "a" asks for its body; a second request goes out while the first is in flight.
            rt.Dispatch(first, User "u") |> ignore

            expect
                "a message for an unlinked child asks for its body and is held"
                (Linking.status linking "a" rt.Model = Some(
                    Requested [ Composition.toChild "a" (box (Linked.Msg.Add 5)) ]
                ))

            rt.Dispatch(Linked.Fetch "a", User "u") |> ignore
            expect "two loads in flight" (held.Count = 2)

            // The first answer links its body; the child is initialised and the held message delivered.
            (snd held.[0]) (Ok(Linked.body performed "a" 1))
            expect "linked" (Linking.status linking "a" rt.Model = Some Linked)
            expect "held message delivered" (Linked.total linking "a" rt.Model = Some 5)
            let running = rt.Model.Children

            // The second answer brings another body: the table refuses it, and the refusal is a message.
            (snd held.[1]) (Ok(Linked.body performed "a" 1000))
            expect "the refusal is a message carrying the id" (rt.Model.Answers = [ Loaded "a"; AlreadyLinked "a" ])
            expect "no step was refused" (rt.Refusals = [])
            expect "the running child is unchanged" (rt.Model.Children = running)
            expect "still linked" (Linking.status linking "a" rt.Model = Some Linked)
            rt.Dispatch(Linked.send "a" (box (Linked.Msg.Add 1)), User "u") |> ignore
            expect "the first body still runs the child" (Linked.total linking "a" rt.Model = Some 6)
            expect "the table refuses a second body itself" (not (table.Link("a", Linked.body performed "a" 1000)))

            // Asked again once linked, the performer answers from the table and never calls the loader.
            rt.Dispatch(Linked.Fetch "a", User "u") |> ignore
            expect "loader not called again" (held.Count = 2)
            expect "answered as already linked" (List.last rt.Model.Answers = AlreadyLinked "a")
            expect "the child is unchanged again" (Linked.total linking "a" rt.Model = Some 6)

            // A body given at registration is in the table from the start.
            rt.Dispatch(Linked.Fetch "r", User "u") |> ignore
            expect "a registration body is linked" (Linking.status linking "r" rt.Model = Some Linked)
            expect "a load for it is refused the same way" (List.last rt.Model.Answers = AlreadyLinked "r")
            expect "and the loader is never called for it" (held.Count = 2)
            expect "only the first body's effects ran" (List.ofSeq performed = [ "a:5"; "a:1" ])

            // A table already holding another body under a registration's id is refused at creation.
            let clash = ChildTable<string, Linked.Model>()
            clash.Link("r", Linked.body performed "r" 1000) |> ignore

            let refused =
                try
                    Linked.link clash comp |> ignore
                    false
                with _ ->
                    true

            expect "a table that disagrees with a registration is refused" refused)

    case
        "law 9: a failed load is a message carrying the id and a reason, and the host's other children are unaffected"
        (fun expect ->
            let performed = ResizeArray<string>()
            let mutable attempts = 0

            let loader: ChildLoader<string, Linked.Model> =
                fun id reply ->
                    match id with
                    | "x" ->
                        attempts <- attempts + 1

                        if attempts = 1 then
                            reply (Error "chunk missing")
                        else
                            reply (Ok(Linked.body performed id 1))
                    | "t" -> failwith "loader threw"
                    | _ -> reply (Ok(Linked.body performed id 1))

            let table = ChildTable<string, Linked.Model>()

            let comp =
                Linked.compose InitialiseAndDeliver [
                    ChildRegistration.manifestOnly (Linked.manifest "x")
                    ChildRegistration.manifestOnly (Linked.manifest "y")
                    ChildRegistration.manifestOnly (Linked.manifest "t")
                    ChildRegistration.eraseEffects (Linked.manifest "z") (Linked.handle performed "z") (Linked.child 1)
                ]

            let linking = Linked.link table comp
            let rt = Linked.run linking loader
            rt.Dispatch(Linked.send "y" (box (Linked.Msg.Add 2)), User "u") |> ignore
            rt.Dispatch(Linked.send "z" (box (Linked.Msg.Add 3)), User "u") |> ignore

            let siblings () =
                Linked.total linking "y" rt.Model, Linked.total linking "z" rt.Model

            expect "siblings running" (siblings () = (Some 2, Some 3))
            let before = rt.Model.Children

            rt.Dispatch(Linked.send "x" (box (Linked.Msg.Add 7)), User "u") |> ignore

            expect
                "the failure is a message with the id and the reason"
                (List.last rt.Model.Answers = LoadFailed("x", "chunk missing"))

            expect "no step was refused" (rt.Refusals = [])

            expect
                "x failed to link and its held message is gone"
                (Linking.status linking "x" rt.Model = Some(LinkFailed "chunk missing"))

            expect "x is not initialised" (Composition.status comp "x" rt.Model = Uninitialised)
            expect "nothing was linked for x" (not (table.Contains "x"))
            expect "the other children are unaffected" (rt.Model.Children = before)

            // A loader that throws is a failed load too.
            rt.Dispatch(Linked.Open "t", User "u") |> ignore
            expect "a throwing loader is a failed load" (List.last rt.Model.Answers = LoadFailed("t", "loader threw"))
            expect "t failed to link" (Linking.status linking "t" rt.Model = Some(LinkFailed "loader threw"))
            expect "still nothing refused" (rt.Refusals = [])

            // The next demand for x asks again.
            rt.Dispatch(Linked.send "x" (box (Linked.Msg.Add 4)), User "u") |> ignore
            expect "asked again on the next demand" (attempts = 2)
            expect "linked and delivered" (Linked.total linking "x" rt.Model = Some 4)
            expect "the siblings still as they were" (siblings () = (Some 2, Some 3))

            expect
                "each child's effects ran, and none of the failed load's"
                (List.ofSeq performed = [ "y:2"; "z:3"; "x:4" ]))

    case "law 10: the same messages against the same table give the same models and the same effects" (fun expect ->
        let performed = ResizeArray<string>()

        let held =
            ResizeArray<string * (Result<ChildBody<string, Linked.Model>, string> -> unit)>()

        let table = ChildTable<string, Linked.Model>()

        let comp =
            Linked.compose InitialiseAndDeliver [
                ChildRegistration.manifestOnly (Linked.manifest "p")
                ChildRegistration.manifestOnly (Linked.manifest "q")
                ChildRegistration.eraseEffects (Linked.manifest "r") (Linked.handle performed "r") (Linked.child 1)
            ]

        let linking = Linked.link table comp
        let host = Linked.host linking

        let recorded =
            ResizeArray<Stamp * Linked.HostMsg * (Linked.HostModel * Step<Linked.HostMsg, Linked.HostEffect> list)>()

        let recording = {
            host with
                Update =
                    fun stamp msg model ->
                        let result = host.Update stamp msg model
                        recorded.Add(stamp, msg, result)
                        result
        }

        let rt =
            Runtime(
                recording,
                Linking.interpreter linking (Linked.holding held) Linked.own,
                Host.create (fun () -> 1L) 1UL ignore,
                ()
            )

        rt.Start()
        rt.Dispatch(Linked.send "p" (box (Linked.Msg.Add 1)), User "u") |> ignore
        rt.Dispatch(Linked.send "r" (box (Linked.Msg.Add 2)), User "u") |> ignore
        rt.Dispatch(Linked.Open "q", User "u") |> ignore
        rt.Dispatch(Linked.send "p" (box (Linked.Msg.Add 3)), User "u") |> ignore
        (snd held.[1]) (Ok(Linked.body performed "q" 10))
        (snd held.[0]) (Ok(Linked.body performed "p" 1))
        rt.Dispatch(Linked.send "q" (box (Linked.Msg.Add 5)), User "u") |> ignore
        rt.Dispatch(Linked.Drop "p", User "u") |> ignore
        rt.Dispatch(Linked.send "p" (box (Linked.Msg.Add 7)), User "u") |> ignore
        expect "the run committed every step" (rt.Refusals = [])
        expect "p ran its held messages, then a fresh incarnation" (Linked.total linking "p" rt.Model = Some 7)
        expect "q ran with its own body" (Linked.total linking "q" rt.Model = Some 50)
        expect "the run recorded its updates" (recorded.Count = 9)

        // The recorded messages, at their stamps, through the same update against the same table.
        let replay
            (update:
                Stamp
                    -> Linked.HostMsg
                    -> Linked.HostModel
                    -> Linked.HostModel * Step<Linked.HostMsg, Linked.HostEffect> list)
            =
            recorded
            |> Seq.fold
                (fun (model, same) (stamp, msg, (model', steps)) ->
                    let replayed, replayedSteps = update stamp msg model
                    replayed, same && replayed = model' && replayedSteps = steps)
                (fst (host.Init()), true)

        let final, same = replay host.Update
        expect "every replayed step gives the same model and the same effects" same
        expect "and the same final model" (final = rt.Model)

        // A fresh model against the table that now holds p's body asks for it all the same: update reads a body
        // only for an id its own model says is linked.
        let stamp, msg, (_, steps) = recorded.[0]
        let asked, askedSteps = host.Update stamp msg (fst (host.Init()))

        expect
            "the first step is the same against a filled table"
            (askedSteps = steps && askedSteps = [ Do(Linked.LoadChild "p") ])

        expect
            "and holds the message"
            (Linking.status linking "p" asked = Some(Requested [ Composition.toChild "p" (box (Linked.Msg.Add 1)) ]))

        // The falsifier: the same messages against a table that never held the bodies do not replay.
        let elsewhere = Linked.host (Linked.link (ChildTable()) comp)

        let diverged =
            try
                replay elsewhere.Update |> ignore
                false
            with _ ->
                true

        expect "a replay against another table is refused, not invented" diverged)

    case
        "manifest-only path: messages held while a body loads are delivered in order after Init, a throw among them fails only that child, and Refuse asks for nothing"
        (fun expect ->
            let performed = ResizeArray<string>()

            let held =
                ResizeArray<string * (Result<ChildBody<string, Linked.Model>, string> -> unit)>()

            let comp =
                Linked.compose InitialiseAndDeliver [
                    ChildRegistration.manifestOnly (Linked.manifest "a")
                    ChildRegistration.manifestOnly (Linked.manifest "b")
                ]

            let linking = Linked.link (ChildTable()) comp
            let rt = Linked.run linking (Linked.holding held)
            rt.Dispatch(Linked.send "a" (box (Linked.Msg.Add 1)), User "u") |> ignore
            rt.Dispatch(Linked.send "a" (box (Linked.Msg.Add 2)), User "u") |> ignore
            rt.Dispatch(Linked.Open "a", User "u") |> ignore
            expect "one load for any number of demands" (held.Count = 1)
            (snd held.[0]) (Ok(Linked.body performed "a" 1))
            expect "held messages delivered after Init" (Linked.total linking "a" rt.Model = Some 3)
            expect "in the order they arrived" (List.ofSeq performed = [ "a:1"; "a:2" ])
            expect "at the first incarnation" (Composition.incarnation comp "a" rt.Model = 1)

            rt.Dispatch(Linked.send "b" (box (Linked.Msg.Add 1)), User "u") |> ignore
            rt.Dispatch(Linked.send "b" (box Linked.Msg.Boom), User "u") |> ignore
            rt.Dispatch(Linked.send "b" (box (Linked.Msg.Add 2)), User "u") |> ignore
            (snd held.[1]) (Ok(Linked.body performed "b" 1))
            expect "the link is committed" (Linking.status linking "b" rt.Model = Some Linked)

            expect
                "a throw among the held messages fails that child"
                (Composition.status comp "b" rt.Model = Failed "boom")

            expect "and refuses no step" (rt.Refusals = [])
            expect "none of the failed child's effects ran" (List.ofSeq performed = [ "a:1"; "a:2" ])
            expect "the other child is unaffected" (Linked.total linking "a" rt.Model = Some 3)

            rt.Dispatch(Linked.Drop "b", User "u") |> ignore
            rt.Dispatch(Linked.send "b" (box (Linked.Msg.Add 5)), User "u") |> ignore
            expect "dropped and asked again, it starts from the table" (Linked.total linking "b" rt.Model = Some 5)
            expect "without loading again" (held.Count = 2)

            let refusing =
                Linked.compose Refuse [ ChildRegistration.manifestOnly (Linked.manifest "c") ]

            let strict = Linked.link (ChildTable()) refusing

            let held' =
                ResizeArray<string * (Result<ChildBody<string, Linked.Model>, string> -> unit)>()

            let rt' = Linked.run strict (Linked.holding held')
            rt'.Dispatch(Linked.send "c" (box (Linked.Msg.Add 1)), User "u") |> ignore
            expect "Refuse: a message for an unloaded child is refused" (rt'.Refusals.Length = 1)
            expect "and asks for nothing" (held'.Count = 0 && Linking.status strict "c" rt'.Model = None)
            rt'.Dispatch(Linked.Open "c", User "u") |> ignore
            expect "an explicit open asks for the body" (held'.Count = 1)
            (snd held'.[0]) (Ok(Linked.body performed "c" 1))
            expect "and initialises the child when it is linked" (Linked.total strict "c" rt'.Model = Some 0))
]
