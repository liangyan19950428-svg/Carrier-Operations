"""Read-only audit of the installed vanilla designer prefab and generated hull slots.

This reads metadata, not meshes/textures, and never modifies game assets. Native
InitializeShipDesigner assigns coordinates by GetComponentsInChildren order,
ten columns per row. A generic slot's Corner Icon is also child zero, so native
Awake's spinnerPanel != null is NOT evidence that numerical controls exist.
"""
from __future__ import annotations

import argparse
import hashlib
import json
import pathlib
import sys

ROOT = pathlib.Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "work/design-round4/timing/pydeps"))
import UnityPy
from UnityPy.helpers.TypeTreeGenerator import TypeTreeGenerator


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--game", type=pathlib.Path, default=pathlib.Path(
        r"C:\Program Files (x86)\Steam\steamapps\common\Terra Invicta"))
    parser.add_argument("--hulls", type=pathlib.Path,
                        default=ROOT / "content/dev/Templates/TIShipHullTemplate.json")
    parser.add_argument("--output", type=pathlib.Path, default=ROOT /
                        "work/test-setup/feedback-20261021-spinner/spinner-prefab-audit.json")
    args = parser.parse_args()
    data_dir = args.game / "TerraInvicta_Data"
    bundle = data_dir / "StreamingAssets/AssetBundles/ui"
    env = UnityPy.load(str(bundle))
    generator = TypeTreeGenerator("2020.3.49f1")
    generator.load_local_dll_folder(str(data_dir / "Managed"))
    env.typetree_generator = generator
    canvas = [o.read() for o in env.objects if o.type.name == "GameObject"
              and o.read().m_Name == "FleetsScreenCanvas"]
    assert len(canvas) == 1, "expected one native FleetsScreenCanvas"
    entries = []

    def component_types(go):
        return [(c.component.deref(), c.component.deref().type.name)
                for c in go.m_Component]

    def rect_of(go):
        return next(o.read() for o, name in component_types(go)
                    if name in ("RectTransform", "Transform"))

    def descendants(go):
        yield go
        for child in rect_of(go).m_Children:
            yield from descendants(child.read().m_GameObject.read())

    def calls(value):
        return value.get("m_PersistentCalls", {}).get("m_Calls", [])

    def relevant_calls(value):
        return [{"target": c["m_Target"]["m_PathID"],
                 "method": c["m_MethodName"], "state": c["m_CallState"]}
                for c in calls(value)]

    def traverse(go, parent_active=True):
        active = parent_active and bool(go.m_IsActive)
        if not active:
            return
        for obj, kind in component_types(go):
            if kind != "MonoBehaviour":
                continue
            fields = obj.read_typetree()
            if "spinnerValueInput" not in fields:
                continue
            index = len(entries)
            transform = rect_of(go)
            first_child = (transform.m_Children[0].read().m_GameObject.read()
                           if transform.m_Children else None)
            entry = {
                "coordinate": [index % 10, index // 10],
                "gameObject": go.m_Name,
                "componentPathId": obj.path_id,
                "fields": {k: fields[k]["m_PathID"] for k in
                           ("spinnerPanel", "spinnerValueInput", "spinnerValueText", "cornerIcon")},
                "awakeSpinnerPanelChildZero": first_child.m_Name if first_child else None,
                "hasImage": any("m_Sprite" in o.read_typetree() for o, t in component_types(go)
                                if t == "MonoBehaviour"),
                "buttons": [],
                "inputOnValueChanged": [],
                "inputOnSelect": [],
                "inputOnDeselect": [],
                "inputReferencedComponents": {},
                "textLabelObject": None,
            }
            if entry["fields"]["spinnerValueInput"]:
                inp = obj.assets_file.objects[entry["fields"]["spinnerValueInput"]].read_typetree()
                for key in ("m_TargetGraphic", "m_TextViewport", "m_TextComponent"):
                    ref = inp[key]
                    assert ref["m_FileID"] == 0 and ref["m_PathID"] != 0
                    target = obj.assets_file.objects[ref["m_PathID"]]
                    target_fields = target.read_typetree()
                    entry["inputReferencedComponents"][key] = {
                        "pathId": target.path_id, "type": target.type.name,
                        "gameObject": obj.assets_file.objects[
                            target_fields["m_GameObject"]["m_PathID"]].read().m_Name}
                for out, key in [("inputOnValueChanged", "m_OnValueChanged"),
                                 ("inputOnSelect", "m_OnSelect"),
                                 ("inputOnDeselect", "m_OnDeselect")]:
                    entry[out] = relevant_calls(inp.get(key, {}))
                for descendant in descendants(first_child):
                    for child_obj, child_kind in component_types(descendant):
                        if child_kind != "MonoBehaviour":
                            continue
                        child_data = child_obj.read_typetree()
                        if "m_OnClick" in child_data:
                            entry["buttons"].append({"name": descendant.m_Name,
                                "calls": relevant_calls(child_data["m_OnClick"])})
            if entry["fields"]["spinnerValueText"]:
                text_obj = obj.assets_file.objects[entry["fields"]["spinnerValueText"]]
                text_fields = text_obj.read_typetree()
                assert "m_text" in text_fields
                entry["textLabelObject"] = obj.assets_file.objects[
                    text_fields["m_GameObject"]["m_PathID"]].read().m_Name
            entry["validInputEvent"] = any(c["target"] == obj.path_id and
                c["method"] == "OnAmountChanged" and c["state"] != 0
                for c in entry["inputOnValueChanged"])
            entry["validButtonEvents"] = all(any(c["target"] == obj.path_id and
                c["method"] == method and c["state"] != 0
                for b in entry["buttons"] for c in b["calls"])
                for method in ("OnIncreasePressed", "OnDecreasePressed"))
            entry["numberControlAvailable"] = bool(entry["fields"]["spinnerValueInput"]
                and first_child and first_child.m_Name != "Corner Icon"
                and entry["validInputEvent"] and entry["validButtonEvents"])
            entry["textControlAvailable"] = bool(entry["fields"]["spinnerValueText"])
            entries.append(entry)
        for child in rect_of(go).m_Children:
            traverse(child.read().m_GameObject.read(), active)

    # Canvas/panes are serialized inactive and activated by the screen controller.
    # The 70 active slot wrappers under the layout affect native enumeration;
    # the extra serialized row is inactive and excluded by native traversal.
    layouts = [go for go in descendants(canvas[0]) if go.m_Name == "Ship Modules Layout"]
    assert len(layouts) == 1, "expected one native slot layout"
    for child in rect_of(layouts[0]).m_Children:
        traverse(child.read().m_GameObject.read())
    assert len(entries) == 70, f"Native designer changed: {len(entries)} slots"
    by_coordinate = {tuple(e["coordinate"]): e for e in entries}
    hulls = json.loads(args.hulls.read_text(encoding="utf-8-sig"))
    failures = []
    checks = []
    numeric_types = {"Drive", "Propellant", "TailArmor", "LateralArmor", "NoseArmor"}
    for hull in hulls:
        for i, slot in enumerate(hull["shipModuleSlots"]):
            coordinate = (slot["x"], slot["y"])
            e = by_coordinate.get(coordinate)
            typ = slot["moduleSlotType"]
            valid = e is not None and e["hasImage"] and bool(e["fields"]["cornerIcon"])
            reason = "image and corner icon"
            if typ in numeric_types:
                valid = valid and e["numberControlAvailable"]
                reason += ", number input and plus/minus event target"
            if typ in numeric_types - {"Drive"}:
                valid = valid and e["textControlAvailable"]
                reason += ", propellant/armor label"
            check = {"hull": hull["dataName"], "slotIndex": i, "type": typ,
                     "coordinate": coordinate, "passed": bool(valid), "contract": reason}
            checks.append(check)
            if not valid:
                failures.append(check)
    report = {
        "bundle": str(bundle), "bundleSha256": hashlib.sha256(bundle.read_bytes()).hexdigest(),
        "hulls": str(args.hulls), "hullsSha256": hashlib.sha256(args.hulls.read_bytes()).hexdigest(),
        "slotCount": len(entries),
        "numberControlCoordinates": [e["coordinate"] for e in entries if e["numberControlAvailable"]],
        "textControlCoordinates": [e["coordinate"] for e in entries if e["textControlAvailable"]],
        "regression": {"driveAt0_2Fails": not by_coordinate[(0, 2)]["numberControlAvailable"],
                       "driveAt0_3Works": by_coordinate[(0, 3)]["numberControlAvailable"],
                       "armorAt5_6Works": by_coordinate[(5, 6)]["numberControlAvailable"]
                       and by_coordinate[(5, 6)]["textControlAvailable"]},
        "slots": entries, "checks": checks, "failures": failures,
        "passed": not failures,
    }
    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.output.write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding="utf-8")
    print(json.dumps({k: report[k] for k in ["slotCount", "numberControlCoordinates",
        "textControlCoordinates", "regression", "passed", "failures"]}, ensure_ascii=False))
    return 1 if failures else 0


if __name__ == "__main__":
    raise SystemExit(main())
