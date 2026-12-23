using System;
using System.Collections.Generic;
using System.Linq;
using CarrierOperations.Runtime.Inventory;
using CarrierOperations.Runtime.Maintenance;
using CarrierOperations.Runtime.Persistence;
using CarrierOperations.Runtime.Stations;
using HarmonyLib;
using PavonisInteractive.TerraInvicta;

namespace CarrierOperations.Runtime.CombatRating
{
    // Extend native hover descriptions. Do not add a new panel, shrink a native
    // score label, create a quote or mutate inventory while the player reads it.
    internal static class AircraftRatingUi
    {
        private static readonly HashSet<string> warned = new HashSet<string>();

        internal static bool Own(TIFactionState faction)
        {
            return Main.Active && CarrierSaveIntegration.IsCampaignReady &&
                GameControl.control != null && faction != null &&
                faction == GameControl.control.activePlayer;
        }

        internal static bool Carrier(TISpaceShipState ship)
        {
            if (!TIGameState.Valid(ship)) return false;
            CarrierComplement stock = CarrierInventory.PeekComplement(ship.ID.ToString());
            return CarrierInventory.HasHangars(ship.template) ||
                (stock != null && String.IsNullOrEmpty(stock.stationModuleId) && stock.hangars.Count > 0);
        }

        internal static string Append(string original, AircraftRatingSummary summary, bool design)
        {
            if (summary == null || !Finite(summary.BaseValue) || !Finite(summary.AviationValue) ||
                !Finite(summary.TotalValue) || summary.ReadyCount < 0 || summary.RatedCount < 0)
                return original;
            string breakdown = CarrierService.Text("战力 ", "Combat value ") + summary.TotalValue.ToString("N0") +
                CarrierService.Text("：舰船或设施 ", ": ship or facility ") + summary.BaseValue.ToString("N0") +
                CarrierService.Text(" + 航空队 ", " + aircraft ") + summary.AviationValue.ToString("N0");
            string aircraft = (design ? CarrierService.Text("按满编飞机估算", "Estimated with a full aircraft complement") :
                CarrierService.Text("当前可用飞机", "Currently available aircraft")) +
                CarrierService.Text("：计入 ", ": rated ") + summary.RatedCount +
                CarrierService.Text(" / 可用 ", " / available ") + summary.ReadyCount +
                CarrierService.Text(" 架", " craft");
            if (summary.RatedCount < summary.ReadyCount)
                aircraft += CarrierService.Text("（受出击数量上限限制）", " (limited by the sortie cap)");
            return (original ?? "").TrimEnd() + "\n\n" + breakdown + "\n" + aircraft;
        }

        private static bool Finite(float value)
        { return !Single.IsNaN(value) && !Single.IsInfinity(value) && value >= 0f; }

        internal static void Report(string area, Exception error)
        {
            if (warned.Add(area)) Main.Log("[Aircraft rating] " + area + " description unavailable: " + error);
        }
    }

    [HarmonyPatch(typeof(TISpaceShipTemplate), "quickSummary")]
    internal static class AircraftShipRatingDescription
    {
        private static void Postfix(TISpaceShipTemplate __instance, TISpaceShipState shipState, ref string __result)
        {
            try
            {
                if (shipState != null)
                {
                    if (!AircraftRatingUi.Own(shipState.faction) || !AircraftRatingUi.Carrier(shipState)) return;
                    __result = AircraftRatingUi.Append(__result, AircraftCombatRating.ForShip(shipState), false);
                }
                else
                {
                    if (!AircraftRatingUi.Own(__instance.designingFaction) || !CarrierInventory.HasHangars(__instance)) return;
                    __result = AircraftRatingUi.Append(__result, AircraftCombatRating.ForDesign(__instance), true);
                }
            }
            catch (Exception error) { AircraftRatingUi.Report("ship/design", error); }
        }
    }

    [HarmonyPatch(typeof(TISpaceFleetState), "FleetQuickDescription")]
    internal static class AircraftFleetRatingDescription
    {
        private static void Postfix(TISpaceFleetState __instance, TIFactionState viewingFaction, ref string __result)
        {
            try
            {
                if (!TIGameState.Valid(__instance) || !AircraftRatingUi.Own(__instance.faction) ||
                    viewingFaction != __instance.faction || !__instance.ships.Any(AircraftRatingUi.Carrier)) return;
                __result = AircraftRatingUi.Append(__result, AircraftCombatRating.ForFleet(__instance), false);
            }
            catch (Exception error) { AircraftRatingUi.Report("fleet", error); }
        }
    }

    [HarmonyPatch(typeof(TIHabState), "BuildShortHabSummary")]
    internal static class AircraftStationRatingDescription
    {
        private static void Postfix(TIHabState __instance, TIFactionState viewingFaction, ref string __result)
        {
            try
            {
                if (!TIGameState.Valid(__instance) || !AircraftRatingUi.Own(__instance.faction) ||
                    viewingFaction != __instance.faction || StationHangars.Modules(__instance).Count == 0) return;
                __result = AircraftRatingUi.Append(__result, AircraftCombatRating.ForHab(__instance), false);
            }
            catch (Exception error) { AircraftRatingUi.Report("station", error); }
        }
    }
}
