"""Station combat contracts and independent lifecycle scenarios.

Reads the installed game's IL with the existing ILSpy tool, but never loads the
game or new mod assembly. Python scenarios model required lifecycle invariants;
they are not execution tests of C#, Harmony, Unity, UI or combat rendering.
"""
from __future__ import annotations

from dataclasses import dataclass, field
import hashlib
import json
from pathlib import Path
import re
import subprocess

ROOT = Path(__file__).resolve().parents[2]
GAME = Path(r"C:\Program Files (x86)\Steam\steamapps\common\Terra Invicta\TerraInvicta_Data\Managed\Assembly-CSharp.dll")
ILSPY = ROOT.parent / "90-Shared-Tools/work/engine/ilspycmd/tools/net8.0/any/ilspycmd.dll"
PATHS = {
    "scope": "src/Runtime/Deployment/AirportSortieScope.cs",
    "hosting": "src/Runtime/Deployment/StationCombatHosting.cs",
    "patches": "src/Runtime/Deployment/DeploymentPatches.cs",
    "deployment": "src/Runtime/Deployment/CarrierDeployment.cs",
    "tactical": "src/Runtime/Deployment/TacticalDeployment.cs",
    "launch": "src/Runtime/Deployment/NativeAircraftLaunch.cs",
    "safety": "src/Runtime/Deployment/AircraftLaunchSafety.cs",
    "registry": "src/Runtime/CombatAircraftRegistry.cs",
    "native_combat": "work/carrier-feasibility/sto/TISpaceCombatState.cs",
    "native_manager": "work/design-round3/launch/SpaceCombatManager.cs",
    "native_fleet": "work/carrier-feasibility/payload/TISpaceFleetState.cs",
    "native_controller": "work/design-round3/launch/CombatFleetController.cs",
}
SOURCE = {key: (ROOT / path).read_text(encoding="utf-8-sig") for key, path in PATHS.items()}
CHECKS = []


def check(name, result, kind="source_contract"):
    CHECKS.append({"name": name, "passed": bool(result), "kind": kind})


def body(key, signature):
    source = SOURCE[key]
    masked = re.sub(r'//[^\n]*|/\*.*?\*/|"(?:\\.|[^"\\])*"',
                    lambda match: " " * len(match.group()), source, flags=re.S)
    start = masked.index("{", source.index(signature))
    end, depth = start + 1, 1
    while depth:
        depth += (masked[end] == "{") - (masked[end] == "}")
        end += 1
    return source[start:end]


