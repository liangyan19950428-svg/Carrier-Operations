using System;
using System.Collections.Generic;
using System.Linq;
using CarrierOperations.Core;

namespace CarrierOperations.Runtime.Inventory
{
    // Operates only on a detached load/reconcile candidate. This is a work-rate
    // rebalance, not a blueprint refit, material refund, or free repair.
    internal static class AircraftConstructionWork
    {
        internal static void Upgrade(InventoryDocument document)
        {
            if (document == null) throw new ArgumentNullException("document");
            List<StoredAircraft> aircraft = document.carriers.SelectMany(c => c.hangars)
                .SelectMany(h => h.aircraft).Distinct().ToList();
            List<SavedAircraftDesign> snapshots = document.blueprints.SelectMany(b => b.hangars).Select(h => h.aircraft)
                .Concat(aircraft.Select(a => a.installed))
                .Concat(aircraft.Where(a => a.pending != null).Select(a => a.pending)).Distinct().ToList();
            // SavedAircraftDesign retains reference equality. Capture ratios
            // before changing shared snapshots, including blueprint/airframe aliases.
            Dictionary<SavedAircraftDesign, double> ratios = new Dictionary<SavedAircraftDesign, double>();
            foreach (SavedAircraftDesign snapshot in snapshots)
            {
                if (snapshot.constructionRevision < 0 || snapshot.constructionRevision > AircraftConstructionRules.Revision)
                    throw new InvalidOperationException("Unsupported aircraft construction revision.");
                ratios.Add(snapshot, snapshot.constructionRevision == 0 ? AircraftConstructionRules.LegacyRatio(snapshot.tier) : 1.0);
            }
            foreach (StoredAircraft item in aircraft)
            {
                double ratio = ratios[item.installed];
                item.repairHours *= ratio;
                // CarrierSupply.RecordSortie prices servicing work as a fraction
                // of installed constructionHours, so retain its completion ratio.
                item.supplyHours *= ratio;
                // Refit hours are an independently quoted accumulated work debt
                // (AircraftState.QueueRefit), not a known construction fraction.
                // Leave that debt and its pending equipment unchanged.
            }
            foreach (SavedAircraftDesign snapshot in snapshots)
            {
                snapshot.constructionHours *= ratios[snapshot];
                snapshot.constructionRevision = AircraftConstructionRules.Revision;
            }
            // Older airport orders retained already delivered airframes until
            // the entire batch finished. Release those IDs on load too; otherwise
            // an old partially completed order still prevents their first sortie.
            // Shipyard/carrier orders keep their existing ownership semantics.
            foreach (AircraftServiceJob job in document.serviceJobs.ToList())
            {
                CarrierComplement owner = document.carriers.FirstOrDefault(c => c.shipId == job.shipId);
                if (owner == null || String.IsNullOrEmpty(owner.stationModuleId)) continue;
                HashSet<string> delivered = new HashSet<string>(owner.hangars.SelectMany(h => h.aircraft)
                    .Where(a => a.Ready).Select(a => a.aircraftId), StringComparer.Ordinal);
                job.aircraftIds.RemoveAll(id => delivered.Contains(id));
                if (job.aircraftIds.Count == 0) document.serviceJobs.Remove(job);
            }
        }
    }
}
