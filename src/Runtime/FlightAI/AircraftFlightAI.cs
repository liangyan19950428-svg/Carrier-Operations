using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using CarrierOperations.Core;
using HarmonyLib;
using PavonisInteractive.TerraInvicta;
using PavonisInteractive.TerraInvicta.Actions;
using PavonisInteractive.TerraInvicta.GamePlayScript.AI;
using PavonisInteractive.TerraInvicta.Ship;
using PavonisInteractive.TerraInvicta.SpaceCombat;
using UnityEngine;
using PlanVector = CarrierOperations.Core.Vector3d;

namespace CarrierOperations.Runtime.FlightAI
{
    // Runs on the native simulation-time AI scheduler. Never writes a transform,
    // actual velocity, propellant amount, hit probability, or enemy future path.
    internal static class AircraftFlightAI
    {
        private sealed class Flight
        {
            internal CombatShipController Ship;
            internal CombatShipController Carrier;
            internal FlightPhase Phase = FlightPhase.Formation;
            internal readonly AircraftWeapons Weapons = new AircraftWeapons();
            internal TIDateTime NextDecision;
            internal TIDateTime NextThreatScan;
            internal TIDateTime ReleaseStarted;
            internal TIDateTime PlannedAnchor;
            internal string Target;
            internal Vector3 EscapeSide;
            internal Vector3 FormationOffset;
            internal Vector3 EvasionDirection;
            internal bool Threatened;
            internal bool Enabled;
            internal bool DisengageIssued;
            internal bool OwnsDisengage;
            internal FlightIntent LastIntent;
            internal string ManualReason;
        }

        private static readonly Dictionary<TISpaceShipState, Flight> flights = new Dictionary<TISpaceShipState, Flight>();
        private static readonly FlightPlannerConfig config = new FlightPlannerConfig();
        internal static bool ApplyingOrders { get; private set; }

        // Return true only when vanilla still owns this ship's behaviour tree.
        internal static bool Update(CombatShipBehaviourTree tree, TIDateTime now)
        {
            CombatShipController ship = tree.SharedData == null ? null : tree.SharedData.ShipController;
            CombatShipController registered, carrier;
            if (!Main.Active || ship == null || !CombatAircraftRegistry.TryGetDeployment(ship.ShipState, out registered, out carrier) ||
                registered != ship) return true;
            if (ship.departed || ship.isDestroyed || ship.destructionTriggered || !ship.gameObject.activeInHierarchy) return false;
            Flight flight = GetFlight(ship, carrier);
            if (!ship.ShipState.combatAIControl)
            { ControlChanged(ship.ShipState); return false; }
            if (ship.combatMgr == null || ship.combatMgr.combatEnded || ship.combatMgr.IsInFormationSelectionMode) return false;
            if (flight.NextDecision != null && now < flight.NextDecision) return false;
            flight.NextDecision = new TIDateTime(now);
            flight.NextDecision.AddSeconds(1.0);
            ApplyingOrders = true;
            try
            {
                if (!flight.Enabled)
                {
                    flight.Enabled = true;
                    flight.PlannedAnchor = null;
                    flight.DisengageIssued = ship.ShipState.disengageFromCombat;
                    if (flight.DisengageIssued) flight.Phase = FlightPhase.LateralEgress;
                    // Only explicit AI takeover clears earlier continuous manual
                    // maneuvers. Releasing AI never clears a player's new order.
                    ship.ShipState.activeCombatManeuvers.Clear();
                    ship.CancelDefensiveManuevers();
                    ship._waypointNavigationController.CancelAllStop();
                    ship._waypointNavigationController.CancelMatchVelocity();
                    ship._waypointNavigationController.PadlockEnabled = false;
                    flight.Weapons.SetAttackWindow(ship, null, false);
                }
                Step(flight, now);
            }
            catch (Exception error)
            {
                flight.ManualReason = UI.AviationText.T("AI 已停止，可改为手动指挥；详情见游戏日志");
                Main.Log("[Aircraft AI] Handing control back for " + ship.ShipState.displayName + ": " + error);
                // Fail to manual, not to the ordinary battle-line behaviour tree.
                ship.ShipState.SetAIControl(false);
            }
            finally { ApplyingOrders = false; }
            return false;
        }

