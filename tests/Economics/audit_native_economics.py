"""Local-source contracts only. Does not load or execute Unity/game/Harmony code."""
import hashlib
import json
from pathlib import Path

root = Path(__file__).resolve().parents[2]
paths = {
    "template": "work/design-round3/hangar/TISpaceShipTemplate.cs",
    "ship": "work/deployment/TISpaceShipState.cs",
    "faction": "work/carrier-feasibility/sto/TIFactionState.cs",
    "hab": "work/design-round3/station/TIHabState.cs",
    "fleet": "work/carrier-feasibility/payload/TISpaceFleetState.cs",
    "simulator": "work/deployment/SimulatedCombat.cs",
    "native_il": "work/implementation-ui/TISpaceShipTemplate.il",
    "rules": "content/config/carrier-content-rules.json",
}
source = {key: (root / path).read_text(encoding="utf-8-sig")
          for key, path in paths.items() if key != "native_il"}
economics = (root / "src/Runtime/Inventory/CarrierEconomics.cs").read_text(encoding="utf-8-sig")
construction = (root / "src/Runtime/Inventory/ConstructionPatches.cs").read_text(encoding="utf-8-sig")


def section(text, begin, end):
    return text.split(begin, 1)[1].split(end, 1)[0]


checks = []


def check(name, condition):
    assert condition, name
    checks.append({"name": name, "passed": True})


dry = section(source["template"], "public float dryMass_tons(", "public void SetDryMass_tons(")
check("native dry mass cache contains only native parts", "cachedDryMass_tons" in dry and "CO_" not in dry)
cost = section(source["template"], "public TIResourcesCost spaceResourceConstructionCost(",
               "public TIResourcesCost earthResourceConstructionCost(")
check("native construction cache copied before completion-time adjustment",
      cost.index("_spaceResourceConstructionCost = new TIResourcesCost(tIResourcesCost);") <
      cost.index("if (!skipConstructionTime)"))
check("native cached quotes are detached", "new TIResourcesCost(_spaceResourceConstructionCost)" in cost)
earth = section(source["template"], "public TIResourcesCost earthResourceConstructionCost(",
                "public static TIResourcesCost MixedResourceConstructionCost(")
check("earth quote converts augmented space resources then resets duration",
      earth.index("spaceResourceConstructionCost") < earth.index("replaceableSpaceResources") <
      earth.index("SetCompletionTime_Days"))
queue = section(source["faction"], "public bool AddShipToShipyardQueue(", "public void RemoveShipFromShipyardQueue(")
check("mixed construction converts full space quote before queue creation",
      queue.index("spaceResourceConstructionCost") < queue.index("MixedResourceConstructionCost") <
      queue.index("new ShipConstructionQueueItem"))
pay = section(source["faction"], "public bool AttemptInitiateShipConstruction(",
              "public void ShipConstructionQueueDailyUpdate(")
check("native payment sets work duration and costPaid", "daysToCompletion =" in pay and
      pay.index('resourcesCost.PayCost(this, "Ship Construction");') < pay.index("costPaid = true;"))
complete = section(source["faction"], "public void CompleteShipConstruction(", "public bool UnlockedShipPart(")
check("hab completion precedes fleet ownership and possible immediate combat",
      complete.index("shipyardIdx.hab.CompleteShipConstruction(tISpaceShipState);") <
      complete.index("TISpaceFleetState.CreateAtRunTime") < complete.index("InitiateCombat("))
check("new ship faction requires fleet ownership", "public TIFactionState faction => fleet?.faction;" in source["ship"])
check("native fleet factory assigns membership", "tISpaceFleetState.AddShipsToFleet(ships, null);" in source["fleet"])
check("native auto-resolution copies entity into dummy",
      "CopyShip = ship.template.CreateDummyShip();" in source["simulator"] and
      "CopyShip.BecomeCopyOf(ship);" in source["simulator"])
check("state getters return double", "public double dryMass_tons =>" in source["ship"] and
      "public double wetMass_kg =>" in source["ship"])

body = []
capturing = False
with (root / paths["native_il"]).open(encoding="utf-8-sig") as stream:
    for line in stream:
        if "instance void UpdatePropulsionValues (" in line:
            capturing = True
        if capturing:
            body.append(line)
        if capturing and "// end of method TISpaceShipState::UpdatePropulsionValues" in line:
            break
il = "".join(body)
check("exact four native propulsion template reads",
      il.count("TISpaceShipTemplate::get_wetMass_kg()") == 2 and
      il.count("TISpaceShipTemplate::get_wetMass_tons()") == 1 and
      il.count("TISpaceShipTemplate::dryMass_tons(bool)") == 1)
check("mod cost additions never overwrite native cache", "_spaceResourceConstructionCost" not in economics and
      "new TIResourcesCost(result)" in economics)
