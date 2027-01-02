// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 Diametrical Ltd

namespace Fuaran.MVU

open Fuaran.Core

/// The decision context this runtime passes to Core's gates (DECISIONS.md D27.3): who is acting, the grant
/// presented if a parked step is being approved, the host's clock as data, and the registry generation the gate
/// stands at. Every field is a value, so a gate that reads it stays total and free of side effects.
type DecisionContext = {
    /// Who is acting: the envelope's author, or a further ceiling or the approver read as itself acting (D43.1).
    Actor: Principal
    /// The grant presented, if any. Its expiry and generation are read here, by the gate every registry carries.
    Grant: Fuaran.MVU.Grant option
    /// The host's clock as the decision reads it.
    At: int64
    /// The gate's registry generation.
    Generation: int
}

/// How a restricted principal's registry is tightened from the host's (DECISIONS.md D27.2). Each restriction is
/// one of Core's two tightening verbs — `restrict` (a subset of the kinds) or `withGate` (a gate added, its decision
/// joined) — so a restricted registry refuses everything the host's refuses, and possibly more.
type Restriction =
    /// Only these kinds: every other kind is unregistered for the principal, and refused.
    | Only of kinds: Set<string>
    /// Every invocation of a kind registered with one of these classes needs approval.
    | ApprovalFor of classes: Set<string>
    /// Every invocation of a kind registered with one of these classes is refused.
    | Refusing of classes: Set<string>
    /// A gate of the host's own, over Core's declaration (the kind as a capability) and its arguments under the
    /// decision context.
    | Gated of PolicyGate<DecisionContext, Capability, (string * string) list>

/// The gate (DECISIONS.md D27): the host's kinds, registered once in Core's capability registry — a kind's classes
/// are fixed there and read from there, never from a call — with the host's own gates; a tightening per principal,
/// from which each restricted principal's registry is derived; the domain's policy over a whole step; and the
/// registry generation. `Gate.decide` is the runtime's `Decide` through Core: the step's invocations through the
/// author's registry, joined with the policy, by Core's guarded decision; a grant presented through Core's guarded
/// approval. The runtime keeps no gate of its own.
type Gate<'effect, 'resource> = {
    /// The kinds the host registered, in registration order.
    Kinds: EffectKind list
    /// The host's registry: every kind as a capability, the grant gate and the host's own gates.
    Host: CapabilityRegistry<DecisionContext>
    /// The tightening of the host's registry for a principal; `[]` for one that acts as the host.
    Restrictions: Principal -> Restriction list
    /// The domain's policy over a whole step, for the principal acting: the author as a step is first decided, the
    /// approver when a grant is presented. Joined with the registries' decisions.
    Policy: Principal -> Proposal<'effect, 'resource> -> PolicyDecision
    /// The registry generation: raised by every rebuild, and a grant minted under another is refused.
    Generation: int
}

