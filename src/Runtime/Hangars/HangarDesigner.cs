using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using PavonisInteractive.TerraInvicta;
using PavonisInteractive.TerraInvicta.UI;
using PavonisInteractive.TerraInvicta.UI.Canvas_Prefabs.FleetsScreen;
using TMPro;
using UnityEngine;

namespace CarrierOperations.Runtime.Hangars
{
    internal static class HangarDesigner
    {
        private static readonly FieldInfo SlotViews = AccessTools.Field(typeof(FleetsScreenController), "shipModuleSlotDictionary");
        private static readonly FieldInfo UtilityCache = AccessTools.Field(typeof(TISpaceShipTemplate), "cachedUtilityModules");
        private static readonly FieldInfo UtilityTemplateCache = AccessTools.Field(typeof(TISpaceShipTemplate), "cachedUtilityModuleTemplates");
        private static readonly MethodInfo FilterModules = AccessTools.Method(typeof(FleetsScreenController), "FilterAvailableShipModules");
        private static readonly MethodInfo PopulateRoles = AccessTools.Method(typeof(FleetsScreenController), "PopulateRoleDropdown");
        private static readonly Dictionary<int, int> Loading = new Dictionary<int, int>();

        internal static List<int> Slots(TISpaceShipTemplate design)
        {
            List<int> result = new List<int>();
            if (design == null || design.hullTemplate == null) return result;
            for (int i = 0; i < design.hullTemplate.shipModuleSlots.Count; i++)
                if (design.hullTemplate.shipModuleSlots[i].moduleSlotType == ShipModuleSlotType.Utility)
                    result.Add(i);
            return result;
        }

        internal static List<HangarLayoutEntry> Entries(TISpaceShipTemplate design)
        {
            List<HangarLayoutEntry> result = new List<HangarLayoutEntry>();
            if (design == null || design.moduleTemplateEntries == null) return result;
            foreach (ModuleDataTemplateEntry entry in design.moduleTemplateEntries)
                result.Add(new HangarLayoutEntry(entry.slot, entry.moduleName));
            return result;
        }

        internal static bool Validate(TISpaceShipTemplate design, out string reason)
        {
            reason = null;
            if (!Inventory.CarrierInventory.HasHangars(design)) return true;
            return HangarPairLayout.Validate(Slots(design), Entries(design), out reason);
        }

        internal static bool CanInstallHangar(TISpaceShipTemplate design)
        {
            return design != null && CarrierHullIdentity.IsCarrier(design.hullTemplate);
        }

        internal static bool IsLoading(FleetsScreenController controller)
        {
            int count;
            return Loading.TryGetValue(controller.GetInstanceID(), out count) && count > 0;
        }

        internal static void BeginLoad(FleetsScreenController controller)
        {
            int key = controller.GetInstanceID();
            int count;
            Loading.TryGetValue(key, out count);
            Loading[key] = count + 1;
        }

        internal static void EndLoad(FleetsScreenController controller)
        {
            int key = controller.GetInstanceID();
            int count;
            if (!Loading.TryGetValue(key, out count)) return;
            if (count <= 1) Loading.Remove(key);
            else Loading[key] = count - 1;
        }

        internal static void Notice(FleetsScreenController controller, string message)
        {
            CarrierOperations.Runtime.Main.Log(message);
            HangarPairNotice panel = controller.GetComponent<HangarPairNotice>();
            if (panel == null) panel = controller.gameObject.AddComponent<HangarPairNotice>();
            panel.Show(controller, message);
        }

