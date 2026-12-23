using System;
using System.Collections.Generic;

namespace CarrierOperations.Core
{
    /// <summary>All planning positions are km, velocities km/s, accelerations km/s^2.</summary>
    public struct Vector3d
    {
        public readonly double X;
        public readonly double Y;
        public readonly double Z;
        public Vector3d(double x, double y, double z)
        {
            if (Double.IsNaN(x) || Double.IsNaN(y) || Double.IsNaN(z) ||
                Double.IsInfinity(x) || Double.IsInfinity(y) || Double.IsInfinity(z))
                throw new ArgumentOutOfRangeException("vector");
            X = x; Y = y; Z = z;
        }
        public double LengthSquared { get { return X * X + Y * Y + Z * Z; } }
        public double Length { get { return Math.Sqrt(LengthSquared); } }
        public Vector3d Normalized { get { return Length < 1e-12 ? new Vector3d() : this / Length; } }
        public static Vector3d operator +(Vector3d a, Vector3d b) { return new Vector3d(a.X + b.X, a.Y + b.Y, a.Z + b.Z); }
        public static Vector3d operator -(Vector3d a, Vector3d b) { return new Vector3d(a.X - b.X, a.Y - b.Y, a.Z - b.Z); }
        public static Vector3d operator *(Vector3d a, double b) { return new Vector3d(a.X * b, a.Y * b, a.Z * b); }
        public static Vector3d operator /(Vector3d a, double b)
        {
            if (b == 0) throw new DivideByZeroException();
            return a * (1 / b);
        }
        public static double Dot(Vector3d a, Vector3d b) { return a.X * b.X + a.Y * b.Y + a.Z * b.Z; }
        public static Vector3d Cross(Vector3d a, Vector3d b)
        {
            return new Vector3d(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
        }
    }

    public sealed class ThreatTrack
    {
        public string ThreatId { get; private set; }
        public Vector3d Position { get; private set; }
        public Vector3d Velocity { get; private set; }
        public Vector3d ObservedAcceleration { get; private set; }
        public double Priority { get; private set; }
        public ThreatTrack(string threatId, Vector3d position, Vector3d velocity,
            Vector3d observedAcceleration, double priority)
        {
            ThreatId = Guard.Id(threatId, "threatId");
            Position = position; Velocity = velocity; ObservedAcceleration = observedAcceleration;
            Priority = Guard.Nonnegative(priority, "priority");
        }
    }

    public enum FlightPhase { Formation, Approach, WeaponRelease, LateralEgress, ArmoredCoast }
    public enum FlightIntent
    {
        HoldFormation, AccelerateWithinLimit, CoastWithinLimit, ReduceClosingSpeedOrAbort, FireOffensiveWeapons,
        PlanLateralEscape, NoseTowardThreat, EmergencyEvasion, AwaitManualOrders
    }

    public sealed class FlightPlannerConfig
    {
        public double AttackTriggerKm = 1000;
        public double ReleaseDistanceKm = 600;
        public double MinimumSeparationKm = 400;
        public double PreferredSeparationKm = 450;
        public double CoastSafetyMarginKm = 20;
        public double CoastPredictionSeconds = 180;
        public double ReleaseTimeoutSeconds = 12;
        public double ExpectedDischargeSeconds = 7;
        public double AttitudeAndControlDelaySeconds = 2;
        public double ManeuverAccelerationFraction = 0.8;
        public double MinimumOutwardSpeedKmPerSecond = 0.1;
        // Retain an existing target only while it is almost as close as the nearest one.
        // This avoids target-order churn when two ships cross at effectively equal range.
        public double TargetSwitchDistanceRatio = 0.85;

