"""Read-only checks of native weapon geometry, our layout and saved designs.

Uses the native x+1/y+2 adjacency contract, not live game execution.
Also audits the two automatic-design prefix bindings and candidate policy.
"""
from __future__ import annotations

import argparse
import gzip
import json
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
DEFAULT_GAME = Path(r"C:\Program Files (x86)\Steam\steamapps\common\Terra Invicta")


def read(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def weapon_catalog(directory):
    paths = set(directory.glob("*WeaponTemplate.json"))
    paths.update(directory.glob("*GunTemplate.json"))
    paths.update(directory / name for name in ("TIGunTemplate.json", "TIMissileTemplate.json")
                 if (directory / name).exists())
    return {row["dataName"]: row for path in paths for row in read(path)}


def weapon_cells(hull, anchor, mount):
    offsets = {
        "OneHull": [(0, 0)], "OneNose": [(0, 0)],
        "TwoHullHoriz": [(0, 0), (1, 0)],
        "TwoHullVert": [(0, 0), (0, 2)],
        "ThreeHullHoriz": [(0, 0), (1, 0), (2, 0)],
        "FourHull": [(0, 0), (1, 0), (0, 2), (1, 2)],
        "TwoNoseVert": [(0, 0), (0, 2)],
        "ThreeNoseAngle": [(0, 0), (0, 2), (1, 1)],
    }
    slots = hull["shipModuleSlots"]
    base = slots[anchor]
    expected_type = "NoseHardPoint" if "Nose" in mount else "HullHardPoint"
    by_coordinate = {(s["x"], s["y"]): i for i, s in enumerate(slots)
                     if s["moduleSlotType"] == expected_type}
    cells = [by_coordinate.get((base["x"] + x, base["y"] + y))
             for x, y in offsets[mount]]
    # 0.3.3 adds deterministic geometry fallback for ordinary human hulls:
    # rotate only where the original direction has no geometric slot pair.
    if (None in cells and mount in ("TwoHullHoriz", "TwoHullVert")
            and not hull.get("alien") and not hull.get("noShipyardBuild")
            and not hull["dataName"].startswith("CO_Fighter")):
        alternate = "TwoHullVert" if mount == "TwoHullHoriz" else "TwoHullHoriz"
        cells = [by_coordinate.get((base["x"] + x, base["y"] + y))
                 for x, y in offsets[alternate]]
    assert None not in cells, (hull["dataName"], anchor, mount, cells)
    return set(cells)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--game", type=Path, default=DEFAULT_GAME)
    parser.add_argument("--save", type=Path)
    parser.add_argument("--output", type=Path)
    args = parser.parse_args()
    templates = args.game / "TerraInvicta_Data/StreamingAssets/Templates"
    native_weapons = weapon_catalog(templates)
    custom_weapons = weapon_catalog(ROOT / "content/dev/Templates")
    hulls = {row["dataName"]: row for row in read(ROOT / "content/dev/Templates/TIShipHullTemplate.json")}
    weapons = dict(native_weapons, **custom_weapons)
    policy = read(ROOT / "content/dev/Configuration/aircraft-equipment.json")["allowedPartIdsByTier"]

    # These exact native entry points used to bypass ValidPartForDesign entirely.
    patch = (ROOT / "src/Runtime/Designer/AircraftAutoDesignWeapons.cs").read_text(encoding="utf-8")
    for position in ("Hull", "Nose"):
        assert f'[HarmonyPatch(typeof(TIFactionState), "SetShipDesign{position}Weapons")]' in patch
        assert f"choices ?? __instance.allowed{position}Weapons" in patch
    assert "AircraftEquipment.Allowed(design, candidate)" in patch
    assert "new List<TIShipWeaponTemplate>()" in patch
    assert "return result;" in patch

    # Static policy model over the actual native/custom catalogs. We do not run
    # the compiled mod, and the report explicitly distinguishes that limitation.
    candidate_names = list(weapons)
    ordinary = [name for name in candidate_names if not name.startswith("CO_Fighter")]
    assert set(native_weapons).issubset(ordinary)
    assert not any(name.startswith("CO_Fighter") for name in ordinary)
    tier_counts = {}
    for tier in range(1, 5):
        selected = [name for name in candidate_names if name in policy[str(tier)]]
        assert selected and all(name.startswith("CO_Fighter") for name in selected)
        tier_counts[tier] = len(selected)

    carrier = hulls["CO_Supercarrier"]
    four = weapon_cells(carrier, 8, "FourHull")
    two = weapon_cells(carrier, 12, "TwoHullHoriz")
    assert four == {8, 9, 10, 11}
    assert two == {12, 13} and not four.intersection(two)
    utilities = [i for i, s in enumerate(carrier["shipModuleSlots"]) if s["moduleSlotType"] == "Utility"]
    assert len(utilities) == 10
    # A hangar occupies one utility slot; legacy service-slot pairing is not a
    # layout constraint. Inventory still identifies the same array slot indices.
    assert utilities == [7,14,15,16,17,18,19,20,21,22]

    # All six aviation hulls retain real native large-weapon footprints. The
    # no-nose carriers do not get phantom forward gun mounts from their model.
    aviation_layouts = []
    for spec in read(ROOT / "content/config/carrier-content-rules.json")["carrierHulls"]:
        row = hulls[spec["hullId"]]
        slots = row["shipModuleSlots"]
        anchor = next(i for i, item in enumerate(slots) if item["moduleSlotType"] == "HullHardPoint")
        if row["hullHardpoints"] == 2:
            assert len(weapon_cells(row, anchor, "TwoHullHoriz")) == 2
            assert len(weapon_cells(row, anchor, "TwoHullVert")) == 2
            body_groups = [2]
        else:
            occupied = weapon_cells(row, anchor, "FourHull")
            assert len(occupied) == 4
            body_groups = [4]
            if row["hullHardpoints"] == 6:
                other = next(i for i, item in enumerate(slots)
                             if item["moduleSlotType"] == "HullHardPoint" and i not in occupied)
                pair = weapon_cells(row, other, "TwoHullHoriz")
                assert len(pair) == 2 and not pair.intersection(occupied)
                body_groups.append(2)
        if row["noseHardpoints"]:
            nose_anchor = next(i for i, item in enumerate(slots)
                               if item["moduleSlotType"] == "NoseHardPoint" and item["y"] == 2)
            nose_cells = weapon_cells(row, nose_anchor, "TwoNoseVert" if row["noseHardpoints"] == 2 else "ThreeNoseAngle")
            assert len(nose_cells) == row["noseHardpoints"]
        aviation_layouts.append({"hull": row["dataName"], "hullWeaponGroups": body_groups,
                                 "noseGroup": row["noseHardpoints"], "independentUtilitySlots": row["internalModules"]})

    saved = []
    stale = []
    if args.save:
        raw = gzip.decompress(args.save.read_bytes()) if args.save.suffix == ".gz" else args.save.read_bytes()
        document = json.loads(raw)
        for row in document["gamestates"]["PavonisInteractive.TerraInvicta.TIFactionState"]:
            faction = row["Value"]
            for key in ("shipDesigns", "shipRefitDesigns", "obsoleteShipDesigns"):
                for design in faction.get(key) or []:
                    if not isinstance(design, dict):
                        continue
                    hull_name = design.get("hullName", "")
                    entries = (design.get("hullWeaponTemplateEntries") or []) + (design.get("noseWeaponTemplateEntries") or [])
                    if not hull_name.startswith("CO_Fighter") and any(e["moduleName"].startswith("CO_Fighter") for e in entries):
                        stale.append(design.get("dataName"))
                    if hull_name not in hulls:
                        continue
                    occupied = set()
                    for entry in entries:
                        cells = weapon_cells(hulls[hull_name], entry["slot"], weapons[entry["moduleName"]]["mount"])
                        assert not cells.intersection(occupied), design["dataName"]
                        occupied.update(cells)
                    saved.append({"id": design["dataName"], "hull": hull_name, "weaponEntries": len(entries),
                                  "occupiedWeaponSlots": sorted(occupied)})
        assert not stale, stale
    report = {"passed": True, "validation": "static-catalog-layout-save-audit", "nativeWeaponsPreserved": len(native_weapons),
              "dedicatedWeaponsExcludedFromOrdinaryAutoDesign": sum(n.startswith("CO_Fighter") for n in candidate_names),
              "aircraftAllowedWeaponCounts": tier_counts, "carrierFourPlusTwoSlots": [sorted(four), sorted(two)],
              "aviationHullLayouts": aviation_layouts, "hangarSlotsPerInstallation": 1,
              "savedCustomDesigns": saved, "ordinarySavedDesignsWithFighterWeapons": stale,
              "gameCodeExecuted": False, "harmonyApplicationTested": False}
    text = json.dumps(report, ensure_ascii=False, indent=2)
    if args.output:
        args.output.parent.mkdir(parents=True, exist_ok=True)
        args.output.write_text(text, encoding="utf-8")
    print(text)


if __name__ == "__main__":
    main()
