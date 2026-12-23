using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using PavonisInteractive.TerraInvicta;
using PavonisInteractive.TerraInvicta.GamePlayScript.AI;
using PavonisInteractive.TerraInvicta.SpaceCombat;
using UnityEngine;

namespace CarrierOperations.Runtime.Deployment
{
    internal static class NativeAircraftLaunch
    {
        private static readonly MethodInfo CreateShip = AccessTools.Method(typeof(SpaceCombatManager),
            "CreateShip", new[] { typeof(Vector3), typeof(Vector3), typeof(TISpaceShipState) });
        private static readonly FieldInfo AI = AccessTools.Field(typeof(SpaceCombatManager), "_combatAIController");
        private static readonly MethodInfo RemoveShipListeners = AccessTools.Method(typeof(CombatShipController), "RemoveListeners");
        internal static readonly FieldInfo ReinforcementCounts = AccessTools.Field(typeof(SpaceCombatManager), "_reinforcementCount");
        internal static readonly MethodInfo WaypointCollections = AccessTools.Method(
            typeof(WaypointNavigationController), "InitializeWaypointCollections");
        internal static readonly MethodInfo InitializeWaypoints = AccessTools.Method(
            typeof(CombatShipController), "InitializeWaypoints", new[] { typeof(GameStateID) });
        private static Quaternion? launchRotation;
        private sealed class LaunchFrame
        {
            internal SpaceCombatManager Manager;
            internal CombatShipController Carrier;
            internal TIHabModuleState Station;
            internal TISpaceShipState Ship;
            internal Vector3 Origin;
            internal Quaternion Rotation;
            internal int Index;
            internal bool Measured;
            internal bool RemoteAirport;
        }
        private static LaunchFrame launchFrame;
        private static readonly HashSet<int> partialControllersBeingDiscarded = new HashSet<int>();

        internal static void ValidateApi()
        {
            AircraftLaunchSafety.ValidateApi();
            if (CreateShip == null || CreateShip.ReturnType != typeof(CombatShipController) || AI == null ||
                ReinforcementCounts == null || WaypointCollections == null || InitializeWaypoints == null ||
                InitializeWaypoints.ReturnType != typeof(void) || RemoveShipListeners == null)
                throw new MissingMethodException("Native dynamic aircraft launch API differs from the audited game version.");
        }

        // Invoked only at the native initial-waypoint heading calculation. During
        // our synchronous launch the aircraft inherits the mother, even when the
        // mother is coasting sideways or has zero velocity. Outside that scope,
        // native behavior is unchanged.
        public static Quaternion InitialHeading(Vector3 velocity)
        {
            return launchRotation.HasValue ? launchRotation.Value : Quaternion.LookRotation(velocity);
        }

        internal static void PrepareInitialPosition(CombatShipController fighter)
        {
            LaunchFrame frame = launchFrame;
            if (frame == null || fighter == null || fighter.ShipState != frame.Ship) return;
            if (frame.Measured || fighter._waypointNavigationController != null ||
                frame.Manager.activeShips.Contains(fighter) || frame.Manager.ships.Contains(fighter))
                throw new InvalidOperationException("Cannot reposition an aircraft after its initial path exists.");
            // Set the final initial heading before querying world-space collider
            // bounds. SyncTransforms updates physics bounds without advancing
            // time or applying a force. Only this still-unpublished newborn is
            // positioned; existing ships and their committed paths are untouched.
            fighter.combatantTransform.rotation = frame.Rotation;
            Physics.SyncTransforms();
            Vector3 estimated = fighter.combatantTransform.position;
            Vector3 measured = frame.RemoteAirport
                ? AircraftLaunchSafety.FindRemoteAirportExit(frame.Manager, frame.Ship, fighter, frame.Origin, frame.Rotation, frame.Index)
                : frame.Station != null
                ? AircraftLaunchSafety.FindStationExit(frame.Manager, frame.Ship, fighter, frame.Origin, frame.Rotation, frame.Index)
                : AircraftLaunchSafety.FindMeasuredExit(frame.Manager, frame.Carrier,
                    fighter, frame.Origin, frame.Rotation, frame.Index);
            fighter.combatantTransform.position = measured;
            Physics.SyncTransforms();
            frame.Measured = true;
            if ((measured - estimated).sqrMagnitude > 0.000001f)
                Main.Log("[Deployment] Adjusted unpublished aircraft launch exit to actual model bounds: " +
                    frame.Ship.displayName + "; clearance offset " +
                    ((measured - estimated).magnitude / 0.05f).ToString("F2") + " km.");
        }

