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

    let private freshUnregistered (knownKindIds: Set<string>) (candidate: string) : string =
        let mutable name = candidate

        while knownKindIds.Contains name do
            name <- name + "!"

        name

    let private liftChildSteps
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

    let private runInit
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

    let private deliverToReady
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

    /// Deliver `target` to child `id` at `stamp`, checking admission, uninitialised policy and incarnation.
    let deliver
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
                            match reg.Body with
                            | None -> invalidOp (sprintf "child %s has no body loaded" id)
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
                        match reg.Body with
                        | None -> invalidOp (sprintf "child %s has no body loaded" id)
                        | Some body -> deliverToReady comp reg body stamp activeInc target.Value childModel model
            else
                match ChildrenState.trySlot id (comp.Config.Get model) with
                | Some {
                           Incarnation = activeInc
                           Status = Ready childModel
                       } when activeInc = target.Incarnation ->
                    match reg.Body with
                    | None -> invalidOp (sprintf "child %s has no body loaded" id)
                    | Some body -> deliverToReady comp reg body stamp activeInc target.Value childModel model
                | _ -> invalidOp (sprintf "stale or inactive incarnation %d for child %s" target.Incarnation id)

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

    /// Wrap the host's interpreter with `comp`'s manifests and child effect routing. Every kind from the child
    /// manifests is added once; an invocation outside the emitting child's manifest is returned under an
    /// unregistered kind so the runtime refuses the whole step (`Refusal.Unregistered`) without performing it.
    let interpreter
        (comp: Composition<'flags, 'model, 'msg, 'effect, 'resource, 'view>)
        (own: Interpreter<'msg, 'effect, 'resource>)
        : Interpreter<'msg, 'effect, 'resource> =
        let allKinds = kinds own.Kinds comp
        let knownKindIds = allKinds |> List.map (fun k -> k.Id) |> Set.ofList

        let reject (kindName: string) (template: Invocation option) : Handled<'msg> =
            let inv =
                match template with
                | Some i -> { i with Kind = kindName }
                | None -> {
                    Kind = kindName
                    Args = None
                    Destination = Local
                  }

            {
                Invocation = inv
                Perform = fun _ -> Signal ignore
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
                            | None ->
                                let kindName = freshUnregistered knownKindIds (sprintf "%s:unregistered" item.Id)
                                reject kindName None
                            | Some reg ->
                                match reg.Body with
                                | None ->
                                    let kindName = freshUnregistered knownKindIds (sprintf "%s:not-loaded" item.Id)
                                    reject kindName None
                                | Some body ->
                                    let handled = body.Effect item.Value
                                    let kindId = handled.Invocation.Kind

                                    if ChildManifest.permits kindId reg.Manifest then
                                        handled
                                        |> Handled.mapMsg (fun cmsgObj ->
                                            comp.Config.Cases.Msg {
                                                Id = item.Id
                                                Incarnation = item.Incarnation
                                                Value = cmsgObj
                                            })
                                    else
                                        let candidate =
                                            if knownKindIds.Contains kindId then
                                                sprintf "%s (outside %s manifest)" kindId item.Id
                                            else
                                                kindId

                                        reject (freshUnregistered knownKindIds candidate) (Some handled.Invocation)
        }