        internal static bool Set(FleetsScreenController controller, TIShipPartTemplate module,
            ShipModuleDragDestination destination, bool update)
        {
            if (IsLoading(controller) || module == null || destination == null) return true;
            bool incoming = HangarPairLayout.IsHangar(module.dataName);
            bool replacing = destination.currentPart != null &&
                HangarPairLayout.IsHangar(destination.currentPart.dataName);
            if (!incoming && !replacing) return true;
            if (destination.shipModuleSlotType != ShipModuleSlotType.Utility ||
                !module.allowedSlots.Contains(ShipModuleSlotType.Utility))
            {
                Notice(controller, UI.AviationText.T("机库只能安装到普通设备格中。"));
                return false;
            }
            if (HangarPairLayout.IsService(module.dataName))
            {
                Notice(controller, UI.AviationText.T("此整备舱已停用，不能新装。可将它移除并保留机库，腾出的设备格可安装其他模块。"));
                return false;
            }
            TISpaceShipTemplate design = controller.newShipTemplate;
            if (incoming && !CanInstallHangar(design))
            {
                Notice(controller, UI.AviationText.T("机库只能安装在航母或航空战舰上，请先选择对应船体。旧舰已装备的飞机可继续使用。"));
                return false;
            }
            int slot = design.hullTemplate.slotIndex(design.hullTemplate.GetSlotByCoordinates(destination.SlotCoordinates));
            List<int> slots = Slots(design);
            List<HangarLayoutEntry> entries = Entries(design);
            List<HangarLayoutEntry> changed;
            string reason;
            bool allowed = incoming
                ? HangarPairLayout.TryInstall(slots, entries, slot, module.dataName, out changed, out reason)
                : HangarPairLayout.TryRemove(slots, entries, slot, out changed, out reason);
            if (!allowed)
            {
                Notice(controller, reason);
                return false;
            }
            if (!design.ValidPartForDesign(module))
            {
                Notice(controller, UI.AviationText.T("该模块不适用于当前船体或设计。"));
                return false;
            }
            if (!incoming) changed.Add(new HangarLayoutEntry(slot, module.dataName));
            if (!HangarPairLayout.Validate(slots, changed, out reason))
            {
                Notice(controller, reason);
                return false;
            }
            Commit(controller, changed, slot, HangarPairLayout.LegacyServiceSlot(slots, entries, slot), update);
            if (incoming) Notice(controller,
                UI.AviationText.T("机库已加入设计：占1个设备格，容纳4架同级飞机。保存舰船设计前，请先保存对应等级的舰载机标准设计。"));
            return false;
        }

        internal static bool Remove(FleetsScreenController controller, Vector2Int coordinates,
            bool updateRole, bool suppressUpdate)
        {
            if (IsLoading(controller) || controller.newShipTemplate == null) return true;
            TISpaceShipTemplate design = controller.newShipTemplate;
            int slot = design.hullTemplate.slotIndex(design.hullTemplate.GetSlotByCoordinates(coordinates));
            List<HangarLayoutEntry> entries = Entries(design);
            HangarLayoutEntry target = HangarPairLayout.Find(entries, slot);
            if (target == null || !HangarPairLayout.IsHangar(target.Module)) return true;
            List<int> slots = Slots(design);
            List<HangarLayoutEntry> changed;
            string reason;
            if (HangarPairLayout.TryRemove(slots, entries, slot, out changed, out reason))
                Commit(controller, changed, slot, HangarPairLayout.LegacyServiceSlot(slots, entries, slot), updateRole);
            else Notice(controller, reason);
            return false;
        }

        private static void Commit(FleetsScreenController controller, List<HangarLayoutEntry> planned,
            int first, int second, bool updateRole)
        {
            TISpaceShipTemplate design = controller.newShipTemplate;
            Dictionary<Vector2Int, ShipModuleDragDestination> views =
                (Dictionary<Vector2Int, ShipModuleDragDestination>)SlotViews.GetValue(controller);
            List<int> affected = new List<int> { first };
            if (second >= 0) affected.Add(second);
            foreach (int slot in affected)
                if (!views.ContainsKey(design.hullTemplate.shipModuleSlots[slot].slotPosition))
                    throw new InvalidOperationException("A hangar UI slot is missing.");

            List<ModuleDataTemplateEntry> next = new List<ModuleDataTemplateEntry>();
            foreach (HangarLayoutEntry item in planned)
            {
                if (!HangarPairLayout.IsEmpty(item.Module) &&
                    TemplateManager.Find<TIShipModuleTemplate>(item.Module, true) == null)
                    throw new InvalidOperationException("Missing hangar module template: " + item.Module);
                next.Add(new ModuleDataTemplateEntry { slot = item.Slot, moduleName = item.Module });
            }
            List<ModuleDataTemplateEntry> previous = design.moduleTemplateEntries;
            bool wasChanged = controller.changesMadeToExistingClass;
            ShipRole previousRole = design.role;
            int previousNose = design.noseArmorValue;
            int previousLateral = design.lateralArmorValue;
            int previousTail = design.tailArmorValue;
            try
            {
                // One list replacement; legacy placeholder cleanup is atomic.
                design.moduleTemplateEntries = next;
                InvalidateUtilities(design);
                RefreshSlots(controller, views, affected);
                controller.changesMadeToExistingClass = true;
                RefreshStats(controller, updateRole);
            }
            catch
            {
                design.moduleTemplateEntries = previous;
                design.role = previousRole;
                design.noseArmor.armorValue = previousNose;
                design.lateralArmor.armorValue = previousLateral;
                design.tailArmor.armorValue = previousTail;
                controller.changesMadeToExistingClass = wasChanged;
                InvalidateUtilities(design);
                try { RefreshSlots(controller, views, affected); RefreshStats(controller, updateRole); }
                catch (Exception error) { CarrierOperations.Runtime.Main.Log("Hangar UI rollback refresh: " + error.Message); }
                // Refresh callbacks may change these fields; the saved blueprint wins.
                design.role = previousRole;
                design.noseArmor.armorValue = previousNose;
                design.lateralArmor.armorValue = previousLateral;
                design.tailArmor.armorValue = previousTail;
                controller.changesMadeToExistingClass = wasChanged;
                throw;
            }
        }

