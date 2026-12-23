using System;
using System.Collections.Generic;
using System.Linq;
using CarrierOperations.Core;
using CarrierOperations.Runtime.Deployment;
using PavonisInteractive.TerraInvicta;

namespace CarrierOperations.Runtime.Inventory
{
    // Persistent supplies are measured in individual aircraft servicing cycles.
    // Resources actually issued are accumulated as a priced restocking liability.
    internal static class CarrierSupply
    {
        internal const int Schema = 1;

        internal static int Capacity(TIShipHullTemplate hull)
        {
            if (hull == null) return 0;
            bool fullReserve;
            switch (hull.dataName)
            {
                case "CO_LightCarrier":
                case "CO_FleetCarrier":
                case "CO_Supercarrier": fullReserve = true; break;
                case "CO_LightAviationWarship":
                case "CO_AviationBattleship":
                case "CO_AviationCapitalShip": fullReserve = false; break;
                default: return 0;
            }
            // Supply storage belongs to the hull, not the installed complement.
            // Fewer hangars therefore allow more repeat sorties. Pure carriers
            // carry one maximum-size wave of supplies; battlecarriers carry half.
            int maximumAircraft = checked(hull.GetAllSlotsOfType(ShipModuleSlotType.Utility).Count * HangarState.Capacity);
            return fullReserve ? maximumAircraft : maximumAircraft / 2;
        }

        internal static void InitializeOnce(CarrierComplement carrier, int capacity)
        {
            if (carrier.supplySchema != 0) return;
            if (capacity < 0 || capacity > 10000) throw new ArgumentOutOfRangeException("capacity");
            carrier.supplySchema = Schema;
            carrier.resupplyCapacity = capacity;
            carrier.resupplyRemaining = capacity;
            // Deliberately do not infer which part of old damage was ammunition.
            // Previously paid repair jobs and their physical debt stay untouched.
        }

        internal static bool NeedsSupplies(StoredAircraft aircraft)
        {
            return aircraft != null && !aircraft.requiresRebuild && aircraft.supplySchema == Schema &&
                String.IsNullOrEmpty(aircraft.deployedBattleId) &&
                (aircraft.supplyHours > 0 || aircraft.propellantFraction < 0.999999 || aircraft.ammunitionFraction < 0.999999);
        }

        internal static void AddResources(IDictionary<string, double> target, IEnumerable<KeyValuePair<string, double>> resources)
        {
            foreach (KeyValuePair<string, double> resource in resources)
            {
                if (Double.IsNaN(resource.Value) || Double.IsInfinity(resource.Value) || resource.Value < 0)
                    throw new InvalidOperationException("Invalid aircraft supply resource.");
                if (resource.Value == 0) continue;
                double previous;
                target.TryGetValue(resource.Key, out previous);
                target[resource.Key] = previous + resource.Value;
            }
        }

        private static void AddCost(IDictionary<string, double> target, TIResourcesCost cost, double multiplier)
        {
            AddResources(target, cost.resourceCosts.Select(x => new KeyValuePair<string, double>(x.resource.ToString(), x.value * multiplier)));
        }

