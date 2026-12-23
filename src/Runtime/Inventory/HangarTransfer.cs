using System;
using System.Collections.Generic;
using CarrierOperations.Core;

namespace CarrierOperations.Runtime.Inventory
{
    /// <summary>Pure data-only receiver selection. Does not mutate either aircraft or inventory.</summary>
    public static class HangarTransfer
    {
        // Returns Count for append, an existing rebuild-only slot for replacement,
        // or -1. World/faction/module eligibility is checked by the caller first.
        public static int FindSlot(HangarComplement receiver, StoredAircraft survivor,
            bool hasActiveServiceJob, bool allowRebuildReplacement,
            ISet<string> existingAircraftIds, ISet<string> paidAircraftIds)
        {
            if (existingAircraftIds == null || paidAircraftIds == null)
                throw new ArgumentNullException("Aircraft identity and paid-job sets are required.");
            if (hasActiveServiceJob || receiver == null || receiver.aircraft == null || survivor == null ||
                survivor.installed == null || survivor.requiresRebuild ||
                !String.IsNullOrEmpty(survivor.deployedBattleId) || String.IsNullOrEmpty(survivor.aircraftId) ||
                receiver.tier != survivor.installed.tier || receiver.aircraft.Count > HangarState.Capacity ||
                existingAircraftIds.Contains(survivor.aircraftId) || paidAircraftIds.Contains(survivor.aircraftId))
                return -1;
            HashSet<string> localIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (StoredAircraft aircraft in receiver.aircraft)
                if (aircraft == null || String.IsNullOrEmpty(aircraft.aircraftId) ||
                    !localIds.Add(aircraft.aircraftId) || aircraft.aircraftId == survivor.aircraftId) return -1;
            if (receiver.aircraft.Count < HangarState.Capacity) return receiver.aircraft.Count;
            if (!allowRebuildReplacement) return -1;
            for (int index = 0; index < receiver.aircraft.Count; index++)
            {
                StoredAircraft placeholder = receiver.aircraft[index];
                if (placeholder.requiresRebuild && String.IsNullOrEmpty(placeholder.deployedBattleId) &&
                    !paidAircraftIds.Contains(placeholder.aircraftId)) return index;
            }
            return -1;
        }
    }
}
