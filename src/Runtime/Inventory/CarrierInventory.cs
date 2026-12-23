using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using CarrierOperations.Core;
using CarrierOperations.Runtime.Designer;
using CarrierOperations.Runtime.Hangars;
using CarrierOperations.Runtime.Persistence;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PavonisInteractive.TerraInvicta;

namespace CarrierOperations.Runtime.Inventory
{
    /// <summary>
    /// Main-thread campaign ledger. Read APIs return detached copies; changes commit
    /// only after validation. Loading an old save never creates free aircraft.
    /// </summary>
    public static partial class CarrierInventory
    {
        public const int CurrentPhysicsRevision = 1;
        private static InventoryDocument document = Empty();
        private static readonly object Gate = new object();
        private static bool committingPayment;
        private static long revision;
        internal static long Revision { get { lock (Gate) return revision; } }
        // Borrowed read-only view. Selectors must not mutate the ledger or expose it to public callers.
        internal static T Read<T>(Func<InventoryDocument, T> selector) { lock (Gate) return selector(document); }
        private static Dictionary<string, CarrierBlueprint> blueprintIndex = new Dictionary<string, CarrierBlueprint>(StringComparer.Ordinal);
        private static Dictionary<string, CarrierComplement> carrierIndex = new Dictionary<string, CarrierComplement>(StringComparer.Ordinal);
        private static readonly JsonSerializerSettings JsonSettings = new JsonSerializerSettings {
            TypeNameHandling = TypeNameHandling.None,
            MetadataPropertyHandling = MetadataPropertyHandling.Ignore,
            MissingMemberHandling = MissingMemberHandling.Error,
            MaxDepth = 48
        };

        private static InventoryDocument Empty() { return new InventoryDocument { schemaVersion = 1 }; }
        private static T Copy<T>(T value)
        {
            return JsonConvert.DeserializeObject<T>(JsonConvert.SerializeObject(value, JsonSettings), JsonSettings);
        }

        public static string ExportJson()
        {
            lock (Gate)
            {
                if (committingPayment)
                    throw new InvalidOperationException(CarrierOperations.Runtime.UI.AviationText.Choose("舰载机整备付款正在提交，请稍后保存。", "Aircraft servicing payment is being processed. Please save shortly."));
                Validate(document);
                if (document.waves.Any(wave => !wave.settled))
                    throw new InvalidOperationException(CarrierOperations.Runtime.UI.AviationText.Choose("舰载机出击尚未结算；请在战斗结束后保存。", "The aircraft sortie has not been resolved. Save after the battle ends."));
                return JsonConvert.SerializeObject(document, Formatting.None, JsonSettings);
            }
        }

        public static void ImportJson(string json)
        {
            lock (Gate) EnsureNotCommittingPayment();
            InventoryDocument candidate;
            if (json == null) candidate = Empty();
            else
            {
                if (json.Length > 32 * 1024 * 1024) throw new InvalidDataException("Carrier inventory exceeds 32 MiB.");
                using (JsonTextReader reader = new JsonTextReader(new StringReader(json)) { MaxDepth = 48 })
                {
                    JObject root = JObject.Load(reader, new JsonLoadSettings {
                        DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error
                    });
                    if (reader.Read()) throw new InvalidDataException("Trailing carrier inventory data.");
                    candidate = root.ToObject<InventoryDocument>(JsonSerializer.Create(JsonSettings));
                }
            }
            Validate(candidate);
            lock (Gate) Commit(candidate);
            Logistics.AviationWorkBudget.Reset();
        }

        private static void EnsureNotCommittingPayment()
        {
            if (committingPayment)
                throw new InvalidOperationException("Carrier inventory payment is already in progress.");
        }

        private static void Commit(InventoryDocument candidate, bool completingPayment = false)
        {
            if (!completingPayment) EnsureNotCommittingPayment();
            Dictionary<string, CarrierBlueprint> designs = candidate.blueprints.ToDictionary(item => item.designId, StringComparer.Ordinal);
            Dictionary<string, CarrierComplement> ships = candidate.carriers.ToDictionary(item => item.shipId, StringComparer.Ordinal);
            document = candidate;
            revision++;
            blueprintIndex = designs;
            carrierIndex = ships;
        }

        // Read-only references for hot physics getters. Records are replaced, never
        // mutated in place. Callers must not expose or modify these references.
        internal static CarrierBlueprint PeekBlueprint(string id)
        {
            if (!CarrierSaveIntegration.IsInventoryLoaded) return null;
            CarrierBlueprint result;
            lock (Gate) return id != null && blueprintIndex.TryGetValue(id, out result) ? result : null;
        }
        internal static CarrierComplement PeekComplement(string id)
        {
            if (!CarrierSaveIntegration.IsInventoryLoaded) return null;
            CarrierComplement result;
            lock (Gate) return id != null && carrierIndex.TryGetValue(id, out result) ? result : null;
        }

        public static void Reset()
        {
            lock (Gate) Commit(Empty());
            Logistics.AviationWorkBudget.Reset();
        }

        internal static string FlightCallsign(string reservationToken, string hostId, int hangarSlot, int selectedIndex)
        {
            lock (Gate) return InventoryCallsigns.FlightName(document, reservationToken, hostId, hangarSlot, selectedIndex);
        }

