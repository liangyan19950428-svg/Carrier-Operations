using System;
using System.Reflection;
using CarrierOperations.Runtime.Inventory;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

// Compile only under the current application-control restriction.
public static class InventoryTests
{
    private static int passed;
    private static InventoryDocument Example()
    {
        SavedAircraftDesign design = new SavedAircraftDesign {
            designId = "Resistance/aircraft/t1", nativeDesignId = "CO_fixture_v1", tier = 1,
            revision = 1, constructionHours = 100, wetMassTons = 25, missionControl = 1,
            payload = "{\"schemaVersion\":1}"
        };
        InventoryDocument document = new InventoryDocument { schemaVersion = 1 };
        CarrierBlueprint blueprint = new CarrierBlueprint { designId = "Carrier_fixture", factionId = "10" };
        blueprint.hangars.Add(new HangarBlueprint { slot = 0, mateSlot = 1, tier = 1, aircraft = design });
        document.blueprints.Add(blueprint);
        CarrierComplement ship = new CarrierComplement {
            shipId = "100", factionId = "10", carrierDesignId = blueprint.designId
        };
        HangarComplement hangar = new HangarComplement { slot = 0, mateSlot = 1, tier = 1, callsign = "Eagle" };
        hangar.aircraft.Add(new StoredAircraft { aircraftId = "aircraft-A", flightNumber = 1, installed = design });
        document.callsignReservations.Add("10", new System.Collections.Generic.List<string> { "Eagle" });
        ship.hangars.Add(hangar);
        document.carriers.Add(ship);
        return document;
    }
    private static string Json(InventoryDocument value) { return JsonConvert.SerializeObject(value); }
    private static InventoryDocument ServiceExample()
    {
        InventoryDocument value = Example();
        StoredAircraft aircraft = value.carriers[0].hangars[0].aircraft[0];
        aircraft.damage = 0.25;
        aircraft.repairHours = 25;
        aircraft.propellantFraction = 0.3;
        AircraftServiceJob job = new AircraftServiceJob {
            jobId = "service-A", shipId = "100", factionId = "10", habId = "300", lastProcessedDay = 20260101
        };
        job.aircraftIds.Add("aircraft-A");
        job.paidResources.Add("Water", 5);
        value.serviceJobs.Add(job);
        return value;
    }
    private static void Assert(bool condition, string reason)
    {
        if (!condition) throw new Exception(reason);
    }
    private static void Reject(Action action)
    {
        try { action(); }
        catch (Exception) { return; }
        throw new Exception("Invalid inventory was accepted.");
    }
    private static void RejectWithoutCommit(string invalid)
    {
        CarrierInventory.ImportJson(Json(Example()));
        string before = CarrierInventory.ExportJson();
        Reject(delegate { CarrierInventory.ImportJson(invalid); });
        Assert(CarrierInventory.ExportJson() == before, "Failed import replaced valid inventory.");
    }
    private static void Test(string name, Action action)
    {
        action(); passed++; Console.WriteLine("PASS " + name);
    }
    private static object InvokeInventory(string name, params object[] arguments)
    {
        MethodInfo method = typeof(CarrierInventory).GetMethod(name, BindingFlags.Static |
            BindingFlags.Public | BindingFlags.NonPublic);
        if (method == null) throw new MissingMethodException(name);
        try { return method.Invoke(null, arguments); }
        catch (TargetInvocationException error)
        {
            if (error.InnerException == null) throw;
            throw error.InnerException;
        }
    }
    private static void RejectPaymentReentry(Action action)
    {
        try { action(); }
        catch (InvalidOperationException error)
        {
            Assert(error.Message.Contains("payment"), "Rejected for the wrong reason: " + error.Message);
            return;
        }
        throw new Exception("Payment allowed a reentrant inventory mutation.");
    }
    public static int Main()
    {
        Test("inventory JSON round trip retains frozen designs", delegate
        {
            CarrierInventory.ImportJson(Json(Example()));
            string before = CarrierInventory.ExportJson();
            CarrierInventory.ImportJson(before);
            Assert(before == CarrierInventory.ExportJson(), "Round trip changed data.");
        });
        Test("single and legacy hangars coexist without overlapping capacity", delegate
        {
            InventoryDocument value = ServiceExample();
            value.blueprints[0].hangars.Add(new HangarBlueprint {
                slot = 2, mateSlot = -1, tier = 1, aircraft = value.blueprints[0].hangars[0].aircraft
            });
            HangarComplement single = new HangarComplement { slot = 2, mateSlot = -1, tier = 1, callsign = "Falcon" };
            single.aircraft.Add(new StoredAircraft { aircraftId = "aircraft-B", flightNumber = 1, installed = value.blueprints[0].hangars[0].aircraft });
            value.callsignReservations["10"].Add("Falcon");
            value.carriers[0].hangars.Add(single);
            CarrierInventory.ImportJson(Json(value));
            InventoryDocument restored = JsonConvert.DeserializeObject<InventoryDocument>(CarrierInventory.ExportJson());
            Assert(restored.carriers[0].hangars.Count == 2 && restored.carriers[0].hangars[0].mateSlot == 1 &&
                restored.carriers[0].hangars[1].mateSlot == -1 && restored.serviceJobs[0].paidResources["Water"] == 5,
                "Mixed layout changed capacity, legacy location, or a paid job.");
        });
        Test("adjacent single-slot hangars do not reserve each other's slots", delegate
        {
            InventoryDocument value = Example();
            value.blueprints[0].hangars[0].mateSlot = -1;
            value.carriers[0].hangars[0].mateSlot = -1;
            value.blueprints[0].hangars.Add(new HangarBlueprint {
                slot = 1, mateSlot = -1, tier = 1, aircraft = value.blueprints[0].hangars[0].aircraft
            });
            value.carriers[0].hangars.Add(new HangarComplement { slot = 1, mateSlot = -1, tier = 1, callsign = "Falcon" });
            value.callsignReservations["10"].Add("Falcon");
            CarrierInventory.ImportJson(Json(value));
            Assert(CarrierInventory.ExportJson().Contains("\"mateSlot\":-1"), "Single-slot sentinel was not saved.");
        });
        Test("a legacy placeholder cannot also host a single-slot hangar", delegate
        {
            InventoryDocument value = Example();
            value.blueprints[0].hangars.Add(new HangarBlueprint {
                slot = 1, mateSlot = -1, tier = 1, aircraft = value.blueprints[0].hangars[0].aircraft
            });
            RejectWithoutCommit(Json(value));
        });
        Test("only minus one is a valid missing service sentinel", delegate
        {
            InventoryDocument value = Example(); value.blueprints[0].hangars[0].mateSlot = -2;
            RejectWithoutCommit(Json(value));
        });
        Test("old snapshots omit physical revision without losing paid maintenance", delegate
        {
            JObject value = JObject.Parse(Json(ServiceExample()));
            ((JObject)value["blueprints"][0]["hangars"][0]["aircraft"]).Remove("physicsRevision");
            ((JObject)value["carriers"][0]["hangars"][0]["aircraft"][0]["installed"]).Remove("physicsRevision");
            CarrierInventory.ImportJson(value.ToString());
            InventoryDocument restored = JsonConvert.DeserializeObject<InventoryDocument>(CarrierInventory.ExportJson());
            Assert(restored.blueprints[0].hangars[0].aircraft.physicsRevision == 0 &&
                restored.serviceJobs[0].paidResources["Water"] == 5 &&
                restored.carriers[0].hangars[0].aircraft[0].repairHours == 25,
                "Legacy defaults changed aircraft debt or payment.");
        });
        Test("legacy null explicitly initializes empty inventory", delegate
        {
            CarrierInventory.ImportJson(Json(Example()));
            CarrierInventory.ImportJson(null);
            InventoryDocument empty = JsonConvert.DeserializeObject<InventoryDocument>(CarrierInventory.ExportJson());
            Assert(empty.carriers.Count == 0 && empty.blueprints.Count == 0, "Legacy inventory was not empty.");
        });
        Test("missing collection cannot silently become empty", delegate
        {
            RejectWithoutCommit("{\"schemaVersion\":1}");
        });
        Test("unknown schema is not migrated silently", delegate
        {
            InventoryDocument value = Example(); value.schemaVersion = 99;
            RejectWithoutCommit(Json(value));
        });
        Test("unknown field is rejected", delegate
        {
            JObject value = JObject.Parse(Json(Example())); value["futureField"] = 1;
            RejectWithoutCommit(value.ToString());
        });
        Test("CLR metadata is rejected as an unknown field", delegate
        {
            JObject value = JObject.Parse(Json(Example())); value["$type"] = "Unexpected.Type, Assembly";
            RejectWithoutCommit(value.ToString());
        });
        Test("duplicate DTO properties are rejected", delegate
        {
            string value = Json(Example()).Replace("\"schemaVersion\":1", "\"schemaVersion\":1,\"schemaVersion\":1");
            RejectWithoutCommit(value);
        });
        Test("missing nested numeric field is rejected", delegate
        {
            JObject value = JObject.Parse(Json(Example()));
            ((JObject)value["carriers"][0]["hangars"][0]["aircraft"][0]).Remove("repairHours");
            RejectWithoutCommit(value.ToString());
        });
        Test("duplicate aircraft IDs are global", delegate
        {
            InventoryDocument value = Example();
            value.carriers[0].hangars[0].aircraft.Add(new StoredAircraft {
                aircraftId = "aircraft-A", installed = value.blueprints[0].hangars[0].aircraft
            });
            RejectWithoutCommit(Json(value));
        });
        Test("entity ID strings must be canonical", delegate
        {
            InventoryDocument value = Example(); value.carriers[0].shipId = "0100";
            RejectWithoutCommit(Json(value));
        });
        Test("fifth aircraft cannot enter a four-aircraft hangar", delegate
        {
            InventoryDocument value = Example();
            for (int i = 0; i < 4; i++)
                value.carriers[0].hangars[0].aircraft.Add(new StoredAircraft {
                    aircraftId = "extra-" + i, installed = value.blueprints[0].hangars[0].aircraft
                });
            RejectWithoutCommit(Json(value));
        });
        Test("repair hours must match physical damage", delegate
        {
            InventoryDocument value = Example();
            value.carriers[0].hangars[0].aircraft[0].damage = 0.5;
            value.carriers[0].hangars[0].aircraft[0].repairHours = 1;
            RejectWithoutCommit(Json(value));
        });
        Test("refit debt and pending design must appear together", delegate
        {
            InventoryDocument value = Example(); value.carriers[0].hangars[0].aircraft[0].refitHours = 200;
            RejectWithoutCommit(Json(value));
        });
        Test("deployed aircraft requires an active wave", delegate
        {
            InventoryDocument value = Example(); value.carriers[0].hangars[0].aircraft[0].deployedBattleId = "200";
            RejectWithoutCommit(Json(value));
        });
        Test("active wave origin must match inventory", delegate
        {
            InventoryDocument value = Example();
            value.carriers[0].hangars[0].aircraft[0].deployedBattleId = "200";
            InventoryWave wave = new InventoryWave { token = "token-A", combatId = "200", factionId = "10" };
            wave.flights.Add(new InventoryFlight { carrierId = "999", hangarSlot = 0, aircraftIndex = 0,
                aircraftId = "aircraft-A" });
            value.waves.Add(wave);
            RejectWithoutCommit(Json(value));
        });
        Test("settled wave tombstone survives without resurrecting aircraft", delegate
        {
            InventoryDocument value = Example();
            InventoryWave wave = new InventoryWave { token = "token-A", combatId = "200", factionId = "10", settled = true };
            wave.flights.Add(new InventoryFlight { carrierId = "100", hangarSlot = 0, aircraftIndex = 0,
                aircraftId = "permanently-lost-aircraft" });
            value.waves.Add(wave);
            CarrierInventory.ImportJson(Json(value));
            InventoryDocument restored = JsonConvert.DeserializeObject<InventoryDocument>(CarrierInventory.ExportJson());
            Assert(restored.waves[0].settled && restored.carriers[0].hangars[0].aircraft.Count == 1,
                "Settled ledger recreated a lost aircraft.");
        });
        Test("destroyed aircraft cannot have zero damage", delegate
        {
            InventoryDocument value = Example(); value.carriers[0].hangars[0].aircraft[0].requiresRebuild = true;
            RejectWithoutCommit(Json(value));
        });
        Test("repair and refit debts round trip independently", delegate
        {
            InventoryDocument value = Example();
            StoredAircraft aircraft = value.carriers[0].hangars[0].aircraft[0];
            aircraft.damage = 0.5; aircraft.repairHours = 50; aircraft.refitHours = 250;
            aircraft.pending = JsonConvert.DeserializeObject<SavedAircraftDesign>(JsonConvert.SerializeObject(aircraft.installed));
            aircraft.pending.revision = 2;
            aircraft.pending.nativeDesignId = "CO_fixture_v2";
            CarrierInventory.ImportJson(Json(value));
            InventoryDocument restored = JsonConvert.DeserializeObject<InventoryDocument>(CarrierInventory.ExportJson());
            StoredAircraft actual = restored.carriers[0].hangars[0].aircraft[0];
            Assert(actual.repairHours == 50 && actual.refitHours == 250 && actual.installed.revision == 1 &&
                actual.pending.revision == 2, "Unpaid refit overwrote the installed snapshot or lost debt.");
        });
        Test("paid maintenance and partial fuel survive round trip", delegate
        {
            CarrierInventory.ImportJson(Json(ServiceExample()));
            InventoryDocument restored = JsonConvert.DeserializeObject<InventoryDocument>(CarrierInventory.ExportJson());
            Assert(restored.serviceJobs.Count == 1 && restored.serviceJobs[0].habId == "300" &&
                restored.serviceJobs[0].lastProcessedDay == 20260101 && restored.serviceJobs[0].paidResources["Water"] == 5 &&
                restored.carriers[0].hangars[0].aircraft[0].repairHours == 25 &&
                restored.carriers[0].hangars[0].aircraft[0].propellantFraction == 0.3,
                "Paid job or partial aircraft state was lost.");
        });
        Test("second paid service job for same ship is rejected", delegate
        {
            InventoryDocument value = ServiceExample();
            AircraftServiceJob duplicate = JsonConvert.DeserializeObject<AircraftServiceJob>(
                JsonConvert.SerializeObject(value.serviceJobs[0]));
            duplicate.jobId = "service-B";
            value.serviceJobs.Add(duplicate);
            RejectWithoutCommit(Json(value));
        });
        Test("service job cannot change owning faction", delegate
        {
            InventoryDocument value = ServiceExample(); value.serviceJobs[0].factionId = "11";
            RejectWithoutCommit(Json(value));
        });
        Test("service job cannot repeat an aircraft target", delegate
        {
            InventoryDocument value = ServiceExample(); value.serviceJobs[0].aircraftIds.Add("aircraft-A");
            RejectWithoutCommit(Json(value));
        });
        Test("service job cannot claim Boost as paid space resources", delegate
        {
            InventoryDocument value = ServiceExample(); value.serviceJobs[0].paidResources.Add("Boost", 2);
            RejectWithoutCommit(Json(value));
        });
        Test("stored propellant fraction is bounded", delegate
        {
            InventoryDocument value = Example(); value.carriers[0].hangars[0].aircraft[0].propellantFraction = 1.01;
            RejectWithoutCommit(Json(value));
        });
        Test("frozen propellant cannot exceed aircraft wet mass", delegate
        {
            InventoryDocument value = Example(); value.blueprints[0].hangars[0].aircraft.propellantMassTons = 30;
            RejectWithoutCommit(Json(value));
        });
        Test("zero date and valid calendar dates round trip", delegate
        {
            foreach (int day in new[] { 0, 20000229, 20240229, 20261231, 99991231 })
            {
                InventoryDocument value = ServiceExample(); value.serviceJobs[0].lastProcessedDay = day;
                CarrierInventory.ImportJson(Json(value));
                InventoryDocument restored = JsonConvert.DeserializeObject<InventoryDocument>(CarrierInventory.ExportJson());
                Assert(restored.serviceJobs[0].lastProcessedDay == day, "Valid calendar date changed.");
            }
        });
        Test("malformed service dates cannot replace valid inventory", delegate
        {
            foreach (int day in new[] { -1, 1, 20260100, 20260229, 20260431, 20261301, 2147483647 })
            {
                InventoryDocument value = ServiceExample(); value.serviceJobs[0].lastProcessedDay = day;
                RejectWithoutCommit(Json(value));
            }
        });
        Test("payment guards every commit entry and still commits its own candidate", delegate
        {
            CarrierInventory.ImportJson(Json(Example()));
            Action<InventoryDocument> change = delegate(InventoryDocument value)
            {
                value.carriers[0].hangars[0].aircraft[0].damage = 0.25;
                value.carriers[0].hangars[0].aircraft[0].repairHours = 25;
            };
            Action charge = delegate
            {
                RejectPaymentReentry(delegate { CarrierInventory.ImportJson(Json(Example())); });
                RejectPaymentReentry(delegate { CarrierInventory.Reset(); });
                RejectPaymentReentry(delegate { InvokeInventory("PublishBinding", null, null, null); });
                RejectPaymentReentry(delegate { InvokeInventory("CompletePaidConstruction", new object[] { null }); });
                RejectPaymentReentry(delegate { InvokeInventory("Commit", Example(), false); });
                RejectPaymentReentry(delegate { InvokeInventory("Transaction", (Action<InventoryDocument>)delegate { }); });
                RejectPaymentReentry(delegate { InvokeInventory("TransactionWithPayment",
                    (Action<InventoryDocument>)delegate { }, (Action)delegate { }); });
            };
            InvokeInventory("TransactionWithPayment", change, charge);
            InventoryDocument restored = JsonConvert.DeserializeObject<InventoryDocument>(CarrierInventory.ExportJson());
            Assert(restored.carriers[0].hangars[0].aircraft[0].repairHours == 25,
                "Payment's own final commit was blocked or overwritten.");
        });
        Test("failed payment preserves inventory and releases the reentry guard", delegate
        {
            CarrierInventory.ImportJson(Json(Example()));
            string before = CarrierInventory.ExportJson();
            Reject(delegate
            {
                InvokeInventory("TransactionWithPayment",
                    (Action<InventoryDocument>)delegate(InventoryDocument value) { value.carriers.Clear(); },
                    (Action)delegate { throw new InvalidOperationException("Payment failed."); });
            });
            Assert(CarrierInventory.ExportJson() == before, "Failed payment replaced the document.");
            CarrierInventory.Reset();
            InventoryDocument restored = JsonConvert.DeserializeObject<InventoryDocument>(CarrierInventory.ExportJson());
            Assert(restored.carriers.Count == 0, "Payment guard was not released after failure.");
        });
        Test("pre-supply save imports without altering physical or paid repair debt", delegate
        {
            JObject legacy = JObject.Parse(Json(ServiceExample()));
            JObject carrier = (JObject)legacy["carriers"][0];
            foreach (string key in new[] { "supplySchema", "resupplyCapacity", "resupplyRemaining", "resupplyDebtResources" }) carrier.Remove(key);
            JObject aircraft = (JObject)carrier["hangars"][0]["aircraft"][0];
            foreach (string key in new[] { "supplySchema", "ammunitionFraction", "supplyHours", "launched", "supplyResources" }) aircraft.Remove(key);
            CarrierInventory.ImportJson(legacy.ToString());
            InventoryDocument restored = JsonConvert.DeserializeObject<InventoryDocument>(CarrierInventory.ExportJson());
            StoredAircraft result = restored.carriers[0].hangars[0].aircraft[0];
            Assert(result.damage == 0.25 && result.repairHours == 25 && result.propellantFraction == 0.3 &&
                result.ammunitionFraction == 1 && result.supplySchema == 0 &&
                restored.serviceJobs[0].paidResources["Water"] == 5, "Supply defaults altered old damage or payment.");
        });
        Test("reserve depletion and liability survive serialization", delegate
        {
            InventoryDocument value = Example();
            CarrierComplement carrier = value.carriers[0];
            carrier.supplySchema = 1;
            carrier.resupplyCapacity = 50;
            carrier.resupplyRemaining = 19;
            carrier.resupplyDebtResources["Water"] = 7.5;
            CarrierInventory.ImportJson(Json(value));
            InventoryDocument restored = JsonConvert.DeserializeObject<InventoryDocument>(CarrierInventory.ExportJson());
            Assert(restored.carriers[0].resupplyRemaining == 19 && restored.carriers[0].resupplyDebtResources["Water"] == 7.5,
                "Round trip reset supply reserves or restocking bill.");
        });
        Test("negative or over-capacity supply reserves cannot replace valid inventory", delegate
        {
            foreach (int remaining in new[] { -1, 51 })
            {
                InventoryDocument value = Example();
                value.carriers[0].supplySchema = 1;
                value.carriers[0].resupplyCapacity = 50;
                value.carriers[0].resupplyRemaining = remaining;
                RejectWithoutCommit(Json(value));
            }
        });
        Console.WriteLine(passed + " inventory tests passed.");
        return 0;
    }
}
