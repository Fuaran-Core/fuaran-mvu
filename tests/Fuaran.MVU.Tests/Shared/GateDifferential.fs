// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 Diametrical Ltd

/// The gate's differential (Phase 648, t6): the extracted `Authority` model (proofs/oracle/, compiled from what
/// the prover writes) run beside the shipped `Gate` and `Runtime` over generated principals, registries (the
/// host's, and restricted ones with restrictions drawn), steps with invocations of registered and unregistered
/// kinds, and grants valid, expired, from another generation, for another step and stale — comparing the
/// decision, and the committed / parked / refused outcome of a dispatch and of a presentation. The extraction is
/// handed Core's own `PolicyDecision.join`, so the model's one premise is discharged by the join it was stated
/// about. The roster at the end is the evidence that the comparison can tell: one broken gate per proved property,
/// each of which it must refuse. Host-neutral: the Expecto suite runs it on .NET under the proof leg's `Proofs.Oracle` filter, and the
/// Node runner runs it under Fable.
module Fuaran.MVU.Tests.GateDifferential

open Fuaran.Core
open Fuaran.MVU
open Fuaran.MVU.Tests.Check
open Fuaran.MVU.Tests.Rand

/// The model's verdict as Core's decision and back; the join handed to the extraction is Core's.
module private Bridge =

    let ofVerdict (v: Authority.verdict) : PolicyDecision =
        match v with
        | Authority.Permit -> PolicyDecision.Allow
        | Authority.Approve -> PolicyDecision.NeedsApproval
        | Authority.Refuse -> PolicyDecision.deny "modelled"

    let toVerdict (d: PolicyDecision) : Authority.verdict =
        match d with
        | PolicyDecision.Allow -> Authority.Permit
        | PolicyDecision.NeedsApproval -> Authority.Approve
        | PolicyDecision.Deny _ -> Authority.Refuse

    let coreJoin (a: Authority.verdict) (b: Authority.verdict) : Authority.verdict =
        toVerdict (PolicyDecision.join (ofVerdict a) (ofVerdict b))

    let outcomeOf (d: Decision) : Authority.outcome =
        match d with
        | Allow -> Authority.Committed
        | NeedsApproval -> Authority.Parked
        | Deny _ -> Authority.Refused

