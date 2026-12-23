using System;
using System.Collections.Generic;
using System.Linq;
using CarrierOperations.Core;
using CarrierOperations.Runtime.Deployment;
using CarrierOperations.Runtime.Inventory;
using CarrierOperations.Runtime.Maintenance;
using CarrierOperations.Runtime.Persistence;
using CarrierOperations.Runtime.Stations;
using CarrierOperations.Runtime.UI;
using HarmonyLib;
using Newtonsoft.Json;
using PavonisInteractive.TerraInvicta;

namespace CarrierOperations.Runtime.Logistics
{
    internal sealed class AviationHost
    {
        internal string Id, Name;
        internal TIFactionState Faction;
        internal TISpaceShipState Ship;
        internal TIHabModuleState Module;
        // Borrowed read-only record. Never mutate outside an inventory transaction.
        internal CarrierComplement Stock;
        internal bool IsAirport { get { return Module != null; } }
    }

    internal sealed class AircraftTransferQuote
    {
        internal string SourceId, DestinationId, FactionId, Fingerprint;
        internal List<string> AircraftIds = new List<string>();
        internal int ReceptionDays;
    }

    internal sealed class TransferCapacity
    {
        internal int Total, Occupied, Reserved, Free, OrderBlocked;
    }

    internal sealed class TransferPreview
    {
        internal TransferCapacity Capacity = new TransferCapacity();
        internal List<string> MovableIds = new List<string>();
        internal List<string> BestFitIds = new List<string>();
        internal List<string> SelectedFitIds = new List<string>();
        internal bool Connected;
        internal int CompatibleAvailable { get { return BestFitIds.Count; } }
        internal int SelectedAccepted { get { return SelectedFitIds.Count; } }
    }

    internal static class AircraftTransfer
    {
        internal const int ReceptionDays = 7;
        private static string L(string zh, string en) { return AviationText.Choose(zh, en); }
        private static void Need(bool value, string zh, string en)
        { if (!value) throw new InvalidOperationException(L(zh, en)); }

        internal static List<AviationHost> Hosts(TIFactionState faction)
        {
            List<AviationHost> result = new List<AviationHost>();
            if (!Main.Active || !CarrierSaveIntegration.IsCampaignReady || faction == null) return result;
            foreach (TIHabState hab in GameStateManager.IterateByClass<TIHabState>())
                if (TIGameState.Valid(hab) && hab.faction == faction)
                    foreach (TIHabModuleState module in StationHangars.Modules(hab))
                        if (StationHangars.IsBuilding(module) && StationHangars.IsPrimary(module))
                            result.Add(new AviationHost { Id = module.ID.ToString(), Name = hab.displayName,
                                Faction = faction, Module = module, Stock = CarrierInventory.PeekComplement(module.ID.ToString()) });
            foreach (CarrierComplement stock in CarrierInventory.BorrowComplements(faction.ID.ToString()).Where(c =>
                String.IsNullOrEmpty(c.stationModuleId)))
            {
                TISpaceShipState ship;
                int id;
                if (Int32.TryParse(stock.shipId, out id) && new GameStateID(id).TryGetState(out ship) &&
                    TIGameState.Valid(ship) && ship.faction == faction && !ship.isDummy && !ship.ShipDestroyed())
                    result.Add(new AviationHost { Id = stock.shipId, Name = ship.displayName,
                        Faction = faction, Ship = ship, Stock = stock });
            }
            return result.OrderBy(h => h.Name, StringComparer.CurrentCulture).ThenBy(h => h.Id).ToList();
        }

        internal static AviationHost Resolve(TIFactionState faction, string id)
        {
            int number;
            if (!Main.Active || !CarrierSaveIntegration.IsCampaignReady || faction == null || !Int32.TryParse(id, out number)) return null;
            TIHabModuleState module;
            GameStateID state = new GameStateID(number);
            if (state.TryGetState(out module) && TIGameState.Valid(module) && module.hab != null &&
                module.hab.faction == faction && StationHangars.IsBuilding(module) && StationHangars.IsPrimary(module))
                return new AviationHost { Id = id, Name = module.hab.displayName, Faction = faction,
                    Module = module, Stock = CarrierInventory.PeekComplement(id) };
            TISpaceShipState ship;
            CarrierComplement stock = CarrierInventory.PeekComplement(id);
            if (stock != null && stock.factionId == faction.ID.ToString() && String.IsNullOrEmpty(stock.stationModuleId) &&
                state.TryGetState(out ship) && TIGameState.Valid(ship) && ship.faction == faction && !ship.isDummy && !ship.ShipDestroyed())
                return new AviationHost { Id = id, Name = ship.displayName, Faction = faction, Ship = ship, Stock = stock };
            return null;
        }

