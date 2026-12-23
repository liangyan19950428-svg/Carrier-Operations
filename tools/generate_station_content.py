"""Generate orbital and surface airports after generate_content.py; never writes to the game.

Only CO station records are replaced. Existing aircraft/carrier projects and their
translations are preserved. Models and fallback icons remain vanilla references.
"""
from __future__ import annotations

from aviation_presentation import NAMES, FIGHTERS, player_text, editorial_value

import argparse
import copy
import hashlib
import json
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
DEFAULT_GAME = Path(r"C:\Program Files (x86)\Steam\steamapps\common\Terra Invicta")
SPECS = (
    (1, "SpaceDock", "CO_Project_FighterT1", 8, 2, 1, 160, 40, 20, 60, 500),
    (2, "Shipyard", "CO_Project_FighterT3", 16, 3, 2, 600, 100, 60, 120, 1500),
    (3, "Spaceworks", "CO_Project_FighterT4", 32, 4, 4, 2400, 240, 160, 240, 3000),
)


def read_json(path: Path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def write_json(path: Path, value) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(value, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")


def merge_rows(path: Path, additions: list[dict]) -> None:
    rows = read_json(path) if path.exists() else []
    owned = {r["dataName"] for r in additions}
    write_json(path, [r for r in rows if r["dataName"] not in owned] + additions)


def merge_localization(path: Path, additions: dict[str, str]) -> None:
    lines = path.read_text(encoding="utf-8-sig").splitlines() if path.exists() else []
    lines = [line for line in lines if line.split("=", 1)[0] not in additions]
    lines.extend(f"{key}={value}" for key, value in additions.items())
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text("\n".join(lines) + "\n", encoding="utf-8")


def update_manifest(native_dir: Path, modules: list[dict], projects: list[dict]) -> None:
    """Merge this slice without changing existing carrier declarations or gates."""
    path = ROOT / "content/content-manifest.json"
    manifest = read_json(path)
    additions = []
    for kind, records in (("TIHabModuleTemplate", modules), ("TIProjectTemplate", projects)):
        for row in records:
            is_module = kind == "TIHabModuleTemplate"
            additions.append({
                "id": row["dataName"], "templateType": kind,
                "purpose": ("Single upgradeable airport with paid construction, seven-day survivor service and orbital sorties"
                            if is_module else "Faction project unlocking the corresponding airport"),
                "loadPolicy": "development-only", "enabledInDefaultPackage": False,
                "runtimeRequirements": (["station-aircraft-management", "station-inventory-and-paid-construction",
                                         "station-aircraft-service", "station-combat-launch-and-settlement",
                                         "station-module-icons"] if is_module else ["carrier-content-release-gate"]),
                "provisionalFields": ({
                    "baseMass_tons": "Orbital 160/600/2400 t; surface 240/900/3600 t, excludes aircraft.",
                    "crew": "Orbital 40/100/240; surface 60/150/360 personnel.",
                    "power": "Orbital 20/60/160 MW; surface uses local gravity tiers.",
                    "buildTime_Days": "Orbital 60/120/240; surface 90/180/300 days.",
                    "supportMaterials_month": "Fixed upkeep includes seven-day survivor repair and rearm; balance testing pending.",
                } if is_module else {"researchCost": "Orbital 500/1500/3000; surface 1000/2500/5000 RP; provisional."}),
            })
    owned = {entry["id"] for entry in additions}
    manifest["entries"] = [entry for entry in manifest["entries"] if entry["id"] not in owned] + additions
    manifest["templateCount"] = len(manifest["entries"])
    manifest["source"]["sha256"]["TIHabModuleTemplate.json"] = hashlib.sha256(
        (native_dir / "TIHabModuleTemplate.json").read_bytes()).hexdigest()
    policy = manifest["resourcePolicy"]
    for row in modules:
        for field, resource in (("modelResources", row["stationModelResource"]),
                                ("destructionResources", row["stationDestructionResource"])):
            resources = policy.setdefault(field, [])
            if resource not in resources:
                resources.append(resource)
    station_visuals = "config/station-airbase-visuals.json"
    planned = [entry for entry in manifest.get("plannedVisualBindings", []) if entry != station_visuals]
    if planned:
        manifest["plannedVisualBindings"] = planned
    else:
        manifest.pop("plannedVisualBindings", None)
    if station_visuals not in manifest.setdefault("visualBindings", []):
        manifest["visualBindings"].append(station_visuals)
    write_json(path, manifest)


def generate_cleanup_event(native_dir: Path, output: Path) -> None:
    """Notification only: cleanup runtime grants the once-per-campaign reward."""
    original = next(x for x in read_json(native_dir / "TINarrativeEventTemplate.json")
                    if x["dataName"] == "event_DebrisDuty")
    event = copy.deepcopy(original)
    event.pop("reqTechDataName", None)
    event.update(dataName="CO_StarlightCustodians", friendlyName="Starlight Custodians",
                 repeatable="OncePerCampaign", numOptions=1, reqEventUnlock=True, baseWeight=0,
                 monthlyWeightDelta=0, targetType="faction", global_cooldown_months=0,
                 target_cooldown_months=0, targetConditions=[], targetWeightModifiers=[],
                 eventOptions=[{"baseAIPreference": 1, "outcomes": [{"weight": 1}]}])
    merge_rows(output / "Templates/TINarrativeEventTemplate.json", [event])
    texts = {
        "chs": {
            "displayName": "星空清理者",
            "summary": "我们率先主动清除了地球交互轨道的碎片，赢得了全球关注。获得500影响力、500基础科研点，并在全球开展一次强度10的宣传活动。",
            "description": "报废的卫星、遗弃的火箭级和战争留下的残骸，正在挤占人类通往太空的道路。每一次碰撞都可能制造更多碎片，让下一次发射变得更加危险。<br><br>今天，我们的航空作业队主动离开空间站，清理了尚未威胁本站的远处残骸。危险碎片被移出航道，作业中获取的轨道测量与处理数据也已送往研究部门。<br><br>地面上的人们看不见这些细小的变化，但航天机构、科研团队和新闻媒体已经注意到了我们的工作。“星空清理者”的称呼开始出现在报道中。许多人第一次通过这项成果认识了我们的组织，也开始愿意倾听我们的主张。",
            "option0": "让通往星空的道路保持畅通。",
            "option0.outcome0": "这次主动清理为航天安全树立了榜样。新的研究资料和公众支持将帮助我们继续前进。",
        },
        "en": {
            "displayName": "Starlight Custodians",
            "summary": "We are the first faction to proactively clear debris from an Earth interface orbit, earning worldwide attention, 500 Influence, 500 base Research and a strength-10 global publicity effort.",
            "description": "Dead satellites, discarded rocket stages and the wreckage of war are crowding humanity's road to space. Every collision can create new debris and endanger future launches.<br><br>Today our aviation crews left their station to remove distant wreckage before it threatened the facility. Dangerous debris has been cleared from orbital traffic lanes, and new tracking and recovery data sent to our researchers.<br><br>The difference is invisible from the ground, but space agencies, researchers and newsrooms have noticed. Reports are calling us the Starlight Custodians. People who first encountered our organization through this work are now willing to hear what we have to say.",
            "option0": "Keep the road to the stars open.",
            "option0.outcome0": "Our proactive cleanup sets an example for safer spaceflight. New research data and public support will help us carry this work forward.",
        },
    }
    for language, values in texts.items():
        fields = {"description": "query", "option0.outcome0": "optionResult0"}
        additions = {f"TINarrativeEventTemplate.CO_StarlightCustodians.{fields.get(key, key)}": value
                     for key, value in values.items() if key != "displayName"}
        additions["TINarrativeEventTemplate.displayName.CO_StarlightCustodians"] = values["displayName"]
        additions["TINarrativeEventTemplate.CO_StarlightCustodians.optionDetail0"] = "<skip/>"
        additions["TINarrativeEventTemplate.event_DebrisDuty.option3"] = (
            "利用本站的制造设施或高级空港收集并回收碎片。" if language == "chs" else
            "Collect and recycle debris using our manufacturing facilities or advanced airbase.")
        merge_localization(output / f"Localization/{language}/TINarrativeEventTemplate.{language}", additions)
    path = ROOT / "content/content-manifest.json"
    manifest = read_json(path)
    manifest["entries"] = [x for x in manifest["entries"] if x["id"] != event["dataName"]]
    manifest["entries"].append({"id": event["dataName"], "templateType": "TINarrativeEventTemplate",
        "purpose": "Notification of the globally first active airport Earth interface-orbit cleanup; runtime grants rewards exactly once.",
        "loadPolicy": "development-only", "enabledInDefaultPackage": False,
        "runtimeRequirements": ["airport-active-cleanup"], "provisionalFields": {}})
    manifest["templateCount"] = len(manifest["entries"])
    manifest["source"]["sha256"]["TINarrativeEventTemplate.json"] = hashlib.sha256((native_dir / "TINarrativeEventTemplate.json").read_bytes()).hexdigest()
    write_json(path, manifest)


def generate(game: Path) -> None:
    native_dir = game / "TerraInvicta_Data/StreamingAssets/Templates"
    native_modules = {r["dataName"]: r for r in read_json(native_dir / "TIHabModuleTemplate.json")}
    native_projects = {r["dataName"]: r for r in read_json(native_dir / "TIProjectTemplate.json")}
    output = ROOT / "content/dev"
    project_path = output / "Templates/TIProjectTemplate.json"
    local_projects = {r["dataName"]: r for r in read_json(project_path)}
    modules, projects, metadata = [], [], []
    loc = {language: {"TIHabModuleTemplate": {}, "TIProjectTemplate": {}} for language in ("chs", "en")}
    for surface, spec in ((surface, spec) for surface in (False, True) for spec in SPECS):
        tier, source, fighter_project, capacity, max_fighter, lanes, mass, crew, power, days, rp = spec
        family = "Surface" if surface else "Orbital"
        if surface:
            capacity *= 2
            lanes *= 2
            mass, crew, days, rp = ((240, 60, 90, 1000), (900, 150, 180, 2500), (3600, 360, 300, 5000))[tier - 1]
        module_id = f"CO_{family}AirbaseT{tier}"
        project_id = f"CO_Project_{family}AirbaseT{tier}"
        vanilla = native_modules[source]
        yard_project = vanilla["requiredProjectName"]
        assert yard_project in native_projects, yard_project
        assert fighter_project in local_projects, fighter_project
        module = copy.deepcopy(vanilla)
        # Station facilities are not shipyards, native weapon platforms or supply depots.
        module.pop("upgradesFromName", None)
        module.update(dataName=module_id, friendlyName=f"{family} Airbase T{tier}", habType="Base" if surface else "Station",
                      allowsShipConstruction=False, allowsResupply=False, spaceCombatModule=False,
                      requiredProjectName=project_id, crew=crew, power=-power, baseMass_tons=mass,
                      buildTime_Days=days, constructionTimeModifier=1, missionControl=0,
                      specialRules=["PowerFirst"], tier=tier, onePerHab=True)
        if tier > 1:
            module["upgradesFromName"] = f"CO_{family}AirbaseT{tier - 1}"
        upkeep_scale = 1.5 if surface else 1.0
        module["supportMaterials_month"] = {
            key: value * upkeep_scale for key, value in {
                "money": (6, 18, 48)[tier - 1], "water": (2, 5, 12)[tier - 1],
                "metals": (2, 5, 12)[tier - 1], "nobleMetals": (.2, .6, 1.5)[tier - 1],
                "volatiles": (1, 3, 8)[tier - 1]}.items()
        }
        modules.append(module)
        project = copy.deepcopy(native_projects["Project_Shipyard"])
        for key in list(project):
            if key.startswith("altPrereq"):
                del project[key]
        prereqs = [yard_project, fighter_project]
        if surface:
            prereqs = [("MassDrivers", "Railguns", "Coilguns")[tier - 1],
                       ("Project_OutpostCore", "Project_SettlementCore", "Project_ColonyCore")[tier - 1]]
            if tier == 1:
                prereqs.append("CO_Project_FighterT1")
        if tier > 1:
            prereqs.append(f"CO_Project_{family}AirbaseT{tier - 1}")
        project.update(dataName=project_id, friendlyName=f"{family} Airbase T{tier}",
                       researchCost=rp, prereqs=prereqs, AI_criticalTech=False,
                       initialUnlockChance=100, deltaUnlockChance=0, maxUnlockChance=100)
        projects.append(project)
        names = {"chs": f"T{tier}轨道空港", "en": f"T{tier} Orbital Airbase"}
        if surface:
            names = {"chs": ("T1地面电磁航空港", "T2重型磁轨航空港", "T3综合线圈航空基地")[tier - 1],
                     "en": f"T{tier} Surface Electromagnetic Airbase"}
        names = dict(zip(("chs", "en"), NAMES[module_id]))
        module["friendlyName"] = names["en"]
        project["friendlyName"] = names["en"]
        descriptions = {
            "chs": f"可容纳{capacity}架飞机，最高支持{FIGHTERS[max_fighter-1][0]}；提供{lanes}个并行制造工位。每座殖民地限一座航空港，升级保留已装备飞机。建成后，在“航空港飞机”中选择已有标准设计的飞机等级与建造数量，支付资源开始生产；每架完工即可使用。后续补造沿用各机位的设计。“调拨与换装”可管理飞机调拨、付费换装及空分队换型；每次接收调拨追加七个运行日整备。出击后需要七个正常运行日整备，期间无法再次出击；幸存飞机自动修复并补满油弹，损失飞机需付费补造。生产与整备在停电、升级或交战时暂停。维护费已包含维修补给费用。飞机可主动攻击或支援同轨道战斗；航空港不建造或补给普通舰船。",
            "en": f"Houses up to {capacity} aircraft, supporting designs through {FIGHTERS[max_fighter-1][1]}, with {lanes} parallel construction positions. One airbase per hab; upgrades retain equipped aircraft. Once built, use the Airbase Aircraft panel to select a tier with a saved standard design and a quantity, then pay to begin construction. Each aircraft becomes available as it is completed. Later replacements use each berth's equipped design. Transfer and refit manages aircraft transfers, paid refits and empty-squadron airframe changes. Each incoming transfer adds seven operational days of reception. After a sortie, allow seven operational days before launching again; survivors are repaired, refuelled and rearmed automatically, while losses require paid replacements. Power loss, upgrades and combat pause production and servicing. Service costs are included in upkeep. Aircraft can attack or support battles in the same orbit. The airbase does not build or resupply ordinary ships.",
        }
        if surface:
            descriptions["chs"] = descriptions["chs"].replace("同轨道战斗", "本天体所有交互轨道的战斗") + f" 高重力天体上的发射设施耗电更多，出击不另收费用。本基地采矿产量提高{(1,2,5)[tier-1]}%，普通舰船从本站起飞的Δv消耗降低{tier*10}%；舰船仍须具备足够的起飞推力。"
            descriptions["en"] = descriptions["en"].replace("in the same orbit", "in all interface orbits of this body") + f" Launch facilities draw more power on higher-gravity bodies, with no separate sortie charge. Local mining output increases by {(1,2,5)[tier-1]}%, and ordinary ships launching here spend {tier*10}% less delta-v. Ships still need sufficient thrust to lift off."
        elif tier > 1:
            descriptions["chs"] += f" 使用“清理轨道垃圾”支付{(40,30)[tier-2]}水，立即移除一团碎片；本派系位于该轨道的所有空港共享{(21,14)[tier-2]}天冷却。本站有运行中的纳米工厂或纳米制造综合设施时可回收金属，其中10%概率改为贵金属；在地球轨道，本站运行中的广播设施还可带来少量全球宣传。"
            descriptions["en"] += f" Use Orbital Cleanup to spend {(40,30)[tier-2]} water and immediately remove one debris cloud. All of your faction's airbases in that orbit share a {(21,14)[tier-2]}-day cooldown. An active nanofactory at this station recovers metals, with a 10% chance of noble metals instead. In Earth orbit, active broadcasting facilities at this station also provide a small global publicity benefit."
        project_desc = ({
            "chs": ("以质量投射器建立电磁发射航道，让地表基地的飞机能够保卫本天体的交互轨道。", "更强的磁轨发射装置和扩建的地面保障设施，提高飞机容量与制造效率。", "线圈发射设施、集中指挥中心与大型生产线共同支撑完整的地面航空基地。")[tier - 1] + f"解锁{names['chs']}，可容纳{capacity}架最高T{max_fighter}飞机，并提供{lanes}个并行制造工位。发射设施同时改善本基地采矿与舰船起飞效率。",
            "en": ("Mass drivers form an electromagnetic launch corridor, allowing aircraft at a surface base to defend the body's interface orbits. ", "More powerful rail launchers and expanded ground support increase aircraft capacity and production throughput. ", "Coil launchers, centralized flight control and large production lines support a fully developed surface airbase. ")[tier - 1] + f"Unlocks the {names['en']}, housing {capacity} aircraft up to T{max_fighter} with {lanes} parallel construction positions. Its launch infrastructure also improves local mining output and ship launch efficiency.",
        } if surface else {
            "chs": ("将轨道机库、飞机生产线和飞行指挥设施整合，为空间站建立独立的航空防御力量。", "扩建轨道机库和保障设施，容纳更先进的飞机，并使航空作业队能够主动清理轨道碎片。", "大型机库、并行生产线与综合飞行指挥设施，为空间站提供最高级别飞机的驻扎和出击能力。")[tier - 1] + f"解锁{names['chs']}，可容纳{capacity}架最高T{max_fighter}飞机，并提供{lanes}个并行制造工位。飞机可支援同轨道战斗，也可主动出击。",
            "en": ("Integrate orbital hangars, aircraft production and flight control to give stations their own aviation defense force. ", "Expand orbital hangars and support facilities for more advanced aircraft, and enable proactive orbital debris cleanup. ", "Large hangars, parallel production lines and integrated flight control support the most advanced aircraft at orbital stations. ")[tier - 1] + f"Unlocks the {names['en']}, housing {capacity} aircraft up to T{max_fighter} with {lanes} parallel construction positions. Aircraft can support battles or launch attacks in the same orbit.",
        })
        project_summary = {
            "chs": f"解锁{names['chs']}：容纳{capacity}架飞机，最高支持{FIGHTERS[max_fighter-1][0]}，提供{lanes}个并行制造工位。",
            "en": f"Unlocks the {names['en']}: capacity for {capacity} aircraft, supporting designs through {FIGHTERS[max_fighter-1][1]}, and {lanes} parallel construction positions.",
        }
        names = dict(zip(("chs", "en"), NAMES[module_id]))
        for language in loc:
            descriptions[language] = player_text(descriptions[language], language)
            project_desc[language] = editorial_value(project_id, "description", language, project_desc[language])
            project_summary[language] = editorial_value(project_id, "summary", language, project_summary[language])
            for kind, name, desc, identifier in (
                    ("TIHabModuleTemplate", names[language], descriptions[language], module_id),
                    ("TIProjectTemplate", names[language], project_desc[language], project_id)):
                loc[language][kind][f"{kind}.displayName.{identifier}"] = name
                loc[language][kind][f"{kind}.description.{identifier}"] = desc
                if kind == "TIProjectTemplate":
                    loc[language][kind][f"{kind}.summary.{identifier}"] = project_summary[language]
        metadata.append({"templateId": module_id, "stationTier": tier, "surface": surface, "sourceTemplateName": source,
                         "aircraftCapacity": capacity, "maximumAircraftTier": max_fighter,
                         "aircraftServiceLanes": lanes, "requiredProjectName": project_id,
                         "stationModelResource": module["stationModelResource"],
                         "stationDestructionResource": module["stationDestructionResource"],
                         "stationIconFallback": module["stationIconResource"],
                         "customIconFile": "dev/Icons/co_orbital_airbase.png",
                         "managementIconFallback": module["baseIconResource" if surface else "stationIconResource"],
                         "managementLayoutIconFile": f"dev/Icons/co_{family.lower()}_airbase_layout_{tier}.png"})
    merge_rows(output / "Templates/TIHabModuleTemplate.json", modules)
    merge_rows(project_path, projects)
    for language, kinds in loc.items():
        for kind, additions in kinds.items():
            merge_localization(output / f"Localization/{language}/{kind}.{language}", additions)
    config_path = ROOT / "content/config/station-airbase-visuals.json"
    config = read_json(config_path)
    config.update(status="content-and-icon-bindings-implemented; gameplay-validation-pending",
                  stationContentImplemented=True, stationIconHooksImplemented=True,
                  stationGameplayImplemented=True, installed=False, modules=metadata)
    config["iconPolicy"] = "Catalog and detail panels retain the aviation badge and UI grade overlay. Completed management-grid facilities use six original transparent overhead sprites, with distinct orbital and surface silhouettes and structural progression by tier. Empty and construction cells retain native artwork."
    config["managementLayoutLogicalSize"] = 512
    config["managementLayoutGradeOverlay"] = False
    config["constructionPolicy"] = "One airport per hab. Orbital capacity 8/16/32; surface capacity 16/32/64. Paid new aircraft, seven operational days of free survivor servicing, fixed upkeep."
    config["upgradePolicy"] = "Native onePerHab and T1-T3 upgrade paths. Preserve 0.10 inventory, orders and cooldown during upgrades. No migration of legacy 0.9 airport inventories."
    config["surfaceGravityPowerMW"] = {"maxG0.05": [20,60,160], "maxG0.2": [30,90,240], "maxG0.5": [60,180,480], "higherGravity": [100,300,800]}
    config["localMiningBonus"] = [.01, .02, .05]
    config["surfaceLaunchDeltaVDiscount"] = [.1, .2, .3]
    config["missionControlPolicy"] = "Zero MC income in module templates; station-core MC costs remain native. missionControl is output, not a per-module usage field."
    config["sourceHashes"] = {name: hashlib.sha256((native_dir / name).read_bytes()).hexdigest()
                              for name in ("TIHabModuleTemplate.json", "TIProjectTemplate.json")}
    write_json(config_path, config)
    provenance_path = output / "Icons/station-icon-generation.json"
    provenance = read_json(provenance_path)
    provenance["status"] = "shared-badge-for-airbase-catalog-and-detail; management-grids-use-separate-facility-sprites"
    write_json(provenance_path, provenance)
    update_manifest(native_dir, modules, projects)
    generate_cleanup_event(native_dir, output)
    print(f"Generated {len(modules)} airport modules and {len(projects)} projects; existing unrelated content preserved.")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--game", type=Path, default=DEFAULT_GAME)
    generate(parser.parse_args().game)
