using System;
using System.Collections.Generic;
using System.Linq;
using CarrierOperations.Core;
using CarrierOperations.Runtime.Inventory;
using CarrierOperations.Runtime.Persistence;
using CarrierOperations.Runtime.Stations;
using PavonisInteractive.TerraInvicta;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace CarrierOperations.Runtime.Deployment
{
    // Selection is attached to the exact initiating fleet, not a global next-
    // battle flag. Merely opening/cancelling the UI never reserves aircraft.
    internal static class AirportSortieSelection
    {
        private static TIFactionState contextFaction;
        private static TINaturalSpaceObjectState contextBody;
        private static readonly Dictionary<TISpaceFleetState, List<CarrierLaunchSelection>> pending =
            new Dictionary<TISpaceFleetState, List<CarrierLaunchSelection>>();
        // In-memory acknowledgement for this exact encounter. It must not be
        // inferred from an empty dummy fleet after loading CombatAutosave.
        private static readonly Dictionary<TISpaceCombatState, List<CarrierLaunchSelection>> confirmed =
            new Dictionary<TISpaceCombatState, List<CarrierLaunchSelection>>();
        private static AirportSortieSelectionPanel panel;

        internal static void SetBody(TIFactionState faction, TINaturalSpaceObjectState body)
        {
            if (faction != GameControl.control.activePlayer) return;
            contextFaction = faction; contextBody = body;
        }
        internal static TINaturalSpaceObjectState BodyFor(TIFactionState faction)
        { return faction != null && faction == contextFaction && faction == GameControl.control.activePlayer ? contextBody : null; }

        internal static bool NationalAvailable(TIFactionState faction, TIGameState target)
        {
            return faction != null && target != null && target.ref_orbit != null &&
                AirportSortieScope.NationalTargets(faction, target.ref_orbit.barycenter).Contains(target);
        }

        internal static List<CarrierDeploymentOffer> Offers(TIFactionState faction, TIGameState target)
        {
            List<CarrierDeploymentOffer> result = new List<CarrierDeploymentOffer>();
            if (target == null || target.ref_orbit == null) return result;
            foreach (TIHabModuleState module in AirportSortieScope.InRangeModules(target.ref_orbit, faction).Where(AirportSortieScope.Ready))
            {
                CarrierComplement owner = CarrierInventory.PeekComplement(module.ID.ToString());
                foreach (HangarComplement hangar in owner.hangars.Where(h => StationHangars.Operational(module, h)))
                {
                    StoredAircraft first = hangar.aircraft.FirstOrDefault(a => a.Ready);
                    if (first == null) continue;
                    result.Add(new CarrierDeploymentOffer { StationModule = module, OwnerFaction = faction,
                        HangarSlot = hangar.slot, Tier = hangar.tier,
                        AvailableCount = hangar.aircraft.Count(a => a.Ready && a.installed.nativeDesignId == first.installed.nativeDesignId),
                        DesignDisplayName = CarrierInventory.ResolveAircraft(first.installed, faction).fullClassName });
                }
            }
            return result;
        }

        internal static int Budget(TIFactionState faction, TIGameState target)
        {
            // Same shared allowance as deployment. Include enemy carriers that
            // native precombat may merge from this orbit, not just the target.
            TIFactionState other = target.ref_faction;
            int enemy = Offers(other, target).Sum(o => o.AvailableCount);
            if (target.ref_orbit != null && other != null)
                foreach (TISpaceFleetState fleet in target.ref_orbit.fleetsInOrbit.Where(f => f.faction == other))
                    foreach (TISpaceShipState ship in fleet.ships)
                    {
                        CarrierComplement stock = CarrierInventory.PeekComplement(ship.ID.ToString());
                        if (stock != null) enemy += stock.hangars.Sum(h => h.aircraft.Count(a => a.Ready));
                    }
            return AirportCombatRules.WaveAllowance(Main.Settings.AircraftCombatLimit, enemy);
        }

        internal static void Open(TIGameState actor, TIGameState target)
        {
            try
            {
                TIFactionState faction = actor == null ? null : actor.ref_faction;
                TINaturalSpaceObjectState body = BodyFor(faction);
                if (faction == null || body == null || target == null || target.ref_orbit == null || target.ref_orbit.barycenter != body)
                    throw new InvalidOperationException(UI.AviationText.T("出击目标不属于所选天体，请重新选择目标。"));
                if (!AirportSortieScope.Targets(faction, body).Contains(target) && !NationalAvailable(faction, target))
                    throw new InvalidOperationException(UI.AviationText.T("目标或机场状态已变化，请重新选择目标。"));
                OperationCanvasController native = UnityEngine.Object.FindObjectOfType<OperationCanvasController>();
                if (native == null) throw new InvalidOperationException(UI.AviationText.T("未找到出击选择界面，未发射任何飞机。"));
                if (panel != null) UnityEngine.Object.Destroy(panel.gameObject);
                GameObject host = new GameObject("CO_AirportSortieSelection", typeof(RectTransform), typeof(Canvas),
                    typeof(CanvasScaler), typeof(GraphicRaycaster), typeof(AirportSortieSelectionPanel));
                panel = host.GetComponent<AirportSortieSelectionPanel>();
                panel.Open(native, faction, body, target);
            }
            catch (Exception error) { Main.Log("[Airport sortie] Selection failed; no aircraft launched: " + error); }
        }

        internal static void Launch(TIFactionState faction, TINaturalSpaceObjectState body, TIGameState target,
            List<CarrierLaunchSelection> plan, bool nationalOnly)
        {
            if (!Main.Active || !CarrierSaveIntegration.IsCampaignReady || (faction != GameControl.control.activePlayer && !Strategy.AviationStrategyAI.Enabled(faction)) ||
                !TIGameState.Valid(target) || target.ref_orbit == null || target.ref_orbit.barycenter != body ||
                GameStateManager.IterateByClass<TISpaceCombatState>().Any(c => !c.archived))
                throw new InvalidOperationException(UI.AviationText.T("目标或战斗状态已变化，请取消后重新选择。"));
            if (nationalOnly)
            {
                if (!NationalAvailable(faction, target)) throw new InvalidOperationException(UI.AviationText.T("国家空天战机目前不能出击。"));
            }
            else
            {
                if (!AirportSortieScope.Targets(faction, body).Contains(target) || plan == null || plan.Count == 0 ||
                    plan.Sum(p => p.Count) > Budget(faction, target)) throw new InvalidOperationException(UI.AviationText.T("请选择有效的机场和出击数量。"));
                List<CarrierDeploymentOffer> offers = Offers(faction, target);
                HashSet<string> unique = new HashSet<string>();
                foreach (CarrierLaunchSelection item in plan)
                {
                    CarrierDeploymentOffer offer = offers.FirstOrDefault(o => o.SameHost(item) && o.HangarSlot == item.HangarSlot);
                    if (item.Faction != faction || item.Count <= 0 || offer == null || item.Count > offer.AvailableCount ||
                        !unique.Add(item.HostId + "/" + item.HangarSlot)) throw new InvalidOperationException(UI.AviationText.T("机场库存已变化，请重新选择数量。"));
                }
            }
            TISpaceFleetState fleet = TISpaceFleetState.CreateAtRunTime(faction, new List<TISpaceShipState>(),
                target.ref_orbit, null, null, theft: false, spawnedFighters: true);
            fleet.dummyFleet = true;
            foreach (TIFactionState observer in GameStateManager.AllFactions())
                fleet.ForceDisplayName(observer, body.displayName + (nationalOnly ? UI.AviationText.T(" 国家空天战机出击队") : UI.AviationText.T(" 机场航空出击队")));
            pending[fleet] = nationalOnly ? new List<CarrierLaunchSelection>() : plan;
            Main.Log("[Airport sortie] Confirmed origin " + body.ID + " target " + target.ID + " orbit " + target.ref_orbit.ID +
                "; " + (nationalOnly ? "national only" : String.Join(", ", plan.Select(p => p.HostId + "/" + p.HangarSlot + ":" + p.Count).ToArray())));
            try
            {
                if (!fleet.InitiateCombat(target.ref_fleet, target.ref_hab, allowDummyFleetToStart: true))
                    throw new InvalidOperationException(UI.AviationText.T("无法开始出击；飞机仍留在原机场。"));
            }
            catch
            {
                pending.Remove(fleet);
                if (TIGameState.Valid(fleet) && fleet.ships.Count == 0 && !fleet.inCombat) fleet.Disband();
                throw;
            }
        }

        internal static void ApplyToCombat(TISpaceCombatState combat)
        {
            List<CarrierLaunchSelection> plan;
            if (combat == null || combat.attacker == null || !pending.TryGetValue(combat.attacker, out plan)) return;
            pending.Remove(combat.attacker);
            CarrierDeployment.ClearSelection(combat);
            if (plan.Count == 0) { confirmed[combat] = plan; return; } // Explicit national-only choice stays empty.
            TIFactionState faction = combat.attacker.faction;
            IList<CarrierDeploymentOffer> offered = CarrierDeployment.GetOffers(combat, faction);
            if (plan.Sum(p => p.Count) > CarrierDeployment.WaveBudget(combat, faction) || plan.Any(p =>
                !offered.Any(o => o.SameHost(p) && o.HangarSlot == p.HangarSlot && o.AvailableCount >= p.Count)))
            {
                if (Strategy.AviationStrategyAI.Enabled(faction)) confirmed[combat] = new List<CarrierLaunchSelection>();
                Main.Log("[Airport sortie] Selected aircraft became unavailable before precombat; empty plan retained, no automatic selection.");
                return;
            }
            foreach (CarrierLaunchSelection item in plan)
            {
                string reason;
                if (!CarrierDeployment.Select(combat, faction, item, item.HangarSlot, item.Count, out reason))
                {
                    CarrierDeployment.ClearSelection(combat);
                    if (Strategy.AviationStrategyAI.Enabled(faction)) confirmed[combat] = new List<CarrierLaunchSelection>();
                    Main.Log("[Airport sortie] Plan rejected: " + reason); return;
                }
            }
            confirmed[combat] = plan;
        }

        internal static bool TryConfirmedCount(TISpaceCombatState combat, out int count)
        {
            count = 0;
            List<CarrierLaunchSelection> plan;
            if (combat == null || !confirmed.TryGetValue(combat, out plan)) return false;
            // A failed validation can clear the plan; allow the recovery chooser
            // in that case rather than displaying a stale confirmed summary.
            bool staged = CarrierDeployment.IsLocked(combat);
            if ((staged && plan.Count > 0 && !CarrierDeployment.HasDeployment(combat)) ||
                (!staged && plan.Any(p => CarrierDeployment.SelectedCount(combat, p, p.HangarSlot) != p.Count)))
            {
                if (combat.attacker != null && Strategy.AviationStrategyAI.Enabled(combat.attacker.faction))
                { CarrierDeployment.ClearSelection(combat); confirmed[combat] = new List<CarrierLaunchSelection>(); return true; }
                confirmed.Remove(combat); return false;
            }
            count = plan.Sum(p => p.Count);
            return true;
        }

        internal static void Forget(TISpaceCombatState combat)
        {
            if (combat == null) return;
            confirmed.Remove(combat);
            if (combat.attacker != null) pending.Remove(combat.attacker);
        }

        internal static void Clear()
        {
            pending.Clear(); confirmed.Clear(); contextFaction = null; contextBody = null;
            if (panel != null) UnityEngine.Object.Destroy(panel.gameObject);
            panel = null;
        }
    }

    public sealed class AirportSortieSelectionPanel : MonoBehaviour
    {
        private TIFactionState faction;
        private TINaturalSpaceObjectState body;
        private TIGameState target;
        private TMP_FontAsset font;
        private GameObject window;
        private TMP_Text detail, amount, summary, notice;
        private Button previous, next, minus, plus, launch;
        private List<CarrierDeploymentOffer> offers;
        private List<TIHabModuleState> modules;
        private readonly Dictionary<TIHabModuleState, int> counts = new Dictionary<TIHabModuleState, int>();
        private int index, limit;

        internal void Open(OperationCanvasController native, TIFactionState owner, TINaturalSpaceObjectState origin, TIGameState enemy)
        {
            faction = owner; body = origin; target = enemy; font = native.operationName.font;
            offers = AirportSortieSelection.Offers(faction, target);
            modules = offers.Select(o => o.StationModule).Distinct().ToList();
            foreach (TIHabModuleState m in modules) counts[m] = 0;
            limit = AirportSortieSelection.Budget(faction, target);
            Canvas canvas = GetComponent<Canvas>(); canvas.renderMode = RenderMode.ScreenSpaceOverlay; canvas.sortingOrder = 30000;
            CanvasScaler scale = GetComponent<CanvasScaler>();
            CanvasScaler original = native.masterOperationCanvas.rootCanvas.GetComponent<CanvasScaler>();
            if (original != null)
            {
                scale.uiScaleMode = original.uiScaleMode; scale.referenceResolution = original.referenceResolution;
                scale.screenMatchMode = original.screenMatchMode; scale.matchWidthOrHeight = original.matchWidthOrHeight;
                scale.scaleFactor = original.scaleFactor;
            }
            else { scale.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize; scale.referenceResolution = new Vector2(1920, 1080); }
            GameObject shade = new GameObject("Modal", typeof(RectTransform), typeof(Image)); shade.transform.SetParent(transform, false);
            RectTransform shadeRect = shade.GetComponent<RectTransform>(); shadeRect.anchorMin = Vector2.zero; shadeRect.anchorMax = Vector2.one;
            shadeRect.offsetMin = shadeRect.offsetMax = Vector2.zero; shade.GetComponent<Image>().color = new Color(0, 0, 0, .5f);
            window = new GameObject("AirportSelection", typeof(RectTransform), typeof(Image)); window.transform.SetParent(transform, false);
            RectTransform rect = window.GetComponent<RectTransform>(); rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(.5f, .5f);
            rect.sizeDelta = new Vector2(680, 480); window.GetComponent<Image>().color = new Color(.035f, .065f, .085f, .99f);
            Label("Header", UI.AviationText.T("选择出击机场与数量 · ") + body.displayName, 22, 16, 636, 34, 24);
            Label("Target", UI.AviationText.T("目标：") + target.displayName + " · " + target.ref_orbit.displayName, 22, 56, 636, 48, 18);
            detail = Label("Facility", "", 22, 113, 636, 57, 21);
            previous = Button("Prev", UI.AviationText.T("上一机场"), 22, 180, 112, delegate { index--; Draw(); });
            minus = Button("Minus", "−", 151, 180, 48, delegate { Change(-1); });
            amount = Label("Count", "", 217, 180, 246, 34, 22); amount.alignment = TextAlignmentOptions.Center;
            plus = Button("Plus", "+", 482, 180, 48, delegate { Change(1); });
            next = Button("Next", UI.AviationText.T("下一机场"), 546, 180, 112, delegate { index++; Draw(); });
            Button("FacilityAll", UI.AviationText.T("本机场全选"), 22, 224, 140, delegate { if (modules.Count > 0) Change(999); });
            Button("Clear", UI.AviationText.T("全部清零"), 176, 224, 140, delegate { foreach (TIHabModuleState m in modules) counts[m] = 0; Draw(); });
            summary = Label("Summary", "", 22, 270, 636, 70, 18);
            notice = Label("Notice", UI.AviationText.T("选择机场并用＋／−调整出击数量，可从多个机场调集飞机。确认后选择交战方式。"), 22, 347, 636, 50, 17);
            Button("Cancel", UI.AviationText.T("取消"), 22, 416, 112, delegate { Destroy(gameObject); });
            Button nativeButton = Button("National", UI.AviationText.T("仅国家空天战机"), 150, 416, 224, delegate { Confirm(true); });
            nativeButton.interactable = AirportSortieSelection.NationalAvailable(faction, target);
            launch = Button("Launch", UI.AviationText.T("确认机场出击"), 414, 416, 244, delegate { Confirm(false); });
            Draw();
        }
        private int Available(TIHabModuleState module) { return offers.Where(o => o.StationModule == module).Sum(o => o.AvailableCount); }
        private void Change(int delta)
        {
            if (modules.Count == 0) return;
            TIHabModuleState m = modules[index];
            int room = limit - counts.Where(p => p.Key != m).Sum(p => p.Value);
            counts[m] = Math.Max(0, Math.Min(Math.Min(room, Available(m)), counts[m] + delta)); Draw();
        }
        private void Draw()
        {
            int total = counts.Values.Sum();
            if (modules.Count > 0)
            {
                index = Math.Max(0, Math.Min(index, modules.Count - 1)); TIHabModuleState m = modules[index];
                detail.text = m.ref_hab.displayName + " / " + m.displayName + "\n" + offers.First(o => o.StationModule == m).DesignDisplayName;
                amount.text = counts[m] + " / " + Available(m) + UI.AviationText.T(" 架");
                minus.interactable = counts[m] > 0; plus.interactable = counts[m] < Available(m) && total < limit;
            }
            else { detail.text = UI.AviationText.T("这个目标的覆盖范围内没有可用机场飞机。"); amount.text = UI.AviationText.T("0 架"); minus.interactable = plus.interactable = false; }
            previous.interactable = index > 0; next.interactable = index + 1 < modules.Count;
            launch.interactable = total > 0;
            summary.text = UI.AviationText.T("合计 ") + total + " / " + limit + UI.AviationText.T(" 架（本场上限）\n") +
                String.Join(UI.AviationText.Choose("；", "; "), modules.Where(m => counts[m] > 0).Select(m => m.ref_hab.displayName + " " + counts[m] + UI.AviationText.T("架")).ToArray());
        }
        private void Confirm(bool nationalOnly)
        {
            try
            {
                List<CarrierLaunchSelection> plan = new List<CarrierLaunchSelection>();
                foreach (TIHabModuleState module in modules)
                {
                    int remaining = counts[module];
                    foreach (CarrierDeploymentOffer offer in offers.Where(o => o.StationModule == module))
                    {
                        int count = Math.Min(remaining, offer.AvailableCount);
                        if (count > 0) plan.Add(new CarrierLaunchSelection { StationModule = module, OwnerFaction = faction,
                            HangarSlot = offer.HangarSlot, Count = count });
                        remaining -= count;
                    }
                }
                AirportSortieSelection.Launch(faction, body, target, plan, nationalOnly);
                Destroy(gameObject);
            }
            catch (Exception error) { notice.text = error.Message; Main.Log("[Airport sortie] Confirmation rejected: " + error); }
        }
        private TMP_Text Label(string name, string caption, float x, float y, float width, float height, float size)
        {
            GameObject go = new GameObject(name, typeof(RectTransform), typeof(TextMeshProUGUI)); go.transform.SetParent(window.transform, false);
            TextMeshProUGUI text = go.GetComponent<TextMeshProUGUI>(); UI.AviationText.TrackFont(text); text.font = font; text.fontSize = size;
            text.text = caption; UI.AviationText.Bind(text, caption); text.color = Color.white; text.raycastTarget = false; text.textWrappingMode = TextWrappingModes.Normal;
            RectTransform r = text.rectTransform; r.anchorMin = r.anchorMax = r.pivot = new Vector2(0, 1);
            r.anchoredPosition = new Vector2(x, -y); r.sizeDelta = new Vector2(width, height); return text;
        }
        private Button Button(string name, string caption, float x, float y, float width, UnityAction action)
        {
            GameObject go = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(Button)); go.transform.SetParent(window.transform, false);
            RectTransform r = go.GetComponent<RectTransform>(); r.anchorMin = r.anchorMax = r.pivot = new Vector2(0, 1);
            r.anchoredPosition = new Vector2(x, -y); r.sizeDelta = new Vector2(width, 36);
            Image image = go.GetComponent<Image>(); image.color = new Color(.17f, .28f, .33f, 1);
            Button button = go.GetComponent<Button>(); button.targetGraphic = image; button.onClick.AddListener(action);
            TMP_Text label = Label(name + "Caption", caption, x, y, width, 36, 19); label.alignment = TextAlignmentOptions.Center;
            return button;
        }
    }
}
