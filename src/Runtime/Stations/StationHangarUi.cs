using System;
using System.Collections.Generic;
using System.Linq;
using CarrierOperations.Runtime.Inventory;
using CarrierOperations.Runtime.Designer;
using CarrierOperations.Runtime.Maintenance;
using CarrierOperations.Runtime.UI;
using CarrierOperations.Runtime.Persistence;
using HarmonyLib;
using PavonisInteractive.TerraInvicta;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace CarrierOperations.Runtime.Stations
{
    public sealed class StationHangarPanel : MonoBehaviour
    {
        private HabitatsScreenController controller;
        private GameObject launcher, window;
        private TMP_Text heading, detail, quoteText, notice, quantityText;
        private Button confirm, previousAirport, nextAirport, reviewButton;
        private TMP_Dropdown designs;
        private List<TISpaceShipTemplate> choices = new List<TISpaceShipTemplate>();
        private List<TIHabState> airportCache = new List<TIHabState>();
        private string targetDesignId, language, nativeStatus, estimate = "";
        private long inventoryRevision = -1, designEpoch = -1;
        private int lastDay = -1, designCount = -1, projectCount = -1, compatibleEmpty;
        private Dictionary<string, int> availableByDesign = new Dictionary<string, int>(StringComparer.Ordinal);
        private TIHabState viewedHab;
        private int moduleIndex;
        private int buildCount = 4;
        private float nextRefresh;
        private StationAircraftQuote accepted;
        private bool shown;

        internal void Show(HabitatsScreenController owner)
        {
            controller = owner;
            shown = true;
            if (launcher == null) Build();
            nextRefresh = 0;
        }
        internal void Hide()
        {
            shown = false;
            if (launcher != null) launcher.SetActive(false);
            if (window != null) window.SetActive(false);
            accepted = null;
        }
        private void Update()
        {
            if (controller == null || Time.unscaledTime < nextRefresh) return;
            nextRefresh = Time.unscaledTime + 0.5f;
            try {
                if (language != Loc.CurrentLanguage)
                {
                    bool wasOpen = window != null && window.activeSelf;
                    if (launcher != null) Destroy(launcher); if (window != null) Destroy(window);
                    Build(); inventoryRevision = -1; if (wasOpen) Open();
                }
                bool visible = shown && Main.Active && CarrierSaveIntegration.IsCampaignReady && controller.primaryHabitatsCanvas.enabled &&
                    controller.habPreviewInfoPanel.activeInHierarchy &&
                    TIGameState.Valid(controller.habToDisplay) && controller.habToDisplay.faction == GameControl.control.activePlayer &&
                    StationHangars.Modules(controller.habToDisplay).Count > 0;
                launcher.SetActive(visible);
                if (!visible) { window.SetActive(false); return; }
                if (viewedHab != controller.habToDisplay)
                { viewedHab = controller.habToDisplay; moduleIndex = 0; accepted = null; window.SetActive(false); }
                if (window.activeSelf)
                {
                    TIHabModuleState module = Selected();
                    string status = Status(module);
                    TIFactionState faction = GameControl.control.activePlayer;
                    if (designEpoch != DesignerEvaluationCache.Epoch || inventoryRevision != CarrierInventory.Revision || lastDay != CarrierService.Today() || nativeStatus != status ||
                        designCount != faction.shipDesigns.Count || projectCount != faction.completedProjects.Count) Draw();
                    else UpdateConfirm(module);
                }
            }
            catch (Exception error) { Hide(); Main.Log("[Station aircraft] Panel refresh failed: " + error); }
        }
        private TIHabModuleState Selected()
        {
            List<TIHabModuleState> modules = OwnedModules(controller.habToDisplay);
            if (modules.Count == 0) return null;
            moduleIndex = Math.Max(0, Math.Min(moduleIndex, modules.Count - 1));
            return modules[moduleIndex];
        }
        private void Open()
        {
            viewedHab = controller.habToDisplay;
            accepted = null; inventoryRevision = -1; targetDesignId = null; notice.text = "";
            quoteText.text = L("选择图纸和数量后查看费用。补造只占用同机体的空位，不会替换现有飞机；幸存飞机会自动整备。", "Select a design and quantity to review its price. Construction fills compatible empty berths without replacing existing aircraft. Survivors recover automatically.");
            window.SetActive(true); window.transform.SetAsLastSibling();
            Draw();
        }
        private static List<TIHabModuleState> OwnedModules(TIHabState hab)
        {
            TIFactionState player = GameControl.control.activePlayer;
            if (!TIGameState.Valid(hab) || hab.faction != player) return new List<TIHabModuleState>();
            return StationHangars.Modules(hab).Where(m => TIGameState.Valid(m) && !m.destroyed &&
                m.ref_faction == player).ToList();
        }
        private static List<TIHabState> Airports()
        {
            return GameStateManager.IterateByClass<TIHabState>()
                .Where(h => OwnedModules(h).Count > 0)
                .OrderBy(h => h.barycenter == null ? "" : h.barycenter.displayName, StringComparer.CurrentCulture)
                .ThenBy(h => h.displayName, StringComparer.CurrentCulture).ThenBy(h => h.ID).ToList();
        }
        private void Move(int delta)
        {
            // A quote belongs to one facility. Invalidate it before any native
            // screen navigation, including a failed or interrupted navigation.
            accepted = null; confirm.interactable = false;
            notice.text = ""; quoteText.text = UI.AviationText.T("选择建造数量后，查看本机场的费用。");
            try
            {
                List<TIHabState> airports = Airports();
                if (airports.Count < 2) { Draw(); return; }
                int current = airports.IndexOf(controller.habToDisplay);
                int next = current < 0 ? (delta < 0 ? airports.Count - 1 : 0) :
                    (current + delta + airports.Count) % airports.Count;
                TIHabState destination = airports[next];
                if (OwnedModules(destination).Count == 0) { Draw(); return; }
                // SelectHabFromMenu changes the real native hab selection;
                // OnClickHabManage clears stale module selections and rebuilds
                // both preview and management controls for the destination.
                controller.SelectHabFromMenu(destination);
                controller.OnClickHabManage();
                if (controller.habToDisplay != destination || OwnedModules(destination).Count == 0)
                    throw new InvalidOperationException(UI.AviationText.T("目标机场已不可用，请重新选择。"));
                viewedHab = destination; moduleIndex = 0; buildCount = 4; targetDesignId = null; inventoryRevision = -1;
                window.SetActive(true); window.transform.SetAsLastSibling();
                nextRefresh = 0; Draw();
            }
            catch (Exception error)
            {
                Main.Log("[Station aircraft] Airport navigation failed: " + error);
                accepted = null; confirm.interactable = false;
                viewedHab = controller.habToDisplay; moduleIndex = 0;
                if (OwnedModules(viewedHab).Count == 0) { window.SetActive(false); return; }
                notice.text = UI.AviationText.T("无法切换机场。请关闭此窗口，从殖民地列表重新选择。");
                Draw();
            }
        }
        private static string L(string zh, string en) { return AviationText.Choose(zh, en); }
        private static string Status(TIHabModuleState module)
        { return module == null ? "" : module.ID + "/" + StationHangars.Generation(module) + "/" + StationHangars.Working(module); }
        private void UpdateConfirm(TIHabModuleState module)
        {
            confirm.interactable = module != null && accepted != null && accepted.ModuleId == module.ID.ToString() &&
                accepted.Generation == StationHangars.Generation(module) && StationHangars.Working(module) && accepted.Cost.CanAfford(module.ref_faction);
        }
        private void Draw()
        { using (AviationPerformance.Measure("AirportPanel.Draw")) DrawCore(); }
        private void DrawCore()
        {
            TIHabModuleState module = Selected();
            if (module == null) { window.SetActive(false); return; }
            CarrierComplement stored = CarrierInventory.PeekComplement(module.ID.ToString());
            bool bound = StationHangars.Matches(module, stored);
            AircraftServiceJob job = CarrierInventory.Read(d => d.serviceJobs.FirstOrDefault(j => j.shipId == module.ID.ToString()));
            int ready = bound ? stored.hangars.Sum(h => h.aircraft.Count(a => a.Ready)) : 0;
            int building = job == null ? 0 : job.aircraftIds.Count;
            int empty = bound ? stored.hangars.Sum(h => h.aircraft.Count(a => a.requiresRebuild)) - building : StationHangars.Capacity(module);
            TIFactionState faction = module.ref_faction;
            string status = Status(module);
            bool changed = designEpoch != DesignerEvaluationCache.Epoch || inventoryRevision != CarrierInventory.Revision || lastDay != CarrierService.Today() || nativeStatus != status ||
                designCount != faction.shipDesigns.Count || projectCount != faction.completedProjects.Count;
            if (changed)
            {
                designEpoch = DesignerEvaluationCache.Epoch; inventoryRevision = CarrierInventory.Revision; lastDay = CarrierService.Today(); nativeStatus = status;
                designCount = faction.shipDesigns.Count; projectCount = faction.completedProjects.Count;
                airportCache = Airports();
                choices = AircraftBlueprintChoices.Construction(faction, bound ? stored : null, StationHangars.Tier(module) + 1);
                if (!choices.Any(d => d.dataName == targetDesignId))
                {
                    if (accepted != null) quoteText.text = L("可用图纸已变化，请重新查看报价。", "Available designs changed. Review a new quote.");
                    targetDesignId = choices.Count == 0 ? null : choices[0].dataName; accepted = null;
                }
                availableByDesign.Clear();
                List<string> labels = new List<string>();
                foreach (TISpaceShipTemplate design in choices)
                {
                    int available = job != null ? 0 : bound ? StationHangars.BuildableBerths(stored, design, faction).Count : StationHangars.Capacity(module);
                    availableByDesign[design.dataName] = available;
                    labels.Add(AircraftBlueprintChoices.Label(design) +
                        (AircraftBlueprintChoices.IsCurrent(faction, design) ? "" : L("（原设计补造）", " (original-design replacement)")) +
                        L(" · 空位 ", " · berths ") + available);
                }
                if (labels.Count == 0) labels.Add(L("没有可用图纸，请先保存飞机设计", "No available designs. Save an aircraft design first."));
                AviationUiWidgets.Options(designs, labels, Math.Max(0, choices.FindIndex(d => d.dataName == targetDesignId)));
                designs.interactable = choices.Count > 0;
                estimate = bound ? StationHangars.Estimate(module, stored, job) : (module.active ? UI.AviationText.T("航空港运行中") : UI.AviationText.T("尚未完成、停电或正在拆除"));
            }
            compatibleEmpty = targetDesignId == null || !availableByDesign.ContainsKey(targetDesignId) ? 0 : availableByDesign[targetDesignId];
            buildCount = Math.Max(1, Math.Min(buildCount, Math.Max(1, compatibleEmpty)));
            quantityText.text = L("建造 ", "Build ") + buildCount + L(" / 可用空位 ", " / available berths ") + compatibleEmpty;
            reviewButton.interactable = targetDesignId != null && compatibleEmpty > 0 && job == null && StationHangars.Working(module);
            List<TIHabState> airports = airportCache;
            previousAirport.interactable = nextAirport.interactable = airports.Count > 1;
            heading.text = module.hab.displayName + UI.AviationText.T(" · 机场 ") + (airports.IndexOf(module.hab) + 1) + "/" + airports.Count;
            int typeCount = bound ? stored.hangars.Select(h => h.tier).Distinct().Count() : 0;
            string installedTypes = typeCount > 1 ? UI.AviationText.Choose("混合机型（", "Mixed airframes (") + typeCount + ")" :
                bound ? UI.AviationText.FighterShort(stored.hangars[0].tier) : "";
            string coverage = StationHangars.IsSurface(module) ? UI.AviationText.T("支援本天体交互轨道内的战斗") : UI.AviationText.T("支援与本站同轨道的战斗");
            detail.text = module.moduleTemplate.displayName + "\n" +
                UI.AviationText.T("容量 ") + StationHangars.Capacity(module) + UI.AviationText.Choose(" 架 · 最高支持", " aircraft · Supports up to ") + UI.AviationText.Fighter(StationHangars.Tier(module) + 1) +
                UI.AviationText.T(" · 可同时建造 ") + StationHangars.WorkStations(module) + UI.AviationText.T(" 架\n") +
                (bound ? UI.AviationText.Choose("已装备：", "Installed: ") + installedTypes + UI.AviationText.T(" · 完好 ") + ready + UI.AviationText.T(" · 建造中 ") + building + UI.AviationText.T(" · 空位 ") + Math.Max(0, empty) : UI.AviationText.T("未装备飞机：必须另行付费建造")) + "\n" +
                estimate + "\n\n" +
                coverage + UI.AviationText.T("，每场战斗只能出动一波飞机。\n") +
                UI.AviationText.T("主动出击：在天体界面选择“发射奇异战机”。\n") +
                UI.AviationText.T("战后7天免费修复幸存飞机并补满油弹；损失需付费补造。\n") +
                UI.AviationText.T("逐架交付；断电、升级、拆除或交战暂停建造与整备。");
            UpdateConfirm(module);
        }
        private void Review()
        {
            accepted = null;
            try {
                TIHabModuleState module = Selected();
                accepted = StationHangars.Quote(module, targetDesignId, buildCount);
                string action = accepted.InitialConstruction ? UI.AviationText.T("建造并装备 ") : UI.AviationText.T("补充飞机 ");
                quoteText.text = AircraftBlueprintChoices.Label(choices.FirstOrDefault(d => d.dataName == accepted.TargetDesignId)) + "\n" + action + accepted.Count + UI.AviationText.T(" 架 · 总工时 ") + accepted.Hours.ToString("F1") + UI.AviationText.T(" 小时\n") +
                    accepted.Cost.GetString("Relevant", false, false, false, 2) + "\n" +
                    L("按所选图纸逐架建造；现有飞机与未付款空位保持原样。付款后显示交付日期。", "Build the selected design one aircraft at a time; existing aircraft and unpaid berths remain unchanged. Delivery dates appear after payment.");
                notice.text = accepted.Cost.CanAfford(module.ref_faction) ? UI.AviationText.T("请确认费用后付款。") : UI.AviationText.T("空间资源不足，尚未扣款。");
            }
            catch (Exception error) { quoteText.text = ""; notice.text = error.Message; }
            Draw();
        }
        private void Pay()
        {
            try {
                StationHangars.Start(Selected(), accepted);
                accepted = null; quoteText.text = UI.AviationText.T("已付款，飞机开始建造。"); notice.text = UI.AviationText.T("每批交付后会收到通知；预计交付日期见上方。");
            }
            catch (Exception error) { accepted = null; notice.text = error.Message + UI.AviationText.T(" 请重新查看报价。"); }
            Draw();
        }
        private void ChooseDesign(int index)
        {
            targetDesignId = index >= 0 && index < choices.Count ? choices[index].dataName : null;
            accepted = null; quoteText.text = L("图纸已调整，请重新查看报价。", "Design changed. Review a new quote."); notice.text = ""; Draw();
        }
        private void ChangeCount(int delta)
        { buildCount = Math.Max(1, buildCount + delta); accepted = null; quoteText.text = UI.AviationText.T("数量已调整，请重新查看报价。"); Draw(); }

        private void Build()
        {
            language = Loc.CurrentLanguage;
            // The full-screen primary canvas has no GraphicRaycaster. Use the
            // native hab display's interactive canvas and stay inside its panel.
            Button launch = ButtonObject(controller.DecommissionHabButton.transform.parent, "CO_StationAircraft", UI.AviationText.T("航空港飞机"), 250, 30, Open);
            launcher = launch.gameObject;
            RectTransform entry = launcher.GetComponent<RectTransform>();
            entry.anchorMin = entry.anchorMax = new Vector2(1, 1); entry.pivot = new Vector2(1, 1);
            entry.anchoredPosition = new Vector2(-16, -52);
            window = new GameObject("CO_StationAircraftManagement", typeof(RectTransform), typeof(Image));
            window.transform.SetParent(controller.habsMainPanel.transform, false);
            RectTransform panel = window.GetComponent<RectTransform>();
            panel.anchorMin = panel.anchorMax = panel.pivot = new Vector2(0.5f, 0.5f); panel.sizeDelta = new Vector2(720, 744);
            window.GetComponent<Image>().color = new Color(0.035f, 0.065f, 0.085f, 0.985f);
            heading = Label(window.transform, "Heading", 18, -14, 636, 34, 22);
            Place(ButtonObject(window.transform, "Close", "×", 36, 32, delegate { window.SetActive(false); }).GetComponent<RectTransform>(), 670, -12);
            previousAirport = ButtonObject(window.transform, "Previous", UI.AviationText.T("上一机场"), 132, 32, delegate { Move(-1); });
            nextAirport = ButtonObject(window.transform, "Next", UI.AviationText.T("下一机场"), 132, 32, delegate { Move(1); });
            Place(previousAirport.GetComponent<RectTransform>(), 18, -56);
            Place(nextAirport.GetComponent<RectTransform>(), 164, -56);
            detail = Label(window.transform, "Details", 18, -102, 684, 306, 18);
            detail.enableAutoSizing = false;
            designs = AviationUiWidgets.Dropdown(window.transform, "ConstructionDesign", 18, -424, 684, 48, ChooseDesign);
            reviewButton = ButtonObject(window.transform, "Review", UI.AviationText.T("查看报价"), 156, 34, Review);
            Place(reviewButton.GetComponent<RectTransform>(), 546, -484);
            quantityText = Label(window.transform, "Quantity", 18, -484, 210, 34, 18);
            Place(ButtonObject(window.transform, "CountMinus", "−", 44, 34, delegate { ChangeCount(-1); }).GetComponent<RectTransform>(), 240, -484);
            Place(ButtonObject(window.transform, "CountPlus", "+", 44, 34, delegate { ChangeCount(1); }).GetComponent<RectTransform>(), 294, -484);
            Place(ButtonObject(window.transform, "CountAll", UI.AviationText.T("填满空位"), 146, 34, delegate { buildCount = Math.Max(1, compatibleEmpty); ChangeCount(0); }).GetComponent<RectTransform>(), 350, -484);
            quoteText = Label(window.transform, "Quote", 18, -532, 684, 112, 18);
            notice = Label(window.transform, "Notice", 18, -650, 684, 40, 17);
            confirm = ButtonObject(window.transform, "Pay", UI.AviationText.T("支付并开始"), 220, 36, Pay);
            Place(confirm.GetComponent<RectTransform>(), 482, -698);
            Place(ButtonObject(window.transform, "Logistics", UI.AviationText.Choose("调拨与换装", "Transfer and refit"), 260, 36, delegate {
                TIHabModuleState selected = Selected();
                if (selected == null) return;
                window.SetActive(false);
                Logistics.AircraftLogisticsUi.Show(controller.habsMainPanel.transform, selected.ID.ToString());
            }).GetComponent<RectTransform>(), 18, -698);
            launcher.SetActive(false); window.SetActive(false);
        }
        private TMP_Text Label(Transform parent, string name, float x, float y, float width, float height, float size)
        {
            GameObject host = new GameObject(name, typeof(RectTransform), typeof(TextMeshProUGUI)); host.transform.SetParent(parent, false);
            TextMeshProUGUI text = host.GetComponent<TextMeshProUGUI>(); UI.AviationText.TrackFont(text);
            TMP_Text native = controller.DecommissionHabButtonText;
            if (native != null) { text.font = native.font; text.spriteAsset = native.spriteAsset; }
            text.fontSize = size; text.color = Color.white; text.raycastTarget = false;
            text.textWrappingMode = TextWrappingModes.Normal; text.overflowMode = TextOverflowModes.Ellipsis;
            Place(text.rectTransform, x, y); text.rectTransform.sizeDelta = new Vector2(width, height); return text;
        }
        private Button ButtonObject(Transform parent, string name, string title, float width, float height, UnityAction click)
        {
            GameObject host = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(Button)); host.transform.SetParent(parent, false);
            host.GetComponent<RectTransform>().sizeDelta = new Vector2(width, height);
            Image image = host.GetComponent<Image>(); image.color = Color.white;
            Button button = host.GetComponent<Button>(); button.targetGraphic = image;
            ColorBlock colors = button.colors; colors.normalColor = new Color(0.17f, 0.28f, 0.33f, 1);
            colors.highlightedColor = new Color(0.27f, 0.43f, 0.49f, 1); colors.pressedColor = new Color(0.12f, 0.23f, 0.28f, 1);
            colors.disabledColor = new Color(0.12f, 0.18f, 0.21f, 0.75f); button.colors = colors;
            Navigation navigation = button.navigation; navigation.mode = Navigation.Mode.None; button.navigation = navigation;
            button.onClick.AddListener(click); TMP_Text text = Label(host.transform, "Label", 0, 0, width, height, 18);
            text.text = title; UI.AviationText.Bind(text, title);
            text.alignment = TextAlignmentOptions.Center; return button;
        }
        private static void Place(RectTransform rect, float x, float y)
        { rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0, 1); rect.anchoredPosition = new Vector2(x, y); }
        private void OnDestroy()
        { if (launcher != null) UnityEngine.Object.Destroy(launcher); if (window != null) UnityEngine.Object.Destroy(window); }
    }
    [HarmonyPatch(typeof(HabitatsScreenController), "Show")]
    internal static class StationHangarPanelShow
    {
        private static void Postfix(HabitatsScreenController __instance)
        {
            if (!Main.Active) return;
            try {
                StationHangarPanel panel = __instance.GetComponent<StationHangarPanel>();
                if (panel == null) panel = __instance.gameObject.AddComponent<StationHangarPanel>(); panel.Show(__instance);
            }
            catch (Exception error) { Main.Log("[Station aircraft] Cannot show management button: " + error); }
        }
    }
    [HarmonyPatch(typeof(HabitatsScreenController), "Hide")]
    internal static class StationHangarPanelHide
    {
        private static void Prefix(HabitatsScreenController __instance)
        { StationHangarPanel panel = __instance.GetComponent<StationHangarPanel>(); if (panel != null) panel.Hide(); }
    }
}
