using System;
using System.Linq;
using CarrierOperations.Runtime.Hangars;
using HarmonyLib;
using PavonisInteractive.TerraInvicta;
using PavonisInteractive.TerraInvicta.Actions;

namespace CarrierOperations.Runtime.Inventory
{
    internal static class InventoryDesignValidation
    {
        internal static bool CanBind(TISpaceShipTemplate design, TIFactionState faction, out string reason, bool strict = false)
        {
            reason = null;
            if (!CarrierInventory.HasHangars(design)) return true;
            if (!strict) return Designer.DesignerEvaluationCache.Quote(design, faction, out reason) != null;
            try
            {
                CarrierBlueprint quote = CarrierInventory.QuoteBlueprint(design, faction);
                CarrierInventory.Validate(new InventoryDocument {
                    schemaVersion = 1,
                    blueprints = new System.Collections.Generic.List<CarrierBlueprint> { quote }
                });
                return true;
            }
            catch (Exception error) { reason = error.Message; return false; }
        }
    }

    [HarmonyPatch(typeof(FleetsScreenController), "get_CanSaveCurrentDesign")]
    internal static class CarrierCanSaveDesign
    {
        private static void Postfix(FleetsScreenController __instance, ref bool __result)
        {
            if (!Main.Active || !__result) return;
            string reason;
            __result = InventoryDesignValidation.CanBind(__instance.newShipTemplate, __instance.activePlayer, out reason);
        }
    }

    [HarmonyPatch(typeof(FleetsScreenController), "OnSaveDesignClicked")]
    internal static class CarrierSaveExplanation
    {
        private static bool Prefix(FleetsScreenController __instance)
        {
            if (!Main.Active) return true;
            string reason;
            if (InventoryDesignValidation.CanBind(__instance.newShipTemplate, __instance.activePlayer, out reason, true)) return true;
            HangarDesigner.Notice(__instance, reason);
            return false;
        }
    }

    [HarmonyPatch(typeof(SaveShipDesignAction), "Execute")]
    internal static class CarrierValidateBeforeCaching
    {
        private static bool Prefix(SaveShipDesignAction __instance)
        {
            if (!Main.Active) return true;
            string reason;
            if (InventoryDesignValidation.CanBind(__instance.shipDesign,
                __instance.factionID.GetState<TIFactionState>(), out reason, true)) return true;
            Main.Log("Carrier blueprint save rejected: " + reason);
            return false;
        }
    }

    [HarmonyPatch(typeof(TIFactionState), "SaveShipDesign")]
    internal static class CarrierFreezePublishedLoadout
    {
        private static bool Prefix(TIFactionState __instance, TISpaceShipTemplate shipDesign, out CarrierBlueprint __state)
        {
            __state = null;
            if (!Main.Active || !CarrierInventory.HasHangars(shipDesign)) return true;
            try
            {
                // Native designs referenced by existing ships must never change under them.
                if (__instance.shipDesigns.Any(item => item.dataName == shipDesign.dataName) ||
                    TemplateManager.Find<TISpaceShipTemplate>(shipDesign.dataName) != null)
                    throw new InvalidOperationException(UI.AviationText.T("请将母舰修改保存为新设计，保留现役母舰的旧载机配置。"));
                __state = CarrierInventory.QuoteBlueprint(shipDesign, __instance);
                CarrierInventory.Validate(new InventoryDocument {
                    schemaVersion = 1,
                    blueprints = new System.Collections.Generic.List<CarrierBlueprint> { __state }
                });
                return true;
            }
            catch (Exception error)
            {
                Main.Log("Carrier publication rejected: " + error.Message);
                return false;
            }
        }

        private static void Postfix(TIFactionState __instance, TISpaceShipTemplate shipDesign, CarrierBlueprint __state)
        {
            if (__state != null && __instance.shipDesigns.Contains(shipDesign))
                CarrierInventory.PublishBinding(shipDesign, __instance, __state);
        }
    }

    [HarmonyPatch(typeof(TISpaceShipTemplate), "get_CanDeleteDesign")]
    internal static class CarrierRetainInventoryBindings
    {
        private static void Postfix(TISpaceShipTemplate __instance, ref bool __result)
        {
            if (Main.Active && CarrierInventory.Blueprint(__instance.dataName) != null) __result = false;
        }
    }
}
