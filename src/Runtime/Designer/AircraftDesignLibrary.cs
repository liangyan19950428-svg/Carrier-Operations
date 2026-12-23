using System;
using System.Collections.Generic;
using System.Linq;
using CarrierOperations.Core;
using Newtonsoft.Json;
using PavonisInteractive.TerraInvicta;

namespace CarrierOperations.Runtime.Designer
{
    /// <summary>
    /// Uses native faction.shipDesigns for campaign persistence. refitIteration is
    /// the monotonically increasing aircraft revision; dataName is the immutable
    /// native design identity. Display names are never used as identities.
    /// </summary>
    public static class AircraftDesignLibrary
    {
        public static int Tier(TISpaceShipTemplate design)
        {
            return design == null ? 0 : AircraftIdentity.Tier(design.hullTemplate);
        }

        public static bool IsUnlocked(TIFactionState faction, TIShipHullTemplate hull)
        {
            return faction != null && !faction.IsAlienFaction && AircraftIdentity.Tier(hull) != 0 &&
                !hull.alien && hull.noShipyardBuild && !String.IsNullOrEmpty(hull.requiredProjectName) &&
                hull.requiredProject != null && faction.UnlockedShipPart(hull);
        }

        public static List<TISpaceShipTemplate> History(TIFactionState faction, int tier)
        {
            if (faction == null) throw new ArgumentNullException("faction");
            if (tier < 1 || tier > 4) throw new ArgumentOutOfRangeException("tier");
            return faction.shipDesigns.Where(delegate(TISpaceShipTemplate design) { return Tier(design) == tier; })
                .OrderBy(delegate(TISpaceShipTemplate design) { return design.refitIteration; }).ToList();
        }

        public static TISpaceShipTemplate Current(TIFactionState faction, int tier)
        {
            if (faction == null) throw new ArgumentNullException("faction");
            if (tier < 1 || tier > 4) throw new ArgumentOutOfRangeException("tier");
            // Preserve stable OrderBy(...).LastOrDefault() semantics, including
            // the last entry winning ties, without allocating/sorting history.
            TISpaceShipTemplate latest = null;
            foreach (TISpaceShipTemplate design in faction.shipDesigns)
                if (Tier(design) == tier && (latest == null || design.refitIteration >= latest.refitIteration))
                    latest = design;
            return latest;
        }

        public static int NextRevision(TIFactionState faction, int tier)
        {
            TISpaceShipTemplate current = Current(faction, tier);
            return current == null ? 1 : checked(Math.Max(0, current.refitIteration) + 1);
        }

        public static bool CanPublish(TIFactionState faction, TISpaceShipTemplate design)
        {
            if (design == null || !IsUnlocked(faction, design.hullTemplate) ||
                design.moduleTemplateEntries == null || design.noseWeaponTemplateEntries == null ||
                design.hullWeaponTemplateEntries == null || design.fireModeTemplateEntries == null) return false;
            int tier = Tier(design);
            // Raw indices must be checked before ValidTemplate or any computed part
            // collection: vanilla does not reject negative slot indices before indexing.
            HashSet<int> usedSlots = new HashSet<int>();
            if (!ValidEntries(faction, design, design.moduleTemplateEntries, ShipModuleSlotType.Utility, tier, usedSlots) ||
                !ValidEntries(faction, design, design.noseWeaponTemplateEntries, ShipModuleSlotType.NoseHardPoint, tier, usedSlots) ||
                !ValidEntries(faction, design, design.hullWeaponTemplateEntries, ShipModuleSlotType.HullHardPoint, tier, usedSlots))
                return false;
            if (!design.ValidTemplate || !design.validDriveForShipsPowerPlant(design.driveTemplate) ||
                !design.driveTemplate.IsCompatible(design.powerPlantTemplate) || design.thrusterCount != 1) return false;
            float depth;
            if (design.noseArmor.armorValue < 0 || design.lateralArmor.armorValue < 0 || design.tailArmor.armorValue < 0 ||
                design.noseArmor.armorValue > design.GetMaxAllowedArmorBySlot(ShipModuleSlotType.NoseArmor, out depth) ||
                design.lateralArmor.armorValue > design.GetMaxAllowedArmorBySlot(ShipModuleSlotType.LateralArmor, out depth) ||
                design.tailArmor.armorValue > design.GetMaxAllowedArmorBySlot(ShipModuleSlotType.TailArmor, out depth)) return false;
            foreach (TIShipPartTemplate part in design.partTemplates)
            {
                if (part == design.hullTemplate) continue;
                if (!PartUnlocked(faction, part) ||
                    !Main.Settings.Equipment.Allows(tier, part.dataName)) return false;
            }
            foreach (TIShipPartTemplate battery in design.batteryTemplates)
                if (!PartUnlocked(faction, battery) ||
                    !Main.Settings.Equipment.Allows(tier, battery.dataName)) return false;
            return true;
        }

