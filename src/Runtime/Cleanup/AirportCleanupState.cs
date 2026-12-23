using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using CarrierOperations.Core;
using Newtonsoft.Json;

namespace CarrierOperations.Runtime.Inventory
{
    [JsonObject(ItemRequired = Required.Always)]
    public sealed class AirportCleanupState
    {
        public Dictionary<string, int> nextDates = new Dictionary<string, int>(StringComparer.Ordinal);
        public Dictionary<string, CleanupMonthlyPublicity> publicity = new Dictionary<string, CleanupMonthlyPublicity>(StringComparer.Ordinal);
        public string firstFactionId = "";
        public int firstDate;
        public bool firstRewarded;
        public bool firstEventQueued;

        public void Validate()
        {
            if (nextDates == null || publicity == null || nextDates.Count > 100000 || publicity.Count > 1000)
                throw new InvalidDataException("Invalid orbital cleanup ledger.");
            foreach (KeyValuePair<string, int> entry in nextDates)
            {
                string[] parts = entry.Key.Split('/');
                if (parts.Length != 2 || !Id(parts[0]) || !Id(parts[1]) || !OrbitalCleanupRules.ValidDate(entry.Value))
                    throw new InvalidDataException("Invalid orbital cleanup cooldown.");
            }
            foreach (KeyValuePair<string, CleanupMonthlyPublicity> entry in publicity)
            {
                CleanupMonthlyPublicity value = entry.Value;
                if (!Id(entry.Key) || value == null || value.month < 101 || value.month / 100 > 9999 ||
                    value.month % 100 < 1 || value.month % 100 > 12 || value.tenths < 0 || value.tenths > 5)
                    throw new InvalidDataException("Invalid orbital cleanup publicity.");
            }
            bool claimed = !String.IsNullOrEmpty(firstFactionId);
            if (claimed != firstRewarded || (claimed && (!Id(firstFactionId) || !OrbitalCleanupRules.ValidDate(firstDate))) ||
                (!claimed && (firstDate != 0 || firstEventQueued)))
                throw new InvalidDataException("Invalid first orbital cleanup achievement.");
        }
        private static bool Id(string value)
        {
            int id;
            return Int32.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out id) && id > 0 &&
                id.ToString(CultureInfo.InvariantCulture) == value;
        }
    }
    [JsonObject(ItemRequired = Required.Always)]
    public sealed class CleanupMonthlyPublicity
    {
        public int month;
        public int tenths;
    }
}
