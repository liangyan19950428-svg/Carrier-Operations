using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using CarrierOperations.Core;
using CarrierOperations.Runtime.Hangars;
using CarrierOperations.Runtime.Persistence;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using PavonisInteractive.TerraInvicta;

namespace CarrierOperations.Runtime.Inventory
{
    /// <summary>
    /// Native caches always retain the bare ship. Published blueprints add a full
    /// paid complement to design quotes; entity getters substitute real inventory.
    /// No getter changes, grants, repairs or replaces an aircraft.
    /// </summary>
    public static class CarrierEconomics
    {
        private sealed class SimulatedPayload
        {
            internal double Mass;
        }

        private static Dictionary<int, int> missionControlPerPair = new Dictionary<int, int>();
        private static readonly ConditionalWeakTable<TISpaceShipState, SimulatedPayload> Simulation =
            new ConditionalWeakTable<TISpaceShipState, SimulatedPayload>();
        private static readonly MethodInfo SetCurrentMass =
            AccessTools.PropertySetter(typeof(TISpaceShipState), "currentMass_kg");
        private static readonly MethodInfo SetMissionControl =
            AccessTools.PropertySetter(typeof(TISpaceShipState), "missionControlConsumption");

        public static void Initialize(string rulesPath)
        {
            JObject rules = JObject.Parse(File.ReadAllText(rulesPath));
            if ((int?)rules["schemaVersion"] != 1 || !(rules["hangarPairs"] is JArray))
                throw new InvalidDataException("Unsupported carrier content rules.");
            Dictionary<int, int> configured = new Dictionary<int, int>();
            foreach (JToken pair in (JArray)rules["hangarPairs"])
            {
                JToken tierToken = pair["tier"], controlToken = pair["missionControlPerPair"];
                if (tierToken == null || tierToken.Type != JTokenType.Integer ||
                    controlToken == null || controlToken.Type != JTokenType.Integer)
                    throw new InvalidDataException("Hangar tier and missionControlPerPair must be integers.");
                int tier = (int)tierToken, control = (int)controlToken;
                if (tier < 1 || tier > 4 || control < 0 || control > 128 || configured.ContainsKey(tier) ||
                    (string)pair["hangarId"] != "CO_HangarT" + tier ||
                    (string)pair["serviceId"] != "CO_HangarServiceT" + tier)
                    throw new InvalidDataException("Invalid hangar mission control rule.");
                configured.Add(tier, control);
            }
            if (configured.Count != 4) throw new InvalidDataException("All four hangar MC tiers are required.");
            missionControlPerPair = configured;
        }

        /// <summary>Content-defined overhead; all current aircraft hangars use zero additional MC.</summary>
        public static int BlueprintMissionControl(TISpaceShipTemplate design)
        {
            if (!Main.Active || !CarrierInventory.HasHangars(design)) return 0;
            List<int> slots = HangarDesigner.Slots(design);
            Dictionary<int, List<ModuleDataTemplateEntry>> entries = design.moduleTemplateEntries
                .GroupBy(entry => entry.slot).ToDictionary(group => group.Key, group => group.ToList());
            int total = 0;
            foreach (int slot in slots)
            {
                List<ModuleDataTemplateEntry> modules;
                if (!entries.TryGetValue(slot, out modules) || modules.Count != 1) continue;
                bool service;
                int tier = HangarPairLayout.Tier(modules[0].moduleName, out service);
                // Exactly once per real four-aircraft hangar; old zero-mass
                // service placeholders never create capacity or overhead.
                if (tier == 0 || service) continue;
                int required;
                if (!missionControlPerPair.TryGetValue(tier, out required))
                    throw new InvalidOperationException("Carrier mission control rules are not initialized.");
                total = checked(total + required);
            }
            return total;
        }

        internal static bool Applies(TISpaceShipTemplate design)
        {
            return Main.Active && CarrierSaveIntegration.IsInventoryLoaded && CarrierInventory.HasHangars(design);
        }

