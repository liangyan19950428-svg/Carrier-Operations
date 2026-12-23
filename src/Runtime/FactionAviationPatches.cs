using System;
using CarrierOperations.Core;
using HarmonyLib;
using PavonisInteractive.TerraInvicta;

namespace CarrierOperations.Runtime
{
    internal static class FactionAviation
    {
        internal static bool OwnerAllows(TIFactionState faction, TIShipPartTemplate part)
        {
            if (part == null || String.IsNullOrEmpty(part.dataName) ||
                !part.dataName.StartsWith("CO_Fighter", StringComparison.Ordinal)) return true;
            TIProjectTemplate project = part.requiredProject;
            return project == null || FactionAviationRules.OwnerAllowed(
                faction == null ? null : faction.templateName, project.factionPrereq);
        }

        internal static bool Completed(TIFactionState faction, string id)
        {
            if (faction == null) return false;
            TIProjectTemplate project = TemplateManager.Find<TIProjectTemplate>(id);
            return project != null && faction.completedProjects.Contains(project);
        }
    }

    // Native UnlockedShipPart checks only completion, not factionPrereq.
    // Also guard imported/edited saves and captured or foreign design records.
    [HarmonyPatch(typeof(TIFactionState), "UnlockedShipPart")]
    internal static class FactionAircraftPartUnlock
    {
        private static void Postfix(TIFactionState __instance, TIShipPartTemplate part, ref bool __result)
        {
            if (Main.Active && __result) __result = FactionAviation.OwnerAllows(__instance, part);
        }
    }

    [HarmonyPatch(typeof(TISpaceShipTemplate), "get_ValidTemplate")]
    internal static class FactionAircraftPairValidation
    {
        private static void Postfix(TISpaceShipTemplate __instance, ref bool __result)
        {
            if (Main.Active && __result && AircraftIdentity.Tier(__instance.hullTemplate) != 0)
                __result = FactionAviationRules.PowerPairAllowed(__instance.driveName, __instance.powerPlantName);
        }
    }

    [HarmonyPatch(typeof(TISpaceShipTemplate), "spaceResourceConstructionCost")]
    internal static class InitiativeAircraftConstructionCost
    {
        private static void Postfix(TISpaceShipTemplate __instance, TIHabModuleState shipyard,
            ref TIResourcesCost __result)
        {
            if (!Main.Active || __result == null || AircraftIdentity.Tier(__instance.hullTemplate) == 0) return;
            TIFactionState faction = shipyard == null ? __instance.designingFaction : shipyard.ref_faction;
            double factor = FactionAviationRules.ConstructionMultiplier(true,
                faction == null ? null : faction.templateName,
                FactionAviation.Completed(faction, FactionAviationRules.EconomiesProject));
            if (factor == 1.0) return;
            // Never alter the native cached quote. Repeated reads always apply
            // exactly one discount to the original, undiscounted resource list.
            // Frozen inventory quotes inherit this price once; fuel/ammunition
            // replenishment uses CarrierSupply's separate native-cost path.
            TIResourcesCost discounted = new TIResourcesCost(__result);
            foreach (ResourceValue item in __result.resourceCosts)
                if (TIResourcesCost.spaceResources.Contains(item.resource))
                    discounted.AddCost(item.resource, (float)(item.value * (factor - 1.0)), false);
            __result = discounted;
        }
    }
}
