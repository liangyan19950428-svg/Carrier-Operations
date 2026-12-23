using System;
using System.Collections.Generic;
using System.Linq;
using CarrierOperations.Core;
using CarrierOperations.Runtime.Inventory;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

public static class AircraftConstructionWorkTests
{
    private static int checks;
    private static void Check(bool value, string message)
    { checks++; if (!value) throw new Exception(message); }
    private static bool Near(double a, double b) { return Math.Abs(a - b) < 0.0000001; }
    private static SavedAircraftDesign Design()
    {
        return new SavedAircraftDesign { designId = "old-frozen", revision = 3, tier = 4,
            nativeDesignId = "native-v3", constructionHours = 1559.52, payload = "{\"schemaVersion\":1}",
            resources = new Dictionary<string, double> { { "Metals", 12 } } };
    }
    public static int Run()
    {
        InventoryDocument doc = new InventoryDocument();
        SavedAircraftDesign shared = Design();
        SavedAircraftDesign pending = Design(); pending.revision = 4; pending.nativeDesignId = "native-v4";
        StoredAircraft building = new StoredAircraft { aircraftId = "paid-replacement", installed = shared,
            damage = 0.5, repairHours = shared.constructionHours * 0.5, requiresRebuild = true,
            propellantFraction = 0, ammunitionFraction = 0 };
        StoredAircraft servicing = new StoredAircraft { aircraftId = "survivor", installed = shared,
            damage = 0.25, repairHours = shared.constructionHours * 0.25,
            supplyHours = shared.constructionHours * 0.1, pending = pending, refitHours = 17,
            supplyResources = new Dictionary<string, double> { { "Water", 2 } } };
        StoredAircraft alreadyFinished = new StoredAircraft { aircraftId = "delivered", installed = shared };
        CarrierComplement owner = new CarrierComplement { shipId = "101", stationModuleId = "101", carrierDesignId = "b", factionId = "1",
            resupplyRemaining = 34, resupplyCapacity = 50, stationRecoveryDays = 5 };
        owner.hangars.Add(new HangarComplement { slot = 0, mateSlot = -1, tier = 4,
            aircraft = new List<StoredAircraft> { building, servicing, alreadyFinished } });
        CarrierBlueprint blueprint = new CarrierBlueprint { designId = "b", factionId = "1" };
        blueprint.hangars.Add(new HangarBlueprint { slot = 0, mateSlot = -1, tier = 4, aircraft = shared });
        doc.carriers.Add(owner); doc.blueprints.Add(blueprint);
        AircraftServiceJob job = new AircraftServiceJob { jobId = "job", shipId = "101", factionId = "1", habId = "100",
            lastProcessedDay = 20450803, aircraftIds = new List<string> { building.aircraftId },
            paidResources = new Dictionary<string, double> { { "Metals", 6 } } };
        doc.serviceJobs.Add(job);
        string expectedPartialJob = JsonConvert.SerializeObject(job);
        job.aircraftIds.Add(alreadyFinished.aircraftId);
        CarrierComplement finishedAirport = new CarrierComplement { shipId = "102", stationModuleId = "102" };
        finishedAirport.hangars.Add(new HangarComplement { aircraft = new List<StoredAircraft> {
            new StoredAircraft { aircraftId = "finished-airport-aircraft", installed = shared } } });
        AircraftServiceJob finishedJob = new AircraftServiceJob { jobId = "finished-airport-job", shipId = "102",
            aircraftIds = new List<string> { "finished-airport-aircraft" } };
        doc.carriers.Add(finishedAirport); doc.serviceJobs.Add(finishedJob);
        CarrierComplement carrier = new CarrierComplement { shipId = "103" };
        carrier.hangars.Add(new HangarComplement { aircraft = new List<StoredAircraft> {
            new StoredAircraft { aircraftId = "finished-carrier-aircraft", installed = shared } } });
        AircraftServiceJob carrierJob = new AircraftServiceJob { jobId = "carrier-job", shipId = "103",
            aircraftIds = new List<string> { "finished-carrier-aircraft" } };
        doc.carriers.Add(carrier); doc.serviceJobs.Add(carrierJob);
        string carrierJobBefore = JsonConvert.SerializeObject(carrierJob);
        JObject legacyJson = JObject.Parse(JsonConvert.SerializeObject(shared)); legacyJson.Remove("constructionRevision");
        Check(legacyJson.ToObject<SavedAircraftDesign>().constructionRevision == 0, "old saves default to revision zero");
        AircraftConstructionWork.Upgrade(doc);
        Check(Near(shared.constructionHours, 623.808), "shared snapshot is scaled exactly once");
        Check(shared.constructionRevision == 1 && pending.constructionRevision == 1, "all versions updated");
        Check(building.damage == 0.5 && Near(building.repairHours, 311.904), "construction progress fraction preserved");
        Check(building.requiresRebuild && !building.Ready, "paid incomplete aircraft stays unavailable");
        Check(Near(servicing.repairHours, 155.952) && servicing.damage == 0.25, "repair damage unchanged");
        Check(Near(servicing.supplyHours, 62.3808) && servicing.supplyResources["Water"] == 2, "servicing progress repriced but material debt preserved");
        Check(servicing.pending == pending && servicing.refitHours == 17, "quoted refit work never silently discounted");
        Check(shared.nativeDesignId == "native-v3" && shared.revision == 3 && shared.payload == "{\"schemaVersion\":1}", "installed design unchanged");
        Check(shared.resources["Metals"] == 12 && owner.resupplyRemaining == 34 && owner.stationRecoveryDays == 5, "materials, reserve and cooldown unchanged");
        Check(JsonConvert.SerializeObject(job) == expectedPartialJob, "only ready IDs released; partial paid job and daily tick unchanged");
        Check(alreadyFinished.Ready && owner.hangars[0].aircraft.Contains(alreadyFinished), "delivery retains actual aircraft inventory");
        Check(!doc.serviceJobs.Contains(finishedJob), "fully delivered airport job removed");
        Check(doc.serviceJobs.Contains(carrierJob) && JsonConvert.SerializeObject(carrierJob) == carrierJobBefore,
            "carrier job remains completely unchanged");
        AircraftState.Restore(building.aircraftId, building.installed.Snapshot(), null,
            building.damage, building.repairHours, 0, false);
        AircraftState.Restore(servicing.aircraftId, servicing.installed.Snapshot(), servicing.pending.Snapshot(),
            servicing.damage, servicing.repairHours, servicing.refitHours, false);
        string once = JsonConvert.SerializeObject(doc);
        AircraftConstructionWork.Upgrade(doc);
        Check(once == JsonConvert.SerializeObject(doc), "same-session migration idempotent");
        doc = JsonConvert.DeserializeObject<InventoryDocument>(once);
        AircraftConstructionWork.Upgrade(doc);
        Check(once == JsonConvert.SerializeObject(doc), "save/reload migration idempotent");
        foreach (int tier in Enumerable.Range(1, 4))
        {
            double oldDays = tier == 1 ? 60 : tier == 2 ? 75 : 90;
            Check(Near(oldDays * AircraftConstructionRules.LegacyRatio(tier), AircraftConstructionRules.BaseDays(tier)), "all tier migrations");
        }
        Check(Near(AircraftConstructionRules.AirportHoursPerDay(1), 24), "T1 facility rate");
        Check(Near(AircraftConstructionRules.AirportHoursPerDay(2), 40), "T2 facility rate");
        Check(Near(AircraftConstructionRules.AirportHoursPerDay(3), 24 / 0.36), "T3 facility rate");
        Check(Near(623.808 / AircraftConstructionRules.AirportHoursPerDay(3), 9.35712), "T4 per-position duration includes facility once");
        return checks;
    }
}
