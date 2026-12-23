using System;
using System.Collections.Generic;
using System.Linq;
using CarrierOperations.Core;
using CarrierOperations.Runtime.Inventory;
using CarrierOperations.Runtime.Persistence;
using HarmonyLib;
using PavonisInteractive.TerraInvicta;

namespace CarrierOperations.Runtime.Cleanup
{
    internal sealed class CleanupQuote
    {
        internal TIHabModuleState Module;
        internal int Tier, Water, NextDate, Debris, SalvageTier, PublicityTenths;
        internal bool FirstEligible;
        internal string Key, Reason;
        internal bool Ready { get { return String.IsNullOrEmpty(Reason); } }
    }

    internal static class OrbitalCleanup
    {
        internal const string EventName = "CO_StarlightCustodians";
        private static bool executing;
        internal static DateTime Today()
        {
            TIDateTime now = TITimeState.Now();
            return new DateTime(now.year, now.month, now.day);
        }
        internal static int Tier(TIHabModuleState module)
        {
            if (module == null || module.moduleTemplate == null) return 0;
            return module.moduleTemplate.dataName == "CO_OrbitalAirbaseT2" ? 2 :
                module.moduleTemplate.dataName == "CO_OrbitalAirbaseT3" ? 3 : 0;
        }
        internal static bool Running(TIHabModuleState module)
        {
            return TIGameState.Valid(module) && TIGameState.Valid(module.hab) && !module.hab.IsBase &&
                Tier(module) > 0 && module.active && module.completed && !module.destroyed;
        }
        internal static List<TIHabModuleState> Modules(TIHabState hab)
        {
            return !TIGameState.Valid(hab) || hab.IsBase ? new List<TIHabModuleState>() :
                hab.PresentModules().Where(m => Tier(m) > 0).OrderByDescending(Tier).ThenBy(m => m.ID).ToList();
        }
        internal static bool DirectEarth(TIOrbitState orbit)
        { return orbit != null && orbit.ref_spaceBody != null && orbit.ref_spaceBody.isEarth && orbit.ref_lagrangePoint == null; }
        private static bool ActiveModule(TIHabState hab, string name, TIFactionState owner)
        { return hab.PresentModules().Any(m => m.active && m.ref_faction == owner && m.moduleTemplate.dataName == name); }

        internal static CleanupQuote Quote(TIHabModuleState module, TIFactionState actor)
        {
            CleanupQuote q = new CleanupQuote { Module = module, Tier = Tier(module) };
            q.Water = OrbitalCleanupRules.WaterCost(q.Tier);
            if (!Main.Active || !CarrierSaveIntegration.IsCampaignReady) { q.Reason = UI.AviationText.T("航空港数据尚未载入。"); return q; }
            if (!Running(module)) { q.Reason = UI.AviationText.Choose("需要已建成并运行的综合轨道航空港或枢纽轨道航空港。", "Requires an operational Integrated Orbital Airbase or Orbital Aviation Hub."); return q; }
            if (actor == null || module.ref_faction != actor || module.hab.faction != actor) { q.Reason = UI.AviationText.T("只能使用本派系的空港。"); return q; }
            TIOrbitState orbit = module.hab.ref_orbit;
            if (orbit == null) { q.Reason = UI.AviationText.T("此空港不位于可清理的轨道。"); return q; }
            q.Debris = orbit.destroyedAssets;
            q.Key = actor.ID + "/" + orbit.ID;
            AirportCleanupState state = CarrierInventory.CleanupState();
            state.nextDates.TryGetValue(q.Key, out q.NextDate);
            q.SalvageTier = ActiveModule(module.hab, "NanofacturingComplex", actor) ? 3 : ActiveModule(module.hab, "Nanofactory", actor) ? 2 : 0;
            bool broadcast = new[] {"BroadcastOutlet", "CommunicationsHub", "MediaCenter"}.Any(n => ActiveModule(module.hab, n, actor));
            DateTime now = Today();
            CleanupMonthlyPublicity month;
            int used = state.publicity.TryGetValue(actor.ID.ToString(), out month) && month.month == now.Year * 100 + now.Month ? month.tenths : 0;
            q.PublicityTenths = OrbitalCleanupRules.PropagandaTenths(DirectEarth(orbit), broadcast, used);
            q.FirstEligible = OrbitalCleanupRules.FirstEligible(DirectEarth(orbit), orbit.interfaceOrbit, state.firstRewarded, 1);
            if (Stations.AirportCombatStatus.IsEngaged(module.hab)) q.Reason = UI.AviationText.T("空间站正在交战，暂时不能清理。");
            else if (q.Debris <= 0) q.Reason = UI.AviationText.T("本轨道没有需要清理的碎片云。");
            else if (OrbitalCleanupRules.DateCode(now) < q.NextDate) q.Reason = UI.AviationText.T("清理机队尚未准备就绪，请等到下次可用日期。");
            else if (actor.GetCurrentResourceAmount(FactionResource.Water) < q.Water) q.Reason = UI.AviationText.T("水资源不足。");
            return q;
        }

