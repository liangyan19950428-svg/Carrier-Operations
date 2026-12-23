using System;
using System.Collections.Generic;
using System.Linq;
using CarrierOperations.Runtime.Inventory;
using CarrierOperations.Runtime.Hangars;
using CarrierOperations.Runtime.Maintenance;
using CarrierOperations.Runtime.UI;
using HarmonyLib;
using Newtonsoft.Json;
using PavonisInteractive.TerraInvicta;

namespace CarrierOperations.Runtime.Logistics
{
    // The native order and old inventory are the escrow: no second copy of any aircraft.
    [JsonObject(ItemRequired = Required.Always)]
    public sealed class CarrierRefitOrder
    {
        public string shipId, factionId, oldDesignId, newDesignId, yardId;
        public int createdDay;
    }

    internal sealed class CarrierRefitContext
    {
        internal TIFactionState Faction;
        internal TIHabModuleState Yard;
        internal ShipConstructionQueueItem Item;
        internal TISpaceShipState Replacement;
        internal bool Cancel, Used;
    }

    internal static class CarrierRefit
    {
        [ThreadStatic] private static List<CarrierRefitContext> contexts;
        internal static bool IsLocked(string shipId)
        { return CarrierInventory.HasCarrierRefit(shipId); }

        internal static bool Applies(TISpaceShipTemplate design, TISpaceShipTemplate old)
        { return Main.Active && (HangarDesigner.CanInstallHangar(design) || HangarDesigner.CanInstallHangar(old)); }

        // The native player action ignores the queue method's return value and
        // always detaches a refitting ship. Check the actual insertion ourselves.
        internal static bool Start(TISpaceShipState ship, TISpaceShipTemplate target, out string reason)
        { return Start(ship, target, null, false, 1f, null, out reason); }

        internal static bool Start(TISpaceShipState ship, TISpaceShipTemplate target, TIHabModuleState selectedYard,
            bool allowPayFromEarth, float resourceFraction, FactionGoal_Fleet goal, out string reason)
        {
            reason = null;
            TIHabState hab;
            if (ship == null || !Applies(target, ship.template))
            { reason = AviationText.Choose("请选择航空舰及同船体的新设计。", "Select an aviation ship and a new design of the same hull."); return false; }
            if (IsLocked(ship.ID.ToString()))
            { reason = AviationText.Choose("该舰已有改装订单。", "This ship already has a refit order."); return false; }
            if (!CarrierService.Yard(ship, null, out hab, out reason) ||
                !Allowed(ship.faction, target, ship.template, ship, out reason)) return false;
            TIFactionState faction = ship.faction;
            TISpaceFleetState fleet = ship.fleet;
            List<TIHabModuleState> yards = hab.CompletedShipyards().Where(y => TIGameState.Valid(y) && y.hab == hab &&
                y.completed && y.active && y.moduleTemplate != null && y.moduleTemplate.allowsShipConstruction &&
                faction.nShipyardQueues.ContainsKey(y)).ToList();
            TIHabModuleState yard = selectedYard ?? yards.OrderBy(y => faction.nShipyardQueues[y].Sum(q => q.daysToCompletion)).FirstOrDefault();
            if (yard == null || !yards.Contains(yard))
            { reason = AviationText.Choose("请选择停靠基地内正在运行的造船厂。", "Select an operational shipyard at the ship's current port."); return false; }
            List<ShipConstructionQueueItem> before = faction.nShipyardQueues[yard].ToList();
            faction.AddShipToShipyardQueue(yard, target, allowPayFromEarth, resourceFraction, goal, true, ship.template, ship);
            ShipConstructionQueueItem queued = faction.nShipyardQueues[yard].FirstOrDefault(q => !before.Contains(q) &&
                q.isRefit && q.originalSpaceShipState == ship && q.shipDesign == target);
            // False may simply mean that an accepted native order is waiting for
            // payment. Only absence from the queue means the action was rejected.
            if (queued == null)
            { reason = AviationText.Choose("改装订单未能加入队列，舰船仍留在原舰队。", "The refit order was not queued; the ship remains with its fleet."); return false; }
            Record(faction, yard, queued);
            foreach (TICouncilorState passenger in ship.councilorPassengers.ToList()) passenger.SetLocation(hab);
            fleet.RemoveShipsFromFleet(new List<TISpaceShipState> { ship });
            faction.CompleteMilestone(CampaignMilestone.TutorialBuildShip);
            return true;
        }

