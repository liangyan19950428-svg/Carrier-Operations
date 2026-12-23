using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using CarrierOperations.Runtime.Inventory;
using CarrierOperations.Runtime.Persistence;
using HarmonyLib;
using PavonisInteractive.TerraInvicta;
using TMPro;
using UnityEngine;

namespace CarrierOperations.Runtime.Maintenance
{
    internal sealed class FleetServiceStatus
    {
        internal int Carriers, Aircraft, Paused, Facilities;
        internal double Hours;
        internal TIDateTime Completion;
        internal string Summary
        {
            get
            {
                if (Carriers == 0) return "";
                string label = CarrierService.Text("舰载机整备", "Aircraft service");
                if (Paused > 0) return label + CarrierService.Text(" / 暂停 ", " / paused ") + Paused;
                return label + CarrierService.Text(" / 预计 ", " / est. ") +
                    (Completion == null ? "—" : Completion.ToCustomDateString());
            }
        }
    }

    internal static class CarrierServiceStatus
    {
        internal static FleetServiceStatus Forecast(TISpaceFleetState fleet, FleetServiceQuote quote = null)
        {
            FleetServiceStatus result = new FleetServiceStatus();
            if (!Main.Active || !CarrierSaveIntegration.IsCampaignReady || !TIGameState.Valid(fleet)) return result;
            HashSet<string> members = new HashSet<string>(FleetAircraftService.Carriers(fleet).Select(x => x.ID.ToString()));
            List<AircraftServiceJob> jobs = CarrierInventory.ServiceJobs().Where(x => x.factionId == fleet.faction.ID.ToString()).ToList();
            if (quote != null)
                foreach (AircraftServiceQuote item in quote.Quotes.Where(x => x.Work.AircraftIds.Count > 0))
                    jobs.Add(new AircraftServiceJob { jobId = "preview-" + item.ShipId, shipId = item.ShipId,
                        factionId = item.FactionId, habId = item.HabId, lastProcessedDay = CarrierService.Today(),
                        aircraftIds = new List<string>(item.Work.AircraftIds) });
            List<AircraftServiceJob> selected = jobs.Where(x => members.Contains(x.shipId)).ToList();
            result.Carriers = selected.Count;
            int today = CarrierService.Today();
            Dictionary<string, int> finishes = new Dictionary<string, int>();
            foreach (IGrouping<string, AircraftServiceJob> station in jobs.GroupBy(x => x.habId))
            {
                if (!station.Any(x => members.Contains(x.shipId))) continue;
                Dictionary<string, List<double>> work = new Dictionary<string, List<double>>();
                Dictionary<string, int> firstDay = new Dictionary<string, int>();
                int facilities = 0;
                foreach (AircraftServiceJob job in station)
                {
                    bool chosen = members.Contains(job.shipId);
                    TISpaceShipState ship;
                    TIHabState hab;
                    string reason;
                    List<StoredAircraft> targets = ServiceWork.Targets(CarrierInventory.Complement(job.shipId), job);
                    if (chosen) { result.Aircraft += targets.Count(x => ServiceWork.WorkHours(x) > 0); result.Hours += targets.Sum(x => ServiceWork.WorkHours(x)); }
                    if (!new GameStateID(Int32.Parse(job.shipId, CultureInfo.InvariantCulture)).TryGetState(out ship) ||
                        ship.faction != fleet.faction || !CarrierService.Yard(ship, job.habId, out hab, out reason))
                    { if (chosen) result.Paused++; continue; }
                    facilities = CarrierService.OperationalFacilities(hab);
                    work.Add(job.jobId, targets.Select(ServiceWork.WorkHours).ToList());
                    firstDay.Add(job.jobId, job.lastProcessedDay < today ? 0 : 1);
                }
                result.Facilities += facilities;
                foreach (KeyValuePair<string, int> finish in ServiceWork.ForecastDays(work, firstDay, facilities * ServiceWork.HoursPerDay))
                    finishes[finish.Key] = finish.Value;
            }
            if (selected.Count > 0 && result.Paused == 0 && selected.All(x => finishes.ContainsKey(x.jobId)))
            {
                result.Completion = new TIDateTime(TITimeState.Now());
                result.Completion.AddDays(selected.Max(x => finishes[x.jobId]));
            }
            return result;
        }

