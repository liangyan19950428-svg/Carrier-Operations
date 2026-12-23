"""Source/native contracts plus independent control-handoff state scenarios.

This audit does NOT execute the mod's C# or Unity. Source contracts connect the
reviewed integration points to a small independent ownership protocol model.
The emitted report identifies the exact inputs and this limitation.
"""
from __future__ import annotations

import hashlib
import json
from pathlib import Path
import re
import sys
from datetime import datetime, timezone


ROOT = Path(__file__).resolve().parents[2]
OUT = ROOT / "work" / "aircraft-ai-20261022" / "runtime-audit.json"
INPUTS = {
    "ai": ROOT / "src/Runtime/FlightAI/AircraftFlightAI.cs",
    "input": ROOT / "src/Runtime/FlightAI/AircraftManualInput.cs",
    "weapons": ROOT / "src/Runtime/FlightAI/AircraftWeapons.cs",
    "registry": ROOT / "src/Runtime/CombatAircraftRegistry.cs",
    "planner": ROOT / "src/Core/FlightPlanner.cs",
    "player": ROOT / "work/aircraft-ai-20261022/native/Player.cs",
    "command": ROOT / "work/design-round7/retreat/TIShipCommandTemplate.cs",
    "mode_action": ROOT / "work/aircraft-ai-20261022/native/PavonisInteractive.TerraInvicta.Actions.SetWeaponModeAction.cs",
    "scheduler": ROOT / "work/design-round3/launch/SpaceCombatManager.cs",
}
raw = {key: path.read_bytes() for key, path in INPUTS.items()}
src = {key: value.decode("utf-8-sig") for key, value in raw.items()}
results: list[dict] = []


def check(name, condition, detail=""):
    results.append({"name": name, "passed": bool(condition), "detail": detail})


def block(text, marker):
    """Extract a brace-delimited C# member from a distinctive declaration."""
    start = text.index(marker)
    opening = text.index("{", start)
    depth = 0
    for index in range(opening, len(text)):
        if text[index] == "{":
            depth += 1
        elif text[index] == "}":
            depth -= 1
            if depth == 0:
                return text[opening:index + 1]
    raise ValueError(f"Unclosed source member {marker}")


update = block(src["ai"], "internal static bool Update(")
control = block(src["ai"], "internal static void ControlChanged(")
manual = block(src["ai"], "internal static void PlayerTakesControl(")
register = block(src["registry"], "public static void Register(")
restore = block(src["weapons"], "internal void RestoreForManualControl(")
window = block(src["weapons"], "internal bool SetAttackWindow(")
reject = block(src["weapons"], "internal static bool RejectAcquiredTarget(")

check("dispatch requires explicit deployment identity",
      "CombatAircraftRegistry.TryGetDeployment" in update and "registered != ship) return true" in update)
check("manual flag stops tactical stepping before Step",
      update.index("!ship.ShipState.combatAIControl") < update.index("Step(flight, now)"))
check("registration closes weapons after binding is visible",
      register.index("bindings.Add") < register.index("AircraftFlightAI.ControlChanged"))
check("AI activation closes attack gate synchronously",
      "if (ship.combatAIControl)" in control and "SetAttackWindow(fighter, null, false)" in control)
check("manual-before-first-tick restores unconditionally",
      re.search(r"else\s*\{\s*flight.Enabled = false;\s*flight.Weapons.RestoreForManualControl\(fighter\)", control))
check("nested handoff preserves action ownership scope",
      "bool previousScope = ApplyingOrders" in control and "ApplyingOrders = previousScope" in control)
for name, marker in (
    ("generic command restores prior weapon modes", "internal static class AircraftManualCommandTakesControl"),
    ("weapon action restores before requested native mode executes", "internal static class AircraftManualWeaponTakesControl"),
):
    body = block(src["ai"], marker)
    check(name, "private static void Prefix" in body and "PlayerTakesControl" in body and
          re.search(r"PlayerTakesControl\([^;]+, false(?:,|\))", body))
waypoint_takeover = block(src["input"], "internal static void BeforeWaypointEdit(")
check("actual UI waypoint edit releases ownership",
      "editedWaypoints == null" in waypoint_takeover and
      "editedWaypoints.TryGetValue(waypoint, out ship)" in waypoint_takeover and
      'AircraftFlightAI.PlayerTakesControl(ship, false, "玩家修改飞行航点")' in waypoint_takeover)
check("waypoint hover cannot release AI",
      '[HarmonyPatch(typeof(WaypointNavigationController), "BeginInputHandling")]' not in src["ai"] + src["input"])
