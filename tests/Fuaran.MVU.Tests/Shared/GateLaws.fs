// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 Diametrical Ltd

/// The gate's laws (Phase 648, t1): authority follows authorship, a restricted principal never gets more than the
/// host, a step with one refused effect performs nothing, a parked step commits with its grant and with nothing
/// else, no message can approve, the author cannot approve, a kind's classes are the registered ones, the mount
/// check, the grant's expiry and generation, the principal-to-actor mapping, the decision under two ceilings, and
/// (Phase 900) that a principal who would need approval for a step cannot be the one who approves it, and (Phase 960)
/// the approval budget: what it counts, what it denies and when it recovers.
/// Host-neutral: one list, run on .NET and under Fable.
module Fuaran.MVU.Tests.GateLaws

open Fuaran.Core
open Fuaran.MVU
open Fuaran.MVU.Testing
open Fuaran.MVU.Tests.Check

type Msg =
    /// Ask the model: a model call whose reply is `Answered`.
    | Ask of int
    /// The model's reply, authored by the agent, which the component turns into a save.
    | Answered of int
    /// Save directly.
    | Write of int
    /// Send to a remote origin.
    | Post of origin: string * int
    /// Nothing.
    | Nop

type Eff =
    | Call of int
    | Save of int
    | Send of origin: string * int

let private writes = "writes"
let private egress = "egress"

let private kind (id: string) (classes: string list) (answers: Trust) : EffectKind = {
    Id = id
    Shape = Shape.Call
    Classes = Set.ofList classes
    Determinism = Set.empty
    Answers = answers
    // Every answer the harness hands over is of the message kind `HarnessOptions.TestReply`.
    Replies = [ HarnessOptions.TestReply ]
}

/// The three kinds: a model call whose answers are the agent's, a save of class `writes`, a send of class `egress`.
let private modelCall = kind "model-call" [] (FromModel("gpt", "5", "assistant"))
let private save = kind "save" [ writes ] FirstParty
let private send = kind "send" [ egress ] FirstParty
let private kinds = [ modelCall; save; send ]

let private agent = Agent("gpt", "5", "assistant")
let private secondAgent = Agent("gpt", "5", "reviewer")
let private user = User "alice"
let private approver = User "bob"

let private describe (effect: Eff) : Invocation =
    match effect with
    | Call n -> {
        Kind = "model-call"
        Args = Some(string n)
        Destination = Local
      }
    | Save n -> {
        Kind = "save"
        Args = Some(string n)
        Destination = Local
      }
    | Send(origin, n) -> {
        Kind = "send"
        Args = Some(string n)
        Destination = Remote origin
      }

/// The component: a list of saved numbers; `Ask` calls the model, the reply saves, `Write` saves, `Post` sends.
let private subject: Component<unit, int list, Msg, Eff, NoResource, int list> =
    Component.plain
        (fun () -> [], [])
        (fun msg model ->
            match msg with
            | Ask n -> model, [ Do(Call n) ]
            | Answered n -> model @ [ n ], [ Do(Save n) ]
            | Write n -> model @ [ n ], [ Do(Save n) ]
            | Post(origin, n) -> model, [ Do(Send(origin, n)) ]
            | Nop -> model, [])
        (fun _ -> Map.empty)
        id

/// The host's own gate: egress only to the one trusted origin, for every principal.
let private egressAllowList: PolicyGate<DecisionContext, Capability, (string * string) list> = {
    Policy = "egress-allow-list"
    Decide =
        fun _ _ args ->
            match args |> List.tryFind (fun (addr, _) -> addr = Gate.DestinationAddress) with
            | Some(_, "remote:trusted.example")
            | Some(_, "local") -> PolicyDecision.Allow
            | _ -> PolicyDecision.deny "the destination is not on the host's allow-list"
}

/// Agents need approval to write and may never send; a foreign source may do nothing; users and the host act
/// through the host's registry.
let private restrictions (principal: Principal) : Restriction list =
    match principal with
    | Agent _ -> [ ApprovalFor(Set.singleton writes); Refusing(Set.singleton egress) ]
    | Foreign _ -> [ Only Set.empty ]
    | User _
    | Host -> []

let private gate: Gate<Eff, NoResource> =
    match Gate.create kinds [ egressAllowList ] restrictions Gate.allowAll with
    | Ok g -> g
    | Error why -> failwith why

/// A harness over the gate: the model call is answered at once, so the reply is the agent's step in the same drain.
let private start (decide: Decide<Eff, NoResource>) =
    Harness.startWith
        {
            HarnessOptions.defaults decide with
                Kinds = kinds
                Describe = describe
                Answers =
                    fun effect ->
                        match effect with
                        | Call n -> Immediate(Answered n)
                        | _ -> NoAnswer
        }
        subject
        ()

let private parkedAuthor (run: Harness<_, _, _, _, _, _>) =
    run.Runtime.Parked |> List.map (fun p -> p.Envelope.Author)

/// A proposal as the gate reads one, for a decision law that needs no runtime.
let private proposal (author: Principal) (effects: Eff list) : Proposal<Eff, NoResource> = {
    Author = author
    Sequence = 1L
    At = 1001L
    Effects = effects |> List.map (fun e -> describe e, e)
    Starts = []
    Stops = []
    Grant = None
}

let private rank (d: Decision) =
    match d with
    | Allow -> 0
    | NeedsApproval -> 1
    | Deny _ -> 2

let private proposals = [
    for author in [ Host; user; agent; Foreign "feed" ] do
        for effects in
            [
                []
                [ Call 1 ]
                [ Save 2 ]
                [ Send("trusted.example", 3) ]
                [ Send("evil.example", 4) ]
                [ Call 5; Save 6 ]
                [ Save 7; Send("trusted.example", 8) ]
            ] do
            yield proposal author effects
]

/// The gate over the three kinds with the restrictions, host gates and policy a law gives it.
let private gateWith
    (restrictions: Principal -> Restriction list)
    (hostGates: PolicyGate<DecisionContext, Capability, (string * string) list> list)
    (policy: Principal -> Proposal<Eff, NoResource> -> PolicyDecision)
    : Gate<Eff, NoResource> =
    match Gate.create kinds hostGates restrictions policy with
    | Ok g -> g
    | Error why -> failwith why

/// The decision for `author`'s step of `effects` with a current grant from `who` presented, under further `ceilings`.
let private approvedUnder
    (g: Gate<Eff, NoResource>)
    (ceilings: Principal list)
    (who: Principal)
    (author: Principal)
    (effects: Eff list)
    : Decision =
    let parked = proposal author effects

    Gate.decideUnder g ceilings {
        parked with
            Grant = Some(Grant.mint 1 parked who 5000L g.Generation)
    }

