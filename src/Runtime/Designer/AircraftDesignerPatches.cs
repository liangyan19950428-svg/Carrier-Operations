using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using HarmonyLib;
using PavonisInteractive.TerraInvicta;
using PavonisInteractive.TerraInvicta.Actions;
using PavonisInteractive.TerraInvicta.UI;
using PavonisInteractive.TerraInvicta.UI.Canvas_Prefabs.FleetsScreen;

namespace CarrierOperations.Runtime.Designer
{
    internal static class AircraftDesignerUi
    {
        internal static readonly MethodInfo PopulateRoles = AccessTools.Method(typeof(FleetsScreenController), "PopulateRoleDropdown");
        private static readonly FieldInfo Refitting = AccessTools.Field(typeof(FleetsScreenController), "refitting");
        private static readonly FieldInfo ShipDesignInProgress = AccessTools.Field(typeof(FleetsScreenController), "shipDesignInProgress");
        private static readonly FieldInfo IconItems = AccessTools.Field(typeof(FleetsScreenController), "shipModuleListItems");
        private static readonly FieldInfo RowItems = AccessTools.Field(typeof(FleetsScreenController), "shipModuleListItemsB");
        private static readonly MethodInfo RefreshColumns = AccessTools.Method(typeof(FleetsScreenController), "RefreshModuleTableWidths");
        private static readonly ConditionalWeakTable<FleetsScreenController, Status> Notices =
            new ConditionalWeakTable<FleetsScreenController, Status>();
        [ThreadStatic] internal static bool LoadingAircraft;
        private sealed class Status
        {
            internal string DraftId;
            internal string Message;
            internal bool Error;
            internal string Heading;
        }

        internal static void Notice(FleetsScreenController controller, string message, bool error, string heading = null)
        {
            Status status = Notices.GetValue(controller, delegate(FleetsScreenController ignored) { return new Status(); });
            status.DraftId = controller.newShipTemplate == null ? null : controller.newShipTemplate.dataName;
            status.Message = message;
            status.Error = error;
            status.Heading = heading;
            UpdateLabels(controller);
        }

        internal static string Text(string chinese, string english)
        {
            return UI.AviationText.Choose(chinese, english);
        }

        // 1.0.65 added autoDesign. Use the saved design's appearance when editing.
        // Resolve once, without a binary dependency on either game's overload.
        private static readonly Action<FleetsScreenController, TISpaceShipTemplate> LoadTemplate = BindTemplateLoader();

        private static Action<FleetsScreenController, TISpaceShipTemplate> BindTemplateLoader()
        {
            Type screen = typeof(FleetsScreenController);
            MethodInfo load = screen.GetMethod("LoadShipTemplateIntoUI", new[] { typeof(TISpaceShipTemplate), typeof(bool) });
            if (load != null && !load.IsStatic && load.ReturnType == typeof(void) && load.GetParameters()[1].Name == "autoDesign")
            {
                var current = (Action<FleetsScreenController, TISpaceShipTemplate, bool>)Delegate.CreateDelegate(
                    typeof(Action<FleetsScreenController, TISpaceShipTemplate, bool>), load);
                return (controller, design) => current(controller, design, false);
            }
            load = screen.GetMethod("LoadShipTemplateIntoUI", new[] { typeof(TISpaceShipTemplate) });
            if (load == null || load.IsStatic || load.ReturnType != typeof(void)) return null;
            return (Action<FleetsScreenController, TISpaceShipTemplate>)Delegate.CreateDelegate(
                typeof(Action<FleetsScreenController, TISpaceShipTemplate>), load);
        }

