using System;

namespace CarrierOperations.Core
{
    public static class AirportCombatRules
    {
        public static bool Covers(bool surface, string airportBody, string targetBody, bool interfaceOrbit,
            string airportOrbit, string targetOrbit)
        {
            return surface ? interfaceOrbit && !String.IsNullOrEmpty(airportBody) && airportBody == targetBody :
                !String.IsNullOrEmpty(airportOrbit) && airportOrbit == targetOrbit;
        }
        public static int WaveAllowance(int limit, int opponentAvailable)
        { return Math.Max(0, limit - Math.Min(Math.Max(0, limit) / 2, Math.Max(0, opponentAvailable))); }
        public static int DestroyedAircraftDebris(bool modAircraft, float roll, int originalChange)
        { return !modAircraft ? originalChange : roll >= 0f && roll < 0.25f ? 1 : 0; }
    }
}
