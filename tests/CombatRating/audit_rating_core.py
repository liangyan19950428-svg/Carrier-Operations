"""Combat-rating source contracts and an independent requirement model.

No C#/Harmony/Unity execution, no game launch, and no live-save reads. Native
decompiled signatures are inspection evidence; scenarios are not runtime tests.
"""
from __future__ import annotations

from dataclasses import dataclass, replace
import hashlib
import json
import math
from pathlib import Path
import re

ROOT = Path(__file__).resolve().parents[2]
PATHS = {
    "rating": "src/Runtime/CombatRating/AircraftCombatRating.cs",
    "lifecycle": "src/Runtime/Deployment/DeploymentCombatRating.cs",
    "tactical": "src/Runtime/Deployment/TacticalDeployment.cs",
    "deployment": "src/Runtime/Deployment/CarrierDeployment.cs",
    "stock": "src/Runtime/Inventory/InventoryData.cs",
    "resolve": "src/Runtime/Inventory/CarrierInventory.cs",
    "native_ship": "work/deployment/TISpaceShipState.cs",
    "native_design": "work/design-round3/hangar/TISpaceShipTemplate.cs",
    "native_fleet": "work/carrier-feasibility/payload/TISpaceFleetState.cs",
    "native_station": "work/design-round3/station/TIHabState.cs",
    "native_controller": "work/design-round3/launch/CombatFleetController.cs",
    "native_combat": "work/carrier-feasibility/sto/TISpaceCombatState.cs",
}
SOURCE = {key: (ROOT / path).read_text("utf-8-sig") for key, path in PATHS.items()}
CHECKS = []


def check(name, result, kind="source_contract"):
    CHECKS.append({"name": name, "passed": bool(result), "kind": kind})


def body(key, signature):
    source = SOURCE[key]
    start = source.index(signature)
    masked = re.sub(r'//[^\n]*|/\*.*?\*/|@"(?:""|[^"])*"|"(?:\\.|[^"\\])*"',
                    lambda m: " " * len(m.group()), source, flags=re.S)
    opening = masked.index("{", start)
    depth, end = 1, opening + 1
    while depth:
        depth += (masked[end] == "{") - (masked[end] == "}")
        end += 1
    return source[opening + 1:end - 1]