        internal static CarrierBlueprint Quote(TISpaceShipTemplate design)
        {
            if (!Applies(design)) return null;
            CarrierBlueprint saved = CarrierInventory.PeekBlueprint(design.dataName);
            if (saved != null) return saved;
            // Partially edited designs may not yet have a valid hangar or published
            // aircraft. Native UI must remain usable; save and queue gates reject it.
            string reason;
            return Designer.DesignerEvaluationCache.Quote(design, design.designingFaction, out reason);
        }

        internal static double TemplatePayload(TISpaceShipTemplate design)
        {
            CarrierBlueprint quote = Quote(design);
            return quote == null ? 0.0 : quote.hangars.Sum(hangar =>
                hangar.aircraft.wetMassTons * HangarState.Capacity);
        }

        internal static double ActualPayload(TISpaceShipState ship)
        {
            if (ship == null || !Applies(ship.template)) return 0.0;
            SimulatedPayload simulated;
            if (ship.isDummy && Simulation.TryGetValue(ship, out simulated)) return simulated.Mass;
            CarrierComplement complement = CarrierInventory.PeekComplement(ship.ID.ToString());
            return complement == null ? 0.0 : complement.hangars.Sum(hangar =>
                hangar.aircraft.Where(aircraft => !aircraft.requiresRebuild &&
                    !aircraft.launched).Sum(aircraft =>
                        aircraft.installed.wetMassTons - aircraft.installed.propellantMassTons *
                        (1.0 - aircraft.propellantFraction)));
        }

        internal static int ActualMissionControl(TISpaceShipState ship)
        {
            // Current content sets every hangar's additional MC to zero. The
            // carrier hull remains responsible for strategic mission control.
            // Aircraft state never adds another charge to that hull cost.
            return ship == null ? 0 : BlueprintMissionControl(ship.template);
        }

        internal static double PayloadDifference(TISpaceShipState ship)
        {
            return ship == null || !Applies(ship.template) ? 0.0 :
                ActualPayload(ship) - TemplatePayload(ship.template);
        }

        internal static void AddConstructionCost(TISpaceShipTemplate design, ref TIResourcesCost result)
        {
            CarrierBlueprint quote = Quote(design);
            if (quote == null) return;
            // Never mutate the native cached quote or an object shared with a queue.
            TIResourcesCost augmented = new TIResourcesCost(result);
            foreach (HangarBlueprint hangar in quote.hangars)
                foreach (KeyValuePair<string, double> resource in hangar.aircraft.resources)
                {
                    FactionResource kind;
                    if (!Enum.TryParse(resource.Key, false, out kind) || !TIResourcesCost.spaceResources.Contains(kind))
                        throw new InvalidOperationException("Invalid frozen aircraft resource: " + resource.Key);
                    augmented.AddCost(kind, (float)(resource.Value * HangarState.Capacity));
                }
            // The initial complement is assembled during the carrier's normal
            // construction. Preserve native duration (including Earth transit)
            // and all per-aircraft work snapshots used by airports and repairs.
            result = augmented;
        }

        internal static void RebuildCurrentMass(TISpaceShipState ship)
        {
            if (ship == null || !Applies(ship.template)) return;
            // currentMass is serialized and otherwise changes only with fuel. A
            // refreshed ledger must reconstruct it, not accumulate a mass delta.
            double mass = ship.dryMass_kg + ship.propellant_tons * 1000.0;
            if (Double.IsNaN(mass) || Double.IsInfinity(mass) || mass <= 0.0 || mass > Single.MaxValue)
                throw new InvalidOperationException("Invalid carrier mass after inventory update.");
            SetCurrentMass.Invoke(ship, new object[] { (float)mass });
        }

        public static void RefreshShip(TISpaceShipState ship)
        {
            if (ship == null || !Applies(ship.template)) return;
            RebuildCurrentMass(ship);
            ship.SetMissionControlConsumption();
            ship.UpdatePropulsionValues();
        }

        internal static void AddMissionControl(TISpaceShipState ship)
        {
            if (!Main.Active || ship == null || !CarrierInventory.HasHangars(ship.template)) return;
            int value = checked(ship.missionControlConsumption + ActualMissionControl(ship));
            SetMissionControl.Invoke(ship, new object[] { value });
            if (ship.faction != null && !ship.isDummy) ship.faction.SetMissionControlUsageDataDirty();
        }