/// The subject, on both sides: four registered kinds with classes, kinds 4 and 5 never registered, one host gate,
/// one custom gate, and a policy read off the request alone.
module private Subject =

    let classesOf (k: int) : int list =
        match k with
        | 0 -> [ 0 ]
        | 1 -> [ 1 ]
        | 2 -> [ 0; 1 ]
        | _ -> []

    let kindId (k: int) = "k" + string k

    let kinds: EffectKind list = [
        for k in 0..3 ->
            {
                Id = kindId k
                Shape = Shape.Call
                Classes = classesOf k |> List.map (fun c -> "c" + string c) |> Set.ofList
                Determinism = Set.empty
                Answers = FirstParty
                Replies = []
            }
    ]

    let kindsM: Authority.kind list = [
        for k in 0..3 ->
            {
                Authority.kind.kid = bigint k
                Authority.kind.classes = classesOf k |> List.map bigint
            }
    ]

    /// An effect is one invocation: the kind and its argument, as one integer.
    let encode (k: int, a: int) = k * 10 + a
    let decode (e: int) = e / 10, e % 10

    let invocationOf (k: int, a: int) : Invocation = {
        Kind = kindId k
        Args = Some(string a)
        Destination = Local
    }

    let invocationM (k: int, a: int) : Authority.invocation = {
        Authority.invocation.ikind = bigint k
        Authority.invocation.iargs = bigint a
    }

    let private argsValue (args: (string * string) list) : int =
        args
        |> List.tryFind (fun (addr, _) -> addr = Gate.ArgsAddress)
        |> Option.map (fun (_, v) -> int v)
        |> Option.defaultValue 0

    /// The host's own gate: kind 3 with an argument of seven or more is refused, for everyone.
    let hostGate: PolicyGate<DecisionContext, Capability, (string * string) list> = {
        Policy = "host"
        Decide =
            fun _ capability args ->
                if capability.Id = kindId 3 && argsValue args >= 7 then
                    PolicyDecision.deny "host"
                else
                    PolicyDecision.Allow
    }

    let hostGateM (_: Authority.ctx) (i: Authority.invocation) : Authority.verdict =
        if i.ikind = 3I && i.iargs >= 7I then
            Authority.Refuse
        else
            Authority.Permit

    /// A custom gate a host might add for one principal: kind 2 with an odd argument is refused.
    let custom: Restriction * Authority.restriction =
        Gated {
            Policy = "odd-k2"
            Decide =
                fun _ capability args ->
                    if capability.Id = kindId 2 && argsValue args % 2 = 1 then
                        PolicyDecision.deny "odd"
                    else
                        PolicyDecision.Allow
        },
        Authority.Custom(fun _ i ->
            if i.ikind = 2I && i.iargs % 2I = 1I then
                Authority.Refuse
            else
                Authority.Permit)

    /// A gate of a principal's own that asks: kind 0 with an odd argument needs approval.
    let asking: Restriction * Authority.restriction =
        Gated {
            Policy = "odd-k0"
            Decide =
                fun _ capability args ->
                    if capability.Id = kindId 0 && argsValue args % 2 = 1 then
                        PolicyDecision.NeedsApproval
                    else
                        PolicyDecision.Allow
        },
        Authority.Custom(fun _ i ->
            if i.ikind = 0I && i.iargs % 2I = 1I then
                Authority.Approve
            else
                Authority.Permit)

    /// A restriction drawn at random, on both sides.
    let restriction (rand: Rand) : Restriction * Authority.restriction =
        let subset (n: int) = [
            for x in 0 .. n - 1 do
                if rand.Chance(1, 2) then
                    yield x
        ]

        match rand.Next 5 with
        | 0 ->
            let ks = subset 4
            Only(ks |> List.map kindId |> Set.ofList), Authority.Only(ks |> List.map bigint)
        | 1 ->
            let cs = subset 2

            ApprovalFor(cs |> List.map (fun c -> "c" + string c) |> Set.ofList),
            Authority.ApprovalFor(cs |> List.map bigint)
        | 2 ->
            let cs = subset 2
            Refusing(cs |> List.map (fun c -> "c" + string c) |> Set.ofList), Authority.Refusing(cs |> List.map bigint)
        | 3 -> custom
        | _ -> asking

    /// The policy, from the request alone: refuse, require approval or allow by a sum.
    let policyCode (request: (int * int) list) : int =
        (List.sumBy (fun (k, a) -> k * 3 + a) request + 1) % 7

    let policyOf (code: int) : PolicyDecision =
        match code with
        | 0 -> PolicyDecision.deny "policy"
        | 1 -> PolicyDecision.NeedsApproval
        | _ -> PolicyDecision.Allow

    let requestOfProposal (p: Proposal<int, NoResource>) : (int * int) list =
        p.Effects |> List.map (fun (_, e) -> decode e)

    /// A request: up to four invocations, kinds 0 to 5 (4 and 5 unregistered), arguments 0 to 9.
    let request (rand: Rand) : (int * int) list = [ for _ in 1 .. rand.Next 5 -> rand.Next 6, rand.Next 10 ]

    let agent = Agent("gpt", "5", "a")
    let foreign = Foreign "feed"
    let user = User "u"
    let approver = User "b"
    let principals = [ Host; user; agent; foreign ]
    let now = 1000L

/// A gate and its model, built from one seed: the agent's and the foreign source's restrictions drawn.
type private Built = {
    Gate: Gate<int, NoResource>
    RestrictionsM: Principal -> Authority.restriction list
}

let private build (rand: Rand) : Built =
    let draw () = [ for _ in 1 .. rand.Next 3 -> Subject.restriction rand ]

    let forAgent = draw ()
    let forForeign = draw ()

    let pairsOf (principal: Principal) =
        match principal with
        | Agent _ -> forAgent
        | Foreign _ -> forForeign
        | Host
        | User _ -> []

    let policy (_: Principal) (p: Proposal<int, NoResource>) =
        Subject.policyOf (Subject.policyCode (Subject.requestOfProposal p))

    match Gate.create Subject.kinds [ Subject.hostGate ] (fun p -> pairsOf p |> List.map fst) policy with
    | Error why -> failwith why
    | Ok gate -> {
        Gate = gate
        RestrictionsM = fun p -> pairsOf p |> List.map snd
      }

