// Compile-only regression cases. Execute only in an explicitly permitted game test harness.
using System;
using System.Linq;
using CarrierOperations.Runtime.Inventory;
using CarrierOperations.Runtime.Logistics;
public static class CarrierRefitCases
{
    static void Check(bool condition, string label) { if (!condition) throw new Exception(label); }
    static SavedAircraftDesign Design(int tier) { return new SavedAircraftDesign { tier = tier, constructionHours = 240, nativeDesignId = "fixture" }; }
    static StoredAircraft Plane(int tier, int number, string id) { return new StoredAircraft { aircraftId = id, installed = Design(tier), flightNumber = number }; }
    static CarrierBlueprint Target(params int[] tiers)
    {
        CarrierBlueprint b = new CarrierBlueprint();
        for (int i = 0; i < tiers.Length; i++) b.hangars.Add(new HangarBlueprint { slot = 10+i, mateSlot = -1, tier = tiers[i], aircraft = Design(tiers[i]) });
        return b;
    }
    public static void Run()
    {
        var source = new CarrierComplement { resupplyRemaining = 3 };
        var original = new HangarComplement { slot = 4, mateSlot = -1, tier = 2, callsign = "Eagle" };
        original.aircraft.Add(Plane(2,1,"one"));
        original.aircraft[0].damage = .4; original.aircraft[0].repairHours = 96;
        original.aircraft[0].ammunitionFraction = .3; original.aircraft[0].propellantFraction = .2;
        original.aircraft[0].receptionDays = 7;
        source.hangars.Add(original);
        var remap = CarrierRefit.BuildHangars(source, Target(2,3));
        Check(remap[0].callsign == "Eagle" && remap[0].slot == 10, "Moved group keeps its callsign");
        var kept = remap[0].aircraft.Single(a=>a.aircraftId=="one");
        Check(kept.damage == .4 && kept.repairHours == 96 && kept.ammunitionFraction == .3 && kept.propellantFraction == .2 && kept.receptionDays == 7, "Refit cannot repair, refuel, rearm or skip reception");
        Check(remap.Sum(h=>h.aircraft.Count(a=>!a.requiresRebuild))==1, "New hangar must not manufacture planes");
        Check(remap.Sum(h=>h.aircraft.Count(a=>a.requiresRebuild))==7, "Unpaid placeholders fill new capacity");
        Check(remap.SelectMany(h=>h.aircraft).Select(a=>a.aircraftId).Distinct().Count()==8,"Unique aircraft identities");
        Check(source.hangars[0].slot==4 && source.hangars[0].aircraft.Count==1 && source.resupplyRemaining==3,"Preview does not mutate source");
        var second = new HangarComplement { slot=5,mateSlot=-1,tier=2,callsign="Hawk" };
        second.aircraft.Add(Plane(2,1,"two"));source.hangars.Add(second);
        var merged=CarrierRefit.BuildHangars(source,Target(2));
        Check(merged[0].aircraft.Count(a=>!a.requiresRebuild)==2,"Partial groups may merge into compatible capacity");
        Check(merged[0].aircraft.Select(a=>a.flightNumber).Distinct().Count()==4,"Merged aircraft receive free berth numbers");
        Check(second.aircraft[0].flightNumber==1,"Merge preview does not renumber original");
        source.hangars.Clear();
        var empty=CarrierRefit.BuildHangars(source,Target(4));
        Check(empty.Single().aircraft.All(a=>a.requiresRebuild&&a.damage==1&&a.propellantFraction==0&&a.ammunitionFraction==0),"Empty refit hangar has no live aircraft");
    }
}
