CarrierOperations.Core - first executable development slice
=========================================================

Build target
  Windows .NET Framework 4.x; C# 5; no game DLL or third-party dependencies.
  tests\Core\run-tests.ps1 compiles all Core sources with /warnaserror+ and runs
  the console regression suite. The test executable is generated under tests\Core.

Design and inventory API
  DesignSnapshot(designId, revision, tier, templateName, constructionHours,
                 serializedDesign)
    Immutable; the adapter supplies the complete design payload as a string.
    All time/accounting values are work hours, not calendar hours.

  FactionDesignCatalog(factionId)
    PublishNext(tier, templateName, constructionHours, serializedDesign) returns
    and publishes a new immutable snapshot. Publish(snapshot) supports ordered
    restoration. Each tier starts at revision 1 and increments exactly once.
    GetCurrent/GetRevision/GetHistory preserve old installed/flight versions.
    Publication alone does not damage or refit any aircraft.

  CarrierState(carrierId, factionId, battleId)
  HangarState(hangarId, tier)
  AircraftState(aircraftId, installedDesign)
    Use AddHangar and AddAircraft to construct inventory.
    Each hangar reserves four aircraft slots; tier compatibility is exact.
    Damaged aircraft still occupy slots. Damaged hangars cannot launch or accept
    transfers. A carrier wrapper is bound to a battle; the campaign adapter can
    create a new battle wrapper around the persistent hangar/aircraft state.

  AircraftState.QueueRefit(snapshot, additionalWorkHours)
    Adds separate, unclamped refit debt. Old equipment stays installed until the
    full physical repair + accumulated refit debt is paid. The last queued design
    is the final refit target. New blueprint publication must be confirmed and
    queued by the external UI/runtime adapter. Refits during flight are rejected.

  AircraftState.AdvanceWork(workHours)
    Pays repair first, then refit; returns unused hours.
    Physical repair debt = installed construction hours * remaining damage.
    A destroyed aircraft on a surviving carrier incurs one full construction's
    debt; it is not launchable until rebuilding is complete.
    DisplayModuleDamage clamps only the display value. Never save or reconstruct
    work debt from that display. Materials, dock eligibility, repair rate and
    financial transactions must be charged/validated by the runtime adapter.

Battle API
  One BattleWaveController(battleId, factionId) per battle and faction.
  The adapter must retain this instance/restore its lock; constructing a second
  independent controller is not an alternative-wave API.

  LaunchWave(IEnumerable<LaunchRequest>, IEnumerable<CarrierState>)
    LaunchRequest(carrierId, hangarId, count)
    All selections are validated before any aircraft are deployed.
    Selected count can be smaller than total capacity; no later second wave.
    Returns FlightRecord entries with stable aircraft IDs and design snapshots.

  SettleBattle(IEnumerable<FlightOutcome>, IEnumerable<CarrierState>)
    FlightOutcome(aircraftId, survived, finalDamageFraction)
    Every launched aircraft must have exactly one outcome.
    Validation rejects missing/duplicate outcomes before inventory mutation.
    A living present source receives its aircraft/rebuild debt. A destroyed or
    absent source loses each aircraft unless a survivor can transfer to a living,
    operational, same-battle, same-faction, same-tier hangar with an empty slot.
    Transfers follow supplied carrier/hangar order. Never exceed four slots.
    Returns Returned/Transferred/RebuildQueued/Lost settlements.
    Exactly one successful settlement is allowed.
    The campaign adapter must also discard the destroyed carrier's undeployed
    inventory; this controller only owns its launched-wave ledger.

Persistence boundary
  AircraftState.Restore(...) validates physical damage/work and refit state.
  BattleWaveController.Restore(...) preserves launched/settled flags and checks
  the active deployed-ID ledger against the restored carrier graph.
  Restore uses the SAME carrier/hangar/aircraft object graph as later settlement.
  No native game save hooks or storage backend are implemented by this library.
  Persist the full inventories, snapshot archive, work debt, wave state and ledger
  atomically in the adapter. Calls/mutations are intended for the game thread.

Flight guidance API
  FlightPlanner.Plan(FlightContext, FlightPlannerConfig) returns a FlightPlan.
  Units: km, seconds, km/s, km/s^2. Convert game units at the adapter boundary.
  Feed actual position/velocity/observed acceleration, actual available thrust
  acceleration after crew limits/mass, fuel delta-V, actual offensive ammunition,
  release elapsed simulation time, assigned target and currently visible enemies.
  Set ManualControl to suppress automatic movement/fire/disengage commands.

  Phases: Formation -> Approach -> WeaponRelease -> LateralEgress -> ArmoredCoast.
  The 1000 km trigger checks the observed track over the next waypoint interval.
  It does not read future enemy waypoints. The 600 km fire gate uses actual range.
  Speed limit considers acceleration fraction, release delay, posture delay and
  a constant-speed turn envelope. It is a guideline, not proof of survivability.
  Overspeed produces ReduceClosingSpeedOrAbort; do not translate that to a blind
  coast. Release timeout or unsafe waiting requests immediate withdrawal.
  Low fuel/no thrust does not create free maneuver acceleration.
  Coasting checks every visible enemy, then points the nose at a weighted threat.
  A real projectile threat or unsafe future closest approach interrupts coasting.
  Native disengage can be requested; actual exit eligibility remains the game's.

  PredictClosestApproach uses exact cubic stationary roots for the supplied
  constant-acceleration extrapolation over a finite horizon. This describes the
  observation model, not known future enemy intent or an absolute safety promise.
  SafeTurnSpeed exposes the transparent 90-degree constant-speed arc guideline.

Explicitly outside this core slice
  The output is intent and a shared acceleration budget; it never changes the
  real ship's position, velocity, attitude, fuel, weapon state or module HP.
  It is NOT a complete waypoint solver. The runtime must solve rotation delay,
  thrust direction, speed reduction, available delta-V and evasive displacement
  in ONE physically feasible route, then replan from actual simulation state.
  Target assignment/fire budgets, weapon arrival synchronization and exact
  projectile collision prediction belong to higher-level/game integration.
  The default reserve/delay constants are prototype tuning values, not validated
  game balance. No battle simulation or visual integration is claimed here.
