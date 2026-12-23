using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using CarrierOperations.Core;
using CarrierOperations.Runtime.Deployment;
using CarrierOperations.Runtime.Persistence;
using CarrierOperations.Runtime.Stations;
using PavonisInteractive.TerraInvicta;

namespace CarrierOperations.Runtime.Inventory
{
    public sealed class InventoryDeploymentBackend : ICarrierDeploymentBackend
    {
        public IList<CarrierDeploymentOffer> GetOffers(TISpaceCombatState combat, TIFactionState faction)
        {
            List<CarrierDeploymentOffer> result = new List<CarrierDeploymentOffer>();
            if (!Main.Active || !CarrierSaveIntegration.IsCampaignReady || combat == null || faction == null) return result;
            foreach (CarrierPlatformRef host in BattlePlatforms(combat).Where(item =>
                item.Faction == faction && HostSurvives(item, faction.ID.ToString())))
            {
                if (host.StationModule == null && CarrierInventory.ServiceJobs().Any(job => job.shipId == host.HostId)) continue;
                CarrierComplement carrier = CarrierInventory.Complement(host.HostId);
                if (!Matches(host, carrier) || (host.StationModule != null && !StationHangars.SortieReady(host.StationModule, carrier))) continue;
                foreach (HangarComplement hangar in carrier.hangars)
                {
                    if (!Operational(host, hangar)) continue;
                    StoredAircraft first = hangar.aircraft.FirstOrDefault(item => item.Ready);
                    if (first == null) continue;
                    TISpaceShipTemplate design = CarrierInventory.ResolveAircraft(first.installed, faction);
                    result.Add(new CarrierDeploymentOffer {
                        Carrier = host.Carrier, StationModule = host.StationModule, OwnerFaction = faction,
                        HangarSlot = hangar.slot, Tier = hangar.tier,
                        AvailableCount = hangar.aircraft.Count(item => item.Ready &&
                            item.installed.nativeDesignId == first.installed.nativeDesignId),
                        DesignDisplayName = design.fullClassName
                    });
                }
            }
            return result;
        }

