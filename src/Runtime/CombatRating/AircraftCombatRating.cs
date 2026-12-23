using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using CarrierOperations.Core;
using CarrierOperations.Runtime.Deployment;
using CarrierOperations.Runtime.Inventory;
using CarrierOperations.Runtime.Persistence;
using CarrierOperations.Runtime.Stations;
using HarmonyLib;
using PavonisInteractive.TerraInvicta;
using UnityEngine;

namespace CarrierOperations.Runtime.CombatRating
{
    public sealed class AircraftRatingSummary
    {
        public float BaseValue, AviationValue;
        public int ReadyCount, RatedCount;
        public float TotalValue { get { return BaseValue + AviationValue; } }
    }

    // A read-only projection of paid inventory. Native caches always retain bare
    // platforms; the contribution is evaluated from current operational state.
    // No aircraft game states, inventory transactions or persistent rating cache.
    public static class AircraftCombatRating
    {
        private sealed class Candidate
        {
            internal string HostId, Key;
            internal bool Station;
            internal float Value;
        }
        private sealed class ResolvedDesign
        {
            internal TIFactionState Faction;
            internal string Payload;
            internal TISpaceShipTemplate Design;
        }
        private sealed class DesignValue
        {
            internal int Frame = -1;
            internal long Revision, Epoch;
            internal string Signature;
            internal float Value;
        }
        private static readonly ConditionalWeakTable<TISpaceShipTemplate, DesignValue> DesignValues =
            new ConditionalWeakTable<TISpaceShipTemplate, DesignValue>();
        private sealed class Scope : IDisposable
        {
            private bool live = true;
            private readonly bool templatesOnly;
            internal Scope(bool onlyTemplates)
            { templatesOnly = onlyTemplates; if (templatesOnly) templateDepth++; else rawDepth++; }
            public void Dispose()
            {
                if (!live) return;
                live = false;
                if (templatesOnly) templateDepth--; else rawDepth--;
            }
        }
        [ThreadStatic] private static int rawDepth;
        [ThreadStatic] private static int templateDepth;
        private static readonly HashSet<string> reported = new HashSet<string>(StringComparer.Ordinal);
        private static readonly Dictionary<string, ResolvedDesign> resolvedDesigns = new Dictionary<string, ResolvedDesign>(StringComparer.Ordinal);
        private static int resolvedFrame = -1;

        public static IDisposable Suppress() { return new Scope(false); }
        internal static IDisposable SuppressTemplate() { return new Scope(true); }
        internal static bool Enabled { get { return Main.Active && CarrierSaveIntegration.IsCampaignReady && rawDepth == 0; } }
        internal static bool TemplateEnabled { get { return Enabled && templateDepth == 0; } }
        internal static void ValidateApi()
        {
            FieldInfo rating = AccessTools.Field(typeof(CombatFleetController), "CombatRating");
            if (rating == null || rating.FieldType != typeof(float)) throw new MissingMemberException("Native tactical fleet rating field changed.");
        }
        private static float FiniteValue(float value)
        { return Single.IsNaN(value) || Single.IsInfinity(value) || value < 0f ? 0f : value; }
        private static void Report(string where, Exception error)
        { if (reported.Add(where + ":" + error.Message)) Main.Log("[Aircraft rating] " + where + ": " + error); }

