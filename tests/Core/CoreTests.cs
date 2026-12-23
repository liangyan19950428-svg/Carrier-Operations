using System;
using System.Collections.Generic;
using CarrierOperations.Core;

internal static class CoreTests
{
    private static int passed;
    private static int failed;
    private static void Main()
    {
        Run("Immutable flight design and completed refit version isolation", VersionIsolation);
        Run("Faction catalog publishes one current standard and preserves old versions", DesignCatalog);
        Run("Atomic launch validation and one wave per faction", OneWave);
        Run("Exactly once settlement, including save/restore", ExactlyOnce);
        Run("Missing outcomes do not partially settle inventory", AtomicSettlement);
        Run("Destroyed carrier transfer respects faction, battle, tier and capacity", Rescue);
        Run("Combat losses create full reconstruction debt", LossReconstruction);
        Run("Physical repair and repeated refit debt are independent", RepairDebt);
        Run("Invalid restored work state is rejected", InvalidRestore);
        Run("Constant velocity closest approach", ClosestVelocity);
        Run("Constant observed acceleration closest approach", ClosestAcceleration);
        Run("Closest approach matches dense independent samples", ClosestCrossCheck);
        Run("Turn envelope is acceleration-dependent and delay-aware", TurnEnvelope);
        Run("Relative motion is invariant under common translation and boost", ReferenceFrame);
        Run("Approach starts on predicted entry, not arbitrary elapsed time", ApproachTrigger);
        Run("Full acceleration is rejected before the weapon release", Overspeed);
        Run("Actual release gate, timeout, ammo and manual control", FireGate);
        Run("Armored coast requires clearance from every visible enemy", CoastSafety);
        Run("Projectile threat interrupts armored coast without spending acceleration twice", DefensiveInterruption);
        Run("No fuel cannot request fictitious thrust", FuelExhaustion);
        Run("A forward picket replaces a distant target without equal-range order churn", ForwardTarget);
        Run("Low acceleration and real turn delay cause an early side escape", EarlyEscape);
        Run("Escaping does not cancel in-range native missile offense", EgressFireGate);
        Run("Remaining delta-v limits further acceleration", FuelTurnReserve);
        Console.WriteLine("RESULT: {0} passed; {1} failed.", passed, failed);
        Environment.ExitCode = failed == 0 ? 0 : 1;
    }
    private static void Run(string name, Action test)
    {
        try { test(); passed++; Console.WriteLine("PASS " + name); }
        catch (Exception exception) { failed++; Console.WriteLine("FAIL " + name + ": " + exception); }
    }
    private static void Assert(bool condition, string reason)
    {
        if (!condition) throw new Exception(reason);
    }
    private static void Near(double actual, double expected, double tolerance)
    {
        Assert(Math.Abs(actual - expected) <= tolerance,
            String.Format("Expected {0}, got {1}.", expected, actual));
    }
    private static void Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new Exception("Expected " + typeof(T).Name);
    }
    private static DesignSnapshot Design(int revision, int tier, double hours)
    {
        return new DesignSnapshot("standard-" + tier, revision, tier, "CarrierFighterT" + tier,
            hours, "{\"revision\":" + revision + ",\"weapons\":[\"torpedo\"]}");
    }
    private static CarrierState Carrier(string id, string faction, string battle, int tier, int count)
    {
        CarrierState carrier = new CarrierState(id, faction, battle);
        HangarState hangar = new HangarState("hangar", tier);
        for (int i = 0; i < count; i++) hangar.AddAircraft(new AircraftState(id + "-aircraft-" + i, Design(1, tier, 100)));
        carrier.AddHangar(hangar);
        return carrier;
    }
    private static LaunchRequest[] Request(CarrierState carrier, int count)
    {
        return new LaunchRequest[] { new LaunchRequest(carrier.CarrierId, "hangar", count) };
    }
    private static void VersionIsolation()
    {
        CarrierState carrier = Carrier("A", "human", "battle", 2, 2);
        AircraftState first = carrier.Hangars[0].Aircraft[0];
        AircraftState second = carrier.Hangars[0].Aircraft[1];
        second.QueueRefit(Design(2, 2, 200), 40);
        Assert(second.InstalledDesign.Revision == 1, "Blueprint save must not instantly refit.");
        BattleWaveController wave = new BattleWaveController("battle", "human");
        var flights = wave.LaunchWave(Request(carrier, 1), new CarrierState[] { carrier });
        second.AdvanceWork(40);
        Assert(second.InstalledDesign.Revision == 2, "Paid refit should install the new design.");
        Assert(flights[0].Design.Revision == 1 && first.InstalledDesign.Revision == 1, "In-flight version changed.");
        Throws<InvalidOperationException>(delegate { first.QueueRefit(Design(3, 2, 200), 10); });
        Assert(flights[0].Design.SerializedDesign.Contains("\"revision\":1"), "Snapshot payload changed.");
    }
    private static void OneWave()
    {
        CarrierState carrier = Carrier("A", "human", "battle", 1, 4);
        BattleWaveController wave = new BattleWaveController("battle", "human");
        Throws<InvalidOperationException>(delegate
        {
            wave.LaunchWave(new LaunchRequest[] {
                new LaunchRequest("A", "hangar", 1), new LaunchRequest("missing", "hangar", 1) },
                new CarrierState[] { carrier });
        });
        Assert(!wave.HasLaunched && carrier.Hangars[0].ReadyCount == 4, "Failed request consumed aircraft or wave.");
        wave.LaunchWave(Request(carrier, 2), new CarrierState[] { carrier });
        Assert(carrier.Hangars[0].ReadyCount == 2, "Partial wave must leave unselected aircraft aboard.");
        Throws<InvalidOperationException>(delegate { wave.LaunchWave(Request(carrier, 1), new CarrierState[] { carrier }); });
        Assert(carrier.Hangars[0].Aircraft.Count == 4, "Launching must preserve the inventory reservation.");
    }
    private static void DesignCatalog()
    {
        FactionDesignCatalog catalog = new FactionDesignCatalog("human");
        Assert(catalog.GetCurrent(1) == null, "An unresearched tier should have no design.");
        DesignSnapshot first = catalog.PublishNext(1, "FighterT1", 100, "first weapon layout");
        AircraftState installed = new AircraftState("old-plane", first);
        var before = catalog.GetHistory(1);
        DesignSnapshot second = catalog.PublishNext(1, "FighterT1", 120, "second weapon layout");
        Assert(catalog.GetCurrent(1) == second && second.Revision == 2, "Current version did not advance.");
        Assert(installed.InstalledDesign == first && first.SerializedDesign == "first weapon layout",
            "Publishing remotely changed installed aircraft.");
        Assert(catalog.GetRevision(1, 1) == first && catalog.GetHistory(1).Count == 2 && before.Count == 1,
            "Historical snapshots or a previously read history were mutated.");
        Throws<InvalidOperationException>(delegate { catalog.Publish(first); });
        Throws<InvalidOperationException>(delegate {
            catalog.Publish(new DesignSnapshot(first.DesignId, 4, 1, "FighterT1", 140, "skipped version"));
        });
        DesignSnapshot otherTier = catalog.PublishNext(2, "FighterT2", 300, "tier two");
        Assert(otherTier.Revision == 1 && catalog.GetCurrent(1) == second, "Tier publication was not independent.");
        FactionDesignCatalog otherFaction = new FactionDesignCatalog("other");
        Assert(otherFaction.PublishNext(1, "FighterT1", 100, "other").DesignId != first.DesignId,
            "Default identities should distinguish factions.");
    }
    private static void ExactlyOnce()
    {
        CarrierState carrier = Carrier("A", "human", "battle", 1, 1);
        BattleWaveController original = new BattleWaveController("battle", "human");
        string id = original.LaunchWave(Request(carrier, 1), new CarrierState[] { carrier })[0].AircraftId;
        BattleWaveController restored = BattleWaveController.Restore("battle", "human", true, false,
            new string[] { id }, new CarrierState[] { carrier });
        Throws<InvalidOperationException>(delegate { restored.LaunchWave(Request(carrier, 1), new CarrierState[] { carrier }); });
        restored.SettleBattle(new FlightOutcome[] { new FlightOutcome(id, true, 0.3) }, new CarrierState[] { carrier });
        Throws<InvalidOperationException>(delegate
        {
            restored.SettleBattle(new FlightOutcome[] { new FlightOutcome(id, true, 0) }, new CarrierState[] { carrier });
        });
        Near(carrier.Hangars[0].Aircraft[0].RepairHoursRemaining, 30, 1e-9);
        BattleWaveController settled = BattleWaveController.Restore("battle", "human", true, true,
            new string[0], new CarrierState[] { carrier });
        Throws<InvalidOperationException>(delegate { settled.LaunchWave(Request(carrier, 1), new CarrierState[] { carrier }); });
    }
    private static void AtomicSettlement()
    {
        CarrierState carrier = Carrier("A", "human", "battle", 1, 2);
        BattleWaveController wave = new BattleWaveController("battle", "human");
        var flights = wave.LaunchWave(Request(carrier, 2), new CarrierState[] { carrier });
        Throws<ArgumentException>(delegate {
            wave.SettleBattle(new FlightOutcome[] { new FlightOutcome(flights[0].AircraftId, true, 0.5) },
                new CarrierState[] { carrier });
        });
        Assert(!wave.HasSettled && carrier.Hangars[0].Aircraft[0].IsDeployed &&
            carrier.Hangars[0].Aircraft[1].IsDeployed, "Incomplete outcome caused partial mutations.");
    }
    private static void Rescue()
    {
        CarrierState destroyed = Carrier("lost", "human", "battle", 2, 4);
        CarrierState hostile = Carrier("hostile", "other", "battle", 2, 0);
        CarrierState absent = Carrier("absent", "human", "elsewhere", 2, 0);
        CarrierState wrongTier = Carrier("wrong-tier", "human", "battle", 3, 0);
        CarrierState deadRescue = Carrier("also-lost", "human", "battle", 2, 0);
        deadRescue.IsAlive = false;
        CarrierState full = Carrier("full", "human", "battle", 2, 4);
        CarrierState rescue = Carrier("rescue", "human", "battle", 2, 3);
        CarrierState[] fleet = { destroyed, hostile, absent, wrongTier, deadRescue, full, rescue };
        BattleWaveController wave = new BattleWaveController("battle", "human");
        var flights = wave.LaunchWave(Request(destroyed, 4), fleet);
        destroyed.IsAlive = false;
        List<FlightOutcome> outcomes = new List<FlightOutcome>();
        foreach (FlightRecord flight in flights) outcomes.Add(new FlightOutcome(flight.AircraftId, true, 0.25));
        var result = wave.SettleBattle(outcomes, fleet);
        int transferred = 0, lost = 0;
        foreach (AircraftSettlement item in result)
        {
            if (item.Disposition == SettlementDisposition.Transferred)
            {
                transferred++;
                Assert(item.DestinationCarrierId == "rescue", "Rescue used an incompatible carrier.");
                Near(item.RepairHours, 25, 1e-9);
            }
            if (item.Disposition == SettlementDisposition.Lost) lost++;
        }
        Assert(transferred == 1 && lost == 3, "Empty slot capacity must limit rescue.");
        Assert(rescue.Hangars[0].Aircraft.Count == 4 && destroyed.Hangars[0].Aircraft.Count == 0, "Inventory transfer incorrect.");
        Assert(hostile.Hangars[0].Aircraft.Count == 0 && absent.Hangars[0].Aircraft.Count == 0 &&
            wrongTier.Hangars[0].Aircraft.Count == 0, "Invalid carrier received aircraft.");
    }
    private static void LossReconstruction()
    {
        CarrierState carrier = Carrier("A", "human", "battle", 1, 1);
        BattleWaveController wave = new BattleWaveController("battle", "human");
        var flight = wave.LaunchWave(Request(carrier, 1), new CarrierState[] { carrier })[0];
        var result = wave.SettleBattle(new FlightOutcome[] { new FlightOutcome(flight.AircraftId, false, 0) },
            new CarrierState[] { carrier });
        Assert(result[0].Disposition == SettlementDisposition.RebuildQueued, "A combat loss must incur a rebuilding obligation.");
        AircraftState aircraft = carrier.Hangars[0].Aircraft[0];
        Near(aircraft.RepairHoursRemaining, 100, 1e-9);
        Assert(!aircraft.IsReady && carrier.Hangars[0].EmptySlots == 3, "Rebuilding slot must remain reserved.");
        aircraft.AdvanceWork(99);
        Assert(!aircraft.IsReady, "Partial reconstruction cannot spawn a plane.");
        aircraft.AdvanceWork(1);
        Assert(aircraft.IsReady, "Completed reconstruction should be usable in a later battle.");
        Throws<InvalidOperationException>(delegate { wave.LaunchWave(Request(carrier, 1), new CarrierState[] { carrier }); });
    }
    private static void RepairDebt()
    {
        AircraftState aircraft = AircraftState.Restore("plane", Design(1, 1, 100), null, 0.5, 50, 0, false);
        aircraft.QueueRefit(Design(2, 1, 150), 150);
        aircraft.QueueRefit(Design(3, 1, 200), 200);
        Near(aircraft.DisplayModuleDamage, 1, 1e-9);
        Near(aircraft.TotalWorkHoursRemaining, 400, 1e-9);
        aircraft.AdvanceWork(25);
        Near(aircraft.DamageFraction, 0.25, 1e-9);
        Near(aircraft.RefitHoursRemaining, 350, 1e-9);
        aircraft.AdvanceWork(25);
        Near(aircraft.DamageFraction, 0, 1e-9);
        Assert(!aircraft.IsReady && aircraft.InstalledDesign.Revision == 1, "Refit must remain unpaid after repairs.");
        aircraft.AdvanceWork(349);
        Assert(aircraft.InstalledDesign.Revision == 1, "Partial refit changed installed snapshot.");
        Near(aircraft.AdvanceWork(6), 5, 1e-9);
        Assert(aircraft.IsReady && aircraft.InstalledDesign.Revision == 3 && aircraft.PendingDesign == null,
            "Final design was not installed after all debt was paid.");
    }
    private static void InvalidRestore()
    {
        Throws<ArgumentException>(delegate {
            AircraftState.Restore("plane", Design(1, 1, 100), null, 0.5, 20, 0, false);
        });
        Throws<ArgumentException>(delegate {
            AircraftState.Restore("plane", Design(1, 1, 100), Design(2, 1, 100), 0, 0, 10, true);
        });
        Throws<ArgumentException>(delegate {
            BattleWaveController.Restore("battle", "human", true, false, new string[0], new CarrierState[0]);
        });
    }
    private static void ClosestVelocity()
    {
        ClosestApproach result = FlightPlanner.PredictClosestApproach(new Vector3d(-10, 2, 0),
            new Vector3d(1, 0, 0), new Vector3d(), 30);
        Near(result.Seconds, 10, 1e-8);
        Near(result.DistanceKm, 2, 1e-8);
    }
    private static void ClosestAcceleration()
    {
        ClosestApproach result = FlightPlanner.PredictClosestApproach(new Vector3d(100, 10, 0),
            new Vector3d(), new Vector3d(-2, 0, 0), 30);
        Near(result.Seconds, 10, 1e-8);
        Near(result.DistanceKm, 10, 1e-8);
    }
    private static void ClosestCrossCheck()
    {
        Random random = new Random(741);
        for (int run = 0; run < 100; run++)
        {
            Vector3d r = new Vector3d(random.NextDouble() * 200 - 100, random.NextDouble() * 200 - 100, random.NextDouble() * 100);
            Vector3d v = new Vector3d(random.NextDouble() * 20 - 10, random.NextDouble() * 20 - 10, random.NextDouble() * 5 - 2.5);
            Vector3d a = new Vector3d(random.NextDouble() - 0.5, random.NextDouble() - 0.5, random.NextDouble() - 0.5);
            ClosestApproach exact = FlightPlanner.PredictClosestApproach(r, v, a, 60);
            double sampleMin = Double.PositiveInfinity;
            for (int i = 0; i <= 12000; i++)
            {
                double t = i * 0.005;
                sampleMin = Math.Min(sampleMin, (r + v * t + a * (0.5 * t * t)).Length);
            }
            Assert(exact.DistanceKm <= sampleMin + 1e-7 && sampleMin - exact.DistanceKm < 0.02,
                "Cubic closest-approach solution disagrees with independent samples.");
        }
    }
    private static void TurnEnvelope()
    {
        double three = FlightPlanner.SafeTurnSpeed(600, 450, 3 * 0.00980665, 0);
        double five = FlightPlanner.SafeTurnSpeed(600, 450, 5 * 0.00980665, 0);
        double twenty = FlightPlanner.SafeTurnSpeed(600, 450, 20 * 0.00980665, 0);
        Near(three, 2.26903, 0.001);
        Near(five, 2.92926, 0.001);
        Near(twenty, 5.85851, 0.001);
        Assert(FlightPlanner.SafeTurnSpeed(600, 450, 20 * 0.00980665, 9) < twenty, "Release delays must reduce safe approach speed.");
        Near(FlightPlanner.SafeTurnSpeed(400, 450, 1, 0), 0, 1e-9);
        Near(FlightPlanner.SafeTurnSpeed(600, 450, 0, 0), 0, 1e-9);
    }
    private static FlightContext Context()
    {
        FlightContext context = new FlightContext();
        context.Position = new Vector3d(0, 1000, 0);
        context.Velocity = new Vector3d(0, -2, 0);
        context.AvailableAccelerationKmPerSecondSquared = 20 * 0.00980665;
        context.RemainingDeltaVKmPerSecond = 25;
        context.Phase = FlightPhase.Approach;
        context.VisibleThreats.Add(new ThreatTrack("enemy", new Vector3d(), new Vector3d(), new Vector3d(), 1));
        return context;
    }
    private static void ReferenceFrame()
    {
        FlightContext first = Context();
        first.Position = new Vector3d(5, 1200, 8);
        first.Velocity = new Vector3d(1, -3, 0);
        first.Phase = FlightPhase.Formation;
        Vector3d translation = new Vector3d(10000, -6000, 2000);
        Vector3d boost = new Vector3d(20, 30, 10);
        FlightContext second = Context();
        second.Position = first.Position + translation;
        second.Velocity = first.Velocity + boost;
        second.Phase = first.Phase;
        second.VisibleThreats.Clear();
        second.VisibleThreats.Add(new ThreatTrack("enemy", translation, boost, new Vector3d(), 1));
        FlightPlan a = FlightPlanner.Plan(first, new FlightPlannerConfig());
        FlightPlan b = FlightPlanner.Plan(second, new FlightPlannerConfig());
        Assert(a.Phase == b.Phase && a.Intent == b.Intent, "Absolute frame altered a relative maneuver.");
        Near(a.ObservedRelativeSpeed, b.ObservedRelativeSpeed, 1e-9);
        Near(a.MinimumPredictedCoastSeparation, b.MinimumPredictedCoastSeparation, 1e-7);
    }
    private static void ApproachTrigger()
    {
        FlightContext context = Context();
        context.Phase = FlightPhase.Formation;
        context.Position = new Vector3d(0, 1200, 0);
        FlightPlan before = FlightPlanner.Plan(context, new FlightPlannerConfig());
        Assert(before.Phase == FlightPhase.Formation, "1,080 km at the next waypoint should not trigger.");
        context.VisibleThreats.Clear();
        context.VisibleThreats.Add(new ThreatTrack("enemy", new Vector3d(), new Vector3d(0, 2, 0), new Vector3d(), 1));
        FlightPlan after = FlightPlanner.Plan(context, new FlightPlannerConfig());
        Assert(after.Phase == FlightPhase.Approach, "Enemy closing velocity should trigger predicted 960 km entry.");
        Near(after.ObservedRelativeSpeed, 4, 1e-9);
        context.Velocity = new Vector3d();
        context.VisibleThreats.Clear();
        context.VisibleThreats.Add(new ThreatTrack("enemy", new Vector3d(), new Vector3d(), new Vector3d(0, 0.2, 0), 1));
        Assert(FlightPlanner.Plan(context, new FlightPlannerConfig()).Phase == FlightPhase.Approach,
            "Observed enemy acceleration should affect the bounded extrapolation.");
    }
    private static void Overspeed()
    {
        FlightContext context = Context();
        context.Position = new Vector3d(0, 650, 0);
        context.Velocity = new Vector3d(0, -12.54, 0);
        FlightPlan plan = FlightPlanner.Plan(context, new FlightPlannerConfig());
        Assert(plan.Phase == FlightPhase.LateralEgress && plan.NeedsNavigationSolution,
            "Dangerous 12.54 km/s approach must turn before reaching the release gate.");
        context.Position = new Vector3d(0, 600, 0);
        plan = FlightPlanner.Plan(context, new FlightPlannerConfig());
        Assert(plan.Phase == FlightPhase.LateralEgress && plan.RequestDisengage,
            "An unsafe magazine wait should immediately abort the approach.");
    }
    private static void FireGate()
    {
        FlightContext context = Context();
        context.Position = new Vector3d(0, 601, 0);
        Assert(!FlightPlanner.Plan(context, new FlightPlannerConfig()).EnableMissileOffense, "Fired outside 600 km.");
        context.Position = new Vector3d(0, 600, 0);
        FlightPlan release = FlightPlanner.Plan(context, new FlightPlannerConfig());
        Assert(release.EnableMissileOffense && release.Phase == FlightPhase.WeaponRelease, "Failed to open release gate.");
        context.Phase = FlightPhase.WeaponRelease;
        context.ReleaseElapsedSeconds = 12;
        FlightPlan timeout = FlightPlanner.Plan(context, new FlightPlannerConfig());
        Assert(timeout.RequestDisengage && timeout.Phase == FlightPhase.LateralEgress, "ECM timeout did not release navigation.");
        context.HasOffensiveAmmunition = false;
        Assert(!FlightPlanner.Plan(context, new FlightPlannerConfig()).EnableMissileOffense, "Empty aircraft attempted release.");
        context.ManualControl = true;
        FlightPlan manual = FlightPlanner.Plan(context, new FlightPlannerConfig());
        Assert(manual.Intent == FlightIntent.AwaitManualOrders && !manual.RequestDisengage &&
            !manual.EnableMissileOffense && !manual.NeedsNavigationSolution, "Planner overrode manual orders.");
    }
    private static void CoastSafety()
    {
        FlightContext context = Context();
        context.Position = new Vector3d(160, 440, 0);
        context.Velocity = new Vector3d(2.8, 0, 0);
        context.Phase = FlightPhase.LateralEgress;
        context.HasOffensiveAmmunition = false;
        FlightPlan safe = FlightPlanner.Plan(context, new FlightPlannerConfig());
        Assert(safe.Phase == FlightPhase.ArmoredCoast && !safe.NeedsNavigationSolution, "Safe outward coast was rejected.");
        Assert(Vector3d.Dot(safe.DefensiveNoseDirection, (new Vector3d() - context.Position).Normalized) > 0.999999,
            "Nose armor does not face the threat.");
        context.AssignedTargetId = "enemy";
        context.VisibleThreats.Add(new ThreatTrack("picket", new Vector3d(800, 440, 0),
            new Vector3d(-2, 0, 0), new Vector3d(), 1));
        FlightPlan unsafeCoast = FlightPlanner.Plan(context, new FlightPlannerConfig());
        Assert(unsafeCoast.Phase == FlightPhase.LateralEgress && unsafeCoast.NeedsNavigationSolution,
            "Ignoring a forward picket incorrectly declared coasting safe.");
        Assert(unsafeCoast.MinimumPredictedCoastSeparation < 1e-6, "Picket collision was not detected.");
    }
    private static void DefensiveInterruption()
    {
        FlightContext context = Context();
        context.Position = new Vector3d(160, 440, 0);
        context.Velocity = new Vector3d(2.8, 0, 0);
        context.Phase = FlightPhase.ArmoredCoast;
        context.HasOffensiveAmmunition = false;
        context.IncomingProjectileRequiresEvasion = true;
        FlightPlan plan = FlightPlanner.Plan(context, new FlightPlannerConfig());
        Assert(plan.Intent == FlightIntent.EmergencyEvasion && plan.NeedsNavigationSolution,
            "Coast did not yield to a real projectile threat.");
        Near(plan.ManeuverAccelerationBudget + plan.ReservedAccelerationBudget,
            context.AvailableAccelerationKmPerSecondSquared, 1e-12);
        Assert(plan.ManeuverAccelerationBudget < context.AvailableAccelerationKmPerSecondSquared,
            "Default maneuver planning did not reserve capacity.");
    }
    private static void FuelExhaustion()
    {
        FlightContext context = Context();
        context.RemainingDeltaVKmPerSecond = 0;
        FlightPlan plan = FlightPlanner.Plan(context, new FlightPlannerConfig());
        Assert(plan.RequestDisengage && !plan.NeedsNavigationSolution && plan.Intent == FlightIntent.NoseTowardThreat,
            "Fuel-free plane was ordered to accelerate.");
    }
    private static void ForwardTarget()
    {
        FlightContext context = Context();
        context.AssignedTargetId = "enemy";
        context.VisibleThreats.Add(new ThreatTrack("picket", new Vector3d(0, 30, 0),
            new Vector3d(), new Vector3d(), 1));
        Assert(FlightPlanner.Plan(context, new FlightPlannerConfig()).TargetId == "enemy",
            "Nearly equal ranges should not cause repeated target-order churn.");
        context.VisibleThreats.RemoveAt(1);
        context.VisibleThreats.Add(new ThreatTrack("picket", new Vector3d(0, 500, 0),
            new Vector3d(), new Vector3d(), 1));
        FlightPlan plan = FlightPlanner.Plan(context, new FlightPlannerConfig());
        Assert(plan.TargetId == "picket" && plan.EnableMissileOffense,
            "An old assigned target prevented attacking a much closer picket.");
    }
    private static void EarlyEscape()
    {
        FlightContext context = Context();
        context.AvailableAccelerationKmPerSecondSquared = 3 * 0.00980665;
        context.Position = new Vector3d(0, 650, 0);
        context.Velocity = new Vector3d(0, -3, 0);
        FlightPlan low = FlightPlanner.Plan(context, new FlightPlannerConfig());
        Assert(low.Phase == FlightPhase.LateralEgress && !low.EnableMissileOffense,
            "Low-acceleration aircraft waited until 600 km to begin a physically late turn.");
        Assert(Math.Abs(low.SuggestedEscapeDirection.X) > 0.9 && low.SuggestedEscapeDirection.Y > 0,
            "Escape direction must be primarily sideways, not a stop-and-reverse order.");
        context.AvailableAccelerationKmPerSecondSquared = 20 * 0.00980665;
        FlightPlan shortDelay = FlightPlanner.Plan(context, new FlightPlannerConfig());
        context.TurnControlDelaySeconds = 75;
        FlightPlan longDelay = FlightPlanner.Plan(context, new FlightPlannerConfig());
        Assert(longDelay.RecommendedRelativeSpeedLimit < shortDelay.RecommendedRelativeSpeedLimit,
            "Real attitude/control delay did not affect the approach limit.");
        Assert(longDelay.Phase == FlightPhase.LateralEgress,
            "A slow physical turn must not be treated as instant sideways acceleration.");
    }
    private static void EgressFireGate()
    {
        FlightContext context = Context();
        context.Phase = FlightPhase.LateralEgress;
        context.Position = new Vector3d(0, 550, 0);
        context.Velocity = new Vector3d(3, 1, 0);
        Assert(FlightPlanner.Plan(context, new FlightPlannerConfig()).EnableMissileOffense,
            "Escape canceled an otherwise valid remaining missile shot.");
        context.Position = new Vector3d(0, 601, 0);
        Assert(!FlightPlanner.Plan(context, new FlightPlannerConfig()).EnableMissileOffense,
            "Escape enabled missile offense against a target outside the release gate.");
        context.Position = new Vector3d(0, 550, 0);
        context.HasOffensiveAmmunition = false;
        Assert(!FlightPlanner.Plan(context, new FlightPlannerConfig()).EnableMissileOffense,
            "An empty aircraft enabled offensive fire.");
    }
    private static void FuelTurnReserve()
    {
        FlightContext context = Context();
        context.RemainingDeltaVKmPerSecond = 1;
        FlightPlan plan = FlightPlanner.Plan(context, new FlightPlannerConfig());
        Assert(plan.RecommendedRelativeSpeedLimit * Math.PI * 0.5 <= 1 + 1e-12,
            "Approach limit spent fuel needed for the quarter-turn guideline.");
        Assert(plan.Intent != FlightIntent.AccelerateWithinLimit,
            "Insufficient escape fuel caused a demand for further approach acceleration.");
    }
}