        private static void Step(Flight flight, TIDateTime now)
        {
            CombatShipController ship = flight.Ship;
            AircraftNavigationForecast forecast = AircraftNavigation.Forecast(ship, now);
            if (forecast == null)
            {
                flight.Weapons.SetAttackWindow(ship, null, false);
                return; // vanilla cycles expired anchors on its next ship update
            }
            Dictionary<string, CombatantController> targets = new Dictionary<string, CombatantController>(StringComparer.Ordinal);
            List<ThreatTrack> tracks = new List<ThreatTrack>();
            foreach (CombatantController target in ship.enemyCombatants)
            {
                if (!UsableTarget(ship, target)) continue;
                string id = target.combatTargetableState.GetTargetableState().ID.ToString();
                if (targets.ContainsKey(id)) continue;
                targets.Add(id, target);
                tracks.Add(new ThreatTrack(id, ToKm(target.position), ToKm(target.velocityVector),
                    ToKm(target.accelerationVector), 0));
            }
            if (flight.NextThreatScan == null || now >= flight.NextThreatScan)
            {
                flight.NextThreatScan = new TIDateTime(now);
                flight.NextThreatScan.AddSeconds(10.0);
                flight.Threatened = FindProjectileThreat(ship, out flight.EvasionDirection);
            }
            double anchorDelay = Math.Max(0, (forecast.StartTime - now).TotalSeconds);
            float turnTime = RotationTrajectory.TimeRequiredForHeadingRotation(forecast.Rotation,
                Quaternion.AngleAxis(120f, forecast.Rotation * Vector3.up) * forecast.Rotation,
                ship.angular_acceleration_rads2, ship.max_angular_velocity_rads_s);
            double controlDelay = anchorDelay + (Finite(turnTime) ? turnTime : 600f);
            bool rounds = AircraftWeapons.HasOffensiveAmmunition(ship);
            bool beamWindow = AircraftWeapons.HasEnergyOffense(ship) &&
                (flight.ReleaseStarted == null || (now - flight.ReleaseStarted).TotalSeconds < config.ReleaseTimeoutSeconds);
            FlightContext context = new FlightContext {
                Phase = flight.Phase, Position = ToKm(ship.position), Velocity = ToKm(ship.velocityVector),
                ObservedAcceleration = ToKm(ship.accelerationVector),
                AvailableAccelerationKmPerSecondSquared = Math.Max(0, ship.acceleration / 0.05f),
                RemainingDeltaVKmPerSecond = Math.Max(0, ship.ShipState.AvailableDeltaVForCombat_kps()),
                VisibleThreats = tracks, AssignedTargetId = flight.Target,
                NextWaypointSeconds = anchorDelay, TurnControlDelaySeconds = controlDelay,
                HasOffensiveAmmunition = rounds || beamWindow,
                ReleaseElapsedSeconds = flight.ReleaseStarted == null ? 0 : Math.Max(0, (now - flight.ReleaseStarted).TotalSeconds),
                IncomingProjectileRequiresEvasion = flight.Threatened,
                PreferredEscapeSide = ToKm(flight.EscapeSide), ManualControl = false
            };
            FlightPlan plan = FlightPlanner.Plan(context, config);
            CombatantController primary = null;
            if (plan.TargetId != null) targets.TryGetValue(plan.TargetId, out primary);
            // Beam-only craft receive one bounded firing pass; never a perpetual
            // energy-weapon wait and never an automatic second attack run.
            bool gate = plan.EnableMissileOffense && (rounds || beamWindow);
            if (gate && flight.ReleaseStarted == null) flight.ReleaseStarted = new TIDateTime(now);
            flight.Weapons.SetAttackWindow(ship, primary, gate);
            if (plan.RequestDisengage && !flight.DisengageIssued)
            {
                flight.OwnsDisengage = AircraftWeapons.RequestDisengageOnce(ship);
                flight.DisengageIssued = flight.OwnsDisengage || ship.ShipState.disengageFromCombat;
            }
            if (flight.Phase != plan.Phase)
                Main.Log("[Aircraft AI] " + ship.ShipState.displayName + " " + flight.Phase + " -> " + plan.Phase);
            bool changed = flight.Phase != plan.Phase || flight.LastIntent != plan.Intent;
            flight.Phase = plan.Phase; flight.Target = plan.TargetId; flight.LastIntent = plan.Intent;
            // At most one routine navigation plan per future anchor. A phase
            // change can replace only that still-uncommitted leg, never history.
            if (!changed && flight.PlannedAnchor != null &&
                flight.PlannedAnchor.ExportTime() == forecast.StartTime.ExportTime()) return;
            if (ship.InCollisionAvoidanceManeuver) return;
            if (Navigate(flight, plan, primary, forecast))
                flight.PlannedAnchor = new TIDateTime(forecast.StartTime);
        }