        internal static AirportCleanupState CleanupState()
        { lock (Gate) return Copy(document.airportCleanup); }

        internal static InventoryDocument Snapshot()
        { lock (Gate) return Copy(document); }

        internal static void Transaction(Action<InventoryDocument> operation)
        {
            lock (Gate)
            {
                EnsureNotCommittingPayment();
                InventoryDocument next = Copy(document);
                operation(next);
                InventoryCallsigns.AssignNew(next, NativeCallsignCatalog.Names);
                Validate(next);
                Commit(next);
            }
        }

        internal static void TransactionWithPayment(Action<InventoryDocument> operation, Action charge)
        {
            lock (Gate)
            {
                EnsureNotCommittingPayment();
                InventoryDocument next = Copy(document);
                operation(next);
                InventoryCallsigns.AssignNew(next, NativeCallsignCatalog.Names);
                Validate(next);
                // Validation happens before native payment. The charge callback must
                // fail without charging when affordability/authority changed.
                committingPayment = true;
                try
                {
                    charge();
                    Commit(next, true);
                }
                finally { committingPayment = false; }
            }
        }

        public static void Reconcile()
        {
            InventoryDocument copy;
            lock (Gate)
            {
                EnsureNotCommittingPayment();
                copy = Copy(document);
            }
            Validate(copy);
            if (copy.waves.Any(wave => !wave.settled))
                throw new InvalidDataException("Cannot restore an unfinalized carrier combat.");
            AircraftConstructionWork.Upgrade(copy);
            if (copy.serviceJobs.Count > 0 || copy.carriers.Any(c => c.stationRecoveryLastDay > 0))
            {
                // Reconcile runs just before GameControl.Initialize, after the
                // native time state and all startup passes have been restored.
                TIDateTime now = TITimeState.Now();
                if (now == null) throw new InvalidDataException("Game time is unavailable for aircraft service reconciliation.");
                int today = checked(now.year * 10000 + now.month * 100 + now.day);
                Require(today > 0 && ServiceDay(today), "Invalid current campaign date.");
                foreach (AircraftServiceJob job in copy.serviceJobs)
                    Require(job.lastProcessedDay <= today, "Aircraft service date is later than the current campaign date.");
                foreach (CarrierComplement airport in copy.carriers)
                    Require(airport.stationRecoveryLastDay <= today, "Airport recovery date is later than the current campaign date.");
            }
            List<TISpaceShipTemplate> refreshDesigns = new List<TISpaceShipTemplate>();
            List<TISpaceShipState> refreshShips = new List<TISpaceShipState>();
            Stations.StationHangars.PurgeInvalid(copy);
            foreach (CarrierBlueprint blueprint in copy.blueprints)
            {
                TIFactionState faction;
                if (!new GameStateID(Int32.Parse(blueprint.factionId, CultureInfo.InvariantCulture)).TryGetState(out faction))
                    throw new InvalidDataException("Missing carrier blueprint faction " + blueprint.factionId);
                if (!String.IsNullOrEmpty(blueprint.stationModuleId))
                {
                    foreach (HangarBlueprint hangar in blueprint.hangars) RefreshAircraftPhysics(hangar.aircraft, faction);
                    continue;
                }
                TISpaceShipTemplate design = faction.shipDesigns.FirstOrDefault(item => item.dataName == blueprint.designId);
                EnsureLayout(blueprint, design, faction);
                foreach (HangarBlueprint hangar in blueprint.hangars) RefreshAircraftPhysics(hangar.aircraft, faction);
                refreshDesigns.Add(design);
            }
            foreach (CarrierComplement complement in copy.carriers)
            {
                if (!String.IsNullOrEmpty(complement.stationModuleId))
                {
                    TIHabModuleState module = Stations.StationHangars.Resolve(complement.stationModuleId);
                    TIFactionState stationFaction;
                    // A destroyed/captured building may still own the origin of
                    // an unsettled wave. Resolve its original owner; never borrow
                    // the captor's designs or restore the invalidated generation.
                    if (!new GameStateID(Int32.Parse(complement.factionId, CultureInfo.InvariantCulture)).TryGetState(out stationFaction))
                        throw new InvalidDataException("Missing station inventory faction.");
                    if (!Stations.StationHangars.Matches(module, complement) &&
                        !complement.hangars.SelectMany(h => h.aircraft).Any(a => !String.IsNullOrEmpty(a.deployedBattleId)))
                        throw new InvalidDataException("Station inventory generation mismatch.");
                    foreach (HangarComplement hangar in complement.hangars)
                        foreach (StoredAircraft aircraft in hangar.aircraft)
                        {
                            RefreshAircraftPhysics(aircraft.installed, stationFaction);
                            if (aircraft.pending != null) RefreshAircraftPhysics(aircraft.pending, stationFaction);
                        }
                    continue;
                }
                TISpaceShipState ship;
                // Retain historical destroyed-ship entries, rather than manufacturing
                // replacement inventory or silently reassigning it to another ship.
                if (!new GameStateID(Int32.Parse(complement.shipId, CultureInfo.InvariantCulture)).TryGetState(out ship)) continue;
                TIFactionState inventoryFaction = ship.faction ?? Logistics.CarrierRefit.RefitFaction(copy, ship);
                if (inventoryFaction == null || inventoryFaction.ID.ToString() != complement.factionId ||
                    ship.template.dataName != complement.carrierDesignId)
                    throw new InvalidDataException("Carrier inventory ownership/design mismatch: " + complement.shipId);
                CarrierSupply.InitializeOnce(complement, CarrierSupply.Capacity(ship.hull));
                foreach (HangarComplement hangar in complement.hangars)
                    foreach (StoredAircraft aircraft in hangar.aircraft)
                    {
                        RefreshAircraftPhysics(aircraft.installed, inventoryFaction);
                        if (aircraft.pending != null) RefreshAircraftPhysics(aircraft.pending, inventoryFaction);
                    }
                refreshShips.Add(ship);
            }
            // Commit physical caches only after every frozen design has resolved.
            // Work revisions preserve completed fractions; physical damage,
            // identities, paid resources, refit quotes and equipment stay unchanged.
            Validate(copy);
            lock (Gate) Commit(copy);
            // Legacy carrier hulls have no granted aircraft. They still pay the
            // physical hangar MC and must not retain old serialized mass/MC.
            // Native IterateByClass safely yields no entries if the class is absent.
            foreach (TISpaceShipState ship in GameStateManager.IterateByClass<TISpaceShipState>().ToList())
                if (TIGameState.Valid(ship) && !ship.isDummy && ship.faction != null &&
                    !ship.ShipDestroyed() && HasHangars(ship.template) && !refreshShips.Contains(ship))
                    refreshShips.Add(ship);
            foreach (TISpaceShipTemplate design in refreshDesigns) design.CacheTemplateValues();
            foreach (TISpaceShipState ship in refreshShips)
            {
                // Also refresh unbound legacy designs, which were not in the
                // published-blueprint list above. Never accumulate mass deltas.
                ship.template.CacheTemplateValues();
                CarrierEconomics.RefreshShip(ship);
            }
        }