        internal static CombatShipController Create(SpaceCombatManager manager, TISpaceShipState ship,
            CombatShipController carrier, int launchIndex)
        { return Create(manager, ship, carrier, null, launchIndex); }

        internal static CombatShipController CreateFromStation(SpaceCombatManager manager, TISpaceShipState ship,
            TIHabModuleState station, int launchIndex)
        { return Create(manager, ship, null, station, launchIndex); }

        private static CombatShipController Create(SpaceCombatManager manager, TISpaceShipState ship,
            CombatShipController carrier, TIHabModuleState station, int launchIndex)
        {
            ValidateApi();
            if (manager == null || !manager.initialized || manager.combatEnded || manager.combatEndTriggered || ship == null)
                throw new InvalidOperationException("Battle is unavailable for aircraft launch.");
            if (station == null && (carrier == null || carrier.departed || carrier.isDestroyed ||
                !manager.activeShips.Contains(carrier) || carrier.ShipState.fleet != ship.fleet || ship.faction != carrier.faction))
                throw new InvalidOperationException("Mother is not available for tactical aircraft launch.");
            if (station != null && (carrier != null || !station.active ||
                !AirportSortieScope.CanSupport(manager.combatState, station, ship.faction) ||
                ship.fleet != manager.combatState.FleetFor(ship.faction)))
                throw new InvalidOperationException("Orbital hangar is not available for launch.");
            CombatFleetController fleet = manager.fleetControllers.FirstOrDefault(f => f.fleetState == ship.fleet);
            CombatAIController ai = AI.GetValue(manager) as CombatAIController;
            if (fleet == null || ai == null) throw new InvalidOperationException("Battle fleet/AI registration unavailable.");
            HashSet<CombatShipController> before = new HashSet<CombatShipController>(
                UnityEngine.Object.FindObjectsOfType<CombatShipController>());
            TIDateTime now = TITimeState.Now();
            bool remoteAirport = station != null && station.ref_hab != manager.combatState.hab;
            Vector3 velocity, origin;
            Quaternion rotation;
            if (remoteAirport) AirportLaunchFrame.Get(manager, ship.faction, out origin, out velocity, out rotation);
            else if (station != null)
            {
                if (manager.habModelController == null) throw new InvalidOperationException("Station combat model is unavailable.");
                velocity = Vector3.zero;
                origin = manager.habModelController.transform.position;
                rotation = StationHeading(manager, ship.faction);
            }
            else { velocity = carrier.velocityAtTime(now.ExportTime()); origin = carrier.positionAtTime(now.ExportTime()); rotation = carrier.rotation; }
            if (!AircraftLaunchSafety.Finite(velocity)) throw new InvalidOperationException("Invalid launch velocity.");
            if (launchFrame != null) throw new InvalidOperationException("Aircraft creation cannot be re-entered.");
            Vector3 position = remoteAirport
                ? AircraftLaunchSafety.FindRemoteAirportExit(manager, ship, null, origin, rotation, launchIndex)
                : station != null ? AircraftLaunchSafety.FindStationExit(manager, ship, null, origin, rotation, launchIndex)
                : AircraftLaunchSafety.FindExit(manager, carrier, ship, origin, rotation, launchIndex);
            try
            {
                launchRotation = rotation;
                launchFrame = new LaunchFrame { Manager = manager, Carrier = carrier, Station = station, Ship = ship,
                    Origin = origin, Rotation = rotation, Index = launchIndex, RemoteAirport = remoteAirport };
                CombatShipController fighter = (CombatShipController)CreateShip.Invoke(manager,
                    new object[] { position, velocity, ship });
                if (fighter == null || fighter.ModelController == null || fighter._waypointNavigationController == null)
                    throw new InvalidOperationException("Native aircraft controller was not fully initialized.");
                if (!launchFrame.Measured)
                    throw new InvalidOperationException("Aircraft launch geometry was not measured before path creation.");
                AircraftLaunchSafety.ValidateCreated(manager, fighter, now);
                fleet.activeShipControllers.Add(fighter);
                ship.SetAIControl(!fleet.IsActivePlayerFleet || fleet.IsUnderAIControl);
                if (!manager.waypointsVisible) fighter.ToggleWaypointVisualization();
                ai.AddShipBehaviour(fighter, fleet, manager.fleetControllers.FirstOrDefault(f => f.faction != fleet.faction), now);
                if (station == null) CombatAircraftRegistry.Register(fighter, carrier);
                else CombatAircraftRegistry.RegisterStation(fighter, station);
                // Native insertion updates these cached AI fleet summaries too.
                fleet.UpdateCombatRating();
                if (fleet.CombatRating > 0) fleet.UpdateAvgFleetManeuverabilityRatingPerCombatScore();
                return fighter;
            }
            catch
            {
                // Initialize may throw before native lookup registration. Include
                // newly created controllers so partially constructed objects cannot
                // become untracked combatants or retain camera/waypoint callbacks.
                foreach (CombatShipController partial in UnityEngine.Object.FindObjectsOfType<CombatShipController>())
                    if (!before.Contains(partial) && (partial.ShipState == ship || partial.ShipState == null))
                        DiscardController(manager, partial);
                Discard(manager, ship);
                throw;
            }
            finally { launchRotation = null; launchFrame = null; }
        }

