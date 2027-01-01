// SPDX-License-Identifier: Apache-2.0
// Copyright (c) Eugene Tolmachev and Fable.Elmish contributors
// Copyright (c) Andrew J. Willshire / ToolUp Analytics Ltd (UK)
// Copyright 2026 Diametrical Ltd

namespace Fuaran.MVU.Kernel

/// The ring of fixed capacity: the queue for a host that must refuse rather than grow, such as a server
/// connection or a device with a single producer. It holds at most `Capacity` items; a push onto a full
/// ring is refused and changes nothing.
///
/// The design is adapted from the ring buffer of Fable.Elmish. Taken from it: the backing array with one spare
/// slot, the write and read heads, the readable flag that tells one unread slot from none, and the cyclic
/// index step. Removed: the growth step, and with it every placeholder slot a grow manufactures. New: the
/// refusal at the configured capacity, and a read slot is cleared so the ring keeps no reference to an item
/// it has handed over.
///
/// The ring itself is proved code (Phase 717, DECISIONS.md D25.6): `ArrayRing`, the F* extraction of
/// `proofs/ArrayRing.fst`, where each operation is proved to commute with the list model
/// `proofs/FixedRing.fst`. So `ring_is_bounded_queue` is about this ring: over any sequence of pushes and
/// pops it answers exactly as a first-in first-out queue of capacity `Capacity` does, refusing a push
/// exactly when it holds `Capacity` items.
///
/// This class is the shell, and it is not proved: it holds the capacity floor and ceiling, makes the
/// backing array the proved `create` requires, and converts between `int` and the ring's 32-bit heads. The
/// differential tests hold it on .NET and under Fable, against the extracted list model and against the
/// hand-written ring this class was before.
///
/// The model's integers are unbounded and an array's length is an `int`, so the ring has a ceiling the model does
/// not: a capacity above `MaximumCapacity` is refused when the ring is made, before anything is allocated
/// (DECISIONS.md D34.3). Below it every slot count fits the ring's 32-bit heads, and every count the ring
/// answers fits an `int`.
type FixedRing<'item>(capacity: int) =
    do
        if capacity > FixedRing<'item>.MaximumCapacity then
            invalidArg
                "capacity"
                (sprintf
                    "a FixedRing holds at most %d items; %d were asked for"
                    FixedRing<'item>.MaximumCapacity
                    capacity)

    // One spare slot: in the two-head representation the write head never meets the read head while
    // items are unread, so a capacity of `n` needs `n + 1` slots.
    let slots = max capacity FixedRing<'item>.MinimumCapacity + 1
    let blank = Unchecked.defaultof<'item>

    // What `ArrayRing.create` requires: exactly `slots` elements, each of them `blank`, and at least two.
    let ring = ArrayRing.create (Array.create slots blank) (uint32 slots) blank

    /// The capacity floor: a ring holds at least one item.
    static member MinimumCapacity: int = 1

    /// The capacity ceiling, 2^30 items: the most a ring may be asked to hold.
    static member MaximumCapacity: int = 1073741824

    /// The most items the ring holds; a push beyond it is refused.
    member _.Capacity = int (ArrayRing.capacity ring)

    /// The items pushed and not yet popped.
    member _.Count = int (ArrayRing.count ring)

    /// Whether nothing is waiting.
    member _.IsEmpty = ArrayRing.is_empty ring

    /// Whether the next push is refused.
    member _.IsFull = ArrayRing.is_full ring

    /// Append an item: `true`, or `false` when the ring is full and nothing changed.
    member _.Push(item: 'item) : bool = ArrayRing.push ring item

    /// The oldest unread item, or `None` when the ring is empty.
    member _.Pop() : 'item option = ArrayRing.pop ring
