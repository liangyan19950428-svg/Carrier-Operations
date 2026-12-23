using System;

namespace CarrierOperations.Core
{
    public static class OrbitalCleanupRules
    {
        public static int WaterCost(int tier) { return tier == 2 ? 40 : tier == 3 ? 30 : 0; }
        public static int CooldownDays(int tier) { return tier == 2 ? 21 : tier == 3 ? 14 : 0; }
        public static int DateCode(DateTime day) { return checked(day.Year * 10000 + day.Month * 100 + day.Day); }
        public static bool ValidDate(int code)
        {
            int year = code / 10000, month = code / 100 % 100, day = code % 100;
            return year >= 1 && year <= 9999 && month >= 1 && month <= 12 && day >= 1 && day <= DateTime.DaysInMonth(year, month);
        }
        public static int NextDate(DateTime day, int tier)
        {
            if (CooldownDays(tier) == 0) throw new ArgumentOutOfRangeException("tier");
            return DateCode(day.Date.AddDays(CooldownDays(tier)));
        }
        // Integer tenths keep the five-actions/month cap exact after save/load.
        public static int PropagandaTenths(bool directEarthOrbit, bool runningBroadcast, int used)
        { return directEarthOrbit && runningBroadcast && used < 5 ? 1 : 0; }
        public static int SalvageAmount(int factoryTier, bool nobles)
        { return factoryTier == 3 ? (nobles ? 10 : 100) : factoryTier == 2 ? (nobles ? 5 : 50) : 0; }
        public static bool FirstEligible(bool directEarthOrbit, bool interfaceOrbit, bool alreadyClaimed, int removed)
        { return directEarthOrbit && interfaceOrbit && !alreadyClaimed && removed == 1; }
    }
}
