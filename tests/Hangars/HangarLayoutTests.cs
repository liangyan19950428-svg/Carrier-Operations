using System;
using System.Collections.Generic;
using CarrierOperations.Runtime.Hangars;

// Compile-only fixture where Windows application control blocks new executables.
internal static class HangarLayoutTests
{
    private static int checks;
    private static void Assert(bool condition, string message)
    {
        checks++;
        if (!condition) throw new Exception(message);
    }

    private static string Fingerprint(IList<HangarLayoutEntry> entries)
    {
        string result = "";
        foreach (HangarLayoutEntry entry in entries) result += entry.Slot + "=" + entry.Module + ";";
        return result;
    }

    private static bool ExpectedPair(string a, string b)
    {
        bool aService, bService;
        int aTier = HangarPairLayout.Tier(a, out aService);
        int bTier = HangarPairLayout.Tier(b, out bService);
        return (!aService && !bService) ||
            (aTier > 0 && aTier == bTier && aService != bService);
    }

    private static void Main()
    {
        List<int> slots = new List<int> { 4, 7, 11, 18, 25 };
        string reason;
        List<HangarLayoutEntry> changed;
        List<HangarLayoutEntry> empty = new List<HangarLayoutEntry>();
        Assert(HangarPairLayout.Mate(slots, 4) == 7, "Sparse legacy pair");
        Assert(HangarPairLayout.Mate(slots, 25) == -1, "Odd slot has no legacy mate");
        Assert(HangarPairLayout.TryInstall(slots, empty, 25, "CO_HangarT1", out changed, out reason) && changed.Count == 1,
            "Single hangar works in an unpaired odd slot");
        Assert(HangarPairLayout.LegacyServiceSlot(slots, changed, 25) == -1, "New hangar needs no service slot");
        Assert(!HangarPairLayout.TryInstall(slots, empty, 4, "CO_HangarServiceT1", out changed, out reason),
            "Service cannot install independently");
        Assert(!HangarPairLayout.TryInstall(slots, empty, 5, "CO_HangarT1", out changed, out reason),
            "Only actual utility slots accept a hangar");
        List<HangarLayoutEntry> old = new List<HangarLayoutEntry> {
            new HangarLayoutEntry(4, "CO_HangarT2"), new HangarLayoutEntry(7, "CO_HangarServiceT2")
        };
        string before = Fingerprint(old);
        Assert(HangarPairLayout.Validate(slots, old, out reason), "Published legacy pair remains readable");
        Assert(HangarPairLayout.LegacyServiceSlot(slots, old, 4) == 7, "Legacy mate retained");
        Assert(HangarPairLayout.TryRemove(slots, old, 7, out changed, out reason) &&
            changed.Count == 1 && changed[0].Module == "CO_HangarT2", "Remove placeholder preserves main");
        Assert(HangarPairLayout.LegacyServiceSlot(slots, changed, 4) == -1 &&
            HangarPairLayout.Validate(slots, changed, out reason), "Freed design becomes single-slot");
        Assert(HangarPairLayout.TryRemove(slots, old, 4, out changed, out reason) && changed.Count == 0,
            "Removing old main also cleans its placeholder");
        Assert(HangarPairLayout.TryInstall(slots, old, 4, "CO_HangarT4", out changed, out reason) &&
            changed.Count == 1 && changed[0].Module == "CO_HangarT4", "Upgrade old main becomes single-slot");
        Assert(HangarPairLayout.TryInstall(slots, old, 7, "CO_HangarT4", out changed, out reason) &&
            changed.Count == 2 && HangarPairLayout.Find(changed, 4).Module == "CO_HangarT2",
            "Replacing service adds a separate main without deleting its neighbor");
        List<HangarLayoutEntry> adjacent = changed;
        Assert(HangarPairLayout.TryRemove(slots, adjacent, 7, out changed, out reason) && changed.Count == 1,
            "Removing adjacent new main preserves first hangar");
        Assert(Fingerprint(old) == before, "Planning never mutates published legacy entries");
        Assert(!HangarPairLayout.Validate(slots, new List<HangarLayoutEntry> {
            new HangarLayoutEntry(4, "CO_HangarT1"), new HangarLayoutEntry(7, "CO_HangarServiceT2")
        }, out reason), "Legacy tier mismatch rejected");
        Assert(!HangarPairLayout.Validate(slots, new List<HangarLayoutEntry> {
            new HangarLayoutEntry(4, "CO_HangarT1"), new HangarLayoutEntry(4, "ECM")
        }, out reason), "Overlapping utility entries rejected");

        string[] names = { "", "ECM", "CO_HangarT1", "CO_HangarT2", "CO_HangarT3", "CO_HangarT4",
            "CO_HangarServiceT1", "CO_HangarServiceT2", "CO_HangarServiceT3", "CO_HangarServiceT4" };
        List<int> four = new List<int> { 2, 9, 13, 21 };
        for (int a = 0; a < 10; a++)
        for (int b = 0; b < 10; b++)
        for (int c = 0; c < 10; c++)
        for (int d = 0; d < 10; d++)
        {
            string[] values = { names[a], names[b], names[c], names[d] };
            List<HangarLayoutEntry> layout = new List<HangarLayoutEntry>();
            for (int k = 0; k < 4; k++)
                if (values[k].Length > 0) layout.Add(new HangarLayoutEntry(four[k], values[k]));
            bool valid = ExpectedPair(values[0], values[1]) && ExpectedPair(values[2], values[3]);
            Assert(HangarPairLayout.Validate(four, layout, out reason) == valid, "Exhaustive validation");
            string snapshot = Fingerprint(layout);
            for (int index = 0; index < 4; index++)
            {
                bool expected = valid && values[index] != "ECM";
                bool actual = HangarPairLayout.TryInstall(four, layout, four[index], "CO_HangarT4",
                    out changed, out reason);
                Assert(actual == expected, "Exhaustive single-slot admission");
                Assert(Fingerprint(layout) == snapshot, "Exhaustive nonmutation");
                if (!actual) continue;
                Assert(HangarPairLayout.Validate(four, changed, out reason), "Edited layout remains valid");
                int other = index < 2 ? 2 : 0;
                for (int j = other; j < other + 2; j++)
                {
                    HangarLayoutEntry retained = HangarPairLayout.Find(changed, four[j]);
                    Assert((retained == null ? "" : retained.Module) == values[j], "Unrelated slots retained");
                }
            }
        }
        Console.WriteLine("PASS: " + checks + " hangar layout assertions.");
    }
}
