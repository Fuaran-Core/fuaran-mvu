// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 Diametrical Ltd

namespace Fuaran.MVU

open System

/// What a host registers for a child before its code is needed: its id, the effect kinds it owns (each
/// conventionally prefixed with `<Id>/`), and the ids of the host's kinds it is permitted to invoke.
type ChildManifest = {
    Id: string
    Kinds: EffectKind list
    Uses: string list
}

module ChildManifest =

    /// A manifest for a child that owns no kinds of its own and uses only listed host kinds.
    let usingHost (id: string) (uses: string list) : ChildManifest = { Id = id; Kinds = []; Uses = uses }

    /// Whether `kind` is declared by `manifest`, either as one of its own kinds or in `Uses`.
    let permits (kind: string) (manifest: ChildManifest) : bool =
        (manifest.Kinds |> List.exists (fun k -> k.Id = kind))
        || List.contains kind manifest.Uses

/// A loaded child with its model, message, effect and resource types erased. `Update` answers `None` when the
/// boxed message is not of this child's message type.
type ChildBody<'flags, 'view> = {
    Init: 'flags -> obj * Step<obj, obj> list
    Update: Stamp -> obj -> obj -> (obj * Step<obj, obj> list) option
    Resources: obj -> Map<ResourceKey, obj>
    View: obj -> 'view
    Effect: obj -> Handled<obj>
    Resource: ResourceKey -> obj -> Started<obj>
}

