using System;
using System.Collections.Generic;
using HarmonyLib;
using PavonisInteractive.TerraInvicta;

namespace CarrierOperations.Runtime
{
    internal static class AircraftEquipment
    {
        public static bool Allowed(TISpaceShipTemplate ship, TIShipPartTemplate part)
        {
            if (ship == null || ship.hullTemplate == null || part == null || String.IsNullOrEmpty(part.dataName)) return false;
            int tier = AircraftIdentity.Tier(ship.hullTemplate);
            if (tier != 0)
            {
                // The compact designer groups weapon cells visually. Their
                // aircraft-only equipment policy still permits one-cell mounts
                // only, even if a future config accidentally whitelists a gun
                // intended for multiple hull or nose cells.
                if (part.ref_weapon != null && part.ref_weapon.mount != Mount.OneHull &&
                    part.ref_weapon.mount != Mount.OneNose) return false;
                return Main.Settings.Equipment.Allows(tier, part.dataName) &&
                    FactionAviation.OwnerAllows(ship.designingFaction, part);
            }
            // Dedicated miniaturized components may not become lightweight upgrades on ordinary ships.
            return !part.dataName.StartsWith("CO_Fighter", StringComparison.Ordinal);
        }

        public static bool ValidRawAircraftEntries(TISpaceShipTemplate ship)
        {
            HashSet<int> occupied = new HashSet<int>();
            return EntriesFit(ship, ship.moduleTemplateEntries, ShipModuleSlotType.Utility, occupied) &&
                EntriesFit(ship, ship.hullWeaponTemplateEntries, ShipModuleSlotType.HullHardPoint, occupied) &&
                EntriesFit(ship, ship.noseWeaponTemplateEntries, ShipModuleSlotType.NoseHardPoint, occupied);
        }

        private static bool EntriesFit(TISpaceShipTemplate ship, IEnumerable<ModuleDataTemplateEntry> entries,
            ShipModuleSlotType type, HashSet<int> occupied)
        {
            if (entries == null || ship.hullTemplate.shipModuleSlots == null) return false;
            foreach (ModuleDataTemplateEntry entry in entries)
            {
                if (entry.slot < 0 || entry.slot >= ship.hullTemplate.shipModuleSlots.Count ||
                    !occupied.Add(entry.slot) || String.IsNullOrEmpty(entry.moduleName) ||
                    ship.hullTemplate.shipModuleSlots[entry.slot].moduleSlotType != type)
                    return false;
                TIShipPartTemplate part = TemplateManager.Find<TIShipPartTemplate>(entry.moduleName, allowChild: true);
                if (part == null || !Allowed(ship, part) || !part.allowedSlots.Contains(type)) return false;
                // Aircraft weapons occupy exactly one cell, including adjacent cells.
                if (type != ShipModuleSlotType.Utility && (part.ref_weapon == null ||
                    part.ref_weapon.mount != (type == ShipModuleSlotType.NoseHardPoint ? Mount.OneNose : Mount.OneHull)))
                    return false;
            }
            return true;
        }

        private static bool Dedicated(string name)
        {
            return name != null && name.StartsWith("CO_Fighter", StringComparison.Ordinal);
        }

        public static bool OrdinaryDesignUsesAircraftParts(TISpaceShipTemplate ship)
        {
            if (Dedicated(ship.driveName) || Dedicated(ship.powerPlantName) || Dedicated(ship.radiatorName))
                return true;
            foreach (IEnumerable<ModuleDataTemplateEntry> entries in new[] {
                ship.moduleTemplateEntries, ship.hullWeaponTemplateEntries, ship.noseWeaponTemplateEntries })
            {
                if (entries == null) continue;
                foreach (ModuleDataTemplateEntry entry in entries)
                    if (Dedicated(entry.moduleName)) return true;
            }
            return false;
        }
    }

    [HarmonyPatch(typeof(TISpaceShipTemplate), "ValidPartForDesign")]
    internal static class AircraftPartValidation
    {
        private static void Postfix(TISpaceShipTemplate __instance, TIShipPartTemplate part, ref bool __result)
        {
            if (Main.Active && __result) __result = AircraftEquipment.Allowed(__instance, part);
        }
    }

    [HarmonyPatch(typeof(TISpaceShipTemplate), "ValidAssignedSlotForLocation",
        new Type[] { typeof(TIShipPartTemplate), typeof(int) })]
    internal static class AircraftSlotValidation
    {
        private static void Postfix(TISpaceShipTemplate __instance, TIShipPartTemplate partTemplate, ref bool __result)
        {
            if (Main.Active && __result) __result = AircraftEquipment.Allowed(__instance, partTemplate);
        }
    }

