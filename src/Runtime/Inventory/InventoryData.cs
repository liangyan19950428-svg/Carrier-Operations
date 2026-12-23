using System;
using System.Collections.Generic;
using CarrierOperations.Core;
using Newtonsoft.Json;

namespace CarrierOperations.Runtime.Inventory
{
    // Explicit data-only save schema. No CLR type names or Unity/game references.
    [JsonObject(ItemRequired = Required.Always)]
    public sealed class InventoryDocument
    {
        public int schemaVersion;
        public List<CarrierBlueprint> blueprints = new List<CarrierBlueprint>();
        public List<CarrierComplement> carriers = new List<CarrierComplement>();
        public List<InventoryWave> waves = new List<InventoryWave>();
        public List<AircraftServiceJob> serviceJobs = new List<AircraftServiceJob>();
        public List<AircraftRefitOrder> aircraftRefits = new List<AircraftRefitOrder>();
        public List<CarrierOperations.Runtime.Logistics.CarrierRefitOrder> carrierRefits = new List<CarrierOperations.Runtime.Logistics.CarrierRefitOrder>();
        public Dictionary<string, int> aviationAiLastDays = new Dictionary<string, int>(StringComparer.Ordinal);
        public Dictionary<string, int> aviationAiRecoveryLastDays = new Dictionary<string, int>(StringComparer.Ordinal);
        // Reserved for the entire campaign, even after a carrier/airport is lost.
        public Dictionary<string, List<string>> callsignReservations = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        [JsonProperty(Required = Required.Default)]
        public AirportCleanupState airportCleanup = new AirportCleanupState();
    }

    [JsonObject(ItemRequired = Required.Always)]
    public sealed class CarrierBlueprint
    {
        [JsonProperty(Required = Required.Default)] public string stationModuleId;
        [JsonProperty(Required = Required.Default)] public string stationGeneration;
        public string designId;
        public string factionId;
        public List<HangarBlueprint> hangars = new List<HangarBlueprint>();
    }

    [JsonObject(ItemRequired = Required.Always)]
    public sealed class HangarBlueprint
    {
        public int slot;
        public int mateSlot;
        public int tier;
        public SavedAircraftDesign aircraft;
    }

    [JsonObject(ItemRequired = Required.Always)]
    public sealed class SavedAircraftDesign
    {
        public string designId;
        public int revision;
        public int tier;
        public string nativeDesignId;
        public double constructionHours;
        // Missing in pre-rebalance saves. Kept separate from equipment revision
        // so changing production speed never silently refits an installed plane.
        [JsonProperty(Required = Required.Default)] public int constructionRevision;
        public string payload;
        public double wetMassTons;
        public double propellantMassTons;
        // Optional for schema-1 saves from before the physical rebalance. This is
        // a cache revision, never an aircraft design revision or a repair grant.
        [JsonProperty(Required = Required.Default)]
        public int physicsRevision;
        public int missionControl;
        public Dictionary<string, double> resources = new Dictionary<string, double>(StringComparer.Ordinal);

        public DesignSnapshot Snapshot()
        {
            return new DesignSnapshot(designId, revision, tier, nativeDesignId, constructionHours, payload);
        }
    }

    [JsonObject(ItemRequired = Required.Always)]
    public sealed class CarrierComplement
    {
        [JsonProperty(Required = Required.Default)] public string stationModuleId;
        [JsonProperty(Required = Required.Default)] public string stationGeneration;
        [JsonProperty(Required = Required.Default)] public string stationHabId;
        [JsonProperty(Required = Required.Default)] public string stationTemplateName;
        [JsonProperty(Required = Required.Default)] public string stationUpgradeFromName;
        [JsonProperty(Required = Required.Default)] public int stationRecoveryDays;
        [JsonProperty(Required = Required.Default)] public int stationRecoveryLastDay;
        [JsonProperty(Required = Required.Default)] public string stationLastSortieBattleId;
        public int receptionLastDay;
        public string shipId;
        public string factionId;
        public string carrierDesignId;
        public List<HangarComplement> hangars = new List<HangarComplement>();
        [JsonProperty(Required = Required.Default)] public int supplySchema;
        [JsonProperty(Required = Required.Default)] public int resupplyCapacity;
        [JsonProperty(Required = Required.Default)] public int resupplyRemaining;
        [JsonProperty(Required = Required.Default)]
        public Dictionary<string, double> resupplyDebtResources = new Dictionary<string, double>(StringComparer.Ordinal);
    }

    [JsonObject(ItemRequired = Required.Always)]
    public sealed class HangarComplement
    {
        public int slot;
        public int mateSlot;
        public int tier;
        public string callsign = "";
        public List<StoredAircraft> aircraft = new List<StoredAircraft>();
    }

    [JsonObject(ItemRequired = Required.Always)]
    public sealed class StoredAircraft
    {
        public string aircraftId;
        // Stable berth identity, never the selected wave's temporary array index.
        public int flightNumber;
        public SavedAircraftDesign installed;
        [JsonProperty(Required = Required.AllowNull)]
        public SavedAircraftDesign pending;
        public double damage;
        public double repairHours;
        public double refitHours;
        public int receptionDays;
        public bool requiresRebuild;
        public double propellantFraction = 1.0;
        // Physical repair debt is independent of the fuel/ammunition service debt.
        // Old saves retain their conservative original damage unchanged.
        [JsonProperty(Required = Required.Default)] public int supplySchema;
        [JsonProperty(Required = Required.Default)] public double ammunitionFraction = 1.0;
        [JsonProperty(Required = Required.Default)] public double supplyHours;
        [JsonProperty(Required = Required.Default)] public bool launched;
        [JsonProperty(Required = Required.Default)]
        public Dictionary<string, double> supplyResources = new Dictionary<string, double>(StringComparer.Ordinal);
        [JsonProperty(Required = Required.AllowNull)]
        public string deployedBattleId;

        [JsonIgnore]
        public bool Ready
        {
            get { return !requiresRebuild && receptionDays == 0 && String.IsNullOrEmpty(deployedBattleId) && damage == 0 &&
                repairHours == 0 && supplyHours == 0 && refitHours == 0 && pending == null &&
                (supplySchema == 0 || (propellantFraction >= 0.999999 && ammunitionFraction >= 0.999999)); }
        }
    }

    [JsonObject(ItemRequired = Required.Always)]
    public sealed class InventoryWave
    {
        public string token;
        public string combatId;
        public string factionId;
        public bool settled;
        public List<InventoryFlight> flights = new List<InventoryFlight>();
    }

    [JsonObject(ItemRequired = Required.Always)]
    public sealed class InventoryFlight
    {
        public string carrierId;
        public int hangarSlot;
        public int aircraftIndex;
        public string aircraftId;
    }

    [JsonObject(ItemRequired = Required.Always)]
    public sealed class AircraftServiceJob
    {
        public string jobId;
        public string shipId;
        public string factionId;
        public string habId;
        public int lastProcessedDay;
        public List<string> aircraftIds = new List<string>();
        public Dictionary<string, double> paidResources = new Dictionary<string, double>(StringComparer.Ordinal);
    }
}
