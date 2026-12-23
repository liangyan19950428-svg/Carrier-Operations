using System;
using System.Collections.Generic;
using System.Linq;

namespace CarrierOperations.Runtime.Inventory
{
    // Exposes membership tests only: callers cannot edit the cached sets.
    internal sealed class AircraftReservationIndex
    {
        private readonly HashSet<string> aircraft = new HashSet<string>(StringComparer.Ordinal);
        private readonly HashSet<string> carriers = new HashSet<string>(StringComparer.Ordinal);
        internal AircraftReservationIndex(InventoryDocument doc)
        {
            foreach (AircraftServiceJob job in doc.serviceJobs) aircraft.UnionWith(job.aircraftIds);
            foreach (AircraftRefitOrder job in doc.aircraftRefits)
                foreach (AircraftRefitLine line in job.lines) aircraft.Add(line.aircraftId);
            foreach (CarrierOperations.Runtime.Logistics.CarrierRefitOrder job in doc.carrierRefits) carriers.Add(job.shipId);
        }
        internal bool Contains(string aircraftId) { return aircraft.Contains(aircraftId); }
        internal bool CarrierLocked(string shipId) { return carriers.Contains(shipId); }
    }

    public static partial class CarrierInventory
    {
        private static long reservationRevision = -1;
        private static AircraftReservationIndex reservationIndex;
        // Borrowed records are immutable after Commit. These internal views must
        // never be mutated; all writes still pass through the transaction API.
        internal static List<CarrierComplement> BorrowComplements(string factionId)
        {
            return Read(doc => doc.carriers.Where(c => c.factionId == factionId).ToList());
        }

        internal static bool HasCarrierRefit(string shipId)
        {
            return shipId != null && Read(doc => ReservedAircraft(doc).CarrierLocked(shipId));
        }

        internal static AircraftReservationIndex ReservedAircraft(InventoryDocument doc)
        {
            lock (Gate)
            {
                // Only the committed immutable document can be cached. Detached
                // transaction drafts may change their orders in place.
                if (!Object.ReferenceEquals(doc, document)) return new AircraftReservationIndex(doc);
                if (reservationIndex == null || reservationRevision != revision)
                {
                    reservationIndex = new AircraftReservationIndex(doc);
                    reservationRevision = revision;
                }
                return reservationIndex;
            }
        }
    }
}