def source_contracts():
    hosting = SOURCE["hosting"]
    prepare = body("hosting", "internal static void Prepare(")
    defense = body("hosting", "public static List<TIHabModuleState> PrecombatDefenses(")
    release = body("hosting", "internal static void Release(")
    check("host injection precedes native combat initialization",
          '[HarmonyPatch(typeof(TISpaceCombatState), "InitializeCombat")]' in hosting and
          "ref TISpaceFleetState fleet2" in hosting and "StationCombatHosting.Prepare(__instance, fleet1, hab, ref fleet2)" in hosting)
    check("host requires campaign orbital habitat and matching defender owner", all(s in prepare for s in (
        "CarrierSaveIntegration.IsCampaignReady", "GameControl.control.skirmishMode", "!TIGameState.Valid(hab)",
        "hab.IsBase", "orbit == null", "defender.faction != hab.faction")))
    check("host requires real active paid inventory", "Any(AirportSortieScope.Ready)" in prepare and
          "StationHangars.SortieReady(module, stock)" in SOURCE["scope"] and "a.Ready" in SOURCE["scope"])
    check("ordinary defender is not replaced", "defender != null && !defender.dummyFleet" in prepare)
    check("proxy uses native runtime visualizer and bookkeeping", "spawnedFighters: true" in prepare and
          "DummyFleets.GetValue(combat)" in hosting and "CachedFleet.Invoke" in prepare)
    check("new proxy tracked before later initialization may throw",
          prepare.index("Track(combat, defender)") < prepare.index("ForceDisplayName"))
    check("zero planned aircraft do not confer logical station defense",
          "!CarrierDeployment.HasStationPlan(combat, hab.faction)" in defense and
          "item.Count > 0 && InBattle(combat, item)" in SOURCE["deployment"])
    check("logical defense is only the unique precombat call site",
          '[HarmonyPatch(typeof(TISpaceCombatState), "HandlePrecombat")]' in hosting and
          "if (count != 1) throw" in hosting and "new CodeInstruction(OpCodes.Ldarg_0)" in hosting)
    check("native tactical armed module enumeration remains untouched",
          "ActiveCombatModules" not in SOURCE["patches"] and
          'HarmonyPatch(typeof(TIHabState), "ActiveCombatModules")' not in hosting)
    check("live proxy protection is narrow", "fleet.dummyFleet && hosts.Values.Any(list => list.Contains(fleet))" in hosting)
    check("pending inventory settlement prevents proxy release", "CarrierDeployment.HasDeployment(combat)" in release)
    check("release disbands only empty valid dummy after dropping protection",
          release.index("hosts.Remove(combat)") < release.index("fleet.Disband()") and
          "TIGameState.Valid(fleet) && fleet.dummyFleet && fleet.ships.Count == 0" in release)
    failed = body("hosting", "internal static void CancelFailedInitialization(")
    check("failed initialization cancels inventory before proxy release",
          failed.index("CarrierDeployment.Finish(combat, true)") < failed.index("Release(combat)"))
    check("both initialization failures preserve original exception and share cleanup",
          "StationCombatHosting.CancelFailedInitialization(__instance)" in hosting and
          "StationCombatHosting.CancelFailedInitialization(__instance.combatState)" in SOURCE["patches"])
    empty = body("hosting", "internal static bool IsEmptyStationFleet(")
    check("finite average fallback is scoped to tracked entirely empty dummy", all(s in empty for s in (
        "!controller.fleetState.dummyFleet", "controller.fleetState.ships.Count != 0",
        "controller.activeShipControllers.Count != 0", "hosts.Values.Any(list => list.Contains(controller.fleetState))")))
    center = body("hosting", "internal static bool EmptyStationCenter(")
    check("empty proxy uses finite station position or zero", "position = Vector3.zero" in center and
          "AircraftLaunchSafety.Finite(position)" in center and "fleets.Contains(controller.fleetState)" in center)
    check("all three empty proxy summaries protected", all('"' + method + '"' in hosting for method in (
        "UpdateAvgFleetManeuverabilityRatingPerCombatScore", "GetCenterOfMass", "GetAveragePosition")))
    check("station wave launches after formation ends", '"TurnOffFormationSelectionMode"' in hosting and
          "CarrierDeployment.LaunchStationDefenders(__instance)" in hosting)
    launch = body("tactical", "private static bool LaunchReady(SpaceCombatManager manager, bool stationsOnly")
    check("station automatic launch does not launch carrier plan", "stationsOnly && aircraft.Batch.Faction == GameControl.control.activePlayer && aircraft.Batch.StationModule == null" in launch)
    check("native creation precedes ledger departure commit", launch.index("NativeAircraftLaunch.CreateFromStation") < launch.index("CommitLaunch"))
    reject = body("tactical", "internal static void BeforeAutoresolveRejected(")
    check("autoresolve rejection unmarks then removes temporary ships, keeps reservation",
          reject.index("TryUnmarkLaunched") < reject.index("DiscardUnflown") < reject.index("sortie.Tactical = true") and
          "Finish(" not in reject)
    native_launch = body("launch", "private static CombatShipController Create(")
    check("station and carrier share validated initialization", "StationHeading(manager, ship.faction)" in native_launch and
          "station.ref_hab != manager.combatState.hab" in native_launch and "AirportSortieScope.CanSupport(manager.combatState, station, ship.faction)" in native_launch)
    check("station creation does not borrow carrier velocity", "AirportLaunchFrame.Get(manager, ship.faction" in native_launch and "velocity = Vector3.zero" in native_launch)
    newborn = body("launch", "internal static void PrepareInitialPosition(")
    check("reposition guard precedes transform writes", newborn.index("frame.Measured ||") < newborn.index("combatantTransform.rotation =") and
          "frame.Manager.activeShips.Contains(fighter)" in newborn and "frame.Manager.ships.Contains(fighter)" in newborn)
    check("station mesh collisions include civilian structures",
          "manager.habModelController.GetComponentsInChildren<Collider>()" in SOURCE["safety"])
    check("station registry has explicit owner and battle", "Battle = fighter.combatMgr.combatState" in SOURCE["registry"] and
          "fighter.ShipState.faction != station.ref_faction" in SOURCE["registry"])
    native_init = body("native_combat", "public bool InitializeCombat(")
    check("native initialize explicitly permits empty dummy defender", "fleet2.ships.Count < 1 && !fleet2.dummyFleet" in native_init)
    runtime_create = body("native_fleet", "public static TISpaceFleetState CreateAtRunTime(")
    check("native runtime proxy gets synchronous fleet visualizer",
          runtime_create.index("CreateVisualizer") < runtime_create.index("return tISpaceFleetState;"))
    native_pre = body("native_combat", "public void HandlePrecombat()")
    check("unarmed station precombat branch has one source defense query", native_pre.count("hab.ActiveCombatModules()") == 1)
    end = body("native_combat", "public void EndCombatForStrategyGame(")
    check("native fighter cleanup occurs after postcombat and before state archive",
          end.index("item9.PostCombat") < end.index("CleanUpFighterGameStates()") < end.index("ArchiveState()"))
    check("native fleet empty removal reaches Disband", "Disband();" in body("native_fleet", "public void RemoveShipsFromFleet("))
    check("native empty average would divide by zero without scoped fix",
          "num / CombatRating" in body("native_controller", "public void UpdateAvgFleetManeuverabilityRatingPerCombatScore()") and
          "1f / num4 * num" in body("native_controller", "public Vector3 GetCenterOfMass()"))


