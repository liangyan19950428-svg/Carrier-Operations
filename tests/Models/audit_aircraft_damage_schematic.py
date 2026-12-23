"""Check native UI callers and collision-free aircraft damage-marker mappings.

This is a static asset/source contract check, not a Unity or Harmony execution.
"""
from __future__ import annotations

import argparse
import hashlib
import json
import re
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", type=Path)
    args = parser.parse_args()
    source_path = ROOT / "src/Runtime/Models/AircraftDamageSchematic.cs"
    source = source_path.read_text(encoding="utf-8-sig")
    native = (ROOT / "work/design-round3/launch/SpaceCombatCanvasController.cs").read_text(encoding="utf-8-sig")
    strategic = (ROOT / "work/model-pipeline/PavonisInteractive.TerraInvicta.FleetsScreenController.cs").read_text(encoding="utf-8-sig")
    checks = []

    def check(name: str, passed: bool) -> None:
        checks.append({"name": name, "passed": bool(passed)})

    def vector_array(name: str) -> list[tuple[int, int]]:
        body = source.split("Vector2Int[] " + name + " = {", 1)[1].split("};", 1)[0]
        return [tuple(map(int, pair)) for pair in re.findall(r"new Vector2Int\((\d+), (\d+)\)", body)]

    systems = {
        name: (int(x), int(y))
        for name, x, y in re.findall(
            r"case ShipSystem\.(\w+): position = new Vector2Int\((\d+), (\d+)\);", source
        )
    }
    weapons = vector_array("HullWeapons")
    utilities = vector_array("Utilities")
    nose_body = source.split("if (type == ShipModuleSlotType.NoseHardPoint)", 1)[1].split("Vector2Int[]", 1)[0]
    nose = tuple(map(int, re.search(r"new Vector2Int\((\d+), (\d+)\)", nose_body).groups()))
    native_system_body = native.split("public static Vector2Int GetSystemDamageControllerPosition", 1)[1].split("public void UpdateCommandPanel", 1)[0]
    check("All native system cases have an explicit aircraft marker", set(systems) == set(re.findall(r"case ShipSystem\.(\w+):", native_system_body)))
    check("System/weapon/utility marker cells are globally unique", len(set(systems.values()) | set(weapons) | set(utilities) | {nose}) == len(systems) + len(weapons) + len(utilities) + 1)
    check("Aircraft marker map uses existing native grid rows and right-hand jet columns", all(7 <= x <= 14 and 0 <= y <= 7 for x, y in list(systems.values()) + weapons + utilities + [nose]))
    check("Structure markers preserve the native separate bottom row", all(systems[name][1] == 7 for name in ("TailStructure", "CentralStructure", "NoseStructure")))
    check("Nose points are forward of central points and tail points", systems["TailStructure"][0] < systems["CentralStructure"][0] < systems["NoseStructure"][0])
    check("Scope is CO aircraft plus verified integrated native jet art", "AircraftIdentity.Tier(ship.hull) != 0" in source and "CarrierSchematicArt.UsesIntegratedArt(ship.hull)" in source)
    check("Unsupported inputs safely use native behavior", "if (!AircraftDamageSchematic.ModulePosition(ship, module, out mapped)) return true;" in source and "if (!AircraftDamageSchematic.SystemPosition(ship, shipSystem, out mapped)) return true;" in source and "default: return false;" in source)
    check("Markers are bound by original immutable slot identity rather than equipped-module order", "for (int i = 0; i < module.slotIndex; i++)" in source and "ship.hull.shipModuleSlots[i].moduleSlotType == type" in source)
    check("No image, native controller, click handler, or physics mutation", not any(token in source for token in ("SetActive(", ".sprite =", ".onClick", ".slotPosition =", ".transform.", "Destroy(", "Instantiate(")))
    check("Both native combat and strategic details call mapped module function", "masterDamageGridControllers[GetModuleDamageControllerPosition(selectedFriendlyShipState, item)]" in native and "masterDamageGridControllers[SpaceCombatCanvasController.GetModuleDamageControllerPosition(selectedShip, item)]" in strategic)
    check("Both native combat and strategic details call mapped system function", "masterDamageGridControllers[GetSystemDamageControllerPosition(selectedFriendlyShipState, shipSystem)]" in native and "masterDamageGridControllers[SpaceCombatCanvasController.GetSystemDamageControllerPosition(selectedShip, shipSystem)]" in strategic)
    check("Native grid retains all eight rows including structures", "if (num2 == 8)" in native)
    hulls = json.loads((ROOT / "content/dev/Templates/TIShipHullTemplate.json").read_text(encoding="utf-8-sig"))
    for hull in hulls:
        if not hull["dataName"].startswith("CO_Fighter"):
            continue
        kinds = [slot["moduleSlotType"] for slot in hull["shipModuleSlots"]]
        check(hull["dataName"] + " all current slots have dedicated marker capacity", kinds.count("NoseHardPoint") == 1 and kinds.count("HullHardPoint") <= len(weapons) and kinds.count("Utility") <= len(utilities))
        occupied = list(systems.values()) + weapons[:kinds.count("HullHardPoint")] + utilities[:kinds.count("Utility")] + [nose]
        check(hull["dataName"] + " fully equipped marker cells do not collide", len(set(occupied)) == len(occupied))

    # Determine whether the position helpers are also used by gameplay code.
    # Their only native consumers should remain the two UI panels.
    il_path = ROOT / "work/implementation-ui/TISpaceShipTemplate.il"
    callers = set()
    body = []
    with il_path.open(encoding="utf-8-sig") as handle:
        for line in handle:
            if line.lstrip().startswith(".method "):
                body = []
            body.append(line)
            if "} // end of method " not in line:
                continue
            current = "".join(body)
            if any("::" + method + "(" in current for method in ("GetModuleDamageControllerPosition", "GetSystemDamageControllerPosition")):
                callers.add(line.split("} // end of method ", 1)[1].strip())
            body = []
    check("Native helper call sites are UI-only", callers == {"SpaceCombatCanvasController::SetSelectedShipPanel", "FleetsScreenController::UpdateIndividualDataScreen"})

    report = {
        "validation": "static-aircraft-damage-schematic",
        "passed": all(c["passed"] for c in checks),
        "checks": checks,
        "nativeCallers": sorted(callers),
        "sourceSHA256": hashlib.sha256(source_path.read_bytes()).hexdigest().upper(),
        "nativeILSHA256": hashlib.sha256(il_path.read_bytes()).hexdigest().upper(),
        "gameCodeExecuted": False,
        "harmonyApplicationTested": False,
        "visualInGameTested": False,
    }
    serialized = json.dumps(report, indent=2)
    if args.output:
        args.output.parent.mkdir(parents=True, exist_ok=True)
        args.output.write_text(serialized, encoding="utf-8")
    print(serialized)
    if not report["passed"]:
        raise SystemExit(1)


if __name__ == "__main__":
    main()
