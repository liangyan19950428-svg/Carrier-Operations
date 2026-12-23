"""Independent native-data, research-graph and power-budget regression checks.

These tests inspect the generated templates and do not import the catalogue's
cooling/compatibility/power formulas as their oracle. No game or mod is started.
"""
from __future__ import annotations

import copy
import json
from pathlib import Path
import struct
import sys
import unittest

ROOT = Path(__file__).resolve().parents[1]
GAME = Path(r"C:\Program Files (x86)\Steam\steamapps\common\Terra Invicta")
sys.path.insert(0, str(ROOT / "tools"))
from aircraft_powertrain_catalog import generate_powertrain

LEGACY = {
    "VentureLiquidRocketx1": ("CO_FighterVentureDrivex1", 1, 3247860.0, 4.9, 200),
    "SuperKronosLiquidRocketx1": ("CO_FighterSuperKronosDrivex1", 2, 2500000.0, 5.0, 400),
    "MinimagOrionx1": ("CO_FighterMinimagDrivex1", 3, 321000.0, 3.0, 750),
    "AdvancedMinimagOrionx1": ("CO_FighterAdvancedMinimagDrivex1", 4, 935000.0, 3.0, 1000),
}
FORBIDDEN_PROJECTS = {"Project_GasCoreFissionReactor" + s for s in ("IV", "V", "VI")}


def f32(value):
    return struct.unpack("f", struct.pack("f", value))[0]


def native_open(row):
    if row["cooling"] == "Open":
        return True
    if row["cooling"] == "Closed":
        return False
    if row["driveClassification"] in ("Fission_Pulse", "Fusion_Pulse"):
        return True
    return f32(f32(row["thrust_N"]) / f32(f32(row["EV_kps"]) * 1000)) >= 3


def native_power(row):
    if row["driveClassification"] in ("Chemical", "Fission_Pulse", "NuclearSaltWater", "Fusion_Pulse"):
        return 0.0
    return row["thrust_N"] * row["EV_kps"] * 0.5 / 1_000_000 / row["efficiency"]


def native_compatible_with_systems(drive, plant):
    need, actual = drive["requiredPowerPlant"], plant["powerPlantClass"]
    matching = need == "Any_General" or need == actual
    matching |= actual == "Molten_Salt_Core_Fission" and need in ("Solid_Core_Fission", "Liquid_Core_Fission")
    return matching and plant["maxOutput_GW"] >= native_power(drive) + 0.01


class AircraftPowertrainCatalogTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        assets = GAME / "TerraInvicta_Data/StreamingAssets"
        cls.vanilla = {}
        for kind in ("TIDriveTemplate", "TIPowerPlantTemplate", "TIProjectTemplate", "TITechTemplate"):
            cls.vanilla[kind] = {r["dataName"]: r for r in json.loads(
                (assets / "Templates" / (kind + ".json")).read_text(encoding="utf-8-sig"))}
        loc = {}
        for language in ("chs", "en"):
            loc[language] = {}
            for kind in ("TIDriveTemplate", "TIPowerPlantTemplate", "TIProjectTemplate"):
                loc[language].update(line.split("=", 1) for line in
                    (assets / "Localization" / language / f"{kind}.{language}").read_text(encoding="utf-8-sig").splitlines()
                    if "=" in line)
        cls.original_input = copy.deepcopy(cls.vanilla)
        cls.parts, cls.project_rows, cls.part_types = {}, {}, {}

        def register(kind, row, zh, en, purpose, requirements, provisional, description):
            if row["dataName"] in cls.parts:
                raise AssertionError("Duplicate generated equipment ID")
            cls.parts[row["dataName"]] = row
            cls.part_types[row["dataName"]] = kind

        def project(identifier, zh, en, cost, prereqs, description, explanation, summary=None):
            if identifier in cls.project_rows:
                raise AssertionError("Duplicate generated engineering ID")
            if summary is not None and (len(summary) != 2 or not all(isinstance(s, str) and s for s in summary)):
                raise AssertionError("Engineering summary requires nonempty Chinese and English text")
            row = copy.deepcopy(cls.vanilla["TIProjectTemplate"]["Project_Titans"])
            row.update(dataName=identifier, friendlyName=en, researchCost=cost, prereqs=prereqs,
                       initialUnlockChance=100, deltaUnlockChance=0, maxUnlockChance=100)
            cls.project_rows[identifier] = row
            return row

        cls.result = generate_powertrain(cls.vanilla, loc["chs"], loc["en"], register, project)
        cls.drives = {key: cls.parts[key] for key in cls.result["driveIds"]}
        cls.plants = {key: cls.parts[key] for key in cls.result["plantIds"]}
        cls.persisted = {}
        cls.player_names = {}
        for kind in ("TIDriveTemplate", "TIPowerPlantTemplate", "TIProjectTemplate"):
            cls.persisted[kind] = {r["dataName"]: r for r in json.loads(
                (ROOT / "content/dev/Templates" / (kind + ".json")).read_text(encoding="utf-8-sig"))}
            # Final presentation applies the reviewed player-facing name after
            # catalogue generation. Keep every physics/research field exact;
            # verify this label against the independent English localization.
            cls.player_names[kind] = dict(line.split("=", 1) for line in
                (ROOT / "content/dev/Localization/en" / (kind + ".en")).read_text(encoding="utf-8-sig").splitlines()
                if "=" in line)
        cls.graph = dict(cls.vanilla["TITechTemplate"])
        cls.graph.update(cls.vanilla["TIProjectTemplate"])
        cls.graph.update(cls.persisted["TIProjectTemplate"])

    def ancestors(self, node, visiting=None):
        visiting = set() if visiting is None else visiting
        self.assertNotIn(node, visiting, "Research cycle: " + node)
        self.assertIn(node, self.graph, "Unknown research prerequisite: " + node)
        result = set()
        for predecessor in self.graph[node].get("prereqs", []):
            result.add(predecessor)
            result |= self.ancestors(predecessor, visiting | {node})
        return result

    def test_roster_uses_native_cooling_and_excludes_terawatt_project_branch(self):
        sources = {key for key, row in self.vanilla["TIDriveTemplate"].items()
                   if row["thrusters"] == 1 and not row.get("disable") and native_open(row)}
        self.assertEqual(len(sources), 40)
        excluded = {key for key in sources if FORBIDDEN_PROJECTS &
                    self.ancestors(self.vanilla["TIDriveTemplate"][key]["requiredProjectName"])}
        self.assertEqual(excluded, {"FlareDrivex1", "FirestarFissionLanternx1"})
        self.assertEqual(set(self.result["evidence"]["sourceToDriveId"]), sources - excluded)
        self.assertEqual(len(self.drives), 38)
        self.assertTrue(all(d["thrusters"] == 1 and native_open(d) for d in self.drives.values()))

    def test_no_vanilla_data_is_mutated_or_shadowed(self):
        self.assertEqual(self.original_input, self.vanilla)
        for key, row in self.parts.items():
            self.assertTrue(key.startswith("CO_"))
            self.assertNotIn(key, self.vanilla[self.part_types[key]])
            self.assertFalse(row.get("disable"))
            known_keys = {k for old in self.vanilla[self.part_types[key]].values() for k in old}
            self.assertLessEqual(set(row), known_keys)

    def test_saved_design_drive_parameters_and_tier_gates_survive(self):
        unchanged = ("EV_kps", "specificPower_kgMW", "efficiency", "requiredPowerPlant", "thrustCap",
                     "driveClassification", "powerGen", "weightedBuildMaterials", "propellant",
                     "perTankPropellantMaterials", "iconResource")
        for source, (identifier, tier, thrust, mass, rp) in LEGACY.items():
            drive = self.drives[identifier]
            self.assertEqual(drive["thrust_N"], thrust)
            self.assertEqual(drive["flatMass_tons"], mass)
            for field in unchanged:
                self.assertEqual(drive[field], self.vanilla["TIDriveTemplate"][source][field], (identifier, field))
            project = self.project_rows[drive["requiredProjectName"]]
            self.assertIn(f"CO_Project_FighterT{tier}", project["prereqs"])
            self.assertEqual(project["researchCost"], rp)
            self.assertEqual(project["techCategory"], "MilitaryScience")

    def test_new_engines_retain_physics_and_use_five_percent_scale(self):
        for source, identifier in self.result["evidence"]["sourceToDriveId"].items():
            if source in LEGACY:
                continue
            old, new = self.vanilla["TIDriveTemplate"][source], self.drives[identifier]
            self.assertAlmostEqual(new["thrust_N"], old["thrust_N"] / 20, places=4)
            self.assertAlmostEqual(new["flatMass_tons"], max(.5, old["flatMass_tons"] / 20), places=8)
            for field in ("EV_kps", "efficiency", "thrustCap", "specificPower_kgMW", "requiredPowerPlant",
                          "driveClassification", "propellant", "perTankPropellantMaterials", "powerGen"):
                self.assertEqual(new[field], old[field], (identifier, field))
            self.assertEqual(new["cooling"], "Open")
            self.assertNotIn("req power", new)

    def test_power_source_stages_and_original_research_cannot_be_skipped(self):
        evidence = self.result["evidence"]["powerPlants"]
        self.assertEqual(len(evidence), 23)
        early = {p["sourceId"] for p in evidence if p["stage"].startswith("early")}
        self.assertEqual(early, {"FuelCellI", "FuelCellII", "FuelCellIII"} |
                         {"SolidCoreFissionReactor" + s for s in ("VI", "VII", "VIII", "IX", "X")})
        self.assertEqual(sum(p["stage"] == "advancedFission" for p in evidence), 11)
        self.assertEqual(sum(p["stage"] == "antimatter" for p in evidence), 4)
        for p in evidence:
            plant = self.plants[p["id"]]
            old = self.vanilla["TIPowerPlantTemplate"][p["sourceId"]]
            chain = self.ancestors(plant["requiredProjectName"]) | {plant["requiredProjectName"]}
            if old.get("requiredProjectName"):
                self.assertIn(old["requiredProjectName"], chain)
            if p["stage"] in ("advancedFission", "antimatter"):
                self.assertIn("AdvancedFissionSystems", self.project_rows[plant["requiredProjectName"]]["prereqs"])
                self.assertIn("CO_Project_FighterCompactFission", chain)
            self.assertFalse(FORBIDDEN_PROJECTS & chain)
            self.assertEqual(plant["powerPlantClass"], old["powerPlantClass"])
            self.assertEqual(plant["specificPower_tGW"], old["specificPower_tGW"])
            self.assertEqual(plant["efficiency"], old["efficiency"])
            self.assertEqual(plant["crew"], 0)
            expected = .05 if p["stage"] == "earlyFuel" else old["maxOutput_GW"] / 20
            self.assertAlmostEqual(plant["maxOutput_GW"], expected)
        self.assertEqual(self.plants["CO_FighterCompactFission"]["maxOutput_GW"], .075)

    def test_non_general_drive_engineering_guarantees_an_adequate_reactor_path(self):
        for drive in self.drives.values():
            eligible = [plant for plant in self.plants.values() if native_compatible_with_systems(drive, plant)]
            self.assertTrue(eligible, drive["dataName"])
            project = self.project_rows[drive["requiredProjectName"]]
            if drive["requiredPowerPlant"] != "Any_General":
                self.assertTrue(any(p["requiredProjectName"] in project["prereqs"] for p in eligible), drive["dataName"])
            self.assertFalse(FORBIDDEN_PROJECTS & self.ancestors(project["dataName"]))

    def test_power_and_mass_evidence_uses_native_units(self):
        for item in self.result["propulsion"]:
            drive = self.drives[item["id"]]
            self.assertAlmostEqual(item["maxOutputRequiredGW"], native_power(drive))
            native_mass = drive["flatMass_tons"] + drive["thrust_N"] * drive["EV_kps"] * .5 / 1e6 * drive["specificPower_kgMW"]
            self.assertAlmostEqual(item["unboostedDriveMassTons"], native_mass)
            self.assertAlmostEqual(item["maximumWetMassFor20gTons"] * 1000 * 20 * 9.80665,
                                   drive["thrust_N"] * drive["thrustCap"])

    def test_generated_templates_and_engineering_match_persisted_content(self):
        self.assertEqual(len(self.persisted["TIProjectTemplate"]), 86)
        self.assertTrue({"CO_Project_SurfaceAirbaseT" + str(i) for i in (1, 2, 3)} <= set(self.persisted["TIProjectTemplate"]))
        self.assertEqual(len(self.project_rows), 58)  # 38 drive + 20 non-fuel-cell projects.
        for key, row in self.parts.items():
            kind = self.part_types[key]
            expected = dict(row, friendlyName=self.player_names[kind][f"{kind}.displayName.{key}"])
            self.assertEqual(expected, self.persisted[kind][key])
        for key, row in self.project_rows.items():
            expected = dict(row)
            expected["friendlyName"] = self.player_names["TIProjectTemplate"][f"TIProjectTemplate.displayName.{key}"]
            if key in ("CO_Project_FighterOrionDrive", "CO_Project_FighterAdvancedOrionDrive"):
                expected["factionPrereq"] = ["DestroyCouncil"]
                expected["factionAlways"] = "DestroyCouncil"
                expected["prereqs"] = list(dict.fromkeys(row["prereqs"] + ["CO_Project_HymnToCourage"]))
            self.assertEqual(expected, self.persisted["TIProjectTemplate"][key])

    def test_new_project_categories_are_equipment_specific(self):
        legacy_projects = {self.drives[v[0]]["requiredProjectName"] for v in LEGACY.values()} | {"CO_Project_FighterCompactFission"}
        for key, row in self.project_rows.items():
            if key in legacy_projects:
                continue
            drive = any(d["requiredProjectName"] == key for d in self.drives.values())
            self.assertEqual(row["techCategory"], "SpaceScience" if drive else "Energy", key)
            self.assertEqual(row["AI_techRole"], "SpaceDevelopment", key)
            self.assertEqual(row["AI_projectRole"], "Propulsion" if drive else "PowerPlant", key)

    def test_all_aircraft_tiers_receive_new_catalogue_but_not_normal_ship_equipment(self):
        policy = json.loads((ROOT / "content/dev/Configuration/aircraft-equipment.json").read_text(encoding="utf-8"))
        for tier in ("1", "2", "3", "4"):
            allowed = set(policy["allowedPartIdsByTier"][tier])
            self.assertLessEqual(set(self.parts), allowed)
            self.assertFalse(allowed & (set(self.vanilla["TIDriveTemplate"]) | set(self.vanilla["TIPowerPlantTemplate"])))


if __name__ == "__main__":
    unittest.main()
