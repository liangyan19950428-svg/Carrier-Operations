using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CarrierOperations.Runtime.Designer;
using CarrierOperations.Runtime.Inventory;
using CarrierOperations.Runtime.Maintenance;
using CarrierOperations.Runtime.Persistence;
using CarrierOperations.Runtime.Stations;
using FullSerializer;
using HarmonyLib;
using Newtonsoft.Json;
using PavonisInteractive.TerraInvicta;

namespace CarrierOperations.Runtime.Testing
{
    // Only the separately generated, explicitly tagged test copy enters this path.
    // Native APIs calculate fresh design caches, charge queues and create ships.
    // Ordinary saves never receive this marker or any test assets.
    internal static class FreshTestSetup
    {
        internal const string Property = "CarrierOperationsFreshTest";
        internal const string TestId = "CO_TEST_FRESH_0120";
        internal const string SourceHash = "f140871d7abf108d8168d8b3da36e2a23ad7b0782940c83ce77b7c9829cc1d9b";
        internal sealed class Request
        {
            public int schema = 0;
            public string testId = null;
            public string sourceSha256 = null;
            public int factionId = 0;
            public int stationId = 0;
            public List<string> techsToGrant = new List<string>();
            public List<AiFixture> aiFactions = new List<AiFixture>();
        }
        internal sealed class AiFixture
        {
            public int factionId = 0, habId = 0, powerSlot = 0, airportSlot = 0;
            public string factionName = null;
            public List<string> projects = new List<string>();
            public Dictionary<string, float> resourceFloors = new Dictionary<string, float>();
        }
        private static Request request;
        private static bool attempted;
        private static readonly int[] PowerSlots = { 106501, 106500, 106499 };
        private static readonly int[] YardSlots = { 106498, 106496, 106495, 106494, 106493, 106486 };
        private const int EmptyProductionAirport = 106512;
        private static readonly HashSet<int> GroundHabs = new HashSet<int> { 9895, 9951, 125902, 125767 };
        // One airport in each native hab; existing buildings are preserved.
        private sealed class Facility
        {
            internal int Hab, Slot;
            internal string Template;
            internal Facility(int hab, int slot, string template) { Hab=hab; Slot=slot; Template=template; }
        }
        private static readonly Facility[] AirportFacilities = {
            new Facility(106475, 106485, "CO_OrbitalAirbaseT3"),
            new Facility(106475, 106484, "MediaCenter"),
            new Facility(106502, 106513, "HeavyFusionReactorFarm"),
            new Facility(106502, 106512, "CO_OrbitalAirbaseT1"),
            new Facility(106313, 106324, "HeavyFusionReactorFarm"),
            new Facility(106313, 106323, "CO_OrbitalAirbaseT2"),
            new Facility(106313, 106331, "CommunicationsHub"),
            new Facility(9895, 9913, "HeavyFusionReactorFarm"),
            new Facility(9895, 9914, "CO_SurfaceAirbaseT3"),
            new Facility(9951, 9969, "HeavyFusionReactorFarm"),
            new Facility(9951, 9970, "CO_SurfaceAirbaseT1"),
            new Facility(125902, 125910, "HeavyFusionReactorFarm"),
            new Facility(125902, 125911, "CO_SurfaceAirbaseT3"),
            new Facility(125767, 125775, "HeavyFusionReactorFarm"),
            new Facility(125767, 125776, "CO_SurfaceAirbaseT2"),
            new Facility(130950, 130958, "HeavyFusionReactorFarm"),
            new Facility(130950, 130959, "CO_OrbitalAirbaseT2")
        };
        private static readonly string[] Hulls = { "CO_LightCarrier", "CO_LightAviationWarship",
            "CO_FleetCarrier", "CO_AviationBattleship", "CO_Supercarrier", "CO_AviationCapitalShip" };
        private static readonly string[] Names = { "Argus", "Hermes", "Ark Royal", "Furious", "Audacious", "Glorious" };
        private static readonly string[] ComparisonHulls = { "Battleship", "Dreadnought", "Titan" };
        private static readonly string[] ComparisonNames = { "Vanguard", "Dreadnought", "Leviathan" };
        private static readonly HashSet<string> AllowedTechs = new HashSet<string>(StringComparer.Ordinal) {
            "ZPinchTechniques", "Accelerando", "AntimatterMassProduction", "AntimatterPropulsion",
            "DeuteriumDeuteriumFusion", "DeuteriumHelium3Fusion", "AneutronicFusion", "TerawattFusionReactors" };
        private static readonly int[][] Hangars = { new int[] {1,1}, new int[] {1}, new int[] {2,3},
            new int[] {3}, new int[] {1,2,3,4}, new int[] {4} };

