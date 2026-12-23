"""Source contracts and independent aviation-rating lifecycle requirements.

Does not execute the mod, game or Unity, and never reads/writes campaign saves.
The Python model is deliberately independent of native combat implementation.
"""
from dataclasses import dataclass
from pathlib import Path
import hashlib
import json
import re

ROOT = Path(__file__).resolve().parents[2]
PATHS = {
    "rating": "src/Runtime/Deployment/DeploymentCombatRating.cs",
    "deployment": "src/Runtime/Deployment/CarrierDeployment.cs",
    "tactical": "src/Runtime/Deployment/TacticalDeployment.cs",
    "native": "work/carrier-feasibility/sto/TISpaceCombatState.cs",
}
SOURCE = {key: (ROOT / path).read_text(encoding="utf-8-sig") for key, path in PATHS.items()}
CHECKS = []


def check(name, passed, kind="source_contract"):
    CHECKS.append({"name": name, "passed": bool(passed), "kind": kind})


def body(key, signature):
    source = SOURCE[key]
    masked = re.sub(r'//[^\n]*|/\*.*?\*/|"(?:\\.|[^"\\])*"', lambda m: " " * len(m.group()), source, flags=re.S)
    start = masked.index("{", source.index(signature))
    end, depth = start + 1, 1
    while depth:
        depth += (masked[end] == "{") - (masked[end] == "}")
        end += 1
    return source[start:end]


def contracts():
    pending = body("rating", "internal static bool TryGetPendingCombatRatings(")
    check("locked selection, including zero-wave, defines battle authority", "foreach (TISpaceCombatState combat in locked)" in pending and "sortie == null" in pending and "return true" in pending)
    check("invalid historical combat references cannot suppress future strategic ratings", "if (!TIGameState.Valid(combat)) continue" in pending)
    check("both carrier and station ownership contexts are recognized", "r.Participants.Contains(host.Carrier)" in pending and "AirportSortieScope.CanSupport(combat, host.StationModule, host.Faction)" in pending)
    check("stopped or settling sortie has no pending force", "sortie.Cancelled || sortie.Settled || sortie.Cleaning" in pending)
    check("an unpublished ship entity already excludes pending credit", "!aircraft.Launched && !aircraft.Failed && aircraft.Ship == null" in pending)
    check("departed or inoperable hosts cannot retain ghost threat", "sortie.DepartedCarriers.Contains" in pending and "InBattle(combat, aircraft.Batch) && OperationalBatch(aircraft.Batch)" in pending)
    check("returned batches are copies with remaining counts", "batches.Add(new CarrierLaunchBatch" in pending and "Count = group.Count()" in pending and "Design = source.Design" in pending)
    precombat = body("deployment", "internal static void AfterPrecombat(")
    check("initial aviation strength recorded after complete reservation before entities", precombat.index("sortie.Aircraft.Add(new Aircraft") < precombat.index("RecordInitialAircraftStrength(combat, sortie)") < precombat.index("CreateStrategicAircraft("))
    initial = body("rating", "private static void RecordInitialAircraftStrength(")
    check("frozen aircraft design, not standard design, sets initial score", "AircraftCombatRating.AircraftValue(aircraft.Batch.Design)" in initial)
    check("station and ship planes counted against frozen owner faction", "TIFactionState faction = aircraft.Batch.Faction" in initial and "initialHabStrength" not in initial)
    check("score add is guarded and tracked for cancellation", "aircraft.StrengthContribution != 0f" in initial and "sortie.AddedStrength[faction] = previous + value" in initial)
    check("invalid native scores excluded", "Single.IsNaN(value) || Single.IsInfinity(value) || value <= 0f" in initial)
    creation = body("tactical", "private static void CreateStrategicAircraft(")
    check("entity creation never changes historical initial score", "initialFactionFleetStrengths" not in creation and "StrengthContribution" not in creation)
    reject = body("tactical", "internal static void BeforeAutoresolveRejected(")
    check("auto rejection removes simulator entities but preserves initial wave score", "DiscardUnflown(combat, sortie, aircraft, null, true)" in reject and "RecordInitialAircraftStrength" not in reject)
    discard = body("tactical", "private static void DiscardUnflown(")
    check("failed creation loses initial credit even if no entity was allocated", discard.index("RemoveInitialAircraftStrength") < discard.index("if (ship == null) return"))
    remove = body("rating", "private static void RemoveInitialAircraftStrength(")
    check("failed contribution removed at most once", "if (value == 0f) return" in remove and "aircraft.StrengthContribution = 0f" in remove)
    check("failed contribution removes pending cancellation debit too", "sortie.AddedStrength[faction] -= value" in remove)
    finish = body("deployment", "internal static void Finish(")
    check("zero-wave cleanup releases locked battle context", "{ locked.Remove(combat); messages.Remove(combat); return; }" in finish)
    check("normal settlement preserves starting wave history", "DiscardUnflown(" not in finish and "if (sortie.Cancelled)" in finish)
    check("cancel subtracts remaining added wave score once", "if (sortie.Cancelled)" in finish and "initialFactionFleetStrengths[entry.Key] -= entry.Value" in finish and "sortie.AddedStrength.Clear()" in finish)
    balance = body("rating", "private static void RefreshInitialCombatBalance(")
    check("historical balance attributes station fixed guns to its owner", "combat.hab.faction == combat.factions[0]" in balance and "first += combat.initialHabStrength" in balance and "second += combat.initialHabStrength" in balance)
    check("balance retains native zero-denominator convention", "total == 0f ? 10f : first / total" in balance and "num2 == 0f) ? 10f" in SOURCE["native"])
    check("balance recalculated when initial plan grows shrinks or cancels", "RefreshInitialCombatBalance(combat)" in initial and "RefreshInitialCombatBalance(combat)" in remove and "RefreshInitialCombatBalance(combat)" in finish)
    check("native balance setter validated before mod activation", "ValidateCombatRatingApi();" in SOURCE["tactical"] and 'PropertySetter(typeof(TISpaceCombatState), "combatBalance")' in SOURCE["rating"])
    check("native learning really uses starting fleet and habitat values", "initialFactionFleetStrengths[faction]" in SOURCE["native"] and "num += initialHabStrength" in SOURCE["native"])