        internal static void CopySimulationPayload(TISpaceShipState target, TISpaceShipState original)
        {
            if (target == null || original == null || !target.isDummy || !Applies(original.template)) return;
            // Native auto-resolution creates dummy ships. The ledger is exclusively
            // keyed by real IDs; dummy copies receive a read-only mass snapshot.
            Simulation.Remove(target);
            Simulation.Add(target, new SimulatedPayload {
                Mass = ActualPayload(original)
            });
        }

        internal static void InitializeDesignSimulation(TISpaceShipState ship)
        {
            if (ship == null || !ship.isDummy || !Applies(ship.template)) return;
            Simulation.Remove(ship);
            Simulation.Add(ship, new SimulatedPayload {
                Mass = TemplatePayload(ship.template)
            });
            // A dummy used to evaluate a blueprint represents its full loadout.
            // BecomeCopyOf subsequently replaces this with an entity's real load.
            RefreshShip(ship);
        }

        // The extra ship argument is inserted at the four verified template-mass
        // reads in UpdatePropulsionValues. Ordinary ships retain the original call.
        public static float PropulsionWetKg(TISpaceShipTemplate design, TISpaceShipState ship)
        {
            return Applies(design) ? (float)ship.wetMass_kg : design.wetMass_kg;
        }
        public static float PropulsionWetTons(TISpaceShipTemplate design, TISpaceShipState ship)
        {
            return Applies(design) ? (float)ship.wetMass_tons : design.wetMass_tons;
        }
        public static float PropulsionDryTons(TISpaceShipTemplate design, bool forceUpdate, TISpaceShipState ship)
        {
            return Applies(design) ? (float)ship.dryMass_tons : design.dryMass_tons(forceUpdate);
        }
    }

    [HarmonyPatch(typeof(TISpaceShipTemplate), "dryMass_tons")]
    internal static class CarrierTemplatePayloadMass
    {
        private static void Postfix(TISpaceShipTemplate __instance, ref float __result)
        {
            __result += (float)CarrierEconomics.TemplatePayload(__instance);
        }
    }