        internal static void Clear() { request = null; attempted = false; }

        internal static void Capture(string json)
        {
            using (JsonTextReader reader = new JsonTextReader(new StringReader(json)))
            {
                if (!reader.Read() || reader.TokenType != JsonToken.StartObject) return;
                while (reader.Read())
                {
                    if (reader.TokenType == JsonToken.EndObject && reader.Depth == 0) break;
                    if (reader.TokenType != JsonToken.PropertyName || reader.Depth != 1) continue;
                    string key = (string)reader.Value;
                    if (!reader.Read()) break;
                    if (key != Property) { reader.Skip(); continue; }
                    if (request != null) throw new InvalidDataException("Duplicate fresh test marker.");
                    request = JsonSerializer.CreateDefault().Deserialize<Request>(reader);
                    Require(request != null && request.schema == 2 && request.testId == TestId &&
                        request.sourceSha256 == SourceHash && request.factionId == 4712 && request.stationId == 106475,
                        "Unknown fresh test marker; no setup was performed.");
                    Require(request.techsToGrant != null && request.techsToGrant.Count <= AllowedTechs.Count &&
                        request.techsToGrant.Distinct().Count() == request.techsToGrant.Count &&
                        request.techsToGrant.All(t => AllowedTechs.Contains(t)), "Unknown fresh test technology request.");
                    Require(request.aiFactions != null && request.aiFactions.Count == 2 &&
                        request.aiFactions.Select(a => a.factionId).OrderBy(i => i).SequenceEqual(new[] { 4715, 4717 }) &&
                        request.aiFactions.All(a => a.projects != null && a.projects.Count <= 100 &&
                            a.projects.Distinct().Count() == a.projects.Count && a.resourceFloors != null &&
                            a.resourceFloors.Count <= 7 && a.resourceFloors.All(p => new[] {
                                "Money", "Water", "Volatiles", "Metals", "NobleMetals", "Fissiles", "Exotics"
                            }.Contains(p.Key) && p.Value >= 0 && p.Value <= 20000)), "Unknown fresh AI fixture request.");
                }
            }
        }

        internal static void PreservePending(Type type, fsData result)
        {
            if (type != typeof(SaveStructure) || request == null || !Main.Active) return;
            Require(result != null && result.IsDictionary && !result.AsDictionary.ContainsKey(Property), "Test marker save collision.");
            result.AsDictionary.Add(Property, fsJsonParser.Parse(JsonConvert.SerializeObject(request)));
        }

