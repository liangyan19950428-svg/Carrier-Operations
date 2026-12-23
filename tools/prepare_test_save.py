"""Prepare a separate carrier test campaign without creating native state objects.

Reads the user's original .gz only. Output is restricted to this project's
work/test-setup directory and existing output files are never overwritten.
Does not load a game assembly, install a mod, or launch Terra Invicta.
"""
import argparse
import copy
import gzip
import hashlib
import json
import math
from pathlib import Path


PROJECT = Path(__file__).resolve().parents[1]
PREFIX = "PavonisInteractive.TerraInvicta."
PART_FIELDS = {
    "hullName", "driveName", "powerPlantName", "radiatorName",
    "materialName", "moduleName", "moduleTemplateName",
    "defenseWeaponTemplateName", "defenseWeaponTemplateName_gun",
    "defenseWeaponTemplateName_plasma",
}
RESOURCE_FLOORS = {
    "Money": 1000000.0, "Boost": 100000.0, "Water": 100000.0,
    "Volatiles": 100000.0, "Metals": 100000.0,
    "NobleMetals": 100000.0, "Fissiles": 20000.0,
    "Antimatter": 100.0, "Exotics": 5000.0,
}
CARRIER_PARTS = {
    "CO_Supercarrier", "FirestarFissionLanternx6", "GasCoreFissionReactorVI",
    "LithiumSpray", "AdamantaneArmor", "QuantumBattery", "LithiumHeatSink",
    "PointDefensePhaserTurret",
}


def unique_object(pairs):
    result = {}
    for key, value in pairs:
        if key in result:
            raise ValueError("Duplicate JSON key: " + key)
        result[key] = value
    return result


def reject_constant(value):
    raise ValueError("Invalid JSON constant: " + value)


def native_constant(value):
    # FullSerializer emits these in native trajectory/AI sentinel fields.
    # Preserve existing infinities; never introduce them into edited resources.
    if value in ("Infinity", "-Infinity"):
        return float(value)
    return reject_constant(value)


def read_json(path):
    opener = gzip.open if path.suffix.lower() == ".gz" else open
    with opener(path, "rt", encoding="utf-8-sig") as stream:
        return json.load(stream, object_pairs_hook=unique_object,
                         parse_constant=native_constant if path.suffix.lower() == ".gz" else reject_constant)


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def walk(value, path=()):
    yield path, value
    if isinstance(value, dict):
        for key, child in value.items():
            yield from walk(child, path + (key,))
    elif isinstance(value, list):
        for index, child in enumerate(value):
            yield from walk(child, path + (index,))


def reference_audit(document):
    definitions = set()
    events = []
    references = 0
    for path, value in walk(document):
        if not isinstance(value, dict):
            continue
        if "$id" in value:
            identifier = str(value["$id"])
            if identifier in definitions:
                raise ValueError("Duplicate FullSerializer definition " + identifier)
            definitions.add(identifier)
            events.append(("definition", identifier, path))
        if "$ref" in value:
            identifier = str(value["$ref"])
            if identifier not in definitions:
                raise ValueError("Undefined/forward FullSerializer reference " + identifier)
            references += 1
            events.append(("reference", identifier, path))
    return {"definitions": len(definitions), "references": references}, events


def template_index(folder, tolerate_unrelated_files=False):
    index = {}
    skipped = []
    for path in sorted(folder.glob("*.json")):
        try:
            values = read_json(path)
            if not isinstance(values, list):
                continue
        except ValueError:
            if not tolerate_unrelated_files:
                raise
            # Several native UI/config files contain trailing commas/comments.
            # They are not used to resolve the component/project/state audits.
            skipped.append(path.name)
            continue
        for value in values:
            if isinstance(value, dict) and value.get("dataName"):
                index[value["dataName"]] = value
    return index, skipped


def entries(document, class_name):
    return document["gamestates"][PREFIX + class_name]


