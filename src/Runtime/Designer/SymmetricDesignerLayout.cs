using System;
using System.Runtime.CompilerServices;
using HarmonyLib;
using PavonisInteractive.TerraInvicta;
using PavonisInteractive.TerraInvicta.UI;
using UnityEngine;

namespace CarrierOperations.Runtime.Designer
{
    // Change only our hulls' displayed arrangement. Native slot dictionary,
    // spinner objects, input events, and weapon mount geometry remain intact.
    [HarmonyPatch(typeof(FleetsScreenController), "SetupDesignerLayout")]
    internal static class SymmetricDesignerLayout
    {
        private const float ExtraHeight = 60f;
        private sealed class State
        {
            internal RectTransform Center;
            internal RectTransform Preview;
            internal RectTransform Grid;
            internal Vector2 CenterSize;
            internal Vector2 CenterPosition;
            internal Vector2 PreviewSize;
            internal Vector2 GridPosition;
            internal bool Applied;
        }
        private static readonly ConditionalWeakTable<FleetsScreenController, State> States =
            new ConditionalWeakTable<FleetsScreenController, State>();

        private static State Find(FleetsScreenController controller, ShipModuleDragDestination[] slots)
        {
            State state;
            if (States.TryGetValue(controller, out state)) return state;
            if (slots == null || slots.Length == 0) return null;
            RectTransform grid = slots[0].transform.parent.parent as RectTransform;
            if (grid == null || grid.name != "Ship Modules Layout" || grid.parent == null || grid.parent.parent == null) return null;
            RectTransform center = grid.parent.parent as RectTransform;
            if (center == null || center.name != "Center Container" || center.parent == null) return null;
            RectTransform preview = center.parent.Find("Ship Image Panel") as RectTransform;
            if (preview == null) return null;
            state = new State { Center = center, Preview = preview, Grid = grid,
                CenterSize = center.sizeDelta, CenterPosition = center.anchoredPosition,
                PreviewSize = preview.sizeDelta, GridPosition = grid.anchoredPosition };
            States.Add(controller, state);
            return state;
        }

        private static void Prefix(FleetsScreenController __instance)
        {
            State state;
            if (!States.TryGetValue(__instance, out state) || !state.Applied) return;
            // Restore first, including when returning from our hull to a vanilla
            // ship. Never compound offsets when switching designs repeatedly.
            state.Center.sizeDelta = state.CenterSize;
            state.Center.anchoredPosition = state.CenterPosition;
            state.Preview.sizeDelta = state.PreviewSize;
            state.Grid.anchoredPosition = state.GridPosition;
            state.Applied = false;
        }

        [HarmonyPriority(Priority.Last)]
        private static void Postfix(FleetsScreenController __instance,
            ShipModuleDragDestination[] ___moduleDragDestinations)
        {
            TIShipHullTemplate hull = __instance.newShipTemplate == null ? null : __instance.newShipTemplate.hullTemplate;
            if (!Main.Active || (!CarrierHullIdentity.IsCarrier(hull) && AircraftIdentity.Tier(hull) == 0)) return;
            State state = Find(__instance, ___moduleDragDestinations);
            if (state == null)
            {
                Main.Log("Symmetric designer: native panel structure differs; cannot create the lower armor row.");
                return;
            }
            // Preserve the top edge and original icon size. Borrow 60px from the
            // 165px model preview below, and compensate center-aligned grid drift.
            state.Center.sizeDelta = state.CenterSize + new Vector2(0f, ExtraHeight);
            state.Center.anchoredPosition = state.CenterPosition - new Vector2(0f, ExtraHeight);
            state.Preview.sizeDelta = state.PreviewSize - new Vector2(0f, ExtraHeight);
            state.Grid.anchoredPosition = state.GridPosition + new Vector2(0f, ExtraHeight / 2f);
            state.Applied = true;
            foreach (ShipModuleDragDestination slot in ___moduleDragDestinations)
            {
                if (slot == null || !slot.IsArmor) continue;
                float column = slot.shipModuleSlotType == ShipModuleSlotType.TailArmor ? 0f :
                    (slot.shipModuleSlotType == ShipModuleSlotType.NoseArmor ? 9f : 4.5f);
                // These remain the original row-6 spinner-equipped destinations.
                // Never re-enable them as another type or move armor beyond y=6.
                slot.SetLayoutOffset((column - slot.SlotCoordinates.x) * 74f,
                    slot.iconSize / 2f + ExtraHeight);
            }
        }
    }
}
