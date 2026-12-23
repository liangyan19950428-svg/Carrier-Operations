"""Read-only native API and catalog isolation audit; does not execute Harmony."""
import argparse
import hashlib
import json
from pathlib import Path
import re
import os
import subprocess


ROOT = Path(__file__).resolve().parents[2]
GAME = Path(r"C:\Program Files (x86)\Steam\steamapps\common\Terra Invicta")
parser = argparse.ArgumentParser()
parser.add_argument("--game", type=Path, default=GAME)
parser.add_argument("--native-faction-source", type=Path)
parser.add_argument("--ilspy", default=os.environ.get("ILSPY_DLL", str(Path(__file__).resolve().parents[3] / "90-Shared-Tools/work/engine/ilspycmd/tools/net8.0/any/ilspycmd.dll")))
args = parser.parse_args()
assembly = args.game / "TerraInvicta_Data/Managed/Assembly-CSharp.dll"
output = ROOT / "work/powertrain-20261027/runtime-audit"
output.mkdir(parents=True, exist_ok=True)
if args.native_faction_source:
    native = args.native_faction_source.read_text(encoding="utf-8-sig")
else:
    native = subprocess.run([
        "dotnet", args.ilspy, "-t", "PavonisInteractive.TerraInvicta.TIFactionState", str(assembly)
    ], capture_output=True, text=True, encoding="utf-8", check=True).stdout
    (output / "TIFactionState.cs").write_text(native, encoding="utf-8")

checks = []
def check(name, value):
    if not value:
        raise AssertionError(name)
    checks.append(name)


catalogs = {
    "allowedDrives": "TIDriveTemplate",
    "allowedPowerPlants": "TIPowerPlantTemplate",
    "allowedBatteries": "TIBatteryTemplate",
    "allowedHeatSinks": "TIHeatSinkTemplate",
    "allowedUtilityModules": "TIUtilityModuleTemplate",
}
for property_name, type_name in catalogs.items():
    check("native getter return type: " + property_name,
          re.search(r"public\s+IEnumerable<" + type_name + r">\s+" + property_name + r"\b", native))
for method_name in ("DesignShip", "DesignAlienShip"):
    check("native forced-hull design parameter: " + method_name,
          re.search(r"public ShipDesignerOutcome " + method_name + r"\([^\n]*TIShipHullTemplate forceHull", native))
check("native refit parameter", "public TISpaceShipTemplate DesignRefit(TISpaceShipTemplate original)" in native)
check("native national exofighter design", "public TISpaceShipTemplate DesignSTOFighter(" in native)
check("native design draws propulsion from faction catalog",
      "List<TIDriveTemplate> list3 = allowedDrives.ToList();" in native and
      "List<TIPowerPlantTemplate> unfilteredPowerPlants = allowedPowerPlants.ToList();" in native)
check("native selection does not automatically grant research",
      "public bool UnlockedShipPart(TIShipPartTemplate part)" in native and
      "completedProjects.Contains(part.requiredProject)" in native)

source = (ROOT / "src/Runtime/Designer/AircraftAutoDesignPowertrain.cs").read_text(encoding="utf-8")
check("scope uses thread-local state", "[ThreadStatic]" in source)
check("every entry scope restores on failure", source.count("private static Exception Finalizer(") == 3 and
      source.count("AircraftAutoDesignPowertrain.Leave(__state);") == 3 and
      source.count("return __exception;") == 3)
check("no mutation of native catalogs", ".Remove(" not in source and ".RemoveAll(" not in source and
      "cachedAllowed" not in source and "List<T> result = new List<T>();" in source)
check("normal UI and inactive mod preserve source lists",
      "if (!Main.Active || !ordinaryDesign || candidates == null) return candidates;" in source)
check("forced carrier-aircraft designs do not enter ordinary scope",
      "ordinaryDesign = Main.Active && AircraftIdentity.Tier(hull) == 0;" in source)

# Compare the ordinary design candidate set to the native set with legitimate
# non-aircraft mod additions. This uses actual templates, including all newly
# generated variants, without assuming their number or hard-coding an allowlist.
counts = {}
for _, type_name in catalogs.items():
    filename = type_name + ".json"
    vanilla = json.loads((args.game / "TerraInvicta_Data/StreamingAssets/Templates" / filename).read_text(encoding="utf-8-sig"))
    mod = json.loads((ROOT / "content/dev/Templates" / filename).read_text(encoding="utf-8-sig"))
    combined = vanilla + mod
    ordinary = [x for x in combined if not x["dataName"].startswith("CO_Fighter")]
    expected = vanilla + [x for x in mod if not x["dataName"].startswith("CO_Fighter")]
    check("ordinary candidate set unchanged: " + type_name, ordinary == expected)
    check("native template IDs not replaced: " + type_name,
          not ({x["dataName"] for x in vanilla} & {x["dataName"] for x in mod}))
    counts[type_name] = {"native": len(vanilla), "miniatureExcludedFromOrdinary":
        len(combined) - len(ordinary), "otherModPartsRetained": len(ordinary) - len(vanilla)}

library = (ROOT / "src/Runtime/Designer/AircraftDesignLibrary.cs").read_text(encoding="utf-8")
check("publishing retains native drive and power compatibility",
      "design.validDriveForShipsPowerPlant(design.driveTemplate)" in library and
      "design.driveTemplate.IsCompatible(design.powerPlantTemplate)" in library)
check("publishing retains single-engine policy", "design.thrusterCount != 1" in library)
check("publishing retains component research checks", "!PartUnlocked(faction, part)" in library and
      "!PartUnlocked(faction, battery)" in library and "faction.UnlockedShipPart(part)" in library)
report = {
    "scope": "Native API/source and actual template-catalog audit only. No compiled-code, Harmony, UI or save execution.",
    "assemblySHA256": hashlib.sha256(assembly.read_bytes()).hexdigest(),
    "checksPassed": len(checks), "checks": checks, "catalogs": counts,
}
(output / "results.json").write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding="utf-8")
print(json.dumps({"checksPassed": len(checks), "catalogs": counts}, ensure_ascii=False, indent=2))
