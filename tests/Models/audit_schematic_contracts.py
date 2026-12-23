"""Verify installed native UI contracts and bundled art names; execute no game code."""
from __future__ import annotations

import argparse
import hashlib
import json
from pathlib import Path
import re

ROOT = Path(__file__).resolve().parents[2]


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--il", type=Path, default=ROOT / "work/implementation-ui/TISpaceShipTemplate.il")
    parser.add_argument("--game", type=Path,
                        default=Path(r"C:\Program Files (x86)\Steam\steamapps\common\Terra Invicta"))
    parser.add_argument("--output", type=Path)
    args = parser.parse_args()
    wanted = {
        "CombatantListItemController::SetDriveImage",
        "CombatantListItemController::SetRadiatorImage",
        "CombatantListItemController::SetRadiatorImageOn",
        "CombatantListItemController::SetRadiatorImageOff",
        "FleetsScreenController::UpdateIndividualDataScreen",
        "SpaceCombatCanvasController::SetSelectedShipPanel",
        "SpaceCombatCanvasController::SetSelectedShipRadiators",
        "AssetLoader::LoadAssetForImageAssignment",
    }
    bodies = {name: [] for name in wanted}
    large_asset_callers = []
    current = []
    with args.il.open(encoding="utf-8-sig") as source:
        for line in source:
            if line.lstrip().startswith(".method "):
                current = []
            current.append(line)
            if "} // end of method " in line:
                name = line.split("} // end of method ", 1)[1].strip()
                body = "".join(current)
                if name in wanted:
                    bodies[name].append(body)
                if any("callvirt instance string " + target in body for target in (
                    "TIDriveTemplate::largeCombatUIPath(", "TIRadiatorTemplate::largecombatUI_On(",
                    "TIRadiatorTemplate::largecombatUI_Off(",
                )):
                    large_asset_callers.append(name)
                current = []
    checks = []

    def check(name: str, passed: bool) -> None:
        checks.append({"contract": name, "passed": bool(passed)})

    for method in ("SetDriveImage", "SetRadiatorImage"):
        candidates = bodies["CombatantListItemController::" + method]
        for parameter in ("TISpaceShipTemplate template", "TISpaceShipState shipState"):
            selected = [body for body in candidates
                        if parameter in " ".join(body.split("{", 1)[0].split())
                        and "UnityEngine.UI.Image" in body.split("{", 1)[0]]
            check(method + "(" + parameter + ", Image) is unique static target",
                  len(selected) == 1 and " static " in selected[0].split("{", 1)[0])
    for method in ("SetRadiatorImageOn", "SetRadiatorImageOff"):
        selected = [body for body in bodies["CombatantListItemController::" + method]
                    if "TISpaceShipState shipState" in " ".join(body.split("{", 1)[0].split())]
        check(method + " state overload is private static and loads an overlay",
              len(selected) == 1 and "private" in selected[0].split("{", 1)[0]
              and " static " in selected[0].split("{", 1)[0]
              and "AssetLoader::LoadAssetForImageAssignment" in selected[0])
    detail = bodies["FleetsScreenController::UpdateIndividualDataScreen"]
    check("All three native callers of large drive/radiator assets are covered",
          sorted(large_asset_callers) == sorted((
              "FleetsScreenController::UpdateIndividualDataScreen",
              "SpaceCombatCanvasController::SetSelectedShipPanel",
              "SpaceCombatCanvasController::SetSelectedShipRadiators")))
    check("Detail method loads hull, drive and radiator through the intercepted Image API",
          len(detail) == 1 and detail[0].count("AssetLoader::LoadAssetForImageAssignment") == 3
          and "FleetsScreenController::driveDamageControlImage" in detail[0]
          and "FleetsScreenController::radiatorDamageControlImage" in detail[0])
    for method, assignment_count in (("SetSelectedShipPanel", 2), ("SetSelectedShipRadiators", 2)):
        candidates = bodies["SpaceCombatCanvasController::" + method]
        check(method + " is unique zero-argument target using scoped Image assignments",
              len(candidates) == 1
              and re.search(r"void\s+" + method + r"\s*\(\s*\)", candidates[0]) is not None
              and candidates[0].count("AssetLoader::LoadAssetForImageAssignment") == assignment_count)
    assignment = bodies["AssetLoader::LoadAssetForImageAssignment"]
    check("Native assignment writes Sprite directly including missing/null results",
          len(assignment) == 1 and "Image imageToAssign" in " ".join(assignment[0].split("{", 1)[0].split())
          and assignment[0].count("UnityEngine.UI.Image::set_sprite") == 2)

    manifest = args.game / "TerraInvicta_Data/StreamingAssets/AssetBundles/ui_spacecombat.manifest"
    content = manifest.read_text(encoding="utf-8-sig")
    assets = {Path(line[2:].strip()).stem for line in content.splitlines()
              if line.startswith("- ") and line.lower().endswith(".png")}
    prefixes = ("OBJ_battle_hydra_MS", "OBJ_battle_earth_JET")
    for prefix in prefixes:
        required = {prefix} | {prefix + "_" + part + "_" + damage
                               for part in ("head", "mid", "tail") for damage in ("A", "B", "C")}
        check(prefix + " complete original hull/damage illustrations exist", required <= assets)
        check(prefix + " has no separate mini drive/radiator assets",
              not any(name.startswith(prefix + "_mini_") for name in assets))

    patch = (ROOT / "src/Runtime/Models/ShipSchematicPatches.cs").read_text(encoding="utf-8-sig")
    identity = (ROOT / "src/Runtime/RuntimeSettings.cs").read_text(encoding="utf-8-sig")
    check("Identity gate includes the six explicit carrier hulls and four aircraft",
          "CarrierHullIdentity.IsCarrier(hull)" in patch and
          set(re.findall(r'case "([^"]+)"', patch)) ==
          {"CO_FighterT1", "CO_FighterT2", "CO_FighterT3", "CO_FighterT4"} and
          set(re.findall(r'case "([^"]+)"', identity.split("public static class AircraftIdentity")[0])) ==
          {"CO_LightCarrier", "CO_LightAviationWarship", "CO_FleetCarrier", "CO_AviationBattleship",
           "CO_Supercarrier", "CO_AviationCapitalShip"})
    check("Gate also verifies both original schematic and model resources",
          all(value in patch for value in (
              "ui_spacecombat/OBJ_battle_hydra_MS", "ui_spacecombat/OBJ_battle_earth_JET",
              "ships/AlienMothership", "ships/STOFighter", "Main.Active")))
    check("Detail context restores in Harmony finalizer and preserves exception",
          "private static Exception Finalizer" in patch
          and "CarrierSchematicArt.CurrentDetail = __state;" in patch
          and "return __exception;" in patch)
    check("Detail assignment is limited to exact scoped Image instances",
          "imageToAssign == scope.Drive || imageToAssign == scope.Radiator" in patch)
    check("Both combat direct-image callers use an exception-safe nested scope",
          all(value in patch for value in (
              'typeof(SpaceCombatCanvasController), "SetSelectedShipPanel", Type.EmptyTypes',
              'typeof(SpaceCombatCanvasController), "SetSelectedShipRadiators", Type.EmptyTypes',
              "Drive = __instance.selectedShipDrive", "Radiator = __instance.selectedShipRadiators",
              "CarrierSchematicArt.DetailScope scope = CarrierSchematicArt.CurrentDetail;",
              "CarrierSchematicArt.Hide(scope.Drive);", "CarrierSchematicArt.Hide(scope.Radiator);")))
    check("Previously hidden pooled Images restore their own active state",
          "ConditionalWeakTable<Image, HiddenImageState>" in patch
          and "Hidden.Remove(image);" in patch and "SetActive(state.WasActive)" in patch)
    report = {
        "validation": "static-schematic-native-contracts",
        "passed": all(item["passed"] for item in checks), "contracts": checks,
        "resourceManifestSHA256": hashlib.sha256(manifest.read_bytes()).hexdigest().upper(),
        "largeAssetCallers": large_asset_callers,
        "gameCodeExecuted": False, "harmonyApplicationTested": False,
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
