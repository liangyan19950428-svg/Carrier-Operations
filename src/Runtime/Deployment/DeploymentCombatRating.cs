using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using CarrierOperations.Runtime.CombatRating;
using HarmonyLib;
using PavonisInteractive.TerraInvicta;

namespace CarrierOperations.Runtime.Deployment
{
    public static partial class CarrierDeployment
    {
        private static readonly MethodInfo SetCombatBalance = AccessTools.PropertySetter(typeof(TISpaceCombatState), "combatBalance");

        private static void ValidateCombatRatingApi()
        {
            if (SetCombatBalance == null) throw new MissingMemberException("Native initial combat balance setter changed.");
        }

        // true means battle selection has closed for this platform, including
        // an explicitly empty plan. Callers must not fall back to all inventory.
        // Returned batches are read-only snapshots with the *remaining* count.
        internal static bool TryGetPendingCombatRatings(CarrierPlatformRef host,
            out IList<CarrierLaunchBatch> batches)
        {
            batches = new List<CarrierLaunchBatch>();
            if (host == null) return false;
            foreach (TISpaceCombatState combat in locked)
            {
                if (!TIGameState.Valid(combat)) continue;
                Sortie sortie;
                sorties.TryGetValue(combat, out sortie);
                bool belongs = host.Carrier != null
                    ? (combat.fleets != null && combat.fleets.Any(fleet => fleet != null && fleet.ships.Contains(host.Carrier))) ||
                        (sortie != null && sortie.Reservations.Values.Any(r => r.Participants != null && r.Participants.Contains(host.Carrier)))
                    : host.StationModule != null && AirportSortieScope.CanSupport(combat, host.StationModule, host.Faction);
                if (!belongs) continue;
                if (sortie == null || sortie.Cancelled || sortie.Settled || sortie.Cleaning) return true;
                foreach (IGrouping<CarrierLaunchBatch, Aircraft> group in sortie.Aircraft.Where(aircraft =>
                    aircraft.Batch.SameHost(host) && !aircraft.Launched && !aircraft.Failed && aircraft.Ship == null &&
                    !sortie.DepartedCarriers.Contains(aircraft.Batch.Carrier) &&
                    InBattle(combat, aircraft.Batch) && OperationalBatch(aircraft.Batch)).GroupBy(aircraft => aircraft.Batch))
                {
                    CarrierLaunchBatch source = group.Key;
                    batches.Add(new CarrierLaunchBatch { Carrier = source.Carrier, StationModule = source.StationModule,
                        OwnerFaction = source.Faction, HangarSlot = source.HangarSlot, Count = group.Count(), Design = source.Design });
                }
                return true;
            }
            return false;
        }

        // Native caches are taken with aviation credit suppressed. Record the
        // chosen paid wave once, before creating either tactical or simulated
        // aircraft. Station aircraft belong to their faction, not to fixed guns.
        private static void RecordInitialAircraftStrength(TISpaceCombatState combat, Sortie sortie, bool alreadyCounted = false)
        {
            foreach (Aircraft aircraft in sortie.Aircraft)
            {
                TIFactionState faction = aircraft.Batch.Faction;
                if (aircraft.StrengthContribution != 0f || combat.initialFactionFleetStrengths == null ||
                    !combat.initialFactionFleetStrengths.ContainsKey(faction)) continue;
                float value = AircraftCombatRating.AircraftValue(aircraft.Batch.Design);
                if (Single.IsNaN(value) || Single.IsInfinity(value) || value <= 0f) continue;
                aircraft.StrengthContribution = value;
                if (!alreadyCounted) combat.initialFactionFleetStrengths[faction] += value;
                float previous;
                sortie.AddedStrength.TryGetValue(faction, out previous);
                sortie.AddedStrength[faction] = previous + value;
            }
            RefreshInitialCombatBalance(combat);
        }

        private static void RemoveInitialAircraftStrength(TISpaceCombatState combat, Sortie sortie, Aircraft aircraft)
        {
            float value = aircraft.StrengthContribution;
            if (value == 0f) return;
            TIFactionState faction = aircraft.Batch.Faction;
            if (combat.initialFactionFleetStrengths != null && combat.initialFactionFleetStrengths.ContainsKey(faction))
                combat.initialFactionFleetStrengths[faction] -= value;
            if (sortie.AddedStrength.ContainsKey(faction)) sortie.AddedStrength[faction] -= value;
            aircraft.StrengthContribution = 0f;
            RefreshInitialCombatBalance(combat);
        }

        private static void RefreshInitialCombatBalance(TISpaceCombatState combat)
        {
            if (combat.factions == null || combat.factions.Length != 2 || combat.initialFactionFleetStrengths == null) return;
            float first, second;
            combat.initialFactionFleetStrengths.TryGetValue(combat.factions[0], out first);
            combat.initialFactionFleetStrengths.TryGetValue(combat.factions[1], out second);
            if (combat.hab != null)
            {
                if (combat.hab.faction == combat.factions[0]) first += combat.initialHabStrength;
                else if (combat.hab.faction == combat.factions[1]) second += combat.initialHabStrength;
            }
            float total = first + second;
            if (Single.IsNaN(total) || Single.IsInfinity(total)) return;
            SetCombatBalance.Invoke(combat, new object[] { total == 0f ? 10f : first / total });
        }
    }
}
