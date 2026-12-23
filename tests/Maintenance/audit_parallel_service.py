"""Read-only service contract/save audit and independent scheduling model.

Does not load or execute the compiled mod. C# behavioral tests are compiled
separately and still require an approved runtime/game test environment.
"""
import datetime
import hashlib
import json
import math
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "tools"))
from prepare_test_save import entries, read_json

WORK = ROOT / "work/test-setup/feedback-20261021-round2"
SOURCE = WORK / "Destroysave02059_2045-7-15.gz"
GAME = Path(r"C:\Program Files (x86)\Steam\steamapps\common\Terra Invicta")
checks = []


def check(name, condition):
    checks.append({"name": name, "passed": bool(condition)})
    print(("PASS " if condition else "FAIL ") + name)
    if not condition:
        raise AssertionError(name)


def allocation(demand, capacity):
    """Independent water-level definition of max-min fairness (binary search)."""
    low, high = 0.0, max(demand.values(), default=0.0)
    for _ in range(90):
        level = (low + high) / 2
        if sum(min(value, level) for value in demand.values()) <= capacity:
            low = level
        else:
            high = level
    return {key: min(value, low) for key, value in demand.items()}


def forecast(work, facilities):
    work = {key: list(values) for key, values in work.items()}
    finished, totals, daily = {}, {}, 0
    while any(any(h > 1e-9 for h in items) for items in work.values()):
        daily += 1
        assert daily < 10000
        demand = {key: sum(min(24, max(0, h)) for h in items) for key, items in work.items()}
        budget = allocation(demand, facilities * 24)
        spent = 0
        for key, values in work.items():
            remaining_budget = budget[key]
            for i, hours in enumerate(values):
                used = min(max(0, hours), 24, remaining_budget)
                values[i] -= used
                remaining_budget -= used
                spent += used
                assert used <= 24 and values[i] >= -1e-9
            if all(h <= 1e-9 for h in values) and key not in finished:
                finished[key] = daily
        assert spent <= facilities * 24 + 1e-8
        totals[daily] = spent
    return {"days": daily, "finishedDay": finished, "dailyHoursUsed": totals}


ui = (ROOT / "src/Runtime/Maintenance/AircraftServiceUi.cs").read_text(encoding="utf-8")
runtime = (ROOT / "src/Runtime/Maintenance/CarrierService.cs").read_text(encoding="utf-8")
ledger = (ROOT / "src/Runtime/Maintenance/ServiceWork.cs").read_text(encoding="utf-8")
native_ui = (WORK / "OperationCanvasController.cs").read_text(encoding="utf-8-sig")
native_pool = (WORK / "ListManagerBase.cs").read_text(encoding="utf-8-sig")
manifest = (GAME / "TerraInvicta_Data/StreamingAssets/AssetBundles/operations.manifest").read_text()
check("native aircraft operation icon has both states", all("ICO_LaunchSTOInterceptorsOperation_" + state + ".png" in manifest for state in ("on", "off")))
check("native operation hook and actor field exist", "private void UpdateOperationBar()" in native_ui and "private TIGameState actorState;" in native_ui)
check("native pool destroys excess transform children", "Destroy(base.transform.GetChild(num).gameObject)" in native_pool)
check("extra button detached before native pool rebuild", "private static void Prefix(OperationCanvasController __instance)" in ui and "panel.DetachLauncher();" in ui)
batch = (ROOT / "src/Runtime/Maintenance/FleetAircraftService.cs").read_text(encoding="utf-8")
check("only owned carrier fleets expose new entry", "fleet.faction != controller.activePlayer" in ui and "CarrierInventory.Complement(x.ID.ToString()) != null" in batch)
check("button event cannot confirm copied native operation", "button.onClick = new Button.ButtonClickedEvent();" in ui and "button.onClick.AddListener(Open);" in ui)
check("UI-only operation is not a native template", "AircraftServiceOperation : IOperation" in ui and "return null; }\n        public OperationTiming" in ui and "OperationsManager." not in ui)
check("paid legacy day gates preserved", "x.lastProcessedDay < day" in runtime and "if (day <= job.lastProcessedDay) return false;" in ledger)
check("single station allocation inside one atomic transaction", '.GroupBy(x => x.habId)' in runtime and "ServiceWork.FairShares(demand, facilities * ServiceWork.HoursPerDay)" in runtime)
check("only running completed shipbuilding facilities count", "x.completed && x.active" in runtime and "x.moduleTemplate.allowsShipConstruction" in runtime)
check("native build queues never mutated by service", "nShipyardQueues" not in runtime)
check("24 hour per-aircraft cap applied before work", "internal const double HoursPerDay = 24.0;" in ledger and "double perAircraftHours = HoursPerDay)" in ledger and "Math.Min(perAircraftHours, remaining)" in ledger and "state.AdvanceWork(allowance)" in ledger)
check("fleet quote retains explicit paid confirmation", 'L(UI.AviationText.T("支付并整备全舰队"), "Pay and service fleet")' in ui and "FleetAircraftService.Start(fleet, controller.activePlayer, accepted);" in ui)

