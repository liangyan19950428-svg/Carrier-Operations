using System;
using System.Collections.Generic;
using CarrierOperations.Runtime.Deployment;
using HarmonyLib;
using PavonisInteractive.TerraInvicta;

namespace CarrierOperations.Runtime.Inventory
{
    internal sealed class CarrierConstructionPermit
    {
        internal TIFactionState Faction;
        internal TIHabState Hab;
        internal ShipConstructionQueueItem Item;
        internal TISpaceShipState Ship;
        internal bool Used;
    }

    internal static class CarrierConstruction
    {
        [ThreadStatic]
        private static List<CarrierConstructionPermit> permits;
        private static string lastRejection;

        internal static bool Allowed(TIFactionState faction, TISpaceShipTemplate design, bool refit,
            TISpaceShipTemplate original, TISpaceShipState originalShip, out string reason)
        {
            reason = null;
            if (!Main.Active) return true;
            if (refit && Logistics.CarrierRefit.Applies(design, original))
                return Logistics.CarrierRefit.Allowed(faction, design, original, originalShip, out reason);
            return CarrierInventory.CanBuild(design, faction, out reason);
        }

        internal static void Reject(string reason)
        {
            if (reason != lastRejection)
            {
                Main.Log("[Carrier construction] " + reason);
                lastRejection = reason;
            }
        }

        internal static ShipConstructionQueueItem Item(TIFactionState faction, TIHabModuleState yard,
            ShipConstructionQueueItem explicitItem)
        {
            List<ShipConstructionQueueItem> queue;
            if (yard == null || !faction.nShipyardQueues.TryGetValue(yard, out queue) || queue.Count == 0) return null;
            return explicitItem == null ? queue[0] : (queue.Contains(explicitItem) ? explicitItem : null);
        }

        internal static void Enter(CarrierConstructionPermit permit)
        {
            if (permits == null) permits = new List<CarrierConstructionPermit>();
            permits.Add(permit);
        }
        internal static void Exit(CarrierConstructionPermit permit)
        {
            if (permit != null && permits != null) permits.Remove(permit);
        }

        internal static void CaptureCompletedShip(TIHabState hab, TISpaceShipState ship, TISpaceShipState refitFrom)
        {
            if (!Main.Active || ship == null || refitFrom != null || ship.isDummy ||
                CarrierDeployment.IsTemporaryAircraft(ship) || !CarrierInventory.HasHangars(ship.template) ||
                permits == null || permits.Count == 0) return;
            CarrierConstructionPermit permit = permits[permits.Count - 1];
            if (permit.Used || !Object.ReferenceEquals(hab, permit.Hab) ||
                !Object.ReferenceEquals(ship.template, permit.Item.shipDesign) ||
                !permit.Item.costPaid || permit.Item.isRefit) return;
            // Native ship.faction reads fleet.faction. The ship has no fleet yet at
            // the hab callback; capture identity and wait for the immediately
            // following native CreateAtRunTime to establish ownership.
            permit.Ship = ship;
        }

        internal static void Complete(TISpaceFleetState fleet)
        {
            if (!Main.Active || fleet == null || permits == null || permits.Count == 0) return;
            CarrierConstructionPermit permit = permits[permits.Count - 1];
            TISpaceShipState ship = permit.Ship;
            if (permit.Used || ship == null || !Object.ReferenceEquals(ship.fleet, fleet) ||
                !fleet.ships.Contains(ship) || !Object.ReferenceEquals(ship.faction, permit.Faction) ||
                !Object.ReferenceEquals(ship.template, permit.Item.shipDesign) ||
                !permit.Item.costPaid || permit.Item.isRefit || permit.Item.daysToCompletion > 0f) return;
            // This exact, paid queue context excludes loads, STO, auto-resolution,
            // canceled refits, skirmishes and general InitShip/CompleteInitialization.
            CarrierInventory.CompletePaidConstruction(ship);
            permit.Used = true;
            CarrierEconomics.RefreshShip(ship);
        }
    }

