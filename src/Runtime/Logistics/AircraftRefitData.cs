using System;
using System.Collections.Generic;
using Newtonsoft.Json;

namespace CarrierOperations.Runtime.Inventory
{
    [JsonObject(ItemRequired = Required.Always)]
    public sealed class AircraftRefitOrder
    {
        public string jobId, ownerId, factionId, habId;
        public int lastProcessedDay;
        public List<AircraftRefitLine> lines = new List<AircraftRefitLine>();
    }

    [JsonObject(ItemRequired = Required.Always)]
    public sealed class AircraftRefitLine
    {
        public string aircraftId, originalPayload;
        public SavedAircraftDesign target;
        public double totalHours, remainingHours;
        public bool started;
        public Dictionary<string, double> paidResources = new Dictionary<string, double>(StringComparer.Ordinal);
    }
}
