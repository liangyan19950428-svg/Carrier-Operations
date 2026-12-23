using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using CarrierOperations.Core;
using CarrierOperations.Runtime.Designer;
using CarrierOperations.Runtime.Deployment;
using CarrierOperations.Runtime.Inventory;
using CarrierOperations.Runtime.Maintenance;
using CarrierOperations.Runtime.Persistence;
using HarmonyLib;
using PavonisInteractive.TerraInvicta;

namespace CarrierOperations.Runtime.Stations
{
    internal sealed class StationAircraftQuote
    {
        internal string ModuleId, Generation, Fingerprint, TargetDesignId, TargetPayload;
        internal int TargetRevision;
        internal int AircraftTier, Count;
        internal bool InitialConstruction;
        internal readonly List<string> AircraftIds = new List<string>();
        internal SavedAircraftDesign Design;
        internal TIResourcesCost Cost;
        internal double Hours;
    }

    // Station modules own real inventory records, never fictitious carrier ships.
    // The module ID is a native globally unique state ID; generation distinguishes
    // a replacement building at the same native slot and its original ownership.
    internal static class StationHangars
    {
        private const string PaymentLabel = "Station Aircraft Service";
        private static readonly MethodInfo AddNotification = AccessTools.Method(typeof(TINotificationQueueState), "AddItem");

        internal static int Tier(TIHabModuleState module)
        {
            string name = module == null || module.moduleTemplate == null ? null : module.moduleTemplate.dataName;
            return Tier(name);
        }
        internal static int Tier(string name)
        {
            for (int tier = 1; tier <= 3; tier++)
                if (name == "CO_OrbitalAirbaseT" + tier || name == "CO_SurfaceAirbaseT" + tier) return tier;
            return 0;
        }
        internal static bool IsSurface(TIHabModuleState module)
        { return module != null && module.moduleTemplate != null && module.moduleTemplate.dataName.StartsWith("CO_SurfaceAirbaseT", StringComparison.Ordinal); }
        internal static int Capacity(TIHabModuleState module)
        { return Tier(module) == 0 ? 0 : (IsSurface(module) ? 8 : 4) << Tier(module); }
        internal static int WorkStations(TIHabModuleState module)
        { return Tier(module) == 0 ? 0 : (IsSurface(module) ? 2 : 1) << (Tier(module) - 1); }
        internal static TIHabModuleState Resolve(string id)
        {
            int number; TIHabModuleState module;
            return Int32.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out number) && number > 0 &&
                new GameStateID(number).TryGetState(out module) ? module : null;
        }
        internal static string Generation(TIHabModuleState module)
        {
            CarrierComplement owner = module == null ? null : CarrierInventory.PeekComplement(module.ID.ToString());
            if (owner != null && !String.IsNullOrEmpty(owner.stationHabId) && IdentityMatches(module, owner))
                return owner.stationGeneration;
            return module.hab.ID + "/" + module.ref_faction.ID + "/" + module.moduleTemplate.dataName + "/" +
                module.startBuildDate.Ticks.ToString(CultureInfo.InvariantCulture) + "/" +
                module.completionDate.Ticks.ToString(CultureInfo.InvariantCulture);
        }
        internal static bool IsBuilding(TIHabModuleState module)
        {
            return Exists(module) && module.completed;
        }
        private static bool Exists(TIHabModuleState module)
        {
            return TIGameState.Valid(module) && TIGameState.Valid(module.hab) &&
                Tier(module) > 0 && module.ref_faction != null && !module.destroyed && IsSurface(module) == module.hab.IsBase;
        }
        private static bool IdentityMatches(TIHabModuleState module, CarrierComplement owner)
        {
            return Exists(module) && owner != null && owner.stationModuleId == module.ID.ToString() &&
                owner.shipId == owner.stationModuleId && owner.factionId == module.ref_faction.ID.ToString() &&
                owner.stationHabId == module.hab.ID.ToString() && owner.stationTemplateName == module.moduleTemplate.dataName &&
                !String.IsNullOrEmpty(owner.stationGeneration) && !owner.stationGeneration.StartsWith("lost-", StringComparison.Ordinal);
        }
        internal static bool Matches(TIHabModuleState module, CarrierComplement complement)
        {
            if (complement != null && !String.IsNullOrEmpty(complement.stationHabId)) return IdentityMatches(module, complement);
            return IsBuilding(module) && complement != null && complement.stationModuleId == module.ID.ToString() &&
                complement.shipId == complement.stationModuleId && complement.factionId == module.ref_faction.ID.ToString() &&
                complement.stationGeneration == Generation(module);
        }
        internal static bool Operational(TIHabModuleState module, HangarComplement hangar)
        {
            CarrierComplement owner = module == null ? null : CarrierInventory.PeekComplement(module.ID.ToString());
            return Matches(module, owner) && module.active && owner.stationRecoveryDays == 0 &&
                IsPrimary(module) && hangar != null && hangar.mateSlot == -1 &&
                hangar.slot >= 0 && hangar.slot < Capacity(module) / HangarState.Capacity &&
                hangar.tier >= 1 && hangar.tier <= Tier(module) + 1 &&
                owner.hangars.Any(h => h.slot == hangar.slot && h.tier == hangar.tier);
        }
        internal static List<TIHabModuleState> Modules(TIHabState hab)
        {
            return !TIGameState.Valid(hab) ? new List<TIHabModuleState>() :
                hab.PresentModules().Where(m => Tier(m) > 0).OrderBy(m => m.ID).ToList();
        }
        internal static bool IsPrimary(TIHabModuleState module)
        { return module != null && Modules(module.hab).FirstOrDefault() == module; }
        internal static bool SortieReady(TIHabModuleState module, CarrierComplement owner)
        {
            return Matches(module, owner) && module.active && IsPrimary(module) && owner.stationRecoveryDays == 0 &&
                !owner.hangars.SelectMany(h => h.aircraft).Any(a => !String.IsNullOrEmpty(a.deployedBattleId));
        }
        internal static List<TIHabModuleState> BattleModules(TISpaceCombatState combat)
        {
            return AirportSortieScope.BattleModules(combat);
        }
        internal static bool IsStationJob(AircraftServiceJob job)
        {
            CarrierComplement owner = job == null ? null : CarrierInventory.PeekComplement(job.shipId);
            return owner != null && !String.IsNullOrEmpty(owner.stationModuleId);
        }

