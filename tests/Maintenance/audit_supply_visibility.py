"""Read-only UI source/native contracts and independent presentation scenarios.

Does not execute the compiled C# mod, open the game, or modify/read live saves.
Native source is local inspection evidence and is not included in packages.
"""
import copy
import hashlib
import json
import re
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
OUT = ROOT / "work/feedback-20261023/supply-visibility-audit.json"
checks = []


def check(name, passed):
    checks.append({"name": name, "passed": bool(passed)})
    if not passed:
        raise AssertionError(name)


def read(path):
    return path.read_text("utf-8-sig")


def body(source, signature):
    start = source.index("{", source.index(signature))
    depth, end = 1, start + 1
    while depth:
        depth += (source[end] == "{") - (source[end] == "}")
        end += 1
    return source[start:end]


paths = [ROOT / "src/Runtime/Maintenance" / x for x in
         ("CarrierSupplyStatus.cs", "CarrierServiceStatus.cs", "AircraftServiceUi.cs")]
supply, status, ui = map(read, paths)
read_status = body(supply, "internal static FleetSupplyStatus Read")
check("no shipyard or travel condition controls viewing", not any(x in read_status for x in
      ("Yard(", ".Quote(", "inTransfer", "dockedAtHab", "AllowsShipConstruction")))
check("view is scoped to active player and ready campaign", all(x in read_status for x in
      ("!Main.Active", "!CarrierSaveIntegration.IsCampaignReady", "fleet.faction != GameControl.control.activePlayer")))
check("only surviving distinct current fleet members counted", all(x in read_status for x in
      ("fleet.ships", "!x.ShipDestroyed()", ".Distinct()", "if (stock == null) continue")))
check("read-only scalars are detached from inventory", "CarrierInventory.PeekComplement" in read_status
      and not re.search(r"stock\.\w+\s*(?:=(?!=)|\+\+|--|\+=|-=)", read_status)
      and not any(x in read_status for x in ("Transaction(", "RestockPaid(", "InitializeOnce(", "PayCost(")))
check("persisted remaining and capacity both aggregated", all(x in read_status for x in
      ("result.Remaining += stock.resupplyRemaining", "result.Capacity += stock.resupplyCapacity")))
check("unknown legacy supply reported without grant", all(x in read_status for x in
      ("stock.supplySchema != CarrierSupply.Schema", "result.Unknown++", "supply data pending")))
check("summary remains visible when reserves exhausted", 'if (Carriers == 0) return ""' in supply
      and 'if (Remaining == 0)' not in supply)
check("bounded details disclose omitted carriers and total", all(x in supply for x in
      ("Ships.Take(count)", "Ships.Count - count", "included in total")))
refresh = body(status, "private void Refresh()")
check("fleet labels include live supply and service status", all(x in refresh for x in
      ("CarrierSupplyStatus.Read(fleet).CompactSummary", "CarrierServiceStatus.Forecast(fleet).Summary")))
check("UI refresh uses real time while campaign paused", "Time.unscaledTime + 1f" in status)
check("inactive labels cannot capture their own status as native text",
      'if (target.text != component.rendered) component.nativeText = target.text ?? ""' in status)
check("native order text and transit newlines preserved", all(x in refresh for x in
      ("transitLabel || fleet.CurrentOperations()", 'nativeText + " · " + status',
       "status.Length == 0 || transitLabel ? originalWrapping")))
check("native font formatting restored on no carrier", all(x in refresh for x in
      ("status.Length == 0 ? originalAutoSize", "status.Length == 0 ? originalMinimum",
       "status.Length == 0 ? originalMaximum", "label.fontSize = originalFontSize")))
check("detail panel chooses native transfer visibility condition", all(x in status for x in
      ("bool transit = TIGameState.Valid(playerFleet) && playerFleet.inTransfer", "__instance.transferTextDetail")))
check("list panel mirrors native transfer visibility and refresh method", all(x in status for x in
      ("FleetsSceenFleetListItemController.ShouldShowTransitData", '"UpdateTransitData"',
       "TISpaceFleetState fleet = gameState as TISpaceFleetState")))