        private static void RefreshAircraftPhysics(SavedAircraftDesign saved, TIFactionState faction)
        {
            TISpaceShipTemplate design = ResolveAircraft(saved, faction);
            // Resolving first proves equipment/version/payload identity. Recompute
            // native mass using the new hull dimensions and rack base masses, not
            // the latest standard design. Repeating this on load is idempotent.
            design.CacheTemplateValues(true);
            double wet = design.wetMass_tons;
            double fuel = design.propellantMass_tons;
            if (!Finite(wet, 1e8) || wet <= 0 || !Finite(fuel, wet))
                throw new InvalidDataException("Invalid recalculated aircraft mass: " + saved.nativeDesignId);
            saved.wetMassTons = wet;
            saved.propellantMassTons = fuel;
            saved.physicsRevision = CurrentPhysicsRevision;
        }

        public static bool HasHangars(TISpaceShipTemplate design)
        {
            return design != null && design.moduleTemplateEntries != null &&
                design.moduleTemplateEntries.Any(entry => HangarPairLayout.IsHangar(entry.moduleName));
        }

        public static CarrierBlueprint Blueprint(string designId)
        {
            if (!CarrierSaveIntegration.IsInventoryLoaded) return null;
            lock (Gate)
            {
                CarrierBlueprint value = document.blueprints.FirstOrDefault(item => item.designId == designId);
                return value == null ? null : Copy(value);
            }
        }

        public static CarrierComplement Complement(string shipId)
        {
            if (!CarrierSaveIntegration.IsInventoryLoaded) return null;
            lock (Gate)
            {
                CarrierComplement value = document.carriers.FirstOrDefault(item => item.shipId == shipId);
                return value == null ? null : Copy(value);
            }
        }

        public static List<CarrierComplement> AllComplements()
        {
            if (!CarrierSaveIntegration.IsInventoryLoaded) return new List<CarrierComplement>();
            lock (Gate) return Copy(document.carriers);
        }

        public static List<AircraftServiceJob> ServiceJobs()
        {
            if (!CarrierSaveIntegration.IsInventoryLoaded) return new List<AircraftServiceJob>();
            lock (Gate) return Copy(document.serviceJobs);
        }

        internal static bool HasServiceJob(string platformId)
        {
            if (!CarrierSaveIntegration.IsInventoryLoaded) return false;
            lock (Gate) return document.serviceJobs.Any(job => job.shipId == platformId);
        }

        internal static bool HasStationInventory(string factionId)
        {
            if (!CarrierSaveIntegration.IsInventoryLoaded) return false;
            lock (Gate) return document.carriers.Any(c => !String.IsNullOrEmpty(c.stationModuleId) && c.factionId == factionId);
        }