    [HarmonyPatch(typeof(TISpaceShipTemplate), "get_ValidTemplate")]
    internal static class AircraftWholeDesignValidation
    {
        private static void Postfix(TISpaceShipTemplate __instance, ref bool __result)
        {
            if (!Main.Active || !__result) return;
            if (AircraftIdentity.Tier(__instance.hullTemplate) == 0)
            {
                if (AircraftEquipment.OrdinaryDesignUsesAircraftParts(__instance)) __result = false;
                return;
            }
            // Validate serialized indices before vanilla getters dereference their slots.
            if (!AircraftEquipment.ValidRawAircraftEntries(__instance)) { __result = false; return; }
            float maxDepth;
            if (__instance.noseArmor.armorValue < 0 || __instance.lateralArmor.armorValue < 0 ||
                __instance.tailArmor.armorValue < 0 ||
                __instance.noseArmor.armorValue > __instance.GetMaxAllowedArmorBySlot(ShipModuleSlotType.NoseArmor, out maxDepth) ||
                __instance.lateralArmor.armorValue > __instance.GetMaxAllowedArmorBySlot(ShipModuleSlotType.LateralArmor, out maxDepth) ||
                __instance.tailArmor.armorValue > __instance.GetMaxAllowedArmorBySlot(ShipModuleSlotType.TailArmor, out maxDepth))
            { __result = false; return; }
            // Imported/AI-created designs can bypass drag-and-drop checks.
            foreach (TIShipPartTemplate part in __instance.partTemplates)
            {
                if (part == __instance.hullTemplate) continue;
                if (!AircraftEquipment.Allowed(__instance, part)) { __result = false; return; }
            }
            // The vanilla partTemplates aggregation does not enumerate batteries.
            foreach (TIShipPartTemplate battery in __instance.batteryTemplates)
                if (!AircraftEquipment.Allowed(__instance, battery)) { __result = false; return; }
        }
    }

    internal static class AircraftArmorBudgets
    {
        internal static float Depth(TIShipHullTemplate hull, ShipModuleSlotType slot)
        {
            int tier = AircraftIdentity.Tier(hull);
            // Preserve early-aircraft thickness allowances when their dimensions
            // shrink. T3/T4 use an explicit 20/8/4 Adamantane reference budget;
            // native armor thickness conversion still determines other materials.
            if (tier == 1 || tier == 2)
            {
                float formerLength = tier == 1 ? 28f : 30f;
                if (slot == ShipModuleSlotType.NoseArmor) return formerLength * 0.018f;
                if (slot == ShipModuleSlotType.LateralArmor) return 8f * 0.06f;
                return formerLength * 0.006f;
            }
            TIShipArmorTemplate reference = TemplateManager.Find<TIShipArmorTemplate>("AdamantaneArmor");
            if (reference == null || reference.plate_thickness_m <= 0f)
                throw new InvalidOperationException("Missing Adamantane armor reference for aircraft limits.");
            int points = slot == ShipModuleSlotType.NoseArmor ? 20 :
                (slot == ShipModuleSlotType.LateralArmor ? 8 : 4);
            // Vanilla converts floats to decimal and truncates. This tiny margin
            // avoids losing one plate solely to floating-point rounding.
            return reference.plate_thickness_m * (points + 0.0001f);
        }
    }

    [HarmonyPatch(typeof(TIShipHullTemplate), "get_maxNoseArmorDepth_m")]
    internal static class AircraftNoseArmor
    {
        private static void Postfix(TIShipHullTemplate __instance, ref float __result)
        {
            if (Main.Active && AircraftIdentity.Tier(__instance) != 0)
                __result = AircraftArmorBudgets.Depth(__instance, ShipModuleSlotType.NoseArmor);
        }
    }

    [HarmonyPatch(typeof(TIShipHullTemplate), "get_maxLateralArmorDepth_m")]
    internal static class AircraftLateralArmor
    {
        private static void Postfix(TIShipHullTemplate __instance, ref float __result)
        {
            if (Main.Active && AircraftIdentity.Tier(__instance) != 0)
                __result = AircraftArmorBudgets.Depth(__instance, ShipModuleSlotType.LateralArmor);
        }
    }

    [HarmonyPatch(typeof(TIShipHullTemplate), "get_maxTailArmorDepth_m")]
    internal static class AircraftTailArmor
    {
        private static void Postfix(TIShipHullTemplate __instance, ref float __result)
        {
            if (Main.Active && AircraftIdentity.Tier(__instance) != 0)
                __result = AircraftArmorBudgets.Depth(__instance, ShipModuleSlotType.TailArmor);
        }
    }
}
