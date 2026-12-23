"""Read-only strategy contracts and independent boundary scenarios.

Does not load game assemblies, run the compiled mod, launch the game or touch saves.
This audit is not an in-game AI simulation; manual campaign verification remains required.
"""
import json
from datetime import date
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
checks = []


def read(name):
    return (ROOT / name).read_text(encoding="utf-8-sig")


def check(name, condition):
    checks.append({"name": name, "passed": bool(condition)})
    assert condition, name


def body(text, signature):
    start = text.index("{", text.index(signature))
    depth, end = 1, start + 1
    while depth:
        depth += (text[end] == "{") - (text[end] == "}")
        end += 1
    return text[start:end]


strategy = read("src/Runtime/Strategy/AviationStrategyAI.cs")
design = read("src/Runtime/Strategy/AviationDesignAI.cs")
infra = read("src/Runtime/Strategy/AviationInfrastructureAI.cs")
fleet = read("src/Runtime/Strategy/AviationFleetMaintenance.cs")
renewal = read("src/Runtime/Strategy/AviationAirportRenewal.cs")
sortie = read("src/Runtime/Deployment/AirportSortieSelection.cs")
deployment = read("src/Runtime/Deployment/CarrierDeployment.cs")
station = read("src/Runtime/Stations/StationHangars.cs")
native_faction = read("work/powertrain-20261027/runtime-audit/TIFactionState.cs")
native_ship = read("work/design-round3/hangar/TISpaceShipTemplate.cs")
settings = json.loads(read("src/Runtime/runtime.example.json"))

check("only ready human AI factions can act", all(s in body(strategy, "bool Enabled(") for s in
      ("IsCampaignReady", "!faction.IsAlienFaction", "faction.player.isAI", "activePlayer", "EnableAviationStrategyAI")))
check("research and hull gates precede aircraft design", all(s in design for s in
      ("AircraftDesignLibrary.IsUnlocked", "faction.UnlockedShipPart(p)", "AircraftDesignLibrary.CanPublish")))
check("bounded drive search retains thrust and exhaust alternatives", all(s in design for s in
      ("p.EV_kps).Take(8)", "p.thrust_N).Take(8)", "OrderBy(Price).Take(3)", "new int[] { 2, 4, 8 }")))
check("aircraft purchase quality avoids nuclear combat rating", "CombatValue" not in body(design, "double Quality(") and
      all(s in body(design, "double Quality(") for s in ("dv < 3", "acceleration < 0.5", "Math.Sqrt")))
check("direct edits recache utility mass propulsion and prices", "Recalculate(design);" in design and all(s in
      body(design, "void Recalculate(") for s in ("ReCacheUtilityModules", "dryMass_tons(true)", "CacheTemplateValues")))
check("native cache evidence: save only finishes design", "shipDesign.FinishDesigningShip();" in native_faction and
      "isIncompleteDesign = false" in body(native_ship, "void FinishDesigningShip("))
check("single active standard gets native immutable publication", "faction.SaveShipDesign(draft)" in design and "Quality(current) * 1.15" in design)
check("AI can fall back from unaffordable advanced standards", "current != null && AffordableFlight(faction, current)" in design and
      "!AffordableFlight(faction, design)" in design and "resource.value * 4f" in design and
      "AviationDesignAI.AffordableFlight(faction, AircraftDesignLibrary.Current" in strategy)
check("all payments retain native budget banked reserve and income runway", all(s in body(strategy, "bool Affordable(") for s in
      ("CanAfford_AI", "AISavingTarget.GetBankedQuantity", "AviationAIMaxSpendFraction", "GetDailyIncome", "reserved + maintenance")))
check("daily loop is idempotent and separate from urgent recovery", all(s in strategy for s in
      ("aviationAiLastDays[id] = day", "aviationAiRecoveryLastDays[id] = day", "AviationAIEvaluationDays", "NeedsService(f, true)")))
check("regular evaluation also closes same-day emergency recovery", "doc.aviationAiLastDays[id] = day; doc.aviationAiRecoveryLastDays[id] = day" in strategy and
      "MaintainCarriers(faction, true)" in strategy and "severeOnly && !AviationFleetMaintenance.ShipNeedsService" in strategy)
carrier_design = body(design, "TISpaceShipTemplate Carrier(")
check("failed loaded carrier candidate is never permanently published", carrier_design.index("if (!design.CanFulfillGoal(goal)") <
      carrier_design.index("faction.SaveShipDesign(design)") and "design.spaceResourceConstructionCost(false, null)" in carrier_design)
check("transfers precede rebuild and retain four defenders", strategy.index("AircraftTransfer.Execute") < strategy.index("CarrierService.Start") and
      "airport.Stock.hangars.Sum" in strategy and "- ids.Count < 4" in strategy)
check("service and airport production use shared real purchase services", all(s in strategy for s in
      ("CarrierService.Quote", "CarrierService.Start", "StationHangars.Quote", "StationHangars.Start", "AircraftRefitService.Start")))
check("old airport replacement uses installed design not requested grade",
      "return QuoteCore(module, aircraftTier, requestedCount, null)" in body(station, "StationAircraftQuote Quote(") and
      all(s in body(station, "StationAircraftQuote QuoteCore(") for s in (
          "SavedAircraftDesign production = quote.Design ?? aircraft.installed",
          "CarrierSupply.AddResources(resources, production.resources)",
          "quote.Hours += production.constructionHours",
          "quote.Design = quote.Design ?? Snapshot(module, aircraftTier)")))