        internal static void SettleSortie(InventoryDocument candidate, string moduleId, string battleId)
        {
            CarrierComplement owner = candidate.carriers.FirstOrDefault(c => c.stationModuleId == moduleId && c.shipId == moduleId);
            if (owner == null || !Matches(Resolve(moduleId), owner)) return;
            AirportRecoveryLedger.Begin(owner, battleId, CarrierService.Today());
        }

        internal static bool CanPreserveUpgrade(TIHabModuleState module, TIHabModuleTemplate previous, TIHabModuleTemplate next)
        {
            if (module == null || previous == null || next == null || Tier(previous.dataName) == 0 || Tier(next.dataName) == 0)
                return false;
            CarrierComplement owner = CarrierInventory.PeekComplement(module.ID.ToString());
            if (owner == null || String.IsNullOrEmpty(owner.stationHabId) || owner.stationGeneration.StartsWith("lost-", StringComparison.Ordinal))
                return false;
            bool upgrade = module.completed && next.UpgradesFrom == previous;
            bool cancel = module.underConstruction && owner.stationUpgradeFromName == next.dataName;
            return (upgrade || cancel) && owner.factionId == module.ref_faction.ID.ToString() &&
                owner.stationHabId == module.hab.ID.ToString() && owner.stationTemplateName == previous.dataName;
        }

        internal static void PreserveUpgrade(TIHabModuleState module, string oldName)
        {
            if (!Main.Active || !CarrierSaveIntegration.IsCampaignReady) return;
            CarrierInventory.Transaction(delegate(InventoryDocument candidate) {
                CarrierComplement owner = candidate.carriers.FirstOrDefault(c => c.stationModuleId == module.ID.ToString());
                if (owner == null) return;
                bool cancelling = owner.stationUpgradeFromName == module.moduleTemplate.dataName;
                owner.stationUpgradeFromName = cancelling ? null : oldName;
                owner.stationTemplateName = module.moduleTemplate.dataName;
            });
        }

