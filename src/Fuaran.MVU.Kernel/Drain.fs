// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 Diametrical Ltd

namespace Fuaran.MVU.Kernel

/// What `DrainBuffer.Push` does when the write cursor reaches the end of the backing array.
[<RequireQualifiedAccess>]
type DrainGrowth =
    /// Enough slots before `read` are free (`live <= capacity - live`, or at the ceiling with `live < ceiling`):
    /// compact into the existing array.
    | Compact
    /// Grow into a fresh array of `nextLength` slots (doubling `capacity`, clamped to `ceiling`).
    | Grow of nextLength: int
    /// Already at `ceiling` with every slot live (`live >= ceiling`): refuse and change nothing.
    | Refuse

/// Pure growth decision for `DrainBuffer`, separated so tests can reach `MaximumCapacity` without allocating it.
module DrainGrowth =

    /// Decide how `DrainBuffer.Push` handles a full tail (`write = capacity`), given `ceiling`, the backing
    /// array's `capacity`, and the `live` count (`write - read`).
    let decide (ceiling: int) (capacity: int) (live: int) : DrainGrowth =
        if live <= capacity - live then
            DrainGrowth.Compact
        elif capacity >= ceiling then
            if live < ceiling then
                DrainGrowth.Compact
            else
                DrainGrowth.Refuse
        elif capacity <= ceiling / 2 then
            DrainGrowth.Grow(capacity * 2)
        else
            DrainGrowth.Grow ceiling

/// The drain buffer: the queue for a single-threaded host, and for .NET under the runtime's lock. An
/// array, a read cursor and a write cursor. `Push` writes at the write cursor; `Pop` and `Take` read at
/// the read cursor and advance it; both cursors return to zero only when the buffer is empty, so a backlog
/// left at a yield is simply still there, in order. When the write cursor reaches the end of the array
/// the live items move to the front (when at most half the array is live, or at the ceiling when free slots
/// remain) or into an array twice the size (clamped to `Ceiling`). A slot that has been read is cleared, so
/// the buffer holds no reference to an item it handed over.
///
/// Its model is `proofs/Drain.fst`, clause for clause: `drain_is_queue` says that over any sequence of
/// pushes and pops the buffer answers exactly as a first-in first-out queue does and holds exactly what
/// that queue holds; `reset_agrees_with_empty` says the cursors are both zero exactly when the queue is
/// empty; `run_append` says a run that stops and resumes is the same run, so nothing is dropped across a
/// yield; `cleared_outside_window` says every slot outside the unread window is clear. The differential
/// test runs the extracted model beside this class on .NET and under Fable.
///
/// The model's integers are unbounded and an array's length is an `int`, so the buffer has a ceiling the model does
/// not (DECISIONS.md D34.3): it never holds an array longer than `Ceiling` slots (at most `MaximumCapacity`, 2^30). A
/// capacity above the ceiling is refused when the buffer is made, and a push that would need a longer array returns
/// `false` without moving or changing anything. Wherever the buffer answers `true` (or pops) it answers as its model
/// does; below the ceiling no cursor or length can overflow.
type DrainBuffer<'item>(capacity: int, ceiling: int) =
    do
        if
            ceiling < DrainBuffer<'item>.MinimumCapacity
            || ceiling > DrainBuffer<'item>.MaximumCapacity
        then
            invalidArg
                "ceiling"
                (sprintf
                    "a DrainBuffer's ceiling is between %d and %d; %d was asked for"
                    DrainBuffer<'item>.MinimumCapacity
                    DrainBuffer<'item>.MaximumCapacity
                    ceiling)

        if capacity > ceiling then
            invalidArg "capacity" (sprintf "a DrainBuffer holds at most %d items; %d were asked for" ceiling capacity)

    let mutable items: 'item array =
        Array.zeroCreate (max capacity DrainBuffer<'item>.MinimumCapacity)

    let mutable read = 0
    let mutable write = 0

    let advance () =
        read <- read + 1

        if read = write then
            read <- 0
            write <- 0

    /// A drain buffer bounded at `MaximumCapacity` (2^30 slots).
    new(capacity: int) = DrainBuffer<'item>(capacity, DrainBuffer<'item>.MaximumCapacity)

    /// The capacity floor, the one number the constructor reads: two slots, so the first compaction has
    /// room to decide between moving and growing.
    static member MinimumCapacity: int = 2

    /// The capacity ceiling, 2^30 slots: the longest array the buffer holds.
    static member MaximumCapacity: int = 1073741824

    /// The upper bound on this buffer's backing array length (`MinimumCapacity .. MaximumCapacity`).
    member _.Ceiling = ceiling

    /// The items pushed and not yet popped.
    member _.Count = write - read

    /// Whether nothing is waiting.
    member _.IsEmpty = read = write

    /// The slots the backing array holds now; it grows up to `Ceiling` and never shrinks.
    member _.Capacity = items.Length

    /// Append an item: `true`, or `false` when the buffer is at `Ceiling` with every slot live, in which case
    /// nothing moves and nothing changes. Below `Ceiling`, growth doubles the array clamped to `Ceiling`.
    member _.Push(item: 'item) : bool =
        let canWrite =
            if write < items.Length then
                true
            else
                let live = write - read

                match DrainGrowth.decide ceiling items.Length live with
                | DrainGrowth.Refuse -> false
                | DrainGrowth.Compact ->
                    Array.blit items read items 0 live
                    Array.fill items live (items.Length - live) Unchecked.defaultof<'item>
                    read <- 0
                    write <- live
                    true
                | DrainGrowth.Grow nextLength ->
                    let target = Array.zeroCreate nextLength
                    Array.blit items read target 0 live
                    items <- target
                    read <- 0
                    write <- live
                    true

        if canWrite then
            items.[write] <- item
            write <- write + 1

        canWrite

    /// The oldest unread item, or `None` when the buffer is empty.
    member _.Pop() : 'item option =
        if read = write then
            None
        else
            let item = items.[read]
            items.[read] <- Unchecked.defaultof<'item>
            advance ()
            Some item

    /// The oldest unread item, for a caller that has checked `IsEmpty`. Taking from an empty buffer is a
    /// caller's defect and is refused with an exception rather than answered with a default.
    member _.Take() : 'item =
        if read = write then
            invalidOp "DrainBuffer.Take on an empty buffer"

        let item = items.[read]
        items.[read] <- Unchecked.defaultof<'item>
        advance ()
        item