        internal static void Run()
        {
            if (request == null || attempted || !Main.Active || !CarrierSaveIntegration.IsCampaignReady) return;
            attempted = true;
            try
            {
                TIFactionState faction = new GameStateID(request.factionId).GetState<TIFactionState>();
                TIHabState hab = new GameStateID(request.stationId).GetState<TIHabState>();
                Require(faction != null && faction.templateName == "DestroyCouncil" && faction.isActivePlayer &&
                    hab != null && hab.faction == faction && !hab.inCombat && !hab.IsBase && hab.tier == 3,
                    "Fresh test baseline ownership/station check failed.");
                // Four fixed, newly generated native seed designs are a second guard.
                for (int tier = 1; tier <= 4; tier++)
                {
                    string id = TestId + "_FighterT" + tier;
                    TISpaceShipTemplate aircraft = faction.shipDesigns.SingleOrDefault(d => d.dataName == id);
                    Require(aircraft != null && aircraft.hullName == "CO_FighterT" + tier && aircraft.refitIteration == 1 &&
                        AircraftDesignLibrary.CanPublish(faction, aircraft), "Invalid fresh aircraft seed " + id);
                }
                foreach (string techName in request.techsToGrant)
                {
                    TITechTemplate tech = TemplateManager.Find<TITechTemplate>(techName);
                    Require(tech != null, "Missing fresh test technology " + techName);
                    if (TIGlobalResearchState.TechFinished(tech)) continue;
                    try { GameStateManager.GlobalResearch().GrantTech(techName, false, false); }
                    catch (Exception)
                    {
                        // Native GrantTech updates completion before applying its effects.
                        // Never allow a half-applied grant to be persisted and retried.
                        CarrierSaveIntegration.Session.Block("Fresh test native technology grant failed; reload the original fresh test copy.");
                        throw;
                    }
                }
                // Preflight every destination before any native state mutation.
                foreach (int id in PowerSlots) CheckModule(id, hab, "HeavyFusionReactorFarm");
                foreach (int id in YardSlots) CheckModule(id, hab, "Spaceworks");
                foreach (Facility facility in AirportFacilities)
                {
                    TIHabState destination = new GameStateID(facility.Hab).GetState<TIHabState>();
                    Require(destination != null && destination.faction == faction && !destination.inCombat && destination.tier == 3 &&
                        destination.IsBase == GroundHabs.Contains(facility.Hab), "Fresh test airport ownership/location mismatch.");
                    CheckModule(facility.Slot, destination, facility.Template);
                    Require(!destination.PresentModules().Any(m => m.ID != new GameStateID(facility.Slot) &&
                        m.moduleTemplate != null && m.moduleTemplate.dataName.StartsWith("CO_") && m.moduleTemplate.dataName.Contains("Airbase") &&
                        facility.Template.Contains("Airbase")), "Fresh test destination already contains another airport.");
                }
                foreach (AiFixture ai in request.aiFactions) CheckAi(ai, faction, false);
                List<TISpaceShipTemplate> drafts = new List<TISpaceShipTemplate>();
                for (int i = 0; i < Hulls.Length; i++)
                {
                    string id = TestId + "_Carrier" + (i+1);
                    TISpaceShipTemplate design = faction.shipDesigns.SingleOrDefault(d => d.dataName == id);
                    if (design == null) design = BuildCarrier(faction, i, id);
                    Require(design.hullName == Hulls[i] && design.ValidTemplate, "Invalid fresh carrier " + id);
                    CarrierBlueprint quote = CarrierInventory.QuoteBlueprint(design, faction);
                    CarrierInventory.Validate(new InventoryDocument { schemaVersion = 1,
                        blueprints = new List<CarrierBlueprint> { quote } });
                    drafts.Add(design);
                }
                List<TISpaceShipTemplate> comparisons = new List<TISpaceShipTemplate>();
                for (int i = 0; i < ComparisonHulls.Length; i++)
                {
                    string id = TestId + "_Compare_" + ComparisonHulls[i];
                    TISpaceShipTemplate design = faction.shipDesigns.SingleOrDefault(d => d.dataName == id);
                    if (design == null) design = BuildComparison(faction, i, id);
                    Require(design.hullName == ComparisonHulls[i] && design.ValidTemplate,
                        "Invalid fresh comparison blueprint " + id);
                    comparisons.Add(design);
                }
                // Test facilities are granted in existing empty slots via native completion.
                // Existing structures, queues, combat flags and ownership are untouched.
                foreach (int id in PowerSlots) CompleteModule(id, "HeavyFusionReactorFarm");
                foreach (int id in YardSlots) CompleteModule(id, "Spaceworks");
                foreach (Facility facility in AirportFacilities) CompleteModule(facility.Slot, facility.Template);
                foreach (TISpaceShipTemplate comparison in comparisons)
                    if (!faction.shipDesigns.Contains(comparison)) faction.SaveShipDesign(comparison);
                for (int i = 0; i < drafts.Count; i++)
                {
                    TISpaceShipTemplate design = drafts[i];
                    if (!faction.shipDesigns.Contains(design)) faction.SaveShipDesign(design);
                    Require(faction.shipDesigns.Contains(design) && CarrierInventory.Blueprint(design.dataName) != null,
                        "Native publication did not freeze the fresh carrier.");
                    // Retry after a partial setup cannot duplicate an existing ship/queue.
                    if (GameStateManager.IterateByClass<TISpaceShipState>().Any(s => s.template != null && s.template.dataName == design.dataName)) continue;
                    TIHabModuleState yard = new GameStateID(YardSlots[i]).GetState<TIHabModuleState>();
                    List<ShipConstructionQueueItem> queue = faction.nShipyardQueues[yard];
                    Require(queue.All(q => q.shipDesign.dataName == design.dataName) && queue.Count <= 1,
                        "Unexpected queue at dedicated fresh test shipyard.");
                    if (queue.Count == 0)
                    {
                        faction.AddShipToShipyardQueue(yard, design, false);
                        Require(queue.Count == 1, "Native queue creation failed.");
                    }
                    ShipConstructionQueueItem item = queue[0];
                    if (!item.costPaid) faction.AttemptInitiateShipConstruction(yard);
                    Require(item.costPaid && !item.isRefit, "Native test ship construction was not paid.");
                    item.daysToCompletion = Math.Min(item.daysToCompletion, 0.5f);
                }
                foreach (Facility facility in AirportFacilities.Where(f => StationHangars.Tier(f.Template) > 0 && f.Slot != EmptyProductionAirport))
                    StockAirport(facility);
                PublishRefitStandards(faction, drafts[0]);
                foreach (AiFixture ai in request.aiFactions) SetupAi(ai, faction);
                Main.Log("[Fresh test 0.12.0] Complete: 6 paid carrier queues at Rainier (0.5 test day); partial airports preserve transfer berths; equipped Osprey revision 1 and a legal different-reactor revision 2; Argus armor/refit, added-hangar and changed-hangar upgrade blueprints; 2 AI factions have researched starter aviation, resources and empty native airports for autonomous procurement. Marker consumed; gameplay verification is still required.");
                request = null; // Native next save omits the marker permanently.
            }
            catch (Exception error)
            {
                // Pending marker is preserved on save; retry checks unique design/queue
                // identities and never pays an already-paid construction a second time.
                Main.Log("[Fresh test 0.12.0] Setup incomplete; pending marker retained: " + error);
            }
        }