        public bool TryReserve(TISpaceCombatState combat, IList<CarrierLaunchSelection> selections,
            out CarrierDeploymentReservation reservation, out string reason)
        {
            reservation = null;
            reason = null;
            if (!Main.Active || !CarrierSaveIntegration.IsCampaignReady || combat == null ||
                (!combat.combatOccurs && !CarrierDeployment.PrecombatReservationAllowed(combat)) || selections == null || selections.Count == 0)
            { reason = CarrierOperations.Runtime.UI.AviationText.Choose("交战尚未确定或没有出击选择。", "The engagement is not ready, or no aircraft have been selected."); return false; }
            CarrierDeploymentReservation proposed = new CarrierDeploymentReservation {
                Token = Guid.NewGuid().ToString("N"), Combat = combat, Batches = new List<CarrierLaunchBatch>()
            };
            try
            {
                List<TISpaceShipState> participating = BattleShips(combat);
                List<TIHabModuleState> stationParticipants = StationHangars.BattleModules(combat);
                proposed.Participants = participating.ToList();
                proposed.StationParticipants = stationParticipants.ToList();
                CarrierInventory.Transaction(delegate(InventoryDocument state)
                {
                    string factionId = null;
                    string combatId = combat.ID.ToString();
                    HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
                    InventoryWave wave = new InventoryWave { token = proposed.Token, combatId = combatId };
                    HashSet<string> readyPlatforms = new HashSet<string>();
                    foreach (CarrierLaunchSelection selection in selections)
                    {
                        if (selection == null || !selection.Valid || selection.PlatformDestroyed ||
                            (selection.Carrier != null ? !participating.Contains(selection.Carrier) :
                                !stationParticipants.Contains(selection.StationModule)) ||
                            selection.Count < 1 || selection.Count > HangarState.Capacity)
                            throw new InvalidOperationException(CarrierOperations.Runtime.UI.AviationText.Choose("无效的载机平台或出击数量。", "Invalid aircraft host or sortie quantity."));
                        CarrierPlatformRef host = Snapshot(selection.Carrier, selection.StationModule);
                        if (selection.Faction != host.Faction || combat.factions == null || !combat.factions.Contains(host.Faction) ||
                            !HostSurvives(host, host.Faction.ID.ToString()))
                            throw new InvalidOperationException(CarrierOperations.Runtime.UI.AviationText.Choose("载机平台的所属派系已经改变。", "The aircraft host has changed faction."));
                        string owner = host.Faction.ID.ToString();
                        if (factionId != null && owner != factionId)
                            throw new InvalidOperationException(CarrierOperations.Runtime.UI.AviationText.Choose("只能选择本派系的飞机，请重新选择出击数量。", "Select aircraft belonging to your faction, then confirm the sortie again."));
                        factionId = owner;
                        string carrierId = host.HostId;
                        if (host.StationModule == null && state.serviceJobs.Any(job => job.shipId == carrierId))
                            throw new InvalidOperationException(CarrierOperations.Runtime.UI.AviationText.Choose("载机平台的飞机整备任务尚未完成。", "Aircraft servicing at this host has not finished."));
                        if (!seen.Add(carrierId + "/" + selection.HangarSlot))
                            throw new InvalidOperationException(CarrierOperations.Runtime.UI.AviationText.Choose("同一机库被重复选择。", "The same hangar was selected more than once."));
                        CarrierComplement carrier = state.carriers.FirstOrDefault(item => item.shipId == carrierId);
                        if (!Matches(host, carrier) || (host.StationModule != null && !readyPlatforms.Contains(carrierId) && !StationHangars.SortieReady(host.StationModule, carrier)))
                            throw new InvalidOperationException(CarrierOperations.Runtime.UI.AviationText.Choose("此舰船或航空设施的飞机尚未准备就绪，请先完成建造或整备。", "Aircraft at this ship or airbase are not ready. Complete construction or servicing first."));
                        readyPlatforms.Add(carrierId);
                        HangarComplement hangar = carrier.hangars.FirstOrDefault(item => item.slot == selection.HangarSlot);
                        if (hangar == null || !Operational(host, hangar))
                            throw new InvalidOperationException(CarrierOperations.Runtime.UI.AviationText.Choose("机库无法运作。", "The hangar is not operational."));
                        StoredAircraft first = hangar.aircraft.FirstOrDefault(item => item.Ready);
                        if (first == null) throw new InvalidOperationException(CarrierOperations.Runtime.UI.AviationText.Choose("机库没有可出动飞机。", "The hangar has no aircraft ready to launch."));
                        List<StoredAircraft> ready = hangar.aircraft.Where(item => item.Ready &&
                            item.installed.nativeDesignId == first.installed.nativeDesignId).Take(selection.Count).ToList();
                        if (ready.Count != selection.Count) throw new InvalidOperationException(CarrierOperations.Runtime.UI.AviationText.Choose("可用飞机不足。", "Not enough aircraft are available."));
                        if (state.serviceJobs.Any(job => job.shipId == carrierId &&
                            ready.Any(a => job.aircraftIds.Contains(a.aircraftId))))
                            throw new InvalidOperationException(CarrierOperations.Runtime.UI.AviationText.Choose("所选飞机仍在建造或整备，完成后才能出击。", "Selected aircraft are still being built or serviced and cannot launch yet."));
                        TISpaceShipTemplate design = CarrierInventory.ResolveAircraft(first.installed, host.Faction);
                        proposed.Batches.Add(new CarrierLaunchBatch { Carrier = host.Carrier,
                            StationModule = host.StationModule, OwnerFaction = host.Faction,
                            HangarSlot = selection.HangarSlot, Count = ready.Count, Design = design });
                        for (int i = 0; i < ready.Count; i++)
                        {
                            ready[i].deployedBattleId = combatId;
                            ready[i].launched = false;
                            wave.flights.Add(new InventoryFlight { carrierId = carrierId, hangarSlot = hangar.slot,
                                aircraftIndex = i, aircraftId = ready[i].aircraftId });
                        }
                    }
                    wave.factionId = factionId;
                    if (state.waves.Any(item => item.combatId == combatId && item.factionId == factionId))
                        throw new InvalidOperationException(CarrierOperations.Runtime.UI.AviationText.Choose("本场战斗的飞机出击计划已提交，不能再次出动。", "The aircraft wave has already been committed to this battle. A second wave is not available."));
                    state.waves.Add(wave);
                });
                reservation = proposed;
                Refresh(proposed.Batches.Select(item => item.Carrier));
                return true;
            }
            catch (Exception error)
            {
                // Only DTO validation mutates the ledger, and that commit is atomic.
                // Refresh is deliberately nonthrowing after a successful commit.
                reason = error.Message;
                return false;
            }
        }

