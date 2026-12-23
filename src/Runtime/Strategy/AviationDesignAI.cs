using System;
using System.Collections.Generic;
using System.Linq;
using CarrierOperations.Runtime.Designer;
using PavonisInteractive.TerraInvicta;

namespace CarrierOperations.Runtime.Strategy
{
    // Enumerates only researched aircraft parts; the ordinary ship designer's
    // 8 km/s exhaust floor is unsuitable for chemical strike craft.
    internal static class AviationDesignAI
    {
        private static double Price(TIShipPartTemplate part)
        { return part.buildCost().resourceCosts.Sum(x => (double)x.value); }

        internal static bool EnsureStandards(TIFactionState faction)
        {
            bool changed = false;
            for (int tier = 1; tier <= 4; tier++)
            {
                TIShipHullTemplate hull = TemplateManager.Find<TIShipHullTemplate>("CO_FighterT" + tier);
                if (!AircraftDesignLibrary.IsUnlocked(faction, hull)) continue;
                TISpaceShipTemplate draft = Aircraft(faction, tier);
                if (draft == null) continue;
                TISpaceShipTemplate current = AircraftDesignLibrary.Current(faction, tier);
                // Avoid permanent redesign churn for marginal stat improvements.
                if (current != null && AffordableFlight(faction, current) && Quality(draft) <= Quality(current) * 1.15) continue;
                faction.SaveShipDesign(draft);
                changed |= faction.shipDesigns.Contains(draft);
            }
            return changed;
        }

        private static List<TIShipPartTemplate> Parts(TIFactionState faction, int tier)
        {
            List<string> ids;
            if (!Main.Settings.Equipment.allowedPartIdsByTier.TryGetValue(tier.ToString(), out ids))
                return new List<TIShipPartTemplate>();
            return ids.Distinct().Select(id => TemplateManager.Find<TIShipPartTemplate>(id, allowChild: true))
                .Where(p => p != null && faction.UnlockedShipPart(p) &&
                    (String.IsNullOrEmpty(p.requiredProjectName) || p.requiredProject != null)).ToList();
        }

        private static TISpaceShipTemplate Aircraft(TIFactionState faction, int tier)
        {
            List<TIShipPartTemplate> parts = Parts(faction, tier);
            var compatibleDrives = parts.OfType<TIDriveTemplate>().Where(p => p.dataName.EndsWith("x1", StringComparison.Ordinal));
            List<TIDriveTemplate> drives = compatibleDrives.OrderByDescending(p => p.EV_kps).Take(8)
                .Union(compatibleDrives.OrderByDescending(p => p.thrust_N).Take(8)).ToList();
            TIRadiatorTemplate radiator = parts.OfType<TIRadiatorTemplate>().OrderBy(Price).FirstOrDefault();
            TIShipArmorTemplate armor = parts.OfType<TIShipArmorTemplate>().OrderBy(Price).FirstOrDefault();
            if (radiator == null || armor == null) return null;
            TISpaceShipTemplate best = null;
            double bestScore = 0;
            foreach (TIDriveTemplate drive in drives)
                foreach (TIPowerPlantTemplate plant in parts.OfType<TIPowerPlantTemplate>()
                    .Where(p => drive.IsCompatible(p)).OrderBy(Price).Take(3))
                    foreach (int tanks in new int[] { 2, 4, 8 })
                    {
                        TISpaceShipTemplate design = new TISpaceShipTemplate("CO_AI_Aircraft_" + Guid.NewGuid().ToString("N")) {
                            hullName = "CO_FighterT" + tier, factionName = faction.templateName };
                        design.InitAtRunTime(); design.role = ShipRole.SS_Interceptor;
                        design.SetDriveTemplate(drive.dataName); design.SetPowerPlantTemplate(plant.dataName);
                        design.SetRadiatorTemplate(radiator.dataName);
                        design.SetNoseArmorTemplate(armor.dataName); design.SetLateralArmorTemplate(armor.dataName);
                        design.SetTailArmorTemplate(armor.dataName); design.propellantTanks = tanks;
                        AddFirst(design, parts.OfType<TIBatteryTemplate>().OrderByDescending(p => Price(p)), ShipModuleSlotType.Utility);
                        AddFirst(design, parts.OfType<TIHeatSinkTemplate>().OrderBy(Price), ShipModuleSlotType.Utility);
                        foreach (TIShipHullTemplate.ShipModuleSlot slot in design.hullTemplate.GetAllSlotsOfType(ShipModuleSlotType.HullHardPoint))
                            AddWeapon(design, parts, design.hullTemplate.slotIndex(slot));
                        foreach (TIShipHullTemplate.ShipModuleSlot slot in design.hullTemplate.GetAllSlotsOfType(ShipModuleSlotType.NoseHardPoint))
                            AddWeapon(design, parts, design.hullTemplate.slotIndex(slot));
                        design.TryAddArmorPoints(ShipModuleSlotType.NoseArmor, 3);
                        design.TryAddArmorPoints(ShipModuleSlotType.LateralArmor, 1);
                        design.TryAddArmorPoints(ShipModuleSlotType.TailArmor, 1);
                        Recalculate(design);
                        if (!AircraftDesignLibrary.CanPublish(faction, design) || design.allWeaponTemplates.Count == 0) continue;
                        double score = Quality(design);
                        if (score <= bestScore || !AffordableFlight(faction, design)) continue;
                        best = design; bestScore = score;
                    }
            if (best != null) best.SetDisplayName(UI.AviationText.Fighter(tier));
            return best;
        }