check("no aircraft independently enters native construction queue", all(s in strategy for s in
      ('"AddShipToShipyardQueue"', "AircraftIdentity.Tier(shipClass.hullTemplate) == 0", "__result = false; return false")))
check("carrier candidate respects escorts one carrier MC and native goal", all(s in strategy for s in
      ("planned.Count(d => d.combatant) < 3", "planned.Any(d => CarrierHullIdentity.IsCarrier", "AvailableMissionControlMinusFutureUsage", "carrier.CanFulfillGoal")))
check("at-sea depletion requests native return goal with no teleport", all(s in fleet for s in
      ("new FactionGoal_RepairFleet", "faction.AddGoal", "fleet.inTransfer", "fleet.inCombatOrWaitingForCombat")) and "SetLocation(" not in fleet)
check("receiving and ordered planes do not trigger duplicate recovery", all(s in fleet for s in
      ("a.receptionDays > 0", "a.pending != null", "a.refitHours > 0", "a.deployedBattleId")))
check("carrier upgrade stays native and pays checked refit price", all(s in fleet for s in
      ("faction.DesignRefit", "CarrierRefit.Allowed", "candidate.RefitResourceCost", "CarrierRefit.Start")))
check("airport construction is legal slot and paid native operation", all(s in infra for s in
      ("AllowedModules", "ValidModuleForSlot", "CostFromSpace", "InitiateModuleConstruction")))
check("new airport and upgrade both require power with no duplicate future orders", all(s in infra for s in
      ("NetPower(true, false)", "PowerFirst(hab, deficit, 1)", "requiredFreeSlots", "m.ProspectivePower(hab) >= deficit")))
check("research native minimum semantics match a lower preferred score", "en.MinBy((TIProjectTemplate x) => AIEvaluators.ScoreTech" in native_faction and
      "__result *= 0.5f" in infra and "__result /= 1.2f" in infra)
check("raid uses visible local hostile targets and reserves half aircraft", all(s in infra for s in
      ("AirportSortieScope.Targets", "AviationStrategyAI.Hostile", "AvailableCount) / 2", "* 1.5", "AirportSortieSelection.Launch")))
check("AI launch authorized while explicit attack quantity preserved", "AviationStrategyAI.Enabled(faction)" in sortie and
      "AirportSortieSelection.TryConfirmedCount" in deployment)
check("invalid AI attack plan remains explicitly empty without all-aircraft fallback",
      sortie.count("confirmed[combat] = new List<CarrierLaunchSelection>()") >= 3)
check("cross-generation renewal preflights new design and pays atomically", all(s in renewal for s in
      ("AircraftRefitService.Freeze", "AviationStrategyAI.Affordable", "TransactionWithPayment", "CompensatedPayment.Run", "cost.PayCost", "AircraftServiceJob")))
check("cross-generation renewal preserves defense no overlapping work", all(s in renewal for s in
      ("ready < 8", "Math.Max(4, (ready + 1) / 2)", "doc.serviceJobs.Any", "doc.aircraftRefits.Any", "hangar.aircraft.All")))
check("cross-generation retirement uses shared dry salvage", "AircraftRefitService.RetirementRefund" in renewal and
      "faction.AddToCurrentResource" in renewal)
check("safe default cadence and budget", settings["EnableAviationStrategyAI"] is True and
      settings["AviationAIEvaluationDays"] == 7 and settings["AviationAIMaxSpendFraction"] == 0.15 and
      settings["AviationAIMaintenanceReserveDays"] == 30)

# Independent boundary cases for the policies above (not execution of C#).
def budget(balance, saved, negative_daily, price):
    return price <= max(0, balance - saved) * 0.15 and balance - price >= saved + max(0, negative_daily) * 30


check("budget keeps an entire banked strategic purchase", not budget(100, 100, 0, 1))
check("budget keeps thirty days of negative income", not budget(100, 0, 3, 11) and budget(100, 0, 3, 10))
check("budget caps discretionary spend after subtracting banked resources", budget(1000, 800, 0, 30) and not budget(1000, 800, 0, 31))
check("seven-day cadence crosses calendar boundary", (date(2045, 8, 3) - date(2045, 7, 27)).days == 7)
check("one flight renewal never leaves less than half or four defenders", all(
      count - 4 >= max(4, (count + 1) // 2) for count in range(8, 65)))
check("small airbase does not retire sole defensive flight", not (4 - 4 >= max(4, (4 + 1) // 2)))
check("a positive-score priority boost must lower native MinBy input", min({"ordinary": 100, "aviation": 150 * .5}, key={"ordinary": 100, "aviation": 150 * .5}.get) == "aviation")
check("raid half reserve respects integer capacity", all((n // 2) <= n - (n // 2) for n in range(4, 65)))

output = ROOT / "work/update-0120/aviation-strategy-audit.json"
output.parent.mkdir(parents=True, exist_ok=True)
output.write_text(json.dumps({"checks": checks, "count": len(checks), "passed": True,
    "limits": "Source/API contracts and independent Python scenarios only; no game or compiled mod executed."}, ensure_ascii=False, indent=2), encoding="utf-8")
print(f"PASS {len(checks)} aviation strategy contracts/scenarios; {output}")
