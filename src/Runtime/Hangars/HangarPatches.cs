using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using PavonisInteractive.TerraInvicta;
using PavonisInteractive.TerraInvicta.Actions;
using PavonisInteractive.TerraInvicta.UI;
using PavonisInteractive.TerraInvicta.UI.Canvas_Prefabs.FleetsScreen;
using UnityEngine;

namespace CarrierOperations.Runtime.Hangars
{
    [HarmonyPatch(typeof(FleetsScreenController), "SetModuleInSlot")]
    internal static class HangarInstallPatch
    {
        [HarmonyPrefix]
        private static bool Prefix(FleetsScreenController __instance, TIShipPartTemplate module,
            ShipModuleDragDestination dropDestination, bool updateModelAndDropdowns)
        {
            if (!CarrierOperations.Runtime.Main.Active) return true;
            try { return HangarDesigner.Set(__instance, module, dropDestination, updateModelAndDropdowns); }
            catch (Exception error)
            {
                HangarDesigner.Notice(__instance, UI.AviationText.T("机库安装未完成，原设计已保留：") + error.Message);
                return false;
            }
        }
    }

    [HarmonyPatch(typeof(FleetsScreenController), "RemoveModuleFromSlot")]
    internal static class HangarRemovePatch
    {
        [HarmonyPrefix]
        private static bool Prefix(FleetsScreenController __instance, Vector2Int coordinates,
            bool updateRole, bool suppressSCVUpdate)
        {
            if (!CarrierOperations.Runtime.Main.Active) return true;
            try { return HangarDesigner.Remove(__instance, coordinates, updateRole, suppressSCVUpdate); }
            catch (Exception error)
            {
                HangarDesigner.Notice(__instance, UI.AviationText.T("机库移除未完成，原设计已保留：") + error.Message);
                return false;
            }
        }
    }

    [HarmonyPatch(typeof(TISpaceShipTemplate), "ValidPartForDesign")]
    internal static class HangarPartChoicePatch
    {
        [HarmonyPostfix]
        private static void Postfix(TISpaceShipTemplate __instance, TIShipPartTemplate part, ref bool __result)
        {
            if (!CarrierOperations.Runtime.Main.Active || part == null) return;
            if (HangarPairLayout.IsService(part.dataName)) { __result = false; return; }
            if (!__result || !HangarPairLayout.IsHangar(part.dataName)) return;
            if (!HangarDesigner.CanInstallHangar(__instance)) { __result = false; return; }
            List<int> slots = HangarDesigner.Slots(__instance);
            List<HangarLayoutEntry> entries = HangarDesigner.Entries(__instance);
            string reason;
            foreach (int slot in slots)
                if (HangarPairLayout.CanInstall(slots, entries, slot, part.dataName, out reason)) return;
            __result = false;
        }
    }

    [HarmonyPatch(typeof(FleetsScreenController), "FilterAvailableShipModules")]
    internal static class HangarServiceMenuPatch
    {
        [HarmonyPostfix]
        private static void Postfix(List<ShipModuleListItem> ___shipModuleListItems,
            List<ShipModuleListItem> ___shipModuleListItemsB)
        {
            if (!CarrierOperations.Runtime.Main.Active) return;
            HangarDesigner.HideServices(___shipModuleListItems);
            HangarDesigner.HideServices(___shipModuleListItemsB);
        }
    }

    [HarmonyPatch(typeof(FleetsScreenController), "HighlightLegalPartDestinations")]
    internal static class HangarPairHighlightPatch
    {
        [HarmonyPostfix]
        private static void Postfix(FleetsScreenController __instance,
            Dictionary<Vector2Int, ShipModuleDragDestination> ___shipModuleSlotDictionary)
        {
            if (CarrierOperations.Runtime.Main.Active)
                HangarDesigner.HighlightPairs(__instance, ___shipModuleSlotDictionary);
        }
    }

    [HarmonyPatch(typeof(FleetsScreenController), "GetBestDropDestinationForModule")]
    internal static class HangarBestDestinationPatch
    {
        [HarmonyPrefix]
        private static bool Prefix(FleetsScreenController __instance, TIShipPartTemplate module,
            Dictionary<Vector2Int, ShipModuleDragDestination> ___shipModuleSlotDictionary,
            ref ShipModuleDragDestination __result)
        {
            if (!CarrierOperations.Runtime.Main.Active || module == null ||
                !HangarPairLayout.IsHangar(module.dataName)) return true;
            __result = HangarPairLayout.IsService(module.dataName) ? null :
                HangarDesigner.BestDestination(__instance, module, ___shipModuleSlotDictionary);
            return false;
        }
    }

