using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using PavonisInteractive.TerraInvicta;
using PavonisInteractive.TerraInvicta.SpaceCombat;
using CarrierOperations.Runtime.Deployment;
using UnityEngine;

namespace CarrierOperations.Runtime.FlightAI
{
    // Positions, velocities and accelerations use the native combat scale (0.05 units/km).
    // Start is the END of the already committed leg. Only the following leg may change.
    public sealed class AircraftNavigationForecast
    {
        public TIDateTime StartTime;
        public TIDateTime EndTime;
        public Vector3 Position;
        public Vector3 Velocity;
        public Quaternion Rotation;
        public float DurationSeconds;
    }

    public static class AircraftNavigation
    {
        public const float IntervalSeconds = 10f;
        private static readonly FieldInfo Points = AccessTools.Field(typeof(WaypointNavigationController), "_waypoints");
        private static readonly FieldInfo Shared = AccessTools.Field(typeof(WaypointNavigationController), "_waypointSharedData");
        private static readonly FieldInfo State = AccessTools.Field(typeof(WaypointNavigationController), "_shipState");
        internal static readonly FieldInfo GlobalInterval = AccessTools.Field(typeof(SpaceCombatManager), "waypointTimeDelta");

        public static void ValidateApi()
        {
            AircraftManualInput.ValidateApi();
            if (Points == null || Points.FieldType != typeof(AdjustableWaypoint[]) || Shared == null ||
                Shared.FieldType != typeof(WaypointSharedData) || State == null ||
                State.FieldType != typeof(TISpaceShipState) || GlobalInterval == null)
                throw new MissingMemberException("Aircraft navigation API changed.");
        }

        internal static bool IsAircraft(TISpaceShipState ship)
        {
            return ship != null && AircraftIdentity.Tier(ship.hull) > 0 &&
                CarrierDeployment.IsTemporaryAircraft(ship);
        }

        internal static float ConstructorInterval(float original, TISpaceShipState ship)
        {
            return IsAircraft(ship) ? IntervalSeconds : original;
        }

        internal static float NavigationInterval(float original, WaypointNavigationController navigation)
        {
            if (navigation == null || !IsAircraft(State.GetValue(navigation) as TISpaceShipState)) return original;
            WaypointSharedData shared = Shared.GetValue(navigation) as WaypointSharedData;
            return shared == null ? IntervalSeconds : shared.WaypointTimeDelta;
        }

        internal static float ShipInterval(float original, CombatShipController ship)
        {
            return ship != null && IsAircraft(ship.ShipState) ? IntervalSeconds : original;
        }

        public static AircraftNavigationForecast Forecast(CombatShipController ship, TIDateTime now)
        {
            if (ship == null || !IsAircraft(ship.ShipState) || ship._waypointNavigationController == null) return null;
            AdjustableWaypoint[] points = Points.GetValue(ship._waypointNavigationController) as AdjustableWaypoint[];
            if (points == null || points.Length < 2 || points[0] == null || points[1] == null) return null;
            AdjustableWaypoint anchor = points[0];
            AdjustableWaypoint end = points[1];
            float interval = (float)(end.Timing - anchor.Timing).TotalSeconds;
            // A stale point must first be cycled by vanilla navigation, never rebuilt retroactively.
            if (now == null || anchor.Timing < now || interval <= 0f || !Finite(interval)) return null;
            return new AircraftNavigationForecast {
                StartTime = new TIDateTime(anchor.Timing), EndTime = new TIDateTime(end.Timing),
                Position = anchor.Position, Velocity = anchor.Velocity, Rotation = anchor.Rotation,
                DurationSeconds = interval
            };
        }

        private static bool CanPlan(CombatShipController ship, out AircraftNavigationForecast forecast,
            out AdjustableWaypoint next, bool allowUnpoweredCoast)
        {
            forecast = null;
            next = null;
            if (ship == null || ship.ShipState == null || !ship.ShipState.combatAIControl ||
                !IsAircraft(ship.ShipState) || ship.departed || ship.destructionTriggered || ship.isDestroyed ||
                ship.ShipState.ShipDestroyed() || ship._waypointNavigationController == null ||
                ship.InCollisionAvoidanceManeuver || (!allowUnpoweredCoast &&
                (!ship.CanWaypointsBeAdjusted || ship.ShipState.AvailableDeltaVForCombat_kps() <= 0f))) return false;
            forecast = Forecast(ship, TITimeState.Now());
            if (forecast == null) return false;
            AdjustableWaypoint[] points = (AdjustableWaypoint[])Points.GetValue(ship._waypointNavigationController);
            next = points[1];
            return true;
        }

