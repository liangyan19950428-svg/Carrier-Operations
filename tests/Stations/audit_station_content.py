"""Content/native contract checks; does not execute the game or compiled mod."""
import hashlib
import json
import struct
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
GAME = Path(r"C:\Program Files (x86)\Steam\steamapps\common\Terra Invicta")
NATIVE = GAME / "TerraInvicta_Data/StreamingAssets/Templates"
DEV = ROOT / "content/dev"


def rows(path):
    data = json.loads(path.read_text(encoding="utf-8-sig"))
    assert isinstance(data, list), path
    names = [r["dataName"] for r in data]
    assert len(names) == len(set(names)), f"Duplicate IDs: {path}"
    return {r["dataName"]: r for r in data}


modules = rows(DEV / "Templates/TIHabModuleTemplate.json")
projects = rows(DEV / "Templates/TIProjectTemplate.json")
native_modules = rows(NATIVE / "TIHabModuleTemplate.json")
native_projects = rows(NATIVE / "TIProjectTemplate.json")
native_techs = rows(NATIVE / "TITechTemplate.json")
checks = []


def check(name, okay):
    checks.append({"name": name, "passed": bool(okay)})


check("six airport modules; no vanilla overrides", set(modules) == {
    f"CO_{family}AirbaseT{tier}" for family in ("Orbital", "Surface") for tier in (1, 2, 3)})
check("all projects remain mod-scoped", all(name.startswith("CO_") for name in projects))
for family, tier, source in ((family, tier, source) for family in ("Orbital", "Surface") for tier, source in enumerate(("SpaceDock", "Shipyard", "Spaceworks"), 1)):
    name = f"CO_{family}AirbaseT{tier}"
    m, original = modules[name], native_modules[source]
    p = projects[m["requiredProjectName"]]
    check(f"{name}: native tier and location restriction", m["tier"] == tier and m["habType"] == ("Base" if family == "Surface" else "Station"))
    check(f"{name}: no native weapon mount requirements", m["spaceCombatModule"] is False)
    check(f"{name}: no native shipyard or resupply granted", m["allowsShipConstruction"] is False and m["allowsResupply"] is False and "Shipyard" not in m["specialRules"])
    check(f"{name}: no inherited construction acceleration", m["constructionTimeModifier"] == 1)
    check(f"{name}: no MC income hack", m["missionControl"] == 0)
    check(f"{name}: source model and destruction refs exact", all(m[k] == original[k] for k in ("stationModelResource", "stationDestructionResource")))
    check(f"{name}: valid native icon fallback", m["stationIconResource"] == original["stationIconResource"])
    check(f"{name}: one per hab with continuous native upgrade chain", m["onePerHab"] and m.get("upgradesFromName") == (None if tier == 1 else f"CO_{family}AirbaseT{tier-1}"))
    check(f"{name}: build is enabled and physically costed", not m["disable"] and not m["noBuild"] and not m["alienModule"] and m["baseMass_tons"] > 0 and m["power"] < 0)
    check(f"{name}: normalized nonnegative material weights", abs(sum(m["weightedBuildMaterials"].values()) - 1) < 1e-8 and min(m["weightedBuildMaterials"].values()) >= 0)
    check(f"{name}: prerequisites resolve", all(x in native_projects or x in projects or x in native_techs for x in p["prereqs"]))
    check(f"{name}: corresponding construction/launcher prerequisite", original["requiredProjectName"] in p["prereqs"] if family == "Orbital" else ("MassDrivers", "Railguns", "Coilguns")[tier-1] in p["prereqs"] and ("Project_OutpostCore", "Project_SettlementCore", "Project_ColonyCore")[tier-1] in p["prereqs"])
    check(f"{name}: preceding airport research required", tier == 1 or f"CO_Project_{family}AirbaseT{tier - 1}" in p["prereqs"])
    check(f"{name}: no leaked alternate prerequisite", not any(k.startswith("altPrereq") for k in p))

for language in ("chs", "en"):
    for kind, identifiers in (("TIHabModuleTemplate", modules), ("TIProjectTemplate", [f"CO_Project_{family}AirbaseT{x}" for family in ("Orbital", "Surface") for x in (1, 2, 3)])):
        path = DEV / f"Localization/{language}/{kind}.{language}"
        pairs = [line.split("=", 1) for line in path.read_text(encoding="utf-8-sig").splitlines() if "=" in line]
        entries = dict(pairs)
        check(f"{language}/{kind}: unique localization keys", len(pairs) == len(entries))
        check(f"{language}/{kind}: names and descriptions supplied", all(entries.get(f"{kind}.{field}.{name}") for name in identifiers for field in ("displayName", "description")))