def audit_native_dependencies(document, native):
    projects = {x["dataName"] for x in native.values()
                if x.get("dataName", "").startswith("Project_")}
    problems = []
    saved_designs = set()
    component_counts = {}
    for row in entries(document, "TIFactionState"):
        faction = row["Value"]
        for key in ("shipDesigns", "shipRefitDesigns", "obsoleteShipDesigns"):
            for design in faction.get(key) or []:
                if isinstance(design, dict) and "dataName" in design:
                    saved_designs.add(design["dataName"])
        for key in ("finishedProjectNames", "availableProjectNames", "hiddenProjects",
                    "missedProjects", "favoredProjects"):
            for name in faction.get(key) or []:
                if name not in projects:
                    problems.append("Unknown native project: " + name)
    for name in entries(document, "TIGlobalResearchState")[0]["Value"]["finishedTechsNames"]:
        if name not in native:
            problems.append("Unknown native technology: " + name)
    for path, value in walk(document):
        if not path or path[-1] not in PART_FIELDS or not isinstance(value, str) or not value:
            continue
        component_counts.setdefault(path[-1], set()).add(value)
        if value not in native:
            problems.append("Unknown native part: " + value)
    state_counts = {}
    for class_name in ("TINationState", "TIRegionState", "TIHabModuleState",
                       "TISpaceShipState", "TICouncilorState"):
        rows = entries(document, class_name)
        state_counts[class_name] = len(rows)
        for row in rows:
            name = row["Value"].get("templateName")
            if name and name not in native and name not in saved_designs:
                problems.append("Unknown state template: " + name)
    if problems:
        raise ValueError("Native-only input audit failed: " + repr(sorted(set(problems))))
    return {"componentIdCounts": {key: len(values) for key, values in component_counts.items()},
            "stateCounts": state_counts, "savedNativeDesignIds": len(saved_designs),
            "unknownTemplates": [],
            "scope": "All factions' project lists; completed global techs; all serialized ship parts; nations, regions, hab modules, ships and councilors."}


