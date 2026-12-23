using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using PavonisInteractive.TerraInvicta;
using PavonisInteractive.TerraInvicta.SpaceCombat;
using PavonisInteractive.TerraInvicta.SpaceCombat.UI;

namespace CarrierOperations.Runtime.FlightAI
{
    // Input provenance must come from the UI operation, not a low-level action
    // shared by AI, automatic cleanup, and the player. All scopes are synchronous
    // and unwind in Harmony finalizers, including when native input throws.
    internal static class AircraftManualInput
    {
        private sealed class Scope : IDisposable
        {
            private Action restore;
            internal Scope(Action restore) { this.restore = restore; }
            public void Dispose()
            {
                if (restore == null) return;
                Action action = restore; restore = null; action();
            }
        }

        private static readonly FieldInfo Waypoint = AccessTools.Field(typeof(WaypointController), "_waypoint");
        private static readonly FieldInfo Ship = AccessTools.Field(typeof(WaypointController), "_shipState");
        [ThreadStatic] private static int weaponEditDepth;
        [ThreadStatic] private static int nativeMaintenanceDepth;
        [ThreadStatic] private static Dictionary<AdjustableWaypoint, TISpaceShipState> editedWaypoints;
        internal static bool WeaponEdit { get { return weaponEditDepth > 0; } }
        internal static bool NativeMaintenance { get { return nativeMaintenanceDepth > 0; } }

        internal static void ValidateApi()
        {
            if (Waypoint == null || Waypoint.FieldType != typeof(AdjustableWaypoint) ||
                Ship == null || Ship.FieldType != typeof(TISpaceShipState))
                throw new MissingMemberException("Aircraft manual waypoint input API changed.");
        }

        internal static IDisposable BeginWeaponEdit()
        {
            int previous = weaponEditDepth;
            weaponEditDepth++;
            return new Scope(delegate { weaponEditDepth = previous; });
        }

        internal static IDisposable BeginNativeMaintenance()
        {
            int previous = nativeMaintenanceDepth;
            nativeMaintenanceDepth++;
            return new Scope(delegate { nativeMaintenanceDepth = previous; });
        }

        internal static IDisposable BeginWaypointEdit(WaypointController controller)
        {
            Dictionary<AdjustableWaypoint, TISpaceShipState> previous = editedWaypoints;
            Dictionary<AdjustableWaypoint, TISpaceShipState> selection = new Dictionary<AdjustableWaypoint, TISpaceShipState>();
            AddWaypoint(selection, controller);
            var manager = GameControl.spaceCombat;
            if (manager != null && manager.combatHUD != null && manager.combatHUD.groupSelectedFriendlyShips != null)
                foreach (CombatShipController selected in manager.combatHUD.groupSelectedFriendlyShips)
                    if (selected != null && selected._waypointNavigationController != null)
                        AddWaypoint(selection, selected._waypointNavigationController.GetWaypointControllerByColor(controller.BaseColorIndex));
            editedWaypoints = selection;
            return new Scope(delegate { editedWaypoints = previous; });
        }

        private static void AddWaypoint(Dictionary<AdjustableWaypoint, TISpaceShipState> selection, WaypointController controller)
        {
            if (controller == null) return;
            AdjustableWaypoint waypoint = Waypoint.GetValue(controller) as AdjustableWaypoint;
            TISpaceShipState ship = Ship.GetValue(controller) as TISpaceShipState;
            if (waypoint != null && ship != null) selection[waypoint] = ship;
        }

        internal static void BeforeWaypointEdit(AdjustableWaypoint waypoint)
        {
            TISpaceShipState ship;
            if (!Main.Active || AircraftFlightAI.ApplyingOrders || editedWaypoints == null ||
                !editedWaypoints.TryGetValue(waypoint, out ship)) return;
            AircraftFlightAI.PlayerTakesControl(ship, false, UI.AviationText.T("玩家修改飞行航点"));
        }
    }

    [HarmonyPatch(typeof(ShipWeaponUIController), "ChangeFireMode")]
    internal static class AircraftWeaponUIInputScope
    {
        private static void Prefix(out IDisposable __state) { __state = AircraftManualInput.BeginWeaponEdit(); }
        private static Exception Finalizer(Exception __exception, IDisposable __state)
        { if (__state != null) __state.Dispose(); return __exception; }
    }

    [HarmonyPatch]
    internal static class AircraftWaypointUIInputScope
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(WaypointController), "HandleMovementInput");
            yield return AccessTools.Method(typeof(WaypointController), "HandleRotationInput");
            yield return AccessTools.Method(typeof(WaypointController), "HandleResetInput");
        }
        private static void Prefix(WaypointController __instance, out IDisposable __state)
        { __state = AircraftManualInput.BeginWaypointEdit(__instance); }
        private static Exception Finalizer(Exception __exception, IDisposable __state)
        { if (__state != null) __state.Dispose(); return __exception; }
    }

    [HarmonyPatch]
    internal static class AircraftManualWaypointTakesControl
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            foreach (MethodInfo method in typeof(AdjustableWaypoint).GetMethods())
                if (method.Name == "ProposePlacement" || method.Name == "AdjustRotation" ||
                    method.Name == "ResetCurrentWaypointSequence") yield return method;
        }
        private static void Prefix(AdjustableWaypoint __instance)
        { AircraftManualInput.BeforeWaypointEdit(__instance); }
    }

    // Fuel exhaustion automatically emits the same cancellation commands as the
    // command bar. Their housekeeping must not be mistaken for player intent.
    [HarmonyPatch(typeof(CombatShipController), "OnShipDeltaVChange")]
    internal static class AircraftNativeFuelMaintenanceScope
    {
        private static void Prefix(out IDisposable __state) { __state = AircraftManualInput.BeginNativeMaintenance(); }
        private static Exception Finalizer(Exception __exception, IDisposable __state)
        { if (__state != null) __state.Dispose(); return __exception; }
    }
}
