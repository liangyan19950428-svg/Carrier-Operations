using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using PavonisInteractive.TerraInvicta;
using PavonisInteractive.TerraInvicta.SpaceCombat;
using UnityEngine;

namespace CarrierOperations.Runtime.Deployment
{
    internal static class AircraftLaunchSafety
    {
        private struct OccupiedSpace { internal Vector3 Center; internal float Radius; }
        private static readonly FieldInfo Points = AccessTools.Field(typeof(WaypointNavigationController), "_waypoints");
        private static readonly FieldInfo CollisionBox = AccessTools.Field(typeof(WaypointNavigationController), "_collisionBoxSize");
        private static readonly MethodInfo NextPoint = AccessTools.Method(typeof(WaypointNavigationController),
            "GetNextWaypoint", new[] { typeof(TIDateTime) });
        private static readonly HashSet<TISpaceShipState> warned = new HashSet<TISpaceShipState>();

        internal static void ValidateApi()
        {
            if (Points == null || Points.FieldType != typeof(AdjustableWaypoint[]) || CollisionBox == null ||
                CollisionBox.FieldType != typeof(Vector3) || NextPoint == null ||
                NextPoint.ReturnType != typeof(AdjustableWaypoint))
                throw new MissingMemberException("Aircraft launch safety navigation API changed.");
        }

        internal static bool Finite(float value) { return !Single.IsNaN(value) && !Single.IsInfinity(value); }
        internal static bool Finite(Vector3 value) { return Finite(value.x) && Finite(value.y) && Finite(value.z); }
        internal static bool Finite(Quaternion value)
        {
            float length = value.x * value.x + value.y * value.y + value.z * value.z + value.w * value.w;
            return Finite(value.x) && Finite(value.y) && Finite(value.z) && Finite(value.w) &&
                Finite(length) && length > 0.5f && length < 1.5f;
        }

        // All distances here are native combat units. Both visible dimensions
        // and vanilla's length-based spherical avoidance envelope must fit.
        private static float Radius(CombatShipController ship)
        {
            Collider[] colliders = ship.ModelController._shipModalPhysicsColliders;
            Vector3 size = colliders == null ? Vector3.zero : ship.BoundingBoxSize;
            Vector3 center = ship.position;
            if (!Finite(size) || !Finite(center)) throw new InvalidOperationException("Non-finite nearby ship bounds.");
            float radius = size.magnitude * 0.5f;
            if (ship._waypointNavigationController != null)
            {
                Vector3 frozenSize = (Vector3)CollisionBox.GetValue(ship._waypointNavigationController);
                if (!Finite(frozenSize)) throw new InvalidOperationException("Non-finite native avoidance bounds.");
                radius = Mathf.Max(radius, Mathf.Abs(frozenSize.z) * 0.5f);
            }
            foreach (Collider collider in colliders ?? new Collider[0])
            {
                if (collider == null || collider.isTrigger || !collider.enabled) continue;
                Bounds bounds = collider.bounds;
                if (!Finite(bounds.center) || !Finite(bounds.extents))
                    throw new InvalidOperationException("Non-finite nearby model bounds.");
                radius = Mathf.Max(radius, (bounds.center - center).magnitude + bounds.extents.magnitude);
            }
            if (!Finite(radius)) throw new InvalidOperationException("Non-finite launch clearance.");
            return Mathf.Max(radius, SpaceCombatManager.km_to_scale(0.05f));
        }