let private proposalOf (author: Principal) (request: (int * int) list) : Proposal<int, NoResource> = {
    Author = author
    Sequence = 1L
    At = Subject.now
    Effects = request |> List.map (fun ka -> Subject.invocationOf ka, Subject.encode ka)
    Starts = []
    Stops = []
    Grant = None
}

let private policyM (request: (int * int) list) : Authority.verdict =
    Bridge.toVerdict (Subject.policyOf (Subject.policyCode request))

let private grantM (g: Grant) (request: (int * int) list) (parked: int) : Authority.grant = {
    Authority.grant.gparked = bigint parked
    Authority.grant.grequest = request |> List.map Subject.invocationM
    Authority.grant.gexpires = bigint g.ExpiresAt
    Authority.grant.ggeneration = bigint g.Generation
}

/// The approver's own verdict on the step it is asked to approve (Phase 900), from the model as it stands: the step
/// as first decided, so with no grant, under the approver's restrictions alone — a host gate and a policy that
/// permit. Parked is the approver needing approval itself, which refuses the approval.
let private asksOfItself (restrictions: Authority.restriction list) (generation: int) (request: (int * int) list) =
    Authority.decide_step
        Bridge.coreJoin
        Subject.kindsM
        (fun _ _ -> Authority.Permit)
        restrictions
        Authority.Permit
        (bigint Subject.now)
        (bigint generation)
        (request |> List.map Subject.invocationM) = Authority.Parked

/// The pure decision: the shipped gate beside the model over generated proposals, with and without a grant for
/// exactly the request (the runtime presents no other kind to the gate), and under a second ceiling. Answers, per
/// approval compared, the approver and whether its own ask alone refused it.
let private decisions (expect: string -> bool -> unit) (seed: int) : (Principal * bool) list =
    let rand = Rand seed
    let built = build rand
    let approvals = ResizeArray<Principal * bool>()

    for i in 1..30 do
        let request = Subject.request rand
        let author = Subject.principals.[rand.Next 4]
        let proposal = proposalOf author request
        let requestM = request |> List.map Subject.invocationM

        let grant =
            if rand.Chance(3, 10) then
                Some {
                    Parked = 1
                    Request = Proposal.request proposal
                    Approver = Subject.approver
                    ExpiresAt = (if rand.Chance(1, 4) then 500L else 2000L)
                    Generation = (if rand.Chance(1, 4) then 2 else built.Gate.Generation)
                }
            else
                None

        let ctx: Authority.ctx = {
            Authority.ctx.now = bigint Subject.now
            Authority.ctx.generation = bigint built.Gate.Generation
            Authority.ctx.presented = grant |> Option.map (fun g -> grantM g request 1)
        }

        let shipped =
            Gate.decide built.Gate { proposal with Grant = grant } |> Bridge.outcomeOf

        let modelled =
            Authority.outcome_of (
                Authority.step_verdict
                    Bridge.coreJoin
                    Subject.kindsM
                    Subject.hostGateM
                    (built.RestrictionsM author)
                    (policyM request)
                    ctx
                    requestM
            )

        expect
            (sprintf
                "seed %d step %d: %A by %A with grant %A: shipped %A, model %A"
                seed
                i
                request
                author
                grant
                shipped
                modelled)
            (shipped = modelled)

        let other = Subject.principals.[rand.Next 4]

        let shippedUnder =
            Gate.decideUnder built.Gate [ other ] { proposal with Grant = grant }
            |> Bridge.outcomeOf

        let modelledUnder =
            Authority.outcome_of (
                Authority.two_ceilings
                    Bridge.coreJoin
                    Subject.kindsM
                    Subject.hostGateM
                    (built.RestrictionsM author)
                    (built.RestrictionsM other)
                    (policyM request)
                    ctx
                    requestM
            )

        expect
            (sprintf
                "seed %d step %d under %A and %A: shipped %A, model %A"
                seed
                i
                author
                other
                shippedUnder
                modelledUnder)
            (shippedUnder = modelledUnder)

        // Phase 778: the approver's own registry is a ceiling of the approval, so a grant presented by any principal
        // other than the author decides as the model's two ceilings, the author's and the approver's. Phase 900: and
        // it is refused where the approver's own restrictions would have parked the step.
        match grant with
        | Some g ->
            let byWhom = Subject.principals.[rand.Next 4]

            if byWhom <> author then
                let shippedBy =
                    Gate.decide built.Gate {
                        proposal with
                            Grant = Some { g with Approver = byWhom }
                    }
                    |> Bridge.outcomeOf

                let underCeilings =
                    Authority.outcome_of (
                        Authority.two_ceilings
                            Bridge.coreJoin
                            Subject.kindsM
                            Subject.hostGateM
                            (built.RestrictionsM author)
                            (built.RestrictionsM byWhom)
                            (policyM request)
                            ctx
                            requestM
                    )

                let asks = asksOfItself (built.RestrictionsM byWhom) built.Gate.Generation request

                let modelledBy = if asks then Authority.Refused else underCeilings
                approvals.Add(byWhom, asks && underCeilings = Authority.Committed)

                expect
                    (sprintf
                        "seed %d step %d approved by %A for %A: shipped %A, model %A"
                        seed
                        i
                        byWhom
                        author
                        shippedBy
                        modelledBy)
                    (shippedBy = modelledBy)
        | None -> ()

    List.ofSeq approvals

