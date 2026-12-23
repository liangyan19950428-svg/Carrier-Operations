"""Read-only compact-aircraft layout and existing-design compatibility audit."""
import argparse
import gzip
import hashlib
import json
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]


def read(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--previous-hulls", type=Path, required=True)
    parser.add_argument("--save", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    old = {row["dataName"]: row for row in read(args.previous_hulls)}
    new = {row["dataName"]: row for row in read(ROOT / "content/dev/Templates/TIShipHullTemplate.json")}
    aircraft = {name: row for name, row in new.items() if name.startswith("CO_FighterT")}
    layouts = []
    for name, hull in aircraft.items():
        previous = old[name]
        assert {k: v for k, v in hull.items() if k != "shipModuleSlots"} == {
            k: v for k, v in previous.items() if k != "shipModuleSlots"}, name
        slots = hull["shipModuleSlots"]
        assert [s["moduleSlotType"] for s in slots] == [s["moduleSlotType"] for s in previous["shipModuleSlots"]], name
        assert all(0 <= s["y"] <= 6 and 0 <= s["x"] <= 5 for s in slots), name
        assert (slots[0]["x"], slots[0]["y"]) == (0, 3), "Drive requires its native numeric-input cell"
        assert (slots[6]["x"], slots[6]["y"]) == (0, 0), "Propellant requires its native numeric-input cell"
        drawn = [(s["x"] + (0.5 if s["moduleSlotType"] == "LateralArmor" and
                                 (slots[3]["x"] + slots[5]["x"]) % 2 else 0),
                  s["y"] + (1 if s["moduleSlotType"].endswith("Armor") else 0)) for s in slots]
        assert all(abs(a[0] - b[0]) >= 1 or abs(a[1] - b[1]) >= 2
                   for i, a in enumerate(drawn) for b in drawn[i + 1:]), "Rendered icons overlap"
        assert len({(s["x"], s["y"]) for s in slots}) == len(slots), name
        layouts.append({"hull": name, "columns": 6, "slotCount": len(slots),
                        "allNonCoordinateFieldsUnchanged": True, "slotTypesAndIndicesUnchanged": True})

    policy = read(ROOT / "content/dev/Configuration/aircraft-equipment.json")["allowedPartIdsByTier"]
    weapons = {row["dataName"]: row for name in ("TIGunTemplate", "TIMissileTemplate")
               for row in read(ROOT / ("content/dev/Templates/" + name + ".json"))}
    for tier, allowed in policy.items():
        assert all(weapons[name]["mount"] in ("OneHull", "OneNose") for name in allowed if name in weapons), tier
    raw = args.save.read_bytes()
    document = json.loads(gzip.decompress(raw) if args.save.suffix == ".gz" else raw)
    saved = []
    for row in document["gamestates"]["PavonisInteractive.TerraInvicta.TIFactionState"]:
        for category in ("shipDesigns", "shipRefitDesigns", "obsoleteShipDesigns"):
            for design in row["Value"].get(category) or []:
                if not isinstance(design, dict) or design.get("hullName") not in aircraft:
                    continue
                hull = aircraft[design["hullName"]]
                occupied = set()
                for field, kind, mount in (("moduleTemplateEntries", "Utility", None),
                                           ("hullWeaponTemplateEntries", "HullHardPoint", "OneHull"),
                                           ("noseWeaponTemplateEntries", "NoseHardPoint", "OneNose")):
                    for entry in design.get(field) or []:
                        index = entry["slot"]
                        assert index not in occupied, design["dataName"]
                        occupied.add(index)
                        assert hull["shipModuleSlots"][index]["moduleSlotType"] == kind, design["dataName"]
                        if mount:
                            assert weapons[entry["moduleName"]]["mount"] == mount, design["dataName"]
                saved.append({"id": design["dataName"], "hull": design["hullName"], "category": category})
    assert saved, "Expected aircraft designs in test save"
    report = {"passed": True, "layouts": layouts, "savedAircraftDesigns": saved,
              "saveSha256": hashlib.sha256(raw).hexdigest(), "sourceSaveWritten": False,
              "nativeCodeExecuted": False, "visualGameVerificationPending": True}
    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.output.write_text(json.dumps(report, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    print(json.dumps(report, ensure_ascii=False, indent=2))


if __name__ == "__main__":
    main()
