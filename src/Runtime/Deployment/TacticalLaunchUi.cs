using System;
using System.Collections.Generic;
using System.Linq;
using CarrierOperations.Runtime.FlightAI;
using HarmonyLib;
using PavonisInteractive.TerraInvicta;
using PavonisInteractive.TerraInvicta.SpaceCombat.UI;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace CarrierOperations.Runtime.Deployment
{
    // This is a separate command: native reinforcement vacancies are never consumed here.
    public sealed class CarrierTacticalLaunchPanel : MonoBehaviour
    {
        private SpaceCombatCanvasController controller;
        private GameObject panel;
        private GameObject expandedContent;
        private Button collapseButton;
        private TMP_Text collapseButtonText;
        private TMP_Text collapsedSummary;
        private TISpaceCombatState displayedBattle;
        private bool collapsed;
        private Button launch;
        private TMP_Text buttonText;
        private TMP_Text counts;
        private TMP_Text message;
        private TMP_Text aiStatus;
        private TMP_Text aiButtonText;
        private Button aiButton;
        private bool shown;
        private bool failed;
        private float nextRefresh;
        private float actionMessageUntil;
        private string actionMessage;

        public void Show(SpaceCombatCanvasController owner)
        {
            controller = owner;
            shown = true;
            failed = false;
            actionMessage = null;
            nextRefresh = 0f;
            RefreshSafely();
        }

        public void Hide()
        {
            shown = false;
            if (panel != null) panel.SetActive(false);
        }

        private void Update()
        {
            // unscaledTime keeps the command responsive while the tactical clock is paused.
            if (!shown || failed || Time.unscaledTime < nextRefresh) return;
            nextRefresh = Time.unscaledTime + 0.25f;
            RefreshSafely();
        }

        private void RefreshSafely()
        {
            try { Draw(); }
            catch (Exception error)
            {
                // Stop polling after a fault; emit only one error until the canvas is shown again.
                failed = true;
                if (panel != null) panel.SetActive(false);
                Main.Log("[Deployment] Tactical launch command unavailable: " + error);
            }
        }

        private void Draw()
        {
            if (!Main.Active || controller == null || !shown || controller.Canvas == null ||
                !controller.Canvas.enabled || controller.debugHideUI || controller.combatMgr == null)
            {
                if (panel != null) panel.SetActive(false);
                return;
            }
            CarrierTacticalLaunchStatus state = CarrierDeployment.GetTacticalStatus(controller.combatMgr);
            if (state == null)
            {
                if (panel != null) panel.SetActive(false);
                return;
            }
            if (panel == null) Build();
            // Canvas Show/Hide and selection changes occur within a battle too.
            // Only a different battle resets the player's presentation choice.
            if (!System.Object.ReferenceEquals(displayedBattle, controller.combatMgr.combatState))
            {
                displayedBattle = controller.combatMgr.combatState;
                collapsed = false;
            }
            panel.SetActive(true);
            expandedContent.SetActive(!collapsed);
            collapsedSummary.gameObject.SetActive(collapsed);
            collapseButtonText.text = collapsed ? UI.AviationText.T("展开") : UI.AviationText.T("收起");
            Place(collapseButton.GetComponent<RectTransform>(), collapsed ? 224f : 482f,
                collapsed ? -4f : -9f, 66f, 32f);
            if (collapsed)
            {
                collapsedSummary.text = UI.AviationText.T("舰载机 · 待发 ") + state.PendingCount;
                panel.GetComponent<RectTransform>().sizeDelta = new Vector2(312f, 40f);
                return;
            }
            launch.interactable = state.CanLaunch;
            buttonText.text = UI.AviationText.T("放飞舰载机（") + state.ReadyCount + UI.AviationText.Choose("）", ")");
            counts.text = UI.AviationText.T("计划 ") + state.PlannedCount + UI.AviationText.T(" 架  ·  待发 ") + state.PendingCount +
                UI.AviationText.T(" 架  ·  已出动 ") + state.LaunchedCount + UI.AviationText.T(" 架");
            message.text = !String.IsNullOrEmpty(actionMessage) && Time.unscaledTime < actionMessageUntil
                ? actionMessage : (state.Message ?? "");
            DrawAircraftControl();
        }

        private void ToggleCollapsed()
        {
            // This changes presentation only. It must never alter launch plans,
            // aircraft selection, AI authority or the simulation clock.
            collapsed = !collapsed;
            RefreshSafely();
        }

        private List<TISpaceShipState> SelectedAircraft()
        {
            List<TISpaceShipState> result = new List<TISpaceShipState>();
            string ignored;
            if (controller.groupSelectedFriendlyShips != null && controller.groupSelectedFriendlyShips.Count > 1)
            {
                foreach (var selected in controller.groupSelectedFriendlyShips)
                    if (selected != null && AircraftFlightAI.TryReadStatus(selected.ShipState, out ignored) &&
                        !result.Contains(selected.ShipState)) result.Add(selected.ShipState);
            }
            else if (AircraftFlightAI.TryReadStatus(controller.selectedFriendlyShipState, out ignored))
                result.Add(controller.selectedFriendlyShipState);
            return result;
        }

        private void DrawAircraftControl()
        {
            List<TISpaceShipState> aircraft = SelectedAircraft();
            bool visible = aircraft.Count > 0;
            aiStatus.gameObject.SetActive(visible);
            aiButton.gameObject.SetActive(visible);
            panel.GetComponent<RectTransform>().sizeDelta = new Vector2(560f, visible ? 172f : 110f);
            if (!visible) return;
            int enabled = aircraft.FindAll(ship => ship.combatAIControl).Count;
            string status;
            if (aircraft.Count == 1)
                AircraftFlightAI.TryReadStatus(aircraft[0], out status);
            else status = UI.AviationText.T("所选舰载机 ") + aircraft.Count + UI.AviationText.T(" 架 · 托管 ") + enabled + UI.AviationText.T(" 架\n单选飞机可查看具体 AI 阶段");
            aiStatus.text = status;
            aiButtonText.text = enabled == aircraft.Count ? UI.AviationText.T("所选飞机改为手动") : UI.AviationText.T("所选飞机启用 AI");
            aiButton.interactable = controller.combatMgr != null && !controller.combatMgr.combatEnded;
        }

        private void ToggleSelectedAircraftAI()
        {
            if (!Main.Active || controller == null || controller.combatMgr == null || controller.combatMgr.combatEnded) return;
            // Re-read the selection on click. Use the complete native command:
            // it also transfers Guardian fire-mode management, not just AI state.
            List<TISpaceShipState> aircraft = SelectedAircraft();
            if (aircraft.Count == 0) return;
            bool enable = aircraft.Exists(ship => !ship.combatAIControl);
            try
            {
                IShipCommand command = ShipCommandsManager.shipCommands.FirstOrDefault(candidate =>
                    enable ? candidate is SetAIControlCommand : candidate is ReleaseAIControlCommand);
                if (command == null) throw new InvalidOperationException(UI.AviationText.T("AI 托管指令暂不可用，请稍后重试。"));
                foreach (TISpaceShipState ship in aircraft)
                    if (ship.combatAIControl != enable && command.ActorCanPerformCommand(ship))
                        command.OnCommandExecute(ship);
            }
            catch (Exception error)
            {
                actionMessage = UI.AviationText.T("AI 控制切换未完成，请查看模组日志。");
                actionMessageUntil = Time.unscaledTime + 6f;
                Main.Log("[Aircraft AI] HUD control switch failed: " + error);
            }
            RefreshSafely();
        }

        private void LaunchReady()
        {
            if (failed || controller == null || controller.combatMgr == null || !Main.Active) return;
            // Backend validates presence, damage and remaining aircraft capacity again on click.
            try
            {
                string reason;
                CarrierDeployment.LaunchReady(controller.combatMgr, out reason);
                actionMessage = reason;
                actionMessageUntil = Time.unscaledTime + 6f;
                RefreshSafely();
            }
            catch (Exception error)
            {
                failed = true;
                if (launch != null) launch.interactable = false;
                if (message != null) message.text = UI.AviationText.T("放飞操作未完成，请查看模组日志。");
                Main.Log("[Deployment] Tactical launch command failed: " + error);
            }
        }

        private void Build()
        {
            panel = new GameObject("CO_TacticalCarrierLaunch", typeof(RectTransform), typeof(Image));
            panel.transform.SetParent(controller.Canvas.transform, false);
            RectTransform rect = panel.GetComponent<RectTransform>();
            rect.anchorMin = new Vector2(0.5f, 1f);
            rect.anchorMax = new Vector2(0.5f, 1f);
            rect.pivot = new Vector2(0.5f, 1f);
            // The native command bar occupies the first row; keep its buttons and clock exposed.
            rect.anchoredPosition = new Vector2(0f, -76f);
            rect.sizeDelta = new Vector2(560f, 110f);
            Image background = panel.GetComponent<Image>();
            background.color = new Color(0.035f, 0.065f, 0.085f, 0.94f);
            background.raycastTarget = false;

            expandedContent = new GameObject("ExpandedContent", typeof(RectTransform));
            expandedContent.transform.SetParent(panel.transform, false);
            Place(expandedContent.GetComponent<RectTransform>(), 0f, 0f, 560f, 172f);

            GameObject button = new GameObject("LaunchAircraft", typeof(RectTransform), typeof(Image), typeof(Button));
            button.transform.SetParent(expandedContent.transform, false);
            Place(button.GetComponent<RectTransform>(), 10f, -9f, 210f, 32f);
            Image image = button.GetComponent<Image>();
            image.color = Color.white;
            launch = button.GetComponent<Button>();
            launch.targetGraphic = image;
            // Match the native blue command palette without cloning a button's existing events.
            ColorBlock colors = launch.colors;
            colors.normalColor = new Color(0.17f, 0.28f, 0.33f, 1f);
            colors.highlightedColor = new Color(0.27f, 0.43f, 0.49f, 1f);
            colors.pressedColor = new Color(0.12f, 0.23f, 0.28f, 1f);
            colors.disabledColor = new Color(0.12f, 0.18f, 0.21f, 0.75f);
            launch.colors = colors;
            Navigation navigation = launch.navigation;
            navigation.mode = Navigation.Mode.None;
            launch.navigation = navigation;
            launch.onClick.AddListener(LaunchReady);
            buttonText = Text(button.transform, "Label", 0f, 0f, 210f, 32f, 18f);
            buttonText.alignment = TextAlignmentOptions.Center;
            TMP_Text hint = Text(expandedContent.transform, "Hint", 232f, -11f, 238f, 28f, 18f);
            hint.text = UI.AviationText.T("母舰入场后可放飞 · 暂停可用"); UI.AviationText.Bind(hint, hint.text);
            hint.color = new Color(0.65f, 0.80f, 0.85f, 1f);
            counts = Text(expandedContent.transform, "Counts", 12f, -45f, 536f, 23f, 18f);
            message = Text(expandedContent.transform, "Status", 12f, -70f, 536f, 38f, 16f);
            aiStatus = Text(expandedContent.transform, "AircraftAIStatus", 12f, -114f, 352f, 52f, 18f);
            GameObject aiHost = new GameObject("AircraftAIControl", typeof(RectTransform), typeof(Image), typeof(Button));
            aiHost.transform.SetParent(expandedContent.transform, false);
            Place(aiHost.GetComponent<RectTransform>(), 368f, -122f, 180f, 36f);
            Image aiImage = aiHost.GetComponent<Image>();
            aiImage.color = Color.white;
            aiButton = aiHost.GetComponent<Button>();
            aiButton.targetGraphic = aiImage;
            aiButton.colors = colors;
            aiButton.navigation = navigation;
            aiButton.onClick.AddListener(ToggleSelectedAircraftAI);
            aiButtonText = Text(aiHost.transform, "Label", 0f, 0f, 180f, 36f, 18f);
            aiButtonText.alignment = TextAlignmentOptions.Center;

            collapsedSummary = Text(panel.transform, "CollapsedSummary", 12f, -6f, 204f, 28f, 18f);
            collapsedSummary.textWrappingMode = TextWrappingModes.NoWrap;
            GameObject collapseHost = new GameObject("ToggleCollapsed", typeof(RectTransform), typeof(Image), typeof(Button));
            collapseHost.transform.SetParent(panel.transform, false);
            Image collapseImage = collapseHost.GetComponent<Image>();
            collapseImage.color = Color.white;
            collapseButton = collapseHost.GetComponent<Button>();
            collapseButton.targetGraphic = collapseImage;
            collapseButton.colors = colors;
            collapseButton.navigation = navigation;
            collapseButton.onClick.AddListener(ToggleCollapsed);
            collapseButtonText = Text(collapseHost.transform, "Label", 0f, 0f, 76f, 32f, 18f);
            collapseButtonText.alignment = TextAlignmentOptions.Center;
        }

        private TMP_Text Text(Transform parent, string name, float x, float y,
            float width, float height, float fontSize)
        {
            GameObject host = new GameObject(name, typeof(RectTransform), typeof(TextMeshProUGUI));
            host.transform.SetParent(parent, false);
            TextMeshProUGUI text = host.GetComponent<TextMeshProUGUI>(); UI.AviationText.TrackFont(text);
            TMP_Text native = controller.confirmFormationButtonText != null
                ? controller.confirmFormationButtonText : controller.selectedShipName;
            if (native != null) text.font = native.font;
            text.fontSize = fontSize;
            text.color = Color.white;
            text.raycastTarget = false;
            text.textWrappingMode = TextWrappingModes.Normal;
            text.overflowMode = TextOverflowModes.Ellipsis;
            Place(text.rectTransform, x, y, width, height);
            return text;
        }

        private static void Place(RectTransform rect, float x, float y, float width, float height)
        {
            rect.anchorMin = new Vector2(0f, 1f);
            rect.anchorMax = new Vector2(0f, 1f);
            rect.pivot = new Vector2(0f, 1f);
            rect.anchoredPosition = new Vector2(x, y);
            rect.sizeDelta = new Vector2(width, height);
        }

        private void OnDestroy()
        {
            if (panel != null) UnityEngine.Object.Destroy(panel);
        }
    }

    [HarmonyPatch(typeof(SpaceCombatCanvasController), "Show")]
    internal static class ShowCarrierTacticalLaunchPanelPatch
    {
        private static void Postfix(SpaceCombatCanvasController __instance)
        {
            if (!Main.Active) return;
            try
            {
                CarrierTacticalLaunchPanel panel = __instance.GetComponent<CarrierTacticalLaunchPanel>();
                if (panel == null) panel = __instance.gameObject.AddComponent<CarrierTacticalLaunchPanel>();
                panel.Show(__instance);
            }
            catch (Exception error) { Main.Log("[Deployment] Cannot open tactical launch UI: " + error); }
        }
    }

    [HarmonyPatch(typeof(SpaceCombatCanvasController), "Hide")]
    internal static class HideCarrierTacticalLaunchPanelPatch
    {
        private static void Prefix(SpaceCombatCanvasController __instance)
        {
            CarrierTacticalLaunchPanel panel = __instance.GetComponent<CarrierTacticalLaunchPanel>();
            if (panel != null) panel.Hide();
        }
    }
}
