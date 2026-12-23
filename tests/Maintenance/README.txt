MaintenanceTests.cs contains 32 compile-only tests for the pure ledger and
compensated-payment helper. Run compile.ps1 to compile a library with C#5 and
warnings as errors; this script does not run that library.

These tests were not executed. Windows application control had blocked newly
generated executable code earlier in the project. Do not use another loader,
reflection or scripting host to bypass that restriction.

The native Harmony hooks, actual payment events, UI layout and docking/clock
behavior still need authorized live-game validation on a separate test campaign.
Fixtures are isolated synthetic inventory data, not imported player saves.

audit_parallel_service.py is a read-only native/source contract audit and
independent scheduling reference model. It also inspects the backed-up user
save Destroysave02059_2045-7-15 to count actual running shipbuilding facilities
and forecast the existing paid job. Its 22 checks passed; the report is under
work/test-setup/feedback-20261021-round2/parallel-service-audit.json. These checks
do not substitute for running the compiled C# behavior or rendering the new UI.

audit_fleet_service.py adds 24 source/native/save contracts and independent
forecast scenarios: fleet membership revalidation, atomic batch payment, native
report APIs/preferences, shared-capacity release, day gates and paused stations.
Its result is under work/test-setup/feedback-20261021-fleet-service.
The new C# forecast cases compile only; no new executable or DLL is run to bypass
application control. The full mod is compiled against the installed game.

0.5.0 finite-supply review (2026-10-22)
- Five additional fixtures cover once-only migration, healthy-aircraft priority,
  bounded reserve expenditure, no physical repair/refit, reserve-only quotes and
  sharing one daily aircraft allowance between repair and fuel/ammunition work.
- compile.ps1 includes the complete production source and native references;
  CarrierSupply is not replaced by a test stub. Compilation passed; execution
  remains unperformed under application control.
- audit_finite_supply.py passed 25 source/native/save checks plus 500 independent
  randomized accounting reference cases. It read ExitSave.gz and
  Destroysave02060_2045-7-25.gz without changing either hash. Both have one carrier,
  16 stored aircraft and no paid job. Results: work/midbattle-20261022/finite-supply-audit.json.
- audit_fleet_service.py (24 checks) and audit_parallel_service.py (22 checks)
  were rerun successfully. This is static/model validation, not a Unity run.
