using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using PavonisInteractive.TerraInvicta;
using PavonisInteractive.TerraInvicta.Actions;
using PavonisInteractive.TerraInvicta.Ship;
using PavonisInteractive.TerraInvicta.SpaceCombat;
using UnityEngine;

namespace CarrierOperations.Runtime.FlightAI
{
    // One instance belongs to one combat aircraft. The flight state owns its
    // lifetime, and explicitly restores these modes when the player takes over.
    internal sealed class AircraftWeapons
    {
        internal const float ReleaseRangeKm = 600f;

        private sealed class ManagedMode
        {
            internal FireMode Original;
            internal FireMode LastWritten;
        }

        private sealed class AttackWindow
        {
            internal CombatShipController Ship;
            internal CombatantController Target;
            internal bool Enabled;
        }

        private static readonly Dictionary<Weapon, AttackWindow> windows = new Dictionary<Weapon, AttackWindow>();
        private readonly Dictionary<Weapon, ManagedMode> modes = new Dictionary<Weapon, ManagedMode>();
        private readonly HashSet<Weapon> registeredWeapons = new HashSet<Weapon>();

        internal bool SetAttackWindow(CombatShipController ship, CombatantController target, bool enabled)
        {
            if (!CanControl(ship)) return false;

            bool targetValid = ValidTarget(ship, target);
            float distanceKm = targetValid
                ? SpaceCombatManager.scale_to_km(Vector3.Distance(ship.position, target.position))
                : float.PositiveInfinity;
            bool inWindow = enabled && targetValid && distanceKm <= ReleaseRangeKm;

            // Do not emit the original SelectTargetCommand each AI tick: that
            // command emits ShipCommandExecuted even when the target is unchanged.
            if (inWindow && ship.primaryTarget != target)
                ship.ShipState.faction.playerControl.StartAction(
                    new SetCombatPrimaryTargetAction(ship.ShipState, target.combatTargetableState));

            bool opened = false;
            foreach (Weapon weapon in Weapons(ship))
            {
                // Dedicated point defense has no Offense mode. Leave it under
                // its existing native defensive/guardian controller throughout.
                if (!Supports(weapon, FireMode.Offense)) continue;
                bool canAttack = inWindow && distanceKm <= weapon.weaponTemplate.targetingRange_km &&
                    IsOperable(ship, weapon);
                // Register the closed gate as well, before changing modes. A
                // native Offense fallback must not find another distant target
                // while this aircraft is waiting for its release window.
                windows[weapon] = new AttackWindow { Ship = ship, Target = target, Enabled = canAttack };
                registeredWeapons.Add(weapon);
                WriteMode(ship, weapon, canAttack ? FireMode.Offense : FireMode.Idle);
                opened |= canAttack;
            }
            return opened;
        }

        internal static bool HasOffensiveAmmunition(CombatShipController ship)
        {
            if (!IsLive(ship)) return false;
            foreach (Weapon weapon in Weapons(ship))
            {
                // Beams and other magazine-free equipment must never keep an
                // aircraft waiting forever for an impossible "magazine empty".
                if (!Supports(weapon, FireMode.Offense) || !weapon.weaponTemplate.hasMagazine()) continue;
                int rounds;
                if (ship.ShipState.ammo != null && ship.ShipState.ammo.TryGetValue(weapon.weaponData, out rounds) &&
                    rounds > 0 && !ship.ShipState.WeaponDamaged(weapon.weaponData)) return true;
            }
            return false;
        }

        internal static bool HasEnergyOffense(CombatShipController ship)
        {
            return IsLive(ship) && Weapons(ship).Any(weapon => Supports(weapon, FireMode.Offense) &&
                !weapon.weaponTemplate.hasMagazine() && IsOperable(ship, weapon));
        }

        internal void RestoreForManualControl(CombatShipController ship)
        {
            if (IsLive(ship) && ship.ShipState.combatAIControl) return;
            RemoveWindows();
            if (IsLive(ship) && !ship.ShipState.combatAIControl)
            {
                HashSet<Weapon> installed = new HashSet<Weapon>(Weapons(ship));
                foreach (KeyValuePair<Weapon, ManagedMode> pair in modes)
                {
                    Weapon weapon = pair.Key;
                    // A player's newer choice wins. Only undo a value that is
                    // still the value this AI last wrote to this same weapon.
                    if (installed.Contains(weapon) && weapon.currentFireMode != null &&
                        weapon.currentFireMode.mode == pair.Value.LastWritten && Supports(weapon, pair.Value.Original))
                        ship.ShipState.faction.playerControl.StartAction(
                            new SetWeaponModeAction(ship.ShipState, weapon, pair.Value.Original));
                }
            }
            modes.Clear();
        }