        internal static Dictionary<string, double> ExpendedCost(TISpaceShipTemplate design,
            TIFactionState faction, CarrierAircraftOutcome outcome)
        {
            Dictionary<string, double> result = new Dictionary<string, double>(StringComparer.Ordinal);
            if (outcome.ExpendedPropellantFraction > 0)
                AddCost(result, design.driveTemplate.GetPerTankPropellantMaterials(faction).ToResourcesCost(
                    design.propellantMass_tons * outcome.ExpendedPropellantFraction * TemplateManager.global.spaceResourceToTons), 1);
            Dictionary<string, List<TIProjectileWeaponTemplate>> weapons = design.allWeaponTemplates
                .Where(x => x.ref_projectileWeapon != null).Select(x => x.ref_projectileWeapon)
                .GroupBy(x => x.dataName).ToDictionary(x => x.Key, x => x.ToList(), StringComparer.Ordinal);
            if (outcome.ExpendedRounds != null && outcome.ExpendedRounds.Count > 0)
            {
                foreach (KeyValuePair<string, int> spent in outcome.ExpendedRounds)
                {
                    List<TIProjectileWeaponTemplate> entries;
                    if (spent.Value < 0 || !weapons.TryGetValue(spent.Key, out entries) ||
                        spent.Value > entries.Sum(x => x.FullAmmoCount_Max(design)))
                        throw new InvalidOperationException("Invalid spent aircraft ammunition: " + spent.Key);
                    TIProjectileWeaponTemplate weapon = entries[0];
                    if (spent.Value > 0 && weapon.magazine > 0)
                        AddCost(result, weapon.magazineCost(0), (double)spent.Value / weapon.magazine);
                }
            }
            else if (outcome.ExpendedAmmoFraction > 0)
            {
                // Compatibility for pre-detailed callers; live combat supplies
                // exact expended counts for every installed projectile weapon.
                foreach (TIProjectileWeaponTemplate weapon in weapons.Values.SelectMany(x => x))
                    AddCost(result, weapon.magazineCost(design.magazineModuleMultiplier), outcome.ExpendedAmmoFraction);
            }
            return result;
        }

        internal static void RecordSortie(StoredAircraft aircraft, CarrierAircraftOutcome outcome,
            IDictionary<string, double> resources)
        {
            aircraft.supplySchema = Schema;
            aircraft.damage = outcome.Destroyed ? 1.0 : Math.Max(outcome.SystemDamageFraction, outcome.BadlyDamaged ? 0.5 : 0);
            aircraft.repairHours = aircraft.installed.constructionHours * aircraft.damage;
            aircraft.requiresRebuild = outcome.Destroyed;
            aircraft.propellantFraction = outcome.Destroyed ? 0.0 : 1.0 - outcome.ExpendedPropellantFraction;
            aircraft.ammunitionFraction = outcome.Destroyed ? 0.0 : 1.0 - outcome.ExpendedAmmoFraction;
            aircraft.supplyResources.Clear();
            aircraft.supplyHours = 0;
            if (outcome.Destroyed) return; // A paid replacement already includes a full fuel/ammunition load.
            AddResources(aircraft.supplyResources, resources);
            aircraft.supplyHours = aircraft.installed.constructionHours * Math.Max(
                outcome.ExpendedAmmoFraction * Main.Settings.SortieAmmunitionWorkFraction,
                outcome.ExpendedPropellantFraction * Main.Settings.SortiePropellantWorkFraction);
        }

        internal static void RefillAircraft(StoredAircraft aircraft)
        {
            aircraft.propellantFraction = 1.0;
            aircraft.ammunitionFraction = 1.0;
            aircraft.supplyHours = 0;
            aircraft.supplyResources.Clear();
            // Never repair, rebuild, refit, change installed design, or clear damage.
        }

        internal static int ResupplySurvivors(CarrierComplement carrier, IEnumerable<StoredAircraft> survivors)
        {
            if (carrier.supplySchema != Schema) return 0;
            int count = 0;
            foreach (StoredAircraft aircraft in survivors.Where(NeedsSupplies)
                .OrderBy(x => x.damage > 0 || x.repairHours > 0 || x.pending != null).ThenBy(x => x.aircraftId, StringComparer.Ordinal))
            {
                if (carrier.resupplyRemaining <= 0) break;
                AddResources(carrier.resupplyDebtResources, aircraft.supplyResources);
                carrier.resupplyRemaining--;
                RefillAircraft(aircraft);
                count++;
            }
            return count;
        }

        internal static void RestockPaid(CarrierComplement carrier)
        {
            carrier.resupplyRemaining = carrier.resupplyCapacity;
            carrier.resupplyDebtResources.Clear();
        }
    }
}