        internal static void ShowRejection(TISpaceShipState ship, string reason)
        {
            CarrierConstruction.Reject(reason);
            if (ship == null || ship.faction == null || !ship.faction.isActivePlayer) return;
            try
            {
                NotificationQueueItem item = new NotificationQueueItem {
                    templateName = "LogOurFleetRepaired", primaryFactions = new List<TIFactionState> { ship.faction },
                    relevantFactions = new List<TIFactionState> { ship.faction }, alertBlockFaction = null,
                    icon = ship.fleet.iconResource, itemHeadline = AviationText.Choose("无法改装航空舰", "Aviation ship refit unavailable"),
                    itemSummary = reason, itemDetail = reason, gotoGameState = ship.fleet
                };
                item.notificationDelegates.Add(SpecialNotificationDelegate.SelectFleetNoCamera);
                AccessTools.Method(typeof(TINotificationQueueState), "AddItem").Invoke(null, new object[] { item, false });
            }
            catch (Exception error) { Main.Log("[Carrier refit] Notice failed: " + error); }
        }

        internal static bool PartRules(TISpaceShipTemplate design, TISpaceShipTemplate old)
        {
            if (design == null || old == null || design == old || design.hullName != old.hullName ||
                design.IsDuplicateOf(old) || !design.ValidTemplate || design.powerPlantTemplate == null || design.driveTemplate == null ||
                !design.powerPlantTemplate.IsValidRefitPart(old) || !design.driveTemplate.IsValidRefitPart(old) ||
                design.heatSinkModules.Count < old.heatSinkModules.Count || design.batteryModules.Count < old.batteryModules.Count ||
                !design.AreWeaponModulesValidForRefit(old)) return false;
            // Exclude aviation modules only. All ordinary utility refit rules remain native.
            TISpaceShipTemplate a = design.Clone(design.dataName + "_CO_refit_check", design.factionName);
            TISpaceShipTemplate b = old.Clone(old.dataName + "_CO_refit_check", old.factionName);
            a.moduleTemplateEntries = a.moduleTemplateEntries.Where(e => !HangarPairLayout.IsHangar(e.moduleName)).ToList();
            b.moduleTemplateEntries = b.moduleTemplateEntries.Where(e => !HangarPairLayout.IsHangar(e.moduleName)).ToList();
            string reason;
            return a.AreUtilityModulesValidForRefit(b) && HangarDesigner.Validate(design, out reason);
        }

        internal static bool SameHangarLayout(TISpaceShipTemplate a, TISpaceShipTemplate b)
        {
            return a.moduleTemplateEntries.Where(e => HangarPairLayout.IsHangar(e.moduleName))
                .Select(e => e.slot + "/" + e.moduleName).OrderBy(x => x, StringComparer.Ordinal)
                .SequenceEqual(b.moduleTemplateEntries.Where(e => HangarPairLayout.IsHangar(e.moduleName))
                .Select(e => e.slot + "/" + e.moduleName).OrderBy(x => x, StringComparer.Ordinal));
        }

