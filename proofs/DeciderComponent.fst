(*
   Copyright 2026 Diametrical Ltd

   Licensed under the Apache License, Version 2.0 (the "License");
   you may not use this file except in compliance with the License.
   You may obtain a copy of the License at

       http://www.apache.org/licenses/LICENSE-2.0

   Unless required by applicable law or agreed to in writing, software
   distributed under the License is distributed on an "AS IS" BASIS,
   WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
   See the License for the specific language governing permissions and
   limitations under the License.
*)

/// Phase 875 — an aggregate as a component of the loop, modelled in F*.
///
/// # What this module is
///
/// A model of `AggregateComponent.update` (`src/Fuaran.MVU.EventSourcing/AggregateComponent.fs`), run by the step machine
/// and over a store. It joins two models and defines neither again: the loop is `StepMachine`'s, every message reaching
/// `update` through its `dispatch`, and the decider, its fold and the store are `Decider`'s. What is here is the component
/// (its model, its messages, its two effects) and the world around it: the effects that are with the store, their answers,
/// the other writers of the stream, the openings, and a restart.
///
/// # The parameters, and what is assumed of each
///
/// Those of `Decider`, and assumed as there. `encode`, an event's text, is any function into a type with an equality.
/// `resources` and `gate` are any functions: a gate may allow, park or deny any proposal it likes, a step at a time. Two
/// things are assumed of the loop's host, by the shape of `act`. An effect that is with the store is answered at most once,
/// and never again after a restart (a reply's token); the whole stream an opening reads is read after that opening began (the
/// resource's token). A restart gives the component the model it had, which is the session log's replay and is claimed there.
///
/// # The theorems
///
///   * `asking_is_deciding` — a command given to an idle component, through the step machine, hands the store one append, of
///     exactly the events `decide` gives on the aggregate held, chained from its head and under the command's key; or one
///     read, when it gives none; or nothing, when the key is known. The aggregate held does not move.
///   * `performing_is_handling` — an append that is with the store does to it, whenever it is performed and whatever was
///     stored before it, exactly what `Decider.handle_stored` does, for that command, read at the place it was decided at.
///   * `es_component_simulates_decider` — ask, perform and answer are one `Decider.handle_stored`: the same store, and the
///     aggregate it answers, which is the rehydration of the whole stream; and when it stored nothing the aggregate is as
///     it was.
///   * `every_run_keeps_the_fold` — after any run of commands, performances, answers in any order, answers that say nothing,
///     other writers, openings and restarts, under any gate: the aggregate held is the rehydration of a prefix of the
///     stream, a command is called stored only when the stream holds its key, and nothing was added under a key the stream
///     held.
///
/// # What is not modelled
///
/// That a command is ever settled; a record that does not decode; who sent a message, so nothing here is about authority (that
/// an answer's step offers only what its sender's step offered is in `update`, and a law tests why); the feed and a reaction.
///
/// Nothing is admitted or assumed.
module DeciderComponent

module C = StepChain
module M = StepMachine
open Decider

#set-options "--fuel 0 --ifuel 0"

(* ───────────────────────────────────────────────────────────────────
   Types — `AggregateComponent.fs`.
   ─────────────────────────────────────────────────────────────────── *)

/// F#: `AppendAnswer`.
type told =
  | WasAppended : told
  | WasStored : told
  | WasStale : told
  | WasUnknown : told
  | WasRefused : told

/// F#: `StreamEffect<'event>`, the stream's name left out: a component has one.
type effect_ (ev k h ac: Type0) =
  | AppendAt : key: k -> after: anchor h -> records: list (record ev k h ac) -> effect_ ev k h ac
  | ReadAfter : after: anchor h -> effect_ ev k h ac

/// F#: `AggregateMsg<'cmd, 'event>`. `Ask` is `AskAs` under the key its stamp gives.
type message (c ev k h ac: Type0) =
  | AskAs : key: k -> command: c -> message c ev k h ac
  | Reopen : message c ev k h ac
  | Opening : message c ev k h ac
  | Opened : read: opt (list (record ev k h ac)) -> message c ev k h ac
  | AppendAnswered : key: k -> answer: told -> message c ev k h ac
  | TailRead : read: opt (list (record ev k h ac)) -> message c ev k h ac
  | Interrupted : message c ev k h ac

/// F#: `CommandOutcome<'event, 'rej>`.
type outcome (ev rj k h ac: Type0) =
  | OStored : records: list (record ev k h ac) -> outcome ev rj k h ac
  | OAlreadyStored : existing: pair nat h -> outcome ev rj k h ac
  | ONothing : outcome ev rj k h ac
  | ORejected : why: rj -> outcome ev rj k h ac
  | OBusy : outcome ev rj k h ac
  | ONotOpen : outcome ev rj k h ac
  | OMoved : outcome ev rj k h ac
  | ONotStored : outcome ev rj k h ac
  | OUnknown : outcome ev rj k h ac

/// F#: `Stage<'event>`.
type stage (ev k h ac: Type0) =
  | Appending : records: list (record ev k h ac) -> stage ev k h ac
  | Reading : stage ev k h ac
  | Waiting : stage ev k h ac

/// F#: `InFlight<'cmd, 'event>`.
type flight (c ev k h ac tx: Type0) =
  | Flight : key: k -> command: c -> at: stage ev k h ac -> offered: list tx -> left: nat -> flight c ev k h ac tx

/// F#: `AggregateModel`, the stream's name left out. `faulted` is whether `Fault` holds a reason.
type component (c ev st rj k h ac tx: Type0) =
  | Component : runs: nat -> held: opt (current st k h) -> in_flight: opt (flight c ev k h ac tx) ->
                last: opt (pair k (outcome ev rj k h ac)) -> faulted: bool -> component c ev st rj k h ac tx

/// What a host fixes: the decider, the chain, the writer's actor, an event's text, the retries, whether its store takes keys;
/// and the loop's bounds, resources and gate.
noeq type setup (c ev st rj ac: Type0) (k h tx: eqtype) = {
  link: linker ev k h ac;
  genesis: h;
  d: decider c ev st rj;
  actor: ac;
  encode: ev -> tx;
  retries: nat;
  keyed: bool;
  fuel: pos;
  chain_fuel: pos;
  resources: component c ev st rj k h ac tx -> list M.want;
  gate: M.proposal (effect_ ev k h ac) -> M.decision;
}

#push-options "--fuel 1 --ifuel 1"

(* ───────────────────────────────────────────────────────────────────
   The component — `AggregateComponent.fs`, clause for clause.
   ─────────────────────────────────────────────────────────────────── *)

/// A model and the effects asked for.
unfold type stepped (c ev st rj k h ac tx: Type0) = pair (component c ev st rj k h ac tx) (list (effect_ ev k h ac))

