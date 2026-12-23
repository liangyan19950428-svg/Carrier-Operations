using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using CarrierOperations.Runtime.Deployment;
using CarrierOperations.Runtime.Inventory;
using CarrierOperations.Runtime.Stations;
using HarmonyLib;
using PavonisInteractive.TerraInvicta;

namespace CarrierOperations.Runtime.Strategy
{
    internal static class AviationInfrastructureAI
    {
        internal static bool Build(TIFactionState faction)
        {
            if (!faction.UnlockedSpaceResources || !faction.AnyAvailableMissionControl) return false;
            List<TIHabState> habs = GameStateManager.IterateByClass<TIHabState>()
                .Where(h => h.faction == faction && !h.decommissioning && !h.underAssault && !h.underBombardment &&
                    !AirportCombatStatus.IsEngaged(h)).OrderByDescending(h => h.CompletedShipyards().Count()).ThenBy(h => h.ID.ToString()).ToList();
            // A faction expands support deliberately, rather than installing an
            // airport at every small outpost. At least one per colonized body.
            foreach (TIHabState hab in habs)
            {
                List<TIHabModuleState> airports = StationHangars.Modules(hab);
                if (airports.Count > 0)
                {
                    TIHabModuleState current = airports[0];
                    if (!current.active || current.underConstruction || !current.CanUpgrade(faction)) continue;
                    CarrierComplement stock = CarrierInventory.PeekComplement(current.ID.ToString());
                    if (stock == null || stock.hangars.Sum(h => h.aircraft.Count(a => !a.requiresRebuild)) < StationHangars.Capacity(current) * 3 / 4) continue;
                    TIHabModuleTemplate upgrade = hab.AllowedModules(faction).FirstOrDefault(m => StationHangars.Tier(m.dataName) > 0 && m.UpgradesFrom == current.moduleTemplate);
                    if (upgrade != null)
                    {
                        int deficit = -(hab.NetPower(true, false) + upgrade.ProspectivePower(hab) - current.ModulePower());
                        if (deficit > 0)
                        { if (PowerFirst(hab, deficit, 1)) return true; }
                        else if (BuildAt(hab, current, upgrade, true)) return true;
                    }
                    continue;
                }
                if (habs.Any(other => other != hab && other.ref_naturalSpaceObject == hab.ref_naturalSpaceObject &&
                    other.IsBase == hab.IsBase && StationHangars.Modules(other).Count > 0) && !hab.CompletedShipyards().Any()) continue;
                string desired = hab.IsBase ? "CO_SurfaceAirbaseT" : "CO_OrbitalAirbaseT";
                TIHabModuleTemplate airport = hab.AllowedModules(faction).Where(m => m.dataName.StartsWith(desired, StringComparison.Ordinal))
                    .OrderByDescending(m => m.tier).FirstOrDefault();
                if (airport == null) continue;
                List<TIHabModuleState> empty = hab.sectors.Where(s => s.faction == faction).SelectMany(s => s.habModules)
                    .Where(m => m.empty && !m.underConstruction && !m.decommissioning && !m.destroyed).ToList();
                if (empty.Count == 0) continue;
                TIHabModuleState airportSlot = empty.FirstOrDefault(m => m.sector.ValidModuleForSlot(airport, m.sector.habModules.IndexOf(m)));
                if (airportSlot == null) continue;
                if (hab.NetPower(true, false) + airport.ProspectivePower(hab) < 0)
                {
                    // Power first, but reserve another free slot for the airport.
                    if (empty.Count < 2) continue;
                    if (PowerFirst(hab, -(hab.NetPower(true, false) + airport.ProspectivePower(hab)), 2, airportSlot)) return true;
                }
                else if (BuildAt(hab, airportSlot, airport, false)) return true;
            }
            return false;
        }

        private static bool PowerFirst(TIHabState hab, int deficit, int requiredFreeSlots, TIHabModuleState reservedSlot = null)
        {
            var empty = hab.sectors.Where(s => s.faction == hab.faction).SelectMany(s => s.habModules)
                .Where(m => m.empty && !m.underConstruction && !m.decommissioning && !m.destroyed).ToList();
            if (empty.Count < requiredFreeSlots) return false;
            // Future power includes construction, so an already-paid generator
            // prevents another order on the next decision date.
            foreach (TIHabModuleTemplate power in hab.AllowedModules(hab.faction)
                .Where(m => m.powerSource && m.ProspectivePower(hab) >= deficit)
                .OrderBy(m => m.CostFromSpace(hab.faction, hab, false, false).resourceCosts.Sum(r => r.value)))
                foreach (TIHabModuleState slot in empty.Where(s => s != reservedSlot))
                    if (BuildAt(hab, slot, power, false)) return true;
            return false;
        }