        internal void Validate()
        {
            Guard.Nonnegative(AttackTriggerKm, "AttackTriggerKm");
            Guard.Nonnegative(ReleaseDistanceKm, "ReleaseDistanceKm");
            Guard.Nonnegative(MinimumSeparationKm, "MinimumSeparationKm");
            Guard.Nonnegative(PreferredSeparationKm, "PreferredSeparationKm");
            Guard.Nonnegative(CoastSafetyMarginKm, "CoastSafetyMarginKm");
            Guard.Nonnegative(CoastPredictionSeconds, "CoastPredictionSeconds");
            Guard.Nonnegative(ReleaseTimeoutSeconds, "ReleaseTimeoutSeconds");
            Guard.Nonnegative(ExpectedDischargeSeconds, "ExpectedDischargeSeconds");
            Guard.Nonnegative(AttitudeAndControlDelaySeconds, "AttitudeAndControlDelaySeconds");
            Guard.Fraction(ManeuverAccelerationFraction, "ManeuverAccelerationFraction");
            Guard.Nonnegative(MinimumOutwardSpeedKmPerSecond, "MinimumOutwardSpeedKmPerSecond");
            Guard.Fraction(TargetSwitchDistanceRatio, "TargetSwitchDistanceRatio");
            if (AttackTriggerKm < ReleaseDistanceKm || ReleaseDistanceKm <= PreferredSeparationKm ||
                PreferredSeparationKm < MinimumSeparationKm || MinimumSeparationKm <= 0 ||
                CoastPredictionSeconds <= 0 || ReleaseTimeoutSeconds <= 0 || ManeuverAccelerationFraction <= 0 ||
                TargetSwitchDistanceRatio <= 0)
                throw new ArgumentException("Invalid flight-planning envelope.");
        }
    }

    public sealed class FlightContext
    {
        public FlightPhase Phase;
        public Vector3d Position;
        public Vector3d Velocity;
        public Vector3d ObservedAcceleration;
        public double AvailableAccelerationKmPerSecondSquared;
        public double RemainingDeltaVKmPerSecond;
        public IList<ThreatTrack> VisibleThreats = new List<ThreatTrack>();
        public string AssignedTargetId;
        public double NextWaypointSeconds = 60;
        public bool HasOffensiveAmmunition = true;
        public double ReleaseElapsedSeconds;
        // The adapter may provide the real turn/command delay. Zero keeps the existing default.
        public double TurnControlDelaySeconds;
        public bool IncomingProjectileRequiresEvasion;
        public bool ManualControl;
        public Vector3d PreferredEscapeSide = new Vector3d(1, 0, 0);
    }

    /// <summary>Advice for a game adapter. It does not apply a velocity, yaw, thrust, or teleport.</summary>
    public sealed class FlightPlan
    {
        public FlightPhase Phase { get; internal set; }
        public FlightIntent Intent { get; internal set; }
        public string TargetId { get; internal set; }
        public double RecommendedRelativeSpeedLimit { get; internal set; }
        public double ManeuverAccelerationBudget { get; internal set; }
        public double ReservedAccelerationBudget { get; internal set; }
        public double ObservedRelativeSpeed { get; internal set; }
        public double MinimumPredictedCoastSeparation { get; internal set; }
        public Vector3d SuggestedEscapeDirection { get; internal set; }
        public Vector3d DefensiveNoseDirection { get; internal set; }
        public bool EnableMissileOffense { get; internal set; }
        public bool RequestDisengage { get; internal set; }
        public bool NeedsNavigationSolution { get; internal set; }
        public string Reason { get; internal set; }
    }

    public sealed class ClosestApproach
    {
        public double Seconds { get; internal set; }
        public double DistanceKm { get; internal set; }
    }