        internal static string Execute(TIHabModuleState module, TIFactionState actor)
        {
            if (executing) throw new InvalidOperationException(UI.AviationText.T("轨道清理正在结算。"));
            CleanupQuote q = Quote(module, actor);
            if (!q.Ready) throw new InvalidOperationException(q.Reason);
            DateTime day = Today();
            TIOrbitState orbit = module.hab.ref_orbit;
            bool rare = UnityEngine.Random.value < 0.1f;
            int salvage = OrbitalCleanupRules.SalvageAmount(q.SalvageTier, rare);
            bool first = q.FirstEligible;
            bool nativeTouched = false;
            executing = true;
            try
            {
                CarrierInventory.TransactionWithPayment(delegate(InventoryDocument candidate) {
                    AirportCleanupState state = candidate.airportCleanup;
                    int next;
                    if (state.nextDates.TryGetValue(q.Key, out next) && OrbitalCleanupRules.DateCode(day) < next)
                        throw new InvalidOperationException(UI.AviationText.T("本轨道已有清理行动完成，请刷新。"));
                    state.nextDates[q.Key] = OrbitalCleanupRules.NextDate(day, q.Tier);
                    if (q.PublicityTenths > 0)
                    {
                        string factionId = actor.ID.ToString();
                        CleanupMonthlyPublicity month;
                        int date = day.Year * 100 + day.Month;
                        if (!state.publicity.TryGetValue(factionId, out month) || month.month != date)
                        { month = new CleanupMonthlyPublicity { month = date }; state.publicity[factionId] = month; }
                        if (month.tenths >= 5) throw new InvalidOperationException(UI.AviationText.T("本月清理宣传额度已变化，请刷新。"));
                        month.tenths++;
                    }
                    if (first)
                    {
                        if (state.firstRewarded) throw new InvalidOperationException(UI.AviationText.T("首次清理奖励已被领取，请刷新。"));
                        state.firstFactionId = actor.ID.ToString(); state.firstDate = OrbitalCleanupRules.DateCode(day); state.firstRewarded = true;
                    }
                }, delegate {
                    CleanupQuote current = Quote(module, actor);
                    if (!current.Ready || current.Key != q.Key || current.Tier != q.Tier || current.SalvageTier != q.SalvageTier ||
                        current.PublicityTenths != q.PublicityTenths || current.FirstEligible != q.FirstEligible || Today() != day)
                        throw new InvalidOperationException(UI.AviationText.T("清理条件已变化，未执行行动。请重新查看。"));
                    int before = orbit.destroyedAssets;
                    nativeTouched = true;
                    actor.SubtractFromCurrentResource(q.Water, FactionResource.Water, false, "Orbital Airport Cleanup");
                    orbit.DestroyedAssetsChange(-1);
                    if (orbit.destroyedAssets != before - 1) throw new InvalidOperationException(UI.AviationText.T("轨道清理未能完成，请读取行动前的存档重试。"));
                    if (salvage > 0) actor.AddToCurrentResource(salvage, rare ? FactionResource.NobleMetals : FactionResource.Metals, false, "Orbital Airport Recycling");
                    if (q.PublicityTenths > 0) TINationState.GlobalPropaganda(actor.ideology, 0.1f);
                    if (first)
                    {
                        actor.AddToCurrentResource(500, FactionResource.Influence, false, "Starlight Custodians");
                        actor.AddToCurrentResource(500, FactionResource.Research, false, "Starlight Custodians");
                        TINationState.GlobalPropaganda(actor.ideology, 10f);
                    }
                });
            }
            catch (Exception error)
            {
                if (nativeTouched) CarrierSaveIntegration.Session.Block("Orbital cleanup settlement failed after native mutation; reload the prior save. " + error.Message);
                throw;
            }
            finally { executing = false; }
            TryReportFirst();
            string message = UI.AviationText.T("已清除本轨道 1 团碎片云；消耗 ") + q.Water + UI.AviationText.T(" 水。");
            if (salvage > 0) message += UI.AviationText.T(" 回收 ") + salvage + (rare ? UI.AviationText.T(" 贵金属。") : UI.AviationText.T(" 普通金属。"));
            if (q.PublicityTenths > 0) message += UI.AviationText.T(" 已开展强度 0.1 的全球宣传。");
            if (first) message += UI.AviationText.T(" 获得“星空清理者”：500 影响力、500 科研点，以及强度 10 的全球宣传。");
            return message;
        }

