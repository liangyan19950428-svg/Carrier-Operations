using System;
using System.Linq;
using CarrierOperations.Runtime.Designer;
using CarrierOperations.Runtime.Inventory;
using CarrierOperations.Runtime.Logistics;
using CarrierOperations.Runtime.Maintenance;
using HarmonyLib;
using PavonisInteractive.TerraInvicta;

namespace CarrierOperations.Runtime.Strategy
{
    internal static class AviationFleetMaintenance
    {
        internal static bool NeedsService(TISpaceFleetState fleet, bool severe)
        {
            if (fleet == null || !AviationStrategyAI.Enabled(fleet.faction)) return false;
            return fleet.ships.Any(ship => ShipNeedsService(ship, severe));
        }

        internal static bool ShipNeedsService(TISpaceShipState ship, bool severe)
        {
            if (ship == null || !CarrierHullIdentity.IsCarrier(ship.template.hullTemplate)) return false;
            CarrierComplement stock = CarrierInventory.PeekComplement(ship.ID.ToString());
            if (stock == null || stock.hangars.Count == 0) return false;
            // Receiving and refitting aircraft are already committed work,
            // not a reason to order a second replacement or flee a port.
            var aircraft = stock.hangars.SelectMany(h => h.aircraft).ToList();
            if (aircraft.Any(a => a.receptionDays > 0 || a.pending != null || a.refitHours > 0 ||
                !String.IsNullOrEmpty(a.deployedBattleId))) return false;
            int capacity = stock.hangars.Count * 4;
            int lostOrDamaged = capacity - aircraft.Count(a => !a.requiresRebuild && a.damage == 0 &&
                a.repairHours == 0 && a.supplyHours == 0 && a.propellantFraction >= 0.999999 && a.ammunitionFraction >= 0.999999);
            if (stock.resupplyCapacity > 0 && stock.resupplyRemaining == 0) return true;
            return severe ? lostOrDamaged * 2 >= capacity : lostOrDamaged > 0;
        }

        internal static bool ReturnDepletedFleet(TIFactionState faction)
        {
            foreach (TISpaceFleetState fleet in faction.fleets.ToList())
            {
                if (fleet.deleted || fleet.inTransfer || fleet.inCombatOrWaitingForCombat || !NeedsService(fleet, true)) continue;
                if (fleet.dockedAtHab && fleet.ref_hab != null && fleet.ref_hab.faction == faction &&
                    CarrierService.OperationalFacilities(fleet.ref_hab) > 0) continue;
                FactionGoal_Fleet assigned = fleet.AssignedGoal();
                if (assigned != null && (assigned.GetGoalType() == GoalType.RepairFleet ||
                    assigned.GetGoalType() == GoalType.ResupplyFleet || assigned.GetGoalType() == GoalType.RefitFleet)) continue;
                // Native repair goals retain trajectory/fuel feasibility and AI
                // routing. This creates no free movement or synthetic ship damage.
                var goal = new FactionGoal_RepairFleet(faction, fleet);
                if (!goal.ValidNewGoal()) continue;
                if (faction.AddGoal(goal, HandleDuplicateGoalRule.Ignore, fleet) != null)
                { Main.Log("[Aviation AI] Returning depleted aviation fleet " + fleet.ID); return true; }
            }
            return false;
        }

        internal static bool UpgradeCarrier(TIFactionState faction)
        {
            foreach (TISpaceShipState ship in faction.fleets.SelectMany(f => f.ships).ToList())
            {
                if (!CarrierHullIdentity.IsCarrier(ship.template.hullTemplate) || CarrierRefit.IsLocked(ship.ID.ToString())) continue;
                TIHabState hab; string reason;
                if (!CarrierService.Yard(ship, null, out hab, out reason)) continue;
                // Native DesignRefit preserves all existing hangar slots and
                // aircraft generations; aircraft contents have their own refit queue.
                TISpaceShipTemplate candidate = faction.shipDesigns.Where(d => d.hullName == ship.template.hullName &&
                    d != ship.template && !d.Obsolete(faction)).OrderByDescending(d => ship.template.GetRelativeValueOfRefit(d)).FirstOrDefault();
                if (candidate == null || ship.template.GetRelativeValueOfRefit(candidate) < 1.4f)
                {
                    candidate = faction.DesignRefit(ship.template);
                    if (candidate == null || ship.template.GetRelativeValueOfRefit(candidate) < 1.4f) continue;
                    faction.SaveShipDesign(candidate);
                }
                if (!CarrierRefit.Allowed(faction, candidate, ship.template, ship, out reason)) continue;
                TIHabModuleState yard = hab.CompletedShipyards().Where(y => y.active && y.completed &&
                    faction.nShipyardQueues.ContainsKey(y)).OrderBy(y => faction.nShipyardQueues[y].Sum(q => q.daysToCompletion)).FirstOrDefault();
                if (yard == null || !AviationStrategyAI.Affordable(faction,
                    candidate.RefitResourceCost(yard, ship.template, true, true, ship))) continue;
                if (CarrierRefit.Start(ship, candidate, yard, false, 1f, ship.fleet.AssignedGoal(), out reason))
                { Main.Log("[Aviation AI] Paid native aviation ship refit " + ship.ID); return true; }
            }
            return false;
        }
    }

    [HarmonyPatch(typeof(TISpaceFleetState), "NeedsRepair")]
    internal static class AviationFleetRepairDemand
    { private static void Postfix(TISpaceFleetState __instance, ref bool __result)
        { if (!__result) __result = AviationFleetMaintenance.NeedsService(__instance, false); } }

    [HarmonyPatch(typeof(TISpaceFleetState), "AI_NeedsRepairBadly")]
    internal static class AviationFleetUrgentRepairDemand
    { private static void Postfix(TISpaceFleetState __instance, ref bool __result)
        { if (!__result) __result = AviationFleetMaintenance.NeedsService(__instance, true); } }

    [HarmonyPatch(typeof(TIHabState), "CanPartiallyRepairFleet")]
    internal static class AviationFleetRepairDestination
    {
        private static void Postfix(TIHabState __instance, TISpaceFleetState fleet, ref bool __result)
        {
            if (!__result && fleet != null && __instance.faction == fleet.faction &&
                AviationFleetMaintenance.NeedsService(fleet, false) && CarrierService.OperationalFacilities(__instance) > 0)
                __result = true;
        }
    }
}
