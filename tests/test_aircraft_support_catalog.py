"""Check support-equipment progression against the actual installed vanilla data."""
from __future__ import annotations

import copy
import json
from pathlib import Path
import sys
import unittest

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "tools"))
from aircraft_support_catalog import generate_support

GAME = Path(r"C:\Program Files (x86)\Steam\steamapps\common\Terra Invicta")


class AircraftSupportCatalogTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        directory = GAME / "TerraInvicta_Data/StreamingAssets/Templates"
        cls.vanilla = {}
        for kind in ("TIBatteryTemplate", "TIHeatSinkTemplate", "TIProjectTemplate"):
            cls.vanilla[kind] = {r["dataName"]: r for r in json.loads(
                (directory / f"{kind}.json").read_text(encoding="utf-8-sig"))}
        cls.before = copy.deepcopy(cls.vanilla)
        cls.rows, cls.extra_projects = {}, []

        def register(kind, row, zh, en, purpose, requirements, provisional, description):
            if row["dataName"] in cls.rows:
                raise AssertionError("Duplicate support equipment ID")
            cls.rows[row["dataName"]] = (kind, row, zh, en, requirements, description)

        cls.result = generate_support(cls.vanilla, {}, {}, register, lambda *args: cls.extra_projects.append(args))

    def test_complete_active_human_catalog_only(self):
        self.assertEqual(len(self.result["batteryIds"]), 4)
        self.assertEqual(len(self.result["sinkIds"]), 12)
        self.assertEqual(len(self.rows), 16)
        self.assertFalse(any("Alien" in identifier for identifier in self.rows))
        for excluded in ("LithiumSulfurBattery", "MoltenSaltBattery", "SaltWaterBattery", "ExoticNanowireBattery"):
            self.assertNotIn("CO_Fighter" + excluded, self.rows)

    def test_old_design_references_and_values_survive(self):
        li = self.rows["CO_FighterLithiumIonBattery"][1]
        graphene = self.rows["CO_FighterGrapheneBattery"][1]
        water = self.rows["CO_FighterWaterHeatSink"][1]
        self.assertEqual((li["mass_tons"], li["energyCapacity_GJ"], li["rechargeRate_GJs"]), (2, 2, .001))
        self.assertEqual((graphene["mass_tons"], graphene["energyCapacity_GJ"], graphene["rechargeRate_GJs"]), (2, 4, .0025))
        self.assertEqual((water["mass_tons"], water["heatCapacity_GJ"]), (5, 2))

    def test_progression_is_not_reversed_by_miniaturization(self):
        batteries = [self.rows[identifier][1] for identifier in (
            "CO_FighterLithiumIonBattery", "CO_FighterGrapheneBattery",
            "CO_FighterQuantumBattery", "CO_FighterSuperconductingCoilBattery")]
        for field in ("energyCapacity_GJ", "rechargeRate_GJs"):
            self.assertTrue(all(a[field] < b[field] for a, b in zip(batteries, batteries[1:])))
        for identifier in ("CO_FighterQuantumBattery", "CO_FighterSuperconductingCoilBattery"):
            new = self.rows[identifier][1]
            source = self.vanilla["TIBatteryTemplate"][identifier.removeprefix("CO_Fighter")]
            for field in ("energyCapacity_GJ", "rechargeRate_GJs"):
                self.assertAlmostEqual(new[field] / new["mass_tons"], source[field] / source["mass_tons"], places=8)

    def test_materials_and_heat_capacity_efficiency_preserved(self):
        for record in self.result["evidence"]:
            source = self.vanilla[record["templateType"]][record["sourceId"]]
            new = self.rows[record["id"]][1]
            self.assertEqual(new["weightedBuildMaterials"], source["weightedBuildMaterials"])
            self.assertEqual(new["iconResource"], source["iconResource"])
            if record["templateType"] == "TIHeatSinkTemplate":
                self.assertAlmostEqual(new["heatCapacity_GJ"] / new["mass_tons"],
                                       source["heatCapacity_GJ"] / source["mass_tons"])
                if record["sourceId"].startswith("Heavy"):
                    light = self.rows["CO_Fighter" + record["sourceId"].removeprefix("Heavy")][1]
                    self.assertAlmostEqual(new["mass_tons"], light["mass_tons"] * 2)
                    self.assertAlmostEqual(new["heatCapacity_GJ"], light["heatCapacity_GJ"] * 2)

    def test_existing_research_gates_and_aircraft_restrictions_remain(self):
        self.assertFalse(self.extra_projects)
        for record in self.result["evidence"]:
            kind, row, _, _, requirements, descriptions = self.rows[record["id"]]
            source = self.vanilla[kind][record["sourceId"]]
            expected = source.get("requiredProjectName") or "CO_Project_FighterT1"
            self.assertEqual(row["requiredProjectName"], expected)
            self.assertIn(expected, set(self.vanilla["TIProjectTemplate"]) | {"CO_Project_FighterT1"})
            self.assertIn("aircraft-equipment-excluded-from-normal-ships", requirements)
            self.assertTrue(all(descriptions))
        self.assertEqual(self.vanilla, self.before)


if __name__ == "__main__":
    unittest.main()
