using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Text;
using CarrierOperations.Runtime.Inventory;
using HarmonyLib;
using PavonisInteractive.TerraInvicta;
using UnityEngine;

namespace CarrierOperations.Runtime.Designer
{
    // Render-frame cache only: no cached result may authorize publication or payment.
    // Raw draft fields detect same-frame edits; campaign and publication epochs
    // invalidate changes that can happen without a different draft dataName.
    internal static class DesignerEvaluationCache
    {
        private sealed class Entry
        {
            internal int Frame, DesignCount;
            internal long InventoryRevision, Epoch;
            internal TIFactionState Faction;
            internal string Signature, Reason;
            internal CarrierBlueprint Quote;
            internal bool Valid;
        }
        private static readonly ConditionalWeakTable<TISpaceShipTemplate, Entry> Quotes =
            new ConditionalWeakTable<TISpaceShipTemplate, Entry>();
        private static readonly ConditionalWeakTable<TISpaceShipTemplate, Entry> Aircraft =
            new ConditionalWeakTable<TISpaceShipTemplate, Entry>();
        private static long epoch;
        internal static long Epoch { get { return epoch; } }
        internal static void Invalidate() { epoch++; }

        private static bool Matches(Entry entry, TISpaceShipTemplate design, TIFactionState faction, string signature)
        {
            return entry.Frame == Time.frameCount && entry.InventoryRevision == CarrierInventory.Revision &&
                entry.Epoch == epoch && entry.Faction == faction && entry.Signature == signature &&
                entry.DesignCount == (faction == null ? 0 : faction.shipDesigns.Count);
        }
        private static void Stamp(Entry entry, TIFactionState faction, string signature)
        {
            entry.Frame = Time.frameCount; entry.InventoryRevision = CarrierInventory.Revision;
            entry.Epoch = epoch; entry.Faction = faction; entry.Signature = signature;
            entry.DesignCount = faction == null ? 0 : faction.shipDesigns.Count;
        }
        internal static CarrierBlueprint Quote(TISpaceShipTemplate design, TIFactionState faction, out string reason)
        {
            reason = null;
            if (!CarrierInventory.HasHangars(design)) return null;
            string signature = Signature(design);
            Entry entry = Quotes.GetValue(design, delegate(TISpaceShipTemplate ignored) { return new Entry { Frame = -1 }; });
            if (!Matches(entry, design, faction, signature))
            {
                using (UI.AviationPerformance.Measure("designer.quote"))
                {
                    entry.Quote = null; entry.Reason = null;
                    try
                    {
                        CarrierBlueprint quote = CarrierInventory.QuoteBlueprint(design, faction);
                        CarrierInventory.Validate(new InventoryDocument {
                            schemaVersion = 1, blueprints = new List<CarrierBlueprint> { quote }
                        });
                        entry.Quote = quote;
                    }
                    catch (Exception error) { entry.Reason = error.Message; }
                    Stamp(entry, faction, signature);
                }
            }
            else UI.AviationPerformance.Count("designer.quote-hit");
            reason = entry.Reason;
            return entry.Quote;
        }
        internal static bool CanPublish(TIFactionState faction, TISpaceShipTemplate design)
        {
            if (design == null) return false;
            string signature = Signature(design);
            Entry entry = Aircraft.GetValue(design, delegate(TISpaceShipTemplate ignored) { return new Entry { Frame = -1 }; });
            if (!Matches(entry, design, faction, signature))
            {
                using (UI.AviationPerformance.Measure("designer.aircraft-validation"))
                    entry.Valid = AircraftDesignLibrary.CanPublish(faction, design);
                Stamp(entry, faction, signature);
            }
            else UI.AviationPerformance.Count("designer.aircraft-validation-hit");
            return entry.Valid;
        }

        // Length-prefixed names avoid ambiguous delimiters; no JSON, native
        // computed getters, hash collisions or dependency on mutable dataName alone.
        internal static string Signature(TISpaceShipTemplate design)
        {
            if (design == null) return "null";
            StringBuilder text = new StringBuilder();
            Text(text, design.dataName); Text(text, design.hullName); Text(text, design.driveName);
            Text(text, design.powerPlantName); Text(text, design.radiatorName);
            Number(text, design.refitIteration); Number(text, design.propellantTanks);
            Number(text, design.hullAppearanceIndex); Number(text, (int)design.role);
            Text(text, design.noseArmor.materialName); Number(text, design.noseArmor.armorValue);
            Text(text, design.lateralArmor.materialName); Number(text, design.lateralArmor.armorValue);
            Text(text, design.tailArmor.materialName); Number(text, design.tailArmor.armorValue);
            Parts(text, design.moduleTemplateEntries); Parts(text, design.noseWeaponTemplateEntries);
            Parts(text, design.hullWeaponTemplateEntries);
            if (design.fireModeTemplateEntries == null) text.Append("null;");
            else foreach (FireModeDataTemplateEntry mode in design.fireModeTemplateEntries)
            { Number(text, mode.slot); Number(text, (int)mode.fireMode); }
            return text.ToString();
        }
        internal static void Parts(StringBuilder text, IEnumerable<ModuleDataTemplateEntry> parts)
        {
            if (parts == null) { text.Append("null;"); return; }
            text.Append('[');
            foreach (ModuleDataTemplateEntry part in parts) { Number(text, part.slot); Text(text, part.moduleName); }
            text.Append(']');
        }
        internal static void Text(StringBuilder text, string value)
        { if (value == null) text.Append("-1:"); else text.Append(value.Length).Append(':').Append(value); }
        internal static void Number(StringBuilder text, int value) { text.Append(value).Append(';'); }
    }

    // Standard publication or research may change the draft's hangar complement
    // inside the same frame. Other economic changes expire at the frame boundary.
    [HarmonyPatch(typeof(TIFactionState), "SaveShipDesign")]
    internal static class DesignerPublishedStandardInvalidation
    { private static void Postfix() { DesignerEvaluationCache.Invalidate(); } }
    [HarmonyPatch(typeof(TIFactionState), "OnProjectComplete")]
    internal static class DesignerResearchInvalidation
    { private static void Postfix() { DesignerEvaluationCache.Invalidate(); } }
}