        private static bool Navigate(Flight flight, FlightPlan plan, CombatantController target,
            AircraftNavigationForecast forecast)
        {
            CombatShipController ship = flight.Ship;
            Vector3 nose = FromKm(plan.DefensiveNoseDirection);
            if (nose.sqrMagnitude < 0.000001f) nose = forecast.Rotation * Vector3.forward;
            float fraction = (float)config.ManeuverAccelerationFraction;
            float dv = Math.Max(0, ship.ShipState.AvailableDeltaVForCombat_kps());
            switch (plan.Intent)
            {
                case FlightIntent.HoldFormation:
                    return FollowMother(flight, forecast, fraction, dv);
                case FlightIntent.AccelerateWithinLimit:
                    if (target == null) return AircraftNavigation.CoastFacing(ship, nose);
                    Vector3 closing = (target.position - ship.position).normalized;
                    Vector3 desiredVelocity = target.velocityVector + closing *
                        SpaceCombatManager.kps_to_scale((float)plan.RecommendedRelativeSpeedLimit);
                    Vector3 delta = desiredVelocity - forecast.Velocity;
                    float ramp = Mathf.Min(fraction, delta.magnitude /
                        Mathf.Max(0.0000001f, ship.acceleration * forecast.DurationSeconds));
                    return AircraftNavigation.TryThrust(ship, delta, ramp, dv);
                case FlightIntent.CoastWithinLimit:
                case FlightIntent.FireOffensiveWeapons:
                case FlightIntent.NoseTowardThreat:
                    return AircraftNavigation.CoastFacing(ship, nose);
                case FlightIntent.ReduceClosingSpeedOrAbort:
                    // A small overshoot of the preferred 450km margin should
                    // stop further acceleration, not cancel the entire pass.
                    // Core separately orders egress at the hard 400km envelope.
                    return AircraftNavigation.CoastFacing(ship, nose);
                case FlightIntent.PlanLateralEscape:
                    return AircraftNavigation.TryThrust(ship, FromKm(plan.SuggestedEscapeDirection), fraction, dv);
                case FlightIntent.EmergencyEvasion:
                    Vector3 escape = FromKm(plan.SuggestedEscapeDirection).normalized;
                    if (flight.Threatened) escape = (escape + flight.EvasionDirection.normalized * 0.6f).normalized;
                    return AircraftNavigation.TryThrust(ship, escape, fraction, dv);
            }
            return false;
        }

