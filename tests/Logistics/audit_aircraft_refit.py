"""Audit native contracts and aircraft refit source invariants; never execute game code."""
import json
from pathlib import Path

root = Path(__file__).resolve().parents[2]
service = (root / 'src/Runtime/Logistics/AircraftRefitService.cs').read_text(encoding='utf-8-sig')
ui = (root / 'src/Runtime/Logistics/AircraftRefitUi.cs').read_text(encoding='utf-8-sig')
station = (root / 'src/Runtime/Stations/StationHangars.cs').read_text(encoding='utf-8-sig')
yard = (root / 'src/Runtime/Maintenance/CarrierService.cs').read_text(encoding='utf-8-sig')
native = (root / 'work/design-round3/hangar/TISpaceShipTemplate.cs').read_text(encoding='utf-8-sig')
quote = service.split('internal static AircraftRefitQuote Quote(TIFactionState faction, string ownerId, string targetDesignId')[1].split('internal static void Start(')[0]
start = service.split('internal static void Start(')[1].split('internal static void CancelWaiting(')[0]
daily = service.split('internal static void Daily(')[1].split('internal static string Estimate(')[0]
cancel = service.split('internal static void CancelWaiting(')[1].split('private static void Refund(')[0]
retire = service.split('internal static void Retire(')[1].split('internal static void ReequipEmptyHangar(')[0]
native_cost = native.split('public TIResourcesCost RefitResourceCost(')[1].split('public float GetRefitBuildTimeDays(')[0]
checks = {
    'new_design_whitelist_validation': 'AircraftDesignLibrary.CanPublish(faction, design)' in service,
    'owned_airports_or_owned_shipyards': 'owner.factionId != faction.ID.ToString()' in service and 'CarrierService.Yard(' in service,
    'aircraft_type_preserved': 'Where(h => h.tier == tier)' in quote,
    'reception_and_sortie_guard': '!aircraft.Ready' in quote and 'aircraft.receptionDays > 0' in quote,
    'shared_hull_refit_lock': 'CarrierRefit.IsLocked(ownerId)' in service,
    'native_differential_materials': 'target.RefitResourceCost(null, old, true, false, null)' in quote,
    'equipment_removal_is_not_a_duplicate': 'target.IsDuplicateOf(old) && old.IsDuplicateOf(target)' in quote,
    'native_quote_does_not_apply_old_powertrain_gate': 'IsValidRefitPart' not in native_cost,
    'aircraft_work_uses_native_no_yard_basis': 'target.GetRefitBuildTimeDays(null, old) * 24.0' in quote,
    'no_generic_gate_applied_to_aircraft_upgrade': 'IsAValidRefitFor' not in quote,
    'quote_fingerprint_rechecked': 'current.Fingerprint != accepted.Fingerprint' in start,
    'payment_and_inventory_commit_together': 'TransactionWithPayment' in start and 'CompensatedPayment.Run' in start,
    'queued_aircraft_not_grounded_at_purchase': 'plane.pending' not in start and 'aircraft.pending' not in start,
    'workshop_sets_pending_only_on_start': 'line.started = true; plane.pending = line.target' in daily,
    'queued_deployed_aircraft_skipped': '!String.IsNullOrEmpty(plane.deployedBattleId)' in daily,
    'inflight_changed_condition_rechecked': 'if (!plane.Ready || plane.installed.payload != line.originalPayload' in daily,
    'single_aircraft_daily_limit': 'Math.Min(perPlane, available)' in daily,
    'unused_shared_facility_work_only': 'AviationWorkBudget.Available' in daily,
    'station_build_work_recorded': 'AviationWorkBudget.Record("airport/"' in station,
    'shipyard_service_work_recorded': 'AviationWorkBudget.Record("yard/"' in yard,
    'old_design_replaced_only_at_completion': 'if (line.remainingHours <= 0.0000001)' in daily and 'plane.installed = line.target' in daily,
    'dates_prevent_repeat_work': 'o.lastProcessedDay < day' in daily and 'order.lastProcessedDay = day' in daily,
    'unstarted_cancellation_refunds_only_waiting': '!l.started' in cancel and 'Refund(faction, refund)' in cancel,
    'queued_loss_refunds_unspent_order': 'if (!lost.started) CarrierSupply.AddResources(refunds, lost.paidResources)' in daily,
    'retirement_blocks_orders_and_sorties': 'IsReserved(before, a.aircraftId)' in retire and '!String.IsNullOrEmpty(a.deployedBattleId)' in retire,
    'retirement_never_salvages_expended_propellant': 'spaceResourceConstructionCost(false, null, false, true, true)' in retire,
    'retirement_never_salvages_expended_ammo': 'magazineCost(design.magazineModuleMultiplier)' in retire,
    'retirement_damage_reduces_refund': 'TemplateManager.global.scuttleRefund * (1 - aircraft.damage)' in retire,
    'ui_confirmation_for_retirement': 'retiring = true' in ui and 'if (retiring)' in ui,
    'ui_language_follows_game': 'language != Loc.CurrentLanguage' in ui and 'AviationText.Choose' in ui,
    'ui_fits_720_height': 'new Vector2(800, 690)' in ui and 'new Vector2(20, -630)' in ui,
    'forecast_and_completion_notification': 'ToCustomDateString' in service and 'NotificationQueueItem' in service,
}
assert all(checks.values()), [k for k, ok in checks.items() if not ok]
result = {'passed': len(checks), 'checks': checks, 'gameCodeExecuted': False,
          'scope': 'source and cached native contract audit; runtime user validation still required'}
out = root / 'work/update-0120/aircraft-refit-audit.json'
out.parent.mkdir(parents=True, exist_ok=True)
out.write_text(json.dumps(result, indent=2), encoding='utf-8')
print(json.dumps({'passed': len(checks), 'report': str(out)}))