module ChildBody =

    /// Map a child body's view type into the host's common view type.
    let mapView (f: 'a -> 'b) (body: ChildBody<'flags, 'a>) : ChildBody<'flags, 'b> = {
        Init = body.Init
        Update = body.Update
        Resources = body.Resources
        View = body.View >> f
        Effect = body.Effect
        Resource = body.Resource
    }

    /// Core erasure helper taking a message recovery function supplied from an inline boundary where the child's
    /// message type is concrete. Demands equality on `'ceffect` and `'cresource` so boxed values keep runtime
    /// equality on both hosts.
    let eraseWith
        (tryMsg: obj -> 'cmsg option)
        (effect: 'ceffect -> Handled<'cmsg>)
        (resource: ResourceKey -> 'cresource -> Started<'cmsg>)
        (comp: Component<'cflags, 'cmodel, 'cmsg, 'ceffect, 'cresource, 'view>)
        : ChildBody<'cflags, 'view> when 'ceffect: equality and 'cresource: equality =
        let boxSteps (steps: Step<'cmsg, 'ceffect> list) : Step<obj, obj> list = Step.mapAll box box steps

        {
            Init =
                fun flags ->
                    let model, steps = comp.Init flags
                    box model, boxSteps steps
            Update =
                fun stamp msgObj modelObj ->
                    match tryMsg msgObj with
                    | Some msg ->
                        let model', steps = comp.Update stamp msg (unbox<'cmodel> modelObj)
                        Some(box model', boxSteps steps)
                    | None -> None
            Resources = fun modelObj -> comp.Resources(unbox<'cmodel> modelObj) |> Map.map (fun _ r -> box r)
            View = fun modelObj -> comp.View(unbox<'cmodel> modelObj)
            Effect = fun effectObj -> effect (unbox<'ceffect> effectObj) |> Handled.mapMsg box
            Resource = fun key resourceObj -> resource key (unbox<'cresource> resourceObj) |> Started.mapMsg box
        }

    /// Erase a typed component with its own effect and resource handlers. Inlined so the message type test sees
    /// `'cmsg` as a concrete type under Fable; every generic caller between this and the concrete type must also
    /// be inlined (DECISIONS.md D37).
    let inline erase
        (effect: 'ceffect -> Handled<'cmsg>)
        (resource: ResourceKey -> 'cresource -> Started<'cmsg>)
        (comp: Component<'cflags, 'cmodel, 'cmsg, 'ceffect, 'cresource, 'view>)
        : ChildBody<'cflags, 'view> when 'ceffect: equality and 'cresource: equality =
        eraseWith
            (fun o ->
                match o with
                | :? 'cmsg as m -> Some m
                | _ -> None)
            effect
            resource
            comp

    /// Erase a typed component that declares effects and no resources (`NoResource`).
    let inline eraseEffects
        (effect: 'ceffect -> Handled<'cmsg>)
        (comp: Component<'cflags, 'cmodel, 'cmsg, 'ceffect, NoResource, 'view>)
        : ChildBody<'cflags, 'view> when 'ceffect: equality =
        eraseWith
            (fun o ->
                match o with
                | :? 'cmsg as m -> Some m
                | _ -> None)
            effect
            (fun _ _ -> invalidOp "the child declares no resources")
            comp

    /// Erase a typed component that performs neither effects (`NoEffect`) nor resources (`NoResource`).
    let inline erasePlain
        (comp: Component<'cflags, 'cmodel, 'cmsg, NoEffect, NoResource, 'view>)
        : ChildBody<'cflags, 'view> =
        eraseWith
            (fun o ->
                match o with
                | :? 'cmsg as m -> Some m
                | _ -> None)
            (fun _ -> invalidOp "the child declares no effects")
            (fun _ _ -> invalidOp "the child declares no resources")
            comp

/// An erased value tagged with the child's id and incarnation: compared as one value so two children or two
/// incarnations with identical payloads never compare equal, even under Fable where boxed generic types ignore
/// their type arguments (DECISIONS.md D37).
type ChildValue = {
    Id: string
    Incarnation: int
    Value: obj
}

/// How a host embeds the erased child cases into its own message, effect and resource types.
type ChildCases<'msg, 'effect, 'resource> = {
    Msg: ChildValue -> 'msg
    TryMsg: 'msg -> ChildValue option
    Effect: ChildValue -> 'effect
    TryEffect: 'effect -> ChildValue option
    Resource: ChildValue -> 'resource
    TryResource: 'resource -> ChildValue option
}

/// What happens when a message arrives for a registered child that is not yet initialised.
type UninitialisedPolicy =
    /// Refuse the whole step (`UpdateThrew` through the runtime).
    | Refuse
    /// Initialise the child from the host's model and then deliver the message, where the body is present.
    | InitialiseAndDeliver

/// A child's lifecycle state inside the host's model.
type ChildStatus =
    | Uninitialised
    | Ready of model: obj
    | Failed of reason: string

/// The recorded state for one child: its latest incarnation number (zero before first initialisation, kept
/// across drops and resets) and its current status.
type ChildSlot = {
    Incarnation: int
    Status: ChildStatus
}

/// The state of all dynamic children held inside the host's model.
type ChildrenState = { Slots: Map<string, ChildSlot> }

module ChildrenState =

    /// An empty children state with no child initialised yet.
    let empty: ChildrenState = { Slots = Map.empty }

    /// The slot of `id`, if it has ever been initialised.
    let trySlot (id: string) (state: ChildrenState) : ChildSlot option = Map.tryFind id state.Slots

    /// The current status of `id` (`Uninitialised` when not yet initialised or dropped).
    let status (id: string) (state: ChildrenState) : ChildStatus =
        match trySlot id state with
        | Some slot -> slot.Status
        | None -> Uninitialised

    /// The latest incarnation number of `id` (zero before first initialisation).
    let incarnation (id: string) (state: ChildrenState) : int =
        match trySlot id state with
        | Some slot -> slot.Incarnation
        | None -> 0

    /// The boxed model of `id`, when ready.
    let model (id: string) (state: ChildrenState) : obj option =
        match status id state with
        | Ready m -> Some m
        | Uninitialised
        | Failed _ -> None

    /// Whether `id` is currently initialised and ready.
    let isReady (id: string) (state: ChildrenState) : bool =
        match status id state with
        | Ready _ -> true
        | Uninitialised
        | Failed _ -> false

    /// Drop `id`'s model while keeping its incarnation counter so any later initialisation receives a new
    /// incarnation and any message for an earlier one is refused.
    let drop (id: string) (state: ChildrenState) : ChildrenState =
        match Map.tryFind id state.Slots with
        | Some slot -> {
            Slots = Map.add id { slot with Status = Uninitialised } state.Slots
          }
        | None -> state

    /// Drop every child's model while keeping each child's incarnation counter.
    let reset (state: ChildrenState) : ChildrenState = {
        Slots = state.Slots |> Map.map (fun _ slot -> { slot with Status = Uninitialised })
    }

/// One registered child in a composition: its manifest, optional body (present at registration, or omitted
/// when a host loads bodies later), and an optional up-call projection turning a child effect into a host step.
type ChildRegistration<'flags, 'msg, 'effect, 'view> = {
    Manifest: ChildManifest
    Body: ChildBody<'flags, 'view> option
    Intercept: obj -> Step<'msg, 'effect> option
}

module ChildRegistration =

    /// Register a child with an already-erased body.
    let ofBody
        (manifest: ChildManifest)
        (body: ChildBody<'flags, 'view>)
        : ChildRegistration<'flags, 'msg, 'effect, 'view> =
        {
            Manifest = manifest
            Body = Some body
            Intercept = fun _ -> None
        }

    /// Register a child by manifest only (no body present yet).
    let manifestOnly (manifest: ChildManifest) : ChildRegistration<'flags, 'msg, 'effect, 'view> = {
        Manifest = manifest
        Body = None
        Intercept = fun _ -> None
    }

    /// Attach an up-call projection turning selected erased child effects into host steps.
    let withIntercept
        (intercept: obj -> Step<'msg, 'effect> option)
        (registration: ChildRegistration<'flags, 'msg, 'effect, 'view>)
        : ChildRegistration<'flags, 'msg, 'effect, 'view> =
        {
            registration with
                Intercept = intercept
        }

    /// Build an up-call projection from a concrete child effect matcher.
    let inline intercept (project: 'ceffect -> Step<'msg, 'effect> option) : obj -> Step<'msg, 'effect> option =
        fun objEff ->
            match objEff with
            | :? 'ceffect as e -> project e
            | _ -> None

    /// Map a registration's child view into the host's view type.
    let mapView
        (f: 'a -> 'b)
        (registration: ChildRegistration<'flags, 'msg, 'effect, 'a>)
        : ChildRegistration<'flags, 'msg, 'effect, 'b> =
        {
            Manifest = registration.Manifest
            Body = registration.Body |> Option.map (ChildBody.mapView f)
            Intercept = registration.Intercept
        }

    /// Erase and register a typed component with its own effect and resource handlers.
    let inline erase
        (manifest: ChildManifest)
        (effect: 'ceffect -> Handled<'cmsg>)
        (resource: ResourceKey -> 'cresource -> Started<'cmsg>)
        (comp: Component<'cflags, 'cmodel, 'cmsg, 'ceffect, 'cresource, 'view>)
        : ChildRegistration<'cflags, 'msg, 'effect, 'view> when 'ceffect: equality and 'cresource: equality =
        ofBody manifest (ChildBody.erase effect resource comp)

    /// Erase and register a typed component with its own effect handler and no resources.
    let inline eraseEffects
        (manifest: ChildManifest)
        (effect: 'ceffect -> Handled<'cmsg>)
        (comp: Component<'cflags, 'cmodel, 'cmsg, 'ceffect, NoResource, 'view>)
        : ChildRegistration<'cflags, 'msg, 'effect, 'view> when 'ceffect: equality =
        ofBody manifest (ChildBody.eraseEffects effect comp)

    /// Erase and register a typed component with no effects and no resources.
    let inline erasePlain
        (manifest: ChildManifest)
        (comp: Component<'cflags, 'cmodel, 'cmsg, NoEffect, NoResource, 'view>)
        : ChildRegistration<'cflags, 'msg, 'effect, 'view> =
        ofBody manifest (ChildBody.erasePlain comp)

    /// Erase and register a typed component using the host's effect and resource handlers.
    let inline usingHost
        (id: string)
        (uses: string list)
        (hostEffect: 'heffect -> Handled<'cmsg>)
        (hostResource: ResourceKey -> 'hresource -> Started<'cmsg>)
        (comp: Component<'cflags, 'cmodel, 'cmsg, 'heffect, 'hresource, 'view>)
        : ChildRegistration<'cflags, 'msg, 'effect, 'view> when 'heffect: equality and 'hresource: equality =
        ofBody (ChildManifest.usingHost id uses) (ChildBody.erase hostEffect hostResource comp)

    /// Erase and register a typed component using the host's effect handler and no resources.
    let inline usingHostEffects
        (id: string)
        (uses: string list)
        (hostEffect: 'heffect -> Handled<'cmsg>)
        (comp: Component<'cflags, 'cmodel, 'cmsg, 'heffect, NoResource, 'view>)
        : ChildRegistration<'cflags, 'msg, 'effect, 'view> when 'heffect: equality =
        ofBody (ChildManifest.usingHost id uses) (ChildBody.eraseEffects hostEffect comp)

/// How a host wires a set of erased children into its own component and interpreter.
type CompositionConfig<'flags, 'model, 'msg, 'effect, 'resource, 'view> = {
    Cases: ChildCases<'msg, 'effect, 'resource>
    Registrations: ChildRegistration<'flags, 'msg, 'effect, 'view> list
    Get: 'model -> ChildrenState
    Set: ChildrenState -> 'model -> 'model
    Flags: 'model -> string -> 'flags
    Admit: 'model -> string -> bool
    OnUninitialised: UninitialisedPolicy
    OnInitFailed: string -> exn -> Step<'msg, 'effect> list
}

/// A validated child composition indexed by child id.
type Composition<'flags, 'model, 'msg, 'effect, 'resource, 'view> = {
    Config: CompositionConfig<'flags, 'model, 'msg, 'effect, 'resource, 'view>
    ById: Map<string, ChildRegistration<'flags, 'msg, 'effect, 'view>>
    Kinds: EffectKind list
}

/// A message pinned to an incarnation of a child that is not the live one: the child was dropped, or re-initialised
/// under a newer incarnation, after the effect that carries the message was started. The refusal is the runtime working
/// as designed, so a host may report it as stale rather than as an error. It is the exception `update` throws, and so
/// the one a `UpdateThrew` refusal carries.
exception StaleIncarnation of childId: string * incarnation: int with
    override this.Message =
        sprintf "stale or inactive incarnation %d for child %s" this.incarnation this.childId

module Composition =

    /// Build a composition from `config`, refusing empty or repeated child ids.
    let create
        (config: CompositionConfig<'flags, 'model, 'msg, 'effect, 'resource, 'view>)
        : Composition<'flags, 'model, 'msg, 'effect, 'resource, 'view> =
        let byId =
            config.Registrations
            |> List.fold
                (fun acc reg ->
                    let id = reg.Manifest.Id

                    if String.IsNullOrWhiteSpace id then
                        invalidArg "config" "a registered child must carry a non-empty id"

                    if Map.containsKey id acc then
                        invalidArg "config" (sprintf "duplicate registered child id: %s" id)

                    Map.add id reg acc)
                Map.empty

        let kinds = config.Registrations |> List.collect (fun reg -> reg.Manifest.Kinds)

        {
            Config = config
            ById = byId
            Kinds = kinds
        }

    /// Construct an external/unpinned target addressing the child's current incarnation (or initialising it when
    /// the host chose `InitialiseAndDeliver`).
    let toChild (id: string) (payload: obj) : ChildValue = {
        Id = id
        Incarnation = 0
        Value = payload
    }

    /// Construct a target pinned to one incarnation of child `id`.
    let toIncarnation (id: string) (incarnation: int) (payload: obj) : ChildValue = {
        Id = id
        Incarnation = incarnation
        Value = payload
    }

    /// Every kind the host and the registered children's manifests declare.
    let kinds
        (hostKinds: EffectKind list)
        (comp: Composition<'flags, 'model, 'msg, 'effect, 'resource, 'view>)
        : EffectKind list =
        hostKinds @ comp.Kinds

    let internal freshUnregistered (knownKindIds: Set<string>) (candidate: string) : string =
        let mutable name = candidate

        while knownKindIds.Contains name do
            name <- name + "!"

        name

    /// `template`, or a local invocation with no arguments, under `kindName`.
    let private invocationUnder (kindName: string) (template: Invocation option) : Invocation =
        match template with
        | Some i -> { i with Kind = kindName }
        | None -> {
            Kind = kindName
            Args = None
            Destination = Local
          }

    /// The unregistered name a child's invocation of `kindId` outside its manifest is refused under.
    let private outsideManifest (knownKindIds: Set<string>) (kindId: string) (childId: string) : string =
        if knownKindIds.Contains kindId then
            sprintf "%s (outside %s manifest)" kindId childId
        else
            kindId
        |> freshUnregistered knownKindIds

    /// An effect handed over under `kindName`, a kind no interpreter registers, so the runtime refuses the whole
    /// step (`Refusal.Unregistered`) and performs nothing.
    let internal rejected (kindName: string) (template: Invocation option) : Handled<'msg> = {
        Invocation = invocationUnder kindName template
        Perform = fun _ -> Signal ignore
    }

    /// A resource described under `kindName`, a kind no interpreter registers, so the runtime refuses the whole step
    /// that would start it (`Refusal.Unregistered`) and starts nothing.
    let internal rejectedStart (kindName: string) (template: Invocation option) : Started<'msg> = {
        Invocation = invocationUnder kindName template
        Start = fun _ -> invalidOp (sprintf "a resource under the unregistered kind %s is never started" kindName)
    }

    let internal liftChildSteps
        (reg: ChildRegistration<'flags, 'msg, 'effect, 'view>)
        (incarnation: int)
        (cases: ChildCases<'msg, 'effect, 'resource>)
        (steps: Step<obj, obj> list)
        : Step<'msg, 'effect> list =
        steps
        |> List.map (fun step ->
            match step with
            | Then msgObj ->
                Then(
                    cases.Msg {
                        Id = reg.Manifest.Id
                        Incarnation = incarnation
                        Value = msgObj
                    }
                )
            | Do effObj ->
                match reg.Intercept effObj with
                | Some hostStep -> hostStep
                | None ->
                    Do(
                        cases.Effect {
                            Id = reg.Manifest.Id
                            Incarnation = incarnation
                            Value = effObj
                        }
                    ))

    let internal runInit
        (comp: Composition<'flags, 'model, 'msg, 'effect, 'resource, 'view>)
        (reg: ChildRegistration<'flags, 'msg, 'effect, 'view>)
        (body: ChildBody<'flags, 'view>)
        (model: 'model)
        : 'model * Step<'msg, 'effect> list * int option =
        let id = reg.Manifest.Id
        let state = comp.Config.Get model
        let inc = ChildrenState.incarnation id state + 1
        let flags = comp.Config.Flags model id

        try
            let childModel, childSteps = body.Init flags

            let slot = {
                Incarnation = inc
                Status = Ready childModel
            }

            let state' = { Slots = Map.add id slot state.Slots }
            let model' = comp.Config.Set state' model
            let steps = liftChildSteps reg inc comp.Config.Cases childSteps
            model', steps, Some inc
        with ex ->
            let slot = {
                Incarnation = inc
                Status = Failed ex.Message
            }

            let state' = { Slots = Map.add id slot state.Slots }
            let model' = comp.Config.Set state' model
            let steps = comp.Config.OnInitFailed id ex
            model', steps, None

    let internal deliverToReady
        (comp: Composition<'flags, 'model, 'msg, 'effect, 'resource, 'view>)
        (reg: ChildRegistration<'flags, 'msg, 'effect, 'view>)
        (body: ChildBody<'flags, 'view>)
        (stamp: Stamp)
        (incarnation: int)
        (payload: obj)
        (childModel: obj)
        (model: 'model)
        : 'model * Step<'msg, 'effect> list =
        let id = reg.Manifest.Id

        match body.Update (Stamp.forChild id stamp) payload childModel with
        | None -> invalidOp (sprintf "mis-addressed message for child %s" id)
        | Some(childModel', childSteps) ->
            let state = comp.Config.Get model

            let slot = {
                Incarnation = incarnation
                Status = Ready childModel'
            }

            let state' = { Slots = Map.add id slot state.Slots }
            let model' = comp.Config.Set state' model
            model', liftChildSteps reg incarnation comp.Config.Cases childSteps

    /// Initialise child `id` using flags read from `model`, when `id` is admitted and its body is present.
    /// A throwing `Init` marks the child `Failed` and returns `OnInitFailed` steps without failing the host's step.
    let initChild
        (comp: Composition<'flags, 'model, 'msg, 'effect, 'resource, 'view>)
        (id: string)
        (model: 'model)
        : 'model * Step<'msg, 'effect> list =
        match Map.tryFind id comp.ById with
        | None -> invalidOp (sprintf "unknown child: %s" id)
        | Some reg ->
            if not (comp.Config.Admit model id) then
                model, []
            else
                match reg.Body with
                | None -> model, []
                | Some body ->
                    let model', steps, _ = runInit comp reg body model
                    model', steps

    /// `deliver` with the body read through `resolve`, and `absent` deciding what an admitted message for an
    /// uninitialised child does when the host chose `InitialiseAndDeliver` and `resolve` finds no body.
    let internal deliverWith
        (resolve: ChildRegistration<'flags, 'msg, 'effect, 'view> -> 'model -> ChildBody<'flags, 'view> option)
        (absent:
            ChildRegistration<'flags, 'msg, 'effect, 'view> -> ChildValue -> 'model -> 'model * Step<'msg, 'effect> list)
        (comp: Composition<'flags, 'model, 'msg, 'effect, 'resource, 'view>)
        (stamp: Stamp)
        (target: ChildValue)
        (model: 'model)
        : 'model * Step<'msg, 'effect> list =
        let id = target.Id

        match Map.tryFind id comp.ById with
        | None -> invalidOp (sprintf "unknown child: %s" id)
        | Some reg ->
            if target.Incarnation < 0 then
                invalidOp (sprintf "invalid incarnation %d for child %s" target.Incarnation id)
            elif target.Incarnation = 0 then
                if not (comp.Config.Admit model id) then
                    model, []
                else
                    match ChildrenState.trySlot id (comp.Config.Get model) with
                    | None
                    | Some { Status = Uninitialised } ->
                        match comp.Config.OnUninitialised with
                        | Refuse -> invalidOp (sprintf "child %s is not initialised" id)
                        | InitialiseAndDeliver ->
                            match resolve reg model with
                            | None -> absent reg target model
                            | Some body ->
                                let model', initSteps, startedInc = runInit comp reg body model

                                match startedInc with
                                | None -> model', initSteps
                                | Some activeInc ->
                                    match ChildrenState.model id (comp.Config.Get model') with
                                    | Some childModel ->
                                        let model'', updateSteps =
                                            deliverToReady comp reg body stamp activeInc target.Value childModel model'

                                        model'', initSteps @ updateSteps
                                    | None -> model', initSteps
                    | Some { Status = Failed _ } -> invalidOp (sprintf "child %s has failed" id)
                    | Some {
                               Incarnation = activeInc
                               Status = Ready childModel
                           } ->
                        match resolve reg model with
                        | None -> invalidOp (sprintf "child %s has no body loaded" id)
                        | Some body -> deliverToReady comp reg body stamp activeInc target.Value childModel model
            else
                match ChildrenState.trySlot id (comp.Config.Get model) with
                | Some {
                           Incarnation = activeInc
                           Status = Ready childModel
                       } when activeInc = target.Incarnation ->
                    match resolve reg model with
                    | None -> invalidOp (sprintf "child %s has no body loaded" id)
                    | Some body -> deliverToReady comp reg body stamp activeInc target.Value childModel model
                | _ -> raise (StaleIncarnation(id, target.Incarnation))

    /// Deliver `target` to child `id` at `stamp`, checking admission, uninitialised policy and incarnation.
    let deliver
        (comp: Composition<'flags, 'model, 'msg, 'effect, 'resource, 'view>)
        (stamp: Stamp)
        (target: ChildValue)
        (model: 'model)
        : 'model * Step<'msg, 'effect> list =
        deliverWith
            (fun reg _ -> reg.Body)
            (fun reg _ _ -> invalidOp (sprintf "child %s has no body loaded" reg.Manifest.Id))
            comp
            stamp
            target
            model

    /// Route a host message through `comp` when `TryMsg` matches; `None` when the message belongs to the host.
    let step
        (comp: Composition<'flags, 'model, 'msg, 'effect, 'resource, 'view>)
        (stamp: Stamp)
        (msg: 'msg)
        (model: 'model)
        : ('model * Step<'msg, 'effect> list) option =
        comp.Config.Cases.TryMsg msg
        |> Option.map (fun target -> deliver comp stamp target model)

    /// Drop one child's model while keeping its body and incarnation counter.
    let drop
        (comp: Composition<'flags, 'model, 'msg, 'effect, 'resource, 'view>)
        (id: string)
        (model: 'model)
        : 'model =
        let state' = ChildrenState.drop id (comp.Config.Get model)
        comp.Config.Set state' model

    /// Drop every child's model while keeping each child's body and incarnation counter.
    let reset (comp: Composition<'flags, 'model, 'msg, 'effect, 'resource, 'view>) (model: 'model) : 'model =
        let state' = ChildrenState.reset (comp.Config.Get model)
        comp.Config.Set state' model

    /// The view of child `id` when ready and its body is present.
    let view
        (comp: Composition<'flags, 'model, 'msg, 'effect, 'resource, 'view>)
        (id: string)
        (model: 'model)
        : 'view option =
        match Map.tryFind id comp.ById, ChildrenState.model id (comp.Config.Get model) with
        | Some { Body = Some body }, Some childModel -> Some(body.View childModel)
        | _ -> None

    /// The lifecycle status of child `id` in `model`.
    let status
        (comp: Composition<'flags, 'model, 'msg, 'effect, 'resource, 'view>)
        (id: string)
        (model: 'model)
        : ChildStatus =
        ChildrenState.status id (comp.Config.Get model)

    /// The latest incarnation number of child `id` in `model`.
    let incarnation
        (comp: Composition<'flags, 'model, 'msg, 'effect, 'resource, 'view>)
        (id: string)
        (model: 'model)
        : int =
        ChildrenState.incarnation id (comp.Config.Get model)

    /// `resources` with a child's body read through `resolve`.
    let internal resourcesWith
        (resolve: ChildRegistration<'flags, 'msg, 'effect, 'view> -> 'model -> ChildBody<'flags, 'view> option)
        (comp: Composition<'flags, 'model, 'msg, 'effect, 'resource, 'view>)
        (live: 'model -> string -> bool)
        (model: 'model)
        : Map<ResourceKey, 'resource> =
        (comp.Config.Get model).Slots
        |> Map.fold
            (fun listed id slot ->
                match slot.Status, Map.tryFind id comp.ById with
                | Ready childModel, Some reg when live model id ->
                    match resolve reg model with
                    | Some body ->
                        body.Resources childModel
                        |> Map.fold
                            (fun listed key value ->
                                Map.add
                                    (ResourceKey.prefix id key)
                                    (comp.Config.Cases.Resource {
                                        Id = id
                                        Incarnation = slot.Incarnation
                                        Value = value
                                    })
                                    listed)
                            listed
                    | None -> listed
                | _ -> listed)
            Map.empty

    /// The resources of every live child whose body was given at registration: each child's own resources, read
    /// from its model, each key prefixed with the child's id (`<id>/<key>`) and each description wrapped with the
    /// child's id and incarnation through `Cases.Resource`. Which children are live is `live`, the host's pure
    /// function of its model; a child that is not live, not initialised or failed lists nothing, so the runtime's
    /// next diff stops everything it held, and its model is kept. A host lists these beside its own resources, and
    /// `interpreter` starts each through the child's own handler. A throw in a child's `Resources` is not caught
    /// here: it follows the runtime's rule for a throwing `Resources` (DECISIONS.md D40).
    let resources
        (comp: Composition<'flags, 'model, 'msg, 'effect, 'resource, 'view>)
        (live: 'model -> string -> bool)
        (model: 'model)
        : Map<ResourceKey, 'resource> =
        resourcesWith (fun reg _ -> reg.Body) comp live model

    /// `interpreter` with a child's body read through `resolve`.
    let internal interpreterWith
        (resolve: ChildRegistration<'flags, 'msg, 'effect, 'view> -> ChildBody<'flags, 'view> option)
        (comp: Composition<'flags, 'model, 'msg, 'effect, 'resource, 'view>)
        (own: Interpreter<'msg, 'effect, 'resource>)
        : Interpreter<'msg, 'effect, 'resource> =
        let allKinds = kinds own.Kinds comp
        let knownKindIds = allKinds |> List.map (fun k -> k.Id) |> Set.ofList

        // A refused child invocation's kind: `<id>:<why>`, under a name no interpreter registers.
        let refusedAs (item: ChildValue) (why: string) =
            freshUnregistered knownKindIds (sprintf "%s:%s" item.Id why)

        // A child's message, addressed to the incarnation that emitted the effect or listed the resource.
        let toChild (item: ChildValue) (cmsgObj: obj) =
            comp.Config.Cases.Msg {
                Id = item.Id
                Incarnation = item.Incarnation
                Value = cmsgObj
            }

        {
            own with
                Kinds = allKinds
                Effect =
                    fun eff ->
                        match comp.Config.Cases.TryEffect eff with
                        | None -> own.Effect eff
                        | Some item ->
                            match Map.tryFind item.Id comp.ById with
                            | None -> rejected (refusedAs item "unregistered") None
                            | Some reg ->
                                match resolve reg with
                                | None -> rejected (refusedAs item "not-loaded") None
                                | Some body ->
                                    let handled = body.Effect item.Value
                                    let kindId = handled.Invocation.Kind

                                    if ChildManifest.permits kindId reg.Manifest then
                                        handled |> Handled.mapMsg (toChild item)
                                    else
                                        rejected (outsideManifest knownKindIds kindId item.Id) (Some handled.Invocation)
                Resource =
                    fun key resource ->
                        match comp.Config.Cases.TryResource resource with
                        | None -> own.Resource key resource
                        | Some item ->
                            match ResourceKey.segments key with
                            | prefix :: childKey when prefix = item.Id ->
                                match Map.tryFind item.Id comp.ById with
                                | None -> rejectedStart (refusedAs item "unregistered") None
                                | Some reg ->
                                    match resolve reg with
                                    | None -> rejectedStart (refusedAs item "not-loaded") None
                                    | Some body ->
                                        let started = body.Resource (ResourceKey childKey) item.Value
                                        let kindId = started.Invocation.Kind

                                        if ChildManifest.permits kindId reg.Manifest then
                                            started |> Started.mapMsg (toChild item)
                                        else
                                            rejectedStart
                                                (outsideManifest knownKindIds kindId item.Id)
                                                (Some started.Invocation)
                            | _ -> rejectedStart (refusedAs item "outside-its-key") None
        }

    /// Wrap the host's interpreter with `comp`'s manifests and child effect and resource routing. Every kind from the
    /// child manifests is added once; an invocation outside the emitting child's manifest is returned under an
    /// unregistered kind so the runtime refuses the whole step (`Refusal.Unregistered`) without performing it. A
    /// child's resource, as `resources` lists it, is started through that child's own handler, found by the key's
    /// first segment and handed the key without it; its events reach the child's incarnation that listed it. One
    /// listed under a key that is not its child's id, for a child not registered or whose body is not present, or of
    /// a kind outside its child's manifest, is refused the same way and nothing starts. The host's own resources go
    /// to its own handler.
    let interpreter
        (comp: Composition<'flags, 'model, 'msg, 'effect, 'resource, 'view>)
        (own: Interpreter<'msg, 'effect, 'resource>)
        : Interpreter<'msg, 'effect, 'resource> =
        interpreterWith (fun reg -> reg.Body) comp own

/// The answer to loading a child's body, as the host receives it: the child's id, and a reason when the load
/// failed. It never carries the body: a body is functions, and a message is a value (DECISIONS.md D38).
type ChildLoad =
    /// The body was linked into the table under the id.
    | Loaded of id: string
    /// No body could be loaded for the id; nothing was linked.
    | LoadFailed of id: string * reason: string
    /// The table already held a body for the id, and keeps it: a second body, if this load produced one, was
    /// refused.
    | AlreadyLinked of id: string

/// Where a child registered by manifest alone stands in the host's model: its body asked for, with the messages
/// held for it until it is linked; linked; or failed to load, with the reason.
type ChildLink =
    | Requested of held: ChildValue list
    | Linked
    | LinkFailed of reason: string

/// The link state of the children registered by manifest alone, held inside the host's model.
type ChildLinks = { Links: Map<string, ChildLink> }

module ChildLinks =

    /// No body asked for yet.
    let empty: ChildLinks = { Links = Map.empty }

    /// The link state of `id`, if its body has ever been asked for or answered.
    let tryFind (id: string) (links: ChildLinks) : ChildLink option = Map.tryFind id links.Links

/// The write-once table of child bodies a host owns: the load kind's performer links a body into it under the
/// child's id, and a second body for an id it holds is refused. Nothing is ever removed or replaced, so the body
/// an id resolves to never changes once linked. Written on the thread the runtime's answers arrive on.
[<Sealed>]
type ChildTable<'flags, 'view>() =
    let mutable bodies: Map<string, ChildBody<'flags, 'view>> = Map.empty

    /// The body linked under `id`.
    member _.TryFind(id: string) : ChildBody<'flags, 'view> option = Map.tryFind id bodies

    /// Whether a body is linked under `id`.
    member _.Contains(id: string) : bool = Map.containsKey id bodies

    /// Link `body` under `id`: `true` when the table held no body for `id`, `false` (and the table unchanged)
    /// when it did.
    member _.Link(id: string, body: ChildBody<'flags, 'view>) : bool =
        if Map.containsKey id bodies then
            false
        else
            bodies <- Map.add id body bodies
            true

/// How a host embeds loading into its own types: the answer as a message, and the request for a child's body as
/// an effect carrying the child's id.
type LoadCases<'msg, 'effect> = {
    Msg: ChildLoad -> 'msg
    TryMsg: 'msg -> ChildLoad option
    Effect: string -> 'effect
    TryEffect: 'effect -> string option
}

/// The host's loader: given a child's id, it hands the child's body, erased at its concrete site, or a reason it
/// could not, to the callback. How the code is fetched is the loader's business.
type ChildLoader<'flags, 'view> = string -> (Result<ChildBody<'flags, 'view>, string> -> unit) -> unit

/// A composition whose children's bodies are read from a write-once table, so a child registered by manifest
/// alone is loaded on demand. Its link state is held in the host's model through `Get` and `Set`.
type Linking<'flags, 'model, 'msg, 'effect, 'resource, 'view> = {
    Composition: Composition<'flags, 'model, 'msg, 'effect, 'resource, 'view>
    Table: ChildTable<'flags, 'view>
    Cases: LoadCases<'msg, 'effect>
    Get: 'model -> ChildLinks
    Set: ChildLinks -> 'model -> 'model
}

module Linking =

    /// The kind that loads a child's body: a call answered by exactly one `ChildLoad`, whose outcome the host's
    /// loader may read from the network. `interpreter` registers it and installs its performer.
    let kind: EffectKind = {
        Id = "fuaran.mvu/load-child"
        Shape = Call
        Classes = Set.empty
        Determinism = Set.singleton Network
        Answers = FirstParty
        Replies = [ "loaded"; "load-failed"; "already-linked" ]
    }

    let private replyKind (load: ChildLoad) : string =
        match load with
        | Loaded _ -> "loaded"
        | LoadFailed _ -> "load-failed"
        | AlreadyLinked _ -> "already-linked"

    /// A linking composition over `comp` and the host's `table`. Every body given at registration is linked into
    /// the table now, so a host whose children are all present at start never loads; a table already holding
    /// another body under a registered id is refused.
    let create
        (cases: LoadCases<'msg, 'effect>)
        (get: 'model -> ChildLinks)
        (set: ChildLinks -> 'model -> 'model)
        (table: ChildTable<'flags, 'view>)
        (comp: Composition<'flags, 'model, 'msg, 'effect, 'resource, 'view>)
        : Linking<'flags, 'model, 'msg, 'effect, 'resource, 'view> =
        for reg in comp.Config.Registrations do
            match reg.Body with
            | Some body when not (table.Link(reg.Manifest.Id, body)) ->
                match table.TryFind reg.Manifest.Id with
                | Some linked when obj.ReferenceEquals(linked, body) -> ()
                | _ ->
                    invalidArg
                        "table"
                        (sprintf
                            "the table holds another body under %s, which is registered with its body"
                            reg.Manifest.Id)
            | _ -> ()

        {
            Composition = comp
            Table = table
            Cases = cases
            Get = get
            Set = set
        }

    let private registration
        (linking: Linking<'flags, 'model, 'msg, 'effect, 'resource, 'view>)
        (id: string)
        : ChildRegistration<'flags, 'msg, 'effect, 'view> =
        match Map.tryFind id linking.Composition.ById with
        | Some reg -> reg
        | None -> invalidOp (sprintf "unknown child: %s" id)

    /// Where child `id`'s body stands in `model`: a body given at registration is `Linked` from the start; a child
    /// registered by manifest alone has no state until its body is first asked for.
    let status
        (linking: Linking<'flags, 'model, 'msg, 'effect, 'resource, 'view>)
        (id: string)
        (model: 'model)
        : ChildLink option =
        match (registration linking id).Body with
        | Some _ -> Some Linked
        | None -> ChildLinks.tryFind id (linking.Get model)

    let private setLink
        (linking: Linking<'flags, 'model, 'msg, 'effect, 'resource, 'view>)
        (id: string)
        (link: ChildLink)
        (model: 'model)
        : 'model =
        linking.Set
            {
                Links = Map.add id link (linking.Get model).Links
            }
            model

    /// The body `update` may read for `reg`: one given at registration, or the table's when the host's model says
    /// the id is linked, and never otherwise, so the same messages against the same table read the same code.
    let private bodyOf
        (linking: Linking<'flags, 'model, 'msg, 'effect, 'resource, 'view>)
        (reg: ChildRegistration<'flags, 'msg, 'effect, 'view>)
        (model: 'model)
        : ChildBody<'flags, 'view> option =
        match reg.Body with
        | Some body -> Some body
        | None ->
            match ChildLinks.tryFind reg.Manifest.Id (linking.Get model) with
            | Some Linked ->
                match linking.Table.TryFind reg.Manifest.Id with
                | Some body -> Some body
                | None ->
                    invalidOp (
                        sprintf
                            "the model says child %s is linked and the table holds no body for it: messages replay only against the table they ran against"
                            reg.Manifest.Id
                    )
            | Some(Requested _)
            | Some(LinkFailed _)
            | None -> None

    /// Ask for `id`'s body, holding `held` for it: one load in flight per id, and asked again after a failure.
    let private request
        (linking: Linking<'flags, 'model, 'msg, 'effect, 'resource, 'view>)
        (id: string)
        (held: ChildValue list)
        (model: 'model)
        : 'model * Step<'msg, 'effect> list =
        match ChildLinks.tryFind id (linking.Get model) with
        | Some(Requested earlier) -> setLink linking id (Requested(earlier @ held)) model, []
        | Some Linked -> invalidOp (sprintf "child %s is linked" id)
        | Some(LinkFailed _)
        | None -> setLink linking id (Requested held) model, [ Do(linking.Cases.Effect id) ]

    /// Initialise child `id` from the host's model, when admitted: from its body when linked, otherwise by asking for
    /// the body and initialising it when the body is linked.
    let initChild
        (linking: Linking<'flags, 'model, 'msg, 'effect, 'resource, 'view>)
        (id: string)
        (model: 'model)
        : 'model * Step<'msg, 'effect> list =
        let comp = linking.Composition
        let reg = registration linking id

        if not (comp.Config.Admit model id) then
            model, []
        else
            match bodyOf linking reg model with
            | Some body ->
                let model', steps, _ = Composition.runInit comp reg body model
                model', steps
            | None -> request linking id [] model

    /// Deliver `target` as `Composition.deliver` does, reading the body through the table. Where the host chose
    /// `InitialiseAndDeliver` and the body is not linked, the message is held and the body asked for; it is
    /// delivered after the child is initialised, when the body is linked.
    let deliver
        (linking: Linking<'flags, 'model, 'msg, 'effect, 'resource, 'view>)
        (stamp: Stamp)
        (target: ChildValue)
        (model: 'model)
        : 'model * Step<'msg, 'effect> list =
        Composition.deliverWith
            (bodyOf linking)
            (fun reg held model -> request linking reg.Manifest.Id [ held ] model)
            linking.Composition
            stamp
            target
            model

    /// Initialise a child whose body was just linked and deliver the messages held for it, in order. Delivering them
    /// is part of starting the child: a throw there, or a held message that is not the child's, fails the child as a
    /// throwing `Init` does, and the host's step commits with the link recorded.
    let private start
        (linking: Linking<'flags, 'model, 'msg, 'effect, 'resource, 'view>)
        (reg: ChildRegistration<'flags, 'msg, 'effect, 'view>)
        (body: ChildBody<'flags, 'view>)
        (stamp: Stamp)
        (held: ChildValue list)
        (model: 'model)
        : 'model * Step<'msg, 'effect> list =
        let comp = linking.Composition
        let id = reg.Manifest.Id

        match Composition.runInit comp reg body model with
        | started, initSteps, Some incarnation ->
            try
                held
                |> List.indexed
                |> List.fold
                    (fun (current, steps) (position, target) ->
                        match ChildrenState.model id (comp.Config.Get current) with
                        | Some childModel ->
                            let next, more =
                                Composition.deliverToReady
                                    comp
                                    reg
                                    body
                                    (Stamp.forChild (sprintf "held/%d" position) stamp)
                                    incarnation
                                    target.Value
                                    childModel
                                    current

                            next, steps @ more
                        | None -> invalidOp (sprintf "child %s is not ready" id))
                    (started, initSteps)
            with ex ->
                let state = comp.Config.Get started

                let failed = {
                    Slots =
                        Map.add
                            id
                            {
                                Incarnation = incarnation
                                Status = Failed ex.Message
                            }
                            state.Slots
                }

                comp.Config.Set failed started, comp.Config.OnInitFailed id ex
        | failed, steps, None -> failed, steps

    /// Receive the answer to a load. `Loaded` and `AlreadyLinked` both say the table holds a body for the id: the
    /// host's model records the id as linked, and a child whose body was asked for is initialised and handed its held
    /// messages. An id already linked is unchanged. `LoadFailed` records the reason and drops the held messages; the
    /// next demand asks again.
    let receive
        (linking: Linking<'flags, 'model, 'msg, 'effect, 'resource, 'view>)
        (stamp: Stamp)
        (load: ChildLoad)
        (model: 'model)
        : 'model * Step<'msg, 'effect> list =
        match load with
        | Loaded id
        | AlreadyLinked id ->
            let reg = registration linking id

            match reg.Body, ChildLinks.tryFind id (linking.Get model) with
            | Some _, _
            | None, Some Linked -> model, []
            | None, link ->
                let linked = setLink linking id Linked model
                // Read now, so an answer replayed against a table that does not hold the body is refused here.
                let body = bodyOf linking reg linked

                match link, body with
                | Some(Requested held), Some body when linking.Composition.Config.Admit linked id ->
                    start linking reg body stamp held linked
                | _ -> linked, []
        | LoadFailed(id, reason) ->
            let reg = registration linking id

            match reg.Body, ChildLinks.tryFind id (linking.Get model) with
            | Some _, _
            | None, Some Linked -> model, []
            | None, _ -> setLink linking id (LinkFailed reason) model, []

    /// Route a host message through `linking`: an answer to a load, or a message for a child; `None` when the message
    /// is the host's own.
    let step
        (linking: Linking<'flags, 'model, 'msg, 'effect, 'resource, 'view>)
        (stamp: Stamp)
        (msg: 'msg)
        (model: 'model)
        : ('model * Step<'msg, 'effect> list) option =
        match linking.Cases.TryMsg msg with
        | Some load -> Some(receive linking stamp load model)
        | None ->
            linking.Composition.Config.Cases.TryMsg msg
            |> Option.map (fun target -> deliver linking stamp target model)

    /// The view of child `id` when it is ready.
    let view
        (linking: Linking<'flags, 'model, 'msg, 'effect, 'resource, 'view>)
        (id: string)
        (model: 'model)
        : 'view option =
        let reg = registration linking id

        match ChildrenState.model id (linking.Composition.Config.Get model) with
        | Some childModel -> bodyOf linking reg model |> Option.map (fun body -> body.View childModel)
        | None -> None

    /// `Composition.resources` with each child's body read as `update` reads it: one given at registration, or the
    /// table's once the host's model says the id is linked. A live child whose body is not linked lists nothing.
    let resources
        (linking: Linking<'flags, 'model, 'msg, 'effect, 'resource, 'view>)
        (live: 'model -> string -> bool)
        (model: 'model)
        : Map<ResourceKey, 'resource> =
        Composition.resourcesWith (bodyOf linking) linking.Composition live model

    /// `Composition.interpreter` with each child's body read from the table, the load kind registered beside the
    /// manifests' kinds, and its performer installed: handed the host's `loader`, it answers from the table when
    /// the table already holds the id, otherwise links the body the loader hands back (`Loaded`, or `AlreadyLinked`
    /// when the table refused it) or reports why there is none (`LoadFailed`, also for a loader that throws). A load
    /// for an id no registration names is refused whole as an unregistered kind.
    let interpreter
        (linking: Linking<'flags, 'model, 'msg, 'effect, 'resource, 'view>)
        (loader: ChildLoader<'flags, 'view>)
        (own: Interpreter<'msg, 'effect, 'resource>)
        : Interpreter<'msg, 'effect, 'resource> =
        let table = linking.Table

        let children =
            Composition.interpreterWith (fun reg -> table.TryFind reg.Manifest.Id) linking.Composition {
                own with
                    Kinds = own.Kinds @ [ kind ]
            }

        let knownKindIds = children.Kinds |> List.map (fun k -> k.Id) |> Set.ofList

        let load (id: string) : Handled<'msg> =
            if not (Map.containsKey id linking.Composition.ById) then
                Composition.rejected
                    (Composition.freshUnregistered knownKindIds (sprintf "%s:%s:unregistered" kind.Id id))
                    None
            else
                {
                    Invocation = {
                        Kind = kind.Id
                        Args = Some id
                        Destination = Local
                    }
                    Perform =
                        fun _ ->
                            Reply(fun deliver ->
                                let answer (load: ChildLoad) =
                                    deliver (replyKind load) (linking.Cases.Msg load)

                                if table.Contains id then
                                    answer (AlreadyLinked id)
                                else
                                    try
                                        loader id (fun result ->
                                            match result with
                                            | Ok body ->
                                                if table.Link(id, body) then
                                                    answer (Loaded id)
                                                else
                                                    answer (AlreadyLinked id)
                                            | Error reason -> answer (LoadFailed(id, reason)))
                                    with ex ->
                                        answer (LoadFailed(id, ex.Message)))
                }

        {
            children with
                Effect =
                    fun eff ->
                        match linking.Cases.TryEffect eff with
                        | Some id -> load id
                        | None -> children.Effect eff
        }