        private static List<OccupiedSpace> Occupied(SpaceCombatManager manager, CombatShipController except)
        {
            List<OccupiedSpace> result = new List<OccupiedSpace>();
            foreach (CombatShipController ship in manager.activeShips)
            {
                if (ship == null || ship == except || ship.departed || ship.isDestroyed ||
                    ship.ModelController == null || !ship.gameObject.activeInHierarchy) continue;
                result.Add(new OccupiedSpace { Center = ship.position, Radius = Radius(ship) });
            }
            foreach (CombatHabModuleController module in manager.combatHabModuleControllers)
            {
                if (module == null || module.isDestroyed || !module.gameObject.activeInHierarchy) continue;
                foreach (Collider collider in module.GetComponentsInChildren<Collider>())
                {
                    if (collider == null || !collider.enabled || collider.isTrigger) continue;
                    Bounds bounds = collider.bounds;
                    if (!Finite(bounds.center) || !Finite(bounds.extents))
                        throw new InvalidOperationException("Non-finite nearby station bounds.");
                    result.Add(new OccupiedSpace { Center = bounds.center, Radius = bounds.extents.magnitude });
                }
            }
            // Hangars are civilian station modules. Include the full physical
            // station, not only modules that own native defensive weapons.
            if (manager.habModelController != null)
                foreach (Collider collider in manager.habModelController.GetComponentsInChildren<Collider>())
                {
                    if (collider == null || !collider.enabled || collider.isTrigger) continue;
                    Bounds bounds = collider.bounds;
                    if (!Finite(bounds.center) || !Finite(bounds.extents)) throw new InvalidOperationException("Invalid station launch bounds.");
                    result.Add(new OccupiedSpace { Center = bounds.center, Radius = bounds.extents.magnitude });
                }
            return result;
        }

        private static bool Clear(Vector3 position, float radius, List<OccupiedSpace> occupied)
        {
            float padding = SpaceCombatManager.km_to_scale(0.5f);
            foreach (OccupiedSpace item in occupied)
            {
                float required = radius + item.Radius + padding;
                if ((position - item.Center).sqrMagnitude < required * required) return false;
            }
            return true;
        }

        internal static Vector3 FindExit(SpaceCombatManager manager, CombatShipController carrier,
            TISpaceShipState aircraft, Vector3 origin, Quaternion rotation, int launchIndex)
        {
            if (!Finite(origin) || !Finite(rotation) || !Finite(manager.modelScalingFactor) ||
                manager.modelScalingFactor <= 0f)
                throw new InvalidOperationException("Mother has no finite launch frame.");
            // The owned fighter mesh is already resized to hull dimensions.
            // Use a conservative enclosing radius before instantiation, then
            // verify the actual native collider/avoidance bounds before commit.
            float radius = Mathf.Max(aircraft.hull.length_m, aircraft.hull.width_m) *
                manager.modelScalingFactor * 0.75f;
            if (!Finite(radius) || radius <= 0f) throw new InvalidOperationException("Invalid aircraft dimensions.");
            return FindExit(manager, carrier, origin, rotation, launchIndex, radius);
        }

        // Called only while native Initialize is still creating a new controller:
        // the model exists, but neither its initial path nor battle registration
        // exists yet. A hull dimension estimate cannot enclose every rotated,
        // off-centre or externally modified physical collider.
        internal static Vector3 FindMeasuredExit(SpaceCombatManager manager, CombatShipController carrier,
            CombatShipController aircraft, Vector3 origin, Quaternion rotation, int launchIndex)
        {
            if (aircraft == null || aircraft.ModelController == null ||
                aircraft._waypointNavigationController != null || manager.activeShips.Contains(aircraft) ||
                manager.ships.Contains(aircraft))
                throw new InvalidOperationException("Measured exit is restricted to an unpublished aircraft.");
            if (!Finite(origin) || !Finite(rotation)) throw new InvalidOperationException("Invalid measured launch frame.");
            float radius = Radius(aircraft);
            return FindExit(manager, carrier, origin, rotation, launchIndex, radius);
        }

        private static Vector3 FindExit(SpaceCombatManager manager, CombatShipController carrier,
            Vector3 origin, Quaternion rotation, int launchIndex, float radius)
        { return FindExitAround(manager, origin, rotation, launchIndex, radius, Radius(carrier)); }

