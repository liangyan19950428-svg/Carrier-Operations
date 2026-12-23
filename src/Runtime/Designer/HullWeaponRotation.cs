using System.Collections.Generic;
using System.Runtime.CompilerServices;
using HarmonyLib;
using PavonisInteractive.TerraInvicta;
using PavonisInteractive.TerraInvicta.UI;
using UnityEngine;
using UnityEngine.UI;

namespace CarrierOperations.Runtime.Designer
{
    // Native 1.0.53b stores a weapon ID and anchor slot, not an orientation.
    // Keep every native-valid placement unchanged. Only rotate at an anchor
    // where the original geometry is impossible, so orientation is stable
    // across installation, occupancy queries, removal, save and reload.
    internal static class HullWeaponRotation
    {
        private static readonly HashSet<string> SupportedHulls = new HashSet<string>
        {
            "Gunship", "Escort", "Corvette", "Frigate", "Monitor", "Destroyer",
            "Cruiser", "Battlecruiser", "Battleship", "Lancer", "Dreadnought", "Titan",
            "CO_Supercarrier"
        };

        internal static Mount EffectiveMount(TIShipHullTemplate hull,
            TIShipHullTemplate.ShipModuleSlot coreSlot, Mount mount)
        {
            if (!Main.Active || hull == null || hull.alien || hull.noShipyardBuild ||
                (!SupportedHulls.Contains(hull.dataName) && !CarrierHullIdentity.IsCarrier(hull)) ||
                AircraftIdentity.Tier(hull) != 0 ||
                coreSlot.moduleSlotType != ShipModuleSlotType.HullHardPoint)
                return mount;
            bool right = hull.AdjacentRightSlot(coreSlot).moduleSlotType == ShipModuleSlotType.HullHardPoint;
            bool down = hull.AdjacentDownSlot(coreSlot).moduleSlotType == ShipModuleSlotType.HullHardPoint;
            if (mount == Mount.TwoHullHoriz && !right && down) return Mount.TwoHullVert;
            if (mount == Mount.TwoHullVert && !down && right) return Mount.TwoHullHoriz;
            return mount;
        }
    }

    [HarmonyPatch(typeof(TIShipHullTemplate), "WeaponSlotSet")]
    internal static class TwoCellHullWeaponGeometry
    {
        private static void Postfix(TIShipHullTemplate __instance,
            TIShipHullTemplate.ShipModuleSlot coreSlot, Mount mount,
            ref List<TIShipHullTemplate.ShipModuleSlot> __result)
        {
            if (__result == null || __result.Count != 0) return;
            Mount effective = HullWeaponRotation.EffectiveMount(__instance, coreSlot, mount);
            if (effective == mount) return;
            // Do not recurse or mutate the shared weapon template's mount.
            // ValidBigWeaponSlotSets and all native occupancy checks consume
            // this same result; the UI therefore cannot accept a phantom slot.
            __result = new List<TIShipHullTemplate.ShipModuleSlot>
            {
                coreSlot,
                effective == Mount.TwoHullVert
                    ? __instance.AdjacentDownSlot(coreSlot) : __instance.AdjacentRightSlot(coreSlot)
            };
        }
    }

    [HarmonyPatch(typeof(ShipModuleDragDestination), "SetImage")]
    internal static class TwoCellHullWeaponIcon
    {
        private sealed class RotationState
        {
            internal Quaternion Original;
            internal RectTransform Corner;
            internal Vector3 CornerAnchoredPosition;
            internal Quaternion CornerLocalRotation;
            internal Vector2 CornerSizeDelta;
        }

        private static readonly ConditionalWeakTable<ShipModuleDragDestination, RotationState> Rotated =
            new ConditionalWeakTable<ShipModuleDragDestination, RotationState>();

        private static void Prefix(ShipModuleDragDestination __instance, Image ___slotImage,
            ref Mount mount, out int __state)
        {
            __state = 0;
            if (___slotImage == null) return;
            RotationState previous;
            if (Rotated.TryGetValue(__instance, out previous))
            {
                ___slotImage.rectTransform.localRotation = previous.Original;
                if (previous.Corner != null)
                {
                    previous.Corner.sizeDelta = previous.CornerSizeDelta;
                    previous.Corner.anchoredPosition3D = previous.CornerAnchoredPosition;
                    previous.Corner.localRotation = previous.CornerLocalRotation;
                }
                Rotated.Remove(__instance);
            }
            if (__instance.blocked || __instance.FleetsScreenController == null) return;
            TISpaceShipTemplate design = __instance.FleetsScreenController.newShipTemplate;
            if (design == null || design.hullTemplate == null) return;
            Mount effective = HullWeaponRotation.EffectiveMount(design.hullTemplate,
                design.hullTemplate.GetSlotByCoordinates(__instance.SlotCoordinates), mount);
            if (effective == mount) return;
            __state = effective == Mount.TwoHullVert ? -1 : 1;
            mount = effective;
        }

        private static void Postfix(ShipModuleDragDestination __instance, Image ___slotImage, int __state)
        {
            if (__state == 0 || ___slotImage == null || !___slotImage.enabled) return;
            RectTransform rect = ___slotImage.rectTransform;
            RotationState state = new RotationState { Original = rect.localRotation };
            RectTransform corner = __instance.cornerIcon == null ? null : __instance.cornerIcon.rectTransform;
            Vector3 cornerWorldPosition = Vector3.zero;
            Quaternion cornerWorldRotation = Quaternion.identity;
            Vector2 cornerSize = Vector2.zero;
            if (corner != null && corner != rect && corner.IsChildOf(rect))
            {
                state.Corner = corner;
                state.CornerAnchoredPosition = corner.anchoredPosition3D;
                state.CornerLocalRotation = corner.localRotation;
                state.CornerSizeDelta = corner.sizeDelta;
                // SetImage has already placed the native effective footprint.
                // Keep its fire-mode indicator in that position and upright.
                cornerWorldPosition = corner.position;
                cornerWorldRotation = corner.rotation;
                cornerSize = corner.rect.size;
            }
            Rotated.Remove(__instance);
            Rotated.Add(__instance, state);
            // Native SetImage already supplies the effective footprint's center.
            // Preserve the source artwork's aspect ratio and rotate it physically.
            Vector2 size = rect.sizeDelta;
            rect.sizeDelta = new Vector2(size.y, size.x);
            rect.localRotation = rect.localRotation * Quaternion.Euler(0f, 0f, __state * 90f);
            if (state.Corner != null)
            {
                // Also preserve a stretched indicator's dimensions without
                // changing its anchors, hierarchy, raycast settings or events.
                corner.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, cornerSize.x);
                corner.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, cornerSize.y);
                corner.rotation = cornerWorldRotation;
                corner.position = cornerWorldPosition;
            }
        }
    }
}
