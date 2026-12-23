"""Validate generated carrier content against the installed vanilla schema and IDs."""
from __future__ import annotations

import argparse
from collections import Counter
import hashlib
import json
from pathlib import Path
import struct
import sys


ROOT = Path(__file__).resolve().parents[1]
DEFAULT_GAME = Path(r"C:\Program Files (x86)\Steam\steamapps\common\Terra Invicta")
CARRIER_MODELS = {
    "CO_LightCarrier": ("Battleship", 0), "CO_LightAviationWarship": ("Battleship", 1),
    "CO_FleetCarrier": ("Dreadnought", 0), "CO_AviationBattleship": ("Dreadnought", 1),
    "CO_Supercarrier": ("AlienMothership", 0), "CO_AviationCapitalShip": ("Titan", 1),
}


def read(path: Path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def native_open_single_drive(row: dict) -> bool:
    """Independent translation of native openCycleCooling for single engines."""
    if row.get("thrusters") != 1:
        return False
    if row.get("cooling") == "Open":
        return True
    if row.get("cooling") != "Calc":
        return False
    if row.get("driveClassification") in ("Fission_Pulse", "Fusion_Pulse"):
        return True
    f32 = lambda value: struct.unpack("f", struct.pack("f", value))[0]
    return f32(f32(row["thrust_N"]) / f32(f32(row["EV_kps"]) * 1000)) >= 3


def native_drive_power_gw(drive: dict) -> float:
    if drive["driveClassification"] in ("Chemical", "NuclearSaltWater", "Fission_Pulse", "Fusion_Pulse"):
        return 0.0
    return drive["thrust_N"] * drive["EV_kps"] * 0.5 / 1_000_000 / drive["efficiency"]


def native_drive_plant_compatible(drive: dict, plant: dict) -> bool:
    requirement, plant_class = drive["requiredPowerPlant"], plant["powerPlantClass"]
    compatible_type = (requirement == "Any_General" or requirement == plant_class or
                       (plant_class == "Molten_Salt_Core_Fission" and requirement in
                        ("Solid_Core_Fission", "Liquid_Core_Fission")))
    # The aircraft catalogue deliberately contains no magnetic-fusion drives.
    return compatible_type and plant["maxOutput_GW"] >= native_drive_power_gw(drive)


def validate(game: Path) -> int:
    content = ROOT / "content"
    manifest = read(content / "content-manifest.json")
    vanilla_dir = game / "TerraInvicta_Data/StreamingAssets/Templates"
    vanilla_by_type = {}
    for path in vanilla_dir.glob("*.json"):
        try:
            rows = read(path)
        except (ValueError, UnicodeDecodeError):
            continue
        if isinstance(rows, list):
            vanilla_by_type[path.stem] = {row["dataName"]: row for row in rows if isinstance(row, dict) and "dataName" in row}
    errors = []
    assertions = 0

    def check(condition: bool, message: str) -> None:
        nonlocal assertions
        assertions += 1
        if not condition:
            errors.append(message)

    check(manifest["defaultLoadEnabled"] is False, "Incomplete carrier templates must not be in the default package.")
    generated = {path.stem: read(path) for path in (content / manifest["templateDirectory"]).glob("*.json")}
    all_original = {identifier for rows in vanilla_by_type.values() for identifier in rows}
    identifiers = [row["dataName"] for rows in generated.values() for row in rows]
    check(len(identifiers) == len(set(identifiers)), "Duplicate new template ID.")
    expected_counts = {"TIShipHullTemplate": 10, "TIProjectTemplate": 86, "TIUtilityModuleTemplate": 16,
                       "TIDriveTemplate": 39, "TIPowerPlantTemplate": 24, "TIBatteryTemplate": 4,
                       "TIHeatSinkTemplate": 12, "TIMissileTemplate": 34, "TIGunTemplate": 2,
                       "TIHabModuleTemplate": 6, "TINarrativeEventTemplate": 1}
    check({kind: len(rows) for kind, rows in generated.items()} == expected_counts,
          "Expected complete 234-template aircraft, airport, milestone and faction content slice.")
    check(set(identifiers) == {entry["id"] for entry in manifest["entries"]}, "Manifest/template ID mismatch.")
    for identifier in identifiers:
        check(identifier.startswith("CO_"), f"Missing CO_ prefix: {identifier}")
        check(identifier not in all_original, f"Template overwrites vanilla: {identifier}")
    mod_by_id = {row["dataName"]: row for rows in generated.values() for row in rows}
    original_projects = vanilla_by_type["TIProjectTemplate"]
    all_projects = set(original_projects) | {row["dataName"] for row in generated["TIProjectTemplate"]}
    all_tech = set(vanilla_by_type["TITechTemplate"])
    all_prereqs = all_projects | all_tech
    enum_fields = ("techCategory", "AI_techRole", "AI_projectRole", "repeatable", "habType", "targetType")

    # Not every serialized native subclass happens to use every inherited field.
    # Read-only decompilation confirms the heat-sink -> module -> part -> data
    # hierarchy; TIDataTemplate declares friendlyName as a string property.
    native_types = ROOT / "work/update-0120/native-refit"
    for type_name, declaration in (
            ("TIDataTemplate", "public string friendlyName { get; protected set; }"),
            ("TIHeatSinkTemplate", "class TIHeatSinkTemplate : TIShipModuleTemplate"),
            ("TIShipModuleTemplate", "class TIShipModuleTemplate : TIShipPartTemplate"),
            ("TIShipPartTemplate", "class TIShipPartTemplate : TIDataTemplate")):
        check(declaration in (native_types / (type_name + ".cs")).read_text(encoding="utf-8-sig"),
              f"{type_name}: native inherited schema evidence changed.")

    for kind, rows in generated.items():
        originals = vanilla_by_type[kind].values()
        known_keys = {key for row in originals for key in row}
        if kind == "TIHeatSinkTemplate":
            known_keys.add("friendlyName")
        enum_values = {field: {row[field] for row in originals if field in row} for field in enum_fields}
        for row in rows:
            identifier = row["dataName"]
            check(set(row) <= known_keys, f"{identifier}: unsupported template fields {set(row) - known_keys}")
            if "friendlyName" in row:
                check(isinstance(row["friendlyName"], str), f"{identifier}: friendlyName must be a string.")
            for key, value in row.items():
                observed = [old[key] for old in originals if key in old and old[key] is not None]
                if observed and value is not None:
                    types = {type(item) for item in observed}
                    if isinstance(value, (float, int)) and not isinstance(value, bool):
                        type_ok = bool(types & {int, float})
                    else:
                        type_ok = type(value) in types
                    check(type_ok, f"{identifier}.{key}: wrong JSON type {type(value).__name__}")
            if "requiredProjectName" in row:
                check(row["requiredProjectName"] in all_projects, f"{identifier}: unknown required project.")
            for field in enum_fields:
                if field in row:
                    check(row[field] in enum_values[field], f"{identifier}: invalid {field}.")
            if "weightedBuildMaterials" in row:
                check(abs(sum(row["weightedBuildMaterials"].values()) - 1) < 1e-9, f"{identifier}: material weights must sum to 1.")
            for field in ("iconResource", "modelResource", "combatUIpath", "path1", "path2",
                          "baseIconResource", "stationIconResource", "stationModelResource", "stationDestructionResource"):
                if field in row:
                    observed = [old[field] for old in originals if field in old]
                    verified_appearance = False
                    if kind == "TIShipHullTemplate" and identifier in CARRIER_MODELS and field in (
                            "modelResource", "combatUIpath", "path1", "path2"):
                        source_name, appearance = CARRIER_MODELS[identifier]
                        verified_appearance = row[field] == [vanilla_by_type[kind][source_name][field][appearance]]
                    check(row[field] in observed or verified_appearance, f"{identifier}: unverified resource/path {field}.")
        original_hash = manifest["source"]["sha256"][kind + ".json"]
        actual_hash = hashlib.sha256((vanilla_dir / (kind + ".json")).read_bytes()).hexdigest()
        check(actual_hash == original_hash, f"{kind}: installed source changed; regenerate and review.")

    # Research references and dependency cycles; missing or cyclic prereqs prevent unlocks.
    project_graph = {identifier: row.get("prereqs", []) for identifier, row in original_projects.items()}
    project_graph.update({identifier: row.get("prereqs", []) for identifier, row in vanilla_by_type["TITechTemplate"].items()})
    project_graph.update({row["dataName"]: row["prereqs"] for row in generated["TIProjectTemplate"]})
    active, complete = set(), set()

    def visit(identifier: str) -> None:
        if identifier in complete:
            return
        if identifier in active:
            errors.append("Research prerequisite cycle at " + identifier)
            return
        active.add(identifier)
        for prereq in project_graph.get(identifier, []):
            check(prereq in all_prereqs, f"{identifier}: missing research prerequisite {prereq}")
            visit(prereq)
        active.remove(identifier)
        complete.add(identifier)

    for row in generated["TIProjectTemplate"]:
        visit(row["dataName"])
        check(row["researchCost"] > 0, f"{row['dataName']}: research cost must be positive.")

    def research_requires(project_id: str, prerequisite: str) -> bool:
        pending, seen = [project_id], set()
        while pending:
            item = pending.pop()
            if item == prerequisite:
                return True
            if item not in seen:
                seen.add(item)
                pending.extend(project_graph.get(item, []))
        return False

    for tier in range(2, 5):
        check(f"CO_Project_FighterT{tier - 1}" in mod_by_id[f"CO_Project_FighterT{tier}"]["prereqs"], "Fighter project chain skips a tier.")
    check("Project_Titans" in mod_by_id["CO_Project_Supercarrier"]["prereqs"], "Carrier must require Titans.")

    # Validate hardpoint counts, legal cells and compact, saved-design-compatible aircraft layouts.
    legal_slots = {slot["moduleSlotType"] for row in vanilla_by_type["TIShipHullTemplate"].values() for slot in row.get("shipModuleSlots", [])}
    for row in generated["TIShipHullTemplate"]:
        identifier = row["dataName"]
        slots = row["shipModuleSlots"]
        counts = Counter(item["moduleSlotType"] for item in slots)
        check(len({(item["x"], item["y"]) for item in slots}) == len(slots), f"{identifier}: overlapping slot cells.")
        check(all(item["moduleSlotType"] in legal_slots for item in slots), f"{identifier}: invalid slot enum.")
        check(all(0 <= item["x"] <= 9 and 0 <= item["y"] <= 6 for item in slots), f"{identifier}: out-of-layout slot.")
        for field, kind in (("internalModules", "Utility"), ("noseHardpoints", "NoseHardPoint"), ("hullHardpoints", "HullHardPoint")):
            check(counts[kind] == row[field], f"{identifier}: {field} count mismatch.")
        for kind in ("Drive", "PowerPlant", "Radiator", "Propellant", "NoseArmor", "LateralArmor", "TailArmor"):
            check(counts[kind] == 1, f"{identifier}: needs exactly one {kind}.")
        check(row["alien"] is False, f"{identifier}: human hull marked alien.")
        body = [s for s in slots if s['moduleSlotType'] in
                ('Drive','PowerPlant','Radiator','Utility','HullHardPoint','NoseHardPoint')]
        for kind in ('Utility','HullHardPoint','NoseHardPoint'):
            cells={(s['x'],s['y']) for s in body if s['moduleSlotType']==kind}
            check(cells=={(x,6-y) for x,y in cells}, f'{identifier}: {kind} is not symmetric about the propulsion axis.')
        touching=lambda a,b: (abs(a[0]-b[0])==1 and abs(a[1]-b[1])<=1) or (a[0]==b[0] and abs(a[1]-b[1])==2)
        body_cells={(s['x'],s['y']) for s in body}
        reached={(0,3)}
        while True:
            expanded=reached | {b for b in body_cells if any(touching(a,b) for a in reached)}
            if expanded==reached: break
            reached=expanded
        check(reached==body_cells, f'{identifier}: disconnected visible body slots.')
        for kind,x in (('TailArmor',0),('LateralArmor',8),('NoseArmor',9)):
            check([(s['x'],s['y']) for s in slots if s['moduleSlotType']==kind]==[(x,6)],
                  f'{identifier}: armor must keep its reserved native spinner-equipped cell.')
        if identifier.startswith("CO_Fighter"):
            check(row["noShipyardBuild"] is True and row["simpleHull"] is True, f"{identifier}: wrong aircraft flags.")
            check(row["missionControl"] == 0, f"{identifier}: combat aircraft must not duplicate hangar MC.")
            original_types = (["Drive", "PowerPlant", "Radiator", "TailArmor", "LateralArmor",
                               "NoseArmor", "Propellant", "NoseHardPoint"] +
                              ["Utility"] * row["internalModules"] + ["HullHardPoint"] * row["hullHardpoints"])
            check([item["moduleSlotType"] for item in slots] == original_types,
                  f"{identifier}: changed saved aircraft slot indices/types.")
            check(max(item["x"] for item in body) - min(item["x"] for item in body) <= 6,
                  f"{identifier}: aircraft body should fit seven compact columns.")
            check((slots[0]["x"], slots[0]["y"]) == (0, 3),
                  f"{identifier}: drive requires the native spinner-equipped cell (0,3).")
            check((slots[6]["x"], slots[6]["y"]) == (0, 0),
                  f"{identifier}: propellant requires a native numeric-input cell.")
            # The adapter puts armor in its own row, without changing native
            # destination indices or placing spinner controls on ordinary cells.
            armor_x={'TailArmor':0,'LateralArmor':4.5,'NoseArmor':9}
            drawn = [(armor_x[s['moduleSlotType']], 6 + 96 / 37)
                     if s['moduleSlotType'] in armor_x else (s['x'],s['y']) for s in slots]
            check(all(abs(a[0] - b[0]) >= 1 or abs(a[1] - b[1]) >= 2
                      for i, a in enumerate(drawn) for b in drawn[i + 1:]),
                  f"{identifier}: rendered single-cell icons overlap.")
            weapons=[(s['x'],s['y']) for s in body if s['moduleSlotType']=='HullHardPoint']
            check(all(not touching(a,b) for i,a in enumerate(weapons) for b in weapons[i+1:]),
                  f'{identifier}: aircraft weapon cells must remain isolated single slots.')
    carrier = mod_by_id["CO_Supercarrier"]
    carrier_slots = carrier["shipModuleSlots"]
    original_slot_types = (["Drive", "PowerPlant", "Radiator", "TailArmor", "LateralArmor", "NoseArmor",
                            "Propellant", "Utility"] + ["HullHardPoint"] * 6 + ["Utility"] * 9)
    check([item["moduleSlotType"] for item in carrier_slots] == original_slot_types,
          "Carrier slot indices/types must remain compatible with saved 0.3.1 designs and hangar bindings.")
    utility_slots = [item for item in carrier_slots if item["moduleSlotType"] == "Utility"]
    check(len(utility_slots) == 10, 'Expeditionary carrier retains ten independent utility slots.')
    check(carrier["modelResource"] == ["ships/AlienMothership"], "Expeditionary carrier must retain the native alien mothership model.")
    check(carrier["noShipyardBuild"] is False, "Human carrier should be shipyard-buildable after release.")
    carrier_expected = {
        "CO_LightCarrier": (1500, 28, 220, 30, 0, 2, 6, 200, 3, 50),
        "CO_LightAviationWarship": (1800, 36, 210, 30, 2, 2, 5, 200, 3, 65),
        "CO_FleetCarrier": (2600, 44, 300, 40, 0, 4, 8, 240, 4, 65),
        "CO_AviationBattleship": (2900, 48, 280, 35, 2, 4, 7, 240, 4, 85),
        "CO_Supercarrier": (4000, 64, 400, 45, 0, 6, 10, 270, 5, 80),
        "CO_AviationCapitalShip": (3800, 64, 340, 40, 3, 2, 8, 270, 5, 110),
    }
    for identifier, expected in carrier_expected.items():
        row = mod_by_id[identifier]
        check(tuple(row[field] for field in ("mass_tons", "structuralIntegrity", "length_m", "width_m",
              "noseHardpoints", "hullHardpoints", "internalModules", "baseConstructionTime_days", "missionControl", "crew")) == expected,
              f"{identifier}: differs from realistic-scale rebalance specification.")
        source_name, appearance = CARRIER_MODELS[identifier]
        construction_peer = "Titan" if source_name == "AlienMothership" else source_name
        check(row["baseConstructionTime_days"] == vanilla_by_type["TIShipHullTemplate"][construction_peer]["baseConstructionTime_days"],
              f"{identifier}: construction time must match its human native peer.")
        source = vanilla_by_type["TIShipHullTemplate"][source_name]
        check(all(row[field] == [source[field][appearance]] for field in
                  ("modelResource", "combatUIpath", "path1", "path2")) and
              row["shipyardyOffset"] == source["shipyardyOffset"] and row["noShipyardBuild"] is False,
              f"{identifier}: native carrier model/UI/engine appearance or build policy mismatch.")
    for tier, expected in enumerate(((22, 5, 24, 5), (20, 4.5, 22, 2), (20, 4.5, 20, 1), (18, 4, 16, 0)), 1):
        row = mod_by_id[f"CO_FighterT{tier}"]
        check(tuple(row[field] for field in ("length_m", "width_m", "mass_tons", "crew")) == expected,
              f"T{tier}: compact hull size/mass/crew mismatch.")

    bridge = mod_by_id["CO_AviationCommandBridge"]
    check(bridge["specialModuleRules"] == ["ReduceFleetMCConsumption"] and bridge["specialModuleValue"] == 0.8,
          "Bridge must retain MC rule first and avoid invented vanilla ECM rules.")
    rules = read(content / "config/carrier-content-rules.json")
    check(rules["contentReleaseEnabled"] is False, "Runtime content release must remain disabled.")
    check({row["hullId"] for row in rules["carrierHulls"]} == set(carrier_expected), "Carrier eligibility list must contain all six aviation hulls.")
    for config in rules["carrierHulls"]:
        project = mod_by_id[config["projectId"]]
        check(project["prereqs"] == [config["nativeProjectId"], config["previousProjectId"]],
              f"{config['projectId']}: wrong native/aviation branch prerequisites.")
        check(project["researchCost"] == {"Project_FleetCombatants": 2500, "Project_ShipsoftheLine": 5000, "Project_Titans": 10000}[config["nativeProjectId"]],
              f"{config['projectId']}: wrong tier research cost.")
    for pair in rules["hangarPairs"]:
        main, service = mod_by_id[pair["hangarId"]], mod_by_id[pair["serviceId"]]
        check(main["specialModuleRules"] == service["specialModuleRules"] == [], "Hangar must not fake vanilla functionality.")
        check(main["noCombatRepair"] and service["noCombatRepair"], "Hangar should not auto-replenish through combat repair.")
        check(main["mass_tons"] == pair["emptyInfrastructureMassTons"] == 200 and main["crew"] == 12 and main["powerRequirement_MW"] == 2,
              "Single-slot hangar must include complete infrastructure.")
        check(service["mass_tons"] == service["crew"] == service["powerRequirement_MW"] == 0,
              "Legacy service placeholder must not duplicate infrastructure or personnel.")
        check(pair["capacity"] == 4 and pair["occupiedUtilitySlots"] == 1 and pair["missionControlPerPair"] == 0, "Wrong hangar capacity/slots/MC.")
        check(pair["requiresCarrierHull"] and pair["legacyServiceModule"] and not pair["serviceModulePlayerSelectable"], "Wrong legacy/hull installation policy.")

    # Orbital airbases remain paid aircraft facilities, never accidental native
    # shipyards or weapon platforms. Their original models are referenced only.
    station_visuals = read(content / "config/station-airbase-visuals.json")
    station_specs = station_visuals["modules"]
    check({entry["templateId"] for entry in station_specs} ==
          {f"CO_{family}AirbaseT{tier}" for family in ("Orbital", "Surface") for tier in (1, 2, 3)}, "Airport metadata must cover both three-tier families.")
    for tier, source_id in enumerate(("SpaceDock", "Shipyard", "Spaceworks"), 1):
        row = mod_by_id[f"CO_OrbitalAirbaseT{tier}"]
        original = vanilla_by_type["TIHabModuleTemplate"][source_id]
        project = mod_by_id[row["requiredProjectName"]]
        spec = next(item for item in station_specs if item["templateId"] == row["dataName"])
        check(row["habType"] == "Station" and row["tier"] == tier, f"{row['dataName']}: wrong orbit-only tier.")
        check(not row["spaceCombatModule"] and not row["allowsShipConstruction"] and not row["allowsResupply"],
              f"{row['dataName']}: inherited a native shipyard/weapon/resupply behavior.")
        check(row["specialRules"] == ["PowerFirst"] and row["constructionTimeModifier"] == 1 and row["missionControl"] == 0,
              f"{row['dataName']}: inherited native economic behavior.")
        check(row.get("upgradesFromName") == (None if tier == 1 else f"CO_OrbitalAirbaseT{tier-1}") and row["onePerHab"] and not row["disable"] and not row["noBuild"] and not row["alienModule"],
              f"{row['dataName']}: unbuildable or incomplete singleton upgrade chain.")
        check(row["power"] < 0 and row["baseMass_tons"] > 0,
              f"{row['dataName']}: station facility lacks actual mass or power cost.")
        for field in ("stationModelResource", "stationDestructionResource", "stationIconResource"):
            check(row[field] == original[field], f"{row['dataName']}: invalid reused {field}.")
        check(original["requiredProjectName"] in project["prereqs"] and
              (tier == 1 or f"CO_Project_OrbitalAirbaseT{tier - 1}" in project["prereqs"]),
              f"{row['dataName']}: station research chain bypassed.")
        check(not any(key.startswith("altPrereq") for key in project), f"{row['dataName']}: alternate native prerequisite leaked.")
        check((spec["aircraftCapacity"], spec["maximumAircraftTier"], spec["aircraftServiceLanes"]) ==
              ((8, 2, 1), (16, 3, 2), (32, 4, 4))[tier - 1],
              f"{row['dataName']}: unrelated pending station rebalance was applied.")
    check(manifest["resourcePolicy"]["bundleOriginalGameAssets"] is False,
          "Original station or ship assets must not be bundled.")

    policy = read(content / "config/fighter-equipment-policy.json")
    check(policy["defaultDecision"] == "deny" and policy["allowStandardShipEquipmentByDefault"] is False, "Equipment must fail closed.")
    check(policy["allowMagazines"] is False, "Fighter magazines must remain forbidden.")
    for kind, allowed in policy["allowTemplateIdsByType"].items():
        check(kind in vanilla_by_type, f"Unknown equipment template class {kind}.")
        for identifier in allowed:
            check(identifier in vanilla_by_type.get(kind, {}) or identifier in mod_by_id, f"Unknown equipment whitelist ID {identifier}.")
    check("NanotubeFilament" in policy["allowTemplateIdsByType"]["TIRadiatorTemplate"], "T1 radiator missing.")
    check("Project_NanotubeFilamentRadiator" in mod_by_id["CO_Project_FighterT1"]["prereqs"], "T1 usable radiator research missing.")
    flat_policy = read(content / "dev/Configuration/aircraft-equipment.json")
    full_expected = {identifier for allowed in policy["allowTemplateIdsByType"].values() for identifier in allowed}
    check(set(flat_policy["allowedPartIdsByTier"]) == {"1", "2", "3", "4"}, "Runtime equipment policy needs all four tiers.")
    for tier, allowed in flat_policy["allowedPartIdsByTier"].items():
        check(set(allowed) == full_expected and len(allowed) == len(set(allowed)), f"T{tier}: runtime/evidence equipment policy mismatch.")
    for grade in range(1, 4):
        ecm, targeting = mod_by_id[f"CO_FighterECM{grade}"], mod_by_id[f"CO_FighterTargeting{grade}"]
        check(ecm["specialModuleRules"] == ["ECM"] and abs(ecm["specialModuleValue"] - grade * 0.2) < 1e-8,
              f"ECM{grade}: base ECM value must not include acquisition-only bonus.")
        check(ecm["requiredProjectName"] == f"Project_ECM{grade}", f"ECM{grade}: original research prerequisite changed.")
        check(targeting["specialModuleRules"] == ["TargetingComputer"] and
              abs(targeting["specialModuleValue"] - [0.1, 0.3, 0.5][grade - 1]) < 1e-8,
              f"Targeting{grade}: wrong base targeting value.")
        check(targeting["requiredProjectName"] == f"Project_TargetingComputer{grade}", f"Targeting{grade}: original research prerequisite changed.")

    # Check copied ammunition separately from launcher changes; we do not buff warhead physics.
    equipment_evidence = read(content / "config/compact-equipment-evidence.json")
    check(equipment_evidence["propellantTankMassTons"] == 5, "Aircraft tank plan must remain 5 t, not vanilla's 100 t.")
    missile_physics_fields = ("warheadClass", "ammoMass_kg", "fuelMass_kg", "systemMass_kg", "warheadMass_kg",
                             "EV_kps", "acceleration_g", "deltaV_kps", "flatDamage_MJ", "shapedChargeAngle",
                             "thrustRamp_s", "rotation_degps", "turnRamp_s", "maneuver_angle")
    for source_entry in equipment_evidence["weaponSources"]:
        row = mod_by_id[source_entry["id"]]
        check(row["mount"] in ("OneHull", "OneNose"), f"{row['dataName']}: real one-slot ship mount required by model/UI adapters.")
        check("shipWeapon" not in row and "fighterOnlyWeapon" not in row, "Derived weapon flags must not be faked in JSON.")
        if "warheadClass" not in source_entry:
            check(row["magazine"] == 200, f"{row['dataName']}: cannon ammunition should be 200 rounds.")
            continue
        source = vanilla_by_type["TIMissileTemplate"][source_entry["sourceId"]]
        for field in missile_physics_fields:
            check(row.get(field) == source.get(field), f"{row['dataName']}: changed ammunition physics {field}.")
        is_torpedo = "Torpedo" in source_entry["sourceId"]
        check(row["mount"] == ("OneNose" if is_torpedo else "OneHull"), f"{row['dataName']}: wrong missile/torpedo slot.")
        check(row["magazine"] == (2 if is_torpedo else 4), f"{row['dataName']}: wrong ammunition count.")
        specialized = source_entry["scope"] != "common-human"
        expected_mass = 4 if is_torpedo and (specialized or row["warheadClass"] == "Nuclear") else 3
        check(row["baseWeaponMass_tons"] == expected_mass,
              f"{row['dataName']}: wrong compact fixed launcher mass.")
        if specialized:
            engineering = mod_by_id[row["requiredProjectName"]]
            check(engineering["factionPrereq"] == [source_entry["scope"]], f"{row['dataName']}: wrong faction restriction.")
            if source_entry["scope"] == "SubmitCouncil":
                check(research_requires(row["requiredProjectName"], "Project_HydraDiplomacy") and
                      research_requires(row["requiredProjectName"], "Project_TheirWarships"),
                      f"{row['dataName']}: lacks the Servants human-accessible cooperation prerequisites.")
                check(not research_requires(row["requiredProjectName"], source["requiredProjectName"]),
                      f"{row['dataName']}: accidentally requires an inaccessible alien master project.")
            else:
                check(research_requires(row["requiredProjectName"], source["requiredProjectName"]),
                      f"{row['dataName']}: faction adaptation bypasses original engineering.")
        else:
            check(row["requiredProjectName"] == source["requiredProjectName"], f"{row['dataName']}: bypasses original weapon research.")
        if is_torpedo and not specialized:
            check(row["warheadClass"] not in ("ShapedNuclear", "Antimatter"), "Faction-only torpedo accidentally made common.")
    for drive_info in equipment_evidence["propulsion"]:
        row = mod_by_id[drive_info["id"]]
        source = vanilla_by_type["TIDriveTemplate"][drive_info["sourceId"]]
        check(native_open_single_drive(source) and row["cooling"] == "Open",
              f"{row['dataName']}: not an eligible original open-cycle drive.")
        check(row["requiredPowerPlant"] == source["requiredPowerPlant"],
              f"{row['dataName']}: changed original reactor compatibility.")
        check(row["thrusters"] == 1 and row["EV_kps"] == source["EV_kps"] and row["thrustCap"] == source["thrustCap"],
              f"{row['dataName']}: altered original exhaust/boost mechanism.")
        for field in ("efficiency", "driveClassification", "propellant", "perTankPropellantMaterials", "powerGen"):
            check(row.get(field) == source.get(field), f"{row['dataName']}: changed native {field}.")
        check(source["requiredProjectName"] in mod_by_id[row["requiredProjectName"]]["prereqs"], "Drive miniaturization bypasses original research.")
        check(research_requires(row["requiredProjectName"], "CO_Project_FighterT1"),
              f"{row['dataName']}: miniaturization lacks the aircraft research prerequisite.")
        check(any(native_drive_plant_compatible(row, plant) for plant in generated["TIPowerPlantTemplate"]),
              f"{row['dataName']}: no available aircraft reactor can actually power the drive.")
        expected_mass = row["flatMass_tons"] + row["thrust_N"] * row["EV_kps"] * 0.5 / 1_000_000 * row["specificPower_kgMW"]
        check(abs(drive_info["unboostedDriveMassTons"] - expected_mass) < 1e-8, "Drive mass evidence has wrong units.")
    old_t4_drive = next((item for item in equipment_evidence["propulsion"]
                        if item["id"] == "CO_FighterAdvancedMinimagDrivex1"), None)
    check(old_t4_drive is not None and old_t4_drive["maximumWetMassFor20gTons"] > 180,
          "The released advanced Minimag drive is missing or lost its 20 g potential.")

    powertrain = read(content / "config/aircraft-powertrain-evidence.json")
    originals_open = {name for name, row in vanilla_by_type["TIDriveTemplate"].items()
                      if native_open_single_drive(row) and not row.get("alien") and not row.get("disable")}
    excluded_drives = {"FlareDrivex1", "FirestarFissionLanternx1"}
    excluded_plants = {"GasCoreFissionReactorIV", "GasCoreFissionReactorV", "GasCoreFissionReactorVI"}
    mapping = powertrain["sourceToDriveId"]
    check(len(originals_open) == powertrain["sourceOpenFamilyCount"] == 40, "Native open-cycle family count mismatch.")
    check(set(powertrain["excludedDriveSourceIds"]) == excluded_drives, "Forbidden high-output gas-core drives changed.")
    check(set(powertrain["excludedPowerPlantSourceIds"]) == excluded_plants, "Forbidden high-output gas-core reactors changed.")
    check(set(mapping) == originals_open - excluded_drives and len(set(mapping.values())) == 38,
          "Aircraft catalogue omits an allowed open-cycle family or includes a forbidden family.")
    check(set(mapping.values()) | {"CO_FighterExodusPulseDrivex1"} == {row["dataName"] for row in generated["TIDriveTemplate"]},
          "Open-cycle source mapping does not exactly cover generated drives.")
    check(powertrain["propulsion"] == equipment_evidence["propulsion"], "Powertrain and compact propulsion evidence differ.")
    check({item["sourceId"]: item["id"] for item in powertrain["propulsion"]} == mapping,
          "Propulsion evidence does not match source mapping.")
    for drive_info in powertrain["propulsion"]:
        row = mod_by_id[drive_info["id"]]
        paired = mod_by_id[drive_info["pairedPlantId"]]
        expected_power = native_drive_power_gw(row)
        check(abs(expected_power - drive_info["maxOutputRequiredGW"]) < 1e-7,
              f"{row['dataName']}: drive power evidence has wrong units.")
        check(native_drive_plant_compatible(row, paired) and paired["maxOutput_GW"] >= expected_power + 0.01,
              f"{row['dataName']}: paired compact reactor lacks the 10 MW systems margin.")
        if row["requiredPowerPlant"] != "Any_General":
            check(research_requires(row["requiredProjectName"], paired["requiredProjectName"]),
                  f"{row['dataName']}: drive research does not provide an adequate compatible reactor.")

    source_plants = vanilla_by_type["TIPowerPlantTemplate"]
    early_fuel = {"FuelCellI", "FuelCellII", "FuelCellIII"}
    early_solid = {"SolidCoreFissionReactor" + numeral for numeral in ("VI", "VII", "VIII", "IX", "X")}
    late_fission = ({"MoltenSaltFissionReactor" + n for n in ("I", "II")} |
                    {prefix + n for prefix in ("MoltenCoreFissionReactor", "VaporCoreFissionReactor", "GasCoreFissionReactor")
                     for n in ("I", "II", "III")})
    antimatter = {"AntimatterPlasmaCoreReactor" + n for n in ("I", "II", "III")} | {"AntimatterBeamCoreReactor"}
    expected_plant_sources = early_fuel | early_solid | late_fission | antimatter
    check({entry["sourceId"] for entry in powertrain["powerPlants"]} == expected_plant_sources,
          "Compact reactor catalogue differs from the allowed small-solid/fuel/advanced/antimatter scope.")
    check({entry["id"] for entry in powertrain["powerPlants"]} | {"CO_FighterExodusAuxiliaryReactor"} ==
          {row["dataName"] for row in generated["TIPowerPlantTemplate"]}, "Reactor provenance omits generated equipment.")
    check(powertrain["advancedFissionGate"] == "AdvancedFissionSystems", "Wrong advanced-fission technology gate.")
    for entry in powertrain["powerPlants"]:
        source, row = source_plants[entry["sourceId"]], mod_by_id[entry["id"]]
        source_project = source.get("requiredProjectName")
        check(row["powerPlantClass"] == source["powerPlantClass"] and row["efficiency"] == source["efficiency"] and
              row["specificPower_tGW"] == source["specificPower_tGW"],
              f"{row['dataName']}: reactor class, efficiency or specific mass changed.")
        check(row["maxOutput_GW"] == entry["maxOutputGW"] and row["maxOutput_GW"] > 0,
              f"{row['dataName']}: reactor output evidence mismatch.")
        check(source_project is None or research_requires(row["requiredProjectName"], source_project),
              f"{row['dataName']}: original reactor engineering bypassed.")
        if entry["sourceId"] in early_fuel:
            check(entry["stage"] == "earlyFuel" and row["maxOutput_GW"] == 0.05,
                  f"{row['dataName']}: fuel-cell stage or output cap changed.")
        else:
            check(research_requires(row["requiredProjectName"], "CO_Project_FighterT1"),
                  f"{row['dataName']}: reactor adaptation lacks aircraft prerequisite.")
            check(abs(row["maxOutput_GW"] - source["maxOutput_GW"] * .05) < 1e-8,
                  f"{row['dataName']}: compact output does not follow 5% scaling.")
            if entry["sourceId"] in early_solid:
                check(entry["stage"] == "earlySolid" and source["specificPower_tGW"] <= 6,
                      f"{row['dataName']}: large native solid reactor accidentally enabled.")
            else:
                project = mod_by_id[row["requiredProjectName"]]
                expected_stage = "advancedFission" if entry["sourceId"] in late_fission else "antimatter"
                check(entry["stage"] == expected_stage and "AdvancedFissionSystems" in project["prereqs"] and
                      "CO_Project_FighterCompactFission" in project["prereqs"],
                      f"{row['dataName']}: advanced compact reactor gate bypassed.")
    for kind in ("TIDriveTemplate", "TIPowerPlantTemplate", "TIBatteryTemplate", "TIHeatSinkTemplate"):
        check(set(policy["allowTemplateIdsByType"][kind]) == {row["dataName"] for row in generated[kind]},
              f"{kind}: equipment whitelist omits a compact component or allows ordinary ship equipment.")

    # Technology upgrades retain native material efficiency, original project
    # gates, and the three released support-equipment IDs/performance values.
    battery_sources = {name: row for name, row in vanilla_by_type["TIBatteryTemplate"].items()
                       if not row.get("disable") and not name.startswith("Alien") and
                       not row.get("requiredProjectName", "").startswith("Project_Alien")}
    battery_mapping = {"CO_Fighter" + name.replace("-", ""): name for name in battery_sources}
    check(set(battery_mapping) == {row["dataName"] for row in generated["TIBatteryTemplate"]},
          "Battery upgrades omit a valid technology or revive disabled/alien equipment.")
    for identifier, source_id in battery_mapping.items():
        row, source = mod_by_id[identifier], battery_sources[source_id]
        check(row["mass_tons"] == 2 and row["crew"] == 0, f"{identifier}: wrong aircraft battery mass/crew.")
        check(row["requiredProjectName"] == (source.get("requiredProjectName") or "CO_Project_FighterT1"),
              f"{identifier}: battery bypasses original engineering.")
        check(row["weightedBuildMaterials"] == source["weightedBuildMaterials"], f"{identifier}: battery materials changed.")
        if source_id not in ("Lithium-IonBattery", "GrapheneBattery"):
            for field in ("energyCapacity_GJ", "rechargeRate_GJs"):
                check(abs(row[field] / 2 - source[field] / source["mass_tons"]) < 1e-8,
                      f"{identifier}: native battery {field} per tonne changed.")
    batteries = [mod_by_id[identifier] for identifier in ("CO_FighterLithiumIonBattery", "CO_FighterGrapheneBattery",
                 "CO_FighterQuantumBattery", "CO_FighterSuperconductingCoilBattery")]
    for field in ("energyCapacity_GJ", "rechargeRate_GJs"):
        check(all(a[field] < b[field] for a, b in zip(batteries, batteries[1:])), f"Battery {field} progression is reversed.")
    check((batteries[0]["energyCapacity_GJ"], batteries[0]["rechargeRate_GJs"],
           batteries[1]["energyCapacity_GJ"], batteries[1]["rechargeRate_GJs"]) == (2, .001, 4, .0025),
          "Released lithium-ion/graphene battery performance changed.")
    sink_sources = {name: row for name, row in vanilla_by_type["TIHeatSinkTemplate"].items()
                    if not row.get("disable") and not name.startswith("Alien") and
                    not row.get("requiredProjectName", "").startswith("Project_Alien")}
    check({"CO_Fighter" + name for name in sink_sources} == {row["dataName"] for row in generated["TIHeatSinkTemplate"]},
          "Heat-sink upgrades omit a material/size or include alien equipment.")
    for source_id, source in sink_sources.items():
        row = mod_by_id["CO_Fighter" + source_id]
        for field in ("mass_tons", "heatCapacity_GJ"):
            check(abs(row[field] - source[field] * .02) < 1e-9, f"{row['dataName']}: heat-sink {field} scale mismatch.")
        check(row["weightedBuildMaterials"] == source["weightedBuildMaterials"] and
              row["requiredProjectName"] == source["requiredProjectName"],
              f"{row['dataName']}: original storage material or research changed.")

    # Validate usable example combinations independently of the game designer.
    examples = read(content / "dev/Configuration/aircraft-design-examples.json")["designs"]
    check({design["tier"] for design in examples} == {1, 2, 3, 4}, "Need a complete example at each aircraft tier.")
    example_results = []
    for design in examples:
        tier = design["tier"]
        hull = mod_by_id[design["hullId"]]
        allowed = set(flat_policy["allowedPartIdsByTier"][str(tier)])
        part_ids = [design["driveId"], design["powerPlantId"], design["radiatorId"], design["armorId"]]
        part_ids += design["utilities"] + design["hullWeapons"] + design["noseWeapons"]
        check(all(identifier in allowed for identifier in part_ids), f"T{tier}: example uses a forbidden part.")
        check(len(design["utilities"]) <= hull["internalModules"], f"T{tier}: example exceeds utility slots.")
        check(len(design["hullWeapons"]) <= hull["hullHardpoints"] and len(design["noseWeapons"]) <= hull["noseHardpoints"],
              f"T{tier}: example exceeds weapon slots.")
        check(design["role"] == "SS_Interceptor", f"T{tier}: designer role must be a real vanilla enum.")
        check(design["propellantTanks"] > 0 and design["propellantTankMassTons"] == 5, f"T{tier}: missing small propellant load.")
        check(any(identifier in policy["allowTemplateIdsByType"]["TIBatteryTemplate"] for identifier in design["utilities"]),
              f"T{tier}: example needs a real battery.")
        for identifier in design["hullWeapons"]:
            check(mod_by_id[identifier]["mount"] == "OneHull", f"T{tier}: wrong body-weapon mount.")
        for identifier in design["noseWeapons"]:
            check(mod_by_id[identifier]["mount"] == "OneNose", f"T{tier}: wrong nose-weapon mount.")
        drive, plant = mod_by_id[design["driveId"]], mod_by_id[design["powerPlantId"]]
        check(native_drive_plant_compatible(drive, plant), f"T{tier}: sample drive/plant pairing is incompatible.")
        crew = hull["crew"] + sum(mod_by_id[identifier].get("crew", 0) for identifier in design["utilities"] + design["hullWeapons"] + design["noseWeapons"])
        utility_power_gw = sum(mod_by_id[identifier].get("powerRequirement_MW", 0) / 1000 for identifier in design["utilities"])
        systems_gw = (crew * 0.000005 + hull["consTier"] * 0.005 + utility_power_gw) * 1.1
        # Only self-powered missiles are present in these examples.
        output_gw = native_drive_power_gw(drive) + systems_gw / plant["efficiency"]
        check(output_gw <= plant["maxOutput_GW"], f"T{tier}: plant cannot supply the sample load.")
        required_research = set()
        for identifier in [design["hullId"]] + part_ids:
            item = mod_by_id.get(identifier)
            if item is None:
                item = next(rows[identifier] for rows in vanilla_by_type.values() if identifier in rows)
            if item.get("requiredProjectName"):
                required_research.add(item["requiredProjectName"])
        example_results.append({"tier": tier, "estimatedElectricalOutputGW": output_gw,
                                "maximumElectricalOutputGW": plant["maxOutput_GW"],
                                "directResearchRequirements": sorted(required_research),
                                "combatPerformanceTested": False})

    # Actual key=value localization convention, in both required languages.
    for kind, rows in generated.items():
        for language in ("chs", "en"):
            path = content / manifest["localizationDirectory"] / language / f"{kind}.{language}"
            lines = [line for line in path.read_text(encoding="utf-8").splitlines() if line.strip()]
            check(all("=" in line for line in lines), f"{path.name}: invalid localization line.")
            localized = dict(line.split("=", 1) for line in lines)
            check(len(localized) == len(lines), f"{path.name}: duplicate localization keys.")
            for row in rows:
                identifier = row["dataName"]
                if kind == "TINarrativeEventTemplate":
                    for key in (f"{kind}.displayName.{identifier}", f"{kind}.{identifier}.summary", f"{kind}.{identifier}.query", f"{kind}.{identifier}.option0", f"{kind}.{identifier}.optionDetail0", f"{kind}.{identifier}.optionResult0"):
                        check(bool(localized.get(key)), f"{identifier}: missing event localization {language} {key}")
                    continue
                required = ["displayName"] + (["abbr"] if kind == "TIShipHullTemplate" else ["description"])
                if kind == "TIProjectTemplate":
                    required.append("summary")
                for field in required:
                    check(bool(localized.get(f"{kind}.{field}.{identifier}")), f"{identifier}: missing {language} {field}.")

    report = {
        "validation": "installed-template-schema-and-content-consistency",
        "assertions": assertions, "passed": not errors, "errors": errors,
        "templateCount": len(identifiers), "gameLaunchTested": False, "combatTested": False,
        "sampleDesignChecks": example_results,
        "pendingReleaseBlockers": manifest["releaseGates"],
        "note": "Passing validates static data and references only. It does not implement or validate runtime carrier features.",
    }
    (content / "validation-report.json").write_text(json.dumps(report, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    print(json.dumps(report, ensure_ascii=False, indent=2))
    return 1 if errors else 0


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--game", type=Path, default=DEFAULT_GAME)
    sys.exit(validate(parser.parse_args().game))