        internal static void TryReportFirst()
        {
            if (!Main.Active || !CarrierSaveIntegration.IsCampaignReady) return;
            AirportCleanupState state = CarrierInventory.CleanupState();
            if (!state.firstRewarded || state.firstEventQueued) return;
            TINarrativeEventTemplate template = TemplateManager.Find<TINarrativeEventTemplate>(EventName);
            TIFactionState winner = new GameStateID(Int32.Parse(state.firstFactionId)).GetState<TIFactionState>();
            if (template == null || winner == null) return;
            TIGlobalValuesState globals = TIGlobalValuesState.GlobalValues;
            // Queue only a narrative acknowledgement. Rewards were already committed;
            // its option has no resources/effects, so AI and repeat clicks cannot pay twice.
            bool existing = globals.pendingNarrativeEvents.Any(p => p.dataName == EventName) || globals.removedNarrativeEvents.Contains(EventName);
            if (existing) { CarrierInventory.Transaction(c => c.airportCleanup.firstEventQueued = true); return; }
            try {
                CarrierInventory.TransactionWithPayment(c => c.airportCleanup.firstEventQueued = true, delegate {
                    Dictionary<TIGameState, TIGameState> targets = new Dictionary<TIGameState, TIGameState> { { winner, null } };
                    TINotificationQueueState.AlertNarrativeEvent(winner, template, winner, null, targets);
                    Prompt prompt = new Prompt(winner, winner, null, "PromptAddressNarrativeEvent", 0);
                    TIPromptQueueState.AddPromptStatic(prompt);
                    globals.pendingNarrativeEvents.Add(new PendingNarrativeEvent { dataName = EventName, prompt = prompt, allTargetsandSeconds = targets });
                    globals.removedNarrativeEvents.Add(EventName);
                    globals.inactiveNarrativeEvents.Remove(EventName);
                    globals.narrativeEvents.Remove(EventName);
                });
            }
            catch (Exception error) { CarrierSaveIntegration.Session.Block("Starlight Custodians notification failed: " + error.Message); Main.Log(error.ToString()); }
        }
        internal static void Daily(TIFactionState faction)
        {
            if (!Main.Active || !CarrierSaveIntegration.IsCampaignReady || faction == null) return;
            TryReportFirst();
            if (faction.isActivePlayer || !faction.IsActiveHumanFaction) return;
            foreach (TIHabModuleState module in faction.habModules.Where(Running).OrderByDescending(Tier).ThenBy(m => m.ID).ToList())
            {
                CleanupQuote quote = Quote(module, faction);
                // AI keeps a modest water reserve rather than spending its last fuel.
                if (!quote.Ready || faction.GetCurrentResourceAmount(FactionResource.Water) < quote.Water + 100) continue;
                try { Execute(module, faction); }
                catch (Exception error) { Main.Log("[Orbital cleanup AI] " + error); break; }
            }
        }
    }

    [HarmonyPatch(typeof(TIFactionState), "Daily0000FactionUpdate")]
    internal static class OrbitalCleanupDaily
    { private static void Postfix(TIFactionState __instance) { OrbitalCleanup.Daily(__instance); } }

    // Match this one existing condition object by identity. Every other factory
    // test in the game and other events keeps its original semantics.
    [HarmonyPatch(typeof(TIHabCondition_bHasConstructionModule), "PassesCondition")]
    internal static class DebrisDutyAirportAlternative
    {
        private static void Postfix(TIHabCondition_bHasConstructionModule __instance, TIGameState state, ref bool __result)
        {
            if (__result || !Main.Active || state == null || state.ref_hab == null) return;
            TINarrativeEventTemplate template = TemplateManager.Find<TINarrativeEventTemplate>("event_DebrisDuty");
            if (template == null || template.eventOptions == null || template.eventOptions.Count < 4 ||
                !Object.ReferenceEquals(template.eventOptions[3].targetCondition, __instance)) return;
            if (OrbitalCleanup.Modules(state.ref_hab).Any(OrbitalCleanup.Running)) __result = true;
        }
    }
}