        internal static bool Available(AviationHost host)
        {
            if (host == null) return false;
            if (host.IsAirport) return StationHangars.Working(host.Module);
            return host.Ship != null && host.Ship.fleet != null &&
                !host.Ship.fleet.inCombatOrWaitingForCombat && !host.Ship.fleet.inTransfer && !CarrierRefit.IsLocked(host.Id);
        }

        internal static bool Connected(AviationHost source, AviationHost destination)
        {
            if (source == null || destination == null || source.Id == destination.Id ||
                source.Faction != destination.Faction) return false;
            // Airport/ship transfers only. A common orbit alone is not a dock.
            AviationHost airport = source.IsAirport ? source : destination;
            AviationHost carrier = source.IsAirport ? destination : source;
            if (!airport.IsAirport || carrier.IsAirport || carrier.Ship == null) return false;
            if (!Available(source) || !Available(destination)) return false;
            TISpaceFleetState fleet = carrier.Ship.fleet;
            if (fleet.dockedAtHab && fleet.ref_hab == airport.Module.hab) return true;
            return !fleet.landed && StationHangars.IsSurface(airport.Module) &&
                AirportSortieScope.InRange(airport.Module, fleet.ref_orbit);
        }

        private static bool NeedsFlight(AviationHost a, AviationHost b)
        {
            AviationHost airport = a.IsAirport ? a : b;
            AviationHost carrier = a.IsAirport ? b : a;
            return !(carrier.Ship.fleet.dockedAtHab && carrier.Ship.fleet.ref_hab == airport.Module.hab);
        }

        private static bool Reserved(InventoryDocument doc, string id)
        {
            return doc.serviceJobs.Any(j => j.aircraftIds.Contains(id)) || AircraftRefitService.IsReserved(doc, id);
        }

        // Compact allocation state, never the persisted aircraft records. Both the
        // preview and the committing move use Allocate, so mixed types cannot count
        // the same empty airport squadron several times.
        private sealed class Berths
        {
            internal int Slot, Tier, Occupied, Free, Reserved, OrderBlocked, MaximumTier;
            internal bool CanRetype, Blocked;
            internal Berths Copy() { return (Berths)MemberwiseClone(); }
        }

        private static List<Berths> DestinationBerths(AviationHost target, CarrierComplement stock, AircraftReservationIndex reserved)
        {
            List<Berths> result = new List<Berths>();
            if (target == null) return result;
            if (stock == null)
            {
                if (target.IsAirport)
                    for (int slot = 0; slot < StationHangars.Capacity(target.Module) / HangarState.Capacity; slot++)
                        result.Add(new Berths { Slot = slot, Free = HangarState.Capacity, CanRetype = true,
                            MaximumTier = StationHangars.Tier(target.Module) + 1 });
                return result;
            }
            foreach (HangarComplement hangar in stock.hangars.OrderBy(h => h.slot))
            {
                int occupied = hangar.aircraft.Count(p => !p.requiresRebuild);
                int free = Math.Max(0, HangarState.Capacity - occupied);
                int ordered = hangar.aircraft.Count(p => p.requiresRebuild && reserved.Contains(p.aircraftId));
                bool blocked = hangar.aircraft.Any(p => reserved.Contains(p.aircraftId));
                result.Add(new Berths { Slot = hangar.slot, Tier = hangar.tier, Occupied = occupied,
                    Free = free, Reserved = ordered, OrderBlocked = blocked ? free - ordered : 0,
                    Blocked = blocked, CanRetype = target.IsAirport && occupied == 0 && !blocked,
                    MaximumTier = target.IsAirport ? StationHangars.Tier(target.Module) + 1 : hangar.tier });
            }
            return result;
        }