        internal static void FinishUpgrade(TIHabModuleState module)
        {
            if (!Main.Active || !CarrierSaveIntegration.IsCampaignReady || !IsBuilding(module)) return;
            CarrierComplement current = CarrierInventory.PeekComplement(module.ID.ToString());
            if (!Matches(module, current) || String.IsNullOrEmpty(current.stationUpgradeFromName)) return;
            CarrierInventory.Transaction(delegate(InventoryDocument candidate) {
                CarrierComplement owner = candidate.carriers.First(c => c.stationModuleId == module.ID.ToString());
                CarrierBlueprint blueprint = candidate.blueprints.First(b => b.designId == owner.carrierDesignId);
                SavedAircraftDesign frozen = blueprint.hangars[0].aircraft;
                AppendSlots(owner, blueprint, Capacity(module), frozen);
                owner.stationUpgradeFromName = null;
            });
        }

        private static void AppendSlots(CarrierComplement owner, CarrierBlueprint blueprint, int capacity, SavedAircraftDesign design)
        {
            // New capacity contains unbuilt placeholders with the existing design.
            // It cannot launch until its full material quote and work are paid.
            AirportRecoveryLedger.Expand(owner, blueprint, capacity, design, CarrierSupply.Schema);
        }

        // Only mutating paths call this; opening a panel never changes inventory.
        // Active waves retain origins until the existing battle settlement runs.
        internal static void PurgeInvalid(InventoryDocument state)
        {
            foreach (CarrierComplement owner in state.carriers.Where(x => !String.IsNullOrEmpty(x.stationModuleId)).ToList())
            {
                if (Matches(Resolve(owner.stationModuleId), owner) ||
                    owner.hangars.SelectMany(h => h.aircraft).Any(a => !String.IsNullOrEmpty(a.deployedBattleId))) continue;
                state.serviceJobs.RemoveAll(j => j.shipId == owner.shipId);
                state.carriers.Remove(owner);
            }
            state.blueprints.RemoveAll(b => !String.IsNullOrEmpty(b.stationModuleId) &&
                !state.carriers.Any(c => c.carrierDesignId == b.designId));
        }

        // State IDs and dates can be reused when a slot is rebuilt immediately,
        // or a station is captured and recaptured before the next daily update.
        // Invalidate at the native transition, so returning to identical visible
        // metadata can never restore aircraft belonging to the former building.
        internal static void Invalidate(TIHabModuleState module)
        {
            if (!Main.Active || !CarrierSaveIntegration.IsCampaignReady || module == null) return;
            string id = module.ID.ToString();
            CarrierComplement previous = CarrierInventory.PeekComplement(id);
            if (previous == null || String.IsNullOrEmpty(previous.stationModuleId) ||
                previous.stationGeneration.StartsWith("lost-", StringComparison.Ordinal)) return;
            CarrierInventory.Transaction(delegate(InventoryDocument candidate) {
                CarrierComplement owner = candidate.carriers.FirstOrDefault(c => c.shipId == id && c.stationModuleId == id);
                if (owner == null) return;
                string tombstone = "lost-" + Guid.NewGuid().ToString("N");
                owner.stationGeneration = tombstone;
                candidate.blueprints.First(b => b.designId == owner.carrierDesignId).stationGeneration = tombstone;
                candidate.serviceJobs.RemoveAll(j => j.shipId == id);
                // Keep the wave's original aircraft references until settlement;
                // Matches is now permanently false, so it cannot launch or recover.
                PurgeInvalid(candidate);
            });
        }