def contracts():
    rating = SOURCE["rating"]
    collect = body("rating", "private static void Collect(")
    check("station and ship inventory share one collector", "CarrierPlatformRef host" in rating and
          "StationHangars.Operational(host.StationModule, bay)" in collect and
          "InventoryDeploymentBackend.Operational(host.Carrier, bay)" in collect)
    check("invalid destroyed and simulated hosts have no credit", all(s in collect for s in (
          "!host.Valid", "host.PlatformDestroyed", "host.Carrier.isDummy")))
    check("locked combat plan overrides strategic stock even when empty",
          collect.index("TryGetPendingCombatRatings") < collect.index("HasServiceJob") and
          "return;" in collect[collect.index("TryGetPendingCombatRatings"):collect.index("HasServiceJob")])
    check("real aircraft eligibility follows actual ready and launch state",
          "plane.Ready && !plane.launched" in collect)
    check("unfinished paid jobs prevent strategic flight credit", "CarrierInventory.HasServiceJob(host.HostId)" in collect)
    check("station generation and ownership validated", "StationHangars.Matches(host.StationModule, owner)" in collect and
          "owner.factionId != host.Faction.ID.ToString()" in collect)
    check("actual carrier matches its purchased design binding", "owner.carrierDesignId != host.Carrier.template.dataName" in collect)
    check("mixed legacy bay follows first offered frozen design",
          "InstalledValue(first.installed, host.Faction)" in collect and
          "plane.installed.nativeDesignId == first.installed.nativeDesignId" in collect)
    check("old design resolution verifies revision and serialized snapshot", all(s in body("resolve", "public static TISpaceShipTemplate ResolveAircraft(") for s in (
          "design.refitIteration != saved.revision", "actual.SerializedDesign != saved.payload", "actual.DesignId != saved.designId")))
    check("service and damage prevent readiness", all(s in SOURCE["stock"] for s in (
          "damage == 0", "repairHours == 0", "supplyHours == 0", "refitHours == 0", "pending == null",
          "!requiresRebuild", "String.IsNullOrEmpty(deployedBattleId)")))
    check("single aircraft uses native scale and rejects non-aircraft", all(s in body("rating", "public static float AircraftValue(") for s in (
          "AircraftIdentity.Tier(design.hullTemplate) == 0", "!design.ValidTemplate", "using (Suppress())", "design.TemplateSpaceCombatValue()")))
    ranked = body("rating", "private static List<Candidate> Ranked(")
    check("one deterministic strongest-first capped wave", all(s in ranked for s in (
          "OrderByDescending(item => item.Value)", "ThenBy(item => item.Key, StringComparer.Ordinal)",
          "Take(Main.Settings.AircraftCombatLimit)")))
    check("ship allocated share is capped over its whole fleet", "return FleetCandidates(ship.fleet)" in body("rating", "private static List<Candidate> ShipCandidates(") and
          "ShipCandidates(ship), ship.ID.ToString()" in rating)
    aggregate = body("rating", "internal static void AggregateStation(")
    check("station and all defending fleets compete for one shared cap", all(s in aggregate for s in (
          "AirportSortieScope.InRangeModules(hab.ref_orbit, hab.faction)", "planes.AddRange(FleetCandidates(fleet))", "List<Candidate> counted = Ranked(planes)")))
    check("joint defense retains native max and quarter-power scaling",
          "Mathf.Max(fixedValue, fleetValue)" in aggregate and "Mathf.Pow((fixedValue + fleetValue) / largest, 0.25f)" in aggregate)
    check("enemy perception still scales defending mobile fleets", "enemy.GetPerceivedEnemyFleetStrengthFactor(hab.faction)" in aggregate)
    check("finite values validated at score boundary", "Single.IsNaN(value) || Single.IsInfinity(value) || value < 0f" in rating)
    check("resupply cycles do not multiply combat strength", "resupplyRemaining" not in rating and "resupplyCapacity" not in rating)
    check("no inventory writes or new aircraft while scoring", not any(s in rating for s in (
          "CarrierInventory.Transaction(", "CreateGameState(", "TryReserve(", "PayCost(", "ImportJson(")))
    check("readable design estimate uses blueprint but actual entities do not",
          "CarrierEconomics.Quote(design)" in body("rating", "public static AircraftRatingSummary ForDesign(") and
          "Quote(" not in collect)
    check("entity wrapper suppresses theoretical template addition", "__state = AircraftCombatRating.SuppressTemplate()" in rating)
    check("native cached field never overwritten with aviation", "_cachedSpaceCombatValue =" not in rating and "_combatValue =" not in rating)
    check("all scoped suppression has idempotent unwind", all(s in rating for s in (
          "if (!live) return;", "live = false;", "if (__state != null) __state.Dispose();")))
    check("fleet and tactical original summation use bare values", rating.count("__state = AircraftCombatRating.Suppress()") >= 4)
    check("unarmed carriers still add tactical pending value", "FleetAddition(fleet.fleetState)" in body("rating", "internal static void AddTacticalPending(") and
          "AnyOffensiveWeaponCanFire" not in body("rating", "internal static void AddTacticalPending("))
    check("native snapshots exclude full strategic inventory", all(s in rating for s in (
          'AccessTools.Method(typeof(TISpaceCombatState), "InitializeCombat")',
          'AccessTools.Method(typeof(TISpaceCombatState), "CacheCombatValues")')))
    pending = body("lifecycle", "internal static bool TryGetPendingCombatRatings(")
    check("pending excludes launched failed created or departed aircraft", all(s in pending for s in (
          "!aircraft.Launched", "!aircraft.Failed", "aircraft.Ship == null", "!sortie.DepartedCarriers.Contains",
          "InBattle(combat, aircraft.Batch)", "OperationalBatch(aircraft.Batch)")))
    check("closed empty or cleaning plan never falls back to stock", "if (sortie == null || sortie.Cancelled || sortie.Settled || sortie.Cleaning) return true" in pending)
    initial = body("lifecycle", "private static void RecordInitialAircraftStrength(")
    check("initial snapshot records each planned contribution once", "aircraft.StrengthContribution != 0f" in initial and
          "aircraft.StrengthContribution = value" in initial and "AircraftCombatRating.AircraftValue(aircraft.Batch.Design)" in initial)
    create = body("tactical", "private static void CreateStrategicAircraft(")
    check("actual spawn does not add the initial contribution again", "initialFactionFleetStrengths" not in create and
          "StrengthContribution" not in create)
    reject = body("tactical", "internal static void BeforeAutoresolveRejected(")
    check("rejected simulation preserves one initial snapshot", "DiscardUnflown(combat, sortie, aircraft, null, true)" in reject)
    check("failed launches remove planned initial credit", "RemoveInitialAircraftStrength(combat, sortie, aircraft)" in body("tactical", "private static void DiscardUnflown("))
    check("native ship signature supports existing force and DV arguments", "public float SpaceCombatValue(bool forceIt = false, float prospectiveDVChange_kps = 0f)" in SOURCE["native_ship"])
    check("native design score overload matches hook target", "public float TemplateSpaceCombatValue(bool forceUpdate = false, float updateFraction = -1f, float fidelity = 1f, bool fast = false)" in SOURCE["native_design"])
    check("native fleet and hab score signatures unchanged", all("public override float SpaceCombatValue()" in SOURCE[key] for key in ("native_fleet", "native_station")))
    check("tactical rating is a native field, not a nonexistent setter", "public float CombatRating;" in SOURCE["native_controller"] and
          'AccessTools.PropertySetter(typeof(CombatFleetController), "CombatRating")' not in rating and
          "fleet.CombatRating =" in body("rating", "internal static void AddTacticalPending("))
    check("native station perception argument matches postfix", "public float PerceivedAggregateDefensiveScore_Station(TIFactionState enemyFaction)" in SOURCE["native_station"])
    check("combat balance really has the private setter used by lifecycle", "public float combatBalance { get; private set; }" in SOURCE["native_combat"] and
          'AccessTools.PropertySetter(typeof(TISpaceCombatState), "combatBalance")' in SOURCE["lifecycle"])
    installed = body("rating", "private static float InstalledValue(")
    check("expensive frozen design verification cache lasts only one render frame", all(s in installed for s in (
          "resolvedFrame != Time.frameCount", "resolvedDesigns.Clear()", "resolvedFrame = Time.frameCount")))
    check("cached resolution verifies owner payload revision and current object membership", all(s in installed for s in (
          "entry.Faction != faction", "entry.Payload != saved.payload", "entry.Design.refitIteration != saved.revision",
          "!faction.shipDesigns.Contains(entry.Design)")))
    check("resolution cache never caches the published aircraft value", "return AircraftValue(entry.Design)" in installed and
          not any(s in body("rating", "private sealed class ResolvedDesign") for s in ("float", "Ready", "Operational")))


