"""Audit the shipyard/MC/supply integration without running Unity or editing saves.

Content checks are intentionally independent expected values for all six hulls.
Source contracts verify that the native space/Earth/mixed payment paths still
charge the initial aircraft, while only hull construction sets their duration.
"""
from __future__ import annotations

import argparse
import json
from pathlib import Path


ROOT = Path(__file__).resolve().parents[2]
parser = argparse.ArgumentParser()
parser.add_argument("--runtime-only", action="store_true", help="Run source checks before content is regenerated")
args = parser.parse_args()
checks = []


def text(relative):
    return (ROOT / relative).read_text("utf-8-sig")


def check(name, passed):
    assert passed, name
    checks.append(name)


economics = text("src/Runtime/Inventory/CarrierEconomics.cs")
supply = text("src/Runtime/Inventory/CarrierSupply.cs")
settings = text("src/Runtime/RuntimeSettings.cs")
native = text("work/design-round3/hangar/TISpaceShipTemplate.cs")
construction = text("work/carrier-feasibility/sto/TIFactionState.cs")
old_setting_keys = ("LightCarrierSupplySorties", "FleetCarrierSupplySorties", "CapitalCarrierSupplySorties")

check("resource quote retains detached cost and full four-aircraft payment",
      "new TIResourcesCost(result)" in economics and
      "augmented.AddCost(kind, (float)(resource.Value * HangarState.Capacity))" in economics)
check("carrier economics cannot add or overwrite construction duration",
      all(token not in economics for token in ("AddToCompletionTime_Days", "SetCompletionTime_Days",
          "AircraftConstructionDays", "CarrierEarthConstructionDuration")))
check("space payment is the only aircraft-construction resource hook",
      '[HarmonyPatch(typeof(TISpaceShipTemplate), "spaceResourceConstructionCost")]' in economics and
      '[HarmonyPatch(typeof(TISpaceShipTemplate), "earthResourceConstructionCost")]' not in economics)
earth = native.split("public TIResourcesCost earthResourceConstructionCost(", 1)[1].split(
    "public static TIResourcesCost MixedResourceConstructionCost(", 1)[0]
check("native Earth quote converts augmented resource price then sets native duration",
      earth.index("spaceResourceConstructionCost") < earth.index("replaceableSpaceResources") <
      earth.index("SetCompletionTime_Days"))
queue = construction.split("public bool AddShipToShipyardQueue(", 1)[1].split(
    "public void RemoveShipFromShipyardQueue(", 1)[0]
check("native mixed-resource queue also starts from augmented space quote",
      queue.index("spaceResourceConstructionCost") < queue.index("MixedResourceConstructionCost") <
      queue.index("new ShipConstructionQueueItem"))
check("single-plane snapshots retain construction hours for future repairs and replacements",
      "constructionHours = snapshot.ConstructionHours" in text("src/Runtime/Inventory/CarrierInventory.cs") and
      "aircraft.installed.constructionHours * aircraft.damage" in supply)
check("zero additional MC is a valid content rule", "control < 0" in economics and "control <= 0" not in economics)
check("reserve is derived from theoretical utility capacity",
      "hull.GetAllSlotsOfType(ShipModuleSlotType.Utility).Count * HangarState.Capacity" in supply and
      "return fullReserve ? maximumAircraft : maximumAircraft / 2;" in supply)
check("legacy three-tier settings no longer override hull reserve",
      all(key not in settings + supply for key in old_setting_keys))
check("refill continues to prioritize healthy survivors and charge each completed aircraft",
      ".OrderBy(x => x.damage > 0 || x.repairHours > 0 || x.pending != null)" in supply and
      "carrier.resupplyRemaining--;" in supply and
      supply.index("AddResources(carrier.resupplyDebtResources") < supply.index("RefillAircraft(aircraft);"))
refill = supply.split("internal static void RefillAircraft(", 1)[1].split(
    "internal static int ResupplySurvivors(", 1)[0]
check("passive supplies do not heal or replace aircraft",
      all("aircraft." + field + " =" not in refill for field in (
          "damage", "repairHours", "refitHours", "requiresRebuild", "installed", "pending")))

if not args.runtime_only:
    hulls = {h["dataName"]: h for h in json.loads(text("content/dev/Templates/TIShipHullTemplate.json"))}
    expected = {
        "CO_LightCarrier": (6, 24, 3, 200),
        "CO_LightAviationWarship": (5, 10, 3, 200),
        "CO_FleetCarrier": (8, 32, 4, 240),
        "CO_AviationBattleship": (7, 14, 4, 240),
        "CO_Supercarrier": (10, 40, 5, 270),
        "CO_AviationCapitalShip": (8, 16, 5, 270),
    }
    for name, (slots, reserve, mc, days) in expected.items():
        hull = hulls[name]
        count = sum(s["moduleSlotType"] == "Utility" for s in hull["shipModuleSlots"])
        pure = name in ("CO_LightCarrier", "CO_FleetCarrier", "CO_Supercarrier")
        check(name + " maximum-complement supply", count == slots and count * (4 if pure else 2) == reserve)
        check(name + " native-tier hull MC and construction", hull["missionControl"] == mc and
              hull["consTier"] == 3 and hull["baseConstructionTime_days"] == days)
    for tier, days in enumerate((18, 24, 30, 36), 1):
        hull = hulls["CO_FighterT" + str(tier)]
        check("aircraft %d retains production work and zero MC" % tier,
              hull["baseConstructionTime_days"] == days and hull["missionControl"] == 0)
    rules = json.loads(text("content/config/carrier-content-rules.json"))
    check("all four hangars add zero MC", {r["tier"]: r["missionControlPerPair"]
          for r in rules["hangarPairs"]} == {1: 0, 2: 0, 3: 0, 4: 0})
    config = json.loads(text("src/Runtime/runtime.example.json"))
    check("packaged configuration does not retain stale reserve overrides",
          not any(key in config for key in old_setting_keys))

report = {"passed": len(checks), "runtimeOnly": args.runtime_only, "checks": checks,
          "validation": "Source/native contracts and generated content, no game or managed test execution."}
output = ROOT / "work/update-0110/economy-balance-audit.json"
output.parent.mkdir(parents=True, exist_ok=True)
output.write_text(json.dumps(report, ensure_ascii=False, indent=2) + "\n", "utf-8")
print(json.dumps({"passed": len(checks), "runtimeOnly": args.runtime_only, "report": str(output)}))