/// What the runtime did with one envelope, read from its log.
let private outcomeOf
    (runtime: Runtime<unit, int, int, int, NoResource, int>)
    (sequence: int64)
    : Authority.outcome option =
    runtime.Log
    |> List.tryFindBack (fun r ->
        match r.Of with
        | Step e -> e.Sequence = sequence
        | BootStep _ -> false)
    |> Option.map (fun r ->
        match r.Outcome with
        | Committed -> Authority.Committed
        | Parked _ -> Authority.Parked
        | Refused _ -> Authority.Refused)

/// A gate as the roster's comparisons drive it: the decision under further ceilings (`Gate.decideUnder`; none is
/// `Gate.decide`), and the presentation of a grant to the runtime over it.
type private Gated = {
    Decide: Gate<int, NoResource> -> Principal list -> Decide<int, NoResource>
    Approve: Runtime<unit, int, int, int, NoResource, int> -> Grant -> bool
}

let private shipped: Gated = {
    Decide = Gate.decideUnder
    Approve = fun runtime grant -> runtime.Approve grant
}

/// The runtime over the gate beside the model: dispatches decided, parked steps presented with grants minted
/// for them, expired, stale, or for another step.
let private presentations (gated: Gated) (expect: string -> bool -> unit) (seed: int) =
    let rand = Rand seed
    let built = build rand

    // The request a message asks for is drawn from the message, so a parked step's chain asks the same thing when it
    // is computed again, and a stale grant has to be forged.
    let requestOf (n: int) = Subject.request (Rand(seed * 1000 + n))

    let subject: Component<unit, int, int, int, NoResource, int> = {
        Init = fun () -> 0, []
        Update = fun _ n model -> model + 1, [ for ka in requestOf n -> Do(Subject.encode ka) ]
        Resources = fun _ -> Map.empty
        View = id
    }

    let interpreter: Interpreter<int, int, NoResource> = {
        Kinds = Subject.kinds
        Effect =
            fun e -> {
                Invocation = Subject.invocationOf (Subject.decode e)
                Perform = fun _ -> Signal ignore
            }
        Resource = fun _ _ -> failwith "no resource is wanted"
        Refused = fun _ -> None
        Lost = fun _ _ _ -> None
        DrainEnded = ignore
    }

    let host = {
        Host.create (fun () -> Subject.now) 1UL ignore with
            Decide = gated.Decide built.Gate []
    }

    let runtime = Runtime(subject, interpreter, host, ())
    runtime.Start()

    for n in 1..20 do
        let request = requestOf n
        let requestM = request |> List.map Subject.invocationM
        let author = Subject.principals.[rand.Next 4]

        match runtime.Dispatch(n, author) with
        | Error why -> expect (sprintf "seed %d message %d accepted (%A)" seed n why) false
        | Ok sequence ->
            let shipped = outcomeOf runtime sequence

            let modelled =
                Authority.decide_step
                    Bridge.coreJoin
                    Subject.kindsM
                    Subject.hostGateM
                    (built.RestrictionsM author)
                    (policyM request)
                    (bigint Subject.now)
                    (bigint built.Gate.Generation)
                    requestM

            expect
                (sprintf "seed %d message %d: %A by %A: shipped %A, model %A" seed n request author shipped modelled)
                (shipped = Some modelled)

            if shipped = Some Authority.Parked then
                let parked = runtime.Parked |> List.find (fun p -> p.Envelope.Sequence = sequence)
                let variant = rand.Next 4
                let expiresAt = if variant = 1 then 500L else 2000L
                let minted = Gate.grant built.Gate parked Subject.approver expiresAt

                // 0: as minted; 1: expired; 2: forged for a request the step does not make now; 3: for another step.
                let otherRequest = (0, 0) :: request

                let grant =
                    match variant with
                    | 2 -> {
                        minted with
                            Request = Proposal.request (proposalOf author otherRequest)
                      }
                    | 3 -> { minted with Parked = parked.Id + 100 }
                    | _ -> minted

                let ctx: Authority.ctx = {
                    Authority.ctx.now = bigint Subject.now
                    Authority.ctx.generation = bigint built.Gate.Generation
                    Authority.ctx.presented =
                        Some(grantM grant (if variant = 2 then otherRequest else request) grant.Parked)
                }

                let found = gated.Approve runtime grant

                let modelled =
                    Authority.present
                        Bridge.coreJoin
                        Subject.kindsM
                        Subject.hostGateM
                        (built.RestrictionsM author)
                        (policyM request)
                        ctx
                        (bigint parked.Id)
                        requestM

                if variant = 3 then
                    expect
                        (sprintf "seed %d message %d: a grant for another step names no parked step" seed n)
                        (not found)

                    expect (sprintf "seed %d message %d: the model refuses it" seed n) (modelled = Authority.Refused)

                    expect
                        (sprintf "seed %d message %d: the step stays parked" seed n)
                        (runtime.Parked |> List.exists (fun p -> p.Id = parked.Id))
                else
                    expect (sprintf "seed %d message %d: the grant named the parked step" seed n) found

                    expect
                        (sprintf
                            "seed %d message %d: presented variant %d: shipped %A, model %A"
                            seed
                            n
                            variant
                            (outcomeOf runtime sequence)
                            modelled)
                        (outcomeOf runtime sequence = Some modelled)

