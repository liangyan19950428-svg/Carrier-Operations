"""Read-only source/native contracts and independent input-authority scenarios.

This does not execute C#/Unity or emulate mouse rendering. It preserves evidence
of the native hover event and checks the new provenance boundary in source.
"""
from contextlib import contextmanager
from hashlib import sha256
import json
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
OUT = ROOT / "work/feedback-20261027/ai-authority-audit.json"
FILES = {
    "ai": "src/Runtime/FlightAI/AircraftFlightAI.cs",
    "input": "src/Runtime/FlightAI/AircraftManualInput.cs",
    "navigation": "src/Runtime/FlightAI/AircraftNavigation.cs",
    "waypoint": "work/feedback-20261027/native-waypoint.cs",
    "weapon": "work/feedback-20261027/native-weapon.cs",
    "native_nav": "work/design-round4/kinetics/WaypointNavigationController.cs",
    "native_ship": "work/design-round3/launch/CombatShipController.cs",
    "player": "work/aircraft-ai-20261022/native/Player.cs",
}
raw = {name: (ROOT / path).read_bytes() for name, path in FILES.items()}
src = {name: data.decode("utf-8-sig") for name, data in raw.items()}
checks = []


def check(name, condition, kind="source_contract"):
    checks.append({"name": name, "passed": bool(condition), "kind": kind})


def block(text, marker):
    start = text.index(marker)
    first = text.index("{", start)
    depth = 0
    for i in range(first, len(text)):
        depth += (text[i] == "{") - (text[i] == "}")
        if depth == 0:
            return text[first:i + 1]
    raise ValueError(marker)


hover = block(src["waypoint"], "private void HandleOnWaypointMouseOverBegin()")
check("native hover emits input-ready while left button is NOT pressed",
      "!Input.GetMouseButton(0)" in hover and "OnWaypointReadyForInput?.Invoke(this)" in hover)
ready = block(src["native_nav"], "private void HandleOnWaypointReadyForInput(")
check("native hover-ready calls BeginInputHandling", "BeginInputHandling(controller)" in ready)
check("no takeover hook on native hover/input-ready",
      'typeof(WaypointNavigationController), "BeginInputHandling"' not in src["ai"] + src["input"])
check("only movement rotation reset establish UI waypoint provenance",
      all('typeof(WaypointController), "' + name + '"' in src["input"]
          for name in ("HandleMovementInput", "HandleRotationInput", "HandleResetInput")))
check("actual waypoint mutations are separately intercepted",
      all('method.Name == "' + name + '"' in src["input"]
          for name in ("ProposePlacement", "AdjustRotation", "ResetCurrentWaypointSequence")))
takeover = block(src["input"], "internal static void BeforeWaypointEdit(")
check("mutation without UI provenance cannot transfer ownership",
      "editedWaypoints == null" in takeover and "editedWaypoints.TryGetValue(waypoint, out ship)" in takeover)
check("AI navigation cannot become manual even during nested UI operations",
      "AircraftFlightAI.ApplyingOrders" in takeover)
check("batch waypoint owners are captured by actual waypoint identity",
      "Dictionary<AdjustableWaypoint, TISpaceShipState>" in src["input"] and
      "GetWaypointControllerByColor(controller.BaseColorIndex)" in src["input"] and
      "selection[waypoint] = ship" in src["input"])
check("native UI batch mode changes use the same low-level action",
      "private void ChangeFireMode(IFireMode newFireMode)" in src["weapon"] and
      "new SetWeaponModeAction(item2, weapon, newFireMode.mode)" in src["weapon"])
cleanup = block(src["native_ship"], "public void ShipDepartureCleanup()")
check("target departure also changes weapon mode without user input",
      "new SetWeaponModeAction" in cleanup)
weapon_hook = block(src["ai"], "internal static class AircraftManualWeaponTakesControl")
check("weapon action takeover now requires explicit UI origin",
      "if (AircraftManualInput.WeaponEdit)" in weapon_hook)
check("native weapon UI establishes origin only around ChangeFireMode",
      '[HarmonyPatch(typeof(ShipWeaponUIController), "ChangeFireMode")]' in src["input"])
fuel = block(src["native_ship"], "private void OnShipDeltaVChange(")
check("fuel exhaustion automatically executes cancellation commands",
      "CancelPadlockPrimaryTargetCommand" in fuel and "OnCommandExecute(ShipState)" in fuel)
check("fuel maintenance commands are not player intent",
      '[HarmonyPatch(typeof(CombatShipController), "OnShipDeltaVChange")]' in src["input"] and
      "if (AircraftManualInput.NativeMaintenance) return" in src["ai"])