        private static void InvalidateUtilities(TISpaceShipTemplate design)
        {
            UtilityCache.SetValue(design, null);
            UtilityTemplateCache.SetValue(design, null);
        }

        private static void RefreshSlots(FleetsScreenController controller,
            Dictionary<Vector2Int, ShipModuleDragDestination> views, List<int> affected)
        {
            TISpaceShipTemplate design = controller.newShipTemplate;
            List<HangarLayoutEntry> entries = Entries(design);
            foreach (int slot in affected)
            {
                ShipModuleDragDestination view = views[design.hullTemplate.shipModuleSlots[slot].slotPosition];
                HangarLayoutEntry item = HangarPairLayout.Find(entries, slot);
                if (item == null)
                {
                    view.SetEmpty();
                    continue;
                }
                TIShipPartTemplate part = TemplateManager.Find<TIShipModuleTemplate>(item.Module, true);
                view.currentPart = part;
                view.SetFilled();
                if (!String.IsNullOrEmpty(part.iconResource)) view.SetImage(part.iconResource, Mount.Standard);
                string tooltip = part.displayName;
                if (HangarPairLayout.IsHangar(item.Module)) tooltip += ModuleHint(item.Module);
                string text = tooltip;
                view.tooltip.SetDelegate("BodyText", delegate { return text; });
            }
            foreach (ShipModuleDragDestination view in views.Values)
                if (view.IsArmor && view.hasSpinner) view.UpdateSpinnerValue(-1);
        }

        private static void RefreshStats(FleetsScreenController controller, bool updateRole)
        {
            TISpaceShipTemplate design = controller.newShipTemplate;
            design.spaceResourceConstructionCost(true, null);
            design.dryMass_tons(true);
            design.HeatCapacity_GJ(true);
            design.BatteryCapacity_GJ(true);
            controller.UpdateModuleDataPanel(false, null, true, ShipModuleSlotType.None);
            controller.UpdateShipDesignDataPanelAndImage(false, false, true);
            if (updateRole) PopulateRoles.Invoke(controller, new object[] { design.role });
            FilterModules.Invoke(controller, null);
            controller.designerSaveDesignButton.interactable = controller.CanSaveCurrentDesign;
            controller.UpdateTransferInfo();
        }

        internal static void HideServices(List<ShipModuleListItem> list)
        {
            if (list == null) return;
            foreach (ShipModuleListItem item in list)
            {
                if (item == null) continue;
                TIShipPartTemplate template = item.GetModuleTemplate();
                if (template == null || !HangarPairLayout.IsService(template.dataName)) continue;
                item.draggable = false;
                if (item.addModuleButton != null) item.addModuleButton.interactable = false;
                item.gameObject.SetActive(false);
            }
        }