        private static void StockAirport(Facility facility)
        {
            Require(request != null && request.testId == TestId && request.sourceSha256 == SourceHash &&
                facility.Slot != EmptyProductionAirport, "Airport stock injection requires the explicit fresh test marker.");
            TIHabModuleState module = new GameStateID(facility.Slot).GetState<TIHabModuleState>();
            Require(module != null && module.hab.ID == new GameStateID(facility.Hab) && module.active &&
                module.ref_faction.ID == new GameStateID(request.factionId), "Fresh test airport is not operational.");
            string id = module.ID.ToString();
            int targetCount = facility.Slot == 106485 ? 24 : facility.Slot == 106323 ? 8 : StationHangars.Capacity(module);
            CarrierComplement previous = CarrierInventory.Complement(id);
            if (StationHangars.Matches(module, previous) && previous.hangars.Sum(h => h.aircraft.Count(a => a.Ready)) >= targetCount) return;
            // Native pricing creates and charges the real production job. A retry
            // resumes an already paid job instead of charging it again.
            if (!CarrierInventory.HasServiceJob(id))
                StationHangars.Start(module, StationHangars.Quote(module, StationHangars.Tier(module) + 1, targetCount));
            CarrierInventory.Transaction(delegate(InventoryDocument candidate)
            {
                CarrierComplement owner = candidate.carriers.Single(c => c.shipId == id && c.stationModuleId == id);
                AircraftServiceJob job = candidate.serviceJobs.Single(j => j.shipId == id);
                Require(StationHangars.Matches(module, owner) && job.factionId == request.factionId.ToString() &&
                    job.habId == facility.Hab.ToString() && job.paidResources.Count > 0,
                    "Fresh test cannot finish an unpaid or mismatched airport job.");
                double hours = ServiceWork.RemainingHours(owner, job);
                Require(hours > 0 && !Double.IsNaN(hours) && !Double.IsInfinity(hours), "Invalid fresh airport production work.");
                int day = CarrierService.Today();
                // Only this marked fixture skips waiting. Use the normal work
                // settlement so delivered planes, fuel, ammunition and job state
                // are identical to a paid job that has finished over game time.
                job.lastProcessedDay = 0;
                Require(ServiceWork.AdvanceDay(owner, job, day, hours + 1, hours + 1), "Fresh airport work did not finish.");
                candidate.serviceJobs.Remove(job);
                Require(owner.hangars.Sum(h => h.aircraft.Count(a => a.Ready)) == targetCount,
                    "Fresh airport complement did not reach requested readiness.");
            });
            Main.Log("[Fresh test 0.12.0] Paid and completed airport aircraft: hab=" + facility.Hab +
                ", module=" + facility.Slot + ", ready=" + targetCount + "/" + StationHangars.Capacity(module));
        }