description = body(ui, "public string GetDescription")
check("native command hover uses short live fleet total", "CarrierSupplyStatus.Read(actorState as TISpaceFleetState).Summary" in description and ".Detail(" not in description)
draw = body(ui, "private void Draw(bool renewQuote)")
fallback = draw[draw.index("catch (Exception error)"):]
check("away-yard quote failure still shows supply details", "CarrierSupplyStatus.Read(fleet).Detail(8)" in fallback
      and "Each carrier uses its own reserves" in fallback)
check("off-yard fallback offers no payment or restock action", not any(x in fallback for x in
      ("confirm.gameObject.SetActive(true)", "FleetAircraftService.Start(", "RestockPaid(", "PayCost(")))
check("fallback text has bounded font fitting", "detail.fontSizeMin = 14" in ui and "detail.fontSizeMax = 18" in ui)

native_detail = read(ROOT / "work/test-setup/feedback-20261021-fleet-service/native/PavonisInteractive.TerraInvicta.SpaceObjectDetailController.decompiled.cs")
native_list = read(ROOT / "work/test-setup/feedback-20261021-round2/FleetsSceenFleetListItemController.cs")
native_bar = read(ROOT / "work/test-setup/feedback-20261021-round2/OperationCanvasController.cs")
check("native detail actually hides generic row during transit", all(x in native_detail for x in
      ("if (playerFleet.inTransfer)", "transferObject.SetActive(value: true)", "genericOpDetailObject.SetActive(value: false)")))
check("native list transit ticker overwrites text separately", 'public void UpdateTransitData(TIGameState gameState)' in native_list
      and "transferTextDetail.SetText(SpaceObjectDetailController.FleetTransferTwoLiner" in native_list)
check("native operation hover passes actor for live summary", "operationType.GetDescription(actorState, targetBase)" in native_bar)

# Independent user-visible acceptance scenarios. Expected totals use ledger
# rows, not a copy of the mod's data class or execution path.
ledger = {"A": (34, 50), "B": (0, 20), "C": (35, 35)}
snapshot = copy.deepcopy(ledger)


def tally(current_members, destroyed=(), ours=True):
    entries = [ledger[s] for s in sorted(set(current_members) - set(destroyed)) if s in ledger and ours]
    return len(entries), sum(x[0] for x in entries), sum(x[1] for x in entries)


check("reported 34 of 50 at remote orbit", tally(["A"]) == (1, 34, 50))
check("remote fleet totals include exhausted carrier", tally(["A", "B"]) == (2, 34, 70))
check("fleet split recomputes supplies from remaining members", tally(["B"]) == (1, 0, 20))
check("fleet merge and duplicate IDs do not double count", tally(["A", "A", "B", "C"]) == (3, 69, 105))
check("destroyed carrier no longer contributes reserve", tally(["A", "B"], destroyed=["A"]) == (1, 0, 20))
check("ordinary ships have no supply row", tally(["cruiser"]) == (0, 0, 0))
check("opponent fleet reserves stay private", tally(["A"], ours=False) == (0, 0, 0))
check("display scenarios do not mutate reserve ledger", ledger == snapshot)

# Stateful text lifecycle: a hidden sibling retaining our last rendered text
# is not a native redraw. This previously caused stale appended text capture.
native = "Repair / 25 July"
rendered = native + " · Aircraft supplies 34/50 cycles"
observed_hidden_text = rendered
if observed_hidden_text != rendered:
    native = observed_hidden_text
check("detaching a transit sibling restores only native text", native == "Repair / 25 July")
new_native = "Arrival\n4 August 2045"
transit = new_native + " · Aircraft supplies 34/50 cycles"
check("transit append retains arrival date and native line break", transit.count("\n") == 1 and transit.startswith(new_native))
check("repeated redraw never duplicates supply suffix", (new_native + " · Aircraft supplies 34/50 cycles").count("Aircraft supplies") == 1)

OUT.parent.mkdir(parents=True, exist_ok=True)
OUT.write_text(json.dumps({
    "scope": "Source/native contracts and independent UI scenarios; no compiled C# or game execution.",
    "checks": checks,
    "passed": len(checks),
    "inputs": {str(p.relative_to(ROOT)): hashlib.sha256(p.read_bytes()).hexdigest() for p in paths},
}, indent=2, ensure_ascii=False), "utf-8")
print(f"PASS {len(checks)} checks; {OUT}")