def shipyards(document, faction):
    index = {row["Key"]["value"]: row["Value"]
             for rows in document["gamestates"].values() for row in rows}
    result = []
    for queue in faction["nShipyardQueues"]:
        module = index[queue["Key"]["value"]]
        sector = index[module["sector"]["value"]]
        hab = index[sector["hab"]["value"]]
        body = index[hab["barycenter"]["value"]]
        result.append({
            "moduleId": module["ID"]["value"], "moduleTemplate": module["templateName"],
            "completed": module["constructionCompleted"], "powered": module["powered"],
            "destroyed": module["destroyed"], "decommissioning": module["decommissioning"],
            "queueLength": len(queue["Value"]), "habId": hab["ID"]["value"],
            "habName": hab["displayName"], "habType": hab["habType"], "tier": hab["tier"],
            "body": body["templateName"], "inCombat": hab["inCombat"],
            "factionId": sector["faction"]["value"],
        })
    return result


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--source", type=Path, default=Path.home() / "Documents/My Games/TerraInvicta/Saves/humanfirst_vanilla.gz")
    parser.add_argument("--game-dir", type=Path, default=Path(r"C:\Program Files (x86)\Steam\steamapps\common\Terra Invicta"))
    parser.add_argument("--output", type=Path, default=PROJECT / "work/test-setup/CO_TEST_CARRIER_2045-07-08.gz")
    args = parser.parse_args()
    source, output = args.source.resolve(), args.output.resolve()
    allowed_output = (PROJECT / "work/test-setup").resolve()
    if output.parent != allowed_output or output.suffix.lower() != ".gz" or source == output:
        raise ValueError("Output must be a new .gz directly inside " + str(allowed_output))
    report_path = output.with_suffix(".report.json")
    readme_path = output.with_suffix(".README.txt")
    if any(path.exists() for path in (output, report_path, readme_path)):
        raise FileExistsError("A generated output already exists; refusing to overwrite it.")
    before_hash = digest(source)
    original = read_json(source)
    document = copy.deepcopy(original)
    before_refs, before_events = reference_audit(original)
    templates_folder = args.game_dir / "TerraInvicta_Data/StreamingAssets/Templates"
    native, skipped = template_index(templates_folder, True)
    co, _ = template_index(PROJECT / "content/dev/Templates")
    dependency_report = audit_native_dependencies(original, native)
    players = [x["Value"] for x in entries(document, "TIPlayerState") if not x["Value"]["isAI"]]
    if len(players) != 1 or players[0]["faction"]["value"] != 4712:
        raise ValueError("Expected the inspected Humanity First test source (faction 4712).")
    faction_id = players[0]["faction"]["value"]
    faction_index = next(i for i, x in enumerate(entries(document, "TIFactionState")) if x["Key"]["value"] == faction_id)
    faction = entries(document, "TIFactionState")[faction_index]["Value"]
    research = entries(document, "TIGlobalResearchState")[0]["Value"]
    metadata = entries(document, "TIMetadataState")[0]["Value"]
    global_values = entries(document, "TIGlobalValuesState")[0]["Value"]
    if metadata["playedWithMods"] or global_values["moddingUsedAnytime"] or metadata["requiredDLC"]:
        raise ValueError("Expected the inspected vanilla source with no required DLC.")
    if global_values["latestSaveVersion"] != "1.0.53b":
        raise ValueError("This test recipe was inspected against save version 1.0.53b.")
    combined = dict(native)
    combined.update(co)
    project_templates = {x["dataName"]: x for path in (templates_folder / "TIProjectTemplate.json", PROJECT / "content/dev/Templates/TIProjectTemplate.json") for x in read_json(path)}
    tech_templates = {x["dataName"]: x for x in read_json(templates_folder / "TITechTemplate.json")}
    requested_parts = set(CARRIER_PARTS)
    examples = read_json(PROJECT / "content/dev/Configuration/aircraft-design-examples.json")
    for design in examples["designs"]:
        for key in ("hullId", "driveId", "powerPlantId", "radiatorId", "armorId"):
            requested_parts.add(design[key])
        for key in ("utilities", "hullWeapons", "noseWeapons"):
            requested_parts.update(design[key])
    requested_projects = {name for name in project_templates if name.startswith("CO_")}
    for name in requested_parts:
        required = combined[name].get("requiredProjectName")
        if required:
            requested_projects.add(required)
    closure, visiting = [], set()

    def require(name):
        if name in closure:
            return
        if name in visiting:
            raise ValueError("Circular research prerequisite: " + name)
        visiting.add(name)
        template = project_templates.get(name, tech_templates.get(name))
        if template is None:
            raise ValueError("Unknown research prerequisite: " + name)
        for prerequisite in template.get("prereqs", []):
            require(prerequisite)
        visiting.remove(name)
        closure.append(name)

    for name in sorted(requested_projects):
        require(name)
    added_projects, added_techs, deferred_techs, unreplayed_effects = [], [], [], []
    active_techs = {x["techTemplateName"]: x for x in research["techProgress"]}
    for name in closure:
        if name in project_templates:
            if name in faction["finishedProjectNames"]:
                continue
            template = project_templates[name]
            if template.get("oneTimeGlobally") or template.get("repeatable") or template.get("effects") or template.get("resourcesGranted") or template.get("orgGranted"):
                raise ValueError("Refusing to fake side-effectful project completion: " + name)
            if any(x.get("projectTemplateName") == name for x in faction["currentProjectProgress"]):
                raise ValueError("Requested project is actively researched: " + name)
            faction["finishedProjectNames"].append(name)
            added_projects.append(name)
        elif name not in research["finishedTechsNames"]:
            template = tech_templates[name]
            if name in active_techs:
                if name != "TitanicSpacecraft":
                    raise ValueError("Unexpected active prerequisite: " + name)
                progress = active_techs[name]
                before = progress["accumulatedResearch"]
                progress["accumulatedResearch"] = max(before, float(template["researchCost"]))
                deferred_techs.append({"name": name, "before": before, "after": progress["accumulatedResearch"], "note": "Not added to finishedTechsNames; native next research update completes it once."})
            else:
                research["finishedTechsNames"].append(name)
                added_techs.append(name)
                if template.get("effects"):
                    unreplayed_effects.append({"name": name, "effects": template["effects"]})
    removed_lists = {}
    for key in ("availableProjectNames", "missedProjects", "hiddenProjects", "favoredProjects"):
        before = faction[key]
        removed = [name for name in before if name in added_projects]
        if removed:
            faction[key] = [name for name in before if name not in added_projects]
            removed_lists[key] = removed
    resource_changes = {}
    for key, floor in RESOURCE_FLOORS.items():
        before = faction["resources"][key]
        if not isinstance(before, (float, int)) or not math.isfinite(before) or before < 0:
            raise ValueError("Invalid source resource " + key)
        after = max(before, floor)
        faction["resources"][key] = after
        if after != before:
            resource_changes[key] = {"before": before, "after": after}
    metadata["playedWithMods"] = True
    # Native metadata Init_4 rewrites playedWithMods from this persisted flag;
    # moddingActive itself is refreshed from the current profile at load.
    global_values["moddingUsedAnytime"] = True
    after_refs, after_events = reference_audit(document)
    if before_events != after_events:
        raise ValueError("FullSerializer definition/reference sequence or location changed.")
    # Restore only the explicit fields in a verification copy; everything else
    # must still compare equal to the original tree, including all native IDs.
    verification = copy.deepcopy(document)
    check_faction = entries(verification, "TIFactionState")[faction_index]["Value"]
    original_faction = entries(original, "TIFactionState")[faction_index]["Value"]
    for key in ("finishedProjectNames", "availableProjectNames", "missedProjects", "hiddenProjects", "favoredProjects", "resources"):
        check_faction[key] = copy.deepcopy(original_faction[key])
    check_research = entries(verification, "TIGlobalResearchState")[0]["Value"]
    original_research = entries(original, "TIGlobalResearchState")[0]["Value"]
    check_research["finishedTechsNames"] = copy.deepcopy(original_research["finishedTechsNames"])
    for i, entry in enumerate(check_research["techProgress"]):
        if entry["techTemplateName"] == "TitanicSpacecraft":
            entry["accumulatedResearch"] = original_research["techProgress"][i]["accumulatedResearch"]
    entries(verification, "TIMetadataState")[0]["Value"]["playedWithMods"] = entries(original, "TIMetadataState")[0]["Value"]["playedWithMods"]
    entries(verification, "TIGlobalValuesState")[0]["Value"]["moddingUsedAnytime"] = entries(original, "TIGlobalValuesState")[0]["Value"]["moddingUsedAnytime"]
    if verification != original:
        raise ValueError("Unexpected modification outside the approved scalar/list fields.")
    yards = shipyards(document, faction)
    suitable_yards = [x for x in yards if x["moduleTemplate"] == "Spaceworks" and x["completed"] and x["powered"] and not x["destroyed"] and not x["decommissioning"] and not x["inCombat"] and not x["queueLength"]]
    if not suitable_yards:
        raise ValueError("No existing active, empty Spaceworks found.")
    encoded = (json.dumps(document, ensure_ascii=False, indent=2, allow_nan=True) + "\n").encode("utf-8-sig")
    # Preserve a readable, multiline header for the native save-list preview.
    if not any('"gameTimeString"' in line for line in encoded.decode("utf-8-sig").splitlines()[:200]):
        raise ValueError("Metadata fell outside native preview's initial 200 lines.")
    if digest(source) != before_hash:
        raise ValueError("Source changed during preparation; refusing to write output.")
    allowed_output.mkdir(parents=True, exist_ok=True)
    with output.open("xb") as destination:
        with gzip.GzipFile(filename="", mode="wb", fileobj=destination, mtime=0) as compressed:
            compressed.write(encoded)
    roundtrip = read_json(output)
    if roundtrip != document or reference_audit(roundtrip)[1] != before_events:
        raise ValueError("Generated archive round-trip validation failed.")
    if digest(source) != before_hash:
        raise ValueError("Source changed during verification.")
    report = {
        "source": str(source), "sourceSha256": before_hash, "sourceUnchanged": True,
        "output": str(output), "outputSha256": digest(output), "saveVersion": "1.0.53b",
        "playerFactionId": faction_id, "playerFaction": "DestroyCouncil", "date": metadata["gameTimeString"],
        "nativeDependencies": dependency_report, "unrelatedNativeJsonFilesSkipped": skipped,
        "projectsAdded": added_projects, "globalTechsAdded": added_techs,
        "activeTechProgressChanges": deferred_techs, "projectListRemovals": removed_lists,
        "resources": resource_changes, "effectsNotReplayed": unreplayed_effects,
        "metadataChanges": {"playedWithMods": {"before": False, "after": True},
                            "moddingUsedAnytime": {"before": False, "after": True}},
        "fullSerializerBefore": before_refs, "fullSerializerAfter": after_refs,
        "referenceEventsIdentical": True, "otherNativeFieldsIdentical": True,
        "preservedNativeInfinityFields": ["/".join(map(str, path)) for path, value in walk(original) if isinstance(value, float) and math.isinf(value)],
        "nativeStateObjectsAdded": 0, "nativeDesignsAdded": 0, "carrierInventoryAdded": False,
        "existingShipyards": yards, "recommendedEmptySpaceworks": suitable_yards,
        "carrierStarterParts": sorted(CARRIER_PARTS),
        "notVerified": ["Loading the generated archive in the running game", "Native designer/model/UI and construction runtime", "Combat and maintenance runtime"],
    }
    with report_path.open("x", encoding="utf-8") as stream:
        json.dump(report, stream, ensure_ascii=False, indent=2)
        stream.write("\n")
    instructions = """Carrier Operations isolated test save / 母舰独立测试存档

Original: humanfirst_vanilla.gz (1.0.53b, Humanity First, 2045-07-08).
The original was not changed. This generated copy is not yet game-load tested.
No native fleet, ship, design, station, object ID or CarrierOperationsInventory
was inserted. Create T1-T4 standards with the designer's Load baseline button,
then create the carrier and bind hangars through the actual UI before building.

All 11 CO projects and the baseline component prerequisites are unlocked.
TitanicSpacecraft's already-active global slot is at its 60,000 RP cost; the next
native research update finishes it once. It is not also in finishedTechsNames.
Accelerando was added only for test unlocking; its economy effect was not replayed.
Native mission control, time, fleets, combat flags and building queues are intact.

Recommended empty yards: Ceres / Haguro基地 (hab 19258, Spaceworks 19274),
Blackburn基地 (hab 24807, Spaceworks 24820 and 24821), or Tirich Mir基地
(hab 24834, Spaceworks 24847 and 24848). All are existing powered, complete T3
Spaceworks. Native surface launch checks still apply to the design's acceleration
and delta-v. Firestar Fission Lantern x6 / Gas Core Fission Reactor VI /
Lithium Spray / Adamantane are already researched; this is a local test drive,
not a final long-range expedition design. Use the native design stats to verify
surface launch eligibility. Mercury's orbital yard (hab 125396) is another option
after its existing queues finish. The Earth yard currently has inCombat=true;
this recipe deliberately does not alter it.

CO_Supercarrier has 480 days base hull construction time. Spaceworks's native
constructionTimeModifier is 0.6; final quote can include other bonuses and the
paid aircraft package. No timer, build progress or queue was accelerated.
The existing empty yards allow independent ships to be built in parallel;
they do not combine their output into one ship.

Use only the carrier test profile when loading this copy. This copy has no
detected custom template dependencies; the player's current Academy/2003 save
does have mod dependencies and must not be loaded with those dependencies disabled.
Do not overwrite the original campaign or use this copy as a normal playthrough.
See the adjacent .report.json for exact edits and structural validation.
"""
    with readme_path.open("x", encoding="utf-8") as stream:
        stream.write(instructions)
    print(json.dumps({"output": str(output), "report": str(report_path), "instructions": str(readme_path), "projectsAdded": len(added_projects), "globalTechsAdded": added_techs, "activeTechProgressChanges": deferred_techs, "referenceAudit": after_refs, "sourceUnchanged": True}, ensure_ascii=True))


if __name__ == "__main__":
    main()