        private static void CheckReady(TIHabModuleState module)
        {
            if (!Main.Active || !CarrierSaveIntegration.IsCampaignReady) throw new InvalidOperationException(UI.AviationText.T("飞机资料尚未载入，请稍后重新打开此窗口。"));
            if (!IsBuilding(module) || module.ref_faction == null || module.ref_faction.IsAlienFaction)
                throw new InvalidOperationException(UI.AviationText.T("请选择本派系已建成的机场或轨道航空港。"));
            if (!IsPrimary(module)) throw new InvalidOperationException(UI.AviationText.T("每座基地或空间站仅允许一个航空设施运行。"));
            if (!module.active) throw new InvalidOperationException(UI.AviationText.T("请为机场供电并恢复运行；拆除中的设施无法作业。"));
            if (AirportCombatStatus.IsEngaged(module.hab) || module.hab.underBombardment || module.hab.underAssault)
                throw new InvalidOperationException(UI.AviationText.T("基地或空间站正在交战，航空设施作业暂停。"));
        }
        private static SavedAircraftDesign Snapshot(TIHabModuleState module, int tier)
        {
            TISpaceShipTemplate design = AircraftDesignLibrary.Current(module.ref_faction, tier);
            return Snapshot(module, design == null ? null : design.dataName);
        }
        private static SavedAircraftDesign Snapshot(TIHabModuleState module, string designId)
        {
            TISpaceShipTemplate design = AircraftBlueprintChoices.Resolve(module.ref_faction, designId);
            int tier = AircraftDesignLibrary.Tier(design);
            if (tier < 1 || tier > Tier(module) + 1) throw new InvalidOperationException(UI.AviationText.T("此航空港不支持所选飞机等级。"));
            TIFactionState faction = module.ref_faction;
            if (design == null || !AircraftDesignLibrary.CanPublish(faction, design))
                throw new InvalidOperationException(UI.AviationText.Choose("请先解锁并保存可用的", "Unlock and save a valid standard for ") + UI.AviationText.Fighter(tier) + UI.AviationText.Choose("设计。", "."));
            DesignSnapshot snapshot = AircraftDesignLibrary.Snapshot(faction, design);
            SavedAircraftDesign result = new SavedAircraftDesign {
                designId = snapshot.DesignId, revision = snapshot.Revision, tier = tier,
                nativeDesignId = snapshot.TemplateName, payload = snapshot.SerializedDesign,
                constructionHours = snapshot.ConstructionHours, wetMassTons = design.wetMass_tons,
                constructionRevision = AircraftConstructionRules.Revision,
                propellantMassTons = design.propellantMass_tons, physicsRevision = CarrierInventory.CurrentPhysicsRevision,
                missionControl = Math.Max(0, design.hullTemplate.missionControl)
            };
            foreach (ResourceValue value in design.spaceResourceConstructionCost(true, null, true, false, true).resourceCosts)
            {
                double prior; result.resources.TryGetValue(value.resource.ToString(), out prior);
                result.resources[value.resource.ToString()] = prior + value.value;
            }
            return result;
        }
        private static TIResourcesCost NativeCost(IDictionary<string, double> resources)
        {
            TIResourcesCost cost = new TIResourcesCost();
            foreach (KeyValuePair<string, double> value in resources)
            {
                FactionResource kind;
                float amount = (float)value.Value;
                if (!Enum.TryParse(value.Key, false, out kind) || !TIResourcesCost.spaceResources.Contains(kind) ||
                    Double.IsNaN(value.Value) || Double.IsInfinity(value.Value) || value.Value < 0 ||
                    Single.IsInfinity(amount) || (value.Value > 0 && amount == 0))
                    throw new InvalidOperationException(UI.AviationText.T("无法计算这份飞机设计的材料费用，请检查并重新保存设计。"));
                if (amount > 0) cost.AddCost(kind, amount, false);
            }
            return cost;
        }
        // Legacy callers (AI and fixtures) retain per-berth replenishment behavior.
        internal static StationAircraftQuote Quote(TIHabModuleState module, int aircraftTier, int requestedCount = 0)
        { return QuoteCore(module, aircraftTier, requestedCount, null); }
        internal static StationAircraftQuote Quote(TIHabModuleState module, string targetDesignId, int requestedCount = 0)
        {
            if (String.IsNullOrEmpty(targetDesignId)) throw new InvalidOperationException(UI.AviationText.Choose("请先选择飞机图纸。", "Select an aircraft design first."));
            return QuoteCore(module, 0, requestedCount, targetDesignId);
        }
        internal static List<StoredAircraft> BuildableBerths(CarrierComplement owner, TISpaceShipTemplate design, TIFactionState faction)
        {
            if (owner == null || design == null) return new List<StoredAircraft>();
            int tier = AircraftDesignLibrary.Tier(design);
            bool current = AircraftBlueprintChoices.IsCurrent(faction, design);
            return CarrierInventory.Read(document => {
                AircraftReservationIndex reserved = CarrierInventory.ReservedAircraft(document);
                return owner.hangars.Where(h => h.tier == tier).OrderBy(h => h.slot).SelectMany(h => h.aircraft.OrderBy(a => a.flightNumber))
                    .Where(a => a.requiresRebuild && a.pending == null && a.refitHours == 0 && a.receptionDays == 0 &&
                        String.IsNullOrEmpty(a.deployedBattleId) && !reserved.Contains(a.aircraftId) &&
                        (current || a.installed.nativeDesignId == design.dataName)).ToList();
            });
        }
        private static StationAircraftQuote QuoteCore(TIHabModuleState module, int aircraftTier, int requestedCount, string targetDesignId)
        {
            CheckReady(module);
            if (requestedCount < 0 || requestedCount > Capacity(module))
                throw new InvalidOperationException(UI.AviationText.T("请选择容量范围内的建造数量。"));
            string id = module.ID.ToString();
            CarrierComplement owner = CarrierInventory.Complement(id);
            if (owner != null && owner.hangars.SelectMany(h => h.aircraft).Any(a => !String.IsNullOrEmpty(a.deployedBattleId)))
                throw new InvalidOperationException(UI.AviationText.T("飞机仍在出击中，请在战斗结束后补充飞机。"));
            if (Matches(module, owner) && CarrierInventory.HasServiceJob(id))
                throw new InvalidOperationException(UI.AviationText.T("此机场正在建造飞机，请等待当前订单完成后再下单。"));
            StationAircraftQuote quote = new StationAircraftQuote { ModuleId = id, Generation = Generation(module) };
            TISpaceShipTemplate chosen = null;
            if (targetDesignId != null)
            {
                chosen = AircraftBlueprintChoices.Resolve(module.ref_faction, targetDesignId);
                quote.Design = Snapshot(module, targetDesignId);
                quote.TargetDesignId = quote.Design.nativeDesignId; quote.TargetRevision = quote.Design.revision; quote.TargetPayload = quote.Design.payload;
                quote.AircraftTier = aircraftTier = quote.Design.tier;
                if (!Matches(module, owner) && !AircraftBlueprintChoices.IsCurrent(module.ref_faction, chosen))
                    throw new InvalidOperationException(UI.AviationText.Choose("首次建造请选择当前标准图纸。", "Choose a current standard for initial construction."));
            }
            if (Matches(module, owner))
            {
                List<StoredAircraft> missing = chosen == null ? owner.hangars.SelectMany(h => h.aircraft).Where(a => a.requiresRebuild).ToList() : BuildableBerths(owner, chosen, module.ref_faction);
                if (missing.Count == 0 && chosen != null) throw new InvalidOperationException(UI.AviationText.Choose("没有可按所选图纸建造的空位。跨机体换型请先在换装窗口设置空分队。", "No empty berths support the selected design. Set an empty squadron type in the refit panel to change airframe type."));
                if (missing.Count == 0) throw new InvalidOperationException(owner.stationRecoveryDays > 0 ?
                    UI.AviationText.T("幸存飞机正在自动整备，无需付款。完成整备后即可再次出击。") : UI.AviationText.T("飞机已满编，无需补造。"));
                if (requestedCount > 0) missing = missing.Take(requestedCount).ToList();
                Dictionary<string, double> resources = new Dictionary<string, double>(StringComparer.Ordinal);
                foreach (StoredAircraft aircraft in missing)
                {
                    if (aircraft.pending != null || aircraft.refitHours != 0) throw new InvalidOperationException(UI.AviationText.T("飞机的改装状态异常，无法补造。请重新读取存档后再试。"));
                    SavedAircraftDesign production = quote.Design ?? aircraft.installed;
                    CarrierSupply.AddResources(resources, production.resources);
                    quote.Hours += production.constructionHours;
                    quote.AircraftIds.Add(aircraft.aircraftId);
                }
                quote.Count = missing.Count;
                quote.Cost = NativeCost(resources);
                quote.Fingerprint = quote.Generation + "/replacement/" + String.Join(";", missing.Select(a =>
                    a.aircraftId + "/" + a.installed.payload + "/" + a.repairHours.ToString("R", CultureInfo.InvariantCulture)).ToArray());
            }
            else
            {
                quote.InitialConstruction = true; quote.AircraftTier = aircraftTier;
                quote.Design = quote.Design ?? Snapshot(module, aircraftTier);
                quote.Count = requestedCount == 0 ? Capacity(module) : requestedCount;
                quote.Hours = quote.Design.constructionHours * quote.Count;
                quote.Cost = NativeCost(quote.Design.resources.ToDictionary(p => p.Key, p => p.Value * quote.Count));
                quote.Fingerprint = quote.Generation + "/build/" + quote.Design.payload + "/" +
                    quote.Count.ToString(CultureInfo.InvariantCulture) + "/" + quote.Hours.ToString("R", CultureInfo.InvariantCulture);
            }
            quote.Fingerprint += "/target/" + (quote.TargetPayload ?? "per-berth") + "/" + quote.TargetRevision + "/" + quote.Hours.ToString("R", CultureInfo.InvariantCulture) + "/" +
                String.Join(";", quote.Cost.resourceCosts.OrderBy(v => v.resource).Select(v =>
                    v.resource + ":" + v.value.ToString("R", CultureInfo.InvariantCulture)).ToArray());
            return quote;
        }

