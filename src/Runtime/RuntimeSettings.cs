using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;

namespace CarrierOperations.Runtime
{
    public sealed class RuntimeSettings
    {
        public float OnboardAcquisitionBonus = 0.20f;
        public float CommandAcquisitionBonus = 0.10f;
        public float CommandTargetingBonus = 0.05f;
        public bool StackStationAndCarrierSupport = false;
        public float AircraftTankMassTons = 5f;
        public float UncrewedCombatLimitG = 30f;
        public float SortieAmmunitionWorkFraction = 0.10f;
        public float SortiePropellantWorkFraction = 0.02f;
        public int AircraftCombatLimit = 64;
        public bool EnableAviationStrategyAI = true;
        public bool EnableAviationPerformanceLogging = false;
        public int AviationAIEvaluationDays = 7;
        public float AviationAIMaxSpendFraction = 0.15f;
        public int AviationAIMaintenanceReserveDays = 30;
        public EquipmentAllowlist Equipment = new EquipmentAllowlist();

        public static RuntimeSettings Read(string directory)
        {
            RuntimeSettings result = new RuntimeSettings();
            // Terra Invicta recursively treats every .json file in Enabled mods
            // as a template array. Runtime configuration must use another suffix.
            string settingsPath = Path.Combine(directory, "runtime.config");
            if (File.Exists(settingsPath))
                result = JsonConvert.DeserializeObject<RuntimeSettings>(File.ReadAllText(settingsPath))
                    ?? throwInvalid("runtime.config contains null.");
            string policyPath = Path.Combine(directory, "aircraft-equipment.config");
            result.Equipment = File.Exists(policyPath)
                ? JsonConvert.DeserializeObject<EquipmentAllowlist>(File.ReadAllText(policyPath))
                : new EquipmentAllowlist();
            if (result.Equipment == null || result.Equipment.schemaVersion != 1)
                throw new InvalidDataException("Unsupported aircraft equipment policy schema.");
            if (result.AviationAIEvaluationDays < 1 || result.AviationAIEvaluationDays > 90 ||
                result.AviationAIMaintenanceReserveDays < 0 || result.AviationAIMaintenanceReserveDays > 365)
                throw new InvalidDataException("Invalid aviation AI cadence or maintenance reserve.");
            ValidateBonus(result.AviationAIMaxSpendFraction);
            if (result.AviationAIMaxSpendFraction <= 0) throw new InvalidDataException("AI spending fraction must be positive.");
            ValidateBonus(result.OnboardAcquisitionBonus);
            ValidateBonus(result.CommandAcquisitionBonus);
            ValidateBonus(result.CommandTargetingBonus);
            ValidateBonus(result.SortieAmmunitionWorkFraction);
            ValidateBonus(result.SortiePropellantWorkFraction);
            if (result.AircraftCombatLimit < 1 || result.AircraftCombatLimit > 256)
                throw new InvalidDataException("Aircraft combat limit must be between 1 and 256.");
            if (result.SortieAmmunitionWorkFraction == 0f || result.SortiePropellantWorkFraction == 0f)
                throw new InvalidDataException("Sortie servicing fractions must be positive; zero would allow free ammunition or fuel replacement.");
            if (Single.IsNaN(result.AircraftTankMassTons) || Single.IsInfinity(result.AircraftTankMassTons) ||
                result.AircraftTankMassTons <= 0f || result.AircraftTankMassTons > 100f)
                throw new InvalidDataException("Aircraft tank mass must be finite, positive and at most 100 tons.");
            if (Single.IsNaN(result.UncrewedCombatLimitG) || Single.IsInfinity(result.UncrewedCombatLimitG) ||
                result.UncrewedCombatLimitG < 1f || result.UncrewedCombatLimitG > 100f)
                throw new InvalidDataException("Uncrewed combat limit must be between 1 and 100 g.");
            return result;
        }

        private static RuntimeSettings throwInvalid(string message)
        {
            throw new InvalidDataException(message);
        }

        private static void ValidateBonus(float value)
        {
            if (Single.IsNaN(value) || Single.IsInfinity(value) || value < 0f || value > 1f)
                throw new InvalidDataException("Fraction settings must be finite and between zero and one.");
        }
    }

    public sealed class EquipmentAllowlist
    {
        public int schemaVersion = 1;
        public Dictionary<string, List<string>> allowedPartIdsByTier =
            new Dictionary<string, List<string>>(StringComparer.Ordinal);

        public bool Allows(int tier, string partId)
        {
            List<string> ids;
            return partId != null && allowedPartIdsByTier != null &&
                allowedPartIdsByTier.TryGetValue(tier.ToString(System.Globalization.CultureInfo.InvariantCulture), out ids) &&
                ids != null && ids.Contains(partId);
        }
    }

    public static class CarrierHullIdentity
    {
        // Use exact IDs: a naming prefix alone must not turn another mod's hull
        // into an eligible carrier or attach our native model adapters to it.
        public static bool IsCarrier(TIShipHullTemplate hull)
        {
            if (hull == null) return false;
            switch (hull.dataName)
            {
                case "CO_LightCarrier":
                case "CO_LightAviationWarship":
                case "CO_FleetCarrier":
                case "CO_AviationBattleship":
                case "CO_Supercarrier":
                case "CO_AviationCapitalShip": return true;
                default: return false;
            }
        }
    }

    public static class AircraftIdentity
    {
        public static int Tier(TIShipHullTemplate hull)
        {
            if (hull == null) return 0;
            switch (hull.dataName)
            {
                case "CO_FighterT1": return 1;
                case "CO_FighterT2": return 2;
                case "CO_FighterT3": return 3;
                case "CO_FighterT4": return 4;
                default: return 0;
            }
        }
    }
}