check("automatic native weapon changes cannot release AI",
      "if (AircraftManualInput.WeaponEdit)" in block(src["ai"], "internal static class AircraftManualWeaponTakesControl"))
check("AI commands excluded from generic manual command hook",
      "__instance is SetAIControlCommand || __instance is ReleaseAIControlCommand" in src["ai"])
check("source control handoff cannot reset phase or attack clock",
      not re.search(r"\.(Phase|ReleaseStarted)\s*=", control + manual))
check("native StartAction executes synchronously",
      "action.Execute();" in block(src["player"], "public void StartAction("))
check("native weapon action applies selected mode after prefix",
      "weapon.currentFireMode = weapon.fireModes.First" in src["mode_action"])
check("native command common hook signature matches patch",
      "public void OnExecuteCommand(TISpaceShipState ship)" in src["command"])
check("native AI scheduler skips paused simulation",
      "if (deltaTime_s > 0.0)" in block(src["scheduler"], "private void UpdateShipControllers(") and
      "_combatAIController.Update(gameTime.currentTime)" in src["scheduler"])
check("tactical scheduler is simulation-time based",
      "flight.NextDecision.AddSeconds(1.0)" in src["ai"] and
      "flight.NextThreatScan.AddSeconds(10.0)" in src["ai"] and
      not any(token in src["ai"] for token in ("DateTime.UtcNow", "Time.deltaTime", "Time.time", "Stopwatch")))
check("release clock starts only once and persists across handoff",
      "gate && flight.ReleaseStarted == null" in src["ai"] and
      len(re.findall(r"flight.ReleaseStarted\s*=(?!=)", src["ai"])) == 1)
check("energy weapon pass is bounded by release timeout",
      "AircraftWeapons.HasEnergyOffense(ship)" in src["ai"] and
      "(now - flight.ReleaseStarted).TotalSeconds < config.ReleaseTimeoutSeconds" in src["ai"])
check("weapon gate is registered before mode change",
      window.index("windows[weapon] =") < window.index("WriteMode(ship, weapon"))
check("all weapon writes require active AI ownership",
      "if (!CanControl(ship)) return false" in window and
      "return IsLive(ship) && ship.ShipState.combatAIControl" in src["weapons"])
check("dedicated point defense remains untouched",
      "if (!Supports(weapon, FireMode.Offense)) continue" in window)
check("native primary target update only on change",
      "inWindow && ship.primaryTarget != target" in window and
      "new SetCombatPrimaryTargetAction" in window and "OnCommandExecute" not in window)
check("offense fallback rejects alternate and distant targets",
      "acquired as CombatantController != window.Target" in reject and
      "rangeKm > ReleaseRangeKm" in reject and "rangeKm > weapon.weaponTemplate.targetingRange_km" in reject)
check("manual restoration respects newer weapon choice",
      "weapon.currentFireMode.mode == pair.Value.LastWritten" in restore and
      "new SetWeaponModeAction(ship.ShipState, weapon, pair.Value.Original)" in restore)
check("manual restoration clears attack gates",
      "RemoveWindows()" in restore and "modes.Clear()" in restore)
check("registry unregistration clears AI and gate lifetime",
      "FlightAI.AircraftFlightAI.Forget(aircraft)" in src["registry"] and
      "FlightAI.AircraftFlightAI.ClearAll()" in src["registry"] and
      "flight.Weapons.Forget(); flights.Remove(ship)" in src["ai"] and
      "flights.Clear(); AircraftWeapons.ClearAll()" in src["ai"])
check("AI records only a newly issued disengagement as its own",
      "flight.OwnsDisengage = AircraftWeapons.RequestDisengageOnce(ship)" in src["ai"] and
      "flight.DisengageIssued = flight.OwnsDisengage || ship.ShipState.disengageFromCombat" in src["ai"])
check("manual handoff clears only an AI-owned disengagement",
      "if (flight.OwnsDisengage && ship.disengageFromCombat)" in control and
      "new SetDisengageStatus(ship, false)" in control and "flight.OwnsDisengage = false" in control)
explicit_disengage = block(src["ai"], "internal static class AircraftExplicitDisengageTakesControl")
check("explicit player disengage preserves ownership before control handoff",
      "private static void Prefix" in explicit_disengage and
      explicit_disengage.index("PreservePlayerDisengage(ship)") < explicit_disengage.index("PlayerTakesControl(ship, false)"))