    public static class FlightPlanner
    {
        /// <summary>
        /// Exact minimum for the supplied constant-acceleration extrapolation, not a forecast
        /// of unseen enemy orders. r and v are the aircraft relative to the observed enemy.
        /// </summary>
        public static ClosestApproach PredictClosestApproach(Vector3d r, Vector3d v,
            Vector3d observedRelativeAcceleration, double horizonSeconds)
        {
            Guard.Nonnegative(horizonSeconds, "horizonSeconds");
            Vector3d a = observedRelativeAcceleration;
            double c0 = Vector3d.Dot(r, v);
            double c1 = v.LengthSquared + Vector3d.Dot(r, a);
            double c2 = 1.5 * Vector3d.Dot(v, a);
            double c3 = 0.5 * a.LengthSquared;
            // Distance extrema are the real roots of a cubic. Split into monotone
            // intervals at that cubic's derivative roots, then bracket each root.
            List<double> cuts = new List<double>();
            cuts.Add(0);
            if (Math.Abs(c3) > 1e-18)
            {
                double discriminant = 4 * c2 * c2 - 12 * c3 * c1;
                if (discriminant >= 0)
                {
                    double root = Math.Sqrt(discriminant);
                    AddInterior(cuts, (-2 * c2 - root) / (6 * c3), horizonSeconds);
                    AddInterior(cuts, (-2 * c2 + root) / (6 * c3), horizonSeconds);
                }
            }
            else if (Math.Abs(c2) > 1e-18) AddInterior(cuts, -c1 / (2 * c2), horizonSeconds);
            cuts.Add(horizonSeconds);
            cuts.Sort();
            List<double> candidates = new List<double>(cuts);
            for (int i = 1; i < cuts.Count; i++)
            {
                double lo = cuts[i - 1], hi = cuts[i];
                double flo = EvaluateCubic(c0, c1, c2, c3, lo);
                double fhi = EvaluateCubic(c0, c1, c2, c3, hi);
                if ((flo < 0 && fhi > 0) || (flo > 0 && fhi < 0))
                {
                    for (int j = 0; j < 70; j++)
                    {
                        double mid = (lo + hi) / 2;
                        double fm = EvaluateCubic(c0, c1, c2, c3, mid);
                        if ((flo < 0 && fm < 0) || (flo > 0 && fm > 0)) { lo = mid; flo = fm; }
                        else hi = mid;
                    }
                    candidates.Add((lo + hi) / 2);
                }
            }
            ClosestApproach result = new ClosestApproach { Seconds = 0, DistanceKm = r.Length };
            foreach (double time in candidates)
            {
                double distance = (r + v * time + a * (0.5 * time * time)).Length;
                if (distance < result.DistanceKm) { result.DistanceKm = distance; result.Seconds = time; }
            }
            return result;
        }

        private static double EvaluateCubic(double c0, double c1, double c2, double c3, double t)
        {
            return ((c3 * t + c2) * t + c1) * t + c0;
        }
        private static void AddInterior(List<double> cuts, double value, double max)
        {
            if (value > 0 && value < max) cuts.Add(value);
        }

        /// <summary>
        /// A conservative speed guideline for a 90-degree, constant-speed turn.
        /// Delay is spent closing radially before the turn. This is not an optimal-control solution.
        /// </summary>
        public static double SafeTurnSpeed(double releaseDistanceKm, double desiredMinimumKm,
            double accelerationKmPerSecondSquared, double delaySeconds)
        {
            Guard.Nonnegative(releaseDistanceKm, "releaseDistanceKm");
            Guard.Nonnegative(desiredMinimumKm, "desiredMinimumKm");
            Guard.Nonnegative(accelerationKmPerSecondSquared, "accelerationKmPerSecondSquared");
            Guard.Nonnegative(delaySeconds, "delaySeconds");
            if (desiredMinimumKm == 0) throw new ArgumentOutOfRangeException("desiredMinimumKm");
            if (releaseDistanceKm <= desiredMinimumKm || accelerationKmPerSecondSquared == 0) return 0;
            double lo = 0;
            double hi = Math.Sqrt(accelerationKmPerSecondSquared *
                (releaseDistanceKm * releaseDistanceKm - desiredMinimumKm * desiredMinimumKm) / (2 * desiredMinimumKm));
            for (int i = 0; i < 70; i++)
            {
                double speed = (lo + hi) / 2;
                double distanceAtTurn = releaseDistanceKm - speed * delaySeconds;
                double radius = speed * speed / accelerationKmPerSecondSquared;
                double closest = Math.Sqrt(distanceAtTurn * distanceAtTurn + radius * radius) - radius;
                if (distanceAtTurn >= desiredMinimumKm && closest >= desiredMinimumKm) lo = speed;
                else hi = speed;
            }
            return lo;
        }

