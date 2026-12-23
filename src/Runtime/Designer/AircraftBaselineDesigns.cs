using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using PavonisInteractive.TerraInvicta;

namespace CarrierOperations.Runtime.Designer
{
    /// <summary>Explicit, researched baseline recipes; never a hidden technology grant or automatic publication.</summary>
    public static class AircraftBaselineDesigns
    {
        private static readonly Dictionary<int, Recipe> recipes = new Dictionary<int, Recipe>();
        private static string configurationError;

        public static void Initialize(string configurationDirectory)
        {
            recipes.Clear();
            configurationError = null;
            try
            {
                string path = Path.Combine(configurationDirectory, "aircraft-design-examples.config");
                if (!File.Exists(path))
                {
                    configurationError = "missing";
                    return;
                }
                RecipeFile file = JsonConvert.DeserializeObject<RecipeFile>(File.ReadAllText(path));
                if (file == null || file.schemaVersion != 1 || file.designs == null)
                    throw new InvalidDataException("Unsupported baseline recipe schema.");
                foreach (Recipe recipe in file.designs)
                {
                    if (recipe == null || recipe.tier < 1 || recipe.tier > 4 ||
                        recipe.hullId != "CO_FighterT" + recipe.tier || recipe.role != "SS_Interceptor" ||
                        String.IsNullOrEmpty(recipe.driveId) || String.IsNullOrEmpty(recipe.powerPlantId) ||
                        String.IsNullOrEmpty(recipe.radiatorId) || String.IsNullOrEmpty(recipe.armorId) ||
                        recipe.utilities == null || recipe.hullWeapons == null || recipe.noseWeapons == null ||
                        recipe.armorPoints == null || recipe.propellantTanks < 1 ||
                        recipe.armorPoints.nose < 0 || recipe.armorPoints.lateral < 0 || recipe.armorPoints.tail < 0 ||
                        recipes.ContainsKey(recipe.tier))
                        throw new InvalidDataException("Invalid or repeated aircraft baseline recipe.");
                    recipes.Add(recipe.tier, recipe);
                }
            }
            catch (Exception ex)
            {
                recipes.Clear();
                configurationError = "invalid";
                Main.Log("Aircraft baseline recipes disabled: " + ex.Message);
            }
        }