check("preserving player disengage cannot cancel the original order",
      "flight.OwnsDisengage = false" in block(src["ai"], "internal static void PreservePlayerDisengage(") and
      "SetDisengageStatus" not in block(src["ai"], "internal static void PreservePlayerDisengage("))
generic_command = block(src["ai"], "internal static class AircraftManualCommandTakesControl")
check("non-navigation utility commands do not release AI",
      "if (!__instance.TriggersManeuver" in generic_command and
      "!(__instance is SelectTargetCommand)" in generic_command and
      "!(__instance is CancelDisengageCommand)) return" in generic_command and
      "RadiatorsCommand" not in generic_command)
check("existing native disengage initializes escape instead of fresh approach",
      "flight.DisengageIssued = ship.ShipState.disengageFromCombat" in update and
      "if (flight.DisengageIssued) flight.Phase = FlightPhase.LateralEgress" in update)
check("only a successful navigation result commits planned anchor",
      re.search(r"if \(Navigate\(flight, plan, primary, forecast\)\)\s*flight.PlannedAnchor =", src["ai"]) and
      "private static bool Navigate(" in src["ai"])
check("navigation retry uses timestamp values instead of object identity",
      "flight.PlannedAnchor.ExportTime() == forecast.StartTime.ExportTime()" in src["ai"])
check("failed forecast closes weapon window before deferring navigation",
      re.search(r"if \(forecast == null\)\s*\{\s*flight.Weapons.SetAttackWindow\(ship, null, false\);\s*return;", src["ai"]))


class OwnershipModel:
    """Specification model: ownership is a reversible lease, not ammo repair."""
    def __init__(self, registered=True):
        self.registered = registered
        self.ai = False
        self.enabled_tick = False
        self.modes = {"missile": "Offense", "gun": "Offense", "pd": "Defense"}
        self.lease = {}
        self.gates = {}
        self.phase = "Formation"
        self.release_started = None
        self.next_tick = None
        self.ticks = 0
        self.disengage = False
        self.owns_disengage = False
        self.planned_anchor = None

    def activate(self):
        self.ai = True
        if not self.registered:
            return
        for weapon in ("missile", "gun"):
            self.gates[weapon] = False
            if self.modes[weapon] != "Idle":
                self.lease.setdefault(weapon, [self.modes[weapon], "Idle"])
                self.lease[weapon][1] = "Idle"
                self.modes[weapon] = "Idle"
        self.next_tick = None

    def release(self):
        self.ai = False
        if not self.registered:
            return
        self.enabled_tick = False
        self.gates.clear()
        for weapon, (original, last_written) in self.lease.items():
            if self.modes[weapon] == last_written:
                self.modes[weapon] = original
        self.lease.clear()
        self.next_tick = None
        if self.owns_disengage and self.disengage:
            self.disengage = False
        self.owns_disengage = False

    def manual_weapon_action(self, weapon, desired):
        self.release()  # Prefix ownership handoff completes synchronously.
        self.modes[weapon] = desired  # Original native Execute happens second.

    def tick(self, sim_time):
        if not self.registered or not self.ai or (self.next_tick is not None and sim_time < self.next_tick):
            return
        self.enabled_tick = True
        self.ticks += 1
        self.next_tick = sim_time + 1

    def begin_release(self, sim_time):
        self.phase = "WeaponRelease"
        if self.release_started is None:
            self.release_started = sim_time

    def energy_window(self, sim_time):
        return self.release_started is None or sim_time - self.release_started < 12

    def cleanup(self):
        self.gates.clear()
        self.lease.clear()
        self.registered = False

    def request_ai_disengage(self):
        if not self.disengage:
            self.disengage = True
            self.owns_disengage = True

    def explicit_player_disengage(self):
        self.owns_disengage = False
        self.release()  # Native command Prefix handoff.
        self.disengage = True  # Native original SetDisengageStatus(true).

    def utility_command(self, triggers_navigation=False):
        if triggers_navigation:
            self.release()

    def plan_navigation(self, anchor, success):
        if success:
            self.planned_anchor = anchor


model = OwnershipModel()
before = model.modes.copy()
model.activate()
check("model activation immediately closes offense but preserves PD",
      model.modes == {"missile": "Idle", "gun": "Idle", "pd": "Defense"} and not any(model.gates.values()))
model.release()
check("model activate-to-manual-before-tick restores all original modes",
      model.modes == before and not model.gates and not model.lease and model.ticks == 0)