let settle (#c #ev #st #rj #k #h #ac #tx: Type0) (key: k) (what: outcome ev rj k h ac) (m: component c ev st rj k h ac tx)
  : stepped c ev st rj k h ac tx =
  Pair (Component m.runs m.held Nothing (Just (Pair key what)) m.faulted) []

let turn_away (#c #ev #st #rj #k #h #ac #tx: Type0) (key: k) (what: outcome ev rj k h ac) (m: component c ev st rj k h ac tx)
  : stepped c ev st rj k h ac tx =
  Pair (Component m.runs m.held m.in_flight (Just (Pair key what)) m.faulted) []

let with_flight (#c #ev #st #rj #k #h #ac #tx: Type0) (f: flight c ev k h ac tx) (m: component c ev st rj k h ac tx)
  : component c ev st rj k h ac tx =
  Component m.runs m.held (Just f) m.last m.faulted

let with_held (#c #ev #st #rj #k #h #ac #tx: Type0) (held: opt (current st k h)) (m: component c ev st rj k h ac tx)
  : component c ev st rj k h ac tx =
  Component m.runs held m.in_flight m.last m.faulted

let read_on (#c #ev #st #rj #k #h #ac #tx: Type0) (f: flight c ev k h ac tx) (m: component c ev st rj k h ac tx)
  : stepped c ev st rj k h ac tx =
  match m.held with
  | Just cur -> Pair (with_flight (Flight f.key f.command Reading f.offered f.left) m) [ReadAfter cur.head]
  | Nothing -> Pair (with_flight (Flight f.key f.command Waiting f.offered f.left) m) []

let rec texts (#ev #k #h #ac #tx: Type0) (encode: ev -> tx) (rs: list (record ev k h ac)) : Tot (list tx) (decreases rs) =
  match rs with
  | [] -> []
  | r :: rest -> encode r.op.event :: texts encode rest

/// F#: `decide`. `asked` is whether this is the sender's own step.
let decide_flight (#c #ev #st #rj #ac: Type0) (#k #h #tx: eqtype)
                  (s: setup c ev st rj ac k h tx) (asked: bool) (f: flight c ev k h ac tx) (cur: current st k h)
                  (m: component c ev st rj k h ac tx) : stepped c ev st rj k h ac tx =
  match handle s.link s.d s.actor f.key f.command cur cur with
  | Duplicate existing -> settle f.key (OAlreadyStored existing) m
  | Appended _ [] -> if asked then read_on f m else settle f.key ONothing m
  | Rejected why -> if asked then read_on f m else settle f.key (ORejected why) m
  | Appended _ rs ->
      let offer = texts s.encode rs in
      if asked || (f.left > 0 && offer = f.offered) then
        Pair (with_flight (Flight f.key f.command (Appending rs) offer (if asked then f.left else f.left - 1)) m)
             [AppendAt f.key cur.head rs]
      else settle f.key OMoved m
  | Stale _ _ -> settle f.key OMoved m

let ask (#c #ev #st #rj #ac: Type0) (#k #h #tx: eqtype)
        (s: setup c ev st rj ac k h tx) (key: k) (command: c) (m: component c ev st rj k h ac tx)
  : stepped c ev st rj k h ac tx =
  match m.held, m.in_flight with
  | Nothing, _ -> turn_away key ONotOpen m
  | Just _, Just _ -> turn_away key OBusy m
  | Just cur, Nothing -> decide_flight s true (Flight key command Waiting [] s.retries) cur m

/// F#: `Aggregate.advance` — the fold, when the first record hangs from the tip.
let hang (#c #ev #st #rj #ac: Type0) (#k #h: eqtype)
         (d: decider c ev st rj) (cur: current st k h) (rs: list (record ev k h ac)) : opt (current st k h) =
  match rs with
  | [] -> Just cur
  | r :: _ -> if r.seq = cur.head.at && r.prev = cur.head.tip then Just (advance d cur rs) else Nothing

let rec skip_to (#ev #k #h #ac: Type0) (n: nat) (rs: list (record ev k h ac))
  : Tot (list (record ev k h ac)) (decreases rs) =
  match rs with
  | [] -> []
  | r :: rest -> if r.seq < n then skip_to n rest else rs

/// F#: `absorb`.
let absorb (#c #ev #st #rj #ac: Type0) (#k #h: eqtype)
           (d: decider c ev st rj) (cur: current st k h) (rs: list (record ev k h ac)) : opt (current st k h) =
  hang d cur (skip_to cur.head.at rs)

/// F#: `opened`.
let opened (#c #ev #st #rj #ac: Type0) (#k #h #tx: eqtype)
           (s: setup c ev st rj ac k h tx) (read: opt (list (record ev k h ac))) (m: component c ev st rj k h ac tx)
  : stepped c ev st rj k h ac tx =
  match (match read with | Nothing -> Nothing | Just rs -> hang s.d (initial_of s.genesis s.d) rs) with
  | Nothing -> Pair (Component m.runs Nothing m.in_flight m.last true) []
  | Just cur ->
      let m = Component m.runs (Just cur) m.in_flight m.last false in
      match m.in_flight with
      | Nothing -> Pair m []
      | Just f ->
          match lookup f.key cur.keys, f.at with
          | Just existing, _ -> settle f.key (OAlreadyStored existing) m
          | Nothing, Waiting -> read_on f m
          | Nothing, _ -> Pair m []

/// F#: `answered`.
let answered (#c #ev #st #rj #ac: Type0) (#k #h #tx: eqtype)
             (s: setup c ev st rj ac k h tx) (key: k) (answer: told) (m: component c ev st rj k h ac tx)
  : stepped c ev st rj k h ac tx =
  match m.in_flight with
  | Nothing -> Pair m []
  | Just f ->
      match f.at with
      | Appending rs ->
          if f.key = key then
            match answer, m.held with
            | WasRefused, _ -> settle key ONotStored m
            | WasAppended, Just cur ->
                (match absorb s.d cur rs with
                 | Just cur' -> settle key (OStored rs) (with_held (Just cur') m)
                 | Nothing -> read_on f m)
            | _ -> read_on f m
          else Pair m []
      | _ -> Pair m []

/// F#: `tailRead`.
let tail_read (#c #ev #st #rj #ac: Type0) (#k #h #tx: eqtype)
              (s: setup c ev st rj ac k h tx) (read: opt (list (record ev k h ac))) (m: component c ev st rj k h ac tx)
  : stepped c ev st rj k h ac tx =
  match m.in_flight with
  | Nothing -> Pair m []
  | Just f ->
      match f.at with
      | Reading ->
          (match m.held with
           | Nothing -> read_on f m
           | Just cur ->
               match (match read with | Nothing -> Nothing | Just rs -> absorb s.d cur rs) with
               | Nothing -> settle f.key OUnknown m
               | Just cur' -> decide_flight s false f cur' (with_held (Just cur') m))
      | _ -> Pair m []

/// F#: `update`.
let respond (#c #ev #st #rj #ac: Type0) (#k #h #tx: eqtype)
            (s: setup c ev st rj ac k h tx) (m: component c ev st rj k h ac tx) (msg: message c ev k h ac)
  : stepped c ev st rj k h ac tx =
  match msg with
  | AskAs key command -> ask s key command m
  | Reopen -> Pair (Component (m.runs + 1) Nothing m.in_flight m.last m.faulted) []
  | Opening -> Pair (Component m.runs Nothing m.in_flight m.last false) []
  | Opened read -> opened s read m
  | AppendAnswered key answer -> answered s key answer m
  | TailRead read -> tail_read s read m
  | Interrupted ->
      match m.in_flight with
      | Just f -> Pair (with_flight (Flight f.key f.command Waiting f.offered f.left) m) []
      | Nothing -> Pair m []

/// Every effect a `Do`: no step of this component has a follow-up.
let rec as_steps (#m #e: Type0) (effs: list e) : Tot (list (C.step m e)) (decreases effs) =
  match effs with
  | [] -> []
  | e :: rest -> C.Do e :: as_steps rest

/// `respond`, as the step machine takes an update.
let update (#c #ev #st #rj #ac: Type0) (#k #h #tx: eqtype)
           (s: setup c ev st rj ac k h tx) (m: component c ev st rj k h ac tx) (msg: message c ev k h ac)
  : C.pair (component c ev st rj k h ac tx) (list (C.step (message c ev k h ac) (effect_ ev k h ac))) =
  let Pair m' effs = respond s m msg in
  C.Pair m' (as_steps effs)

/// F#: `init`.
let fresh (#c #ev #st #rj #k #h #ac #tx: Type0) : component c ev st rj k h ac tx = Component 0 Nothing Nothing Nothing false

(* ───────────────────────────────────────────────────────────────────
   The world — the store, its other writers, the machine, and what is between the two.
   ─────────────────────────────────────────────────────────────────── *)

/// What a performer answers.
type reply (ev k h ac: Type0) =
  | Told : answer: told -> reply ev k h ac
  | ReadBack : read: opt (list (record ev k h ac)) -> reply ev k h ac

/// An effect that was handed over, the command it was for, and its answer once it is performed.
type item (c ev k h ac: Type0) =
  | Item : command: c -> asked: effect_ ev k h ac -> answer: opt (reply ev k h ac) -> item c ev k h ac

/// How a store takes an effect: it does it and says so; it cannot say, having done it or not; or it does not do it.
type manner =
  | Clearly : manner
  | Unsure : landed: bool -> manner
  | Fails : manner

/// `opening` is how much of the stream there was when the opening that is reading it began.
noeq type world (c ev st rj k h ac tx: Type0) =
  | MkWorld : shared: Decider.world ev st k h ac ->
              machine: M.st (message c ev k h ac) (component c ev st rj k h ac tx) (effect_ ev k h ac) ->
              items: list (item c ev k h ac) -> opening: opt nat -> world c ev st rj k h ac tx

/// What may happen next.
type act_ (c k ac: Type0) =
  | Says : key: k -> command: c -> act_ c k ac
  | Reopens : act_ c k ac
  | Opens : act_ c k ac
  | IsOpened : upto: opt nat -> act_ c k ac
  | Performs : nth: nat -> how: manner -> act_ c k ac
  | Answers : nth: nat -> act_ c k ac
  | Elsewhere : act: Decider.act c k ac -> act_ c k ac
  | Restarts : again: bool -> act_ c k ac

let rec handed_since (#e: Type0) (before after: list e) : Tot (list e) (decreases before) =
  match before, after with
  | _ :: b, _ :: a -> handed_since b a
  | _ -> after

let rec items_of (#c #ev #k #h #ac: Type0) (command: c) (effs: list (effect_ ev k h ac))
  : Tot (list (item c ev k h ac)) (decreases effs) =
  match effs with
  | [] -> []
  | e :: rest -> Item command e Nothing :: items_of command rest

/// A message reaches the component through the step machine, and what it hands over joins what is with the store.
let tell (#c #ev #st #rj #ac: Type0) (#k #h #tx: eqtype)
         (s: setup c ev st rj ac k h tx) (w: world c ev st rj k h ac tx) (msg: message c ev k h ac)
  : world c ev st rj k h ac tx =
  let C.Pair machine _ = M.dispatch false 0 s.fuel s.chain_fuel (update s) s.resources s.gate w.machine msg M.External in
  let more =
    match machine.model.in_flight with
    | Just f -> items_of f.command (handed_since w.machine.handed machine.handed)
    | Nothing -> []
  in
  MkWorld w.shared machine (append w.items more) w.opening

let rec item_at (#a: Type0) (n: nat) (xs: list a) : Tot (opt a) (decreases xs) =
  match xs with
  | [] -> Nothing
  | x :: rest -> if n = 0 then Just x else item_at (n - 1) rest

let rec without (#a: Type0) (n: nat) (xs: list a) : Tot (list a) (decreases xs) =
  match xs with
  | [] -> []
  | x :: rest -> if n = 0 then rest else x :: without (n - 1) rest

/// An effect is performed: what the store is after, and the answer. F#: `StreamPerformers.effect`.
let perform_effect (#c #ev #st #rj #ac: Type0) (#k #h #tx: eqtype)
                   (s: setup c ev st rj ac k h tx) (how: manner) (e: effect_ ev k h ac) (on: store ev k h ac)
  : pair (reply ev k h ac) (store ev k h ac) =
  match e with
  | AppendAt key after rs ->
      (match how with
       | Fails -> Pair (Told WasRefused) on
       | Unsure false -> Pair (Told WasUnknown) on
       | _ ->
           let Pair kept on' = store_append s.keyed s.genesis key after rs on in
           if Unsure? how then Pair (Told WasUnknown) on'
           else Pair (Told (match kept with | Kept -> WasAppended | Known _ -> WasStored | Moved _ _ -> WasStale)) on')
  | ReadAfter after ->
      (match how with
       | Clearly -> Pair (ReadBack (Just (drop after.at on.rows))) on
       | _ -> Pair (ReadBack Nothing) on)

/// After a restart nothing is answered yet.
let rec unanswered (#c #ev #k #h #ac: Type0) (xs: list (item c ev k h ac)) : Tot (list (item c ev k h ac)) (decreases xs) =
  match xs with
  | [] -> []
  | x :: rest -> Item x.command x.asked Nothing :: unanswered rest

/// An opening begins.
let begin_opening (#c #ev #st #rj #ac: Type0) (#k #h #tx: eqtype)
                  (s: setup c ev st rj ac k h tx) (w: world c ev st rj k h ac tx) : world c ev st rj k h ac tx =
  let w' = tell s w Opening in
  MkWorld w'.shared w'.machine w'.items (Just (length w.shared.shared.rows))

let happen (#c #ev #st #rj #ac: Type0) (#k #h #tx: eqtype)
           (s: setup c ev st rj ac k h tx) (w: world c ev st rj k h ac tx) (a: act_ c k ac) : world c ev st rj k h ac tx =
  match a with
  | Says key command -> tell s w (AskAs key command)
  | Reopens -> let w' = tell s w Reopen in MkWorld w'.shared w'.machine w'.items Nothing
  | Opens -> begin_opening s w
  | IsOpened upto ->
      (match w.opening with
       | Nothing -> w
       | Just floor ->
           let read =
             match upto with
             | Nothing -> Nothing
             | Just n -> Just (take (if n < floor then floor else n) w.shared.shared.rows)
           in
           let w' = tell s w (Opened read) in
           MkWorld w'.shared w'.machine w'.items Nothing)
  | Performs n how ->
      (match item_at n w.items with
       | Just (Item command e Nothing) ->
           let Pair answer after = perform_effect s how e w.shared.shared in
           MkWorld (World after w.shared.writers) w.machine (set n (Item command e (Just answer)) w.items) w.opening
       | _ -> w)
  | Answers n ->
      (match item_at n w.items with
       | Just (Item _ e (Just answer)) ->
           let w = MkWorld w.shared w.machine (without n w.items) w.opening in
           (match e, answer with
            | AppendAt key _ _, Told t -> tell s w (AppendAnswered key t)
            | ReadAfter _, ReadBack read -> tell s w (TailRead read)
            | _ -> w)
       | _ -> w)
  | Elsewhere a -> MkWorld (perform s.link s.genesis s.d w.shared a) w.machine w.items w.opening
  | Restarts again ->
      let machine = M.initial w.machine.model in
      if again then begin_opening s (MkWorld w.shared machine (unanswered w.items) Nothing)
      else begin_opening s (tell s (MkWorld w.shared machine [] Nothing) Interrupted)

let rec all_happen (#c #ev #st #rj #ac: Type0) (#k #h #tx: eqtype)
                   (s: setup c ev st rj ac k h tx) (w: world c ev st rj k h ac tx) (acts: list (act_ c k ac))
  : Tot (world c ev st rj k h ac tx) (decreases acts) =
  match acts with
  | [] -> w
  | a :: rest -> all_happen s (happen s w a) rest

#pop-options

(* ───────────────────────────────────────────────────────────────────
   Lists and segments of a stream.
   ─────────────────────────────────────────────────────────────────── *)

#push-options "--fuel 1 --ifuel 1"

/// Records that lie together in a stream, each at the place its sequence names.
[@@ noextract_to "FSharp"]
let segment (#ev #k #h #ac: Type0) (rows rs: list (record ev k h ac)) : prop =
  match rs with
  | [] -> True
  | r :: _ -> r.seq + length rs <= length rows /\ rs == take (length rs) (drop r.seq rows)

#push-options "--fuel 2"
let rec drop_step (#a: Type0) (n: nat) (xs: list a)
  : Lemma (requires n < length xs)
          (ensures (match drop n xs with
                    | x :: rest -> rest == drop (n + 1) xs
                    | [] -> False)) (decreases xs) =
  match xs with
  | [] -> ()
  | _ :: rest -> if n = 0 then (match rest with | [] -> () | _ -> ()) else drop_step (n - 1) rest
#pop-options

let rec drop_length (#a: Type0) (n: nat) (xs: list a)
  : Lemma (requires n <= length xs) (ensures length (drop n xs) == length xs - n) (decreases xs) =
  match xs with
  | [] -> ()
  | _ :: rest -> if n = 0 then () else drop_length (n - 1) rest

let rec drop_append (#a: Type0) (xs ys: list a)
  : Lemma (ensures drop (length xs) (append xs ys) == ys) (decreases xs) =
  match xs with
  | [] -> (match ys with | [] -> () | _ -> ())
  | _ :: rest -> drop_append rest ys

/// Dropping after taking, or taking after dropping.
let rec take_drop_more (#a: Type0) (n m: nat) (xs: list a)
  : Lemma (ensures append (take n xs) (take m (drop n xs)) == take (n + m) xs) (decreases xs) =
  match xs with
  | [] -> ()
  | _ :: rest -> if n = 0 then take_none xs else take_drop_more (n - 1) m rest

let rec drop_take (#a: Type0) (n m: nat) (xs: list a)
  : Lemma (requires n + m <= length xs) (ensures take m (drop n (take (n + m) xs)) == take m (drop n xs)) (decreases xs) =
  match xs with
  | [] -> ()
  | _ :: rest ->
      if n = 0 then begin take_take m m xs end
      else drop_take (n - 1) m rest

/// In a stream that hangs together from its start a record's sequence is its place.
let rec seq_is_place (#ev #k #h #ac: Type0) (link: linker ev k h ac) (from: anchor h) (rows: list (record ev k h ac)) (n: nat)
  : Lemma (requires chained link from rows /\ n < length rows)
          (ensures (match drop n rows with
                    | r :: _ -> r.seq == from.at + n
                    | [] -> False)) (decreases rows) =
  match rows with
  | [] -> ()
  | r :: rest -> if n = 0 then () else seq_is_place link (Anchor (r.seq + 1) r.hash) rest (n - 1)

/// What is after a place is a segment.
let tail_is_segment (#ev #k #h #ac: Type0) (link: linker ev k h ac) (genesis: h) (rows: list (record ev k h ac)) (n: nat)
  : Lemma (requires chained link (Anchor 0 genesis) rows) (ensures segment rows (drop n rows)) =
  if n < length rows then begin
    seq_is_place link (Anchor 0 genesis) rows n;
    drop_length n rows;
    take_all (length (drop n rows)) (drop n rows)
  end
  else begin
    let rec none (#a: Type0) (n: nat) (xs: list a) : Lemma (requires n >= length xs) (ensures drop n xs == []) (decreases xs) =
      match xs with
      | [] -> ()
      | _ :: rest -> none (n - 1) rest
    in
    none n rows
  end

let segment_tail (#ev #k #h #ac: Type0) (link: linker ev k h ac) (genesis: h) (rows: list (record ev k h ac))
                 (r: record ev k h ac) (rest: list (record ev k h ac))
  : Lemma (requires chained link (Anchor 0 genesis) rows /\ segment rows (r :: rest)) (ensures segment rows rest) =
  drop_step r.seq rows;
  assert (length (r :: rest) == 1 + length rest);
  assert (rest == take (length rest) (drop (r.seq + 1) rows));
  match rest with
  | [] -> ()
  | _ :: _ ->
      assert (length rest > 0);
      seq_is_place link (Anchor 0 genesis) rows (r.seq + 1)

let rec skip_keeps_segment (#ev #k #h #ac: Type0) (link: linker ev k h ac) (genesis: h) (rows: list (record ev k h ac))
                           (n: nat) (rs: list (record ev k h ac))
  : Lemma (requires chained link (Anchor 0 genesis) rows /\ segment rows rs) (ensures segment rows (skip_to n rs))
          (decreases rs) =
  match rs with
  | [] -> ()
  | r :: rest -> if r.seq < n then begin segment_tail link genesis rows r rest; skip_keeps_segment link genesis rows n rest end

let drop_grew (#a: Type0) (n m: nat) (xs ys: list a)
  : Lemma (requires n + m <= length xs /\ grew xs ys) (ensures take m (drop n ys) == take m (drop n xs)) =
  take_length (length xs) ys;
  take_take (n + m) (length xs) ys;
  drop_take n m ys;
  drop_take n m xs;
  take_take (n + m) (length xs) ys

let segment_survives (#ev #k #h #ac: Type0) (rows rows' rs: list (record ev k h ac))
  : Lemma (requires segment rows rs /\ grew rows rows') (ensures segment rows' rs) =
  match rs with
  | [] -> ()
  | r :: _ -> drop_grew r.seq (length rs) rows rows'

/// A key in the first records of a stream is in the stream; one in the stream is there as it grows.
let take_has_key (#ev #h #ac: Type0) (#k: eqtype) (key: k) (n: nat) (rows: list (record ev k h ac))
  : Lemma (requires has_key key (take n rows)) (ensures has_key key rows) =
  take_drop n rows;
  has_key_append key (take n rows) (drop n rows)

let drop_has_key (#ev #h #ac: Type0) (#k: eqtype) (key: k) (n: nat) (rows: list (record ev k h ac))
  : Lemma (requires has_key key (drop n rows)) (ensures has_key key rows) =
  take_drop n rows;
  has_key_append key (take n rows) (drop n rows)

let grew_has_key (#ev #h #ac: Type0) (#k: eqtype) (key: k) (rows rows': list (record ev k h ac))
  : Lemma (requires has_key key rows /\ grew rows rows') (ensures has_key key rows') = take_has_key key (length rows) rows'

/// A key in more of the first records.
let take_more_has_key (#ev #h #ac: Type0) (#k: eqtype) (key: k) (n m: nat) (rows: list (record ev k h ac))
  : Lemma (requires n <= m /\ has_key key (take n rows)) (ensures has_key key (take m rows)) =
  take_take n m rows;
  take_has_key key n (take m rows)

let segment_has_key (#ev #h #ac: Type0) (#k: eqtype) (key: k) (rows rs: list (record ev k h ac))
  : Lemma (requires segment rows rs /\ has_key key rs) (ensures has_key key rows) =
  match rs with
  | [] -> ()
  | r :: _ -> take_has_key key (length rs) (drop r.seq rows); drop_has_key key r.seq rows

let chained_take (#ev #k #h #ac: Type0) (link: linker ev k h ac) (from: anchor h) (rows: list (record ev k h ac)) (n: nat)
  : Lemma (requires chained link from rows) (ensures chained link from (take n rows)) =
  take_drop n rows;
  chained_append link from (take n rows) (drop n rows)

(* ───────────────────────────────────────────────────────────────────
   The fold of what the component reads.
   ─────────────────────────────────────────────────────────────────── *)

/// The first records of a stream, folded, are an aggregate that holds a prefix, at the end of them; and its index knows
/// their keys, and no other.
let prefix_held (#c #ev #st #rj #ac: Type0) (#k #h: eqtype)
                (link: linker ev k h ac) (genesis: h) (d: decider c ev st rj) (rows: list (record ev k h ac)) (n: nat)
  : Lemma (requires chained link (Anchor 0 genesis) rows /\ n <= length rows)
          (ensures (let cur : current st k h = rehydrate genesis d (take n rows) in
                    cur.head.at == n /\ holds_a_prefix genesis d rows cur /\
                    cur.head == head_of (Anchor 0 genesis) (take n rows) /\
                    (forall (key: k). Just? (lookup key cur.keys) <==> has_key key (take n rows)))) =
  let start : current st k h = initial_of genesis d in
  chained_take link (Anchor 0 genesis) rows n;
  take_length n rows;
  advance_head d start (take n rows);
  head_counts link (Anchor 0 genesis) (take n rows);
  introduce forall (key: k). Just? (lookup key (rehydrate #c #ev #st #rj #h #ac #k genesis d (take n rows)).keys) <==> has_key key (take n rows)
  with advance_keys d start (take n rows) key

/// Absorbing a segment leaves an aggregate that holds a prefix, no shorter, and that forgets no key.
let absorb_holds (#c #ev #st #rj #ac: Type0) (#k #h: eqtype)
                 (link: linker ev k h ac) (genesis: h) (d: decider c ev st rj) (rows: list (record ev k h ac))
                 (cur: current st k h) (rs: list (record ev k h ac))
  : Lemma (requires chained link (Anchor 0 genesis) rows /\ holds_a_prefix genesis d rows cur /\ segment rows rs)
          (ensures (match absorb d cur rs with
                    | Nothing -> True
                    | Just cur' ->
                        holds_a_prefix genesis d rows cur' /\ cur.head.at <= cur'.head.at /\
                        (forall (key: k). Just? (lookup key cur.keys) ==> Just? (lookup key cur'.keys)))) =
  let rs' = skip_to cur.head.at rs in
  skip_keeps_segment link genesis rows cur.head.at rs;
  match rs' with
  | [] -> ()
  | r :: _ ->
      if r.seq = cur.head.at && r.prev = cur.head.tip then begin
        let n = cur.head.at in
        let m = length rs' in
        let start : current st k h = initial_of genesis d in
        take_drop_more n m rows;
        advance_append d start (take n rows) rs';
        prefix_held link genesis d rows (n + m);
        introduce forall (key: k). Just? (lookup key cur.keys) ==> Just? (lookup key (advance d cur rs').keys)
        with advance_keys d cur rs' key
      end

/// The stream from its start, or the first of it, always hangs from an aggregate with no event.
let opening_holds (#c #ev #st #rj #ac: Type0) (#k #h: eqtype)
                  (link: linker ev k h ac) (genesis: h) (d: decider c ev st rj) (rows: list (record ev k h ac)) (n: nat)
  : Lemma (requires chained link (Anchor 0 genesis) rows)
          (ensures (let start : current st k h = initial_of genesis d in
                    hang d start (take n rows) == Just (rehydrate genesis d (take n rows)) /\
                    holds_a_prefix genesis d rows (rehydrate genesis d (take n rows)) /\
                    (forall (key: k). Just? (lookup key (rehydrate #c #ev #st #rj #h #ac #k genesis d (take n rows)).keys)
                                      <==> has_key key (take n rows)))) =
  chained_take link (Anchor 0 genesis) rows n;
  if n <= length rows then prefix_held link genesis d rows n
  else begin take_all n rows; take_all (length rows) rows; prefix_held link genesis d rows (length rows) end

(* ───────────────────────────────────────────────────────────────────
   Through the step machine.
   ─────────────────────────────────────────────────────────────────── *)

/// A machine between two messages: it is running and nothing waits.
[@@ noextract_to "FSharp"]
let quiet (#m #md #e: Type0) (s: M.st m md e) : prop = s.terminated == false /\ s.queue == []

let rec steps_hold_effects (#m #e: Type0) (effs: list e)
  : Lemma (ensures C.effects_of (as_steps #m effs) == effs /\ C.follow_ups_of (as_steps #m effs) == []) (decreases effs) =
  match effs with
  | [] -> ()
  | _ :: rest -> steps_hold_effects #m rest

let rec since_append (#e: Type0) (before more: list e)
  : Lemma (ensures handed_since before (C.append before more) == more) (decreases before) =
  match before with
  | [] -> ()
  | _ :: rest -> since_append rest more

/// What a message does to a quiet machine: `respond`'s model and effects, whole, when the gate allows that proposal; otherwise
/// nothing. The machine is quiet after.
[@@ noextract_to "FSharp"]
let took (#c #ev #st #rj #ac: Type0) (#k #h #tx: eqtype)
         (s: setup c ev st rj ac k h tx) (before after: M.st (message c ev k h ac) (component c ev st rj k h ac tx) (effect_ ev k h ac))
         (msg: message c ev k h ac) : prop =
  let Pair m' effs = respond s before.model msg in
  let wanted = s.resources m' in
  let p : M.proposal (effect_ ev k h ac) =
    { M.effects = effs; M.starts = M.starts_of before.running wanted; M.stops = M.stops_of before.running wanted } in
  quiet after /\
  (s.gate p == M.Allow ==> after.model == m' /\ after.handed == C.append before.handed effs) /\
  (s.gate p =!= M.Allow ==> after.model == before.model /\ after.handed == before.handed)

#push-options "--fuel 3 --ifuel 2"
let dispatch_takes (#c #ev #st #rj #ac: Type0) (#k #h #tx: eqtype)
                   (s: setup c ev st rj ac k h tx)
                   (before: M.st (message c ev k h ac) (component c ev st rj k h ac tx) (effect_ ev k h ac))
                   (msg: message c ev k h ac)
  : Lemma (requires quiet before)
          (ensures (let C.Pair after ok = M.dispatch false 0 s.fuel s.chain_fuel (update s) s.resources s.gate before msg M.External in
                    ok == true /\ took s before after msg)) =
  let C.Pair accepted _ = M.accept false 0 before msg M.External in
  let env : M.envelope (message c ev k h ac) = { M.seq = before.next_seq; M.msg = msg; M.src = M.External } in
  let Pair _ effs = respond s before.model msg in
  steps_hold_effects #(message c ev k h ac) effs;
  let popped = { accepted with M.queue = [] } in
  M.process_updated s.chain_fuel (update s) s.resources s.gate popped env;
  M.step_whole_or_nothing s.chain_fuel (update s) s.resources s.gate popped env
#pop-options

#pop-options

(* ───────────────────────────────────────────────────────────────────
   What holds of a world.
   ─────────────────────────────────────────────────────────────────── *)

#push-options "--fuel 1 --ifuel 1"

/// The records an append asks for are its command's decision on the fold of the stream up to where they hang, whole; and
/// that much of the stream does not hold the key.
[@@ noextract_to "FSharp"]
let decided_there (#c #ev #st #rj #ac: Type0) (#k #h #tx: eqtype)
                  (s: setup c ev st rj ac k h tx) (rows: list (record ev k h ac)) (command: c)
                  (key: k) (after: anchor h) (rs: list (record ev k h ac)) : prop =
  after.at <= length rows /\
  (let before = take after.at rows in
   head_of (Anchor 0 s.genesis) before == after /\ not (has_key key before) /\
   (match s.d.decide command (rehydrate #c #ev #st #rj #h #ac #k s.genesis s.d before).state with
    | Events events -> rs == chain s.link after s.actor key 0 events /\ length events > 0
    | Rejects _ -> False))

/// Whether the command in flight is under a key, with its records asked for.
[@@ noextract_to "FSharp"]
let flies (#c #ev #st #rj #h #ac #tx: Type0) (#k: eqtype) (m: component c ev st rj k h ac tx) (key: k) : bool =
  match m.in_flight with
  | Just f -> (match f.at with | Appending _ -> f.key = key | _ -> false)
  | Nothing -> false

[@@ noextract_to "FSharp"]
let flown (#c #ev #st #rj #h #ac #tx: Type0) (#k: eqtype) (m: component c ev st rj k h ac tx) : list (record ev k h ac) =
  match m.in_flight with
  | Just f -> (match f.at with | Appending rs -> rs | _ -> [])
  | Nothing -> []

/// A key the component cannot take for a new one: the stream holds it, so does the aggregate held, and so does what an
/// opening that has begun will read.
[@@ noextract_to "FSharp"]
let covered (#c #ev #st #rj #h #ac #tx: Type0) (#k: eqtype)
            (rows: list (record ev k h ac)) (m: component c ev st rj k h ac tx) (opening: opt nat) (key: k) : prop =
  has_key key rows /\
  (match m.held with | Just cur -> Just? (lookup key cur.keys) | Nothing -> True) /\
  (match opening with | Just floor -> has_key key (take floor rows) | Nothing -> True)

/// An append that is with the store is the one in flight, or its command was found stored.
[@@ noextract_to "FSharp"]
let stands (#c #ev #st #rj #h #ac #tx: Type0) (#k: eqtype)
           (rows: list (record ev k h ac)) (m: component c ev st rj k h ac tx) (opening: opt nat)
           (key: k) (rs: list (record ev k h ac)) : prop =
  if flies m key then flown m == rs else covered rows m opening key

[@@ noextract_to "FSharp"]
let item_ok (#c #ev #st #rj #ac: Type0) (#k #h #tx: eqtype)
            (s: setup c ev st rj ac k h tx) (rows: list (record ev k h ac)) (m: component c ev st rj k h ac tx)
            (opening: opt nat) (i: item c ev k h ac) : prop =
  match i.asked with
  | AppendAt key after rs ->
      decided_there s rows i.command key after rs /\ stands rows m opening key rs /\
      (i.answer == Just (Told WasAppended) ==> segment rows rs)
  | ReadAfter _ ->
      (match i.answer with
       | Just (ReadBack (Just rs)) -> segment rows rs
       | _ -> True)

[@@ noextract_to "FSharp"]
let rec items_ok (#c #ev #st #rj #ac: Type0) (#k #h #tx: eqtype)
                 (s: setup c ev st rj ac k h tx) (rows: list (record ev k h ac)) (m: component c ev st rj k h ac tx)
                 (opening: opt nat) (items: list (item c ev k h ac)) : Tot prop (decreases items) =
  match items with
  | [] -> True
  | i :: rest -> item_ok s rows m opening i /\ items_ok s rows m opening rest

/// Whether some append that is with the store is under a key.
[@@ noextract_to "FSharp"]
let rec asks (#c #ev #h #ac: Type0) (#k: eqtype) (key: k) (items: list (item c ev k h ac)) : Tot bool (decreases items) =
  match items with
  | [] -> false
  | i :: rest -> (match i.asked with | AppendAt key' _ _ -> key' = key | _ -> false) || asks key rest

[@@ noextract_to "FSharp"]
let rec keys_once (#c #ev #h #ac: Type0) (#k: eqtype) (items: list (item c ev k h ac)) : Tot prop (decreases items) =
  match items with
  | [] -> True
  | i :: rest -> (match i.asked with | AppendAt key _ _ -> not (asks key rest) | _ -> True) /\ keys_once rest

/// A command is called stored only when the stream holds its key.
[@@ noextract_to "FSharp"]
let said_ok (#c #ev #st #rj #h #ac #tx: Type0) (#k: eqtype)
            (rows: list (record ev k h ac)) (m: component c ev st rj k h ac tx) : prop =
  match m.last with
  | Just (Pair key (OStored _)) -> b2t (has_key key rows)
  | Just (Pair key (OAlreadyStored _)) -> b2t (has_key key rows)
  | _ -> True

[@@ noextract_to "FSharp"]
let held_ok (#c #ev #st #rj #ac: Type0) (#k #h #tx: eqtype)
            (s: setup c ev st rj ac k h tx) (rows: list (record ev k h ac)) (m: component c ev st rj k h ac tx) : prop =
  match m.held with
  | Just cur -> holds_a_prefix s.genesis s.d rows cur
  | Nothing -> True

/// A component over a stream, with what is between it and the store.
[@@ noextract_to "FSharp"]
let kept_ok (#c #ev #st #rj #ac: Type0) (#k #h #tx: eqtype)
            (s: setup c ev st rj ac k h tx) (rows: list (record ev k h ac)) (m: component c ev st rj k h ac tx)
            (opening: opt nat) (items: list (item c ev k h ac)) : prop =
  chained s.link (Anchor 0 s.genesis) rows /\ held_ok s rows m /\ said_ok rows m /\
  items_ok s rows m opening items /\ keys_once items /\
  (match opening with | Just floor -> floor <= length rows | Nothing -> True)

[@@ noextract_to "FSharp"]
let all_ok (#c #ev #st #rj #ac: Type0) (#k #h #tx: eqtype)
           (s: setup c ev st rj ac k h tx) (w: world c ev st rj k h ac tx) : prop =
  world_ok s.link s.genesis s.d w.shared /\ quiet w.machine /\
  kept_ok s w.shared.shared.rows w.machine.model w.opening w.items

(* ───────────────────────────────────────────────────────────────────
   Items.
   ─────────────────────────────────────────────────────────────────── *)

/// Items stay as they should when the component or an opening changes, if each key with the store stands.
let rec items_restand (#c #ev #st #rj #ac: Type0) (#k #h #tx: eqtype)
                      (s: setup c ev st rj ac k h tx) (rows: list (record ev k h ac)) (m m': component c ev st rj k h ac tx)
                      (o o': opt nat) (items: list (item c ev k h ac))
  : Lemma (requires items_ok s rows m o items /\
                    (forall (key: k) (rs: list (record ev k h ac)). asks key items /\ stands rows m o key rs ==> stands rows m' o' key rs))
          (ensures items_ok s rows m' o' items) (decreases items) =
  match items with
  | [] -> ()
  | i :: rest ->
      (match i.asked with
       | AppendAt key _ rs -> assert (asks key items /\ stands rows m o key rs)
       | _ -> ());
      items_restand s rows m m' o o' rest

let rec items_append (#c #ev #st #rj #ac: Type0) (#k #h #tx: eqtype)
                     (s: setup c ev st rj ac k h tx) (rows: list (record ev k h ac)) (m: component c ev st rj k h ac tx)
                     (o: opt nat) (xs ys: list (item c ev k h ac))
  : Lemma (requires items_ok s rows m o xs /\ items_ok s rows m o ys) (ensures items_ok s rows m o (append xs ys)) (decreases xs) =
  match xs with
  | [] -> ()
  | _ :: rest -> items_append s rows m o rest ys

let rec asks_append (#c #ev #h #ac: Type0) (#k: eqtype) (key: k) (xs ys: list (item c ev k h ac))
  : Lemma (ensures asks key (append xs ys) == (asks key xs || asks key ys)) (decreases xs) =
  match xs with
  | [] -> ()
  | _ :: rest -> asks_append key rest ys

/// One more item, under a key no append has.
let rec keys_once_more (#c #ev #h #ac: Type0) (#k: eqtype) (xs: list (item c ev k h ac)) (i: item c ev k h ac)
  : Lemma (requires keys_once xs /\ (match i.asked with | AppendAt key _ _ -> not (asks key xs) | _ -> True))
          (ensures keys_once (append xs [i])) (decreases xs) =
  match xs with
  | [] -> assert (keys_once ([] <: list (item c ev k h ac)))
  | x :: rest ->
      (match x.asked with
       | AppendAt key _ _ -> asks_append key rest [i]; assert (asks key [i] == ((match i.asked with | AppendAt key' _ _ -> key' = key | _ -> false) || asks key ([] <: list (item c ev k h ac))))
       | _ -> ());
      keys_once_more rest i

/// An item taken out: it is as it should be, so are the rest, and no other append has its key.
let rec taken_out (#c #ev #st #rj #ac: Type0) (#k #h #tx: eqtype)
                  (s: setup c ev st rj ac k h tx) (rows: list (record ev k h ac)) (m: component c ev st rj k h ac tx)
                  (o: opt nat) (n: nat) (items: list (item c ev k h ac))
  : Lemma (requires items_ok s rows m o items /\ keys_once items)
          (ensures items_ok s rows m o (without n items) /\ keys_once (without n items) /\
                   (forall (key: k). asks key (without n items) ==> asks key items) /\
                   (match item_at n items with
                    | Just i -> item_ok s rows m o i /\
                                (match i.asked with | AppendAt key _ _ -> not (asks key (without n items)) | _ -> True)
                    | Nothing -> True))
          (decreases items) =
  match items with
  | [] -> ()
  | i :: rest -> if n = 0 then () else begin
      taken_out s rows m o (n - 1) rest;
      let rec found (n: nat) (xs: list (item c ev k h ac))
        : Lemma (ensures (match item_at n xs with
                          | Just i -> (match i.asked with | AppendAt key _ _ -> b2t (asks key xs) | _ -> True)
                          | Nothing -> True)) (decreases xs) =
        match xs with
        | [] -> ()
        | _ :: rest -> if n = 0 then () else found (n - 1) rest
      in
      found (n - 1) rest
    end

/// An item answered.
let rec answered_in_place (#c #ev #st #rj #ac: Type0) (#k #h #tx: eqtype)
                          (s: setup c ev st rj ac k h tx) (rows: list (record ev k h ac)) (m: component c ev st rj k h ac tx)
                          (o: opt nat) (n: nat) (i i': item c ev k h ac) (items: list (item c ev k h ac))
  : Lemma (requires items_ok s rows m o items /\ keys_once items /\ item_at n items == Just i /\
                    i'.asked == i.asked /\ item_ok s rows m o i')
          (ensures items_ok s rows m o (set n i' items) /\ keys_once (set n i' items) /\
                   (forall (key: k). asks key (set n i' items) == asks key items))
          (decreases items) =
  match items with
  | [] -> ()
  | _ :: rest -> if n = 0 then () else answered_in_place s rows m o (n - 1) i i' rest

let rec unanswered_ok (#c #ev #st #rj #ac: Type0) (#k #h #tx: eqtype)
                      (s: setup c ev st rj ac k h tx) (rows: list (record ev k h ac)) (m: component c ev st rj k h ac tx)
                      (o: opt nat) (items: list (item c ev k h ac))
  : Lemma (requires items_ok s rows m o items /\ keys_once items)
          (ensures items_ok s rows m o (unanswered items) /\ keys_once (unanswered items) /\
                   (forall (key: k). asks key (unanswered items) == asks key items)) (decreases items) =
  match items with
  | [] -> ()
  | _ :: rest -> unanswered_ok s rows m o rest

/// A key the aggregate held does not know is under no append that is with the store, but the one in flight.
let rec unasked (#c #ev #st #rj #ac: Type0) (#k #h #tx: eqtype)
                (s: setup c ev st rj ac k h tx) (rows: list (record ev k h ac)) (m: component c ev st rj k h ac tx)
                (o: opt nat) (items: list (item c ev k h ac)) (key: k)
  : Lemma (requires items_ok s rows m o items /\ not (flies m key) /\
                    (match m.held with | Just cur -> Nothing? (lookup key cur.keys) | Nothing -> False))
          (ensures not (asks key items)) (decreases items) =
  match items with
  | [] -> ()
  | _ :: rest -> unasked s rows m o rest key

/// All of it survives the stream growing.
let decided_survives (#c #ev #st #rj #ac: Type0) (#k #h #tx: eqtype)
                     (s: setup c ev st rj ac k h tx) (rows rows': list (record ev k h ac)) (command: c)
                     (key: k) (after: anchor h) (rs: list (record ev k h ac))
  : Lemma (requires decided_there s rows command key after rs /\ grew rows rows') (ensures decided_there s rows' command key after rs) =
  take_take after.at (length rows) rows'

let rec items_survive (#c #ev #st #rj #ac: Type0) (#k #h #tx: eqtype)
                      (s: setup c ev st rj ac k h tx) (rows rows': list (record ev k h ac)) (m: component c ev st rj k h ac tx)
                      (o: opt nat) (items: list (item c ev k h ac))
  : Lemma (requires items_ok s rows m o items /\ grew rows rows' /\ (match o with | Just floor -> floor <= length rows | Nothing -> True))
          (ensures items_ok s rows' m o items) (decreases items) =
  match items with
  | [] -> ()
  | i :: rest ->
      (match i.asked with
       | AppendAt key after rs ->
           decided_survives s rows rows' i.command key after rs;
           if not (flies m key) then begin
             grew_has_key key rows rows';
             (match o with | Just floor -> take_take floor (length rows) rows' | Nothing -> ())
           end;
           introduce i.answer == Just (Told WasAppended) ==> segment rows' rs with segment_survives rows rows' rs
       | ReadAfter _ ->
           (match i.answer with
            | Just (ReadBack (Just rs)) -> segment_survives rows rows' rs
            | _ -> ()));
      items_survive s rows rows' m o rest

let kept_survives (#c #ev #st #rj #ac: Type0) (#k #h #tx: eqtype)
                  (s: setup c ev st rj ac k h tx) (rows rows': list (record ev k h ac)) (m: component c ev st rj k h ac tx)
                  (o: opt nat) (items: list (item c ev k h ac))
  : Lemma (requires kept_ok s rows m o items /\ grew rows rows' /\ chained s.link (Anchor 0 s.genesis) rows')
          (ensures kept_ok s rows' m o items) =
  items_survive s rows rows' m o items;
  (match m.held with | Just cur -> prefix_survives s.genesis s.d rows rows' cur | Nothing -> ());
  (match m.last with
   | Just (Pair key (OStored _)) -> grew_has_key key rows rows'
   | Just (Pair key (OAlreadyStored _)) -> grew_has_key key rows rows'
   | _ -> ())

(* ───────────────────────────────────────────────────────────────────
   Each message keeps it.
   ─────────────────────────────────────────────────────────────────── *)

/// What a step's effects add to what is with the store.
[@@ noextract_to "FSharp"]
let news (#c #ev #st #rj #k #h #ac #tx: Type0) (m: component c ev st rj k h ac tx) (effs: list (effect_ ev k h ac))
  : list (item c ev k h ac) =
  match m.in_flight with
  | Just f -> items_of f.command effs
  | Nothing -> []

[@@ noextract_to "FSharp"]
let step_ok (#c #ev #st #rj #ac: Type0) (#k #h #tx: eqtype)
            (s: setup c ev st rj ac k h tx) (rows: list (record ev k h ac)) (after: stepped c ev st rj k h ac tx)
            (o: opt nat) (items: list (item c ev k h ac)) : prop =
  kept_ok s rows after.first o (append items (news after.first after.second))

/// A step that asks for nothing.
let quietly (#c #ev #st #rj #ac: Type0) (#k #h #tx: eqtype)
            (s: setup c ev st rj ac k h tx) (rows: list (record ev k h ac)) (m m': component c ev st rj k h ac tx)
            (o o': opt nat) (items: list (item c ev k h ac))
  : Lemma (requires kept_ok s rows m o items /\ held_ok s rows m' /\ said_ok rows m' /\
                    (match o' with | Just floor -> floor <= length rows | Nothing -> True) /\
                    (forall (key: k) (rs: list (record ev k h ac)). asks key items /\ stands rows m o key rs ==> stands rows m' o' key rs))
          (ensures step_ok s rows (Pair m' []) o' items /\ kept_ok s rows m' o' items) =
  items_restand s rows m m' o o' items;
  append_nil items

#push-options "--fuel 2"
/// A step that asks for a read.
let reading_on (#c #ev #st #rj #ac: Type0) (#k #h #tx: eqtype)
               (s: setup c ev st rj ac k h tx) (rows: list (record ev k h ac)) (m: component c ev st rj k h ac tx)
               (o: opt nat) (items: list (item c ev k h ac)) (f: flight c ev k h ac tx)
  : Lemma (requires kept_ok s rows m o items /\
                    (forall (key: k) (rs: list (record ev k h ac)). asks key items /\ stands rows m o key rs ==> covered rows m o key))
          (ensures step_ok s rows (read_on f m) o items) =
  let Pair m' effs = read_on f m in
  match m.held with
  | Nothing -> quietly s rows m m' o o items
  | Just cur ->
      items_restand s rows m m' o o items;
      let i = Item f.command (ReadAfter cur.head) Nothing in
      items_append s rows m' o items [i];
      keys_once_more items i

/// Deciding keeps it, whoever's step it is, when no append is in flight.
let deciding_keeps (#c #ev #st #rj #ac: Type0) (#k #h #tx: eqtype)
                   (s: setup c ev st rj ac k h tx) (rows: list (record ev k h ac)) (m: component c ev st rj k h ac tx)
                   (o: opt nat) (items: list (item c ev k h ac)) (asked: bool) (f: flight c ev k h ac tx) (cur: current st k h)
  : Lemma (requires kept_ok s rows m o items /\ m.held == Just cur /\ (forall (key: k). not (flies m key)))
          (ensures step_ok s rows (decide_flight s asked f cur m) o items) =
  let before = take cur.head.at rows in
  let Pair m' effs = decide_flight s asked f cur m in
  chained_take s.link (Anchor 0 s.genesis) rows cur.head.at;
  prefix_held s.link s.genesis s.d rows cur.head.at;
  handle_is_a_batch s.link s.genesis s.d s.actor f.key f.command before;
  match handle s.link s.d s.actor f.key f.command cur cur with
  | Duplicate _ -> take_has_key f.key cur.head.at rows; quietly s rows m m' o o items
  | Appended _ [] -> if asked then reading_on s rows m o items f else quietly s rows m m' o o items
  | Rejected _ -> if asked then reading_on s rows m o items f else quietly s rows m m' o o items
  | Stale _ _ -> quietly s rows m m' o o items
  | Appended _ rs ->
      if asked || (f.left > 0 && texts s.encode rs = f.offered) then begin
        unasked s rows m o items f.key;
        items_restand s rows m m' o o items;
        let i = Item f.command (AppendAt f.key cur.head rs) Nothing in
        assert (item_ok s rows m' o i);
        items_append s rows m' o items [i];
        keys_once_more items i
      end
      else quietly s rows m m' o o items
#pop-options

let asking_keeps (#c #ev #st #rj #ac: Type0) (#k #h #tx: eqtype)
                 (s: setup c ev st rj ac k h tx) (rows: list (record ev k h ac)) (m: component c ev st rj k h ac tx)
                 (o: opt nat) (items: list (item c ev k h ac)) (key: k) (command: c)
  : Lemma (requires kept_ok s rows m o items) (ensures step_ok s rows (respond s m (AskAs key command)) o items) =
  let Pair m' _ = respond s m (AskAs key command) in
  match m.held, m.in_flight with
  | Just cur, Nothing -> deciding_keeps s rows m o items true (Flight key command Waiting [] s.retries) cur
  | _ -> quietly s rows m m' o o items

let reopening_keeps (#c #ev #st #rj #ac: Type0) (#k #h #tx: eqtype)
                    (s: setup c ev st rj ac k h tx) (rows: list (record ev k h ac)) (m: component c ev st rj k h ac tx)
                    (o: opt nat) (items: list (item c ev k h ac))
  : Lemma (requires kept_ok s rows m o items)
          (ensures step_ok s rows (respond s m Reopen) Nothing items /\ kept_ok s rows m Nothing items /\
                   step_ok s rows (respond s m Opening) (Just (length rows)) items /\ kept_ok s rows m (Just (length rows)) items) =
  take_all (length rows) rows;
  let Pair m1 _ = respond s m Reopen in
  let Pair m2 _ = respond s m Opening in
  quietly s rows m m1 o Nothing items;
  quietly s rows m m o Nothing items;
  quietly s rows m m2 o (Just (length rows)) items;
  quietly s rows m m o (Just (length rows)) items

let opened_keeps (#c #ev #st #rj #ac: Type0) (#k #h #tx: eqtype)
                 (s: setup c ev st rj ac k h tx) (rows: list (record ev k h ac)) (m: component c ev st rj k h ac tx)
                 (floor: nat) (items: list (item c ev k h ac)) (upto: opt nat)
  : Lemma (requires kept_ok s rows m (Just floor) items /\ (match upto with | Just n -> floor <= n | Nothing -> True))
          (ensures (let read = match upto with | Just n -> Just (take n rows) | Nothing -> Nothing in
                    step_ok s rows (respond s m (Opened read)) Nothing items /\ kept_ok s rows m Nothing items)) =
  quietly s rows m m (Just floor) Nothing items;
  match upto with
  | Nothing -> let Pair m' _ = respond s m (Opened Nothing) in quietly s rows m m' (Just floor) Nothing items
  | Just n ->
      let cur : current st k h = rehydrate s.genesis s.d (take n rows) in
      opening_holds s.link s.genesis s.d rows n;
      let m1 : component c ev st rj k h ac tx = Component m.runs (Just cur) m.in_flight m.last false in
      introduce forall (key: k). has_key key (take floor rows) ==> Just? (lookup key cur.keys)
      with introduce _ ==> _ with take_more_has_key key floor n rows;
      quietly s rows m m1 (Just floor) Nothing items;
      let Pair m' _ = respond s m (Opened (Just (take n rows))) in
      match m.in_flight with
      | Nothing -> ()
      | Just f ->
          (match lookup f.key cur.keys, f.at with
           | Just _, _ -> take_has_key f.key n rows; quietly s rows m1 m' Nothing Nothing items
           | Nothing, Waiting -> reading_on s rows m1 Nothing items f
           | Nothing, _ -> ())

let answer_keeps (#c #ev #st #rj #ac: Type0) (#k #h #tx: eqtype)
                 (s: setup c ev st rj ac k h tx) (rows: list (record ev k h ac)) (m: component c ev st rj k h ac tx)
                 (o: opt nat) (items: list (item c ev k h ac)) (command: c) (key: k) (after: anchor h)
                 (rs: list (record ev k h ac)) (answer: told)
  : Lemma (requires kept_ok s rows m o items /\ not (asks key items) /\
                    item_ok s rows m o (Item command (AppendAt key after rs) (Just (Told answer))))
          (ensures step_ok s rows (respond s m (AppendAnswered key answer)) o items) =
  let Pair m' _ = respond s m (AppendAnswered key answer) in
  if not (flies m key) then quietly s rows m m' o o items
  else
    match m.in_flight with
    | Just f ->
        (match answer, m.held with
         | WasRefused, _ -> quietly s rows m m' o o items
         | WasAppended, Just cur ->
             absorb_holds s.link s.genesis s.d rows cur rs;
             (match absorb s.d cur rs with
              | Just _ ->
                  (match s.d.decide command (rehydrate #c #ev #st #rj #h #ac #k s.genesis s.d (take after.at rows)).state with
                   | Events events -> chain_has_key s.link after s.actor key 0 events key
                   | Rejects _ -> ());
                  segment_has_key key rows rs;
                  quietly s rows m m' o o items
              | Nothing -> reading_on s rows m o items f)
         | _ -> reading_on s rows m o items f)
    | Nothing -> ()

let tail_keeps (#c #ev #st #rj #ac: Type0) (#k #h #tx: eqtype)
               (s: setup c ev st rj ac k h tx) (rows: list (record ev k h ac)) (m: component c ev st rj k h ac tx)
               (o: opt nat) (items: list (item c ev k h ac)) (read: opt (list (record ev k h ac)))
  : Lemma (requires kept_ok s rows m o items /\ (match read with | Just rs -> segment rows rs | Nothing -> True))
          (ensures step_ok s rows (respond s m (TailRead read)) o items) =
  let Pair m' _ = respond s m (TailRead read) in
  match m.in_flight, m.held, read with
  | Just (Flight _ _ Reading _ _), Nothing, _ -> let Just f = m.in_flight in reading_on s rows m o items f
  | Just (Flight _ _ Reading _ _), Just cur, Just rs ->
      let Just f = m.in_flight in
      absorb_holds s.link s.genesis s.d rows cur rs;
      (match absorb s.d cur rs with
       | Nothing -> quietly s rows m m' o o items
       | Just cur' ->
           let m1 = with_held (Just cur') m in
           quietly s rows m m1 o o items;
           deciding_keeps s rows m1 o items false f cur')
  | _ -> quietly s rows m m' o o items

(* ───────────────────────────────────────────────────────────────────
   Through the machine.
   ─────────────────────────────────────────────────────────────────── *)

/// A message told: whether the gate let its step through or not, all is as it should be, and the store is as it was. The
/// opening may be changed with it.
let telling_keeps (#c #ev #st #rj #ac: Type0) (#k #h #tx: eqtype)
                  (s: setup c ev st rj ac k h tx) (w: world c ev st rj k h ac tx) (msg: message c ev k h ac) (o: opt nat)
  : Lemma (requires quiet w.machine /\ kept_ok s w.shared.shared.rows w.machine.model o w.items /\
                    step_ok s w.shared.shared.rows (respond s w.machine.model msg) o w.items)
          (ensures (let w' = tell s w msg in
                    w'.shared == w.shared /\ w'.opening == w.opening /\ quiet w'.machine /\
                    kept_ok s w.shared.shared.rows w'.machine.model o w'.items)) =
  dispatch_takes s w.machine msg;
  let Pair m' effs = respond s w.machine.model msg in
  since_append w.machine.handed effs;
  C.append_nil w.machine.handed;
  since_append w.machine.handed [];
  append_nil w.items

#pop-options

(* ───────────────────────────────────────────────────────────────────
   The theorems.
   ─────────────────────────────────────────────────────────────────── *)

#push-options "--fuel 1 --ifuel 1"

/// **`asking_is_deciding`.** A command given to an idle component that holds an aggregate, through the step machine: when the
/// gate lets the step through, what is handed to the store is one append, of exactly the events `decide` gives on the
/// aggregate held, every one and in order, chained from its head and under the command's key; or, when it gives none or
/// refuses, one read of what the stream has gained; or nothing at all, when the aggregate knows the key. When the gate
/// does not, nothing is handed over. Either way the aggregate held is as it was, and so is the store.
let asking_is_deciding (#c #ev #st #rj #ac: Type0) (#k #h #tx: eqtype)
                       (s: setup c ev st rj ac k h tx) (w: world c ev st rj k h ac tx) (key: k) (command: c) (cur: current st k h)
  : Lemma (requires all_ok s w /\ w.machine.model.held == Just cur /\ w.machine.model.in_flight == Nothing)
          (ensures (let w' = happen s w (Says key command) in
                    w'.shared == w.shared /\ w'.machine.model.held == Just cur /\
                    (w'.machine.handed == w.machine.handed \/
                     w'.machine.handed ==
                       C.append w.machine.handed
                         (match lookup key cur.keys with
                          | Just _ -> []
                          | Nothing ->
                              match s.d.decide command cur.state with
                              | Events (e :: rest) -> [AppendAt key cur.head (chain s.link cur.head s.actor key 0 (e :: rest))]
                              | _ -> [ReadAfter cur.head])))) =
  let rows = w.shared.shared.rows in
  let before = take cur.head.at rows in
  dispatch_takes s w.machine (AskAs key command);
  chained_take s.link (Anchor 0 s.genesis) rows cur.head.at;
  handle_is_a_batch s.link s.genesis s.d s.actor key command before

/// An append that was decided at a place is what `handle` answers, read at that place.
let decided_is_handled (#c #ev #st #rj #ac: Type0) (#k #h #tx: eqtype)
                       (s: setup c ev st rj ac k h tx) (rows: list (record ev k h ac)) (command: c) (key: k) (after: anchor h)
                       (rs: list (record ev k h ac))
  : Lemma (requires chained s.link (Anchor 0 s.genesis) rows /\ decided_there s rows command key after rs)
          (ensures (let read : current st k h = rehydrate s.genesis s.d (take after.at rows) in
                    holds_a_prefix s.genesis s.d rows read /\ read.head == after /\
                    (match handle s.link s.d s.actor key command read read with
                     | Appended _ rs' -> rs' == rs
                     | _ -> False))) =
  prefix_held s.link s.genesis s.d rows after.at

/// **`performing_is_handling`.** An append that is with the store, performed whenever it is and whatever was stored before
/// it, is `Decider.handle_stored` for its command, read at the place it was decided at: the store after is that store, and
/// the answer is that answer.
let performing_is_handling (#c #ev #st #rj #ac: Type0) (#k #h #tx: eqtype)
                           (s: setup c ev st rj ac k h tx) (on: store ev k h ac) (command: c) (key: k) (after: anchor h)
                           (rs: list (record ev k h ac))
  : Lemma (requires store_ok s.link s.genesis on /\ decided_there s on.rows command key after rs)
          (ensures (let read : current st k h = rehydrate s.genesis s.d (take after.at on.rows) in
                    let Pair reply on' = perform_effect s Clearly (AppendAt key after rs) on in
                    let Pair answer on'' = handle_stored s.keyed s.link s.genesis s.d s.actor key command read on in
                    on' == on'' /\
                    (match answer with
                     | SAppended _ rs' -> reply == Told WasAppended /\ rs' == rs /\ on'.rows == append on.rows rs /\ segment on'.rows rs
                     | SAlreadyStored _ -> reply == Told WasStored
                     | SStale _ _ -> reply == Told WasStale
                     | _ -> False))) =
  let origin = Anchor 0 s.genesis in
  let read : current st k h = rehydrate s.genesis s.d (take after.at on.rows) in
  decided_is_handled s on.rows command key after rs;
  handle_whole_or_nothing s.keyed s.link s.genesis s.d s.actor key command read on;
  let Pair answer _ = handle_stored s.keyed s.link s.genesis s.d s.actor key command read on in
  match answer with
  | SAppended _ _ ->
      head_counts s.link origin on.rows;
      drop_append on.rows rs;
      take_append on.rows rs;
      take_all (length rs) rs
  | _ -> ()

/// What a performed effect leaves: a stream that hangs together and only grew, nothing more under a key it held, and an answer
/// that is as it should be.
let performing_keeps (#c #ev #st #rj #ac: Type0) (#k #h #tx: eqtype)
                     (s: setup c ev st rj ac k h tx) (how: manner) (on: store ev k h ac) (m: component c ev st rj k h ac tx)
                     (o: opt nat) (command: c) (e: effect_ ev k h ac)
  : Lemma (requires store_ok s.link s.genesis on /\ item_ok s on.rows m o (Item command e Nothing))
          (ensures (let Pair reply on' = perform_effect s how e on in
                    store_ok s.link s.genesis on' /\ grew on.rows on'.rows /\
                    (forall (key: k). has_key key on.rows ==> has_key key on'.rows /\ under key on'.rows == under key on.rows) /\
                    (match reply with
                     | Told WasAppended -> (match e with | AppendAt _ _ rs -> segment on'.rows rs | _ -> False)
                     | ReadBack (Just rs) -> segment on'.rows rs
                     | _ -> True))) =
  grew_refl on.rows;
  match e with
  | ReadAfter after -> tail_is_segment s.link s.genesis on.rows after.at
  | AppendAt key after rs ->
      let read : current st k h = rehydrate s.genesis s.d (take after.at on.rows) in
      decided_is_handled s on.rows command key after rs;
      performing_is_handling s on command key after rs;
      handle_whole_or_nothing s.keyed s.link s.genesis s.d s.actor key command read on;
      // The store is what it would be had another writer, holding that aggregate, asked the command.
      let writer : Decider.world ev st k h ac = World on [read] in
      introduce forall (other: k). has_key other on.rows ==>
        (let Pair _ on' = handle_stored s.keyed s.link s.genesis s.d s.actor key command read on in
         has_key other on'.rows /\ under other on'.rows == under other on.rows)
      with introduce _ ==> _ with begin
        assert (all_hold s.genesis s.d on.rows ([] <: list (current st k h)));
        assert (world_ok s.link s.genesis s.d writer);
        perform_stores_once s.link s.genesis s.d writer (Ask 0 s.keyed s.actor key command) other
      end

#push-options "--fuel 2"
let one_item (#c #ev #k #h #ac: Type0) (command: c) (e: effect_ ev k h ac)
  : Lemma (append ([] <: list (item c ev k h ac)) (items_of command [e]) == [Item command e Nothing]) = ()

let one_answer (#a: Type0) (i i': a)
  : Lemma (item_at 0 [i] == Just i /\ set 0 i' [i] == [i'] /\ item_at 0 [i'] == Just i' /\ without 0 [i'] == []) = ()
#pop-options

/// **`es_component_simulates_decider`.** Ask an idle component a command that decides events, let its append be performed, and
/// give it the answer: the store is what `Decider.handle_stored` makes of that command, read at the aggregate the component
/// held; and the aggregate the component then holds is the one `handle_stored` answers, the rehydration of the whole
/// stream, when it stored them, and the one it held when it did not. The model moved with the answer and not before
/// (`asking_is_deciding`). The gate is taken to let the two steps through.
let es_component_simulates_decider (#c #ev #st #rj #ac: Type0) (#k #h #tx: eqtype)
                                   (s: setup c ev st rj ac k h tx) (w: world c ev st rj k h ac tx) (key: k) (command: c)
                                   (cur: current st k h)
  : Lemma (requires all_ok s w /\ w.machine.model.held == Just cur /\ w.machine.model.in_flight == Nothing /\ w.items == [] /\
                    (forall (p: M.proposal (effect_ ev k h ac)). s.gate p == M.Allow) /\
                    Nothing? (lookup key cur.keys) /\
                    (match s.d.decide command cur.state with | Events (_ :: _) -> True | _ -> False))
          (ensures (let asked = happen s w (Says key command) in
                    let performed = happen s asked (Performs 0 Clearly) in
                    let told = happen s performed (Answers 0) in
                    let Pair answer after = handle_stored s.keyed s.link s.genesis s.d s.actor key command cur w.shared.shared in
                    asked.machine.model.held == Just cur /\ performed.machine.model.held == Just cur /\
                    told.shared.shared == after /\
                    (match answer with
                     | SAppended now records ->
                         told.machine.model.held == Just now /\ now == rehydrate s.genesis s.d after.rows /\
                         told.machine.model.last == Just (Pair key (OStored records)) /\ told.items == []
                     | _ -> told.machine.model.held == Just cur))) =
  let rows = w.shared.shared.rows in
  let before = take cur.head.at rows in
  let m = w.machine.model in
  chained_take s.link (Anchor 0 s.genesis) rows cur.head.at;
  handle_is_a_batch s.link s.genesis s.d s.actor key command before;
  asking_keeps s rows m w.opening w.items key command;
  // Asked: one append is with the store.
  dispatch_takes s w.machine (AskAs key command);
  let Appended _ rs = handle s.link s.d s.actor key command cur cur in
  let asked = happen s w (Says key command) in
  let effs = (respond s m (AskAs key command)).second in
  since_append w.machine.handed effs;
  let e = AppendAt key cur.head rs in
  one_item command e;
  assert (asked.items == [Item command e Nothing]);
  telling_keeps s w (AskAs key command) w.opening;
  assert (item_ok s rows asked.machine.model w.opening (Item command e Nothing));
  // Performed: it is `handle_stored`.
  performing_is_handling s w.shared.shared command key cur.head rs;
  handle_whole_or_nothing s.keyed s.link s.genesis s.d s.actor key command cur w.shared.shared;
  let Pair reply after = perform_effect s Clearly e w.shared.shared in
  let performed = happen s asked (Performs 0 Clearly) in
  one_answer (Item command e Nothing) (Item command e (Just reply));
  // Answered: the model takes the answer.
  let Told t = reply in
  dispatch_takes s performed.machine (AppendAnswered key t);
  let held = (respond s performed.machine.model (AppendAnswered key t)).second in
  since_append performed.machine.handed held

/// What may happen next keeps all of it, and takes nothing from under a key and adds nothing.
let happening_keeps (#c #ev #st #rj #ac: Type0) (#k #h #tx: eqtype)
                    (s: setup c ev st rj ac k h tx) (w: world c ev st rj k h ac tx) (a: act_ c k ac)
  : Lemma (requires all_ok s w)
          (ensures (let w' = happen s w a in
                    let rows = w.shared.shared.rows in
                    let rows' = w'.shared.shared.rows in
                    all_ok s w' /\ grew rows rows' /\
                    (forall (key: k). has_key key rows ==> has_key key rows' /\ under key rows' == under key rows))) =
  let rows = w.shared.shared.rows in
  let m = w.machine.model in
  grew_refl rows;
  match a with
  | Says key command ->
      asking_keeps s rows m w.opening w.items key command;
      telling_keeps s w (AskAs key command) w.opening
  | Reopens ->
      reopening_keeps s rows m w.opening w.items;
      telling_keeps s w Reopen Nothing
  | Opens ->
      reopening_keeps s rows m w.opening w.items;
      telling_keeps s w Opening (Just (length rows))
  | IsOpened upto ->
      (match w.opening with
       | Nothing -> ()
       | Just floor ->
           let upto = match upto with | Nothing -> Nothing | Just n -> Just (if n < floor then floor else n) in
           opened_keeps s rows m floor w.items upto;
           telling_keeps s w (Opened (match upto with | Just n -> Just (take n rows) | Nothing -> Nothing)) Nothing)
  | Performs n how ->
      (match item_at n w.items with
       | Just (Item command e Nothing) ->
           taken_out s rows m w.opening n w.items;
           performing_keeps s how w.shared.shared m w.opening command e;
           let Pair reply after = perform_effect s how e w.shared.shared in
           kept_survives s rows after.rows m w.opening w.items;
           all_survive s.genesis s.d rows after.rows w.shared.writers;
           taken_out s after.rows m w.opening n w.items;
           answered_in_place s after.rows m w.opening n (Item command e Nothing) (Item command e (Just reply)) w.items
       | _ -> ())
  | Answers n ->
      (match item_at n w.items with
       | Just (Item command e (Just answer)) ->
           taken_out s rows m w.opening n w.items;
           let w1 = MkWorld w.shared w.machine (without n w.items) w.opening in
           (match e, answer with
            | AppendAt key after rs, Told t ->
                answer_keeps s rows m w.opening w1.items command key after rs t;
                telling_keeps s w1 (AppendAnswered key t) w.opening
            | ReadAfter _, ReadBack read ->
                tail_keeps s rows m w.opening w1.items read;
                telling_keeps s w1 (TailRead read) w.opening
            | _ -> ())
       | _ -> ())
  | Elsewhere a ->
      perform_keeps s.link s.genesis s.d w.shared a;
      introduce forall (key: k). has_key key rows ==>
        (let w' = perform s.link s.genesis s.d w.shared a in
         has_key key w'.shared.rows /\ under key w'.shared.rows == under key rows)
      with introduce _ ==> _ with perform_stores_once s.link s.genesis s.d w.shared a key;
      kept_survives s rows (perform s.link s.genesis s.d w.shared a).shared.rows m w.opening w.items
  | Restarts again ->
      reopening_keeps s rows m w.opening w.items;
      if again then begin
        unanswered_ok s rows m Nothing w.items;
        let w1 = MkWorld w.shared (M.initial m) (unanswered w.items) Nothing in
        reopening_keeps s rows m Nothing w1.items;
        telling_keeps s w1 Opening (Just (length rows))
      end
      else begin
        let w1 = MkWorld w.shared (M.initial m) [] Nothing in
        let Pair m' _ = respond s m Interrupted in
        quietly s rows m m' Nothing Nothing [];
        telling_keeps s w1 Interrupted Nothing;
        let w2 = tell s w1 Interrupted in
        reopening_keeps s rows w2.machine.model Nothing w2.items;
        telling_keeps s w2 Opening (Just (length rows))
      end

/// **`every_run_keeps_the_fold`.** After any run, whoever else writes and in whatever order effects are performed and
/// answered, when answers say nothing, when the component is restarted with its effects sent again or not, and whatever
/// the gate lets through: the aggregate the component holds is the rehydration of a prefix of the stream; a command it calls
/// stored is one whose key the stream holds; every append still with the store is its command's decision on the fold of
/// the records it hangs from; the stream only grew; and nothing was added under a key it held.
let rec every_run_keeps_the_fold (#c #ev #st #rj #ac: Type0) (#k #h #tx: eqtype)
                                 (s: setup c ev st rj ac k h tx) (w: world c ev st rj k h ac tx) (acts: list (act_ c k ac))
  : Lemma (requires all_ok s w)
          (ensures (let w' = all_happen s w acts in
                    let rows = w.shared.shared.rows in
                    let rows' = w'.shared.shared.rows in
                    all_ok s w' /\ grew rows rows' /\
                    (forall (key: k). has_key key rows ==> has_key key rows' /\ under key rows' == under key rows)))
          (decreases acts) =
  match acts with
  | [] -> grew_refl w.shared.shared.rows
  | a :: rest ->
      happening_keeps s w a;
      let next = happen s w a in
      every_run_keeps_the_fold s next rest;
      grew_trans w.shared.shared.rows next.shared.shared.rows (all_happen s next rest).shared.shared.rows

/// A component that has not started, over a store other writers may have written to, is such a world.
let fresh_is_ok (#c #ev #st #rj #ac: Type0) (#k #h #tx: eqtype)
                (s: setup c ev st rj ac k h tx) (shared: Decider.world ev st k h ac)
  : Lemma (requires world_ok s.link s.genesis s.d shared)
          (ensures all_ok s (MkWorld shared (M.initial fresh) [] Nothing)) = ()

#pop-options
