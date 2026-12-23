using System;
using System.Collections.Generic;
using System.Linq;
using CarrierOperations.Runtime.Designer;
using CarrierOperations.Runtime.Inventory;
using CarrierOperations.Runtime.Maintenance;
using CarrierOperations.Runtime.Stations;
using CarrierOperations.Runtime.UI;
using PavonisInteractive.TerraInvicta;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace CarrierOperations.Runtime.Logistics
{
    public sealed class AircraftRefitUi : MonoBehaviour
    {
        private string ownerId;
        private int hangarIndex;
        private TMP_Dropdown designs;
        private List<TISpaceShipTemplate> choices = new List<TISpaceShipTemplate>();
        private string targetDesignId, nativeStatus, estimate = "";
        private long inventoryRevision = -1, designEpoch = -1;
        private int lastDay = -1, designCount = -1, projectCount = -1, activeWork, waitingWork;
        private double estimatedHours = -1;
        private bool emptySquadron;
        private Button quoteButton, reequipButton;
        private readonly HashSet<string> selected = new HashSet<string>();
        private TMP_Text title, body, notice;
        private TMP_Text[] aircraftLabels;
        private Button[] aircraftButtons;
        private AircraftRefitQuote accepted;
        private bool retiring;
        private float next;
        private string language;
        private TIFactionState Faction { get { return GameControl.control.activePlayer; } }
        private static string L(string zh, string en) { return AviationText.Choose(zh, en); }

        internal static void Show(Transform parent, string ownerId)
        {
            // Keep the caller's tested interactive panel. The hab screen's outer
            // canvas can lack a GraphicRaycaster; promoting to it loses clicks.
            if (parent == null) return;
            Transform host = parent;
            AircraftRefitUi old = host.GetComponentInChildren<AircraftRefitUi>(true);
            if (old != null) Destroy(old.gameObject);
            GameObject window = new GameObject("CO_AircraftRefit", typeof(RectTransform), typeof(Image), typeof(AircraftRefitUi));
            window.transform.SetParent(host, false); window.transform.SetAsLastSibling();
            RectTransform rect = window.GetComponent<RectTransform>(); rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(.5f, .5f); rect.sizeDelta = new Vector2(800, 690);
            window.GetComponent<Image>().color = new Color(.035f, .06f, .08f, .99f);
            AircraftRefitUi panel = window.GetComponent<AircraftRefitUi>(); panel.ownerId = ownerId; panel.Build(); panel.SelectHangar(0);
        }
        private TMP_Text Label(string name, Vector2 pos, Vector2 size, float font)
        {
            GameObject obj = new GameObject(name, typeof(RectTransform), typeof(TextMeshProUGUI)); obj.transform.SetParent(transform, false);
            TextMeshProUGUI text = obj.GetComponent<TextMeshProUGUI>(); text.font = Loc.CurrentBodyFont; text.fontSize = font; text.color = Color.white;
            text.raycastTarget = false; text.textWrappingMode = TextWrappingModes.Normal; Place(text.rectTransform, pos, size); AviationText.TrackFont(text); return text;
        }
        private static void Place(RectTransform rect, Vector2 pos, Vector2 size)
        { rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0, 1); rect.anchoredPosition = pos; rect.sizeDelta = size; }
        private Button Button(string name, string caption, Vector2 pos, Vector2 size, UnityAction action)
        {
            GameObject obj = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(Button)); obj.transform.SetParent(transform, false);
            Place(obj.GetComponent<RectTransform>(), pos, size); obj.GetComponent<Image>().color = new Color(.17f, .28f, .33f);
            Button button = obj.GetComponent<Button>(); button.targetGraphic = obj.GetComponent<Image>(); button.onClick.AddListener(action);
            GameObject label = new GameObject("Text", typeof(RectTransform), typeof(TextMeshProUGUI)); label.transform.SetParent(obj.transform, false);
            TMP_Text text = label.GetComponent<TextMeshProUGUI>(); text.font = Loc.CurrentBodyFont; text.fontSize = 17; text.alignment = TextAlignmentOptions.Center; text.raycastTarget = false; text.text = caption; text.textWrappingMode = TextWrappingModes.Normal;
            Place(text.rectTransform, Vector2.zero, size); AviationText.TrackFont(text); return button;
        }
        private void Build()
        {
            language = Loc.CurrentLanguage;
            title = Label("Heading", new Vector2(20, -18), new Vector2(700, 38), 23);
            Button("Close", "×", new Vector2(742, -14), new Vector2(40, 38), delegate { Destroy(gameObject); });
            Button("Previous", L("上一分队", "Previous squadron"), new Vector2(20, -63), new Vector2(170, 35), delegate { SelectHangar(-1); });
            Button("Next", L("下一分队", "Next squadron"), new Vector2(200, -63), new Vector2(170, 35), delegate { SelectHangar(1); });
            Button("All", L("选择本分队", "Select squadron"), new Vector2(390, -63), new Vector2(180, 35), delegate {
                CarrierComplement owner = CarrierInventory.PeekComplement(ownerId); if (owner == null) return;
                foreach (StoredAircraft aircraft in owner.hangars[hangarIndex].aircraft.Where(a => !a.requiresRebuild)) selected.Add(aircraft.aircraftId); accepted = null; retiring = false; Draw(); });
            Button("Clear", L("清除选择", "Clear selection"), new Vector2(590, -63), new Vector2(190, 35), delegate { selected.Clear(); accepted = null; retiring = false; Draw(); });
            aircraftLabels = new TMP_Text[4]; aircraftButtons = new Button[4];
            for (int i = 0; i < 4; i++) { int index = i; aircraftButtons[i] = Button("Aircraft" + i, "", new Vector2(20 + 190 * i, -110), new Vector2(180, 72), delegate { Toggle(index); }); aircraftLabels[i] = aircraftButtons[i].GetComponentInChildren<TMP_Text>(); }
            body = Label("Details", new Vector2(20, -195), new Vector2(760, 222), 18);
            designs = AviationUiWidgets.Dropdown(transform, "TargetDesign", 20, -422, 760, 44, delegate(int index) {
                targetDesignId = index >= 0 && index < choices.Count ? choices[index].dataName : null;
                accepted = null; retiring = false; notice.text = ""; Draw();
            });
            quoteButton = Button("Quote", L("所选飞机改装报价", "Quote selected refits"), new Vector2(20, -482), new Vector2(240, 42), delegate { Run(delegate { accepted = AircraftRefitService.Quote(Faction, ownerId, targetDesignId, 0, selected); retiring = false; }); });
            Button("Retire", L("退役所选飞机", "Retire selected aircraft"), new Vector2(275, -482), new Vector2(240, 42), delegate { accepted = null; retiring = true; notice.text = L("再次按下方确认将拆解所选飞机，并按原版比例回收未损坏部分材料。", "Confirm below to dismantle the selected aircraft and salvage undamaged materials at the vanilla rate."); });
            reequipButton = Button("Reequip", L("空分队更换机型", "Set empty squadron type"), new Vector2(530, -482), new Vector2(250, 42), delegate { Run(delegate {
                CarrierComplement owner = CarrierInventory.PeekComplement(ownerId); AircraftRefitService.ReequipEmptyHangar(Faction, ownerId, owner.hangars[hangarIndex].slot, targetDesignId);
                notice.text = L("空机位标准已更新。请在机场生产窗口付费建造新飞机。", "Empty berths now use the selected standard. Order new aircraft in the airbase production panel."); }); });
            notice = Label("Notice", new Vector2(20, -537), new Vector2(760, 83), 18);
            Button("Confirm", L("确认并支付 / 退役", "Confirm payment / retirement"), new Vector2(20, -630), new Vector2(340, 42), delegate { Run(delegate {
                if (retiring) { AircraftRefitService.Retire(Faction, ownerId, selected); selected.Clear(); retiring = false; }
                else { AircraftRefitService.Start(Faction, accepted); accepted = null; }
                notice.text = L("操作完成。", "Operation completed."); }); });
            Button("CancelWaiting", L("取消本处待开工改装", "Cancel queued refits here"), new Vector2(390, -630), new Vector2(390, 42), delegate { Run(delegate {
                foreach (string id in CarrierInventory.Read(d => d.aircraftRefits.Where(o => o.ownerId == ownerId && o.factionId == Faction.ID.ToString()).Select(o => o.jobId).ToList())) AircraftRefitService.CancelWaiting(Faction, id);
                notice.text = L("未开工订单已退款；已开工飞机继续改装。", "Queued work was refunded; aircraft already in the workshop continue refitting."); }); });
        }
        private void SelectHangar(int delta)
        {
            CarrierComplement owner = CarrierInventory.PeekComplement(ownerId); if (owner == null || owner.hangars.Count == 0) { Destroy(gameObject); return; }
            hangarIndex = (hangarIndex + delta + owner.hangars.Count) % owner.hangars.Count; selected.Clear(); accepted = null; retiring = false;
            targetDesignId = null; inventoryRevision = -1; Draw();
        }
        private void Toggle(int index)
        {
            CarrierComplement owner = CarrierInventory.PeekComplement(ownerId); if (owner == null) return;
            List<StoredAircraft> list = owner.hangars[hangarIndex].aircraft.OrderBy(a => a.flightNumber).ToList(); if (index >= list.Count || list[index].requiresRebuild) return;
            string id = list[index].aircraftId; if (!selected.Add(id)) selected.Remove(id); accepted = null; retiring = false; Draw();
        }
        private void Run(Action action) { try { action(); Draw(); } catch (Exception error) { notice.text = error.Message; } }
        private string HostStatus()
        {
            CarrierComplement owner = CarrierInventory.PeekComplement(ownerId);
            if (owner == null) return "missing";
            if (!String.IsNullOrEmpty(owner.stationModuleId))
            {
                TIHabModuleState module = StationHangars.Resolve(ownerId);
                return module == null ? "missing" : "airport/" + StationHangars.Generation(module) + "/" + StationHangars.Working(module);
            }
            TISpaceShipState ship = AircraftRefitService.Ship(ownerId);
            if (ship == null || ship.fleet == null) return "missing";
            TIHabState hab = ship.fleet.ref_hab;
            return ship.fleet.ID + "/" + ship.fleet.dockedAtHab + "/" + ship.fleet.inTransfer + "/" +
                ship.fleet.inCombatOrWaitingForCombat + "/" + (hab == null ? "none" : hab.ID.ToString()) + "/" +
                (hab == null ? 0 : CarrierService.OperationalFacilities(hab));
        }
        private void Draw()
        { using (AviationPerformance.Measure("AircraftRefitPanel.Draw")) DrawCore(); }
        private void DrawCore()
        {
            CarrierComplement owner = CarrierInventory.PeekComplement(ownerId);
            if (owner == null || owner.factionId != Faction.ID.ToString() || hangarIndex >= owner.hangars.Count) { Destroy(gameObject); return; }
            HangarComplement hangar = owner.hangars[hangarIndex];
            string status = HostStatus();
            bool changed = nativeStatus != status || designEpoch != DesignerEvaluationCache.Epoch || inventoryRevision != CarrierInventory.Revision || lastDay != CarrierService.Today() ||
                designCount != Faction.shipDesigns.Count || projectCount != Faction.completedProjects.Count;
            if (changed)
            {
                nativeStatus = status; designEpoch = DesignerEvaluationCache.Epoch; inventoryRevision = CarrierInventory.Revision; lastDay = CarrierService.Today();
                designCount = Faction.shipDesigns.Count; projectCount = Faction.completedProjects.Count;
                emptySquadron = hangar.aircraft.All(a => a.requiresRebuild);
                bool canChangeType = emptySquadron && !String.IsNullOrEmpty(owner.stationModuleId);
                int maxTier = canChangeType ? StationHangars.Tier(StationHangars.Resolve(ownerId)) + 1 : hangar.tier;
                choices = AircraftBlueprintChoices.Current(Faction, canChangeType ? 1 : hangar.tier, maxTier);
                if (!choices.Any(d => d.dataName == targetDesignId))
                {
                    if (accepted != null) notice.text = L("可用图纸已变化，请重新查看报价。", "Available designs changed. Review a new quote.");
                    targetDesignId = choices.Count == 0 ? null : choices[0].dataName; accepted = null;
                }
                List<string> labels = choices.Select(AircraftBlueprintChoices.Label).ToList();
                if (labels.Count == 0) labels.Add(L("没有可用图纸，请先保存飞机设计", "No available designs. Save an aircraft design first."));
                AviationUiWidgets.Options(designs, labels, Math.Max(0, choices.FindIndex(d => d.dataName == targetDesignId)));
                designs.interactable = choices.Count > 0;
                CarrierInventory.Read(d => {
                    var orders = d.aircraftRefits.Where(o => o.ownerId == ownerId).ToList();
                    activeWork = orders.Sum(o => o.lines.Count(l => l.started)); waitingWork = orders.Sum(o => o.lines.Count(l => !l.started)); return 0;
                });
            }
            double hours = accepted == null ? 0 : accepted.Hours;
            if (changed || estimatedHours != hours)
            { estimate = AircraftRefitService.Estimate(Faction, ownerId, hours); estimatedHours = hours; }
            title.text = L("飞机换装 · ", "Aircraft refit · ") + hangar.callsign + " (" + (hangarIndex + 1) + "/" + owner.hangars.Count + ")";
            List<StoredAircraft> list = hangar.aircraft.OrderBy(a => a.flightNumber).ToList();
            selected.IntersectWith(list.Where(a => !a.requiresRebuild).Select(a => a.aircraftId));
            for (int i = 0; i < 4; i++)
            {
                bool exists = i < list.Count, selectable = exists && !list[i].requiresRebuild;
                AviationUiWidgets.Selection(aircraftButtons[i], exists && selected.Contains(list[i].aircraftId), selectable);
                aircraftLabels[i].text = !exists ? L("空机位", "Empty berth") : hangar.callsign + "-" + list[i].flightNumber + "\n" +
                    (list[i].requiresRebuild ? L("待造", "Unbuilt") : list[i].pending != null ? L("改装中", "Refitting") : list[i].Ready ? L("就绪", "Ready") : L("未就绪", "Unavailable"));
            }
            quoteButton.interactable = targetDesignId != null && selected.Count > 0 && !emptySquadron;
            reequipButton.interactable = targetDesignId != null && emptySquadron && !String.IsNullOrEmpty(owner.stationModuleId);
            string sourceDesigns = String.Join(" / ", list.Where(a => selected.Contains(a.aircraftId)).Select(a => a.installed.nativeDesignId)
                .Distinct().Select(id => Faction.shipDesigns.FirstOrDefault(d => d.dataName == id)).Where(d => d != null).Select(d => d.displayName).ToArray());
            body.text = L("已选：", "Selected: ") + selected.Count + L(" 架 · 施工中：", " · In workshop: ") + activeWork + L(" · 排队：", " · Queued: ") + waitingWork + "\n" +
                (selected.Count > 0 ? L("现装图纸：", "Installed designs: ") + sourceDesigns + "\n" : "") +
                L("同机体可更换合规动力与装备。施工飞机停飞，排队飞机可出击；离港或设施停运时暂停。", "Refit legal equipment and power systems on the same airframe. Work grounds the aircraft and pauses away from its yard; queued aircraft can fly.") + "\n" +
                L("更换机体：先调出或退役整个分队，再选择新图纸并付费建造。未开工改装可退款取消。", "To change airframe, empty the squadron, select a new design and pay to build replacements. Unstarted refits can be cancelled for a refund.") + "\n" + estimate;
            if (accepted != null)
            {
                TISpaceShipTemplate target = Faction.shipDesigns.FirstOrDefault(d => d.dataName == accepted.TargetDesignId);
                notice.text = L("改装为：", "Refit to: ") + AircraftBlueprintChoices.Label(target) + "\n" +
                    accepted.Lines.Count + L(" 架 · 总工时 ", " aircraft · Work ") + accepted.Hours.ToString("0.#") + L(" 小时\n", " hours\n") +
                    String.Join(" · ", accepted.Cost.resourceCosts.Select(v => ResourceName(v.resource) + " " + v.value.ToString("0.##")).ToArray());
            }
        }
        private static string ResourceName(FactionResource resource)
        {
            switch (resource) {
                case FactionResource.Water: return L("水", "Water");
                case FactionResource.Volatiles: return L("挥发物", "Volatiles");
                case FactionResource.Metals: return L("金属", "Metals");
                case FactionResource.NobleMetals: return L("稀有金属", "Noble metals");
                case FactionResource.Fissiles: return L("裂变物质", "Fissiles");
                case FactionResource.Antimatter: return L("反物质", "Antimatter");
                case FactionResource.Exotics: return L("外星物质", "Exotics");
                default: return resource.ToString();
            }
        }
        private void Update()
        {
            if (!Main.Active || GameControl.control == null || GameControl.control.activePlayer == null) { Destroy(gameObject); return; }
            if (language != Loc.CurrentLanguage) { Transform parent = transform.parent; string id = ownerId; Destroy(gameObject); Show(parent, id); return; }
            if (Time.unscaledTime < next) return; next = Time.unscaledTime + .5f;
            if (nativeStatus != HostStatus() || designEpoch != DesignerEvaluationCache.Epoch || inventoryRevision != CarrierInventory.Revision || lastDay != CarrierService.Today() ||
                designCount != Faction.shipDesigns.Count || projectCount != Faction.completedProjects.Count) Draw();
        }
    }
}
