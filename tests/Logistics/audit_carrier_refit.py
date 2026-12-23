"""Read-only contract audit for native refit ordering and aviation inventory escrow."""
from pathlib import Path
import json,re
R=Path(__file__).resolve().parents[2]
def read(p):return (R/p).read_text(encoding='utf-8-sig')
s=read('src/Runtime/Logistics/CarrierRefit.cs')
f=read('work/carrier-feasibility/sto/TIFactionState.cs')
f=f[f.index('public void CompleteShipConstruction('):f.index('public void CompleteShipConstruction(')+6500]
fleet=read('work/carrier-feasibility/payload/TISpaceFleetState.cs')
fleet=fleet[fleet.index('public static TISpaceFleetState CreateAtRunTime('):fleet.index('public static TISpaceFleetState CreateAtRunTime(')+7600]
action=read('work/update-0120/native-refit/AddShipDesignToConstructionQueueAction.cs')
cancel=read('work/update-0120/native-refit/RemoveShipFromShipyardQueueAction.cs')
template=read('work/design-round3/hangar/TISpaceShipTemplate.cs')
quote=template[template.index('public TIResourcesCost RefitResourceCost('):template.index('public float GetRefitBuildTimeDays(')]
start=s[s.index('internal static bool Start(TISpaceShipState ship, TISpaceShipTemplate target, TIHabModuleState'):s.index('internal static void ShowRejection(')]
checks={
 'native_cancel_reuses_original':'tISpaceShipState = item.originalSpaceShipState;' in f,
 'native_capture_before_old_destroy':f.index('shipyardIdx.hab.CompleteShipConstruction(tISpaceShipState, item.originalSpaceShipState)')<f.index('item.originalSpaceShipState?.DestroyShip'),
 'native_fleet_after_capture':f.index('TISpaceFleetState.CreateAtRunTime')>f.index('shipyardIdx.hab.CompleteShipConstruction'),
 'native_cancel_recreates_fleet':'if (!refitCancel || flag)' in f and 'flag = true;' in f,
 'native_fleet_sets_owner_before_members':fleet.index('faction.AddFleet(tISpaceFleetState)')<fleet.index('tISpaceFleetState.AddShipsToFleet(ships, null)'),
 'native_members_before_return':fleet.index('tISpaceFleetState.AddShipsToFleet(ships, null)')<fleet.index('return tISpaceFleetState;'),
 'typed_same_hull_only':'design.hullName != old.hullName' in s,
 'native_drive_rules_kept':'design.driveTemplate.IsValidRefitPart(old)' in s,
 'native_reactor_rules_kept':'design.powerPlantTemplate.IsValidRefitPart(old)' in s,
 'aircraft_orders_block_ship_refit':'state.aircraftRefits.Any(j => j.ownerId ==' in s,
 'actual_inventory_not_blueprint_spawn':'!a.requiresRebuild' in s and 'CompletePaidConstruction' not in s,
 'new_hangars_are_unpaid':'requiresRebuild = true' in s and 'repairHours = standard.constructionHours' in s,
 'cancel_preserves_inventory':'if (!c.Cancel)' in s and 'state.carrierRefits.Remove(order)' in s,
 'zero_hangar_binding_retains_debt':'new CarrierBlueprint { designId = c.Item.shipDesign.dataName' in s and 'destination = source ??' in s,
 'source_identity_removed_once':'if (source != null) state.carriers.Remove(source);' in s,
 'completion_is_persistently_idempotent':'if (order == null) return;' in s,
 'duplicate_queue_rejected':'Logistics.CarrierRefit.IsLocked(originalShipState.ID.ToString())' in read('src/Runtime/Inventory/ConstructionPatches.cs'),
 'native_action_detaches_without_check':'shipyard.sector.faction.AddShipToShipyardQueue(' in action and 'if (isRefit)' in action and 'fleet.RemoveShipsFromFleet' in action,
 'native_cancel_before_queue_removal':cancel.index('CompleteShipConstruction(')<cancel.index('shipyard.sector.faction.RemoveShipFromShipyardQueue('),
 'aviation_action_uses_safe_start':'class CarrierRefitSafeAction' in s and 'CarrierRefit.Start(__instance.originalShipState' in s,
 'safe_start_requires_port':'CarrierService.Yard(ship, null' in start and 'faction.nShipyardQueues.ContainsKey(y)' in start,
 'safe_start_requires_insert_before_detach':start.index('if (queued == null)')<start.index('fleet.RemoveShipsFromFleet('),
 'safe_start_keeps_unpaid_queue_semantics':'!before.Contains(q)' in start and 'if (!faction.AddShipToShipyardQueue' not in start,
 'refit_quote_does_not_recharge_aircraft':'spaceResourceConstructionCost(' not in quote and 'item5.buildCost()' in quote,
 'player_rejection_is_visible':'itemHeadline = AviationText.Choose' in s and 'ShowRejection(__instance.originalShipState, reason)' in s,
 'hangar_removal_not_misidentified_as_duplicate':'class CarrierRefitLayoutIdentity' in s and '!CarrierRefit.SameHangarLayout(__instance, other)' in s,
 'aircraft_removal_checks_reverse_containment':'AircraftIdentity.Tier(__instance.hullTemplate) > 0 && __instance.hullName == other.hullName' in s and 'other.moduleTemplateEntries.All(__instance.moduleTemplateEntries.Contains)' in s and 'other.noseWeaponTemplateEntries.All(__instance.noseWeaponTemplateEntries.Contains)' in s,
}
assert all(checks.values()),[k for k,v in checks.items() if not v]
out={'passed':len(checks),'checks':checks,'gameExecuted':False,'managedCasesExecuted':False}
p=R/'work/update-0120/carrier-refit-audit.json';p.parent.mkdir(exist_ok=True,parents=True);p.write_text(json.dumps(out,indent=2),encoding='utf-8');print(json.dumps({'passed':len(checks),'report':str(p)}))
