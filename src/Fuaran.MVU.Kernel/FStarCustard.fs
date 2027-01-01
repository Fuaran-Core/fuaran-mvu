// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 Diametrical Ltd

/// The name the prover's extraction opens. `ArrayRing.fs` is written by the F* extraction and begins
/// `open FStarCustard`, the extraction's support library; it uses nothing from it, so the kernel carries the
/// name and nothing else. Internal: it is no part of the kernel's surface.
module internal FStarCustard