        public static FlightPlan Plan(FlightContext context, FlightPlannerConfig config)
        {
            if (context == null) throw new ArgumentNullException("context");
            if (config == null) throw new ArgumentNullException("config");
            config.Validate();
            Guard.Nonnegative(context.AvailableAccelerationKmPerSecondSquared, "availableAcceleration");
            Guard.Nonnegative(context.RemainingDeltaVKmPerSecond, "remainingDeltaV");
            Guard.Nonnegative(context.NextWaypointSeconds, "nextWaypointSeconds");
            Guard.Nonnegative(context.ReleaseElapsedSeconds, "releaseElapsedSeconds");
            Guard.Nonnegative(context.TurnControlDelaySeconds, "turnControlDelaySeconds");
            if (context.VisibleThreats == null) throw new ArgumentNullException("VisibleThreats");
            HashSet<string> ids = new HashSet<string>();
            foreach (ThreatTrack item in context.VisibleThreats)
                if (item == null || !ids.Add(item.ThreatId)) throw new ArgumentException("Invalid threat tracks.");
            FlightPlan result = new FlightPlan();
            result.Phase = context.Phase;
            result.ManeuverAccelerationBudget = context.AvailableAccelerationKmPerSecondSquared * config.ManeuverAccelerationFraction;
            result.ReservedAccelerationBudget = context.AvailableAccelerationKmPerSecondSquared - result.ManeuverAccelerationBudget;
            double controlDelay = Math.Max(config.AttitudeAndControlDelaySeconds, context.TurnControlDelaySeconds);
            result.RecommendedRelativeSpeedLimit = SafeTurnSpeed(config.ReleaseDistanceKm,
                config.PreferredSeparationKm, result.ManeuverAccelerationBudget,
                config.ExpectedDischargeSeconds + controlDelay);
            // A constant-speed quarter turn alone costs pi/2 * speed in delta-v. Keep this
            // reserve before accelerating; actual guidance may use a less expensive turn.
            result.RecommendedRelativeSpeedLimit = Math.Min(result.RecommendedRelativeSpeedLimit,
                context.RemainingDeltaVKmPerSecond / (Math.PI * 0.5));
            result.MinimumPredictedCoastSeparation = Double.PositiveInfinity;
            if (context.ManualControl)
            {
                result.Intent = FlightIntent.AwaitManualOrders;
                result.Reason = "Manual control owns thrust, weapons, and navigation.";
                return result;
            }
            ThreatTrack primary = SelectPrimary(context, config);
            ThreatTrack defensive = SelectDefensiveThreat(context);
            if (primary == null)
            {
                result.Intent = context.Phase == FlightPhase.Formation ? FlightIntent.HoldFormation : FlightIntent.NoseTowardThreat;
                result.RequestDisengage = context.Phase != FlightPhase.Formation;
                result.Reason = "No visible threat; retain the current flight path and let the battle adapter decide exit eligibility.";
                return result;
            }
            Vector3d r = context.Position - primary.Position;
            Vector3d v = context.Velocity - primary.Velocity;
            double range = r.Length;
            result.TargetId = primary.ThreatId;
            result.ObservedRelativeSpeed = v.Length;
            result.DefensiveNoseDirection = (defensive.Position - context.Position).Normalized;
            result.SuggestedEscapeDirection = EscapeDirection(r, v, context.PreferredEscapeSide);
            bool safeCoast = true;
            bool nearbyIntrusion = false;
            foreach (ThreatTrack threat in context.VisibleThreats)
            {
                Vector3d localR = context.Position - threat.Position;
                Vector3d localV = context.Velocity - threat.Velocity;
                // Proposed coast means own translational acceleration is zero.
                ClosestApproach future = PredictClosestApproach(localR, localV,
                    threat.ObservedAcceleration * -1, config.CoastPredictionSeconds);
                result.MinimumPredictedCoastSeparation = Math.Min(result.MinimumPredictedCoastSeparation, future.DistanceKm);
                if (future.DistanceKm < config.MinimumSeparationKm + config.CoastSafetyMarginKm) safeCoast = false;
                if (localR.Length < config.MinimumSeparationKm) nearbyIntrusion = true;
            }
            double outward = range > 0 ? Vector3d.Dot(r, v) / range : 0;
            safeCoast = safeCoast && outward >= config.MinimumOutwardSpeedKmPerSecond;
            bool escapePhase = context.Phase == FlightPhase.LateralEgress || context.Phase == FlightPhase.ArmoredCoast;
            if (escapePhase || !context.HasOffensiveAmmunition || nearbyIntrusion)
            {
                result = EscapePlan(context, result, safeCoast, nearbyIntrusion);
                result.EnableMissileOffense = context.HasOffensiveAmmunition && range <= config.ReleaseDistanceKm;
                return result;
            }

            if (context.Phase == FlightPhase.Formation)
            {
                bool approach = false;
                foreach (ThreatTrack threat in context.VisibleThreats)
                {
                    ClosestApproach prediction = PredictClosestApproach(context.Position - threat.Position,
                        context.Velocity - threat.Velocity, context.ObservedAcceleration - threat.ObservedAcceleration,
                        context.NextWaypointSeconds);
                    if (prediction.DistanceKm <= config.AttackTriggerKm) approach = true;
                }
                if (!approach)
                {
                    result.Intent = FlightIntent.HoldFormation;
                    result.Reason = "No observed enemy track enters the attack envelope before the next waypoint.";
                    return result;
                }
                result.Phase = FlightPhase.Approach;
            }
            if (context.RemainingDeltaVKmPerSecond <= 0 || result.ManeuverAccelerationBudget == 0)
            {
                result = EscapePlan(context, result, safeCoast, true);
                result.Reason = "No propulsion reserve; request withdrawal and protect the threatened facing without inventing acceleration.";
                return result;
            }
            if (context.IncomingProjectileRequiresEvasion)
            {
                result.Intent = FlightIntent.EmergencyEvasion;
                result.NeedsNavigationSolution = true;
                result.EnableMissileOffense = context.HasOffensiveAmmunition && range <= config.ReleaseDistanceKm;
                result.Reason = "An actual projectile threat overrides the attack route; solve one constrained maneuver.";
                return result;
            }
            if (range <= config.ReleaseDistanceKm)
            {
                double delayRemaining = context.Phase == FlightPhase.WeaponRelease
                    ? Math.Max(0, config.ExpectedDischargeSeconds - context.ReleaseElapsedSeconds)
                    : config.ExpectedDischargeSeconds;
                double emergencyLimit = SafeTurnSpeed(range, config.MinimumSeparationKm,
                    result.ManeuverAccelerationBudget, delayRemaining + controlDelay);
                bool timedOut = context.Phase == FlightPhase.WeaponRelease &&
                    context.ReleaseElapsedSeconds >= config.ReleaseTimeoutSeconds;
                bool unsafeWait = v.Length > emergencyLimit && !safeCoast;
                if (timedOut || unsafeWait)
                {
                    result = EscapePlan(context, result, safeCoast, unsafeWait);
                    // Weapon commands need not hold the escape route hostage. Continue valid shots
                    // while turning only if the actual target remains in the release envelope.
                    result.EnableMissileOffense = context.HasOffensiveAmmunition;
                    result.Reason = timedOut
                        ? "Release timeout: withdraw with remaining ammunition; do not wait indefinitely for ECM or cooldown."
                        : "Waiting for the full magazine would violate the turn guideline; begin escape now.";
                    return result;
                }
                result.Phase = FlightPhase.WeaponRelease;
                result.Intent = FlightIntent.FireOffensiveWeapons;
                result.EnableMissileOffense = true;
                result.Reason = "Actual target is inside the release envelope; use native offensive fire until empty or unsafe.";
                return result;
            }
            if (context.Phase == FlightPhase.WeaponRelease)
            {
                // A fast target escaped the gate: don't enable fire against an arbitrary distant fallback.
                result = EscapePlan(context, result, safeCoast, false);
                result.Reason = "The release target left the envelope; withdraw rather than chase it with an open fire gate.";
                return result;
            }
            double immediateTurnLimit = SafeTurnSpeed(range, config.MinimumSeparationKm,
                result.ManeuverAccelerationBudget, controlDelay);
            if (!safeCoast && v.Length > immediateTurnLimit)
            {
                result = EscapePlan(context, result, false, true);
                result.Reason = "Even turning now threatens minimum separation; turn sideways immediately rather than waiting for the release gate.";
                return result;
            }
            result.Phase = FlightPhase.Approach;
            result.Intent = v.Length < result.RecommendedRelativeSpeedLimit * 0.98
                ? FlightIntent.AccelerateWithinLimit
                : (v.Length > result.RecommendedRelativeSpeedLimit
                    ? FlightIntent.ReduceClosingSpeedOrAbort : FlightIntent.CoastWithinLimit);
            result.NeedsNavigationSolution = true;
            result.Reason = v.Length > result.RecommendedRelativeSpeedLimit
                ? "Relative speed already exceeds the approach guideline; the navigation adapter must plan deceleration or abort."
                : "Approach with a relative-speed limit; acceleration, turning, and avoidance share one maneuver budget.";
            return result;
        }