check("input scopes restore on exception instead of swallowing it",
      src["input"].count("if (__state != null) __state.Dispose(); return __exception;") == 3)
check("UI weapon actions execute before scope exits in native player",
      "action.Execute();" in block(src["player"], "public void StartAction("))
manual = block(src["ai"], "internal static void PlayerTakesControl(")
check("only active player's registered AI aircraft can be handed over",
      "!ship.faction.isActivePlayer" in manual and "!ship.combatAIControl" in manual and
      "CombatAircraftRegistry.TryGetDeployment" in manual)
check("API validates new private waypoint fields",
      "AircraftManualInput.ValidateApi();" in src["navigation"] and
      "Waypoint.FieldType != typeof(AdjustableWaypoint)" in src["input"])
check("manual transition now logs state identity and reason",
      'AI -> Manual: ' in src["ai"] and 'ship.ID' in src["ai"] and
      "BeforeControlChanged(__instance, setting)" in src["ai"])
check("real AI faults stop automation and expose a readable reason",
      'flight.ManualReason = UI.AviationText.T("AI 已停止，可改为手动指挥；详情见游戏日志")' in src["ai"] and
      "ship.ShipState.SetAIControl(false)" in src["ai"] and
      "manualFlight.ManualReason" in src["ai"])
check("input adapter never re-enables AI",
      "SetAIControl(true)" not in src["input"] and "new SetAIControlAction" not in src["input"])


class Authority:
    """Independent expected input-ownership protocol, not a C# execution model."""
    def __init__(self):
        self.ai = {"a": True, "b": True, "ordinary": True, "enemy": True}
        self.eligible = {"a", "b"}
        self.origin = None
        self.transitions = []

    @contextmanager
    def scope(self, kind, targets):
        previous = self.origin
        self.origin = (kind, set(targets))
        try:
            yield
        finally:
            self.origin = previous

    def mutation(self, kind, ship):
        if self.origin and self.origin[0] == kind and ship in self.origin[1]:
            if ship in self.eligible and self.ai[ship]:
                self.ai[ship] = False
                self.transitions.append(ship)


model = Authority()
model.mutation("waypoint", "a")
check("hover and camera inspection retain AI", model.ai["a"], "independent_scenario")
model.mutation("weapon", "a")
check("target-death weapon cleanup retains AI", model.ai["a"], "independent_scenario")
with model.scope("waypoint", {"a", "b", "ordinary", "enemy"}):
    model.mutation("waypoint", "a")
    model.mutation("waypoint", "ordinary")
    model.mutation("waypoint", "enemy")
check("only actually edited aircraft leaves AI", not model.ai["a"] and model.ai["b"], "independent_scenario")
check("ordinary ships and enemy craft unaffected", model.ai["ordinary"] and model.ai["enemy"], "independent_scenario")
model = Authority()
with model.scope("waypoint", {"a", "b"}):
    model.mutation("waypoint", "a")
    model.mutation("waypoint", "b")
check("explicit group edit transfers both edited aircraft", not model.ai["a"] and not model.ai["b"], "independent_scenario")
model = Authority()
with model.scope("waypoint", {"a", "b"}):
    pass
check("opening edit scope without editing does not release aircraft", all(model.ai.values()), "independent_scenario")
try:
    with model.scope("weapon", {"a"}):
        raise ValueError("simulated UI fault")
except ValueError:
    pass
model.mutation("weapon", "b")
check("UI exception cannot leak manual provenance into later automatic updates", model.ai["b"] and model.origin is None, "independent_scenario")
with model.scope("weapon", {"a", "b"}):
    model.mutation("weapon", "a")
    with model.scope("waypoint", {"b"}):
        model.mutation("weapon", "b")
    model.mutation("weapon", "b")
check("nested scopes restore correct batch UI authority", model.transitions == ["a", "b"], "independent_scenario")

report = {"passed": sum(c["passed"] for c in checks), "failed": sum(not c["passed"] for c in checks),
          "checks": checks, "input_sha256": {FILES[k]: sha256(v).hexdigest() for k, v in raw.items()},
          "limitations": "No C# execution, Unity UI input, or live battle test."}
OUT.parent.mkdir(parents=True, exist_ok=True)
OUT.write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding="utf-8")
print(json.dumps({"passed": report["passed"], "failed": report["failed"], "failed_checks": [c["name"] for c in checks if not c["passed"]]}, ensure_ascii=False))
raise SystemExit(bool(report["failed"]))
