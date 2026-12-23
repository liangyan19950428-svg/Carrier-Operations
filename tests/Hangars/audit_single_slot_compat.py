"""Read-only source/template/save compatibility audit; does not execute game code."""
from pathlib import Path
import gzip
import hashlib
import json
import re

ROOT = Path(__file__).resolve().parents[2]
GAME = Path(r"C:\Program Files (x86)\Steam\steamapps\common\Terra Invicta")
INSTALLED = GAME / "Mods/Enabled/Carrier Operations Integration Preview"
SAVE = Path.home() / "Documents/My Games/TerraInvicta/Saves/ExitSave.gz"


def source(name):
    return (ROOT / name).read_text(encoding="utf-8-sig")


def templates(folder, name):
    return {row["dataName"]: row for row in json.loads((folder / name).read_text(encoding="utf-8-sig"))}


def section(text, first, last):
    return text.split(first, 1)[1].split(last, 1)[0]


checks = []


def check(name, condition):
    assert condition, name
    checks.append(name)


layout = source("src/Runtime/Hangars/HangarPairLayout.cs")
designer = source("src/Runtime/Hangars/HangarDesigner.cs")
inventory = source("src/Runtime/Inventory/CarrierInventory.cs")
dto = source("src/Runtime/Inventory/InventoryData.cs")
backend = source("src/Runtime/Inventory/InventoryDeploymentBackend.cs")
economics = source("src/Runtime/Inventory/CarrierEconomics.cs")
runtime = source("src/Runtime/RuntimeSettings.cs")
check("exactly six eligible hull IDs", len(re.findall(r'case "CO_[^"]+"',
    section(runtime, "public static class CarrierHullIdentity", "public static class AircraftIdentity"))) == 6)
check("new installation checks carrier eligibility", "if (incoming && !CanInstallHangar(design))" in designer)
quote = section(inventory, "public static CarrierBlueprint QuoteBlueprint", "public static void PublishBinding")
check("old bound designs load before new hull eligibility gate", quote.index("if (saved != null)") < quote.index("!HangarDesigner.CanInstallHangar(design)"))
check("single-slot missing-mate sentinel accepted with duplicate protection",
      "mate >= -1" in inventory and "(mate == -1 || occupied.Add(mate))" in inventory)
check("new install never creates service module",
      'new HangarLayoutEntry(mate, "CO_HangarServiceT"' not in layout)
check("removing a legacy placeholder never removes its main",
      "IsService(target.Module) ? -1 : LegacyServiceSlot" in layout)
check("runtime distinguishes single hangar from existing paired damage",
      "if (hangar.mateSlot == -1) return true;" in backend and "ship.GetPartFunction(service) > 0f" in backend)
check("MC ignores service placeholders", "if (tier == 0 || service) continue;" in
      section(economics, "public static int BlueprintMissionControl", "internal static bool Applies"))
check("old snapshots may omit physics revision", "[JsonProperty(Required = Required.Default)]\n        public int physicsRevision;" in dto)
refresh = section(inventory, "private static void RefreshAircraftPhysics", "public static bool HasHangars")
check("frozen design resolved before physical recalculation", refresh.index("ResolveAircraft(saved, faction)") < refresh.index("design.CacheTemplateValues(true)"))
check("physical refresh changes only mass caches and cache revision",
      set(re.findall(r"saved\.(\w+)\s*=(?!=)", refresh)) == {"wetMassTons", "propellantMassTons", "physicsRevision"})
reconcile = section(inventory, "public static void Reconcile", "private static void RefreshAircraftPhysics")
check("reconciliation commits detached validated physics ledger",
      "Validate(copy);\n            lock (Gate) Commit(copy);" in reconcile)
check("reconciliation creates no aircraft, charges no costs, advances no service jobs",
      not any(x in reconcile for x in ["new StoredAircraft", "PayCost(", "repairHours =", "lastProcessedDay =", ".aircraft.Add("]))

new_templates = ROOT / "content/dev/Templates"
new_hulls = templates(new_templates, "TIShipHullTemplate.json")
old_hulls = templates(INSTALLED, "TIShipHullTemplate.json")
new_modules = templates(new_templates, "TIUtilityModuleTemplate.json")
old_modules = templates(INSTALLED, "TIUtilityModuleTemplate.json")
check("existing carrier slot indices and locations unchanged",
      old_hulls["CO_Supercarrier"]["shipModuleSlots"] == new_hulls["CO_Supercarrier"]["shipModuleSlots"])