        private static bool FollowMother(Flight flight, AircraftNavigationForecast forecast, float fraction, float dv)
        {
            CombatShipController carrier = flight.Carrier, ship = flight.Ship;
            if (carrier == null || carrier.departed || carrier.isDestroyed || carrier.destructionTriggered)
                return AircraftNavigation.CoastFacing(ship, forecast.Rotation * Vector3.forward);
            float interval = forecast.DurationSeconds;
            // Friendly formation data may be consulted. Enemy future waypoints
            // are never read; threats are extrapolated from observed motion only.
            Vector3 destination = carrier.positionAtTime(forecast.EndTime.ExportTime()) + flight.FormationOffset;
            Vector3 correction = destination - forecast.Position - forecast.Velocity * interval;
            if (correction.magnitude < SpaceCombatManager.km_to_scale(0.1f))
                return AircraftNavigation.CoastFacing(ship, carrier.rotation * Vector3.forward);
            float requested = 2f * correction.magnitude / (interval * interval);
            return AircraftNavigation.TryThrust(ship, correction, Mathf.Min(fraction,
                requested / Mathf.Max(0.0000001f, ship.acceleration)), dv);
        }

        private static bool UsableTarget(CombatShipController ship, CombatantController target)
        {
            return target != null && !target.isDestroyed && !target.destructionTriggered &&
                target.faction != ship.faction && target.gameObject.activeInHierarchy &&
                target.combatTargetableState != null &&
                TIGameState.Valid(target.combatTargetableState.GetTargetableState()) &&
                (target.ref_shipController == null || !target.ref_shipController.departed);
        }

        private static bool FindProjectileThreat(CombatShipController ship, out Vector3 escape)
        {
            escape = Vector3.zero;
            float earliest = float.PositiveInfinity;
            float radius = SpaceCombatManager.km_to_scale(Mathf.Max(0.05f, ship.ShipState.hull.length_m / 1000f));
            foreach (Collider collider in ship.ModelController._shipModalPhysicsColliders)
                if (collider != null && collider.enabled && !collider.isTrigger)
                    radius = Mathf.Max(radius, collider.bounds.extents.magnitude);
            foreach (ProjectileController projectile in ship.combatMgr._projectiles.Values)
            {
                if (projectile == null || projectile.hasHit || projectile.beenDestroyed || !projectile.clearedLauncher ||
                    projectile.projectileState == null || projectile.projectileState.shootingFaction == ship.faction) continue;
                Vector3 r = projectile.position - ship.position;
                Vector3 v = projectile.velocityVector - ship.velocityVector;
                if (v.sqrMagnitude < 0.00000001f) continue;
                float seconds = -Vector3.Dot(r, v) / v.sqrMagnitude;
                if (seconds <= 0f || seconds > 60f || seconds >= earliest ||
                    (r + v * seconds).sqrMagnitude > radius * radius * 2.25f) continue;
                Vector3 side = Vector3.Cross(v.normalized, ship.transform.up);
                if (side.sqrMagnitude < 0.000001f) side = ship.transform.right;
                if (Vector3.Dot(side, ship.transform.right) < 0f) side = -side;
                escape = side.normalized; earliest = seconds;
            }
            return !float.IsPositiveInfinity(earliest);
        }

        private static Flight GetFlight(CombatShipController ship, CombatShipController carrier)
        {
            Flight flight;
            if (flights.TryGetValue(ship.ShipState, out flight)) return flight;
            int parity = ship.ShipState.ID.ToString().Sum(c => (int)c) & 1;
            flight = new Flight { Ship = ship, Carrier = carrier,
                EscapeSide = ship.transform.right * (parity == 0 ? 1f : -1f),
                FormationOffset = carrier == null ? Vector3.zero : ship.position - carrier.position };
            flights.Add(ship.ShipState, flight);
            return flight;
        }

