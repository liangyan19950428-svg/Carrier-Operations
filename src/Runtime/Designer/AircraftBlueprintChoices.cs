using System;
using System.Collections.Generic;
using System.Linq;
using CarrierOperations.Runtime.Inventory;
using CarrierOperations.Runtime.UI;
using PavonisInteractive.TerraInvicta;

namespace CarrierOperations.Runtime.Designer
{
    // A label is presentation only. Quotes and orders always bind native identity,
    // immutable revision and frozen payload, never a translated/display name.
    internal static class AircraftBlueprintChoices
    {
        internal static string Label(TISpaceShipTemplate design)
        {
            if (design == null) return AviationText.Choose("无可用图纸", "No available design");
            return design.displayName + " · " + AviationText.FighterShort(AircraftDesignLibrary.Tier(design)) +
                AviationText.Choose(" · 版本 ", " · revision ") + design.refitIteration;
        }
        internal static TISpaceShipTemplate Resolve(TIFactionState faction, string id)
        {
            TISpaceShipTemplate design = faction == null ? null : faction.shipDesigns.FirstOrDefault(d => d.dataName == id);
            if (design == null || !AircraftDesignLibrary.CanPublish(faction, design))
                throw new InvalidOperationException(AviationText.Choose("所选图纸已不可用，请重新选择。", "The selected design is unavailable. Select a design again."));
            return design;
        }
        internal static bool IsCurrent(TIFactionState faction, TISpaceShipTemplate design)
        {
            TISpaceShipTemplate current = AircraftDesignLibrary.Current(faction, AircraftDesignLibrary.Tier(design));
            return current != null && current.dataName == design.dataName;
        }
        internal static List<TISpaceShipTemplate> Current(TIFactionState faction, int minimumTier, int maximumTier)
        {
            List<TISpaceShipTemplate> result = new List<TISpaceShipTemplate>();
            for (int tier = Math.Max(1, minimumTier); tier <= Math.Min(4, maximumTier); tier++)
            {
                TISpaceShipTemplate design = AircraftDesignLibrary.Current(faction, tier);
                if (design != null && DesignerEvaluationCache.CanPublish(faction, design)) result.Add(design);
            }
            return result;
        }
        internal static List<TISpaceShipTemplate> Construction(TIFactionState faction, CarrierComplement owner, int maximumTier)
        {
            List<TISpaceShipTemplate> result = Current(faction, 1, maximumTier);
            if (owner == null) return result;
            HashSet<int> types = new HashSet<int>(owner.hangars.Select(h => h.tier));
            result.RemoveAll(d => !types.Contains(AircraftDesignLibrary.Tier(d)));
            // Keep exactly the old designs that have empty berths to replenish.
            // This is not a second active-standard library or a full history menu.
            foreach (string id in owner.hangars.SelectMany(h => h.aircraft).Where(a => a.requiresRebuild)
                .Select(a => a.installed.nativeDesignId).Distinct())
            {
                TISpaceShipTemplate design = faction.shipDesigns.FirstOrDefault(d => d.dataName == id);
                if (design != null && AircraftDesignLibrary.Tier(design) <= maximumTier &&
                    !result.Any(d => d.dataName == id) && DesignerEvaluationCache.CanPublish(faction, design)) result.Add(design);
            }
            return result;
        }
    }
}