        private static bool BuildAt(TIHabState hab, TIHabModuleState slot, TIHabModuleTemplate template, bool upgrade)
        {
            TISectorState sector = slot.sector;
            int index = sector.habModules.IndexOf(slot);
            if (!hab.AllowedModules(hab.faction).Contains(template) || index < 0 || !sector.ValidModuleForSlot(template, index) ||
                hab.NetPower(true, false) + template.ProspectivePower(hab) - (upgrade ? slot.ModulePower() : 0) < 0) return false;
            TIResourcesCost cost = template.CostFromSpace(hab.faction, hab, upgrade, false);
            if (!AviationStrategyAI.Affordable(hab.faction, cost)) return false;
            hab.InitiateModuleConstruction(sector, index, template, cost);
            Main.Log("[Aviation AI] Purchased facility " + template.dataName + " at " + hab.ID);
            return true;
        }

        internal static void Raid(TIFactionState faction)
        {
            if (GameStateManager.IterateByClass<TISpaceCombatState>().Any(c => !c.archived) || GameControl.spaceCombat.HasActiveState()) return;
            foreach (TINaturalSpaceObjectState body in GameStateManager.IterateByClass<TIHabState>().Where(h => h.faction == faction &&
                StationHangars.Modules(h).Any(AirportSortieScope.Ready)).Select(h => h.ref_naturalSpaceObject).Distinct())
            {
                foreach (TIGameState target in AirportSortieScope.Targets(faction, body).Where(t => AviationStrategyAI.Hostile(faction, t.ref_faction)))
                {
                    List<CarrierDeploymentOffer> offers = AirportSortieSelection.Offers(faction, target);
                    int budget = Math.Min(AirportSortieSelection.Budget(faction, target), offers.Sum(o => o.AvailableCount) / 2);
                    if (budget < 4) continue;
                    List<CarrierLaunchSelection> plan = new List<CarrierLaunchSelection>();
                    double strength = 0;
                    foreach (CarrierDeploymentOffer offer in offers)
                    {
                        int count = Math.Min(budget, offer.AvailableCount);
                        if (count <= 0) break;
                        CarrierComplement owner = CarrierInventory.PeekComplement(offer.HostId);
                        StoredAircraft first = owner.hangars.First(h => h.slot == offer.HangarSlot).aircraft.First(a => a.Ready);
                        strength += count * CombatRating.AircraftCombatRating.AircraftValue(CarrierInventory.ResolveAircraft(first.installed, faction));
                        plan.Add(new CarrierLaunchSelection { StationModule = offer.StationModule, OwnerFaction = faction,
                            HangarSlot = offer.HangarSlot, Count = count });
                        budget -= count;
                    }
                    float opposition = target.ref_fleet != null ? target.ref_fleet.SpaceCombatValue() :
                        target.ref_hab != null ? target.ref_hab.SpaceCombatValue() : Single.MaxValue;
                    // Strength is only the attack gate, never the purchase score.
                    if (strength < Math.Max(1, opposition) * 1.5) continue;
                    AirportSortieSelection.Launch(faction, body, target, plan, false);
                    Main.Log("[Aviation AI] Airport attack on " + target.ID + " with " + plan.Sum(p => p.Count) + " aircraft.");
                    return;
                }
            }
        }
    }

    [HarmonyPatch]
    internal static class AviationResearchPriorities
    {
        private static readonly HashSet<string> prerequisites = new HashSet<string>(StringComparer.Ordinal);
        private static bool initialized;

        private static IEnumerable<MethodBase> TargetMethods()
        {
            Type evaluator = typeof(AIEvaluators);
            return AccessTools.GetDeclaredMethods(evaluator).Where(m => m.Name == "ScoreTech" && m.ReturnType == typeof(float)).Cast<MethodBase>();
        }

        private static void Walk(string name)
        {
            if (!prerequisites.Add(name)) return;
            TIProjectTemplate project = TemplateManager.Find<TIProjectTemplate>(name);
            TITechTemplate tech = TemplateManager.Find<TITechTemplate>(name);
            IEnumerable<string> parents = project != null ? project.prereqs : tech != null ? tech.prereqs : null;
            if (parents != null) foreach (string parent in parents) Walk(parent);
        }

        private static void Postfix(object[] __args, ref float __result)
        {
            if (__result <= 0 || Single.IsInfinity(__result) || Single.IsNaN(__result)) return;
            TIFactionState faction = __args.OfType<TIFactionState>().FirstOrDefault();
            if (!AviationStrategyAI.Enabled(faction) || !faction.UnlockedSpaceResources) return;
            TIDataTemplate subject = __args.OfType<TIDataTemplate>().FirstOrDefault();
            if (subject == null) return;
            if (!initialized)
            {
                foreach (TIProjectTemplate p in TIGlobalResearchState.GetAllProjects().Where(p => p.dataName.StartsWith("CO_Project_", StringComparison.Ordinal))) Walk(p.dataName);
                initialized = true;
            }
            // Native SelectProject uses MinBy(ScoreTech): lower is preferred.
            // Keep legality/forced choices intact and lower only positive scores.
            if (subject.dataName.StartsWith("CO_Project_", StringComparison.Ordinal)) __result *= 0.5f;
            else if (prerequisites.Contains(subject.dataName)) __result /= 1.2f;
        }

        internal static void Reset() { prerequisites.Clear(); initialized = false; }
    }

    [HarmonyPatch(typeof(GameStateManager), "ClearAllGameStates")]
    internal static class AviationResearchReset
    { private static void Prefix() { AviationResearchPriorities.Reset(); } }
}