        private static FlightPlan EscapePlan(FlightContext context, FlightPlan plan, bool safeCoast, bool urgent)
        {
            plan.RequestDisengage = true;
            plan.EnableMissileOffense = false;
            bool canManeuver = context.RemainingDeltaVKmPerSecond > 0 && plan.ManeuverAccelerationBudget > 0;
            if (safeCoast && !context.IncomingProjectileRequiresEvasion)
            {
                plan.Phase = FlightPhase.ArmoredCoast;
                plan.Intent = FlightIntent.NoseTowardThreat;
                plan.Reason = "Observed tracks permit coasting outward; hold nose armor toward the main visible threat.";
            }
            else
            {
                plan.Phase = FlightPhase.LateralEgress;
                plan.Intent = canManeuver
                    ? (urgent || context.IncomingProjectileRequiresEvasion ? FlightIntent.EmergencyEvasion : FlightIntent.PlanLateralEscape)
                    : FlightIntent.NoseTowardThreat;
                plan.NeedsNavigationSolution = canManeuver;
                plan.Reason = canManeuver
                    ? "Coasting is not safe against the observed tracks; solve a constrained lateral escape before pointing nose armor."
                    : "Unable to maneuver: preserve armor attitude and report that safe separation cannot be assured.";
            }
            return plan;
        }
        private static ThreatTrack SelectPrimary(FlightContext context, FlightPlannerConfig config)
        {
            ThreatTrack selected = null;
            ThreatTrack assigned = null;
            double assignedDistance = Double.PositiveInfinity;
            double nearest = Double.PositiveInfinity;
            foreach (ThreatTrack threat in context.VisibleThreats)
            {
                double distance = (context.Position - threat.Position).LengthSquared;
                if (threat.ThreatId == context.AssignedTargetId) { assigned = threat; assignedDistance = distance; }
                if (distance < nearest) { nearest = distance; selected = threat; }
            }
            if (assigned != null && nearest >= assignedDistance * config.TargetSwitchDistanceRatio * config.TargetSwitchDistanceRatio)
                return assigned;
            return selected;
        }
        private static ThreatTrack SelectDefensiveThreat(FlightContext context)
        {
            ThreatTrack selected = null;
            double score = -1;
            foreach (ThreatTrack threat in context.VisibleThreats)
            {
                double candidate = (1 + threat.Priority) / Math.Max(1, (context.Position - threat.Position).LengthSquared);
                if (candidate > score) { score = candidate; selected = threat; }
            }
            return selected;
        }
        private static Vector3d EscapeDirection(Vector3d r, Vector3d v, Vector3d preferred)
        {
            Vector3d radial = r.Length > 1e-12 ? r.Normalized : new Vector3d(0, 1, 0);
            Vector3d tangent = v - radial * Vector3d.Dot(v, radial);
            if (tangent.Length < 0.01) tangent = preferred - radial * Vector3d.Dot(preferred, radial);
            if (tangent.Length < 1e-9) tangent = Vector3d.Cross(radial,
                Math.Abs(radial.Y) < 0.9 ? new Vector3d(0, 1, 0) : new Vector3d(1, 0, 0));
            // A direction hint, not a demand for instantaneous side thrust. Nose alignment
            // and the main-engine thrust cone must be solved by the real navigation system.
            return (tangent.Normalized + radial * 0.35).Normalized;
        }
    }
}