        private static TransferCapacity Capacity(List<Berths> berths)
        {
            return new TransferCapacity { Total = berths.Count * HangarState.Capacity,
                Occupied = berths.Sum(b => b.Occupied), Reserved = berths.Sum(b => b.Reserved),
                OrderBlocked = berths.Sum(b => b.OrderBlocked), Free = berths.Where(b => !b.Blocked).Sum(b => b.Free) };
        }

        internal static TransferCapacity Capacity(AviationHost destination)
        {
            return CarrierInventory.Read(doc => Capacity(DestinationBerths(destination,
                destination == null ? null : doc.carriers.FirstOrDefault(c => c.shipId == destination.Id),
                CarrierInventory.ReservedAircraft(doc))));
        }

        private static Berths Allocate(List<Berths> berths, int tier)
        {
            // Fill an existing compatible squadron before binding a wholly empty
            // one to a type; this avoids stranding compatible partial capacity.
            Berths match = berths.Where(b => !b.Blocked && b.Free > 0 &&
                (b.Tier == tier || (b.CanRetype && tier <= b.MaximumTier)))
                .OrderBy(b => b.Tier == tier && b.Occupied > 0 ? 0 : b.Tier == tier ? 1 : 2)
                .ThenBy(b => b.Slot).FirstOrDefault();
            if (match == null) return null;
            match.Tier = tier; match.Free--; match.Occupied++; match.CanRetype = false;
            return match;
        }

        private static List<StoredAircraft> Movable(AviationHost source, AviationHost destination,
            CarrierComplement stock, AircraftReservationIndex reserved)
        {
            if (stock == null || stock.stationRecoveryDays > 0) return new List<StoredAircraft>();
            bool needsFlight = NeedsFlight(source, destination);
            return stock.hangars.OrderBy(h => h.slot).SelectMany(h => h.aircraft.OrderBy(p => p.flightNumber))
                .Where(p => !p.requiresRebuild && String.IsNullOrEmpty(p.deployedBattleId) && !p.launched &&
                    p.pending == null && p.refitHours == 0 && p.receptionDays == 0 && !reserved.Contains(p.aircraftId) &&
                    (!needsFlight || p.Ready)).ToList();
        }

        private static List<string> SelectFits(List<Berths> berths, IEnumerable<StoredAircraft> candidates, int maximum)
        {
            List<Berths> working = berths.Select(b => b.Copy()).ToList();
            List<StoredAircraft> ordered = candidates.ToList();
            HashSet<string> accepted = new HashSet<string>(StringComparer.Ordinal);
            // First consume type-specific capacity. Then choose the fullest batches
            // for flexible airport flights, rather than filling one with a lone
            // early aircraft while rejecting a later complete four-aircraft flight.
            List<Berths> fixedBerths = working.Where(b => !b.CanRetype).ToList();
            foreach (StoredAircraft aircraft in ordered)
            {
                if (accepted.Count >= maximum) break;
                if (Allocate(fixedBerths, aircraft.installed.tier) != null) accepted.Add(aircraft.aircraftId);
            }
            while (accepted.Count < maximum)
            {
                List<StoredAircraft> batch = ordered.Where(p => !accepted.Contains(p.aircraftId))
                    .GroupBy(p => p.installed.tier)
                    .Where(group => working.Any(b => !b.Blocked && b.Free > 0 &&
                        (b.Tier == group.Key || (b.CanRetype && group.Key <= b.MaximumTier))))
                    .OrderByDescending(group => Math.Min(HangarState.Capacity, group.Count()))
                    .Select(group => group.Take(HangarState.Capacity).ToList()).FirstOrDefault();
                if (batch == null) break;
                foreach (StoredAircraft aircraft in batch)
                {
                    if (accepted.Count >= maximum) break;
                    if (Allocate(working, aircraft.installed.tier) != null) accepted.Add(aircraft.aircraftId);
                }
            }
            return ordered.Where(p => accepted.Contains(p.aircraftId)).Select(p => p.aircraftId).ToList();
        }

