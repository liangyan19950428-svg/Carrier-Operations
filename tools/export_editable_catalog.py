"""Export a human-editable Chinese catalogue, never edit live mod content or saves.

The default output is a dated content snapshot. Existing user edits are protected:
rerun with a different --output path, or explicitly pass --overwrite.
"""
from __future__ import annotations

import argparse
import hashlib
import json
import math
from pathlib import Path
import re

ROOT = Path(__file__).resolve().parents[1]
GAME = Path(r"C:\Program Files (x86)\Steam\steamapps\common\Terra Invicta")
ORDER = [
    ("TIProjectTemplate", "科技与派系工程"),
    ("TIDriveTemplate", "舰载机推进器"),
    ("TIPowerPlantTemplate", "动力装置"),
    ("TIMissileTemplate", "导弹与鱼雷挂架"),
    ("TIGunTemplate", "机炮"),
    ("TIUtilityModuleTemplate", "机库、舰桥及辅助模块"),
    ("TIHabModuleTemplate", "空间站航空港"),
    ("TIShipHullTemplate", "舰载机与航空舰船体"),
    ("TIBatteryTemplate", "电池"),
    ("TIHeatSinkTemplate", "储热设备"),
]
LABELS = {
    "researchCost": "本工程研究点数（RP）", "prereqs": "全部前置条件",
    "techCategory": "研究类别", "factionAvailableChance": "派系可用概率（%）",
    "initialUnlockChance": "初始解锁概率（%）", "deltaUnlockChance": "解锁概率增量（%）",
    "maxUnlockChance": "解锁概率上限（%）", "oneTimeGlobally": "全世界只能完成一次",
    "repeatable": "可重复研究", "resourcesGranted": "完成时直接发放的资源",
    "requiredProjectName": "所需工程", "crew": "人员（人）", "mass_tons": "模板质量（吨）",
    "flatMass_tons": "固定质量项（吨）", "baseMass_tons": "空设施基础质量（吨）",
    "thrusters": "该模板引擎数量（台）", "thrust_N": "巡航推力（N）",
    "EV_kps": "排气速度（km/s）", "specificPower_kgMW": "附加单位功率质量（kg/MW）",
    "efficiency": "效率（比例；1 = 100%）", "thrustCap": "最大战斗增推倍率",
    "requiredPowerPlant": "兼容动力装置类别", "driveClassification": "推进类别",
    "cooling": "冷却循环", "powerGen": "舰船系统备用电力规则", "propellant": "推进剂类型",
    "perTankPropellantMaterials": "推进剂资源构成权重（不是单箱资源总量）",
    "weightedBuildMaterials": "制造资源构成权重（不是最终资源费用）",
    "maxOutput_GW": "最大输出功率（GW）", "specificPower_tGW": "单位功率质量（吨/GW）",
    "powerPlantClass": "动力装置类别", "mount": "安装格类型",
    "attackMode": "可用于进攻", "defenseMode": "可用于点防御",
    "warheadClass": "弹头类型", "Rocket Thrust": "弹体推力参考字段（N）",
    "acceleration_g": "弹体初始加速度（g）", "deltaV_kps": "弹体 Δv（km/s）",
    "baseWeaponMass_tons": "空挂架/武器本体质量（吨，不含弹药）",
    "cooldown_s": "齐射冷却字段（秒）", "salvo_shots": "每次齐射发数",
    "intraSalvoCooldown_s": "齐射内间隔（秒）", "magazine": "模板弹药数量（发）",
    "ammoMass_kg": "单发弹药总质量（kg）", "fuelMass_kg": "单发燃料质量（kg）",
    "systemMass_kg": "单发系统质量（kg）", "warheadMass_kg": "单发弹头质量（kg）",
    "flatDamage_MJ": "模板固定伤害（MJ）", "damage_MJ": "模板伤害（MJ）",
    "flatChipping": "装甲剥蚀参数", "thrustRamp_s": "推力爬升时间（秒）",
    "rotation_degps": "弹体旋转速度（度/秒）", "turnRamp_s": "转向爬升时间（秒）",
    "maneuver_angle": "机动角度参数（度）", "targetingRange_km": "目标射程（km）",
    "pivotRange_deg": "武器转动范围（度）", "isPointDefenseTargetable": "弹体可被点防御拦截",
    "bombardmentValue": "轰炸值", "shapedChargeAngle": "定向装药角度字段（度）",
    "ammoMaterials": "弹药资源构成权重", "muzzleVelocity_kps": "炮口速度（km/s）",
    "minConsTier": "最低建造层级", "powerRequirement_MW": "耗电（MW）",
    "specialModuleRules": "特殊规则", "specialModuleValue": "特殊规则数值",
    "noCombatRepair": "禁止战斗中维修", "habType": "适用设施类型",
    "tier": "设施等级", "power": "净功率（MW；负数为消耗）",
    "buildTime_Days": "设施基础建设时间（天）", "supportMaterials_month": "模板每月维护资源",
    "missionControl": "模板任务控制字段", "allowsShipConstruction": "允许建造普通舰船",
    "allowsResupply": "允许补给普通舰船", "spaceCombatModule": "原版武装防御模块标记",
    "onePerHab": "每站仅可建一个", "automated": "自动化设施", "specialRules": "设施特殊规则",
    "noseHardpoints": "舰首武器格总数", "hullHardpoints": "舰体武器格总数",
    "internalModules": "通用设施格总数", "consTier": "船体建造层级",
    "length_m": "长度（米）", "width_m": "宽度（米）", "volume": "原生体积参数（volume）",
    "structuralIntegrity": "结构强度", "thrusterMultiplier": "船体引擎倍率",
    "maxOfficers": "军官上限", "baseConstructionTime_days": "船体基础建造时间（天）",
    "noShipyardBuild": "禁止直接在船厂建造", "simpleHull": "原版简化船体标记",
    "energyCapacity_GJ": "储能容量（GJ）", "rechargeRate_GJs": "充电速率（GJ/s）",
    "hp": "部件耐久字段", "heatCapacity_GJ": "储热容量（GJ）",
}
ENUMS = {
    "MilitaryScience": "军事科学", "Materials": "材料科学", "Chemical": "化学型", "Fission_Pulse": "脉冲型",
    "Open": "开式循环", "Always": "始终", "ReactionProducts": "反应产物",
    "Any_General": "通用动力装置", "Fuel_Cell": "燃料电池", "Solid_Core_Fission": "固芯裂变",
    "OneHull": "1格舰体武器", "OneNose": "1格舰首武器", "Station": "轨道空间站",
    "Explosive": "常规爆炸", "Nuclear": "核弹头", "ShapedCharge": "定向装药",
    "ReduceFleetMCConsumption": "降低舰队任务控制消耗", "ECM": "电子对抗",
    "TargetingComputer": "瞄准计算机", "PowerFirst": "供电优先",
}
RESOURCES = {"water": "水", "volatiles": "挥发物", "metals": "金属", "nobleMetals": "贵金属",
             "fissiles": "裂变物质", "exotics": "奇异物质", "money": "金钱", "antimatter": "反物质"}


