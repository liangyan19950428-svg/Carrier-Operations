using System;
using System.Reflection;
using HarmonyLib;
using PavonisInteractive.TerraInvicta;
using PavonisInteractive.TerraInvicta.SpaceCombat;
using UnityEngine;

namespace CarrierOperations.Runtime.Deployment
{
    [HarmonyPatch(typeof(SpaceCombatManager), "AutoresolveRejected")]
    internal static class RestoreCarrierPlanAfterSimulationPatch
    {
        private static void Prefix(SpaceCombatManager __instance)
        {
            CarrierDeployment.BeforeAutoresolveRejected(__instance.combatState);
        }
    }

    [HarmonyPatch(typeof(TISpaceCombatState), "Autoresolve")]
    internal static class PendingAircraftAutoresolvePatch
    {
        private static void Prefix(TISpaceCombatState __instance)
        {
            CarrierDeployment.BeforeAutoresolve(__instance);
        }
    }

    [HarmonyPatch(typeof(TISpaceCombatState), "CreateFighterGameStates")]
    internal static class AirportAttackBeforeNativePursuit
    {
        private static void Postfix(TISpaceCombatState __instance) { CarrierDeployment.StageAirportAttack(__instance); }
    }

    [HarmonyPatch(typeof(TISpaceCombatState), "HandlePrecombat")]
    internal static class LaunchAfterPursuitPatch
    {
        private static void Prefix(TISpaceCombatState __instance, out bool __state)
        { __state = __instance.combatOccurs; CarrierDeployment.PrepareNonPlayerPlans(__instance); }
        private static void Postfix(TISpaceCombatState __instance, bool __state)
        {
            CarrierDeployment.ResolveUnarmedAirportRaid(__instance, __state);
            CarrierDeployment.AfterPrecombat(__instance);
        }
    }

    [HarmonyPatch(typeof(TISpaceCombatState), "RecordShipDisengaged")]
    internal static class AircraftDisengagementPatch
    {
        private static void Postfix(TISpaceCombatState __instance, TISpaceShipState disengagedShip)
        {
            CarrierDeployment.RecordDisengagement(__instance, disengagedShip);
        }
    }

    [HarmonyPatch(typeof(TISpaceCombatState), "EndCombatForStrategyGame")]
    internal static class CaptureAircraftBeforePostCombatPatch
    {
        private static void Prefix(TISpaceCombatState __instance)
        {
            try { CarrierDeployment.CaptureResults(__instance); }
            catch (Exception error) { Main.Log("[Deployment] Combat result snapshot pending: " + error); }
        }
        private static Exception Finalizer(TISpaceCombatState __instance, Exception __exception)
        {
            // Also retries a pending backend settlement. A completed sortie is a no-op.
            CarrierDeployment.Finish(__instance, false);
            return __exception;
        }
    }

    [HarmonyPatch(typeof(TISpaceShipState), "SetMissionControlConsumption")]
    internal static class TemporaryAircraftMissionControlPatch
    {
        private static readonly MethodInfo SetConsumption =
            AccessTools.PropertySetter(typeof(TISpaceShipState), "missionControlConsumption");
        [HarmonyPostfix, HarmonyPriority(Priority.Last)]
        private static void Postfix(TISpaceShipState __instance)
        {
            if (!CarrierDeployment.IsTemporaryAircraft(__instance)) return;
            SetConsumption.Invoke(__instance, new object[] { 0 });
            if (__instance.faction != null) __instance.faction.SetMissionControlUsageDataDirty();
        }
    }

    [HarmonyPatch(typeof(TISpaceShipState), "GetMonthlyExpenses")]
    internal static class TemporaryAircraftExpensePatch
    {
        private static void Postfix(TISpaceShipState __instance, ref float __result)
        {
            if (CarrierDeployment.IsTemporaryAircraft(__instance)) __result = 0f;
        }
    }

    [HarmonyPatch(typeof(TISpaceShipState), "BecomeCopyOf")]
    internal static class RestoreTemporaryAircraftMissionControlAfterSimulationPatch
    {
        private static void Postfix(TISpaceShipState __instance)
        {
            if (CarrierDeployment.IsTemporaryAircraft(__instance))
                __instance.SetMissionControlConsumption();
        }
    }

    [HarmonyPatch(typeof(TISpaceCombatState), "CleanUpFighterGameStates")]
    internal static class SettleCarrierAircraftPatch
    {
        [HarmonyPriority(Priority.First)]
        private static void Prefix(TISpaceCombatState __instance)
        {
            CarrierDeployment.Finish(__instance, false);
        }
    }

    [HarmonyPatch(typeof(TISpaceCombatState), "CancelCombat")]
    internal static class CancelCarrierSortiePatch
    {
        private static void Prefix(TISpaceCombatState __instance)
        {
            CarrierDeployment.Finish(__instance, true);
        }
        private static Exception Finalizer(TISpaceCombatState __instance, Exception __exception)
        {
            CarrierDeployment.Finish(__instance, true);
            return __exception;
        }
    }

    [HarmonyPatch(typeof(SpaceCombatManager), "Initialize")]
    internal static class RegisterDeployedAircraftPatch
    {
        private static void Postfix(SpaceCombatManager __instance)
        {
            CarrierDeployment.RegisterCombatControllers(__instance);
            CarrierDeployment.LaunchStationDefenders(__instance);
        }
        private static Exception Finalizer(SpaceCombatManager __instance, Exception __exception)
        {
            if (__exception != null && __instance.combatState != null)
                StationCombatHosting.CancelFailedInitialization(__instance.combatState);
            return __exception;
        }
    }

    [HarmonyPatch(typeof(SpaceCombatManager), "CreateShip")]
    internal static class PositionAircraftByCarrierPatch
    {
        private static void Prefix(SpaceCombatManager __instance, TISpaceShipState shipState, ref Vector3 position)
        {
            CarrierDeployment.SetSpawnPosition(__instance, shipState, ref position);
        }
        private static void Postfix(SpaceCombatManager __instance, TISpaceShipState shipState, CombatShipController __result)
        {
            CarrierDeployment.NativeAirportAircraftCreated(__instance, shipState, __result);
        }
    }

}