        private static bool ValidEntries(TIFactionState faction, TISpaceShipTemplate design,
            IEnumerable<ModuleDataTemplateEntry> entries, ShipModuleSlotType expected, int tier, HashSet<int> usedSlots)
        {
            foreach (ModuleDataTemplateEntry entry in entries)
            {
                if (String.IsNullOrEmpty(entry.moduleName) || entry.moduleName == "Empty") continue;
                TIShipPartTemplate part = entry.moduleTemplate;
                if (entry.slot < 0 || entry.slot >= design.hullTemplate.shipModuleSlots.Count ||
                    design.hullTemplate.shipModuleSlots[entry.slot].moduleSlotType != expected ||
                    !usedSlots.Add(entry.slot) || !PartUnlocked(faction, part) ||
                    !Main.Settings.Equipment.Allows(tier, entry.moduleName) ||
                    !design.ValidAssignedSlotForLocation(part, entry.slot)) return false;
            }
            return true;
        }

        private static bool PartUnlocked(TIFactionState faction, TIShipPartTemplate part)
        {
            return part != null &&
                (String.IsNullOrEmpty(part.requiredProjectName) || part.requiredProject != null) &&
                faction.UnlockedShipPart(part);
        }

        public static void SetOnlyCurrentActive(TIFactionState faction, int tier)
        {
            TISpaceShipTemplate current = Current(faction, tier);
            foreach (TISpaceShipTemplate design in History(faction, tier))
            {
                if (Object.ReferenceEquals(design, current))
                    faction.obsoleteShipDesigns.Remove(design.dataName);
                else if (!faction.obsoleteShipDesigns.Contains(design.dataName))
                    faction.obsoleteShipDesigns.Add(design.dataName);
            }
        }

        /// <summary>
        /// Bridge for the hangar/campaign adapter. The compact payload has no game-state
        /// references, computed template properties, or recursive serializer traversal.
        /// Calling this does not update any aircraft inventory or pay any refit costs.
        /// </summary>
        public static DesignSnapshot Snapshot(TIFactionState faction, TISpaceShipTemplate design)
        {
            int tier = Tier(design);
            if (faction == null || tier == 0 || !faction.shipDesigns.Contains(design) || design.refitIteration < 1)
                throw new ArgumentException("A published native aircraft design is required.");
            AircraftDesignPayload payload = new AircraftDesignPayload();
            payload.nativeDesignId = design.dataName;
            payload.hullName = design.hullName;
            payload.driveName = design.driveName;
            payload.powerPlantName = design.powerPlantName;
            payload.radiatorName = design.radiatorName;
            payload.propellantTanks = design.propellantTanks;
            payload.hullAppearanceIndex = design.hullAppearanceIndex;
            payload.role = (int)design.role;
            payload.noseArmor = new ArmorPayload(design.noseArmor.materialName, design.noseArmor.armorValue);
            payload.lateralArmor = new ArmorPayload(design.lateralArmor.materialName, design.lateralArmor.armorValue);
            payload.tailArmor = new ArmorPayload(design.tailArmor.materialName, design.tailArmor.armorValue);
            payload.utilities = Parts(design.moduleTemplateEntries);
            payload.noseWeapons = Parts(design.noseWeaponTemplateEntries);
            payload.hullWeapons = Parts(design.hullWeaponTemplateEntries);
            payload.fireModes = design.fireModeTemplateEntries.Select(delegate(FireModeDataTemplateEntry item) {
                return new FireModePayload { slot = item.slot, mode = (int)item.fireMode };
            }).ToArray();
            // Freeze only base work plus the faction's current construction
            // modifiers. Facility grade is applied by airport daily work, never
            // stored here, so transfers and upgrades cannot discount work twice.
            double hours = design.hullTemplate.noShipyardConstructionTime_Days(faction) * 24.0;
            return new DesignSnapshot(faction.templateName + "/aircraft/t" + tier, design.refitIteration, tier,
                design.dataName, hours, JsonConvert.SerializeObject(payload));
        }

        private static PartPayload[] Parts(IEnumerable<ModuleDataTemplateEntry> parts)
        {
            return parts.Select(delegate(ModuleDataTemplateEntry item) {
                return new PartPayload { name = item.moduleName, slot = item.slot };
            }).ToArray();
        }

        public sealed class AircraftDesignPayload
        {
            public int schemaVersion = 1;
            public string nativeDesignId;
            public string hullName;
            public string driveName;
            public string powerPlantName;
            public string radiatorName;
            public int propellantTanks;
            public int hullAppearanceIndex;
            public int role;
            public ArmorPayload noseArmor;
            public ArmorPayload lateralArmor;
            public ArmorPayload tailArmor;
            public PartPayload[] utilities;
            public PartPayload[] noseWeapons;
            public PartPayload[] hullWeapons;
            public FireModePayload[] fireModes;
        }
        public sealed class ArmorPayload
        {
            public string material;
            public int layers;
            public ArmorPayload(string material, int layers) { this.material = material; this.layers = layers; }
        }
        public sealed class PartPayload { public string name; public int slot; }
        public sealed class FireModePayload { public int slot; public int mode; }
    }
}