        internal static bool Allowed(TIFactionState faction, TISpaceShipTemplate design,
            TISpaceShipTemplate old, TISpaceShipState original, out string reason)
        {
            reason = null;
            try
            {
                if (faction == null || original == null || original.deleted || old == null || design == null ||
                    old.dataName != original.template.dataName || !PartRules(design, old))
                    throw new InvalidOperationException(AviationText.Choose("航空舰只能改装为同一船体的合法设计。", "An aviation ship can only refit to a legal design of the same hull."));
                InventoryDocument state = CarrierInventory.Snapshot();
                if (original.faction != faction && RefitFaction(state, original) != faction)
                    throw new InvalidOperationException(AviationText.Choose("只能改装本派系的航空舰。", "Only your faction's aviation ships can be refitted."));
                if (state.serviceJobs.Any(j => j.shipId == original.ID.ToString()) ||
                    state.aircraftRefits.Any(j => j.ownerId == original.ID.ToString()))
                    throw new InvalidOperationException(AviationText.Choose("请先完成或取消该舰的飞机生产、整备及换装订单。", "Finish or cancel this ship's aircraft production, servicing and refit orders first."));
                CarrierComplement source = state.carriers.FirstOrDefault(c => c.shipId == original.ID.ToString());
                CarrierBlueprint target = CarrierInventory.HasHangars(design) ? CarrierInventory.Blueprint(design.dataName) : null;
                if (CarrierInventory.HasHangars(design) && target == null)
                    throw new InvalidOperationException(AviationText.Choose("请先保存目标航空舰设计。", "Save the target aviation ship design first."));
                BuildHangars(source, target);
                if (source != null && source.hangars.SelectMany(h => h.aircraft).Any(a =>
                    !String.IsNullOrEmpty(a.deployedBattleId) || a.pending != null || a.refitHours > 0))
                    throw new InvalidOperationException(AviationText.Choose("该舰仍有出击或改装中的飞机。", "This ship still has deployed aircraft or aircraft being refitted."));
                return true;
            }
            catch (Exception error) { reason = error.Message; return false; }
        }

        // Reassign complete groups first; only partial groups must acquire new berth numbers.
        internal static List<HangarComplement> BuildHangars(CarrierComplement source, CarrierBlueprint target)
        {
            List<HangarComplement> result = target == null ? new List<HangarComplement>() : target.hangars.OrderBy(h => h.slot)
                .Select(h => new HangarComplement { slot = h.slot, mateSlot = h.mateSlot, tier = h.tier }).ToList();
            if (source != null)
            {
                List<HangarComplement> groups = source.hangars.OrderByDescending(h => h.aircraft.Count(a => !a.requiresRebuild)).ThenBy(h => h.slot).ToList();
                foreach (HangarComplement old in groups)
                {
                    List<StoredAircraft> existing = old.aircraft.Where(a => !a.requiresRebuild).ToList();
                    HangarComplement whole = result.FirstOrDefault(h => h.tier == old.tier && h.slot == old.slot && h.aircraft.Count == 0 && String.IsNullOrEmpty(h.callsign)) ??
                        result.FirstOrDefault(h => h.tier == old.tier && h.aircraft.Count == 0 && String.IsNullOrEmpty(h.callsign));
                    if (whole != null)
                    {
                        whole.callsign = old.callsign;
                        whole.aircraft.AddRange(existing);
                        continue;
                    }
                    foreach (StoredAircraft aircraft in existing)
                    {
                        HangarComplement receiver = result.FirstOrDefault(h => h.tier == old.tier && h.aircraft.Count < 4);
                        if (receiver == null) throw new InvalidOperationException(AviationText.Choose(
                            "新设计没有足够的兼容机库。请先将多余或不兼容的飞机调往机场，再开始改装。",
                            "The new design lacks compatible hangar space. Transfer excess or incompatible aircraft to an airbase before refitting."));
                        // Work on detached inventory only: preview must not renumber live aircraft.
                        StoredAircraft moved = JsonConvert.DeserializeObject<StoredAircraft>(JsonConvert.SerializeObject(aircraft));
                        moved.flightNumber = Enumerable.Range(1,4).First(n => receiver.aircraft.All(a => a.flightNumber != n));
                        receiver.aircraft.Add(moved);
                    }
                }
            }
            // Empty/new berths are unpaid replacement slots, never free planes.
            if (target != null) foreach (HangarComplement hangar in result)
            {
                SavedAircraftDesign standard = target.hangars.First(h => h.slot == hangar.slot).aircraft;
                for (int n = 1; n <= 4; n++) if (hangar.aircraft.All(a => a.flightNumber != n))
                    hangar.aircraft.Add(new StoredAircraft { aircraftId = Guid.NewGuid().ToString("N"), flightNumber = n,
                        installed = standard, damage = 1, repairHours = standard.constructionHours, requiresRebuild = true,
                        propellantFraction = 0, ammunitionFraction = 0, supplySchema = CarrierSupply.Schema });
            }
            return result;
        }