let private refusedByApprover (d: Decision) =
    match d with
    | Deny reason -> reason.StartsWith Gate.ApproverCeilingRefuses
    | _ -> false

/// A gate that asks approval of every save, whoever acts.
let private asksOfSaves: PolicyGate<DecisionContext, Capability, (string * string) list> = {
    Policy = "saves-need-approval"
    Decide =
        fun _ capability _ ->
            if capability.Id = "save" then
                PolicyDecision.NeedsApproval
            else
                PolicyDecision.Allow
}

/// Two agents each park a save over `g`, and each presents a grant for the other's: neither may commit, and a user
/// with no restriction approves the same step asked again.
let private mutualApproval (g: Gate<Eff, NoResource>) (expect: string -> bool -> unit) =
    for author, who in [ agent, secondAgent; secondAgent, agent ] do
        let run = start (Gate.decide g)
        run.SendAs(Write 1, author) |> ignore
        expect (sprintf "%A's save parks" author) (parkedAuthor run = [ author ])
        expect "presented" (run.Runtime.Approve(Gate.grant g run.Runtime.Parked.Head who 5000L))

        expect
            (sprintf
                "%A cannot approve %A's save: refusals %A, model %A, performed %A"
                who
                author
                run.Runtime.Refusals
                run.Model
                run.Performed)
            (run.Model = []
             && run.Performed = []
             && (match run.Runtime.Refusals with
                 | [ Denied reason ] -> refusedByApprover (Deny reason)
                 | _ -> false))

        run.SendAs(Write 2, author) |> ignore

        expect
            "a user's grant commits the step asked again"
            (run.Runtime.Approve(Gate.grant g run.Runtime.Parked.Head approver 5000L)
             && run.Model = [ 2 ])

        for ceilings in [ []; [ Host ]; [ user; who ] ] do
            let decided = approvedUnder g ceilings who author [ Save 3 ]

            expect
                (sprintf "decided under %A, %A cannot approve %A's save: %A" ceilings who author decided)
                (refusedByApprover decided)

/// What a run on a whole host shows: a budget is attached to a host, and the harness builds its own.
type private BudgetRun = {
    Runtime: Runtime<unit, int list, Msg, Eff, NoResource, int list>
    Performed: ResizeArray<Eff>
    Records: ResizeArray<StepRecord<Msg>>
    Reports: ResizeArray<Report<Msg, Eff, NoResource>>
    /// The host's clock: a test sets it.
    Now: int64 ref
}

/// A started runtime over `gate` with at most `parked` steps waiting, on a host handed to `attach` last.
let private runOn
    (parked: int)
    (attach: Host<int list, Msg, Eff, NoResource, int list> -> Host<int list, Msg, Eff, NoResource, int list>)
    : BudgetRun =
    let performed = ResizeArray<Eff>()
    let records = ResizeArray<StepRecord<Msg>>()
    let reports = ResizeArray<Report<Msg, Eff, NoResource>>()
    let now = ref 1000L

    let interpreter: Interpreter<Msg, Eff, NoResource> =
        Interpreter.create
            kinds
            (fun effect -> {
                Invocation = describe effect
                Perform = fun _ -> Signal(fun () -> performed.Add effect)
            })
            (fun _ _ -> failwith "no resource")

    let host: Host<int list, Msg, Eff, NoResource, int list> = {
        Host.create (Gate.decide gate) (fun () -> now.Value) 1UL ignore with
            Record = records.Add
            Report = reports.Add
            Fuel = { Fuel.defaults with Parked = parked }
    }

    let runtime = Runtime(subject, interpreter, attach host, ())
    runtime.Start()

    {
        Runtime = runtime
        Performed = performed
        Records = records
        Reports = reports
        Now = now
    }

/// A budget of one limit for the agent and, under its own limit, for the second agent; no one else has one.
let private budgetFor (first: ApprovalLimit) (second: ApprovalLimit) : ApprovalBudget =
    ApprovalBudget(fun principal ->
        if principal = agent then Some first
        elif principal = secondAgent then Some second
        else None)

/// The effect of dispatching a save of `n` by `author`: how many steps then wait, and the refusals so far.
let private asking (run: BudgetRun) (author: Principal) (n: int) =
    run.Runtime.Dispatch(Write n, author) |> ignore
    run.Runtime.Parked.Length, run.Runtime.Refusals

let private spent: Refusal<Eff> = Denied Gate.ApprovalBudgetSpent

