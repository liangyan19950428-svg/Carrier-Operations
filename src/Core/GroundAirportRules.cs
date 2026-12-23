using System;

namespace CarrierOperations.Core
{
    public static class GroundAirportRules
    {
        public static int PowerMW(int tier, double gravityG)
        {
            if (tier < 1 || tier > 3) return 0;
            int[] scale = gravityG <= 0.05 ? new[] { 20, 60, 160 }
                : gravityG <= 0.2 ? new[] { 30, 90, 240 }
                : gravityG <= 0.5 ? new[] { 60, 180, 480 } : new[] { 100, 300, 800 };
            return scale[tier - 1];
        }

        public static float MiningMultiplier(int tier)
        {
            return tier == 1 ? 1.01f : tier == 2 ? 1.02f : tier == 3 ? 1.05f : 1f;
        }

        public static double LaunchDeltaV(double nativeCost, int tier)
        {
            // Never turn a native invalid/unreachable ascent into a valid one.
            if (Double.IsNaN(nativeCost) || Double.IsInfinity(nativeCost) || nativeCost < 0)
                return nativeCost;
            return nativeCost * (1.0 - (tier >= 1 && tier <= 3 ? tier * 0.1 : 0.0));
        }
    }
}
