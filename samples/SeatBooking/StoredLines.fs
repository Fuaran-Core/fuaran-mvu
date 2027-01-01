// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 Diametrical Ltd

/// The corpus: text a sailing has stored, one line of every event case and every form a case has had. A line is added when
/// an event gains a field or a case, and none is ever changed or taken away. The suite runs the laws of event versions
/// (`Corpus.events`, `Corpus.stream`) over them.
module SeatBooking.StoredLines

/// Each event as its own text.
let events = [
    """{"$type":"SeatTaken","at":"1000000","by":"ada","reservation":"r-0001","seat":"1A"}"""
    """{"$type":"SeatReserved","at":"1000500","passenger":"bob","reservation":"r-0002","seat":"1B","until":"1060500"}"""
    """{"$type":"ReservationConfirmed","reservation":"r-0001"}"""
    """{"$type":"SeatReserved","at":"1001000","fare":"saver","passenger":"cal","reservation":"r-0003","seat":"2A","until":"1061000"}"""
    """{"$type":"ReservationCancelled","reservation":"r-0002"}"""
    """{"$type":"ReservationReleased","reservation":"r-0003"}"""
]

/// A sailing's stream as an older build left it: the case that was replaced, and a reservation from before fares.
let stream = [
    """{"seq":0,"actor":{"kind":"agent","model":"seat-booking","version":"1","id":"dover"},"op":{"key":"dover/0000000000000001","place":0,"event":{"$type":"SeatTaken","at":"1000000","by":"ada","reservation":"r-0001","seat":"1A"}},"prevHash":"","hash":"b3a74b9c24e5fa93cea35fee8b4932c65ef092c68dc034cd140274c17c474c25"}"""
    """{"seq":1,"actor":{"kind":"agent","model":"seat-booking","version":"1","id":"dover"},"op":{"key":"dover/0000000000000002","place":0,"event":{"$type":"SeatReserved","at":"1000500","passenger":"bob","reservation":"r-0002","seat":"1B","until":"1060500"}},"prevHash":"b3a74b9c24e5fa93cea35fee8b4932c65ef092c68dc034cd140274c17c474c25","hash":"30cbbdcf869963c88675ac06732463df016eafe0ba8c367fdaf9b7d3b0d4581d"}"""
    """{"seq":2,"actor":{"kind":"agent","model":"seat-booking","version":"1","id":"dover"},"op":{"key":"dover/0000000000000003","place":0,"event":{"$type":"ReservationConfirmed","reservation":"r-0001"}},"prevHash":"30cbbdcf869963c88675ac06732463df016eafe0ba8c367fdaf9b7d3b0d4581d","hash":"44fe900c3fa6b25318dd7cfef17fbbead10e9969f235e778f431fcfabcb2cde2"}"""
]
