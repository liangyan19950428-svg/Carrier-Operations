using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using CarrierOperations.Runtime.Inventory;
using CarrierOperations.Runtime.Persistence;
using HarmonyLib;
using PavonisInteractive.TerraInvicta;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace CarrierOperations.Runtime.Maintenance
{
    // UI-only operation: never registered as a strategic order or saved to the
    // native order queue. Native hover text is reused; clicks open our paid flow.
    internal sealed class AircraftServiceOperation : IOperation
    {
        internal static readonly AircraftServiceOperation Instance = new AircraftServiceOperation();
        public string GetDisplayName() { return CarrierService.Text("舰载机整备", "Aircraft service"); }
        public string GetDescription(TIGameState actorState = null, TIGameState targetState = null)
        {
            // The native hover body has only 55 UI units of height. Per-carrier
            // rows belong in the click-through panel, not in this two-line label.
            string reserve = CarrierSupplyStatus.Read(actorState as TISpaceFleetState).Summary;
            return (reserve.Length == 0 ? "" : reserve + "\n") +
                CarrierService.Text("母舰消耗储备在战后补充飞机油弹；损伤需返厂修复。点击管理整备与储备。",
                    "Carriers use reserves to refuel and rearm after battle. Repairs need a shipyard. Click to manage service and supplies.");
        }
        public int SortOrder() { return 10; }
        public bool IsBlockingOperation() { return false; }
        public bool RequiresThrustProfile() { return false; }
        public bool OpVisibleToActor(TIGameState actorState, TIGameState targetState = null) { return false; }
        public bool ActorCanPerformOperation(TIGameState actorState, TIGameState targetState = null) { return false; }
        public List<TIGameState> GetPossibleTargets(TIGameState actorState, TIGameState defaultTarget = null) { return new List<TIGameState>(); }
        public Type GetTargetingMethod() { return null; }
        public string GetOperationIconImagePath_On() { return "operations/ICO_LaunchSTOInterceptorsOperation_on"; }
        public string GetOperationIconImagePath_Off() { return "operations/ICO_LaunchSTOInterceptorsOperation_off"; }
        public bool OnOperationConfirm(TIGameState actorState, TIGameState target, TIResourcesCost resourcesCost = null, Trajectory trajectory = null) { return false; }
        public void OnOperationExecute(TIGameState actorState, TIGameState target) { }
        public void OnOperationCancel(TIGameState actorState, TIGameState target, TIDateTime opCompleteDate) { }
        public float GetDuration_days(TIGameState actorState, TIGameState target, Trajectory trajectory = null) { return 0; }
        public bool HasResourceCost() { return false; }
        public List<TIResourcesCost> ResourceCostOptions(TIFactionState faction, TIGameState target, TIGameState actor, bool checkCanAfford = true) { return new List<TIResourcesCost>(); }
        public TIOperationTemplate GetTemplate() { return null; }
        public OperationTiming GetOperationTiming() { return OperationTiming.InstantExecution; }
        public bool WarnTarget(TIGameState target) { return false; }
        public bool Repeatable() { return false; }
    }

    // Only our operation needs a readability floor. The shared native label is
    // restored as soon as another operation uses it, including when it is hidden.
    public sealed class AircraftServiceHoverTypography : MonoBehaviour
    {
        private TMP_Text label;
        private bool applied, originalAutoSize;
        private float originalMinimum, originalMaximum, originalFontSize;
        private TextWrappingModes originalWrapping;

        internal void Apply(TMP_Text target)
        {
            if (applied) return;
            label = target;
            originalAutoSize = label.enableAutoSizing;
            originalMinimum = label.fontSizeMin;
            originalMaximum = label.fontSizeMax;
            originalFontSize = label.fontSize;
            originalWrapping = label.textWrappingMode;
            // Vanilla UI asset: 18 pt maximum, 7 pt minimum, 55-unit body.
            // Preserve the player's/native maximum, but never shrink our short
            // description below 16 pt unless that maximum itself is smaller.
            float maximum = Math.Max(originalFontSize, originalMaximum);
            label.enableAutoSizing = true;
            label.fontSizeMin = Math.Min(maximum, Math.Max(originalMinimum, 16f));
            label.fontSizeMax = maximum;
            label.fontSize = maximum;
            label.textWrappingMode = TextWrappingModes.Normal;
            applied = true;
        }

        internal void Restore()
        {
            if (!applied || label == null) return;
            label.enableAutoSizing = originalAutoSize;
            label.fontSizeMin = originalMinimum;
            label.fontSizeMax = originalMaximum;
            label.fontSize = originalFontSize;
            label.textWrappingMode = originalWrapping;
            applied = false;
        }

        private void OnDisable() { Restore(); }
        private void OnDestroy() { Restore(); }
    }

    [HarmonyPatch(typeof(OperationCanvasController), "SetOperationInfo")]
    internal static class AircraftServiceHoverTypographyPatch
    {
        private static void Prefix(OperationCanvasController __instance)
        {
            if (__instance.operationDescription == null) return;
            AircraftServiceHoverTypography style = __instance.operationDescription.GetComponent<AircraftServiceHoverTypography>();
            if (style != null) style.Restore();
        }

        private static void Postfix(OperationCanvasController __instance, IOperation operationType)
        {
            if (!Main.Active || !System.Object.ReferenceEquals(operationType, AircraftServiceOperation.Instance) ||
                __instance.operationDescription == null) return;
            AircraftServiceHoverTypography style = __instance.operationDescription.GetComponent<AircraftServiceHoverTypography>();
            if (style == null) style = __instance.operationDescription.gameObject.AddComponent<AircraftServiceHoverTypography>();
            style.Apply(__instance.operationDescription);
        }
    }

    public sealed class AircraftServicePanel : MonoBehaviour
    {
        private static readonly FieldInfo Actor = AccessTools.Field(typeof(OperationCanvasController), "actorState");
        private OperationCanvasController controller;
        private TISpaceFleetState fleet;
        private OperationButtonController launcher;
        private GameObject window;
        private TMP_Text heading, detail, notice;
        private Button confirm;
        private FleetServiceQuote accepted;
        private float nextRefresh;

        private static string L(string chinese, string english) { return CarrierService.Text(chinese, english); }

        private List<TISpaceShipState> Carriers()
        {
            if (!TIGameState.Valid(fleet) || fleet.faction != controller.activePlayer) return new List<TISpaceShipState>();
            return FleetAircraftService.Carriers(fleet);
        }

        internal void Refresh(OperationCanvasController owner, TISpaceFleetState selected)
        {
            controller = owner;
            if (selected != fleet) { Hide(); fleet = selected; }
            if (!Main.Active || !CarrierSaveIntegration.IsCampaignReady || Carriers().Count == 0) { Hide(); return; }
            if (launcher == null) BuildLauncher();
            if (launcher == null) return;
            launcher.transform.SetParent(owner.iconsGridManager.transform, false);
            launcher.gameObject.SetActive(true);
            launcher.SetOperationData(AircraftServiceOperation.Instance, fleet, true);
            launcher.transform.SetAsLastSibling();
            if (window != null && window.activeSelf) Draw(false);
        }

        public void Hide()
        {
            if (launcher != null) launcher.gameObject.SetActive(false);
            if (window != null) window.SetActive(false);
            accepted = null;
        }

        internal void DetachLauncher()
        {
            // ListManagerBase counts and destroys excess transform children when
            // rebuilding its pool. Remove our extra item before that enumeration.
            if (launcher == null) return;
            launcher.gameObject.SetActive(false);
            launcher.transform.SetParent(controller.transform, false);
        }

        private void BuildLauncher()
        {
            // Clone a real operation button after the native pool was refreshed.
            // Keep it outside the pool, so no native slot or listener is changed.
            OperationButtonController source = null;
            foreach (object item in controller.iconsGridManager)
            {
                source = item as OperationButtonController;
                if (source != null) break;
            }
            if (source == null) return;
            GameObject host = UnityEngine.Object.Instantiate(source.gameObject, source.transform.parent, false);
            host.name = "CO_AircraftServiceOperation";
            launcher = host.GetComponent<OperationButtonController>();
            launcher.Init(controller);
            launcher.SetOperationData(AircraftServiceOperation.Instance, fleet, true);
            Button button = host.GetComponentInChildren<Button>(true);
            // This also drops persistent prefab listeners. The source operation
            // can never be confirmed by clicking our new button.
            button.onClick = new Button.ButtonClickedEvent();
            button.onClick.AddListener(Open);
        }

        private void Open()
        {
            List<TISpaceShipState> carriers = Carriers();
            if (!Main.Active || !CarrierSaveIntegration.IsCampaignReady || carriers.Count == 0) { Hide(); return; }
            controller.CloseActionPanel(false);
            if (window == null) BuildWindow();
            window.SetActive(true);
            window.transform.SetAsLastSibling();
            Draw(true);
        }

        private void BuildWindow()
        {
            window = new GameObject("CO_AircraftServiceQuote", typeof(RectTransform), typeof(Image));
            window.transform.SetParent(controller.masterOperationCanvas.transform, false);
            RectTransform rect = window.GetComponent<RectTransform>();
            rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.5f);
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.sizeDelta = new Vector2(690, 620);
            window.GetComponent<Image>().color = new Color(0.035f, 0.065f, 0.085f, 0.985f);
            heading = Label(window.transform, "Title", new Vector2(18, -14), new Vector2(590, 32), 22);
            detail = Label(window.transform, "Details", new Vector2(18, -58), new Vector2(654, 438), 18);
            detail.enableAutoSizing = false;
            detail.fontSizeMin = 14;
            detail.fontSizeMax = 18;
            notice = Label(window.transform, "Notice", new Vector2(18, -506), new Vector2(654, 62), 16);
            Button close = ButtonObject(window.transform, "Close", "×", new Vector2(36, 32), delegate { window.SetActive(false); });
            Place(close.GetComponent<RectTransform>(), new Vector2(636, -12));
            confirm = ButtonObject(window.transform, "PayAndStart", L(UI.AviationText.T("支付并整备全舰队"), "Pay and service fleet"), new Vector2(260, 34), Confirm);
            Place(confirm.GetComponent<RectTransform>(), new Vector2(412, -576));
            Place(ButtonObject(window.transform, "Logistics", UI.AviationText.Choose("调拨与换装", "Transfer and refit"), new Vector2(320, 34), delegate {
                List<TISpaceShipState> ships = Carriers();
                if (ships.Count == 0) return;
                window.SetActive(false);
                Logistics.AircraftLogisticsUi.Show(controller.masterOperationCanvas.transform, ships[0].ID.ToString());
            }).GetComponent<RectTransform>(), new Vector2(18, -576));
        }

        private void Draw(bool renewQuote)
        {
            if (Carriers().Count == 0) { Hide(); return; }
            heading.text = L(UI.AviationText.T("舰队舰载机整备 · "), "Fleet aircraft service · ") + fleet.displayName;
            notice.text = "";
            confirm.gameObject.SetActive(false);
            try
            {
                FleetServiceQuote current = FleetAircraftService.Quote(fleet, controller.activePlayer);
                bool changed = accepted != null && !FleetAircraftService.SameQuote(accepted, current);
                if (renewQuote || accepted == null || accepted.Quotes.Count == 0) { accepted = current; changed = false; }
                // Never update the accepted costs silently after the user reviewed them.
                if (changed && !renewQuote)
                {
                    detail.text = L(UI.AviationText.T("舰队或飞机状态已变化。请关闭窗口后重新查看整备费用。"),
                        "Fleet or aircraft changed. Close and reopen this panel to review the new quote.");
                    return;
                }
                FleetServiceStatus status = CarrierServiceStatus.Forecast(fleet, accepted);
                List<CarrierComplement> supplies = Carriers().Select(x => CarrierInventory.Complement(x.ID.ToString())).ToList();
                int capacity = supplies.Sum(x => x.resupplyCapacity), left = supplies.Sum(x => x.resupplyRemaining);
                detail.text = L(UI.AviationText.T("母舰："), "Carriers: ") + accepted.CarrierCount +
                    L(UI.AviationText.T("；无需整备："), "; service not needed: ") + accepted.ReadyCount +
                    L(UI.AviationText.T("；已有整备任务："), "; service ordered: ") + accepted.PaidCount + "\n" +
                    L(UI.AviationText.T("本次新增整备："), "New service: ") + accepted.Quotes.Count + L(UI.AviationText.T(" 艘 / "), " carriers / ") +
                    accepted.AircraftCount + L(UI.AviationText.T(" 架；所需工时："), " aircraft; work required: ") + accepted.Hours.ToString("0.##") +
                    L(UI.AviationText.T(" 小时"), " hours") + "\n" +
                    L(UI.AviationText.T("材料合计："), "Total materials: ") +
                    (accepted.Quotes.Count == 0 ? "—" : accepted.Cost.GetString("Relevant", false, false, false, 7, true, false, controller.activePlayer)) +
                    "\n" + L(UI.AviationText.T("母舰补给储备：剩余 "), "Carrier supplies: ") + left + "/" + capacity +
                    L(UI.AviationText.T(" 架次；已用 "), " cycles; used ") + (capacity - left) +
                    L(UI.AviationText.T("；本次补满 "), "; restock ") + accepted.ReserveSorties + "\n" +
                    L(UI.AviationText.T("其中补给储备费用："), "Reserve restocking cost (included above): ") +
                    (accepted.ReserveSorties == 0 ? "—" : accepted.ReserveCost.GetString("Relevant", false, false, false, 7, true, false, controller.activePlayer)) +
                    "\n" + (status.Carriers == 0 ? L(UI.AviationText.T("飞机已就绪；补给储备付款后立即补满。"), "Aircraft ready; reserve restocking completes upon payment.") : status.Summary) +
                    "\n" + L(UI.AviationText.T("现有任务与本次报价合计："), "Existing jobs and this quote: ") + status.Aircraft +
                    L(UI.AviationText.T(" 架 / "), " aircraft / ") + status.Hours.ToString("0.##") + L(UI.AviationText.T(" 小时；可用整备工位："), " hours; service workstations: ") + status.Facilities +
                    "\n" + L(UI.AviationText.T("战后每补满1架飞机的油弹消耗1架次储备，损伤需返厂修复。多个工位可并行整备；离港暂停，返抵此船厂继续。"),
                        "Refuelling and rearming one aircraft after battle uses one reserve cycle; damage requires shipyard repairs. Workstations service aircraft in parallel. Departing pauses work until you return to this yard.");
                if (accepted.Quotes.Count == 0)
                {
                    notice.text = L(UI.AviationText.T("已有任务已保留，不重复扣款。"), "Existing jobs are retained without another payment.");
                    return;
                }
                confirm.gameObject.SetActive(true);
                confirm.interactable = accepted.Cost.CanAfford(controller.activePlayer);
                notice.text = confirm.interactable
                    ? L(UI.AviationText.T("确认后为全舰队需要整备的母舰安排任务并补满储备。已有任务不会重复收费。"), "Confirm to order service and restock supplies for every carrier that needs it. Existing jobs will not be charged again.")
                    : L(UI.AviationText.T("空间资源不足，尚未扣款。"), "Insufficient space resources; nothing has been charged.");
            }
            catch (Exception error)
            {
                accepted = null;
                string summary = "";
                try { summary = CarrierServiceStatus.Forecast(fleet).Summary; }
                catch (Exception forecastError) { Main.Log("[Aircraft service] Forecast unavailable: " + forecastError.Message); }
                string reserves = CarrierSupplyStatus.Read(fleet).Detail(8);
                detail.text = reserves + (summary.Length == 0 ? "" : "\n" + summary) + "\n\n" +
                    L(UI.AviationText.T("母舰在战后用自身储备补充幸存飞机的油弹，每架消耗1架次。储备不足时，部分飞机需返厂整备。损伤不能在母舰上修复；不同母舰的储备不能互用。"),
                        "After battle, each carrier uses one reserve cycle per surviving aircraft to refuel and rearm it. When reserves run out, some aircraft need shipyard service. Carriers cannot repair damage or share reserves.") + "\n\n" +
                    L(UI.AviationText.T("补满储备和新增整备任务需停靠本派系正在运行的造船厂。"), "Restocking and new service require docking at an owned operational shipyard.");
                notice.text = error.Message;
            }
        }

        private void Confirm()
        {
            try
            {
                FleetServiceQuote latest = FleetAircraftService.Quote(fleet, controller.activePlayer);
                if (!FleetAircraftService.SameQuote(accepted, latest))
                {
                    accepted = latest;
                    Draw(false);
                    notice.text = L(UI.AviationText.T("报价已变化，请查看新费用后再次确认。"), "The quote changed. Review the new cost and confirm again.");
                    return;
                }
                FleetAircraftService.Start(fleet, controller.activePlayer, accepted);
                accepted = null;
                Draw(false);
            }
            catch (Exception error)
            {
                notice.text = error.Message;
                Main.Log("[Aircraft service] Could not start fleet service: " + error);
            }
        }

        private void Update()
        {
            if (controller == null || launcher == null) return;
            if (!Main.Active || !CarrierSaveIntegration.IsCampaignReady || !controller.IsVisible ||
                (Actor.GetValue(controller) as TISpaceFleetState) != fleet)
            {
                Hide();
                return;
            }
            if (window != null && window.activeSelf && Time.unscaledTime >= nextRefresh)
            {
                nextRefresh = Time.unscaledTime + 1f;
                Draw(false);
            }
        }

        private TMP_Text Label(Transform parent, string name, Vector2 position, Vector2 size, float fontSize)
        {
            GameObject host = new GameObject(name, typeof(RectTransform), typeof(TextMeshProUGUI));
            host.transform.SetParent(parent, false);
            TextMeshProUGUI label = host.GetComponent<TextMeshProUGUI>(); UI.AviationText.TrackFont(label);
            label.font = controller.operationName.font;
            label.spriteAsset = controller.operationName.spriteAsset;
            label.fontSize = fontSize;
            label.color = Color.white;
            label.raycastTarget = false;
            label.textWrappingMode = TextWrappingModes.Normal;
            Place(label.rectTransform, position);
            label.rectTransform.sizeDelta = size;
            return label;
        }

        private static void Place(RectTransform rect, Vector2 position)
        {
            rect.anchorMin = rect.anchorMax = new Vector2(0, 1);
            rect.pivot = new Vector2(0, 1);
            rect.anchoredPosition = position;
        }

        private Button ButtonObject(Transform parent, string name, string text, Vector2 size, UnityAction action)
        {
            GameObject host = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(Button));
            host.transform.SetParent(parent, false);
            host.GetComponent<RectTransform>().sizeDelta = size;
            Image background = host.GetComponent<Image>();
            background.color = new Color(0.17f, 0.28f, 0.33f, 1);
            Button button = host.GetComponent<Button>();
            button.targetGraphic = background;
            button.onClick.AddListener(action);
            TMP_Text caption = Label(host.transform, "Text", Vector2.zero, size, 17);
            caption.text = text; UI.AviationText.Bind(caption, text);
            caption.alignment = TextAlignmentOptions.Center;
            return button;
        }

        private void OnDestroy()
        {
            if (launcher != null) UnityEngine.Object.Destroy(launcher.gameObject);
            if (window != null) UnityEngine.Object.Destroy(window);
        }
    }

    [HarmonyPatch(typeof(OperationCanvasController), "UpdateOperationBar")]
    internal static class AircraftServiceFleetBarPatch
    {
        private static void Prefix(OperationCanvasController __instance)
        {
            AircraftServicePanel panel = __instance.GetComponent<AircraftServicePanel>();
            if (panel != null) panel.DetachLauncher();
        }

        private static void Postfix(OperationCanvasController __instance, TIGameState ___actorState)
        {
            if (!Main.Active) return;
            try
            {
                AircraftServicePanel panel = __instance.GetComponent<AircraftServicePanel>();
                if (panel == null) panel = __instance.gameObject.AddComponent<AircraftServicePanel>();
                panel.Refresh(__instance, ___actorState as TISpaceFleetState);
            }
            catch (Exception error)
            {
                AircraftServicePanel panel = __instance.GetComponent<AircraftServicePanel>();
                if (panel != null) panel.Hide();
                Main.Log("[Aircraft service] Fleet controls unavailable: " + error);
            }
        }
    }

    [HarmonyPatch(typeof(OperationCanvasController), "Hide")]
    internal static class AircraftServiceFleetHidePatch
    {
        private static void Postfix(OperationCanvasController __instance)
        {
            AircraftServicePanel panel = __instance.GetComponent<AircraftServicePanel>();
            if (panel != null) panel.Hide();
        }
    }
}