        public static bool TryCreateDraft(TIFactionState faction, int tier, out TISpaceShipTemplate draft, out string error)
        {
            draft = null;
            error = null;
            if (configurationError != null)
            {
                error = AircraftDesignerUi.Text(
                    configurationError == "missing" ? UI.AviationText.T("缺少基础方案文件，请重新安装完整模组。") : UI.AviationText.T("无法读取基础方案，请检查模组安装；详情见游戏日志。"),
                    configurationError == "missing" ? "Starting-design files are missing. Reinstall the complete mod." :
                        "Starting designs could not be read. Check the mod installation; details are in the game log.");
                return false;
            }
            Recipe recipe;
            if (!recipes.TryGetValue(tier, out recipe))
            {
                error = AircraftDesignerUi.Text("此等级没有可用的基础方案，请手动选择装备。", "No starting design is available for this tier. Choose equipment manually.");
                return false;
            }
            TIShipHullTemplate hull = TemplateManager.Find<TIShipHullTemplate>(recipe.hullId);
            if (!AircraftDesignLibrary.IsUnlocked(faction, hull))
            {
                error = AircraftDesignerUi.Text("尚未完成此等级舰载机工程。", "This aircraft tier's project has not been completed.");
                return false;
            }
            List<string> unavailable = new List<string>();
            IEnumerable<string> required = new string[] { recipe.driveId, recipe.powerPlantId, recipe.radiatorId, recipe.armorId }
                .Concat(recipe.utilities).Concat(recipe.hullWeapons).Concat(recipe.noseWeapons).Distinct();
            foreach (string id in required)
            {
                TIShipPartTemplate part = String.IsNullOrEmpty(id) ? null : TemplateManager.Find<TIShipPartTemplate>(id, allowChild: true);
                if (part == null) unavailable.Add((id ?? "?") + AircraftDesignerUi.Text("（缺少装备数据）", " (equipment data missing)"));
                else if (!Main.Settings.Equipment.Allows(tier, id))
                    unavailable.Add(part.displayName + AircraftDesignerUi.Text("（此等级无法安装）", " (not available for this tier)"));
                else if ((!String.IsNullOrEmpty(part.requiredProjectName) && part.requiredProject == null) ||
                    !faction.UnlockedShipPart(part))
                    unavailable.Add(part.displayName + AircraftDesignerUi.Text("（尚未研究）", " (not researched)"));
            }
            if (unavailable.Count > 0)
            {
                error = AircraftDesignerUi.Text("基础方案暂不可用：\n", "Baseline is not available:\n") + String.Join("\n", unavailable);
                return false;
            }
            try
            {
                TISpaceShipTemplate candidate = new TISpaceShipTemplate("CO_UnsavedBaselineDraft") {
                    hullName = hull.dataName, factionName = faction.templateName
                };
                candidate.InitAtRunTime();
                candidate.role = ShipRole.SS_Interceptor;
                candidate.SetDriveTemplate(recipe.driveId);
                candidate.SetPowerPlantTemplate(recipe.powerPlantId);
                candidate.SetRadiatorTemplate(recipe.radiatorId);
                candidate.SetNoseArmorTemplate(recipe.armorId);
                candidate.SetLateralArmorTemplate(recipe.armorId);
                candidate.SetTailArmorTemplate(recipe.armorId);
                candidate.propellantTanks = recipe.propellantTanks;
                if (candidate.TryAddArmorPoints(ShipModuleSlotType.NoseArmor, recipe.armorPoints.nose) != recipe.armorPoints.nose ||
                    candidate.TryAddArmorPoints(ShipModuleSlotType.LateralArmor, recipe.armorPoints.lateral) != recipe.armorPoints.lateral ||
                    candidate.TryAddArmorPoints(ShipModuleSlotType.TailArmor, recipe.armorPoints.tail) != recipe.armorPoints.tail)
                    throw new InvalidDataException("Baseline armor exceeds this hull's limits.");
                Install(candidate, recipe.utilities, ShipModuleSlotType.Utility, candidate.moduleTemplateEntries);
                Install(candidate, recipe.noseWeapons, ShipModuleSlotType.NoseHardPoint, candidate.noseWeaponTemplateEntries);
                Install(candidate, recipe.hullWeapons, ShipModuleSlotType.HullHardPoint, candidate.hullWeaponTemplateEntries);
                candidate.SetDisplayName(UI.AviationText.Fighter(tier));
                if (!AircraftDesignLibrary.CanPublish(faction, candidate))
                    throw new InvalidDataException("Baseline does not form a valid, researched aircraft.");
                draft = candidate;
                return true;
            }
            catch (Exception ex)
            {
                error = AircraftDesignerUi.Text("基础方案与当前可用装备不兼容；请手动选择装备。草稿未更改。", "The starting design is incompatible with the available equipment. Choose equipment manually; your draft has not changed.");
                Main.Log("Aircraft baseline could not be assembled: " + ex.Message);
                return false;
            }
        }

        private static void Install(TISpaceShipTemplate design, string[] ids, ShipModuleSlotType type,
            List<ModuleDataTemplateEntry> entries)
        {
            List<TIShipHullTemplate.ShipModuleSlot> slots = design.hullTemplate.GetAllSlotsOfType(type);
            if (ids.Length > slots.Count) throw new InvalidDataException("Baseline exceeds available module slots.");
            for (int i = 0; i < ids.Length; i++)
            {
                TIShipPartTemplate part = TemplateManager.Find<TIShipPartTemplate>(ids[i], allowChild: true);
                int slot = design.hullTemplate.slotIndex(slots[i]);
                if (part == null || !design.ValidAssignedSlotForLocation(part, slot))
                    throw new InvalidDataException("Baseline part is incompatible with its assigned slot.");
                entries.Add(new ModuleDataTemplateEntry(part, slot));
                if (part.ref_weapon != null)
                    design.fireModeTemplateEntries.Add(new FireModeDataTemplateEntry(slot, part.ref_weapon.DefaultFireMode));
            }
        }

        public sealed class RecipeFile { public int schemaVersion; public Recipe[] designs; }
        public sealed class Recipe
        {
            public int tier;
            public string hullId;
            public string role;
            public string driveId;
            public string powerPlantId;
            public string radiatorId;
            public int propellantTanks;
            public string[] utilities;
            public string[] hullWeapons;
            public string[] noseWeapons;
            public string armorId;
            public ArmorPoints armorPoints;
        }
        public sealed class ArmorPoints { public int nose; public int lateral; public int tail; }
    }
}
