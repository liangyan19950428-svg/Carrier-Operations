using System;
using System.Linq;
using CarrierOperations.Core;
using CarrierOperations.Runtime.Persistence;
using HarmonyLib;
using PavonisInteractive.TerraInvicta;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace CarrierOperations.Runtime.Cleanup
{
    public sealed class OrbitalCleanupPanel : MonoBehaviour
    {
        private HabitatsScreenController controller;
        private GameObject launcher, window;
        private TMP_Text heading, detail, notice;
        private Button execute;
        private TIHabState viewed;
        private bool shown;
        private float refresh;

        internal void Show(HabitatsScreenController owner)
        { controller = owner; shown = true; if (launcher == null) Build(); refresh = 0; }
        internal void Hide()
        { shown = false; if (launcher != null) launcher.SetActive(false); if (window != null) window.SetActive(false); }
        private void Update()
        {
            if (controller == null || Time.unscaledTime < refresh) return;
            refresh = Time.unscaledTime + 0.5f;
            try {
                bool visible = shown && Main.Active && CarrierSaveIntegration.IsCampaignReady && controller.primaryHabitatsCanvas.enabled &&
                    controller.habPreviewInfoPanel.activeInHierarchy && TIGameState.Valid(controller.habToDisplay) &&
                    controller.habToDisplay.faction == GameControl.control.activePlayer && OrbitalCleanup.Modules(controller.habToDisplay).Count > 0;
                launcher.SetActive(visible);
                if (!visible) { window.SetActive(false); return; }
                if (viewed != controller.habToDisplay) { viewed = controller.habToDisplay; window.SetActive(false); }
                if (window.activeSelf) Draw();
            }
            catch (Exception error) { Hide(); Main.Log("[Orbital cleanup UI] " + error); }
        }
        private TIHabModuleState Selected()
        {
            // The module templates enforce one airport per hab. A debug save with
            // several airports uses its best operational tier without stacking.
            var modules = OrbitalCleanup.Modules(controller.habToDisplay);
            return modules.FirstOrDefault(OrbitalCleanup.Running) ?? modules.FirstOrDefault();
        }
        private void Open()
        { viewed = controller.habToDisplay; notice.text = ""; window.SetActive(true); window.transform.SetAsLastSibling(); Draw(); }
        private void Draw()
        {
            TIHabModuleState module = Selected();
            if (module == null) { window.SetActive(false); return; }
            CleanupQuote quote = OrbitalCleanup.Quote(module, GameControl.control.activePlayer);
            heading.text = module.hab.displayName + UI.AviationText.T(" · 轨道垃圾清理");
            string cooldown = quote.NextDate == 0 || OrbitalCleanupRules.DateCode(OrbitalCleanup.Today()) >= quote.NextDate ? UI.AviationText.T("可以执行") :
                UI.AviationText.T("下次可用：") + (quote.NextDate / 10000) + "-" + (quote.NextDate / 100 % 100).ToString("D2") + "-" + (quote.NextDate % 100).ToString("D2");
            detail.text = UI.AviationText.T("本轨道碎片云：") + quote.Debris + " · " + cooldown + "\n" +
                UI.AviationText.T("派遣清理机队，消耗 ") + quote.Water + UI.AviationText.T(" 水，立即移除 1 团碎片云。\n") +
                UI.AviationText.T("清理间隔 ") + OrbitalCleanupRules.CooldownDays(quote.Tier) + UI.AviationText.T(" 天；本派系同轨道空港共用冷却，升级或重建不重置。\n") +
                UI.AviationText.T("清理不消耗战机，不影响战机出击或整备。\n\n") +
                (quote.SalvageTier == 0 ? UI.AviationText.T("本站未运行纳米工厂或纳米制造综合设施，清理不会回收材料。") :
                    UI.AviationText.T("本站回收设施可处理残骸：90% 概率获得 ") + OrbitalCleanupRules.SalvageAmount(quote.SalvageTier, false) + UI.AviationText.T(" 普通金属，10% 概率获得 ") + OrbitalCleanupRules.SalvageAmount(quote.SalvageTier, true) + UI.AviationText.T(" 贵金属。")) + "\n" +
                UI.AviationText.T("在地球轨道清理且本站有运行中的广播设施，可开展强度 0.1 的全球宣传；本派系每月上限 0.5。本次强度：") + (quote.PublicityTenths > 0 ? "0.1" : "0") + UI.AviationText.Choose("。\n", ".\n") +
                (quote.FirstEligible ? UI.AviationText.T("成功清理后可获得“星空清理者”：500 影响力、500 科研点，以及强度 10 的全球宣传。") : UI.AviationText.T("首个主动清理地球交互轨道的派系可获得“星空清理者”奖励。")) + "\n\n" +
                (quote.Ready ? UI.AviationText.T("确认费用后，点击下方按钮派出清理机队。") : quote.Reason);
            execute.interactable = quote.Ready;
            execute.GetComponentInChildren<TMP_Text>().text = UI.AviationText.T("支付 ") + quote.Water + UI.AviationText.T(" 水并清理");
        }
        private void Pay()
        {
            execute.interactable = false;
            try {
                notice.text = OrbitalCleanup.Execute(Selected(), GameControl.control.activePlayer);
                AccessTools.Field(typeof(HabitatsScreenController), "habDisplayDataDirty").SetValue(controller, true);
                controller.Refresh();
            }
            catch (Exception error) { notice.text = error.Message; }
            Draw();
        }
        private void Build()
        {
            launcher = ButtonObject(controller.DecommissionHabButton.transform.parent, "CO_OrbitalCleanup", UI.AviationText.T("清理轨道垃圾"), 250, 30, Open).gameObject;
            RectTransform entry = launcher.GetComponent<RectTransform>();
            entry.anchorMin = entry.anchorMax = entry.pivot = new Vector2(1, 1); entry.anchoredPosition = new Vector2(-16, -88);
            window = new GameObject("CO_OrbitalCleanupManagement", typeof(RectTransform), typeof(Image));
            window.transform.SetParent(controller.habsMainPanel.transform, false);
            RectTransform panel = window.GetComponent<RectTransform>();
            panel.anchorMin = panel.anchorMax = panel.pivot = new Vector2(0.5f, 0.5f); panel.sizeDelta = new Vector2(720, 590);
            window.GetComponent<Image>().color = new Color(0.035f, 0.065f, 0.085f, 0.985f);
            heading = Label(window.transform, "Heading", 18, -14, 636, 34, 22);
            Place(ButtonObject(window.transform, "Close", "×", 36, 32, delegate { window.SetActive(false); }).GetComponent<RectTransform>(), 670, -12);
            detail = Label(window.transform, "Details", 18, -62, 684, 370, 18);
            notice = Label(window.transform, "Notice", 18, -440, 684, 82, 18);
            execute = ButtonObject(window.transform, "Execute", UI.AviationText.T("支付并清理"), 250, 36, Pay);
            Place(execute.GetComponent<RectTransform>(), 452, -540);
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
            Button button = host.GetComponent<Button>(); button.targetGraphic = host.GetComponent<Image>();
            ColorBlock colors = button.colors; colors.normalColor = new Color(0.17f, 0.28f, 0.33f, 1); colors.highlightedColor = new Color(0.27f, 0.43f, 0.49f, 1);
            colors.pressedColor = new Color(0.12f, 0.23f, 0.28f, 1); colors.disabledColor = new Color(0.12f, 0.18f, 0.21f, 0.75f); button.colors = colors;
            Navigation navigation = button.navigation; navigation.mode = Navigation.Mode.None; button.navigation = navigation;
            button.onClick.AddListener(click); TMP_Text text = Label(host.transform, "Label", 0, 0, width, height, 18); text.text = title; UI.AviationText.Bind(text, title); text.alignment = TextAlignmentOptions.Center; return button;
        }
        private static void Place(RectTransform rect, float x, float y)
        { rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0, 1); rect.anchoredPosition = new Vector2(x, y); }
        private void OnDestroy()
        { if (launcher != null) UnityEngine.Object.Destroy(launcher); if (window != null) UnityEngine.Object.Destroy(window); }
    }
    [HarmonyPatch(typeof(HabitatsScreenController), "Show")]
    internal static class OrbitalCleanupPanelShow
    {
        private static void Postfix(HabitatsScreenController __instance)
        {
            if (!Main.Active) return;
            try { OrbitalCleanupPanel panel = __instance.GetComponent<OrbitalCleanupPanel>(); if (panel == null) panel = __instance.gameObject.AddComponent<OrbitalCleanupPanel>(); panel.Show(__instance); }
            catch (Exception error) { Main.Log("[Orbital cleanup UI] " + error); }
        }
    }
    [HarmonyPatch(typeof(HabitatsScreenController), "Hide")]
    internal static class OrbitalCleanupPanelHide
    { private static void Prefix(HabitatsScreenController __instance) { OrbitalCleanupPanel panel = __instance.GetComponent<OrbitalCleanupPanel>(); if (panel != null) panel.Hide(); } }
}