        /// <summary>Preview only. Publishing is the sole operation that freezes this binding.</summary>
        public static CarrierBlueprint QuoteBlueprint(TISpaceShipTemplate design, TIFactionState faction)
        {
            if (!HasHangars(design)) return null;
            if (!CarrierSaveIntegration.IsInventoryLoaded)
                throw new InvalidOperationException(CarrierOperations.Runtime.UI.AviationText.Choose("舰载机库存尚未完成载入。", "Aircraft inventory has not finished loading."));
            CarrierBlueprint saved = Blueprint(design.dataName);
            if (saved != null)
            {
                EnsureLayout(saved, design, faction);
                return saved;
            }
            if (faction == null) throw new InvalidOperationException("A carrier design needs an owning faction.");
            if (!HangarDesigner.CanInstallHangar(design))
                throw new InvalidOperationException(CarrierOperations.Runtime.UI.AviationText.Choose("机库只能装在航母或航空战舰上。请改用对应船体设计。旧舰已装备的机库和飞机不受影响。", "Hangars require a carrier or battlecarrier hull. Select a compatible hull."));
            string reason;
            if (!HangarDesigner.Validate(design, out reason)) throw new InvalidOperationException(reason);
            CarrierBlueprint result = new CarrierBlueprint { designId = design.dataName, factionId = faction.ID.ToString() };
            List<int> slots = HangarDesigner.Slots(design);
            List<HangarLayoutEntry> entries = HangarDesigner.Entries(design);
            // A complement may repeat one standard across ten hangars. Freeze
            // each unique standard once; every berth still owns its own DTO.
            Dictionary<int, SavedAircraftDesign> standards = new Dictionary<int, SavedAircraftDesign>();
            foreach (ModuleDataTemplateEntry entry in design.moduleTemplateEntries)
            {
                bool service;
                int tier = HangarPairLayout.Tier(entry.moduleName, out service);
                if (tier == 0 || service) continue;
                SavedAircraftDesign savedDesign;
                if (!standards.TryGetValue(tier, out savedDesign))
                {
                    using (UI.AviationPerformance.Measure("designer.freeze-aircraft"))
                        savedDesign = FreezeQuotedAircraft(faction, tier);
                    standards.Add(tier, savedDesign);
                }
                result.hangars.Add(new HangarBlueprint {
                    slot = entry.slot, mateSlot = HangarPairLayout.LegacyServiceSlot(slots, entries, entry.slot), tier = tier,
                    aircraft = CopyQuotedAircraft(savedDesign)
                });
            }
            return result;
        }

        private static SavedAircraftDesign FreezeQuotedAircraft(TIFactionState faction, int tier)
        {
            TISpaceShipTemplate aircraft = AircraftDesignLibrary.Current(faction, tier);
            if (aircraft == null || !AircraftDesignLibrary.CanPublish(faction, aircraft))
                throw new InvalidOperationException(UI.AviationText.Choose("请先保存可用的标准设计：", "First save a valid standard design: ") + UI.AviationText.Fighter(tier));
            DesignSnapshot snapshot = AircraftDesignLibrary.Snapshot(faction, aircraft);
            TIResourcesCost cost = aircraft.spaceResourceConstructionCost(true, null, true, false, true);
            SavedAircraftDesign saved = new SavedAircraftDesign {
                designId = snapshot.DesignId, revision = snapshot.Revision, tier = tier,
                nativeDesignId = snapshot.TemplateName, constructionHours = snapshot.ConstructionHours,
                constructionRevision = AircraftConstructionRules.Revision,
                payload = snapshot.SerializedDesign, wetMassTons = aircraft.wetMass_tons,
                propellantMassTons = aircraft.propellantMass_tons,
                physicsRevision = CurrentPhysicsRevision,
                missionControl = Math.Max(0, aircraft.hullTemplate.missionControl)
            };
            foreach (ResourceValue resource in cost.resourceCosts)
            {
                string key = resource.resource.ToString();
                double previous;
                saved.resources.TryGetValue(key, out previous);
                saved.resources[key] = previous + resource.value;
            }
            return saved;
        }

        // All fields match SavedAircraftDesign; strings are immutable, resources
        // are deliberately copied so callers cannot alias sibling hangar state.
        private static SavedAircraftDesign CopyQuotedAircraft(SavedAircraftDesign source)
        {
            return new SavedAircraftDesign {
                designId = source.designId, revision = source.revision, tier = source.tier,
                nativeDesignId = source.nativeDesignId, constructionHours = source.constructionHours,
                constructionRevision = source.constructionRevision, payload = source.payload,
                wetMassTons = source.wetMassTons, propellantMassTons = source.propellantMassTons,
                physicsRevision = source.physicsRevision, missionControl = source.missionControl,
                resources = new Dictionary<string, double>(source.resources, StringComparer.Ordinal)
            };
        }

        public static void PublishBinding(TISpaceShipTemplate design, TIFactionState faction, CarrierBlueprint proposed)
        {
            lock (Gate) EnsureNotCommittingPayment();
            if (proposed == null) return;
            EnsureLayout(proposed, design, faction);
            lock (Gate)
            {
                EnsureNotCommittingPayment();
                CarrierBlueprint existing = document.blueprints.FirstOrDefault(item => item.designId == design.dataName);
                if (existing != null)
                {
                    if (JsonConvert.SerializeObject(existing) != JsonConvert.SerializeObject(proposed))
                        throw new InvalidOperationException("A published carrier loadout is immutable.");
                    return;
                }
                InventoryDocument next = Copy(document);
                next.blueprints.Add(Copy(proposed));
                Validate(next);
                Commit(next);
            }
            design.CacheTemplateValues();
        }