        // Requests a physically constrained turn and burn in the next uncommitted leg.
        // dvBudgetKps caps added main-engine delta-v; current-leg consumption is also reserved.
        public static bool TryThrust(CombatShipController ship, Vector3 direction,
            float accelerationFraction, float dvBudgetKps)
        {
            AircraftNavigationForecast forecast;
            AdjustableWaypoint next;
            if (!CanPlan(ship, out forecast, out next, false) || !Finite(direction) ||
                direction.sqrMagnitude < 0.000001f || !Finite(accelerationFraction) || !Finite(dvBudgetKps)) return false;
            direction.Normalize();
            Quaternion rotation = Quaternion.LookRotation(direction);
            float turnTime = RotationTrajectory.TimeRequiredForHeadingRotation(forecast.Rotation,
                rotation, ship.angular_acceleration_rads2, ship.max_angular_velocity_rads_s);
            float burnTime = Mathf.Max(0f, forecast.DurationSeconds - turnTime);
            if (!Finite(turnTime) || burnTime <= 0.001f)
                return CoastFacing(ship, direction);
            Vector3 nowVelocity = ship.velocityAtTime(TITimeState.Now().ExportTime());
            float committedDv = SpaceCombatManager.scale_to_kps((forecast.Velocity - nowVelocity).magnitude);
            float availableDv = Mathf.Max(0f, ship.ShipState.AvailableDeltaVForCombat_kps() - committedDv);
            float budget = Mathf.Min(Mathf.Max(0f, dvBudgetKps), availableDv);
            float acceleration = Mathf.Min(ship.acceleration * Mathf.Clamp01(accelerationFraction),
                SpaceCombatManager.kps_to_scale(budget) / burnTime);
            if (acceleration <= 0.00000001f || !Finite(acceleration)) return CoastFacing(ship, direction);
            AccelerationConstraints constraints = new AccelerationConstraints(acceleration,
                Mathf.Min(ship.cruiseAcceleration, acceleration), ship.angular_acceleration_rads2,
                ship.max_angular_velocity_rads_s);
            ProposedWaypoint target = new ProposedWaypoint {
                Timing = forecast.EndTime,
                Position = forecast.Position + forecast.Velocity * forecast.DurationSeconds +
                    direction * (0.5f * acceleration * burnTime * burnTime),
                Velocity = forecast.Velocity + direction * (acceleration * burnTime),
                Rotation = rotation,
                RotationAllowed = true,
                IsPositionLocked = false
            };
            // HoldRecursively begins at [1], preserving the complete current [0] trajectory.
            // It also removes stale later burns and player locks only after AI was explicitly enabled.
            next.ResetLocksRecursive();
            next.HoldRecursively();
            return next.ProposeWaypoint(target, constraints);
        }

        // HoldRecursively creates zero-main-thrust motion; AdjustRotation then adds only rotation.
        // Never use AllStop, change transforms, or overwrite the current velocity to face the enemy.
        public static bool CoastFacing(CombatShipController ship, Vector3 noseDirection)
        {
            AircraftNavigationForecast forecast;
            AdjustableWaypoint next;
            if (!CanPlan(ship, out forecast, out next, true) || !Finite(noseDirection) ||
                noseDirection.sqrMagnitude < 0.000001f) return false;
            next.ResetLocksRecursive();
            next.HoldRecursively();
            // Running out of fuel may cancel future thrust, but must never grant free rotation.
            if (!ship.CanWaypointsBeAdjusted || ship.ShipState.AvailableDeltaVForCombat_kps() <= 0f ||
                ship.angular_acceleration_rads2 <= 0f || ship.max_angular_velocity_rads_s <= 0f) return true;
            float peakAngularVelocity = Mathf.Min(ship.max_angular_velocity_rads_s,
                ship.angular_acceleration_rads2 * forecast.DurationSeconds * 0.5f);
            float angularDisplacement = peakAngularVelocity * (forecast.DurationSeconds -
                peakAngularVelocity / ship.angular_acceleration_rads2);
            if (!Finite(angularDisplacement) || angularDisplacement <= 0f) return true;
            // A slow-turning aircraft makes a reachable partial turn and resumes it next leg.
            Quaternion reachable = Quaternion.RotateTowards(forecast.Rotation,
                Quaternion.LookRotation(noseDirection.normalized), angularDisplacement * Mathf.Rad2Deg * 0.999f);
            AccelerationConstraints rotationOnly = new AccelerationConstraints(0f, 0f,
                ship.angular_acceleration_rads2, ship.max_angular_velocity_rads_s);
            return next.AdjustRotation(reachable, rotationOnly);
        }