        internal static TransferPreview Preview(TIFactionState faction, string sourceId, string destinationId,
            IEnumerable<string> selectedIds = null)
        {
            AviationHost a = Resolve(faction, sourceId), b = Resolve(faction, destinationId);
            bool connected = Connected(a, b);
            HashSet<string> selected = new HashSet<string>(selectedIds ?? new string[0], StringComparer.Ordinal);
            return CarrierInventory.Read(doc => {
                AircraftReservationIndex reserved = CarrierInventory.ReservedAircraft(doc);
                List<Berths> berths = DestinationBerths(b, doc.carriers.FirstOrDefault(c => c.shipId == destinationId), reserved);
                TransferPreview view = new TransferPreview { Connected = connected, Capacity = Capacity(berths) };
                if (!connected) return view;
                List<StoredAircraft> candidates = Movable(a, b, doc.carriers.FirstOrDefault(c => c.shipId == sourceId), reserved);
                view.MovableIds = candidates.Select(p => p.aircraftId).ToList();
                view.BestFitIds = SelectFits(berths, candidates, 512);
                view.SelectedFitIds = SelectFits(berths, candidates.Where(p => selected.Contains(p.aircraftId)), 512);
                return view;
            });
        }

        internal static List<string> Movable(TIFactionState faction, string sourceId, string destinationId)
        {
            AviationHost a = Resolve(faction, sourceId), b = Resolve(faction, destinationId);
            if (!Connected(a, b)) return new List<string>();
            return CarrierInventory.Read(doc => Movable(a, b, doc.carriers.FirstOrDefault(c => c.shipId == sourceId),
                CarrierInventory.ReservedAircraft(doc)).Select(p => p.aircraftId).ToList());
        }

        internal static List<string> BestFit(TIFactionState faction, string sourceId, string destinationId, int maximum)
        {
            return Preview(faction, sourceId, destinationId).BestFitIds.Take(Math.Max(0, maximum)).ToList();
        }

        internal static AircraftTransferQuote Quote(TIFactionState faction, string sourceId, string destinationId,
            IEnumerable<string> aircraftIds)
        {
            AviationHost a = Resolve(faction, sourceId), b = Resolve(faction, destinationId);
            Need(Connected(a, b), "调拨需要停靠本派系空港，或驻留在地面机场覆盖的交互轨道；双方必须未交战、未航行。",
                "Dock at your faction's airbase, or hold in an interface orbit covered by its surface airbase. Both endpoints must be outside combat and transit.");
            List<string> ids = aircraftIds == null ? new List<string>() : aircraftIds.ToList();
            Need(ids.Count > 0 && ids.Count <= 512 && ids.Distinct().Count() == ids.Count,
                "请选择要调拨的飞机。", "Select aircraft to transfer.");
            Need(a.Stock != null && a.Stock.stationRecoveryDays == 0, "调出机场仍在整备，暂不能调拨。", "The source airbase is still servicing its aircraft.");
            InventoryDocument doc = CarrierInventory.Snapshot();
            string fingerprint = Fingerprint(doc, a, b);
            MoveDraft(doc, a, b, ids);
            CarrierComplement target = doc.carriers.Single(c => c.shipId == b.Id);
            return new AircraftTransferQuote { SourceId = sourceId, DestinationId = destinationId,
                FactionId = faction.ID.ToString(), AircraftIds = ids, Fingerprint = fingerprint,
                ReceptionDays = b.IsAirport ? target.stationRecoveryDays :
                    target.hangars.SelectMany(h => h.aircraft).Max(p => p.receptionDays) };
        }

        private static string Fingerprint(InventoryDocument doc, AviationHost a, AviationHost b)
        {
            return JsonConvert.SerializeObject(new object[] {
                doc.carriers.FirstOrDefault(c => c.shipId == a.Id), doc.carriers.FirstOrDefault(c => c.shipId == b.Id),
                doc.serviceJobs.Where(j => j.shipId == a.Id || j.shipId == b.Id),
                doc.aircraftRefits.Where(j => j.ownerId == a.Id || j.ownerId == b.Id),
                doc.carrierRefits.Where(j => j.shipId == a.Id || j.shipId == b.Id),
                a.IsAirport ? StationHangars.Generation(a.Module) : a.Ship.template.dataName,
                b.IsAirport ? StationHangars.Generation(b.Module) : b.Ship.template.dataName });
        }

