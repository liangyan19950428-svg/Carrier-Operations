using System;
using System.Collections.Generic;
using System.Linq;
using CarrierOperations.Runtime.Inventory;
using CarrierOperations.Runtime.Stations;
using CarrierOperations.Runtime.Maintenance;
using CarrierOperations.Runtime.Logistics;
using CarrierOperations.Runtime.Designer;
using CarrierOperations.Runtime.Deployment;
using HarmonyLib;
using PavonisInteractive.TerraInvicta;

namespace CarrierOperations.Runtime.Strategy
{
    internal static class AviationStrategyAI
    {
        internal static bool Enabled(TIFactionState faction)
        { return Main.Active && Main.Settings.EnableAviationStrategyAI && Persistence.CarrierSaveIntegration.IsCampaignReady &&
            faction != null && !faction.IsAlienFaction && faction.player != null && faction.player.isAI &&
            faction != GameControl.control.activePlayer; }

        internal static bool Affordable(TIFactionState faction, TIResourcesCost cost)
        {
            if (cost == null || !cost.CanAfford(faction) || !cost.CanAfford_AI(faction)) return false;
            foreach (ResourceValue item in cost.resourceCosts)
            {
                double available = faction.GetCurrentResourceAmount(item.resource);
                double reserved = faction.AISavingTarget != null && faction.AISavingTarget.active ?
                    faction.AISavingTarget.GetBankedQuantity(item.resource) : 0;
                double maintenance = Math.Max(0, -faction.GetDailyIncome(item.resource)) * Main.Settings.AviationAIMaintenanceReserveDays;
                if (item.value > Math.Max(0, available - reserved) * Main.Settings.AviationAIMaxSpendFraction ||
                    available - item.value < reserved + maintenance) return false;
            }
            return true;
        }

        internal static void Daily(TIFactionState faction)
        {
            if (!Enabled(faction)) return;
            string id = faction.ID.ToString();
            int day = TodayOrdinal();
            InventoryDocument state = CarrierInventory.Snapshot();
            int last;
            if (state.aviationAiLastDays.TryGetValue(id, out last) && day - last < Main.Settings.AviationAIEvaluationDays)
            {
                if (state.aviationAiRecoveryLastDays.TryGetValue(id, out last) && last == day) return;
                if (!faction.fleets.Any(f => AviationFleetMaintenance.NeedsService(f, true))) return;
                CarrierInventory.Transaction(doc => doc.aviationAiRecoveryLastDays[id] = day);
                // Severe battle losses are reviewed daily; new designs, expansion
                // and offensive purchases still use the normal seven-day cadence.
                if (!MaintainCarriers(faction, true)) AviationFleetMaintenance.ReturnDepletedFleet(faction);
                return;
            }
            // Record before starting native actions: callbacks and save/reload must not double-order.
            CarrierInventory.Transaction(doc => { doc.aviationAiLastDays[id] = day; doc.aviationAiRecoveryLastDays[id] = day; });
            AviationDesignAI.EnsureStandards(faction);
            if (MaintainCarriers(faction)) return;
            if (AviationFleetMaintenance.ReturnDepletedFleet(faction)) return;
            if (ProduceAircraft(faction)) return;
            if (AviationAirportRenewal.Renew(faction)) return;
            if (UpgradeAircraft(faction)) return;
            if (AviationFleetMaintenance.UpgradeCarrier(faction)) return;
            if (AviationInfrastructureAI.Build(faction)) return;
            AviationInfrastructureAI.Raid(faction);
        }

        internal static int TodayOrdinal()
        {
            TIDateTime date = TITimeState.Now();
            return (int)new DateTime(date.year, date.month, date.day).Subtract(new DateTime(1, 1, 1)).TotalDays;
        }