@dataclass
class Plane:
    value: float
    host: str
    selected: bool = True
    entity: bool = False
    launched: bool = False
    failed: bool = False
    active: bool = True
    alive: bool = True
    contribution: float = 0


class Battle:
    def __init__(self, planes, baseline=100):
        self.planes = planes
        self.baseline = baseline
        self.initial = baseline
        self.added = 0
        self.locked = False
        self.cancelled = False

    def lock(self):
        if self.locked:
            return
        self.locked = True
        for p in self.planes:
            if p.selected:
                p.contribution = p.value
                self.initial += p.value
                self.added += p.value

    def pending(self, host):
        return sum(p.value for p in self.planes if self.locked and not self.cancelled and p.host == host and p.selected and p.active and not p.failed and not p.entity and not p.launched)

    def current(self):
        return sum(self.pending(host) for host in {p.host for p in self.planes}) + sum(p.value for p in self.planes if p.entity and p.alive)

    def reject(self):
        for p in self.planes:
            p.entity = p.launched = False

    def fail(self, p):
        p.failed = True
        p.entity = False
        self.initial -= p.contribution
        self.added -= p.contribution
        p.contribution = 0

    def cancel(self):
        self.cancelled = True
        self.initial -= self.added
        self.added = 0
        for p in self.planes:
            p.entity = False


def scenarios():
    def scenario(name, value):
        check(name, value, "independent_model")

    battle = Battle([Plane(40, "carrier"), Plane(40, "carrier"), Plane(60, "station"), Plane(1000, "station", selected=False)])
    battle.lock()
    scenario("unselected station inventory does not enter locked battle", battle.pending("station") == 60 and battle.initial == 240)
    scenario("mixed wave pending starts once", battle.current() == 140)
    battle.lock()
    scenario("repeated locking cannot increase initial score", battle.initial == 240)
    for p in battle.planes[:3]:
        p.entity = True
        scenario(f"entity exists before launch commit, {p.host} has no double credit", battle.current() == 140)
        p.launched = True
    scenario("all launched transfers all pending credit", battle.pending("carrier") == 0 and battle.pending("station") == 0 and battle.current() == 140)
    scenario("actual launch never changes historical strength", battle.initial == 240)
    battle.reject()
    scenario("rejected auto restores same pending threat and initial score", battle.current() == 140 and battle.initial == 240)
    for p in battle.planes[:3]:
        p.entity = p.launched = True
    scenario("second creation after reject never doubles starting score", battle.current() == 140 and battle.initial == 240)
    battle.planes[0].alive = False
    scenario("death removes current value but preserves actual starting score", battle.current() == 100 and battle.initial == 240)
    battle.cancel()
    scenario("cancel restores original initial baseline", battle.initial == 100 and battle.current() == 0)
    battle.cancel()
    scenario("repeated cancel cannot debit twice", battle.initial == 100)
    failure = Battle([Plane(25, "carrier"), Plane(35, "station")])
    failure.lock()
    failure.fail(failure.planes[0])
    scenario("allocation failure before entity removes initial and current credit", failure.initial == 135 and failure.current() == 35)
    failure.fail(failure.planes[0])
    scenario("repeated failed cleanup is idempotent", failure.initial == 135)
    failure.cancel()
    scenario("failure plus cancellation restores baseline exactly", failure.initial == 100)
    empty = Battle([Plane(200, "carrier", selected=False)])
    empty.lock()
    scenario("zero wave stays zero rather than falling back to full inventory", empty.pending("carrier") == 0 and empty.initial == 100)
    pending_loss = Battle([Plane(80, "station")])
    pending_loss.lock()
    pending_loss.planes[0].active = False
    scenario("destroyed departed or unpowered platform loses pending deterrence", pending_loss.current() == 0)
    scenario("combat loss does not rewrite initial history", pending_loss.initial == 180)
    for station_side in (0, 1):
        scores = [125, 80]
        scores[station_side] += 50
        ratio = scores[0] / sum(scores)
        scenario(f"station fixed value counted once on side {station_side}", 0 < ratio < 1 and sum(scores) == 255)


if __name__ == "__main__":
    contracts()
    scenarios()
    output = ROOT / "work/feedback-20261027/rating-lifecycle-audit.json"
    failed = [c for c in CHECKS if not c["passed"]]
    report = {"passed": len(CHECKS) - len(failed), "failed": len(failed), "checks": CHECKS,
              "inputs": {path: hashlib.sha256((ROOT / path).read_bytes()).hexdigest() for path in PATHS.values()},
              "limitation": "Source contracts and independent model only; no C#/Unity execution."}
    output.parent.mkdir(parents=True, exist_ok=True)
    output.write_text(json.dumps(report, indent=2, ensure_ascii=False), encoding="utf-8")
    print(json.dumps({"passed": report["passed"], "failed": report["failed"], "failures": failed}, ensure_ascii=False))
    raise SystemExit(bool(failed))