        internal static void ControlChanged(TISpaceShipState ship)
        {
            CombatShipController fighter, carrier;
            if (!Main.Active || !CombatAircraftRegistry.TryGetDeployment(ship, out fighter, out carrier)) return;
            Flight flight = GetFlight(fighter, carrier);
            bool previousScope = ApplyingOrders;
            ApplyingOrders = true;
            try
            {
                if (ship.combatAIControl)
                {
                    flight.ManualReason = null;
                    // Native weapon updates run before the first AI tree tick.
                    // Close the gate synchronously on launch or AI activation.
                    if (!flight.Enabled) flight.Weapons.SetAttackWindow(fighter, null, false);
                }
                else
                {
                    flight.Enabled = false;
                    flight.Weapons.RestoreForManualControl(fighter);
                    if (flight.OwnsDisengage && ship.disengageFromCombat)
                        ship.faction.playerControl.StartAction(new SetDisengageStatus(ship, false));
                    flight.OwnsDisengage = false;
                    flight.DisengageIssued = ship.disengageFromCombat;
                }
                flight.NextDecision = null; flight.PlannedAnchor = null;
            }
            catch (Exception error)
            {
                flight.Weapons.Forget();
                flight.ManualReason = UI.AviationText.T("控制切换未完成，请重新选择托管或手动控制");
                Main.Log("[Aircraft AI] Weapon handoff failed: " + error);
                if (ship.combatAIControl) ship.SetAIControl(false);
            }
            finally { ApplyingOrders = previousScope; }
        }

        internal static void PlayerTakesControl(TISpaceShipState ship, bool keepWeaponChoices,
            string reason = null)
        {
            CombatShipController fighter, carrier;
            if (ApplyingOrders || ship == null || !ship.combatAIControl || !ship.faction.isActivePlayer ||
                !CombatAircraftRegistry.TryGetDeployment(ship, out fighter, out carrier)) return;
            Flight flight;
            if (keepWeaponChoices && flights.TryGetValue(ship, out flight)) flight.Weapons.Forget();
            GetFlight(fighter, carrier).ManualReason = reason ?? UI.AviationText.T("玩家下达手动指令");
            ship.faction.playerControl.StartAction(new SetAIControlAction(ship, false));
        }

        internal static void BeforeControlChanged(TISpaceShipState ship, bool setting)
        {
            CombatShipController fighter, carrier;
            if (!Main.Active || ship == null || setting || !ship.combatAIControl ||
                !CombatAircraftRegistry.TryGetDeployment(ship, out fighter, out carrier)) return;
            Flight flight = GetFlight(fighter, carrier);
            if (String.IsNullOrEmpty(flight.ManualReason)) flight.ManualReason = UI.AviationText.T("AI 托管已关闭");
            Main.Log("[Aircraft AI] " + ship.displayName + " [" + ship.ID + "] AI -> Manual: " + flight.ManualReason);
        }

        // A read-only view for the HUD. Reading a status must never create a flight,
        // alter the selected target, or take control away from the player.
        internal static bool TryReadStatus(TISpaceShipState ship, out string status)
        {
            status = null;
            CombatShipController fighter, carrier;
            if (!Main.Active || ship == null || ship.faction == null || !ship.faction.isActivePlayer ||
                !CombatAircraftRegistry.TryGetDeployment(ship, out fighter, out carrier) ||
                fighter.departed || fighter.isDestroyed || fighter.destructionTriggered ||
                !fighter.gameObject.activeInHierarchy || fighter.combatMgr.combatEnded) return false;
            if (!ship.combatAIControl)
            {
                Flight manualFlight;
                string reason = flights.TryGetValue(ship, out manualFlight) ? manualFlight.ManualReason : null;
                status = UI.AviationText.T("舰载突击 · 手动控制\n") +
                    (String.IsNullOrEmpty(reason) ? UI.AviationText.T("启用托管后自动接敌、发射及撤离") : reason);
                return true;
            }
            Flight flight;
            if (!flights.TryGetValue(ship, out flight) || !flight.Enabled)
            {
                status = UI.AviationText.T("舰载突击 · 已开启托管\n等待战斗时间推进后执行");
                return true;
            }
            string phase;
            switch (flight.Phase)
            {
                case FlightPhase.Approach: phase = UI.AviationText.T("接敌"); break;
                case FlightPhase.WeaponRelease: phase = UI.AviationText.T("发射"); break;
                case FlightPhase.LateralEgress: phase = UI.AviationText.T("侧向脱离"); break;
                case FlightPhase.ArmoredCoast: phase = UI.AviationText.T("舰首朝敌滑行"); break;
                default: phase = UI.AviationText.T("随舰编队"); break;
            }
            status = UI.AviationText.T("舰载突击 · ") + phase + UI.AviationText.T("\nAI 托管中；手动指令可接管");
            return true;
        }