        private static void PublishRefitStandards(TIFactionState faction, TISpaceShipTemplate argus)
        {
            string id = TestId + "_FighterT3_Refit";
            if (!faction.shipDesigns.Any(d => d.dataName == id))
            {
                TISpaceShipTemplate old = faction.shipDesigns.Single(d => d.dataName == TestId + "_FighterT3");
                TISpaceShipTemplate next = old.Clone(id, faction.templateName);
                next.SetDriveTemplate("CO_FighterPegasusDrivex1");
                next.SetPowerPlantTemplate("CO_FighterMoltenCoreFissionReactorIII");
                next.propellantTanks = old.propellantTanks + 1;
                next.TryAddArmorPoints(ShipModuleSlotType.NoseArmor, 1);
                next.refitIteration = 2;
                next.SetDisplayName("Osprey Refit");
                RefreshDesign(next);
                next.FinishDesigningShip();
                Require(AircraftDesignLibrary.CanPublish(faction, next) && !next.IsDuplicateOf(old) &&
                    next.driveTemplate.IsCompatible(next.powerPlantTemplate), "Fresh refit aircraft standard is invalid.");
                faction.SaveShipDesign(next);
                Require(AircraftDesignLibrary.Current(faction, 3) == next, "Fresh revised aircraft was not published.");
            }
            for (int mode = 0; mode < 3; mode++)
            {
                string targetId = TestId + "_ArgusRefit" + mode;
                if (faction.shipDesigns.Any(d => d.dataName == targetId)) continue;
                TISpaceShipTemplate next = argus.Clone(targetId, faction.templateName);
                next.TryAddArmorPoints(ShipModuleSlotType.NoseArmor, 2);
                if (mode == 1)
                {
                    int slot = next.hullTemplate.GetAllSlotsOfType(ShipModuleSlotType.Utility)
                        .Select(s => next.hullTemplate.slotIndex(s)).First(s => next.moduleTemplateEntries.All(e => e.slot != s));
                    next.moduleTemplateEntries.Add(new ModuleDataTemplateEntry(TemplateManager.Find<TIShipPartTemplate>("CO_HangarT1", allowChild: true), slot));
                }
                if (mode == 2)
                {
                    ModuleDataTemplateEntry old = next.moduleTemplateEntries.First(e => e.moduleName == "CO_HangarT1");
                    next.moduleTemplateEntries.Remove(old);
                    next.moduleTemplateEntries.Add(new ModuleDataTemplateEntry(TemplateManager.Find<TIShipPartTemplate>("CO_HangarT2", allowChild: true), old.slot));
                }
                next.SetDisplayName(new[] { "Argus Refit", "Argus Expanded", "Argus Upgrade" }[mode]);
                RefreshDesign(next);
                next.FinishDesigningShip();
                Require(Logistics.CarrierRefit.PartRules(next, argus), "Fresh carrier refit blueprint is invalid.");
                faction.SaveShipDesign(next);
                Require(CarrierInventory.Blueprint(targetId) != null, "Fresh carrier refit blueprint was not bound.");
            }
        }

        private static void RefreshDesign(TISpaceShipTemplate design)
        {
            // Clone copies native mobility caches. Direct equipment list edits
            // also bypass utility cache invalidation; finish only sets a flag.
            design.ReCacheUtilityModules();
            design.dryMass_tons(true);
            design.CacheTemplateValues();
        }

