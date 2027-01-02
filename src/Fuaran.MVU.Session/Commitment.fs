// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 Diametrical Ltd

namespace Fuaran.MVU.Session

open Fuaran.Core

/// HMAC-SHA-256 (RFC 2104 over FIPS 180-4), on Core's portable SHA-256 (`Hash.sha256Bytes`), so a commitment
/// taken on a server checks in a browser byte for byte. Core ships an unkeyed digest only, and says so; the keyed
/// construction is this package's, held to RFC 4231's vectors on both hosts and to the platform's own
/// implementation on .NET (DECISIONS.md D28.3).
module Hmac =

    let private blockSize = 64

    /// A key made ready for any number of messages: its block under each of the construction's two masks. Key material,
    /// as the key is: whoever reads one has the key.
    [<Sealed>]
    type internal Pads(key: byte[]) =
        let padded = Array.zeroCreate<byte> blockSize

        do
            let key = if key.Length > blockSize then Hash.sha256Bytes key else key
            Array.blit key 0 padded 0 key.Length

        let inner = padded |> Array.map (fun b -> b ^^^ 0x36uy)
        let outer = padded |> Array.map (fun b -> b ^^^ 0x5cuy)

        /// The 32-byte HMAC-SHA-256 of `message` under the key.
        member _.Sign(message: byte[]) : byte[] =
            Hash.sha256Bytes (Array.append outer (Hash.sha256Bytes (Array.append inner message)))

        override _.ToString() = "Pads(key material)"

    /// The 32-byte HMAC-SHA-256 of `message` under `key`.
    let sha256 (key: byte[]) (message: byte[]) : byte[] = Pads(key).Sign message

    let private hexChars = "0123456789abcdef"

    /// Bytes as lowercase hexadecimal, two characters each.
    let hex (bytes: byte[]) : string =
        let chars = Array.zeroCreate<char> (bytes.Length * 2)

        for i in 0 .. bytes.Length - 1 do
            let b = int bytes.[i]
            chars.[2 * i] <- hexChars.[b >>> 4]
            chars.[2 * i + 1] <- hexChars.[b &&& 0xF]

        System.String chars

/// The key a session's commitments are taken under. The host holds it: it is never in the log, never in an entry,
/// and this type prints nothing of it. At least 32 bytes, the output size of the hash it keys.
[<Sealed>]
type CommitmentKey private (pads: Hmac.Pads) =

    /// The shortest key accepted, in bytes.
    static member MinimumLength = 32

    /// A key from the host's bytes, which are read here and not kept; refused when shorter than `MinimumLength`.
    static member OfBytes(bytes: byte[]) : Result<CommitmentKey, string> =
        if isNull bytes || bytes.Length < CommitmentKey.MinimumLength then
            Error(sprintf "a commitment key is at least %d bytes" CommitmentKey.MinimumLength)
        else
            Ok(CommitmentKey(Hmac.Pads bytes))

    /// The HMAC-SHA-256 of `message` under this key.
    member internal _.Sign(message: byte[]) : byte[] = pads.Sign message

    override _.ToString() = "CommitmentKey(held by the host)"

/// A withheld value's commitment (DECISIONS.md D28.3): HMAC-SHA-256 under the host's key over Core's injective field
/// encoding (`Hash.canonicalFields`) of a domain tag, the step's sequence, the field's path and the value. The
/// sequence and the path make every occurrence distinct, so two equal values at two places commit differently and a
/// reader without the key learns neither the values nor that they are equal; the key makes a guessable value
/// uncheckable by anyone but its holder.
module Commitment =

    /// The domain tag every commitment's pre-image starts with.
    let tag = "fuaran-mvu-session/commitment/1"

    let private mac (key: CommitmentKey) (sequence: int64) (path: string) (value: string) : byte[] =
        Hash.canonicalFields [ tag; string sequence; path; value ]
        |> Hash.utf8Bytes
        |> key.Sign

    /// The commitment to `value` at field `path` of the step recorded at `sequence`, under `key`.
    let take (key: CommitmentKey) (sequence: int64) (path: string) (value: string) : string =
        mac key sequence path value |> Hmac.hex

    /// A commitment's bytes: exactly 32, written as `take` writes them (lowercase hexadecimal); `None` otherwise.
    /// What is read here is the commitment presented, never the key or the value.
    let private bytesOf (commitment: string) : byte[] option =
        let nibble (c: char) =
            if c >= '0' && c <= '9' then int c - int '0'
            elif c >= 'a' && c <= 'f' then int c - int 'a' + 10
            else -1

        if isNull commitment || commitment.Length <> 64 then
            None
        else
            let nibbles = Array.init 64 (fun i -> nibble commitment.[i])

            if Array.exists (fun n -> n < 0) nibbles then
                None
            else
                Some(Array.init 32 (fun i -> byte ((nibbles.[2 * i] <<< 4) ||| nibbles.[2 * i + 1])))

    /// Whether two MACs of one length are equal, in time that depends on their length alone (DECISIONS.md D34.2):
    /// the platform's `FixedTimeEquals` on .NET; under Fable, which has no such primitive, every byte is read and
    /// the differences are accumulated, with no early exit.
    let private fixedTimeEquals (a: byte[]) (b: byte[]) : bool =
#if FABLE_COMPILER
        if a.Length <> b.Length then
            false
        else
            let mutable difference = 0

            for i in 0 .. a.Length - 1 do
                difference <- difference ||| (int a.[i] ^^^ int b.[i])

            difference = 0
#else
        System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
            System.ReadOnlySpan<byte> a,
            System.ReadOnlySpan<byte> b
        )
#endif

    /// Whether `value` is the value committed to at `path` of the step at `sequence`. The MAC is compared as bytes
    /// in fixed time, so how long the answer takes says nothing of where a presented commitment first differs.
    let opens (key: CommitmentKey) (sequence: int64) (path: string) (value: string) (commitment: string) : bool =
        match bytesOf commitment with
        | Some presented -> fixedTimeEquals (mac key sequence path value) presented
        | None -> false
