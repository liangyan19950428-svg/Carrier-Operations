"""Read-only compatibility checks against the installed game, without loading the mod."""
import argparse
import concurrent.futures
import hashlib
import json
import pathlib
import re
import os
import subprocess

parser = argparse.ArgumentParser()
parser.add_argument("--assembly", default=r"C:\Program Files (x86)\Steam\steamapps\common\Terra Invicta\TerraInvicta_Data\Managed\Assembly-CSharp.dll")
parser.add_argument("--ilspy", default=os.environ.get("ILSPY_DLL", str(pathlib.Path(__file__).resolve().parents[3] / "90-Shared-Tools/work/engine/ilspycmd/tools/net8.0/any/ilspycmd.dll")))
args = parser.parse_args()
assembly = pathlib.Path(args.assembly)
types = {
    "fleets": "PavonisInteractive.TerraInvicta.FleetsScreenController",
    "faction": "PavonisInteractive.TerraInvicta.TIFactionState",
    "design": "TISpaceShipTemplate",
    "slot": "PavonisInteractive.TerraInvicta.UI.ShipModuleDragDestination",
    "obsolete": "PavonisInteractive.TerraInvicta.Actions.ToggleObsoleteShipDesignAction",
    "module_entry": "ModuleDataTemplateEntry",
    "fire_entry": "FireModeDataTemplateEntry",
}

def decompile(item):
    key, typename = item
    result = subprocess.run(
        ["dotnet", args.ilspy, "-t", typename, str(assembly)],
        check=True, capture_output=True, text=True, encoding="utf-8")
    return key, result.stdout

with concurrent.futures.ThreadPoolExecutor(max_workers=3) as executor:
    sources = dict(executor.map(decompile, types.items()))

checks = []
def check(name, condition):
    if not condition:
        raise AssertionError(name)
    checks.append(name)
    print("PASS " + name)

methods = [
    "AllowedShipHulls", "PopulateClassSelectionDropdown", "OnClassSelectionDropdownChanged",
    "LoadExistingShipTemplate", "ResetDesigner", "LoadShipTemplateIntoUI",
    "FilterAvailableShipModules", "UpdateShipDesignDataPanelAndImage",
    "UpdateModuleDataPanel", "OnSaveDesignClicked", "SaveDesign", "OnAutodesignSelected",
    "UpdateConstructionManager", "PopulateRoleDropdown", "RefreshModuleTableWidths",
]
for method in methods:
    check("native FleetsScreenController." + method,
          re.search(r"(?:public|private)\s+(?:static\s+)?[\w<>]+\s+" + method + r"\(", sources["fleets"]) is not None)
for field in ["refitting", "shipDesignInProgress", "shipModuleListItems",
              "shipModuleListItemsB", "hullDropdownValues"]:
    check("native private UI field " + field,
          re.search(r"private\s+[^;\n]+\s+" + field + r"(?:\s*=|;)", sources["fleets"]) is not None)
for method in ["OnIncreasePressed", "OnDecreasePressed", "OnAmountChanged", "UpdateSpinnerValue"]:
    check("native drive control " + method, ("void " + method + "(") in sources["slot"])
check("native module entries are copied by value", "public struct ModuleDataTemplateEntry" in sources["module_entry"])
check("native fire-mode entries are copied by value", "public struct FireModeDataTemplateEntry" in sources["fire_entry"])
check("faction saves contain every ship design",
      "foreach (TISpaceShipTemplate shipDesign in shipDesigns)" in sources["faction"]
      and "TemplateManager.Add(shipDesign, typeof(TISpaceShipTemplate), replaceDuplicate: true)" in sources["faction"])
check("automatic cleanup respects CanDeleteDesign",
      "shipTemplate.CanDeleteDesign" in sources["design"]
      and "x.shipDesigns.Contains(shipTemplate)" in sources["design"])
check("native obsolete action exposes IDs",
      "public GameStateID factionID;" in sources["obsolete"]
      and "public string shipDesignDataName;" in sources["obsolete"])
check("native construction queue return type", "public bool AddShipToShipyardQueue(" in sources["faction"])
check("native armor cap API", "public int GetMaxAllowedArmorBySlot(" in sources["design"])

il = subprocess.run(
    ["dotnet", args.ilspy, "-il", "-t", types["fleets"], str(assembly)],
    check=True, capture_output=True, text=True, encoding="utf-8").stdout
end_marker = "} // end of method FleetsScreenController::UpdateConstructionManager"
end = il.index(end_marker)
start = il.rfind("\t.method ", 0, end)
method_il = il[start:end]
check("construction list transpiler has exactly one shipDesigns field-read anchor",
      len(re.findall(r"ldfld[^\n]*TIFactionState::shipDesigns\b", method_il)) == 1)

report = {
    "assembly_sha256": hashlib.sha256(assembly.read_bytes()).hexdigest(),
    "checks_passed": len(checks),
    "checks": checks,
    "scope": "Read-only native API/IL compatibility audit. No Harmony execution, game UI test, or save mutation.",
}
pathlib.Path(__file__).with_name("native-contract-results.json").write_text(
    json.dumps(report, indent=2, ensure_ascii=False), encoding="utf-8")
print(f"RESULT: {len(checks)} compatibility checks passed.")