        // Native report item, native repair-complete preferences and select-fleet
        // action. No new serialized operation or delegate type enters the save.
        private static readonly MethodInfo AddItem = AccessTools.Method(typeof(TINotificationQueueState), "AddItem");
        internal static void Completed(IEnumerable<TISpaceShipState> ships)
        {
            foreach (IGrouping<TISpaceFleetState, TISpaceShipState> group in ships
                .Where(x => TIGameState.Valid(x) && TIGameState.Valid(x.fleet)).Distinct().GroupBy(x => x.fleet))
            {
                TISpaceFleetState fleet = group.Key;
                if (fleet.faction != GameControl.control.activePlayer) continue;
                try
                {
                    FleetServiceStatus pending = Forecast(fleet);
                    string title = fleet.displayName + CarrierService.Text(
                        pending.Carriers == 0 ? UI.AviationText.T("舰载机整备完成") : UI.AviationText.T("部分舰载机整备完成"),
                        pending.Carriers == 0 ? " aircraft service complete" : " aircraft service partially complete");
                    string body = CarrierService.Text("已完成整备的母舰：", "Carriers serviced: ") +
                        String.Join(UI.AviationText.Choose("、", ", "), group.Select(x => x.displayName).ToArray()) + UI.AviationText.Choose("。\n", ".\n") +
                        (pending.Carriers == 0 ? CarrierService.Text("本舰队已付款的舰载机整备任务全部完成。", "All paid aircraft service jobs in this fleet are complete.") : pending.Summary);
                    NotificationQueueItem item = new NotificationQueueItem {
                        templateName = "LogOurFleetRepaired", primaryFactions = new List<TIFactionState> { fleet.faction },
                        relevantFactions = new List<TIFactionState> { fleet.faction }, alertBlockFaction = null,
                        icon = fleet.iconResource, itemHeadline = title, itemSummary = body, itemDetail = body,
                        gotoGameState = fleet, soundToPlay = "event:/SFX/UI_SFX/trig_SFX_RepairsComplete"
                    };
                    item.notificationDelegates.Add(SpecialNotificationDelegate.SelectFleetNoCamera);
                    AddItem.Invoke(null, new object[] { item, false });
                }
                catch (Exception error) { Main.Log("[Aircraft service] Completion report failed: " + error); }
            }
        }
    }

