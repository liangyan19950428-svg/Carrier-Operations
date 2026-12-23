using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using CarrierOperations.Core;
using CarrierOperations.Runtime.Designer;
using CarrierOperations.Runtime.Inventory;
using CarrierOperations.Runtime.Maintenance;
using CarrierOperations.Runtime.Persistence;
using CarrierOperations.Runtime.Stations;
using CarrierOperations.Runtime.UI;
using HarmonyLib;
using PavonisInteractive.TerraInvicta;

namespace CarrierOperations.Runtime.Logistics
{
    internal sealed class AircraftRefitQuote
    {
        internal string OwnerId, HabId, Fingerprint, TargetDesignId, TargetPayload;
        internal int TargetRevision;
        internal int Tier, RequestedCount;
        internal List<string> SelectedIds;
        internal List<AircraftRefitLine> Lines = new List<AircraftRefitLine>();
        internal TIResourcesCost Cost;
        internal double Hours;
    }

    // Records actual production/repair expenditure before allocating the remaining
    // work to refits. No second copy of a shipyard or airport production budget.
    internal static class AviationWorkBudget
    {
        private static int day;
        private static readonly Dictionary<string, double> used = new Dictionary<string, double>(StringComparer.Ordinal);
        private static void Today() { int now = CarrierService.Today(); if (day != now) { day = now; used.Clear(); } }
        internal static void Reset() { day = 0; used.Clear(); }
        internal static void Record(string key, double hours) { Today(); double previous; used.TryGetValue(key, out previous); used[key] = previous + Math.Max(0, hours); }
        internal static double Available(string key, double capacity) { Today(); double previous; used.TryGetValue(key, out previous); return Math.Max(0, capacity - previous); }
    }

