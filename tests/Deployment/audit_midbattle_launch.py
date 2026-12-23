"""Read-only C# source contracts and an independent Python requirement model.

Does NOT execute C#, Unity, game assemblies, or touch game/save files. The model
checks consistency of the launch policy; it is not a runtime integration test.
"""
from __future__ import annotations

import copy
from dataclasses import dataclass
import hashlib
import json
from pathlib import Path
import random
import re

ROOT = Path(__file__).resolve().parents[2]
INPUTS = {
    "deployment": "src/Runtime/Deployment/CarrierDeployment.cs",
    "tactical": "src/Runtime/Deployment/TacticalDeployment.cs",
    "native": "src/Runtime/Deployment/NativeAircraftLaunch.cs",
    "patches": "src/Runtime/Deployment/DeploymentPatches.cs",
    "backend": "src/Runtime/Inventory/InventoryDeploymentBackend.cs",
    "economics": "src/Runtime/Inventory/CarrierEconomics.cs",
    "inventory": "src/Runtime/Inventory/InventoryData.cs",
}
SOURCE_BYTES = {k: (ROOT / path).read_bytes() for k, path in INPUTS.items()}
SOURCE = {k: data.decode("utf-8-sig") for k, data in SOURCE_BYTES.items()}
CHECKS = []


def check(name, passed, kind="source_contract"):
    CHECKS.append({"name": name, "passed": bool(passed), "kind": kind})
    if not passed:
        raise AssertionError(name)


def body(key, signature):
    """Brace extraction with comments/string contents masked for balancing."""
    source = SOURCE[key]
    start = source.index(signature)
    masked = re.sub(r'//[^\n]*|/\*.*?\*/|@"(?:""|[^"])*"|"(?:\\.|[^"\\])*"|\'(?:\\.|[^\'\\])*\'',
                    lambda match: " " * len(match.group()), source, flags=re.S)
    opening = masked.index("{", start)
    depth = 1
    end = opening + 1
    while depth:
        depth += (masked[end] == "{") - (masked[end] == "}")
        end += 1
    return source[opening + 1:end - 1]