        internal static void Record(TIFactionState faction, TIHabModuleState yard, ShipConstructionQueueItem item)
        {
            if (!item.isRefit || !Applies(item.shipDesign, item.refit_originalShipDesign) || item.originalSpaceShipState == null) return;
            string id = item.originalSpaceShipState.ID.ToString();
            CarrierInventory.Transaction(delegate(InventoryDocument state) {
                CarrierRefitOrder existing = state.carrierRefits.FirstOrDefault(o => o.shipId == id);
                if (existing != null)
                {
                    if (existing.newDesignId != item.shipDesign.dataName || existing.yardId != yard.ID.ToString())
                        throw new InvalidOperationException("Duplicate aviation ship refit order.");
                    return;
                }
                state.carrierRefits.Add(new CarrierRefitOrder { shipId = id, factionId = faction.ID.ToString(),
                    oldDesignId = item.refit_originalShipDesign.dataName, newDesignId = item.shipDesign.dataName,
                    yardId = yard.ID.ToString(), createdDay = CarrierService.Today() });
            });
        }

        internal static TIFactionState RefitFaction(InventoryDocument state, TISpaceShipState ship)
        {
            CarrierRefitOrder order = state.carrierRefits.FirstOrDefault(o => o.shipId == ship.ID.ToString());
            TIFactionState faction;
            if (order == null || !new GameStateID(Int32.Parse(order.factionId)).TryGetState(out faction)) return null;
            return faction.nShipyardQueues.Any(q => q.Key.ID.ToString() == order.yardId && q.Value.Any(i =>
                i.isRefit && i.originalSpaceShipState == ship && i.shipDesign.dataName == order.newDesignId)) ? faction : null;
        }

        internal static void ValidateDocument(InventoryDocument state)
        {
            if (state.carrierRefits == null || state.carrierRefits.Count > 100000) throw new InvalidOperationException("Invalid carrier refit ledger.");
            HashSet<string> seen = new HashSet<string>();
            foreach (CarrierRefitOrder o in state.carrierRefits)
            {
                int parsed;
                if (o == null || !Int32.TryParse(o.shipId, out parsed) || parsed <= 0 || !seen.Add(o.shipId) ||
                    !Int32.TryParse(o.factionId, out parsed) || parsed <= 0 || !Int32.TryParse(o.yardId, out parsed) || parsed <= 0 ||
                    String.IsNullOrEmpty(o.oldDesignId) || String.IsNullOrEmpty(o.newDesignId) || o.createdDay <= 0)
                    throw new InvalidOperationException("Invalid aviation ship refit record.");
            }
        }