        internal static void Execute(TIFactionState faction, AircraftTransferQuote accepted)
        {
            Need(accepted != null && faction != null && accepted.FactionId == faction.ID.ToString(),
                "请先确认调拨方案。", "Review the transfer first.");
            AircraftTransferQuote current = Quote(faction, accepted.SourceId, accepted.DestinationId, accepted.AircraftIds);
            Need(current.Fingerprint == accepted.Fingerprint, "飞机或目的地已变化，请重新选择。", "Aircraft or destination changed. Review the transfer again.");
            AviationHost a = Resolve(faction, current.SourceId), b = Resolve(faction, current.DestinationId);
            CarrierInventory.Transaction(delegate(InventoryDocument doc) {
                Need(Connected(a, b) && Fingerprint(doc, a, b) == current.Fingerprint,
                    "调拨条件已变化，没有移动飞机。", "Transfer conditions changed; no aircraft were moved.");
                MoveDraft(doc, a, b, current.AircraftIds);
            });
            if (a.Ship != null) CarrierEconomics.RefreshShip(a.Ship);
            if (b.Ship != null) CarrierEconomics.RefreshShip(b.Ship);
            Main.Log("[Aircraft logistics] Transferred " + current.AircraftIds.Count + " aircraft: " + a.Id + " -> " + b.Id);
        }

        private static StoredAircraft EmptyBerth(SavedAircraftDesign design, int number)
        {
            return new StoredAircraft { aircraftId = Guid.NewGuid().ToString("N"), flightNumber = number,
                installed = design, requiresRebuild = true, damage = 1, repairHours = design.constructionHours,
                propellantFraction = 0, ammunitionFraction = 0, supplySchema = CarrierSupply.Schema };
        }

        private static CarrierComplement EmptyAirport(InventoryDocument doc, AviationHost target, SavedAircraftDesign design)
        {
            Need(design.tier <= StationHangars.Tier(target.Module) + 1, "目的地不支持这种飞机。", "The destination does not support this aircraft type.");
            CarrierBlueprint blueprint = new CarrierBlueprint { designId = "CO_Station_" + target.Id + "_" + Guid.NewGuid().ToString("N"),
                factionId = target.Faction.ID.ToString(), stationModuleId = target.Id, stationGeneration = StationHangars.Generation(target.Module) };
            CarrierComplement stock = new CarrierComplement { shipId = target.Id, factionId = blueprint.factionId,
                carrierDesignId = blueprint.designId, stationModuleId = target.Id, stationGeneration = blueprint.stationGeneration,
                stationHabId = target.Module.hab.ID.ToString(), stationTemplateName = target.Module.moduleTemplate.dataName,
                supplySchema = CarrierSupply.Schema };
            AirportRecoveryLedger.Expand(stock, blueprint, StationHangars.Capacity(target.Module), design, CarrierSupply.Schema);
            doc.blueprints.Add(blueprint); doc.carriers.Add(stock);
            return stock;
        }