        public static bool CanBuild(TISpaceShipTemplate design, TIFactionState faction, out string reason)
        {
            reason = null;
            if (!HasHangars(design)) return true;
            try
            {
                CarrierBlueprint binding = Blueprint(design.dataName);
                if (binding == null) throw new InvalidOperationException(CarrierOperations.Runtime.UI.AviationText.Choose("此母舰设计尚未包含飞机配置和造价。请先保存所需等级的飞机标准设计，再重新保存母舰设计。", "This carrier design has no aircraft loadout or quotation. Save the required aircraft standard designs, then save the carrier design again."));
                EnsureLayout(binding, design, faction);
                foreach (HangarBlueprint hangar in binding.hangars) ResolveAircraft(hangar.aircraft, faction);
                return true;
            }
            catch (Exception error) { reason = error.Message; return false; }
        }

        /// <summary>Only call after a paid, newly constructed ship has actually completed.</summary>
        public static void CompletePaidConstruction(TISpaceShipState ship)
        {
            lock (Gate) EnsureNotCommittingPayment();
            if (ship == null || !HasHangars(ship.template)) return;
            string reason;
            if (!CanBuild(ship.template, ship.faction, out reason)) throw new InvalidOperationException(reason);
            CarrierBlueprint binding = Blueprint(ship.template.dataName);
            string shipId = ship.ID.ToString();
            lock (Gate)
            {
                EnsureNotCommittingPayment();
                if (document.carriers.Any(item => item.shipId == shipId)) return; // repeated completion is idempotent
                CarrierComplement inventory = new CarrierComplement {
                    shipId = shipId, factionId = ship.faction.ID.ToString(), carrierDesignId = ship.template.dataName
                };
                CarrierSupply.InitializeOnce(inventory, CarrierSupply.Capacity(ship.hull));
                foreach (HangarBlueprint hangar in binding.hangars)
                {
                    HangarComplement stored = new HangarComplement { slot = hangar.slot, mateSlot = hangar.mateSlot, tier = hangar.tier };
                    for (int i = 0; i < HangarState.Capacity; i++)
                        stored.aircraft.Add(new StoredAircraft {
                            aircraftId = Guid.NewGuid().ToString("N"), installed = Copy(hangar.aircraft), supplySchema = CarrierSupply.Schema
                        });
                    inventory.hangars.Add(stored);
                }
                InventoryDocument next = Copy(document);
                next.carriers.Add(inventory);
                InventoryCallsigns.AssignNew(next, NativeCallsignCatalog.Names);
                Validate(next);
                Commit(next);
            }
        }

        public static TISpaceShipTemplate ResolveAircraft(SavedAircraftDesign saved, TIFactionState faction)
        {
            if (saved == null || faction == null) throw new InvalidOperationException("Missing aircraft design or faction.");
            TISpaceShipTemplate design = faction.shipDesigns.FirstOrDefault(item => item.dataName == saved.nativeDesignId);
            if (design == null || AircraftDesignLibrary.Tier(design) != saved.tier || design.refitIteration != saved.revision)
                throw new InvalidOperationException(CarrierOperations.Runtime.UI.AviationText.Choose("舰载机历史设计缺失：", "An equipped aircraft design is missing: ") + saved.nativeDesignId);
            DesignSnapshot actual = AircraftDesignLibrary.Snapshot(faction, design);
            if (actual.SerializedDesign != saved.payload || actual.DesignId != saved.designId)
                throw new InvalidOperationException(CarrierOperations.Runtime.UI.AviationText.Choose("舰载机历史设计与库存快照不一致：", "An equipped aircraft design does not match its inventory record: ") + saved.nativeDesignId);
            return design;
        }

        public static void EnsureLayout(CarrierBlueprint binding, TISpaceShipTemplate design, TIFactionState faction)
        {
            if (binding == null || design == null || faction == null ||
                binding.designId != design.dataName || binding.factionId != faction.ID.ToString())
                throw new InvalidOperationException("Carrier design ownership does not match its stored binding.");
            string reason;
            if (!HangarDesigner.Validate(design, out reason)) throw new InvalidOperationException(reason);
            List<int> slots = HangarDesigner.Slots(design);
            int mains = 0;
            foreach (ModuleDataTemplateEntry entry in design.moduleTemplateEntries)
            {
                bool service;
                int tier = HangarPairLayout.Tier(entry.moduleName, out service);
                if (tier == 0 || service) continue;
                mains++;
                if (!binding.hangars.Any(item => item.slot == entry.slot && item.tier == tier &&
                    item.mateSlot == HangarPairLayout.LegacyServiceSlot(slots, HangarDesigner.Entries(design), entry.slot)))
                    throw new InvalidOperationException("Carrier hangar layout changed after publication.");
            }
            if (mains != binding.hangars.Count) throw new InvalidOperationException("Carrier hangar count changed.");
        }