let private decisions: Case list = [
    case
        "t1: a reply to a model call is the agent's, and the step it causes is decided under the agent's registry though a user asked"
        (fun expect ->
            let run = start (Gate.decide gate)
            run.Send(Write 1) |> ignore
            expect "the user's own save commits" (run.Model = [ 1 ] && run.Performed = [ Save 1 ])
            run.SendAs(Ask 9, user) |> ignore
            expect "the model call was performed" (run.Performed = [ Save 1; Call 9 ])
            expect "the reply is the agent's, parked under the agent's registry" (parkedAuthor run = [ agent ])
            expect "the model is untouched by the parked step" (run.Model = [ 1 ]))
    case "t1: an agent's registry never allows what the host's denies (every generated step, by rank)" (fun expect ->
        for p in proposals do
            let host = Gate.decide gate { p with Author = Host }
            let restricted = Gate.decide gate { p with Author = agent }
            let foreign = Gate.decide gate { p with Author = Foreign "feed" }

            expect
                (sprintf "agent >= host on %A: host %A, agent %A" (List.map snd p.Effects) host restricted)
                (rank restricted >= rank host)

            expect
                (sprintf "foreign >= host on %A: host %A, foreign %A" (List.map snd p.Effects) host foreign)
                (rank foreign >= rank host)

        let run = start (Gate.decide gate)
        run.SendAs(Post("evil.example", 1), agent) |> ignore
        run.SendAs(Post("evil.example", 2), user) |> ignore
        expect "the host's allow-list refuses the user's send as it refuses the agent's" (run.Performed = [])
        expect "two refusals" (run.Runtime.Refusals.Length = 2))
    case "t1: a step with one refused effect performs nothing" (fun expect ->
        let decide = Gate.decide gate

        let run =
            Harness.startWith
                {
                    HarnessOptions.defaults decide with
                        Kinds = kinds
                        Describe = describe
                        Answers = fun _ -> NoAnswer
                }
                (Component.plain
                    (fun () -> [], [])
                    (fun msg (model: int list) ->
                        match msg with
                        | Write n -> model @ [ n ], [ Do(Save n); Do(Send("evil.example", n)) ]
                        | _ -> model, [])
                    (fun _ -> Map.empty)
                    id)
                ()

        run.Send(Write 1) |> ignore
        expect "nothing performed" (run.Performed = [])
        expect "the model untouched" (run.Model = [])

        expect
            "refused as denied"
            (match run.Runtime.Refusals with
             | [ Denied _ ] -> true
             | _ -> false))
    case
        "t1: a parked step commits with a matching grant, is refused with a grant for another step, and is refused as stale when the model moved"
        (fun expect ->
            let run = start (Gate.decide gate)
            run.SendAs(Write 1, agent) |> ignore
            run.SendAs(Write 2, agent) |> ignore
            expect "two parked" (parkedAuthor run = [ agent; agent ])
            let first, second = run.Runtime.Parked.[0], run.Runtime.Parked.[1]
            let grantFirst = Gate.grant gate first approver 5000L
            let grantSecond = Gate.grant gate second approver 5000L
            // A grant for another step: the first grant names the first parked step; presenting a forgery that
            // names the second with the first's request is refused as stale, and nothing commits.
            let forged = {
                grantSecond with
                    Request = grantFirst.Request
            }

            expect "a grant for another step resolves that step without committing it" (run.Runtime.Approve forged)
            expect "refused as stale" (run.Runtime.Refusals = [ Stale ] && run.Model = [] && run.Performed = [])
            expect "the matching grant commits" (run.Runtime.Approve grantFirst)
            expect "committed" (run.Model = [ 1 ] && run.Performed = [ Save 1 ] && run.Runtime.Parked = [])
            expect "a grant already presented is refused" (not (run.Runtime.Approve grantFirst))
            // Stale: the model moves under a parked step so that its chain now asks something else.
            let moving =
                Harness.startWith
                    {
                        HarnessOptions.defaults (Gate.decide gate) with
                            Kinds = kinds
                            Describe = describe
                            Answers = fun _ -> NoAnswer
                    }
                    (Component.plain
                        (fun () -> [], [])
                        (fun msg (model: int list) ->
                            match msg with
                            | Write n -> model @ [ n ], [ Do(Save(n + List.length model)) ]
                            | _ -> model, [])
                        (fun _ -> Map.empty)
                        id)
                    ()

            moving.SendAs(Write 1, agent) |> ignore
            let parked = moving.Runtime.Parked.Head
            let grant = Gate.grant gate parked approver 5000L
            moving.Send(Write 10) |> ignore
            expect "the user's save committed meanwhile" (moving.Model = [ 10 ])
            expect "the grant names a step still parked" (moving.Runtime.Approve grant)

            expect
                "refused as stale, nothing of it performed"
                (moving.Runtime.Refusals = [ Stale ] && moving.Performed = [ Save 10 ]))
    case
        "t1: no message can approve: every dispatched step is decided without a grant, and a parked step waits for one"
        (fun expect ->
            let seen = ResizeArray<Proposal<Eff, NoResource>>()

            let decide: Decide<Eff, NoResource> =
                fun p ->
                    seen.Add p
                    Gate.decide gate p

            let run = start decide
            run.SendAs(Write 1, agent) |> ignore
            expect "parked" (parkedAuthor run = [ agent ])
            let id = run.Runtime.Parked.Head.Id

            for msg in [ Ask 2; Answered 3; Write 4; Post("trusted.example", 5); Nop ] do
                run.SendAs(msg, user) |> ignore
                run.SendAs(msg, Host) |> ignore

            // Replies to the asks are the agent's and park too; the first parked step is still there, uncommitted.
            expect
                "the parked step is still parked, whatever was dispatched"
                (run.Runtime.Parked |> List.exists (fun p -> p.Id = id)
                 && not (List.contains 1 run.Model))

            expect "no dispatched step carried a grant" (seen |> Seq.forall (fun p -> p.Grant.IsNone))
            let grant = Gate.grant gate run.Runtime.Parked.Head approver 5000L
            run.Runtime.Approve grant |> ignore

            expect
                "the one proposal with a grant is the approval's"
                (seen |> Seq.filter (fun p -> p.Grant.IsSome) |> Seq.length = 1))
    case "t1: the author of a step cannot approve it; another user can" (fun expect ->
        let run = start (Gate.decide gate)
        run.SendAs(Write 1, agent) |> ignore
        let own = Gate.grant gate run.Runtime.Parked.Head agent 5000L
        expect "presented" (run.Runtime.Approve own)

        expect
            "refused: the author cannot approve"
            (run.Runtime.Refusals = [ Denied "the author of a step cannot approve it" ]
             && run.Model = [])

        run.SendAs(Write 2, agent) |> ignore
        let other = Gate.grant gate run.Runtime.Parked.Head approver 5000L
        expect "another user's grant commits" (run.Runtime.Approve other && run.Model = [ 2 ]))
    case
        "t1: an approver's own ceiling is read: one whose registry refuses the step cannot approve it (Phase 778)"
        (fun expect ->
            // A foreign source's registry holds no kind at all, so it could never make the agent's save itself.
            let run = start (Gate.decide gate)
            run.SendAs(Write 1, agent) |> ignore
            let byForeign = Gate.grant gate run.Runtime.Parked.Head (Foreign "feed") 5000L
            expect "presented" (run.Runtime.Approve byForeign)

            expect
                (sprintf "refused under the approver's ceiling: %A, model %A" run.Runtime.Refusals run.Model)
                (run.Model = []
                 && (match run.Runtime.Refusals with
                     | [ Denied reason ] -> reason.StartsWith "the approver's ceiling refuses the step"
                     | _ -> false))

            // The same step, decided as a value: an approver whose registry refuses the kind is a denial.
            let parked = proposal agent [ Save 3 ]

            let grantBy (who: Principal) =
                Some(Grant.mint 1 parked who 5000L gate.Generation)

            expect
                "a foreign approver is refused"
                (match
                    Gate.decide gate {
                        parked with
                            Grant = grantBy (Foreign "feed")
                    }
                 with
                 | Deny reason -> reason.StartsWith "the approver's ceiling refuses the step"
                 | _ -> false)

            expect "a user approver allows" (Gate.decide gate { parked with Grant = grantBy approver } = Allow)

            expect
                "under further ceilings the approver's is read too"
                (match
                    Gate.decideUnder gate [ user ] {
                        parked with
                            Grant = grantBy (Foreign "feed")
                    }
                 with
                 | Deny _ -> true
                 | _ -> false))
    case "t3: a kind's classes are fixed at registration and read from there, never from the call" (fun expect ->
        // The same canonical arguments under two kinds: the class gate reads the kind's registered classes.
        let asSave = proposal agent [ Save 1 ]

        let asCall = {
            asSave with
                Effects = [ (describe (Call 1)), Save 1 ]
        }

        expect "a save needs the agent's approval" (Gate.decide gate asSave = NeedsApproval)
        expect "the same arguments under the model-call kind are allowed" (Gate.decide gate asCall = Allow)
        let capability = Gate.capabilityOf save

        expect
            "the capability declares arguments and a destination, and no class"
            (capability.Signature.Holes |> List.map (fun h -> h.Addr) = [ Gate.ArgsAddress; Gate.DestinationAddress ])

        expect "the classes are the registration's" (Gate.classesOf kinds "save" = Set.singleton writes))
    case "t4: the mount check refuses an interpreter whose kinds the host does not cover, naming them" (fun expect ->
        let extra = kind "shell" [] FirstParty

        let covered =
            Interpreter.create kinds (fun _ -> failwith "unused") (fun _ _ -> failwith "unused")

        let uncovered =
            Interpreter.create (kinds @ [ extra ]) (fun _ -> failwith "unused") (fun _ _ -> failwith "unused")

        expect "covered mounts" ((Gate.mount gate covered).IsOk)

        expect
            "uncovered is refused, naming the kind"
            (match Gate.mount gate uncovered with
             | Error missing -> missing = [ "shell" ]
             | Ok _ -> false))
    case "t4: an unregistered kind is refused before anything is performed" (fun expect ->
        let narrow =
            match Gate.create [ save ] [] restrictions Gate.allowAll with
            | Ok g -> g
            | Error why -> failwith why

        expect
            "a step naming a kind the gate does not hold is denied"
            (match Gate.decide narrow (proposal user [ Call 1 ]) with
             | Deny _ -> true
             | _ -> false)

        expect "a step within the gate's kinds is allowed" (Gate.decide narrow (proposal user [ Save 1 ]) = Allow))
    case
        "t5: a grant expired by the host's clock is refused, and so is one minted under an earlier generation"
        (fun expect ->
            let run = start (Gate.decide gate)
            run.SendAs(Write 1, agent) |> ignore
            let expired = Gate.grant gate run.Runtime.Parked.Head approver 1L
            expect "presented" (run.Runtime.Approve expired)
            expect "refused as expired" (run.Runtime.Refusals = [ Denied "the grant has expired" ] && run.Model = [])
            run.SendAs(Write 2, agent) |> ignore
            let early = Gate.grant gate run.Runtime.Parked.Head approver 5000L

            let rebuilt =
                match Gate.rebuild gate kinds [ egressAllowList ] restrictions Gate.allowAll with
                | Ok g -> g
                | Error why -> failwith why

            expect "the generation moved" (rebuilt.Generation = gate.Generation + 1)
            let later = start (Gate.decide rebuilt)
            later.SendAs(Write 2, agent) |> ignore

            let stale = {
                early with
                    Parked = later.Runtime.Parked.Head.Id
            }

            expect "presented" (later.Runtime.Approve stale)

            expect
                "refused: minted under an earlier generation"
                (later.Runtime.Refusals = [ Denied "the grant was minted under an earlier registry generation" ]
                 && later.Model = []))
    case "t2: the principal-to-actor mapping is injective, with a prefix per case" (fun expect ->
        let principals = [
            User "a"
            User "host"
            User "agent:x"
            Host
            Agent("m", "1", "a")
            Agent("m", "1", "b")
            Agent("app", "1", "host")
            Agent("feed", "", "feed")
            Foreign "feed"
            Foreign "m"
            Foreign "user:a"
        ]

        let actors = principals |> List.map (Principal.toActor "app" "1")

        expect
            "distinct principals map to distinct actors"
            (List.length (List.distinct actors) = List.length principals)

        expect "a user is a human" (Principal.toActor "app" "1" (User "a") = Fuaran.Core.Actor.Human "user:a")

        expect
            "the host is the application as an agent"
            (Principal.toActor "app" "1" Host = Fuaran.Core.Actor.Agent("app", "1", "host"))

        expect
            "a foreign source is an agent with no version"
            (Principal.toActor "app" "1" (Foreign "feed") = Fuaran.Core.Actor.Agent("feed", "", "foreign:feed"))

        let ids = principals |> List.map Principal.actorId
        expect "the actor ids are distinct too" (List.length (List.distinct ids) = List.length principals))
    case
        "t6: a step decided under two ceilings is never looser than under either (the program author's and the message's)"
        (fun expect ->
            for p in proposals do
                for ceiling in [ Host; user; agent; Foreign "feed" ] do
                    let own = Gate.decide gate p
                    let other = Gate.decide gate { p with Author = ceiling }
                    let both = Gate.decideUnder gate [ ceiling ] p

                    expect
                        (sprintf
                            "under %A and %A on %A: own %A, other %A, both %A"
                            p.Author
                            ceiling
                            (List.map snd p.Effects)
                            own
                            other
                            both)
                        (rank both >= rank own && rank both >= rank other))
    case
        "Phase 856: a further ceiling is decided under its own policy and as itself acting, and never looser than before"
        (fun expect ->
            // The delegating principals: carol's policy refuses every save; mallory may not send, by a host gate
            // that reads who is acting; dave's own registry refuses a save while dave is acting. Alice, the author,
            // is permissive throughout.
            let carol = User "carol"
            let mallory = User "mallory"
            let dave = User "dave"

            let notMallory: PolicyGate<DecisionContext, Capability, (string * string) list> = {
                Policy = "mallory-sends-nothing"
                Decide =
                    fun ctx capability _ ->
                        if ctx.Actor = mallory && capability.Id = "send" then
                            PolicyDecision.deny "mallory may not send"
                        else
                            PolicyDecision.Allow
            }

            let daveActing: PolicyGate<DecisionContext, Capability, (string * string) list> = {
                Policy = "dave-saves-nothing"
                Decide =
                    fun ctx capability _ ->
                        if ctx.Actor = dave && capability.Id = "save" then
                            PolicyDecision.deny "dave may not save"
                        else
                            PolicyDecision.Allow
            }

            // A gate on the author's identity, on carol's registry: the reading the change must keep.
            let noAgentThroughCarol: PolicyGate<DecisionContext, Capability, (string * string) list> = {
                Policy = "no-agent-through-carol"
                Decide =
                    fun ctx _ _ ->
                        match ctx.Actor with
                        | Agent _ -> PolicyDecision.deny "no agent acts through carol"
                        | _ -> PolicyDecision.Allow
            }

            let delegating (principal: Principal) : Restriction list =
                match principal with
                | User "dave" -> [ Gated daveActing ]
                | User "carol" -> [ Gated noAgentThroughCarol ]
                | other -> restrictions other

            let policy (principal: Principal) (p: Proposal<Eff, NoResource>) : PolicyDecision =
                let saves =
                    p.Effects
                    |> List.exists (fun (_, e) ->
                        match e with
                        | Save _ -> true
                        | _ -> false)

                if principal = carol && saves then
                    PolicyDecision.deny "carol's policy refuses a save"
                else
                    PolicyDecision.Allow

            let strict =
                match Gate.create kinds [ egressAllowList; notMallory ] delegating policy with
                | Ok g -> g
                | Error why -> failwith why

            let denied (d: Decision) =
                match d with
                | Deny _ -> true
                | _ -> false

            expect "alice alone may save" (Gate.decide strict (proposal user [ Save 1 ]) = Allow)

            expect
                "under carol's ceiling, carol's policy refuses alice's save"
                (denied (Gate.decideUnder strict [ carol ] (proposal user [ Save 1 ])))

            expect
                "under mallory's ceiling, the host gate refuses the send as mallory's"
                (denied (Gate.decideUnder strict [ mallory ] (proposal user [ Send("trusted.example", 2) ])))

            expect
                "under dave's ceiling, dave's own registry refuses the save as dave's"
                (denied (Gate.decideUnder strict [ dave ] (proposal user [ Save 3 ])))

            expect
                "under a permissive ceiling the step is allowed"
                (Gate.decideUnder strict [ Host ] (proposal user [ Save 4 ]) = Allow)

            expect
                "carol's gate on the author's identity is still read: an agent's step under carol's ceiling is refused"
                (denied (Gate.decideUnder strict [ carol ] (proposal agent [ Call 5 ])))

            // With a grant presented, a ceiling's denial is not lifted: carol's policy still refuses the save.
            let parked = proposal agent [ Save 6 ]

            let granted = {
                parked with
                    Grant = Some(Grant.mint 1 parked approver 5000L strict.Generation)
            }

            expect "the grant alone allows the agent's save" (Gate.decide strict granted = Allow)
            expect "carol's ceiling refuses it, grant or none" (denied (Gate.decideUnder strict [ carol ] granted))

            // For every step and every ceiling: never looser than the ceiling deciding the step as its author.
            for p in proposals do
                for ceiling in [ Host; user; agent; Foreign "feed"; carol; mallory; dave ] do
                    let asAuthor = Gate.decide strict { p with Author = ceiling }
                    let both = Gate.decideUnder strict [ ceiling ] p

                    expect
                        (sprintf
                            "under %A and %A on %A: as author %A, both %A"
                            p.Author
                            ceiling
                            (List.map snd p.Effects)
                            asAuthor
                            both)
                        (rank both >= rank asAuthor))
    case
        "Phase 900: two principals supervised for a class by ApprovalFor cannot approve each other's steps of it"
        (fun expect -> mutualApproval gate expect)
    case
        "Phase 900: two principals whose own Gated restriction asks approval cannot approve each other's steps"
        (fun expect ->
            let asked (principal: Principal) : Restriction list =
                match principal with
                | Agent _ -> [ Gated asksOfSaves ]
                | _ -> []

            mutualApproval (gateWith asked [ egressAllowList ] Gate.allowAll) expect

            // The approver's gate is read with the approver acting and no grant in hand.
            let seen = ResizeArray<Principal * bool>()

            let watching: PolicyGate<DecisionContext, Capability, (string * string) list> = {
                Policy = "asks-of-the-second-agent-acting"
                Decide =
                    fun ctx _ _ ->
                        seen.Add(ctx.Actor, ctx.Grant.IsSome)

                        if ctx.Actor = secondAgent then
                            PolicyDecision.NeedsApproval
                        else
                            PolicyDecision.Allow
            }

            let watched (principal: Principal) : Restriction list =
                if principal = secondAgent then
                    [ Gated watching ]
                elif principal = agent then
                    [ ApprovalFor(Set.singleton writes) ]
                else
                    []

            expect
                "a gate that asks only of its own principal acting refuses that principal's approval"
                (refusedByApprover (approvedUnder (gateWith watched [] Gate.allowAll) [] secondAgent agent [ Save 1 ]))

            expect "it was read as the approver acting, with no grant" (seen.Contains((secondAgent, false))))
    case
        "Phase 900: an approver's ask is not hidden by a restriction of its own that refuses an ungranted step"
        (fun expect ->
            // Joined with the ask, this gate's denial would be the whole answer with no grant in hand, and with the
            // grant presented it allows: read through the join, the ask beside it would never be seen.
            let onlyGranted: PolicyGate<DecisionContext, Capability, (string * string) list> = {
                Policy = "only-a-granted-step"
                Decide =
                    fun ctx _ _ ->
                        match ctx.Grant with
                        | Some _ -> PolicyDecision.Allow
                        | None -> PolicyDecision.deny "no grant"
            }

            let restricted (extra: Restriction list) (principal: Principal) : Restriction list =
                if principal = secondAgent then
                    Gated onlyGranted :: extra
                elif principal = agent then
                    [ ApprovalFor(Set.singleton writes) ]
                else
                    []

            let approve extra =
                approvedUnder (gateWith (restricted extra) [] Gate.allowAll) [] secondAgent agent [ Save 1 ]

            expect "the gate alone asks nothing, so its principal approves" (approve [] = Allow)

            expect
                "beside ApprovalFor the ask is read"
                (refusedByApprover (approve [ ApprovalFor(Set.singleton writes) ])))
    case "Phase 900: a principal with no restriction approves a supervised principal's step" (fun expect ->
        for who in [ approver; Host ] do
            for author in [ agent; secondAgent ] do
                let decided = approvedUnder gate [] who author [ Save 1; Call 2 ]
                expect (sprintf "%A approves %A's save: %A" who author decided) (decided = Allow))
    case
        "Phase 900: an approver supervised for another class only approves, unless the step asks for that class too"
        (fun expect ->
            let split (principal: Principal) : Restriction list =
                if principal = agent then
                    [ ApprovalFor(Set.singleton writes) ]
                elif principal = secondAgent then
                    [ ApprovalFor(Set.singleton egress) ]
                else
                    []

            let g = gateWith split [ egressAllowList ] Gate.allowAll
            expect "supervised for egress, approves a save" (approvedUnder g [] secondAgent agent [ Save 1 ] = Allow)

            expect
                "supervised for writes, approves a send"
                (approvedUnder g [] agent secondAgent [ Send("trusted.example", 1) ] = Allow)

            expect
                "one invocation of the approver's class is enough, wherever it stands in the step"
                ([
                    [ Save 1; Send("trusted.example", 2) ]
                    [ Send("trusted.example", 2); Save 1 ]
                 ]
                 |> List.forall (fun step -> refusedByApprover (approvedUnder g [] secondAgent agent step))))
    case
        "Phase 900: under a host gate, or a policy, that asks of every principal, an unrestricted approver approves"
        (fun expect ->
            let asksEveryone (_: Principal) (_: Proposal<Eff, NoResource>) = PolicyDecision.NeedsApproval

            for what, g in
                [
                    "a host gate", gateWith restrictions [ egressAllowList; asksOfSaves ] Gate.allowAll
                    "the policy", gateWith restrictions [ egressAllowList ] asksEveryone
                ] do
                expect
                    (sprintf "%s asks of a user's own save" what)
                    (Gate.decide g (proposal user [ Save 1 ]) = NeedsApproval)

                for author in [ user; Host; agent ] do
                    expect
                        (sprintf "%s: an unrestricted user approves %A's save" what author)
                        (approvedUnder g [] approver author [ Save 1 ] = Allow)

                expect
                    (sprintf "%s: a supervised agent still cannot" what)
                    (refusedByApprover (approvedUnder g [] agent user [ Save 1 ])))
    case "Phase 900: a denial the author's decision gives is reported before the approver's own ask" (fun expect ->
        expect
            "a supervised author presenting its own grant"
            (approvedUnder gate [] agent agent [ Save 1 ] = Deny "the author of a step cannot approve it")

        let parked = proposal agent [ Save 1 ]

        expect
            "an expired grant from a supervised approver"
            (Gate.decide gate {
                parked with
                    Grant = Some(Grant.mint 1 parked secondAgent 1L gate.Generation)
            } = Deny "the grant has expired"))

    case
        "Phase 960: steps within an approval budget park as they do today, and the step past it is denied by name, whole, and not parked"
        (fun expect ->
            let budget = budgetFor (ApprovalLimit.PerSession 2) (ApprovalLimit.PerSession 2)
            let run = runOn 256 budget.Attach
            expect "the first step parks" (asking run agent 1 = (1, []))
            expect "the second step parks" (asking run agent 2 = (2, []))
            expect "both asks count" (budget.Count(agent, run.Now.Value) = 2)
            let waiting = run.Runtime.Parked
            let third = asking run agent 3

            expect
                (sprintf "the third is denied with the budget's reason and not parked: %A" third)
                (third = (2, [ spent ]))

            expect "the steps already waiting stay as they were" (run.Runtime.Parked = waiting)
            expect "nothing of it is installed or performed" (run.Runtime.Model = [] && run.Performed.Count = 0)
            expect "a denied step is no ask" (budget.Count(agent, run.Now.Value) = 2)

            expect
                "it is reported as any refusal is"
                (match List.ofSeq run.Reports with
                 | [ StepRefused(Step e, Denied reason) ] -> e.Msg = Write 3 && reason = Gate.ApprovalBudgetSpent
                 | _ -> false)

            expect
                "and recorded as any refusal is"
                ((Seq.last run.Records).Outcome = Refused("denied: " + Gate.ApprovalBudgetSpent))

            // The budget bounds the asking, never the answer: the steps put to a person are still theirs to approve.
            expect
                "a step that parked within the budget still commits with its grant"
                (run.Runtime.Approve(Gate.grant gate waiting.[0] approver 5000L)
                 && run.Runtime.Model = [ 1 ])

            expect "and one may be rejected" (run.Runtime.Reject waiting.[1].Id)

            // A decision that still asks with a grant in hand is the runtime's to refuse, under its own reason.
            let granted = {
                waiting.[1].Proposal with
                    Grant = Some(Gate.grant gate waiting.[1] approver 5000L)
            }

            expect
                "a step presented with a grant is not the budget's to deny"
                (budget.Decide (fun _ -> NeedsApproval) granted = NeedsApproval
                 && budget.Decide (fun _ -> NeedsApproval) waiting.[1].Proposal = Deny Gate.ApprovalBudgetSpent)

            let fourth = asking run agent 4

            expect
                (sprintf "an ask is spent whatever became of the step: %A" fourth)
                (fst fourth = 0 && List.last (snd fourth) = spent))
    case "Phase 960: one principal's spent budget leaves another's untouched" (fun expect ->
        let budget = budgetFor (ApprovalLimit.PerSession 1) (ApprovalLimit.PerSession 2)
        let run = runOn 256 budget.Attach
        asking run agent 1 |> ignore
        expect "the agent's second is denied" (asking run agent 2 = (1, [ spent ]))
        expect "the other agent's first parks" (asking run secondAgent 3 = (2, [ spent ]))
        expect "and its second" (asking run secondAgent 4 = (3, [ spent ]))
        expect "its third is denied under its own limit" (asking run secondAgent 5 = (3, [ spent; spent ]))

        expect
            "each has its own count"
            (budget.Count(agent, run.Now.Value) = 1
             && budget.Count(secondAgent, run.Now.Value) = 2))
    case
        "Phase 960: a step that puts nothing to a person costs nothing: allowed, denied outright, previewed, or refused at the parked bound"
        (fun expect ->
            let budget = budgetFor (ApprovalLimit.PerSession 1) (ApprovalLimit.PerSession 3)
            let run = runOn 2 budget.Attach

            for n in 1..3 do
                run.Runtime.Dispatch(Ask n, agent) |> ignore

            expect "the agent's model calls are allowed outright" (run.Performed.Count = 3)
            run.Runtime.Dispatch(Post("evil.example", 1), agent) |> ignore

            let policyReason =
                match run.Runtime.Refusals with
                | [ Denied reason ] -> reason
                | _ -> ""

            expect "a step the gate denies is denied" (policyReason <> "" && policyReason <> Gate.ApprovalBudgetSpent)

            let preview () =
                (run.Runtime.Preview(
                    {
                        At = run.Now.Value
                        Sequence = run.Runtime.Sequence + 1L
                        Seed = 1UL
                    },
                    Write 9,
                    agent
                ))
                    .Decision

            for _ in 1..3 do
                expect "a preview within the budget says the step needs approval" (preview () = Some NeedsApproval)

            expect "none of it counted" (budget.Count(agent, run.Now.Value) = 0)
            expect "so the one ask is still there" (fst (asking run agent 4) = 1)

            expect
                "a preview past the budget says what the step would meet"
                (preview () = Some(Deny Gate.ApprovalBudgetSpent))

            run.Runtime.Dispatch(Post("evil.example", 2), agent) |> ignore

            expect
                "past the budget a policy's denial keeps its own reason"
                (List.last run.Runtime.Refusals = Denied policyReason)

            run.Runtime.Dispatch(Ask 5, agent) |> ignore
            expect "and an allowed step is still allowed" (run.Performed.Count = 4)

            expect "the other agent's first fills the two places" (fst (asking run secondAgent 6) = 2)
            let atBound = asking run secondAgent 7

            expect
                "at the parked bound the step is refused as it is without a budget"
                (fst atBound = 2
                 && List.last (snd atBound) = Denied "2 steps already await approval, the most the host allows")

            expect "and was put to nobody, so it does not count" (budget.Count(secondAgent, run.Now.Value) = 1))
    case "Phase 960: a budget over a span of the clock recovers when the span has passed" (fun expect ->
        let budget = budgetFor (ApprovalLimit.PerSpan(2, 100L)) (ApprovalLimit.PerSession 1)
        let run = runOn 256 budget.Attach

        let at (now: int64) (n: int) =
            run.Now.Value <- now
            let before = run.Runtime.Parked.Length
            let after, refusals = asking run agent n
            after = before + 1, List.length refusals

        expect "parks at 1000" (at 1000L 1 = (true, 0))
        expect "parks at 1040" (at 1040L 2 = (true, 0))
        expect "denied at 1099, both asks inside the span" (at 1099L 3 = (false, 1))
        expect "one ask counts at 1100" (budget.Count(agent, 1100L) = 1)
        expect "parks at 1100: the first ask is a whole span old" (at 1100L 4 = (true, 1))
        expect "denied at 1139" (at 1139L 5 = (false, 2))
        expect "parks at 1140" (at 1140L 6 = (true, 2))
        expect "no denied step was counted" (budget.Count(agent, 1140L) = 2)
        expect "none counts once the span has passed over them all" (budget.Count(agent, 1240L) = 0)
        run.Now.Value <- 9000L
        expect "a budget for the session parks its one" (snd (asking run secondAgent 7) |> List.length = 2)
        run.Now.Value <- 900000L
        expect "and never recovers" (snd (asking run secondAgent 8) |> List.length = 3))
    case
        "Phase 960: a host with no budget, or none for the principal, decides and records what it does today"
        (fun expect ->
            let script (run: BudgetRun) =
                for msg, author in
                    [
                        Write 1, agent
                        Write 2, user
                        Ask 3, agent
                        Post("evil.example", 4), agent
                        Write 5, agent
                        Write 6, secondAgent
                        Write 7, agent
                    ] do
                    run.Now.Value <- run.Now.Value + 1L
                    run.Runtime.Dispatch(msg, author) |> ignore

                run.Runtime.Approve(Gate.grant gate run.Runtime.Parked.Head approver 5000L)
                |> ignore

                run.Runtime.Reject run.Runtime.Parked.Head.Id |> ignore

                List.ofSeq run.Records,
                List.ofSeq run.Performed,
                run.Runtime.Model,
                run.Runtime.Refusals,
                (run.Runtime.Parked |> List.map (fun p -> p.Id, p.Envelope))

            let plain = script (runOn 3 id)
            expect "no limit for anyone" (script (runOn 3 (ApprovalBudget(fun _ -> None).Attach)) = plain)

            expect
                "a limit no principal reaches"
                (script (runOn 3 (budgetFor (ApprovalLimit.PerSession 3) (ApprovalLimit.PerSpan(1, 1L))).Attach) = plain))
    case "Phase 960: a limit of no asks asks nobody, and a span that cannot pass counts every ask" (fun expect ->
        for none in [ 0; -1 ] do
            for limit in [ ApprovalLimit.PerSession none; ApprovalLimit.PerSpan(none, 100L) ] do
                let run = runOn 256 (budgetFor limit limit).Attach
                expect (sprintf "%A denies the first ask" limit) (asking run agent 1 = (0, [ spent ]))

        for span in [ 0L; -5L ] do
            let limit = ApprovalLimit.PerSpan(1, span)
            let run = runOn 256 (budgetFor limit limit).Attach
            expect (sprintf "%A allows one ask" limit) (asking run agent 1 = (1, []))
            run.Now.Value <- 900000L
            expect (sprintf "%A never recovers" limit) (asking run agent 2 = (1, [ spent ])))
    case "Phase 960: a step noted twice is one ask" (fun expect ->
        let budget = budgetFor (ApprovalLimit.PerSession 2) (ApprovalLimit.PerSession 2)
        let run = runOn 256 budget.Attach
        asking run agent 1 |> ignore
        budget.Asked(agent, run.Runtime.Sequence, run.Now.Value)
        expect "counted once" (budget.Count(agent, run.Now.Value) = 1)
        expect "so the second still parks" (asking run agent 2 = (2, []))
        expect "and the third does not" (asking run agent 3 = (2, [ spent ])))
    case
        "a step with no invocation asks the host for no restriction, and every other part of its decision stands"
        (fun expect ->
            let mallory = User "mallory"
            let carol = User "carol"
            let mutable asked = 0

            // Every principal is restricted to nothing: an invocation of any kind would be refused.
            let counted (_: Principal) =
                asked <- asked + 1
                [ Only Set.empty; ApprovalFor(Set.ofList [ writes; egress ]) ]

            let policy (principal: Principal) (_: Proposal<Eff, NoResource>) =
                if principal = mallory then
                    PolicyDecision.deny "mallory takes no step"
                elif principal = carol then
                    PolicyDecision.NeedsApproval
                else
                    PolicyDecision.Allow

            let g = gateWith counted [] policy
            let idle (author: Principal) = proposal author []

            // With a grant from `who`, for the step of `author`.
            let granted author who = {
                idle author with
                    Grant = Some(Grant.mint 1 (idle author) who 5000L g.Generation)
            }

            let withGrant (change: Grant -> Grant) =
                let p = granted carol approver

                {
                    p with
                        Grant = Option.map change p.Grant
                }

            let refusal (d: Decision) =
                match d with
                | Deny reason -> reason
                | other -> sprintf "%A" other

            let stopping = {
                idle user with
                    Stops = [ ResourceKey.constant "gone" ]
            }

            for name, decided, wanted in
                [
                    "no policy against it", Gate.decide g (idle user), "Allow"
                    "a step that only stops", Gate.decide g stopping, "Allow"
                    "the policy refuses the author", Gate.decide g (idle mallory), "mallory takes no step"
                    "the policy asks approval", Gate.decide g (idle carol), "NeedsApproval"
                    "a grant lifts the ask", Gate.decide g (granted carol approver), "Allow"
                    "an expired grant",
                    Gate.decide g (withGrant (fun grant -> { grant with ExpiresAt = 1000L })),
                    "the grant has expired"
                    "a grant of another generation",
                    Gate.decide g (withGrant (fun grant -> { grant with Generation = 7 })),
                    "the grant was minted under an earlier registry generation"
                    "the author approves its own step",
                    Gate.decide g (granted carol carol),
                    "the author of a step cannot approve it"
                    "the policy refuses the approver", Gate.decide g (granted carol mallory), "mallory takes no step"
                    "the policy refuses a ceiling",
                    Gate.decideUnder g [ user; mallory ] (idle user),
                    "mallory takes no step"
                    "the policy asks approval of a ceiling", Gate.decideUnder g [ carol ] (idle user), "NeedsApproval"
                    "a ceiling and a grant", Gate.decideUnder g [ carol ] (granted carol approver), "Allow"
                ] do
                expect (sprintf "%s: %A" name decided) (refusal decided = wanted)

            // The approver's own policy is read apart from the author's: it refuses a step the author's allows.
            let byApprover = Gate.decide g (granted user mallory)
            expect (sprintf "an approver the policy refuses: %A" byApprover) (byApprover <> Allow)
            expect (sprintf "the host was asked for no restriction, and was asked %d times" asked) (asked = 0)

            let run = start (Gate.decide g)
            run.SendAs(Nop, agent) |> ignore
            expect (sprintf "nor by a runtime's step with no effect: %d" asked) (asked = 0)

            expect "an effect is refused" (Gate.decide g (proposal user [ Call 1 ]) <> Allow)
            expect "and for that the host was asked" (asked > 0)
            asked <- 0

            let starting = {
                idle user with
                    Starts = [ ResourceKey.constant "new", describe (Call 1), NoResource ]
            }

            expect "a start is an invocation, and is refused" (Gate.decide g starting <> Allow)
            expect "and for that the host was asked too" (asked > 0))
    case "a restriction the host changes between two steps decides the second" (fun expect ->
        let saved (author: Principal) n = proposal author [ Save n ]
        let none: Restriction list = []
        let approval = [ ApprovalFor(Set.singleton writes) ]
        let refusing = [ Refusing(Set.singleton writes) ]
        let without = [ Only(Set.singleton "model-call") ]
        let gated = [ Gated asksOfSaves ]
        let mutable answer = none

        // What each answer decides, one decision function held throughout, as a runtime holds it.
        let g = gateWith (fun _ -> answer) [] Gate.allowAll
        let decide = Gate.decide g
        let under = Gate.decideUnder g [ agent ]

        let steps =
            [
                "none", none, 0
                "approval for the class", approval, 1
                "the class refused", refusing, 2
                "none again", none, 0
                "the same list as before", approval, 1
                "an equal list, made anew", [ ApprovalFor(Set.singleton writes) ], 1
                "the kind unregistered", without, 2
                "a gate of the host's", gated, 1
                "the first list again", approval, 1
                "lifted", none, 0
            ]
            // More lists than are kept, each refusing or allowing in turn.
            @ [
                for i in 1..30 ->
                    if i % 2 = 0 then
                        sprintf "list %d" i, [ Only(Set.ofList [ "save"; string i ]) ], 0
                    else
                        sprintf "list %d" i, [ Only(Set.ofList [ "model-call"; string i ]) ], 2
            ]
            @ [ "the class refused, long after", refusing, 2; "and lifted", none, 0 ]

        for name, now, wanted in steps do
            answer <- now

            for author in [ user; agent ] do
                let decided = decide (saved author 1)
                expect (sprintf "%s, for %A: %A" name author decided) (rank decided = wanted)
                let ceiling = under (saved author 1)
                expect (sprintf "%s, for %A under a ceiling: %A" name author ceiling) (rank ceiling = wanted)

        // Through a runtime: the same change, between two messages of one author.
        answer <- none
        let run = start (Gate.decide g)
        run.SendAs(Write 1, agent) |> ignore
        answer <- refusing
        run.SendAs(Write 2, agent) |> ignore
        answer <- approval
        run.SendAs(Write 3, agent) |> ignore
        answer <- none
        run.SendAs(Write 4, agent) |> ignore
        expect (sprintf "the runtime committed %A" run.Model) (run.Model = [ 1; 4 ])
        expect "and parked the one that needed approval" (parkedAuthor run = [ agent ]))
    case "two principals given one list, and one given two, are each decided by the list given" (fun expect ->
        let approval = [ ApprovalFor(Set.singleton writes) ]
        let refusing = [ Refusing(Set.singleton writes) ]
        let mutable asks = 0

        let restrictions (principal: Principal) =
            match principal with
            | Agent(_, _, "assistant") -> approval
            | Agent _ -> refusing
            | Foreign _ -> approval
            | _ ->
                asks <- asks + 1
                if asks % 2 = 0 then refusing else approval

        let decide = Gate.decide (gateWith restrictions [] Gate.allowAll)

        for _ in 1..3 do
            let ranks =
                [ agent; secondAgent; Foreign "feed"; agent; user; user ]
                |> List.map (fun author -> rank (decide (proposal author [ Save 1 ])))

            expect (sprintf "the ranks are %A" ranks) (ranks = [ 1; 2; 1; 1; 1; 2 ]))
    case "of two kinds with one id, a gate reads the classes of the first" (fun expect ->
        // `Gate.create` refuses a repeated id; a gate is a record, and a host can write one that holds two.
        let harmless = { save with Classes = Set.empty }

        for name, held, wanted in
            [
                "the writing one first", [ modelCall; save; harmless ], NeedsApproval
                "the harmless one first", [ modelCall; harmless; save ], Allow
            ] do
            let g = {
                gateWith (fun _ -> [ ApprovalFor(Set.singleton writes) ]) [] Gate.allowAll with
                    Kinds = held
            }

            let decide = Gate.decide g

            for n in 1..2 do
                let decided = decide (proposal user [ Save n ])
                expect (sprintf "%s: %A" name decided) (decided = wanted)

            expect
                (sprintf "%s, as Gate.classesOf reads it" name)
                ((Gate.classesOf held "save").IsEmpty = (wanted = Allow)))
]