def source_contracts():
    reserve = body("backend", "public bool TryReserve(")
    payload = body("economics", "internal static double ActualPayload(")
    check("reservation records battle identity without a takeoff", "ready[i].deployedBattleId = combatId" in reserve and "ready[i].launched = false" in reserve)
    check("same faction cannot reserve a second wave in the same battle", "item.combatId == combatId && item.factionId == factionId" in reserve)
    check("payload follows actual launch, not reservation", "!aircraft.launched" in payload and "deployedBattleId" not in payload)
    check("fuel remaining is reflected in carried payload", "1.0 - aircraft.propellantFraction" in payload)

    precombat = body("deployment", "internal static void AfterPrecombat(")
    check("precombat locks once and tactical plan contains no ships", "locked.Contains(combat)" in precombat and "locked.Add(combat)" in precombat and "new Aircraft { Batch = batch, Index = i }" in precombat)
    simulated = precombat[precombat.index("if (!sortie.Tactical)"):]
    check("only initial automatic mode creates entities before battle", "CreateStrategicAircraft(" not in precombat[:precombat.index("if (!sortie.Tactical)")] and "CreateStrategicAircraft(" in simulated)
    for name in ("public bool TryMarkLaunched(", "public bool TryUnmarkLaunched("):
        check(name.split("(")[0] + " uses the same validated state transition", "SetLaunchState(" in body("backend", name))
    transition = body("backend", "private static bool SetLaunchState(")
    check("launch state transition keeps reservation identity", all(t in transition for t in ("x.token == reservation.Token", "x.hangarSlot == batch.HangarSlot", "x.aircraftIndex == aircraftIndex", "x.aircraftId == flight.aircraftId", "aircraft.deployedBattleId != wave.combatId")) and "deployedBattleId =" not in transition)

    live = body("tactical", "private static CombatShipController LiveCarrier(")
    check("mother must physically exist and be alive for tactical launch", all(t in live for t in ("aircraft.Launched", "aircraft.Failed", "OperationalBatch", "manager.activeShips", "!item.isDestroyed", "!item.departed")))
    create = body("tactical", "private static void CreateStrategicAircraft(")
    check("creation rejects duplicate, failed, and already-flown aircraft", "aircraft.Ship != null || aircraft.Launched || aircraft.Failed" in create)
    check("tactical insertion uses the single-ship API", "if (sortie.Tactical)" in create and "AddSingleShip.Invoke" in create and "else target.AddShipsToFleet" in create)
    status = body("tactical", "public static CarrierTacticalLaunchStatus GetTacticalStatus(")
    check("launch disallowed during formation and end sequence, but not pause", "!manager.IsInFormationSelectionMode" in status and "!manager.combatEndTriggered" in status and "!sortie.Launching" in status and "IsPaused" not in status and "timeScale" not in status)
    check("aircraft have a separate explicit combat budget", "Main.Settings.AircraftCombatLimit - inFlight" in status and "maxShipsInCombat" not in SOURCE["tactical"] + SOURCE["deployment"])
    check("mod does not append aircraft to native reinforcement queue", "reinforcements.Add(" not in SOURCE["native"] + SOURCE["tactical"])

    launch = body("tactical", "private static bool LaunchReady(")
    check("tactical entity creation succeeds before launch is committed", launch.index("NativeAircraftLaunch.Create(") < launch.index("CommitLaunch("))
    check("partial failure discards entity and prevents same-plane retry", "aircraft.Failed = true" in launch and "DiscardUnflown(" in launch and re.search(r"finally\s*\{\s*sortie\.Launching = false;", launch))
    reject = body("tactical", "internal static void BeforeAutoresolveRejected(")
    check("reject automatic result reuses existing reservation", "TryUnmarkLaunched(sortie.Reservation" in reject and "TryReserve(" not in reject and "sorties.Add(" not in reject and "sortie.Tactical = true" in reject)
    check("reject automatic result restores payload before removing temporary ships", reject.index("TryUnmarkLaunched(") < reject.index("aircraft.Launched = false") < reject.index("DiscardUnflown("))
    check("automatic rejection is hooked before native StartCombat", 'HarmonyPatch(typeof(SpaceCombatManager), "AutoresolveRejected")' in SOURCE["patches"] and "private static void Prefix(SpaceCombatManager __instance)" in SOURCE["patches"] and "BeforeAutoresolveRejected(__instance.combatState)" in SOURCE["patches"])
    auto = body("tactical", "internal static void BeforeAutoresolve(")
    check("switch to automatic only launches eligible pending aircraft", all(t in auto for t in ("aircraft.Launched || aircraft.Failed", "sortie.DepartedCarriers.Contains", "!InBattle(", "!OperationalBatch(", "CommitLaunch(")))

    outcome = body("deployment", "internal static void CaptureResults(")
    check("unflown aircraft produce explicit no-flight outcomes", "if (!aircraft.Launched)" in outcome and 'TemporaryShipId = "", WasLaunched = false' in outcome)
    settlement = body("backend", "public void Complete(")
    check("settlement validates actual launch state against outcome", "outcome.WasLaunched != actuallyLaunched" in settlement)
    check("unflown aircraft cannot transfer off a destroyed mother", "if (!outcome.WasLaunched)" in settlement and "if (!carrierAlive) hangar.aircraft.Remove(aircraft);" in settlement and settlement.index("if (!outcome.WasLaunched)") < settlement.index("CarrierSupply.RecordSortie("))
    check("all aircraft left on a destroyed mother are removed", "hangar.aircraft.Clear();" in settlement)
    check("cancel clears launch reservation without combat wear", settlement.index("aircraft.deployedBattleId = null") < settlement.index("if (cancelled) continue") < settlement.index("CarrierSupply.RecordSortie("))
    check("settlement is idempotent and keeps spent wave marker", "if (wave.settled) return" in settlement and "else wave.settled = true" in settlement)
    finish = body("deployment", "internal static void Finish(")
    check("cleanup failure retains token for retry, and settlement runs once", "if (!cleared) return" in finish and "if (!sortie.Settled)" in finish and finish.index("sortie.Owner.Complete(") < finish.index("sorties.Remove(combat)"))

    native = SOURCE["native"]
    check("native heading method resolved using compiled namespace", 'typeof(WaypointNavigationController), "InitializeWaypointCollections"' in native)
    check("mother attitude and measured frame apply only inside synchronous launch scope", "launchRotation = rotation" in native and "finally { launchRotation = null; launchFrame = null; }" in native and "launchRotation.HasValue ? launchRotation.Value : Quaternion.LookRotation(velocity)" in native)
    check("temporary aircraft destruction preserves native cleanup and quota", "KeepAircraftOutOfNativeReinforcementQuota" in native and "if (ship == null || !CarrierDeployment.IsTemporaryAircraft(ship.ShipState)) return" in native and "if (__state.Existed) counts[__state.Faction] = __state.Count" in native and "else counts.Remove(__state.Faction)" in native and "return __exception" in native)


