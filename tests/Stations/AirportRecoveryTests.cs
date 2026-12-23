using System;
using System.Collections.Generic;
using System.Linq;
using CarrierOperations.Runtime.Inventory;
using CarrierOperations.Runtime.Stations;
using Newtonsoft.Json;

public static class AirportRecoveryTests
{
    private static int checks;
    private static void Check(bool value, string message)
    { checks++; if (!value) throw new Exception(message); }
    private static SavedAircraftDesign Design()
    {
        return new SavedAircraftDesign { designId = "frozen-v2", revision = 2, tier = 2,
            nativeDesignId = "aircraft", constructionHours = 48, payload = "{\"schemaVersion\":1}",
            wetMassTons = 60, propellantMassTons = 10, resources = new Dictionary<string, double> { { "Metals", 10 } } };
    }
    private static CarrierComplement Owner()
    {
        return new CarrierComplement { stationModuleId = "101", stationHabId = "100", stationTemplateName = "CO_SurfaceAirbaseT1",
            stationGeneration = "stable-generation", shipId = "101", factionId = "1", carrierDesignId = "airport" };
    }
    public static int Main()
    {
        CarrierComplement owner = Owner();
        CarrierBlueprint blueprint = new CarrierBlueprint { designId = "airport", factionId = "1",
            stationModuleId = "101", stationGeneration = "stable-generation" };
        AirportRecoveryLedger.Expand(owner, blueprint, 16, Design(), 1);
        Check(owner.hangars.Count == 4 && owner.hangars.Sum(h => h.aircraft.Count) == 16, "surface capacity");
        Check(owner.hangars.SelectMany(h => h.aircraft).All(a => a.requiresRebuild && !a.Ready && a.repairHours == 48), "construction is never free");
        StoredAircraft survivor = owner.hangars[0].aircraft[0];
        survivor.requiresRebuild = false; survivor.damage = 0.8; survivor.repairHours = 38.4;
        survivor.supplyHours = 3; survivor.supplyResources["Water"] = 4;
        survivor.propellantFraction = 0.2; survivor.ammunitionFraction = 0;
        string frozen = JsonConvert.SerializeObject(survivor.installed);
        string aircraftId = survivor.aircraftId;
        owner.resupplyRemaining = 37; owner.resupplyCapacity = 50;
        Check(AirportRecoveryLedger.Begin(owner, "500", 20450715), "first settlement");
        Check(!AirportRecoveryLedger.Begin(owner, "500", 20450715), "duplicate settlement is idempotent");
        Check(!AirportRecoveryLedger.AdvanceDay(owner, 20450715, true) && owner.stationRecoveryDays == 7, "settlement day grants no work");
        Check(!AirportRecoveryLedger.AdvanceDay(owner, 20450716, true) && owner.stationRecoveryDays == 6, "first work day");
        AirportRecoveryLedger.AdvanceDay(owner, 20450716, true);
        Check(owner.stationRecoveryDays == 6, "same day no double work");
        AirportRecoveryLedger.AdvanceDay(owner, 20450717, true);
        owner = JsonConvert.DeserializeObject<CarrierComplement>(JsonConvert.SerializeObject(owner));
        survivor = owner.hangars[0].aircraft[0];
        Check(owner.stationRecoveryDays == 5 && owner.stationRecoveryLastDay == 20450717, "save reload preserves work clock");
        AirportRecoveryLedger.AdvanceDay(owner, 20450718, false);
        Check(owner.stationRecoveryDays == 5 && owner.stationRecoveryLastDay == 20450718, "power/combat pause consumed without work");
        string[] priorIds = owner.hangars.SelectMany(h => h.aircraft).Select(a => a.aircraftId).ToArray();
        AirportRecoveryLedger.Expand(owner, blueprint, 32, Design(), 1);
        Check(owner.hangars.Count == 8 && owner.stationRecoveryDays == 5, "upgrade preserves recovery");
        Check(priorIds.SequenceEqual(owner.hangars.SelectMany(h => h.aircraft).Take(16).Select(a => a.aircraftId)), "upgrade preserves existing airframes");
        Check(owner.hangars.Skip(4).SelectMany(h => h.aircraft).All(a => a.requiresRebuild && a.installed.revision == 2 && !a.Ready), "expanded capacity needs paid old-design construction");
        AirportRecoveryLedger.Expand(owner, blueprint, 32, Design(), 1);
        Check(owner.hangars.Count == 8, "upgrade completion idempotent");
        for (int day = 19; day <= 22; day++) Check(!AirportRecoveryLedger.AdvanceDay(owner, 20450700 + day, true), "does not complete early");
        Check(!survivor.Ready && survivor.damage == 0.8, "no partial free repair before full cycle");
        Check(AirportRecoveryLedger.AdvanceDay(owner, 20450723, true), "seventh effective work day completes");
        Check(survivor.Ready && survivor.damage == 0 && survivor.supplyResources.Count == 0, "survivor fully repaired and supplied");
        Check(survivor.aircraftId == aircraftId && JsonConvert.SerializeObject(survivor.installed) == frozen, "no free refit or replacement identity");
        Check(owner.hangars.SelectMany(h => h.aircraft).Count(a => a.requiresRebuild) == 31, "destroyed and unbuilt aircraft not restored free");
        Check(owner.resupplyRemaining == 37 && owner.resupplyCapacity == 50, "carrier reserve rule unchanged");
        Check(!AirportRecoveryLedger.Begin(owner, "500", 20450724) && owner.stationRecoveryDays == 0, "late duplicate cannot restart recovery");
        survivor.deployedBattleId = "501";
        bool rejected = false;
        try { AirportRecoveryLedger.Begin(owner, "501", 20450724); } catch (InvalidOperationException) { rejected = true; }
        Check(rejected, "unsettled wave cannot enter recovery");
        survivor.deployedBattleId = null;
        Check(AirportRecoveryLedger.Begin(owner, "501", 20450724), "next sortie starts new cycle");
        AirportRecoveryLedger.AdvanceDay(owner, 20450804, false);
        AirportRecoveryLedger.AdvanceDay(owner, 20450805, true);
        Check(owner.stationRecoveryDays == 6, "long pause grants no catch-up work");
        survivor.pending = Design(); survivor.refitHours = 8; survivor.damage = 0.5; survivor.repairHours = 24;
        for (int day = 6; day <= 11; day++) AirportRecoveryLedger.AdvanceDay(owner, 20450800 + day, true);
        Check(survivor.pending != null && survivor.refitHours == 8 && survivor.damage == 0.5, "recovery never pays or completes refits");
        Console.WriteLine("Airport recovery tests: " + checks + " passed");
        return 0;
    }
}
