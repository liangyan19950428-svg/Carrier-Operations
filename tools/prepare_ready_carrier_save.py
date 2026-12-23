"""Shorten one existing paid carrier queue in a separate test-save copy.

Never creates native state objects, design templates, aircraft inventory or
construction permits. The next native daily update completes the existing queue.
The source archive and game directories are read only.
"""
import argparse
import copy
import gzip
import json
import math
from pathlib import Path

from prepare_test_save import PROJECT, PREFIX, digest, entries, read_json, reference_audit


FIRE_MODES = {name: i for i, name in enumerate(
    ("Idle", "Focus", "Offense", "Defense", "Guardian", "Salvo", "Bracket"))}
SHIP_ROLES = {name: i for i, name in enumerate((
    "NoRole", "TroopCarrier", "ArmyCarrier", "Explorer", "InnerSystemColonyShip",
    "OuterSystemColonyShip", "EarthSurveillance", "CouncilorTransport", "LS_Penetrator",
    "LM_Protector", "LM_Interdictor", "LL_Intruder", "LL_Bomber", "MS_Strike",
    "MM_SpaceSuperiority", "ML_Standoff", "SS_Interceptor", "SM_Patrol", "SL_Defender"))}
SPACE_RESOURCES = {"Water", "Volatiles", "Metals", "NobleMetals", "Fissiles", "Antimatter", "Exotics"}


def require(condition, message):
    if not condition:
        raise ValueError(message)


def finite_positive(value):
    return isinstance(value, (int, float)) and math.isfinite(value) and value > 0