        public bool TryMarkLaunched(CarrierDeploymentReservation reservation, CarrierLaunchBatch batch,
            int aircraftIndex, out string reason)
        {
            return SetLaunchState(reservation, batch, aircraftIndex, true, out reason);
        }

        public bool TryUnmarkLaunched(CarrierDeploymentReservation reservation, CarrierLaunchBatch batch,
            int aircraftIndex, out string reason)
        {
            return SetLaunchState(reservation, batch, aircraftIndex, false, out reason);
        }

        private static bool SetLaunchState(CarrierDeploymentReservation reservation, CarrierLaunchBatch batch,
            int aircraftIndex, bool launched, out string reason)
        {
            reason = null;
            try
            {
                if (reservation == null || reservation.Combat == null || batch == null ||
                    String.IsNullOrEmpty(batch.HostId) || batch.Faction == null || reservation.Batches == null ||
                    !reservation.Batches.Contains(batch) || aircraftIndex < 0 || aircraftIndex >= batch.Count)
                    throw new InvalidOperationException("Missing aircraft launch reservation.");
                CarrierInventory.Transaction(delegate(InventoryDocument state)
                {
                    InventoryWave wave = state.waves.SingleOrDefault(x => x.token == reservation.Token);
                    if (wave == null || wave.settled || wave.combatId != reservation.Combat.ID.ToString())
                        throw new InvalidOperationException("Aircraft launch wave is unavailable.");
                    if (wave.factionId != batch.Faction.ID.ToString())
                        throw new InvalidOperationException("Aircraft launch owner changed after reservation.");
                    string carrierId = batch.HostId;
                    InventoryFlight flight = wave.flights.SingleOrDefault(x => x.carrierId == carrierId &&
                        x.hangarSlot == batch.HangarSlot && x.aircraftIndex == aircraftIndex);
                    if (flight == null) throw new InvalidOperationException("Aircraft launch does not match its reservation.");
                    CarrierComplement owner = state.carriers.Single(x => x.shipId == carrierId);
                    HangarComplement hangar = owner.hangars.Single(x => x.slot == batch.HangarSlot);
                    if (launched && (!HostSurvives(batch, wave.factionId) || !Matches(batch, owner) || !Operational(batch, hangar)))
                        throw new InvalidOperationException("Aircraft platform is no longer available for launch.");
                    StoredAircraft aircraft = hangar.aircraft.Single(x => x.aircraftId == flight.aircraftId);
                    if (aircraft.deployedBattleId != wave.combatId)
                        throw new InvalidOperationException("Reserved aircraft changed before launch.");
                    aircraft.launched = launched;
                });
                Refresh(new[] { batch.Carrier });
                return true;
            }
            catch (Exception error) { reason = error.Message; return false; }
        }