    // A UI-only text attachment preserves the native operation text on redraw,
    // uses the same row, and refreshes even if no native fleet event was emitted.
    public sealed class AircraftServiceStatusLabel : MonoBehaviour
    {
        private TMP_Text label;
        private TISpaceFleetState fleet;
        private string nativeText, rendered;
        private bool originalAutoSize, transitLabel;
        private float originalMinimum, originalMaximum, originalFontSize, nextUpdate;
        private TextWrappingModes originalWrapping;
        internal static void Attach(TMP_Text target, TISpaceFleetState selected, bool transit = false)
        {
            if (target == null) return;
            AircraftServiceStatusLabel component = target.GetComponent<AircraftServiceStatusLabel>();
            if (component == null) component = target.gameObject.AddComponent<AircraftServiceStatusLabel>();
            if (component.label == null)
            {
                component.label = target;
                component.originalAutoSize = target.enableAutoSizing;
                component.originalMinimum = target.fontSizeMin;
                component.originalMaximum = target.fontSizeMax;
                component.originalFontSize = target.fontSize;
                component.originalWrapping = target.textWrappingMode;
            }
            // Native redraws are authoritative, but an inactive sibling may
            // still contain our previous output when its fleet is detached.
            // Never capture our own appended status as the next native prefix.
            if (target.text != component.rendered) component.nativeText = target.text ?? "";
            component.fleet = selected;
            component.transitLabel = transit;
            component.Refresh();
        }
        private void Update()
        {
            if (Time.unscaledTime < nextUpdate) return;
            nextUpdate = Time.unscaledTime + 1f;
            Refresh();
        }
        private void Refresh()
        {
            if (label == null) return;
            if (label.text != rendered && label.text != nativeText) nativeText = label.text;
            string status = "";
            try
            {
                if (Main.Active && CarrierSaveIntegration.IsCampaignReady && TIGameState.Valid(fleet) &&
                    GameControl.control != null && fleet.faction == GameControl.control.activePlayer)
                {
                    status = CarrierSupplyStatus.Read(fleet).CompactSummary;
                    string service = CarrierServiceStatus.Forecast(fleet).Summary;
                    if (service.Length > 0) status = status.Length == 0 ? service : status + " · " + service;
                }
            }
            catch (Exception error) { Main.Log("[Aircraft service] Status unavailable: " + error.Message); }
            bool hasNative = TIGameState.Valid(fleet) && (transitLabel || fleet.CurrentOperations().Count > 0 || fleet.unavailableForOperations);
            rendered = status.Length == 0 ? nativeText : (hasNative ? nativeText + " · " + status : status);
            label.enableAutoSizing = status.Length == 0 ? originalAutoSize : true;
            // Do not fit additional status by shrinking the native 14 pt row to
            // 10 pt. A shorter supply label preserves room for native dates.
            label.fontSizeMin = status.Length == 0 ? originalMinimum : Math.Min(Math.Max(originalFontSize, originalMaximum), Math.Max(originalMinimum, 12f));
            label.fontSizeMax = status.Length == 0 ? originalMaximum : Math.Max(originalFontSize, originalMaximum);
            label.textWrappingMode = status.Length == 0 || transitLabel ? originalWrapping : TextWrappingModes.NoWrap;
            if (status.Length == 0 && !originalAutoSize) label.fontSize = originalFontSize;
            label.text = rendered;
        }
    }

    [HarmonyPatch(typeof(SpaceObjectDetailController), "UpdatePlayerFleetObjectCanvas")]
    internal static class AircraftServiceFleetDetailStatus
    {
        private static void Postfix(SpaceObjectDetailController __instance, TISpaceFleetState playerFleet)
        {
            try
            {
                bool transit = TIGameState.Valid(playerFleet) && playerFleet.inTransfer;
                AircraftServiceStatusLabel.Attach(__instance.genericOpLine2, transit ? null : playerFleet);
                AircraftServiceStatusLabel.Attach(__instance.transferTextDetail, transit ? playerFleet : null, true);
            }
            catch (Exception error) { Main.Log("[Aircraft service] Fleet detail status unavailable: " + error); }
        }
    }

    [HarmonyPatch(typeof(FleetsSceenFleetListItemController), "UpdateListItem")]
    internal static class AircraftServiceFleetListStatus
    {
        private static void Postfix(FleetsSceenFleetListItemController __instance)
        {
            try
            {
                TISpaceFleetState fleet = __instance.fleet;
                bool transit = TIGameState.Valid(fleet) && FleetsSceenFleetListItemController.ShouldShowTransitData(fleet);
                AircraftServiceStatusLabel.Attach(__instance.genericOpLine2, transit ? null : fleet);
                AircraftServiceStatusLabel.Attach(__instance.transferTextDetail, transit ? fleet : null, true);
            }
            catch (Exception error) { Main.Log("[Aircraft service] Fleet list status unavailable: " + error); }
        }
    }

    // The native transit ticker redraws this field without rebuilding its list
    // item. Reapply immediately rather than waiting for the next UI-only tick.
    [HarmonyPatch(typeof(FleetsSceenFleetListItemController), "UpdateTransitData")]
    internal static class AircraftServiceFleetTransitStatus
    {
        private static void Postfix(FleetsSceenFleetListItemController __instance, TIGameState gameState)
        {
            try
            {
                TISpaceFleetState fleet = gameState as TISpaceFleetState;
                bool transit = TIGameState.Valid(fleet) && FleetsSceenFleetListItemController.ShouldShowTransitData(fleet);
                AircraftServiceStatusLabel.Attach(__instance.transferTextDetail, transit ? fleet : null, true);
            }
            catch (Exception error) { Main.Log("[Aircraft service] Transit status unavailable: " + error); }
        }
    }
}
