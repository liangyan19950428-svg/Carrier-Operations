"""Generate aircraft batteries and heat sinks without mutating vanilla templates.

The three released equipment IDs keep their existing performance and project
references. Additional equipment follows active human vanilla technologies.
The owning aircraft hull already requires CO_Project_FighterT1, so upgraded
equipment retains its vanilla project rather than adding a project per part.
"""
from __future__ import annotations

import copy


BATTERY_MASS_TONS = 2.0
HEAT_SINK_SCALE = 0.02

# Serialized ship designs and frozen hangar inventories reference these IDs.
LEGACY_BATTERIES = {
    "Lithium-IonBattery": ("CO_FighterLithiumIonBattery", 2, 0.001),
    "GrapheneBattery": ("CO_FighterGrapheneBattery", 4, 0.0025),
}


def _human_enabled(identifier: str, row: dict) -> bool:
    return not (row.get("disable", False) or row.get("alien", False)
                or identifier.startswith("Alien")
                or row.get("requiredProjectName", "").startswith("Project_Alien"))


def _name(localization: dict, kind: str, source_id: str, fallback: str) -> str:
    return localization.get(f"{kind}.displayName.{source_id}", fallback).strip()


def generate_support(vanilla: dict, vanilla_zh: dict, vanilla_en: dict,
                     register, project) -> dict:
    """Register all enabled human batteries and heat sinks; return IDs/evidence.

    ``register`` uses generate_content.py's callback signature. ``project`` is
    accepted for the shared generator interface; no extra support-only research
    projects are necessary. Equipment research and aircraft-hull research both
    remain required by the existing designer eligibility checks.
    """
    battery_ids, sink_ids, evidence = [], [], []
    requirements = ["equipment-whitelist", "aircraft-equipment-excluded-from-normal-ships"]
    battery_kind, sink_kind = "TIBatteryTemplate", "TIHeatSinkTemplate"
    for source_id, original in vanilla[battery_kind].items():
        if not _human_enabled(source_id, original):
            continue
        source_mass = original["mass_tons"]
        if source_mass <= 0:
            raise ValueError(f"{source_id}: cannot miniaturize a nonpositive battery mass")
        legacy = LEGACY_BATTERIES.get(source_id)
        if legacy:
            identifier, capacity, recharge = legacy
        else:
            identifier = "CO_Fighter" + source_id.replace("-", "")
            scale = BATTERY_MASS_TONS / source_mass
            capacity = round(original["energyCapacity_GJ"] * scale, 9)
            recharge = round(original["rechargeRate_GJs"] * scale, 9)
        zh = "舰载" + _name(vanilla_zh, battery_kind, source_id, source_id)
        en = "Aircraft " + _name(vanilla_en, battery_kind, source_id, original["friendlyName"])
        required_project = original.get("requiredProjectName") or "CO_Project_FighterT1"
        row = copy.deepcopy(original)
        row.update(dataName=identifier, friendlyName=en, mass_tons=BATTERY_MASS_TONS, crew=0,
                   energyCapacity_GJ=capacity, rechargeRate_GJs=recharge,
                   requiredProjectName=required_project)
        mechanism_zh = {
            "Lithium-IonBattery": "利用凝胶电解质传输离子的紧凑储能组件。",
            "GrapheneBattery": "利用石墨烯电极提高储能密度与充电速率。",
            "QuantumBattery": "利用电子激发态储存能量，减少电化学过程带来的损耗。",
            "SuperconductingCoilBattery": "以超导线圈的磁场储能，兼具较高储能密度与快速充电能力。",
        }.get(source_id, "适配舰载机的紧凑储能组件。")
        mechanism_en = {
            "Lithium-IonBattery": "A compact energy store using a gel electrolyte to transfer ions.",
            "GrapheneBattery": "Graphene electrodes improve energy density and recharge rate.",
            "QuantumBattery": "Stores energy in electronic excitations with reduced electrochemical losses.",
            "SuperconductingCoilBattery": "Superconducting coils store energy in a magnetic field with high density and rapid recharging.",
        }.get(source_id, "A compact energy store adapted for carrier aircraft.")
        balance_note = ("Released 2 t battery performance preserved for existing designs."
                        if legacy else "2 t package; native energy capacity and recharge rate per tonne retained.")
        unlock_zh = ("须完成相应储能工程。" if original.get("requiredProjectName")
                     else "随舰载突击机工程解锁。")
        unlock_en = ("Requires the corresponding energy-storage project." if original.get("requiredProjectName")
                     else "Unlocked by the first Carrier Strike Craft project.")
        register(battery_kind, row, zh, en, "Aircraft battery unlocked by its existing technology",
                 requirements, {"mass_tons": balance_note},
                 (mechanism_zh + "占用一个设施槽，仅供舰载机使用。" + unlock_zh,
                  mechanism_en + " Occupies one utility slot and is exclusive to carrier aircraft. " + unlock_en))
        battery_ids.append(identifier)
        evidence.append({"id": identifier, "sourceId": source_id, "templateType": battery_kind,
                         "requiredProjectName": required_project,
                         "aircraftHullProject": "CO_Project_FighterT1",
                         "legacyPerformancePreserved": legacy is not None,
                         "massScale": BATTERY_MASS_TONS / source_mass,
                         "capacityScale": capacity / original["energyCapacity_GJ"],
                         "rechargeScale": recharge / original["rechargeRate_GJs"],
                         "rule": balance_note})

    for source_id, original in vanilla[sink_kind].items():
        if not _human_enabled(source_id, original):
            continue
        identifier = "CO_Fighter" + source_id
        zh = "舰载" + _name(vanilla_zh, sink_kind, source_id, source_id)
        if source_id == "WaterHeatSink":
            zh = "舰载水热沉"  # Preserve the released name alongside its stable ID.
        en = "Aircraft " + _name(vanilla_en, sink_kind, source_id, original["displayName"])
        row = copy.deepcopy(original)
        row.update(dataName=identifier, displayName=en,
                   mass_tons=round(original["mass_tons"] * HEAT_SINK_SCALE, 9),
                   heatCapacity_GJ=round(original["heatCapacity_GJ"] * HEAT_SINK_SCALE, 9),
                   crew=0)
        row["requiredProjectName"] = original.get("requiredProjectName") or "CO_Project_FighterT1"
        desc_zh = ("舰载机专用储热组件，在散热器收起或热负荷暂时超过散热能力时吸收余热。"
                   "占用一个设施槽；储热容量耗尽后仍需展开散热器散热，不能代替持续冷却。")
        desc_en = ("An aircraft heat reserve that absorbs excess heat when radiators are retracted or temporarily overloaded. "
                   "Occupies one utility slot. Once its capacity is exhausted, radiators must reject the accumulated heat; a heat sink cannot replace sustained cooling.")
        if source_id.startswith("Heavy"):
            desc_zh += "重型版本以双倍质量提供同材料标准版的双倍储热容量。"
            desc_en += " The heavy version provides twice the standard material's capacity at twice its mass."
        register(sink_kind, row, zh, en, "Aircraft heat reserve unlocked by its existing technology",
                 requirements, {"mass_tons": "2% of native mass; heavy variants retain their mass/capacity tradeoff.",
                                "heatCapacity_GJ": "2% of native capacity; native heat capacity per tonne preserved."},
                 (desc_zh, desc_en))
        sink_ids.append(identifier)
        evidence.append({"id": identifier, "sourceId": source_id, "templateType": sink_kind,
                         "requiredProjectName": row["requiredProjectName"],
                         "aircraftHullProject": "CO_Project_FighterT1",
                         "legacyPerformancePreserved": source_id == "WaterHeatSink",
                         "massScale": HEAT_SINK_SCALE, "capacityScale": HEAT_SINK_SCALE,
                         "rule": "All active human light/heavy variants; preserve native heat capacity per tonne."})
    return {"batteryIds": battery_ids, "sinkIds": sink_ids, "evidence": evidence}