def il_contracts():
    process = subprocess.run(["dotnet", str(ILSPY), "-il", "-t", "PavonisInteractive.TerraInvicta.TISpaceCombatState", str(GAME)],
                             check=True, capture_output=True, text=True, encoding="utf-8", errors="replace", timeout=120)
    il = process.stdout
    end = il.index("} // end of method TISpaceCombatState::HandlePrecombat")
    start = il.rfind(".method ", 0, end)
    precombat = il[start:end]
    anchors = re.findall(r"call(?:virt)?[^\n]*TIHabState::ActiveCombatModules\(", precombat)
    check("installed IL has exactly one precombat ActiveCombatModules anchor", len(anchors) == 1, "installed_native_IL")
    check("native IL cached defender setter exists", "TISpaceCombatState::set_cachedFleet2" in il, "installed_native_IL")
    check("native IL dummy fleet list exists", "dummyFleetStates" in il, "installed_native_IL")
    return hashlib.sha256(precombat.encode()).hexdigest()


@dataclass
class Fleet:
    dummy: bool
    owner: str = "player"
    ships: set[str] = field(default_factory=set)
    alive: bool = True


@dataclass
class Lifecycle:
    owner: str = "player"
    orbital: bool = True
    powered_ready: bool = True
    fleet: Fleet | None = None
    tracked: bool = False
    reserved: set[str] = field(default_factory=set)
    launched: set[str] = field(default_factory=set)
    available: set[str] = field(default_factory=lambda: {f"S{i}" for i in range(8)} | {f"C{i}" for i in range(4)})
    original: set[str] = field(default_factory=set)
    settled: bool = False

    def prepare(self):
        if not self.orbital or not self.powered_ready or (self.fleet and self.fleet.owner != self.owner):
            return
        if self.fleet is None:
            self.fleet = Fleet(True, self.owner)
        if self.fleet.dummy:
            self.tracked = True

    def reserve(self, tokens):
        self.original = set(self.available)
        self.reserved = set(tokens) & self.available
        return bool(self.reserved)

    def launch(self, stations_only=False):
        pending = self.reserved - self.launched
        pending = {t for t in pending if not stations_only or t.startswith("S")}
        if self.fleet and self.fleet.alive:
            self.fleet.ships |= pending
            self.launched |= pending

    def reject_autoresolve(self):
        self.fleet.ships -= self.launched
        self.launched.clear()
        if not self.tracked and self.fleet.dummy and not self.fleet.ships:
            self.fleet.alive = False

    def finish(self, lost=(), cancelled=False, settlement_failure=False):
        if self.settled:
            return
        if self.fleet:
            self.fleet.ships -= self.launched
        if settlement_failure:
            return
        self.available = set(self.original) if cancelled else self.available - set(lost)
        self.reserved.clear()
        self.launched.clear()
        self.settled = True

    def release(self):
        if self.reserved or not self.tracked:
            return
        self.tracked = False
        if self.fleet and self.fleet.dummy and not self.fleet.ships:
            self.fleet.alive = False


