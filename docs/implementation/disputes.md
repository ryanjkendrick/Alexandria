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
