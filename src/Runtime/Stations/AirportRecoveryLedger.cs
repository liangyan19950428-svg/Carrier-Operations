using System;
using System.Linq;
using CarrierOperations.Core;
using CarrierOperations.Runtime.Inventory;

namespace CarrierOperations.Runtime.Stations
{
    // Pure persisted work clock. Construction and replacement keep their paid
    // queues; this clock only restores surviving, unchanged airframes.
    internal static class AirportRecoveryLedger
    {
        internal const int RecoveryDays = 7;

        internal static void Expand(CarrierComplement owner, CarrierBlueprint blueprint, int capacity,
            SavedAircraftDesign design, int supplySchema)
        {
            if (owner == null || blueprint == null || design == null || capacity <= 0 ||
                capacity % HangarState.Capacity != 0 || owner.hangars.Count != blueprint.hangars.Count)
                throw new ArgumentException("Invalid airport expansion.");
            for (int slot = owner.hangars.Count; slot < capacity / HangarState.Capacity; slot++)
            {
                blueprint.hangars.Add(new HangarBlueprint { slot = slot, mateSlot = -1, tier = design.tier, aircraft = design });
                HangarComplement hangar = new HangarComplement { slot = slot, mateSlot = -1, tier = design.tier };
                for (int i = 0; i < HangarState.Capacity; i++) hangar.aircraft.Add(new StoredAircraft {
                    aircraftId = Guid.NewGuid().ToString("N"), installed = design, damage = 1,
                    repairHours = design.constructionHours, requiresRebuild = true,
                    propellantFraction = 0, ammunitionFraction = 0, supplySchema = supplySchema
                });
                owner.hangars.Add(hangar);
            }
        }

        internal static bool Begin(CarrierComplement owner, string battleId, int day)
        {
            if (owner == null || String.IsNullOrEmpty(owner.stationModuleId) ||
                String.IsNullOrEmpty(battleId) || day <= 0) throw new ArgumentException("Invalid airport sortie.");
            if (owner.stationLastSortieBattleId == battleId) return false;
            if (owner.hangars.SelectMany(h => h.aircraft).Any(a => !String.IsNullOrEmpty(a.deployedBattleId)))
                throw new InvalidOperationException("Airport wave must settle before recovery starts.");
            owner.stationLastSortieBattleId = battleId;
            owner.stationRecoveryDays = RecoveryDays;
            owner.stationRecoveryLastDay = day;
            return true;
        }

        internal static bool AdvanceDay(CarrierComplement owner, int day, bool operational)
        {
            if (owner.stationRecoveryDays == 0 || day <= owner.stationRecoveryLastDay) return false;
            // Paused days are consumed, never saved as work for the return of power.
            owner.stationRecoveryLastDay = day;
            if (!operational || owner.hangars.SelectMany(h => h.aircraft)
                .Any(a => !String.IsNullOrEmpty(a.deployedBattleId))) return false;
            owner.stationRecoveryDays--;
            if (owner.stationRecoveryDays != 0) return false;
            foreach (StoredAircraft aircraft in owner.hangars.SelectMany(h => h.aircraft))
            {
                if (aircraft.requiresRebuild || aircraft.pending != null || aircraft.refitHours != 0) continue;
                aircraft.damage = 0;
                aircraft.repairHours = 0;
                aircraft.supplyHours = 0;
                aircraft.propellantFraction = 1;
                aircraft.ammunitionFraction = 1;
                aircraft.supplyResources.Clear();
            }
            return true;
        }
    }
}