        internal static void Forget(TISpaceShipState ship)
        {
            Flight flight;
            if (ship != null && flights.TryGetValue(ship, out flight)) { flight.Weapons.Forget(); flights.Remove(ship); }
        }
        internal static void PreservePlayerDisengage(TISpaceShipState ship)
        {
            Flight flight;
            if (ship != null && flights.TryGetValue(ship, out flight)) flight.OwnsDisengage = false;
        }
        internal static void ClearAll()
        {
            foreach (Flight flight in flights.Values) flight.Weapons.Forget();
            flights.Clear(); AircraftWeapons.ClearAll();
        }
        private static bool Finite(float value) { return !float.IsNaN(value) && !float.IsInfinity(value); }
        private static PlanVector ToKm(Vector3 value) { return new PlanVector(value.x / 0.05, value.y / 0.05, value.z / 0.05); }
        private static Vector3 FromKm(PlanVector value) { return new Vector3((float)value.X, (float)value.Y, (float)value.Z) * 0.05f; }
    }

    [HarmonyPatch(typeof(CombatShipBehaviourTree), "Update")]
    internal static class AircraftBehaviourDispatch
    {
        private static bool Prefix(CombatShipBehaviourTree __instance, TIDateTime time)
        { return AircraftFlightAI.Update(__instance, time); }
    }

    [HarmonyPatch(typeof(TISpaceShipState), "SetAIControl")]
    internal static class AircraftManualControlChanged
    {
        private static void Prefix(TISpaceShipState __instance, bool setting)
        { AircraftFlightAI.BeforeControlChanged(__instance, setting); }
        private static void Postfix(TISpaceShipState __instance) { AircraftFlightAI.ControlChanged(__instance); }
    }

    [HarmonyPatch(typeof(TIShipCommandTemplate), "OnExecuteCommand")]
    internal static class AircraftManualCommandTakesControl
    {
        private static void Prefix(TIShipCommandTemplate __instance, TISpaceShipState ship)
        {
            if (AircraftManualInput.NativeMaintenance) return;
            if (__instance is SetAIControlCommand || __instance is ReleaseAIControlCommand) return;
            if (__instance is FocusFireCommand || __instance is AttackCommand || __instance is BalancedCommand ||
                __instance is DefensiveCommand || __instance is FortifyCommand)
            {
                // These explicit commands have already applied the player's
                // chosen weapon modes before OnExecuteCommand is raised.
                AircraftFlightAI.PlayerTakesControl(ship, true, UI.AviationText.T("玩家下达武器指令"));
                return;
            }
            if (!__instance.TriggersManeuver && !(__instance is SelectTargetCommand) &&
                !(__instance is SelectSalvoTargetCommand) && !(__instance is ClearTargetCommand) &&
                !(__instance is DisengageCommand) && !(__instance is CancelDisengageCommand)) return;
            AircraftFlightAI.PlayerTakesControl(ship, false);
        }
    }

    [HarmonyPatch(typeof(SetWeaponModeAction), "Execute")]
    internal static class AircraftManualWeaponTakesControl
    {
        private static void Prefix(GameStateID ___shipID)
        {
            // This action is also used by target-departure cleanup and salvo
            // completion. Only an explicit weapon-UI edit is player takeover.
            if (AircraftManualInput.WeaponEdit)
                AircraftFlightAI.PlayerTakesControl(___shipID.GetState<TISpaceShipState>(), false,
                    UI.AviationText.T("玩家修改武器模式"));
        }
    }

    [HarmonyPatch(typeof(DisengageCommand), "OnCommandExecute")]
    internal static class AircraftExplicitDisengageTakesControl
    {
        private static void Prefix(TISpaceShipState ship)
        {
            AircraftFlightAI.PreservePlayerDisengage(ship);
            AircraftFlightAI.PlayerTakesControl(ship, false);
        }
    }
}