shares = allocation({"a": 96, "b": 48, "short": 4, "paused": 0}, 48)
check("independent model: fair station sharing and short-job reallocation", all(abs(shares[k] - v) < 1e-8 for k, v in {"a": 22, "b": 22, "short": 4, "paused": 0}.items()))
check("independent model: single aircraft not accelerated by extra yards", forecast({"a": [50]}, 8)["days"] == 3)
check("independent model: parallel facilities service separate aircraft", forecast({"a": [50, 30]}, 2)["days"] == 3)
check("independent model: serial compatibility remains four daily ticks", forecast({"a": [50, 30]}, 1)["days"] == 4)
check("independent model: partial completion reuses same-day budget", abs(forecast({"a": [4, 30]}, 2)["dailyHoursUsed"][1] - 28) < 1e-8)

before = hashlib.sha256(SOURCE.read_bytes()).hexdigest()
document = read_json(SOURCE)
index = {str(row["Key"]["value"]): row["Value"] for rows in document["gamestates"].values() for row in rows}
inventory = document["CarrierOperationsInventory"]["payload"]
templates = {row["dataName"]: row for row in read_json(GAME / "TerraInvicta_Data/StreamingAssets/Templates/TIHabModuleTemplate.json")}
jobs = inventory["serviceJobs"]
check("user save has one existing paid job", len(jobs) == 1 and bool(jobs[0]["paidResources"]))
job = jobs[0]
owner = next(c for c in inventory["carriers"] if c["shipId"] == job["shipId"])
craft = {a["aircraftId"]: a for h in owner["hangars"] for a in h["aircraft"]}
faction = index[job["factionId"]]
yards = []
for queue in faction["nShipyardQueues"]:
    module = index[str(queue["Key"]["value"])]
    sector = index[str(module["sector"]["value"])]
    if str(sector["hab"]["value"]) != job["habId"]:
        continue
    template = templates[module["templateName"]]
    active = module["constructionCompleted"] and module["powered"] and not module["destroyed"] and not module["decommissioning"]
    yards.append({"id": str(queue["Key"]["value"]), "template": module["templateName"], "active": active,
                  "allowsShipConstruction": template["allowsShipConstruction"], "nativeQueuedShips": len(queue["Value"])})
facilities = sum(y["active"] and y["allowsShipConstruction"] for y in yards)
hours = [craft[key]["repairHours"] for key in job["aircraftIds"]]
model = forecast({job["shipId"]: hours}, facilities)
check("all sixteen paid service targets retained", len(hours) == 16 and len(set(job["aircraftIds"])) == 16)
check("saved paid job starts tomorrow, not on load day", job["lastProcessedDay"] == 20450715)
check("original saved archive is unchanged", hashlib.sha256(SOURCE.read_bytes()).hexdigest() == before)
result = {"readOnly": True, "validation": "Native/source contracts, independent scheduling model, and actual saved ledger; no compiled C# execution or in-game UI test.",
          "sourceSHA256": before, "checks": checks, "passed": all(x["passed"] for x in checks),
          "userJob": {"shipId": job["shipId"], "habId": job["habId"], "lastProcessedDay": job["lastProcessedDay"],
                      "paidResourcesRetained": job["paidResources"], "aircraft": len(hours), "remainingHours": sum(hours),
                      "operationalFacilities": facilities, "yards": yards, "forecast": model,
                      "earliestUninterruptedCompletionDate": str(datetime.date(2045, 7, 15) + datetime.timedelta(days=model["days"]))}}
(WORK / "parallel-service-audit.json").write_text(json.dumps(result, ensure_ascii=False, indent=2), encoding="utf-8")
print(json.dumps(result["userJob"], ensure_ascii=False, indent=2))
