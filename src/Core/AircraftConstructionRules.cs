using System;

namespace CarrierOperations.Core
{
    // Construction hours always describe one airframe without a facility bonus.
    // Airport grade changes the work supplied by each manufacturing position;
    // the number of positions remains a separate parallel-capacity decision.
    internal static class AircraftConstructionRules
    {
        internal const int Revision = 1;

        internal static double BaseDays(int tier)
        {
            switch (tier)
            {
                case 1: return 18;
                case 2: return 24;
                case 3: return 30;
                case 4: return 36;
                default: throw new ArgumentOutOfRangeException("tier");
            }
        }

        internal static double LegacyRatio(int tier)
        {
            double oldDays;
            switch (tier)
            {
                case 1: oldDays = 60; break;
                case 2: oldDays = 75; break;
                case 3: case 4: oldDays = 90; break;
                default: throw new ArgumentOutOfRangeException("tier");
            }
            return BaseDays(tier) / oldDays;
        }

        internal static double AirportTimeMultiplier(int airportTier)
        {
            switch (airportTier)
            {
                case 1: return 1.0;
                case 2: return 0.6;
                case 3: return 0.36;
                default: throw new ArgumentOutOfRangeException("airportTier");
            }
        }

        internal static double AirportHoursPerDay(int airportTier)
        { return 24.0 / AirportTimeMultiplier(airportTier); }
    }
}
