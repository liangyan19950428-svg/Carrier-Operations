using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using PavonisInteractive.TerraInvicta;

namespace CarrierOperations.Runtime.Deployment
{
    [HarmonyPatch(typeof(TISpaceCombatState), "RecordShipDestroyed")]
    internal static class AircraftDebris
    {
        // Replace the single native increment, not the whole destruction
        // record. Normal return/cleanup never calls RecordShipDestroyed.
        public static void Record(TIOrbitState orbit, int change, TISpaceShipState ship)
        {
            if (Main.Active && ship != null && AircraftIdentity.Tier(ship.hull) > 0)
            {
                int amount = Core.AirportCombatRules.DestroyedAircraftDebris(true, TIUtilities.RandomFloatValue(), change);
                if (amount > 0) orbit.DestroyedAssetsChange(amount);
            }
            else orbit.DestroyedAssetsChange(change);
        }
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            MethodInfo original = AccessTools.Method(typeof(TIOrbitState), "DestroyedAssetsChange");
            MethodInfo replacement = AccessTools.Method(typeof(AircraftDebris), "Record");
            int count = 0;
            foreach (CodeInstruction instruction in instructions)
            {
                if (!instruction.Calls(original)) { yield return instruction; continue; }
                CodeInstruction ship = new CodeInstruction(OpCodes.Ldarg_1);
                ship.labels.AddRange(instruction.labels); ship.blocks.AddRange(instruction.blocks);
                yield return ship;
                yield return new CodeInstruction(OpCodes.Call, replacement);
                count++;
            }
            if (count != 1) throw new MissingMethodException("Native destroyed-ship debris increment changed.");
        }
    }
}