module Gate =

    /// The address of a kind's canonical arguments in its capability's signature.
    [<Literal>]
    let ArgsAddress = "args"

    /// The address of an invocation's destination in its capability's signature.
    [<Literal>]
    let DestinationAddress = "destination"

    let private factorOf (source: Fuaran.MVU.DeterminismSource) : DeterminismFactor =
        match source with
        | Clock -> ClockFactor
        | Random -> RandomFactor
        | Network -> NetworkFactor

    /// The capability a kind is registered as (DECISIONS.md D27.2): the kind's id; one optional hole for the
    /// canonical arguments and one required hole for the destination, both any string; the determinism the kind
    /// declares, carried on Core's axis, and the widest host effect, because a kind states its authority in its
    /// classes and Core's host axis is read by nothing here; no result; a placement Core carries and never reads.
    let capabilityOf (kind: EffectKind) : Capability =
        Capability.create
            kind.Id
            {
                Name = kind.Id
                Holes = [
                    {
                        Addr = ArgsAddress
                        Name = ArgsAddress
                        Kind = ValueHole AnyString
                        Required = false
                    }
                    {
                        Addr = DestinationAddress
                        Name = DestinationAddress
                        Kind = ValueHole AnyString
                        Required = true
                    }
                ]
                Effect = {
                    Host = WritesHost
                    Determinism = kind.Determinism |> Set.map factorOf
                }
            }
            Placement.Server
            Returns.Nothing

    /// An invocation's arguments as Core's bindings: its canonical arguments when it has any, and its destination.
    let bindings (invocation: Invocation) : (string * string) list = [
        match invocation.Args with
        | Some args -> yield ArgsAddress, args
        | None -> ()
        yield
            DestinationAddress,
            (match invocation.Destination with
             | Local -> "local"
             | Remote origin -> "remote:" + origin)
    ]

    /// The grant verdict, joined into every decision (DECISIONS.md D27.4): a grant presented is read as data — spent
    /// when the clock has passed its expiry, refused when the registry generation has moved since it was minted.
    /// Neither refusal is lifted by the grant itself: a grant lifts a needs-approval and nothing else. Read once per
    /// step rather than per invocation, so a step with no invocation is held to it too.
    let grantVerdict (ctx: DecisionContext) : PolicyDecision =
        match ctx.Grant with
        | None -> PolicyDecision.Allow
        | Some grant ->
            if grant.ExpiresAt < ctx.At then
                PolicyDecision.deny "the grant has expired"
            elif grant.Generation <> ctx.Generation then
                PolicyDecision.deny "the grant was minted under an earlier registry generation"
            else
                PolicyDecision.Allow

    let private registeredClasses (kind: EffectKind option) : Set<string> =
        kind |> Option.map (fun k -> k.Classes) |> Option.defaultValue Set.empty

    /// The classes a kind was registered with; none for a kind the gate does not hold.
    let classesOf (kinds: EffectKind list) (kind: string) : Set<string> =
        kinds |> List.tryFind (fun k -> k.Id = kind) |> registeredClasses

    /// Whether a kind is registered with one of `classes`, `registered` answering the classes of a kind.
    let private carries (registered: string -> Set<string>) (classes: Set<string>) (kind: string) : bool =
        not (Set.isEmpty (Set.intersect (registered kind) classes))

    /// A gate over a kind's REGISTERED classes: `verdict` when the capability's kind carries one of `classes`,
    /// allow otherwise. The classes are read from the registration, never from the invocation.
    let private classGate
        (registered: string -> Set<string>)
        (name: string)
        (verdict: PolicyDecision)
        (classes: Set<string>)
        : PolicyGate<DecisionContext, Capability, (string * string) list> =
        {
            Policy = name
            Decide =
                fun _ capability _ ->
                    if carries registered classes capability.Id then
                        verdict
                    else
                        PolicyDecision.Allow
        }

    let private build
        (generation: int)
        (kinds: EffectKind list)
        (hostGates: PolicyGate<DecisionContext, Capability, (string * string) list> list)
        (restrictions: Principal -> Restriction list)
        (policy: Principal -> Proposal<'effect, 'resource> -> PolicyDecision)
        : Result<Gate<'effect, 'resource>, string> =
        let registered =
            kinds
            |> List.fold
                (fun registry kind ->
                    registry
                    |> Result.bind (fun r -> CapabilityRegistry.register (capabilityOf kind) r))
                (Ok CapabilityRegistry.empty<DecisionContext>)

        match registered with
        | Error fault -> Error(InvokeError.describe fault)
        | Ok registry ->
            Ok {
                Kinds = kinds
                Host =
                    hostGates
                    |> List.fold (fun r gate -> CapabilityRegistry.withGate gate r) registry
                Restrictions = restrictions
                Policy = policy
                Generation = generation
            }

    /// A gate at generation one: the host's kinds registered (a repeated id is refused, naming it), the grant gate
    /// and the host's own gates on the host's registry, the tightening per principal and the domain's policy.
    let create
        (kinds: EffectKind list)
        (hostGates: PolicyGate<DecisionContext, Capability, (string * string) list> list)
        (restrictions: Principal -> Restriction list)
        (policy: Principal -> Proposal<'effect, 'resource> -> PolicyDecision)
        : Result<Gate<'effect, 'resource>, string> =
        build 1 kinds hostGates restrictions policy

    /// The gate rebuilt — a kind added or removed, a gate or a restriction changed, a hot reload — at the next
    /// generation (DECISIONS.md D27.5), so every grant minted under the previous one is refused.
    let rebuild
        (previous: Gate<'effect, 'resource>)
        (kinds: EffectKind list)
        (hostGates: PolicyGate<DecisionContext, Capability, (string * string) list> list)
        (restrictions: Principal -> Restriction list)
        (policy: Principal -> Proposal<'effect, 'resource> -> PolicyDecision)
        : Result<Gate<'effect, 'resource>, string> =
        build (previous.Generation + 1) kinds hostGates restrictions policy

    /// A policy that allows every step: the registries alone decide.
    let allowAll (_: Principal) (_: Proposal<'effect, 'resource>) : PolicyDecision = PolicyDecision.Allow

    /// The host's registry tightened by each of `restrictions` in order, `registered` answering the classes of a kind.
    let private tighten
        (registered: string -> Set<string>)
        (host: CapabilityRegistry<DecisionContext>)
        (restrictions: Restriction list)
        : CapabilityRegistry<DecisionContext> =
        restrictions
        |> List.fold
            (fun registry restriction ->
                match restriction with
                | Only kinds -> CapabilityRegistry.restrict kinds registry
                | ApprovalFor classes ->
                    CapabilityRegistry.withGate
                        (classGate registered "approval-for-class" PolicyDecision.NeedsApproval classes)
                        registry
                | Refusing classes ->
                    CapabilityRegistry.withGate
                        (classGate
                            registered
                            "refusing-class"
                            (PolicyDecision.deny "the kind's class is refused for this principal")
                            classes)
                        registry
                | Gated g -> CapabilityRegistry.withGate g registry)
            host

    /// The registry a principal acts through (DECISIONS.md D27.2): the host's, tightened by each of the principal's
    /// restrictions in order — `restrict` for `Only`, `withGate` for the rest. Core proves a gate added never lowers
    /// a decision (`with_gate_tightens_in_context`), so no restriction can give a principal what the host refuses.
    let registryOf (gate: Gate<'effect, 'resource>) (principal: Principal) : CapabilityRegistry<DecisionContext> =
        tighten (classesOf gate.Kinds) gate.Host (gate.Restrictions principal)

    /// How many restricted registries a decision function keeps (DECISIONS.md D58).
    [<Literal>]
    let private KeptRegistries = 8

    /// What a decision reads of its gate besides the step: the classes of a kind, and the registry of a principal.
    type private Reading = {
        ClassesOf: string -> Set<string>
        RegistryOf: Principal -> CapabilityRegistry<DecisionContext>
    }

    /// A gate's reading, `registered` answering what `classesOf` does over its kinds, whose `RegistryOf` answers what `registryOf` does (DECISIONS.md D58). The host is asked for the
    /// principal's restrictions every time, so one it changes decides the next step. Only the registry built from the
    /// list it answers is kept, and it is answered again for that same list, by reference: a registry is a function of
    /// the gate and the list, and of no principal. At most `KeptRegistries` are kept, the newest.
    let private readingUnder (registered: string -> Set<string>) (gate: Gate<'effect, 'resource>) : Reading =
        // Replaced whole, never written in place: two threads deciding at once cost a registry built twice, no more.
        let kept = ref List.empty<Restriction list * CapabilityRegistry<DecisionContext>>

        {
            ClassesOf = registered
            RegistryOf =
                fun principal ->
                    match gate.Restrictions principal with
                    | [] -> gate.Host
                    | restrictions ->
                        let held = kept.Value

                        match held |> List.tryFind (fun (from, _) -> obj.ReferenceEquals(from, restrictions)) with
                        | Some(_, registry) -> registry
                        | None ->
                            let registry = tighten registered gate.Host restrictions
                            kept.Value <- (restrictions, registry) :: List.truncate (KeptRegistries - 1) held
                            registry
        }

    /// The kinds of `kinds` the gate's host registry does not hold: what the mount check refuses on.
    let uncovered (gate: Gate<'effect, 'resource>) (kinds: EffectKind list) : string list =
        kinds
        |> List.choose (fun kind ->
            match CapabilityRegistry.tryFind kind.Id gate.Host with
            | Some _ -> None
            | None -> Some kind.Id)

    /// Who is acting on a proposal: its author as it is first decided, the approver when a grant is presented.
    let private acting (proposal: Proposal<'effect, 'resource>) : Principal =
        match proposal.Grant with
        | Some grant -> grant.Approver
        | None -> proposal.Author

    /// A step as Core's state-aware guarded witness sees it (DECISIONS.md D27.3): the operation is the proposal,
    /// whose chain the runtime has already computed and whose plan it has already drawn, so the dry run passes and
    /// applies nothing (the runtime commits), and the effects-of are the step's invocations — each effect's and each
    /// start's kind with its bindings. The surface's decision is the domain's policy for `policyOf` the proposal:
    /// the principal acting on it, or a ceiling principal itself (D43.1).
    let private witness
        (gate: Gate<'effect, 'resource>)
        (policyOf: Proposal<'effect, 'resource> -> Principal)
        : StateAwareGuardedWitness<unit, Proposal<'effect, 'resource>, string> =
        {
            Surface = {
                ReadTools = []
                OpKinds = []
                KindOfOp = fun _ -> "step"
                Patterns = []
                Decide = fun _ proposal -> gate.Policy (policyOf proposal) proposal
                Apply = fun _ () -> Ok()
                Explain = fun reason -> { Message = reason; Alternatives = [] }
            }
            DryRun = fun _ () -> Ok()
            EffectsOf =
                fun proposal () ->
                    Proposal.invocations proposal
                    |> List.map (fun invocation -> invocation.Kind, bindings invocation)
        }

    /// The reading of one decision: it asks for the classes of few kinds, and an index of them all would cost more.
    let private readingOf (gate: Gate<'effect, 'resource>) : Reading =
        readingUnder (classesOf gate.Kinds) gate

    let private contextOf (gate: Gate<'effect, 'resource>) (proposal: Proposal<'effect, 'resource>) : DecisionContext = {
        Actor = proposal.Author
        Grant = proposal.Grant
        At = proposal.At
        Generation = gate.Generation
    }

    /// Core's decision for a step through `principal`'s registry under `ctx`, the surface reading the policy of
    /// `policyOf` the proposal: `decideFor`'s body, and a ceiling's reading as itself acting (D43.1).
    let private decideIn
        (reading: Reading)
        (gate: Gate<'effect, 'resource>)
        (principal: Principal)
        (ctx: DecisionContext)
        (policyOf: Proposal<'effect, 'resource> -> Principal)
        (proposal: Proposal<'effect, 'resource>)
        : PolicyDecision =
        // Core reads the registry once for each invocation, so a step with none is given none to read: an empty one, which
        // would refuse any kind asked of it. The policy, the grant and the staging below are decided all the same.
        let registry =
            if List.isEmpty (Proposal.invocations proposal) then
                CapabilityRegistry.empty<DecisionContext>
            else
                reading.RegistryOf principal

        let witness = witness gate policyOf
        let at = string proposal.At
        let author = Principal.actorId proposal.Author

        // The grant verdict is read once per step, whatever the step invokes, and joined with Core's decision.
        PolicyDecision.join (grantVerdict ctx)
        <| match proposal.Grant with
           | None -> Proposals.decideGuardedIn witness registry ctx author proposal ()
           | Some grant ->
               let staged: Proposals.StagedOp<Proposal<'effect, 'resource>> = {
                   Op = proposal
                   Invocations = witness.EffectsOf proposal ()
               }

               match Proposals.proposeWithId author at grant.Parked None [ staged ] Proposals.Queue.empty with
               | Error _ -> PolicyDecision.deny "the parked step could not be staged for approval"
               | Ok queue ->
                   match
                       Proposals.approveGuardedIn
                           witness
                           registry
                           ctx
                           (Principal.actorId grant.Approver)
                           at
                           grant.Parked
                           queue
                           ()
                   with
                   | Ok _ -> PolicyDecision.Allow
                   | Error(Proposals.StagedApprovalFailure.Refused(Proposals.SelfApproval _)) ->
                       PolicyDecision.deny "the author of a step cannot approve it"
                   | Error(Proposals.StagedApprovalFailure.Refused(Proposals.ApprovalDenied(_, guidance))) ->
                       PolicyDecision.Deny guidance
                   | Error(Proposals.StagedApprovalFailure.Refused(Proposals.OpNoLongerApplies(_, reason))) ->
                       PolicyDecision.deny reason
                   | Error(Proposals.StagedApprovalFailure.Refused(Proposals.UnknownProposal _))
                   | Error(Proposals.StagedApprovalFailure.Refused(Proposals.NotPending _)) ->
                       PolicyDecision.deny "the parked step is not pending"
                   | Error(Proposals.StagedApprovalFailure.StaleEffects _) ->
                       PolicyDecision.deny "the step's invocations moved since it was parked"

    /// `decideFor` under a reading the caller holds.
    let private decideAs
        (reading: Reading)
        (gate: Gate<'effect, 'resource>)
        (principal: Principal)
        (proposal: Proposal<'effect, 'resource>)
        : PolicyDecision =
        decideIn reading gate principal (contextOf gate proposal) acting proposal

    /// Core's decision for a step through `principal`'s registry (DECISIONS.md D27.3). Without a grant it is
    /// `Proposals.decideGuardedIn`: the policy for the author joined with the registry's decision, under the
    /// context, for every invocation of the step — an unregistered kind is a denial, a class gate answers as
    /// registered. With a grant it is `Proposals.approveGuardedIn` over the parked step: Core refuses an approver
    /// who is the author, reads the policy for the approver, presents the grant for exactly each invocation the
    /// step makes — so the registry's needs-approval is lifted for those and nothing else, and a denial is lifted by
    /// none — and the grant gate reads the expiry and the generation from the context.
    let decideFor
        (gate: Gate<'effect, 'resource>)
        (principal: Principal)
        (proposal: Proposal<'effect, 'resource>)
        : PolicyDecision =
        decideAs (readingOf gate) gate principal proposal

    /// A ceiling's decision (DECISIONS.md D43.1): `decideFor` through its registry, joined with the same registry
    /// decided as the ceiling itself acting — the context naming it as `Actor`, the surface reading its own policy.
    /// The first reading keeps every gate that reads who wrote the step; the second holds the step to every rule the
    /// ceiling's own policy and gates set for it acting. The stricter of the two, so never looser than either.
    let private ceilingFor
        (reading: Reading)
        (gate: Gate<'effect, 'resource>)
        (principal: Principal)
        (proposal: Proposal<'effect, 'resource>)
        : PolicyDecision =
        PolicyDecision.join
            (decideAs reading gate principal proposal)
            (decideIn
                reading
                gate
                principal
                {
                    contextOf gate proposal with
                        Actor = principal
                }
                (fun _ -> principal)
                proposal)

    /// The prefix of every denial the approver of a presented grant gives the step (DECISIONS.md D34.1): its own
    /// registry refuses it, or its own restrictions ask approval for it.
    [<Literal>]
    let ApproverCeilingRefuses = "the approver's ceiling refuses the step: "

    /// The whole reason of a denial an `ApprovalBudget` gives (DECISIONS.md D49): the step needs approval, and its
    /// author's steps have been put to a person as often as the host allows. A host or a component tells it from any
    /// other denial by equality.
    [<Literal>]
    let ApprovalBudgetSpent =
        "the approval budget is spent: this principal's steps have been put to a person as often as the host allows"

    /// Whether `approver`'s own restrictions ask approval for any invocation of a step, read with no grant in hand and
    /// the approver as the actor (DECISIONS.md D34.1). Its own are what `Restrictions` returns for it, so an ask from a
    /// gate on `Host` or from the `Policy` is not among them. Each restriction is read alone: joined, a restriction
    /// that refuses an ungranted step would hide the ask of another.
    let private asksOfItself
        (reading: Reading)
        (gate: Gate<'effect, 'resource>)
        (approver: Principal)
        (proposal: Proposal<'effect, 'resource>)
        : bool =
        let ctx = {
            contextOf gate proposal with
                Actor = approver
                Grant = None
        }

        let invocations = Proposal.invocations proposal

        // No restriction asks anything of a step with no invocation, so none is asked for.
        not (List.isEmpty invocations)
        && gate.Restrictions approver
           |> List.exists (fun restriction ->
               match restriction with
               // Neither ever asks: each refuses, or adds nothing.
               | Only _
               | Refusing _ -> false
               | ApprovalFor classes ->
                   invocations
                   |> List.exists (fun invocation -> carries reading.ClassesOf classes invocation.Kind)
               | Gated own ->
                   invocations
                   |> List.exists (fun invocation ->
                       match CapabilityRegistry.tryFind invocation.Kind gate.Host with
                       | Some capability -> (own.Decide ctx capability (bindings invocation)).IsNeedsApproval
                       // An unregistered kind is refused by every registry, grant or none.
                       | None -> false))

    /// A presented grant's approver as one more ceiling (DECISIONS.md D34.1): its registry's decision, and a refusal
    /// where its own restrictions ask approval for the step. Every denial is prefixed `ApproverCeilingRefuses`.
    let private approverFor
        (reading: Reading)
        (gate: Gate<'effect, 'resource>)
        (approver: Principal)
        (proposal: Proposal<'effect, 'resource>)
        : PolicyDecision =
        let own =
            if asksOfItself reading gate approver proposal then
                PolicyDecision.deny "the approver would itself need approval to take it"
            else
                PolicyDecision.Allow

        match PolicyDecision.join (ceilingFor reading gate approver proposal) own with
        | PolicyDecision.Deny guidance ->
            PolicyDecision.Deny {
                guidance with
                    Message = ApproverCeilingRefuses + guidance.Message
            }
        | decision -> decision

    let private toDecision (decision: PolicyDecision) : Decision =
        match decision with
        | PolicyDecision.Allow -> Allow
        | PolicyDecision.NeedsApproval -> NeedsApproval
        | PolicyDecision.Deny guidance -> Deny guidance.Message

    /// `decideUnder` under a reading the caller holds.
    let private decideWith
        (reading: Reading)
        (gate: Gate<'effect, 'resource>)
        (ceilings: Principal list)
        (proposal: Proposal<'effect, 'resource>)
        : Decision =
        let approver =
            proposal.Grant
            |> Option.map (fun grant -> approverFor reading gate grant.Approver proposal)
            |> Option.toList

        decideAs reading gate proposal.Author proposal
        :: (ceilings
            |> List.map (fun principal -> ceilingFor reading gate principal proposal))
        @ approver
        |> PolicyDecision.all
        |> toDecision

    /// The decision for a step under several ceilings (DECISIONS.md D27.10): the author's registry decides, joined
    /// with each further principal's — the stricter of them all, which is how an effect a hosted program lowers to
    /// is decided under the program's author as well as the message's. With a grant presented the approver's
    /// registry is one more ceiling (D34.1): its denial refuses the approval, prefixed `ApproverCeilingRefuses`, and
    /// so does an ask of the approver's own restrictions, because a principal who would need approval for the step
    /// cannot be the one who approves it. Core lifts an ask of the host's gates or of the policy for exactly the
    /// step, as it does the author's. Every principal but the author is read as itself acting too, under its own
    /// policy (D43.1). With no further principal and no grant it is `decide`.
    let decideUnder (gate: Gate<'effect, 'resource>) (ceilings: Principal list) : Decide<'effect, 'resource> =
        fun proposal -> decideWith (readingOf gate) gate ceilings proposal

    /// The runtime's `Decide` through Core: `decideFor` through the author's registry, and with a grant presented
    /// the approver's too. The function it answers keeps the registries it builds (DECISIONS.md D58) and an index of the kinds, so a host applies
    /// it to its gate once and decides every step through what it was given.
    let decide (gate: Gate<'effect, 'resource>) : Decide<'effect, 'resource> =
        // Made at the first question: a gate with no restriction by class never asks it.
        let kinds = lazy (Interpreter.indexKinds gate.Kinds)

        let reading = readingUnder (fun kind -> registeredClasses (kinds.Value kind)) gate

        fun proposal -> decideWith reading gate [] proposal

    /// The mount check (DECISIONS.md D27.7): the host covers every kind the component can ask for — every kind
    /// the interpreter registers is in the gate's host registry — or the mount is refused, naming the kinds it does
    /// not cover. The decision function is handed over only through this check.
    let mount
        (gate: Gate<'effect, 'resource>)
        (interpreter: Interpreter<'msg, 'effect, 'resource>)
        : Result<Decide<'effect, 'resource>, string list> =
        match uncovered gate interpreter.Kinds with
        | [] -> Ok(decide gate)
        | missing -> Error missing

    /// The grant a host mints when `approver` acts on its controls for the parked step `parked`: bound to the
    /// step's request as previewed, spent after `expiresAt`, and to this gate's generation.
    let grant
        (gate: Gate<'effect, 'resource>)
        (parked: ParkedStep<'model, 'msg, 'effect, 'resource>)
        (approver: Principal)
        (expiresAt: int64)
        : Fuaran.MVU.Grant =
        Grant.mint parked.Id parked.Proposal approver expiresAt gate.Generation

/// How often one principal's steps may be put to a person for approval (DECISIONS.md D49). What counts is an ask: a step
/// parked for approval, at the time the step was accepted, whatever became of it. A limit of zero asks or less asks
/// nobody.
[<RequireQualifiedAccess>]
type ApprovalLimit =
    /// At most `asks` in the whole session, every restore of it included.
    | PerSession of asks: int
    /// At most `asks` within any `span` of the host's clock (milliseconds, as `Stamp.At` is): an ask counts until `span`
    /// has passed since it. A span of zero or less never passes, so every ask of the session counts.
    | PerSpan of asks: int * span: int64

/// A session's approval budget (DECISIONS.md D49): the limit the host sets per principal, and the asks counted against
/// it. Past its author's limit, a step that needs approval is denied with `Gate.ApprovalBudgetSpent` instead of parked.
/// A step allowed or denied outright, a preview, and a step refused at `Fuel.Parked` ask nobody and cost nothing. It
/// bounds how often a person is asked, and nothing about whether they read what they approve.
///
/// One budget serves one session. `Attach` puts it on a host. A session restored from its log needs a second step:
/// `Log.restore` puts the session's sink in place of the host's `Record`, so the host counts each `Parked` entry at the
/// store, with `Asked`: those the store already holds, and each one appended.
[<Sealed>]
type ApprovalBudget(limitOf: Principal -> ApprovalLimit option) =
    // Each principal's asks: the sequence number of each step put to a person, and when the step was accepted.
    let mutable asks: Map<Principal, Map<int64, int64>> = Map.empty

    let asksOf (principal: Principal) : Map<int64, int64> =
        asks |> Map.tryFind principal |> Option.defaultValue Map.empty

    let countUnder (limit: ApprovalLimit option) (principal: Principal) (at: int64) : int =
        match limit with
        | Some(ApprovalLimit.PerSpan(_, span)) when span > 0L ->
            asksOf principal |> Map.filter (fun _ asked -> at - asked < span) |> Map.count
        | _ -> asksOf principal |> Map.count

    /// How many asks count against `principal`'s limit when the host's clock reads `at`. For a principal with no limit,
    /// every ask of the session.
    member _.Count(principal: Principal, at: int64) : int =
        countUnder (limitOf principal) principal at

    /// Count one ask: the step of `principal` with this sequence number, accepted at `at`, was parked for approval. A
    /// sequence number already counted for the principal is not counted again.
    member _.Asked(principal: Principal, sequence: int64, at: int64) : unit =
        asks <- asks |> Map.add principal (asksOf principal |> Map.add sequence at)

    /// `inner` under the budget: a step `inner` says needs approval is denied once its author's limit is reached. Every
    /// other answer, and every answer for a step presented with a grant, is `inner`'s. It reads the count and never
    /// moves it, so a preview costs nothing; the count moves when the step is recorded as parked (`Attach`, `Asked`).
    member _.Decide(inner: Decide<'effect, 'resource>) : Decide<'effect, 'resource> =
        fun proposal ->
            match inner proposal with
            | NeedsApproval when proposal.Grant.IsNone ->
                let limit = limitOf proposal.Author

                match limit with
                | Some(ApprovalLimit.PerSession most)
                | Some(ApprovalLimit.PerSpan(most, _)) when countUnder limit proposal.Author proposal.At >= most ->
                    Deny Gate.ApprovalBudgetSpent
                | _ -> NeedsApproval
            | decision -> decision

    /// `host` under the budget: its decision bounded, and each step it records as parked counted before its own `Record`
    /// is called.
    member this.Attach
        (host: Host<'model, 'msg, 'effect, 'resource, 'view>)
        : Host<'model, 'msg, 'effect, 'resource, 'view> =
        {
            host with
                Decide = this.Decide host.Decide
                Record =
                    fun step ->
                        match step.Outcome with
                        | StepOutcome.Parked _ ->
                            this.Asked(StepOf.author step.Of, StepOf.sequence step.Of, StepOf.at step.Of)
                        | _ -> ()

                        host.Record step
        }
