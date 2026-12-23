using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using PavonisInteractive.TerraInvicta;
using PavonisInteractive.TerraInvicta.SpaceCombat.UI;
using UnityEngine.UI;

namespace CarrierOperations.Runtime.Models
{
    // The native mothership and STO-fighter illustrations already contain their
    // engines/radiators. Their bundles have no human modular-overlay sprites.
    // Keep the native hull/damage artwork and hide only those absent overlays.
    internal static class CarrierSchematicArt
    {
        private sealed class HiddenImageState
        {
            internal bool WasActive;
        }

        internal sealed class DetailScope
        {
            internal Image Drive;
            internal Image Radiator;
        }

        private static readonly ConditionalWeakTable<Image, HiddenImageState> Hidden =
            new ConditionalWeakTable<Image, HiddenImageState>();

        [ThreadStatic] internal static DetailScope CurrentDetail;

        internal static bool UsesIntegratedArt(TIShipHullTemplate hull)
        {
            if (!Main.Active || hull == null || hull.combatUIpath == null || hull.combatUIpath.Length != 1)
                return false;
            if (CarrierHullIdentity.IsCarrier(hull))
                return hull.combatUIpath[0] == "ui_spacecombat/OBJ_battle_hydra_MS" &&
                    CarrierModelAdapters.Uses(hull, "ships/AlienMothership");
            switch (hull.dataName)
            {
                case "CO_FighterT1":
                case "CO_FighterT2":
                case "CO_FighterT3":
                case "CO_FighterT4":
                    return hull.combatUIpath[0] == "ui_spacecombat/OBJ_battle_earth_JET" &&
                        CarrierModelAdapters.Uses(hull, "ships/STOFighter");
                default:
                    return false;
            }
        }

        internal static void Hide(Image image)
        {
            if (image == null) return;
            HiddenImageState state;
            if (!Hidden.TryGetValue(image, out state))
            {
                state = new HiddenImageState { WasActive = image.gameObject.activeSelf };
                Hidden.Add(image, state);
            }
            // Some native callers set Image.enabled=true after SetDriveImage.
            // Hide the overlay object, leaving all hull/armor layers untouched.
            image.gameObject.SetActive(false);
        }

        internal static void Restore(Image image)
        {
            if (image == null) return;
            HiddenImageState state;
            if (!Hidden.TryGetValue(image, out state)) return;
            Hidden.Remove(image);
            // Lists and the designer reuse Image objects for another ship.
            // Restore only objects that this adapter previously hid.
            image.gameObject.SetActive(state.WasActive);
        }

        internal static bool DrawSeparateOverlay(TIShipHullTemplate hull, Image image)
        {
            if (UsesIntegratedArt(hull))
            {
                Hide(image);
                return false;
            }
            Restore(image);
            return true;
        }
    }

    [HarmonyPatch]
    internal static class CarrierDesignSchematicOverlays
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            Type[] parameters = { typeof(TISpaceShipTemplate), typeof(Image) };
            yield return AccessTools.Method(typeof(CombatantListItemController), "SetDriveImage", parameters);
            yield return AccessTools.Method(typeof(CombatantListItemController), "SetRadiatorImage", parameters);
        }

        private static bool Prefix(TISpaceShipTemplate template, Image __1)
        {
            return CarrierSchematicArt.DrawSeparateOverlay(template == null ? null : template.hullTemplate, __1);
        }
    }

    [HarmonyPatch]
    internal static class CarrierStateSchematicOverlays
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            Type[] parameters = { typeof(TISpaceShipState), typeof(Image) };
            yield return AccessTools.Method(typeof(CombatantListItemController), "SetDriveImage", parameters);
            yield return AccessTools.Method(typeof(CombatantListItemController), "SetRadiatorImage", parameters);
            // Radiator animation events call these private static overloads
            // directly, bypassing the public SetRadiatorImage entry point.
            yield return AccessTools.Method(typeof(CombatantListItemController), "SetRadiatorImageOn", parameters);
            yield return AccessTools.Method(typeof(CombatantListItemController), "SetRadiatorImageOff", parameters);
        }

        private static bool Prefix(TISpaceShipState shipState, Image __1)
        {
            return CarrierSchematicArt.DrawSeparateOverlay(shipState == null ? null : shipState.hull, __1);
        }
    }

    [HarmonyPatch(typeof(FleetsScreenController), "UpdateIndividualDataScreen")]
    internal static class CarrierDetailSchematicScope
    {
        private static void Prefix(FleetsScreenController __instance, TISpaceShipState selectedShip,
            out CarrierSchematicArt.DetailScope __state)
        {
            __state = CarrierSchematicArt.CurrentDetail;
            CarrierSchematicArt.CurrentDetail = selectedShip != null &&
                CarrierSchematicArt.UsesIntegratedArt(selectedShip.hull)
                ? new CarrierSchematicArt.DetailScope
                {
                    Drive = __instance.driveDamageControlImage,
                    Radiator = __instance.radiatorDamageControlImage
                }
                : null;
        }

        private static Exception Finalizer(Exception __exception, CarrierSchematicArt.DetailScope __state)
        {
            // Also restore the exact prior scope on exceptions or nested updates.
            CarrierSchematicArt.CurrentDetail = __state;
            return __exception;
        }
    }

    [HarmonyPatch]
    internal static class CarrierCombatDetailSchematicScope
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(SpaceCombatCanvasController), "SetSelectedShipPanel", Type.EmptyTypes);
            yield return AccessTools.Method(typeof(SpaceCombatCanvasController), "SetSelectedShipRadiators", Type.EmptyTypes);
        }

        private static void Prefix(SpaceCombatCanvasController __instance,
            out CarrierSchematicArt.DetailScope __state)
        {
            __state = CarrierSchematicArt.CurrentDetail;
            TISpaceShipState ship = __instance.selectedFriendlyShipState;
            CarrierSchematicArt.CurrentDetail = ship != null && CarrierSchematicArt.UsesIntegratedArt(ship.hull)
                ? new CarrierSchematicArt.DetailScope
                {
                    Drive = __instance.selectedShipDrive,
                    Radiator = __instance.selectedShipRadiators
                }
                : null;
        }

        private static Exception Finalizer(Exception __exception, CarrierSchematicArt.DetailScope __state)
        {
            CarrierSchematicArt.DetailScope scope = CarrierSchematicArt.CurrentDetail;
            CarrierSchematicArt.CurrentDetail = __state;
            if (scope != null)
            {
                // Both native combat methods reactivate their overlays after
                // asset assignment. Hide them again, including exception paths.
                // The nested radiator update restores the outer panel scope.
                CarrierSchematicArt.Hide(scope.Drive);
                CarrierSchematicArt.Hide(scope.Radiator);
            }
            return __exception;
        }
    }

    [HarmonyPatch(typeof(AssetLoader), "LoadAssetForImageAssignment")]
    internal static class CarrierDetailSchematicOverlayAssignment
    {
        private static bool Prefix(Image imageToAssign)
        {
            CarrierSchematicArt.DetailScope scope = CarrierSchematicArt.CurrentDetail;
            if (Main.Active && scope != null && imageToAssign != null &&
                (imageToAssign == scope.Drive || imageToAssign == scope.Radiator))
            {
                // Fleet and combat detail panels load large overlays directly.
                // This identity check is confined to the two scoped CO Images;
                // no resource-path fallback or generic missing-asset suppression.
                CarrierSchematicArt.Hide(imageToAssign);
                return false;
            }
            CarrierSchematicArt.Restore(imageToAssign);
            return true;
        }
    }
}
