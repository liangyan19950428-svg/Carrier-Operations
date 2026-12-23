using System;
using CarrierOperations.Core;

public static class AirportCombatRulesTests
{
    private static int checks;
    private static void Check(bool value, string message)
    { checks++; if (!value) throw new Exception(message); }
    public static int Run()
    {
        checks = 0;
        Check(AirportCombatRules.Covers(true, "Mars", "Mars", true, null, "Mars-Low1"), "Mars local interface");
        Check(AirportCombatRules.Covers(true, "Mars", "Mars", true, null, "Mars-Low2"), "All local interfaces");
        Check(!AirportCombatRules.Covers(true, "Mars", "Phobos", true, null, "Phobos-Low"), "No cross-body support");
        Check(!AirportCombatRules.Covers(true, "Mars", "Mars", false, null, "Mars-High"), "Surface cannot cover high orbit");
        Check(AirportCombatRules.Covers(false, "Mars", "Mars", false, "High-1", "High-1"), "Station covers exact high orbit");
        Check(!AirportCombatRules.Covers(false, "Mars", "Mars", true, "Low-1", "Low-2"), "No approximate-orbit matching");
        Check(!AirportCombatRules.Covers(false, null, null, false, null, null), "Null identity cannot match");
        for (int a = 0; a <= 100; a++) for (int b = 0; b <= 100; b++)
        {
            int first = Math.Min(a, AirportCombatRules.WaveAllowance(64, b));
            int second = Math.Min(b, AirportCombatRules.WaveAllowance(64, a));
            Check(first + second <= 64, "Shared hard cap");
            Check(first >= Math.Min(a, 32) && second >= Math.Min(b, 32), "Per-side guarantee");
        }
        int debris = 0;
        for (int i = 0; i < 10000; i++) debris += AirportCombatRules.DestroyedAircraftDebris(true, i / 10000f, 1);
        Check(debris == 2500, "Exactly 25 percent of uniform roll interval");
        Check(AirportCombatRules.DestroyedAircraftDebris(true, 0.25f, 1) == 0, "Upper boundary exclusive");
        Check(AirportCombatRules.DestroyedAircraftDebris(false, 0.9f, 1) == 1, "Vanilla ship unchanged");
        Check(AirportCombatRules.DestroyedAircraftDebris(false, 0f, 7) == 7, "Other-mod native count preserved");
        return checks;
    }
}