/// What a decision builds, counted.
let private allocations: Case list =
#if FABLE_COMPILER
    []
#else
    [
        // .NET only: what is counted is the bytes a decision allocates, which Node does not report.
        case "a list of restrictions answered again is not turned into a registry again" (fun expect ->
            let many = [
                for i in 1..400 ->
                    {
                        modelCall with
                            Id = "module/effect-" + string i
                    }
            ]

            let ids = Set.ofList [ for k in many.Tail -> k.Id ]
            let held = [ Only ids ]

            let decideOver (restrictions: Principal -> Restriction list) : Decide<Eff, NoResource> =
                match Gate.create many [] restrictions Gate.allowAll with
                | Ok g -> Gate.decide g
                | Error why -> failwith why

            let step = {
                proposal user [] with
                    Effects = [
                        {
                            Kind = many.[1].Id
                            Args = None
                            Destination = Local
                        },
                        Call 1
                    ]
            }

            let allocatedBy (decide: Decide<Eff, NoResource>) =
                expect "the step is allowed" (decide step = Allow)
                let before = System.GC.GetAllocatedBytesForCurrentThread()

                for _ in 1..50 do
                    decide step |> ignore

                System.GC.GetAllocatedBytesForCurrentThread() - before

            let again = allocatedBy (decideOver (fun _ -> held))
            let anew = allocatedBy (decideOver (fun _ -> [ Only ids ]))

            expect
                (sprintf "fifty steps allocate %d bytes under one list, and %d under one made for each" again anew)
                (again * 10L < anew))
    ]
#endif

let cases: Case list = decisions @ allocations
