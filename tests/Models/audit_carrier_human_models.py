"""Read actual vanilla carrier source prefabs and visual resources; run no game code.

The expeditionary carrier deliberately uses AlienMothership again; other
aviation hulls retain the human model at their shipbuilding tier.
"""
from __future__ import annotations

import argparse
import hashlib
import json
from pathlib import Path
import sys

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "work/design-round4/timing/pydeps"))
import UnityPy

MAPPINGS = {
    "CO_LightCarrier": ("Battleship", 0), "CO_LightAviationWarship": ("Battleship", 1),
    "CO_FleetCarrier": ("Dreadnought", 0), "CO_AviationBattleship": ("Dreadnought", 1),
    "CO_Supercarrier": ("AlienMothership", 0), "CO_AviationCapitalShip": ("Titan", 1),
}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--game", type=Path, default=Path(
        r"C:\Program Files (x86)\Steam\steamapps\common\Terra Invicta"))
    parser.add_argument("--output", type=Path, default=ROOT / "work/model-reuse-20261028/model-resource-audit.json")
    parser.add_argument("--baseline", type=Path, default=ROOT / "work/model-reuse-20261028/source-before/content/dev/Templates/TIShipHullTemplate.json",
                        help="Compare nonvisual fields against the pre-change hull snapshot for this task")
    args = parser.parse_args()
    data = args.game / "TerraInvicta_Data/StreamingAssets"
    vanilla = {x["dataName"]: x for x in json.loads((data / "Templates/TIShipHullTemplate.json").read_text())}
    native_drives = json.loads((data / "Templates/TIDriveTemplate.json").read_text())
    pulse_counts = {x["thrusters"] for x in native_drives if x["driveClassification"] in ("Fission_Pulse", "Fusion_Pulse")}
    assert pulse_counts == {1}, "Native pulse drive engine-count policy changed; re-audit visual variants"
    current = {x["dataName"]: x for x in json.loads((ROOT / "content/dev/Templates/TIShipHullTemplate.json").read_text())}
    bundle = data / "AssetBundles/ships"
    env = UnityPy.load(str(bundle))
    prefabs = {Path(path).stem: ref for path, ref in env.container.items() if path.endswith(".prefab")}
    ui_manifest = (data / "AssetBundles/ui_spacecombat.manifest").read_text(encoding="utf-8-sig")
    # AssetBundle lookup is case-insensitive; native DeLaval requests correspond
    # to several shipped filenames spelling the mini overlay Delaval.
    sprites = {Path(line[2:].strip()).stem.lower() for line in ui_manifest.splitlines() if line.startswith("- ") and line.lower().endswith(".png")}
    result = []
    mount_count = 0
    engine_count = 0

    def parent_go(go):
        transform = next(c.component.read() for c in go.m_Component if c.component.type.name == "Transform")
        return transform.m_Father.read().m_GameObject.read() if transform.m_Father.path_id else None

    def descends(go, parent_id):
        go = parent_go(go)
        while go is not None:
            if go.object_reader.path_id == parent_id:
                return True
            go = parent_go(go)
        return False

    def weapon_controller_count(go):
        count = sum(c.component.type.name == "MonoBehaviour" and
                    c.component.read().m_Script.read().m_ClassName == "ShipWeaponVisController"
                    for c in go.m_Component)
        transform = next(c.component.read() for c in go.m_Component if c.component.type.name == "Transform")
        return count + sum(weapon_controller_count(child.read().m_GameObject.read()) for child in transform.m_Children)

    for identifier, (source_name, appearance) in MAPPINGS.items():
        native, hull = vanilla[source_name], current[identifier]
        for field in ("modelResource", "combatUIpath", "path1", "path2"):
            assert hull[field] == [native[field][appearance]], (identifier, field)
        model = native["modelResource"][appearance].split("/", 1)[1]
        go = prefabs[model.lower()].read()
        component = next(c.component.deref() for c in go.m_Component if c.component.type.name == "MonoBehaviour"
                         and c.component.read().m_Script.read().m_ClassName == source_name + "Controller")
        fields = component.read_typetree()
        assert len(fields["thrusterLocations"]) >= 6
        assert fields["thrusterModel"]["m_PathID"]
        assert fields["_shipModalPhysicsColliders"]
        if source_name != 'AlienMothership':
            for radiator in ("radiator12", "radiator130", "radiator3", "radiator4", "radiator430", "radiator6", "radiator730",
                             "radiator8", "radiator9", "radiator1030", "spikesRadiator12", "spikesRadiator3",
                             "spikesRadiator6", "spikesRadiator9", "dropletRadiator12", "dropletRadiator4", "dropletRadiator8"):
                assert fields[radiator]["m_PathID"], (identifier, radiator)
        counts = {}
        for facing, required in (("noseWeaponControllers", hull["noseHardpoints"]),
                                 ("dorsalHullWeaponControllers", hull["hullHardpoints"]),
                                 ("ventralHullWeaponControllers", hull["hullHardpoints"])):
            refs = fields[facing]
            assert len(refs) >= required, (identifier, facing, required)
            counts[facing] = len(refs)
            for ref in refs[:required]:
                mount_obj = component.assets_file.objects[ref["m_PathID"]]
                mount = mount_obj.read_typetree()
                assert mount["m_GameObject"] == mount["baseObject"]
                assert mount.get("weaponTemplate") is None
                assert mount["shipVisController"]["m_PathID"] == 0
                mount_go = component.assets_file.objects[mount["m_GameObject"]["m_PathID"]].read()
                assert descends(mount_go, go.object_reader.path_id)
                assert weapon_controller_count(mount_go) == 1, "Cloning a mount would also clone another controller"
                for field in ("weaponObject", "firePoint"):
                    child = component.assets_file.objects[mount[field]["m_PathID"]].read()
                    assert descends(child, mount["m_GameObject"]["m_PathID"])
                mount_count += 1
        prefix = native["combatUIpath"][appearance].split("/", 1)[1].lower()
        assert prefix in sprites
        for part in ("head", "mid", "tail"):
            for damage in "ABC":
                assert (prefix + "_" + part + "_" + damage).lower() in sprites
        engine_stem = source_name if appearance == 0 else native["path1"][appearance].replace("earth_", "").replace("/", "").upper()
        if source_name == 'AlienMothership':
            for engines in range(1,7):
                assert f'Thruster_AlienMothershipx{engines}'.lower() in prefabs
                engine_count += 1
            assert not any(name.startswith(prefix+'_mini_') for name in sprites)
            schematic_patch=(ROOT/'src/Runtime/Models/ShipSchematicPatches.cs').read_text(encoding='utf-8-sig')
            assert 'ships/AlienMothership' in schematic_patch and 'DrawSeparateOverlay' in schematic_patch
        for nozzle in (() if source_name == 'AlienMothership' else ("DeLaval", "Magnetic", "Pulse")):
            for engines in (sorted(pulse_counts) if nozzle == "Pulse" else range(1, 7)):
                resource = f"Earth_{engine_stem}_{nozzle}x{engines}"
                assert resource.lower() in prefabs, (identifier, resource)
                for damage in "ABC":
                    assert f"{prefix}_mini_{nozzle}x{engines}_{damage}".lower() in sprites, (identifier, nozzle, engines, damage)
                assert f"{prefix}_{nozzle}x{engines}".lower() in sprites
                engine_count += 1
        result.append({"hull": identifier, "source": source_name, "sourceAppearance": appearance,
                       "modelResource": hull["modelResource"][0], "schematic": hull["combatUIpath"][0],
                       "controller": source_name + "Controller", "sourceMounts": counts,
                       "requiredNose": hull["noseHardpoints"], "requiredHullPerFacing": hull["hullHardpoints"],
                       "modelRootScaleFromTemplate": [hull["width_m"] / native["width_m"],
                                                       hull["width_m"] / native["width_m"],
                                                       hull["length_m"] / native["length_m"]]})
    before = args.baseline
    unchanged_fields = None
    if before.exists():
        previous = {x["dataName"]: x for x in json.loads(before.read_text())}
        visuals = {"modelResource", "combatUIpath", "path1", "path2", "shipyardyOffset", "shipModuleSlots"}
        for identifier, hull in current.items():
            assert {k: v for k, v in hull.items() if k not in visuals} == {k: v for k, v in previous[identifier].items() if k not in visuals}, identifier
            assert [s['moduleSlotType'] for s in hull['shipModuleSlots']] == [s['moduleSlotType'] for s in previous[identifier]['shipModuleSlots']], identifier
            if identifier not in MAPPINGS:
                assert {k:v for k,v in hull.items() if k!='shipModuleSlots'} == {k:v for k,v in previous[identifier].items() if k!='shipModuleSlots'}, identifier
        unchanged_fields = True
    report = {"passed": True, "scope": "static source-prefab and resource audit; no Unity scene or combat executed",
              "prefabs": result, "mountsVerified": mount_count, "engineModelsVerified": engine_count,
              "slotOrderStatsAndAircraftVisualsUnchanged": unchanged_fields,
              "bundleSHA256": hashlib.sha256(bundle.read_bytes()).hexdigest()}
    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.output.write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding="utf-8")
    print(json.dumps({k: v for k, v in report.items() if k != "prefabs"}, ensure_ascii=False))


if __name__ == "__main__":
    main()