        internal void Forget() { RemoveWindows(); modes.Clear(); }

        internal static void ClearAll() { windows.Clear(); }

        private void RemoveWindows()
        {
            foreach (Weapon weapon in registeredWeapons) windows.Remove(weapon);
            registeredWeapons.Clear();
        }

        internal static bool RejectAcquiredTarget(Weapon weapon, IDamageable acquired)
        {
            AttackWindow window;
            if (weapon == null || !windows.TryGetValue(weapon, out window) ||
                !CanControl(window.Ship)) return false;
            // This is only an extra rejection after the native acquisition.
            // It never manufactures a target or bypasses arcs, range or damage.
            if (!window.Enabled || !ValidTarget(window.Ship, window.Target) ||
                acquired as CombatantController != window.Target) return true;
            float rangeKm = SpaceCombatManager.scale_to_km(Vector3.Distance(window.Ship.position, window.Target.position));
            return rangeKm > ReleaseRangeKm || rangeKm > weapon.weaponTemplate.targetingRange_km;
        }

        internal static bool RequestDisengageOnce(CombatShipController ship)
        {
            if (!CanControl(ship) || ship.ShipState.disengageFromCombat) return false;
            // Keep the native disengagement bookkeeping/eligibility without
            // DisengageCommand's target clear and fleet of weapon-mode changes.
            ship.ShipState.faction.playerControl.StartAction(new SetDisengageStatus(ship.ShipState, true));
            return true;
        }

        private void WriteMode(CombatShipController ship, Weapon weapon, FireMode desired)
        {
            if (weapon.currentFireMode == null || weapon.currentFireMode.mode == desired || !Supports(weapon, desired)) return;
            ManagedMode mode;
            if (!modes.TryGetValue(weapon, out mode))
            {
                mode = new ManagedMode { Original = weapon.currentFireMode.mode, LastWritten = desired };
                modes.Add(weapon, mode);
            }
            mode.LastWritten = desired;
            ship.ShipState.faction.playerControl.StartAction(new SetWeaponModeAction(ship.ShipState, weapon, desired));
        }

        private static bool Supports(Weapon weapon, FireMode mode)
        {
            return weapon != null && weapon.weaponTemplate != null && weapon.fireModes != null &&
                weapon.fireModes.Any(item => item != null && item.mode == mode);
        }

        private static bool IsOperable(CombatShipController ship, Weapon weapon)
        {
            if (ship.ShipState.WeaponDamaged(weapon.weaponData)) return false;
            if (!weapon.weaponTemplate.hasMagazine()) return true;
            int rounds;
            return ship.ShipState.ammo != null && ship.ShipState.ammo.TryGetValue(weapon.weaponData, out rounds) && rounds > 0;
        }

        private static IEnumerable<Weapon> Weapons(CombatShipController ship)
        {
            if (ship.hull == null) return Enumerable.Empty<Weapon>();
            return ship.hull.IterateByClass<IWeapon>().OfType<Weapon>();
        }

        private static bool ValidTarget(CombatShipController ship, CombatantController target)
        {
            if (target == null || target == ship || target.isDestroyed || target.destructionTriggered ||
                target.combatMgr != ship.combatMgr || target.faction == null || target.faction == ship.faction ||
                target.combatTargetableState == null || !TIGameState.Valid(target.combatTargetableState.GetTargetableState()))
                return false;
            CombatShipController targetShip = target.ref_shipController;
            if (targetShip != null && targetShip.departed) return false;
            return ship.combatMgr.combatantLookup.ContainsKey(ship.ShipState) &&
                ship.combatMgr.combatantLookup.ContainsKey(target.combatTargetableState);
        }

        private static bool CanControl(CombatShipController ship)
        {
            return IsLive(ship) && ship.ShipState.combatAIControl;
        }

        private static bool IsLive(CombatShipController ship)
        {
            return ship != null && ship.ShipState != null && ship.combatMgr != null &&
                !ship.isDestroyed && !ship.destructionTriggered && !ship.departed && TIGameState.Valid(ship.ShipState);
        }
    }

    [HarmonyPatch(typeof(OffenseFireMode), "AcquireTarget")]
    internal static class AircraftOffenseTargetGate
    {
        private static void Postfix(OffenseFireMode __instance, ref IDamageable __result,
            ref Vector3 targetPosition, ref float distanceToTarget_km)
        {
            if (__result != null && AircraftWeapons.RejectAcquiredTarget(__instance.weapon as Weapon, __result))
            {
                __result = null;
                targetPosition = Vector3.zero;
                distanceToTarget_km = float.MaxValue;
            }
        }
    }
}
