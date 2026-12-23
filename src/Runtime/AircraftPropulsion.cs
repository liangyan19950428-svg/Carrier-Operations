using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using PavonisInteractive.TerraInvicta;
using UnityEngine;

namespace CarrierOperations.Runtime
{
    public static class AircraftPropulsion
    {
        public static float TankMassTons(TISpaceShipTemplate ship)
        {
            return Main.Active && ship != null && AircraftIdentity.Tier(ship.hullTemplate) != 0
                ? Main.Settings.AircraftTankMassTons : 100f;
        }

        public static float DestroyedTankMassTons(TISpaceShipState ship)
        {
            return -TankMassTons(ship == null ? null : ship.template);
        }

        public static TIResourcesCost RefuelBatchCost(TISpaceShipTemplate ship, TIFactionState faction,
            float nativeBatchFraction)
        {
            if (!Main.Active || AircraftIdentity.Tier(ship.hullTemplate) == 0)
                return ship.singlePropellantTankCost(faction, nativeBatchFraction);
            // The fleet requests batches of up to 100 tons. Its fraction describes
            // that batch, not a physical aircraft tank. Keep its boost/mixed-cost path.
            return ship.driveTemplate.GetPerTankPropellantMaterials(faction)
                .ToResourcesCost(100f * nativeBatchFraction * TemplateManager.global.spaceResourceToTons);
        }

        public static bool IsUncrewedAircraft(TISpaceShipTemplate ship)
        {
            return Main.Active && ship != null && AircraftIdentity.Tier(ship.hullTemplate) == 4
                && ship.crewBillets == 0;
        }

        // Alter only the verified tank-size literal inside these named methods.
        // All ordinary ships still return exactly the original 100 tons.
        internal static IEnumerable<CodeInstruction> ReplaceTankLiteral(
            IEnumerable<CodeInstruction> instructions, MethodBase original, float literal,
            MethodInfo replacement, int expected)
        {
            List<CodeInstruction> result = new List<CodeInstruction>();
            int found = 0;
            foreach (CodeInstruction instruction in instructions)
            {
                if (instruction.opcode == OpCodes.Ldc_R4 && (float)instruction.operand == literal)
                {
                    CodeInstruction receiver = new CodeInstruction(OpCodes.Ldarg_0);
                    receiver.labels.AddRange(instruction.labels);
                    CodeInstruction call = new CodeInstruction(OpCodes.Call, replacement);
                    foreach (ExceptionBlock block in instruction.blocks)
                    {
                        if (block.blockType == ExceptionBlockType.EndExceptionBlock) call.blocks.Add(block);
                        else receiver.blocks.Add(block);
                    }
                    result.Add(receiver);
                    result.Add(call);
                    found++;
                }
                else result.Add(instruction);
            }
            if (found != expected)
                throw new InvalidOperationException("Tank patch expected " + expected + " literal(s) in " +
                    original.DeclaringType.FullName + "." + original.Name + " but found " + found +
                    ". Unsupported game version or conflicting patch.");
            return result;
        }
    }

    [HarmonyPatch]
    internal static class AircraftTemplateTankSize
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.PropertyGetter(typeof(TISpaceShipTemplate), "propellantMass_tons");
            yield return AccessTools.Method(typeof(TISpaceShipTemplate), "singlePropellantTankCost");
            yield return AccessTools.Method(typeof(TISpaceShipTemplate), "propellantTanksBuildCost",
                new Type[] { typeof(TIFactionState) });
            yield return AccessTools.Method(typeof(TISpaceShipTemplate), "GetIdealPropellentTankCount",
                new Type[] { typeof(float), typeof(float).MakeByRefType(), typeof(float), typeof(float) });
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions,
            MethodBase __originalMethod)
        {
            return AircraftPropulsion.ReplaceTankLiteral(instructions, __originalMethod, 100f,
                AccessTools.Method(typeof(AircraftPropulsion), "TankMassTons"), 1);
        }
    }

    [HarmonyPatch]
    internal static class AircraftDamagedTankSize
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(TISpaceShipState), "ApplyInternalDamage");
            yield return AccessTools.Method(typeof(TISpaceShipState), "ApplyInternalRadiationDamage");
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions,
            MethodBase __originalMethod)
        {
            return AircraftPropulsion.ReplaceTankLiteral(instructions, __originalMethod, -100f,
                AccessTools.Method(typeof(AircraftPropulsion), "DestroyedTankMassTons"), 1);
        }
    }

    [HarmonyPatch(typeof(TISpaceShipState), "GetPreferredPropellantTankCost")]
    internal static class AircraftRefuelingQuote
    {
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            MethodInfo target = AccessTools.Method(typeof(TISpaceShipTemplate), "singlePropellantTankCost");
            MethodInfo replacement = AccessTools.Method(typeof(AircraftPropulsion), "RefuelBatchCost");
            List<CodeInstruction> result = new List<CodeInstruction>();
            int found = 0;
            foreach (CodeInstruction instruction in instructions)
            {
                if (instruction.Calls(target))
                {
                    instruction.opcode = OpCodes.Call;
                    instruction.operand = replacement;
                    found++;
                }
                result.Add(instruction);
            }
            if (found != 1) throw new InvalidOperationException("Unexpected native refueling quote implementation.");
            return result;
        }
    }

    [HarmonyPatch(typeof(TISpaceShipTemplate), "get_baseCombatAcceleration_mps2")]
    internal static class UncrewedDesignCombatAcceleration
    {
        private static bool Prefix(TISpaceShipTemplate __instance, ref float __result)
        {
            if (!AircraftPropulsion.IsUncrewedAircraft(__instance)) return true;
            __result = __instance.wetMass_kg <= 0f ? 0f :
                Mathf.Min(__instance.baseCombatThrust_N / __instance.wetMass_kg,
                    Main.Settings.UncrewedCombatLimitG * 9.80665f);
            return false;
        }
    }

    [HarmonyPatch(typeof(TISpaceShipState), "get_maxCombatAccleration_g")]
    internal static class UncrewedShipCombatLimit
    {
        private static bool Prefix(TISpaceShipState __instance, ref float __result)
        {
            if (!AircraftPropulsion.IsUncrewedAircraft(__instance.template)) return true;
            __result = Main.Settings.UncrewedCombatLimitG;
            return false;
        }
    }

    [HarmonyPatch(typeof(TISpaceShipTemplate), "get_maxAngularVelocity_mps")]
    internal static class UncrewedAngularLimit
    {
        private static bool Prefix(TISpaceShipTemplate __instance, ref float __result)
        {
            if (!AircraftPropulsion.IsUncrewedAircraft(__instance)) return true;
            // Preserve the native rotational limit formula; substitute only the T4
            // structural acceleration ceiling. Actual angular acceleration stays physical.
            __result = Mathf.Sqrt(Main.Settings.UncrewedCombatLimitG * 9.80665f *
                0.5f * __instance.hullTemplate.length_m);
            return false;
        }
    }
}
