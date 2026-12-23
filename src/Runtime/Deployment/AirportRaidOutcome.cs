using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using PavonisInteractive.TerraInvicta;

namespace CarrierOperations.Runtime.Deployment
{
    [HarmonyPatch(typeof(TISpaceCombatState), "EndCombatForStrategyGame")]
    internal static class AirportRaidOutcome
    {
        public static void DetermineWinner(TISpaceCombatState combat)
        {
            combat.SetWinnerAndLoser();
            // Native STO-only victory destroys the defeated station on Earth.
            // Apply that same post-acceptance rule to a real mod-airport raid at
            // any supported orbit; simulations and ordinary warships are untouched.
            if (Main.Active && CarrierDeployment.SuccessfulAirportOnlyRaid(combat)) combat.autoDestroyHab = true;
        }
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            MethodInfo original = AccessTools.Method(typeof(TISpaceCombatState), "SetWinnerAndLoser");
            MethodInfo replacement = AccessTools.Method(typeof(AirportRaidOutcome), "DetermineWinner");
            int count = 0;
            foreach (CodeInstruction instruction in instructions)
            {
                if (instruction.Calls(original))
                {
                    CodeInstruction replaced = new CodeInstruction(OpCodes.Call, replacement);
                    replaced.labels.AddRange(instruction.labels); replaced.blocks.AddRange(instruction.blocks);
                    yield return replaced; count++;
                }
                else yield return instruction;
            }
            if (count != 1) throw new MissingMethodException("Native postcombat winner anchor changed.");
        }
    }
}