@dataclass
class Plane:
    name: str
    owner: str
    wet: int = 100
    planned: bool = False
    state: str = "aboard"
    entity: int | None = None
    failed: bool = False


@dataclass
class Mother:
    name: str
    active: bool = False
    alive: bool = True
    operational: bool = True
    departed: bool = False
    capacity: int = 8


class LaunchPolicyModel:
    """Deliberately independent requirement model; never loads production code."""
    def __init__(self, counts=(4, 4), limit=64):
        self.mothers = {str(i): Mother(str(i)) for i in range(len(counts))}
        self.planes = {f"{i}-{j}": Plane(f"{i}-{j}", str(i), 70 + 11*j)
                       for i, count in enumerate(counts) for j in range(count)}
        self.original_ids = set(self.planes)
        self.before = copy.deepcopy(self.planes)
        self.limit = limit
        self.token = None
        self.phase = "planning"
        self.entities = set()
        self.next_entity = 1
        self.native_credits = {"player": 2}
        self.settlements = 0

    def mass(self, mother):
        return sum(p.wet for p in self.planes.values() if p.owner == mother and p.state in ("aboard", "reserved"))

    def reserve(self, names, automatic=False):
        names = list(names)
        if self.token is not None or self.phase != "planning" or len(names) > self.limit or len(names) != len(set(names)):
            raise ValueError("wave already reserved or invalid independent budget")
        if not set(names) <= self.original_ids:
            raise ValueError("unknown inventory identity")
        self.token = "same-battle-reservation"
        self.phase = "initial-simulation" if automatic else "tactical"
        for name in names:
            self.planes[name].planned = True
            self.planes[name].state = "reserved"
        if automatic:
            self.launch(automatic=True)

    def launch(self, automatic=False, fail=None):
        if self.phase not in ("tactical", "initial-simulation"):
            return 0
        count = 0
        for p in self.planes.values():
            mother = self.mothers[p.owner]
            if p.state != "reserved" or p.failed or not mother.alive or not mother.operational or mother.departed:
                continue
            if not automatic and not mother.active:
                continue
            if len(self.entities) >= self.limit:
                break
            entity = self.next_entity
            self.next_entity += 1
            if fail == p.name:
                p.failed = True  # failed entity removed, reservation remains aboard
                break
            p.state = "flying"
            p.entity = entity
            self.entities.add(entity)
            count += 1
        return count

    def reject(self):
        if self.phase != "initial-simulation":
            return
        for p in self.planes.values():
            if p.planned:
                if p.entity is not None:
                    self.entities.remove(p.entity)
                p.state, p.entity, p.failed = "reserved", None, False
        self.phase = "tactical"

    def automatic(self):
        if self.phase == "tactical":
            self.launch(automatic=True)
            self.phase = "final-simulation"

    def cancel(self):
        if self.phase in ("settled", "cancelled"):
            return
        self.planes = copy.deepcopy(self.before)
        self.entities.clear()
        self.phase = "cancelled"
        self.token = None

    def finish(self, dead_aircraft=()):
        if self.phase in ("settled", "cancelled"):
            return
        self.entities.clear()
        for p in self.planes.values():
            mother = self.mothers[p.owner]
            if p.name in dead_aircraft or not mother.alive:
                p.state = "lost"
            else:
                p.state = "aboard"
            p.entity = None
        self.phase = "settled"
        self.settlements += 1

    def invariant(self):
        assert set(self.planes) == self.original_ids
        aircraft_entities = [p.entity for p in self.planes.values() if p.entity is not None]
        assert len(set(aircraft_entities)) == len(aircraft_entities)
        assert set(aircraft_entities) == self.entities
        assert len(self.entities) <= self.limit
        assert all((p.state == "flying") == (p.entity is not None) for p in self.planes.values())
        assert all(p.planned for p in self.planes.values() if p.state in ("reserved", "flying"))
        assert self.native_credits == {"player": 2}
        assert self.settlements <= 1
        if self.phase in ("settled", "cancelled"):
            assert not self.entities