        private static TIFactionState CheckAi(AiFixture ai, TIFactionState player, bool requireTechs)
        {
            bool identity = ai.factionId == 4715 && ai.factionName == "AppeaseCouncil" && ai.habId == 58529 && ai.powerSlot == 58554 && ai.airportSlot == 58555 ||
                ai.factionId == 4717 && ai.factionName == "EscapeCouncil" && ai.habId == 18093 && ai.powerSlot == 18114 && ai.airportSlot == 18113;
            TIFactionState faction = new GameStateID(ai.factionId).GetState<TIFactionState>();
            TIHabState hab = new GameStateID(ai.habId).GetState<TIHabState>();
            Require(identity && faction != null && faction != player && !faction.IsAlienFaction && faction.player != null && faction.player.isAI &&
                faction.templateName == ai.factionName && hab != null && hab.faction == faction && hab.tier == 3 && !hab.IsBase && !hab.inCombat,
                "Fresh AI fixture ownership/location mismatch.");
            CheckModule(ai.powerSlot, hab, "HeavyFusionReactorFarm");
            CheckModule(ai.airportSlot, hab, "CO_OrbitalAirbaseT1");
            foreach (string name in ai.projects)
            {
                TIProjectTemplate project = TemplateManager.Find<TIProjectTemplate>(name);
                Require(project != null && !project.oneTimeGlobally && !project.repeatable && project.OrgGranted == null &&
                    project.FactionPrereqsSatisfied(faction) && player.finishedProjectNames.Contains(name) &&
                    !faction.currentProjectProgress.Any(p => p.projectTemplateName == name), "Invalid fresh AI research grant: " + name);
                if (requireTechs) Require(faction.finishedProjectNames.Contains(name), "Fresh AI research was not completed.");
            }
            return faction;
        }

        private static void SetupAi(AiFixture ai, TIFactionState player)
        {
            TIFactionState faction = CheckAi(ai, player, false);
            foreach (string name in ai.projects)
            {
                if (faction.finishedProjectNames.Contains(name)) continue;
                TIProjectTemplate project = TemplateManager.Find<TIProjectTemplate>(name);
                Require(project.TechPrereqsSatisfied(TIGlobalResearchState.FinishedTechs(), faction.completedProjects), "Fresh AI project prerequisites incomplete: " + name);
                faction.OnProjectComplete(project, -1, true, true);
            }
            CheckAi(ai, player, true);
            foreach (KeyValuePair<string, float> entry in ai.resourceFloors)
            {
                FactionResource resource = (FactionResource)Enum.Parse(typeof(FactionResource), entry.Key);
                float delta = entry.Value - faction.GetCurrentResourceAmount(resource);
                if (delta > 0) faction.AddToCurrentResource(delta, resource, false, "Fresh Aviation Test Fixture");
            }
            CompleteModule(ai.powerSlot, "HeavyFusionReactorFarm");
            CompleteModule(ai.airportSlot, "CO_OrbitalAirbaseT1");
            // AI selects its own legal designs and pays for production on its ordinary daily update.
            Require(StationHangars.Working(new GameStateID(ai.airportSlot).GetState<TIHabModuleState>()), "Fresh AI airport did not activate.");
            Main.Log("[Fresh test 0.12.0] AI procurement fixture prepared: " + faction.templateName + " / airport=" + ai.airportSlot);
        }