        private static bool MaintainCarriers(TIFactionState faction, bool severeOnly = false)
        {
            List<AviationHost> hosts = AircraftTransfer.Hosts(faction);
            foreach (AviationHost carrier in hosts.Where(h => !h.IsAirport && h.Stock != null))
            {
                if (severeOnly && !AviationFleetMaintenance.ShipNeedsService(carrier.Ship, true)) continue;
                if (carrier.Stock.hangars.SelectMany(h => h.aircraft).Any(a => a.receptionDays > 0 ||
                    !String.IsNullOrEmpty(a.deployedBattleId))) continue;
                // Transfer already-paid airframes before spending resources on new ones.
                if (carrier.Stock.hangars.Any(h => h.aircraft.Count < 4 || h.aircraft.Any(a => a.requiresRebuild)))
                    foreach (AviationHost airport in hosts.Where(h => h.IsAirport && h.Stock != null))
                    {
                        List<string> ids = AircraftTransfer.BestFit(faction, airport.Id, carrier.Id, 4);
                        // Leave a four-aircraft defensive flight at the supplying base.
                        if (ids.Count == 0 || airport.Stock.hangars.Sum(h => h.aircraft.Count(a => a.Ready)) - ids.Count < 4) continue;
                        AircraftTransfer.Execute(faction, AircraftTransfer.Quote(faction, airport.Id, carrier.Id, ids));
                        Main.Log("[Aviation AI] Transferred aircraft to " + carrier.Id); return true;
                    }
                if (CarrierInventory.HasServiceJob(carrier.Id)) continue;
                TIHabState hab; string reason;
                if (!CarrierService.Yard(carrier.Ship, null, out hab, out reason)) continue;
                try
                {
                    AircraftServiceQuote quote = CarrierService.Quote(carrier.Ship, faction);
                    if (!Affordable(faction, quote.NativeCost)) continue;
                    CarrierService.Start(carrier.Ship, faction, quote);
                    Main.Log("[Aviation AI] Paid fleet aircraft servicing " + carrier.Id); return true;
                }
                catch (InvalidOperationException) { }
            }
            return false;
        }

        private static bool ProduceAircraft(TIFactionState faction)
        {
            foreach (TIHabModuleState module in GameStateManager.IterateByClass<TIHabModuleState>()
                .Where(m => m.ref_faction == faction && StationHangars.IsBuilding(m) && StationHangars.Working(m)))
            {
                if (CarrierInventory.HasServiceJob(module.ID.ToString())) continue;
                int tier = Enumerable.Range(1, StationHangars.Tier(module) + 1)
                    .Where(t => AviationDesignAI.AffordableFlight(faction, AircraftDesignLibrary.Current(faction, t))).DefaultIfEmpty(0).Max();
                if (tier == 0) continue;
                CarrierComplement stock = CarrierInventory.PeekComplement(module.ID.ToString());
                int ready = stock == null ? 0 : stock.hangars.Sum(h => h.aircraft.Count(a => !a.requiresRebuild));
                bool threatened = module.hab.ref_naturalSpaceObject != null &&
                    AirportSortieScope.Targets(faction, module.hab.ref_naturalSpaceObject).Any(t => Hostile(faction, t.ref_faction));
                int target = threatened ? StationHangars.Capacity(module) : Math.Min(8, StationHangars.Capacity(module));
                if (ready >= target) continue;
                try
                {
                    // Existing stock is rebuilt from each lost aircraft's saved
                    // design by Quote; tier only chooses an empty airport's first standard.
                    StationAircraftQuote quote = StationHangars.Quote(module, tier, Math.Min(4, target - ready));
                    if (!Affordable(faction, quote.Cost)) continue;
                    StationHangars.Start(module, quote);
                    Main.Log("[Aviation AI] Paid airport production " + module.ID + " count " + quote.Count); return true;
                }
                catch (InvalidOperationException) { }
            }
            return false;
        }