        // The coefficient is deliberately 1.0: same native scale as a deployed
        // aircraft. Balancing the native nuclear/aircraft estimator is separate.
        public static float AircraftValue(TISpaceShipTemplate design)
        {
            if (design == null || AircraftIdentity.Tier(design.hullTemplate) == 0) return 0f;
            DesignValue cached = DesignValues.GetValue(design, delegate(TISpaceShipTemplate ignored) { return new DesignValue(); });
            string signature = Designer.DesignerEvaluationCache.Signature(design);
            if (cached.Frame != Time.frameCount || cached.Revision != CarrierInventory.Revision ||
                cached.Epoch != Designer.DesignerEvaluationCache.Epoch || cached.Signature != signature)
            {
                using (UI.AviationPerformance.Measure("designer.aircraft-rating"))
                using (Suppress()) cached.Value = !design.ValidTemplate ? 0f : FiniteValue(design.TemplateSpaceCombatValue());
                cached.Frame = Time.frameCount; cached.Revision = CarrierInventory.Revision;
                cached.Epoch = Designer.DesignerEvaluationCache.Epoch; cached.Signature = signature;
            }
            return cached.Value;
        }
        private static float InstalledValue(SavedAircraftDesign saved, TIFactionState faction)
        {
            try
            {
                if (saved == null || faction == null) return 0f;
                // Resolve one immutable design per frame. AircraftValue shares its
                // base blueprint score in that frame; readiness, power, damage,
                // stock and the battle-wide limit are always evaluated live.
                if (resolvedFrame != Time.frameCount) { resolvedDesigns.Clear(); resolvedFrame = Time.frameCount; }
                string key = faction.ID + "/" + saved.nativeDesignId;
                ResolvedDesign entry;
                if (!resolvedDesigns.TryGetValue(key, out entry) || entry.Faction != faction ||
                    entry.Payload != saved.payload || entry.Design.refitIteration != saved.revision ||
                    !faction.shipDesigns.Contains(entry.Design))
                {
                    entry = new ResolvedDesign { Faction = faction, Payload = saved.payload,
                        Design = CarrierInventory.ResolveAircraft(saved, faction) };
                    resolvedDesigns[key] = entry;
                }
                return AircraftValue(entry.Design);
            }
            catch (Exception error) { Report(saved == null ? "missing design" : saved.nativeDesignId, error); return 0f; }
        }
        private static List<Candidate> Ranked(IEnumerable<Candidate> candidates)
        {
            return candidates.OrderByDescending(item => item.Value).ThenBy(item => item.Key, StringComparer.Ordinal)
                .Take(Main.Settings.AircraftCombatLimit).ToList();
        }
        private static AircraftRatingSummary Summary(float bare, List<Candidate> candidates, string selectedHost)
        {
            List<Candidate> counted = Ranked(candidates);
            return new AircraftRatingSummary {
                BaseValue = FiniteValue(bare),
                AviationValue = FiniteValue(counted.Where(c => selectedHost == null || c.HostId == selectedHost).Sum(c => c.Value)),
                ReadyCount = candidates.Count(c => selectedHost == null || c.HostId == selectedHost),
                RatedCount = counted.Count(c => selectedHost == null || c.HostId == selectedHost)
            };
        }
        private static CarrierPlatformRef Host(TISpaceShipState ship, TIHabModuleState station)
        { return new CarrierPlatformRef { Carrier = ship, StationModule = station }; }

        private static void Collect(CarrierPlatformRef host, List<Candidate> result)
        {
            if (!host.Valid || host.PlatformDestroyed || (host.Carrier != null && host.Carrier.isDummy)) return;
            IList<CarrierLaunchBatch> pending;
            if (CarrierDeployment.TryGetPendingCombatRatings(host, out pending))
            {
                // Locked combat with no selected aircraft is deliberately zero;
                // reservation makes StoredAircraft.Ready false, so use the plan.
                foreach (CarrierLaunchBatch batch in pending)
                {
                    float value = AircraftValue(batch.Design);
                    for (int i = 0; i < batch.Count; i++) result.Add(new Candidate {
                        HostId = host.HostId, Station = host.StationModule != null, Value = value,
                        Key = host.HostId + "/" + batch.HangarSlot + "/pending/" + i
                    });
                }
                return;
            }
            if (host.StationModule == null && CarrierInventory.HasServiceJob(host.HostId)) return;
            CarrierComplement owner = CarrierInventory.PeekComplement(host.HostId);
            if (owner == null || owner.factionId != host.Faction.ID.ToString()) return;
            if (host.StationModule != null)
            { if (!StationHangars.Matches(host.StationModule, owner)) return; }
            else if (!String.IsNullOrEmpty(owner.stationModuleId) || owner.carrierDesignId != host.Carrier.template.dataName) return;
            foreach (HangarComplement bay in owner.hangars)
            {
                if (host.StationModule != null ? !StationHangars.Operational(host.StationModule, bay) :
                    !InventoryDeploymentBackend.Operational(host.Carrier, bay)) continue;
                // Mirror the actual offer rule if a legacy/mixed bay contains
                // multiple revisions: only the offered first ready design flies.
                StoredAircraft first = bay.aircraft.FirstOrDefault(plane => plane.Ready && !plane.launched);
                if (first == null) continue;
                float value = InstalledValue(first.installed, host.Faction);
                foreach (StoredAircraft plane in bay.aircraft.Where(plane => plane.Ready && !plane.launched &&
                    plane.installed.nativeDesignId == first.installed.nativeDesignId))
                    result.Add(new Candidate { HostId = host.HostId, Station = host.StationModule != null,
                        Value = value, Key = host.HostId + "/" + bay.slot + "/" + plane.aircraftId });
            }
        }
        private static List<Candidate> FleetCandidates(TISpaceFleetState fleet, bool battleSupport = false)
        {
            List<Candidate> result = new List<Candidate>();
            if (fleet == null || fleet.ships == null) return result;
            foreach (TISpaceShipState ship in fleet.ships.Where(ship => ship != null && !ship.isDummy)) Collect(Host(ship, null), result);
            if (battleSupport && fleet.inCombat && fleet.combatState != null)
                foreach (TIHabModuleState module in StationHangars.BattleModules(fleet.combatState).Where(m => m.ref_faction == fleet.faction))
                    Collect(Host(null, module), result);
            return result;
        }
        private static List<Candidate> HabCandidates(TIHabState hab)
        {
            List<Candidate> result = new List<Candidate>();
            foreach (TIHabModuleState station in StationHangars.Modules(hab)) Collect(Host(null, station), result);
            return result;
        }
        private static List<Candidate> ShipCandidates(TISpaceShipState ship)
        {
            if (ship.fleet != null && ship.fleet.ships.Contains(ship)) return FleetCandidates(ship.fleet);
            List<Candidate> result = new List<Candidate>(); Collect(Host(ship, null), result); return result;
        }