(* The roster: one gate per proved property with that one rule broken, each refused by a comparison with the model. Every
   variant is the shipped gate handed something else to read (another registry, other ceilings, another grant) or its
   answer changed; none needed a gate of its own, and nothing in the library has a switch for one. *)

/// The gate alone beside the model, for the roster: one decision per generated step, under the author's ceiling or
/// under it and another's, with no grant or with one for exactly the request (valid, expired, or minted under another
/// generation), so a disagreement is about one decision.
let private verdicts (gated: Gated) (expect: string -> bool -> unit) (seed: int) =
    let rand = Rand seed
    let built = build rand

    for i in 1..30 do
        let request = Subject.request rand
        let requestM = request |> List.map Subject.invocationM
        let author = Subject.principals.[rand.Next 4]
        let proposal = proposalOf author request

        let ceilings =
            if rand.Chance(1, 2) then
                [ Subject.principals.[rand.Next 4] ]
            else
                []

        let minted = {
            Parked = 1
            Request = Proposal.request proposal
            Approver = Subject.approver
            ExpiresAt = 2000L
            Generation = built.Gate.Generation
        }

        let presented, grant =
            match rand.Next 6 with
            | 0 -> "an expired grant", Some { minted with ExpiresAt = 500L }
            | 1 ->
                "a grant of another generation",
                Some {
                    minted with
                        Generation = minted.Generation + 1
                }
            | 2
            | 3 -> "a valid grant", Some minted
            | _ -> "no grant", None

        let ctx: Authority.ctx = {
            Authority.ctx.now = bigint Subject.now
            Authority.ctx.generation = bigint built.Gate.Generation
            Authority.ctx.presented = grant |> Option.map (fun g -> grantM g request 1)
        }

        let answered =
            gated.Decide built.Gate ceilings { proposal with Grant = grant }
            |> Bridge.outcomeOf

        let verdict =
            match ceilings with
            | [] ->
                Authority.step_verdict
                    Bridge.coreJoin
                    Subject.kindsM
                    Subject.hostGateM
                    (built.RestrictionsM author)
                    (policyM request)
                    ctx
                    requestM
            | other :: _ ->
                Authority.two_ceilings
                    Bridge.coreJoin
                    Subject.kindsM
                    Subject.hostGateM
                    (built.RestrictionsM author)
                    (built.RestrictionsM other)
                    (policyM request)
                    ctx
                    requestM

        let modelled = Authority.outcome_of verdict

        expect
            (sprintf
                "seed %d step %d: %A by %A under %A with %s: shipped %A, model %A"
                seed
                i
                request
                author
                ceilings
                presented
                answered
                modelled)
            (answered = modelled)

