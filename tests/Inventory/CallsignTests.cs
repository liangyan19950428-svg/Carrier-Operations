using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CarrierOperations.Core;
using CarrierOperations.Runtime.Inventory;
using Newtonsoft.Json;

internal static class CallsignTests
{
    private static int passed;
    private static void Assert(bool value, string reason) { if (!value) throw new Exception(reason); }
    private static void Test(string name, Action test) { test(); passed++; Console.WriteLine("PASS " + name); }
    private static void Reject(Action test)
    { try { test(); } catch (Exception) { return; } throw new Exception("Expected invalid input rejection."); }

    private static CarrierComplement Carrier(string id, string faction, int groups)
    {
        CarrierComplement owner = new CarrierComplement { shipId = id, factionId = faction, carrierDesignId = "carrier-" + id };
        SavedAircraftDesign design = new SavedAircraftDesign { designId = "airframe", nativeDesignId = "airframe-v1",
            tier = 1, revision = 1, constructionHours = 18 * 24, payload = "{}" };
        for (int h = 0; h < groups; h++)
        {
            HangarComplement hangar = new HangarComplement { slot = h, mateSlot = -1, tier = 1 };
            for (int n = 1; n <= 4; n++) hangar.aircraft.Add(new StoredAircraft {
                aircraftId = id + "-" + h + "-" + n, installed = design });
            owner.hangars.Add(hangar);
        }
        return owner;
    }