        public static AircraftRatingSummary ForShip(TISpaceShipState ship)
        {
            if (ship == null) return new AircraftRatingSummary();
            float bare; using (Suppress()) bare = ship.SpaceCombatValue();
            if (!Enabled || ship.isDummy) return new AircraftRatingSummary { BaseValue = FiniteValue(bare) };
            return Summary(bare, ShipCandidates(ship), ship.ID.ToString());
        }
        public static AircraftRatingSummary ForFleet(TISpaceFleetState fleet)
        {
            if (fleet == null) return new AircraftRatingSummary();
            float bare; using (Suppress()) bare = fleet.SpaceCombatValue();
            return Summary(bare, Enabled ? FleetCandidates(fleet, true) : new List<Candidate>(), null);
        }
        public static AircraftRatingSummary ForHab(TIHabState hab)
        {
            if (hab == null) return new AircraftRatingSummary();
            float bare; using (Suppress()) bare = hab.SpaceCombatValue();
            return Summary(bare, Enabled ? HabCandidates(hab) : new List<Candidate>(), null);
        }
        public static AircraftRatingSummary ForDesign(TISpaceShipTemplate design)
        {
            if (design == null) return new AircraftRatingSummary();
            float bare; using (Suppress()) bare = design.TemplateSpaceCombatValue();
            List<Candidate> planes = new List<Candidate>();
            CarrierBlueprint blueprint = Enabled ? CarrierEconomics.Quote(design) : null;
            if (blueprint != null && design.designingFaction != null)
                foreach (HangarBlueprint bay in blueprint.hangars)
                {
                    float value = InstalledValue(bay.aircraft, design.designingFaction);
                    for (int i = 0; i < HangarState.Capacity; i++) planes.Add(new Candidate {
                        Value = value, HostId = design.dataName, Key = design.dataName + "/" + bay.slot + "/" + i });
                }
            return Summary(bare, planes, null);
        }