/// The shipped decision, its answer changed by what the step presents.
let private answering (change: Gate<int, NoResource> -> Grant option -> Decision -> Decision) : Gated = {
    shipped with
        Decide = fun gate ceilings proposal -> Gate.decideUnder gate ceilings proposal |> change gate proposal.Grant
}

/// The shipped decision through another gate, chosen by the author.
let private through (change: Principal -> Gate<int, NoResource> -> Gate<int, NoResource>) : Gated = {
    shipped with
        Decide = fun gate ceilings proposal -> Gate.decideUnder (change proposal.Author gate) ceilings proposal
}

/// The shipped decision over a grant read otherwise.
let private reading (change: Gate<int, NoResource> -> Grant -> Grant) : Gated = {
    shipped with
        Decide =
            fun gate ceilings proposal ->
                Gate.decideUnder gate ceilings {
                    proposal with
                        Grant = proposal.Grant |> Option.map (change gate)
                }
}

/// A gate over other kinds and other gates of the host's own, the rest as it was.
let private remade (kinds: EffectKind list) hostGates (gate: Gate<int, NoResource>) : Gate<int, NoResource> =
    match Gate.create kinds hostGates gate.Restrictions gate.Policy with
    | Ok made -> made
    | Error why -> failwith why

/// A requirement of approval read as an approval, with no grant presented.
let private approvalNotAwaited: Gated =
    answering (fun _ _ decision ->
        match decision with
        | NeedsApproval -> Allow
        | decided -> decided)

/// The host's own gate not asked about the agent's steps.
let private agentExempt: Gated =
    through (fun author gate ->
        match author with
        | Agent _ -> remade gate.Kinds [] gate
        | _ -> gate)

/// No grant ever past its expiry.
let private expiryUnread: Gated =
    reading (fun _ grant -> {
        grant with
            ExpiresAt = max grant.ExpiresAt Subject.now
    })

/// The variants, each beside the row of `proofs.json` whose rule it breaks; `Ladder.fs` holds that row's list to this.
let roster: (string * Case) list =
    let refused differential (subject: string) (row: string) (what: string) (caught: string) (broken: Gated) =
        row,
        Differential.goesRed
            (sprintf "Proofs.Oracle authority go-red, %s: %s that %s" row subject what)
            40
            differential
            shipped
            broken
            caught

    let gate = refused verdicts "a gate"

    // Under Fable an option prints as what it holds, so what the runtime did is named here without its `Some`.
    let overRuntime = refused presentations "a runtime over a gate"

    [
        gate
            "gate-permitted-or-granted"
            "commits a step that needs an approval, with no grant presented"
            "with no grant: shipped Committed, model Parked"
            approvalNotAwaited
        gate
            "gate-permitted-or-granted"
            "lifts a refusal because a valid grant is presented"
            "with a valid grant: shipped Committed, model Refused"
            (answering (fun gate grant decision ->
                match decision, grant with
                | Deny _, Some g when g.ExpiresAt >= Subject.now && g.Generation = gate.Generation -> Allow
                | decided, _ -> decided))
        gate
            "gate-restricted-never-looser"
            "does not ask the host's own gate about an agent's step"
            "shipped Committed, model Refused"
            agentExempt
        gate
            "gate-restricted-never-looser"
            "forgets what a principal's registry was restricted to"
            "shipped Committed, model Refused"
            (through (fun _ gate -> { gate with Restrictions = fun _ -> [] }))
        gate
            "gate-unregistered-refused"
            "registers a kind because a step asks for it"
            "shipped Committed, model Refused"
            (through (fun _ gate ->
                let asked = [
                    for k in 4..5 ->
                        {
                            gate.Kinds.Head with
                                Id = Subject.kindId k
                                Classes = Set.empty
                        }
                ]

                remade (gate.Kinds @ asked) [ Subject.hostGate ] gate))
        gate "gate-two-ceilings" "reads the author's ceiling and not the second" "shipped Committed, model Refused" {
            shipped with
                Decide = fun gate _ proposal -> Gate.decideUnder gate [] proposal
        }
        gate
            "gate-grant-covers-one-step"
            "accepts an expired grant"
            "with an expired grant: shipped Committed, model Refused"
            expiryUnread
        gate
            "gate-grant-covers-one-step"
            "accepts a grant minted under another generation"
            "with a grant of another generation: shipped Committed, model Refused"
            (reading (fun gate grant -> {
                grant with
                    Generation = gate.Generation
            }))
        overRuntime
            "gate-permitted-or-granted"
            "commits a step that needs an approval, with no grant presented"
            "Committed, model Parked"
            approvalNotAwaited
        overRuntime
            "gate-restricted-never-looser"
            "does not ask the host's own gate about an agent's step"
            "Committed, model Refused"
            agentExempt
        overRuntime "gate-grant-covers-one-step" "accepts an expired grant" "presented variant 1:" expiryUnread
        overRuntime
            "gate-grant-covers-one-step"
            "commits a stale grant, for a request the step no longer makes"
            "presented variant 2:"
            {
                shipped with
                    Approve =
                        fun runtime grant ->
                            match runtime.Parked |> List.tryFind (fun p -> p.Id = grant.Parked) with
                            | Some parked ->
                                runtime.Approve {
                                    grant with
                                        Request = Proposal.request parked.Proposal
                                }
                            | None -> runtime.Approve grant
            }
        overRuntime
            "gate-grant-covers-one-step"
            "spends a grant on a parked step it does not name"
            "a grant for another step names no parked step"
            {
                shipped with
                    Approve =
                        fun runtime grant ->
                            let waiting = runtime.Parked |> List.map (fun p -> p.Id)

                            runtime.Approve {
                                grant with
                                    Parked =
                                        (if List.contains grant.Parked waiting then
                                             grant.Parked
                                         else
                                             List.last waiting)
                            }
            }
    ]

