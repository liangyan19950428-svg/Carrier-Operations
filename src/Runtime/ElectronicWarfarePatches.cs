using System;
using System.Linq;
using HarmonyLib;
using PavonisInteractive.TerraInvicta;
using PavonisInteractive.TerraInvicta.Ship;

namespace CarrierOperations.Runtime
{
    internal static class AircraftElectronics
    {
        public static bool CanJam(TISpaceShipState aircraft, TIFactionState attacker)
        {
            return attacker != null && !aircraft.systemsDepowered &&
                (attacker.IsActiveHumanFaction ||
                 TIEffectsState.CheckForAnyEffectInContext(Context.HumanECMAgainstAliens, aircraft.faction));
        }

        public static float CarrierContribution(float carrier, float station)
        {
            return Main.Settings.StackStationAndCarrierSupport
                ? carrier : Math.Max(0f, carrier - station);
        }
    }

    // Custom player-designed aircraft never receive the national STO inventory's free electronics.
    // Evaluate per call so damaged modules, attacker faction and weapon kind cannot reuse stale caches.
    [HarmonyPatch(typeof(TISpaceShipState), "ECMValue")]
    internal static class AircraftInstalledECM
    {
        private static bool Prefix(TISpaceShipState __instance, TIFactionState attacker,
            TIHabState alliedHab, ref float __result)
        {
            if (!Main.Active || AircraftIdentity.Tier(__instance.hull) == 0) return true;
            __result = 0f;
            if (!AircraftElectronics.CanJam(__instance, attacker)) return false;
            float value = __instance.GetFunctionalUtilitySlotModuleTemplates(1f)
                .Select(module => module.ECMValue).DefaultIfEmpty(0f).Max();
            value += TIEffectsState.SumEffectsModifiers(Context.GlobalECMBonus, __instance.faction, value);
            value += __instance.SumOfficerEffectsModifiers(OfficerEffectType.ECM, value);
            if (alliedHab != null) value += alliedHab.FleetECMBonus();
            __result = value;
            return false;
        }
    }

    [HarmonyPatch(typeof(TISpaceShipState), "TargetingBonus")]
    internal static class AircraftInstalledTargeting
    {
        private static bool Prefix(TISpaceShipState __instance, TIShipWeaponTemplate weapon,
            TIHabState alliedHab, ref float __result)
        {
            if (!Main.Active || AircraftIdentity.Tier(__instance.hull) == 0) return true;
            if (__instance.systemsDepowered) { __result = -2f; return false; }
            float value = __instance.GetFunctionalUtilitySlotModuleTemplates(1f)
                .Select(module => module.targetingValue).DefaultIfEmpty(0f).Max();
            value += TIEffectsState.SumEffectsModifiers(Context.GlobalTargetingBonus, __instance.faction, value);
            value += __instance.SumOfficerEffectsModifiers(OfficerEffectType.GlobalTargeting, value);
            if (weapon != null)
            {
                if (weapon.isBeamWeapon) value += __instance.SumOfficerEffectsModifiers(OfficerEffectType.BeamTargeting, value);
                else if (weapon.isGunTypeWeapon) value += __instance.SumOfficerEffectsModifiers(OfficerEffectType.GunTargeting, value);
                else if (weapon.isMissileWeapon) value += __instance.SumOfficerEffectsModifiers(OfficerEffectType.MissileTargeting, value);
            }
            float station = alliedHab == null ? 0f : alliedHab.FleetTargetingBonus();
            value += station;
            if (CombatAircraftRegistry.HasCommandSupport(__instance))
                value += AircraftElectronics.CarrierContribution(Main.Settings.CommandTargetingBonus, station);
            value -= 1f - __instance.GetSystemFunction(ShipSystem.FireControl);
            value -= 1f - __instance.GetSystemFunction(ShipSystem.Sensors);
            __result = value;
            return false;
        }
    }

    [HarmonyPatch(typeof(Weapon), "TargetChance")]
    internal static class AircraftAcquisitionDifficulty
    {
        private static void Postfix(Weapon __instance, CombatTargetableState target,
            TIShipWeaponTemplate weapon, float distance_km, ref float __result)
        {
            if (!Main.Active) return;
            TISpaceShipState aircraft = target as TISpaceShipState;
            if (aircraft == null || AircraftIdentity.Tier(aircraft.hull) == 0 ||
                weapon == null || weapon.targetingRange_km <= 0f || __instance.combatant == null)
                return;
            TIFactionState attacker = __instance.combatant.WeaponCarrierState.GetFaction();
            if (!AircraftElectronics.CanJam(aircraft, attacker)) return;
            bool hasDedicatedECM = aircraft.GetFunctionalUtilitySlotModuleTemplates(1f)
                .Any(module => module.dataName.StartsWith("CO_FighterECM", StringComparison.Ordinal) && module.ECMValue > 0f);
            float extra = hasDedicatedECM ? Main.Settings.OnboardAcquisitionBonus : 0f;
            if (CombatAircraftRegistry.HasCommandSupport(aircraft))
            {
                TIHabState hab = __instance.combatant.combatMgr.combatState.AlliedHab(target);
                float station = hab == null ? 0f : hab.FleetECMBonus();
                extra += AircraftElectronics.CarrierContribution(Main.Settings.CommandAcquisitionBonus, station);
            }
            __result -= extra * Math.Min(1f, Math.Max(0f, distance_km / weapon.targetingRange_km));
            // No new random roll, cooldown reset, impact-nullification change, or missile ECM inheritance.
        }
    }

    // The designer evaluates templates before a ship state exists. Keep its baseline
    // electronics consistent with installed equipment; never add national STO bonuses.
    [HarmonyPatch(typeof(TISpaceShipTemplate), "TargetingBonus")]
    internal static class AircraftTemplateTargeting
    {
        private static bool Prefix(TISpaceShipTemplate __instance, TIFactionState faction, ref float __result)
        {
            if (!Main.Active || AircraftIdentity.Tier(__instance.hullTemplate) == 0) return true;
            faction = faction ?? __instance.designingFaction;
            float value = __instance.utilitySlotModuleTemplates
                .Where(module => module.ref_utilityModule != null)
                .Select(module => module.ref_utilityModule.targetingValue).DefaultIfEmpty(0f).Max();
            if (faction != null)
                value += TIEffectsState.SumEffectsModifiers(Context.GlobalTargetingBonus, faction, value);
            __result = value;
            return false;
        }
    }

    [HarmonyPatch(typeof(TISpaceShipTemplate), "ECMValue")]
    internal static class AircraftTemplateECM
    {
        private static bool Prefix(TISpaceShipTemplate __instance, bool attackerIsAlien,
            TIFactionState faction, ref float __result)
        {
            if (!Main.Active || AircraftIdentity.Tier(__instance.hullTemplate) == 0) return true;
            faction = faction ?? __instance.designingFaction;
            __result = 0f;
            if (attackerIsAlien && (faction == null ||
                !TIEffectsState.CheckForAnyEffectInContext(Context.HumanECMAgainstAliens, faction)))
                return false;
            float value = __instance.utilitySlotModuleTemplates
                .Where(module => module.ref_utilityModule != null)
                .Select(module => module.ref_utilityModule.ECMValue).DefaultIfEmpty(0f).Max();
            if (faction != null)
                value += TIEffectsState.SumEffectsModifiers(Context.GlobalECMBonus, faction, value);
            __result = value;
            return false;
        }
    }
}
