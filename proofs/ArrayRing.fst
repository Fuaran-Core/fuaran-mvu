(*
   Copyright (c) Andrew J. Willshire / ToolUp Analytics Ltd (UK)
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

/// Phase 717 — the fixed-capacity ring as array code, written in Pulse and proved to refine the list
/// model `FixedRing`.
///
/// # What this module is
///
/// The kernel's ring as heap code: a backing array with one spare slot, a write head, a read head and a
/// readable flag, with `push` (refused when full, changing nothing) and `pop` (the read slot cleared).
/// Where `FixedRing` models the array as a list, this module IS the array, and each operation is proved
/// against the list model's. Its extraction is the code the kernel ships: `src/Fuaran.MVU.Kernel/Ring.fs`
/// is a shell over it that holds the capacity floor and ceiling, makes the backing array and converts
/// between `int` and the 32-bit heads. The shell is not proved; DECISIONS.md D25.6 says what is trusted.
///
/// # The abstraction, stated once
///
/// `is_ring r m` says the heap ring `r` stands for the model ring `m` (`FixedRing.ring`). It holds the
/// array, the two heads and the flag, and `stands_for`: `m` is well-formed (`FixedRing.wf`); the array
/// has one element per model slot, and element `i` is `stored blank` of model slot `i` — the value of a
/// written slot, the ring's `blank` for a cleared one; the write head is the model's; the flag is the
/// model's state (`Writable` or `ReadWritable`); and while readable the read head is the model's.
///
/// # The theorems — one per operation, each in the operation's own signature
///
///   * `create` — the new ring stands for `FixedRing.create (slots - 1)`.
///   * `push` — afterwards the ring stands for the model's ring after `FixedRing.push`, and the answer
///     is the model's verdict. Stated outright as well: the push is accepted exactly when fewer than
///     `capacity` items are unread, and the unread contents afterwards are the contents before followed
///     by the item, or unchanged when refused.
///   * `pop` — afterwards the ring stands for the model's ring after `FixedRing.pop`, and the answer is
///     the model's answer. Stated outright as well: the unread contents before the pop are the popped
///     item followed by the contents after, or empty when nothing is popped.
///   * `count`, `is_empty`, `is_full`, `capacity` — each answers as the model's unread contents and
///     capacity say, and changes nothing.
///   * `ring_wf` — the model ring a heap ring stands for is well-formed, so every theorem of
///     `FixedRing` applies to it: over any sequence of these operations the heap ring answers as the
///     reference queue of its capacity does (`FixedRing.ring_is_bounded_queue`).
///
/// # The parameters, and what is assumed of each
///
/// The item type `a` is any `Type0`; nothing about it is used. `blank` is any value of it: the value a
/// cleared slot holds; no theorem depends on which. `slots` is the slot count, a 32-bit machine integer
/// of at least two: the ring holds `slots - 1` items, so the list model's unbounded capacity has a
/// ceiling here, 2^32 - 2, and the kernel's own ceiling (2^30) is below it. `items` is the backing
/// array, handed over by the caller with `slots` elements, each `blank`: `create` takes ownership of it
/// and allocates nothing, so the extraction names no array library and the 32-bit heads are plain
/// numbers under Fable (a machine size is a 64-bit integer, which Fable represents as a BigInt: measured
/// at six to eight times the cost per operation under Node). No operation can overflow: the only
/// additions are an index plus one, below the slot count. Nothing is admitted or assumed.
module ArrayRing
#lang-pulse

#set-options "--fuel 0 --ifuel 0"

open Pulse.Lib.Pervasives
open Pulse.Lib.Vec
module SZ = FStar.SizeT
module U32 = FStar.UInt32
module Seq = FStar.Seq
module Vec = Pulse.Lib.Vec
module B = Pulse.Lib.Box
open Pulse.Lib.Box { box, (:=), (!) }
module M = FixedRing

(* ───────────────────────────────────────────────────────────────────
   The ring — `Ring.fs`, field for field.
   ─────────────────────────────────────────────────────────────────── *)

/// F#: the state of `FixedRing<'item>`: the backing array, the two heads, the readable flag, the slot
/// count (`items.Length`) and the value a cleared slot holds (`Unchecked.defaultof<'item>`). The heads
/// and the count are 32-bit machine integers; an array access converts one to the array's index.
noeq
type ring (a: Type0) = {
  items : vec a;
  wix : box U32.t;
  rix : box U32.t;
  readable : box bool;
  slots : U32.t;
  blank : a;
}

/// F#: `if i + 1 >= items.Length then 0 else i + 1`, on 32-bit machine integers; it is the model's
/// `succ`.
let succ (n: U32.t) (i: U32.t{U32.v i < U32.v n}) : (j: U32.t{U32.v j == M.succ (U32.v n) (U32.v i)}) =
  let i1 = U32.add i 1ul in
  if U32.gte i1 n then 0ul else i1

(* ───────────────────────────────────────────────────────────────────
   The specification — ghost.
   ─────────────────────────────────────────────────────────────────── *)

#push-options "--ifuel 1"

/// What the array holds for a model slot: a written slot's value, or `blank` for a cleared one.
[@@ noextract_to "FSharp"]
let stored (#a: Type0) (blank: a) (s: M.slot a) : a =
  match s with
  | M.Placeholder -> blank
  | M.Written v -> v

/// The abstraction on plain values: the array contents `s`, the heads `w` and `rd` and the flag stand
/// for the model ring `m`.
[@@ noextract_to "FSharp"]
let stands_for (#a: Type0) (blank: a) (s: Seq.seq a) (w rd: nat) (readable: bool) (m: M.ring a) : prop =
  M.wf m /\
  M.length (M.items_of m) == Seq.length s /\
  (forall (i: nat). i < Seq.length s ==> Seq.index s i == stored blank (M.nth (M.items_of m) i)) /\
  (match m with
   | M.Writable _ ix -> readable == false /\ w == ix
   | M.ReadWritable _ wix rix -> readable == true /\ w == wix /\ rd == rix)

/// The model ring after `FixedRing.push`.
[@@ noextract_to "FSharp"]
let after_push (#a: Type0) (x: a) (m: M.ring a) : M.ring a = M.Pair?.first (M.push x m)

/// The model's verdict on a push.
[@@ noextract_to "FSharp"]
let accepted (#a: Type0) (x: a) (m: M.ring a) : bool = M.Pair?.second (M.push x m)

/// The model ring after `FixedRing.pop`.
[@@ noextract_to "FSharp"]
let after_pop (#a: Type0) (m: M.ring a) : M.ring a = M.Pair?.first (M.pop m)

/// The model's answer to a pop.
[@@ noextract_to "FSharp"]
let popped (#a: Type0) (m: M.ring a) : M.opt (M.slot a) = M.Pair?.second (M.pop m)

/// The heap ring's answer to a pop, in the model's vocabulary.
[@@ noextract_to "FSharp"]
let answer (#a: Type0) (o: option a) : M.opt (M.slot a) =
  match o with
  | None -> M.ONone
  | Some v -> M.OSome (M.Written v)

/// The unread contents before a pop, from its answer and the contents after it.
[@@ noextract_to "FSharp"]
let before_pop (#a: Type0) (o: option a) (rest: list (M.slot a)) : list (M.slot a) =
  match o with
  | None -> []
  | Some v -> M.Written v :: rest

#pop-options

/// **The abstraction.** The heap ring `r` stands for the model ring `m`.
let is_ring (#a: Type0) ([@@@mkey] r: ring a) (m: M.ring a) : slprop =
  exists* (s: Seq.seq a) (w rd: U32.t) (b: bool).
    Vec.pts_to r.items s **
    B.pts_to r.wix w **
    B.pts_to r.rix rd **
    B.pts_to r.readable b **
    pure (U32.v r.slots == Seq.length s /\ stands_for r.blank s (U32.v w) (U32.v rd) b m)

(* ───────────────────────────────────────────────────────────────────
   The steps on plain values — one lemma per operation.
   ─────────────────────────────────────────────────────────────────── *)

#push-options "--fuel 1 --ifuel 1"

/// A fresh array of `capacity + 1` blanks, both heads at zero, not readable, stands for the model's
/// new ring.
let create_step (#a: Type0) (blank: a) (capacity: nat{capacity >= M.minimum_capacity}) (rd: nat)
  : Lemma (stands_for blank (Seq.create (capacity + 1) blank) 0 rd false (M.create #a capacity)) =
  let n = capacity + 1 in
  M.create_wf #a capacity;
  M.length_replicate n (M.Placeholder #a);
  introduce forall (i: nat). i < n ==> Seq.index (Seq.create n blank) i == stored blank (M.nth (M.replicate n (M.Placeholder #a)) i)
  with introduce _ ==> _ with M.nth_replicate #a n i

/// The push, on plain values: what the code writes stands for the model's ring after its push, and the
/// model's verdict is the code's branch.
let push_step (#a: Type0) (blank: a) (s: Seq.seq a) (w rd: nat) (b: bool) (m: M.ring a) (x: a)
  : Lemma
      (requires stands_for blank s w rd b m)
      (ensures
        (let n = Seq.length s in
         let m' = after_push x m in
         let ok = accepted x m in
         w < n /\
         (ok <==> M.length (M.unread m) < M.capacity m) /\
         M.unread m' == (if ok then M.append (M.unread m) [M.Written x] else M.unread m) /\
         (if not b then ok /\ stands_for blank (Seq.upd s w x) (M.succ n w) w true m'
          else if M.succ n w = rd then not ok /\ m' == m
          else ok /\ stands_for blank (Seq.upd s w x) (M.succ n w) rd true m'))) =
  M.push_spec x m;
  let n = Seq.length s in
  let s' = Seq.upd s w x in
  match m with
  | M.Writable items ix ->
      let items' = M.set items ix (M.Written x) in
      M.length_set items ix (M.Written x);
      M.nth_set_same items ix (M.Written x);
      introduce forall (i: nat). i < Seq.length s' ==> Seq.index s' i == stored blank (M.nth items' i)
      with introduce _ ==> _ with (if i = ix then () else M.nth_set_other items ix i (M.Written x));
      assert (after_push x m == M.ReadWritable items' (M.succ n ix) ix);
      assert (stands_for blank s' (M.succ n w) w true (after_push x m))
  | M.ReadWritable items wix rix ->
      if M.succ n wix = rix then ()
      else begin
        let items' = M.set items wix (M.Written x) in
        M.length_set items wix (M.Written x);
        M.nth_set_same items wix (M.Written x);
        introduce forall (i: nat). i < Seq.length s' ==> Seq.index s' i == stored blank (M.nth items' i)
        with introduce _ ==> _ with (if i = wix then () else M.nth_set_other items wix i (M.Written x));
        assert (after_push x m == M.ReadWritable items' (M.succ n wix) rix);
        assert (stands_for blank s' (M.succ n w) rd true (after_push x m))
      end

/// The pop, on plain values: the slot the code reads is the model's answer, and what the code leaves
/// stands for the model's ring after its pop.
let pop_step (#a: Type0) (blank: a) (s: Seq.seq a) (w rd: nat) (b: bool) (m: M.ring a)
  : Lemma
      (requires stands_for blank s w rd b m)
      (ensures
        (let n = Seq.length s in
         let m' = after_pop m in
         if not b then popped m == M.ONone /\ m' == m /\ M.unread m == []
         else
           rd < n /\
           popped m == M.OSome (M.Written (Seq.index s rd)) /\
           M.unread m == M.Written (Seq.index s rd) :: M.unread m' /\
           (if M.succ n rd = w then stands_for blank (Seq.upd s rd blank) w rd false m'
            else stands_for blank (Seq.upd s rd blank) w (M.succ n rd) true m'))) =
  M.pop_spec m;
  let n = Seq.length s in
  match m with
  | M.Writable _ _ -> ()
  | M.ReadWritable items wix rix ->
      let head = M.nth items rix in
      let s' = Seq.upd s rix blank in
      let items' = M.set items rix (M.Placeholder #a) in
      assert (popped m == M.OSome head);
      assert (M.all_written (M.unread m));
      assert (Cons? (M.unread m));
      assert (Cons?.hd (M.unread m) == head);
      assert (M.Written? head);
      assert (Seq.index s rix == stored blank head);
      M.length_set items rix (M.Placeholder #a);
      M.nth_set_same items rix (M.Placeholder #a);
      introduce forall (i: nat). i < Seq.length s' ==> Seq.index s' i == stored blank (M.nth items' i)
      with introduce _ ==> _ with (if i = rix then () else M.nth_set_other items rix i (M.Placeholder #a));
      if M.succ n rix = wix then begin
        assert (after_pop m == M.Writable items' wix);
        assert (stands_for blank s' w rd false (after_pop m))
      end
      else begin
        assert (after_pop m == M.ReadWritable items' wix (M.succ n rix));
        assert (stands_for blank s' w (M.succ n rd) true (after_pop m))
      end

/// What the heads and the flag say of the model's unread contents and capacity.
let observe_step (#a: Type0) (blank: a) (s: Seq.seq a) (w rd: nat) (b: bool) (m: M.ring a)
  : Lemma
      (requires stands_for blank s w rd b m)
      (ensures
        (let n = Seq.length s in
         n >= 2 /\ w < n /\ M.capacity m == n - 1 /\
         (if not b then M.length (M.unread m) == 0
          else
            rd < n /\ w <> rd /\
            M.length (M.unread m) == (if w >= rd then w - rd else n - (rd - w)) /\
            ((M.length (M.unread m) = M.capacity m) <==> (M.succ n w = rd))))) =
  match m with
  | M.Writable _ _ -> ()
  | M.ReadWritable items wix rix ->
      let n = M.length items in
      M.length_window items rix (M.dist n rix wix);
      M.dist_full n rix wix

#pop-options

(* ───────────────────────────────────────────────────────────────────
   The operations.
   ─────────────────────────────────────────────────────────────────── *)

/// F#: `FixedRing(capacity)`, given its backing array. **`create` commutes with `FixedRing.create`**:
/// over an array of `slots` blanks the new ring stands for the model's new ring of capacity
/// `slots - 1`.
fn create (#a: Type0) (items: vec a) (slots: U32.t{U32.v slots >= 2}) (blank: a)
  requires Vec.pts_to items (Seq.create (U32.v slots) blank)
  returns r : ring a
  ensures is_ring r (M.create (U32.v slots - 1))
{
  let wix = B.alloc 0ul;
  let rix = B.alloc 0ul;
  let readable = B.alloc false;
  let r = { items; wix; rix; readable; slots; blank };
  rewrite (Vec.pts_to items (Seq.create (U32.v slots) blank)) as (Vec.pts_to r.items (Seq.create (U32.v slots) blank));
  with w. assert (B.pts_to wix w);
  rewrite (B.pts_to wix w) as (B.pts_to r.wix w);
  with rd. assert (B.pts_to rix rd);
  rewrite (B.pts_to rix rd) as (B.pts_to r.rix rd);
  with b. assert (B.pts_to readable b);
  rewrite (B.pts_to readable b) as (B.pts_to r.readable b);
  create_step blank (U32.v slots - 1) 0;
  fold (is_ring r (M.create (U32.v slots - 1)));
  r
}

/// **`ring_wf`.** The model ring a heap ring stands for is well-formed, so `FixedRing`'s theorems
/// apply to it.
ghost
fn ring_wf (#a: Type0) (r: ring a) (#m: M.ring a)
  preserves is_ring r m
  ensures pure (M.wf m)
{
  unfold (is_ring r m);
  fold (is_ring r m);
}

/// F#: `Push`. **`push` commutes with `FixedRing.push`**: the ring stands for the model's ring after
/// its push, and the answer is the model's verdict. So the push is accepted exactly when fewer than
/// `capacity` items are unread, and the unread contents are then the contents before followed by the
/// item; a refused push leaves them as they were.
fn push (#a: Type0) (r: ring a) (x: a) (#m: erased (M.ring a))
  requires is_ring r m
  returns ok : bool
  ensures is_ring r (after_push x m)
  ensures pure (ok == accepted x m /\
                (ok <==> M.length (M.unread m) < M.capacity m) /\
                M.unread (after_push x m) == (if ok then M.append (M.unread m) [M.Written x] else M.unread m))
{
  unfold (is_ring r m);
  with s w rd b. _;
  push_step r.blank s (U32.v w) (U32.v rd) b m x;
  pts_to_len r.items;
  let wv = !r.wix;
  let readable = !r.readable;
  let wnext = succ r.slots wv;
  if (not readable) {
    r.items.(SZ.uint32_to_sizet wv) <- x;
    r.rix := wv;
    r.wix := wnext;
    r.readable := true;
    fold (is_ring r (after_push x m));
    true
  } else {
    let rv = !r.rix;
    if (U32.eq wnext rv) {
      fold (is_ring r (after_push x m));
      false
    } else {
      r.items.(SZ.uint32_to_sizet wv) <- x;
      r.wix := wnext;
      fold (is_ring r (after_push x m));
      true
    }
  }
}

/// F#: `Pop`. **`pop` commutes with `FixedRing.pop`**: the ring stands for the model's ring after its
/// pop, and the answer is the model's answer. So the unread contents before the pop are the popped
/// item followed by the contents after; when nothing is unread nothing is popped and nothing changes.
fn pop (#a: Type0) (r: ring a) (#m: erased (M.ring a))
  requires is_ring r m
  returns o : option a
  ensures is_ring r (after_pop m)
  ensures pure (answer o == popped m /\ M.unread m == before_pop o (M.unread (after_pop m)))
{
  unfold (is_ring r m);
  with s w rd b. _;
  pop_step r.blank s (U32.v w) (U32.v rd) b m;
  pts_to_len r.items;
  let readable = !r.readable;
  if (not readable) {
    fold (is_ring r (after_pop m));
    None #a
  } else {
    let rv = !r.rix;
    let wv = !r.wix;
    let x = r.items.(SZ.uint32_to_sizet rv);
    r.items.(SZ.uint32_to_sizet rv) <- r.blank;
    let rnext = succ r.slots rv;
    if (U32.eq rnext wv) {
      r.readable := false;
      fold (is_ring r (after_pop m));
      Some x
    } else {
      r.rix := rnext;
      fold (is_ring r (after_pop m));
      Some x
    }
  }
}

/// F#: `Capacity`. It is the model's capacity.
fn capacity (#a: Type0) (r: ring a) (#m: erased (M.ring a))
  preserves is_ring r m
  returns c : U32.t
  ensures pure (U32.v c == M.capacity m)
{
  unfold (is_ring r m);
  with s w rd b. _;
  observe_step r.blank s (U32.v w) (U32.v rd) b m;
  fold (is_ring r m);
  U32.sub r.slots 1ul
}

/// F#: `Count`. It is the number of unread items of the model.
fn count (#a: Type0) (r: ring a) (#m: erased (M.ring a))
  preserves is_ring r m
  returns c : U32.t
  ensures pure (U32.v c == M.length (M.unread m))
{
  unfold (is_ring r m);
  with s w rd b. _;
  observe_step r.blank s (U32.v w) (U32.v rd) b m;
  let readable = !r.readable;
  if (not readable) {
    fold (is_ring r m);
    0ul
  } else {
    let wv = !r.wix;
    let rv = !r.rix;
    fold (is_ring r m);
    if (U32.gte wv rv) {
      U32.sub wv rv
    } else {
      U32.sub r.slots (U32.sub rv wv)
    }
  }
}

/// F#: `IsEmpty`. True exactly when the model has nothing unread.
fn is_empty (#a: Type0) (r: ring a) (#m: erased (M.ring a))
  preserves is_ring r m
  returns e : bool
  ensures pure (e == (M.length (M.unread m) = 0))
{
  unfold (is_ring r m);
  with s w rd b. _;
  observe_step r.blank s (U32.v w) (U32.v rd) b m;
  let readable = !r.readable;
  fold (is_ring r m);
  not readable
}

/// F#: `IsFull`. True exactly when the model holds `capacity` unread items: when the next push is
/// refused.
fn is_full (#a: Type0) (r: ring a) (#m: erased (M.ring a))
  preserves is_ring r m
  returns f : bool
  ensures pure (f == (M.length (M.unread m) = M.capacity m))
{
  unfold (is_ring r m);
  with s w rd b. _;
  observe_step r.blank s (U32.v w) (U32.v rd) b m;
  let readable = !r.readable;
  if (not readable) {
    fold (is_ring r m);
    false
  } else {
    let wv = !r.wix;
    let rv = !r.rix;
    fold (is_ring r m);
    U32.eq (succ r.slots wv) rv
  }
}