/// Every differential case over the gate, each named for the proof leg's `Proofs.Oracle` filter.
let cases: Case list = [
    case
        "Proofs.Oracle authority: the extracted gate model and Gate.decide answer alike over generated principals, registries, steps and grants"
        (fun expect ->
            let approvals = [
                for seed in 1..40 do
                    yield! decisions expect seed
            ]

            // The comparison is not vacuous: every principal approved, and the approver's own ask alone refused some.
            for principal in Subject.principals do
                expect
                    (sprintf "%A is drawn as an approver" principal)
                    (approvals |> List.exists (fun (who, _) -> who = principal))

            for principal in [ Subject.agent; Subject.foreign ] do
                expect
                    (sprintf "an approval by %A is refused by its own ask alone" principal)
                    (approvals |> List.contains (principal, true)))
    case
        "Proofs.Oracle authority: the extracted model and Runtime agree on what a dispatch commits, parks or refuses, and on every grant presented"
        (fun expect ->
            for seed in 1..40 do
                presentations shipped expect seed)
    case
        "Proofs.Oracle authority: the extracted gate model and Gate.decideUnder answer alike on one decision per step, under one ceiling or two, with no grant or one"
        (fun expect ->
            for seed in 1..40 do
                verdicts shipped expect seed)
    case
        "Proofs.Oracle authority: an unregistered kind is refused on both sides (go-red control: a registered one is not)"
        (fun expect ->
            let built = build (Rand 7)

            let decide request =
                Bridge.outcomeOf (Gate.decide built.Gate (proposalOf Subject.user request))

            let model request =
                Authority.decide_step
                    Bridge.coreJoin
                    Subject.kindsM
                    Subject.hostGateM
                    []
                    (policyM request)
                    (bigint Subject.now)
                    (bigint built.Gate.Generation)
                    (request |> List.map Subject.invocationM)

            expect "kind 4 refused by the gate" (decide [ 4, 1 ] = Authority.Refused)
            expect "kind 4 refused by the model" (model [ 4, 1 ] = Authority.Refused)
            expect "kind 0 with argument 1 is not refused by the gate" (decide [ 0, 1 ] <> Authority.Refused)
            expect "kind 0 with argument 1 is not refused by the model" (model [ 0, 1 ] <> Authority.Refused))
    yield! List.map snd roster
]