        private static bool Finite(float value) { return !float.IsNaN(value) && !float.IsInfinity(value); }
        private static bool Finite(Vector3 value) { return Finite(value.x) && Finite(value.y) && Finite(value.z); }

        internal static IEnumerable<CodeInstruction> ReplaceInterval(IEnumerable<CodeInstruction> instructions,
            MethodBase originalMethod, MethodInfo replacement, bool constructor)
        {
            int replaced = 0;
            foreach (CodeInstruction instruction in instructions)
            {
                yield return instruction;
                if (instruction.opcode != OpCodes.Ldfld || !Equals(instruction.operand, GlobalInterval)) continue;
                // Keep the original load: its branch labels and exception boundaries remain valid.
                // The resolver receives its float plus the precise owning instance or ctor ship.
                yield return constructor ? new CodeInstruction(OpCodes.Ldarg_S, (byte)7) :
                    new CodeInstruction(OpCodes.Ldarg_0);
                yield return new CodeInstruction(OpCodes.Call, replacement);
                replaced++;
            }
            int expected = originalMethod.Name == "MatchVelocity" ? 4 :
                originalMethod.Name == "MatchRelativeTrajectory" ? 5 : 1;
            if (replaced != expected) throw new InvalidOperationException("Waypoint interval contract changed in " +
                originalMethod.Name + ": expected " + expected + ", found " + replaced);
        }
    }

    [HarmonyPatch]
    internal static class AircraftNavigationConstruction
    {
        private static MethodBase TargetMethod()
        {
            return AccessTools.Constructor(typeof(WaypointNavigationController), new[] {
                typeof(string), typeof(int), typeof(Vector3), typeof(Vector3), typeof(TIDateTime),
                typeof(WaypointSharedData), typeof(TISpaceShipState), typeof(Vector3), typeof(Camera),
                typeof(CombatShipController)
            });
        }

        private static void Prefix(ref WaypointSharedData sharedData, TISpaceShipState shipState)
        {
            if (!AircraftNavigation.IsAircraft(shipState)) return;
            sharedData = new WaypointSharedData(sharedData.WaypointPrefab, AircraftNavigation.IntervalSeconds,
                sharedData.LinearAcceleration, sharedData.CruiseAcceleration,
                sharedData.AngularAccelerationRads, sharedData.MaxAngularVelocity);
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions,
            MethodBase __originalMethod)
        {
            // The readonly collision STEP_TIME_LENGTH initializer runs before _shipState is assigned.
            // Read ctor argument 7 directly, so aircraft receive 5s without mutating a readonly field.
            return AircraftNavigation.ReplaceInterval(instructions, __originalMethod,
                AccessTools.Method(typeof(AircraftNavigation), "ConstructorInterval"), true);
        }
    }

    [HarmonyPatch]
    internal static class AircraftNativeNavigationIntervals
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            string[] methods = { "FullSpeedAhead", "BurnAlongCurrentVelocity", "InterceptCourse",
                "MatchVelocity", "MatchRelativeTrajectory" };
            foreach (string method in methods) yield return AccessTools.Method(typeof(WaypointNavigationController), method);
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions,
            MethodBase __originalMethod)
        {
            return AircraftNavigation.ReplaceInterval(instructions, __originalMethod,
                AccessTools.Method(typeof(AircraftNavigation), "NavigationInterval"), false);
        }
    }

    [HarmonyPatch]
    internal static class AircraftNativeDefensiveIntervals
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(CombatShipController), "TryAssignDefensivePosition");
            yield return AccessTools.Method(typeof(CombatShipController), "FilterForImminentImpactThreats");
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions,
            MethodBase __originalMethod)
        {
            return AircraftNavigation.ReplaceInterval(instructions, __originalMethod,
                AccessTools.Method(typeof(AircraftNavigation), "ShipInterval"), false);
        }
    }
}
