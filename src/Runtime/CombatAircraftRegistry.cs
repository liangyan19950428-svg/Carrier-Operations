using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using PavonisInteractive.TerraInvicta;
using PavonisInteractive.TerraInvicta.SpaceCombat;

namespace CarrierOperations.Runtime
{
    // Combat-only association. Campaign inventory will use the independent Core ledger.
    // Registration is explicit: similar hulls or nearby friendly carriers do not inherit support.
    public static class CombatAircraftRegistry
    {
        private sealed class Binding
        {
            public CombatShipController Fighter;
            public CombatShipController Carrier;
            public TIHabModuleState Station;
            public TISpaceCombatState Battle;
        }

        private static readonly Dictionary<TISpaceShipState, Binding> bindings =
            new Dictionary<TISpaceShipState, Binding>();

        public static void Register(CombatShipController fighter, CombatShipController carrier)
        {
            if (fighter == null || carrier == null || fighter.ShipState == null ||
                carrier.ShipState == null || AircraftIdentity.Tier(fighter.ShipState.hull) == 0)
                throw new ArgumentException("A registered deployment must contain a carrier aircraft and its carrier.");
            if (fighter == carrier || fighter.combatMgr == null ||
                fighter.combatMgr != carrier.combatMgr ||
                fighter.ShipState.faction != carrier.ShipState.faction)
                throw new InvalidOperationException("Aircraft and carrier must belong to the same faction and combat.");
            if (bindings.ContainsKey(fighter.ShipState))
                throw new InvalidOperationException("Aircraft already has a combat owner.");
            bindings.Add(fighter.ShipState, new Binding {
                Fighter = fighter, Carrier = carrier, Battle = fighter.combatMgr.combatState
            });
            FlightAI.AircraftFlightAI.ControlChanged(fighter.ShipState);
        }

        public static bool HasCommandSupport(TISpaceShipState aircraft)
        {
            Binding binding;
            if (aircraft == null || !bindings.TryGetValue(aircraft, out binding)) return false;
            CombatShipController fighter = binding.Fighter;
            CombatShipController carrier = binding.Carrier;
            if (fighter == null || carrier == null || fighter.departed || carrier.departed ||
                carrier.isDestroyed || aircraft.ShipDestroyed() || carrier.ShipState.ShipDestroyed() ||
                carrier.ShipState.systemsDepowered || fighter.combatMgr == null ||
                fighter.combatMgr != carrier.combatMgr || fighter.combatMgr.combatState != binding.Battle ||
                aircraft.faction != carrier.ShipState.faction ||
                !fighter.gameObject.activeInHierarchy || !carrier.gameObject.activeInHierarchy)
                return false;
            return carrier.ShipState.GetFunctionalUtilitySlotModuleTemplates(1f)
                .Any(module => module.dataName == "CO_AviationCommandBridge");
        }

        public static void RegisterStation(CombatShipController fighter, TIHabModuleState station)
        {
            if (fighter == null || station == null || fighter.ShipState == null ||
                AircraftIdentity.Tier(fighter.ShipState.hull) == 0 || fighter.combatMgr == null ||
                !Deployment.AirportSortieScope.CanSupport(fighter.combatMgr.combatState, station, fighter.ShipState.faction) ||
                fighter.ShipState.faction != station.ref_faction)
                throw new InvalidOperationException("Station aircraft must belong to its defending orbital platform.");
            BindStation(fighter, station);
        }

        // Only a committed aircraft from this exact battle may retain its
        // origin association after the airport is destroyed or changes owner.
        // No new aircraft may launch through this entry point.
        internal static void RegisterDepartedStation(CombatShipController fighter, TIHabModuleState station,
            TIFactionState originalOwner)
        {
            if (!Deployment.CarrierDeployment.IsDepartedAirportAircraft(fighter, station, originalOwner) ||
                AircraftIdentity.Tier(fighter.ShipState.hull) == 0)
                throw new InvalidOperationException("Aircraft has no committed airport departure in this battle.");
            BindStation(fighter, station);
        }

        private static void BindStation(CombatShipController fighter, TIHabModuleState station)
        {
            if (bindings.ContainsKey(fighter.ShipState)) throw new InvalidOperationException("Aircraft already has a combat owner.");
            bindings.Add(fighter.ShipState, new Binding { Fighter = fighter, Station = station,
                Battle = fighter.combatMgr.combatState });
            // Station-launched fighters share the same authority and attack AI;
            // without a moving mother their formation phase holds its launch drift.
            FlightAI.AircraftFlightAI.ControlChanged(fighter.ShipState);
        }

        // Flight ownership survives loss of the mother: an airborne aircraft
        // must still be able to withdraw and hand control back to the player.
        public static bool TryGetDeployment(TISpaceShipState aircraft,
            out CombatShipController fighter, out CombatShipController carrier)
        {
            fighter = null; carrier = null;
            Binding binding;
            if (aircraft == null || !bindings.TryGetValue(aircraft, out binding) ||
                binding.Fighter == null || binding.Fighter.combatMgr == null ||
                binding.Fighter.combatMgr.combatState != binding.Battle) return false;
            fighter = binding.Fighter; carrier = binding.Carrier;
            return true;
        }

        public static void ClearBattle(TISpaceCombatState battle)
        {
            foreach (TISpaceShipState aircraft in bindings.Where(pair => pair.Value.Battle == battle)
                .Select(pair => pair.Key).ToArray())
                Unregister(aircraft);
        }

        public static void ClearAll() { bindings.Clear(); FlightAI.AircraftFlightAI.ClearAll(); }
        public static void Unregister(TISpaceShipState aircraft)
        {
            if (aircraft != null) { bindings.Remove(aircraft); FlightAI.AircraftFlightAI.Forget(aircraft); }
        }
    }

    [HarmonyPatch(typeof(TISpaceCombatState), "CleanUpFighterGameStates")]
    internal static class ClearCompletedCombatBindings
    {
        private static void Postfix(TISpaceCombatState __instance)
        {
            CombatAircraftRegistry.ClearBattle(__instance);
        }
    }

    [HarmonyPatch(typeof(SpaceCombatManager), "OnDestroy")]
    internal static class ClearAbandonedCombatBindings
    {
        private static void Postfix() { CombatAircraftRegistry.ClearAll(); }
    }
}
