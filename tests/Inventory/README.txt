37 inventory structure/serialization test cases, including paid service jobs,
partial propellant state, real calendar dates and payment reentry protection.

compile.ps1 compiles the full runtime and tests as libraries with C#5 and warnings
as errors. These tests have NOT been executed: new executable execution was blocked
by Windows application control, and no indirect host-process workaround was used.

Fixtures intentionally test structural DTO invariants without starting the game,
creating native game states, resolving templates, or changing player saves.
The minimal design payload in these fixtures is not a playable aircraft design.
Live fleet identity and battle settlement require separate in-game integration tests.

0.5.0 adds compile-only cases for optional supply fields in a legacy save,
persisting depleted reserves and actual-material restocking liability, and
rejecting negative or over-capacity reserves without replacing inventory.
The complete runtime and all inventory fixtures compiled successfully on
2026-10-22; the fixtures have not been executed.