        public void Complete(CarrierDeploymentReservation reservation, IList<CarrierAircraftOutcome> outcomes, bool cancelled)
        {
            if (reservation == null || reservation.Combat == null || String.IsNullOrEmpty(reservation.Token))
                throw new ArgumentException("Missing carrier sortie reservation.");
            // Native postcombat code has already split/recombined fleets by the
            // cleanup hook. Eligibility comes from the pre-launch participant set.
            List<CarrierPlatformRef> participants = (reservation.Participants ?? new List<TISpaceShipState>())
                .Where(ship => ship != null).Distinct().Select(ship => Snapshot(ship, null)).ToList();
            participants.AddRange((reservation.StationParticipants ?? new List<TIHabModuleState>())
                .Where(module => module != null).Distinct().Select(module => Snapshot(null, module)));
            List<TISpaceShipState> refresh = participants.Select(item => item.Carrier).ToList();
            if (reservation.Batches != null) refresh.AddRange(reservation.Batches.Select(item => item.Carrier));
            CarrierInventory.Transaction(delegate(InventoryDocument state)
            {
                InventoryWave wave = state.waves.FirstOrDefault(item => item.token == reservation.Token);
                if (wave == null) return; // repeated cancellation
                if (wave.combatId != reservation.Combat.ID.ToString())
                    throw new InvalidOperationException("Sortie belongs to a different battle.");
                if (wave.settled) return;
                Dictionary<string, CarrierPlatformRef> sources = new Dictionary<string, CarrierPlatformRef>(StringComparer.Ordinal);
                foreach (CarrierLaunchBatch batch in reservation.Batches ?? new List<CarrierLaunchBatch>())
                {
                    if (batch == null || String.IsNullOrEmpty(batch.HostId) || batch.Faction == null ||
                        batch.Faction.ID.ToString() != wave.factionId)
                        throw new InvalidOperationException("Reserved aircraft platform identity is unavailable.");
                    CarrierPlatformRef previous;
                    if (sources.TryGetValue(batch.HostId, out previous) && !previous.SameHost(batch))
                        throw new InvalidOperationException("Conflicting reserved platform identities.");
                    // Preserve the launch owner's reference, even if a station
                    // changes faction before the return/expense calculation.
                    sources[batch.HostId] = new CarrierPlatformRef { Carrier = batch.Carrier,
                        StationModule = batch.StationModule, OwnerFaction = batch.Faction };
                }
                if (!cancelled && (outcomes == null || outcomes.Count != wave.flights.Count))
                    throw new InvalidOperationException("Every launched aircraft needs exactly one outcome.");
                Dictionary<string, CarrierAircraftOutcome> results = new Dictionary<string, CarrierAircraftOutcome>(StringComparer.Ordinal);
                Dictionary<string, bool> carrierDeaths = new Dictionary<string, bool>(StringComparer.Ordinal);
                if (!cancelled)
                    foreach (CarrierAircraftOutcome outcome in outcomes)
                    {
                        if (outcome == null || String.IsNullOrEmpty(outcome.HostId) ||
                            !UnitFraction(outcome.SystemDamageFraction) || !UnitFraction(outcome.ExpendedAmmoFraction) ||
                            !UnitFraction(outcome.ExpendedPropellantFraction))
                            throw new InvalidOperationException("Invalid carrier aircraft outcome.");
                        CarrierPlatformRef source;
                        if (!sources.TryGetValue(outcome.HostId, out source) || !source.SameHost(outcome) ||
                            (outcome.OwnerFaction != null && outcome.OwnerFaction != source.Faction))
                            throw new InvalidOperationException("Aircraft outcome does not match its launch platform.");
                        string key = FlightKey(outcome.HostId, outcome.HangarSlot, outcome.AircraftIndex);
                        string carrierId = outcome.HostId;
                        bool previousDeath;
                        if (carrierDeaths.TryGetValue(carrierId, out previousDeath) && previousDeath != outcome.CarrierDestroyed)
                            throw new InvalidOperationException("Conflicting carrier survival results.");
                        carrierDeaths[carrierId] = outcome.CarrierDestroyed;
                        if (results.ContainsKey(key)) throw new InvalidOperationException("Duplicate aircraft outcome.");
                        results.Add(key, outcome);
                    }
                // Validate the entire result set before performing any settlement.
                foreach (InventoryFlight flight in wave.flights)
                    if (!sources.ContainsKey(flight.carrierId) || (!cancelled &&
                        !results.ContainsKey(FlightKey(flight.carrierId, flight.hangarSlot, flight.aircraftIndex))))
                        throw new InvalidOperationException("Aircraft result does not match its reservation.");
                if (!cancelled)
                    foreach (KeyValuePair<string, CarrierPlatformRef> source in sources)
                    {
                        CarrierComplement complement = state.carriers.FirstOrDefault(item => item.shipId == source.Key);
                        if (!HostSurvives(source.Value, wave.factionId) || !Matches(source.Value, complement))
                            carrierDeaths[source.Key] = true;
                    }
                List<Tuple<StoredAircraft, string>> displaced = new List<Tuple<StoredAircraft, string>>();
                HashSet<string> flownSurvivors = new HashSet<string>(StringComparer.Ordinal);
                foreach (InventoryFlight flight in wave.flights)
                {
                    CarrierComplement carrier = state.carriers.Single(item => item.shipId == flight.carrierId);
                    HangarComplement hangar = carrier.hangars.Single(item => item.slot == flight.hangarSlot);
                    StoredAircraft aircraft = hangar.aircraft.Single(item => item.aircraftId == flight.aircraftId);
                    if (aircraft.deployedBattleId != wave.combatId)
                        throw new InvalidOperationException("Aircraft is not deployed in the reserved battle.");
                    bool actuallyLaunched = aircraft.launched;
                    aircraft.deployedBattleId = null;
                    aircraft.launched = false;
                    if (cancelled) continue;
                    CarrierAircraftOutcome outcome = results[FlightKey(flight.carrierId, flight.hangarSlot, flight.aircraftIndex)];
                    if (outcome.WasLaunched != actuallyLaunched)
                        throw new InvalidOperationException("Aircraft result disagrees with its actual launch state.");
                    CarrierPlatformRef source = sources[flight.carrierId];
                    bool carrierAlive = !carrierDeaths[flight.carrierId];
                    if (!outcome.WasLaunched)
                    {
                        // Aircraft still aboard never receives flight wear or a
                        // replenishment charge, and cannot escape a destroyed carrier.
                        if (!carrierAlive) hangar.aircraft.Remove(aircraft);
                        continue;
                    }
                    TISpaceShipTemplate flownDesign = CarrierInventory.ResolveAircraft(aircraft.installed, source.Faction);
                    CarrierSupply.RecordSortie(aircraft, outcome, outcome.Destroyed
                        ? new Dictionary<string, double>() : CarrierSupply.ExpendedCost(flownDesign, source.Faction, outcome));
                    if (!outcome.Destroyed) flownSurvivors.Add(aircraft.aircraftId);
                    if (!carrierAlive)
                    {
                        hangar.aircraft.Remove(aircraft);
                        if (!outcome.Destroyed) displaced.Add(System.Tuple.Create(aircraft, carrier.factionId));
                    }
                }
                HashSet<string> storedIds = new HashSet<string>(state.carriers.SelectMany(carrier =>
                    carrier.hangars.SelectMany(hangar => hangar.aircraft.Select(aircraft => aircraft.aircraftId))),
                    StringComparer.Ordinal);
                HashSet<string> paidTargets = new HashSet<string>(state.serviceJobs.SelectMany(job => job.aircraftIds),
                    StringComparer.Ordinal);
                HashSet<string> servicedCarriers = new HashSet<string>(state.serviceJobs.Select(job => job.shipId),
                    StringComparer.Ordinal);
                foreach (Tuple<StoredAircraft, string> survivor in displaced)
                {
                    bool transferred = false;
                    // Prefer a physical vacancy anywhere in the eligible fleet
                    // before discarding any unpaid destroyed-aircraft placeholder.
                    for (int pass = 0; pass < 2 && !transferred; pass++)
                    {
                        foreach (CarrierPlatformRef host in participants.OrderBy(item => item.HostId, StringComparer.Ordinal))
                        {
                            bool deadInResults;
                            string shipId = host.HostId;
                            if (!HostSurvives(host, survivor.Item2) || servicedCarriers.Contains(shipId) ||
                                (carrierDeaths.TryGetValue(shipId, out deadInResults) && deadInResults)) continue;
                            CarrierComplement candidate = state.carriers.FirstOrDefault(item => item.shipId == shipId);
                            if (!Matches(host, candidate) || candidate.factionId != survivor.Item2 ||
                                (host.StationModule != null && candidate.hangars.SelectMany(h => h.aircraft)
                                    .Any(a => !String.IsNullOrEmpty(a.deployedBattleId)))) continue;
                            foreach (HangarComplement hangar in candidate.hangars.OrderBy(item => item.slot))
                            {
                                if (!Operational(host, hangar)) continue;
                                int destination = HangarTransfer.FindSlot(hangar, survivor.Item1,
                                    servicedCarriers.Contains(shipId), pass == 1, storedIds, paidTargets);
                                if (destination < 0) continue;
                                if (destination == hangar.aircraft.Count)
                                {
                                    survivor.Item1.flightNumber = InventoryCallsigns.FirstFreeNumber(hangar);
                                    hangar.aircraft.Add(survivor.Item1);
                                }
                                else
                                {
                                    // A rescued aircraft takes the receiving berth's
                                    // callsign; other aircraft keep their own numbers.
                                    survivor.Item1.flightNumber = hangar.aircraft[destination].flightNumber;
                                    storedIds.Remove(hangar.aircraft[destination].aircraftId);
                                    hangar.aircraft[destination] = survivor.Item1;
                                }
                                storedIds.Add(survivor.Item1.aircraftId);
                                transferred = true;
                                break;
                            }
                            if (transferred) break;
                        }
                    }
                    // No compatible surviving same-battle platform: aircraft is lost.
                }
                if (!cancelled)
                {
                    state.serviceJobs.RemoveAll(job => carrierDeaths.ContainsKey(job.shipId) && carrierDeaths[job.shipId]);
                    foreach (CarrierComplement dead in state.carriers.Where(item =>
                        carrierDeaths.ContainsKey(item.shipId) && carrierDeaths[item.shipId]))
                        foreach (HangarComplement hangar in dead.hangars)
                            hangar.aircraft.Clear(); // aircraft left aboard a destroyed carrier are also lost
                    // Transfer first: the receiving carrier supplies the recovered
                    // aircraft. Only this battle's flown survivors consume reserve.
                    foreach (CarrierPlatformRef host in participants.Where(item => item.Carrier != null))
                    {
                        TISpaceShipState ship = host.Carrier;
                        bool deadInResults;
                        string shipId = host.HostId;
                        if (!HostSurvives(host, wave.factionId) || ship.systemsDepowered ||
                            (carrierDeaths.TryGetValue(shipId, out deadInResults) && deadInResults)) continue;
                        CarrierComplement carrier = state.carriers.FirstOrDefault(x => x.shipId == shipId);
                        if (!Matches(host, carrier) || servicedCarriers.Contains(shipId)) continue;
                        CarrierSupply.ResupplySurvivors(carrier, carrier.hangars.Where(h => Operational(ship, h))
                            .SelectMany(h => h.aircraft).Where(a => flownSurvivors.Contains(a.aircraftId)));
                    }
                    // Airports restore stock on their own effective-day clock.
                    // Settle after every flight's deployed flag has been cleared,
                    // including survivors transferred into a compatible airport.
                    HashSet<string> airportReturns = new HashSet<string>(outcomes.Where(o => o.WasLaunched && o.StationModule != null)
                        .Select(o => o.HostId), StringComparer.Ordinal);
                    foreach (CarrierComplement airport in state.carriers.Where(c => !String.IsNullOrEmpty(c.stationModuleId) &&
                        c.hangars.SelectMany(h => h.aircraft).Any(a => flownSurvivors.Contains(a.aircraftId)))) airportReturns.Add(airport.shipId);
                    foreach (string moduleId in airportReturns) StationHangars.SettleSortie(state, moduleId, wave.combatId);
                }
                if (cancelled) state.waves.Remove(wave);
                else wave.settled = true;
            });
            Refresh(refresh);
        }

