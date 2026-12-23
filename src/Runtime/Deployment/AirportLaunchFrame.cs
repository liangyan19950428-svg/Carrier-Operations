using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using PavonisInteractive.TerraInvicta;
using PavonisInteractive.TerraInvicta.SpaceCombat;
using UnityEngine;

namespace CarrierOperations.Runtime.Deployment
{
    // A remote airport has no combat transform. Never substitute the target
    // station's transform, an empty fleet average, or a strategy-world position.
    internal static class AirportLaunchFrame
    {
        private sealed class Frame
        {
            internal Vector3 Origin, Velocity;
            internal Quaternion Rotation;
            internal TIDateTime Time;
        }
        private static readonly Dictionary<string, Frame> frames = new Dictionary<string, Frame>();
        internal static void Get(SpaceCombatManager manager, TIFactionState faction,
            out Vector3 origin, out Vector3 velocity, out Quaternion rotation)
        {
            string key = manager.combatState.ID + "/" + faction.ID;
            Frame frame;
            if (!frames.TryGetValue(key, out frame))
            {
                bool first = manager.combatState.factions[0] == faction;
                Vector3 direction = first ? Vector3.forward : Vector3.back;
                Vector3 seed = first ? Vector3.zero : (Vector3)AccessTools.Field(typeof(SpaceCombatManager),
                    "scaledSecondFleetOffset").GetValue(manager);
                List<CombatShipController> friends = manager.activeShips.Where(s => s != null && s.faction == faction &&
                    !s.departed && !s.isDestroyed && AircraftLaunchSafety.Finite(s.position)).ToList();
                if (friends.Count > 0) seed = friends.Aggregate(Vector3.zero, (v, s) => v + s.position) / friends.Count;
                CombatShipController enemy = manager.activeShips.FirstOrDefault(s => s != null && s.faction != faction &&
                    !s.departed && !s.isDestroyed && AircraftLaunchSafety.Finite(s.position));
                if (enemy != null)
                {
                    Vector3 toward = enemy.position - seed;
                    if (toward.sqrMagnitude > 0.0001f && AircraftLaunchSafety.Finite(toward)) direction = toward.normalized;
                    // A delayed wave must not appear on top of an enemy that has
                    // crossed its initial deployment line while no friend existed.
                    if (friends.Count == 0 && toward.magnitude < SpaceCombatManager.km_to_scale(1000f))
                        seed = enemy.position - direction * SpaceCombatManager.km_to_scale(1000f);
                }
                seed -= direction * SpaceCombatManager.km_to_scale(20f);
                frame = new Frame { Origin = seed, Velocity = direction * SpaceCombatManager.km_to_scale(0.5f),
                    Rotation = Quaternion.LookRotation(direction), Time = new TIDateTime(TITimeState.Now()) };
                if (!AircraftLaunchSafety.Finite(frame.Origin) || !AircraftLaunchSafety.Finite(frame.Velocity) ||
                    !AircraftLaunchSafety.Finite(frame.Rotation)) throw new InvalidOperationException(UI.AviationText.T("机场出击点无效。"));
                frames.Add(key, frame);
            }
            origin = frame.Origin + frame.Velocity * (float)(TITimeState.Now() - frame.Time).TotalSeconds;
            velocity = frame.Velocity;
            rotation = frame.Rotation;
        }
        internal static void Clear() { frames.Clear(); }
    }
}