png = (DEV / "Icons/co_orbital_airbase.png").read_bytes()
width, height = struct.unpack(">II", png[16:24])
check("custom station artwork is valid square RGBA PNG", png[:8] == b"\x89PNG\r\n\x1a\n" and 256 <= width == height <= 2048 and png[25] == 6)
icons = (ROOT / "src/Runtime/UI/ModuleIcons.cs").read_text(encoding="utf-8-sig")
check("airbase icons cover catalog, preview and both management grids", all(f'typeof({t})' in icons for t in ("HabModuleListItem", "HabitatsScreenController", "StationGridCell", "BaseGridCell")))
check("unfinished construction keeps native grid icon", all(text in icons for text in ("module.underConstruction || module.moduleTemplate == null", "moduleState.underConstruction || moduleState.moduleTemplate == null")))
check("both grids use their native fallback and reset recycled sprites", all(text in icons for text in ("module.moduleTemplate.stationIconResource", "moduleState.moduleTemplate.baseIconResource", "ModuleIcons.RestoreLayout(___moduleImage);", "ModuleIcons.ApplyLayout(")))
check("facility logical size is separate from ship icons", all(text in icons for text in ('filename == "co_orbital_airbase.png"', 'filename.StartsWith("co_orbital_airbase_layout_"', 'filename.StartsWith("co_surface_airbase_layout_"', '? 512 : 256')))
check("optional missing PNG preserves native asset", "if (icon == null) return;" in icons)
visuals = json.loads((ROOT / "content/config/station-airbase-visuals.json").read_text(encoding="utf-8-sig"))
visual_modules = {entry["templateId"]: entry for entry in visuals["modules"]}
check("layout artwork has native logical size and no grade text overlay", visuals.get("managementLayoutLogicalSize") == 512 and visuals.get("managementLayoutGradeOverlay") is False)
for family in ("Orbital", "Surface"):
    for tier in (1, 2, 3):
        name = f"CO_{family}AirbaseT{tier}"
        filename = f"co_{family.lower()}_airbase_layout_{tier}.png"
        asset = DEV / "Icons" / filename
        image = asset.read_bytes() if asset.is_file() else b""
        dimensions = struct.unpack(">II", image[16:24]) if len(image) >= 33 else (0, 0)
        check(f"{name}: unique square alpha layout asset", len(image) >= 33 and image[:8] == b"\x89PNG\r\n\x1a\n" and 256 <= dimensions[0] == dimensions[1] <= 2048 and image[25] in (4, 6))
        binding = visual_modules.get(name, {})
        fallback = modules[name]["baseIconResource" if family == "Surface" else "stationIconResource"]
        check(f"{name}: management art binding and native fallback", binding.get("managementLayoutIconFile") == f"dev/Icons/{filename}" and binding.get("managementIconFallback") == fallback and filename in icons)
        check(f"{name}: catalog badge retained", binding.get("customIconFile") == "dev/Icons/co_orbital_airbase.png")
check("defense category hook changes only UI predicate", 'typeof(HabitatsScreenController), "ModuleFilterConditionMet"' in icons and "moduleFilter != HabitatsScreenController.AvailableModuleFilters.SpaceCombat" in icons)
check("defense category hook covers both airport families", all(f'module.dataName == "{name}"' in icons for name in modules))
generator = (ROOT / "tools/generate_content.py").read_text(encoding="utf-8-sig")
check("primary generator preserves station additions", "generate_stations(game)" in generator and "generate_station_content import generate as generate_stations" in generator)
manifest = json.loads((ROOT / "content/content-manifest.json").read_text(encoding="utf-8-sig"))
entry_ids = [entry["id"] for entry in manifest["entries"]]
check("manifest IDs are unique and total is accurate", len(entry_ids) == len(set(entry_ids)) == manifest["templateCount"])
all_content = {(path.stem, name) for path in (DEV / "Templates").glob("TI*Template.json") for name in rows(path)}
check("manifest exactly covers generated templates", {(entry["templateType"], entry["id"]) for entry in manifest["entries"]} == all_content)
check("manifest records original native module hash", manifest["source"]["sha256"].get("TIHabModuleTemplate.json") == hashlib.sha256((NATIVE / "TIHabModuleTemplate.json").read_bytes()).hexdigest())
check("manifest references all reused station models without copying assets", all(m["stationModelResource"] in manifest["resourcePolicy"]["modelResources"] and m["stationDestructionResource"] in manifest["resourcePolicy"]["destructionResources"] for m in modules.values()) and manifest["resourcePolicy"]["bundleOriginalGameAssets"] is False)
check("station visual bindings are implemented, no longer planned", "config/station-airbase-visuals.json" in manifest.get("visualBindings", []) and "config/station-airbase-visuals.json" not in manifest.get("plannedVisualBindings", []))
report = {"passed": all(x["passed"] for x in checks), "count": len(checks), "checks": checks}
output = ROOT / "work/feedback-20261027/station-content-audit.json"
output.parent.mkdir(parents=True, exist_ok=True)
output.write_text(json.dumps(report, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
for entry in checks:
    if not entry["passed"]:
        print("FAIL", entry["name"])
print(f"{sum(x['passed'] for x in checks)}/{len(checks)} station content checks passed")
raise SystemExit(0 if report["passed"] else 1)
