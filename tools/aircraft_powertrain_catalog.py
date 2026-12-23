"""Aircraft adaptations of audited vanilla open-cycle propulsion families.

Only new CO_ templates are registered. Existing serialized aircraft equipment
IDs are retained. Vanilla research and reactor compatibility remain meaningful.
"""
from __future__ import annotations

import copy
import math
import re


SCALE = 0.05
ADVANCED_FISSION = "AdvancedFissionSystems"
FORBIDDEN_PLANTS = {"GasCoreFissionReactorIV", "GasCoreFissionReactorV", "GasCoreFissionReactorVI"}
FORBIDDEN_DRIVES = {"FlareDrivex1", "FirestarFissionLanternx1"}
LEGACY_DRIVES = {
    "VentureLiquidRocketx1": ("CO_FighterVentureDrivex1", "冒险", "Venture", 1, 200, 0.35, 4.9),
    "SuperKronosLiquidRocketx1": ("CO_FighterSuperKronosDrivex1", "超级克洛诺斯", "Super Kronos", 2, 400, 1.0, 5.0),
    "MinimagOrionx1": ("CO_FighterMinimagDrivex1", "微型磁约束猎户座", "Minimag Orion", 3, 750, 0.5, 3.0),
    "AdvancedMinimagOrionx1": ("CO_FighterAdvancedMinimagDrivex1", "进阶微型磁约束猎户座", "Advanced Minimag Orion", 4, 1000, 0.5, 3.0),
}


def source_open_cycle(row: dict) -> bool:
    if row["cooling"] == "Open":
        return True
    if row["cooling"] != "Calc":
        return False
    return row["driveClassification"] in ("Fission_Pulse", "Fusion_Pulse") or (
        row["thrust_N"] / (row["EV_kps"] * 1000) >= 3)


def name(loc: dict, kind: str, row: dict) -> str:
    return re.sub(r"\s+x1$", "", loc.get(f"{kind}.displayName.{row['dataName']}",
                                        row.get("friendlyName", row["dataName"]))).strip()


def research_cost(vanilla: dict, project_id: str) -> int:
    original = vanilla["TIProjectTemplate"][project_id]["researchCost"]
    return min(3000, max(100, math.ceil(original * 0.1 / 50) * 50))


def drive_power_gw(row: dict) -> float:
    # Native selfPowered drives obtain propulsion energy from their propellant.
    if row["driveClassification"] in ("Chemical", "Fission_Pulse", "Fusion_Pulse", "NuclearSaltWater"):
        return 0.0
    return row["thrust_N"] * row["EV_kps"] / (2_000_000 * row["efficiency"])


def compatible(row: dict, plant: dict) -> bool:
    need, have = row["requiredPowerPlant"], plant["powerPlantClass"]
    return (need == "Any_General" or need == have or
            (have == "Molten_Salt_Core_Fission" and need in ("Solid_Core_Fission", "Liquid_Core_Fission")))