def scenarios():
    c = Lifecycle(); c.prepare()
    check("unescorted orbital station receives empty valid proxy", c.tracked and c.fleet.alive and not c.fleet.ships, "independent_lifecycle")
    check("zero plan cannot introduce combat aircraft", not c.reserve([]) and not c.fleet.ships, "independent_lifecycle")
    c.release()
    check("zero plan proxy eventually cleans up", not c.tracked and not c.fleet.alive, "independent_lifecycle")
    c = Lifecycle(); c.prepare(); c.reserve(["S0", "S1", "C0"]); c.launch()
    check("autoresolve receives complete mixed planned wave", c.fleet.ships == {"S0", "S1", "C0"}, "independent_lifecycle")
    original = set(c.available)
    c.reject_autoresolve(); c.release()
    check("rejected simulation retains proxy and exact reservation", c.fleet.alive and c.tracked and c.reserved == {"S0", "S1", "C0"}, "independent_lifecycle")
    check("rejected simulation causes no wear or inventory loss", c.available == original and not c.launched and not c.fleet.ships, "independent_lifecycle")
    c.launch(stations_only=True)
    check("formation end launches station fighters but leaves carriers pending", c.launched == {"S0", "S1"}, "independent_lifecycle")
    c.launch(); c.launch()
    check("repeated manual launch cannot duplicate regenerated wave", len(c.launched) == len(c.fleet.ships) == 3, "independent_lifecycle")
    c.finish(lost=["S1"]); c.release(); snapshot = set(c.available); c.finish(lost=["S0"])
    check("accepted result removes only real loss once", c.available == snapshot == original - {"S1"}, "independent_lifecycle")
    check("settled proxy disbands after all temporary ships are removed", not c.tracked and not c.fleet.alive, "independent_lifecycle")
    c = Lifecycle(); c.prepare(); c.reserve(["S0", "C0"]); original = set(c.available); c.launch()
    c.finish(cancelled=True); c.release()
    check("cancelled mixed wave returns all inventory without duplicate proxy", c.available == original and not c.fleet.alive, "independent_lifecycle")
    c = Lifecycle(); c.prepare(); c.reserve(["S0"]); c.launch(); c.finish(settlement_failure=True); c.release()
    check("failed settlement retains proxy until reservation resolves", c.tracked and c.fleet.alive and c.reserved == {"S0"}, "independent_lifecycle")
    c.finish(cancelled=True); c.release()
    check("settlement retry permits eventual cleanup", not c.tracked and not c.fleet.alive, "independent_lifecycle")
    c = Lifecycle(fleet=Fleet(False, ships={"escort"})); c.prepare(); c.reserve(["S0"]); c.launch(); c.finish(); c.release()
    check("ordinary escort fleet and ships survive cleanup", c.fleet.alive and c.fleet.ships == {"escort"}, "independent_lifecycle")
    c = Lifecycle(); c.prepare(); c.fleet.ships.add("native-STO"); c.release()
    check("nonempty native dummy is never disbanded by host cleanup", c.fleet.alive and c.fleet.ships == {"native-STO"}, "independent_lifecycle")
    for label, c in [("surface", Lifecycle(orbital=False)), ("foreign", Lifecycle(fleet=Fleet(False, owner="other"))),
                     ("unpowered", Lifecycle(powered_ready=False))]:
        c.prepare()
        check(label + " platform cannot acquire station proxy", not c.tracked, "independent_lifecycle")
    existing = {"escort": (1, 2, 3), "S0": (10, 20, 30)}
    def place_new(name, point):
        if name in existing:
            raise ValueError("already published")
        existing[name] = point
    before = dict(existing)
    try:
        place_new("S0", (999, 0, 0))
    except ValueError:
        pass
    check("already flying unit rejects station spawn reposition", existing == before, "independent_geometry")
    place_new("S1", (20, 20, 30))
    check("new station aircraft cannot move existing paths", all(existing[k] == p for k, p in before.items()), "independent_geometry")


if __name__ == "__main__":
    source_contracts()
    native_il_hash = il_contracts()
    scenarios()
    report = {"scope": __doc__, "gameCodeExecuted": False, "harmonyApplicationTested": False,
              "checks": CHECKS, "passed": sum(c["passed"] for c in CHECKS), "total": len(CHECKS),
              "assembly": {"path": str(GAME), "sha256": hashlib.sha256(GAME.read_bytes()).hexdigest()},
              "nativePrecombatILSha256": native_il_hash,
              "inputs": {path: hashlib.sha256((ROOT / path).read_bytes()).hexdigest() for path in PATHS.values()}}
    output = ROOT / "work/feedback-20261027/station-deployment-audit.json"
    output.parent.mkdir(parents=True, exist_ok=True)
    output.write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding="utf-8")
    print(f"{report['passed']}/{report['total']} station deployment checks passed (static/model only).")
    for entry in CHECKS:
        if not entry["passed"]:
            print("FAIL " + entry["name"])
    raise SystemExit(0 if report["passed"] == report["total"] else 1)
