using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace CarrierOperations.Core
{
    public sealed class LaunchRequest
    {
        public string CarrierId { get; private set; }
        public string HangarId { get; private set; }
        public int Count { get; private set; }
        public LaunchRequest(string carrierId, string hangarId, int count)
        {
            CarrierId = Guard.Id(carrierId, "carrierId");
            HangarId = Guard.Id(hangarId, "hangarId");
            if (count < 1 || count > HangarState.Capacity) throw new ArgumentOutOfRangeException("count");
            Count = count;
        }
    }

    public sealed class FlightRecord
    {
        internal CarrierState SourceCarrier;
        internal HangarState SourceHangar;
        internal AircraftState Aircraft;
        public string AircraftId { get { return Aircraft.AircraftId; } }
        public string OriginCarrierId { get { return SourceCarrier.CarrierId; } }
        public string OriginHangarId { get { return SourceHangar.HangarId; } }
        public DesignSnapshot Design { get; private set; }
        internal FlightRecord(CarrierState carrier, HangarState hangar, AircraftState aircraft)
        {
            SourceCarrier = carrier; SourceHangar = hangar; Aircraft = aircraft;
            Design = aircraft.InstalledDesign;
        }
    }

    public sealed class FlightOutcome
    {
        public string AircraftId { get; private set; }
        public bool Survived { get; private set; }
        public double DamageFraction { get; private set; }
        public FlightOutcome(string aircraftId, bool survived, double damageFraction)
        {
            AircraftId = Guard.Id(aircraftId, "aircraftId");
            Survived = survived;
            DamageFraction = Guard.Fraction(damageFraction, "damageFraction");
            if (survived && damageFraction == 1)
                throw new ArgumentException("A surviving aircraft must retain some structure.");
        }
    }

    public enum SettlementDisposition { Returned, Transferred, RebuildQueued, Lost }
    public sealed class AircraftSettlement
    {
        public string AircraftId { get; private set; }
        public SettlementDisposition Disposition { get; private set; }
        public string DestinationCarrierId { get; private set; }
        public string DestinationHangarId { get; private set; }
        public double RepairHours { get; private set; }
        internal AircraftSettlement(AircraftState item, SettlementDisposition disposition,
            CarrierState carrier, HangarState hangar)
        {
            AircraftId = item.AircraftId; Disposition = disposition;
            DestinationCarrierId = carrier == null ? null : carrier.CarrierId;
            DestinationHangarId = hangar == null ? null : hangar.HangarId;
            RepairHours = disposition == SettlementDisposition.Lost ? 0 : item.RepairHoursRemaining;
        }
    }

    /// <summary>One instance per battle AND faction, not per carrier. Call from the game thread.</summary>
    public sealed class BattleWaveController
    {
        private readonly List<FlightRecord> flights = new List<FlightRecord>();
        public string BattleId { get; private set; }
        public string FactionId { get; private set; }
        public bool HasLaunched { get; private set; }
        public bool HasSettled { get; private set; }
        public ReadOnlyCollection<FlightRecord> Flights { get { return flights.AsReadOnly(); } }
        public BattleWaveController(string battleId, string factionId)
        {
            BattleId = Guard.Id(battleId, "battleId");
            FactionId = Guard.Id(factionId, "factionId");
        }

        private static List<CarrierState> ValidateCarriers(IEnumerable<CarrierState> source)
        {
            if (source == null) throw new ArgumentNullException("carriers");
            List<CarrierState> result = new List<CarrierState>();
            HashSet<string> carrierIds = new HashSet<string>();
            HashSet<string> aircraftIds = new HashSet<string>();
            foreach (CarrierState carrier in source)
            {
                if (carrier == null || !carrierIds.Add(carrier.CarrierId))
                    throw new ArgumentException("Carrier IDs must be unique.");
                foreach (HangarState hangar in carrier.Hangars)
                    foreach (AircraftState item in hangar.Aircraft)
                        if (!aircraftIds.Add(item.AircraftId))
                            throw new ArgumentException("Aircraft IDs must be globally unique.");
                result.Add(carrier);
            }
            return result;
        }

        public ReadOnlyCollection<FlightRecord> LaunchWave(IEnumerable<LaunchRequest> requests,
            IEnumerable<CarrierState> carriers)
        {
            if (HasLaunched || HasSettled) throw new InvalidOperationException("This battle's launch wave is already spent.");
            if (requests == null) throw new ArgumentNullException("requests");
            List<CarrierState> fleet = ValidateCarriers(carriers);
            List<FlightRecord> proposed = new List<FlightRecord>();
            HashSet<HangarState> selected = new HashSet<HangarState>();
            foreach (LaunchRequest request in requests)
            {
                if (request == null) throw new ArgumentException("A launch request is null.");
                CarrierState carrier = fleet.Find(delegate(CarrierState c) { return c.CarrierId == request.CarrierId; });
                if (carrier == null || !carrier.IsAlive || carrier.BattleId != BattleId || carrier.FactionId != FactionId)
                    throw new InvalidOperationException("Carrier is not eligible for this faction's battle wave.");
                HangarState hangar = null;
                foreach (HangarState candidate in carrier.Hangars)
                    if (candidate.HangarId == request.HangarId) hangar = candidate;
                if (hangar == null || !hangar.IsOperational || !selected.Add(hangar) || hangar.ReadyCount < request.Count)
                    throw new InvalidOperationException("Invalid, repeated, or insufficiently ready hangar.");
                int remaining = request.Count;
                foreach (AircraftState aircraft in hangar.Aircraft)
                    if (aircraft.IsReady && remaining > 0)
                    {
                        proposed.Add(new FlightRecord(carrier, hangar, aircraft));
                        remaining--;
                    }
            }
            if (proposed.Count == 0) throw new InvalidOperationException("A wave must contain at least one aircraft.");
            // Validate the complete request first: a bad final request must not consume the wave.
            foreach (FlightRecord record in proposed) record.Aircraft.Deploy();
            flights.AddRange(proposed);
            HasLaunched = true;
            return Flights;
        }

        public ReadOnlyCollection<AircraftSettlement> SettleBattle(IEnumerable<FlightOutcome> outcomes,
            IEnumerable<CarrierState> carriers)
        {
            if (!HasLaunched || HasSettled) throw new InvalidOperationException("There is no unsettled launch wave.");
            if (outcomes == null) throw new ArgumentNullException("outcomes");
            List<CarrierState> fleet = ValidateCarriers(carriers);
            Dictionary<string, FlightOutcome> results = new Dictionary<string, FlightOutcome>();
            foreach (FlightOutcome outcome in outcomes)
            {
                if (outcome == null || results.ContainsKey(outcome.AircraftId))
                    throw new ArgumentException("Outcome IDs must be unique.");
                results.Add(outcome.AircraftId, outcome);
            }
            if (results.Count != flights.Count) throw new ArgumentException("Every launched aircraft needs exactly one outcome.");
            foreach (FlightRecord flight in flights)
            {
                if (!results.ContainsKey(flight.AircraftId) || !flight.Aircraft.IsDeployed ||
                    !flight.SourceHangar.Aircraft.Contains(flight.Aircraft))
                    throw new InvalidOperationException("The flight ledger and hangar inventory do not match.");
                foreach (CarrierState carrier in fleet)
                    if (carrier.CarrierId == flight.OriginCarrierId && !Object.ReferenceEquals(carrier, flight.SourceCarrier))
                        throw new InvalidOperationException("Restore the wave against the same carrier state objects.");
            }
            List<AircraftSettlement> settlement = new List<AircraftSettlement>();
            foreach (FlightRecord flight in flights)
            {
                FlightOutcome result = results[flight.AircraftId];
                AircraftState aircraft = flight.Aircraft;
                bool sourcePresent = fleet.Contains(flight.SourceCarrier) && flight.SourceCarrier.IsAlive &&
                    flight.SourceCarrier.BattleId == BattleId && flight.SourceCarrier.FactionId == FactionId;
                aircraft.ReturnFromFlight(result.Survived ? result.DamageFraction : 1);
                if (sourcePresent)
                {
                    settlement.Add(new AircraftSettlement(aircraft,
                        result.Survived ? SettlementDisposition.Returned : SettlementDisposition.RebuildQueued,
                        flight.SourceCarrier, flight.SourceHangar));
                    continue;
                }
                flight.SourceHangar.RemoveAircraft(aircraft);
                CarrierState destination = null;
                HangarState destinationHangar = null;
                if (result.Survived)
                {
                    foreach (CarrierState carrier in fleet)
                    {
                        if (!carrier.IsAlive || carrier.FactionId != FactionId || carrier.BattleId != BattleId) continue;
                        foreach (HangarState hangar in carrier.Hangars)
                            if (hangar.CanAccept(aircraft)) { destination = carrier; destinationHangar = hangar; break; }
                        if (destination != null) break;
                    }
                }
                if (destinationHangar != null)
                {
                    destinationHangar.AddAircraft(aircraft);
                    settlement.Add(new AircraftSettlement(aircraft, SettlementDisposition.Transferred, destination, destinationHangar));
                }
                else settlement.Add(new AircraftSettlement(aircraft, SettlementDisposition.Lost, null, null));
            }
            HasSettled = true;
            return settlement.AsReadOnly();
        }

        /// <summary>Restores the one-wave lock. Supply all deployed IDs for an unsettled wave, none after settlement.</summary>
        public static BattleWaveController Restore(string battleId, string factionId, bool hasLaunched,
            bool hasSettled, IEnumerable<string> deployedAircraftIds, IEnumerable<CarrierState> carriers)
        {
            if (hasSettled && !hasLaunched) throw new ArgumentException("A settled wave must have launched.");
            BattleWaveController restored = new BattleWaveController(battleId, factionId);
            List<CarrierState> fleet = ValidateCarriers(carriers);
            if (deployedAircraftIds == null) throw new ArgumentNullException("deployedAircraftIds");
            HashSet<string> ids = new HashSet<string>();
            foreach (string id in deployedAircraftIds)
            {
                Guard.Id(id, "deployedAircraftId");
                if (!ids.Add(id)) throw new ArgumentException("Duplicate deployed aircraft ID.");
                FlightRecord record = null;
                foreach (CarrierState carrier in fleet)
                    foreach (HangarState hangar in carrier.Hangars)
                        foreach (AircraftState aircraft in hangar.Aircraft)
                            if (aircraft.AircraftId == id)
                            {
                                if (carrier.BattleId != battleId || carrier.FactionId != factionId || !aircraft.IsDeployed)
                                    throw new ArgumentException("Restored aircraft does not belong to this battle wave.");
                                record = new FlightRecord(carrier, hangar, aircraft);
                            }
                if (record == null) throw new ArgumentException("Deployed aircraft not found.");
                restored.flights.Add(record);
            }
            if ((!hasLaunched || hasSettled) && ids.Count != 0)
                throw new ArgumentException("Only an active wave may contain deployed aircraft.");
            if (hasLaunched && !hasSettled && ids.Count == 0)
                throw new ArgumentException("An active wave cannot have an empty flight ledger.");
            foreach (CarrierState carrier in fleet)
                if (carrier.BattleId == battleId && carrier.FactionId == factionId)
                    foreach (HangarState hangar in carrier.Hangars)
                        foreach (AircraftState aircraft in hangar.Aircraft)
                            if (aircraft.IsDeployed && !ids.Contains(aircraft.AircraftId))
                                throw new ArgumentException("A deployed aircraft is missing from the flight ledger.");
            restored.HasLaunched = hasLaunched;
            restored.HasSettled = hasSettled;
            return restored;
        }
    }
}
