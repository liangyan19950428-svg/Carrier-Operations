"""Read-only assertions about the decompiled installed-game entry points.
These do not execute Harmony, Unity, the game DLL, or a battle.
"""
import json
import hashlib
from pathlib import Path

root = Path(__file__).resolve().parents[2]
combat = (root / "work/carrier-feasibility/sto/TISpaceCombatState.cs").read_text(encoding="utf-8-sig")
manager = (root / "work/design-round3/launch/SpaceCombatManager.cs").read_text(encoding="utf-8-sig")
ship = (root / "work/deployment/TISpaceShipState.cs").read_text(encoding="utf-8-sig")
fleet = (root / "work/carrier-feasibility/payload/TISpaceFleetState.cs").read_text(encoding="utf-8-sig")
visual = (root / "work/deployment/FleetVisController.cs").read_text(encoding="utf-8-sig")
strategy = (root / "work/deployment/StrategyShipController.cs").read_text(encoding="utf-8-sig")
controller = (root / "work/design-round3/launch/CombatShipController.cs").read_text(encoding="utf-8-sig")

def section(text, start, end):
    return text.split(start, 1)[1].split(end, 1)[0]

checks = []
def check(name, condition):
    assert condition, name
    checks.append({"name": name, "passed": True})

bids = section(combat, "public void SetRequiresBidding()", "public static bool OnTieBid")
check("national STO spawns before pursuit bidding", bids.index("CreateFighterGameStates") < bids.index("CacheCombatValues"))
pre = section(combat, "public void HandlePrecombat()", "public void SetPrecombatDuration")
check("precombat consumes fleet delta v", "ship.ConsumeDeltaV(num)" in pre)
handoff = section(manager, "private void OnPrecombatComplete(", "public void AutoresolveRejected()")
check("precombat precedes manual and automatic simulation",
      handoff.index("HandlePrecombat") < handoff.index("Autoresolve()") and handoff.index("HandlePrecombat") < handoff.index("StartCombat()"))
end = section(combat, "public void EndCombatForStrategyGame(", "public void CancelCombat()")
check("cleanup shared by strategy combat settlement", "CleanUpFighterGameStates();" in end)
check("fleet restoration and postcombat precede native fighter cleanup",
      end.index("preservedFleetCompositions") < end.index("item9.PostCombat") < end.index("CleanUpFighterGameStates"))
check("native cleanup precedes battle archive", end.index("CleanUpFighterGameStates") < end.index("ArchiveState()"))
check("cancel omits native fighter cleanup",
      "CleanUpFighterGameStates" not in section(combat, "public void CancelCombat()", "public TIGameState GetLocation"))
check("native ship MC clamps to one", "missionControlConsumption = Mathf.Max(missionControlConsumption, 1);" in ship)
check("simulation copies MC back to original", "missionControlConsumption = shipToCopy.missionControlConsumption;" in ship)
add = section(fleet, "public void AddShipsToFleet(", "private void ForceIconResourceReset")
check("native fleet add handles membership and formation",
      "AddShipToFleet" in add and "ResetFormation" in add and "TeleportAllToFormation" in add)
check("native fleet add does not create ship visualizers", "CreateVisualizer" not in add and "StrategyShipController" not in add)
check("exact native per-ship visual initialization available",
      "gameObject.AddComponent<StrategyShipController>().Initialize(shipPrefab, ship, this);" in visual)
check("strategy controller binds ship visualizer", "ShipState.CreateVisualizer(VisController);" in strategy)
check("manual combat requires existing visualizer", "if (ShipState.visualizerLink == null)" in controller)
check("native automatic result applies then settles",
      "simulatedShip.OriginalShip.BecomeCopyOf(simulatedShip.CopyShip);" in combat and
      "EndCombatForStrategyGame(SimulatedCombat.ElapsedTime_s);" in combat)
check("native armor integrity includes chipped armor",
      "return (float)armorValue * (1f - chippedPct) / (float)maxArmor;" in ship)
deployment = (root / "src/Runtime/Deployment/CarrierDeployment.cs").read_text(encoding="utf-8-sig")
check("sortie damage includes worn armored facings only",
      "if (armor.maxArmor > 0)" in deployment and
      "damage = Mathf.Max(damage, 1f - armor.GetArmorIntegrity());" in deployment)
backend = (root / "src/Runtime/Inventory/InventoryDeploymentBackend.cs").read_text(encoding="utf-8-sig")
transfer = (root / "src/Runtime/Inventory/HangarTransfer.cs").read_text(encoding="utf-8-sig")
check("rescue searches physical vacancies before rebuild placeholders",
      "for (int pass = 0; pass < 2 && !transferred; pass++)" in backend and
      "pass == 1, storedIds, paidTargets" in backend and
      transfer.index("receiver.aircraft.Count < HangarState.Capacity") <
      transfer.index("if (!allowRebuildReplacement)"))
check("rescue protects active service jobs and paid target aircraft",
      "servicedCarriers.Contains(shipId)" in backend and
      "!paidAircraftIds.Contains(placeholder.aircraftId)" in transfer)
check("replacement accepts only destroyed undeployed placeholders",
      "placeholder.requiresRebuild && String.IsNullOrEmpty(placeholder.deployedBattleId)" in transfer)
check("rescue keeps exact survivor object and checks identity uniqueness",
      "hangar.aircraft[destination] = survivor.Item1;" in backend and
      "storedIds.Add(survivor.Item1.aircraftId);" in backend and
      "existingAircraftIds.Contains(survivor.aircraftId)" in transfer)
inputs = [
    "work/carrier-feasibility/sto/TISpaceCombatState.cs",
    "work/design-round3/launch/SpaceCombatManager.cs",
    "work/deployment/TISpaceShipState.cs",
    "work/carrier-feasibility/payload/TISpaceFleetState.cs",
    "work/deployment/FleetVisController.cs",
    "work/deployment/StrategyShipController.cs",
    "work/design-round3/launch/CombatShipController.cs",
]
dll = Path("C:/Program Files (x86)/Steam/steamapps/common/Terra Invicta/TerraInvicta_Data/Managed/Assembly-CSharp.dll")
output = {
    "scope": "static source assertions only; no runtime/game execution",
    "passed": len(checks), "checks": checks,
    "assembly": {"path": str(dll), "sha256": hashlib.sha256(dll.read_bytes()).hexdigest()},
    "local_inputs_not_distributed": [
        {"path": path, "sha256": hashlib.sha256((root / path).read_bytes()).hexdigest()}
        for path in inputs
    ],
}
Path(__file__).with_name("native-path-audit.json").write_text(json.dumps(output, ensure_ascii=False, indent=2), encoding="utf-8")
print(f"{len(checks)} native-source path assertions passed (static only).")