        internal static bool OpenForEditing(FleetsScreenController controller, TISpaceShipTemplate source)
        {
            if (LoadingAircraft) return false;
            if (LoadTemplate == null)
            {
                Notice(controller, Text("当前游戏版本不支持载入此设计。当前草稿未更改。",
                    "This game version cannot load the design. Your draft has not changed."),
                    true, Text("无法打开舰载机设计", "Aircraft design unavailable"));
                return false;
            }
            // Guard before ResetDesigner replaces the current draft. Native loading
            // dereferences raw slot/armor data while installing its individual parts.
            if (!AircraftDesignLibrary.CanPublish(controller.activePlayer, source))
            {
                Notice(controller, Text("无法使用这份设计：部分装备尚未解锁、缺失或不兼容，或装甲超过允许厚度。当前草稿未更改。",
                    "This design cannot be used: some equipment is locked, missing or incompatible, or its armor exceeds the permitted thickness. Your current draft has not changed."),
                    true, Text("无法打开舰载机设计", "Aircraft design unavailable"));
                return false;
            }
            LoadingAircraft = true;
            try
            {
                int next = AircraftDesignLibrary.NextRevision(controller.activePlayer, AircraftDesignLibrary.Tier(source));
                string name = Regex.Replace(source.displayName, @" \[CO v[0-9]+\]$", "") + " [CO v" + next + "]";
                // Native ResetDesigner creates a fresh dataName. Native LoadShipTemplateIntoUI
                // copies armor amounts and struct-valued module/fire-mode entries into that draft.
                // Do not call native refit save: it increments the old template's revision.
                controller.ResetDesigner(source.hullName, name, source.role);
                Refitting.SetValue(controller, true);
                try { LoadTemplate(controller, source); }
                finally { Refitting.SetValue(controller, false); }
                ShipDesignInProgress.SetValue(controller, true);
                controller.validRefitNotificationObject.SetActive(false);
                controller.changesMadeToExistingClass = false;
                controller.designerSaveDesignButton.interactable = false;
                controller.hullSelectionDropdown.interactable = true;
                UpdateLabels(controller);
                return true;
            }
            finally { LoadingAircraft = false; }
        }

        internal static void UpdateLabels(FleetsScreenController controller)
        {
            int tier = AircraftDesignLibrary.Tier(controller.newShipTemplate);
            if (tier == 0)
            {
                controller.designerSaveDesignButtonText.SetText(Loc.T("UI.Fleets.DesignerSaveDesign"));
                controller.designerSaveTooltipText.SetText("BodyText", Loc.T("UI.Fleets.SaveRequirement"));
                string carrierReason;
                if (Inventory.CarrierInventory.HasHangars(controller.newShipTemplate) &&
                    !Inventory.InventoryDesignValidation.CanBind(controller.newShipTemplate,
                        controller.activePlayer, out carrierReason))
                    controller.designerSaveTooltipText.SetText("BodyText", carrierReason);
                controller.designerAutoDesignButtonText.SetText(Loc.T("UI.Fleets.Autodesign"));
                controller.designerAutoDesignButton.interactable = controller.roleSelectionDropdown.value != 0;
                controller.validRefitNotificationObject.SetActive((bool)Refitting.GetValue(controller));
                ApplyNotice(controller);
                return;
            }
            int next = AircraftDesignLibrary.NextRevision(controller.activePlayer, tier);
            controller.designerSaveDesignButtonText.SetText(Text("保存标准 v", "Save standard v") + next);
            controller.designerAutoDesignButtonText.SetText(Text("装配基础方案", "Load baseline"));
            controller.designerAutoDesignButton.interactable = true;
            controller.designerSaveDesignButton.interactable =
                controller.changesMadeToExistingClass && DesignerEvaluationCache.CanPublish(controller.activePlayer, controller.newShipTemplate);
            controller.designerSaveTooltipText.SetText("BodyText",
                Text("保存本派系的", "Save your faction's ") + UI.AviationText.Fighter(tier) +
                    Text("当前标准设计 v", " standard v") + next +
                    Text("，供新机库和首次配备飞机的机场使用。已装备的飞机继续使用原设计，不会自动改装。",
                        " for new hangars and airports equipping aircraft for the first time. Existing aircraft keep their current design and are not automatically refitted."));
            if (!ApplyNotice(controller)) controller.validRefitNotificationObject.SetActive(false);
        }

