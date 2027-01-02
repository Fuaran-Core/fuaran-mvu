// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 Diametrical Ltd

/// The models' cross-host fingerprint: the seven extracted models driven over one fixed generated
/// corpus, every answer folded into one number. The .NET host and the Fable runner both compute it and
/// hold it to `expected`, so Fable's transpilation of each model is held to the .NET run of it. This
/// file reaches the extracted modules and nothing else (it sits in the Fable oracle directory, which the
/// proof leg's independence guard holds to that rule), so it names no library module: its generator and
/// its fold are written out.
module OracleFingerprint

/// The fingerprint the two hosts last agreed on. A model edit that changes any answer moves it, and the
/// leg says so on both hosts.
let expected: bigint = 470828170I

let private modulus: bigint = 1000000007I

let private fold (h: bigint) (code: bigint) : bigint = (h * 31I + code) % modulus

/// A linear congruential step over bigint, the same on both hosts.
let private next (state: bigint) : bigint =
    (state * 1103515245I + 12345I) % 2147483648I

let rec private drainOps (state: bigint) (n: int) (acc: Drain.op<bigint> list) : Drain.op<bigint> list =
    if n = 0 then
        acc
    else
        let s = next state
        let op = if s % 10I < 6I then Drain.Push(s % 1000I) else Drain.Pop
        drainOps s (n - 1) (op :: acc)

let rec private ringOps (state: bigint) (n: int) (acc: FixedRing.op<bigint> list) : FixedRing.op<bigint> list =
    if n = 0 then
        acc
    else
        let s = next state

        let op =
            if s % 10I < 6I then
                FixedRing.Push(s % 1000I)
            else
                FixedRing.Pop

        ringOps s (n - 1) (op :: acc)

let private drainCode (o: Drain.opt<Drain.slot<bigint>>) : bigint =
    match o with
    | Drain.ONone -> 1I
    | Drain.OSome Drain.Placeholder -> 2I
    | Drain.OSome(Drain.Written v) -> 3I + v

let private ringCode (o: FixedRing.out<bigint>) : bigint =
    match o with
    | FixedRing.Popped FixedRing.ONone -> 1I
    | FixedRing.Popped(FixedRing.OSome FixedRing.Placeholder) -> 2I
    | FixedRing.Popped(FixedRing.OSome(FixedRing.Written v)) -> 3I + v
    | FixedRing.Pushed true -> 5000I
    | FixedRing.Pushed false -> 5001I

let rec private foldAll (code: 'a -> bigint) (h: bigint) (outs: 'a list) : bigint =
    match outs with
    | [] -> h
    | o :: rest -> foldAll code (fold h (code o)) rest

let rec private entries (state: bigint) (key: bigint) (n: int) : KeyedDiff.entry<bigint, bigint> list =
    if n = 0 then
        []
    else
        let s = next state

        if s % 2I = 0I then
            {
                KeyedDiff.entry.key = key
                KeyedDiff.entry.description = s % 3I
            }
            :: entries s (key + 1I) (n - 1)
        else
            entries s (key + 1I) (n - 1)

let rec private withoutKeysOf
    (running: KeyedDiff.entry<bigint, bigint> list)
    (xs: KeyedDiff.entry<bigint, bigint> list)
    =
    match xs with
    | [] -> []
    | e :: rest ->
        match KeyedDiff.lookup e.key running with
        | KeyedDiff.ONone -> e :: withoutKeysOf running rest
        | KeyedDiff.OSome _ -> withoutKeysOf running rest

let private entryCode (e: KeyedDiff.entry<bigint, bigint>) : bigint = 7I + e.key * 10I + e.description

let private keyCode (k: bigint) : bigint = 11I + k

let private actionCode (a: KeyedDiff.action<bigint, bigint>) : bigint =
    match a with
    | KeyedDiff.Stop k -> 100I + k
    | KeyedDiff.Start(k, d) -> 200I + k * 10I + d

