// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 Diametrical Ltd

namespace Fuaran.MVU.EventSourcing

open Fuaran.MVU

/// The whole of an aggregate's logic, as three values (DECISIONS.md D53). A command is decided once, when it is handled;
/// what is stored is the events it decided, and every later reading of the stream folds them with `Evolve`. So a change
/// to `Decide` changes what may happen next and never what has happened.
type Decider<'cmd, 'event, 'state, 'rej> = {
    /// The state of an aggregate with no event.
    Initial: 'state
    /// The events a command decides in a state, in order, or why it is refused. It reads the stamp the runtime fixed
    /// when it accepted the command, so a time or a fresh id in an event is a function of the inputs: a decision
    /// reads no clock and mints no id of its own. No events is a decision too, and stores nothing.
    Decide: Stamp -> 'cmd -> 'state -> Result<'event list, 'rej>
    /// The state after an event. Total: an event is a fact, and there is nothing left to refuse.
    Evolve: 'state -> 'event -> 'state
}

/// A type with no value: the rejection of a reducer that never refuses.
type Never = private Never of Never

module Never =

    /// What follows from a value there cannot be.
    let rec absurd (Never never) : 'a = absurd never

module Decider =

    /// The decider with every event brought to its current case before `Evolve` sees it, so `Evolve` handles current
    /// cases alone. An old case is kept in the event type, decodes as itself and encodes to the text it was stored
    /// as; `current` maps it to the case that replaced it and leaves every other event as it is. The rule this
    /// serves is in README.md: a case is never edited or removed, and a breaking change is a new case.
    let upcasting
        (current: 'event -> 'event)
        (decider: Decider<'cmd, 'event, 'state, 'rej>)
        : Decider<'cmd, 'event, 'state, 'rej> =
        {
            decider with
                Evolve = fun state event -> decider.Evolve state (current event)
        }
