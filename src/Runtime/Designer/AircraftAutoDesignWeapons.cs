using System.Collections.Generic;
using HarmonyLib;
using PavonisInteractive.TerraInvicta;

namespace CarrierOperations.Runtime.Designer
{
    internal static class AircraftAutoDesignWeapons
    {
        internal static IEnumerable<TIShipWeaponTemplate> Filter(TISpaceShipTemplate design,
            IEnumerable<TIShipWeaponTemplate> candidates)
        {
            // Native automatic design scores faction-wide weapon lists without
            // calling ValidPartForDesign. Filter a private copy before scoring;
            // never remove fighter equipment from the faction's shared catalog.
            List<TIShipWeaponTemplate> result = new List<TIShipWeaponTemplate>();
            if (candidates != null)
                foreach (TIShipWeaponTemplate candidate in candidates)
                    if (AircraftEquipment.Allowed(design, candidate)) result.Add(candidate);
            return result;
        }
    }

    [HarmonyPatch(typeof(TIFactionState), "SetShipDesignHullWeapons")]
    internal static class AircraftAutoDesignHullWeaponsPatch
    {
        private static void Prefix(TIFactionState __instance, TISpaceShipTemplate design,
            ref IEnumerable<TIShipWeaponTemplate> choices)
        {
            if (!Main.Active || design == null || design.hullTemplate == null) return;
            choices = AircraftAutoDesignWeapons.Filter(design, choices ?? __instance.allowedHullWeapons);
        }
    }

    [HarmonyPatch(typeof(TIFactionState), "SetShipDesignNoseWeapons")]
    internal static class AircraftAutoDesignNoseWeaponsPatch
    {
        private static void Prefix(TIFactionState __instance, TISpaceShipTemplate design,
            ref IEnumerable<TIShipWeaponTemplate> choices)
        {
            if (!Main.Active || design == null || design.hullTemplate == null) return;
            choices = AircraftAutoDesignWeapons.Filter(design, choices ?? __instance.allowedNoseWeapons);
        }
    }
}