let private diffRound (h: bigint) (seed: bigint) : bigint =
    let running = entries seed 0I 8
    let held = withoutKeysOf running (entries (seed + 1I) 0I 8)
    let wanted = entries (seed + 2I) 0I 8
    let plan = KeyedDiff.plan_of running held wanted

    let after =
        KeyedDiff.apply (fun k d -> (k + d + seed) % 3I <> 0I) running held wanted

    let h1 = foldAll keyCode h plan.stops
    let h2 = foldAll keyCode h1 plan.keeps
    let h3 = foldAll entryCode h2 plan.starts
    let h4 = foldAll actionCode h3 (KeyedDiff.sequence plan)
    let h5 = foldAll entryCode h4 after.first
    foldAll entryCode h5 after.second

/// The step machine's subject, in the extraction's own types: a deterministic `update` with a few effects
/// and follow-ups per message (one message loops, so runs over the chain's fuel), resources read off the
/// model, and a decision read off the proposal's sums. The Fable runner's outright checks use these too.
/// Written out without the List module, as this directory's independence guard requires.
let rec private effectsFrom (m: bigint) (n: bigint) : StepChain.step<bigint, bigint> list =
    if n <= 0I then
        []
    else
        StepChain.Do(m + n - 1I) :: effectsFrom m (n - 1I)

let rec private revOnto (acc: 'a list) (xs: 'a list) : 'a list =
    match xs with
    | [] -> acc
    | x :: rest -> revOnto (x :: acc) rest

let rec private appendSteps
    (xs: StepChain.step<bigint, bigint> list)
    (ys: StepChain.step<bigint, bigint> list)
    : StepChain.step<bigint, bigint> list =
    match xs with
    | [] -> ys
    | x :: rest -> x :: appendSteps rest ys

