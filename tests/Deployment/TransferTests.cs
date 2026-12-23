using System;
using System.Collections.Generic;
using System.Linq;
using CarrierOperations.Runtime.Inventory;

internal static class TransferTests
{
    private static int assertions;

    private static StoredAircraft Plane(string id, bool destroyed)
    {
        return new StoredAircraft {
            aircraftId = id, installed = new SavedAircraftDesign { tier = 2, nativeDesignId = "Frozen-A" },
            requiresRebuild = destroyed, damage = destroyed ? 1.0 : 0.3,
            repairHours = 12.0, propellantFraction = 0.4
        };
    }
    private static HangarComplement Hangar(params StoredAircraft[] aircraft)
    {
        return new HangarComplement { tier = 2, aircraft = aircraft.ToList() };
    }
    private static HashSet<string> Ids(HangarComplement hangar)
    {
        return new HashSet<string>(hangar.aircraft.Select(aircraft => aircraft.aircraftId), StringComparer.Ordinal);
    }
    private static void Equal(int expected, int actual, string name)
    {
        assertions++;
        if (expected != actual) throw new Exception(name + ": expected " + expected + ", got " + actual);
    }
    private static int Slot(HangarComplement target, StoredAircraft survivor, bool jobs, bool replace,
        HashSet<string> ids, params string[] paid)
    {
        return HangarTransfer.FindSlot(target, survivor, jobs, replace, ids,
            new HashSet<string>(paid, StringComparer.Ordinal));
    }
    private static void Main()
    {
        StoredAircraft survivor = Plane("rescue", false);
        HangarComplement target = Hangar(Plane("a", false), Plane("b", false), Plane("c", false), Plane("lost", true));
        Equal(-1, Slot(target, survivor, false, false, Ids(target)), "full inventory has no physical vacancy");
        Equal(3, Slot(target, survivor, false, true, Ids(target)), "unpaid destroyed placeholder accepts survivor");
        Equal(-1, Slot(target, survivor, true, true, Ids(target)), "active service blocks entire receiver");
        Equal(-1, Slot(target, survivor, false, true, Ids(target), "lost"), "paid replacement target protected");
        target.aircraft[3].deployedBattleId = "battle";
        Equal(-1, Slot(target, survivor, false, true, Ids(target)), "deployed placeholder not replaced");
        target.aircraft[3].deployedBattleId = null;
        target.aircraft[3].requiresRebuild = false;
        Equal(-1, Slot(target, survivor, false, true, Ids(target)), "living damaged aircraft not replaced");
        target.aircraft[3].requiresRebuild = true;
        HashSet<string> duplicate = Ids(target);
        duplicate.Add(survivor.aircraftId);
        Equal(-1, Slot(target, survivor, false, true, duplicate), "global duplicate survivor ID rejected");
        Equal(-1, Slot(target, survivor, false, true, Ids(target), survivor.aircraftId), "paid survivor target rejected");
        target.tier = 3;
        Equal(-1, Slot(target, survivor, false, true, Ids(target)), "cross tier rejected");
        target.tier = 2;
        survivor.requiresRebuild = true;
        Equal(-1, Slot(target, survivor, false, true, Ids(target)), "destroyed incoming plane rejected");
        survivor.requiresRebuild = false;
        survivor.deployedBattleId = "battle";
        Equal(-1, Slot(target, survivor, false, true, Ids(target)), "unsettled incoming plane rejected");
        survivor.deployedBattleId = null;
        HangarComplement vacant = Hangar(Plane("x", true), Plane("y", false), Plane("z", false));
        Equal(3, Slot(vacant, survivor, false, false, Ids(vacant)), "physical vacancy preferred");
        Equal(3, Slot(vacant, survivor, false, true, Ids(vacant)), "vacancy preferred even in replacement pass");
        vacant.aircraft.Add(Plane("z2", true));
        Equal(3, Slot(vacant, survivor, false, true, Ids(vacant), "x"), "skip protected placeholder");
        vacant.aircraft.Add(Plane("overflow", true));
        Equal(-1, Slot(vacant, survivor, false, true, Ids(vacant)), "over capacity inventory rejected");
        HangarComplement broken = Hangar(Plane("same", true), Plane("same", false));
        Equal(-1, Slot(broken, survivor, false, true, Ids(broken)), "duplicate local IDs rejected");
        Equal(0, Slot(Hangar(), survivor, false, false, new HashSet<string>()), "empty receiver accepts survivor");

        // Selection itself must not rewrite historical design or recovery damage.
        StoredAircraft originalPlaceholder = target.aircraft[3];
        SavedAircraftDesign originalDesign = survivor.installed;
        int index = Slot(target, survivor, false, true, Ids(target));
        if (!Object.ReferenceEquals(originalPlaceholder, target.aircraft[3]) ||
            !Object.ReferenceEquals(originalDesign, survivor.installed) ||
            survivor.damage != 0.3 || survivor.repairHours != 12.0 || survivor.propellantFraction != 0.4)
            throw new Exception("Receiver selection changed inventory/design/recovery state.");
        assertions++;
        target.aircraft[index] = survivor; // same backend operation, no cloning into recipient standard
        Equal(4, target.aircraft.Count, "replacement preserves four-plane maximum");
        Equal(4, target.aircraft.Select(aircraft => aircraft.aircraftId).Distinct().Count(), "replacement IDs unique");
        if (!Object.ReferenceEquals(originalDesign, target.aircraft[index].installed))
            throw new Exception("Transfer granted a new design.");
        assertions++;
        Console.WriteLine(assertions + " transfer assertions passed.");
    }
}
