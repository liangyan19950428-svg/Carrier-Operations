"""Focused static contracts for airport-only and mixed STO raid handoffs.

These inspect source and metadata audit results, not C#/Harmony/Unity execution.
"""
from pathlib import Path
import hashlib
import json
import re

ROOT = Path(__file__).resolve().parents[2]
FILES = {
    'deployment': 'src/Runtime/Deployment/CarrierDeployment.cs',
    'tactical': 'src/Runtime/Deployment/TacticalDeployment.cs',
    'patches': 'src/Runtime/Deployment/DeploymentPatches.cs',
    'outcome': 'src/Runtime/Deployment/AirportRaidOutcome.cs',
    'debris': 'src/Runtime/Deployment/AircraftDebris.cs',
    'backend': 'src/Runtime/Inventory/InventoryDeploymentBackend.cs',
    'registry': 'src/Runtime/CombatAircraftRegistry.cs',
}
SOURCE = {key: (ROOT / value).read_text(encoding='utf-8-sig') for key, value in FILES.items()}
checks = []


def check(name, passed):
    checks.append(dict(name=name, passed=bool(passed)))


def body(key, signature):
    source = SOURCE[key]
    masked = re.sub(r'//[^\n]*|/\*.*?\*/|"(?:\\.|[^"\\])*"', lambda m: ' ' * len(m.group()), source, flags=re.S)
    start = masked.index('{', source.index(signature))
    end, depth = start + 1, 1
    while depth:
        depth += (masked[end] == '{') - (masked[end] == '}')
        end += 1
    return source[start:end]


stage = body('deployment', 'internal static void StageAirportAttack(')
check('mixed national STO allows only explicitly selected airport wave', '(combat.attacker.ships.Count != 0 && !selectedAirport)' in stage and 'p.Faction == combat.attacker.faction' in stage)
check('staging restricted to native dummy attacker and ready same-faction airport', '!combat.attacker.dummyFleet' in stage and 'combat.attacker.faction).Any(AirportSortieScope.Ready)' in stage)
check('early reservation authority always removed even on failure', 'finally { staging.Remove(combat); }' in stage)
check('staging hooked after native national fighter creation', '[HarmonyPatch(typeof(TISpaceCombatState), "CreateFighterGameStates")]' in SOURCE['patches'] and 'Postfix(TISpaceCombatState __instance) { CarrierDeployment.StageAirportAttack' in SOURCE['patches'])
raid = body('deployment', 'internal static void ResolveUnarmedAirportRaid(')
check('unarmed raid override requires already accepted combat and actual staging', '!combatHadBeenAccepted' in raid and '!sortie.PrecombatStaged' in raid)
check('unarmed raid respects defensive guns and airport plan', 'combat.hab.ActiveCombatModules().Count > 0 || HasStationPlan(combat, combat.hab.faction)' in raid)
check('unarmed raid respects defending ships', 'defender.ships.Count > 0' in raid)
check('unarmed raid requires temporary offensive aircraft and no normal warship', 'IsTemporaryAircraft(s) && s.AnyOffensiveWeaponCanFire()' in raid and '!s.hull.simpleHull && AircraftIdentity.Tier(s.hull) == 0' in raid)
check('unarmed accepted raid uses original autoDestroyHab settlement', 'combat.autoDestroyHab = true' in raid and '"combatOccurs"' in raid)
accepted = body('deployment', 'internal static void AfterPrecombat(')
check('canceled pursuit restores early reserved inventory', 'if (!combat.combatOccurs) { Finish(combat, true); return; }' in accepted)
check('unarmed successful raid retains actual ships for native RecordSurvivors', 'if (!combat.autoresolve && !combat.autoDestroyHab)' in accepted)
check('precombat aircraft already included in native starting strength', 'RecordInitialAircraftStrength(combat, staged, true)' in accepted)
check('manual handoff snapshots pursuit fuel before separating airport and carrier entities', accepted.index('a.PrecombatFuel = a.Ship.propellant_tons') < accepted.index('BeforeAutoresolveRejected(combat)'))
creation = body('tactical', 'private static void CreateStrategicAircraft(')
check('staged preview does not prefill dictionary native CacheCombatValues.Add needs', 'if (!sortie.PrecombatStaged) combat.maxDeltaVAvailableForCombat_kps[ship]' in creation)
check('native assets receive populated previously empty host', 'if (!combat.assets[batch.Faction].Contains(target)) combat.assets[batch.Faction].Add(target)' in creation)
check('tactical creation restores spent pursuit fuel', 'SetPropellant.Invoke(ship, new object[] { aircraft.PrecombatFuel.Value, true })' in creation)
handoff = body('tactical', 'internal static void BeforeAutoresolveRejected(')
check('carrier handoff preserves reservation and historical strength', 'TryUnmarkLaunched(sortie.Reservations[aircraft.Batch.Faction]' in handoff and 'DiscardUnflown(combat, sortie, aircraft, null, true)' in handoff)
check('airport handoff preserves the committed ship before native camera initialization',
      handoff.index('if (aircraft.Batch.StationModule != null) continue;') < handoff.index('TryUnmarkLaunched(') < handoff.index('DiscardUnflown('))
initial = body('tactical', 'private static void PrepareInitialAirportAircraft(')
check('both direct tactical and rejected simulation prepare initial airport fleet',
      'PrepareInitialAirportAircraft(combat, sortie)' in accepted and 'PrepareInitialAirportAircraft(combat, sortie)' in handoff)
check('initial airport deployment reuses existing ships and commits the entire orbital sortie once',
      'a.Batch.StationModule != null && !a.Failed' in initial and
      'if (aircraft.Ship == null) CreateStrategicAircraft(combat, sortie, aircraft)' in initial and
      'aircraft.NativeInitialDeployment = true' in initial and 'if (!aircraft.Launched) CommitLaunch(sortie, aircraft)' in initial)