    [HarmonyPatch(typeof(TIFactionState), "AddShipToShipyardQueue")]
    internal static class CarrierQueueGate
    {
        private static bool Prefix(TIFactionState __instance, TISpaceShipTemplate shipClass,
            bool isRefit, TISpaceShipTemplate originalShipDesign, TISpaceShipState originalShipState, ref bool __result)
        {
            string reason;
            if (Main.Active && isRefit && originalShipState != null && Logistics.CarrierRefit.IsLocked(originalShipState.ID.ToString()))
            {
                __result = false;
                CarrierConstruction.Reject(UI.AviationText.Choose("该舰已有改装订单。", "This ship already has a refit order."));
                return false;
            }
            if (CarrierConstruction.Allowed(__instance, shipClass, isRefit, originalShipDesign, originalShipState, out reason))
                return true;
            __result = false;
            CarrierConstruction.Reject(reason);
            return false;
        }
    }

    [HarmonyPatch(typeof(TIFactionState), "AttemptInitiateShipConstruction")]
    internal static class CarrierPaymentGate
    {
        private static bool Prefix(TIFactionState __instance, TIHabModuleState shipyard, ref bool __result)
        {
            if (!Main.Active) return true;
            ShipConstructionQueueItem item = CarrierConstruction.Item(__instance, shipyard, null);
            if (item == null) return true;
            string reason;
            if (CarrierConstruction.Allowed(__instance, item.shipDesign, item.isRefit,
                item.refit_originalShipDesign, item.originalSpaceShipState, out reason)) return true;
            __result = false;
            CarrierConstruction.Reject(reason);
            return false;
        }
    }

    [HarmonyPatch(typeof(TIFactionState), "CompleteShipConstruction")]
    internal static class CarrierPaidConstructionContext
    {
        private static bool Prefix(TIFactionState __instance, TIHabModuleState shipyardIdx,
            bool refitCancel, ShipConstructionQueueItem item, out CarrierConstructionPermit __state)
        {
            __state = null;
            if (!Main.Active || refitCancel) return true;
            ShipConstructionQueueItem current = CarrierConstruction.Item(__instance, shipyardIdx, item);
            if (current == null) return true;
            string reason;
            if (!CarrierConstruction.Allowed(__instance, current.shipDesign, current.isRefit,
                current.refit_originalShipDesign, current.originalSpaceShipState, out reason))
            {
                CarrierConstruction.Reject(reason);
                return false;
            }
            if (current.isRefit && Logistics.CarrierRefit.Applies(current.shipDesign, current.refit_originalShipDesign))
                return true; // Dedicated refit escrow transfers the existing aircraft without purchasing them again.
            if (!CarrierInventory.HasHangars(current.shipDesign)) return true;
            if (!current.costPaid || current.isRefit || current.daysToCompletion > 0f)
            {
                CarrierConstruction.Reject(CarrierOperations.Runtime.UI.AviationText.Choose("母舰及其舰载机需要在造船厂完成建造后才能使用。", "The carrier and its aircraft become available after construction at a shipyard is complete."));
                return false;
            }
            __state = new CarrierConstructionPermit {
                Faction = __instance, Hab = shipyardIdx.hab, Item = current
            };
            CarrierConstruction.Enter(__state);
            return true;
        }

        private static Exception Finalizer(CarrierConstructionPermit __state, Exception __exception)
        {
            CarrierConstruction.Exit(__state);
            return __exception;
        }
    }

    [HarmonyPatch(typeof(TIHabState), "CompleteShipConstruction")]
    internal static class CarrierInstallPaidAircraft
    {
        private static void Postfix(TIHabState __instance, TISpaceShipState newShip, TISpaceShipState refitFrom)
        {
            CarrierConstruction.CaptureCompletedShip(__instance, newShip, refitFrom);
        }
    }

    [HarmonyPatch(typeof(TISpaceFleetState), "CreateAtRunTime")]
    internal static class CarrierInstallAfterFleetOwnership
    {
        private static void Postfix(TISpaceFleetState __result)
        {
            CarrierConstruction.Complete(__result);
        }
    }
}