    [HarmonyPatch]
    internal static class CarrierActualPayloadMass
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.PropertyGetter(typeof(TISpaceShipState), "dryMass_kg");
            yield return AccessTools.PropertyGetter(typeof(TISpaceShipState), "wetMass_kg");
            yield return AccessTools.PropertyGetter(typeof(TISpaceShipState), "dryMass_tons");
            yield return AccessTools.PropertyGetter(typeof(TISpaceShipState), "wetMass_tons");
        }
        private static void Postfix(TISpaceShipState __instance, MethodBase __originalMethod, ref double __result)
        {
            double difference = CarrierEconomics.PayloadDifference(__instance);
            __result += __originalMethod.Name.EndsWith("_kg", StringComparison.Ordinal) ? difference * 1000.0 : difference;
        }
    }

    [HarmonyPatch(typeof(TISpaceShipTemplate), "spaceResourceConstructionCost")]
    internal static class CarrierCompleteConstructionQuote
    {
        private static void Postfix(TISpaceShipTemplate __instance, ref TIResourcesCost __result)
        {
            CarrierEconomics.AddConstructionCost(__instance, ref __result);
        }
    }

    [HarmonyPatch(typeof(TISpaceShipState), "SetMissionControlConsumption")]
    internal static class CarrierAircraftMissionControl
    {
        private static void Postfix(TISpaceShipState __instance) { CarrierEconomics.AddMissionControl(__instance); }
    }

    [HarmonyPatch(typeof(TIFactionState), "GetFutureMissionControlfromUnderConstructionShips")]
    internal static class CarrierFutureMissionControl
    {
        private static void Postfix(TIFactionState __instance, bool onlyPaidShips, ref int __result)
        {
            if (!Main.Active) return;
            // Exactly mirror the native inclusion rule. Native code adds only hull
            // MC, so this postfix contributes only the fixed complete-pair overhead.
            foreach (List<ShipConstructionQueueItem> queue in __instance.nShipyardQueues.Values.ToList())
                foreach (ShipConstructionQueueItem item in queue)
                    if ((!onlyPaidShips || item.costPaid) && (!item.isRefit || item.originalSpaceShipState == null))
                        __result = checked(__result + CarrierEconomics.BlueprintMissionControl(item.shipDesign));
        }
    }

    [HarmonyPatch(typeof(TISpaceFleetState), "RawMissionControlConsumption")]
    internal static class CarrierRawFleetMissionControl
    {
        private static void Postfix(TISpaceFleetState __instance, ref int __result)
        {
            if (!Main.Active) return;
            foreach (TISpaceShipState ship in __instance.ships)
                __result = checked(__result + CarrierEconomics.BlueprintMissionControl(ship.template));
        }
    }

    [HarmonyPatch(typeof(FleetsScreenController), "UpdateShipDesignDataPanelAndImage")]
    internal static class CarrierDesignMissionControlDisplay
    {
        private static void Postfix(FleetsScreenController __instance)
        {
            TISpaceShipTemplate design = __instance.newShipTemplate;
            if (!Main.Active || !CarrierInventory.HasHangars(design) || __instance.designerMaintenanceCostText == null)
                return;
            __instance.designerMaintenanceCostText.SetText(Loc.T("UI.Fleets.MaintenanceCostValue",
                TemplateManager.global.missionControlInlineSpritePath,
                checked(design.hullTemplate.missionControl + CarrierEconomics.BlueprintMissionControl(design)),
                TemplateManager.global.moneyInlineSpritePath, 0f - design.GetMonthlyExpenses(FactionResource.Money)));
        }
    }

    [HarmonyPatch(typeof(TISpaceShipState), "BecomeCopyOf")]
    internal static class CarrierSimulationPayload
    {
        private static void Postfix(TISpaceShipState __instance, TISpaceShipState shipToCopy)
        {
            CarrierEconomics.CopySimulationPayload(__instance, shipToCopy);
        }
    }

    [HarmonyPatch(typeof(TISpaceShipTemplate), "CreateDummyShip")]
    internal static class CarrierDesignSimulationPayload
    {
        private static void Postfix(TISpaceShipState __result)
        {
            CarrierEconomics.InitializeDesignSimulation(__result);
        }
    }

    [HarmonyPatch(typeof(TISpaceShipState), "UpdatePropulsionValues")]
    internal static class CarrierPropulsionPayload
    {
        private static void Prefix(TISpaceShipState __instance) { CarrierEconomics.RebuildCurrentMass(__instance); }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            MethodInfo wetKg = AccessTools.PropertyGetter(typeof(TISpaceShipTemplate), "wetMass_kg");
            MethodInfo wetTons = AccessTools.PropertyGetter(typeof(TISpaceShipTemplate), "wetMass_tons");
            MethodInfo dryTons = AccessTools.Method(typeof(TISpaceShipTemplate), "dryMass_tons");
            int kilograms = 0, wet = 0, dry = 0;
            List<CodeInstruction> result = new List<CodeInstruction>();
            foreach (CodeInstruction instruction in instructions)
            {
                string helper = null;
                if (instruction.Calls(wetKg)) { helper = "PropulsionWetKg"; kilograms++; }
                else if (instruction.Calls(wetTons)) { helper = "PropulsionWetTons"; wet++; }
                else if (instruction.Calls(dryTons)) { helper = "PropulsionDryTons"; dry++; }
                if (helper == null) { result.Add(instruction); continue; }
                CodeInstruction receiver = new CodeInstruction(OpCodes.Ldarg_0);
                receiver.labels.AddRange(instruction.labels);
                CodeInstruction call = new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(CarrierEconomics), helper));
                foreach (ExceptionBlock block in instruction.blocks)
                {
                    if (block.blockType == ExceptionBlockType.EndExceptionBlock) call.blocks.Add(block);
                    else receiver.blocks.Add(block);
                }
                result.Add(receiver);
                result.Add(call);
            }
            if (kilograms != 2 || wet != 1 || dry != 1)
                throw new InvalidOperationException("Carrier payload patch expected 2 wet-kg, 1 wet-ton and 1 dry-ton reads in UpdatePropulsionValues.");
            return result;
        }
    }
}
