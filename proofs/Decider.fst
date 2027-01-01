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

/// Phase 874 — event sourcing: a decider, the log it is folded from, and a read model, modelled in F*.
///
/// # What this module is
///
/// A model of `src/Fuaran.MVU.EventSourcing`: `Aggregate.fs` (`advance`, `rehydrate`, `handle`), `Stored.fs`
/// (`catchUp`, `handle`, `handleWithin`) and `ReadModel.fs` (`advance`, `catchUp`), with the parts of the two libraries
/// below them those functions stand on: Core's chained records, key index and batch compare-and-append, and a store's
/// guarded append, plain and keyed. All of it is concrete here, the fold, the head check, the key check and the
/// batch included, and the differential runs the extraction of this file beside the shipped package, whole records compared.
///
/// # The parameters, and what is assumed of each
///
/// The command `c` (with its stamp), event `ev`, state `st`, rejection `rj`, actor `ac`, view `v` and row `x` types are any
/// `Type0`; keys `k`, hashes `h` and stream names `sm` have an equality. `decide` and `evolve` are any total functions of their
/// arguments: that an application's are functions, and read nothing else, is assumed and not proved
/// (`es-evolve-is-a-function`). `link`, the chain's hash, is ANY function: no theorem here rests on its being injective,
/// because a store's head is a count and a hash and a holder's history is a prefix of the store's. `others` is what other
/// writers do to the store between this writer's acts, and is any function that only appends well-chained records. The store
/// is one value that one act at a time changes: that a host's store serialises its appends to a stream is assumed
/// (`es-host-serialises-a-stream`). A feed is a list whose positions rise.
///
/// # The theorems
///
///   * `state_is_the_fold` — after any run of writers asking and reading, every aggregate a writer holds is the
///     rehydration of a prefix of the stream: its state, tip and key index together. An answer that stores, and a
///     catch-up, leave it the rehydration of the whole.
///   * `handle_whole_or_nothing` — a handled command appends exactly the events it decided on the whole stream's own
///     state, in order, under its key, numbered from zero and chained from the stream's head; or the store is unchanged.
///   * `replay_never_decides` — two deciders that agree on the initial state and on `evolve`, whatever their commands,
///     rejections and decisions, rehydrate every stream to the same aggregate.
///   * `retry_decides_on_what_it_appends_to` — what a bounded retry stores, with other writers appending before every act of
///     the store, was decided on the fold of exactly the records it is stored after.
///   * `a_key_is_stored_once` — once a stream holds a command's key, nothing any writer asks adds another record under it,
///     whatever that writer has read and whether or not the store takes keys.
///   * `catch_up_is_the_fold` — from any run of catch-ups of any sizes, with the feed growing between them, a view is the
///     fold of the feed's entries up to its position, so where it stopped made no difference.
///
/// # What is not modelled
///
/// A record's text, a store that fails or cannot say whether it kept a row, a row that does not decode, and a stream
/// compacted or retired under a reader. The package answers each by a case of its own, and the laws test them.
///
/// Nothing is admitted or assumed.
module Decider

#set-options "--fuel 0 --ifuel 0"

(* ───────────────────────────────────────────────────────────────────
   Small closed types the model owns, so the extraction references
   `Prims` and nothing else.
   ─────────────────────────────────────────────────────────────────── *)

/// F#: `'a * 'b`.
type pair (a b: Type0) =
  | Pair : first: a -> second: b -> pair a b

/// F#: `'a option`.
type opt (a: Type0) =
  | Nothing : opt a
  | Just : value: a -> opt a

/// F#: `Fact<'event>` — an event, its command's key, its place in the decision.
type fact (ev k: Type0) =
  | Fact : event: ev -> key: k -> place: nat -> fact ev k

/// F#: Core's `Anchor`, and a store's `Head` read as one — how many records there are, and the last one's hash.
type anchor (h: Type0) =
  | Anchor : at: nat -> tip: h -> anchor h

/// F#: Core's `OpRecord<Fact<'event>>`.
type record (ev k h ac: Type0) =
  | Record : seq: nat -> actor: ac -> op: fact ev k -> prev: h -> hash: h -> record ev k h ac

/// F#: `Result<'event list, 'rej>` — what a command decides.
type decision (ev rj: Type0) =
  | Events : events: list ev -> decision ev rj
  | Rejects : why: rj -> decision ev rj

/// F#: `Decider<'cmd, 'event, 'state, 'rej>`, the stamp inside the command.
noeq type decider (c ev st rj: Type0) =
  | MkDecider : initial: st -> decide: (c -> st -> decision ev rj) -> evolve: (st -> ev -> st) -> decider c ev st rj

/// F#: `Current<'state>`. The index pairs a key with the sequence and hash of the first record it produced.
type current (st k h: Type0) =
  | Current : state: st -> head: anchor h -> keys: list (pair k (pair nat h)) -> current st k h

/// F#: `Result<Handled<'event, 'state>, Refused<'rej>>`.
type handled (ev st rj k h ac: Type0) =
  | Appended : now: current st k h -> records: list (record ev k h ac) -> handled ev st rj k h ac
  | Duplicate : existing: pair nat h -> handled ev st rj k h ac
  | Rejected : why: rj -> handled ev st rj k h ac
  | Stale : expected: h -> actual: h -> handled ev st rj k h ac

/// One stream of a store: its rows, and the keys a keyed append has recorded, each with its receipt.
type store (ev k h ac: Type0) =
  | Store : rows: list (record ev k h ac) -> receipts: list (pair k (anchor h)) -> store ev k h ac

/// F#: a guarded append's answer — `KeyedOutcome`, and `AppendRefusal.Stale`.
type kept (h: Type0) =
  | Kept : kept h
  | Known : receipt: anchor h -> kept h
  | Moved : expected: anchor h -> actual: anchor h -> kept h

/// F#: `Result<StoredOutcome<'event, 'state>, StoredRefusal<'rej>>`.
type stored (ev st rj k h ac: Type0) =
  | SAppended : now: current st k h -> records: list (record ev k h ac) -> stored ev st rj k h ac
  | SDuplicate : existing: pair nat h -> stored ev st rj k h ac
  | SAlreadyStored : receipt: anchor h -> stored ev st rj k h ac
  | SRejected : why: rj -> stored ev st rj k h ac
  | SStale : expected: h -> actual: h -> stored ev st rj k h ac
  | SDetached : stored ev st rj k h ac

/// The chain's hash: of a record's sequence, its predecessor's hash, its actor and its fact.
unfold type linker (ev k h ac: Type0) = nat -> h -> ac -> fact ev k -> h

(* ───────────────────────────────────────────────────────────────────
   Lists — the model's own helpers.
   ─────────────────────────────────────────────────────────────────── *)

#push-options "--fuel 1 --ifuel 1"

