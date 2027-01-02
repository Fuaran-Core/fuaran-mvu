// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 Diametrical Ltd

/// The Node runner: the kernel's and the runtime's laws and the differential against the extracted models,
/// under Fable. A
/// failure ends in an uncaught exception, so the process exits non-zero.
module Fuaran.MVU.Tests.NodeMain

open Fuaran.MVU.Tests.Check

let private failed =
    runAll "laws" Laws.cases
    + runAll "port-laws" PortLaws.cases
    + runAll "runtime-laws" RuntimeLaws.cases
    + runAll "gate-laws" GateLaws.cases
    + runAll "session-laws" SessionLaws.cases
    + runAll "composition-laws" CompositionLaws.cases
    + runAll "run-laws" RunLaws.cases
    + runAll "audit-laws" AuditLaws.cases
    + runAll "event-sourcing-laws" EventSourcingLaws.cases
    + runAll "seat-booking" SeatBooking.Scenarios.storeless
    + runAll "seat-booking" (SeatBooking.Scenarios.cases SeatBooking.Scenarios.memory)
    + runAll "oracle" Differential.cases
    + runAll "oracle" StepDifferential.cases
    + runAll "oracle" GateDifferential.cases
    + runAll "oracle" DeciderDifferential.cases
    + runAll "oracle" ComponentDifferential.cases

if failed > 0 then
    failwithf "%d case(s) failed under Fable" failed

printfn "fable: every law and every differential case passed"
