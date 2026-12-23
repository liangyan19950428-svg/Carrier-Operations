using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using PavonisInteractive.TerraInvicta;
using PavonisInteractive.TerraInvicta.SpaceCombat.UI;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace CarrierOperations.Runtime.Deployment
{
    // Separate airport/carrier inventory controls. Empty airport attackers also
    // expose this at stance selection, including after reloading CombatAutosave.
    public sealed class CarrierDeploymentPanel : MonoBehaviour
    {
        private PrecombatController controller;
        private GameObject panel;
        private GameObject body;
        private TMP_Text title;
        private TMP_Text toggleCaption;
        private TMP_Text detail;
        private TMP_Text count;
        private TMP_Text status;
        private Button previous;
        private Button next;
        private Button minus;
        private Button plus;
        private readonly List<GameObject> editingControls = new List<GameObject>();
        private List<CarrierDeploymentOffer> offers = new List<CarrierDeploymentOffer>();
        private TISpaceCombatState battle;
        private int index;
        private bool airportStanceSelection;
        private bool confirmedAirport;
        private int confirmedCount;
        private bool collapsed;
        public void Hide()
        {
            if (panel != null) panel.SetActive(false);
        }

        public void Refresh(PrecombatController owner)
        {
            controller = owner;
            bool newBattle = controller.combat != battle;
            if (newBattle) { battle = controller.combat; index = 0; }
            offers = new List<CarrierDeploymentOffer>(CarrierDeployment.GetOffers(
                battle, GameControl.control.activePlayer));
            airportStanceSelection = CanChooseBeforeStance(battle);
            if (airportStanceSelection) offers.RemoveAll(o => o.StationModule == null);
            confirmedAirport = AirportSortieSelection.TryConfirmedCount(battle, out confirmedCount);
            if ((!confirmedAirport && offers.Count == 0) || battle == null || (!battle.combatOccurs && !airportStanceSelection) ||
                (CarrierDeployment.IsLocked(battle) && !confirmedAirport))
            {
                if (panel != null) panel.SetActive(false);
                return;
            }
            // An acknowledged external choice is a read-only, collapsed summary
            // in both native precombat phases. Never offer a second Select All.
            if (newBattle) collapsed = confirmedAirport;
            if (panel == null) Build();
            if (offers.Count > 0) index = Mathf.Clamp(index, 0, offers.Count - 1);
            panel.SetActive(true);
            Draw();
        }

        internal static bool CanChooseBeforeStance(TISpaceCombatState combat)
        {
            return combat != null && !combat.combatOccurs && combat.attacker != null &&
                combat.attacker.faction == GameControl.control.activePlayer && combat.attacker.dummyFleet;
        }

        private void Build()
        {
            panel = new GameObject("CO_CarrierDeployment", typeof(RectTransform), typeof(Image));
            panel.transform.SetParent(controller.preCombatBodyObject.transform, false);
            RectTransform rect = panel.GetComponent<RectTransform>();
            // The lower area contains native stance/resolution/cancel buttons.
            // Grow down from the list's upper edge, away from those buttons.
            rect.anchorMin = new Vector2(1f, 1f);
            rect.anchorMax = new Vector2(1f, 1f);
            rect.pivot = new Vector2(1f, 1f);
            rect.anchoredPosition = new Vector2(-12f, -12f);
            rect.sizeDelta = new Vector2(510f, 270f);
            panel.GetComponent<Image>().color = new Color(0.035f, 0.065f, 0.085f, 0.97f);
            title = Text(panel.transform, "Title", new Vector2(16f, -8f), new Vector2(370f, 30f), 21);
            Button toggle = MakeButton(panel.transform, "Toggle", UI.AviationText.T("收起"), 394f, 8f, 100f, delegate {
                collapsed = !collapsed; Draw();
            });
            toggleCaption = toggle.GetComponentInChildren<TMP_Text>();
            body = new GameObject("Body", typeof(RectTransform));
            body.transform.SetParent(panel.transform, false);
            RectTransform bodyRect = body.GetComponent<RectTransform>();
            bodyRect.anchorMin = bodyRect.anchorMax = bodyRect.pivot = new Vector2(0f, 1f);
            bodyRect.anchoredPosition = new Vector2(0f, -44f);
            bodyRect.sizeDelta = new Vector2(510f, 226f);
            detail = Text(body.transform, "Detail", new Vector2(16f, -4f), new Vector2(478f, 56f), 18);
            count = Text(body.transform, "Count", new Vector2(171f, -64f), new Vector2(168f, 30f), 20);
            count.alignment = TextAlignmentOptions.Center;
            status = Text(body.transform, "Status", new Vector2(16f, -148f), new Vector2(478f, 65f), 17);
            previous = MakeButton(body.transform, "Prev", UI.AviationText.T("上一机库"), 16f, 64f, 100f, delegate { index--; Draw(); });
            minus = MakeButton(body.transform, "Minus", "−", 125f, 64f, 38f, delegate { Change(-1); });
            plus = MakeButton(body.transform, "Plus", "+", 347f, 64f, 38f, delegate { Change(1); });
            next = MakeButton(body.transform, "Next", UI.AviationText.T("下一机库"), 394f, 64f, 100f, delegate { index++; Draw(); });
            MakeButton(body.transform, "LaunchAll", UI.AviationText.T("全部列入计划"), 16f, 108f, 230f, delegate {
                if (confirmedAirport) return;
                string reason;
                bool accepted = SelectAll(out reason);
                Draw();
                if (!accepted) status.text = reason;
            });
            MakeButton(body.transform, "Clear", UI.AviationText.T("全部清零"), 254f, 108f, 240f, delegate {
                if (confirmedAirport) return;
                CarrierDeployment.ClearSelection(battle);
                Draw();
            });
            foreach (Transform child in body.transform)
                if (child.gameObject != detail.gameObject) editingControls.Add(child.gameObject);
        }

        private bool SelectAll(out string reason)
        {
            if (confirmedAirport) { reason = UI.AviationText.T("机场出击数量已在出击窗口确认。"); return false; }
            if (!airportStanceSelection)
                return CarrierDeployment.SelectAll(battle, GameControl.control.activePlayer, out reason);
            CarrierDeployment.ClearSelection(battle);
            int room = CarrierDeployment.WaveBudget(battle, GameControl.control.activePlayer);
            reason = null;
            foreach (CarrierDeploymentOffer offer in offers)
            {
                int quantity = Math.Min(room, offer.AvailableCount);
                if (quantity <= 0) break;
                if (!CarrierDeployment.Select(battle, GameControl.control.activePlayer, offer,
                    offer.HangarSlot, quantity, out reason)) return false;
                room -= quantity;
            }
            return true;
        }

        private TMP_Text Text(Transform parent, string name, Vector2 position, Vector2 size, float fontSize)
        {
            GameObject host = new GameObject(name, typeof(RectTransform), typeof(TextMeshProUGUI));
            host.transform.SetParent(parent, false);
            TextMeshProUGUI label = host.GetComponent<TextMeshProUGUI>(); UI.AviationText.TrackFont(label);
            label.font = controller.precombatHeader.font;
            label.fontSize = fontSize;
            label.color = Color.white;
            label.raycastTarget = false;
            label.textWrappingMode = TextWrappingModes.Normal;
            RectTransform rect = label.rectTransform;
            rect.anchorMin = new Vector2(0f, 1f);
            rect.anchorMax = new Vector2(0f, 1f);
            rect.pivot = new Vector2(0f, 1f);
            rect.anchoredPosition = position;
            rect.sizeDelta = size;
            return label;
        }

        private Button MakeButton(Transform parent, string name, string caption, float x, float y, float width, UnityAction action)
        {
            GameObject host = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(Button));
            host.transform.SetParent(parent, false);
            RectTransform rect = host.GetComponent<RectTransform>();
            rect.anchorMin = new Vector2(0f, 1f);
            rect.anchorMax = new Vector2(0f, 1f);
            rect.pivot = new Vector2(0f, 1f);
            rect.anchoredPosition = new Vector2(x, -y);
            rect.sizeDelta = new Vector2(width, 30f);
            Image image = host.GetComponent<Image>();
            image.color = new Color(0.17f, 0.28f, 0.33f, 1f);
            Button button = host.GetComponent<Button>();
            button.targetGraphic = image;
            button.onClick.AddListener(action);
            TMP_Text text = Text(host.transform, "Text", Vector2.zero, new Vector2(width, 30f), 17);
            text.alignment = TextAlignmentOptions.Center;
            text.text = caption; UI.AviationText.Bind(text, caption);
            return button;
        }

        private void Draw()
        {
            body.SetActive(!collapsed);
            panel.GetComponent<RectTransform>().sizeDelta = new Vector2(510f, collapsed ? 44f : confirmedAirport ? 112f : 270f);
            toggleCaption.text = collapsed ? UI.AviationText.T("展开") : UI.AviationText.T("收起");
            foreach (GameObject control in editingControls) control.SetActive(!confirmedAirport);
            if (confirmedAirport)
            {
                title.text = confirmedCount > 0 ? UI.AviationText.T("机场出击 · 已确认 ") + confirmedCount + UI.AviationText.T(" 架") : UI.AviationText.T("仅使用国家空天战机");
                detail.text = (confirmedCount > 0 ? UI.AviationText.T("所选机场飞机已准备出击。\n") : UI.AviationText.T("本次使用国家空天战机。\n")) +
                    (airportStanceSelection ? UI.AviationText.T("选择交战方式，或取消本次出击。") : UI.AviationText.T("选择手动指挥或自动结算，所选飞机均会参战。"));
                if (airportStanceSelection) AirportChoiceStanceButtons.Refresh(controller);
                return;
            }
            if (offers.Count == 0) return;
            index = Mathf.Clamp(index, 0, offers.Count - 1);
            CarrierDeploymentOffer offer = offers[index];
            int selected = CarrierDeployment.SelectedCount(battle, offer, offer.HangarSlot);
            int total = offers.Sum(o => CarrierDeployment.SelectedCount(battle, o, o.HangarSlot));
            title.text = collapsed ? (airportStanceSelection ? UI.AviationText.T("机场出击 · ") : UI.AviationText.T("舰载机计划 · ")) + total + UI.AviationText.T(" 架")
                : (airportStanceSelection ? UI.AviationText.T("机场出击选择 · ") : UI.AviationText.T("舰载机待发计划 · ")) + (index + 1) + "/" + offers.Count;
            detail.text = offer.DisplayName + " · " + UI.AviationText.Fighter(offer.Tier) + "\n" + offer.DesignDisplayName;
            count.text = selected + " / " + offer.AvailableCount + UI.AviationText.T(" 架");
            string message = CarrierDeployment.Message(battle);
            status.text = airportStanceSelection ? UI.AviationText.T("已选 ") + total +
                UI.AviationText.T(" 架。用＋／−调整数量，再选择交战方式。取消出击不会损失飞机。读取战前自动存档后须重新选择。") : message.Length == 0
                ? UI.AviationText.T("选择本场出击数量。母舰飞机在战斗中手动放飞；机场飞机随编队或增援入场。自动结算包含所有已选飞机。")
                : message;
            previous.interactable = index > 0;
            next.interactable = index + 1 < offers.Count;
            minus.interactable = selected > 0;
            plus.interactable = selected < offer.AvailableCount;
            if (airportStanceSelection) AirportChoiceStanceButtons.Refresh(controller);
        }

        private void Change(int delta)
        {
            if (confirmedAirport) return;
            CarrierDeploymentOffer offer = offers[index];
            string reason;
            bool accepted = CarrierDeployment.Select(battle, GameControl.control.activePlayer,
                offer, offer.HangarSlot,
                CarrierDeployment.SelectedCount(battle, offer, offer.HangarSlot) + delta, out reason);
            Draw();
            if (!accepted) status.text = reason;
        }

        private void Update()
        {
            if (panel == null || !panel.activeSelf) return;
            if (!Main.Active || controller == null || controller.combat != battle ||
                !(airportStanceSelection ? controller.stanceSelectionObject.activeInHierarchy :
                    controller.resolutionSelectionObject.activeInHierarchy) || (CarrierDeployment.IsLocked(battle) && !confirmedAirport))
                panel.SetActive(false);
        }
        private void OnDestroy()
        {
            if (panel != null) UnityEngine.Object.Destroy(panel);
        }
    }

    [HarmonyPatch(typeof(PrecombatController), "OpenResolutionUI")]
    internal static class ShowCarrierDeploymentPanelPatch
    {
        private static void Postfix(PrecombatController __instance)
        {
            if (!Main.Active) return;
            try
            {
                CarrierDeploymentPanel panel = __instance.GetComponent<CarrierDeploymentPanel>();
                if (panel == null) panel = __instance.gameObject.AddComponent<CarrierDeploymentPanel>();
                panel.Refresh(__instance);
            }
            catch (Exception error)
            {
                CarrierDeployment.ClearSelection(__instance.combat);
                CarrierDeploymentPanel panel = __instance.GetComponent<CarrierDeploymentPanel>();
                if (panel != null) panel.Hide();
                Main.Log("[Deployment] Precombat aircraft selector unavailable; selection stays empty: " + error);
            }
        }
    }

    [HarmonyPatch(typeof(PrecombatController), "OpenStanceUI")]
    internal static class AirportChoiceBeforeStanceUi
    {
        private static void Prefix(PrecombatController __instance)
        { if (Main.Active) AirportSortieSelection.ApplyToCombat(__instance.combat); }
        private static void Postfix(PrecombatController __instance)
        {
            AirportChoiceStanceButtons.Refresh(__instance);
            if (!Main.Active || !CarrierDeploymentPanel.CanChooseBeforeStance(__instance.combat)) return;
            try
            {
                CarrierDeploymentPanel panel = __instance.GetComponent<CarrierDeploymentPanel>();
                if (panel == null) panel = __instance.gameObject.AddComponent<CarrierDeploymentPanel>();
                panel.Refresh(__instance);
            }
            catch (Exception error) { Main.Log("[Airport sortie] Precombat selection UI failed; cancellation remains available: " + error); }
        }
    }

    [HarmonyPatch(typeof(PrecombatController), "UpdateSTOFighterTotals")]
    internal static class AirportChoiceStanceButtons
    {
        internal static void Refresh(PrecombatController controller)
        {
            // Native totals disable attack/accept when the national STO plan is
            // empty. A player-confirmed airport wave is an independent source.
            TISpaceCombatState battle = controller.combat;
            TIFactionState player = GameControl.control.activePlayer;
            if (!Main.Active || battle == null) return;
            bool airportPlan = CarrierDeployment.HasStationPlan(battle, player);
            bool emptyAttacker = battle.attacker != null && battle.attacker.faction == player &&
                battle.attacker.dummyFleet && battle.attacker.ships.Count == 0;
            if (emptyAttacker) controller.cancelAttackButton.gameObject.SetActive(true);
            if (!airportPlan && !emptyAttacker) return;
            List<CombatStance> stances;
            if (!battle.allowedStances.TryGetValue(player, out stances)) return;
            bool nationalPlan = battle.STOFighterEligibleCombat(player) && controller.STOFighterPlan != null &&
                controller.STOFighterPlan.Values.Any(p => p.count > 0);
            bool forceReady = airportPlan || nationalPlan || !emptyAttacker;
            controller.engageButton.interactable = forceReady && stances.Contains(CombatStance.Pursue);
            controller.acceptButton.interactable = forceReady && stances.Contains(CombatStance.Defend);
        }
        private static void Postfix(PrecombatController __instance) { Refresh(__instance); }
    }

    [HarmonyPatch(typeof(PrecombatController), "CancelAttackButton")]
    internal static class AirportCancelReturnsToOrigin
    {
        private static void Prefix(PrecombatController __instance, out TINaturalSpaceObjectState __state)
        {
            __state = null;
            TISpaceCombatState battle = __instance.combat;
            if (Main.Active && battle != null && battle.attacker != null && battle.attacker.dummyFleet &&
                battle.attacker.faction == GameControl.control.activePlayer && battle.ref_orbit != null)
                __state = battle.ref_orbit.barycenter;
        }
        private static void Postfix(TINaturalSpaceObjectState __state)
        {
            // Native national STO always returns to Earth; non-Earth airports
            // should return to the actual body's panel after cancellation.
            if (__state != null && !__state.isEarth)
                TIUtilities.GotoGameState(__state, moveCamera: false, launchUI: true,
                    triggerGlobalSelectionEvent: true, zoomCamera: false, selectSpaceObject: true);
        }
    }

    [HarmonyPatch(typeof(TISpaceCombatState), "CancelCombat")]
    internal static class ForgetCancelledAirportChoice
    {
        private static void Postfix(TISpaceCombatState __instance) { AirportSortieSelection.Forget(__instance); }
    }

    [HarmonyPatch(typeof(TISpaceCombatState), "EndCombatForStrategyGame")]
    internal static class ForgetCompletedAirportChoice
    {
        private static void Postfix(TISpaceCombatState __instance) { AirportSortieSelection.Forget(__instance); }
    }
}