    [HarmonyPatch(typeof(TISpaceShipTemplate), "get_ValidTemplate")]
    internal static class HangarWholeDesignPatch
    {
        [HarmonyPostfix]
        private static void Postfix(TISpaceShipTemplate __instance, ref bool __result)
        {
            if (!CarrierOperations.Runtime.Main.Active || !__result) return;
            string reason;
            if (!HangarDesigner.Validate(__instance, out reason)) __result = false;
        }
    }

    [HarmonyPatch(typeof(FleetsScreenController), "SaveDesign")]
    internal static class HangarSaveDesignPatch
    {
        [HarmonyPrefix]
        private static bool Prefix(FleetsScreenController __instance)
        {
            if (!CarrierOperations.Runtime.Main.Active) return true;
            string reason;
            if (HangarDesigner.Validate(__instance.newShipTemplate, out reason)) return true;
            HangarDesigner.Notice(__instance, UI.AviationText.T("不能保存：") + reason);
            return false;
        }
    }

    [HarmonyPatch(typeof(SaveShipDesignAction), "Execute")]
    internal static class HangarSaveActionPatch
    {
        [HarmonyPrefix]
        private static bool Prefix(SaveShipDesignAction __instance)
        {
            if (!CarrierOperations.Runtime.Main.Active) return true;
            string reason;
            if (HangarDesigner.Validate(__instance.shipDesign, out reason)) return true;
            CarrierOperations.Runtime.Main.Log("Rejected invalid paired-hangar blueprint: " + reason);
            return false;
        }
    }

    // Reject before these outer methods reset the current design or refit selection.
    [HarmonyPatch]
    internal static class HangarImportGuardPatch
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(FleetsScreenController), "LoadExistingShipTemplate");
            yield return AccessTools.Method(typeof(FleetsScreenController), "RefitExistingShipTemplate");
        }
        [HarmonyPrefix]
        private static bool Prefix(FleetsScreenController __instance, TISpaceShipTemplate ship)
        {
            if (!CarrierOperations.Runtime.Main.Active) return true;
            string reason;
            if (HangarDesigner.Validate(ship, out reason)) return true;
            HangarDesigner.Notice(__instance, UI.AviationText.T("无法载入机库配置：") + reason);
            return false;
        }
    }

    [HarmonyPatch(typeof(FleetsScreenController), "LoadShipTemplateIntoUI")]
    internal static class HangarTemplateLoadPatch
    {
        internal sealed class LoadState
        {
            public bool Entered;
            public bool PreviousNativeLoading;
        }

        [HarmonyPrefix]
        private static bool Prefix(FleetsScreenController __instance, ref TISpaceShipTemplate ship,
            bool ___loadingExistingTemplate, out LoadState __state)
        {
            __state = new LoadState();
            if (!CarrierOperations.Runtime.Main.Active) return true;
            string reason;
            if (!HangarDesigner.Validate(ship, out reason))
            {
                HangarDesigner.Notice(__instance, UI.AviationText.T("无法载入机库配置：") + reason);
                return false;
            }
            if (System.Object.ReferenceEquals(ship, __instance.newShipTemplate) &&
                HangarPairLayout.ContainsHangar(HangarDesigner.Entries(ship)))
                ship = ship.Clone(ship.dataName, ship.factionName);
            __state.PreviousNativeLoading = ___loadingExistingTemplate;
            __state.Entered = true;
            HangarDesigner.BeginLoad(__instance);
            return true;
        }

        [HarmonyFinalizer]
        private static Exception Finalizer(FleetsScreenController __instance, LoadState __state,
            Exception __exception, ref bool ___loadingExistingTemplate)
        {
            if (__state != null && __state.Entered)
            {
                HangarDesigner.EndLoad(__instance);
                // Even when native UI loading throws, future interactions must not
                // retain the per-slot import exemption or its native loading flag.
                ___loadingExistingTemplate = __state.PreviousNativeLoading;
                if (__exception == null)
                {
                    try { HangarDesigner.RefreshPairTooltips(__instance); }
                    catch (Exception error)
                    {
                        CarrierOperations.Runtime.Main.Log("Hangar pair tooltip refresh: " + error.Message);
                    }
                }
            }
            return __exception;
        }
    }
}