        internal static CarrierRefitContext Begin(TIFactionState faction, TIHabModuleState yard, ShipConstructionQueueItem item, bool cancel)
        {
            if (item == null || !item.isRefit || !Applies(item.shipDesign, item.refit_originalShipDesign) ||
                (!cancel && (!item.costPaid || item.daysToCompletion > 0))) return null;
            Record(faction, yard, item);
            CarrierRefitContext context = new CarrierRefitContext { Faction = faction, Yard = yard, Item = item, Cancel = cancel };
            if (contexts == null) contexts = new List<CarrierRefitContext>();
            contexts.Add(context);
            return context;
        }
        internal static void End(CarrierRefitContext context) { if (contexts != null && context != null) contexts.Remove(context); }
        internal static void Capture(TIHabState hab, TISpaceShipState ship, TISpaceShipState old)
        {
            if (contexts == null || contexts.Count == 0 || old == null) return;
            CarrierRefitContext context = contexts[contexts.Count-1];
            if (context.Yard.hab == hab && context.Item.originalSpaceShipState == old) context.Replacement = ship;
        }
        internal static void Finish(TISpaceFleetState fleet)
        {
            if (contexts == null || contexts.Count == 0 || fleet == null) return;
            CarrierRefitContext c = contexts[contexts.Count-1];
            if (c.Used || c.Replacement == null || c.Replacement.fleet != fleet || fleet.faction != c.Faction) return;
            string oldId = c.Item.originalSpaceShipState.ID.ToString(), newId = c.Replacement.ID.ToString();
            CarrierInventory.Transaction(delegate(InventoryDocument state) {
                CarrierRefitOrder order = state.carrierRefits.FirstOrDefault(o => o.shipId == oldId);
                if (order == null) return; // A duplicate native callback cannot grant inventory twice.
                if (!c.Cancel)
                {
                    CarrierComplement source = state.carriers.FirstOrDefault(o => o.shipId == oldId);
                    CarrierBlueprint target = state.blueprints.FirstOrDefault(b => b.designId == c.Item.shipDesign.dataName);
                    if (target == null && !CarrierInventory.HasHangars(c.Item.shipDesign))
                    {
                        target = new CarrierBlueprint { designId = c.Item.shipDesign.dataName, factionId = c.Faction.ID.ToString() };
                        state.blueprints.Add(target);
                    }
                    List<HangarComplement> hangars = BuildHangars(source, target);
                    if (source != null) state.carriers.Remove(source);
                    if (target != null)
                    {
                        CarrierComplement destination = source ?? new CarrierComplement();
                        destination.shipId = newId; destination.factionId = c.Faction.ID.ToString();
                        destination.carrierDesignId = target.designId; destination.hangars = hangars;
                        // The hull has its original reserve even when fitting its first hangar.
                        CarrierSupply.InitializeOnce(destination, CarrierSupply.Capacity(c.Replacement.hull));
                        state.carriers.Add(destination);
                    }
                }
                state.carrierRefits.Remove(order);
            });
            c.Used = true;
            CarrierEconomics.RefreshShip(c.Replacement);
            Main.Log("[Carrier refit] Inventory handed over " + oldId + " -> " + newId + (c.Cancel ? " (cancelled)" : ""));
        }
    }

    [HarmonyPatch(typeof(PavonisInteractive.TerraInvicta.Actions.AddShipDesignToConstructionQueueAction), "Execute")]
    internal static class CarrierRefitSafeAction
    {
        private static bool Prefix(PavonisInteractive.TerraInvicta.Actions.AddShipDesignToConstructionQueueAction __instance,
            TIHabModuleState ___shipyard, TISpaceShipTemplate ___ship, bool ___allowPayFromEarth,
            float ___resourceFraction, FactionGoal_Fleet ___goal, bool ___isRefit)
        {
            if (!___isRefit || !CarrierRefit.Applies(___ship, __instance.originalShipDesign)) return true;
            string reason;
            if (!CarrierRefit.Start(__instance.originalShipState, ___ship, ___shipyard,
                ___allowPayFromEarth, ___resourceFraction, ___goal, out reason))
                CarrierRefit.ShowRejection(__instance.originalShipState, reason);
            return false;
        }
    }

