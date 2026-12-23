using System;
using HarmonyLib;
using PavonisInteractive.TerraInvicta;

namespace CarrierOperations.Runtime.Stations
{
    // Preserve only normal upgrades within this version's paid airport inventory.
    // Replacement, demolition and ownership changes retain permanent invalidation.
    internal sealed class AirportTemplateTransition
    {
        internal string Previous;
        internal bool Preserve;
    }

    [HarmonyPatch(typeof(TIHabModuleState), "SetModuleTemplate")]
    internal static class StationTemplateChanged
    {
        private static void Prefix(TIHabModuleState __instance, string newModuleTemplateName, out AirportTemplateTransition __state)
        {
            TIHabModuleTemplate old = __instance.moduleTemplate;
            __state = new AirportTemplateTransition {
                Previous = old == null ? null : old.dataName,
                Preserve = Main.Active && Persistence.CarrierSaveIntegration.IsCampaignReady &&
                    StationHangars.CanPreserveUpgrade(__instance, old, TemplateManager.Find<TIHabModuleTemplate>(newModuleTemplateName))
            };
        }
        private static void Postfix(TIHabModuleState __instance, AirportTemplateTransition __state)
        {
            string current = __instance.moduleTemplate == null ? null : __instance.moduleTemplate.dataName;
            if (String.Equals(current, __state.Previous, StringComparison.Ordinal)) return;
            if (__state.Preserve) StationHangars.PreserveUpgrade(__instance, __state.Previous);
            else StationHangars.Invalidate(__instance);
        }
    }

    [HarmonyPatch(typeof(TIHabModuleState), "InitiateConstructModule")]
    internal static class StationConstructionReplacesInventory
    {
        private static void Prefix(TIHabModuleState __instance, string moduleTemplateName, out bool __state)
        {
            __state = Main.Active && Persistence.CarrierSaveIntegration.IsCampaignReady &&
                StationHangars.CanPreserveUpgrade(__instance, __instance.moduleTemplate,
                    TemplateManager.Find<TIHabModuleTemplate>(moduleTemplateName));
        }
        private static void Postfix(TIHabModuleState __instance, bool __state)
        { if (!__state) StationHangars.Invalidate(__instance); }
    }

    [HarmonyPatch(typeof(TIHabModuleState), "CompleteConstruction")]
    internal static class StationUpgradeCompleted
    {
        private static void Postfix(TIHabModuleState __instance) { StationHangars.FinishUpgrade(__instance); }
    }

    [HarmonyPatch(typeof(TIHabModuleState), "DestroyModule")]
    internal static class StationDestroyed
    {
        private static void Postfix(TIHabModuleState __instance) { StationHangars.Invalidate(__instance); }
    }

    [HarmonyPatch(typeof(TIHabModuleState), "InitializeEmpty")]
    internal static class StationSlotEmptied
    {
        private static void Postfix(TIHabModuleState __instance) { StationHangars.Invalidate(__instance); }
    }

    [HarmonyPatch(typeof(TIHabModuleState), "CompleteDecommissionModule")]
    internal static class StationDecommissionCompleted
    {
        private static void Postfix(TIHabModuleState __instance)
        { if (__instance.moduleTemplate == null) StationHangars.Invalidate(__instance); }
    }

    [HarmonyPatch(typeof(TISectorState), "SetFaction")]
    internal static class StationSectorOwnershipChanged
    {
        private static void Prefix(TISectorState __instance, out TIFactionState __state) { __state = __instance.faction; }
        private static void Postfix(TISectorState __instance, TIFactionState __state)
        {
            if (__state == __instance.faction || __instance.habModules == null) return;
            foreach (TIHabModuleState module in __instance.AllModules()) StationHangars.Invalidate(module);
        }
    }
}
