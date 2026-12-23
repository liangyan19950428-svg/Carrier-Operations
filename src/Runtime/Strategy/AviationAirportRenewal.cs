using System;
using System.Collections.Generic;
using System.Linq;
using CarrierOperations.Core;
using CarrierOperations.Runtime.Designer;
using CarrierOperations.Runtime.Inventory;
using CarrierOperations.Runtime.Logistics;
using CarrierOperations.Runtime.Maintenance;
using CarrierOperations.Runtime.Stations;
using PavonisInteractive.TerraInvicta;

namespace CarrierOperations.Runtime.Strategy
{
    internal static class AviationAirportRenewal
    {
        internal static bool Renew(TIFactionState faction)
        {
            foreach (AviationHost host in AircraftTransfer.Hosts(faction).Where(h => h.IsAirport && h.Stock != null &&
                StationHangars.Working(h.Module) && h.Stock.stationRecoveryDays == 0))
            {
                InventoryDocument before = CarrierInventory.Snapshot();
                if (before.serviceJobs.Any(j => j.shipId == host.Id) || before.aircraftRefits.Any(j => j.ownerId == host.Id)) continue;
                var all = host.Stock.hangars.SelectMany(h => h.aircraft).ToList();
                if (all.Any(a => a.receptionDays > 0 || a.pending != null || a.refitHours > 0 || !String.IsNullOrEmpty(a.deployedBattleId))) continue;
                int ready = all.Count(a => a.Ready);
                if (ready < 8) continue;
                int tier = Enumerable.Range(1, StationHangars.Tier(host.Module) + 1)
                    .Where(t => AircraftDesignLibrary.Current(faction, t) != null).DefaultIfEmpty(0).Max();
                HangarComplement old = host.Stock.hangars.Where(h => h.tier < tier && h.aircraft.Count == 4 && h.aircraft.All(a => a.Ready))
                    .OrderBy(h => h.tier).ThenBy(h => h.slot).FirstOrDefault();
                if (old == null || ready - 4 < Math.Max(4, (ready + 1) / 2)) continue;

                // Preflight the exact new design and complete replacement price
                // before retiring anything. One transaction combines retirement,
                // changed airframe and paid production; errors keep the old flight.
                SavedAircraftDesign design = AircraftRefitService.Freeze(faction, AircraftDesignLibrary.Current(faction, tier));
                TIResourcesCost cost = NativeCost(design.resources.ToDictionary(p => p.Key, p => p.Value * 4));
                if (!AviationStrategyAI.Affordable(faction, cost)) continue;
                Dictionary<string, double> refund = AircraftRefitService.RetirementRefund(faction, old.aircraft);
                TIResourcesCost salvage = NativeCost(refund);
                HashSet<string> ids = new HashSet<string>(old.aircraft.Select(a => a.aircraftId));
                const string label = "Aircraft Generation Replacement";
                CarrierInventory.TransactionWithPayment(doc => {
                    CarrierComplement stock = doc.carriers.First(c => c.shipId == host.Id);
                    HangarComplement hangar = stock.hangars.First(h => h.slot == old.slot);
                    if (!StationHangars.Matches(host.Module, stock) || stock.stationRecoveryDays != 0 ||
                        hangar.aircraft.Count != 4 || !hangar.aircraft.All(a => ids.Contains(a.aircraftId) && a.Ready) ||
                        doc.serviceJobs.Any(j => j.shipId == host.Id) || doc.aircraftRefits.Any(j => j.ownerId == host.Id))
                        throw new InvalidOperationException("Airbase changed before aircraft generation replacement.");
                    HangarBlueprint blueprint = doc.blueprints.First(b => b.designId == stock.carrierDesignId)
                        .hangars.First(h => h.slot == hangar.slot);
                    hangar.tier = tier; blueprint.tier = tier; blueprint.aircraft = design;
                    foreach (StoredAircraft aircraft in hangar.aircraft)
                    {
                        aircraft.installed = design; aircraft.requiresRebuild = true; aircraft.damage = 1;
                        aircraft.repairHours = design.constructionHours; aircraft.supplyHours = 0;
                        aircraft.supplyResources.Clear(); aircraft.supplySchema = CarrierSupply.Schema;
                        aircraft.propellantFraction = 0; aircraft.ammunitionFraction = 0;
                    }
                    AircraftServiceJob job = new AircraftServiceJob { jobId = "station-service-" + Guid.NewGuid().ToString("N"),
                        shipId = host.Id, factionId = faction.ID.ToString(), habId = host.Module.hab.ID.ToString(),
                        lastProcessedDay = CarrierService.Today(), aircraftIds = ids.ToList() };
                    foreach (ResourceValue resource in cost.resourceCosts) job.paidResources[resource.resource.ToString()] = resource.value;
                    doc.serviceJobs.Add(job);
                }, () => {
                    if (!StationHangars.Working(host.Module) || host.Module.ref_faction != faction ||
                        !AviationStrategyAI.Affordable(faction, cost)) throw new InvalidOperationException("Airbase replacement unavailable or unaffordable.");
                    CompensatedPayment.Run(faction.resources, cost.resourceCosts.Select(r => r.resource)
                        .Union(salvage.resourceCosts.Select(r => r.resource)), faction.Transactions, label, () => {
                            cost.PayCost(faction, label);
                            foreach (ResourceValue value in salvage.resourceCosts)
                                faction.AddToCurrentResource(value.value, value.resource, false, label);
                        });
                });
                Main.Log("[Aviation AI] Paid generation replacement of one flight at " + host.Id);
                return true;
            }
            return false;
        }

        private static TIResourcesCost NativeCost(IDictionary<string, double> resources)
        {
            TIResourcesCost cost = new TIResourcesCost();
            foreach (var item in resources)
            {
                FactionResource kind;
                if (!Enum.TryParse(item.Key, out kind) || !TIResourcesCost.spaceResources.Contains(kind) ||
                    Double.IsNaN(item.Value) || Double.IsInfinity(item.Value) || item.Value < 0 || item.Value > Single.MaxValue)
                    throw new InvalidOperationException("Invalid aircraft generation replacement price.");
                if (item.Value > 0) cost.AddCost(kind, (float)item.Value, false);
            }
            return cost;
        }
    }
}