        private static Quaternion StationHeading(SpaceCombatManager manager, TIFactionState faction)
        {
            Vector3 origin = manager.habModelController.transform.position;
            CombatShipController enemy = manager.activeShips.FirstOrDefault(item => item != null &&
                item.faction != faction && !item.departed && !item.isDestroyed);
            Vector3 direction = enemy == null ? Vector3.forward : enemy.position - origin;
            return direction.sqrMagnitude > 0.000001f && AircraftLaunchSafety.Finite(direction)
                ? Quaternion.LookRotation(direction.normalized) : Quaternion.identity;
        }

        internal static void Discard(SpaceCombatManager manager, TISpaceShipState ship)
        {
            if (manager == null || ship == null) return;
            foreach (CombatShipController controller in manager.ships.Where(s => s != null && s.ShipState == ship).ToList())
                DiscardController(manager, controller);
            CombatAircraftRegistry.Unregister(ship);
        }

        // Publish only committed aircraft, once per affected fleet. Native UI
        // insertion also plays a notification, so per-aircraft refresh would
        // stack dozens of sounds and expose rollback candidates in the roster.
        internal static void RefreshUi(SpaceCombatManager manager, IList<CombatShipController> launched)
        {
            if (manager == null || manager.combatHUD == null || launched == null || launched.Count == 0) return;
            foreach (CombatFleetController fleet in manager.fleetControllers)
            {
                List<CombatShipController> committed = launched.Where(ship => ship != null &&
                    ship.ShipState != null && ship.ShipState.fleet == fleet.fleetState &&
                    manager.activeShips.Contains(ship)).Distinct().ToList();
                if (committed.Count == 0) continue;
                manager.combatHUD.UpdateReinforcementUI(fleet.faction, fleet, committed);
            }
            manager.combatHUD.UpdateFleetCommandPanel();
            manager.combatHUD.UpdateCommandPanel(manager.combatHUD.groupSelectedFriendlyShips.Count > 1);
        }

        internal static bool AllowNativeOnDestroy(CombatShipController ship)
        {
            // No global null guard: only our failed, explicitly tracked native
            // instantiations may bypass the native callback when it has no path.
            return !partialControllersBeingDiscarded.Remove(ship.GetInstanceID()) ||
                ship._waypointNavigationController != null;
        }

        private static void DiscardController(SpaceCombatManager manager, CombatShipController ship)
        {
            if (ship == null) return;
            // Native OnDestroy does not unregister these three listeners and
            // unconditionally dereferences the waypoint controller. Initialize
            // may fail before assigning that controller.
            if (ship._waypointNavigationController == null)
                partialControllersBeingDiscarded.Add(ship.GetInstanceID());
            RemoveShipListeners.Invoke(ship, null);
            foreach (CombatantController combatant in manager.combatantLookup.Values.ToList())
            {
                if (combatant == null) continue;
                if (combatant.alliedCombatants != null) combatant.alliedCombatants.Remove(ship);
                if (combatant.enemyCombatants != null) combatant.enemyCombatants.Remove(ship);
            }
            CombatAIController ai = AI.GetValue(manager) as CombatAIController;
            if (ai != null) ai.RemoveShipBehaviour(ship);
            foreach (CombatFleetController fleet in manager.fleetControllers)
            {
                fleet.activeShipControllers.Remove(ship);
                fleet.disengagedShips.Remove(ship);
            }
            manager.ships.Remove(ship);
            manager.activeShips.Remove(ship);
            if (ship.ShipState != null)
            {
                manager.combatantLookup.Remove(ship.ShipState);
                CombatAircraftRegistry.Unregister(ship.ShipState);
                manager.container.Remove(ship.name + ship.ShipState.ID, false);
            }
            if (ship._waypointNavigationController != null)
            {
                GameObject waypoints = ship._waypointNavigationController.WaypointContainer;
                manager.container.Remove(waypoints.name, false);
                ship._waypointNavigationController.CleanUpWaypoints();
                UnityEngine.Object.Destroy(waypoints);
            }
            else if (ship.ShipState != null)
            {
                // A constructor exception can leave its container before the
                // native assignment/register step. The name is the exact unique
                // game-state ID, not a broad scene-object search.
                GameObject partialWaypoints = GameObject.Find(ship.ShipState.ID + " Waypoint Container");
                if (partialWaypoints != null) UnityEngine.Object.Destroy(partialWaypoints);
            }
            ship.gameObject.SetActive(false);
            UnityEngine.Object.Destroy(ship.gameObject);
        }
    }

