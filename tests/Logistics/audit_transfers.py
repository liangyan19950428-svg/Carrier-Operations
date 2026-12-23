"""Read-only integration contracts; does not execute C# or the game."""
from pathlib import Path
import json

R = Path(__file__).resolve().parents[2]
def read(p): return (R / p).read_text(encoding='utf-8-sig')
t = read('src/Runtime/Logistics/AircraftTransfer.cs')
d = read('src/Runtime/Inventory/InventoryData.cs')
i = read('src/Runtime/Inventory/CarrierInventory.cs')
u = read('src/Runtime/Logistics/AircraftLogisticsUi.cs')
recovery = read('src/Runtime/Stations/AirportRecoveryLedger.cs')
checks = {
    'owned_hosts_only': 'CarrierInventory.BorrowComplements(faction.ID.ToString())' in t and 'hab.faction == faction' in t,
    'reject_different_factions': 'source.Faction != destination.Faction' in t,
    'carrier_airport_routes_only': '!airport.IsAirport || carrier.IsAirport' in t,
    'orbital_transfer_requires_actual_dock': 'fleet.dockedAtHab && fleet.ref_hab == airport.Module.hab' in t,
    'surface_route_requires_actual_orbit_not_other_landing': '!fleet.landed && StationHangars.IsSurface' in t,
    'surface_coverage_uses_same_sortie_scope': 'AirportSortieScope.InRange(airport.Module, fleet.ref_orbit)' in t,
    'no_transit_combat_or_refitting': '!host.Ship.fleet.inTransfer && !CarrierRefit.IsLocked' in t and '!host.Ship.fleet.inCombatOrWaitingForCombat' in t,
    'no_repeat_transfers_during_reception': 'p.receptionDays == 0' in t and 'a.Stock.stationRecoveryDays == 0' in t,
    'unpaid_loss_placeholders_cannot_move': '!plane.requiresRebuild' in t,
    'paid_production_and_refit_aircraft_reserved': 'doc.serviceJobs.Any' in t and 'AircraftRefitService.IsReserved(doc, id)' in t,
    'surface_flight_requires_ready_aircraft': '(!NeedsFlight(source, target) || plane.Ready)' in t,
    'refresh_quote_before_commit': 'AircraftTransferQuote current = Quote(' in t and 'current.Fingerprint == accepted.Fingerprint' in t,
    'atomic_inventory_transfer': 'CarrierInventory.Transaction(delegate(InventoryDocument doc)' in t,
    'origin_replaced_with_unbuilt_empty_berth': 'origin.aircraft[origin.aircraft.IndexOf(plane)] = EmptyBerth' in t,
    'actual_aircraft_object_moves': 'receiver.aircraft[position] = plane' in t,
    'no_aircraft_spawn_or_payment': 'CompletePaidConstruction' not in t and 'PayCost' not in t,
    'receiver_tier_cap': 'plane.installed.tier <= StationHangars.Tier(target.Module) + 1' in t,
    'airport_tier_changes_only_empty_unreserved_groups': 'receiver.aircraft.All(p => p.requiresRebuild && !reserved.Contains(p.aircraftId))' in t and 'if (receiver.tier != plane.installed.tier)' in t,
    'airport_batch_extends_remaining_cooldown': 'to.stationRecoveryDays + ReceptionDays' in t,
    'carrier_only_receiving_hangars_cool_down': 'changedHangars.Contains(h.slot)' in t,
    'carrier_batch_extends_max_remaining_cooldown': 'hangar.aircraft.Max(p => p.receptionDays) + ReceptionDays' in t,
    'carrier_reception_does_not_refill_supplies': 'RefillAircraft' not in t and 'resupplyRemaining =' not in t,
    'reception_is_saved': 'public int receptionDays' in d and 'public int receptionLastDay' in d,
    'reception_prevents_launch': 'receptionDays == 0 && String.IsNullOrEmpty(deployedBattleId)' in d,
    'daily_ticks_not_replayed': 'if (stock.receptionLastDay >= day) continue;' in t,
    'day_budget_reset_on_load_and_reset': i.count('Logistics.AviationWorkBudget.Reset();') == 2,
    'existing_airport_recovery_remains_separate': 'stationRecoveryDays--' in recovery,
    'both_native_menus_have_entry': all('"Logistics"' in read(p) for p in ['src/Runtime/Maintenance/AircraftServiceUi.cs','src/Runtime/Stations/StationHangarUi.cs']),
    'explicit_review_confirm': 'Review transfer' in u and 'Confirm transfer' in u,
    'source_target_dropdowns_and_pagination': all(n in u for n in ['Dropdown(transform,"Source"','Dropdown(transform,"Destination"','PreviousPage','NextPage']),
    'readable_localized_ui': 'Loc.CurrentBodyFont' in u and 'AviationText.Choose' in u and 'width,36,18' in u,
    'receiver_capacity_and_selected_fit_visible': 'TransferCapacity c=preview.Capacity' in u and 'preview.SelectedAccepted' in u and 'c.OrderBlocked' in u,
    'persistent_selection_visuals': 'AviationUiWidgets.Selection(aircraftButtons[row],chosen' in u,
    'cheap_unchanged_tick_returns': 'if(!force && !rosterDue && updated==context)return;' in u,
    'page_change_only_redraws_rows': 'delegate{page++;DrawRows();}' in u and 'delegate{page--;DrawRows();}' in u,
    'row_click_listeners_bound_once': 'RemoveAllListeners' not in u and 'delegate{Toggle(row);}' in u,
}
assert all(checks.values()), [name for name, passed in checks.items() if not passed]
out = {'passed': len(checks), 'checks': checks, 'gameExecuted': False, 'kind':'source and integration contracts'}
p = R / 'work/update-0121/transfer-audit.json'
p.parent.mkdir(parents=True,exist_ok=True)
p.write_text(json.dumps(out,indent=2),encoding='utf-8')
print(json.dumps({'passed':len(checks),'report':str(p)}))
