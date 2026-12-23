"""Read-only native API audit. Does not load or execute any new mod assembly."""
import concurrent.futures
import hashlib
import json
import pathlib
import os
import subprocess

HERE = pathlib.Path(__file__).resolve().parent
GAME = pathlib.Path(r"C:\Program Files (x86)\Steam\steamapps\common\Terra Invicta\TerraInvicta_Data\Managed\Assembly-CSharp.dll")
ILSPY = pathlib.Path(os.environ.get("ILSPY_DLL", str(pathlib.Path(__file__).resolve().parents[3] / "90-Shared-Tools/work/engine/ilspycmd/tools/net8.0/any/ilspycmd.dll")))


def decompile(name):
    result = subprocess.run(["dotnet", str(ILSPY), "-t", "PavonisInteractive.TerraInvicta." + name, str(GAME)],
                            capture_output=True, text=True, encoding="utf-8", errors="replace", check=True)
    return name, result.stdout


names = ["TIFactionState", "TIResourcesCost", "TIHabState", "TISpaceFleetState", "FleetsScreenController"]
with concurrent.futures.ThreadPoolExecutor(max_workers=3) as executor:
    source = dict(executor.map(decompile, names))
checks = []


def check(name, condition):
    checks.append({"name": name, "passed": bool(condition)})
    print(("PASS " if condition else "FAIL ") + name)


faction = source["TIFactionState"]
cost = source["TIResourcesCost"]
hab = source["TIHabState"]
fleet = source["TISpaceFleetState"]
ui = source["FleetsScreenController"]
check("Faction exposes the daily queue hook", "public void ShipConstructionQueueDailyUpdate()" in faction)
check("Daily faction update calls queue update once", faction.count("ShipConstructionQueueDailyUpdate();") == 1 and
      "Daily0000FactionUpdate()" in faction)
check("Exact resource balances support compensation", "public Dictionary<FactionResource, float> resources;" in faction)
check("Dedicated transaction history supports exact compensation",
      "public Dictionary<string, List<Transaction>> Transactions" in faction)
check("Affordability is a distinct public check", "public bool CanAfford(TIFactionState faction" in cost)
pay = cost[cost.index("public void PayCost("):cost.index("public void RefundCost(")]
check("PayCost emits one final update after individual deductions",
      pay.index("SubtractFromCurrentResource(") < pay.index("new FactionResourcesUpdated(faction)") and
      pay.count("new FactionResourcesUpdated(faction)") == 1)
check("Boost has non-wallet side effects and must be excluded",
      "FactionResource.Boost" in pay and "TITimeEvent.CreateNewTimeEvent(" in pay)
check("Native resource formatting supports explicit options",
      "public string GetString(string format, bool includeCostStr, bool includeCompletionTime" in cost)
check("Hab exposes permission-aware construction check",
      "public bool AllowsShipConstruction(TIFactionState faction = null" in hab and
      "public List<TIHabModuleState> CompletedShipyards()" in hab)
check("Fleet exposes docking and combat status",
      "public bool dockedAtHab" in fleet and "public bool inCombatOrWaitingForCombat" in fleet)
check("Ship detail update and canvas are public",
      "public void UpdateIndividualDataScreen(TISpaceShipState selectedShip)" in ui and
      "public Canvas individualShipCanvas;" in ui)
check("Native closes ship details by disabling its canvas", "individualShipCanvas.enabled = false;" in ui)

report = {
    "game_assembly_sha256": hashlib.sha256(GAME.read_bytes()).hexdigest(),
    "validation": "read-only native decompilation; no new mod assembly execution",
    "checks": checks,
    "passed": all(item["passed"] for item in checks),
}
(HERE / "native-contract-results.json").write_text(json.dumps(report, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
raise SystemExit(0 if report["passed"] else 1)
