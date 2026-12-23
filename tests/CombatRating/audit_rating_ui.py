"""Read-only description contracts; does not execute the mod or Unity UI."""
from __future__ import annotations
import hashlib
import json
from pathlib import Path
import re

ROOT = Path(__file__).resolve().parents[2]
PATH = ROOT / "src/Runtime/CombatRating/AircraftRatingUi.cs"
SOURCE = PATH.read_text("utf-8-sig")
checks = []


def check(name, passed):
    checks.append({"name": name, "passed": bool(passed)})
    if not passed:
        raise AssertionError(name)


check("three native descriptions extended without a new UI panel", all(s in SOURCE for s in (
    'HarmonyPatch(typeof(TISpaceShipTemplate), "quickSummary")',
    'HarmonyPatch(typeof(TISpaceFleetState), "FleetQuickDescription")',
    'HarmonyPatch(typeof(TIHabState), "BuildShortHabSummary")')) and
    "new GameObject" not in SOURCE and "fontSize" not in SOURCE)
check("all hooks use the shared scoring service", all("AircraftCombatRating.For" + method + "(" in SOURCE
    for method in ("Ship", "Design", "Fleet", "Hab")))
check("description requires campaign and active player ownership", all(s in SOURCE for s in (
    "CarrierSaveIntegration.IsCampaignReady", "GameControl.control != null", "faction == GameControl.control.activePlayer")))
check("fleet and station reject other viewing factions", SOURCE.count("viewingFaction != __instance.faction") == 2)
check("ordinary ships and unbound ordinary designs remain unchanged", "!AircraftRatingUi.Carrier(shipState)" in SOURCE and
    "!CarrierInventory.HasHangars(__instance)" in SOURCE)
check("empty carriers still disclose zero aviation score", "summary.AviationValue >" not in SOURCE and
    "summary.ReadyCount == 0" not in SOURCE and "stock.hangars.Count > 0" in SOURCE)
check("station text only applies to custom hangar stations", "StationHangars.Modules(__instance).Count == 0" in SOURCE)
check("native text retained before appended breakdown", '(original ?? "").TrimEnd() + "\\n\\n" + breakdown' in SOURCE)
check("base aviation and total values shown independently", all(s in SOURCE for s in (
    "summary.BaseValue.ToString", "summary.AviationValue.ToString", "summary.TotalValue.ToString")))
check("available and rated counts distinguish cap", all(s in SOURCE for s in (
    "summary.RatedCount < summary.ReadyCount", "出击数量上限限制", "summary.RatedCount +", "summary.ReadyCount +")))
check("design uses estimate wording", "设计满编估计" in SOURCE and "ForDesign(__instance), true" in SOURCE)
check("nonfinite values do not enter the tooltip", all(s in SOURCE for s in (
    "!Finite(summary.BaseValue)", "!Finite(summary.AviationValue)", "!Finite(summary.TotalValue)",
    "!Single.IsNaN(value)", "!Single.IsInfinity(value)")))
check("read-only presentation has no payment reservation or inventory writes", not any(s in SOURCE for s in (
    "Transaction(", "Quote(", "TryReserve(", "CreateGameState(", "ImportJson(", "PayCost(", ".Commit(")))
check("description exceptions retain native text and log once per area", SOURCE.count("catch (Exception error)") == 3 and
    "if (warned.Add(area))" in SOURCE)

native_sources = {
    "ship": ROOT / "work/design-round3/hangar/TISpaceShipTemplate.cs",
    "fleet": ROOT / "work/carrier-feasibility/payload/TISpaceFleetState.cs",
    "hab": ROOT / "work/design-round3/station/TIHabState.cs",
}
native = {k: p.read_text("utf-8-sig") for k, p in native_sources.items()}
check("ship native summary signature includes optional state", "public string quickSummary(bool obfuscateAlienData, TISpaceShipState shipState" in native["ship"])
check("fleet native summary signature is current", "public string FleetQuickDescription(TIFactionState viewingFaction)" in native["fleet"])
check("station native summary signature is current", "public string BuildShortHabSummary(TIFactionState viewingFaction)" in native["hab"])

out = ROOT / "work/combat-rating-20261027/rating-ui-audit.json"
out.parent.mkdir(parents=True, exist_ok=True)
out.write_text(json.dumps({"checks": checks, "passed": len(checks), "source_sha256": hashlib.sha256(PATH.read_bytes()).hexdigest(),
    "limitation": "Source contracts and native source inspection; no C#/Unity execution or rendered UI validation."},
    ensure_ascii=False, indent=2), encoding="utf-8")
print(f"{len(checks)}/{len(checks)} rating UI checks passed")