        internal static Vector3 FindStationExit(SpaceCombatManager manager, TISpaceShipState ship,
            CombatShipController created, Vector3 origin, Quaternion rotation, int index)
        {
            if (manager.habModelController == null || !Finite(origin) || !Finite(rotation))
                throw new InvalidOperationException("Orbital launch platform has no physical model.");
            if (created != null && (created._waypointNavigationController != null || manager.activeShips.Contains(created)))
                throw new InvalidOperationException("Cannot reposition an airborne station aircraft.");
            float craftRadius = created != null ? Radius(created) :
                Mathf.Max(ship.hull.length_m, ship.hull.width_m) * manager.modelScalingFactor * 0.75f;
            float stationRadius = SpaceCombatManager.km_to_scale(1f);
            foreach (Collider collider in manager.habModelController.GetComponentsInChildren<Collider>())
            {
                if (collider == null || !collider.enabled || collider.isTrigger) continue;
                Bounds bounds = collider.bounds;
                if (!Finite(bounds.center) || !Finite(bounds.extents)) throw new InvalidOperationException("Invalid orbital platform bounds.");
                stationRadius = Mathf.Max(stationRadius, (bounds.center - origin).magnitude + bounds.extents.magnitude);
            }
            return FindExitAround(manager, origin, rotation, index, craftRadius, stationRadius);
        }

        internal static Vector3 FindRemoteAirportExit(SpaceCombatManager manager, TISpaceShipState ship,
            CombatShipController created, Vector3 origin, Quaternion rotation, int index)
        {
            if (!Finite(origin) || !Finite(rotation)) throw new InvalidOperationException("Invalid remote airport frame.");
            float radius = created != null ? Radius(created) :
                Mathf.Max(ship.hull.length_m, ship.hull.width_m) * manager.modelScalingFactor * 0.75f;
            return FindExitAround(manager, origin, rotation, index, radius, 0f);
        }

        private static Vector3 FindExitAround(SpaceCombatManager manager,
            Vector3 origin, Quaternion rotation, int launchIndex, float radius, float motherRadius)
        {
            if (!Finite(radius) || !Finite(motherRadius) || radius <= 0f || motherRadius < 0f)
                throw new InvalidOperationException("Invalid launch platform clearance.");
            float spacing = radius * 2f + SpaceCombatManager.km_to_scale(1f);
            float firstExit = motherRadius + radius + SpaceCombatManager.km_to_scale(2f);
            List<OccupiedSpace> occupied = Occupied(manager, null);
            for (int attempt = 0; attempt < 256; attempt++)
            {
                int lane = launchIndex + attempt;
                float side = lane % 2 == 0 ? 1f : -1f;
                int column = (lane / 2) % 8;
                int band = lane / 16;
                float vertical = band == 0 ? 0f : ((band + 1) / 2) * spacing * (band % 2 == 0 ? -1f : 1f);
                Vector3 candidate = origin + rotation * new Vector3(side * (firstExit + column * spacing), vertical, 0f);
                if (Finite(candidate) && Clear(candidate, radius, occupied)) return candidate;
            }
            throw new InvalidOperationException(UI.AviationText.T("母舰周围没有足够的安全起飞空间。"));
        }

        internal static void ValidateCreated(SpaceCombatManager manager, CombatShipController ship, TIDateTime now)
        {
            if (!Clear(ship.position, Radius(ship), Occupied(manager, ship)))
                throw new InvalidOperationException(UI.AviationText.T("起飞区域被附近舰船占用，已取消这架飞机的放飞。"));
            WaypointNavigationController navigation = ship._waypointNavigationController;
            AdjustableWaypoint[] points = Points.GetValue(navigation) as AdjustableWaypoint[];
            if (points == null || points.Length == 0) throw new InvalidOperationException("Missing aircraft flight path.");
            CheckFrame(navigation, now);
            TIDateTime previous = now;
            foreach (AdjustableWaypoint point in points)
            {
                if (point == null || point.Timing == null || point.Timing <= previous)
                    throw new InvalidOperationException("Invalid initial aircraft waypoint timing.");
                CheckFrame(navigation, new TIDateTime(previous, (point.Timing - previous).TotalSeconds * 0.5));
                CheckFrame(navigation, point.Timing);
                previous = point.Timing;
            }
        }

