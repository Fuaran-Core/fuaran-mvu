// SPDX-License-Identifier: Apache-2.0
// Copyright (c) Eugene Tolmachev and Fable.Elmish contributors
// Copyright (c) Andrew J. Willshire / ToolUp Analytics Ltd (UK)
// Copyright 2026 Diametrical Ltd

namespace Fuaran.MVU.Tests

/// The ring the kernel shipped before Phase 717, written by hand: the backing array with one spare slot,
/// two heads and a readable flag, adapted from the ring buffer of Fable.Elmish. The kernel's `FixedRing` is
/// now a shell over the proved extraction (`ArrayRing`); this class is kept as the other side of the
/// differential and as nothing else. It shares no code with the kernel's ring, so the two agreeing over
/// generated sequences is evidence about the shell and the extraction, on .NET and under Fable.
type HandWrittenRing<'item>(capacity: int) =
    do
        if capacity > HandWrittenRing<'item>.MaximumCapacity then
            invalidArg
                "capacity"
                (sprintf
                    "a FixedRing holds at most %d items; %d were asked for"
                    HandWrittenRing<'item>.MaximumCapacity
                    capacity)

    let cap = max capacity HandWrittenRing<'item>.MinimumCapacity
    // One spare slot: in the two-head representation the write head never meets the read head while
    // items are unread, so `cap` items need `cap + 1` slots.
    let items: 'item array = Array.zeroCreate (cap + 1)
    let mutable wix = 0
    let mutable rix = 0
    let mutable readable = false

    let succ i =
        if i + 1 >= items.Length then 0 else i + 1

    /// The capacity floor: a ring holds at least one item.
    static member MinimumCapacity: int = 1

    /// The capacity ceiling, 2^30 items: the most a ring may be asked to hold.
    static member MaximumCapacity: int = 1073741824

    /// The most items the ring holds; a push beyond it is refused.
    member _.Capacity = cap

    /// The items pushed and not yet popped.
    member _.Count =
        if not readable then 0
        elif wix >= rix then wix - rix
        else wix + items.Length - rix

    /// Whether nothing is waiting.
    member _.IsEmpty = not readable

    /// Whether the next push is refused.
    member _.IsFull = readable && succ wix = rix

    /// Append an item: `true`, or `false` when the ring is full and nothing changed.
    member _.Push(item: 'item) : bool =
        if not readable then
            items.[wix] <- item
            rix <- wix
            wix <- succ wix
            readable <- true
            true
        else
            let wix' = succ wix

            if wix' = rix then
                false
            else
                items.[wix] <- item
                wix <- wix'
                true

    /// The oldest unread item, or `None` when the ring is empty.
    member _.Pop() : 'item option =
        if not readable then
            None
        else
            let item = items.[rix]
            items.[rix] <- Unchecked.defaultof<'item>
            let rix' = succ rix

            if rix' = wix then readable <- false else rix <- rix'

            Some item