    [HarmonyPatch]
    internal static class MeasureAircraftExitBeforeInitialPath
    {
        private static MethodBase TargetMethod() { return NativeAircraftLaunch.InitializeWaypoints; }
        private static void Prefix(CombatShipController __instance)
        {
            NativeAircraftLaunch.PrepareInitialPosition(__instance);
        }
    }

    [HarmonyPatch(typeof(CombatShipController), "OnDestroy")]
    internal static class SafelyDestroyFailedAircraftController
    {
        private static bool Prefix(CombatShipController __instance)
        {
            return NativeAircraftLaunch.AllowNativeOnDestroy(__instance);
        }
    }

    [HarmonyPatch(typeof(CombatShipController), "get_BoundingBoxSize")]
    internal static class AircraftMeshNavigationBounds
    {
        private static void Postfix(CombatShipController __instance, ref Vector3 __result)
        {
            // Native bounds ignore MeshCollider. Correct only a registered
            // temporary CO aircraft, leaving ordinary ships and national STO
            // aircraft untouched. This getter is used during path creation,
            // before the post-create command-support binding exists.
            if (!Main.Active || __instance == null || __instance.ModelController == null ||
                !CarrierDeployment.IsTemporaryAircraft(__instance.ShipState) ||
                AircraftIdentity.Tier(__instance.ShipState.hull) == 0 ||
                __instance.ModelController._shipModalPhysicsColliders == null) return;
            bool found = false;
            Bounds bounds = new Bounds(__instance.transform.position, Vector3.zero);
            foreach (Collider collider in __instance.ModelController._shipModalPhysicsColliders)
            {
                if (collider == null || collider.isTrigger || !collider.enabled) continue;
                bounds.Encapsulate(collider.bounds.min);
                bounds.Encapsulate(collider.bounds.max);
                found = true;
            }
            if (!found || bounds.size.sqrMagnitude <= 0f) return;
            __result = Vector3.Max(__result, bounds.size);
        }
    }

    [HarmonyPatch]
    internal static class AircraftInitialHeadingPatch
    {
        private static MethodBase TargetMethod() { return NativeAircraftLaunch.WaypointCollections; }
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            MethodInfo original = AccessTools.Method(typeof(Quaternion), "LookRotation", new[] { typeof(Vector3) });
            MethodInfo replacement = AccessTools.Method(typeof(NativeAircraftLaunch), "InitialHeading");
            List<CodeInstruction> result = instructions.ToList();
            int replaced = 0;
            foreach (CodeInstruction code in result)
                if (code.Calls(original)) { code.opcode = OpCodes.Call; code.operand = replacement; replaced++; }
            if (replaced != 1) throw new InvalidOperationException("Native initial heading contract changed.");
            return result;
        }
    }

    [HarmonyPatch(typeof(SpaceCombatManager), "PreRemoveShip")]
    internal static class KeepAircraftOutOfNativeReinforcementQuota
    {
        internal sealed class Snapshot
        {
            internal TIFactionState Faction;
            internal int Count;
            internal bool Existed;
        }
        private static void Prefix(SpaceCombatManager __instance, CombatShipController ship, out Snapshot __state)
        {
            __state = null;
            if (ship == null || !CarrierDeployment.IsTemporaryAircraft(ship.ShipState)) return;
            Dictionary<TIFactionState, int> counts = NativeAircraftLaunch.ReinforcementCounts.GetValue(__instance)
                as Dictionary<TIFactionState, int>;
            if (counts == null) return;
            int count;
            bool existed = counts.TryGetValue(ship.faction, out count);
            __state = new Snapshot { Faction = ship.faction, Count = count, Existed = existed };
            // Native under-limit battles may have no entry. Let its cleanup run
            // with a temporary entry, then restore precisely the previous state.
            if (!existed) counts[ship.faction] = 0;
        }
        private static Exception Finalizer(SpaceCombatManager __instance, Snapshot __state, Exception __exception)
        {
            if (__state != null)
            {
                Dictionary<TIFactionState, int> counts = (Dictionary<TIFactionState, int>)
                    NativeAircraftLaunch.ReinforcementCounts.GetValue(__instance);
                if (__state.Existed) counts[__state.Faction] = __state.Count;
                else counts.Remove(__state.Faction);
            }
            return __exception;
        }
    }
}