        private static bool UpgradeAircraft(TIFactionState faction)
        {
            foreach (AviationHost host in AircraftTransfer.Hosts(faction).Where(h => h.Stock != null))
            {
                int ready = host.Stock.hangars.Sum(h => h.aircraft.Count(a => a.Ready));
                if (ready < 8) continue;
                foreach (int tier in host.Stock.hangars.Select(h => h.tier).Distinct())
                {
                    try
                    {
                        AircraftRefitQuote quote = AircraftRefitService.Quote(faction, host.Id, tier, Math.Min(4, ready / 2));
                        if (!Affordable(faction, quote.Cost)) continue;
                        AircraftRefitService.Start(faction, quote);
                        Main.Log("[Aviation AI] Paid aircraft refit " + host.Id); return true;
                    }
                    catch (InvalidOperationException) { }
                }
            }
            return false;
        }

        internal static bool Hostile(TIFactionState faction, TIFactionState target)
        { return target != null && !target.permanentAlly(faction) &&
            (faction.AI_AtWarWithFaction(target) || target.AI_AtWarWithFaction(faction)); }

        internal static TISpaceShipTemplate CarrierCandidate(TIFactionState faction, FactionGoal_Fleet goal, TISpaceShipTemplate original)
        {
            if (!Enabled(faction) || goal == null || original == null || !original.combatant ||
                original.hullTemplate.noShipyardBuild || CarrierHullIdentity.IsCarrier(original.hullTemplate)) return original;
            if (goal.GetDesiredAssaultCombatValue() > 0 || goal.GetPrimaryShipRole() == ShipRole.EarthSurveillance ||
                goal.GetPrimaryShipRole() == ShipRole.InnerSystemColonyShip || goal.GetPrimaryShipRole() == ShipRole.OuterSystemColonyShip)
                return original;
            List<TISpaceShipTemplate> planned = goal.PendingShipTemplates().ToList();
            if (goal.assignedFleet != null) planned.AddRange(goal.assignedFleet.ships.Select(s => s.template));
            planned.AddRange(goal.pendingFleets.SelectMany(f => f.ships.Select(s => s.template)));
            if (planned.Any(d => CarrierHullIdentity.IsCarrier(d.hullTemplate)) || planned.Count(d => d.combatant) < 3) return original;
            TISpaceShipTemplate carrier = AviationDesignAI.Carrier(faction, goal);
            if (carrier == null || !carrier.CanFulfillGoal(goal) ||
                faction.AvailableMissionControlMinusFutureUsage < carrier.hullTemplate.missionControl ||
                !Affordable(faction, carrier.spaceResourceConstructionCost(false, null))) return original;
            return carrier;
        }
    }

    [HarmonyPatch(typeof(TIFactionState), "ShipConstructionQueueDailyUpdate")]
    internal static class AviationStrategyDaily
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(TIFactionState __instance)
        { try { AviationStrategyAI.Daily(__instance); } catch (Exception e) { Main.Log("[Aviation AI] Deferred decision: " + e); } }
    }

    [HarmonyPatch(typeof(TIFactionState), "GetDesiredShipToBuild")]
    internal static class AviationStrategyFleetCandidate
    {
        private static void Postfix(TIFactionState __instance, FactionGoal_Fleet factionGoal, ref TISpaceShipTemplate __result)
        {
            // This check also applies when strategic aviation is disabled: a
            // saved strike craft is never an independently purchased warship.
            if (Main.Active && __result != null && AircraftIdentity.Tier(__result.hullTemplate) != 0)
            {
                ShipRole requested = __result.role;
                __result = __instance.shipDesigns.Where(d => !d.hullTemplate.noShipyardBuild && !d.Obsolete(__instance) &&
                    d.role == requested && d.CanFulfillGoal(factionGoal)).OrderBy(d => d.dataName, StringComparer.Ordinal).FirstOrDefault();
            }
            try { __result = AviationStrategyAI.CarrierCandidate(__instance, factionGoal, __result); }
            catch (Exception e) { Main.Log("[Aviation AI] Retained native ship candidate: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(TIFactionState), "AddShipToShipyardQueue")]
    internal static class AviationNoIndependentAircraftOrders
    {
        private static bool Prefix(TISpaceShipTemplate shipClass, ref bool __result)
        {
            if (!Main.Active || shipClass == null || AircraftIdentity.Tier(shipClass.hullTemplate) == 0) return true;
            __result = false; return false;
        }
    }
}
