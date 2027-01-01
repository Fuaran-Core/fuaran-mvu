// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 Diametrical Ltd

namespace Fuaran.MVU.Remote

open Fuaran.MVU

/// What a client asks on the channel's one call (DECISIONS.md D36.2). The client sends an event, never a message:
/// `'event` is the host's own event type, which the session's resolver turns into messages against the view the
/// server last sent. Nothing here carries a principal: the session stamps the connection's.
[<RequireQualifiedAccess>]
type Request<'event> =
    /// An event against the view the client holds.
    | Event of 'event
    /// The client effects the client has performed, by id: each is retired.
    | Acknowledge of ids: int64 list
    /// Bring the client up to date from the frame it last applied (the call's `Applied`).
    | Resync

/// One call up the channel: its sequence number, which strictly increases over a connection and starts above
/// zero; the number of the last view frame the client applied, zero for none; and what it asks.
type Call<'event> = {
    Sequence: int64
    Applied: int64
    Request: Request<'event>
}

/// Why the session refused a call or a connection (DECISIONS.md D36.3). The client is told by a `Frame.Refused`.
[<RequireQualifiedAccess>]
type Refusal =
    /// The connection carries no principal and the channel admits no anonymous connection.
    | Anonymous
    /// The call's sequence number is not above `last`, the last one accepted: a repeat, or an earlier one.
    | OutOfSequence of last: int64
    /// The resolver rejected the event, with its reason.
    | Rejected of reason: string
    /// An event arrived before the session had sent a view to resolve it against.
    | NoView
    /// The session's inbound queue is full. The event's first `accepted` messages were accepted, and the rest not.
    | QueueFull of accepted: int
    /// The runtime refused a message for a reason of its own (it has terminated, say), after `accepted` of the
    /// event's messages were accepted.
    | NotAccepted of accepted: int * reason: NotAccepted
    /// The session is closed.
    | Closed
    /// As many calls as the session lets wait were waiting already, so this one was refused unread, and with it the
    /// calls received just before it: `calls` of them in all, this one the last. None of their numbers is spent.
    | Overrun of calls: int

/// One frame down the channel's stream, generic in the body, which is the host's own type (DECISIONS.md D36.2).
/// View frames are numbered from one, and only view frames are numbered: a resync resends view frames, or a
/// baseline, and never an effect.
[<RequireQualifiedAccess>]
type Frame<'body> =
    /// A change to the view: frame `number`, applied on top of frame `number - 1`.
    | Patch of number: int64 * body: 'body
    /// The whole view as it stands at frame `number`: it replaces whatever the client holds.
    | Baseline of number: int64 * body: 'body
    /// A client effect, delivered once: the client performs it and acknowledges `id`.
    | Effect of id: int64 * body: 'body
    /// The call of this sequence number was refused, and why.
    | Refused of sequence: int64 * refusal: Refusal

/// How a channel method is called: once with one answer, or once with frames after it.
[<RequireQualifiedAccess>]
type MethodShape =
    | Call
    | Stream

/// One method of the channel, as a contract binding reads it (DECISIONS.md D36.4): its id, its shape, and whether
/// it is `Alone`, a call a caller never batches with another.
type ChannelMethod = {
    Id: string
    Shape: MethodShape
    Alone: bool
}

/// The channel: one call (`event`, up) and one stream (`frames`, down), and whether it admits an anonymous
/// connection. `Anonymous` is the principal an anonymous connection is stamped with when the channel admits one,
/// and `None`, the default, refuses it.
type Channel = {
    Name: string
    Anonymous: Principal option
}

module Channel =

    /// The event call: one call per event, never batched with another (DECISIONS.md D36.4).
    let event: ChannelMethod = {
        Id = "event"
        Shape = MethodShape.Call
        Alone = true
    }

    /// The frame stream: opened once per connection.
    let frames: ChannelMethod = {
        Id = "frames"
        Shape = MethodShape.Stream
        Alone = true
    }

    /// The channel's two methods, the call first.
    let methods: ChannelMethod list = [ event; frames ]

    /// A channel of this name that refuses an anonymous connection.
    let named (name: string) : Channel = { Name = name; Anonymous = None }

    /// The channel admitting an anonymous connection, stamped with `principal`.
    let admitAnonymous (principal: Principal) (channel: Channel) : Channel = {
        channel with
            Anonymous = Some principal
    }
