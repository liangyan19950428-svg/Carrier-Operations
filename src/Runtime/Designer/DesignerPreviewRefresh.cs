using System;
using System.Runtime.CompilerServices;
using System.Text;
using CarrierOperations.Runtime.Models;
using HarmonyLib;
using PavonisInteractive.TerraInvicta;
using PavonisInteractive.TerraInvicta.UI;
using UnityEngine;

namespace CarrierOperations.Runtime.Designer
{
    // Only the fleet designer's preview is batched. No combat model/prefab is
    // shared or reused, and native weapon geometry remains entirely untouched.
    internal static class DesignerPreviewRefresh
    {
        internal sealed class State
        {
            internal int Depth;
            internal bool Pending, Background;
            internal TISpaceShipTemplate PendingDesign;
            internal string VisualSignature;
            internal GameObject RenderedModel;
        }
        private static readonly ConditionalWeakTable<FleetsScreenController, State> States =
            new ConditionalWeakTable<FleetsScreenController, State>();
        internal static State Get(FleetsScreenController controller)
        { return States.GetValue(controller, delegate(FleetsScreenController ignored) { return new State(); }); }
        internal static bool Begin(FleetsScreenController controller, TISpaceShipTemplate design)
        {
            if (!Main.Active || design == null || !CarrierModelAdapters.IsOwned(design.hullTemplate)) return false;
            Get(controller).Depth++;
            return true;
        }
        internal static void End(FleetsScreenController controller, bool entered, Exception error)
        {
            if (!entered) return;
            State state = Get(controller);
            if (error != null) { state.Pending = false; state.PendingDesign = null; state.Background = false; }
            state.Depth--;
            if (state.Depth != 0 || !state.Pending) return;
            TISpaceShipTemplate pending = state.PendingDesign;
            bool background = state.Background;
            state.Pending = false; state.PendingDesign = null; state.Background = false;
            if (pending != null && controller.newShipTemplate == pending)
                controller.UpdateConstructionCameraImage(pending, background);
        }
        internal static string VisualSignature(TISpaceShipTemplate design)
        {
            StringBuilder text = new StringBuilder();
            DesignerEvaluationCache.Text(text, design.hullName);
            DesignerEvaluationCache.Number(text, design.GetHullAppearanceIndex);
            DesignerEvaluationCache.Text(text, design.factionName);
            DesignerEvaluationCache.Text(text, design.nation == null ? null : design.nation.ID.ToString());
            DesignerEvaluationCache.Text(text, design.driveName);
            DesignerEvaluationCache.Number(text, design.driveTemplate == null ? 0 : design.thrusterCount);
            DesignerEvaluationCache.Text(text, design.powerPlantName);
            DesignerEvaluationCache.Text(text, design.radiatorName);
            // Native radiator selection depends on heat output, not just its type.
            // Include all utilities conservatively: cooling/power modules may
            // change this even when they do not have their own exterior model.
            DesignerEvaluationCache.Parts(text, design.moduleTemplateEntries);
            DesignerEvaluationCache.Parts(text, design.noseWeaponTemplateEntries);
            DesignerEvaluationCache.Parts(text, design.hullWeaponTemplateEntries);
            if (design.driveTemplate != null && design.powerPlantTemplate != null && design.radiatorTemplate != null)
                text.Append(design.wasteHeat_GW.ToString("R", System.Globalization.CultureInfo.InvariantCulture));
            // Armor layers, fuel count, role, name and fire mode have no effect on
            // native BuildShip's skin, drives, radiators or weapon attachments.
            return text.ToString();
        }
    }

    [HarmonyPatch(typeof(FleetsScreenController), "SetModuleInSlot")]
    internal static class BatchDesignerInstallationPreview
    {
        private static void Prefix(FleetsScreenController __instance, out bool __state)
        { __state = DesignerPreviewRefresh.Begin(__instance, __instance.newShipTemplate); }
        private static Exception Finalizer(FleetsScreenController __instance, bool __state, Exception __exception)
        { DesignerPreviewRefresh.End(__instance, __state, __exception); return __exception; }
    }
    [HarmonyPatch(typeof(FleetsScreenController), "RemoveModuleFromSlot")]
    internal static class BatchDesignerRemovalPreview
    {
        private static void Prefix(FleetsScreenController __instance, out bool __state)
        { __state = DesignerPreviewRefresh.Begin(__instance, __instance.newShipTemplate); }
        private static Exception Finalizer(FleetsScreenController __instance, bool __state, Exception __exception)
        { DesignerPreviewRefresh.End(__instance, __state, __exception); return __exception; }
    }
    [HarmonyPatch(typeof(FleetsScreenController), "LoadShipTemplateIntoUI")]
    internal static class BatchDesignerLoadPreview
    {
        private static void Prefix(FleetsScreenController __instance, TISpaceShipTemplate ship, out bool __state)
        { __state = DesignerPreviewRefresh.Begin(__instance, ship); }
        private static Exception Finalizer(FleetsScreenController __instance, bool __state, Exception __exception)
        { DesignerPreviewRefresh.End(__instance, __state, __exception); return __exception; }
    }
    [HarmonyPatch(typeof(FleetsScreenController), "UpdateConstructionCameraImage")]
    internal static class SkipUnchangedDesignerPreview
    {
        internal sealed class Refresh
        { internal string Signature; internal IDisposable Timer; }
        private static bool Prefix(FleetsScreenController __instance, TISpaceShipTemplate template,
            bool updateSpaceBackground, GameObject ___shipVisObject, out Refresh __state)
        {
            __state = null;
            if (!Main.Active || template == null || !CarrierModelAdapters.IsOwned(template.hullTemplate)) return true;
            DesignerPreviewRefresh.State state = DesignerPreviewRefresh.Get(__instance);
            if (state.Depth > 0)
            {
                state.Pending = true; state.PendingDesign = template; state.Background |= updateSpaceBackground;
                UI.AviationPerformance.Count("designer.preview-coalesced");
                return false;
            }
            string signature;
            try { signature = DesignerPreviewRefresh.VisualSignature(template); }
            catch (Exception)
            {
                // A partial design must keep the native fallback even when a
                // computed visual dependency is not available yet.
                state.VisualSignature = null; state.RenderedModel = null;
                UI.AviationPerformance.Count("designer.preview-signature-fallback");
                return true;
            }
            if (!updateSpaceBackground && ___shipVisObject != null && state.RenderedModel == ___shipVisObject &&
                state.VisualSignature == signature)
            {
                UI.AviationPerformance.Count("designer.preview-unchanged");
                return false;
            }
            __state = new Refresh { Signature = signature, Timer = UI.AviationPerformance.Measure("designer.preview-build") };
            return true;
        }
        private static Exception Finalizer(FleetsScreenController __instance, GameObject ___shipVisObject,
            Refresh __state, Exception __exception)
        {
            if (__state != null)
            {
                __state.Timer.Dispose();
                DesignerPreviewRefresh.State state = DesignerPreviewRefresh.Get(__instance);
                state.VisualSignature = __exception == null ? __state.Signature : null;
                state.RenderedModel = __exception == null ? ___shipVisObject : null;
            }
            return __exception;
        }
    }
}
