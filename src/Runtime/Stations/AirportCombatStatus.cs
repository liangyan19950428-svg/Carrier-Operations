using System.Linq;
using CarrierOperations.Runtime.Persistence;
using HarmonyLib;
using PavonisInteractive.TerraInvicta;

namespace CarrierOperations.Runtime.Stations
{
    // Native hab.inCombat is not reset by either normal battle completion or
    // CancelCombat. Resolve actual pending/active combat references instead of
    // allowing that stale Boolean to permanently lock an airport or target.
    internal static class AirportCombatStatus
    {
        internal static bool IsEngaged(TIHabState hab)
        {
            if (!TIGameState.Valid(hab)) return false;
            if (!Main.Active || !CarrierSaveIntegration.IsCampaignReady) return hab.inCombat;
            // active=false is NOT sufficient: queued encounters have cachedHab
            // before InitializeCombat assigns hab. They must remain protected.
            return GameStateManager.IterateByClass<TISpaceCombatState>().Any(combat =>
                TIGameState.Valid(combat) && !combat.archived &&
                (combat.hab == hab || combat.cachedHab == hab));
        }

        internal static void AfterCompletion(TISpaceCombatState combat)
        {
            if (!Main.Active || !CarrierSaveIntegration.IsCampaignReady || combat == null) return;
            foreach (TIHabState hab in new[] { combat.hab, combat.cachedHab }.Where(h => h != null).Distinct())
            {
                // Only the just-completed encounter's stations are candidates.
                // A second queued or active encounter keeps the native flag set.
                if (!TIGameState.Valid(hab) || !hab.inCombat || IsEngaged(hab)) continue;
                hab.inCombat = false;
                Main.Log("[Airport sortie] Cleared completed station combat flag: " + hab.ID);
            }
        }
    }

    [HarmonyPatch(typeof(TISpaceCombatState), "EndCombatForStrategyGame")]
    internal static class AirportClearCompletedCombatFlag
    {
        [HarmonyPostfix, HarmonyPriority(Priority.Last)]
        private static void Postfix(TISpaceCombatState __instance)
        { AirportCombatStatus.AfterCompletion(__instance); }
    }

    [HarmonyPatch(typeof(TISpaceCombatState), "CancelCombat")]
    internal static class AirportClearCancelledCombatFlag
    {
        [HarmonyPostfix, HarmonyPriority(Priority.Last)]
        private static void Postfix(TISpaceCombatState __instance)
        { AirportCombatStatus.AfterCompletion(__instance); }
    }
}