def generate_powertrain(vanilla: dict, vanilla_zh: dict, vanilla_en: dict,
                        register, project) -> dict:
    """Register 38 x1 drives and 23 power sources; return IDs and audit evidence."""
    plant_ids, drive_ids, plant_evidence, propulsion = [], [], [], []
    plants = []
    source_to_drive = {}
    solid = {"SolidCoreFissionReactor" + numeral for numeral in ("VI", "VII", "VIII", "IX", "X")}
    later = ("MoltenSaltFissionReactor", "MoltenCoreFissionReactor", "VaporCoreFissionReactor", "GasCoreFissionReactor")
    for source_id, original in vanilla["TIPowerPlantTemplate"].items():
        if original.get("disable") or original.get("alien") or source_id in FORBIDDEN_PLANTS:
            continue
        if source_id in ("FuelCellI", "FuelCellII", "FuelCellIII"):
            stage = "earlyFuel"
        elif source_id in solid:
            stage = "earlySolid"
        elif source_id.startswith(later):
            stage = "advancedFission"
        elif source_id.startswith(("AntimatterPlasmaCoreReactor", "AntimatterBeamCoreReactor")):
            stage = "antimatter"
        else:
            continue
        row = copy.deepcopy(original)
        identifier = "CO_Fighter" + source_id
        zh = "舰载" + name(vanilla_zh, "TIPowerPlantTemplate", original)
        en = "Aircraft " + name(vanilla_en, "TIPowerPlantTemplate", original)
        prereqs = []
        if stage == "earlyFuel":
            project_id = original.get("requiredProjectName") or "CO_Project_FighterT1"
            cap = 0.05
            # These released display names and IDs remain recognizable in saves.
            if source_id in ("FuelCellI", "FuelCellIII"):
                zh = "舰载燃料电池 " + source_id.removeprefix("FuelCell")
                en = "Aircraft Fuel Cell " + source_id.removeprefix("FuelCell")
        else:
            project_id = "CO_Project_Fighter" + source_id
            cap = round(original["maxOutput_GW"] * SCALE, 9)
            prereqs = [original["requiredProjectName"], "CO_Project_FighterT1"]
            if stage in ("advancedFission", "antimatter"):
                prereqs += [ADVANCED_FISSION, "CO_Project_FighterCompactFission"]
            if source_id == "SolidCoreFissionReactorVI":
                identifier = "CO_FighterCompactFission"
                project_id = "CO_Project_FighterCompactFission"
                zh, en = "舰载紧凑固芯裂变堆", "Aircraft Compact Solid-Core Reactor"
            gate_zh = "在进阶裂变系统的基础上，" if stage == "advancedFission" else ""
            gate_en = "Building on advanced fission systems, " if stage == "advancedFission" else ""
            created_project = project(project_id,
                    "舰载紧凑裂变动力" if source_id == "SolidCoreFissionReactorVI" else zh + "小型化",
                    "Aircraft Compact Fission Power" if source_id == "SolidCoreFissionReactorVI" else en + " Miniaturization",
                    200 if source_id == "SolidCoreFissionReactorVI" else research_cost(vanilla, original["requiredProjectName"]),
                    prereqs,
                    (f"{gate_zh}将{name(vanilla_zh, 'TIPowerPlantTemplate', original)}的反应控制、屏蔽和供能接口整合为紧凑的机载动力装置。小型反应堆为兼容的舰载推进器与机载设备供电；设计飞机时，仍须满足推进器的反应堆类别和功率需求。",
                     f"{gate_en}adapt {name(vanilla_en, 'TIPowerPlantTemplate', original)} reactor control, shielding and power interfaces into a compact aircraft power plant. It powers compatible propulsion and onboard equipment. An aircraft design must still meet its drive's reactor-class and output requirements."),
                    "Aircraft adaptation: 10% of native project RP, rounded to 50, bounded 100–3000; legacy VI remains 200.",
                    summary=(f"解锁{zh}，为兼容的舰载推进器和机载设备供电。", f"Unlocks the {en} to power compatible aircraft drives and onboard equipment."))
            if created_project is not None and source_id != "SolidCoreFissionReactorVI":
                native_project = vanilla["TIProjectTemplate"][original["requiredProjectName"]]
                for field in ("techCategory", "AI_techRole", "AI_projectRole"):
                    created_project[field] = native_project[field]
        row.update(dataName=identifier, friendlyName=en, crew=0,
                   maxOutput_GW=cap, requiredProjectName=project_id)
        register("TIPowerPlantTemplate", row, zh, en, "Aircraft-sized native-compatible power source",
                 ["equipment-whitelist", "aircraft-equipment-excluded-from-normal-ships"],
                 {"maxOutput_GW": "Fuel cells capped at 0.05 GW; reactors retain 5% of native maximum output.",
                  "crew": "Existing aircraft crew or autonomous controller operates the plant."},
                 (f"{name(vanilla_zh, 'TIPowerPlantTemplate', original)}的小型化版本，仅供舰载机使用。为推进器与机载设备供电，装置质量随飞机的功率需求增加。选择时须同时满足推进器的反应堆类别和输出要求。",
                  f"A compact {name(vanilla_en, 'TIPowerPlantTemplate', original)} exclusively for aircraft. Supplies propulsion and onboard equipment; its mass increases with the aircraft's power demand. Select a plant that meets both the drive's reactor-class and output requirements."))
        plant_ids.append(identifier)
        plants.append(row)
        plant_evidence.append({"id": identifier, "sourceId": source_id, "projectId": project_id,
                               "stage": stage, "originalMaxOutputGW": original["maxOutput_GW"],
                               "maxOutputGW": cap, "specificPowerTonsPerGW": row["specificPower_tGW"],
                               "prereqs": prereqs})

    original_open = [row for row in vanilla["TIDriveTemplate"].values()
                     if row["thrusters"] == 1 and not row.get("alien") and not row.get("disable")
                     and source_open_cycle(row)]
    assert len(original_open) == 40, "Vanilla open-cycle roster changed; review source data before release."
    for original in original_open:
        source_id = original["dataName"]
        if source_id in FORBIDDEN_DRIVES:
            continue
        original_zh = name(vanilla_zh, "TIDriveTemplate", original)
        original_en = name(vanilla_en, "TIDriveTemplate", original)
        if source_id in LEGACY_DRIVES:
            identifier, old_zh, old_en, tier, rp, scale, flat_mass = LEGACY_DRIVES[source_id]
            zh, en = f"舰载{old_zh}驱动器", f"Aircraft {old_en} Drive"
            engineering_zh, engineering_en = f"{old_zh}驱动器小型化", f"Compact {old_en} Drive"
        else:
            identifier = "CO_Fighter" + source_id
            tier, scale = 1, SCALE
            flat_mass = round(max(0.5, original["flatMass_tons"] * scale), 9)
            rp = research_cost(vanilla, original["requiredProjectName"])
            zh, en = "舰载" + original_zh, "Aircraft " + original_en
            engineering_zh, engineering_en = original_zh + "小型化", "Compact " + original_en
        project_id = identifier.replace("CO_Fighter", "CO_Project_Fighter", 1).removesuffix("x1")
        row = copy.deepcopy(original)
        row.update(dataName=identifier, friendlyName=en, requiredProjectName=project_id,
                   thrust_N=round(original["thrust_N"] * scale, 4), flatMass_tons=flat_mass,
                   cooling="Open")
        for field in ("thrustRating_GW", "req power"):
            row.pop(field, None)  # Spreadsheet notes are not native calculated properties.
        row["notes"] = "Aircraft open-cycle adaptation; native fuel, efficiency, reactor class and boost retained."
        need_gw = drive_power_gw(row)
        usable = [p for p in plants if compatible(row, p) and p["maxOutput_GW"] >= need_gw + 0.01]
        assert usable, f"No compatible compact plant for {identifier} including 10 MW systems margin."
        prereqs = [original["requiredProjectName"], f"CO_Project_FighterT{tier}"]
        # A thermal/antimatter drive project also asks for one adequate compact
        # plant. Other researched compatible plants remain valid alternatives.
        paired = min(usable, key=lambda p: (p["maxOutput_GW"], p["dataName"]))
        if row["requiredPowerPlant"] != "Any_General":
            prereqs.append(paired["requiredProjectName"])
        created_project = project(project_id, engineering_zh, engineering_en, rp, list(dict.fromkeys(prereqs)),
                (f"将{original_zh}的推进组件适配舰载机，保留原型的排气速度、推进剂和战斗增推方式。机体质量、乘员耐受能力与动力装置共同限制实际加速度。需要专用反应堆的型号仍须配备相应动力装置。",
                 f"Adapt {original_en} propulsion to aircraft, retaining exhaust velocity, propellant and combat boost behavior. Actual acceleration remains limited by mass, crew endurance and power supply. Drives requiring a specific reactor retain that requirement."),
                "Native engineering and aircraft prerequisites required; non-legacy RP is 10% of native, rounded and bounded 100–3000.",
                summary=(f"解锁{zh}，供舰载机选用。", f"Unlocks the {en} for aircraft designs."))
        if created_project is not None and source_id not in LEGACY_DRIVES:
            native_project = vanilla["TIProjectTemplate"][original["requiredProjectName"]]
            created_project["techCategory"] = native_project["techCategory"]
            created_project["AI_techRole"] = native_project["AI_techRole"]
            # Chemical source projects may improve terrestrial boost. The
            # aircraft adaptation only grants propulsion, never boost income.
            created_project["AI_projectRole"] = "Propulsion"
        original_desc_zh = vanilla_zh.get("TIDriveTemplate.description." + source_id, original_zh)
        original_desc_en = vanilla_en.get("TIDriveTemplate.description." + source_id, original_en)
        # Remove the full-sized drive's range claims when describing a compact
        # aircraft engine. Retain the physical principle and the rest of its lore.
        description_overrides = {
            "MeteorLiquidRocketx1": ("采用液氧与煤油燃烧产生推力的化学推进器。", "A chemical rocket burning liquid oxygen and kerosene to produce thrust."),
            "NervaDrivex1": ("固芯裂变反应堆加热推进剂，再通过喷管膨胀产生推力。", "A solid-core fission reactor heats propellant, which expands through a nozzle to produce thrust."),
            "NeutronFluxTorchx1": ("进阶核盐水推进器利用连续核反应加热喷流，兼顾较高推力与排气速度。", "An advanced nuclear salt-water drive heats its exhaust through a continuous nuclear reaction, combining high thrust with high exhaust velocity."),
        }
        original_desc_zh, original_desc_en = description_overrides.get(source_id, (original_desc_zh, original_desc_en))
        register("TIDriveTemplate", row, zh, en, "Dedicated open-cycle aircraft propulsion",
                 ["equipment-whitelist", "aircraft-equipment-excluded-from-normal-ships", "aircraft-propellant-tank", "tier-acceleration-rules"],
                 {"thrust_N": f"{scale} times native nominal thrust; legacy four drive scales retained.",
                  "flatMass_tons": "5% native fixed mass with 0.5 t packaging minimum; legacy four values retained.",
                  "cooling": "Explicit Open preserves native prototype cooling after mass-flow scaling."},
                 (f"{original_desc_zh} 小型化版本仅供舰载机使用，每架安装一台。采用开式冷却，由排出的推进剂带走热量；实际加速度与航程取决于整机质量、动力装置和携带的推进剂。",
                  f"{original_desc_en} A compact version exclusive to aircraft, with one drive per craft. Open-cycle cooling carries heat away in the exhaust. Actual acceleration and range depend on the aircraft's mass, power plant and propellant load."))
        mass = row["flatMass_tons"] + row["thrust_N"] * row["EV_kps"] * 0.5 / 1_000_000 * row["specificPower_kgMW"]
        drive_ids.append(identifier)
        source_to_drive[source_id] = identifier
        propulsion.append({"id": identifier, "sourceId": source_id, "projectId": project_id,
                           "sourceCooling": original["cooling"], "scale": scale,
                           "nominalThrustN": row["thrust_N"], "nominalEVKps": row["EV_kps"],
                           "combatThrustMultiplier": row["thrustCap"], "maximumCombatThrustN": row["thrust_N"] * row["thrustCap"],
                           "unboostedDriveMassTons": mass, "requiredPowerPlant": row["requiredPowerPlant"],
                           "maxOutputRequiredGW": need_gw, "systemsMarginGW": 0.01,
                           "pairedPlantId": paired["dataName"], "compatiblePlantIdsWithMargin": [p["dataName"] for p in usable],
                           "maximumWetMassFor20gTons": row["thrust_N"] * row["thrustCap"] / (20 * 9.80665 * 1000),
                           "warning": "Thrust potential only; native power, crew/structural caps, thermal load and propellant use still apply."})
    assert len(drive_ids) == 38 and len(plant_ids) == 23
    return {"driveIds": drive_ids, "plantIds": plant_ids, "propulsion": propulsion,
            "evidence": {"schemaVersion": 1, "sourceOpenFamilyCount": len(original_open),
                         "excludedDriveSourceIds": sorted(FORBIDDEN_DRIVES),
                         "excludedPowerPlantSourceIds": sorted(FORBIDDEN_PLANTS),
                         "sourceToDriveId": source_to_drive, "powerPlants": plant_evidence,
                         "propulsion": propulsion, "advancedFissionGate": ADVANCED_FISSION,
                         "singleEngineOnly": True, "nativeCompatibilityRequired": True,
                         "standardSourceScale": SCALE, "gameplayBalanceVerified": False}}