        private static bool ApplyNotice(FleetsScreenController controller)
        {
            Status notice;
            string draftId = controller.newShipTemplate == null ? null : controller.newShipTemplate.dataName;
            if (Notices.TryGetValue(controller, out notice) && notice.DraftId == draftId)
            {
                controller.validRefitNotificationObject.SetActive(true);
                controller.designerValidRefitText.SetText(notice.Heading ?? (notice.Error
                    ? Text("基础方案暂不可用（悬停查看原因）", "Baseline unavailable (hover for details)")
                    : Text("基础方案已载入，尚未保存", "Baseline loaded; not saved")));
                controller.refitTooltipText.SetText("BodyText", notice.Message);
                return true;
            }
            return false;
        }

        internal static void HideDisallowedParts(FleetsScreenController controller)
        {
            TISpaceShipTemplate draft = controller.newShipTemplate;
            if (draft == null || draft.hullTemplate == null) return;
            HideItems(IconItems.GetValue(controller) as IEnumerable<ShipModuleListItem>, draft);
            if (HideItems(RowItems.GetValue(controller) as IEnumerable<ShipModuleListItem>, draft))
                RefreshColumns.Invoke(controller, null);
        }

        private static bool HideItems(IEnumerable<ShipModuleListItem> items, TISpaceShipTemplate draft)
        {
            if (items == null) return false;
            bool changed = false;
            foreach (ShipModuleListItem item in items)
                if (item != null && item.gameObject.activeSelf && !AircraftEquipment.Allowed(draft, item.GetModuleTemplate()))
                {
                    item.gameObject.SetActive(false);
                    changed = true;
                }
            return changed;
        }

        internal static List<TISpaceShipTemplate> ShipyardDesigns(List<TISpaceShipTemplate> source)
        {
            if (!Main.Active) return source;
            return source.Where(delegate(TISpaceShipTemplate design) { return AircraftDesignLibrary.Tier(design) == 0; }).ToList();
        }
    }

    [HarmonyPatch(typeof(FleetsScreenController), "OnAutodesignSelected")]
    internal static class AircraftLoadBaselineButton
    {
        private static bool Prefix(FleetsScreenController __instance)
        {
            int tier = AircraftDesignLibrary.Tier(__instance.newShipTemplate);
            if (!Main.Active || tier == 0) return true;
            TISpaceShipTemplate draft;
            string error;
            if (!AircraftBaselineDesigns.TryCreateDraft(__instance.activePlayer, tier, out draft, out error))
            {
                AircraftDesignerUi.Notice(__instance, error, true);
                return false;
            }
            if (!AircraftDesignerUi.OpenForEditing(__instance, draft)) return false;
            __instance.changesMadeToExistingClass = true;
            AircraftDesignerUi.Notice(__instance, AircraftDesignerUi.Text(
                "已载入可编辑的基础方案。根据任务调整武器、装甲和油箱，并检查加速度及 Δv；完成后点击“保存标准”。",
                "An editable starting design is loaded. Adjust weapons, armor and fuel tanks for the mission, then check acceleration and delta-v. Select Save standard when ready."), false);
            return false;
        }
    }

    [HarmonyPatch(typeof(FleetsScreenController), "UpdateModuleDataPanel")]
    internal static class AircraftFuelTankDescription
    {
        private static void Postfix(FleetsScreenController __instance, bool isSelected,
            TIShipPartTemplate partTemplate, ShipModuleSlotType slotType)
        {
            if (!Main.Active || AircraftDesignLibrary.Tier(__instance.newShipTemplate) == 0 ||
                slotType != ShipModuleSlotType.Propellant || partTemplate != null) return;
            TISpaceShipTemplate design = __instance.newShipTemplate;
            string cost = design.driveTemplate == null ? "" :
                design.propellantTanksBuildCost(__instance.activePlayer).ToString() + Environment.NewLine;
            string description = cost + AircraftDesignerUi.Text("每个舰载机推进剂箱装载 ", "Each carrier-aircraft propellant tank holds ") +
                AircraftPropulsion.TankMassTons(design).ToString("0.##") +
                AircraftDesignerUi.Text(" 吨推进剂。增加油箱提高 Δv，同时增加湿重并降低加速度。",
                    " tonnes of propellant. Additional tanks increase delta-V and wet mass, reducing acceleration.");
            if (isSelected) __instance.selectedModulePreTableText.SetText(description);
            else __instance.installedModulePreTableText.SetText(description);
        }
    }