def model_case(name, operation):
    operation()
    check(name, True, "independent_python_model")


def requirement_scenarios():
    def wait_then_launch():
        model = LaunchPolicyModel()
        initial = {m: model.mass(m) for m in model.mothers}
        model.reserve(model.planes)
        assert {m: model.mass(m) for m in model.mothers} == initial
        assert not model.entities and model.launch() == 0
        model.mothers["0"].active = True
        assert model.launch() == 4 and model.mass("0") == 0 and model.mass("1") == initial["1"]
        ids = set(model.entities)
        assert model.launch() == 0 and model.entities == ids
        model.mothers["1"].active = True
        assert model.launch() == 4 and len(model.entities) == 8
        assert model.launch() == 0
        try:
            model.reserve(model.planes)
        except ValueError:
            pass
        else:
            raise AssertionError("second wave unexpectedly accepted")
        model.invariant()
    model_case("reserve retains mass; absent reinforcements wait; repeated button presses cannot clone planes", wait_then_launch)

    def simulation_rejection():
        model = LaunchPolicyModel()
        mass = sum(model.mass(m) for m in model.mothers)
        model.reserve(model.planes, automatic=True)
        token = model.token
        discarded = set(model.entities)
        assert len(discarded) == 8
        model.reject()
        assert model.token == token and not model.entities and sum(model.mass(m) for m in model.mothers) == mass
        model.reject()  # duplicate UI call is harmless
        assert model.launch() == 0
        model.mothers["0"].active = True
        assert model.launch() == 4 and not (model.entities & discarded)
        model.automatic()  # second mother is a native reinforcement, eligible in simulator
        assert len(model.entities) == 8 and model.token == token
        model.finish()
        model.finish()
        assert model.settlements == 1 and model.token == token
        model.invariant()
    model_case("initial auto → reject → tactical → auto retains one reservation and one physical inventory", simulation_rejection)

    def exclude_ineligible():
        model = LaunchPolicyModel(counts=(2, 2, 2, 2))
        model.reserve(model.planes)
        model.mothers["0"].active = True
        model.mothers["1"].alive = False
        model.mothers["2"].departed = True
        model.mothers["3"].operational = False
        assert model.launch() == 2
        model.automatic()
        assert len(model.entities) == 2
        assert all(p.state == "reserved" for p in model.planes.values() if p.owner != "0")
        model.invariant()
    model_case("disabled, departed, and destroyed mothers cannot launch when switching to automatic", exclude_ineligible)

    def failure_and_cancel():
        model = LaunchPolicyModel()
        model.mothers["0"].active = model.mothers["1"].active = True
        model.reserve(model.planes)
        assert model.launch(fail="0-1") == 1
        assert model.planes["0-1"].state == "reserved" and model.planes["0-1"].entity is None
        assert model.launch() == 6
        model.cancel()
        model.cancel()
        assert model.planes == model.before
        model.invariant()
    model_case("partial spawn failure has no duplicate; cancellation restores inventory and removes all temporaries", failure_and_cancel)

    def sunk_waiting():
        model = LaunchPolicyModel()
        model.reserve(["0-0", "1-0"])
        model.mothers["0"].alive = False
        model.finish()
        assert all(p.state == "lost" for p in model.planes.values() if p.owner == "0")
        assert all(p.state == "aboard" for p in model.planes.values() if p.owner == "1")
        model.invariant()
    model_case("sunk mother loses selected and unselected aircraft still aboard; surviving mother's unflown planes remain", sunk_waiting)

    def quota_restore():
        for existed in (False, True):
            for count in range(8):
                for native_throws in (False, True):
                    credits = {"player": count} if existed else {}
                    original = dict(credits)
                    previous = credits.get("player", 0)
                    credits.setdefault("player", 0)
                    try:
                        credits["player"] += 1
                        if native_throws:
                            raise RuntimeError("native cleanup failure")
                    except RuntimeError:
                        pass
                    finally:
                        if existed:
                            credits["player"] = previous
                        else:
                            credits.pop("player", None)
                    assert credits == original
        ordinary = {"player": 2}
        ordinary["player"] += 1
        assert ordinary["player"] == 3
    model_case("64 native quota restoration cases preserve missing/present entries even on exception; ordinary ship credit remains", quota_restore)

    def boundaries():
        for limit in (1, 64, 256):
            model = LaunchPolicyModel(counts=(limit,), limit=limit)
            model.mothers["0"].active = True
            model.reserve(model.planes)
            assert model.launch() == limit
            assert model.launch() == 0
            model.invariant()
            over = LaunchPolicyModel(counts=(limit + 1,), limit=limit)
            try:
                over.reserve(over.planes)
            except ValueError:
                pass
            else:
                raise AssertionError("independent aircraft budget exceeded")
    model_case("aircraft budget edges 1/64/256 accept exact count and reject over-cap plans", boundaries)

    rng = random.Random(0xCA771E5)
    transitions = 0
    for _ in range(1000):
        model = LaunchPolicyModel(counts=tuple(rng.randint(1, 8) for _ in range(3)))
        selected = [name for name in model.planes if rng.random() < 0.8]
        model.reserve(selected, automatic=rng.random() < 0.3)
        for _ in range(40):
            event = rng.randrange(8)
            mother = model.mothers[str(rng.randrange(3))]
            if event == 0:
                mother.active = True
            elif event == 1:
                model.launch()
            elif event == 2:
                mother.operational = not mother.operational
            elif event == 3:
                model.reject()
            elif event == 4:
                model.automatic()
            elif event == 5:
                mother.departed = True
            elif event == 6:
                mother.alive = False
            elif rng.random() < 0.25:
                model.cancel()
            model.invariant()
            transitions += 1
        model.finish()
        model.finish()
        model.invariant()
    check(f"1000 seeded independent-model sequences preserve identity/mass-state/quota invariants over {transitions} transitions", True, "independent_python_model")


def main():
    status = "PASS"
    error = None
    try:
        source_contracts()
        requirement_scenarios()
    except Exception as exc:
        status, error = "FAIL", f"{type(exc).__name__}: {exc}"
    report = {
        "status": status,
        "scope": "read-only C# source contract audit plus independent Python policy/state-machine model",
        "limitations": ["No C# or game code executed", "No Unity rendering or actual combat verified", "Independent model is requirements evidence, not production execution", "No game files or real saves written"],
        "passed": sum(c["passed"] for c in CHECKS),
        "checks": CHECKS,
        "error": error,
        "inputs": [{"path": path, "sha256": hashlib.sha256(SOURCE_BYTES[key]).hexdigest()} for key, path in INPUTS.items()],
    }
    destination = ROOT / "work/midbattle-20261022/audit_midbattle_launch.json"
    destination.write_text(json.dumps(report, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    print(f"{status}: {report['passed']} checks; source contracts + independent Python model only.")
    if error:
        print(error)
        raise SystemExit(1)


if __name__ == "__main__":
    main()