        private static void Require(bool condition, string reason)
        {
            if (!condition) throw new InvalidDataException(reason);
        }
        internal static bool Id(string value) { return !String.IsNullOrWhiteSpace(value) && value.Length <= 512; }
        internal static bool EntityId(string value)
        {
            int number;
            return Int32.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out number) && number > 0 &&
                number.ToString(CultureInfo.InvariantCulture) == value;
        }
        private static bool Finite(double number, double max)
        {
            return !Double.IsNaN(number) && !Double.IsInfinity(number) && number >= 0 && number <= max;
        }
        internal static bool ServiceDay(int value)
        {
            if (value == 0) return true;
            int year = value / 10000, month = value / 100 % 100, day = value % 100;
            return year >= 1 && year <= 9999 && month >= 1 && month <= 12 &&
                day >= 1 && day <= DateTime.DaysInMonth(year, month);
        }

        public static void Validate(InventoryDocument value)
        {
            Require(value != null && value.schemaVersion == 1, "Unsupported carrier inventory schema.");
            Require(value.airportCleanup != null, "Missing airport cleanup state.");
            value.airportCleanup.Validate();
            Require(value.aviationAiLastDays != null && value.aviationAiLastDays.Count <= 1000 &&
                value.aviationAiLastDays.All(p => EntityId(p.Key) && p.Value >= 0), "Invalid aviation strategy dates.");
            Require(value.aviationAiRecoveryLastDays != null && value.aviationAiRecoveryLastDays.Count <= 1000 &&
                value.aviationAiRecoveryLastDays.All(p => EntityId(p.Key) && p.Value >= 0), "Invalid aviation recovery dates.");
            Require(value.blueprints != null && value.carriers != null && value.waves != null && value.serviceJobs != null &&
                value.blueprints.Count <= 100000 && value.carriers.Count <= 100000 &&
                value.waves.Count <= 100000 && value.serviceJobs.Count <= 100000, "Invalid carrier inventory collections.");
            HashSet<string> designs = new HashSet<string>(StringComparer.Ordinal);
            foreach (CarrierBlueprint blueprint in value.blueprints)
            {
                Require(blueprint != null && Id(blueprint.designId) && EntityId(blueprint.factionId) &&
                    designs.Add(blueprint.designId), "Invalid or duplicate carrier blueprint.");
                Require(String.IsNullOrEmpty(blueprint.stationModuleId) ? String.IsNullOrEmpty(blueprint.stationGeneration) :
                    EntityId(blueprint.stationModuleId) && Id(blueprint.stationGeneration), "Invalid station blueprint identity.");
                Require(blueprint.hangars != null && blueprint.hangars.Count <= 128,
                    "Invalid blueprint hangars.");
                HashSet<int> occupied = new HashSet<int>();
                foreach (HangarBlueprint hangar in blueprint.hangars)
                {
                    Require(hangar != null, "Null blueprint hangar.");
                    ValidateSlots(hangar.slot, hangar.mateSlot, hangar.tier, occupied);
                    ValidateDesign(hangar.aircraft);
                    Require(hangar.aircraft.tier == hangar.tier, "Aircraft tier differs from hangar.");
                }
            }
            HashSet<string> ships = new HashSet<string>(StringComparer.Ordinal);
            HashSet<string> aircraftIds = new HashSet<string>(StringComparer.Ordinal);
            Dictionary<string, string> deployed = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (CarrierComplement carrier in value.carriers)
            {
                Require(carrier != null && EntityId(carrier.shipId) && EntityId(carrier.factionId) &&
                    ships.Add(carrier.shipId) && Id(carrier.carrierDesignId), "Invalid or duplicate carrier identity.");
                Require(carrier.supplySchema >= 0 && carrier.supplySchema <= CarrierSupply.Schema &&
                    carrier.resupplyCapacity >= 0 && carrier.resupplyCapacity <= 10000 &&
                    carrier.resupplyRemaining >= 0 && carrier.resupplyRemaining <= carrier.resupplyCapacity,
                    "Invalid carrier supply reserve.");
                ValidateResources(carrier.resupplyDebtResources, "Invalid carrier restocking liability.");
                Require(carrier.receptionLastDay == 0 || ServiceDay(carrier.receptionLastDay), "Invalid reception date.");
                Require(carrier.stationRecoveryDays >= 0 && carrier.stationRecoveryDays <= 36500 &&
                    (carrier.stationRecoveryLastDay == 0 || ServiceDay(carrier.stationRecoveryLastDay)) &&
                    (String.IsNullOrEmpty(carrier.stationLastSortieBattleId) || EntityId(carrier.stationLastSortieBattleId)) &&
                    (carrier.stationRecoveryDays == 0 || (carrier.stationRecoveryLastDay > 0 &&
                        !String.IsNullOrEmpty(carrier.stationModuleId))),
                    "Invalid airport recovery clock.");
                Require(String.IsNullOrEmpty(carrier.stationHabId) || (EntityId(carrier.stationHabId) &&
                    !String.IsNullOrEmpty(carrier.stationModuleId) && Id(carrier.stationTemplateName)), "Invalid airport upgrade identity.");
                Require(String.IsNullOrEmpty(carrier.stationUpgradeFromName) ||
                    (!String.IsNullOrEmpty(carrier.stationHabId) && Id(carrier.stationUpgradeFromName)), "Invalid airport upgrade source.");
                Require(!String.IsNullOrEmpty(carrier.stationModuleId) || (carrier.stationRecoveryDays == 0 &&
                    carrier.stationRecoveryLastDay == 0 && String.IsNullOrEmpty(carrier.stationLastSortieBattleId)),
                    "Airport recovery cannot apply to carrier ships.");
                CarrierBlueprint blueprint = value.blueprints.FirstOrDefault(item => item.designId == carrier.carrierDesignId);
                Require(blueprint != null && blueprint.factionId == carrier.factionId, "Missing owned carrier blueprint.");
                Require(String.IsNullOrEmpty(carrier.stationModuleId) ? String.IsNullOrEmpty(blueprint.stationModuleId) &&
                    String.IsNullOrEmpty(carrier.stationGeneration) : carrier.stationModuleId == carrier.shipId &&
                    blueprint.stationModuleId == carrier.stationModuleId && blueprint.stationGeneration == carrier.stationGeneration,
                    "Station inventory does not match its paid blueprint.");
                Require(carrier.hangars != null && carrier.hangars.Count == blueprint.hangars.Count, "Invalid inventory hangars.");
                HashSet<int> occupied = new HashSet<int>();
                foreach (HangarComplement hangar in carrier.hangars)
                {
                    Require(hangar != null, "Null inventory hangar.");
                    ValidateSlots(hangar.slot, hangar.mateSlot, hangar.tier, occupied);
                    Require(blueprint.hangars.Any(item => item.slot == hangar.slot && item.mateSlot == hangar.mateSlot &&
                        item.tier == hangar.tier), "Unbound inventory hangar.");
                    Require(hangar.aircraft != null && hangar.aircraft.Count <= HangarState.Capacity, "Hangar capacity exceeded.");
                    foreach (StoredAircraft aircraft in hangar.aircraft)
                    {
                        Require(aircraft != null && Id(aircraft.aircraftId) && aircraftIds.Add(aircraft.aircraftId),
                            "Invalid or duplicate aircraft identity.");
                        ValidateDesign(aircraft.installed);
                        Require(aircraft.receptionDays >= 0 && aircraft.receptionDays <= 36500, "Invalid aircraft reception clock.");
                        Require(aircraft.installed.tier == hangar.tier, "Incompatible stored aircraft.");
                        Require(Finite(aircraft.propellantFraction, 1), "Invalid stored aircraft propellant fraction.");
                        Require(aircraft.supplySchema >= 0 && aircraft.supplySchema <= CarrierSupply.Schema &&
                            Finite(aircraft.ammunitionFraction, 1) && Finite(aircraft.supplyHours, 1e8) &&
                            (!aircraft.launched || !String.IsNullOrEmpty(aircraft.deployedBattleId)), "Invalid aircraft supply state.");
                        ValidateResources(aircraft.supplyResources, "Invalid aircraft supply resources.");
                        Require(String.IsNullOrEmpty(aircraft.deployedBattleId) || aircraft.supplyHours == 0,
                            "Unserviced aircraft cannot be reserved for battle.");
                        Require(!aircraft.requiresRebuild || (aircraft.damage > 0 &&
                            String.IsNullOrEmpty(aircraft.deployedBattleId)), "Invalid destroyed-airframe repair state.");
                        if (aircraft.pending != null)
                        {
                            ValidateDesign(aircraft.pending);
                            Require(aircraft.pending.tier == hangar.tier, "Incompatible pending aircraft.");
                        }
                        Require(String.IsNullOrEmpty(aircraft.deployedBattleId) || EntityId(aircraft.deployedBattleId),
                            "Invalid deployed battle identity.");
                        if (!String.IsNullOrEmpty(aircraft.deployedBattleId))
                            deployed.Add(aircraft.aircraftId, aircraft.deployedBattleId);
                        AircraftState.Restore(aircraft.aircraftId, aircraft.installed.Snapshot(),
                            aircraft.pending == null ? null : aircraft.pending.Snapshot(),
                            aircraft.damage, aircraft.repairHours, aircraft.refitHours,
                            !String.IsNullOrEmpty(aircraft.deployedBattleId));
                    }
                }
            }
            InventoryCallsigns.Validate(value);
            Logistics.AircraftRefitService.Validate(value);
            Logistics.CarrierRefit.ValidateDocument(value);
            HashSet<string> tokens = new HashSet<string>(StringComparer.Ordinal);
            HashSet<string> battleFactions = new HashSet<string>(StringComparer.Ordinal);
            HashSet<string> flown = new HashSet<string>(StringComparer.Ordinal);
            foreach (InventoryWave wave in value.waves)
            {
                Require(wave != null && Id(wave.token) && tokens.Add(wave.token) && EntityId(wave.combatId) &&
                    EntityId(wave.factionId) && battleFactions.Add(wave.combatId + "/" + wave.factionId) &&
                    wave.flights != null && wave.flights.Count > 0 && wave.flights.Count <= 10000,
                    "Invalid or duplicate battle wave.");
                HashSet<string> waveIds = new HashSet<string>(StringComparer.Ordinal);
                HashSet<string> flightIndices = new HashSet<string>(StringComparer.Ordinal);
                foreach (InventoryFlight flight in wave.flights)
                {
                    Require(flight != null && EntityId(flight.carrierId) && flight.hangarSlot >= 0 &&
                        flight.aircraftIndex >= 0 && flight.aircraftIndex < HangarState.Capacity &&
                        Id(flight.aircraftId) && waveIds.Add(flight.aircraftId) &&
                        flightIndices.Add(flight.carrierId + "/" + flight.hangarSlot + "/" + flight.aircraftIndex),
                        "Invalid wave flight.");
                    if (!wave.settled)
                    {
                        string battle;
                        Require(flown.Add(flight.aircraftId) && deployed.TryGetValue(flight.aircraftId, out battle) &&
                            battle == wave.combatId, "Active wave is inconsistent with deployed inventory.");
                        CarrierComplement origin = value.carriers.FirstOrDefault(item => item.shipId == flight.carrierId);
                        Require(origin != null && origin.factionId == wave.factionId &&
                            origin.hangars.Any(h => h.slot == flight.hangarSlot &&
                                h.aircraft.Any(a => a.aircraftId == flight.aircraftId)), "Invalid flight origin.");
                    }
                }
            }
            Require(flown.Count == deployed.Count, "Deployed aircraft is missing its active wave.");
            HashSet<string> jobIds = new HashSet<string>(StringComparer.Ordinal);
            HashSet<string> servicedShips = new HashSet<string>(StringComparer.Ordinal);
            foreach (AircraftServiceJob job in value.serviceJobs)
            {
                Require(job != null && Id(job.jobId) && jobIds.Add(job.jobId) && EntityId(job.shipId) &&
                    servicedShips.Add(job.shipId) && EntityId(job.factionId) && EntityId(job.habId) &&
                    ServiceDay(job.lastProcessedDay) && job.aircraftIds != null && job.aircraftIds.Count > 0 &&
                    job.aircraftIds.Count <= 512 && job.paidResources != null && job.paidResources.Count <= 64,
                    "Invalid aircraft service job.");
                CarrierComplement owner = value.carriers.FirstOrDefault(item => item.shipId == job.shipId);
                Require(owner != null && owner.factionId == job.factionId, "Aircraft service job has no owned carrier.");
                HashSet<string> servicedAircraft = new HashSet<string>(StringComparer.Ordinal);
                foreach (string id in job.aircraftIds)
                {
                    StoredAircraft aircraft = owner.hangars.SelectMany(item => item.aircraft).FirstOrDefault(item => item.aircraftId == id);
                    Require(Id(id) && servicedAircraft.Add(id) && aircraft != null &&
                        String.IsNullOrEmpty(aircraft.deployedBattleId) && aircraft.refitHours == 0 && aircraft.pending == null,
                        "Invalid aircraft service job target.");
                }
                foreach (KeyValuePair<string, double> cost in job.paidResources)
                {
                    FactionResource resource;
                    Require(Enum.TryParse<FactionResource>(cost.Key, out resource) &&
                        TIResourcesCost.spaceResources.Contains(resource) && Finite(cost.Value, 1e12),
                        "Invalid paid aircraft service resource.");
                }
            }
        }