def snapshot_payload(design):
    """Mirror AircraftDesignLibrary.Snapshot's primitive payload, without DLL use."""
    payload = {"schemaVersion": 1, "nativeDesignId": design["dataName"]}
    for key in ("hullName", "driveName", "powerPlantName", "radiatorName", "propellantTanks", "hullAppearanceIndex"):
        payload[key] = design[key]
    payload["role"] = SHIP_ROLES[design["role"]]
    for facing in ("noseArmor", "lateralArmor", "tailArmor"):
        payload[facing] = {"material": design[facing]["materialName"], "layers": design[facing]["armorValue"]}
    for dest, src in (("utilities", "moduleTemplateEntries"), ("noseWeapons", "noseWeaponTemplateEntries"),
                      ("hullWeapons", "hullWeaponTemplateEntries")):
        payload[dest] = [{"name": value["moduleName"], "slot": value["slot"]} for value in design[src]]
    payload["fireModes"] = [{"slot": value["slot"], "mode": FIRE_MODES[value["fireMode"]]}
                            for value in design["fireModeTemplateEntries"]]
    return payload


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--source", type=Path, default=Path.home() / "Documents/My Games/TerraInvicta/Saves/Destroysave02058_2045-7-8.gz")
    parser.add_argument("--output", type=Path, default=PROJECT / "work/test-setup/CO_TEST_CARRIER_READY_2045-07-08.gz")
    args = parser.parse_args()
    source, output = args.source.resolve(), args.output.resolve()
    allowed = (PROJECT / "work/test-setup").resolve()
    require(output.parent == allowed and output.suffix.lower() == ".gz" and source != output,
            "Output must be a new .gz directly inside the project's work/test-setup directory.")
    report_path, readme_path = output.with_suffix(".report.json"), output.with_suffix(".README.txt")
    require(not any(path.exists() for path in (output, report_path, readme_path)),
            "Generated output exists; refusing to overwrite it.")
    source_hash = digest(source)
    original = read_json(source)
    before_refs, before_events = reference_audit(original)
    document = copy.deepcopy(original)
    require("CarrierOperationsInventory" in document, "The save has no carrier inventory extension.")
    envelope = document["CarrierOperationsInventory"]
    require(set(envelope) == {"schema", "payload"} and envelope["schema"] == 1, "Unknown carrier envelope schema.")
    inventory = envelope["payload"]
    require(set(inventory) == {"schemaVersion", "blueprints", "carriers", "waves", "serviceJobs"}
            and inventory["schemaVersion"] == 1, "Unknown inventory schema.")
    require(not inventory["carriers"] and not inventory["waves"] and not inventory["serviceJobs"],
            "This recipe expects the first carrier still under construction, without active inventory work.")
    players = [row["Value"] for row in entries(document, "TIPlayerState") if not row["Value"]["isAI"]]
    require(len(players) == 1, "Exactly one native human player is required.")
    faction_id = players[0]["faction"]["value"]
    faction_rows = entries(document, "TIFactionState")
    faction_index = next(i for i, row in enumerate(faction_rows) if row["Key"]["value"] == faction_id)
    faction = faction_rows[faction_index]["Value"]
    designs = {design["dataName"]: design for design in faction["shipDesigns"]}
    require(len(designs) == len(faction["shipDesigns"]), "Duplicate native design identity.")
    candidates = []
    for queue_index, queue in enumerate(faction["nShipyardQueues"]):
        for item_index, item in enumerate(queue["Value"]):
            design = designs.get(item["shipDesignTemplateName"])
            if design and design["hullName"] == "CO_Supercarrier":
                candidates.append((queue_index, item_index, queue, item, design))
    require(len(candidates) == 1, "Expected exactly one queued carrier; refusing ambiguous selection.")
    queue_index, item_index, queue, item, design = candidates[0]
    require(item_index == 0, "The carrier must already be at the head of its native queue.")
    require(item["costPaid"] is True and item["isRefit"] is False and item["startDate"] is not None,
            "Only an already-paid, started new construction may be accelerated.")
    require(item["originalSpaceShipState"] is None and item["originalShipDesign"] is None,
            "Refit data is unexpected in the new-construction queue.")
    require(item["shipyard"] == queue["Key"], "Queue shipyard identity mismatch.")
    require(finite_positive(item["daysToCompletion"]) and item["daysToCompletion"] > 1,
            "The source must have more than one day of work remaining.")
    records = [entry for entry in inventory["blueprints"] if entry["designId"] == design["dataName"]]
    require(len(records) == 1 and records[0]["factionId"] == str(faction_id), "Missing or mismatched immutable carrier binding.")
    blueprint = records[0]
    require(len(blueprint["hangars"]) == 4 and {x["tier"] for x in blueprint["hangars"]} == {1, 2, 3, 4},
            "Expected one compatible hangar pair for each of T1-T4.")
    installed_modules = {entry["slot"]: entry["moduleName"] for entry in design["moduleTemplateEntries"]}
    require(len(installed_modules) == len(design["moduleTemplateEntries"]), "Duplicate carrier module slot.")
    craft_resources, hangar_report, occupied = {}, [], set()
    hulls = {x["dataName"]: x for x in read_json(PROJECT / "content/dev/Templates/TIShipHullTemplate.json")}
    utility_slots = [i for i, slot in enumerate(hulls[design["hullName"]]["shipModuleSlots"])
                     if slot["moduleSlotType"] == "Utility"]
    for hangar in blueprint["hangars"]:
        tier, slot, mate = hangar["tier"], hangar["slot"], hangar["mateSlot"]
        require(slot not in occupied and mate not in occupied and slot != mate, "Overlapping hangar pair.")
        occupied.update((slot, mate))
        require(slot in utility_slots and mate in utility_slots and
                utility_slots.index(slot) // 2 == utility_slots.index(mate) // 2, "Invalid native utility pair.")
        require(installed_modules.get(slot) == "CO_HangarT" + str(tier) and
                installed_modules.get(mate) == "CO_HangarServiceT" + str(tier), "Native hangar layout differs from frozen binding.")
        frozen = hangar["aircraft"]
        craft = designs.get(frozen["nativeDesignId"])
        require(craft is not None and craft["hullName"] == "CO_FighterT" + str(tier)
                and frozen["tier"] == tier and craft["refitIteration"] == frozen["revision"],
                "Frozen aircraft identity/tier/revision differs from the saved native standard.")
        require(frozen["designId"] == faction["templateName"] + "/aircraft/t" + str(tier), "Aircraft owner mismatch.")
        expected = snapshot_payload(craft)
        require(json.loads(frozen["payload"]) == expected, "Aircraft snapshot contents differ from native saved design.")
        require(frozen["payload"] == json.dumps(expected, ensure_ascii=False, separators=(",", ":")),
                "Snapshot serialized representation differs from the runtime primitive format.")
        require(finite_positive(frozen["constructionHours"]) and finite_positive(frozen["wetMassTons"])
                and finite_positive(frozen["propellantMassTons"]), "Invalid frozen aircraft mass/build work.")
        require(frozen["propellantMassTons"] == craft["propellantTanks"] * 5.0, "Aircraft tank mass differs from the installed 5 t rule.")
        for resource, amount in frozen["resources"].items():
            require(resource in SPACE_RESOURCES and isinstance(amount, (int, float)) and math.isfinite(amount) and amount >= 0,
                    "Invalid aircraft resource quote.")
            craft_resources[resource] = craft_resources.get(resource, 0.0) + amount * 4
        hangar_report.append({"tier": tier, "slot": slot, "mateSlot": mate,
                              "nativeDesignId": craft["dataName"], "name": craft["_displayName"],
                              "revision": frozen["revision"], "completionQuantity": 4,
                              "wetMassPerAircraftTons": frozen["wetMassTons"],
                              "constructionHoursPerAircraft": frozen["constructionHours"],
                              "drive": craft["driveName"], "payloadMatchesNativeExactly": True})
    invoice = {}
    for value in item["resourcesCost"]["resourceCosts"]:
        require(isinstance(value["value"], (float, int)) and math.isfinite(value["value"]) and value["value"] >= 0,
                "Invalid native paid resource quote.")
        invoice[value["resource"]] = invoice.get(value["resource"], 0.0) + value["value"]
    require(all(invoice.get(resource, 0.0) + 0.001 >= amount for resource, amount in craft_resources.items()),
            "Native paid invoice does not cover the frozen sixteen-aircraft package.")
    index = {row["Key"]["value"]: row["Value"] for rows in document["gamestates"].values() for row in rows}
    yard = index[queue["Key"]["value"]]
    sector = index[yard["sector"]["value"]]
    hab = index[sector["hab"]["value"]]
    require(yard["constructionCompleted"] and yard["powered"] and not yard["destroyed"] and not yard["decommissioning"],
            "The original yard is not active; changing the clock alone would not complete the carrier.")
    require(sector["faction"]["value"] == faction_id and hab["faction"]["value"] == faction_id,
            "Construction location ownership mismatch.")
    docked = [{"fleetId": x["value"], "factionId": index[x["value"]]["faction"]["value"]}
              for x in hab["dockedFleets"]]
    require(all(x["factionId"] == faction_id for x in docked), "Another faction is docked at the construction site; investigate combat before acceleration.")
    before_days = item["daysToCompletion"]
    item["daysToCompletion"] = 0.5
    modified_path = ["gamestates", PREFIX + "TIFactionState", faction_index, "Value", "nShipyardQueues", queue_index, "Value", item_index, "daysToCompletion"]
    verification = copy.deepcopy(document)
    entries(verification, "TIFactionState")[faction_index]["Value"]["nShipyardQueues"][queue_index]["Value"][item_index]["daysToCompletion"] = before_days
    require(verification == original, "A field other than the single remaining-work scalar changed.")
    after_refs, after_events = reference_audit(document)
    require(before_events == after_events, "Native reference identity, order or location changed.")
    require(document["CarrierOperationsInventory"] == original["CarrierOperationsInventory"], "The immutable inventory extension changed.")
    require(digest(source) == source_hash, "The source archive changed during inspection.")
    encoded = (json.dumps(document, ensure_ascii=False, indent=2, allow_nan=True) + "\n").encode("utf-8-sig")
    require(any('"gameTimeString"' in line for line in encoded.decode("utf-8-sig").splitlines()[:200]),
            "Native preview metadata is not within the first 200 lines.")
    allowed.mkdir(parents=True, exist_ok=True)
    with output.open("xb") as destination:
        with gzip.GzipFile(filename="", mode="wb", fileobj=destination, mtime=0) as archive:
            archive.write(encoded)
    reread = read_json(output)
    require(reread == document and reference_audit(reread)[1] == before_events, "Generated archive round trip failed.")
    require(digest(source) == source_hash, "Source archive changed after output verification.")
    report = {
        "source": str(source), "sourceSha256": source_hash, "sourceUnchanged": True,
        "output": str(output), "outputSha256": digest(output), "outputBytes": output.stat().st_size,
        "changes": [{"path": modified_path, "before": before_days, "after": 0.5}],
        "remainingWorkUnit": "native daysToCompletion; next active-yard daily update subtracts 1 and completes once",
        "otherFieldsIdentical": True, "inventoryExtensionIdentical": True,
        "nativeStateIdsUnchanged": True, "nativeStateObjectsAdded": 0,
        "fullSerializerBefore": before_refs, "fullSerializerAfter": after_refs, "referenceEventsIdentical": True,
        "carrier": {"designId": design["dataName"], "name": design["_displayName"], "hull": design["hullName"],
                    "drive": design["driveName"], "powerPlant": design["powerPlantName"], "radiator": design["radiatorName"],
                    "propellantTanks": design["propellantTanks"], "nativePropellantMassTons": design["propellantTanks"] * 100,
                    "armor": {facing: design[facing] for facing in ("noseArmor", "lateralArmor", "tailArmor")},
                    "utilities": design["moduleTemplateEntries"], "hullWeapons": design["hullWeaponTemplateEntries"],
                    "frozenAircraftPayloadMassTons": sum(x["wetMassPerAircraftTons"] * 4 for x in hangar_report)},
        "hangars": hangar_report, "expectedAircraftOnNativeCompletion": 16,
        "payment": {"costPaid": True, "newConstruction": True, "invoiceUnchanged": invoice,
                    "aircraftPackageResourceSubtotal": craft_resources,
                    "invoiceCoversFrozenAircraftResources": True,
                    "originalTotalQuoteDaysUnchanged": item["resourcesCost"]["completionTime_days"]},
        "yard": {"moduleId": yard["ID"]["value"], "moduleTemplate": yard["templateName"], "habId": hab["ID"]["value"],
                 "habName": hab["displayName"], "habType": hab["habType"], "body": index[hab["barycenter"]["value"]]["templateName"],
                 "moduleActiveConditionsMet": True, "savedHabInCombatFlagPreserved": hab["inCombat"], "dockedFleets": docked},
        "completionEvidence": [
            "TIFactionState.Init: paid queue emits update, does not reset remaining work.",
            "TIFactionState.ShipConstructionQueueDailyUpdate: paid active head loses 1 day then CompleteShipConstruction.",
            "CarrierPaidConstructionContext: paid, not refit, days <= 0, matching frozen blueprint allows permit.",
            "TIHabState completion captures new ship; TISpaceFleetState.CreateAtRunTime establishes ownership.",
            "CarrierInventory.CompletePaidConstruction: four slots per bound hangar, then mass/propulsion/MC refresh."],
        "limitations": ["Static source/schema verification only; modified archive not yet loaded in the game.",
                        "The carrier appears after the next native daily construction update, not immediately at load.",
                        "The existing station inCombat=true flag is retained; active-yard logic does not test this flag.",
                        "No queue position, resources, clock, combat state, native designs or inventory snapshots were modified."],
    }
    with report_path.open("x", encoding="utf-8") as stream:
        json.dump(report, stream, ensure_ascii=False, indent=2, allow_nan=False)
        stream.write("\n")
    instructions = """母舰即将完工测试副本 / Carrier completion test copy

来源：Destroysave02058_2045-7-8.gz；原档未修改。
唯一改动：近地船厂空间站（115088）Spaceworks（115101）队首 Biter 母舰
剩余建造时间由 674.0592 天改为 0.5 天。

载入本副本后取消暂停，等待下一次原生日建造结算，预计不超过一个游戏日。
母舰完工后由游戏创建舰船和舰队，模组依据原先已付款、已保存的绑定生成：
T1、T2、T3、T4 各4架，共16架。原生载机设计与快照逐字段且序列化字符串一致。
不需要重新付款、重新排队或重新保存飞机图纸。完成前不要取消这条建造队列。

保留母舰名称 Biter、Advanced Orion x1、Hybrid Confinement Fusion Reactor I、
Dusty Plasma 散热器、50个原版100吨油箱、三面各1层Adamantane装甲。
原先机库、服务模块、航空指挥舰桥、重型反物质点防御及其载机配置均保持原样。
近地站原存档inCombat=true标记也未改动；现有停靠舰队均属于玩家。

本工具没有直接创建船、舰队、机库库存或FullSerializer引用，没有修改已付价格、
船厂位置、其他建造队列、游戏时间、资源及模组库存扩展。
已通过压缩往返、单字段差异、对象ID与$id/$ref顺序校验；尚待实机完工验证。
"""
    with readme_path.open("x", encoding="utf-8") as stream:
        stream.write(instructions)
    print(json.dumps({"output": str(output), "report": str(report_path), "sha256": report["outputSha256"],
                      "changedFieldCount": 1, "beforeDays": before_days, "afterDays": 0.5,
                      "expectedAircraft": 16, "referenceAudit": after_refs, "sourceUnchanged": True}, ensure_ascii=True))


if __name__ == "__main__":
    main()
