using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using CarrierOperations.Runtime.Inventory;
using CarrierOperations.Runtime.Persistence;
using CarrierOperations.Runtime.Stations;
using HarmonyLib;
using PavonisInteractive.TerraInvicta;
using UnityEngine;

namespace CarrierOperations.Runtime.Deployment
{
    internal static class StationCombatHosting
    {
        private static readonly Dictionary<TISpaceCombatState, List<TISpaceFleetState>> hosts =
            new Dictionary<TISpaceCombatState, List<TISpaceFleetState>>();
        private static readonly MethodInfo CachedFleet = AccessTools.PropertySetter(typeof(TISpaceCombatState), "cachedFleet2");
        private static readonly FieldInfo DummyFleets = AccessTools.Field(typeof(TISpaceCombatState), "dummyFleetStates");

        internal static void ValidateApi()
        {
            if (CachedFleet == null || DummyFleets == null || DummyFleets.FieldType != typeof(List<TISpaceFleetState>))
                throw new MissingMemberException("Native airport fleet API changed.");
        }
        private static void Track(TISpaceCombatState combat, TISpaceFleetState fleet)
        {
            List<TISpaceFleetState> list;
            if (!hosts.TryGetValue(combat, out list)) { list = new List<TISpaceFleetState>(); hosts.Add(combat, list); }
            if (!list.Contains(fleet)) list.Add(fleet);
            List<TISpaceFleetState> native = (List<TISpaceFleetState>)DummyFleets.GetValue(combat);
            if (!native.Contains(fleet)) native.Add(fleet);
        }
        internal static void Prepare(TISpaceCombatState combat, TISpaceFleetState attacker, TIHabState hab,
            ref TISpaceFleetState defender)
        {
            if (!Main.Active || !CarrierSaveIntegration.IsCampaignReady || GameControl.control.skirmishMode || combat == null) return;
            TIOrbitState orbit = hab != null ? hab.ref_orbit : attacker == null ? null : attacker.ref_orbit;
            if (attacker != null && attacker.dummyFleet && AirportSortieScope.InRangeModules(orbit, attacker.faction).Any(AirportSortieScope.Ready))
                Track(combat, attacker);
            if (!TIGameState.Valid(hab) || hab.IsBase || orbit == null ||
                (defender != null && defender.faction != hab.faction) ||
                !AirportSortieScope.InRangeModules(orbit, hab.faction).Any(AirportSortieScope.Ready)) return;
            if (defender != null && !defender.dummyFleet) return;
            if (defender == null)
            {
                defender = TISpaceFleetState.CreateAtRunTime(hab.faction, new List<TISpaceShipState>(),
                    orbit, null, null, theft: false, spawnedFighters: true);
                defender.dummyFleet = true;
                Track(combat, defender);
                foreach (TIFactionState faction in GameStateManager.AllFactions()) defender.ForceDisplayName(faction, hab.displayName + UI.AviationText.T(" 航空支援队"));
                CachedFleet.Invoke(combat, new object[] { defender });
            }
            else Track(combat, defender);
        }

        // Used only at the one precombat defense test, never when creating armed
        // station controllers. A selected, paid fighter wave can defend a station
        // without pretending the civilian hangar has four native turret mounts.
        public static List<TIHabModuleState> PrecombatDefenses(TIHabState hab, TISpaceCombatState combat)
        {
            List<TIHabModuleState> result = hab.ActiveCombatModules();
            if (result.Count != 0 || !Main.Active || !CarrierDeployment.HasStationPlan(combat, hab.faction)) return result;
            TIHabModuleState module = StationHangars.BattleModules(combat).FirstOrDefault(m => m.ref_faction == hab.faction);
            return module == null ? result : new List<TIHabModuleState> { module };
        }

        internal static bool PreserveFleet(TISpaceFleetState fleet)
        {
            // Rejecting autoresolve removes its temporary fighters before a
            // tactical re-entry. Do not let the last fighter disband its host.
            return Main.Active && fleet != null && fleet.dummyFleet && hosts.Values.Any(list => list.Contains(fleet));
        }

        internal static void Release(TISpaceCombatState combat)
        {
            List<TISpaceFleetState> fleets;
            if (combat == null || CarrierDeployment.HasDeployment(combat) || !hosts.TryGetValue(combat, out fleets)) return;
            hosts.Remove(combat);
            foreach (TISpaceFleetState fleet in fleets)
                if (TIGameState.Valid(fleet) && fleet.dummyFleet && fleet.ships.Count == 0) fleet.Disband();
        }

        internal static void CancelFailedInitialization(TISpaceCombatState combat)
        {
            if (combat == null) return;
            try { CarrierDeployment.Finish(combat, true); }
            catch (Exception error) { Main.Log("[Station aircraft] Failed initialization settlement pending: " + error); }
            // Release itself refuses while Finish retains an unsettled sortie.
            // Preserve the original initialization exception for the game log.
            try { Release(combat); }
            catch (Exception error) { Main.Log("[Station aircraft] Failed initialization host cleanup: " + error); }
        }

        internal static bool IsEmptyStationFleet(CombatFleetController controller)
        {
            if (!Main.Active || controller == null || controller.fleetState == null ||
                !controller.fleetState.dummyFleet || controller.fleetState.ships.Count != 0 ||
                controller.activeShipControllers == null || controller.activeShipControllers.Count != 0) return false;
            return hosts.Values.Any(list => list.Contains(controller.fleetState));
        }