let stepUpdate (m: bigint) (x: bigint) : StepChain.pair<bigint, StepChain.step<bigint, bigint> list> =
    let m' = (m * 31I + x + 7I) % 1000I
    let h = (m' * 17I + x) % 10I
    let effects = revOnto [] (effectsFrom m' (h % 3I))

    let follows =
        if x = 42I then
            [ StepChain.Then 42I ]
        elif h = 4I then
            [ StepChain.Then((x + 1I) % 50I) ]
        elif h = 9I && x < 25I then
            [ StepChain.Then(x + 1I); StepChain.Then(x + 2I) ]
        else
            []

    {
        StepChain.pair.first = m'
        StepChain.pair.second = appendSteps effects follows
    }

let rec private wantsFrom (bits: bigint) (desc: bigint) (k: bigint) (p: bigint) : StepMachine.want list =
    if k > 2I then
        []
    else
        let rest = wantsFrom bits desc (k + 1I) (p * 2I)

        if (bits / p) % 2I = 1I then
            {
                StepMachine.want.wkey = k
                StepMachine.want.wdesc = desc
            }
            :: rest
        else
            rest

let stepResources (m: bigint) : StepMachine.want list =
    wantsFrom (m / 7I) ((m / 50I) % 2I) 0I 1I

let rec private sumAll (xs: bigint list) : bigint =
    match xs with
    | [] -> 0I
    | x :: rest -> x + sumAll rest

let rec private count (xs: 'a list) : bigint =
    match xs with
    | [] -> 0I
    | _ :: rest -> 1I + count rest

let stepDecide (p: StepMachine.proposal<bigint>) : StepMachine.decision =
    let verdict = (sumAll p.effects + count p.starts + count p.stops + 3I) % 11I

    if verdict = 0I then StepMachine.Deny
    elif verdict = 1I then StepMachine.Park
    else StepMachine.Allow

let private envelopeCode (e: StepMachine.envelope<bigint>) : bigint = 13I + e.seq * 100I + e.msg

let private instCode (r: StepMachine.inst) : bigint =
    17I + r.ikey * 100I + r.idesc * 10I + r.tok

/// Thirty operations over the step machine from one seed: dispatches from outside and through instance
/// tokens, a termination near the end, then every observable folded in.
let private machineRound (h: bigint) (seed: bigint) : bigint =
    let rec go (st: StepMachine.st<bigint, bigint, bigint>) (state: bigint) (n: int) (refusals: bigint) =
        if n = 0 then
            st, refusals
        else
            let s = next state

            let src =
                if s % 4I = 0I then
                    StepMachine.FromInstance((s / 4I) % 6I + 1I)
                else
                    StepMachine.External

            if n = 3 then
                go (StepMachine.terminate st) s (n - 1) refusals
            else
                let r =
                    StepMachine.dispatch false 0I 1000I 8I stepUpdate stepResources stepDecide st (s % 50I) src

                go r.first s (n - 1) (if r.second then refusals else refusals + 1I)

    let st, refusals = go (StepMachine.initial 0I) seed 30 0I
    let h1 = fold h st.model
    let h2 = foldAll (fun (e: bigint) -> 3I + e) h1 st.handed
    let h3 = foldAll (fun (x: bigint) -> 5I + x) h2 st.refused
    let h4 = foldAll envelopeCode h3 st.parked
    let h5 = foldAll instCode h4 st.running
    let h6 = foldAll (fun (t: bigint) -> 7I + t) h5 st.live
    let h7 = fold h6 st.renders
    let h8 = fold h7 st.next_seq
    fold h8 refusals

/// The gate's subject in the extraction's types: four kinds with their classes, the host's gate refusing kind 3 at
/// an argument of seven or more, restrictions and requests drawn from the state, a grant on every other round.
let private authorityKinds: Authority.kind list = [
    {
        Authority.kind.kid = 0I
        Authority.kind.classes = [ 0I ]
    }
    {
        Authority.kind.kid = 1I
        Authority.kind.classes = [ 1I ]
    }
    {
        Authority.kind.kid = 2I
        Authority.kind.classes = [ 0I; 1I ]
    }
    {
        Authority.kind.kid = 3I
        Authority.kind.classes = []
    }
]

let private authorityHostGate (_: Authority.ctx) (i: Authority.invocation) : Authority.verdict =
    if i.ikind = 3I && i.iargs >= 7I then
        Authority.Refuse
    else
        Authority.Permit

/// The join as Core defines it, written out: the argument of the larger rank, the left on a tie. The fingerprint
/// reaches no library, so Core's own join is handed to the model by the differential, not here.
let private joinMax (a: Authority.verdict) (b: Authority.verdict) : Authority.verdict =
    if Authority.rank b > Authority.rank a then b else a

let rec private restrictionsFrom (state: bigint) (n: bigint) : Authority.restriction list =
    if n <= 0I then
        []
    else
        let s = next state

        let r =
            if s % 4I = 0I then
                Authority.Only [ s % 3I; (s / 3I) % 4I ]
            elif s % 4I = 1I then
                Authority.ApprovalFor [ s % 2I ]
            elif s % 4I = 2I then
                Authority.Refusing [ (s / 2I) % 2I ]
            else
                Authority.Custom(fun _ i ->
                    if i.ikind = 2I && i.iargs % 2I = 1I then
                        Authority.Refuse
                    else
                        Authority.Permit)

        r :: restrictionsFrom s (n - 1I)

let rec private requestFrom (state: bigint) (n: bigint) : Authority.invocation list =
    if n <= 0I then
        []
    else
        let s = next state

        {
            Authority.invocation.ikind = s % 6I
            Authority.invocation.iargs = (s / 6I) % 10I
        }
        :: requestFrom s (n - 1I)

let private verdictCode (v: Authority.verdict) : bigint =
    match v with
    | Authority.Permit -> 1I
    | Authority.Approve -> 2I
    | Authority.Refuse -> 3I

let private outcomeCode (o: Authority.outcome) : bigint =
    match o with
    | Authority.Committed -> 4I
    | Authority.Parked -> 5I
    | Authority.Refused -> 6I

/// One round over the gate's model: a step decided for a principal with drawn restrictions, under a second
/// ceiling, as a dispatch, and as a presentation of a grant — valid, stale, expired or from another generation.
let private authorityRound (h: bigint) (seed: bigint) : bigint =
    let rs = restrictionsFrom seed (seed % 3I)
    let request = requestFrom (seed + 5I) ((seed / 7I) % 5I)

    let policy =
        if (seed / 11I) % 3I = 0I then Authority.Permit
        elif (seed / 11I) % 3I = 1I then Authority.Approve
        else Authority.Refuse

    let grant =
        if seed % 2I = 0I then
            None
        else
            Some {
                Authority.grant.gparked = 1I
                Authority.grant.grequest =
                    (if seed % 4I = 1I then
                         request
                     else
                         {
                             Authority.invocation.ikind = 0I
                             Authority.invocation.iargs = 0I
                         }
                         :: request)
                Authority.grant.gexpires = (if seed % 8I = 3I then 5I else 50I)
                Authority.grant.ggeneration = (if seed % 16I = 7I then 2I else 1I)
            }

    let ctx: Authority.ctx = {
        Authority.ctx.now = 10I
        Authority.ctx.generation = 1I
        Authority.ctx.presented = grant
    }

    let h1 =
        fold h (verdictCode (Authority.step_verdict joinMax authorityKinds authorityHostGate rs policy ctx request))

    let h2 =
        fold
            h1
            (verdictCode (
                Authority.two_ceilings
                    joinMax
                    authorityKinds
                    authorityHostGate
                    rs
                    (restrictionsFrom (seed + 1I) 1I)
                    policy
                    ctx
                    request
            ))

    let h3 =
        fold h2 (outcomeCode (Authority.decide_step joinMax authorityKinds authorityHostGate rs policy 10I 1I request))

    fold h3 (outcomeCode (Authority.present joinMax authorityKinds authorityHostGate rs policy ctx 1I request))

/// The event-sourcing model's subject: an order-sensitive fold, a decision that reads the state, and a chain hash that
/// reads every part of a record.
let deciderSubject: Decider.decider<bigint, bigint, bigint, bigint> = {
    Decider.decider.initial = 1I
    Decider.decider.decide =
        fun command state ->
            if (command + state) % 5I = 0I then Decider.Rejects state
            elif command % 7I = 0I then Decider.Events []
            else Decider.Events [ command; (command + state) % 11I; 3I ]
    Decider.decider.evolve = fun state event -> (state * 31I + event) % modulus
}

let deciderLink (seq: bigint) (prev: bigint) (actor: bigint) (fact: Decider.fact<bigint, bigint>) : bigint =
    (prev * 131I
     + seq * 17I
     + actor * 7I
     + fact.event * 3I
     + fact.key * 5I
     + fact.place * 11I
     + 1I) % modulus

let rec private deciderActs
    (state: bigint)
    (n: int)
    (acc: Decider.act<bigint, bigint, bigint> list)
    : Decider.act<bigint, bigint, bigint> list =
    if n = 0 then
        acc
    else
        let s = next state

        let act =
            if s % 10I < 4I then
                Decider.Read((s / 10I) % 3I)
            else
                Decider.Ask((s / 10I) % 3I, s % 2I = 0I, 4I, (s / 100I) % 12I, (s / 1000I) % 50I)

        deciderActs s (n - 1) (act :: acc)

let private recordCode (r: Decider.record<bigint, bigint, bigint, bigint>) : bigint =
    (r.seq
     + r.hash * 3I
     + r.prev * 5I
     + r.op.key * 7I
     + r.op.place * 11I
     + r.op.event * 13I) % modulus

let private heldCode (c: Decider.current<bigint, bigint, bigint>) : bigint =
    (c.state + c.head.at * 3I + c.head.tip * 5I + Decider.length c.keys * 7I) % modulus

let private storedCode (answer: Decider.stored<bigint, bigint, bigint, bigint, bigint, bigint>) : bigint =
    match answer with
    | Decider.SAppended(current, records) -> 1I + heldCode current + Decider.length records
    | Decider.SDuplicate existing -> 2I + existing.first
    | Decider.SAlreadyStored receipt -> 3I + receipt.at
    | Decider.SRejected why -> 4I + why
    | Decider.SStale(expected, actual) -> 5I + expected + actual
    | Decider.SDetached -> 6I

let private deciderRead: Decider.read_model<bigint, bigint, bigint> = {
    Decider.read_model.reads = fun stream -> stream <> 2I
    Decider.read_model.first_view = 1I
    Decider.read_model.apply = fun view entry -> (view * 31I + entry.position + entry.body) % modulus
}

let rec private feedOf
    (position: bigint)
    (rows: Decider.record<bigint, bigint, bigint, bigint> list)
    : Decider.entry<bigint, bigint> list =
    match rows with
    | [] -> []
    | r :: rest ->
        {
            Decider.entry.position = position
            Decider.entry.stream = r.op.key % 3I
            Decider.entry.body = r.op.event
        }
        :: feedOf (position + 1I + r.seq % 2I) rest

let private deciderRound (h: bigint) (seed: bigint) : bigint =
    let started: Decider.world<bigint, bigint, bigint, bigint, bigint> = {
        Decider.world.shared = {
            Decider.store.rows = []
            Decider.store.receipts = []
        }
        Decider.world.writers = [
            Decider.initial_of 9I deciderSubject
            Decider.initial_of 9I deciderSubject
            Decider.initial_of 9I deciderSubject
        ]
    }

    let world =
        Decider.run deciderLink 9I deciderSubject started (deciderActs (seed + 3I) 40 [])

    let h1 = foldAll recordCode h world.shared.rows
    let h2 = foldAll heldCode h1 world.writers

    let others (act: bigint) (store: Decider.store<bigint, bigint, bigint, bigint>) =
        if act = 3I then
            store
        else
            (Decider.handle_stored
                false
                deciderLink
                9I
                deciderSubject
                5I
                (100I + act)
                (seed + act)
                (Decider.rehydrate 9I deciderSubject store.rows)
                store)
                .second

    let retried =
        Decider.handle_within
            (seed % 2I = 0I)
            deciderLink
            9I
            deciderSubject
            others
            0I
            2I
            4I
            50I
            (seed + 2I)
            (Decider.rehydrate 9I deciderSubject world.shared.rows)
            world.shared

    let h3 = foldAll recordCode (fold h2 (storedCode retried.first)) retried.second.rows
    let feed = feedOf 1I retried.second.rows

    let viewed =
        Decider.catch_ups
            deciderRead
            []
            {
                Decider.checkpoint.upto = 0I
                Decider.checkpoint.view = 1I
            }
            [
                {
                    Decider.page.grown = Decider.take 5I feed
                    Decider.page.count = 3I
                }
                {
                    Decider.page.grown = Decider.drop 5I feed
                    Decider.page.count = seed % 7I
                }
                {
                    Decider.page.grown = []
                    Decider.page.count = 100I
                }
            ]

    fold (fold h3 viewed.second.upto) viewed.second.view

/// The component model's subject: `deciderSubject` behind a gate that parks one key's appends, a store that takes keys and two
/// more offers.
let componentSetup: DeciderComponent.setup<bigint, bigint, bigint, bigint, bigint, bigint, bigint, bigint> = {
    DeciderComponent.setup.link = deciderLink
    DeciderComponent.setup.genesis = 9I
    DeciderComponent.setup.d = deciderSubject
    DeciderComponent.setup.actor = 4I
    DeciderComponent.setup.encode = fun event -> event % 7I
    DeciderComponent.setup.retries = 2I
    DeciderComponent.setup.keyed = true
    DeciderComponent.setup.fuel = 1I
    DeciderComponent.setup.chain_fuel = 1I
    DeciderComponent.setup.resources = fun _ -> []
    DeciderComponent.setup.gate =
        fun proposal ->
            match proposal.effects with
            | [ DeciderComponent.AppendAt(key, _, _) ] when key = 11I -> StepMachine.Park
            | _ -> StepMachine.Allow
}

/// A component that has not started, over an empty stream with one other writer.
let componentWorld: DeciderComponent.world<bigint, bigint, bigint, bigint, bigint, bigint, bigint, bigint> = {
    DeciderComponent.world.shared = {
        Decider.world.shared = {
            Decider.store.rows = []
            Decider.store.receipts = []
        }
        Decider.world.writers = [ Decider.initial_of 9I deciderSubject ]
    }
    DeciderComponent.world.machine =
        StepMachine.initial {
            DeciderComponent.``component``.runs = 0I
            DeciderComponent.``component``.held = Decider.Nothing
            DeciderComponent.``component``.in_flight = Decider.Nothing
            DeciderComponent.``component``.last = Decider.Nothing
            DeciderComponent.``component``.faulted = false
        }
    DeciderComponent.world.items = []
    DeciderComponent.world.opening = Decider.Nothing
}

let rec private componentActs
    (state: bigint)
    (n: int)
    (acc: DeciderComponent.act_<bigint, bigint, bigint> list)
    : DeciderComponent.act_<bigint, bigint, bigint> list =
    if n = 0 then
        acc
    else
        let s = next state
        let pick = s % 20I
        let at = (s / 20I) % 2I

        let act =
            if pick < 5I then
                DeciderComponent.Says((s / 100I) % 12I, (s / 1000I) % 50I)
            elif pick < 9I then
                DeciderComponent.Performs(
                    at,
                    if s % 7I = 0I then DeciderComponent.Unsure(s % 2I = 0I)
                    elif s % 11I = 0I then DeciderComponent.Fails
                    else DeciderComponent.Clearly
                )
            elif pick < 13I then
                DeciderComponent.Answers at
            elif pick = 13I then
                DeciderComponent.Opens
            elif pick < 16I then
                DeciderComponent.IsOpened(Decider.Just((s / 20I) % 40I))
            elif pick = 16I then
                DeciderComponent.Restarts(s % 3I = 0I)
            elif pick = 17I then
                DeciderComponent.Elsewhere(Decider.Read 0I)
            else
                DeciderComponent.Elsewhere(Decider.Ask(0I, true, 5I, (s / 100I) % 12I, (s / 1000I) % 50I))

        componentActs s (n - 1) (act :: acc)

let private componentRound (h: bigint) (seed: bigint) : bigint =
    let world =
        DeciderComponent.all_happen componentSetup componentWorld (componentActs (seed + 5I) 60 [])

    let m = world.machine.model
    let h1 = foldAll recordCode h world.shared.shared.rows

    let held =
        match m.held with
        | Decider.Just current -> heldCode current
        | Decider.Nothing -> 1I

    let flight =
        match m.in_flight with
        | Decider.Just flight -> 2I + flight.key * 3I + flight.left * 5I + foldAll id 7I flight.offered
        | Decider.Nothing -> 1I

    let last =
        match m.last with
        | Decider.Nothing -> 1I
        | Decider.Just last ->
            last.first
            + match last.second with
              | DeciderComponent.OStored records -> 2I + Decider.length records
              | DeciderComponent.OAlreadyStored first -> 11I + first.first
              | DeciderComponent.ONothing -> 3I
              | DeciderComponent.ORejected why -> 13I + why
              | DeciderComponent.OBusy -> 4I
              | DeciderComponent.ONotOpen -> 5I
              | DeciderComponent.OMoved -> 6I
              | DeciderComponent.ONotStored -> 7I
              | DeciderComponent.OUnknown -> 8I

    fold (fold (fold (fold h1 held) (flight % modulus)) last) (Decider.length world.items)

let rec private rounds (h: bigint) (seed: bigint) (n: int) : bigint =
    if n = 0 then
        h
    else
        let d = Drain.run (Drain.create (seed % 5I)) (drainOps seed 120 [])
        let h1 = foldAll drainCode h d.second
        let h2 = fold h1 (d.first.write - d.first.read)
        let r = FixedRing.run (FixedRing.create (seed % 6I)) (ringOps (seed + 7I) 120 [])
        let h3 = foldAll ringCode h2 r.second
        let h4 = fold h3 (FixedRing.capacity r.first)
        let h5 = diffRound h4 seed
        let h6 = machineRound h5 seed
        let h7 = authorityRound h6 seed
        let h8 = deciderRound h7 seed
        let h9 = componentRound h8 seed
        rounds h9 (seed + 13I) (n - 1)

/// The fingerprint of the eight models over the fixed corpus: 40 rounds of a drain run, a ring run, a diff
/// round, a step-machine round (the chain is driven through the machine), a gate round, an event-sourcing round and a
/// round of the component over it each.
let fingerprint () : bigint = rounds 17I 1I 40
