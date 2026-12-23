"""Generate isolated Carrier Operations development content from installed vanilla data.

This script NEVER writes to the game or Workshop directories.  Generated templates
are intentionally outside a loadable mod package until the runtime gates pass.
"""
from __future__ import annotations

import argparse
import copy
import hashlib
import json
from pathlib import Path

from aircraft_powertrain_catalog import generate_powertrain
from aircraft_support_catalog import generate_support
from symmetric_layouts import apply_symmetric_layouts
from faction_projects import generate_faction_projects
from aviation_presentation import apply_editorial


ROOT = Path(__file__).resolve().parents[1]
DEFAULT_GAME = Path(r"C:\Program Files (x86)\Steam\steamapps\common\Terra Invicta")
TYPES = ("TIShipHullTemplate", "TIProjectTemplate", "TIUtilityModuleTemplate",
         "TIDriveTemplate", "TIPowerPlantTemplate", "TIBatteryTemplate", "TIHeatSinkTemplate",
         "TIMissileTemplate", "TIGunTemplate")


def write_json(path: Path, value: object) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(value, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")


def slot(kind: str, x: int, y: int) -> dict:
    return {"moduleSlotType": kind, "x": x, "y": y}


def generate(game: Path) -> None:
    template_dir = game / "TerraInvicta_Data/StreamingAssets/Templates"
    vanilla = {}
    source_hashes = {}
    for path in sorted(template_dir.glob("*.json")):
        try:
            rows = json.loads(path.read_text(encoding="utf-8-sig"))
        except (ValueError, UnicodeDecodeError):
            continue
        if isinstance(rows, list):
            vanilla[path.stem] = {row["dataName"]: row for row in rows if isinstance(row, dict) and "dataName" in row}
    for kind in TYPES:
        source_hashes[kind + ".json"] = hashlib.sha256((template_dir / (kind + ".json")).read_bytes()).hexdigest()
    vanilla_zh = {}
    for kind in TYPES:
        loc = game / f"TerraInvicta_Data/StreamingAssets/Localization/chs/{kind}.chs"
        if loc.exists():
            vanilla_zh.update(line.split("=", 1) for line in loc.read_text(encoding="utf-8-sig").splitlines() if "=" in line)

    vanilla_en = {}
    for kind in TYPES:
        loc = game / f"TerraInvicta_Data/StreamingAssets/Localization/en/{kind}.en"
        if loc.exists():
            vanilla_en.update(line.split("=", 1) for line in loc.read_text(encoding="utf-8-sig").splitlines() if "=" in line)

    content = ROOT / "content"
    out = content / "dev"
    templates = {kind: [] for kind in TYPES}
    names: dict[str, tuple[str, str]] = {}
    descriptions: dict[str, tuple[str, str]] = {}
    summaries: dict[str, tuple[str, str]] = {}
    manifest_entries = []
    project_base = vanilla["TIProjectTemplate"]["Project_Titans"]

    def register(kind: str, row: dict, zh: str, en: str, purpose: str,
                 runtime: list[str], provisional: dict | None = None,
                 description: tuple[str, str] | None = None) -> None:
        templates[kind].append(row)
        names[row["dataName"]] = (zh, en)
        if description:
            descriptions[row["dataName"]] = description
        manifest_entries.append({
            "id": row["dataName"], "templateType": kind, "purpose": purpose,
            "loadPolicy": "development-only", "enabledInDefaultPackage": False,
            "runtimeRequirements": runtime, "provisionalFields": provisional or {},
        })

    def project(identifier: str, zh: str, en: str, cost: int, prereqs: list[str],
                description: tuple[str, str], provisional_cost: str,
                summary: tuple[str, str] | None = None) -> dict:
        row = copy.deepcopy(project_base)
        row.update(dataName=identifier, friendlyName=en, researchCost=cost, prereqs=prereqs,
                   initialUnlockChance=100, deltaUnlockChance=0, maxUnlockChance=100)
        # No ideology restriction: all human factions follow the same project chain.
        register("TIProjectTemplate", row, zh, en, "Faction project unlocking Carrier Operations content",
                 ["carrier-content-release-gate"], {"researchCost": provisional_cost}, description)
        summaries[identifier] = summary or description
        return row

    tech_roots = [
        ["OrbitalFighters", "AdvancedNeuralNetworks", "Project_NanotubeFilamentRadiator"],
        ["AppliedArtificialIntelligence", "CO_Project_FighterT1"],
        ["MindandMachine", "CO_Project_FighterT2"],
        ["Accelerando", "CO_Project_FighterT3"],
    ]
    project_costs = [1000, 2500, 5000, 10000]
    project_text = [
        ("将空天战机与进阶神经网络结合，建立由母舰运输、战时释放的突击机体系。飞行员与机载智能共同承担航行和交战任务，纳米管散热器则维持小型机体的热平衡。完成后可设计T1舰载突击机，并为航空舰安装T1机库。",
         "Combine exofighter engineering and advanced neural networks into strike craft carried aboard aviation ships and launched for battle. Pilots share flight and combat duties with onboard intelligence, while nanotube radiators manage heat within a compact airframe. Unlocks T1 aircraft designs and T1 hangars."),
        ("人工智能承担更多飞行和火控任务，将乘员缩减至两人，扩展设备与机身武器空间。",
         "Applied artificial intelligence assumes more flight and fire-control tasks, reducing the crew to two and expanding utility and hull-weapon capacity."),
        ("赛博格飞行员与机载智能紧密协作，在单人机组下管理更复杂的武器与设备。此工程本身不额外突破人类加速度上限。",
         "A cyborg pilot works closely with onboard intelligence to operate more weapons and equipment. This project does not itself raise the human acceleration limit."),
        ("人机协同使乘员能够理解机器的战场，却无法让神经系统以相同速度作出反应。随着太阳系战争扩大，新的授权框架允许自主系统在预定任务和交战规则内独立作战，解除对机上乘员生理耐受能力的依赖。",
         "Human-machine integration lets a pilot understand the machine's battlefield, but not react at machine speed. As war spreads across the Solar System, a new authorization framework permits autonomous systems to act within assigned missions and rules of engagement, removing dependence on onboard human endurance."),
    ]
    fighter_summaries = [
        ("解锁T1舰载突击机与T1机库；每座机库搭载4架同级飞机。", "Unlocks T1 carrier strike craft and T1 hangars, each carrying four aircraft of that tier."),
        ("解锁双人驾驶的T2舰载突击机与T2机库，增加武器和设备空间。", "Unlocks two-seat T2 strike craft and T2 hangars, with more room for weapons and equipment."),
        ("解锁赛博格单人驾驶的T3舰载突击机与T3机库。", "Unlocks single-pilot cyborg T3 strike craft and T3 hangars."),
        ("解锁无人T4舰载突击机与T4机库；战斗加速度不再受乘员耐受限制。", "Unlocks uncrewed T4 strike craft and T4 hangars, removing the crew endurance limit on combat acceleration."),
    ]
    fighter_configs = []
    aircraft_specs = [
        (22, 5, 24, 5, 2, 1, 3, 18),
        (20, 4.5, 22, 2, 3, 2, 4, 24),
        (20, 4.5, 20, 1, 4, 3, 5, 30),
        (18, 4, 16, 0, 4, 3, 5, 36),
    ]
    for index, (length, width, mass, crew, utility_count, hull_count, structure, days) in enumerate(aircraft_specs):
        tier = index + 1
        identifier = f"CO_FighterT{tier}"
        project_id = f"CO_Project_FighterT{tier}"
        project(project_id, f"T{tier}舰载突击机", f"T{tier} Carrier Strike Craft", project_costs[index],
                tech_roots[index], project_text[index],
                "Design-round2 recommendation; balance test required, not derived uniquely from prerequisite costs.",
                summary=fighter_summaries[index])
        row = copy.deepcopy(vanilla["TIShipHullTemplate"]["STOFighter"])
        row.update(dataName=identifier, friendlyName=f"T{tier} Carrier Strike Craft",
                   length_m=length, width_m=width, mass_tons=mass, crew=crew,
                   structuralIntegrity=structure, baseConstructionTime_days=days,
                   noseHardpoints=1, hullHardpoints=hull_count, internalModules=utility_count,
                   requiredProjectName=project_id, missionControl=0,
                   volume=round(628 * length / 25 * (width / 8) ** 2),
                   toylength_cm=round(5 * length / 25, 2))
        row["weightedBuildMaterials"] = {"volatiles": 0.1, "metals": 0.7, "nobleMetals": 0.2}
        # Keep every serialized slot index/type from 0.3.2, but group the
        # equipment at native icon spacing (x + 1, y + 2) in six columns.
        # The native UI is a fixed prefab, not a uniform grid: Drive must use
        # its real spinner-equipped cell (0,3). Center equipment on rows 1/3/5;
        # native SetupDesignerLayout moves bottom armor down another half cell.
        # Adjacent aircraft hardpoints remain single-cell-only through the
        # equipment whitelist AND the explicit OneHull/OneNose runtime gate.
        row["shipModuleSlots"] = [
            slot("Drive", 0, 3), slot("PowerPlant", 1, 3), slot("Radiator", 2, 3),
            slot("TailArmor", 0, 6), slot("LateralArmor", 2, 6), slot("NoseArmor", 5, 6),
            slot("Propellant", 0, 0), slot("NoseHardPoint", 5, 3),
        ]
        row["shipModuleSlots"] += [slot("Utility", x, y) for x, y in [(3, 1), (3, 3), (3, 5), (2, 5)][:utility_count]]
        row["shipModuleSlots"] += [slot("HullHardPoint", x, y) for x, y in [(4, 1), (4, 3), (4, 5)][:hull_count]]
        register("TIShipHullTemplate", row, f"T{tier}舰载突击机", f"T{tier} Carrier Strike Craft",
                 "Player-designed carrier aircraft; never ordinary shipyard production",
                 ["fighter-designer", "equipment-whitelist", "temporary-combat-ships", "hangar-inventory",
                  "safe-mount-mapping", "fighter-armor-limits", "disable-STO-equipment-fallback",
                  "aircraft-AI", "tier-acceleration-rules"],
                 {"mass_tons": "24/22/20/16 t from the realistic-scale 2026-10-21 rebalance; battle balance pending.",
                  "structuralIntegrity": "3/4/5/5 development values; not balance-tested.",
                  "baseConstructionTime_days": "18/24/30/36 approved base days; airport tier work-time multipliers 1/0.6/0.36 apply separately per manufacturing position.",
                  "volume": "Scaled from vanilla STO hull dimensions; needs model and mass verification.",
                  "toylength_cm": "Scaled from vanilla STO hull; model/collider verification required."},
                 description=(
                     f"T{tier}级舰载突击机，配备1格机首武器、{hull_count}格机身武器与{utility_count}格设施。保存设计后，可通过同级母舰机库或兼容的航空港装备，不能在造船厂直接建造为独立舰船。仅可安装舰载机装备。" +
                     ("无人机体可承受最高30g战斗加速度，实际性能取决于推进器、动力装置与装载质量。" if tier == 4 else "实际战斗加速度受推进系统、装载质量及派系乘员耐受能力限制。"),
                     f"T{tier} strike craft with one nose weapon slot, {hull_count} hull weapon slots and {utility_count} utility slots. Save a design, then equip it through a same-tier carrier hangar or a compatible airbase. Cannot be built as an independent ship at a shipyard; aircraft equipment only. " +
                     ("The uncrewed airframe supports up to 30g combat acceleration, subject to propulsion, power and loaded mass." if tier == 4 else "Combat acceleration depends on propulsion, loaded mass and your faction's crew endurance limit.")))
        fighter_configs.append({
            "hullId": identifier, "tier": tier, "projectId": project_id, "directShipyardBuild": False,
            "hangarId": f"CO_HangarT{tier}", "serviceId": f"CO_HangarServiceT{tier}",
            "equipmentPolicy": "fighter-equipment-policy.json",
            "armorThicknessBudget": (
                {"noseMeters": 28 * 0.018, "lateralMeters": 8 * 0.06, "tailMeters": 28 * 0.006}
                if tier == 1 else
                {"noseMeters": 30 * 0.018, "lateralMeters": 8 * 0.06, "tailMeters": 30 * 0.006}
                if tier == 2 else
                {"referenceArmor": "AdamantaneArmor", "referenceLayers": {"nose": 20, "lateral": 8, "tail": 4},
                 "note": "Convert reference layers to thickness; all other materials retain their own layer thickness."}),
            "accelerationPolicy": "current-faction-crew-cap" if tier < 4 else "uncrewed-cap-provisional",
            "provisionalUncrewedCapG": 30 if tier == 4 else None,
        })

    # Two parallel hull branches. The old top-tier project/hull identifiers and
    # every Supercarrier slot index survive for embedded blueprint compatibility.
    carrier_specs = [
        ("LightCarrier", "轻型航母", "Light Carrier", "舰队战舰", "Project_FleetCombatants", "FighterT1",
         2500, 0, 2, 6, 220, 30, 1500, 28, 50, 3, 200, -15, 5),
        ("LightAviationWarship", "轻型航空战舰", "Light Aviation Warship", "舰队战舰", "Project_FleetCombatants", "FighterT1",
         2500, 2, 2, 5, 210, 30, 1800, 36, 65, 3, 200, -15, 5),
        ("FleetCarrier", "舰队航母", "Fleet Carrier", "主力舰", "Project_ShipsoftheLine", "LightCarrier",
         5000, 0, 4, 8, 300, 40, 2600, 44, 65, 4, 240, -25, 5),
        ("AviationBattleship", "航空战列舰", "Aviation Battleship", "主力舰", "Project_ShipsoftheLine", "LightAviationWarship",
         5000, 2, 4, 7, 280, 35, 2900, 48, 85, 4, 240, -25, 5),
        ("Supercarrier", "远征母舰", "Expeditionary Supercarrier", "泰坦", "Project_Titans", "FleetCarrier",
         10000, 0, 6, 10, 400, 45, 4000, 64, 80, 5, 270, -30, 6),
        ("AviationCapitalShip", "航空主力舰", "Aviation Capital Ship", "泰坦", "Project_Titans", "AviationBattleship",
         10000, 3, 2, 8, 340, 40, 3800, 64, 110, 5, 270, -30, 6),
    ]
    carrier_configs = []
    carrier_abbreviations = {}
    carrier_models = {
        "LightCarrier": ("Battleship", 0), "LightAviationWarship": ("Battleship", 1),
        "FleetCarrier": ("Dreadnought", 0), "AviationBattleship": ("Dreadnought", 1),
        "Supercarrier": ("AlienMothership", 0), "AviationCapitalShip": ("Titan", 1),
    }
    for suffix, zh, en, tier_zh, native_project, previous, rp, nose, hull, utility, length, width, mass, structure, crew, mc, days, upkeep, officers in carrier_specs:
        identifier, project_id = "CO_" + suffix, "CO_Project_" + suffix
        project(project_id, zh, en, rp, [native_project, "CO_Project_" + previous],
                (f"以{tier_zh}级造舰工程为基础，建造{zh}。配备{nose}格舰首武器、{hull}格舰体武器与{utility}格通用设施；每个机库占一格、搭载四架舰载机。机库、飞机和支援设备另行配装。",
                 f"Develop the {en.lower()} by combining capital-ship construction with carrier aviation. Provides {nose} nose weapon, {hull} hull weapon and {utility} utility slots. Each one-slot hangar carries four aircraft; hangars, aircraft and support systems are fitted separately."),
                "2026-10-21 first-pass hull adaptation cost: 2,500 / 5,000 / 10,000 RP by tier; requires original shipbuilding plus the preceding aviation branch, pending campaign balance.",
                summary=(f"解锁{zh}：{nose}格舰首武器、{hull}格舰体武器、{utility}格设施，可安装舰载机机库。",
                         f"Unlocks the {en.lower()}: {nose} nose weapon, {hull} hull weapon and {utility} utility slots, with support for aircraft hangars."))
        carrier = copy.deepcopy(vanilla["TIShipHullTemplate"]["AlienMothership"])
        model_hull, model_appearance = carrier_models[suffix]
        model_source = vanilla["TIShipHullTemplate"][model_hull]
        for visual_field in ("modelResource", "combatUIpath", "path1", "path2"):
            carrier[visual_field] = [model_source[visual_field][model_appearance]]
        carrier["shipyardyOffset"] = copy.deepcopy(model_source["shipyardyOffset"])
        carrier.update(dataName=identifier, friendlyName=en, alien=False, noShipyardBuild=False,
                       length_m=length, width_m=width, mass_tons=mass, structuralIntegrity=structure,
                       crew=crew, internalModules=utility, noseHardpoints=nose, hullHardpoints=hull,
                       missionControl=mc, consTier=3, baseConstructionTime_days=days,
                       monthlyIncome_Money=upkeep, maxOfficers=officers, thrusterMultiplier=1,
                       requiredProjectName=project_id,
                       volume=round(1625774 * (length / 600) * (width / 60) ** 2),
                       toylength_cm=round(24.5 * length / 600, 3))
        carrier["weightedBuildMaterials"] = {"volatiles": 0.1, "metals": 0.7, "nobleMetals": 0.2}
        carrier["shipModuleSlots"] = [
            slot("Drive", 0, 3), slot("PowerPlant", 1, 3), slot("Radiator", 2, 3),
            slot("TailArmor", 0, 6), slot("LateralArmor", 3, 6), slot("NoseArmor", 9, 6),
            slot("Propellant", 0, 0),
        ]
        if suffix == "Supercarrier":
            carrier["shipModuleSlots"] += [slot("Utility", 3, 0)]
            carrier["shipModuleSlots"] += [slot("HullHardPoint", x, y) for x, y in (
                (5, 2), (5, 4), (6, 2), (6, 4), (7, 2), (7, 4))]
            carrier["shipModuleSlots"] += [slot("Utility", x, y) for x, y in (
                (4, 0), (5, 0), (6, 0), (7, 0), (8, 0), (3, 2), (4, 2), (3, 4), (4, 4))]
        else:
            hull_cells = [(5, 2), (6, 2)] if hull == 2 else [(5, 2), (5, 4), (6, 2), (6, 4)]
            nose_cells = [] if nose == 0 else ([(8, 2), (8, 4)] if nose == 2 else [(9, 3), (8, 2), (8, 4)])
            carrier["shipModuleSlots"] += [slot("HullHardPoint", x, y) for x, y in hull_cells]
            carrier["shipModuleSlots"] += [slot("NoseHardPoint", x, y) for x, y in nose_cells]
            carrier["shipModuleSlots"] += [slot("Utility", x, y) for x, y in (
                (3, 0), (4, 0), (5, 0), (6, 0), (7, 0), (3, 2), (4, 2), (3, 4))[:utility]]
        register("TIShipHullTemplate", carrier, zh, en,
                 f"Human aviation hull reusing vanilla {model_hull} appearance {model_appearance}",
                 ["carrier-hull-eligibility", "single-slot-hangar", "hangar-inventory", "safe-mount-mapping",
                  "aircraft-launch-and-settlement", "carrier-content-release-gate"],
                 {"dimensions": "Realistic-scale design budget of 2026-10-21; model and collider scaling must follow dimensions.",
                  "mass_tons": "Bare structure only; installed hangars, wet aircraft, crew support and armor are additional.",
                  "baseConstructionTime_days": "200 / 240 / 270 days, matching Battleship / Dreadnought / Titan; initial aircraft do not add duration.",
                  "volume": "Scaled from original AlienMothership dimensions; verify geometry.",
                  "toylength_cm": "Proportional placeholder; cinematic display is not the physical design standard."},
                 description=(
                     ("以舰载机为主要打击力量的航空舰。" if nose == 0 else "兼具舰首火力与舰载机支援能力的航空战舰。") +
                     f"提供{utility}格通用设施，可按任务需要选装机库与支援设备；每座机库搭载4架同级飞机。母舰负责远航，飞机在战斗中出击。",
                     ("An aviation ship built around its aircraft striking force. " if nose == 0 else "An aviation warship combining nose-mounted firepower with aircraft support. ") +
                     f"Its {utility} utility slots can hold hangars and support equipment. Each hangar carries four same-tier aircraft. The carrier provides interplanetary transport and launches its aircraft during battle."))
        carrier_abbreviations[identifier] = ("航战" if nose else "航母", "CAV" if nose else "CV")
        carrier_configs.append({"hullId": identifier, "projectId": project_id, "nativeProjectId": native_project,
                                "previousProjectId": "CO_Project_" + previous,
                                "canFitHangars": True, "noseSlots": nose, "hullSlots": hull, "utilitySlots": utility})

    project("CO_Project_AviationCommand", "舰载航空指挥", "Carrier Aviation Command", 2500,
            ["Project_FlagBridge", "CO_Project_FighterT1"],
            ("将舰队指挥中心与舰载机数据链整合，使所属飞机获得任务协同与电子战支援。基础自动驾驶不依赖指挥舰桥。",
             "Integrate fleet command with carrier data links to coordinate assigned aircraft and electronic support. Basic aircraft autopilot does not require the command bridge."),
            "Provisional 2,500 RP; not yet balance-tested.",
            summary=("解锁航空指挥舰桥，为本舰出动的飞机提供电子对抗与瞄准支援。", "Unlocks an aviation command bridge providing ECM and targeting support to its carrier's aircraft."))
    bridge = copy.deepcopy(vanilla["TIUtilityModuleTemplate"]["FlagBridge"])
    bridge.update(dataName="CO_AviationCommandBridge", friendlyName="Aviation Command Bridge",
                  crew=24, mass_tons=150, powerRequirement_MW=5, requiredProjectName="CO_Project_AviationCommand")
    register("TIUtilityModuleTemplate", bridge, "航空指挥舰桥", "Aviation Command Bridge",
             "Vanilla fleet MC bridge plus runtime support for its carrier's aircraft",
             ["owned-aircraft-support", "support-does-not-stack", "command-source-validity"],
             description=(
                 "兼具旗舰舰桥的舰队任务控制减免与航空指挥能力。本舰出动的飞机获得最高0.10目标获取阶段电子对抗加成与0.05瞄准加成；电子对抗支援在敌方远距离瞄准时更有效。母舰必须在场、存活且有供电，舰桥也须正常工作；同类支援不叠加。",
                 "Combines a flag bridge's reduction in fleet mission control with aviation coordination. Aircraft launched by this carrier gain up to 0.10 ECM during target acquisition and 0.05 targeting; acquisition protection is stronger when attackers are farther away. The carrier must be present, alive and powered, with a functioning bridge. Identical support does not stack."))

    aircraft_utility_ids = []
    for family, original_family, rule, mass in (
        ("ECM", "ElectronicCountermeasures", "ECM", 2),
        ("Targeting", "TargetingComputer", "TargetingComputer", 1),
    ):
        for grade in range(1, 4):
            identifier = f"CO_Fighter{family}{grade}"
            aircraft_utility_ids.append(identifier)
            is_ecm = family == "ECM"
            label = f"舰载机{'电子对抗' if is_ecm else '瞄准计算机'} Mk{grade}"
            label_en = f"Aircraft {'ECM' if is_ecm else 'Targeting Computer'} Mk{grade}"
            utility = copy.deepcopy(vanilla["TIUtilityModuleTemplate"][f"{original_family}{grade}"])
            utility.update(dataName=identifier, friendlyName=label_en, mass_tons=mass, crew=0)
            register("TIUtilityModuleTemplate", utility, label, label_en,
                     "Dedicated aircraft utility retaining the original project and base effect",
                     ["equipment-whitelist", "aircraft-equipment-excluded-from-normal-ships"] +
                     (["acquisition-only-extra-ECM", "disable-STO-equipment-fallback"] if is_ecm else ["disable-STO-equipment-fallback"]),
                     {"mass_tons": f"{mass} t compact development module; needs wet-mass and cost balance.",
                      "crew": "Zero additional operators: managed by the aircraft's existing pilot or autonomous system."},
                     description=(
                         (f"舰载机专用电子对抗设备，基础强度{int(utility['specialModuleValue'] * 100)}%。敌方获取本机目标时，额外提供最高0.20电子对抗加成，距离越远越有效；这部分加成不提高来袭导弹命中时的失效概率。同类设备只取最高值，干扰外星目标仍需相应适配研究。"
                          if is_ecm else f"舰载机专用瞄准计算机，提供{int(utility['specialModuleValue'] * 100)}%基础瞄准加成。完成相应瞄准计算机工程后可用；同类设备只取最高值。"),
                         (f"Aircraft ECM with {int(utility['specialModuleValue'] * 100)}% base strength. Adds up to 0.20 ECM while an enemy acquires this aircraft, with stronger protection at longer range; this extra protection does not increase missile failure on impact. Only the strongest module applies. Jamming alien targets requires the appropriate adaptation research."
                          if is_ecm else f"An aircraft targeting computer providing a {int(utility['specialModuleValue'] * 100)}% base targeting bonus. Unlocked by the matching targeting-computer project; only the strongest module applies.")))

    hangar_pairs = []
    for tier in range(1, 5):
        for service in (False, True):
            identifier = f"CO_Hangar{'Service' if service else ''}T{tier}"
            label = f"T{tier}机库{'服务舱（旧版占位）' if service else ''}"
            label_en = f"T{tier} Hangar{' Service Bay (Legacy)' if service else ''}"
            utility = {
                "dataName": identifier, "friendlyName": label_en, "crew": 0 if service else 12,
                "mass_tons": 0 if service else 200, "grouping": -1,
                "requiredProjectName": f"CO_Project_FighterT{tier}", "minConsTier": 1,
                "powerRequirement_MW": 0 if service else 2, "noCombatRepair": True,
                "weightedBuildMaterials": {"volatiles": 0.1, "metals": 0.7, "nobleMetals": 0.2},
                "specialModuleRules": [],
                "iconResource": "shipbuildericons/ICO_RepairBay" if service else "shipbuildericons/ICO_MarineAssaultUnit",
            }
            register("TIUtilityModuleTemplate", utility, label, label_en,
                     "Zero-cost legacy placeholder retained for saved references; unavailable in new designs" if service else "One-slot, four-aircraft hangar restricted to aviation hulls",
                     ["single-slot-hangar", "legacy-service-compatibility", "hangar-inventory", "wet-aircraft-mass",
                      "hangar-MC", "replenishment-work-and-resources", "no-combat-replenishment"],
                     {"mass_tons": "Complete 200 t empty infrastructure in the main module; legacy service bay is zero to prevent duplicate old-save mass. Four wet aircraft are added once at runtime.",
                      "crew": "12 infrastructure crew on the main module; legacy service crew zero. Aircraft crew costs are additional.",
                      "powerRequirement_MW": "Complete 2 MW infrastructure draw on the main module."},
                     description=((
                         "旧式机库服务舱，现已停用。其功能由主机库承担，不再额外提供飞机或消耗质量、人员和电力。可在改装时移除，保留主机库即可；新设计无需安装。",
                         "A retired hangar service bay whose functions are now included in the main hangar. Adds no aircraft, mass, crew or power use. It may be removed during refit while retaining the main hangar; new designs do not need it.") if service else (
                         "仅限航空舰船体，占用1格设施，搭载4架同级舰载机，不额外占用任务控制。请先保存对应级别的飞机设计；母舰造价包含所装飞机；初装飞机不延长舰船建造时间。战后母舰可消耗补给储备为幸存飞机补满油弹，但不能维修。维修、补造损失飞机及补充储备需停靠己方船厂并付款。也可从己方机场调入兼容飞机，接收机库需额外整备七天。同机体换装在“调拨与换装”中付费进行。",
                         "For aviation hulls only. Uses one utility slot, carries four matching aircraft and requires no additional mission control. Save an aircraft design of the matching tier first; the carrier price includes those aircraft, with no additional construction time. After battle, carrier supply reserves can refuel and rearm survivors but cannot repair them. Repairs, replacement aircraft and reserve replenishment require payment at an owned shipyard. Compatible aircraft can also transfer from an owned airbase, with seven additional reception days for their hangar. Paid same-airframe upgrades are available under Transfer and refit.")))
        hangar_pairs.append({
            "tier": tier, "hangarId": f"CO_HangarT{tier}", "serviceId": f"CO_HangarServiceT{tier}",
            "capacity": 4, "occupiedUtilitySlots": 1, "missionControlPerPair": 0,
            "emptyInfrastructureMassTons": 200, "addWetAircraftMassOnce": True,
            "serviceModulePlayerSelectable": False, "crossTierCompatibility": False,
            "legacyServiceModule": True, "requiresCarrierHull": True, "requiresRuntime": True,
        })

    powertrain = generate_powertrain(vanilla, vanilla_zh, vanilla_en, register, project)
    drive_ids, plant_ids = powertrain["driveIds"], powertrain["plantIds"]
    propulsion_evidence = powertrain["propulsion"]
    support = generate_support(vanilla, vanilla_zh, vanilla_en, register, project)
    battery_ids, sink_ids = support["batteryIds"], support["sinkIds"]
    write_json(content / "config/aircraft-powertrain-evidence.json", powertrain["evidence"])
    write_json(content / "config/aircraft-support-evidence.json", support["evidence"])

    missile_ids, gun_ids, weapon_sources = [], [], []
    for source_id, original in vanilla["TIMissileTemplate"].items():
        if not source_id.endswith("Bay") or original.get("requiredProjectName", "").startswith("Project_Alien"):
            continue
        is_torpedo = "Torpedo" in source_id
        if is_torpedo and original["warheadClass"] in ("ShapedNuclear", "Antimatter"):
            continue  # faction-only variants await their own research/permission rules
        if not is_torpedo and "Missile" not in source_id:
            continue
        identifier = "CO_Fighter" + source_id.removesuffix("Bay") + "Rack"
        existing_pod = vanilla["TIMissileTemplate"].get(source_id.removesuffix("Bay") + "Pod")
        row = copy.deepcopy(existing_pod or original)
        label_en = "Aircraft " + original["friendlyName"].replace("Bay", "Rack")
        label_zh = "舰载" + vanilla_zh.get(f"TIMissileTemplate.displayName.{source_id}", original["friendlyName"]).replace("舱", "挂架")
        row.update(dataName=identifier, friendlyName=label_en, crew=0,
                   requiredProjectName=original["requiredProjectName"],
                   mount="OneNose" if is_torpedo else "OneHull",
                   magazine=2 if is_torpedo else 4, salvo_shots=1, pivotRange_deg=45,
                   baseWeaponMass_tons=(4 if is_torpedo and original["warheadClass"] == "Nuclear" else 3),
                   cooldown_s=7 if is_torpedo else 1, bombardmentValue=0)
        # shipWeapon/fighterOnlyWeapon are derived from mount, not writable JSON flags.
        row.pop("intraSalvoCooldown_s", None)
        register("TIMissileTemplate", row, label_zh, label_en,
                 "Common human nose torpedo rack" if is_torpedo else "Common human hull missile rack",
                 ["equipment-whitelist", "aircraft-equipment-excluded-from-normal-ships", "safe-mount-mapping",
                  "nose-aligned-initial-torpedo-launch" if is_torpedo else "aircraft-fire-window"],
                 {"baseWeaponMass_tons": "3 t missile / conventional torpedo rack; 4 t spherical nuclear torpedo rack. Fixed structure only; ammunition mass and physics unchanged.",
                  "magazine": "Two torpedoes or four missiles; no magazine module.",
                  "cooldown_s": "7 s torpedoes / 1 s missiles, following original STO pod cadence."},
                 (f"舰载机专用{'机首鱼雷' if is_torpedo else '机身导弹'}挂架，备弹{row['magazine']}发，占用1格{'机首' if is_torpedo else '机身'}武器槽。所有人类派系完成相应武器工程后均可使用；不能安装在普通舰船上，也不能通过弹夹扩充备弹。",
                  f"Aircraft-only {'nose torpedo' if is_torpedo else 'hull missile'} rack carrying {row['magazine']} rounds in one {'nose' if is_torpedo else 'hull'} weapon slot. Available to all human factions after the matching weapon project. Cannot be fitted to ordinary ships or expanded with magazines."))
        missile_ids.append(identifier)
        weapon_sources.append({"id": identifier, "sourceId": source_id, "podSourceId": existing_pod["dataName"] if existing_pod else None,
                               "scope": "common-human", "mount": row["mount"], "warheadClass": row["warheadClass"]})
    for source_id, identifier, zh, en, mount in (
        ("30mmAutocannon", "CO_Fighter30mmAutocannon", "舰载30毫米机炮", "Aircraft 30 mm Autocannon", "OneHull"),
        ("40mmNoseAutocannon", "CO_Fighter40mmNoseAutocannon", "舰载40毫米机首炮", "Aircraft 40 mm Nose Autocannon", "OneNose"),
    ):
        row = copy.deepcopy(vanilla["TIGunTemplate"][source_id])
        row.update(dataName=identifier, friendlyName=en, crew=0, mount=mount, magazine=200)
        register("TIGunTemplate", row, zh, en, "Aircraft short-range gun",
                 ["equipment-whitelist", "aircraft-equipment-excluded-from-normal-ships", "safe-mount-mapping"],
                 {"magazine": "200 rounds; reduced endurance while retaining original projectile behavior."},
                 ("舰载机专用机炮，备弹200发，占用1格武器槽。适合近距离交战；射程有限，执行攻击任务时应注意接近敌舰的风险。",
                  "An aircraft cannon carrying 200 rounds in one weapon slot. Intended for close-range combat; its limited reach requires a dangerous approach to the target."))
        gun_ids.append(identifier)
        weapon_sources.append({"id": identifier, "sourceId": source_id, "scope": "common-human", "mount": mount})

    faction_content = generate_faction_projects(vanilla, vanilla_zh, templates, register, project)
    missile_ids.extend(faction_content["missileIds"])
    drive_ids.extend(faction_content["driveIds"])
    plant_ids.extend(faction_content["plantIds"])
    aircraft_utility_ids.extend(faction_content["utilityIds"])
    weapon_sources.extend(faction_content["weaponSources"])
    write_json(content / "config/aircraft-faction-evidence.json", faction_content["evidence"])
    write_json(out / "Configuration/aircraft-factions.json", faction_content["evidence"])
    apply_symmetric_layouts(templates["TIShipHullTemplate"])

    apply_editorial(templates, names, descriptions, summaries)
    for kind, rows in templates.items():
        write_json(out / "Templates" / (kind + ".json"), rows)
        for language, lang_index in (("chs", 0), ("en", 1)):
            lines = []
            for row in rows:
                identifier = row["dataName"]
                lines.append(f"{kind}.displayName.{identifier}={names[identifier][lang_index]}")
                if kind == "TIShipHullTemplate":
                    abbreviation = (carrier_abbreviations[identifier][lang_index] if identifier in carrier_abbreviations
                                    else ("突击机" if language == "chs" else "SC"))
                    lines.append(f"{kind}.abbr.{identifier}={abbreviation}")
                if identifier in descriptions:
                    lines.append(f"{kind}.description.{identifier}={descriptions[identifier][lang_index]}")
                    if kind == "TIProjectTemplate":
                        lines.append(f"{kind}.summary.{identifier}={summaries[identifier][lang_index]}")
            loc_path = out / "Localization" / language / f"{kind}.{language}"
            loc_path.parent.mkdir(parents=True, exist_ok=True)
            loc_path.write_text("\n".join(lines) + "\n", encoding="utf-8")

    armor_ids = ["SteelArmor", "TitaniumArmor", "SiliconCarbideArmor", "BoronCarbideArmor", "CompositeArmor",
                 "FoamedMetalArmor", "NanotubeArmor", "AdamantaneArmor", "ExoticArmor", "HybridArmor"]
    radiator_ids = ["NanotubeFilament", "IonicDust", "CobaltDust", "TinDroplet", "GalliumMist",
                    "LithiumSpray", "DustyPlasma", "ExoticSpike"]
    write_json(content / "config/fighter-equipment-policy.json", {
        "schemaVersion": 1, "status": "development-incomplete", "defaultDecision": "deny",
        "requiresRuntime": True, "respectOriginalResearchPrerequisites": True,
        "hullIds": [item["hullId"] for item in fighter_configs],
        "allowTemplateIdsByType": {
            "TIShipArmorTemplate": armor_ids, "TIRadiatorTemplate": radiator_ids,
            "TIDriveTemplate": drive_ids, "TIPowerPlantTemplate": plant_ids, "TIBatteryTemplate": battery_ids,
            "TIHeatSinkTemplate": sink_ids, "TIUtilityModuleTemplate": aircraft_utility_ids,
            "TILaserWeaponTemplate": [], "TIMissileTemplate": missile_ids,
            "TIMagneticGunTemplate": [], "TIGunTemplate": gun_ids,
        },
        "allowStandardShipEquipmentByDefault": False,
        "allowMagazines": False, "maximumWeaponSlotsPerWeapon": 1,
        "pending": [
            "30 cm lasers remain future content.",
            "Empty weapon-family lists intentionally deny that family rather than opening vanilla weapons.",
            "A nose mount does not itself force nose-aligned initial missile velocity; runtime launch orientation still needs integration.",
        ],
    })
    # Runtime's direct schema intentionally repeats the full whitelist per tier.
    # A missing tier/list must fail closed, never expand to all ship equipment.
    full_whitelist = armor_ids + radiator_ids + aircraft_utility_ids + drive_ids + plant_ids + battery_ids + sink_ids + missile_ids + gun_ids
    write_json(out / "Configuration/aircraft-equipment.json", {
        "schemaVersion": 1,
        "allowedPartIdsByTier": {str(tier): list(full_whitelist) for tier in range(1, 5)},
    })
    sample_designs = []
    for tier, drive_id in enumerate(("CO_FighterVentureDrivex1", "CO_FighterSuperKronosDrivex1",
                                    "CO_FighterMinimagDrivex1", "CO_FighterAdvancedMinimagDrivex1"), 1):
        sample_designs.append({
            "tier": tier, "hullId": f"CO_FighterT{tier}", "role": "SS_Interceptor", "driveId": drive_id,
            "powerPlantId": "CO_FighterFuelCellI" if tier == 1 else "CO_FighterCompactFission",
            "radiatorId": "NanotubeFilament", "propellantTanks": 4 if tier == 1 else 8,
            "propellantTankMassTons": 5,
            "utilities": ["CO_FighterLithiumIonBattery"] + ([f"CO_FighterECM{min(tier, 3)}"] if tier > 1 else []),
            "hullWeapons": ["CO_FighterKraitMissileRack"] if tier == 1 else ["CO_FighterCopperheadMissileRack"],
            "noseWeapons": ["CO_FighterHeraTorpedoRack"] if tier < 3 else ["CO_FighterNemesisNuclearTorpedoRack"],
            "armorId": "SteelArmor", "armorPoints": {"nose": 0, "lateral": 0, "tail": 0},
            "note": "Minimal data-validation recipe, not an automatically installed faction blueprint or recommended combat design. Requires all listed parts' research.",
        })
    write_json(out / "Configuration/aircraft-design-examples.json", {"schemaVersion": 1, "designs": sample_designs})
    write_json(content / "config/compact-equipment-evidence.json", {
        "schemaVersion": 1, "propellantTankMassTons": 5, "propulsion": propulsion_evidence,
        "weaponSources": weapon_sources, "weaponsUseRealOneSlotMounts": True,
        "normalOrionAndAdvancedOrionNotIncluded": False,
        "factionExclusiveTorpedoesNotIncludedUntilPermissionRulesExist": False,
        "factionScopeNote": "Sidewinder shaped nuclear MISSILES remain common. Academy shaped nuclear torpedoes, Resistance antimatter torpedoes and Servants alien missiles use faction-exclusive engineering and equipment guards.",
        "testsStillRequired": ["in-game-designer-save", "mount-instantiation", "crew-and-fuel-scaling", "acceleration-and-delta-v", "live-fire-and-settlement"],
    })
    write_json(content / "config/carrier-content-rules.json", {
        "schemaVersion": 1, "contentReleaseEnabled": False, "requiresRuntime": True,
        "fighters": fighter_configs, "carrierHulls": carrier_configs, "hangarPairs": hangar_pairs,
        "aircraftPropellantTankMassTons": 5,
        "commandBridge": {"id": "CO_AviationCommandBridge", "fleetMCMultiplier": 0.8,
                          "acquisitionECMBonus": 0.10, "targetingBonus": 0.05,
                          "supportScope": "own-carrier-aircraft", "stackSameSupport": False,
                          "mustBeAlive": True, "mustBeInSameBattle": True, "mustHavePower": True,
                          "mustBeFunctional": True},
        "aircraftECM": {"equippedModuleAcquisitionBonus": 0.20, "requiresEquippedFunctionalECM": True,
                        "requiresAlienAdaptationAgainstAliens": True, "impactCancellationBonus": 0,
                        "inheritedByLaunchedMissiles": False, "perShotReroll": False},
        "postBattle": {"lostCarrier": "transfer-to-same-faction-participating-compatible-carrier-with-free-capacity-else-lost",
                      "allHumanFactionsEligible": True, "launchWavesPerBattle": 1,
                      "recoveryDuringBattle": False, "retainedDesignVersionUntilPaidRefit": True},
        "pendingRuntimeRules": [
            "One utility slot is a four-aircraft hangar; restrict to aviation hulls and retain zero-cost legacy service references without duplicate capacity or MC.",
            "Do not let strategic temporary aircraft create extra fleet MC discounts.",
            "Do not grant vanilla STO best-researched equipment fallback to player-designed aircraft.",
            "Settle losses, damage, fuel and ammunition; no free restoration through ordinary module repair or combat damage control.",
            "Derive repair/replacement work from aircraft construction work, not the ordinary two-day utility repair formula.",
            "Tail armor budget is specific to CO_FighterT1..T4; do not change original STO fighters.",
        ],
    })
    write_json(content / "content-manifest.json", {
        "schemaVersion": 1, "modId": "CarrierOperations", "status": "development-content-not-player-ready",
        "defaultLoadEnabled": False, "templateDirectory": "dev/Templates", "localizationDirectory": "dev/Localization",
        "warning": "Do not copy dev/Templates into a playable package before all runtime release gates pass.",
        "source": {"kind": "installed-vanilla-templates", "baseline": "Terra Invicta 1.0.53b local audit",
                   "sha256": source_hashes},
        "resourcePolicy": {"bundleOriginalGameAssets": False, "bundleOtherModsAssets": False,
                           "bundleGameAssemblies": False, "modelResources": ["ships/STOFighter"] + [
                               vanilla["TIShipHullTemplate"][model_hull]["modelResource"][appearance]
                               for model_hull, appearance in carrier_models.values()],
                           "note": "Resource keys reference assets already installed by the game; no model files are redistributed."},
        "researchCostEvidence": "work/design-round2/tech/tech_costs.json",
        "carrierBalanceEvidence": "work/carrier-rebalance-20261021/rebalance_synthesis.json",
        "carrierProjectCostNote": "Hull projects use provisional 2500/5000/10000 RP adaptation costs; these are a balancing decision, not a reverse-engineered native cost formula.",
        "configuration": ["config/carrier-content-rules.json", "config/fighter-equipment-policy.json",
                          "dev/Configuration/aircraft-equipment.json", "dev/Configuration/aircraft-design-examples.json",
                          "config/compact-equipment-evidence.json", "config/aircraft-powertrain-evidence.json",
                          "config/aircraft-support-evidence.json"],
        "plannedVisualBindings": ["config/station-airbase-visuals.json"],
        "releaseGates": ["save-roundtrip", "designer-and-equipment-whitelist", "single-slot-hangar-and-legacy-compatibility",
                         "launch-and-settle-combat", "model-mount-and-collider-checks", "construction-and-refit-costs",
                         "aircraft-AI-and-manual-handoff", "all-human-faction-validation", "balance-testing"],
        "entries": manifest_entries,
    })
    (content / "CONTENT-STATUS.txt").write_text(
        "Carrier Operations: development content only\n\n"
        "Templates and Chinese/English localization are generated in dev/.\n"
        "No installed game, Workshop item, or save is modified by the generator.\n"
        "content-manifest.json is the packaging authority: defaultLoadEnabled is false.\n"
        "Do not ship these templates as verified carrier gameplay yet. Runtime 0.6 implements\n"
        "designer, hangar slots, inventory, mass/MC, paid construction, launch, settlement,\n"
        "paid shipyard service and embedded-save integration; these require live-game validation.\n"
        "Runtime 0.12 implements transfers, aircraft and carrier refits, and human AI aviation procurement; in-game validation remains required.\n\n"
        "Each hangar is one ordinary utility module; old service templates remain zero-cost\n"
        "compatibility placeholders. Runtime supplies hull restrictions, aircraft, MC and replenishment.\n"
        "The command bridge keeps ReduceFleetMCConsumption as its first and only vanilla rule.\n"
        "Its ECM/targeting support is defined separately for runtime implementation.\n"
        "Aircraft noShipyardBuild=true is intentional; a separate design-only interface is required.\n"
        "Equipment policy denies unlisted equipment; 38 open-cycle drive families, 23 power plants and upgraded batteries/heat sinks are included.\n"
        "Four minimal design recipes validate availability and mounting, not live game behavior.\n\n"
        f"All {sum(len(rows) for rows in templates.values())} new template IDs begin CO_. Existing vanilla templates are not replaced.\n"
        "The same-tier human carrier models and STO aircraft are installed-game references, not copied assets.\n"
        "Provisional fields are listed per template in the manifest. Numbers in this content are\n"
        "development data, not measured battle balance or evidence of successful game loading.\n",
        encoding="utf-8")
    print(f"Generated {sum(len(rows) for rows in templates.values())} development templates under {out}")
    # Main generation overwrites the shared project/localization arrays. Reapply
    # the isolated station slice last so either CLI entry keeps it complete.
    if __package__:
        from .generate_station_content import generate as generate_stations
    else:
        from generate_station_content import generate as generate_stations
    generate_stations(game)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--game", type=Path, default=DEFAULT_GAME)
    generate(parser.parse_args().game)