        internal static void Start(TIHabModuleState module, StationAircraftQuote accepted)
        {
            if (accepted == null) throw new InvalidOperationException(UI.AviationText.T("请先查看报价。"));
            StationAircraftQuote current = accepted.TargetDesignId == null ? Quote(module, accepted.AircraftTier, accepted.Count) : Quote(module, accepted.TargetDesignId, accepted.Count);
            if (current.TargetRevision != accepted.TargetRevision || current.TargetPayload != accepted.TargetPayload || current.Fingerprint != accepted.Fingerprint || current.ModuleId != accepted.ModuleId)
                throw new InvalidOperationException(UI.AviationText.T("航空港或飞机设计已变化，请重新报价。"));
            TIFactionState faction = module.ref_faction;
            CarrierInventory.TransactionWithPayment(delegate(InventoryDocument candidate)
            {
                PurgeInvalid(candidate);
                CarrierComplement owner = candidate.carriers.FirstOrDefault(c => c.shipId == current.ModuleId);
                if (current.InitialConstruction)
                {
                    if (owner != null) throw new InvalidOperationException(UI.AviationText.T("机场已装备飞机，请重新查看补充飞机的费用。"));
                    CarrierBlueprint blueprint = new CarrierBlueprint {
                        stationModuleId = current.ModuleId, stationGeneration = current.Generation,
                        designId = "CO_Station_" + current.ModuleId + "_" + Guid.NewGuid().ToString("N"),
                        factionId = faction.ID.ToString()
                    };
                    owner = new CarrierComplement { stationModuleId = current.ModuleId, stationGeneration = current.Generation,
                        shipId = current.ModuleId, factionId = faction.ID.ToString(), carrierDesignId = blueprint.designId,
                        supplySchema = CarrierSupply.Schema, resupplyCapacity = 0, resupplyRemaining = 0 };
                    owner.stationHabId = module.hab.ID.ToString();
                    owner.stationTemplateName = module.moduleTemplate.dataName;
                    AppendSlots(owner, blueprint, Capacity(module), current.Design);
                    candidate.blueprints.Add(blueprint); candidate.carriers.Add(owner);
                }
                if (!Matches(module, owner) || candidate.serviceJobs.Any(j => j.shipId == current.ModuleId))
                    throw new InvalidOperationException(UI.AviationText.T("机场的建造任务已变化，请重新查看费用。"));
                List<StoredAircraft> replacements = owner.hangars.SelectMany(h => h.aircraft)
                    .Where(a => current.InitialConstruction || current.AircraftIds.Contains(a.aircraftId)).Take(current.Count).ToList();
                foreach (StoredAircraft aircraft in replacements)
                {
                    // Only purchased empty berths change design. Existing craft and
                    // other unpaid berths retain their installed configurations.
                    if (current.TargetDesignId != null)
                    {
                        if (!aircraft.requiresRebuild || aircraft.installed.tier != current.Design.tier)
                            throw new InvalidOperationException(UI.AviationText.Choose("机位已变化，请重新报价。", "Berths changed. Review the quote again."));
                        aircraft.installed = current.Design;
                    }
                    aircraft.damage = 1;
                    aircraft.repairHours = aircraft.installed.constructionHours;
                    aircraft.supplyHours = 0;
                    aircraft.supplyResources.Clear();
                }
                AircraftServiceJob job = new AircraftServiceJob { jobId = "station-service-" + Guid.NewGuid().ToString("N"),
                    shipId = current.ModuleId, factionId = faction.ID.ToString(), habId = module.hab.ID.ToString(),
                    lastProcessedDay = CarrierService.Today(), aircraftIds = replacements.Select(a => a.aircraftId).ToList() };
                foreach (ResourceValue value in current.Cost.resourceCosts) job.paidResources[value.resource.ToString()] = value.value;
                candidate.serviceJobs.Add(job);
            }, delegate {
                CheckReady(module);
                if (Generation(module) != current.Generation || module.ref_faction != faction || !current.Cost.CanAfford(faction))
                    throw new InvalidOperationException(UI.AviationText.T("航空港已变化或空间资源不足，没有开始任务。"));
                CompensatedPayment.Run(faction.resources, current.Cost.resourceCosts.Select(v => v.resource),
                    faction.Transactions, PaymentLabel, delegate { current.Cost.PayCost(faction, PaymentLabel); });
            });
        }

