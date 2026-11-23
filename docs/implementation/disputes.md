# Disputes

A disputed specification test: the implementer believes the code is right and the test wrong, or
that the rule is wrong or silent. The implementer files the entry and carries on with other
tests. The lead rules. See section 3 of the [implementation plan](../implementation-plan.md).

A ruling is one of: **code** (the code is wrong; back to the implementer), **test** (a
specification-test author corrects the test), **rule** (the lead changes the rules document
first).

| No. | Date | Package | Case and test | The implementer's argument | Ruling | Reason |
|-----|------|---------|---------------|----------------------------|--------|--------|
| 1 | 2026-11-22 | P0-7 | C-109, `C109_catch_up_after_a_seed_taken_while_a_change_was_buffered_...` | Raised by the reference model, not by an implementer: the test forges a second write on the stream of the rebuilt site's earlier incarnation, which the rebuilt site has retired, and expects it rejected as a second write. The contract puts a forgery at coordinates its origin will never reach, so on a retired stream it is above the fence and rejected at admission (I-2) before R-5 is consulted. | **test** | The contract says so in as many words. The author forges on a stream that is current at the receiver instead, and checked the other twelve forged deliveries in the specification tests: none has the same mistake |
| 2 | 2026-11-22 | P0-7 | C-008, `C008_a_restore_whose_peer_refuses_it_as_not_registered_...` | Raised by the reference model: the test expects the second site of a world built without registrations to refuse the first as not registered. The second site was seeded from the first, and loading a seed registers the exporter at the seeded site (K-4), so it answers and the restore opens, not degraded. | **test** | K-4 says so. The ruling behind that sentence was made in the same round as the test and undid its premise. The author restores the site its peer never registered instead, and checks every test that builds a world without registrations |
| 3 | 2026-11-23 | P0-11 | No test: `EnableReplication` while the peer cannot be reached (rule I-6; backup document, "Restore state machine") | Silent, not wrong. The backup document says `replication enable` "is refused while step 3 fails"; with the peer out of reach steps 3 to 5 cannot run at all, and the contract's `RefusalKind` has no kind for it (read-only, not adopted, purged, forbidden and invalid all mean something else). The product leaves the site opened isolated, writes nothing, and reports the step `OpenIsolated` with no refusal, so that the caller sees replication was not enabled; enabling again once the peer answers proceeds. A site that is not opened isolated is refused as invalid. | **rule** | The documents change: enabling replication while the peer cannot be reached changes nothing and writes nothing; the site stays open isolated and the report says so, with no refusal, as built |