    [HarmonyPatch]
    internal static class AircraftSingleEngineControls
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(ShipModuleDragDestination), "OnIncreasePressed");
            yield return AccessTools.Method(typeof(ShipModuleDragDestination), "OnDecreasePressed");
            yield return AccessTools.Method(typeof(ShipModuleDragDestination), "OnAmountChanged");
        }
        private static bool Prefix(ShipModuleDragDestination __instance)
        {
            if (!Main.Active || __instance.shipModuleSlotType != ShipModuleSlotType.Drive ||
                __instance.FleetsScreenController == null ||
                AircraftDesignLibrary.Tier(__instance.FleetsScreenController.newShipTemplate) == 0) return true;
            TISpaceShipTemplate design = __instance.FleetsScreenController.newShipTemplate;
            __instance.UpdateSpinnerValue(design.driveTemplate == null ? 0 : design.thrusterCount);
            return false;
        }
    }

    [HarmonyPatch(typeof(ShipModuleDragDestination), "UpdateSpinnerValue")]
    internal static class AircraftHideEngineCountSpinner
    {
        private static void Postfix(ShipModuleDragDestination __instance)
        {
            if (Main.Active && __instance.shipModuleSlotType == ShipModuleSlotType.Drive &&
                __instance.FleetsScreenController != null &&
                AircraftDesignLibrary.Tier(__instance.FleetsScreenController.newShipTemplate) != 0 &&
                __instance.spinnerPanel != null) __instance.spinnerPanel.SetActive(false);
        }
    }

    [HarmonyPatch(typeof(FleetsScreenController), "AllowedShipHulls")]
    internal static class AircraftHullDesignerEntry
    {
        private static void Postfix(TIFactionState faction, ref List<TIShipHullTemplate> __result)
        {
            if (!Main.Active || faction == null) return;
            // Only the design UI sees these hulls; faction.allowedShipHulls and
            // noShipyardBuild remain unchanged for campaign construction and AI.
            __result.RemoveAll(delegate(TIShipHullTemplate hull) { return AircraftIdentity.Tier(hull) != 0; });
            foreach (TIShipHullTemplate hull in TemplateManager.IterateByClass<TIShipHullTemplate>()
                .Where(delegate(TIShipHullTemplate item) { return AircraftDesignLibrary.IsUnlocked(faction, item); })
                .OrderBy(delegate(TIShipHullTemplate item) { return AircraftIdentity.Tier(item); }))
                __result.Add(hull);
        }
    }

    [HarmonyPatch(typeof(FleetsScreenController), "PopulateClassSelectionDropdown")]
    internal static class AircraftHullDropdownLabels
    {
        private static void Postfix(FleetsScreenController __instance, Dictionary<int, TIShipHullTemplate> ___hullDropdownValues)
        {
            if (!Main.Active || ___hullDropdownValues == null) return;
            foreach (KeyValuePair<int, TIShipHullTemplate> item in ___hullDropdownValues)
            {
                int tier = AircraftIdentity.Tier(item.Value);
                if (tier == 0) continue;
                TISpaceShipTemplate current = AircraftDesignLibrary.Current(__instance.activePlayer, tier);
                __instance.hullSelectionDropdown.options[item.Key].text =
                    UI.AviationText.Fighter(tier) +
                    (current == null ? "" : " · v" + current.refitIteration);
            }
            __instance.hullSelectionDropdown.RefreshShownValue();
        }
    }

    [HarmonyPatch(typeof(FleetsScreenController), "OnClassSelectionDropdownChanged")]
    internal static class AircraftOpenCurrentStandard
    {
        private static void Postfix(FleetsScreenController __instance)
        {
            if (!Main.Active || AircraftDesignerUi.LoadingAircraft) return;
            int tier = AircraftDesignLibrary.Tier(__instance.newShipTemplate);
            if (tier == 0) { AircraftDesignerUi.UpdateLabels(__instance); return; }
            TISpaceShipTemplate current = AircraftDesignLibrary.Current(__instance.activePlayer, tier);
            if (current != null) AircraftDesignerUi.OpenForEditing(__instance, current);
            else
            {
                __instance.newShipTemplate.role = ShipRole.SS_Interceptor;
                AircraftDesignerUi.PopulateRoles.Invoke(__instance, new object[] { ShipRole.SS_Interceptor });
                AircraftDesignerUi.UpdateLabels(__instance);
            }
        }
    }

    [HarmonyPatch(typeof(FleetsScreenController), "LoadExistingShipTemplate")]
    internal static class AircraftEditHistoricalDesign
    {
        private static bool Prefix(FleetsScreenController __instance, TISpaceShipTemplate ship)
        {
            if (!Main.Active || AircraftDesignLibrary.Tier(ship) == 0) return true;
            AircraftDesignerUi.OpenForEditing(__instance, ship);
            return false;
        }
    }

    [HarmonyPatch(typeof(FleetsScreenController), "FilterAvailableShipModules")]
    internal static class AircraftDesignerPartFilter
    {
        private static void Postfix(FleetsScreenController __instance)
        {
            if (Main.Active) AircraftDesignerUi.HideDisallowedParts(__instance);
        }
    }

    [HarmonyPatch(typeof(FleetsScreenController), "UpdateShipDesignDataPanelAndImage")]
    internal static class AircraftDesignerStatus
    {
        private static void Postfix(FleetsScreenController __instance)
        {
            if (Main.Active) AircraftDesignerUi.UpdateLabels(__instance);
        }
    }

    [HarmonyPatch(typeof(FleetsScreenController), "get_CanSaveCurrentDesign")]
    internal static class AircraftCanSaveDraft
    {
        private static void Postfix(FleetsScreenController __instance, ref bool __result)
        {
            if (Main.Active && __result && AircraftDesignLibrary.Tier(__instance.newShipTemplate) != 0)
                __result = DesignerEvaluationCache.CanPublish(__instance.activePlayer, __instance.newShipTemplate);
        }
    }

    [HarmonyPatch(typeof(FleetsScreenController), "OnSaveDesignClicked")]
    internal static class AircraftSaveWithoutStrategicDeltaVWarning
    {
        private static bool Prefix(FleetsScreenController __instance)
        {
            if (!Main.Active || AircraftDesignLibrary.Tier(__instance.newShipTemplate) == 0) return true;
            if (__instance.CanSaveCurrentDesign) __instance.SaveDesign();
            return false;
        }
    }

    [HarmonyPatch(typeof(TIFactionState), "SaveShipDesign")]
    internal static class AircraftPublishNativeDesign
    {
        private static bool Prefix(TIFactionState __instance, TISpaceShipTemplate shipDesign, ref bool __state)
        {
            __state = false;
            int tier = AircraftDesignLibrary.Tier(shipDesign);
            if (!Main.Active || tier == 0) return true;
            if (!AircraftDesignLibrary.CanPublish(__instance, shipDesign) ||
                String.IsNullOrEmpty(shipDesign.dataName) ||
                TemplateManager.Find<TISpaceShipTemplate>(shipDesign.dataName) != null ||
                __instance.shipDesigns.Any(delegate(TISpaceShipTemplate old) { return old.dataName == shipDesign.dataName; }))
            {
                Main.Log("Rejected aircraft publication: invalid/unresearched equipment or a duplicate immutable design identity.");
                return false;
            }
            shipDesign.refitIteration = AircraftDesignLibrary.NextRevision(__instance, tier);
            shipDesign.hideInSkirmish = true;
            __state = true;
            return true;
        }
        private static void Postfix(TIFactionState __instance, TISpaceShipTemplate shipDesign, bool __state)
        {
            if (!__state || !__instance.shipDesigns.Contains(shipDesign)) return;
            AircraftDesignLibrary.SetOnlyCurrentActive(__instance, AircraftDesignLibrary.Tier(shipDesign));
            Main.Log("Published aircraft standard " + shipDesign.dataName + " revision " + shipDesign.refitIteration +
                "; existing hangar inventories were not modified.");
        }
    }

    [HarmonyPatch(typeof(SaveShipDesignAction), "Execute")]
    internal static class AircraftValidateBeforeNativeCache
    {
        private static bool Prefix(SaveShipDesignAction __instance)
        {
            if (!Main.Active || AircraftDesignLibrary.Tier(__instance.shipDesign) == 0) return true;
            TIFactionState faction = __instance.factionID.GetState<TIFactionState>();
            if (AircraftDesignLibrary.CanPublish(faction, __instance.shipDesign)) return true;
            Main.Log("Rejected invalid aircraft save action before native CacheTemplateValues.");
            return false;
        }
    }

    [HarmonyPatch(typeof(FleetsScreenController), "SaveDesign")]
    internal static class AircraftSaveNeverMutatesOldRefit
    {
        private static void Prefix(FleetsScreenController __instance, ref bool ___refitting)
        {
            if (Main.Active && AircraftDesignLibrary.Tier(__instance.newShipTemplate) != 0)
                ___refitting = false;
        }
    }

    [HarmonyPatch(typeof(ToggleObsoleteShipDesignAction), "Execute")]
    internal static class AircraftCurrentStandardIsUnique
    {
        private static bool Prefix(ToggleObsoleteShipDesignAction __instance)
        {
            if (!Main.Active) return true;
            TISpaceShipTemplate design = TemplateManager.Find<TISpaceShipTemplate>(__instance.shipDesignDataName);
            int tier = AircraftDesignLibrary.Tier(design);
            if (tier == 0) return true;
            AircraftDesignLibrary.SetOnlyCurrentActive(__instance.factionID.GetState<TIFactionState>(), tier);
            return false;
        }
    }

    [HarmonyPatch(typeof(TISpaceShipTemplate), "get_CanDeleteDesign")]
    internal static class AircraftRetainHistoricalDesigns
    {
        private static void Postfix(TISpaceShipTemplate __instance, ref bool __result)
        {
            if (Main.Active && AircraftDesignLibrary.Tier(__instance) != 0 && !String.IsNullOrEmpty(__instance.factionName))
                __result = false;
        }
    }

    [HarmonyPatch(typeof(TIFactionState), "AddShipToShipyardQueue")]
    internal static class AircraftCannotBeBuiltInShipyard
    {
        private static bool Prefix(TISpaceShipTemplate shipClass, ref bool __result)
        {
            if (!Main.Active || AircraftDesignLibrary.Tier(shipClass) == 0) return true;
            __result = false;
            return false;
        }
    }

    [HarmonyPatch(typeof(FleetsScreenController), "UpdateConstructionManager")]
    internal static class AircraftExcludedFromConstructionList
    {
        private static void Prefix(FleetsScreenController __instance, ref TISpaceShipTemplate presetDesign)
        {
            if (!Main.Active) return;
            if (AircraftDesignLibrary.Tier(presetDesign) != 0) presetDesign = null;
            if (AircraftDesignLibrary.Tier(__instance.constructionManagerSelectedDesign) != 0)
                __instance.constructionManagerSelectedDesign = null;
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            FieldInfo designs = AccessTools.Field(typeof(TIFactionState), "shipDesigns");
            MethodInfo filter = AccessTools.Method(typeof(AircraftDesignerUi), "ShipyardDesigns");
            List<CodeInstruction> output = new List<CodeInstruction>();
            int matches = 0;
            foreach (CodeInstruction instruction in instructions)
            {
                output.Add(instruction);
                if (instruction.opcode == OpCodes.Ldfld && Object.Equals(instruction.operand, designs))
                {
                    output.Add(new CodeInstruction(OpCodes.Call, filter));
                    matches++;
                }
            }
            if (matches != 1) throw new InvalidOperationException("Aircraft construction filter expected exactly one native shipDesigns read.");
            return output;
        }
    }
}
