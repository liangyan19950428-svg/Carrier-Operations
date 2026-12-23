using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CarrierOperations.Core;

namespace CarrierOperations.Runtime.Inventory
{
    // Only transaction drafts are assigned. Read/UI paths must never consume a name.
    internal static class InventoryCallsigns
    {
        internal static void AssignNew(InventoryDocument document, IList<string> catalog)
        {
            foreach (IGrouping<string, CarrierComplement> faction in document.carriers.GroupBy(c => c.factionId))
            {
                List<string> registry;
                if (!document.callsignReservations.TryGetValue(faction.Key, out registry))
                {
                    registry = new List<string>();
                    document.callsignReservations.Add(faction.Key, registry);
                }
                HashSet<string> used = new HashSet<string>(registry, StringComparer.OrdinalIgnoreCase);
                foreach (CarrierComplement carrier in faction.OrderBy(c => c.shipId, StringComparer.Ordinal))
                    foreach (HangarComplement hangar in carrier.hangars.OrderBy(h => h.slot))
                    {
                        if (String.IsNullOrEmpty(hangar.callsign))
                        {
                            hangar.callsign = SquadronCallsigns.Allocate(catalog, used);
                            registry.Add(hangar.callsign);
                        }
                        foreach (StoredAircraft aircraft in hangar.aircraft)
                            if (aircraft.flightNumber == 0) aircraft.flightNumber = FirstFreeNumber(hangar);
                    }
            }
        }

        internal static int FirstFreeNumber(HangarComplement hangar)
        {
            for (int number = 1; number <= HangarState.Capacity; number++)
                if (!hangar.aircraft.Any(a => a.flightNumber == number)) return number;
            throw new InvalidOperationException("No free aircraft callsign number in the hangar.");
        }

        internal static string FlightName(InventoryDocument document, string token,
            string hostId, int hangarSlot, int selectedIndex)
        {
            InventoryWave wave = document.waves.FirstOrDefault(w => w.token == token && !w.settled);
            InventoryFlight flight = wave == null ? null : wave.flights.FirstOrDefault(f =>
                f.carrierId == hostId && f.hangarSlot == hangarSlot && f.aircraftIndex == selectedIndex);
            CarrierComplement owner = document.carriers.FirstOrDefault(c => c.shipId == hostId);
            HangarComplement hangar = owner == null ? null : owner.hangars.FirstOrDefault(h => h.slot == hangarSlot);
            StoredAircraft aircraft = hangar == null || flight == null ? null :
                hangar.aircraft.FirstOrDefault(a => a.aircraftId == flight.aircraftId);
            if (aircraft == null) throw new InvalidOperationException("Reserved aircraft callsign was not found.");
            return SquadronCallsigns.AircraftName(hangar.callsign, aircraft.flightNumber);
        }

        internal static void Validate(InventoryDocument document)
        {
            if (document.callsignReservations == null || document.callsignReservations.Count > 1000)
                throw new InvalidDataException("Invalid squadron callsign registry.");
            Dictionary<string, HashSet<string>> reserved = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, List<string>> entry in document.callsignReservations)
            {
                if (String.IsNullOrEmpty(entry.Key) || entry.Value == null || entry.Value.Count > 1000000)
                    throw new InvalidDataException("Invalid faction callsign reservations.");
                HashSet<string> names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string name in entry.Value)
                    if (!SquadronCallsigns.ValidName(name) || !names.Add(name))
                        throw new InvalidDataException("Invalid or duplicate reserved squadron callsign.");
                reserved.Add(entry.Key, names);
            }
            HashSet<string> assigned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (CarrierComplement carrier in document.carriers)
                foreach (HangarComplement hangar in carrier.hangars)
                {
                    HashSet<string> registry;
                    if (!reserved.TryGetValue(carrier.factionId, out registry) ||
                        !registry.Contains(hangar.callsign ?? "") || !assigned.Add(carrier.factionId + "/" + hangar.callsign))
                        throw new InvalidDataException("Missing or duplicate squadron callsign assignment.");
                    HashSet<int> numbers = new HashSet<int>();
                    foreach (StoredAircraft aircraft in hangar.aircraft)
                        if (aircraft.flightNumber < 1 || aircraft.flightNumber > HangarState.Capacity ||
                            !numbers.Add(aircraft.flightNumber))
                            throw new InvalidDataException("Invalid or duplicate aircraft callsign number.");
                }
        }
    }
}