        private static double Quality(TISpaceShipTemplate design)
        {
            if (design == null || !design.ValidTemplate) return 0;
            double dv = design.baseCruiseDeltaV_kps(true), acceleration = design.baseCombatAcceleration_gs;
            if (Double.IsNaN(dv) || Double.IsInfinity(dv) || dv < 3 || acceleration < 0.5) return 0;
            double cost = design.spaceResourceConstructionCost(false, null, true, true).resourceCosts.Sum(r => (double)r.value);
            // Actual affordable mobility and armed mounts, never nuclear damage score.
            return Math.Min(dv, 30) * Math.Min(acceleration, 20) * Math.Max(1, design.allWeaponTemplates.Count) /
                Math.Sqrt(Math.Max(1, cost));
        }

        internal static bool AffordableFlight(TIFactionState faction, TISpaceShipTemplate design)
        {
            if (design == null) return false;
            TIResourcesCost cost = new TIResourcesCost();
            foreach (ResourceValue resource in design.spaceResourceConstructionCost(false, null, true, true).resourceCosts)
                cost.AddCost(resource.resource, resource.value * 4f, false);
            return AviationStrategyAI.Affordable(faction, cost);
        }

        private static void Recalculate(TISpaceShipTemplate design)
        {
            // Direct entry edits do not invalidate native mass/cost caches.
            // Refresh mass before acceleration, since native acceleration reads it.
            design.ReCacheUtilityModules();
            design.dryMass_tons(true);
            design.CacheTemplateValues();
        }

        private static void AddWeapon(TISpaceShipTemplate design, IEnumerable<TIShipPartTemplate> parts, int slot)
        {
            TIShipWeaponTemplate weapon = parts.OfType<TIShipWeaponTemplate>()
                .Where(w => design.ValidAssignedSlotForLocation(w, slot))
                .OrderByDescending(w => w.ref_projectileWeapon != null && w.ref_projectileWeapon.isMissileWeapon)
                .ThenBy(w => w.dataName.IndexOf("Nuclear", StringComparison.OrdinalIgnoreCase) >= 0 ? 1 : 0)
                .ThenBy(Price).FirstOrDefault();
            if (weapon == null) return;
            List<ModuleDataTemplateEntry> entries = design.hullTemplate.shipModuleSlots[slot].moduleSlotType == ShipModuleSlotType.NoseHardPoint
                ? design.noseWeaponTemplateEntries : design.hullWeaponTemplateEntries;
            entries.Add(new ModuleDataTemplateEntry(weapon, slot));
            design.fireModeTemplateEntries.Add(new FireModeDataTemplateEntry(slot, weapon.DefaultFireMode));
        }

