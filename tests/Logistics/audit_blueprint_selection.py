"""Source integration audit for paid, explicit-design aircraft orders.
Does not execute the game or claim runtime UI validation.
"""
import json
from pathlib import Path

root = Path(__file__).resolve().parents[2]
def read(path):
    return (root / path).read_text(encoding="utf-8-sig")
refit = read("src/Runtime/Logistics/AircraftRefitService.cs")
station = read("src/Runtime/Stations/StationHangars.cs")
refit_ui = read("src/Runtime/Logistics/AircraftRefitUi.cs")
station_ui = read("src/Runtime/Stations/StationHangarUi.cs")
choices = read("src/Runtime/Designer/AircraftBlueprintChoices.cs")

refit_quote = refit.split("string targetDesignId, int count = 0")[1].split("internal static void Start(")[0]
refit_start = refit.split("internal static void Start(")[1].split("internal static void CancelWaiting(")[0]
station_start = station.split("internal static void Start(")[1].split("internal static string Estimate(")[0]
berths = station.split("internal static List<StoredAircraft> BuildableBerths(")[1].split("private static StationAircraftQuote QuoteCore(")[0]
checks = {
    "one_current_standard_per_airframe": "AircraftDesignLibrary.Current(faction, tier)" in choices,
    "history_not_fully_exposed": "AircraftDesignLibrary.History" not in choices,
    "old_design_choices_only_for_empty_berths": "Where(a => a.requiresRebuild)" in choices and "nativeDesignId" in choices,
    "published_researched_whitelist_gate": "AircraftDesignLibrary.CanPublish(faction, design)" in choices,
    "refit_explicit_native_identity": "AircraftBlueprintChoices.Resolve(faction, targetDesignId)" in refit_quote,
    "refit_requires_current_same_airframe": "AircraftBlueprintChoices.IsCurrent(faction, target)" in refit_quote and "Where(h => h.tier == tier)" in refit_quote,
    "refit_confirmation_keeps_selected_id": "accepted.TargetDesignId" in refit_start and "accepted.Tier," not in refit_start,
    "refit_confirmation_keeps_revision_and_payload": "current.TargetRevision != accepted.TargetRevision" in refit_start and "current.TargetPayload != accepted.TargetPayload" in refit_start,
    "station_confirmation_keeps_selected_id": "Quote(module, accepted.TargetDesignId, accepted.Count)" in station_start,
    "station_confirmation_keeps_revision_and_payload": "current.TargetRevision != accepted.TargetRevision" in station_start and "current.TargetPayload != accepted.TargetPayload" in station_start,
    "compatibility_uses_same_airframe": "Where(h => h.tier == tier)" in berths,
    "empty_berth_only_and_no_paid_reservations": "a.requiresRebuild" in berths and "!reserved.Contains(a.aircraftId)" in berths,
    "deployed_receiving_refitting_excluded": "a.receptionDays == 0" in berths and "a.pending == null" in berths and "String.IsNullOrEmpty(a.deployedBattleId)" in berths,
    "old_design_replenishes_matching_berths_only": "current || a.installed.nativeDesignId == design.dataName" in berths,
    "paid_replacement_uses_selected_cost_and_hours": "production = quote.Design ?? aircraft.installed" in station and "production.resources" in station and "production.constructionHours" in station,
    "only_purchased_ids_changed": "current.AircraftIds.Contains(a.aircraftId)" in station_start and ".Take(current.Count)" in station_start,
    "living_aircraft_never_silently_replaced": "if (!aircraft.requiresRebuild || aircraft.installed.tier != current.Design.tier)" in station_start,
    "selected_design_assigned_only_in_paid_transaction": station_start.index("TransactionWithPayment") < station_start.index("aircraft.installed = current.Design"),
    "legacy_ai_build_overload_retained": "return QuoteCore(module, aircraftTier, requestedCount, null)" in station,
    "legacy_ai_refit_overload_retained": "Quote(TIFactionState faction, string ownerId, int tier" in refit,
    "empty_squadron_type_change_requires_every_berth_empty": "hangar.aircraft.Any(a => !a.requiresRebuild || IsReserved(document, a.aircraftId)" in refit,
    "both_panels_use_real_design_dropdown": "AviationUiWidgets.Dropdown" in refit_ui and "AviationUiWidgets.Dropdown" in station_ui,
    "four_tier_buttons_removed": 'Button("Tier"' not in refit_ui and '"AircraftTier" + i' not in station_ui,
    "selection_is_geometry_not_missing_glyph": "AviationUiWidgets.Selection" in refit_ui and "✓" not in refit_ui,
    "no_rendering_full_inventory_snapshot": "CarrierInventory.Snapshot()" not in refit_ui and "CarrierInventory.Snapshot()" not in station_ui,
    "rendering_is_revision_gated": "inventoryRevision != CarrierInventory.Revision" in refit_ui and "inventoryRevision != CarrierInventory.Revision" in station_ui,
    "same_count_design_edits_invalidate_ui": "designEpoch != DesignerEvaluationCache.Epoch" in refit_ui and "designEpoch != DesignerEvaluationCache.Epoch" in station_ui,
    "reservation_index_reused_across_options": "CarrierInventory.ReservedAircraft(document)" in berths and "new HashSet" not in berths,
    "airport_specific_design_preserves_tier_gate": "if (tier < 1 || tier > Tier(module) + 1)" in station.split("Snapshot(TIHabModuleState module, string designId)")[1].split("private static TIResourcesCost NativeCost")[0],
    "display_cache_never_authorizes_resolve": "AircraftDesignLibrary.CanPublish(faction, design)" in choices.split("internal static TISpaceShipTemplate Resolve(")[1].split("internal static bool IsCurrent")[0],
    "both_quotes_show_specific_design": "AircraftBlueprintChoices.Label(target)" in refit_ui and "AircraftBlueprintChoices.Label(choices.FirstOrDefault" in station_ui,
    "empty_dropdown_explains_save_requirement": "No available designs. Save an aircraft design first." in refit_ui and "No available designs. Save an aircraft design first." in station_ui,
}
assert all(checks.values()), [name for name, passed in checks.items() if not passed]
out = root / "work/update-0121/blueprint-selection-audit.json"
out.parent.mkdir(parents=True, exist_ok=True)
out.write_text(json.dumps({"passed": len(checks), "checks": checks, "gameCodeExecuted": False,
    "scope": "source integration and transaction invariants; runtime UI testing remains user-owned"}, indent=2), encoding="utf-8")
print(json.dumps({"passed": len(checks), "report": str(out)}))