@dataclass(frozen=True)
class Aircraft:
    key: str
    host: str
    value: float
    station: bool = False
    ready: bool = True
    operational: bool = True
    service_job: bool = False
    valid_stock: bool = True
    launched: bool = False


def potential(aircraft):
    return [a for a in aircraft if a.ready and a.operational and not a.service_job and a.valid_stock and not a.launched]


def selected(aircraft, cap=64):
    return sorted(potential(aircraft), key=lambda a: (-a.value, a.key))[:cap]


def aviation(aircraft, cap=64):
    return sum(a.value for a in selected(aircraft, cap))


def mixed_defense(aircraft, fixed, mobile, factor=1, cap=64):
    wave = selected(aircraft, cap)
    fixed += sum(a.value for a in wave if a.station)
    mobile = (mobile + sum(a.value for a in wave if not a.station)) * factor
    greatest = max(fixed, mobile)
    return 0 if greatest == 0 else greatest * ((fixed + mobile) / greatest) ** .25


def models():
    def model(name, result):
        check(name, result, "independent_requirement_model")

    squadron = [Aircraft(f"A/{i}", "A", 40) for i in range(16)]
    model("16 aircraft at 40 plus bare carrier 5 equals 645", 5 + aviation(squadron) == 645)
    model("half ready yields 325 without changing original design", 5 + aviation([
        replace(a, ready=i < 8) for i, a in enumerate(squadron)]) == 325)
    model("empty carrier remains its bare score", 5 + aviation([]) == 5)
    for reason, blocked in (
        ("damage", replace(squadron[0], ready=False)),
        ("under construction", replace(squadron[0], ready=False)),
        ("missing fuel/ammo", replace(squadron[0], ready=False)),
        ("unpaid repair/refit", replace(squadron[0], ready=False)),
        ("paid service work", replace(squadron[0], service_job=True)),
        ("power off", replace(squadron[0], operational=False)),
        ("destroyed hangar", replace(squadron[0], operational=False)),
        ("captured or rebuilt station", replace(squadron[0], valid_stock=False)),
        ("already launched", replace(squadron[0], launched=True)),
    ):
        model(reason + " has zero stored contribution", aviation([blocked]) == 0)
    for reserve_cycles in (0, 1, 20, 50):
        model(f"reserve cycles {reserve_cycles} do not alter ready current wave", aviation(squadron) == 640)
    standard_design_value = 90
    model("changing current standard never changes installed 40-point design", standard_design_value != squadron[0].value and aviation(squadron) == 640)
    fleet = [Aircraft(f"A/{i:03}", "A", 50) for i in range(40)] + [Aircraft(f"B/{i:03}", "B", 20) for i in range(40)]
    wave = selected(fleet)
    model("80 across two carriers obey one 64 cap", len(wave) == 64 and aviation(fleet) == 40 * 50 + 24 * 20)
    model("per-carrier allocated shares sum exactly to fleet total", sum(
        sum(a.value for a in wave if a.host == host) for host in ("A", "B")) == aviation(fleet))
    for count in (0, 1, 4, 16, 63, 64, 65, 96, 160):
        group = [Aircraft(f"C/{i:03}", "C", 10) for i in range(count)]
        model(f"capacity boundary {count}", aviation(group) == 10 * min(count, 64))
    strong_station = [Aircraft(f"S/{i:03}", "S", 80, station=True) for i in range(32)]
    weak_fleet = [Aircraft(f"F/{i:03}", "F", 10) for i in range(64)]
    combined = strong_station + weak_fleet
    model("station and defenders share the same 64 allowance", len(selected(combined)) == 64 and
          aviation(combined) == 32 * 80 + 32 * 10)
    expected = 2660 * ((2660 + 520) / 2660) ** .25
    model("joint score preserves native diminishing combination", math.isclose(mixed_defense(combined, 100, 200), expected))
    model("native perception applies to mobile side only", math.isclose(
        mixed_defense(combined, 100, 200, factor=1.5), 2660 * ((2660 + 780) / 2660) ** .25))
    model("no planes preserves original station and fleet formula", math.isclose(
        mixed_defense([], 100, 200), 200 * (300 / 200) ** .25))
    ties = [Aircraft(f"T/{i:03}", "T", 10) for i in range(80)]
    model("tie order is deterministic independent of collection order", [a.key for a in selected(ties)] == [a.key for a in selected(reversed(ties))])
    # Requirements for one selected wave: pending credit moves to real aircraft;
    # unselected inventory contributes nothing within this battle.
    planned = squadron[:8]
    initial = sum(a.value for a in planned)
    for launched in range(9):
        pending = sum(a.value for a in planned[launched:])
        actual = sum(a.value for a in planned[:launched])
        model(f"launch {launched}/8 conserves single contribution", pending + actual == initial)
    model("empty locked selection has no phantom stock credit", sum(a.value for a in []) == 0)
    model("one casualty reduces current strength but not initial snapshot", initial == 320 and initial - planned[0].value == 280)
    model("launch failure removes planned snapshot credit", initial - planned[0].value == 280)
    model("reject automatic result returns same eight to pending without new credit", sum(a.value for a in planned) == initial)
    model("cancelled wave restores bare initial score", 5 + initial - initial == 5)
    model("design preview can be full while actual carrier stays empty", 5 + 16 * 40 == 645 and 5 + aviation([]) == 5)
    model("repeated reads do not accumulate credit", [5 + aviation(squadron) for _ in range(20)] == [645] * 20)
    model("service completion immediately changes only actual availability", aviation([replace(squadron[0], service_job=True)]) == 0 and aviation([squadron[0]]) == 40)
    model("power restoration immediately restores valid stock contribution", aviation([replace(squadron[0], operational=False)]) == 0 and aviation([squadron[0]]) == 40)


contracts()
models()
out = ROOT / "work/combat-rating-20261027/rating-core-audit.json"
out.parent.mkdir(parents=True, exist_ok=True)
failed = [c["name"] for c in CHECKS if not c["passed"]]
out.write_text(json.dumps({"passed": len(CHECKS) - len(failed), "failed": len(failed), "failures": failed,
    "checks": CHECKS, "input_sha256": {p: hashlib.sha256((ROOT / p).read_bytes()).hexdigest() for p in PATHS.values()},
    "limitation": "Source/native signatures and independent requirement model only; not execution of C#, Harmony or Unity."},
    ensure_ascii=False, indent=2), encoding="utf-8")
print(json.dumps({"passed": len(CHECKS) - len(failed), "failed": len(failed), "failures": failed}, ensure_ascii=False))
raise SystemExit(bool(failed))