        private static void MoveDraft(InventoryDocument doc, AviationHost source, AviationHost target, List<string> ids)
        {
            CarrierComplement from = doc.carriers.Single(c => c.shipId == source.Id);
            CarrierComplement to = doc.carriers.FirstOrDefault(c => c.shipId == target.Id);
            AircraftReservationIndex reserved = CarrierInventory.ReservedAircraft(doc);
            List<Berths> berths = DestinationBerths(target, to, reserved);
            HashSet<string> wanted = new HashSet<string>(ids, StringComparer.Ordinal);
            List<string> orderedIds = from.hangars.OrderBy(h => h.slot)
                .SelectMany(h => h.aircraft.OrderBy(p => p.flightNumber)).Where(p => wanted.Contains(p.aircraftId))
                .Select(p => p.aircraftId).ToList();
            Need(orderedIds.Count == ids.Count, "所选飞机已变化，请重新选择。", "Selected aircraft changed. Select them again.");
            HashSet<int> changedHangars = new HashSet<int>();
            foreach (string id in orderedIds)
            {
                HangarComplement origin = from.hangars.FirstOrDefault(h => h.aircraft.Any(p => p.aircraftId == id));
                StoredAircraft plane = origin == null ? null : origin.aircraft.FirstOrDefault(p => p.aircraftId == id);
                Need(plane != null && !plane.requiresRebuild && !plane.launched && String.IsNullOrEmpty(plane.deployedBattleId) &&
                    plane.pending == null && plane.refitHours == 0 && plane.receptionDays == 0 && !Reserved(doc, id) &&
                    (!NeedsFlight(source, target) || plane.Ready),
                    "所选飞机正在出击、施工或接收整备，或无法自行飞行。", "A selected aircraft is deployed, ordered for work, in reception, or unable to fly this route.");
                if (to == null) to = EmptyAirport(doc, target, plane.installed);
                Berths allocated = Allocate(berths, plane.installed.tier);
                Need(allocated != null, "目的地没有足够的兼容空机位；已付款订单占用机位。", "Not enough compatible free berths. Paid orders reserve their berths.");
                HangarComplement receiver = to.hangars.Single(h => h.slot == allocated.Slot);
                if (receiver.tier != plane.installed.tier)
                {
                    // Defence in depth: allocator and committing mutation agree
                    // that only an entirely empty, unreserved airport flight can change type.
                    Need(target.IsAirport && plane.installed.tier <= StationHangars.Tier(target.Module) + 1 &&
                        receiver.aircraft.All(p => p.requiresRebuild && !reserved.Contains(p.aircraftId)),
                        "接收分队无法更换机型。", "The receiving squadron cannot change aircraft type.");
                    receiver.tier = plane.installed.tier;
                    HangarBlueprint binding = doc.blueprints.Single(x => x.designId == to.carrierDesignId).hangars.Single(x => x.slot == receiver.slot);
                    binding.tier = receiver.tier; binding.aircraft = plane.installed;
                    foreach (StoredAircraft empty in receiver.aircraft)
                    { empty.installed = plane.installed; empty.repairHours = plane.installed.constructionHours; }
                }
                int position = receiver.aircraft.FindIndex(p => p.requiresRebuild);
                int number = position < 0 ? InventoryCallsigns.FirstFreeNumber(receiver) : receiver.aircraft[position].flightNumber;
                origin.aircraft[origin.aircraft.IndexOf(plane)] = EmptyBerth(plane.installed, plane.flightNumber);
                plane.flightNumber = number;
                if (position < 0) receiver.aircraft.Add(plane); else receiver.aircraft[position] = plane;
                changedHangars.Add(receiver.slot);
            }
            int day = CarrierService.Today();
            if (target.IsAirport)
            {
                to.stationRecoveryDays = checked(to.stationRecoveryDays + ReceptionDays);
                to.stationRecoveryLastDay = day;
                Need(to.stationRecoveryDays <= 36500, "接收整备时间过长。", "Reception work exceeds the supported limit.");
            }
            else
            {
                foreach (HangarComplement hangar in to.hangars.Where(h => changedHangars.Contains(h.slot)))
                {
                    int days = checked(hangar.aircraft.Max(p => p.receptionDays) + ReceptionDays);
                    Need(days <= 36500, "接收整备时间过长。", "Reception work exceeds the supported limit.");
                    foreach (StoredAircraft plane in hangar.aircraft) plane.receptionDays = days;
                }
                to.receptionLastDay = day;
            }
        }

        internal static void Daily(TIFactionState faction)
        {
            if (!Main.Active || !CarrierSaveIntegration.IsCampaignReady || faction == null) return;
            int day = CarrierService.Today();
            List<AviationHost> hosts = Hosts(faction).Where(h => !h.IsAirport && h.Stock.receptionLastDay < day &&
                h.Stock.hangars.Any(g => g.aircraft.Any(p => p.receptionDays > 0))).ToList();
            if (hosts.Count == 0) return;
            CarrierInventory.Transaction(delegate(InventoryDocument doc) {
                foreach (AviationHost host in hosts)
                {
                    CarrierComplement stock = doc.carriers.Single(c => c.shipId == host.Id);
                    if (stock.receptionLastDay >= day) continue;
                    stock.receptionLastDay = day;
                    if (host.Ship.fleet == null || host.Ship.fleet.inCombatOrWaitingForCombat || CarrierRefit.IsLocked(host.Id)) continue;
                    foreach (StoredAircraft plane in stock.hangars.SelectMany(h => h.aircraft))
                        if (plane.receptionDays > 0) plane.receptionDays--;
                }
            });
        }
    }

    [HarmonyPatch(typeof(TIFactionState), "ShipConstructionQueueDailyUpdate")]
    internal static class AircraftReceptionDaily
    {
        [HarmonyPriority(Priority.First)]
        private static void Postfix(TIFactionState __instance)
        { try { AircraftTransfer.Daily(__instance); } catch (Exception e) { Main.Log("[Aircraft reception] " + e); } }
    }
}