    internal static class AircraftRefitService
    {
        private static string L(string zh, string en) { return AviationText.Choose(zh, en); }
        internal static bool IsReserved(InventoryDocument document, string aircraftId)
        { return document.aircraftRefits.Any(o => o.lines.Any(l => l.aircraftId == aircraftId)); }
        internal static bool Reserved(string aircraftId) { return CarrierInventory.Read(d => IsReserved(d, aircraftId)); }
        internal static TISpaceShipState Ship(string id)
        { int number; TISpaceShipState ship; return Int32.TryParse(id, out number) && new GameStateID(number).TryGetState(out ship) ? ship : null; }
        internal static CarrierComplement Check(TIFactionState faction, string ownerId, out TIHabState hab)
        {
            if (!Main.Active || !CarrierSaveIntegration.IsCampaignReady || faction == null || faction.IsAlienFaction)
                throw new InvalidOperationException(L("航空后勤尚未就绪。", "Aviation logistics is unavailable."));
            CarrierComplement owner = CarrierInventory.Complement(ownerId); hab = null;
            if (owner == null || owner.factionId != faction.ID.ToString())
                throw new InvalidOperationException(L("请选择本派系的航空设施或母舰。", "Select an aviation host owned by your faction."));
            if (CarrierRefit.IsLocked(ownerId)) throw new InvalidOperationException(L("航空舰正在改装。", "The carrier is being refitted."));
            if (!String.IsNullOrEmpty(owner.stationModuleId))
            {
                TIHabModuleState module = StationHangars.Resolve(ownerId);
                if (!StationHangars.Matches(module, owner) || !StationHangars.Working(module))
                    throw new InvalidOperationException(L("机场必须正常运行且未交战。", "The airbase must be operational and out of combat."));
                hab = module.hab;
            }
            else
            {
                string reason;
                if (!CarrierService.Yard(Ship(ownerId), null, out hab, out reason)) throw new InvalidOperationException(reason);
            }
            return owner;
        }
        internal static SavedAircraftDesign Freeze(TIFactionState faction, TISpaceShipTemplate design)
        {
            if (!AircraftDesignLibrary.CanPublish(faction, design)) throw new InvalidOperationException(L("目标飞机设计不符合已研究装备和动力配置要求。", "The target aircraft design does not meet researched equipment and power-system requirements."));
            DesignSnapshot snapshot = AircraftDesignLibrary.Snapshot(faction, design);
            SavedAircraftDesign result = new SavedAircraftDesign { designId = snapshot.DesignId, revision = snapshot.Revision,
                nativeDesignId = snapshot.TemplateName, tier = snapshot.Tier, constructionHours = snapshot.ConstructionHours,
                constructionRevision = AircraftConstructionRules.Revision, payload = snapshot.SerializedDesign,
                wetMassTons = design.wetMass_tons, propellantMassTons = design.propellantMass_tons,
                physicsRevision = CarrierInventory.CurrentPhysicsRevision, missionControl = 0 };
            foreach (ResourceValue value in design.spaceResourceConstructionCost(true, null, true, false, true).resourceCosts)
            { double prior; result.resources.TryGetValue(value.resource.ToString(), out prior); result.resources[value.resource.ToString()] = prior + value.value; }
            return result;
        }
        private static TIResourcesCost NativeCost(IDictionary<string, double> resources)
        {
            TIResourcesCost result = new TIResourcesCost();
            foreach (KeyValuePair<string, double> item in resources)
            { FactionResource kind; if (!Enum.TryParse(item.Key, out kind) || !TIResourcesCost.spaceResources.Contains(kind) || !Finite(item.Value)) throw new InvalidOperationException("Invalid refit price."); if (item.Value > 0) result.AddCost(kind, (float)item.Value, false); }
            return result;
        }
        private static bool Finite(double n) { return !Double.IsNaN(n) && !Double.IsInfinity(n) && n >= 0; }
        internal static AircraftRefitQuote Quote(TIFactionState faction, string ownerId, int tier, int count = 0, IEnumerable<string> selection = null)
        {
            TISpaceShipTemplate target = AircraftDesignLibrary.Current(faction, tier);
            return Quote(faction, ownerId, target == null ? null : target.dataName, count, selection);
        }
        internal static AircraftRefitQuote Quote(TIFactionState faction, string ownerId, string targetDesignId, int count = 0, IEnumerable<string> selection = null)
        {
            TIHabState hab; CarrierComplement owner = Check(faction, ownerId, out hab);
            TISpaceShipTemplate target = AircraftBlueprintChoices.Resolve(faction, targetDesignId);
            int tier = AircraftDesignLibrary.Tier(target);
            if (!AircraftBlueprintChoices.IsCurrent(faction, target)) throw new InvalidOperationException(L("请选择此机体的当前标准图纸。", "Select the current standard for this airframe."));
            if (tier < 1 || tier > 4 || count < 0) throw new ArgumentOutOfRangeException("tier/count");
            if (owner.stationRecoveryDays > 0) throw new InvalidOperationException(L("请等待机场接收或战后整备完成。", "Wait for airbase reception or post-sortie recovery to finish."));
            SavedAircraftDesign frozen = Freeze(faction, target);
            InventoryDocument document = CarrierInventory.Read(d => d);
            HashSet<string> paid = new HashSet<string>(document.serviceJobs.SelectMany(j => j.aircraftIds));
            AircraftRefitQuote quote = new AircraftRefitQuote { OwnerId = ownerId, HabId = hab.ID.ToString(), Tier = tier, RequestedCount = count, TargetDesignId = frozen.nativeDesignId, TargetRevision = frozen.revision, TargetPayload = frozen.payload };
            quote.SelectedIds = selection == null ? null : selection.Distinct().OrderBy(x => x, StringComparer.Ordinal).ToList();
            Dictionary<string, double> cost = new Dictionary<string, double>(StringComparer.Ordinal);
            foreach (StoredAircraft aircraft in owner.hangars.Where(h => h.tier == tier).OrderBy(h => h.slot).SelectMany(h => h.aircraft.OrderBy(a => a.flightNumber)))
            {
                if ((quote.SelectedIds != null && !quote.SelectedIds.Contains(aircraft.aircraftId)) || !aircraft.Ready || aircraft.receptionDays > 0 || paid.Contains(aircraft.aircraftId) || IsReserved(document, aircraft.aircraftId)) continue;
                TISpaceShipTemplate old = CarrierInventory.ResolveAircraft(aircraft.installed, faction);
                // Native comparison is one-way; removing equipment is a real refit.
                if (target.IsDuplicateOf(old) && old.IsDuplicateOf(target)) continue;
                // This native price method does NOT apply the native old/new
                // reactor-class gate. Final-design validation above remains mandatory.
                TIResourcesCost native = target.RefitResourceCost(null, old, true, false, null);
                AircraftRefitLine line = new AircraftRefitLine { aircraftId = aircraft.aircraftId, originalPayload = aircraft.installed.payload,
                    target = frozen, totalHours = Math.Max(1, target.GetRefitBuildTimeDays(null, old) * 24.0) };
                line.remainingHours = line.totalHours;
                foreach (ResourceValue value in native.resourceCosts)
                    if (TIResourcesCost.spaceResources.Contains(value.resource))
                    { string key = value.resource.ToString(); double previous; line.paidResources.TryGetValue(key, out previous); line.paidResources[key] = previous + Math.Max(0, value.value); }
                CarrierSupply.AddResources(cost, line.paidResources); quote.Lines.Add(line); quote.Hours += line.totalHours;
                if (count > 0 && quote.Lines.Count >= count) break;
            }
            if (quote.Lines.Count == 0) throw new InvalidOperationException(L("没有可换装的就绪飞机：可能已使用当前标准，或正在整备、接收、出击。", "No ready aircraft can be refitted: they may already use the current standard or be servicing, receiving, or deployed."));
            quote.Cost = NativeCost(cost);
            quote.Fingerprint = ownerId + "/" + quote.HabId + "/" + frozen.payload + "/" + String.Join(";", quote.Lines.Select(l => l.aircraftId + ":" + l.originalPayload + ":" + l.totalHours.ToString("R", CultureInfo.InvariantCulture) + ":" + String.Join(",", l.paidResources.OrderBy(p => p.Key).Select(p => p.Key + "=" + p.Value.ToString("R", CultureInfo.InvariantCulture)).ToArray())).ToArray());
            return quote;
        }
        internal static void Start(TIFactionState faction, AircraftRefitQuote accepted)
        {
            if (accepted == null) throw new InvalidOperationException(L("请先查看改装报价。", "Review a refit quote first."));
            AircraftRefitQuote current = Quote(faction, accepted.OwnerId, accepted.TargetDesignId, accepted.RequestedCount, accepted.SelectedIds);
            if (current.TargetRevision != accepted.TargetRevision || current.TargetPayload != accepted.TargetPayload || current.Fingerprint != accepted.Fingerprint) throw new InvalidOperationException(L("报价已变化，请重新查看。", "The quote changed. Review it again."));
            CarrierInventory.TransactionWithPayment(delegate(InventoryDocument document) {
                foreach (AircraftRefitLine line in current.Lines) if (IsReserved(document, line.aircraftId)) throw new InvalidOperationException("Aircraft already reserved.");
                document.aircraftRefits.Add(new AircraftRefitOrder { jobId = "aircraft-refit-" + Guid.NewGuid().ToString("N"),
                    ownerId = current.OwnerId, factionId = faction.ID.ToString(), habId = current.HabId,
                    lastProcessedDay = CarrierService.Today(), lines = current.Lines });
            }, delegate { if (!current.Cost.CanAfford(faction)) throw new InvalidOperationException(L("空间资源不足。", "Insufficient space resources."));
                CompensatedPayment.Run(faction.resources, current.Cost.resourceCosts.Select(v => v.resource), faction.Transactions, "Aircraft Refit",
                    delegate { current.Cost.PayCost(faction, "Aircraft Refit"); }); });
        }
        internal static void CancelWaiting(TIFactionState faction, string jobId)
        {
            InventoryDocument before = CarrierInventory.Snapshot();
            AircraftRefitOrder prior = before.aircraftRefits.FirstOrDefault(o => o.jobId == jobId && o.factionId == faction.ID.ToString());
            if (prior == null) throw new InvalidOperationException(L("订单已结束。", "The order has ended."));
            Dictionary<string, double> refund = new Dictionary<string, double>(StringComparer.Ordinal);
            foreach (AircraftRefitLine line in prior.lines.Where(l => !l.started)) CarrierSupply.AddResources(refund, line.paidResources);
            CarrierInventory.TransactionWithPayment(delegate(InventoryDocument document) {
                AircraftRefitOrder order = document.aircraftRefits.First(o => o.jobId == jobId);
                order.lines.RemoveAll(l => !l.started); if (order.lines.Count == 0) document.aircraftRefits.Remove(order);
            }, delegate { Refund(faction, refund); });
        }
        private static void Refund(TIFactionState faction, IDictionary<string, double> refund)
        {
            TIResourcesCost cost = NativeCost(refund);
            CompensatedPayment.Run(faction.resources, cost.resourceCosts.Select(v => v.resource), faction.Transactions, "Aircraft Refund", delegate {
                foreach (ResourceValue value in cost.resourceCosts) faction.AddToCurrentResource(value.value, value.resource, false, "Aircraft Refund"); });
        }
        internal static void Retire(TIFactionState faction, string ownerId, IEnumerable<string> ids)
        {
            TIHabState hab; CarrierComplement owner = Check(faction, ownerId, out hab);
            HashSet<string> wanted = new HashSet<string>(ids ?? new string[0]);
            InventoryDocument before = CarrierInventory.Snapshot();
            List<StoredAircraft> targets = owner.hangars.SelectMany(h => h.aircraft).Where(a => wanted.Contains(a.aircraftId)).ToList();
            if (targets.Count == 0 || targets.Count != wanted.Count || targets.Any(a => a.requiresRebuild || a.receptionDays > 0 || !String.IsNullOrEmpty(a.deployedBattleId) || IsReserved(before, a.aircraftId) || before.serviceJobs.Any(j => j.aircraftIds.Contains(a.aircraftId))))
                throw new InvalidOperationException(L("所选飞机正在作业、出击或已不存在，不能退役。", "Selected aircraft are working, deployed or missing and cannot be retired."));
            Dictionary<string, double> refund = RetirementRefund(faction, targets);
            CarrierInventory.TransactionWithPayment(delegate(InventoryDocument document) {
                foreach (StoredAircraft aircraft in document.carriers.First(c => c.shipId == ownerId).hangars.SelectMany(h => h.aircraft).Where(a => wanted.Contains(a.aircraftId)))
                { aircraft.requiresRebuild = true; aircraft.damage = 1; aircraft.repairHours = aircraft.installed.constructionHours; aircraft.supplyHours = 0; aircraft.propellantFraction = 0; aircraft.ammunitionFraction = 0; aircraft.supplyResources.Clear(); }
            }, delegate { Refund(faction, refund); }); Refresh(ownerId);
        }
        internal static Dictionary<string, double> RetirementRefund(TIFactionState faction, IEnumerable<StoredAircraft> targets)
        {
            Dictionary<string, double> refund = new Dictionary<string, double>(StringComparer.Ordinal);
            foreach (StoredAircraft aircraft in targets)
            {
                TISpaceShipTemplate design = CarrierInventory.ResolveAircraft(aircraft.installed, faction);
                // Dry equipment only; never mutate the design's full construction cache.
                Dictionary<string, double> dry = new Dictionary<string, double>(StringComparer.Ordinal);
                foreach (ResourceValue resource in design.spaceResourceConstructionCost(false, null, false, true, true).resourceCosts)
                { double prior; dry.TryGetValue(resource.resource.ToString(), out prior); dry[resource.resource.ToString()] = prior + Math.Max(0, resource.value); }
                foreach (TIShipWeaponTemplate weapon in design.allWeaponTemplates.Where(w => w.ref_projectileWeapon != null))
                    foreach (ResourceValue ammo in weapon.ref_projectileWeapon.magazineCost(design.magazineModuleMultiplier).resourceCosts)
                    { string key = ammo.resource.ToString(); double prior; dry.TryGetValue(key, out prior); dry[key] = Math.Max(0, prior - ammo.value); }
                CarrierSupply.AddResources(refund, dry.ToDictionary(p => p.Key, p => p.Value * TemplateManager.global.scuttleRefund * (1 - aircraft.damage)));
            }
            return refund;
        }
        internal static void ReequipEmptyHangar(TIFactionState faction, string ownerId, int slot, int tier)
        {
            TISpaceShipTemplate target = AircraftDesignLibrary.Current(faction, tier);
            ReequipEmptyHangar(faction, ownerId, slot, target == null ? null : target.dataName);
        }
        internal static void ReequipEmptyHangar(TIFactionState faction, string ownerId, int slot, string targetDesignId)
        {
            TISpaceShipTemplate design = AircraftBlueprintChoices.Resolve(faction, targetDesignId);
            int tier = AircraftDesignLibrary.Tier(design);
            if (!AircraftBlueprintChoices.IsCurrent(faction, design)) throw new InvalidOperationException(L("请选择当前标准图纸。", "Select a current standard design."));
            TIHabState hab; CarrierComplement owner = Check(faction, ownerId, out hab);
            if (String.IsNullOrEmpty(owner.stationModuleId) || tier > StationHangars.Tier(StationHangars.Resolve(ownerId)) + 1)
                throw new InvalidOperationException(L("此机场不支持所选机体。母舰更换机库类型需进行舰船改装。", "This airbase does not support the selected airframe. Carrier hangar types require a ship refit."));
            SavedAircraftDesign target = Freeze(faction, design);
            CarrierInventory.Transaction(delegate(InventoryDocument document) {
                CarrierComplement carrier = document.carriers.First(c => c.shipId == ownerId);
                HangarComplement hangar = carrier.hangars.First(h => h.slot == slot);
                if (hangar.aircraft.Any(a => !a.requiresRebuild || IsReserved(document, a.aircraftId) || document.serviceJobs.Any(j => j.aircraftIds.Contains(a.aircraftId))))
                    throw new InvalidOperationException(L("请先调出或退役这个分队的全部飞机，并完成或取消订单。", "Transfer or retire every aircraft in this squadron and finish or cancel its orders first."));
                hangar.tier = tier;
                HangarBlueprint blueprint = document.blueprints.First(b => b.designId == carrier.carrierDesignId).hangars.First(h => h.slot == slot);
                blueprint.tier = tier; blueprint.aircraft = target;
                foreach (StoredAircraft aircraft in hangar.aircraft) { aircraft.installed = target; aircraft.repairHours = target.constructionHours; }
                while (hangar.aircraft.Count < 4) hangar.aircraft.Add(new StoredAircraft { aircraftId = Guid.NewGuid().ToString("N"), installed = target, requiresRebuild = true, damage = 1, repairHours = target.constructionHours, propellantFraction = 0, ammunitionFraction = 0, supplySchema = CarrierSupply.Schema });
            });
        }
        internal static void Validate(InventoryDocument document)
        {
            if (document.aircraftRefits == null || document.aircraftRefits.Count > 100000) throw new InvalidOperationException("Invalid refit ledger.");
            HashSet<string> jobs = new HashSet<string>(), aircraftIds = new HashSet<string>();
            foreach (AircraftRefitOrder order in document.aircraftRefits)
            {
                if (order == null || !CarrierInventory.Id(order.jobId) || !jobs.Add(order.jobId) || !CarrierInventory.EntityId(order.ownerId) || !CarrierInventory.EntityId(order.factionId) || !CarrierInventory.EntityId(order.habId) || order.lastProcessedDay == 0 || !CarrierInventory.ServiceDay(order.lastProcessedDay) || order.lines == null || order.lines.Count == 0 || order.lines.Count > 512) throw new InvalidOperationException("Invalid refit order.");
                foreach (AircraftRefitLine line in order.lines)
                {
                    if (line == null || !CarrierInventory.Id(line.aircraftId) || !aircraftIds.Add(line.aircraftId) || line.target == null || String.IsNullOrEmpty(line.originalPayload) || line.originalPayload.Length > 1024 * 1024 || !Finite(line.totalHours) || line.totalHours <= 0 || line.totalHours > 1e8 || !Finite(line.remainingHours) || line.remainingHours > line.totalHours || line.remainingHours <= 0) throw new InvalidOperationException("Invalid refit line.");
                    CarrierInventory.ValidateDesign(line.target);
                    CarrierInventory.ValidateResources(line.paidResources, "Invalid aircraft refit payment.");
                    CarrierComplement owner = document.carriers.FirstOrDefault(c => c.shipId == order.ownerId);
                    if (owner == null) continue; // lost hosts are purged on the next daily update
                    if (owner.factionId != order.factionId) throw new InvalidOperationException("Aircraft refit ownership changed.");
                    StoredAircraft plane = owner.hangars.SelectMany(h => h.aircraft).FirstOrDefault(a => a.aircraftId == line.aircraftId);
                    if (plane == null) continue; // native loss settles before the queued work is purged
                    if (plane.installed.tier != line.target.tier || plane.installed.payload != line.originalPayload || (line.started && (plane.pending == null || plane.pending.payload != line.target.payload || Math.Abs(plane.refitHours - line.remainingHours) > 0.00001))) throw new InvalidOperationException("Refit ledger and airframe disagree.");
                }
            }
        }
        internal static void Daily(TIFactionState faction)
        {
            if (!Main.Active || !CarrierSaveIntegration.IsCampaignReady || faction == null) return;
            if (!CarrierInventory.Read(d => d.aircraftRefits.Any(o => o.factionId == faction.ID.ToString()))) return;
            int day = CarrierService.Today();
            List<string> refresh = new List<string>(); Dictionary<string, int> completed = new Dictionary<string, int>();
            Dictionary<string, double> refunds = new Dictionary<string, double>(StringComparer.Ordinal);
            CarrierInventory.TransactionWithPayment(delegate(InventoryDocument document) {
                foreach (AircraftRefitOrder order in document.aircraftRefits.Where(o => o.factionId == faction.ID.ToString() && o.lastProcessedDay < day).OrderBy(o => o.jobId).ToList())
                {
                    order.lastProcessedDay = day;
                    CarrierComplement owner = document.carriers.FirstOrDefault(c => c.shipId == order.ownerId);
                    if (owner == null) { document.aircraftRefits.Remove(order); continue; }
                    foreach (AircraftRefitLine lost in order.lines.Where(l => !owner.hangars.SelectMany(h => h.aircraft).Any(a => a.aircraftId == l.aircraftId && !a.requiresRebuild)).ToList())
                    { if (!lost.started) CarrierSupply.AddResources(refunds, lost.paidResources); order.lines.Remove(lost); }
                    if (order.lines.Count == 0) { document.aircraftRefits.Remove(order); continue; }
                    TIHabState hab; try { Check(faction, order.ownerId, out hab); } catch (InvalidOperationException) { continue; }
                    if (hab.ID.ToString() != order.habId || owner.stationRecoveryDays > 0) continue;
                    TIHabModuleState module = String.IsNullOrEmpty(owner.stationModuleId) ? null : StationHangars.Resolve(owner.stationModuleId);
                    double perPlane = module == null ? 24 : AircraftConstructionRules.AirportHoursPerDay(StationHangars.Tier(module));
                    string budgetKey = module == null ? "yard/" + order.habId : "airport/" + owner.shipId;
                    double capacity = (module == null ? CarrierService.OperationalFacilities(hab) : StationHangars.WorkStations(module)) * perPlane;
                    double available = AviationWorkBudget.Available(budgetKey, capacity), used = 0;
                    foreach (AircraftRefitLine line in order.lines.OrderByDescending(l => l.started).ToList())
                    {
                        StoredAircraft plane = owner.hangars.SelectMany(h => h.aircraft).First(a => a.aircraftId == line.aircraftId);
                        if (available <= 0 || plane.receptionDays > 0 || !String.IsNullOrEmpty(plane.deployedBattleId) || plane.damage > 0 || plane.repairHours > 0 || plane.supplyHours > 0) continue;
                        if (!line.started)
                        {
                            if (!plane.Ready || plane.installed.payload != line.originalPayload || document.serviceJobs.Any(j => j.aircraftIds.Contains(plane.aircraftId))) continue;
                            line.started = true; plane.pending = line.target; plane.refitHours = line.remainingHours;
                        }
                        double work = Math.Min(line.remainingHours, Math.Min(perPlane, available));
                        line.remainingHours -= work; plane.refitHours = line.remainingHours; available -= work; used += work;
                        if (line.remainingHours <= 0.0000001)
                        {
                            plane.installed = line.target; plane.pending = null; plane.refitHours = 0;
                            plane.propellantFraction = 1; plane.ammunitionFraction = 1; plane.supplyResources.Clear();
                            order.lines.Remove(line); int count; completed.TryGetValue(owner.shipId, out count); completed[owner.shipId] = count + 1;
                        }
                    }
                    AviationWorkBudget.Record(budgetKey, used); if (used > 0) refresh.Add(owner.shipId);
                    if (order.lines.Count == 0) document.aircraftRefits.Remove(order);
                }
            }, delegate { Refund(faction, refunds); });
            foreach (string id in refresh.Distinct()) Refresh(id);
            foreach (KeyValuePair<string, int> item in completed) Report(faction, item.Key, item.Value);
        }
        internal static string Estimate(TIFactionState faction, string ownerId, double extraHours = 0)
        {
            TIHabState hab; CarrierComplement owner;
            try { owner = Check(faction, ownerId, out hab); }
            catch (InvalidOperationException error) { return error.Message; }
            InventoryDocument document = CarrierInventory.Read(d => d);
            TIHabModuleState module = String.IsNullOrEmpty(owner.stationModuleId) ? null : StationHangars.Resolve(owner.stationModuleId);
            double rate = module == null ? 24 : AircraftConstructionRules.AirportHoursPerDay(StationHangars.Tier(module));
            int slots = module == null ? CarrierService.OperationalFacilities(hab) : StationHangars.WorkStations(module);
            var orders = document.aircraftRefits.Where(o => o.habId == hab.ID.ToString() && (module == null ? document.carriers.Any(c => c.shipId == o.ownerId && String.IsNullOrEmpty(c.stationModuleId)) : o.ownerId == ownerId)).ToList();
            double hours = extraHours + orders.Sum(o => o.lines.Sum(l => l.remainingHours));
            double longest = orders.SelectMany(o => o.lines).Select(l => l.remainingHours).DefaultIfEmpty(0).Max();
            foreach (AircraftServiceJob job in document.serviceJobs.Where(j => j.habId == hab.ID.ToString()))
            {
                CarrierComplement jobOwner = document.carriers.FirstOrDefault(c => c.shipId == job.shipId);
                if (jobOwner == null || (module == null ? !String.IsNullOrEmpty(jobOwner.stationModuleId) : job.shipId != ownerId)) continue;
                hours += jobOwner.hangars.SelectMany(h => h.aircraft).Where(a => job.aircraftIds.Contains(a.aircraftId)).Sum(a => ServiceWork.WorkHours(a));
            }
            if (hours <= 0 || slots <= 0) return "";
            int days = (int)Math.Ceiling(Math.Max(hours / (rate * slots), longest / rate));
            days += Math.Max(owner.stationRecoveryDays, owner.hangars.SelectMany(h => h.aircraft).Select(a => a.receptionDays).DefaultIfEmpty(0).Max());
            TIDateTime date = new TIDateTime(TITimeState.Now()); date.AddDays(days);
            return L("预计全部完成：", "Estimated final completion: ") + date.ToCustomDateString() + L("（现有工单、持续运行）", " (current orders, continuous operation)");
        }
        private static void Refresh(string id) { TISpaceShipState ship = Ship(id); if (ship != null) CarrierEconomics.RefreshShip(ship); }
        private static void Report(TIFactionState faction, string ownerId, int count)
        {
            Main.Log("[Aircraft refit] Completed " + count + " aircraft at " + ownerId);
            if (faction != GameControl.control.activePlayer) return;
            try {
                CarrierComplement owner = CarrierInventory.Complement(ownerId);
                TIGameState target = String.IsNullOrEmpty(owner.stationModuleId) ? (TIGameState)Ship(ownerId) : StationHangars.Resolve(ownerId).hab;
                string title = L("飞机改装完成", "Aircraft refit complete"), body = count + L(" 架飞机已完成改装，可以出击。其余订单继续作业。", " aircraft have completed refitting and are ready. Remaining orders continue.");
                NotificationQueueItem item = new NotificationQueueItem { templateName = "LogOurFleetRepaired", primaryFactions = new List<TIFactionState> { faction }, relevantFactions = new List<TIFactionState> { faction }, itemHeadline = title, itemSummary = body, itemDetail = body, gotoGameState = target, soundToPlay = "event:/SFX/UI_SFX/trig_SFX_RepairsComplete" };
                AccessTools.Method(typeof(TINotificationQueueState), "AddItem").Invoke(null, new object[] { item, false });
            } catch (Exception error) { Main.Log("[Aircraft refit] Notification failed: " + error.Message); }
        }
    }
}