        internal static float ShipAddition(TISpaceShipState ship)
        {
            if (!Enabled || ship == null || ship.isDummy || CarrierInventory.PeekComplement(ship.ID.ToString()) == null) return 0f;
            try { return Summary(0f, ShipCandidates(ship), ship.ID.ToString()).AviationValue; }
            catch (Exception error) { Report("ship " + ship.ID, error); return 0f; }
        }
        internal static float FleetAddition(TISpaceFleetState fleet)
        {
            if (!Enabled || fleet == null) return 0f;
            try { return Summary(0f, FleetCandidates(fleet, true), null).AviationValue; }
            catch (Exception error) { Report("fleet " + fleet.ID, error); return 0f; }
        }
        internal static float HabAddition(TIHabState hab)
        {
            if (!Enabled || hab == null) return 0f;
            try { return Summary(0f, HabCandidates(hab), null).AviationValue; }
            catch (Exception error) { Report("hab " + hab.ID, error); return 0f; }
        }
        internal static float DesignAddition(TISpaceShipTemplate design)
        {
            if (!TemplateEnabled || !CarrierInventory.HasHangars(design)) return 0f;
            try { return ForDesign(design).AviationValue; }
            catch (Exception error) { Report("design " + design.dataName, error); return 0f; }
        }
        internal static void AggregateStation(TIHabState hab, TIFactionState enemy, ref float result)
        {
            if (!Enabled || hab == null) return;
            try
            {
                List<TISpaceFleetState> defenders = TIFactionState.GetDefenders(hab).Distinct().ToList();
                List<Candidate> planes = new List<Candidate>();
                foreach (TIHabModuleState module in AirportSortieScope.InRangeModules(hab.ref_orbit, hab.faction))
                    Collect(Host(null, module), planes);
                foreach (TISpaceFleetState fleet in defenders) planes.AddRange(FleetCandidates(fleet));
                if (planes.Count == 0) return;
                // One shared wave limit across the station and all its defenders.
                List<Candidate> counted = Ranked(planes);
                float fixedValue, fleetValue;
                using (Suppress()) { fixedValue = hab.SpaceCombatValue(); fleetValue = defenders.Sum(f => f.SpaceCombatValue()); }
                fleetValue += counted.Sum(c => c.Value);
                if (enemy != null) fleetValue *= enemy.GetPerceivedEnemyFleetStrengthFactor(hab.faction);
                float largest = Mathf.Max(fixedValue, fleetValue);
                result = largest <= 0f ? 0f : FiniteValue(largest * Mathf.Pow((fixedValue + fleetValue) / largest, 0.25f));
            }
            catch (Exception error) { Report("station defenders " + hab.ID, error); }
        }
        internal static void PerceivedFleetDefense(TIFactionState viewer, TISpaceAssetState target, bool allDefenders, ref float result)
        {
            if (!Enabled || viewer == null || target == null || target.ref_fleet == null || target.ref_fleet.inTransfer ||
                target.ref_orbit == null || (allDefenders && target.ref_fleet.dockedAtStation &&
                target.ref_faction.permanentAlly(target.ref_hab.ref_faction))) return;
            try
            {
                List<TISpaceFleetState> fleets = allDefenders ? TIFactionState.GetDefenders(target).Distinct().ToList() :
                    new List<TISpaceFleetState> { target.ref_fleet };
                List<Candidate> planes = new List<Candidate>();
                foreach (TISpaceFleetState fleet in fleets) planes.AddRange(FleetCandidates(fleet));
                foreach (TIHabModuleState module in AirportSortieScope.InRangeModules(target.ref_orbit, target.faction))
                    Collect(Host(null, module), planes);
                float bare;
                using (Suppress()) bare = fleets.Sum(f => viewer.GetPerceivedEnemyFleetStrengthFactor(f.faction) * f.SpaceCombatValue());
                // Evaluate support once for the target engagement. Do not attach
                // airport strength permanently to every friendly orbiting fleet.
                result = FiniteValue(bare + Ranked(planes.GroupBy(c => c.Key).Select(g => g.First())).Sum(c => c.Value) *
                    viewer.GetPerceivedEnemyFleetStrengthFactor(target.faction));
            }
            catch (Exception error) { Report("airport defense " + target.ID, error); }
        }

        internal static void AddTacticalPending(CombatFleetController fleet)
        {
            if (!Enabled || fleet == null) return;
            float extra = FleetAddition(fleet.fleetState);
            if (extra > 0f) fleet.CombatRating = FiniteValue(fleet.CombatRating + extra);
        }
    }