for selected, desired in (("missile", "Salvo"), ("gun", "Defense"), ("pd", "Idle")):
    model = OwnershipModel()
    model.activate()
    model.manual_weapon_action(selected, desired)
    expected = {"missile": "Offense", "gun": "Offense", "pd": "Defense"}
    expected[selected] = desired
    check(f"model selected {selected} manual mode wins and other modes restore",
          model.modes == expected and not model.ai and not model.gates)

model = OwnershipModel()
model.activate()
model.modes["gun"] = "Defense"  # A newer explicit choice cannot be restored over.
model.release()
check("model newer mode wins on conservative lease restoration",
      model.modes["gun"] == "Defense" and model.modes["missile"] == "Offense")

model = OwnershipModel(registered=False)
model.activate()
model.tick(0)
check("model ordinary ship AI leaves modes and custom lifecycle untouched",
      model.ai and model.modes == before and model.ticks == 0 and not model.gates)

model = OwnershipModel()
model.activate()
model.cleanup()
check("model cleanup leaves no retained weapon gates or leases", not model.gates and not model.lease)

model = OwnershipModel()
model.activate()
model.tick(100)
for _ in range(1000):
    model.tick(100)
check("model paused repeated frames do not advance tactical decisions", model.ticks == 1)
model.tick(100.999)
model.tick(101)
check("model decisions resume only at next simulation second", model.ticks == 2)

model.begin_release(101)
model.phase = "LateralEgress"
model.release()
model.activate()
check("model control toggle cannot reset attack phase or release clock",
      model.phase == "LateralEgress" and model.release_started == 101)
check("model energy release timeout boundary is finite",
      model.energy_window(112.999) and not model.energy_window(113))

def permitted_result(selected, actual, range_km, weapon_range=1000, enabled=True, ai=True):
    # Independent requested behavior: only the selected result inside both limits.
    return ai and enabled and selected == actual and range_km <= min(600, weapon_range)

check("model release range permits exact boundary", permitted_result("enemy-A", "enemy-A", 600))
check("model native alternate fallback is rejected", not permitted_result("enemy-A", "enemy-B", 100))
check("model actual distance and short weapon ranges both constrain fire",
      not permitted_result("enemy-A", "enemy-A", 600.001) and
      not permitted_result("enemy-A", "enemy-A", 400, weapon_range=300))

model = OwnershipModel()
model.activate()
model.request_ai_disengage()
model.release()
check("model manual handoff cancels AI-owned withdrawal", not model.disengage and not model.owns_disengage)

model = OwnershipModel()
model.disengage = True  # A preexisting player's native order is not an AI lease.
model.activate()
model.request_ai_disengage()
model.release()
check("model preexisting player disengagement survives AI handoff", model.disengage and not model.owns_disengage)

model = OwnershipModel()
model.activate()
model.request_ai_disengage()
model.explicit_player_disengage()
check("model explicit player disengage survives an existing AI withdrawal",
      model.disengage and not model.ai and not model.owns_disengage)

model = OwnershipModel()
model.activate()
model.utility_command()
check("model radiator utility command preserves aircraft AI ownership", model.ai and bool(model.gates))
model.utility_command(triggers_navigation=True)
check("model navigation command still yields to manual ownership", not model.ai and not model.gates)

model = OwnershipModel()
model.plan_navigation(100, False)
check("model failed navigation does not cache an unsuccessful anchor", model.planned_anchor is None)
model.plan_navigation(100, True)
check("model successful retry commits the planned anchor", model.planned_anchor == 100)

inputs = {str(INPUTS[key].relative_to(ROOT)).replace("\\", "/"): hashlib.sha256(data).hexdigest()
          for key, data in raw.items()}
inputs[str(Path(__file__).resolve().relative_to(ROOT)).replace("\\", "/")] = hashlib.sha256(Path(__file__).read_bytes()).hexdigest()
failed = [result for result in results if not result["passed"]]
report = {
    "audit": "aircraft_runtime_source_contracts_and_independent_handoff_model",
    "generated_utc": datetime.now(timezone.utc).isoformat(),
    "limitations": "No C# or Unity execution. Source/native contracts and independent protocol model only.",
    "passed": len(results) - len(failed), "failed": len(failed),
    "input_sha256": inputs, "checks": results,
}
OUT.parent.mkdir(parents=True, exist_ok=True)
OUT.write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding="utf-8")
print(json.dumps({"passed": report["passed"], "failed": report["failed"], "output": str(OUT),
                  "failed_checks": [item["name"] for item in failed], "input_sha256": inputs}, indent=2))
sys.exit(1 if failed else 0)