check('staged tactical transition does not erase airport pursuit fuel or ammunition',
      'SetPropellant.Invoke' not in initial and 'ammo' not in initial and
      'if (aircraft.Batch.StationModule != null) continue;' in handoff)
check('native initial aircraft are excluded from second dynamic launch',
      'aircraft.NativeInitialDeployment' in body('tactical', 'private static bool CanLaunchPlatform(') and
      '!a.NativeInitialDeployment' in body('tactical', 'internal static void LaunchStationDefenders('))
created = body('tactical', 'internal static void NativeAirportAircraftCreated(')
check('initial and reinforcement CreateShip share exact tracked aircraft registration',
      'a.Ship == ship && a.NativeInitialDeployment' in created and '!aircraft.Launched' in created and
      'CarrierDeployment.NativeAirportAircraftCreated(__instance, shipState, __result)' in SOURCE['patches'])
check('reinforcement registration preserves existing aircraft AI bindings',
      '!CombatAircraftRegistry.TryGetDeployment(ship, out bound, out carrier)' in created and 'ClearBattle' not in created)
departed = body('tactical', 'internal static bool IsDepartedAirportAircraft(')
check('destroyed-origin exception is restricted to exact committed battle ship and original owner',
      all(s in departed for s in ('controller.ShipState.faction == owner', 'a.Ship == controller.ShipState',
          'a.Batch.StationModule == station', 'a.Batch.Faction == owner', 'a.NativeInitialDeployment && a.Launched && !a.Failed',
          'sorties.TryGetValue(controller.combatMgr.combatState, out sortie)')))
check('already departed reinforcement eligibility does not require surviving airport',
      'CanSupport' not in departed and 'Operational' not in departed and 'station.ref_faction' not in departed)
normal_registration = body('registry', 'public static void RegisterStation(')
departed_registration = body('registry', 'internal static void RegisterDepartedStation(')
check('ordinary station launch still validates range and current owner',
      'AirportSortieScope.CanSupport' in normal_registration and 'fighter.ShipState.faction != station.ref_faction' in normal_registration)
check('trusted departed station registration cannot authorize a new launch',
      'IsDepartedAirportAircraft(fighter, station, originalOwner)' in departed_registration and
      'CommitLaunch' not in departed_registration and 'CreateStrategicAircraft' not in departed_registration)
simulate = body('tactical', 'internal static void BeforeAutoresolve(')
check('return to simulation reuses existing aircraft, preserving departed airport reserves after source loss',
      'if (aircraft.Launched || aircraft.Failed' in simulate and
      'if (aircraft.Ship == null) CreateStrategicAircraft(combat, sortie, aircraft)' in simulate and
      'PruneUnavailableAirportReserves' not in SOURCE['tactical'])
check('cancelled combat continues to roll back the committed airport sortie',
      'CarrierDeployment.Finish(__instance, true)' in SOURCE['patches'] and 'if (cancelled) continue;' in SOURCE['backend'])
won = body('deployment', 'internal static bool SuccessfulAirportOnlyRaid(')
check('non-Earth destruction only for real airport attack victory', 'combat.winner != combat.factions[0]' in won and 'combat.loser != combat.hab.faction' in won and 'a.Launched && a.Ship == r.asset.ref_ship && a.Batch.StationModule != null' in won)
check('dead or fled attackers cannot trigger airport-only victory', 'r.outcome != SingleAssetCombatOutcome.Destroyed && !r.fled' in won)
check('ordinary surviving warships retain native station outcome', 'survivors.All(r => r.asset.ref_ship.hull.simpleHull || AircraftIdentity.Tier(r.asset.ref_ship.hull) > 0)' in won)
outcome = SOURCE['outcome']
check('winner hook limited to accepted strategy settlement', '[HarmonyPatch(typeof(TISpaceCombatState), "EndCombatForStrategyGame")]' in outcome and '[HarmonyPatch(typeof(TISpaceCombatState), "SetWinnerAndLoser")]' not in outcome)
check('original winner computed before airport outcome predicate', outcome.index('combat.SetWinnerAndLoser();') < outcome.index('CarrierDeployment.SuccessfulAirportOnlyRaid(combat)'))
check('both native replacements require one exact anchor', 'if (count != 1) throw' in outcome and 'if (count != 1) throw' in SOURCE['debris'])
check('both native replacements preserve exception blocks and labels', all('instruction.labels' in SOURCE[k] and 'instruction.blocks' in SOURCE[k] for k in ('outcome', 'debris')))
check('only mod aircraft override native debris increment', 'AircraftIdentity.Tier(ship.hull) > 0' in SOURCE['debris'] and 'else orbit.DestroyedAssetsChange(change)' in SOURCE['debris'])
check('airport recovery settles within inventory transaction', 'StationHangars.SettleSortie(state,' in SOURCE['backend'])

out = ROOT / 'work/airport-start-fix-0102/raid-source-audit.json'
result = dict(scope=__doc__.strip(), passed=sum(c['passed'] for c in checks), total=len(checks), checks=checks,
              sources={v: hashlib.sha256((ROOT / v).read_bytes()).hexdigest() for v in FILES.values()})
out.parent.mkdir(parents=True, exist_ok=True)
out.write_text(json.dumps(result, indent=2, ensure_ascii=False), encoding='utf-8')
print(f"{result['passed']}/{result['total']} airport raid source checks passed; {out}")
for c in checks:
    if not c['passed']:
        print('FAILED: ' + c['name'])
raise SystemExit(0 if result['passed'] == result['total'] else 1)