        private static void AddFirst<T>(TISpaceShipTemplate design, IEnumerable<T> parts, ShipModuleSlotType type) where T : TIShipPartTemplate
        {
            foreach (TIShipHullTemplate.ShipModuleSlot location in design.hullTemplate.GetAllSlotsOfType(type))
            {
                int slot = design.hullTemplate.slotIndex(location);
                if (design.moduleTemplateEntries.Any(e => e.slot == slot)) continue;
                T part = parts.FirstOrDefault(p => design.ValidAssignedSlotForLocation(p, slot));
                if (part == null) continue;
                design.moduleTemplateEntries.Add(new ModuleDataTemplateEntry(part, slot)); return;
            }
        }

        internal static TISpaceShipTemplate Carrier(TIFactionState faction, FactionGoal_Fleet goal)
        {
            int tier = Enumerable.Range(1, 4).Where(t => AffordableFlight(faction, AircraftDesignLibrary.Current(faction, t)))
                .DefaultIfEmpty(0).Max();
            if (tier == 0) return null;
            foreach (string name in new string[] { "CO_LightCarrier", "CO_FleetCarrier", "CO_Supercarrier" })
            {
                TIShipHullTemplate hull = TemplateManager.Find<TIShipHullTemplate>(name);
                if (hull == null || !faction.UnlockedShipPart(hull)) continue;
                TISpaceShipTemplate existing = faction.shipDesigns.LastOrDefault(d => d.hullName == name && !d.Obsolete(faction) &&
                    d.moduleTemplateEntries.Any(e => e.moduleName == "CO_HangarT" + tier));
                if (existing != null && existing.CanFulfillGoal(goal)) return existing;
                TISpaceShipTemplate design;
                if (faction.DesignShip(false, ShipRole.MM_SpaceSuperiority, out design, faction.DesiredStrategicRange_AU(),
                    false, false, hull) != TIFactionState.ShipDesignerOutcome.Success || design == null) continue;
                TIShipPartTemplate hangar = TemplateManager.Find<TIShipPartTemplate>("CO_HangarT" + tier, allowChild: true);
                if (hangar == null || !faction.UnlockedShipPart(hangar)) continue;
                List<int> slots = hull.GetAllSlotsOfType(ShipModuleSlotType.Utility).Select(s => hull.slotIndex(s)).ToList();
                int count = 0;
                foreach (int slot in slots.AsEnumerable().Reverse())
                {
                    ModuleDataTemplateEntry old = design.moduleTemplateEntries.FirstOrDefault(e => e.slot == slot);
                    if (!String.IsNullOrEmpty(old.moduleName) && (old.moduleTemplate is TIBatteryTemplate || old.moduleTemplate is TIHeatSinkTemplate)) continue;
                    design.moduleTemplateEntries.RemoveAll(e => e.slot == slot);
                    design.moduleTemplateEntries.Add(new ModuleDataTemplateEntry(hangar, slot));
                    if (++count >= Math.Max(2, slots.Count / 2)) break;
                }
                string error;
                Recalculate(design);
                if (count < 1 || !design.ValidTemplate || !Hangars.HangarDesigner.Validate(design, out error)) continue;
                // CarrierEconomics.Quote includes draft payloads, so test the
                // loaded design before publishing a permanent immutable binding.
                // Unreachable or unaffordable goals must not accumulate blueprints.
                if (!design.CanFulfillGoal(goal) || !AviationStrategyAI.Affordable(faction,
                    design.spaceResourceConstructionCost(false, null))) continue;
                design.SetDisplayName(hull.displayName);
                faction.SaveShipDesign(design);
                // Saving establishes the immutable aircraft binding used by
                // payload cost/mass patches; re-evaluate goal range afterwards.
                Recalculate(design);
                if (design.CanFulfillGoal(goal)) return design;
            }
            return null;
        }
    }
}