    public static int Main(string[] args)
    {
        IList<string> native;
        using (StreamReader reader = new StreamReader(args[0])) native = SquadronCallsigns.ReadAirAnimals(reader);
        Test("native catalog includes 103 distinct aviation names", delegate {
            Assert(native.Count == 103 && native.Contains("Eagle") && native.Contains("Falcon"), "Native catalog mismatch.");
        });
        Test("CSV quotes, duplicate stems, region metadata and unrelated categories", delegate {
            IList<string> names = SquadronCallsigns.ReadAirAnimals(new StringReader(
                "AirAnimals,\"map,region\",Eagle\r\nAirAnimals,,eagle\nFighters,,Archer\n" +
                "AirAnimals,,\"Storm, Bird\"\nAirAnimals,,\"Quoted \"\"Bird\"\"\"\nAirAnimals,,<tag>\n"));
            Assert(names.Count == 3 && names[1] == "Storm, Bird" && names[2] == "Quoted \"Bird\"", "CSV values corrupted.");
            Reject(delegate { SquadronCallsigns.ReadAirAnimals(new StringReader("AirAnimals,,\"broken")); });
        });
        Test("100 hangars, pool overflow, and independent faction namespaces", delegate {
            InventoryDocument state = new InventoryDocument { schemaVersion = 1 };
            state.carriers.Add(Carrier("100", "10", 100));
            state.carriers.Add(Carrier("101", "11", 1));
            InventoryCallsigns.AssignNew(state, native);
            Assert(state.callsignReservations["10"].Count == 100 && state.callsignReservations["10"].Distinct().Count() == 100,
                "One hundred hangars did not receive unique names.");
            Assert(state.carriers[0].hangars[0].callsign == state.carriers[1].hangars[0].callsign,
                "Other faction unexpectedly consumed friendly names.");
            state.carriers.Add(Carrier("102", "10", 5));
            InventoryCallsigns.AssignNew(state, native);
            Assert(state.carriers[2].hangars[3].callsign == native[0] + " II", "Pool overflow suffix incorrect.");
            InventoryCallsigns.Validate(state);
        });
        Test("partial launch uses persistent airframe identity instead of selected index", delegate {
            InventoryDocument state = new InventoryDocument { schemaVersion = 1 };
            CarrierComplement owner = Carrier("100", "10", 1); state.carriers.Add(owner);
            InventoryCallsigns.AssignNew(state, new[] { "Eagle" });
            owner.hangars[0].aircraft[0].requiresRebuild = true;
            owner.hangars[0].aircraft[1].damage = 0.5;
            state.waves.Add(new InventoryWave { token = "sortie", combatId = "200", factionId = "10",
                flights = new List<InventoryFlight> {
                    new InventoryFlight { carrierId = "100", hangarSlot = 0, aircraftIndex = 0, aircraftId = "100-0-3" },
                    new InventoryFlight { carrierId = "100", hangarSlot = 0, aircraftIndex = 1, aircraftId = "100-0-4" }
                }});
            Assert(InventoryCallsigns.FlightName(state, "sortie", "100", 0, 0) == "Eagle-3", "Partial flight was renumbered.");
            Assert(InventoryCallsigns.FlightName(state, "sortie", "100", 0, 1) == "Eagle-4", "Second selected plane was renumbered.");
            Reject(delegate { InventoryCallsigns.FlightName(state, "sortie", "100", 0, 2); });
        });
        Test("save roundtrip, replacement and blueprint rename preserve callsigns", delegate {
            InventoryDocument state = new InventoryDocument { schemaVersion = 1 };
            state.carriers.Add(Carrier("100", "10", 1));
            InventoryCallsigns.AssignNew(state, new[] { "Eagle", "Falcon" });
            string before = JsonConvert.SerializeObject(state);
            InventoryDocument loaded = JsonConvert.DeserializeObject<InventoryDocument>(before);
            InventoryCallsigns.AssignNew(loaded, new[] { "Other", "Changed catalog" });
            Assert(before == JsonConvert.SerializeObject(loaded), "Loading/reviewing rerolled callsigns.");
            StoredAircraft plane = loaded.carriers[0].hangars[0].aircraft[1];
            plane.requiresRebuild = true; plane.requiresRebuild = false;
            plane.installed.designId = "renamed-design";
            Assert(plane.flightNumber == 2 && loaded.carriers[0].hangars[0].callsign == "Eagle", "Repair/design change altered identity.");
            InventoryCallsigns.Validate(loaded);
        });
        Test("destroyed platforms never release old callsigns", delegate {
            InventoryDocument state = new InventoryDocument { schemaVersion = 1 };
            state.carriers.Add(Carrier("100", "10", 1));
            InventoryCallsigns.AssignNew(state, new[] { "Eagle" });
            state.carriers.Clear(); state.carriers.Add(Carrier("101", "10", 1));
            InventoryCallsigns.AssignNew(state, new[] { "Eagle" });
            Assert(state.carriers[0].hangars[0].callsign == "Eagle II", "Destroyed platform name was reused.");
        });
        Test("vacant receiver fills number gap without renumbering survivors", delegate {
            InventoryDocument state = new InventoryDocument { schemaVersion = 1 };
            state.carriers.Add(Carrier("100", "10", 1));
            InventoryCallsigns.AssignNew(state, new[] { "Eagle" });
            HangarComplement bay = state.carriers[0].hangars[0];
            bay.aircraft.RemoveAt(1);
            Assert(InventoryCallsigns.FirstFreeNumber(bay) == 2, "Vacancy was confused with list position.");
            InventoryCallsigns.AssignNew(state, new[] { "Eagle" });
            Assert(bay.aircraft.Select(a => a.flightNumber).SequenceEqual(new[] { 1, 3, 4 }), "Remaining planes were renumbered.");
        });
        Test("invalid duplicate names/numbers fail validation", delegate {
            InventoryDocument state = new InventoryDocument { schemaVersion = 1 };
            state.carriers.Add(Carrier("100", "10", 2));
            InventoryCallsigns.AssignNew(state, new[] { "Eagle", "Falcon" });
            state.carriers[0].hangars[1].callsign = "Eagle";
            Reject(delegate { InventoryCallsigns.Validate(state); });
            state.carriers[0].hangars[1].callsign = "Falcon";
            state.carriers[0].hangars[0].aircraft[1].flightNumber = 1;
            Reject(delegate { InventoryCallsigns.Validate(state); });
        });
        Console.WriteLine("Passed " + passed + " callsign regression scenarios.");
        return 0;
    }
}