        internal static bool EmptyStationCenter(CombatFleetController controller, out Vector3 position)
        {
            position = Vector3.zero;
            if (!IsEmptyStationFleet(controller)) return false;
            SpaceCombatManager manager = GameControl.spaceCombat;
            List<TISpaceFleetState> fleets;
            if (manager != null && manager.combatState != null &&
                hosts.TryGetValue(manager.combatState, out fleets) && fleets.Contains(controller.fleetState))
            {
                if (manager.habModelController != null && manager.combatState.hab != null &&
                    manager.combatState.hab.faction == controller.faction)
                    position = manager.habModelController.transform.position;
                else if (controller.FleetIndex == 1)
                    position = (Vector3)AccessTools.Field(typeof(SpaceCombatManager), "scaledSecondFleetOffset").GetValue(manager);
                if (!AircraftLaunchSafety.Finite(position)) position = Vector3.zero;
            }
            // Before ShowHab creates its combat transform, zero is a safe
            // placeholder. Empty native fleet averages instead produce NaN.
            return true;
        }

        internal static void ClearForCampaignLoad() { hosts.Clear(); AirportSortieSelection.Clear(); }
    }

    [HarmonyPatch(typeof(TISpaceCombatState), "InitializeCombat")]
    internal static class PrepareStationFighterFleet
    {
        private static void Prefix(TISpaceCombatState __instance, TISpaceFleetState fleet1, TIHabState hab, ref TISpaceFleetState fleet2)
        { StationCombatHosting.Prepare(__instance, fleet1, hab, ref fleet2); }
        private static void Postfix(TISpaceCombatState __instance, bool __result)
        { if (!__result) StationCombatHosting.Release(__instance); }
        private static Exception Finalizer(TISpaceCombatState __instance, Exception __exception)
        {
            if (__exception != null) StationCombatHosting.CancelFailedInitialization(__instance);
            return __exception;
        }
    }

    [HarmonyPatch(typeof(CombatFleetController), "UpdateAvgFleetManeuverabilityRatingPerCombatScore")]
    internal static class EmptyStationFleetManeuverability
    {
        private static bool Prefix(CombatFleetController __instance)
        {
            if (!StationCombatHosting.IsEmptyStationFleet(__instance)) return true;
            __instance.AvgFleetManeuverabilityRatingPerCombatScore = 0f;
            return false;
        }
    }

    [HarmonyPatch(typeof(CombatFleetController), "GetCenterOfMass")]
    internal static class EmptyStationFleetCenter
    {
        private static bool Prefix(CombatFleetController __instance, ref Vector3 __result)
        {
            Vector3 position;
            if (!StationCombatHosting.EmptyStationCenter(__instance, out position)) return true;
            __result = position;
            return false;
        }
    }

    [HarmonyPatch(typeof(CombatFleetController), "GetAveragePosition")]
    internal static class EmptyStationFleetAveragePosition
    {
        private static bool Prefix(CombatFleetController __instance, ref Vector3 __result)
        {
            Vector3 position;
            if (!StationCombatHosting.EmptyStationCenter(__instance, out position)) return true;
            __result = position;
            return false;
        }
    }

    [HarmonyPatch(typeof(TISpaceFleetState), "Disband")]
    internal static class KeepReservedStationFleetAlive
    {
        private static bool Prefix(TISpaceFleetState __instance) { return !StationCombatHosting.PreserveFleet(__instance); }
    }

    [HarmonyPatch(typeof(TISpaceCombatState), "HandlePrecombat")]
    internal static class StationFightersCountAsPrecombatDefense
    {
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            MethodInfo original = AccessTools.Method(typeof(TIHabState), "ActiveCombatModules");
            MethodInfo replacement = AccessTools.Method(typeof(StationCombatHosting), "PrecombatDefenses");
            int count = 0;
            foreach (CodeInstruction instruction in instructions)
            {
                if (instruction.Calls(original))
                {
                    CodeInstruction context = new CodeInstruction(OpCodes.Ldarg_0);
                    context.labels.AddRange(instruction.labels);
                    context.blocks.AddRange(instruction.blocks);
                    yield return context;
                    yield return new CodeInstruction(OpCodes.Call, replacement);
                    count++;
                }
                else yield return instruction;
            }
            if (count != 1) throw new MissingMethodException("Native precombat station defense branch changed.");
        }
    }

    [HarmonyPatch(typeof(SpaceCombatManager), "TurnOffFormationSelectionMode")]
    internal static class LaunchSelectedStationDefenders
    {
        private static void Postfix(SpaceCombatManager __instance)
        {
            if (!Main.Active) return;
            try { CarrierDeployment.LaunchStationDefenders(__instance); }
            catch (Exception error) { Main.Log("[Station aircraft] Defensive launch failed: " + error); }
        }
    }

    [HarmonyPatch(typeof(SpaceCombatManager), "TryReinforceFleet")]
    internal static class LaunchNewlyArrivedAirportAllies
    {
        private static void Postfix(SpaceCombatManager __instance, bool __result)
        {
            if (!Main.Active || !__result) return;
            try { CarrierDeployment.LaunchStationDefenders(__instance); }
            catch (Exception error) { Main.Log("[Airport sortie] AI reinforcement launch failed: " + error); }
        }
    }

    [HarmonyPatch(typeof(TISpaceCombatState), "EndCombatForStrategyGame")]
    internal static class ReleaseStationFleetAfterCombat
    {
        [HarmonyPriority(Priority.Last)]
        private static Exception Finalizer(TISpaceCombatState __instance, Exception __exception)
        { StationCombatHosting.Release(__instance); return __exception; }
    }

    [HarmonyPatch(typeof(TISpaceCombatState), "CancelCombat")]
    internal static class ReleaseStationFleetAfterCancellation
    {
        [HarmonyPriority(Priority.Last)]
        private static Exception Finalizer(TISpaceCombatState __instance, Exception __exception)
        { StationCombatHosting.Release(__instance); return __exception; }
    }
}
