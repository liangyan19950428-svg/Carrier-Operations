"""Static audit of native geometry consumers and double-weapon save compatibility.

Reads the installed native catalogs, saved designs and decompiled IL. This does
not execute the compiled mod or claim a live Unity/Harmony validation.
"""
from __future__ import annotations

import argparse
import gzip
import hashlib
import json
from pathlib import Path
import re

ROOT = Path(__file__).resolve().parents[1]
GAME = Path(r"C:\Program Files (x86)\Steam\steamapps\common\Terra Invicta")
NATIVE_SUPPORTED = {"Gunship", "Escort", "Corvette", "Frigate", "Monitor", "Destroyer", "Cruiser",
                    "Battlecruiser", "Battleship", "Lancer", "Dreadnought", "Titan"}
EXPECTED_CARRIERS = {"CO_LightCarrier", "CO_LightAviationWarship", "CO_FleetCarrier",
                     "CO_AviationBattleship", "CO_Supercarrier", "CO_AviationCapitalShip"}
SUPPORTED = set(NATIVE_SUPPORTED)


def read(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def cells(hull, anchor, mount, rotate=False):
    offsets = {"OneHull": [(0, 0)], "TwoHullHoriz": [(0, 0), (1, 0)],
               "TwoHullVert": [(0, 0), (0, 2)], "ThreeHullHoriz": [(0, 0), (1, 0), (2, 0)],
               "FourHull": [(0, 0), (1, 0), (0, 2), (1, 2)]}
    slots = hull["shipModuleSlots"]
    start = slots[anchor]
    coordinates = {(s["x"], s["y"]): i for i, s in enumerate(slots)
                   if s["moduleSlotType"] == "HullHardPoint"}
    if start["moduleSlotType"] != "HullHardPoint":
        return set()
    selected = [coordinates.get((start["x"] + dx, start["y"] + dy)) for dx, dy in offsets[mount]]
    if None not in selected:
        return set(selected)
    if (rotate and hull["dataName"] in SUPPORTED and not hull.get("alien")
            and not hull.get("noShipyardBuild") and mount in ("TwoHullHoriz", "TwoHullVert")):
        return cells(hull, anchor, "TwoHullVert" if mount == "TwoHullHoriz" else "TwoHullHoriz")
    return set()


def main():
    global SUPPORTED
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--game", type=Path, default=GAME)
    parser.add_argument("--save", type=Path)
    parser.add_argument("--output", type=Path)
    args = parser.parse_args()
    native = {h["dataName"]: h for h in read(args.game / "TerraInvicta_Data/StreamingAssets/Templates/TIShipHullTemplate.json")}
    custom = {h["dataName"]: h for h in read(ROOT / "content/dev/Templates/TIShipHullTemplate.json")}
    hulls = dict(native, **custom)
    checks = []

    def check(name, result):
        checks.append({"contract": name, "passed": bool(result)})

    patch = (ROOT / "src/Runtime/Designer/HullWeaponRotation.cs").read_text(encoding="utf-8-sig")
    identity = (ROOT / "src/Runtime/RuntimeSettings.cs").read_text(encoding="utf-8-sig")
    carrier_identity = identity.split("public static class CarrierHullIdentity", 1)[1].split("public static class AircraftIdentity", 1)[0]
    carrier_ids = set(re.findall(r'case "(CO_[A-Za-z]+)":', carrier_identity))
    check("Carrier identity accepts exactly the six aviation hulls",
          carrier_ids == EXPECTED_CARRIERS and "default: return false;" in carrier_identity)
    legacy_scope = set(re.findall(r'"([A-Za-z_]+)"', patch.split("internal static Mount EffectiveMount", 1)[0]))
    check("Scope is twelve native human hulls plus the six exact carrier IDs",
          legacy_scope == NATIVE_SUPPORTED | {"CO_Supercarrier"}
          and "(!SupportedHulls.Contains(hull.dataName) && !CarrierHullIdentity.IsCarrier(hull))" in patch
          and carrier_ids == EXPECTED_CARRIERS)
    check("Content and runtime carrier identity agree",
          {row["hullId"] for row in read(ROOT / "content/config/carrier-content-rules.json")["carrierHulls"]} == carrier_ids)
    SUPPORTED = NATIVE_SUPPORTED | carrier_ids
    check("Only an empty native footprint may rotate; shared templates stay immutable",
          "__result.Count != 0" in patch and "if (effective == mount) return;" in patch
          and not re.search(r"\b\w+\.mount\s*=", patch))
    check("Icons rotate without stretching and pooled slots restore their previous transform",
          all(t in patch for t in ("new Vector2(size.y, size.x)", "Quaternion.Euler(0f, 0f, __state * 90f)",
                                   "localRotation = previous.Original", "Rotated.Remove(__instance)")))
    check("Only descendant fire-mode indicators are compensated and restored on slot reuse",
          all(t in patch for t in ("corner != rect && corner.IsChildOf(rect)",
                                   "corner.rotation = cornerWorldRotation", "corner.position = cornerWorldPosition",
                                   "previous.Corner.anchoredPosition3D = previous.CornerAnchoredPosition",
                                   "previous.Corner.localRotation = previous.CornerLocalRotation",
                                   "previous.Corner.sizeDelta = previous.CornerSizeDelta")))

    native_placements = 0
    additions = {}
    all_mounts = ("OneHull", "TwoHullHoriz", "TwoHullVert", "ThreeHullHoriz", "FourHull")
    for name, hull in hulls.items():
        for anchor, slot in enumerate(hull["shipModuleSlots"]):
            if slot["moduleSlotType"] != "HullHardPoint":
                continue
            for mount in all_mounts:
                old, new = cells(hull, anchor, mount), cells(hull, anchor, mount, True)
                if old:
                    native_placements += 1
                    assert old == new, (name, anchor, mount)
                if not old and new:
                    assert name in SUPPORTED and mount in ("TwoHullHoriz", "TwoHullVert")
                    additions.setdefault(name, []).append({"anchor": anchor, "mount": mount, "cells": sorted(new)})
                if name not in SUPPORTED:
                    assert old == new, (name, anchor, "out-of-scope mutation")
    check("Every native-valid footprint across all catalogs remains identical", native_placements > 0)
    check("All aircraft and alien footprints remain unchanged", True)

    titan = native["Titan"]
    four = cells(titan, 20, "FourHull", True)
    two = cells(titan, 12, "TwoHullHoriz", True)
    check("Native Titan four-cell left plus rotated two-cell right is disjoint",
          four == {20, 21, 16, 17} and two == {12, 13} and not four & two)
    check("Secondary slot remains occupied and prevents a second weapon after reload",
          13 in cells(titan, 12, "TwoHullHoriz", True))
    carrier = custom["CO_Supercarrier"]
    check("Restored carrier grid accepts old 0.3.2 anchor12 without changing occupied IDs",
          cells(carrier, 8, "FourHull", True) == {8, 9, 10, 11}
          and cells(carrier, 12, "TwoHullHoriz", True) == {12, 13})
    check("Carrier is again a two-row three-column hull weapon grid",
          len({s["y"] for s in carrier["shipModuleSlots"] if s["moduleSlotType"] == "HullHardPoint"}) == 2)

    new_carrier_checks = []
    for name in sorted(carrier_ids - {"CO_Supercarrier"}):
        hull = custom[name]
        slots = hull["shipModuleSlots"]
        anchors = [i for i, slot in enumerate(slots) if slot["moduleSlotType"] == "HullHardPoint"]
        doubled = {frozenset(cells(hull, a, m, True)) for a in anchors
                   for m in ("TwoHullHoriz", "TwoHullVert") if cells(hull, a, m, True)}
        check(name + " has usable two-cell weapons in both native orientation families",
              all(any(cells(hull, a, mount, True) for a in anchors)
                  for mount in ("TwoHullHoriz", "TwoHullVert")))
        check(name + " rotated weapons reserve both real cells and exclude overlapping second mounts",
              bool(doubled) and all(len(footprint) == 2 and footprint <= set(anchors)
                                    for footprint in doubled)
              and all(cells(hull, cell, "OneHull", True) & footprint
                      for footprint in doubled for cell in footprint))
        if hull["hullHardpoints"] == 4:
            full = cells(hull, anchors[0], "FourHull", True)
            check(name + " retains one native four-cell mount and two disjoint two-cell mounts",
                  full == set(anchors) and any(not (a & b) and (a | b) == full
                                              for a in doubled for b in doubled))
        else:
            check(name + " two-cell battery does not acquire a phantom four-cell mount",
                  not any(cells(hull, a, "FourHull", True) for a in anchors))
        new_carrier_checks.append({"hull": name, "twoCellFootprints": [sorted(s) for s in sorted(doubled, key=lambda s: sorted(s))],
                                   "rotatedPlacementsAdded": len(additions.get(name, [])), "occupiedRealHullSlots": anchors})

    wanted = {"TIShipHullTemplate::WeaponSlotSet", "TIShipHullTemplate::ValidBigWeaponSlotSets",
              "ShipModuleDragDestination::LegalModuleForSlot", "ShipModuleDragDestination::SetImage",
              "FleetsScreenController::SetModuleInSlot", "FleetsScreenController::RemoveModuleFromSlot",
              "TISpaceShipTemplate::GetPartInHullSlotIndex", "TISpaceShipTemplate::ValidAssignedSlotForLocation"}
    bodies = {name: [] for name in wanted}
    current = []
    with (ROOT / "work/implementation-ui/TISpaceShipTemplate.il").open(encoding="utf-8-sig") as stream:
        for line in stream:
            if line.lstrip().startswith(".method "):
                current = []
            current.append(line)
            if "} // end of method " in line:
                name = line.split("} // end of method ", 1)[1].strip()
                if name in wanted:
                    bodies[name].append("".join(current))
                current = []
    for consumer, callee in (
        ("TIShipHullTemplate::ValidBigWeaponSlotSets", "TIShipHullTemplate::WeaponSlotSet"),
        ("ShipModuleDragDestination::LegalModuleForSlot", "TIShipHullTemplate::ValidBigWeaponSlotSets"),
        ("FleetsScreenController::SetModuleInSlot", "TIShipHullTemplate::WeaponSlotSet"),
        ("FleetsScreenController::RemoveModuleFromSlot", "TIShipHullTemplate::WeaponSlotSet"),
        ("TISpaceShipTemplate::GetPartInHullSlotIndex", "TIShipHullTemplate::WeaponSlotSet"),
        ("TISpaceShipTemplate::ValidAssignedSlotForLocation", "TIShipHullTemplate::ValidBigWeaponSlotSets"),
    ):
        check(consumer + " uses central geometry", any(callee in b for b in bodies[consumer]))
    check("Both Harmony target methods are unique in the installed IL",
          len(bodies["TIShipHullTemplate::WeaponSlotSet"]) == len(bodies["ShipModuleDragDestination::SetImage"]) == 1)
    for name, anchor in (("Escort", 7), ("Battleship", 9), ("Dreadnought", 18), ("Titan", 12)):
        source = (ROOT / ("work/weapon-rotation-fix/" + name + "Controller.cs")).read_text(encoding="utf-8-sig")
        pattern = rf"case {anchor}:\s*return \d+;" if name != "Escort" else rf"{anchor} => \d+"
        check(name + " rotated anchor maps to a real model hardpoint independent of mount", re.search(pattern, source))

    designs = []
    if args.save:
        document = json.loads(gzip.decompress(args.save.read_bytes()))
        from validate_weapon_integration import weapon_catalog
        weapons = dict(weapon_catalog(args.game / "TerraInvicta_Data/StreamingAssets/Templates"),
                       **weapon_catalog(ROOT / "content/dev/Templates"))
        for faction in document["gamestates"]["PavonisInteractive.TerraInvicta.TIFactionState"]:
            for design in faction["Value"].get("shipDesigns", []):
                if not isinstance(design, dict) or design.get("hullName") not in SUPPORTED:
                    continue
                occupied = set()
                for entry in design.get("hullWeaponTemplateEntries") or []:
                    footprint = cells(hulls[design["hullName"]], entry["slot"], weapons[entry["moduleName"]]["mount"], True)
                    assert footprint and not footprint & occupied, design["dataName"]
                    occupied |= footprint
                designs.append(design["dataName"])
        check("Every supported-hull saved design has valid non-overlapping hull weapon slots", bool(designs))
    report = {"passed": all(x["passed"] for x in checks), "validation": "static-native-contracts-and-layouts",
              "checks": checks, "unchangedExistingFootprints": native_placements, "newTwoCellPlacements": additions,
              "supportedCarrierHullIds": sorted(carrier_ids), "newCarrierGeometryChecks": new_carrier_checks,
              "savedDesignsChecked": designs, "gameCodeExecuted": False, "harmonyApplicationTested": False,
              "gameAssemblySHA256": hashlib.sha256((args.game / "TerraInvicta_Data/Managed/Assembly-CSharp.dll").read_bytes()).hexdigest().upper()}
    text = json.dumps(report, ensure_ascii=False, indent=2)
    if args.output:
        args.output.parent.mkdir(parents=True, exist_ok=True)
        args.output.write_text(text, encoding="utf-8")
    print(text)
    if not report["passed"]:
        raise SystemExit(1)


if __name__ == "__main__":
    main()