for tier in range(1, 5):
    main, service = f"CO_HangarT{tier}", f"CO_HangarServiceT{tier}"
    for field in ("mass_tons", "crew", "powerRequirement_MW"):
        check(f"T{tier} {field} conserved across a legacy pair",
              new_modules[main].get(field, 0) + new_modules[service].get(field, 0) ==
              old_modules[main].get(field, 0) + old_modules[service].get(field, 0))
        check(f"T{tier} legacy service {field} is zero", new_modules[service].get(field, 0) == 0)
    check(f"T{tier} main is complete hangar", new_modules[main]["mass_tons"] == 200 and new_modules[main]["crew"] == 12)

original = SAVE.read_bytes()
save = json.loads(gzip.decompress(original).decode("utf-8-sig"))
ledger = save["CarrierOperationsInventory"]["payload"]
factions = {str(item["Key"]["value"]): item["Value"] for item in save["gamestates"]["PavonisInteractive.TerraInvicta.TIFactionState"]}
design_lookup = {(fid, d["dataName"]): d for fid, f in factions.items() for d in f["shipDesigns"]}
checked_snapshots = 0
checked_airport_blueprints = 0
for blueprint in ledger["blueprints"]:
    # Airports have logical squadron berths, not a native ship-design identity.
    # Keep their frozen-aircraft checks below; ship slot geometry only applies to ships.
    if blueprint.get("stationModuleId"):
        check("airport binding retains facility generation", bool(blueprint.get("stationGeneration")))
        check("airport squadrons have no ship service slot", all(h["mateSlot"] == -1 for h in blueprint["hangars"]))
        checked_airport_blueprints += 1
        continue
    design = design_lookup[blueprint["factionId"], blueprint["designId"]]
    hull = new_hulls[design["hullName"]]
    utilities = [i for i, slot in enumerate(hull["shipModuleSlots"]) if slot["moduleSlotType"] == "Utility"]
    entries = {entry["slot"]: entry["moduleName"] for entry in design["moduleTemplateEntries"]}
    occupied = set()
    for hangar in blueprint["hangars"]:
        slot, mate, tier = hangar["slot"], hangar["mateSlot"], hangar["tier"]
        check(f"saved main {slot} remains a utility slot", slot in utilities and slot not in occupied)
        check(f"saved main {slot} retains tier", entries[slot] == f"CO_HangarT{tier}")
        occupied.add(slot)
        if mate >= 0:
            check(f"saved service {mate} remains original paired slot", mate in utilities and mate not in occupied and
                  utilities[utilities.index(slot) ^ 1] == mate and entries[mate] == f"CO_HangarServiceT{tier}")
            occupied.add(mate)

for carrier in ledger["carriers"]:
    for hangar in carrier["hangars"]:
        check("saved hangar retains at most four aircraft", len(hangar["aircraft"]) <= 4)
        for aircraft in hangar["aircraft"]:
            for frozen in [aircraft["installed"], aircraft["pending"]]:
                if frozen is None:
                    continue
                design = design_lookup[carrier["factionId"], frozen["nativeDesignId"]]
                payload = json.loads(frozen["payload"])
                check("frozen equipment identity resolves", payload["nativeDesignId"] == design["dataName"] and
                      payload["hullName"] == design["hullName"] and frozen["revision"] == design["refitIteration"])
                slots = new_hulls[design["hullName"]]["shipModuleSlots"]
                for field, kind in [("moduleTemplateEntries", "Utility"), ("noseWeaponTemplateEntries", "NoseHardPoint"), ("hullWeaponTemplateEntries", "HullHardPoint")]:
                    check("saved aircraft equipment slot IDs remain compatible",
                          all(slots[e["slot"]]["moduleSlotType"] == kind for e in design[field]))
                checked_snapshots += 1

check("original save bytes remain unchanged", SAVE.read_bytes() == original)
report = {"scope": "static source/template and read-only existing-save audit; not Unity gameplay execution",
          "save": str(SAVE), "save_sha256": hashlib.sha256(original).hexdigest(),
          "checked_aircraft_snapshots": checked_snapshots, "checked_airport_blueprints": checked_airport_blueprints,
          "passed": len(checks), "checks": checks,
          "legacy_behavior": "Old service placeholders retain their slot and damage; no automatic inventory migration. New hangars use mateSlot=-1. Only physical mass caches refresh on load."}
Path(__file__).with_name("single-slot-compat-audit.json").write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding="utf-8")
print(f"PASS: {len(checks)} source/template/save checks; {checked_snapshots} frozen aircraft; save unchanged.")