        internal static string Estimate(TIHabModuleState module, CarrierComplement owner, AircraftServiceJob job)
        {
            if (!Matches(module, owner)) return UI.AviationText.T("未装备飞机");
            string recovery = RecoveryStatus(module, owner);
            if (job == null) return recovery;
            if (!Working(module)) return recovery + UI.AviationText.T("\n建造暂停：设施未运行或正在交战");
            double perAircraft = AircraftConstructionRules.AirportHoursPerDay(Tier(module));
            List<StoredAircraft> targets = ServiceWork.Targets(owner, job);
            int days = ServiceWork.EstimateDays(targets, WorkStations(module) * perAircraft, perAircraft);
            if (days < 0) return UI.AviationText.T("无法估算完成日期");
            int offset = job.lastProcessedDay < CarrierService.Today() ? 1 : 0;
            TIDateTime date = new TIDateTime(TITimeState.Now()); date.AddDays(Math.Max(0, days - offset));
            int firstDays = ServiceWork.EstimateNextDelivery(targets, WorkStations(module) * perAircraft, perAircraft);
            TIDateTime first = new TIDateTime(TITimeState.Now()); first.AddDays(Math.Max(0, firstDays - offset));
            return recovery + UI.AviationText.T("\n下一架交付：") + first.ToCustomDateString() + UI.AviationText.T("；全部完成：") + date.ToCustomDateString();
        }
        internal static bool Working(TIHabModuleState module)
        {
            return IsBuilding(module) && module.active && !AirportCombatStatus.IsEngaged(module.hab) &&
                !module.hab.underBombardment && !module.hab.underAssault && IsPrimary(module);
        }
        internal static string RecoveryStatus(TIHabModuleState module, CarrierComplement owner)
        {
            if (owner.hangars.SelectMany(h => h.aircraft).Any(a => !String.IsNullOrEmpty(a.deployedBattleId)))
                return UI.AviationText.T("飞机出击中 · 战后需整备7天");
            if (owner.stationRecoveryDays == 0) return Working(module) ? UI.AviationText.T("整备就绪 · 完好飞机可再次出击") :
                UI.AviationText.T("无需整备 · 设施恢复运行后可出击");
            if (!Working(module)) return UI.AviationText.T("整备暂停 · 恢复运行后还需 ") + owner.stationRecoveryDays + UI.AviationText.T(" 天");
            TIDateTime date = new TIDateTime(TITimeState.Now()); date.AddDays(owner.stationRecoveryDays);
            return UI.AviationText.T("整备中 · 剩余 ") + owner.stationRecoveryDays + UI.AviationText.T(" 天 · 预计 ") + date.ToCustomDateString();
        }
        internal static void Daily(TIFactionState faction)
        {
            if (!Main.Active || !CarrierSaveIntegration.IsCampaignReady || faction == null) return;
            if (!CarrierInventory.HasStationInventory(faction.ID.ToString())) return;
            int day = CarrierService.Today();
            Dictionary<TIHabModuleState, int> delivered = new Dictionary<TIHabModuleState, int>();
            List<TIHabModuleState> recovered = new List<TIHabModuleState>();
            CarrierInventory.Transaction(delegate(InventoryDocument candidate) {
                PurgeInvalid(candidate);
                foreach (CarrierComplement owner in candidate.carriers.Where(c =>
                    !String.IsNullOrEmpty(c.stationModuleId) && c.factionId == faction.ID.ToString()))
                {
                    TIHabModuleState module = Resolve(owner.stationModuleId);
                    if (AirportRecoveryLedger.AdvanceDay(owner, day, Matches(module, owner) && Working(module)))
                        recovered.Add(module);
                }
                foreach (AircraftServiceJob job in candidate.serviceJobs.Where(j => j.factionId == faction.ID.ToString() && j.lastProcessedDay < day).ToList())
                {
                    CarrierComplement owner = candidate.carriers.First(c => c.shipId == job.shipId);
                    if (String.IsNullOrEmpty(owner.stationModuleId)) continue;
                    TIHabModuleState module = Resolve(owner.stationModuleId);
                    bool active = Matches(module, owner) && Working(module);
                    double perAircraft = AircraftConstructionRules.AirportHoursPerDay(Tier(module));
                    double allocation = active ? WorkStations(module) * perAircraft : 0;
                    int previousCount = job.aircraftIds.Count;
                    double beforeHours = ServiceWork.RemainingHours(owner, job);
                    if (ServiceWork.AdvanceDay(owner, job, day, allocation, perAircraft))
                        candidate.serviceJobs.Remove(job);
                    Logistics.AviationWorkBudget.Record("airport/" + owner.shipId, beforeHours - owner.hangars.SelectMany(h => h.aircraft).Where(a => job.aircraftIds.Contains(a.aircraftId)).Sum(a => ServiceWork.WorkHours(a)));
                    int count = previousCount - job.aircraftIds.Count;
                    if (count > 0) delivered[module] = count;
                }
            });
            foreach (KeyValuePair<TIHabModuleState, int> delivery in delivered) ReportCompleted(delivery.Key, false, delivery.Value);
            foreach (TIHabModuleState module in recovered) ReportCompleted(module, true);
        }
        private static void ReportCompleted(TIHabModuleState module, bool recovery = false, int delivered = 0)
        {
            if (module == null || module.ref_faction != GameControl.control.activePlayer) return;
            try {
                string title = module.hab.displayName + (recovery ? UI.AviationText.T("：飞机整备完成") : UI.AviationText.T("：交付 ") + delivered + UI.AviationText.T(" 架飞机"));
                string body = module.moduleTemplate.displayName + (recovery ?
                    UI.AviationText.T("幸存飞机已修复并补满油弹，可以再次出击。损失的飞机需在机场管理窗口付费补造。") :
                    UI.AviationText.T("本次已交付 ") + delivered + UI.AviationText.T(" 架，完工飞机可单独出击。") +
                    (CarrierInventory.HasServiceJob(module.ID.ToString()) ? UI.AviationText.T("剩余飞机继续建造。") : UI.AviationText.T("本次订单已全部完成。")));
                NotificationQueueItem item = new NotificationQueueItem { templateName = "LogOurFleetRepaired",
                    primaryFactions = new List<TIFactionState> { module.ref_faction },
                    relevantFactions = new List<TIFactionState> { module.ref_faction }, itemHeadline = title,
                    itemSummary = body, itemDetail = body, gotoGameState = module.hab,
                    icon = module.hab.iconResource, soundToPlay = "event:/SFX/UI_SFX/trig_SFX_RepairsComplete" };
                item.notificationDelegates.Add(SpecialNotificationDelegate.SelectHabNoCamera);
                AddNotification.Invoke(null, new object[] { item, false });
            }
            catch (Exception error) { Main.Log("[Station aircraft] Completion notification failed: " + error); }
        }
    }
}
