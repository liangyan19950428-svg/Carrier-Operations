"""Read-only audit of the installed vanilla habitat UI attachment points.

This inspects the shipped Unity prefab rather than the mod's source strings. It
does not open the game or change any game assets. The generated JSON records
the native hierarchy, input routing, layout constraints and overlay canvases.
"""
from __future__ import annotations

import argparse
import json
from pathlib import Path
import sys

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "work/design-round4/timing/pydeps"))
import UnityPy
from UnityPy.helpers.TypeTreeGenerator import TypeTreeGenerator


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--game", type=Path, default=Path(
        r"C:\Program Files (x86)\Steam\steamapps\common\Terra Invicta"))
    parser.add_argument("--output", type=Path, default=ROOT /
                        "work/station-20261027/station-ui-prefab-audit.json")
    args = parser.parse_args()
    data = args.game / "TerraInvicta_Data"
    bundle = data / "StreamingAssets/AssetBundles/ui"
    env = UnityPy.load(str(bundle))
    generator = TypeTreeGenerator("2020.3.49f1")
    generator.load_local_dll_folder(str(data / "Managed"))
    env.typetree_generator = generator

    def components(go):
        result = []
        for reference in go.m_Component:
            obj = reference.component.deref()
            name = obj.type.name
            if name == "MonoBehaviour":
                name = obj.read().m_Script.read().m_ClassName
            result.append((name, obj))
        return result

    def rect(go):
        return next(obj.read() for name, obj in components(go)
                    if name in ("RectTransform", "Transform"))

    def ancestors(go):
        while go is not None:
            yield go
            parent = rect(go).m_Father
            go = parent.read().m_GameObject.read() if parent.path_id else None

    def describe(go):
        result = {"name": go.m_Name, "activeSelf": bool(go.m_IsActive),
                  "components": []}
        for name, obj in components(go):
            fields = obj.read_typetree()
            keys = {
                "RectTransform": ("m_AnchorMin", "m_AnchorMax", "m_AnchoredPosition",
                                  "m_SizeDelta", "m_Pivot"),
                "Canvas": ("m_Enabled", "m_RenderMode", "m_OverrideSorting", "m_SortingOrder"),
                "GraphicRaycaster": ("m_Enabled", "m_BlockingObjects"),
                "CanvasGroup": ("m_Enabled", "m_Interactable", "m_BlocksRaycasts"),
                "Image": ("m_Enabled", "m_RaycastTarget"),
            }.get(name, ())
            result["components"].append({"type": name, "pathId": obj.path_id,
                                         **{key: fields[key] for key in keys if key in fields}})
        return result

    def component_record(record, name):
        return next((component for component in record["components"]
                     if component["type"] == name), None)

    def input_route(go):
        for parent in ancestors(go):
            record = describe(parent)
            if component_record(record, "Canvas"):
                raycaster = component_record(record, "GraphicRaycaster")
                return {"nearestCanvas": parent.m_Name,
                        "hasEnabledGraphicRaycaster": bool(raycaster and raycaster.get("m_Enabled")),
                        "canvas": record}
        raise AssertionError("UI parent has no ancestor Canvas")

    roots = [obj.read() for obj in env.objects if obj.type.name == "GameObject"
             and obj.read().m_Name == "HabitatsScreenCanvas"]
    assert len(roots) == 1, "Expected one native HabitatsScreenCanvas"
    root = roots[0]
    controller = next(obj for name, obj in components(root)
                      if name == "HabitatsScreenController")
    fields = controller.read_typetree()

    def referenced(name):
        reference = fields[name]
        assert reference["m_FileID"] == 0, f"Unexpected external {name} reference"
        return controller.assets_file.objects[reference["m_PathID"]]

    native_button = referenced("DecommissionHabButton").read().m_GameObject.read()
    launcher_parent = rect(native_button).m_Father.read().m_GameObject.read()
    window_parent = referenced("habsMainPanel").read()
    primary_canvas = referenced("primaryHabitatsCanvas").read().m_GameObject.read()

    launcher_record = describe(launcher_parent)
    window_record = describe(window_parent)
    button_record = describe(native_button)
    button_rect = component_record(button_record, "RectTransform")
    root_route = input_route(primary_canvas)
    launcher_route = input_route(launcher_parent)
    window_route = input_route(window_parent)
    assert not root_route["hasEnabledGraphicRaycaster"], "Root input assumptions changed; review parent selection"
    assert launcher_route["hasEnabledGraphicRaycaster"], "Launcher parent cannot receive UI input"
    assert window_route["hasEnabledGraphicRaycaster"], "Window parent cannot receive UI input"
    assert launcher_parent.m_Name == "HabDisplay"
    for record in (launcher_record, window_record):
        assert not any(c["type"].endswith("LayoutGroup") for c in record["components"]), \
            f"Direct children would be repositioned by a layout group: {record['name']}"
    for parent in ancestors(launcher_parent):
        assert not any(name in ("RectMask2D", "Mask") for name, _ in components(parent)), \
            "Launcher attachment is clipped by an ancestor"
    assert button_rect["m_AnchorMin"] == button_rect["m_AnchorMax"] == {"x": 1.0, "y": 1.0}
    assert button_rect["m_Pivot"] == {"x": 1.0, "y": 1.0}
    assert button_rect["m_AnchoredPosition"] == {"x": -16.0, "y": -16.0}
    assert button_rect["m_SizeDelta"] == {"x": 250.0, "y": 30.0}
    assert component_record(window_record, "RectTransform")["m_SizeDelta"] == {"x": 1750.0, "y": 900.0}

    overlay_canvases = []

    def scan(go, path):
        record = describe(go)
        canvas = component_record(record, "Canvas")
        if canvas:
            overlay_canvases.append({"path": path, "activeSelf": bool(go.m_IsActive), **canvas})
        for child in rect(go).m_Children:
            child_go = child.read().m_GameObject.read()
            scan(child_go, path + "/" + child_go.m_Name)

    scan(window_parent, window_parent.m_Name)
    output = {
        "passed": True, "bundle": str(bundle),
        "primaryCanvasInputRoute": root_route,
        "launcherParentInputRoute": launcher_route,
        "windowParentInputRoute": window_route,
        "nativeButton": button_record,
        "launcherParent": launcher_record,
        "windowParent": window_record,
        "nativeButtonAncestors": [describe(go) for go in ancestors(native_button)],
        "nestedCanvases": overlay_canvases,
        "recommendedLauncherRect": {
            "anchorMin": [1, 1], "anchorMax": [1, 1], "pivot": [1, 1],
            "anchoredPosition": [-16, -52], "sizeDelta": [250, 30],
            "gapBelowDecommissionButton": 6},
        "scope": "Prefab audit only. In-game display and clicking still require runtime verification.",
    }
    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.output.write_text(json.dumps(output, ensure_ascii=False, indent=2), encoding="utf-8")
    print(json.dumps({"passed": True, "output": str(args.output),
                      "rootRaycaster": False,
                      "launcherCanvas": launcher_route["nearestCanvas"],
                      "windowCanvas": window_route["nearestCanvas"],
                      "overrideSortingCanvases": [c["path"] for c in overlay_canvases
                                                  if c.get("m_OverrideSorting")]},
                     ensure_ascii=False))


if __name__ == "__main__":
    main()