let rec length (#a: Type0) (xs: list a) : Tot nat (decreases xs) =
  match xs with
  | [] -> 0
  | _ :: rest -> 1 + length rest

let rec append (#a: Type0) (xs ys: list a) : Tot (list a) (decreases xs) =
  match xs with
  | [] -> ys
  | x :: rest -> x :: append rest ys

let rec take (#a: Type0) (n: nat) (xs: list a) : Tot (list a) (decreases xs) =
  match xs with
  | [] -> []
  | x :: rest -> if n = 0 then [] else x :: take (n - 1) rest

let rec drop (#a: Type0) (n: nat) (xs: list a) : Tot (list a) (decreases xs) =
  match xs with
  | [] -> []
  | _ :: rest -> if n = 0 then xs else drop (n - 1) rest

/// The value first paired with a key.
let rec lookup (#k: eqtype) (#a: Type0) (key: k) (xs: list (pair k a)) : Tot (opt a) (decreases xs) =
  match xs with
  | [] -> Nothing
  | Pair key' value :: rest -> if key' = key then Just value else lookup key rest

/// The `n`th writer, or `fallback`.
let rec nth (#a: Type0) (n: nat) (fallback: a) (xs: list a) : Tot a (decreases xs) =
  match xs with
  | [] -> fallback
  | x :: rest -> if n = 0 then x else nth (n - 1) fallback rest

let rec set (#a: Type0) (n: nat) (value: a) (xs: list a) : Tot (list a) (decreases xs) =
  match xs with
  | [] -> []
  | x :: rest -> if n = 0 then value :: rest else x :: set (n - 1) value rest

(* ───────────────────────────────────────────────────────────────────
   The aggregate — `Aggregate.fs`.
   ─────────────────────────────────────────────────────────────────── *)

/// F#: `KeyIndex.add` — a key keeps the first record it was added with.
let index_add (#k: eqtype) (#a: Type0) (key: k) (value: a) (keys: list (pair k a)) : list (pair k a) =
  match lookup key keys with
  | Just _ -> keys
  | Nothing -> Pair key value :: keys

/// The aggregate after one record: `Evolve`, the tip and the index.
let take_record (#c #ev #st #rj #h #ac: Type0) (#k: eqtype)
                (d: decider c ev st rj) (at: current st k h) (r: record ev k h ac) : current st k h =
  Current (d.evolve at.state r.op.event) (Anchor (r.seq + 1) r.hash) (index_add r.op.key (Pair r.seq r.hash) at.keys)

/// F#: `Aggregate.advance`'s fold.
let rec advance (#c #ev #st #rj #h #ac: Type0) (#k: eqtype)
                (d: decider c ev st rj) (at: current st k h) (rs: list (record ev k h ac))
  : Tot (current st k h) (decreases rs) =
  match rs with
  | [] -> at
  | r :: rest -> advance d (take_record d at r) rest

/// F#: `Aggregate.initial`.
let initial_of (#c #ev #st #rj #h: Type0) (#k: eqtype) (genesis: h) (d: decider c ev st rj) : current st k h =
  Current d.initial (Anchor 0 genesis) []

/// F#: `Aggregate.rehydrate`. It is handed the whole decider, `decide` included: that it does not matter which is a
/// theorem below and not a consequence of its type.
let rehydrate (#c #ev #st #rj #h #ac: Type0) (#k: eqtype)
              (genesis: h) (d: decider c ev st rj) (rs: list (record ev k h ac)) : current st k h =
  advance d (initial_of genesis d) rs

/// F#: `Facts.ofDecision` and the records Core's batch verb chains from `from`.
let rec chain (#ev #k #h #ac: Type0)
              (link: linker ev k h ac) (from: anchor h) (actor: ac) (key: k) (place: nat) (events: list ev)
  : Tot (list (record ev k h ac)) (decreases events) =
  match events with
  | [] -> []
  | e :: rest ->
      let op = Fact e key place in
      let hash = link from.at from.tip actor op in
      Record from.at actor op from.tip hash :: chain link (Anchor (from.at + 1) hash) actor key (place + 1) rest

/// F#: `Aggregate.handle` — the key, then the decision, then the head, then the batch.
let handle (#c #ev #st #rj #ac: Type0) (#k #h: eqtype)
           (link: linker ev k h ac) (d: decider c ev st rj) (actor: ac) (key: k) (command: c) (read now: current st k h)
  : handled ev st rj k h ac =
  match lookup key now.keys with
  | Just existing -> Duplicate existing
  | Nothing ->
      match d.decide command read.state with
      | Rejects why -> Rejected why
      | Events events ->
          if now.head.tip = read.head.tip then
            let records = chain link now.head actor key 0 events in
            Appended (advance d (Current read.state now.head now.keys) records) records
          else Stale read.head.tip now.head.tip

(* ───────────────────────────────────────────────────────────────────
   Over a store — `Stored.fs`.
   ─────────────────────────────────────────────────────────────────── *)

/// Where the next record hangs after `rs`, which hang from `from`: a store's head.
let rec head_of (#ev #k #h #ac: Type0) (from: anchor h) (rs: list (record ev k h ac)) : Tot (anchor h) (decreases rs) =
  match rs with
  | [] -> from
  | r :: rest -> head_of (Anchor (r.seq + 1) r.hash) rest

/// A store's guarded append, keyed or plain. A key the store has recorded answers its receipt whatever the head; then the
/// head is checked; then every row is kept, or none. No rows record no key.
let store_append (#ev #ac: Type0) (#k #h: eqtype)
                 (keyed: bool) (genesis: h) (key: k) (expected: anchor h) (rs: list (record ev k h ac)) (s: store ev k h ac)
  : pair (kept h) (store ev k h ac) =
  match (if keyed then lookup key s.receipts else Nothing) with
  | Just receipt -> Pair (Known receipt) s
  | Nothing ->
      let actual = head_of (Anchor 0 genesis) s.rows in
      if actual = expected then
        let rows = append s.rows rs in
        Pair Kept (Store rows (if keyed && length rs > 0 then Pair key (head_of (Anchor 0 genesis) rows) :: s.receipts else s.receipts))
      else Pair (Moved expected actual) s

/// F#: `Stored.handle` — decide on what was read, then one guarded append at the head it was read at.
let handle_stored (#c #ev #st #rj #ac: Type0) (#k #h: eqtype)
                  (keyed: bool) (link: linker ev k h ac) (genesis: h) (d: decider c ev st rj)
                  (actor: ac) (key: k) (command: c) (read: current st k h) (s: store ev k h ac)
  : pair (stored ev st rj k h ac) (store ev k h ac) =
  match handle link d actor key command read read with
  | Duplicate existing -> Pair (SDuplicate existing) s
  | Rejected why -> Pair (SRejected why) s
  | Stale expected actual -> Pair (SStale expected actual) s
  | Appended now records ->
      let Pair answer after = store_append keyed genesis key read.head records s in
      match answer with
      | Kept -> Pair (SAppended now records) after
      | Known receipt -> Pair (SAlreadyStored receipt) after
      | Moved expected actual -> Pair (SStale expected.tip actual.tip) after

/// F#: `Stored.catchUp` — the records past the tip, which must hang from it; none means the store's head is the tip.
let catch_up (#c #ev #st #rj #ac: Type0) (#k #h: eqtype)
             (genesis: h) (d: decider c ev st rj) (read: current st k h) (rows: list (record ev k h ac))
  : opt (current st k h) =
  match drop read.head.at rows with
  | [] -> if head_of (Anchor 0 genesis) rows = read.head then Just read else Nothing
  | r :: rest ->
      if r.seq = read.head.at && r.prev = read.head.tip then Just (advance d read (r :: rest)) else Nothing

/// F#: `Stored.handleWithin` — `others n` is what other writers do before this writer's `n`th act on the store.
let rec handle_within (#c #ev #st #rj #ac: Type0) (#k #h: eqtype)
                      (keyed: bool) (link: linker ev k h ac) (genesis: h) (d: decider c ev st rj)
                      (others: nat -> store ev k h ac -> store ev k h ac) (act: nat) (retries: nat)
                      (actor: ac) (key: k) (command: c) (read: current st k h) (s: store ev k h ac)
  : Tot (pair (stored ev st rj k h ac) (store ev k h ac)) (decreases retries) =
  let Pair answer after = handle_stored keyed link genesis d actor key command read (others act s) in
  match answer with
  | SStale _ _ ->
      if retries = 0 then Pair answer after
      else
        let now = others (act + 1) after in
        (match catch_up genesis d read now.rows with
         | Nothing -> Pair SDetached now
         | Just current -> handle_within keyed link genesis d others (act + 2) (retries - 1) actor key command current now)
  | _ -> Pair answer after

(* ───────────────────────────────────────────────────────────────────
   Writers, interleaved.
   ─────────────────────────────────────────────────────────────────── *)

/// What a writer does next: ask a command of the aggregate it holds, or catch it up.
type act (c k ac: Type0) =
  | Ask : writer: nat -> keyed: bool -> actor: ac -> key: k -> command: c -> act c k ac
  | Read : writer: nat -> act c k ac

/// One stream's store and every writer's own aggregate.
type world (ev st k h ac: Type0) =
  | World : shared: store ev k h ac -> writers: list (current st k h) -> world ev st k h ac

/// One act. A writer keeps what an append gives it, and otherwise what it held.
let perform (#c #ev #st #rj #ac: Type0) (#k #h: eqtype)
            (link: linker ev k h ac) (genesis: h) (d: decider c ev st rj) (w: world ev st k h ac) (a: act c k ac)
  : world ev st k h ac =
  match a with
  | Ask writer keyed actor key command ->
      let held = nth writer (initial_of genesis d) w.writers in
      let Pair answer after = handle_stored keyed link genesis d actor key command held w.shared in
      (match answer with
       | SAppended now _ -> World after (set writer now w.writers)
       | _ -> World after w.writers)
  | Read writer ->
      let held = nth writer (initial_of genesis d) w.writers in
      (match catch_up genesis d held w.shared.rows with
       | Just now -> World w.shared (set writer now w.writers)
       | Nothing -> w)

let rec run (#c #ev #st #rj #ac: Type0) (#k #h: eqtype)
            (link: linker ev k h ac) (genesis: h) (d: decider c ev st rj) (w: world ev st k h ac) (acts: list (act c k ac))
  : Tot (world ev st k h ac) (decreases acts) =
  match acts with
  | [] -> w
  | a :: rest -> run link genesis d (perform link genesis d w a) rest

(* ───────────────────────────────────────────────────────────────────
   Read models — `ReadModel.fs`.
   ─────────────────────────────────────────────────────────────────── *)

/// F#: `FeedEntry`, its row decoded.
type entry (sm x: Type0) =
  | Entry : position: nat -> stream: sm -> body: x -> entry sm x

/// F#: `ReadModel<'event, 'view>`.
noeq type read_model (sm x v: Type0) =
  | MkReadModel : reads: (sm -> bool) -> first_view: v -> apply: (v -> entry sm x -> v) -> read_model sm x v

/// F#: `ReadModelCheckpoint<'view>`.
type checkpoint (v: Type0) =
  | Checkpoint : upto: nat -> view: v -> checkpoint v

/// F#: `ReadModel.advance`.
let rec take_entries (#sm #x #v: Type0) (m: read_model sm x v) (from: checkpoint v) (es: list (entry sm x))
  : Tot (checkpoint v) (decreases es) =
  match es with
  | [] -> from
  | e :: rest ->
      if e.position <= from.upto then take_entries m from rest
      else if m.reads e.stream then take_entries m (Checkpoint e.position (m.apply from.view e)) rest
      else take_entries m (Checkpoint e.position from.view) rest

/// A feed's entries after a position.
let rec entries_after (#sm #x: Type0) (position: nat) (feed: list (entry sm x))
  : Tot (list (entry sm x)) (decreases feed) =
  match feed with
  | [] -> []
  | e :: rest -> if e.position <= position then entries_after position rest else e :: entries_after position rest

/// F#: `ReadModel.catchUp` — at most `count` entries past the checkpoint.
let catch_up_view (#sm #x #v: Type0) (m: read_model sm x v) (feed: list (entry sm x)) (count: nat) (from: checkpoint v)
  : checkpoint v =
  take_entries m from (take count (entries_after from.upto feed))

/// Before a catch-up the feed grows by some entries; then at most `count` are taken.
type page (sm x: Type0) =
  | Page : grown: list (entry sm x) -> count: nat -> page sm x

/// A run of catch-ups: the feed and the checkpoint at the end.
let rec catch_ups (#sm #x #v: Type0) (m: read_model sm x v) (feed: list (entry sm x)) (from: checkpoint v) (pages: list (page sm x))
  : Tot (pair (list (entry sm x)) (checkpoint v)) (decreases pages) =
  match pages with
  | [] -> Pair feed from
  | p :: rest ->
      let feed = append feed p.grown in
      catch_ups m feed (catch_up_view m feed p.count from) rest

#pop-options

(* ───────────────────────────────────────────────────────────────────
   What the theorems say, in words of their own.
   ─────────────────────────────────────────────────────────────────── *)

#push-options "--fuel 1 --ifuel 1"

/// Records that hang from `from`, one after another, each hashed by `link`.
[@@ noextract_to "FSharp"]
let rec chained (#ev #k #h #ac: Type0) (link: linker ev k h ac) (from: anchor h) (rs: list (record ev k h ac))
  : Tot prop (decreases rs) =
  match rs with
  | [] -> True
  | r :: rest ->
      r.seq == from.at /\ r.prev == from.tip /\ r.hash == link r.seq r.prev r.actor r.op /\
      chained link (Anchor (r.seq + 1) r.hash) rest

/// Whether some record is under a key.
[@@ noextract_to "FSharp"]
let rec has_key (#ev #h #ac: Type0) (#k: eqtype) (key: k) (rs: list (record ev k h ac)) : Tot bool (decreases rs) =
  match rs with
  | [] -> false
  | r :: rest -> r.op.key = key || has_key key rest

/// The facts under a key, in order.
[@@ noextract_to "FSharp"]
let rec under (#ev #h #ac: Type0) (#k: eqtype) (key: k) (rs: list (record ev k h ac)) : Tot (list (fact ev k)) (decreases rs) =
  match rs with
  | [] -> []
  | r :: rest -> if r.op.key = key then r.op :: under key rest else under key rest

/// The events of a run of records, in order.
[@@ noextract_to "FSharp"]
let rec events_of (#ev #k #h #ac: Type0) (rs: list (record ev k h ac)) : Tot (list ev) (decreases rs) =
  match rs with
  | [] -> []
  | r :: rest -> r.op.event :: events_of rest

/// Every receipt is of a key the stream holds.
[@@ noextract_to "FSharp"]
let rec receipts_ok (#ev #h #ac: Type0) (#k: eqtype) (rows: list (record ev k h ac)) (receipts: list (pair k (anchor h)))
  : Tot prop (decreases receipts) =
  match receipts with
  | [] -> True
  | Pair key _ :: rest -> has_key key rows /\ receipts_ok rows rest

[@@ noextract_to "FSharp"]
let store_ok (#ev #h #ac: Type0) (#k: eqtype) (link: linker ev k h ac) (genesis: h) (s: store ev k h ac) : prop =
  chained link (Anchor 0 genesis) s.rows /\ receipts_ok s.rows s.receipts

/// An aggregate a writer holds: the rehydration of the stream's first `held.head.at` records.
[@@ noextract_to "FSharp"]
let holds_a_prefix (#c #ev #st #rj #h #ac: Type0) (#k: eqtype)
                   (genesis: h) (d: decider c ev st rj) (rows: list (record ev k h ac)) (held: current st k h) : prop =
  held.head.at <= length rows /\ held == rehydrate genesis d (take held.head.at rows)

[@@ noextract_to "FSharp"]
let rec all_hold (#c #ev #st #rj #h #ac: Type0) (#k: eqtype)
                 (genesis: h) (d: decider c ev st rj) (rows: list (record ev k h ac)) (ws: list (current st k h))
  : Tot prop (decreases ws) =
  match ws with
  | [] -> True
  | w :: rest -> holds_a_prefix genesis d rows w /\ all_hold genesis d rows rest

/// A stream that only grew.
[@@ noextract_to "FSharp"]
let grew (#a: Type0) (before after: list a) : prop =
  length before <= length after /\ take (length before) after == before

/// Positions that rise, each past `floor`.
[@@ noextract_to "FSharp"]
let rec rises (#sm #x: Type0) (floor: nat) (feed: list (entry sm x)) : Tot prop (decreases feed) =
  match feed with
  | [] -> True
  | e :: rest -> floor < e.position /\ rises e.position rest

/// The view of a feed up to a position: its entries there or before, each applied once, in order.
[@@ noextract_to "FSharp"]
let rec view_upto (#sm #x #v: Type0) (m: read_model sm x v) (position: nat) (view: v) (feed: list (entry sm x))
  : Tot v (decreases feed) =
  match feed with
  | [] -> view
  | e :: rest ->
      view_upto m position (if e.position <= position && m.reads e.stream then m.apply view e else view) rest

/// The view of a whole feed.
[@@ noextract_to "FSharp"]
let rec view_of (#sm #x #v: Type0) (m: read_model sm x v) (view: v) (feed: list (entry sm x)) : Tot v (decreases feed) =
  match feed with
  | [] -> view
  | e :: rest -> view_of m (if m.reads e.stream then m.apply view e else view) rest

/// Every entry the pages add to a feed, in order.
[@@ noextract_to "FSharp"]
let rec all_grown (#sm #x: Type0) (feed: list (entry sm x)) (pages: list (page sm x)) : Tot (list (entry sm x)) (decreases pages) =
  match pages with
  | [] -> feed
  | p :: rest -> all_grown (append feed p.grown) rest

#pop-options

(* ───────────────────────────────────────────────────────────────────
   Lemmas.
   ─────────────────────────────────────────────────────────────────── *)

#push-options "--fuel 1 --ifuel 1"

let rec take_append (#a: Type0) (xs ys: list a)
  : Lemma (ensures take (length xs) (append xs ys) == xs /\ length (append xs ys) == length xs + length ys) (decreases xs) =
  match xs with
  | [] -> (match ys with | [] -> () | _ -> ())
  | _ :: rest -> take_append rest ys

let rec take_append_within (#a: Type0) (n: nat) (xs ys: list a)
  : Lemma (requires n <= length xs) (ensures take n (append xs ys) == take n xs) (decreases xs) =
  match xs with
  | [] -> (match ys with | [] -> () | _ -> ())
  | _ :: rest -> if n = 0 then () else take_append_within (n - 1) rest ys

let rec take_all (#a: Type0) (n: nat) (xs: list a)
  : Lemma (requires n >= length xs) (ensures take n xs == xs) (decreases xs) =
  match xs with
  | [] -> ()
  | _ :: rest -> take_all (n - 1) rest

let rec take_take (#a: Type0) (n m: nat) (xs: list a)
  : Lemma (requires n <= m) (ensures take n (take m xs) == take n xs) (decreases xs) =
  match xs with
  | [] -> ()
  | _ :: rest -> if n = 0 then () else take_take (n - 1) (m - 1) rest

let rec take_length (#a: Type0) (n: nat) (xs: list a)
  : Lemma (requires n <= length xs) (ensures length (take n xs) == n) (decreases xs) =
  match xs with
  | [] -> ()
  | _ :: rest -> if n = 0 then () else take_length (n - 1) rest

let rec take_drop (#a: Type0) (n: nat) (xs: list a)
  : Lemma (ensures append (take n xs) (drop n xs) == xs) (decreases xs) =
  match xs with
  | [] -> ()
  | _ :: rest -> if n = 0 then () else take_drop (n - 1) rest

let take_none (#a: Type0) (xs: list a) : Lemma (take 0 xs == []) = ()

let rec append_nil (#a: Type0) (xs: list a) : Lemma (ensures append xs [] == xs) (decreases xs) =
  match xs with
  | [] -> ()
  | _ :: rest -> append_nil rest

let grew_refl (#a: Type0) (xs: list a) : Lemma (grew xs xs) = take_all (length xs) xs

let grew_append (#a: Type0) (xs ys: list a) : Lemma (grew xs (append xs ys)) = take_append xs ys

let grew_trans (#a: Type0) (xs ys zs: list a)
  : Lemma (requires grew xs ys /\ grew ys zs) (ensures grew xs zs) = take_take (length xs) (length ys) zs

(* The chain. *)

let rec chained_append (#ev #k #h #ac: Type0) (link: linker ev k h ac) (from: anchor h) (xs ys: list (record ev k h ac))
  : Lemma (ensures (chained link from (append xs ys) <==> (chained link from xs /\ chained link (head_of from xs) ys)))
          (decreases xs) =
  match xs with
  | [] -> ()
  | r :: rest -> chained_append link (Anchor (r.seq + 1) r.hash) rest ys

let rec head_counts (#ev #k #h #ac: Type0) (link: linker ev k h ac) (from: anchor h) (rs: list (record ev k h ac))
  : Lemma (requires chained link from rs) (ensures (head_of from rs).at == from.at + length rs) (decreases rs) =
  match rs with
  | [] -> ()
  | r :: rest -> head_counts link (Anchor (r.seq + 1) r.hash) rest

let rec chain_is_chained (#ev #k #h #ac: Type0)
                         (link: linker ev k h ac) (from: anchor h) (actor: ac) (key: k) (place: nat) (events: list ev)
  : Lemma (ensures chained link from (chain link from actor key place events) /\
                   length (chain link from actor key place events) == length events)
          (decreases events) =
  match events with
  | [] -> ()
  | e :: rest ->
      let hash = link from.at from.tip actor (Fact e key place) in
      chain_is_chained link (Anchor (from.at + 1) hash) actor key (place + 1) rest

let rec chain_events (#ev #k #h #ac: Type0)
                     (link: linker ev k h ac) (from: anchor h) (actor: ac) (key: k) (place: nat) (events: list ev)
  : Lemma (ensures events_of (chain link from actor key place events) == events) (decreases events) =
  match events with
  | [] -> ()
  | e :: rest ->
      let hash = link from.at from.tip actor (Fact e key place) in
      chain_events link (Anchor (from.at + 1) hash) actor key (place + 1) rest

(* The fold. *)

/// Two deciders with one `evolve` fold alike: `decide` is read by neither fold.
let rec advance_alike (#c #c' #ev #st #rj #rj' #h #ac: Type0) (#k: eqtype)
                      (d: decider c ev st rj) (d': decider c' ev st rj') (at: current st k h) (rs: list (record ev k h ac))
  : Lemma (requires forall (s: st) (e: ev). d.evolve s e == d'.evolve s e) (ensures advance d at rs == advance d' at rs)
          (decreases rs) =
  match rs with
  | [] -> ()
  | r :: rest -> advance_alike d d' (take_record d at r) rest

let rec advance_append (#c #ev #st #rj #h #ac: Type0) (#k: eqtype)
                       (d: decider c ev st rj) (at: current st k h) (xs ys: list (record ev k h ac))
  : Lemma (ensures advance d at (append xs ys) == advance d (advance d at xs) ys) (decreases xs) =
  match xs with
  | [] -> ()
  | r :: rest -> advance_append d (take_record d at r) rest ys

let rec advance_head (#c #ev #st #rj #h #ac: Type0) (#k: eqtype)
                     (d: decider c ev st rj) (at: current st k h) (rs: list (record ev k h ac))
  : Lemma (ensures (advance d at rs).head == head_of at.head rs) (decreases rs) =
  match rs with
  | [] -> ()
  | r :: rest -> advance_head d (take_record d at r) rest

/// The index knows exactly the keys it began with and the keys of the records.
let rec advance_keys (#c #ev #st #rj #h #ac: Type0) (#k: eqtype)
                     (d: decider c ev st rj) (at: current st k h) (rs: list (record ev k h ac)) (key: k)
  : Lemma (ensures Just? (lookup key (advance d at rs).keys) <==> (Just? (lookup key at.keys) \/ has_key key rs))
          (decreases rs) =
  match rs with
  | [] -> ()
  | r :: rest -> advance_keys d (take_record d at r) rest key

(* Keys. *)

let rec has_key_append (#ev #h #ac: Type0) (#k: eqtype) (key: k) (xs ys: list (record ev k h ac))
  : Lemma (ensures has_key key (append xs ys) == (has_key key xs || has_key key ys)) (decreases xs) =
  match xs with
  | [] -> ()
  | _ :: rest -> has_key_append key rest ys

let rec under_none (#ev #h #ac: Type0) (#k: eqtype) (key: k) (rs: list (record ev k h ac))
  : Lemma (requires not (has_key key rs)) (ensures under key rs == []) (decreases rs) =
  match rs with
  | [] -> ()
  | _ :: rest -> under_none key rest

let rec under_append_other (#ev #h #ac: Type0) (#k: eqtype) (key: k) (xs ys: list (record ev k h ac))
  : Lemma (requires not (has_key key ys)) (ensures under key (append xs ys) == under key xs) (decreases xs) =
  match xs with
  | [] -> under_none key ys
  | _ :: rest -> under_append_other key rest ys

let rec chain_has_key (#ev #h #ac: Type0) (#k: eqtype)
                      (link: linker ev k h ac) (from: anchor h) (actor: ac) (key: k) (place: nat) (events: list ev) (key': k)
  : Lemma (ensures has_key key' (chain link from actor key place events) == (key = key' && length events > 0))
          (decreases events) =
  match events with
  | [] -> ()
  | e :: rest ->
      let hash = link from.at from.tip actor (Fact e key place) in
      chain_has_key link (Anchor (from.at + 1) hash) actor key (place + 1) rest key'

let rec receipts_grow (#ev #h #ac: Type0) (#k: eqtype) (rows more: list (record ev k h ac)) (receipts: list (pair k (anchor h)))
  : Lemma (requires receipts_ok rows receipts) (ensures receipts_ok (append rows more) receipts) (decreases receipts) =
  match receipts with
  | [] -> ()
  | Pair key _ :: rest -> has_key_append key rows more; receipts_grow rows more rest

let rec receipt_is_of_a_key (#ev #h #ac: Type0) (#k: eqtype) (rows: list (record ev k h ac)) (receipts: list (pair k (anchor h))) (key: k)
  : Lemma (requires receipts_ok rows receipts /\ Just? (lookup key receipts)) (ensures has_key key rows) (decreases receipts) =
  match receipts with
  | [] -> ()
  | Pair key' _ :: rest -> if key' = key then () else receipt_is_of_a_key rows rest key

(* A holder. *)

/// The head of what a holder has folded counts its records, so a holder at the stream's head has folded the stream.
let at_the_head_holds_the_whole (#c #ev #st #rj #ac: Type0) (#k #h: eqtype)
                                (link: linker ev k h ac) (genesis: h) (d: decider c ev st rj)
                                (rows: list (record ev k h ac)) (held: current st k h)
  : Lemma (requires chained link (Anchor 0 genesis) rows /\ holds_a_prefix genesis d rows held /\
                    held.head == head_of (Anchor 0 genesis) rows)
          (ensures held == rehydrate genesis d rows) =
  head_counts link (Anchor 0 genesis) rows;
  take_all held.head.at rows

let whole_is_a_prefix (#c #ev #st #rj #ac: Type0) (#k #h: eqtype)
                      (link: linker ev k h ac) (genesis: h) (d: decider c ev st rj) (rows: list (record ev k h ac))
  : Lemma (requires chained link (Anchor 0 genesis) rows)
          (ensures holds_a_prefix genesis d rows (rehydrate genesis d rows) /\
                   (rehydrate genesis d rows).head == head_of (Anchor 0 genesis) rows) =
  let start : current st k h = initial_of genesis d in
  advance_head d start rows;
  head_counts link (Anchor 0 genesis) rows;
  take_all (length rows) rows

let prefix_survives (#c #ev #st #rj #ac: Type0) (#k #h: eqtype)
                    (genesis: h) (d: decider c ev st rj) (rows rows': list (record ev k h ac)) (held: current st k h)
  : Lemma (requires holds_a_prefix genesis d rows held /\ grew rows rows') (ensures holds_a_prefix genesis d rows' held) =
  take_take held.head.at (length rows) rows'

/// The writer an act names holds a prefix too: one not in the list holds an aggregate with no event.
let rec nth_holds (#c #ev #st #rj #h #ac: Type0) (#k: eqtype)
                  (genesis: h) (d: decider c ev st rj) (rows: list (record ev k h ac)) (n: nat) (ws: list (current st k h))
  : Lemma (requires all_hold genesis d rows ws)
          (ensures holds_a_prefix genesis d rows (nth n (initial_of genesis d) ws)) (decreases ws) =
  match ws with
  | [] -> take_none rows
  | _ :: rest -> if n = 0 then () else nth_holds genesis d rows (n - 1) rest

let rec set_holds (#c #ev #st #rj #h #ac: Type0) (#k: eqtype)
                  (genesis: h) (d: decider c ev st rj) (rows: list (record ev k h ac)) (n: nat) (held: current st k h)
                  (ws: list (current st k h))
  : Lemma (requires all_hold genesis d rows ws /\ holds_a_prefix genesis d rows held)
          (ensures all_hold genesis d rows (set n held ws)) (decreases ws) =
  match ws with
  | [] -> ()
  | _ :: rest -> if n = 0 then () else set_holds genesis d rows (n - 1) held rest

let rec all_survive (#c #ev #st #rj #ac: Type0) (#k #h: eqtype)
                    (genesis: h) (d: decider c ev st rj) (rows rows': list (record ev k h ac)) (ws: list (current st k h))
  : Lemma (requires all_hold genesis d rows ws /\ grew rows rows') (ensures all_hold genesis d rows' ws) (decreases ws) =
  match ws with
  | [] -> ()
  | w :: rest -> prefix_survives genesis d rows rows' w; all_survive genesis d rows rows' rest

/// A catch-up of any holder is the rehydration of the whole.
let catch_up_is_whole (#c #ev #st #rj #ac: Type0) (#k #h: eqtype)
                      (link: linker ev k h ac) (genesis: h) (d: decider c ev st rj)
                      (rows: list (record ev k h ac)) (held: current st k h)
  : Lemma (requires chained link (Anchor 0 genesis) rows /\ holds_a_prefix genesis d rows held)
          (ensures catch_up genesis d held rows == Just (rehydrate genesis d rows)) =
  let n = held.head.at in
  let before = take n rows in
  let tail = drop n rows in
  let start : current st k h = initial_of genesis d in
  take_drop n rows;
  chained_append link (Anchor 0 genesis) before tail;
  advance_head d start before;
  advance_append d start before tail;
  match tail with
  | [] -> append_nil before
  | _ :: _ -> ()

#pop-options

(* ───────────────────────────────────────────────────────────────────
   The theorems.
   ─────────────────────────────────────────────────────────────────── *)

#push-options "--fuel 1 --ifuel 1"

/// What a handled command did to a store: appended the decision on the whole stream's own state, whole, or nothing.
[@@ noextract_to "FSharp"]
let whole_or_nothing (#c #ev #st #rj #ac: Type0) (#k #h: eqtype)
                     (link: linker ev k h ac) (genesis: h) (d: decider c ev st rj) (actor: ac) (key: k) (command: c)
                     (before: store ev k h ac) (answer: stored ev st rj k h ac) (after: store ev k h ac) : prop =
  match answer with
  | SAppended now records ->
      (match d.decide command (rehydrate #c #ev #st #rj #h #ac #k genesis d before.rows).state with
       | Rejects _ -> False
       | Events events ->
           records == chain link (head_of (Anchor 0 genesis) before.rows) actor key 0 events /\
           after.rows == append before.rows records /\
           now == rehydrate genesis d after.rows /\
           not (has_key key before.rows))
  | SDuplicate _ | SAlreadyStored _ -> after == before /\ has_key key before.rows
  | _ -> after == before

/// **`handle_whole_or_nothing`.** A command handled over a store, by a holder of any prefix of its stream, either appends
/// every event it decided, and nothing else, decided on the state of the whole stream it is appended to, chained from
/// its head, in order and under its key, or leaves the store as it was; and it answers that the command had landed
/// only when the stream holds its key. The store is well formed after.
let handle_whole_or_nothing (#c #ev #st #rj #ac: Type0) (#k #h: eqtype)
                            (keyed: bool) (link: linker ev k h ac) (genesis: h) (d: decider c ev st rj)
                            (actor: ac) (key: k) (command: c) (read: current st k h) (s: store ev k h ac)
  : Lemma (requires store_ok link genesis s /\ holds_a_prefix genesis d s.rows read)
          (ensures (let Pair answer after = handle_stored keyed link genesis d actor key command read s in
                    whole_or_nothing link genesis d actor key command s answer after /\
                    store_ok link genesis after /\ grew s.rows after.rows)) =
  let origin = Anchor 0 genesis in
  let start : current st k h = initial_of genesis d in
  let prefix = take read.head.at s.rows in
  advance_keys d start prefix key;
  take_drop read.head.at s.rows;
  has_key_append key prefix (drop read.head.at s.rows);
  grew_refl s.rows;
  if Just? (lookup key s.receipts) then receipt_is_of_a_key s.rows s.receipts key;
  match lookup key read.keys with
  | Just _ -> ()
  | Nothing ->
      match d.decide command read.state with
      | Rejects _ -> ()
      | Events events ->
          let records = chain link read.head actor key 0 events in
          if head_of origin s.rows = read.head then begin
            at_the_head_holds_the_whole link genesis d s.rows read;
            advance_keys d start s.rows key;
            chain_is_chained link read.head actor key 0 events;
            chained_append link origin s.rows records;
            advance_append d start s.rows records;
            grew_append s.rows records;
            receipts_grow s.rows records s.receipts;
            has_key_append key s.rows records;
            chain_has_key link read.head actor key 0 events key
          end

/// The same over the values alone: what `handle` chains is the whole decision from the head it was given, and the
/// aggregate it answers is that head's own fold carried on.
let handle_is_a_batch (#c #ev #st #rj #ac: Type0) (#k #h: eqtype)
                      (link: linker ev k h ac) (genesis: h) (d: decider c ev st rj) (actor: ac) (key: k) (command: c)
                      (rows: list (record ev k h ac))
  : Lemma (requires chained link (Anchor 0 genesis) rows)
          (ensures (let read : current st k h = rehydrate genesis d rows in
                    match handle link d actor key command read read with
                    | Appended now records ->
                        d.decide command read.state == Events (events_of records) /\
                        records == chain link read.head actor key 0 (events_of records) /\
                        now == rehydrate genesis d (append rows records)
                    | Duplicate _ -> has_key key rows
                    | Rejected why -> d.decide command read.state == Rejects why
                    | Stale _ _ -> False)) =
  let read : current st k h = rehydrate genesis d rows in
  let start : current st k h = initial_of genesis d in
  advance_keys d start rows key;
  match d.decide command read.state with
  | Rejects _ -> ()
  | Events events ->
      chain_events link read.head actor key 0 events;
      advance_append d start rows (chain link read.head actor key 0 events)

/// **`replay_never_decides`.** Two deciders with one initial state and one `evolve` rehydrate every stream alike, whatever
/// their commands, their rejections and their decisions: a stream reads the same after the rules change.
let replay_never_decides (#c #c' #ev #st #rj #rj' #h #ac: Type0) (#k: eqtype)
                         (genesis: h) (d: decider c ev st rj) (d': decider c' ev st rj') (rows: list (record ev k h ac))
  : Lemma (requires d.initial == d'.initial /\ (forall (s: st) (e: ev). d.evolve s e == d'.evolve s e))
          (ensures (rehydrate genesis d rows <: current st k h) == rehydrate genesis d' rows) =
  advance_alike d d' (initial_of genesis d) rows

/// **`retry_decides_on_what_it_appends_to`.** However many times it was overtaken, what a bounded retry stores was decided
/// on the fold of exactly the records it is stored after, and is every event of that decision; and the stream holds what
/// it held, and what the others added, before it.
let rec retry_decides_on_what_it_appends_to
      (#c #ev #st #rj #ac: Type0) (#k #h: eqtype)
      (keyed: bool) (link: linker ev k h ac) (genesis: h) (d: decider c ev st rj)
      (others: nat -> store ev k h ac -> store ev k h ac) (act: nat) (retries: nat)
      (actor: ac) (key: k) (command: c) (read: current st k h) (s: store ev k h ac)
  : Lemma (requires store_ok link genesis s /\ holds_a_prefix genesis d s.rows read /\
                    (forall (n: nat) (s: store ev k h ac).
                       store_ok link genesis s ==> (store_ok link genesis (others n s) /\ grew s.rows (others n s).rows)))
          (ensures (let Pair answer after =
                      handle_within keyed link genesis d others act retries actor key command read s in
                    store_ok link genesis after /\ ~(SDetached? answer) /\
                    (match answer with
                     | SAppended now records ->
                         length records <= length after.rows /\
                         (let before = take (length after.rows - length records) after.rows in
                          after.rows == append before records /\
                          now == rehydrate genesis d after.rows /\
                          (match d.decide command (rehydrate #c #ev #st #rj #h #ac #k genesis d before).state with
                           | Rejects _ -> False
                           | Events events -> records == chain link (head_of (Anchor 0 genesis) before) actor key 0 events))
                     | SDuplicate _ | SAlreadyStored _ -> has_key key after.rows
                     | _ -> True)))
          (decreases retries) =
  let s1 = others act s in
  prefix_survives genesis d s.rows s1.rows read;
  handle_whole_or_nothing keyed link genesis d actor key command read s1;
  let Pair answer after = handle_stored keyed link genesis d actor key command read s1 in
  match answer with
  | SAppended _ records -> take_append s1.rows records
  | SStale _ _ ->
      if retries = 0 then ()
      else begin
        let now = others (act + 1) after in
        prefix_survives genesis d after.rows now.rows read;
        catch_up_is_whole link genesis d now.rows read;
        whole_is_a_prefix link genesis d now.rows;
        retry_decides_on_what_it_appends_to keyed link genesis d others (act + 2) (retries - 1) actor key command
          (rehydrate genesis d now.rows) now
      end
  | _ -> ()

[@@ noextract_to "FSharp"]
let world_ok (#c #ev #st #rj #ac: Type0) (#k #h: eqtype)
             (link: linker ev k h ac) (genesis: h) (d: decider c ev st rj) (w: world ev st k h ac) : prop =
  store_ok link genesis w.shared /\ all_hold genesis d w.shared.rows w.writers

/// One act keeps the world well formed.
let perform_keeps (#c #ev #st #rj #ac: Type0) (#k #h: eqtype)
                  (link: linker ev k h ac) (genesis: h) (d: decider c ev st rj) (w: world ev st k h ac) (a: act c k ac)
  : Lemma (requires world_ok link genesis d w)
          (ensures (let w' = perform link genesis d w a in
                    world_ok link genesis d w' /\ grew w.shared.rows w'.shared.rows)) =
  grew_refl w.shared.rows;
  match a with
  | Ask n keyed actor key command ->
      let held = nth n (initial_of genesis d) w.writers in
      nth_holds genesis d w.shared.rows n w.writers;
      handle_whole_or_nothing keyed link genesis d actor key command held w.shared;
      let Pair answer after = handle_stored keyed link genesis d actor key command held w.shared in
      (match answer with
       | SAppended now _ ->
           all_survive genesis d w.shared.rows after.rows w.writers;
           whole_is_a_prefix link genesis d after.rows;
           set_holds genesis d after.rows n now w.writers
       | _ -> ())
  | Read n ->
      let held = nth n (initial_of genesis d) w.writers in
      nth_holds genesis d w.shared.rows n w.writers;
      catch_up_is_whole link genesis d w.shared.rows held;
      whole_is_a_prefix link genesis d w.shared.rows;
      set_holds genesis d w.shared.rows n (rehydrate genesis d w.shared.rows) w.writers

/// One act adds nothing under a key the stream holds.
let perform_stores_once (#c #ev #st #rj #ac: Type0) (#k #h: eqtype)
                        (link: linker ev k h ac) (genesis: h) (d: decider c ev st rj) (w: world ev st k h ac) (a: act c k ac)
                        (key: k)
  : Lemma (requires world_ok link genesis d w /\ has_key key w.shared.rows)
          (ensures (let w' = perform link genesis d w a in
                    has_key key w'.shared.rows /\ under key w'.shared.rows == under key w.shared.rows)) =
  match a with
  | Read _ -> ()
  | Ask n keyed actor asked command ->
      let held = nth n (initial_of genesis d) w.writers in
      nth_holds genesis d w.shared.rows n w.writers;
      handle_whole_or_nothing keyed link genesis d actor asked command held w.shared;
      let Pair answer _ = handle_stored keyed link genesis d actor asked command held w.shared in
      (match answer with
       | SAppended _ records ->
           (match d.decide command (rehydrate #c #ev #st #rj #h #ac #k genesis d w.shared.rows).state with
            | Rejects _ -> ()
            | Events events ->
                chain_has_key link (head_of (Anchor 0 genesis) w.shared.rows) actor asked 0 events key;
                has_key_append key w.shared.rows records;
                under_append_other key w.shared.rows records)
       | _ -> ())

/// **`state_is_the_fold`.** After any run of writers asking and reading, from any well-formed world, every aggregate a writer
/// holds is the rehydration of a prefix of the stream: the state, the tip and the key index, as one.
let rec state_is_the_fold (#c #ev #st #rj #ac: Type0) (#k #h: eqtype)
                          (link: linker ev k h ac) (genesis: h) (d: decider c ev st rj) (w: world ev st k h ac)
                          (acts: list (act c k ac))
  : Lemma (requires world_ok link genesis d w)
          (ensures (let w' = run link genesis d w acts in
                    world_ok link genesis d w' /\ grew w.shared.rows w'.shared.rows))
          (decreases acts) =
  match acts with
  | [] -> grew_refl w.shared.rows
  | a :: rest ->
      perform_keeps link genesis d w a;
      let next = perform link genesis d w a in
      state_is_the_fold link genesis d next rest;
      grew_trans w.shared.rows next.shared.rows (run link genesis d next rest).shared.rows

/// **`a_key_is_stored_once`.** Once the stream holds a key, no run of any writers, retries of that command among them,
/// with or without a keyed store, adds a record under it or takes one away: a command handled any number of times has the
/// events of one decision in the stream.
let rec a_key_is_stored_once (#c #ev #st #rj #ac: Type0) (#k #h: eqtype)
                             (link: linker ev k h ac) (genesis: h) (d: decider c ev st rj) (w: world ev st k h ac)
                             (acts: list (act c k ac)) (key: k)
  : Lemma (requires world_ok link genesis d w /\ has_key key w.shared.rows)
          (ensures (let w' = run link genesis d w acts in
                    has_key key w'.shared.rows /\ under key w'.shared.rows == under key w.shared.rows))
          (decreases acts) =
  match acts with
  | [] -> ()
  | a :: rest ->
      perform_keeps link genesis d w a;
      perform_stores_once link genesis d w a key;
      a_key_is_stored_once link genesis d (perform link genesis d w a) rest key

(* Read models. *)

/// The position a feed has reached.
[@@ noextract_to "FSharp"]
let rec reached (#sm #x: Type0) (floor: nat) (feed: list (entry sm x)) : Tot nat (decreases feed) =
  match feed with
  | [] -> floor
  | e :: rest -> reached e.position rest

let rec reached_rises (#sm #x: Type0) (floor: nat) (feed: list (entry sm x))
  : Lemma (requires rises floor feed) (ensures reached floor feed >= floor) (decreases feed) =
  match feed with
  | [] -> ()
  | e :: rest -> reached_rises e.position rest

let rec rises_append (#sm #x: Type0) (floor: nat) (xs ys: list (entry sm x))
  : Lemma (requires rises floor (append xs ys))
          (ensures rises floor xs /\ rises (reached floor xs) ys /\ reached floor xs >= floor) (decreases xs) =
  match xs with
  | [] -> ()
  | e :: rest -> rises_append e.position rest ys

/// Entries past a position change no view up to it, and every one of them is still to come.
let rec nothing_before (#sm #x #v: Type0) (m: read_model sm x v) (position floor: nat) (view: v) (feed: list (entry sm x))
  : Lemma (requires rises floor feed /\ position <= floor)
          (ensures view_upto m position view feed == view /\ entries_after position feed == feed) (decreases feed) =
  match feed with
  | [] -> ()
  | e :: rest -> nothing_before m position e.position view rest

let rec view_upto_append (#sm #x #v: Type0) (m: read_model sm x v) (position floor: nat) (view: v) (xs ys: list (entry sm x))
  : Lemma (requires rises floor (append xs ys) /\ position <= reached floor xs)
          (ensures view_upto m position view (append xs ys) == view_upto m position view xs) (decreases xs) =
  match xs with
  | [] -> nothing_before m position floor view ys
  | e :: rest ->
      view_upto_append m position e.position (if e.position <= position && m.reads e.stream then m.apply view e else view) rest ys

/// One catch-up from the view up to `p` reaches the view up to the position it answers.
let rec page_reaches (#sm #x #v: Type0) (m: read_model sm x v) (p floor: nat) (view: v) (feed: list (entry sm x)) (count: nat)
  : Lemma (requires rises floor feed)
          (ensures (let to = take_entries m (Checkpoint p (view_upto m p view feed)) (take count (entries_after p feed)) in
                    to.upto >= p /\ (to.upto == p \/ to.upto <= reached floor feed) /\
                    to.view == view_upto m to.upto view feed /\
                    (to.upto == p /\ count > 0 ==> entries_after p feed == [])))
          (decreases feed) =
  match feed with
  | [] -> ()
  | e :: rest ->
      if e.position <= p then
        page_reaches m p e.position (if m.reads e.stream then m.apply view e else view) rest count
      else begin
        nothing_before m p e.position view rest;
        reached_rises e.position rest;
        if count > 0 then begin
          let view' = if m.reads e.stream then m.apply view e else view in
          nothing_before m e.position e.position view' rest;
          page_reaches m e.position e.position view' rest (count - 1)
        end
      end

let rec all_grown_extends (#sm #x: Type0) (feed: list (entry sm x)) (pages: list (page sm x))
  : Lemma (requires rises 0 (all_grown feed pages)) (ensures rises 0 feed) (decreases pages) =
  match pages with
  | [] -> ()
  | p :: rest -> all_grown_extends (append feed p.grown) rest; rises_append 0 feed p.grown

let rec reached_append (#sm #x: Type0) (floor: nat) (xs ys: list (entry sm x))
  : Lemma (requires rises floor (append xs ys)) (ensures reached floor (append xs ys) >= reached floor xs) (decreases xs) =
  match xs with
  | [] -> reached_rises floor ys
  | e :: rest -> reached_append e.position rest ys

let rec upto_the_end (#sm #x #v: Type0) (m: read_model sm x v) (position: nat) (view: v) (feed: list (entry sm x))
  : Lemma (requires entries_after position feed == []) (ensures view_upto m position view feed == view_of m view feed)
          (decreases feed) =
  match feed with
  | [] -> ()
  | e :: rest -> upto_the_end m position (if m.reads e.stream then m.apply view e else view) rest

/// **`catch_up_is_the_fold`.** From a view of a feed up to a position, through any run of catch-ups of any sizes with the
/// feed growing between them, the view is the fold of the final feed up to the position reached: no entry was taken twice
/// or passed over, and where each catch-up stopped made no difference.
let rec catch_up_is_the_fold (#sm #x #v: Type0) (m: read_model sm x v) (feed: list (entry sm x)) (from: checkpoint v)
                             (pages: list (page sm x))
  : Lemma (requires rises 0 (all_grown feed pages) /\ from.upto <= reached 0 feed /\
                    from.view == view_upto m from.upto m.first_view feed)
          (ensures (let Pair feed' to = catch_ups m feed from pages in
                    feed' == all_grown feed pages /\ to.upto >= from.upto /\
                    to.view == view_upto m to.upto m.first_view feed'))
          (decreases pages) =
  match pages with
  | [] -> ()
  | p :: rest ->
      let feed' = append feed p.grown in
      all_grown_extends feed' rest;
      rises_append 0 feed p.grown;
      reached_append 0 feed p.grown;
      view_upto_append m from.upto 0 m.first_view feed p.grown;
      page_reaches m from.upto 0 m.first_view feed' p.count;
      catch_up_is_the_fold m feed' (catch_up_view m feed' p.count from) rest

/// A catch-up of some entries that answers the position it was given has the view of the whole feed.
let caught_up_is_the_whole (#sm #x #v: Type0) (m: read_model sm x v) (feed: list (entry sm x)) (from: checkpoint v) (count: nat)
  : Lemma (requires rises 0 feed /\ count > 0 /\ from.view == view_upto m from.upto m.first_view feed /\
                    (catch_up_view m feed count from).upto == from.upto)
          (ensures from.view == view_of m m.first_view feed) =
  page_reaches m from.upto 0 m.first_view feed count;
  upto_the_end m from.upto m.first_view feed

#pop-options