    [HarmonyPatch(typeof(TISpaceShipTemplate), "IsAValidRefitFor")]
    internal static class CarrierRefitDesignRules
    {
        private static void Postfix(TISpaceShipTemplate __instance, TISpaceShipTemplate oldShipTemplate, ref bool __result, ref string reason)
        {
            if (!CarrierRefit.Applies(__instance, oldShipTemplate) || __result) return;
            if (CarrierRefit.PartRules(__instance, oldShipTemplate)) { __result = true; reason = String.Empty; }
        }
    }
    // Native duplicate detection is asymmetric: removing a module can still
    // count as a duplicate because all remaining entries exist in the old design.
    // A changed hangar layout is a real refit and must be savable as its own class.
    [HarmonyPatch(typeof(TISpaceShipTemplate), "IsDuplicateOf")]
    internal static class CarrierRefitLayoutIdentity
    {
        private static void Postfix(TISpaceShipTemplate __instance, TISpaceShipTemplate other, ref bool __result)
        {
            if (!Main.Active || !__result || other == null) return;
            if (AircraftIdentity.Tier(__instance.hullTemplate) > 0 && __instance.hullName == other.hullName)
            {
                // Reverse containment without recursively calling the patched
                // method: pure equipment removal is not an identical aircraft.
                __result = other.moduleTemplateEntries.All(__instance.moduleTemplateEntries.Contains) &&
                    other.hullWeaponTemplateEntries.All(__instance.hullWeaponTemplateEntries.Contains) &&
                    other.noseWeaponTemplateEntries.All(__instance.noseWeaponTemplateEntries.Contains) &&
                    other.fireModeTemplateEntries.All(__instance.fireModeTemplateEntries.Contains);
                return;
            }
            if (__result && other != null && CarrierRefit.Applies(__instance, other) &&
                !CarrierRefit.SameHangarLayout(__instance, other)) __result = false;
        }
    }
    [HarmonyPatch(typeof(TIFactionState), "AddShipToShipyardQueue")]
    internal static class CarrierRefitQueueRecord
    {
        private static void Postfix(TIFactionState __instance, TIHabModuleState shipyard, bool isRefit, TISpaceShipState originalShipState, TISpaceShipTemplate shipClass)
        {
            if (!Main.Active || !isRefit || originalShipState == null || !CarrierRefit.Applies(shipClass, originalShipState.template)) return;
            List<ShipConstructionQueueItem> queue;
            if (!__instance.nShipyardQueues.TryGetValue(shipyard, out queue)) return;
            ShipConstructionQueueItem item = queue.LastOrDefault(i => i.isRefit && i.originalSpaceShipState == originalShipState && i.shipDesign == shipClass);
            if (item != null) CarrierRefit.Record(__instance, shipyard, item);
        }
    }
    [HarmonyPatch(typeof(TIFactionState), "CompleteShipConstruction")]
    internal static class CarrierRefitCompletionContext
    {
        private static void Prefix(TIFactionState __instance, TIHabModuleState shipyardIdx, bool refitCancel, ShipConstructionQueueItem item, out CarrierRefitContext __state)
        { __state = Main.Active ? CarrierRefit.Begin(__instance, shipyardIdx, CarrierConstruction.Item(__instance, shipyardIdx, item), refitCancel) : null; }
        private static Exception Finalizer(CarrierRefitContext __state, Exception __exception)
        { CarrierRefit.End(__state); return __exception; }
    }
    [HarmonyPatch(typeof(TIHabState), "CompleteShipConstruction")]
    internal static class CarrierRefitCaptureReplacement
    { private static void Postfix(TIHabState __instance, TISpaceShipState newShip, TISpaceShipState refitFrom) { if (Main.Active) CarrierRefit.Capture(__instance,newShip,refitFrom); } }
    [HarmonyPatch(typeof(TISpaceFleetState), "CreateAtRunTime")]
    internal static class CarrierRefitFinishMigration
    { private static void Postfix(TISpaceFleetState __result) { if (Main.Active) CarrierRefit.Finish(__result); } }
}