def read_json(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def localization(directory):
    result = {}
    for path in directory.glob("*.chs"):
        for line in path.read_text(encoding="utf-8-sig").splitlines():
            if "=" in line and not line.lstrip().startswith("#"):
                key, value = line.split("=", 1)
                result[key] = value
    return result


def number(value):
    return f"{value:,.8g}" if isinstance(value, (int, float)) else str(value)


def cell(value):
    return str(value).replace("|", "\\|").replace("\n", "<br>")


def export(output, overwrite=False):
    if output.exists() and not overwrite:
        raise FileExistsError(f"Protecting user edits: {output}; choose --output or --overwrite")
    paths = [ROOT / "content/dev/Templates" / f"{kind}.json" for kind, _ in ORDER]
    templates = {kind: read_json(path) for (kind, _), path in zip(ORDER, paths)}
    modloc = localization(ROOT / "content/dev/Localization/chs")
    all_loc = localization(GAME / "TerraInvicta_Data/StreamingAssets/Localization/chs")
    all_loc.update(modloc)
    names = {}
    for key, value in all_loc.items():
        if ".displayName." in key:
            names[key.split(".displayName.", 1)[1]] = value
    for kind, records in templates.items():
        for item in records:
            names.setdefault(item["dataName"], item.get("friendlyName", item.get("displayName", item["dataName"])))
    settings = read_json(ROOT / "src/Runtime/runtime.example.json")
    rules = read_json(ROOT / "content/config/carrier-content-rules.json")
    hull_rules = {x["hullId"]: x for x in rules["fighters"]}
    ids = [item["dataName"] for records in templates.values() for item in records]
    manifest = read_json(ROOT / "content/content-manifest.json")
    assert len(ids) == len(set(ids)) == 85
    assert set(ids) == {item["id"] for item in manifest["entries"]}
    lines = ["# 母舰模组文本与数值编辑稿", "", "内容快照：Carrier Operations 0.7.0；提取日期：2026-10-27。", "",
             "本稿覆盖当前实际加载的 **85 个模板**。所有介绍逐字取自当前中文本地化；表格取自模板或已注明的运行时规则。本轮战斗力修复尚未回填本稿，不改变这里的装备平衡数据。", "",
             "## 修改方法", "", "保留每项内部 ID，用“修改稿”填写新名称、介绍、摘要和数值。表格的“拟修改值”也可直接填写。空白表示暂不修改；如果希望删除某段文字，请明确写“删除”。不要把解释用的运行时派生值当成独立模板字段。", "",
             "科技栏实际都是派系工程，没有新增全球科技。前置条件包括原版科技、原版工程和本模组工程；研究费用仅指本工程自身，不含前置研究总和。", "",
             "## 截图所示推进器面板怎样阅读", "",
             "- 截图中的舰载冒险驱动器基础推力 **3,247,860 N**、排气速度 **4.44 km/s**、质量 **4.9 吨**，均能对应当前模板。", 
             "- 原版推力评分与排气评分是显示用派生值，不是需要另填的平衡参数；下面给出按当前原版公式计算的值。",
             "- 驱动器通用提示的“推进剂材料/箱”仍以原版 **100 吨**为批量，因此冒险驱动器显示水 **10**。本模组实际舰载机油箱为 **5 吨**，基础装填成本为水 **0.5**；真正造船/补给使用小油箱规则。两处显示口径目前不同。",
             "- 材料换算按当前游戏的100吨批量对应10资源单位；以下列出未施加派系加成的资源值。",
             "- 当前四种推进器只有 `x1` 型号，所以实际只能安装 **1 台**。下表不把原版接口允许查询1–6台误写成已有六种型号。",
             "- 最大战斗推力是理论推力×战斗倍率；实际加速度还受湿质量、乘员耐受及T4无人机结构上限影响。核脉冲的战斗燃料处理另走原版规则，不能把倍率直接理解为排气速度同比下降。", "",
             "## 全局运行规则（可另行设计）", "", "| 项目 | 当前值 | 拟修改值 |", "|---|---|---|"]
    runtime_labels = {
        "AircraftTankMassTons": "飞机单箱推进剂（吨）", "UncrewedCombatLimitG": "T4且零乘员时加速度上限（g）",
        "AircraftCombatLimit": "一场战斗计划飞机上限（架）", "OnboardAcquisitionBonus": "机载ECM额外获取目标阶段加成",
        "CommandAcquisitionBonus": "航空舰桥获取目标阶段ECM加成", "CommandTargetingBonus": "航空舰桥瞄准加成",
        "SortieAmmunitionWorkFraction": "补弹工时系数", "SortiePropellantWorkFraction": "补油工时系数",
    }
    for key, value in settings.items():
        lines.append(f"| {runtime_labels.get(key, key)} `{key}` | {cell(value)} | |")
    lines += ["", "T1–T3遵循当前派系的乘员加速度限制。一个主机库占1格、4架飞机、额外2 MC；旧服务舱仅兼容存档。舰载机不允许原版弹夹，武器单件限1格；只可用白名单设备且仍须满足对应工程。当前未实现的派系独占武器、额外激光或设备没有伪装成已实装条目。", "",
              "以下所有“资源权重”需要与质量及原版换算相乘；不等于最终造价。飞机满载质量含挂架、弹药、引擎、动力、装甲、油箱等，不能只看裸壳。", "", "## 条目索引", "", "| 类别 | 数量 |", "|---|---:|"]
    lines += [f"| {title} | {len(templates[kind])} |" for kind, title in ORDER]
    lines += ["| 合计 | 85 |", ""]
    missing = []

    def format_value(key, value):
        if key in ("requiredProjectName", "prereqs"):
            refs = value if isinstance(value, list) else [value]
            return "；".join(f"{names.get(ref, ref)} (`{ref}`)" for ref in refs)
        if isinstance(value, bool):
            return "是" if value else "否"
        if isinstance(value, dict):
            return "；".join(f"{RESOURCES.get(k, k)} {number(v)}" for k, v in value.items()) or "无"
        if isinstance(value, list):
            return "；".join(f"{ENUMS.get(v, v)} (`{v}`)" if isinstance(v, str) and v in ENUMS else str(v) for v in value) or "无"
        if isinstance(value, str) and value in ENUMS:
            return f"{ENUMS[value]} (`{value}`)"
        return number(value)

    for category, (kind, title) in enumerate(ORDER, 1):
        lines += [f"## {category}．{title}", ""]
        if kind == "TIProjectTemplate":
            lines += ["所有前置条件以当前模板原样列出，不替用户悄悄调整科技路线。", ""]
        for item in templates[kind]:
            ident = item["dataName"]
            name = names[ident]
            lines += [f"### {name}", "", f"内部 ID：`{ident}`  ", f"模板类型：`{kind}`", "", "**当前介绍**", ""]
            description = modloc.get(f"{kind}.description.{ident}")
            if description is None:
                missing.append(f"{kind}.description.{ident}")
                description = "（本模组未提供独立 description；当前名称和参数见下表。）"
            lines += ["> " + description, ""]
            summary = modloc.get(f"{kind}.summary.{ident}")
            if summary is not None:
                lines += ["**当前研究摘要**（独立 summary 字段；目前可能与介绍相同）", "", "> " + summary, ""]
            lines += ["**关键数据**", "", "| 项目／字段 | 当前值 | 拟修改值 |", "|---|---|---|"]
            for key, value in item.items():
                if key in LABELS:
                    lines.append(f"| {LABELS[key]} `{key}` | {cell(format_value(key, value))} | |")

            derived = []
            if kind == "TIDriveTemplate":
                power = item["thrust_N"] * item["EV_kps"] * .5 / 1e6
                mass = item["flatMass_tons"] + power * item["specificPower_kgMW"]
                thrust_rating = 1 + math.log(item["thrust_N"]) / math.log(2) - 3 / math.log(2)
                derived = [("面板所需外部电力（自行供能型）", "0 MW"),
                           ("面板实际驱动器质量（派生）", f"{number(mass)} 吨"),
                           ("推力评分（原版显示公式）", f"{thrust_rating:.1f}"),
                           ("排气速度评分（log₂ EV）", f"{math.log2(item['EV_kps']):.1f}"),
                           ("理论最大战斗推力", f"{number(item['thrust_N'] * item['thrustCap'])} N"),
                           ("巡航喷流功率（非外部电力需求）", f"{number(power)} GW"),
                           ("当前可安装引擎数", "1；只有x1模板"),
                           ("通用提示100吨批量资源", format_value("", {k: v*10 for k, v in item['perTankPropellantMaterials'].items()})),
                           ("实际5吨飞机油箱基础资源", format_value("", {k: v*.5 for k, v in item['perTankPropellantMaterials'].items()}))]
                lines += [*map(lambda x: f"| {x[0]} | {cell(x[1])} | |", derived), "", "质量公式：固定质量 + 喷流功率(GW) × 单位功率质量(kg/MW)；两者单位换算相抵后得到吨。巡航喷流功率 = 推力(N) × 排气速度(km/s) × 0.5 / 1,000,000。", "",
                          "**原版自动追加说明**（所有开式循环推进器共用；并非本模组独立介绍）", "", "> " + all_loc["TIDriveTemplate.OpenCycle"].replace("<h>", "**").replace("</h>", "**"), ""]
                if item["driveClassification"] == "Fission_Pulse":
                    lines += ["原版另会依剧本规则追加：", "", "> " + all_loc["TIDriveTemplate.NoEVPenalty"], ""]
            elif kind == "TIPowerPlantTemplate":
                lines += [f"| 最大输出换算 | {number(item['maxOutput_GW'] * 1000)} MW | |",
                          f"| 满额输出对应质量（示例，含原版最低1吨） | {number(max(1, item['maxOutput_GW'] * item['specificPower_tGW']))} 吨 | |", "",
                          "实际质量 = max(1吨，设计所需输出功率(GW) × 单位功率质量(吨/GW))。满额输出质量只是上限功率下的示例，不等于每架飞机固定装上这个重量。", ""]
            elif kind in ("TIMissileTemplate", "TIGunTemplate"):
                lines += [f"| 标准满弹质量（空武器＋模板弹药） | {number(item['baseWeaponMass_tons'] + item['magazine'] * item['ammoMass_kg'] / 1000)} 吨 | |", "",
                          "单发 ammoMass 已包含弹体各组成部分；计算满弹质量时不再重复加 fuelMass/systemMass/warheadMass。伤害、射程、冷却为模板值，实际命中与毁伤还经过原版防御机制。", ""]
            elif kind == "TIHabModuleTemplate":
                tier = item["tier"]
                lines += [f"| 飞机容量（运行时） | {4 << tier} 架 | |",
                          f"| 最高飞机等级（运行时） | T{tier + 1} | |",
                          f"| 独立生产/整备工位（运行时） | {1 << (tier - 1)} | |", "",
                          "空港建成时没有免费飞机；另付飞机制造成本。每个空港首次装备一种等级和冻结设计，停电/交战暂停，当前没有换装或带库存升级。模板 missionControl=0 表示该设施不产生MC供给，不能与舰船的MC占用字段混用。", ""]
            elif kind == "TIUtilityModuleTemplate":
                if re.fullmatch("CO_HangarT[1-4]", ident):
                    lines += ["| 机库容量（运行时） | 4 架同级飞机 | |", "| 占通用设施格 | 1 | |", "| 附加MC占用（运行时） | 2 | |", "",
                              "模板质量是空机库；飞机实际质量和费用另计一次。现有介绍中的“出击后需船厂”尚未完整说明有限架次的母舰战后油弹补给，可在修改稿补充。", ""]
                elif "HangarService" in ident:
                    lines += ["", "该条目只兼容旧存档，禁止新安装；保留内部ID，不能直接删除模板。", ""]
            elif kind == "TIShipHullTemplate":
                if ident in hull_rules:
                    armor = hull_rules[ident]["armorThicknessBudget"]
                    if "referenceLayers" in armor:
                        a = armor["referenceLayers"]
                        armor_text = f"按金刚烷前{a['nose']}／侧{a['lateral']}／尾{a['tail']}层换算厚度预算；其他材料再按自身板厚换算层数"
                    else:
                        armor_text = f"前{number(armor['noseMeters'])}米／侧{number(armor['lateralMeters'])}米／尾{number(armor['tailMeters'])}米；层数依材料板厚换算"
                    lines += [f"| 装甲厚度规则（运行时） | {cell(armor_text)} | |", ""]
                else:
                    tier = 1 if "Light" in ident else 2 if ident in ("CO_FleetCarrier", "CO_AviationBattleship") else 3
                    lines += [f"| 战后油弹储备（架次，运行时） | {(20,35,50)[tier-1]} | |", ""]
                lines += ["船体质量为裸壳，未包括动力、散热、武器、装甲、推进剂或搭载飞机。通用设备格还要供电池、储热等使用，不等于全部可作为机库的数量。", "",
                          "<details><summary>当前格子坐标（需改布局时参考）</summary>", "", "```json",
                          json.dumps(item["shipModuleSlots"], ensure_ascii=False, indent=2), "```", "", "</details>", ""]
            else:
                lines.append("")
            lines += ["**修改稿**", "", "- 名称：", "- 介绍：", *( ["- 研究摘要："] if summary is not None else [] ), "- 数值／规则调整：", "- 设计意图或备注：", "", "---", ""]

    lines += ["## 目前复用原版、未新增独立模板的部分", "",
              "舰载机的装甲和散热器沿用原版模板，模组仅限制可用型号和装甲厚度。为了明确范围，下面列出允许型号；本稿没有把它们重复计入85个新增模板。", ""]
    policy = read_json(ROOT / "content/config/fighter-equipment-policy.json")
    for kind in ("TIShipArmorTemplate", "TIRadiatorTemplate"):
        lines += ["### " + ("装甲" if kind == "TIShipArmorTemplate" else "散热器"), "", "| 名称 | 原版ID |", "|---|---|"]
        lines += [f"| {names.get(ident, ident)} | `{ident}` |" for ident in policy["allowTemplateIdsByType"][kind]]
        lines.append("")
    lines += ["## 提取来源与完整性", "", "- 新增模板：`content/dev/Templates/*.json`。",
              "- 中文文本：`content/dev/Localization/chs/*.chs`。",
              "- 实装限制：`src/Runtime/runtime.example.json`、`content/config/carrier-content-rules.json`、`content/config/fighter-equipment-policy.json`。",
              "- 推进器派生公式：本地原版反编译 `work/carrier-balance/fighter/TIDriveTemplate.cs`；飞机5吨油箱来自 `src/Runtime/AircraftPropulsion.cs`。",
              "- 稿件生成器：`tools/export_editable_catalog.py`。默认不会覆盖已经存在的编辑稿。", "",
              f"完整性：{len(ids)} 个模板、{len(set(ids))} 个唯一ID，与内容清单集合一致；缺失独立 description 字段 {len(missing)} 个。", ""]
    if missing:
        lines += ["缺失字段记录（未虚构补写）：", ""] + [f"- `{name}`" for name in missing] + [""]
    output.parent.mkdir(parents=True, exist_ok=True)
    text = "\n".join(lines)
    assert text.count("内部 ID：`") == 85
    assert text.count("**修改稿**") == 85
    output.write_text(text, encoding="utf-8")
    report = {"path": str(output), "entries": len(ids), "missingDescriptions": missing,
              "bytes": output.stat().st_size, "sha256": hashlib.sha256(output.read_bytes()).hexdigest(),
              "categoryCounts": {kind: len(items) for kind, items in templates.items()},
              "sourceHashes": {str(path.relative_to(ROOT)): hashlib.sha256(path.read_bytes()).hexdigest() for path in paths},
              "runtimeExecuted": False, "modContentChanged": False}
    report_path = ROOT / "work/catalog-20261027/export-audit.json"
    report_path.parent.mkdir(parents=True, exist_ok=True)
    report_path.write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding="utf-8")
    print(json.dumps(report, ensure_ascii=False, indent=2))


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--output", type=Path, default=ROOT / "outputs/母舰模组文本与数值编辑稿-0.7.0.md")
    parser.add_argument("--overwrite", action="store_true")
    args = parser.parse_args()
    export(args.output, args.overwrite)