        internal static void HighlightPairs(FleetsScreenController controller,
            Dictionary<Vector2Int, ShipModuleDragDestination> views)
        {
            TIShipPartTemplate part = controller.selectedShipPart;
            TISpaceShipTemplate design = controller.newShipTemplate;
            List<int> slots = Slots(design);
            List<HangarLayoutEntry> entries = Entries(design);
            bool choosingHangar = part != null && HangarPairLayout.IsHangar(part.dataName) &&
                !HangarPairLayout.IsService(part.dataName);
            foreach (int slot in slots)
            {
                ShipModuleDragDestination view = views[design.hullTemplate.shipModuleSlots[slot].slotPosition];
                if (!choosingHangar)
                {
                    string current = view.currentPart == null ? Loc.T("UI.Fleets.Utility") : view.currentPart.displayName;
                    if (view.currentPart != null && HangarPairLayout.IsHangar(view.currentPart.dataName))
                        current += ModuleHint(view.currentPart.dataName);
                    view.tooltip.SetDelegate("BodyText", delegate { return current; });
                    continue;
                }
                string reason;
                bool valid = HangarPairLayout.CanInstall(slots, entries, slot, part.dataName, out reason);
                if (!CanInstallHangar(design)) { valid = false; reason = UI.AviationText.T("机库只能安装在航母或航空战舰上。"); }
                // Native HighlightLegalPartDestinations owns all slot images.
                // Only add hangar-specific explanatory text here.
                string text = valid ? UI.AviationText.T("单格机库：占用一个普通设备格，容纳4架同级飞机。") : reason;
                view.tooltip.SetDelegate("BodyText", delegate { return text; });
            }
        }

        internal static void RefreshPairTooltips(FleetsScreenController controller)
        {
            Dictionary<Vector2Int, ShipModuleDragDestination> views =
                (Dictionary<Vector2Int, ShipModuleDragDestination>)SlotViews.GetValue(controller);
            HighlightPairs(controller, views);
        }

        private static string ModuleHint(string module)
        {
            return HangarPairLayout.IsService(module)
                ? UI.AviationText.T("\n此整备舱已停用。可单独移除并保留机库，腾出的设备格可安装其他模块。")
                : UI.AviationText.T("\n单格机库，可容纳4架同级飞机。");
        }

        internal static ShipModuleDragDestination BestDestination(FleetsScreenController controller,
            TIShipPartTemplate module, Dictionary<Vector2Int, ShipModuleDragDestination> views)
        {
            TISpaceShipTemplate design = controller.newShipTemplate;
            if (design == null || !CanInstallHangar(design) || !design.ValidPartForDesign(module)) return null;
            List<int> slots = Slots(design);
            List<HangarLayoutEntry> entries = Entries(design);
            ShipModuleDragDestination occupied = null;
            foreach (int slot in slots)
            {
                string reason;
                if (!HangarPairLayout.CanInstall(slots, entries, slot, module.dataName, out reason)) continue;
                ShipModuleDragDestination view;
                if (!views.TryGetValue(design.hullTemplate.shipModuleSlots[slot].slotPosition, out view) ||
                    view.blocked) continue;
                if (view.empty) return view;
                if (occupied == null) occupied = view;
            }
            return occupied;
        }
    }

    public sealed class HangarPairNotice : MonoBehaviour
    {
        private TextMeshProUGUI label;
        private float until;
        public void Show(FleetsScreenController controller, string message)
        {
            if (controller.ShipDesignerCanvas == null) return;
            if (label == null)
            {
                GameObject host = new GameObject("CO_HangarPairNotice", typeof(RectTransform));
                host.transform.SetParent(controller.ShipDesignerCanvas.transform, false);
                label = host.AddComponent<TextMeshProUGUI>();
                if (controller.designerSaveDesignButtonText != null)
                    label.font = controller.designerSaveDesignButtonText.font;
                label.fontSize = 18;
                label.alignment = TextAlignmentOptions.Center;
                label.textWrappingMode = TextWrappingModes.Normal;
                label.raycastTarget = false;
                label.color = new Color(0.65f, 0.95f, 1f, 1f);
                RectTransform rect = label.rectTransform;
                rect.anchorMin = new Vector2(0.5f, 0f);
                rect.anchorMax = new Vector2(0.5f, 0f);
                rect.pivot = new Vector2(0.5f, 0f);
                rect.sizeDelta = new Vector2(900f, 64f);
                rect.anchoredPosition = new Vector2(0f, 18f);
            }
            label.text = message;
            label.gameObject.SetActive(true);
            until = Time.unscaledTime + 12f;
        }
        private void Update()
        {
            if (label != null && label.gameObject.activeSelf && Time.unscaledTime >= until)
                label.gameObject.SetActive(false);
        }
        private void OnDestroy()
        {
            if (label != null) UnityEngine.Object.Destroy(label.gameObject);
        }
    }
}