        internal static List<TISpaceShipState> BattleShips(TISpaceCombatState combat)
        {
            return combat == null || combat.fleets == null ? new List<TISpaceShipState>() :
                combat.fleets.Where(fleet => fleet != null && fleet.ships != null)
                    .SelectMany(fleet => fleet.ships).Where(ship => ship != null).Distinct().ToList();
        }

        private static CarrierPlatformRef Snapshot(TISpaceShipState ship, TIHabModuleState module)
        {
            return new CarrierPlatformRef { Carrier = ship, StationModule = module,
                OwnerFaction = ship != null ? ship.faction : module == null ? null : module.ref_faction };
        }

        private static List<CarrierPlatformRef> BattlePlatforms(TISpaceCombatState combat)
        {
            List<CarrierPlatformRef> result = BattleShips(combat).Select(ship => Snapshot(ship, null)).ToList();
            result.AddRange(StationHangars.BattleModules(combat).Select(module => Snapshot(null, module)));
            return result;
        }

        private static bool HostSurvives(CarrierPlatformRef host, string owner)
        {
            if (host == null || !host.Valid || host.PlatformDestroyed || String.IsNullOrEmpty(owner)) return false;
            TIFactionState currentOwner = host.Carrier != null ? host.Carrier.faction : host.StationModule.ref_faction;
            return currentOwner != null && currentOwner.ID.ToString() == owner && host.Faction == currentOwner;
        }