check("actual payload excludes destroyed and deployed aircraft",
      "!aircraft.requiresRebuild &&" in economics and "!aircraft.launched" in economics)
check("actual payload subtracts spent onboard aircraft propellant",
      "aircraft.installed.wetMassTons - aircraft.installed.propellantMassTons *" in economics and
      "(1.0 - aircraft.propellantFraction)" in economics)
check("mass refresh reconstructs actual mass", "ship.dryMass_kg + ship.propellant_tons * 1000.0" in economics)
check("completion context checks paid status and finished time",
      "!current.costPaid || current.isRefit || current.daysToCompletion > 0f" in construction)
check("no generic initialization grants inventory",
      '[HarmonyPatch(typeof(TISpaceShipState), "InitShip")]' not in construction and
      '[HarmonyPatch(typeof(TISpaceShipState), "CompleteShipInitialization")]' not in construction)
check("inventory grant requires exact paid ship fleet context",
      "Object.ReferenceEquals(ship.fleet, fleet)" in construction and
      "Object.ReferenceEquals(ship.template, permit.Item.shipDesign)" in construction and
      "CarrierInventory.CompletePaidConstruction(ship);" in construction)
check("completion finalizer always clears permit",
      "private static Exception Finalizer" in construction and "CarrierConstruction.Exit(__state);" in construction)
future = section(source["faction"], "public int GetFutureMissionControlfromUnderConstructionShips(",
                 "public void SetMissionControlUsageDataDirty(")
check("native future MC counts only hull cost", "num += item2.shipDesign.hullTemplate.missionControl;" in future)
predicate = "(!onlyPaidShips || item2.costPaid) && (!item2.isRefit || item2.originalSpaceShipState == null)"
check("future MC patch exactly preserves native paid and refit filter",
      predicate in future and predicate.replace("item2.", "item.") in economics)
fixed = section(economics, "internal static int ActualMissionControl(", "internal static double PayloadDifference(")
check("fixed infrastructure MC ignores aircraft inventory", "BlueprintMissionControl(ship.template)" in fixed and
      "PeekComplement" not in fixed and ".installed.missionControl" not in economics)
check("single-slot MC counts each unique main and ignores legacy services",
      "foreach (int slot in slots)" in economics and "modules.Count != 1" in economics and
      "if (tier == 0 || service) continue;" in economics and
      "HangarPairLayout.Tier(modules[0].moduleName, out service)" in economics)
rules = json.loads(source["rules"])
check("MC costs are read from all four content rules",
      {item["tier"]: item["missionControlPerPair"] for item in rules["hangarPairs"]} == {1: 0, 2: 0, 3: 0, 4: 0} and
      'pair["missionControlPerPair"]' in economics and "missionControlPerPair.TryGetValue(tier" in economics)
check("initial complement retains complete resource payment without additional work time",
      "resource.Value * HangarState.Capacity" in economics and
      "augmented.AddCost(kind" in economics and
      "AircraftConstructionDays" not in economics and "AddToCompletionTime_Days" not in economics and
      "SetCompletionTime_Days" not in economics)
check("Earth construction preserves native work and transport duration",
      "CarrierEarthConstructionDuration" not in economics and
      '[HarmonyPatch(typeof(TISpaceShipTemplate), "earthResourceConstructionCost")]' not in economics)
fleet_mc = section(source["fleet"], "public int MissionControlConsumption()", "public int GetFleetOrbitInterestLevel()")
check("native fleet bridge discount includes fixed ship MC addition",
      fleet_mc.index("ships.Sum((TISpaceShipState x) => x.missionControlConsumption)") <
      fleet_mc.index("FleetMissionControlMultiplier()"))
check("designer and raw fleet MC include same infrastructure total",
      'internal static class CarrierDesignMissionControlDisplay' in economics and
      'internal static class CarrierRawFleetMissionControl' in economics and
      "design.hullTemplate.missionControl + CarrierEconomics.BlueprintMissionControl(design)" in economics)


def sha256(path):
    digest = hashlib.sha256()
    with path.open("rb") as stream:
        for data in iter(lambda: stream.read(1024 * 1024), b""):
            digest.update(data)
    return digest.hexdigest()


dll = Path("C:/Program Files (x86)/Steam/steamapps/common/Terra Invicta/TerraInvicta_Data/Managed/Assembly-CSharp.dll")
report = {
    "scope": "static source/IL contracts only; no runtime or game execution",
    "passed": len(checks), "checks": checks,
    "assembly": {"path": str(dll), "sha256": sha256(dll)},
    "local_inputs_not_distributed": [{"path": path, "sha256": sha256(root / path)} for path in paths.values()],
}
Path(__file__).with_name("native-economics-audit.json").write_text(
    json.dumps(report, ensure_ascii=False, indent=2), encoding="utf-8")
print(f"{len(checks)} economics source/IL contracts passed (static only).")
