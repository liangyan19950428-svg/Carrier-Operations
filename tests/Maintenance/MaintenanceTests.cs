using System;
using System.Collections.Generic;
using System.Linq;
using PavonisInteractive.TerraInvicta;
using CarrierOperations.Runtime.Inventory;
using CarrierOperations.Runtime.Maintenance;

public static class MaintenanceTests
{
    private static int passed;
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }
    private static void Reject(Action action)
    {
        try { action(); }
        catch (Exception) { return; }
        throw new Exception("Expected rejection.");
    }
    private static void Test(string name, Action action)
    {
        action(); passed++; Console.WriteLine("PASS " + name);
    }
    private static StoredAircraft Aircraft(string id, double hours, double damage, bool rebuild)
    {
        return new StoredAircraft {
            aircraftId = id, damage = damage, repairHours = hours * damage, requiresRebuild = rebuild,
            installed = new SavedAircraftDesign {
                designId = "design-" + id, nativeDesignId = "native-" + id, revision = 1, tier = 1,
                constructionHours = hours, payload = "{\"schemaVersion\":1}", wetMassTons = 10,
                resources = new Dictionary<string, double> { { "Water", 10 }, { "Metals", 4 } }
            }
        };
    }
    private static CarrierComplement Carrier()
    {
        return new CarrierComplement {
            shipId = "42", factionId = "2", carrierDesignId = "carrier-1",
            hangars = new List<HangarComplement> {
                new HangarComplement { slot = 0, mateSlot = 1, tier = 1,
                    aircraft = new List<StoredAircraft> {
                        Aircraft("A", 100, 0.5, false), Aircraft("B", 30, 1, true), Aircraft("C", 40, 0, false)
                    }
                }
            }
        };
    }
    private static AircraftServiceJob Job()
    {
        return new AircraftServiceJob {
            jobId = "job-1", shipId = "42", factionId = "2", habId = "90", lastProcessedDay = 20260101,
            aircraftIds = new List<string> { "A", "B" }
        };
    }
    private static StoredAircraft Get(CarrierComplement carrier, string id)
    {
        return carrier.hangars.SelectMany(x => x.aircraft).First(x => x.aircraftId == id);
    }
    private static TIShipHullTemplate Hull(string id, int utilitySlots)
    {
        TIShipHullTemplate hull = new TIShipHullTemplate();
        typeof(TIDataTemplate).GetProperty("dataName").SetValue(hull, id, null);
        hull.shipModuleSlots.Clear();
        for (int i = 0; i < utilitySlots; i++)
            hull.shipModuleSlots.Add(new TIShipHullTemplate.ShipModuleSlot {
                moduleSlotType = ShipModuleSlotType.Utility, x = i, y = 0
            });
        // Weapon slots must not increase stored aviation supplies.
        hull.shipModuleSlots.Add(new TIShipHullTemplate.ShipModuleSlot {
            moduleSlotType = ShipModuleSlotType.NoseHardPoint, x = 20, y = 0
        });
        return hull;
    }
    private static CarrierComplement SpentWave(int capacity, int count)
    {
        CarrierComplement carrier = Carrier();
        carrier.hangars[0].aircraft.Clear();
        CarrierSupply.InitializeOnce(carrier, capacity);
        for (int i = 0; i < count; i++)
        {
            StoredAircraft aircraft = Aircraft("plane-" + i.ToString("D2"), 72, 0, false);
            aircraft.supplySchema = CarrierSupply.Schema;
            aircraft.ammunitionFraction = 0;
            aircraft.propellantFraction = 0.5;
            aircraft.supplyHours = 7.2;
            aircraft.supplyResources["Water"] = 1;
            carrier.hangars[0].aircraft.Add(aircraft);
        }
        return carrier;
    }
    public static int Main()
    {
        Test("six aviation hull reserves follow maximum load rather than fitted hangars", delegate
        {
            string[] ids = { "CO_LightCarrier", "CO_FleetCarrier", "CO_Supercarrier",
                "CO_LightAviationWarship", "CO_AviationBattleship", "CO_AviationCapitalShip" };
            int[] utilities = { 6, 8, 10, 5, 7, 8 };
            int[] expected = { 24, 32, 40, 10, 14, 16 };
            for (int i = 0; i < ids.Length; i++)
                Check(CarrierSupply.Capacity(Hull(ids[i], utilities[i])) == expected[i], "Wrong reserve for " + ids[i]);
            Check(CarrierSupply.Capacity(null) == 0 && CarrierSupply.Capacity(Hull("Battleship", 6)) == 0,
                "A non-aviation hull acquired supplies.");
        });
        Test("pure carrier refuels a complete maximum wave while battlecarrier refuels only half", delegate
        {
            CarrierComplement pure = SpentWave(CarrierSupply.Capacity(Hull("CO_LightCarrier", 6)), 24);
            CarrierComplement mixed = SpentWave(CarrierSupply.Capacity(Hull("CO_LightAviationWarship", 5)), 20);
            Check(CarrierSupply.ResupplySurvivors(pure, pure.hangars[0].aircraft) == 24 &&
                pure.hangars[0].aircraft.All(a => a.Ready) && pure.resupplyRemaining == 0,
                "Pure carrier did not refill its full wave.");
            Check(CarrierSupply.ResupplySurvivors(mixed, mixed.hangars[0].aircraft) == 10 &&
                mixed.hangars[0].aircraft.Count(a => a.Ready) == 10 && mixed.resupplyRemaining == 0,
                "Battlecarrier did not stop after half a wave.");
            Check(pure.resupplyDebtResources["Water"] == 24 && mixed.resupplyDebtResources["Water"] == 10,
                "Stored supplies were spent without recording their actual replacement cost.");
        });
        Test("small complement can use the unchanged hull reserve across repeated waves", delegate
        {
            CarrierComplement carrier = SpentWave(CarrierSupply.Capacity(Hull("CO_LightCarrier", 6)), 4);
            for (int wave = 0; wave < 6; wave++)
            {
                foreach (StoredAircraft aircraft in carrier.hangars[0].aircraft)
                {
                    aircraft.ammunitionFraction = 0;
                    aircraft.supplyHours = 7.2;
                    aircraft.supplyResources["Water"] = 1;
                }
                Check(CarrierSupply.ResupplySurvivors(carrier, carrier.hangars[0].aircraft) == 4,
                    "Small complement could not use its full hull reserve.");
            }
            Check(carrier.resupplyRemaining == 0 && carrier.resupplyDebtResources["Water"] == 24,
                "Repeat waves reset or multiplied stored supplies.");
            CarrierSupply.InitializeOnce(carrier, 24);
            Check(carrier.resupplyRemaining == 0, "Reinitialization refilled an exhausted reserve.");
        });
        Test("quote uses frozen proportional resource prices and work", delegate
        {
            CarrierComplement carrier = Carrier();
            ServiceWorkQuote quote = ServiceWork.Quote(carrier);
            Check(quote.AircraftIds.SequenceEqual(new[] { "A", "B" }) && quote.Hours == 80,
                "Ready aircraft included or work misquoted.");
            Check(quote.Resources["Water"] == 15 && quote.Resources["Metals"] == 6, "Wrong proportional material cost.");
            Check(Get(carrier, "B").requiresRebuild && Get(carrier, "A").repairHours == 50, "Quote mutated inventory.");
        });
        Test("quote token detects changed damage and installed design", delegate
        {
            CarrierComplement carrier = Carrier();
            string first = ServiceWork.Quote(carrier).Fingerprint;
            Get(carrier, "A").repairHours = 25;
            Get(carrier, "A").damage = 0.25;
            Check(first != ServiceWork.Quote(carrier).Fingerprint, "Changed work reused quote.");
            first = ServiceWork.Quote(carrier).Fingerprint;
            Get(carrier, "A").installed.revision++;
            Check(first != ServiceWork.Quote(carrier).Fingerprint, "Changed revision reused quote.");
        });
        Test("one daily budget is shared serially across all aircraft", delegate
        {
            CarrierComplement carrier = Carrier();
            AircraftServiceJob job = Job();
            Check(!ServiceWork.AdvanceDay(carrier, job, 20260102, true), "Completed too early.");
            Check(Get(carrier, "A").repairHours == 26 && Get(carrier, "B").repairHours == 30,
                "Daily work budget was multiplied by number of aircraft.");
            Check(Math.Abs(Get(carrier, "A").damage - 0.26) < 1e-12, "Damage no longer matches remaining work.");
        });
        Test("two facilities service different aircraft in parallel", delegate
        {
            CarrierComplement carrier = Carrier();
            AircraftServiceJob job = Job();
            ServiceWork.AdvanceDay(carrier, job, 20260102, 48);
            Check(Get(carrier, "A").repairHours == 26 && Get(carrier, "B").repairHours == 6,
                "Parallel budget did not reach the second aircraft or exceeded the per-aircraft cap.");
        });
        Test("many facilities cannot multiply work on one aircraft", delegate
        {
            CarrierComplement carrier = Carrier();
            AircraftServiceJob job = Job();
            job.aircraftIds = new List<string> { "A" };
            ServiceWork.AdvanceDay(carrier, job, 20260102, 240);
            Check(Get(carrier, "A").repairHours == 26, "One aircraft used more than 24 hours in one day.");
        });
        Test("one station is max-min fair across competing carriers", delegate
        {
            Dictionary<string, double> result = ServiceWork.FairShares(new Dictionary<string, double> {
                { "short", 4 }, { "largeA", 96 }, { "largeB", 48 }
            }, 48);
            Check(result["short"] == 4 && result["largeA"] == 22 && result["largeB"] == 22 && result.Values.Sum() == 48,
                "Capacity duplicated per carrier or unused short-job capacity was lost.");
        });
        Test("paused and zero-demand carriers receive no work", delegate
        {
            Dictionary<string, double> result = ServiceWork.FairShares(new Dictionary<string, double> {
                { "paused", 0 }, { "active", 12 }
            }, 240);
            Check(result["paused"] == 0 && result["active"] == 12 && result.Values.Sum() == 12,
                "Idle capacity fabricated repair debt or advanced a paused carrier.");
            Check(ServiceWork.FairShares(new Dictionary<string, double> { { "one", 24 } }, 0)["one"] == 0,
                "Inactive yards supplied work.");
        });
        Test("partial-day completion frees budget but not an aircraft daily cap", delegate
        {
            CarrierComplement carrier = Carrier();
            Get(carrier, "A").repairHours = 4;
            Get(carrier, "A").damage = 0.04;
            ServiceWork.AdvanceDay(carrier, Job(), 20260102, 30);
            Check(Get(carrier, "A").Ready && Get(carrier, "B").repairHours == 6,
                "Freed four-hour job did not transfer work or second aircraft exceeded its cap.");
        });
        Test("estimate follows discrete daily and per-aircraft limits", delegate
        {
            CarrierComplement carrier = Carrier();
            Check(ServiceWork.EstimateDays(ServiceWork.Targets(carrier, Job()), 48) == 3,
                "Estimated completion ignored the longest aircraft job.");
            Check(ServiceWork.EstimateDays(ServiceWork.Targets(carrier, Job()), 24) == 4,
                "Single-workstation estimate differs from serial behavior.");
        });
        Test("old paid job retains its day gate with new parallel budget", delegate
        {
            CarrierComplement carrier = Carrier();
            AircraftServiceJob job = Job();
            job.paidResources.Add("Water", 15);
            ServiceWork.AdvanceDay(carrier, job, 20260101, 96);
            Check(ServiceWork.Quote(carrier).Hours == 80 && job.paidResources["Water"] == 15,
                "Upgrade credited start-day work or changed already-paid materials.");
            ServiceWork.AdvanceDay(carrier, job, 20260102, 48);
            ServiceWork.AdvanceDay(carrier, job, 20260102, 48);
            Check(ServiceWork.Quote(carrier).Hours == 32, "Same-day callback repeated the new station budget.");
        });
        Test("same day duplicate and earlier date cannot apply work twice", delegate
        {
            CarrierComplement carrier = Carrier();
            AircraftServiceJob job = Job();
            ServiceWork.AdvanceDay(carrier, job, 20260102, true);
            ServiceWork.AdvanceDay(carrier, job, 20260102, true);
            ServiceWork.AdvanceDay(carrier, job, 20251231, true);
            Check(Get(carrier, "A").repairHours == 26 && job.lastProcessedDay == 20260102,
                "Repeated or reversed daily callback consumed work.");
        });
        Test("paid start day gives no instant free daily work", delegate
        {
            CarrierComplement carrier = Carrier();
            ServiceWork.AdvanceDay(carrier, Job(), 20260101, true);
            Check(ServiceWork.Quote(carrier).Hours == 80, "Start day advanced work.");
        });
        Test("paused days accrue no catch-up work on return", delegate
        {
            CarrierComplement carrier = Carrier();
            AircraftServiceJob job = Job();
            ServiceWork.AdvanceDay(carrier, job, 20260110, false);
            Check(job.lastProcessedDay == 20260110 && ServiceWork.Quote(carrier).Hours == 80, "Paused day altered debt.");
            ServiceWork.AdvanceDay(carrier, job, 20260111, true);
            Check(ServiceWork.Quote(carrier).Hours == 56, "Time away was credited on returning.");
        });
        Test("overflow hours move to next aircraft, rebuild clears only at completion", delegate
        {
            CarrierComplement carrier = Carrier();
            AircraftServiceJob job = Job();
            ServiceWork.AdvanceDay(carrier, job, 20260102, true);
            ServiceWork.AdvanceDay(carrier, job, 20260103, true);
            ServiceWork.AdvanceDay(carrier, job, 20260104, true);
            Check(Get(carrier, "A").repairHours == 0 && Get(carrier, "B").repairHours == 8 &&
                Get(carrier, "B").requiresRebuild, "Serial overflow or rebuild state is wrong.");
            Check(ServiceWork.AdvanceDay(carrier, job, 20260105, true), "Final work did not finish.");
            Check(Get(carrier, "B").Ready && Get(carrier, "B").installed.revision == 1, "Finish changed design or retained rebuild debt.");
        });
        Test("completed aircraft retain the exact installed snapshot reference", delegate
        {
            CarrierComplement carrier = Carrier();
            SavedAircraftDesign installed = Get(carrier, "A").installed;
            AircraftServiceJob job = Job();
            ServiceWork.AdvanceDay(carrier, job, 20260102, true);
            ServiceWork.AdvanceDay(carrier, job, 20260103, true);
            ServiceWork.AdvanceDay(carrier, job, 20260104, true);
            Check(Object.ReferenceEquals(installed, Get(carrier, "A").installed), "Maintenance silently refitted aircraft.");
        });
        Test("paid completion refills propellant only after work is finished", delegate
        {
            CarrierComplement carrier = Carrier();
            Get(carrier, "A").propellantFraction = 0.1;
            AircraftServiceJob job = Job();
            ServiceWork.AdvanceDay(carrier, job, 20260102, true);
            Check(Get(carrier, "A").propellantFraction == 0.1, "Unfinished service refilled fuel.");
            ServiceWork.AdvanceDay(carrier, job, 20260103, true);
            ServiceWork.AdvanceDay(carrier, job, 20260104, true);
            Check(Get(carrier, "A").propellantFraction == 1, "Completed service did not refill fuel.");
        });
        Test("deployed and pending-refit aircraft are rejected before work", delegate
        {
            CarrierComplement carrier = Carrier();
            Get(carrier, "A").deployedBattleId = "60";
            Reject(delegate { ServiceWork.Quote(carrier); });
            Get(carrier, "A").deployedBattleId = null;
            Get(carrier, "A").pending = Aircraft("X", 100, 0, false).installed;
            Get(carrier, "A").refitHours = 4;
            Reject(delegate { ServiceWork.Quote(carrier); });
        });
        Test("wrong owner and duplicate targets reject without advancing day", delegate
        {
            CarrierComplement carrier = Carrier();
            AircraftServiceJob job = Job();
            job.factionId = "3";
            Reject(delegate { ServiceWork.AdvanceDay(carrier, job, 20260102, true); });
            job.factionId = "2";
            job.aircraftIds.Add("A");
            Reject(delegate { ServiceWork.AdvanceDay(carrier, job, 20260102, true); });
            Check(job.lastProcessedDay == 20260101 && Get(carrier, "A").repairHours == 50, "Rejected job partially advanced.");
        });
        Test("malformed repair debt is rejected without a free repair", delegate
        {
            CarrierComplement carrier = Carrier();
            Get(carrier, "A").repairHours = 0;
            Reject(delegate { ServiceWork.Quote(carrier); });
        });
        Test("partial debit and pruned history roll back exactly on exception", delegate
        {
            Dictionary<string, float> resources = new Dictionary<string, float> { { "Water", 100 }, { "Metals", 50 }, { "Other", 9 } };
            Dictionary<string, List<int>> history = new Dictionary<string, List<int>> { { "service", new List<int> { 1, 2 } } };
            Reject(delegate
            {
                CompensatedPayment.Run(resources, new[] { "Water", "Metals" }, history, "service", delegate
                {
                    resources["Water"] -= 15;
                    history["service"].RemoveAt(0);
                    history["service"].Add(3);
                    throw new InvalidOperationException("Native listener failed before second resource.");
                });
            });
            Check(resources["Water"] == 100 && resources["Metals"] == 50 && resources["Other"] == 9,
                "Rollback over-refunded or lost funds.");
            Check(history["service"].SequenceEqual(new[] { 1, 2 }), "History truncation was not restored.");
        });
        Test("new balance and history keys disappear again after failed charge", delegate
        {
            Dictionary<string, float> resources = new Dictionary<string, float>();
            Dictionary<string, List<int>> history = new Dictionary<string, List<int>>();
            Reject(delegate
            {
                CompensatedPayment.Run(resources, new[] { "Water" }, history, "service", delegate
                {
                    resources["Water"] = 0;
                    history["service"] = new List<int> { 3 };
                    throw new InvalidOperationException("Native resource event failed.");
                });
            });
            Check(resources.Count == 0 && history.Count == 0, "Rollback retained newly created native keys.");
        });
        Test("successful charge is retained once", delegate
        {
            Dictionary<string, float> resources = new Dictionary<string, float> { { "Water", 100 } };
            Dictionary<string, List<int>> history = new Dictionary<string, List<int>>();
            CompensatedPayment.Run(resources, new[] { "Water" }, history, "service", delegate
            {
                resources["Water"] -= 15;
                history["service"] = new List<int> { 3 };
            });
            Check(resources["Water"] == 85 && history["service"].Count == 1, "Successful debit was undone.");
        });
        Test("forecast releases capacity after competing carrier completes", delegate
        {
            var work = new Dictionary<string, List<double>> {
                { "A", Enumerable.Repeat(24.0, 10).ToList() }, { "B", new List<double> { 24 } } };
            var done = ServiceWork.ForecastDays(work, new Dictionary<string, int> { { "A", 1 }, { "B", 1 } }, 48);
            Check(done["A"] == 6 && done["B"] == 1, "Forecast kept initial share after competitor completed.");
            Check(work["A"].All(x => x == 24) && work["B"][0] == 24, "Forecast changed input work.");
        });
        Test("forecast does not advance newly paid work today", delegate
        {
            var done = ServiceWork.ForecastDays(new Dictionary<string, List<double>> {
                { "old", new List<double> { 24 } }, { "new", new List<double> { 24 } } },
                new Dictionary<string, int> { { "old", 0 }, { "new", 1 } }, 24);
            Check(done["old"] == 0 && done["new"] == 1, "Daily gate lost.");
        });
        Test("forecast respects per-aircraft cap with many workstations", delegate
        {
            var done = ServiceWork.ForecastDays(new Dictionary<string, List<double>> { { "A", new List<double> { 100 } } },
                new Dictionary<string, int> { { "A", 1 } }, 480);
            Check(done["A"] == 5, "Forecast assigned multiple workstations to one aircraft.");
        });
        Test("forecast returns no date for stopped station", delegate
        {
            var done = ServiceWork.ForecastDays(new Dictionary<string, List<double>> { { "A", new List<double> { 100 } } },
                new Dictionary<string, int> { { "A", 1 } }, 0);
            Check(done.Count == 0, "Paused station got a finish date.");
        });
        Test("forecast rejects invalid work", delegate
        {
            Reject(delegate { ServiceWork.ForecastDays(new Dictionary<string, List<double>> { { "A", new List<double> { Double.NaN } } },
                new Dictionary<string, int> { { "A", 1 } }, 24); });
        });
        Test("finite supply initialization is once-only and preserves repair debt", delegate
        {
            CarrierComplement carrier = Carrier();
            CarrierSupply.InitializeOnce(carrier, 50);
            carrier.resupplyRemaining = 17;
            carrier.resupplyDebtResources["Water"] = 3;
            CarrierSupply.InitializeOnce(carrier, 50);
            Check(carrier.resupplyCapacity == 50 && carrier.resupplyRemaining == 17 &&
                carrier.resupplyDebtResources["Water"] == 3, "Reload replenished an initialized reserve.");
            Check(Get(carrier, "A").damage == 0.5 && Get(carrier, "A").repairHours == 50 &&
                Get(carrier, "B").requiresRebuild, "Migration healed legacy aircraft.");
        });
        Test("limited reserve gives healthy survivors priority and does not repeat charges", delegate
        {
            CarrierComplement carrier = Carrier();
            CarrierSupply.InitializeOnce(carrier, 1);
            foreach (string id in new[] { "A", "C" })
            {
                StoredAircraft aircraft = Get(carrier, id);
                aircraft.supplySchema = CarrierSupply.Schema;
                aircraft.supplyHours = 2;
                aircraft.propellantFraction = 0.5;
                aircraft.ammunitionFraction = 0.25;
                aircraft.supplyResources["Water"] = 2;
            }
            Check(CarrierSupply.ResupplySurvivors(carrier, carrier.hangars[0].aircraft) == 1,
                "Reserve was not used exactly once.");
            Check(Get(carrier, "C").Ready && Get(carrier, "A").supplyHours == 2 &&
                carrier.resupplyRemaining == 0 && carrier.resupplyDebtResources["Water"] == 2,
                "Damaged survivor consumed the healthy survivor's last cycle.");
            Check(CarrierSupply.ResupplySurvivors(carrier, carrier.hangars[0].aircraft) == 0 &&
                carrier.resupplyDebtResources["Water"] == 2, "Repeated settlement duplicated supply.");
        });
        Test("fuel and ammunition replenishment cannot repair or refit aircraft", delegate
        {
            StoredAircraft aircraft = Aircraft("damaged", 100, 0.5, false);
            aircraft.supplySchema = CarrierSupply.Schema;
            aircraft.supplyHours = 8;
            aircraft.propellantFraction = 0.1;
            aircraft.ammunitionFraction = 0;
            aircraft.supplyResources["Metals"] = 4;
            SavedAircraftDesign design = aircraft.installed;
            CarrierSupply.RefillAircraft(aircraft);
            Check(aircraft.propellantFraction == 1 && aircraft.ammunitionFraction == 1 &&
                aircraft.supplyHours == 0 && aircraft.supplyResources.Count == 0, "Supply debt was not cleared.");
            Check(aircraft.damage == 0.5 && aircraft.repairHours == 50 && !aircraft.Ready &&
                Object.ReferenceEquals(design, aircraft.installed), "Replenishment repaired or replaced the aircraft.");
        });
        Test("reserve-only work has a bill without a phantom aircraft repair", delegate
        {
            CarrierComplement carrier = Carrier();
            carrier.hangars[0].aircraft = new List<StoredAircraft> { Get(carrier, "C") };
            CarrierSupply.InitializeOnce(carrier, 35);
            carrier.resupplyRemaining = 33;
            carrier.resupplyDebtResources["Water"] = 4.5;
            ServiceWorkQuote quote = ServiceWork.Quote(carrier);
            Check(quote.HasWork && quote.AircraftIds.Count == 0 && quote.Hours == 0 &&
                quote.ReserveSorties == 2 && quote.Resources["Water"] == 4.5, "Reserve-only quote disappeared or fabricated repairs.");
            CarrierSupply.RestockPaid(carrier);
            Check(carrier.resupplyRemaining == 35 && carrier.resupplyDebtResources.Count == 0 &&
                !ServiceWork.Quote(carrier).HasWork, "Paid restock retained a repeat bill.");
        });
        Test("yard repair and supply share each aircraft daily workstation allowance", delegate
        {
            CarrierComplement carrier = Carrier();
            StoredAircraft aircraft = Get(carrier, "A");
            aircraft.repairHours = 10;
            aircraft.damage = 0.1;
            aircraft.supplySchema = CarrierSupply.Schema;
            aircraft.supplyHours = 20;
            aircraft.propellantFraction = 0.25;
            aircraft.ammunitionFraction = 0;
            AircraftServiceJob job = Job();
            job.aircraftIds = new List<string> { "A" };
            Check(!ServiceWork.AdvanceDay(carrier, job, 20260102, 240) &&
                aircraft.repairHours == 0 && aircraft.damage == 0 && aircraft.supplyHours == 6 && !aircraft.Ready,
                "Repair and rearming each consumed a separate daily allowance.");
            Check(ServiceWork.AdvanceDay(carrier, job, 20260103, 24) && aircraft.Ready &&
                aircraft.propellantFraction == 1 && aircraft.ammunitionFraction == 1,
                "Completed paid service did not restore readiness.");
        });
        Test("airport delivery frees one aircraft while the remaining paid queue continues", delegate
        {
            CarrierComplement carrier = Carrier(); carrier.stationModuleId = carrier.shipId;
            carrier.hangars[0].aircraft = new List<StoredAircraft> { Aircraft("A", 24, 1, true), Aircraft("B", 96, 1, true) };
            AircraftServiceJob job = Job();
            Check(ServiceWork.EstimateNextDelivery(ServiceWork.Targets(carrier, job), 40, 40) == 1, "First delivery forecast wrong.");
            Check(ServiceWork.EstimateDays(ServiceWork.Targets(carrier, job), 40, 40) == 3, "Final delivery forecast wrong.");
            Check(!ServiceWork.AdvanceDay(carrier, job, 20260102, 40, 40), "Order completed too early.");
            Check(Get(carrier, "A").Ready && job.aircraftIds.SequenceEqual(new[] { "B" }) && Get(carrier, "B").repairHours == 80,
                "Delivered aircraft stayed in paid queue, or shared budget was duplicated.");
            Get(carrier, "A").deployedBattleId = "500";
            Check(!ServiceWork.AdvanceDay(carrier, job, 20260103, 40, 40) && Get(carrier, "B").repairHours == 40,
                "A launched completed aircraft blocked production of B.");
            Check(ServiceWork.AdvanceDay(carrier, job, 20260104, 40, 40) && job.aircraftIds.Count == 0 && Get(carrier, "B").Ready,
                "Last delivery did not finish its queue.");
            Check(Get(carrier, "A").deployedBattleId == "500", "Production mutated the deployed aircraft.");
        });
        Test("higher airport rate still limits one aircraft to one workstation", delegate
        {
            CarrierComplement carrier = Carrier(); carrier.stationModuleId = carrier.shipId;
            carrier.hangars[0].aircraft = new List<StoredAircraft> { Aircraft("A", 200, 1, true), Aircraft("B", 200, 1, true) };
            AircraftServiceJob job = Job();
            Check(!ServiceWork.AdvanceDay(carrier, job, 20260102, 80, 40), "Finished too early.");
            Check(Get(carrier, "A").repairHours == 160 && Get(carrier, "B").repairHours == 160,
                "Two workstations were incorrectly applied to the same airframe.");
        });
        Console.WriteLine(passed + " tests passed.");
        return 0;
    }
}