        private static void CheckFrame(WaypointNavigationController navigation, TIDateTime time)
        {
            if (!Finite(navigation.PositionAtTime(time)) || !Finite(navigation.VelocityAtTime(time)) ||
                !Finite(navigation.AccelerationAtTime(time)) || !Finite(navigation.RotationAtTime(time)) ||
                !Finite(navigation.AngularVelocityAt_Rad(time)))
                throw new InvalidOperationException(UI.AviationText.T("无法计算安全的起飞航迹，已取消这架飞机的放飞。"));
        }

        internal static bool ValidAvoidance(WaypointNavigationController navigation, TISpaceShipState ship,
            Vector3 displacement, float clearance, Vector3 relativeVelocity, TIDateTime impact, TIDateTime now)
        {
            if (!Main.Active || ship == null || !CarrierDeployment.IsTemporaryAircraft(ship)) return true;
            bool valid = impact != null && now != null && Finite(displacement) && Finite(relativeVelocity) &&
                Finite(displacement.sqrMagnitude) && Finite(relativeVelocity.sqrMagnitude) &&
                Finite(clearance) && clearance > 0f && (impact - now).TotalSeconds > 0.001;
            if (valid)
            {
                AdjustableWaypoint next = NextPoint.Invoke(navigation, new object[] { impact }) as AdjustableWaypoint;
                double lead = (impact - now).TotalSeconds;
                double untilPoint = next == null ? 0 : (next.Timing - now).TotalSeconds;
                double offset = clearance * untilPoint / lead;
                float nativeProduct = clearance * (float)untilPoint;
                valid = next != null && untilPoint > 0 && !Double.IsNaN(offset) && !Double.IsInfinity(offset) &&
                    Finite((float)lead) && Finite(nativeProduct) &&
                    offset < Math.Sqrt(Single.MaxValue) * 0.1 && Finite(next.Position) && Finite(next.Position.sqrMagnitude) &&
                    Finite(navigation.PositionAtTime(now)) &&
                    Finite(navigation.VelocityAtTime(now)) && Finite(navigation.RotationAtTime(now));
            }
            if (!valid && warned.Add(ship)) Main.Log("[Deployment] Rejected degenerate collision-avoidance proposal for " +
                ship.displayName + "; preserving its existing trajectory for the next native collision check.");
            return valid;
        }

        internal static void ClearWarnings() { warned.Clear(); }
    }

    // Vanilla divides by time-to-collision without checking for a present/past
    // closest approach. Never let an invalid avoidance proposal poison the
    // aircraft transform and therefore the player camera. Normal future
    // collisions still use vanilla steering and all physical collision rules.
    [HarmonyPatch(typeof(WaypointNavigationController), "AssignAvoidanceReposition")]
    internal static class RejectDegenerateAircraftAvoidance
    {
        private static bool Prefix(WaypointNavigationController __instance, TISpaceShipState ____shipState,
            Vector3 averageCollisionDirection, float minDistToAvoidCollision, Vector3 relativeVelocityAtCollision,
            TIDateTime timeAt, TIDateTime currentTime)
        {
            return AircraftLaunchSafety.ValidAvoidance(__instance, ____shipState, averageCollisionDirection,
                minDistToAvoidCollision, relativeVelocityAtCollision, timeAt, currentTime);
        }
    }

    [HarmonyPatch(typeof(SpaceCombatManager), "OnDestroy")]
    internal static class ClearAircraftLaunchWarnings
    {
        private static void Postfix() { AircraftLaunchSafety.ClearWarnings(); }
    }
}