    [HarmonyPatch(typeof(TISpaceShipTemplate), "TemplateSpaceCombatValue")]
    internal static class CarrierDesignCombatRating
    {
        private static void Postfix(TISpaceShipTemplate __instance, ref float __result)
        { __result += AircraftCombatRating.DesignAddition(__instance); }
    }
    [HarmonyPatch(typeof(TISpaceShipState), "SpaceCombatValue")]
    internal static class CarrierEntityCombatRating
    {
        [HarmonyPriority(Priority.First)]
        private static void Prefix(out IDisposable __state) { __state = AircraftCombatRating.SuppressTemplate(); }
        private static void Postfix(TISpaceShipState __instance, ref float __result)
        { __result += AircraftCombatRating.ShipAddition(__instance); }
        [HarmonyPriority(Priority.Last)]
        private static Exception Finalizer(IDisposable __state, Exception __exception)
        { if (__state != null) __state.Dispose(); return __exception; }
    }
    [HarmonyPatch(typeof(TISpaceFleetState), "SpaceCombatValue")]
    internal static class CarrierFleetCombatRating
    {
        [HarmonyPriority(Priority.First)]
        private static void Prefix(out IDisposable __state) { __state = AircraftCombatRating.Suppress(); }
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(TISpaceFleetState __instance, ref float __result, ref IDisposable __state)
        { __state.Dispose(); __state = null; __result += AircraftCombatRating.FleetAddition(__instance); }
        private static Exception Finalizer(IDisposable __state, Exception __exception)
        { if (__state != null) __state.Dispose(); return __exception; }
    }
    [HarmonyPatch(typeof(TIHabState), "SpaceCombatValue")]
    internal static class OrbitalAirbaseCombatRating
    {
        private static void Postfix(TIHabState __instance, ref float __result)
        { __result += AircraftCombatRating.HabAddition(__instance); }
    }
    [HarmonyPatch(typeof(TIHabState), "PerceivedAggregateDefensiveScore_Station")]
    internal static class OrbitalAirbaseDefensiveRating
    {
        [HarmonyPriority(Priority.First)]
        private static void Prefix(out IDisposable __state) { __state = AircraftCombatRating.Suppress(); }
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(TIHabState __instance, TIFactionState enemyFaction, ref float __result, ref IDisposable __state)
        { __state.Dispose(); __state = null; AircraftCombatRating.AggregateStation(__instance, enemyFaction, ref __result); }
        private static Exception Finalizer(IDisposable __state, Exception __exception)
        { if (__state != null) __state.Dispose(); return __exception; }
    }
    [HarmonyPatch(typeof(CombatFleetController), "UpdateCombatRating")]
    internal static class PendingAircraftTacticalRating
    {
        [HarmonyPriority(Priority.First)]
        private static void Prefix(out IDisposable __state) { __state = AircraftCombatRating.Suppress(); }
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(CombatFleetController __instance, ref IDisposable __state)
        { __state.Dispose(); __state = null; AircraftCombatRating.AddTacticalPending(__instance); }
        private static Exception Finalizer(IDisposable __state, Exception __exception)
        { if (__state != null) __state.Dispose(); return __exception; }
    }
    [HarmonyPatch(typeof(TIFactionState), "GetPerceivedEnemyFleetStrength")]
    internal static class AirportSupportedFleetThreat
    {
        private static void Postfix(TIFactionState __instance, TISpaceFleetState enemyFleet, ref float __result)
        { AircraftCombatRating.PerceivedFleetDefense(__instance, enemyFleet, false, ref __result); }
    }
    [HarmonyPatch(typeof(TIFactionState), "GetPerceivedEnemySpaceAssetStrength_AndItsDefenders")]
    internal static class AirportSupportedDefenderThreat
    {
        private static void Postfix(TIFactionState __instance, TISpaceAssetState spaceAsset, ref float __result)
        { AircraftCombatRating.PerceivedFleetDefense(__instance, spaceAsset, true, ref __result); }
    }

    // Keep native initial caches free of strategic potential; the locked selected
    // wave is recorded exactly once by CarrierDeployment after pursuit succeeds.
    [HarmonyPatch]
    internal static class BareNativeCombatSnapshot
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(TISpaceCombatState), "InitializeCombat");
            yield return AccessTools.Method(typeof(TISpaceCombatState), "CacheCombatValues");
        }
        [HarmonyPriority(Priority.First)]
        private static void Prefix(out IDisposable __state) { __state = AircraftCombatRating.Suppress(); }
        [HarmonyPriority(Priority.Last)]
        private static Exception Finalizer(IDisposable __state, Exception __exception)
        { if (__state != null) __state.Dispose(); return __exception; }
    }
}
