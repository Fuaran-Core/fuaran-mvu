// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 Diametrical Ltd

/// The proved array ring, internal to the kernel. `ArrayRing.fs` is the F* extraction of
/// `proofs/ArrayRing.fst`, byte for byte (the suite holds it to `proofs/oracle/ArrayRing.fs`), and is never
/// edited; this signature keeps its generated names out of the kernel's surface. `FixedRing` in `Ring.fs`
/// is the only caller.
///
/// What each operation is proved to do is in the model, in the operation's own signature there: each
/// commutes with the list model `proofs/FixedRing.fst` under one abstraction.
module internal ArrayRing

/// The ring's state: the backing array, the two heads, the readable flag, the slot count and the value a
/// cleared slot holds.
[<Sealed>]
type ring<'a>

/// A ring over `items`. Required, and not checked here: `items` has exactly `slots` elements, each of them
/// `blank`, and `slots` is at least two. The ring holds `slots - 1` items and owns `items` from here on.
val create: items: 'a[] -> slots: uint32 -> blank: 'a -> ring<'a>

/// Append an item: `true`, or `false` when the ring is full and nothing changed.
val push: r: ring<'a> -> x: 'a -> bool

/// The oldest unread item, with its slot cleared to `blank`; `None` when the ring is empty.
val pop: r: ring<'a> -> option<'a>

/// The most items the ring holds: the slot count less the spare slot.
val capacity: r: ring<'a> -> uint32

/// The items pushed and not yet popped.
val count: r: ring<'a> -> uint32

/// Whether nothing is waiting.
val is_empty: r: ring<'a> -> bool

/// Whether the next push is refused.
val is_full: r: ring<'a> -> bool