        private static void CheckModule(int id, TIHabState hab, string templateName)
        {
            TIHabModuleState module = new GameStateID(id).GetState<TIHabModuleState>();
            TIHabModuleTemplate template = TemplateManager.Find<TIHabModuleTemplate>(templateName);
            Require(module != null && module.hab == hab && template != null && module.IsModuleValidForSlot(template) &&
                (String.IsNullOrEmpty(module.templateName) || module.templateName == templateName),
                "Fresh test facility destination is occupied or incompatible: " + id);
        }
        private static void CompleteModule(int id, string templateName)
        {
            TIHabModuleState module = new GameStateID(id).GetState<TIHabModuleState>();
            if (String.IsNullOrEmpty(module.templateName)) module.SetCompletedModule(templateName);
            module.SetPowerStatus(true);
            Require(module.constructionCompleted && module.powered && !module.destroyed && !module.decommissioning,
                "Fresh test facility did not activate: " + id);
        }
        private static TISpaceShipTemplate BuildCarrier(TIFactionState faction, int index, string id)
        {
            TISpaceShipTemplate design = BuildFrame(faction, Hulls[index], id);
            List<string> utilities = new List<string> { "QuantumBattery", "LithiumHeatSink", "CO_AviationCommandBridge" };
            utilities.AddRange(Hangars[index].Select(t => "CO_HangarT" + t));
            Install(design, utilities, ShipModuleSlotType.Utility, design.moduleTemplateEntries);
            design.SetDisplayName(Names[index]);
            design.FinishDesigningShip();
            return design;
        }
        private static TISpaceShipTemplate BuildComparison(TIFactionState faction, int index, string id)
        {
            TISpaceShipTemplate design = BuildFrame(faction, ComparisonHulls[index], id);
            Install(design, new string[] { "QuantumBattery", "LithiumHeatSink" },
                ShipModuleSlotType.Utility, design.moduleTemplateEntries);
            design.SetDisplayName(ComparisonNames[index]);
            design.FinishDesigningShip();
            return design;
        }
        private static TISpaceShipTemplate BuildFrame(TIFactionState faction, string hull, string id)
        {
            TISpaceShipTemplate design = new TISpaceShipTemplate(id) { hullName = hull, factionName = faction.templateName };
            design.InitAtRunTime();
            design.role = ShipRole.SS_Interceptor;
            design.SetDriveTemplate("FirestarFissionLanternx6");
            design.SetPowerPlantTemplate("GasCoreFissionReactorVI");
            design.SetRadiatorTemplate("LithiumSpray");
            design.SetNoseArmorTemplate("AdamantaneArmor");
            design.SetLateralArmorTemplate("AdamantaneArmor");
            design.SetTailArmorTemplate("AdamantaneArmor");
            design.propellantTanks = 30;
            design.TryAddArmorPoints(ShipModuleSlotType.NoseArmor, 20);
            design.TryAddArmorPoints(ShipModuleSlotType.LateralArmor, 3);
            design.TryAddArmorPoints(ShipModuleSlotType.TailArmor, 3);
            // Small native point defense tests hardpoints without increasing offensive load.
            Install(design, new string[] { "PointDefensePhaserTurret" }, ShipModuleSlotType.HullHardPoint, design.hullWeaponTemplateEntries);
            return design;
        }
        private static void Install(TISpaceShipTemplate design, IEnumerable<string> names,
            ShipModuleSlotType type, List<ModuleDataTemplateEntry> target)
        {
            List<TIShipHullTemplate.ShipModuleSlot> slots = design.hullTemplate.GetAllSlotsOfType(type);
            int i = 0;
            foreach (string name in names)
            {
                Require(i < slots.Count, "Fresh test loadout exceeds hull capacity.");
                TIShipPartTemplate part = TemplateManager.Find<TIShipPartTemplate>(name, allowChild: true);
                int slot = design.hullTemplate.slotIndex(slots[i++]);
                Require(part != null && design.ValidAssignedSlotForLocation(part, slot), "Fresh test part mismatch: " + name);
                target.Add(new ModuleDataTemplateEntry(part, slot));
                if (part.ref_weapon != null) design.fireModeTemplateEntries.Add(new FireModeDataTemplateEntry(slot, part.ref_weapon.DefaultFireMode));
            }
        }
        private static void Require(bool ok, string message) { if (!ok) throw new InvalidDataException(message); }
    }

    [HarmonyPatch(typeof(GameStateManager), "ClearAllGameStates")]
    internal static class FreshTestReset { private static void Prefix() { FreshTestSetup.Clear(); } }
    [HarmonyPatch(typeof(StringSerializationAPI), "Deserialize")]
    internal static class FreshTestRead
    {
        private static void Prefix(Type type, string serializedState)
        {
            if (Main.Active && type == typeof(SaveStructure) && CarrierSaveIntegration.ReadingNativeSave)
                FreshTestSetup.Capture(serializedState);
        }
    }
    [HarmonyPatch(typeof(GameControl), "Initialize")]
    internal static class FreshTestInitialize
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(bool loadingSave) { if (loadingSave) FreshTestSetup.Run(); }
    }
    [HarmonyPatch(typeof(StringSerializationAPI), "Serialize")]
    internal static class FreshTestWritePending
    {
        private static void Postfix(Type type, fsData __result) { FreshTestSetup.PreservePending(type, __result); }
    }
}