        private static void ValidateSlots(int slot, int mate, int tier, HashSet<int> occupied)
        {
            Require(slot >= 0 && slot < 1024 && mate >= -1 && mate < 1024 && slot != mate &&
                occupied.Add(slot) && (mate == -1 || occupied.Add(mate)) && tier >= 1 && tier <= 4,
                "Invalid or overlapping hangar slots.");
        }

        internal static void ValidateResources(Dictionary<string, double> resources, string reason)
        {
            Require(resources != null && resources.Count <= 64, reason);
            foreach (KeyValuePair<string, double> cost in resources)
            {
                FactionResource resource;
                Require(Enum.TryParse<FactionResource>(cost.Key, out resource) && TIResourcesCost.spaceResources.Contains(resource) &&
                    Finite(cost.Value, 1e12), reason);
            }
        }

        internal static void ValidateDesign(SavedAircraftDesign design)
        {
            Require(design != null && Id(design.designId) && Id(design.nativeDesignId) && design.revision > 0 &&
                design.tier >= 1 && design.tier <= 4 && Finite(design.constructionHours, 1e8) &&
                design.constructionRevision >= 0 && design.constructionRevision <= AircraftConstructionRules.Revision &&
                design.constructionHours > 0 && Finite(design.wetMassTons, 1e8) && design.wetMassTons > 0 &&
                Finite(design.propellantMassTons, design.wetMassTons) &&
                design.physicsRevision >= 0 && design.physicsRevision <= CurrentPhysicsRevision &&
                design.missionControl >= 0 && design.missionControl <= 10000, "Invalid aircraft snapshot.");
            Require(design.payload != null && design.payload.Length <= 1024 * 1024 &&
                JObject.Parse(design.payload).Value<int>("schemaVersion") == 1, "Invalid aircraft design payload.");
            Require(design.resources != null && design.resources.Count <= 64, "Invalid aircraft construction price.");
            foreach (KeyValuePair<string, double> cost in design.resources)
            {
                FactionResource resource;
                Require(Enum.TryParse<FactionResource>(cost.Key, out resource) && TIResourcesCost.spaceResources.Contains(resource) &&
                    Finite(cost.Value, 1e12), "Invalid aircraft resource price.");
            }
        }
    }
}