        private static bool Matches(CarrierPlatformRef host, CarrierComplement complement)
        {
            if (host == null || complement == null || host.HostId != complement.shipId || host.Faction == null ||
                complement.factionId != host.Faction.ID.ToString()) return false;
            if (host.StationModule != null) return StationHangars.Matches(host.StationModule, complement);
            return host.Carrier != null && String.IsNullOrEmpty(complement.stationModuleId) &&
                complement.carrierDesignId == host.Carrier.template.dataName;
        }

        private static bool Operational(CarrierPlatformRef host, HangarComplement hangar)
        {
            return host != null && (host.Carrier != null ? Operational(host.Carrier, hangar) :
                host.StationModule != null && StationHangars.Operational(host.StationModule, hangar));
        }

        internal static bool Operational(TISpaceShipState ship, HangarComplement hangar)
        {
            if (ship == null || ship.ShipDestroyed() || ship.systemsDepowered || ship.utilityModules == null) return false;
            ModuleDataEntry main = ship.utilityModules.FirstOrDefault(item => item.slotIndex == hangar.slot);
            if (main == null || main.moduleTemplateName != "CO_HangarT" + hangar.tier || ship.GetPartFunction(main) <= 0f)
                return false;
            if (hangar.mateSlot == -1) return true;
            // Keep the old service module's damage meaningful on already-built
            // paired hangars; loading this update must not repair an old module.
            ModuleDataEntry service = ship.utilityModules.FirstOrDefault(item => item.slotIndex == hangar.mateSlot);
            return service != null && service.moduleTemplateName == "CO_HangarServiceT" + hangar.tier &&
                ship.GetPartFunction(service) > 0f;
        }

        private static bool UnitFraction(float value)
        {
            return !Single.IsNaN(value) && !Single.IsInfinity(value) && value >= 0f && value <= 1f;
        }
        private static string FlightKey(string carrier, int slot, int index) { return carrier + "/" + slot + "/" + index; }
        private static void Refresh(IEnumerable<TISpaceShipState> ships)
        {
            foreach (TISpaceShipState ship in ships.Where(item => item != null).Distinct())
            {
                try { CarrierEconomics.RefreshShip(ship); }
                catch (Exception error) { Main.Log("Carrier payload refresh failed: " + error.Message); }
            }
        }
    }
}
