"""Source contracts and independent station ledger scenarios, not C#/Unity execution."""
from __future__ import annotations
import hashlib
import json
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
FILES = {
    "station": "src/Runtime/Stations/StationHangars.cs",
    "lifecycle": "src/Runtime/Stations/StationInventoryLifecycle.cs",
    "ui": "src/Runtime/Stations/StationHangarUi.cs",
    "data": "src/Runtime/Inventory/InventoryData.cs",
    "inventory": "src/Runtime/Inventory/CarrierInventory.cs",
    "service": "src/Runtime/Maintenance/CarrierService.cs",
    "work": "src/Runtime/Maintenance/ServiceWork.cs",
    "recovery": "src/Runtime/Stations/AirportRecoveryLedger.cs",
    "native": "work/design-round3/station/TIHabModuleState.cs",
}
src = {key: (ROOT / path).read_text(encoding="utf-8-sig") for key, path in FILES.items()}
checks = []
def check(name, result, kind="source"):
    checks.append({"name": name, "passed": bool(result), "kind": kind})

s = src["station"]
check("explicit surface and orbital building identities", all(x in s for x in ['"CO_OrbitalAirbaseT" + tier', '"CO_SurfaceAirbaseT" + tier', 'IsSurface(module) == module.hab.IsBase']))
check("station and carrier schemas remain backward compatible", src["data"].count('[JsonProperty(Required = Required.Default)] public string stationModuleId;') == 2)
check("generation metadata optional for old saves", src["data"].count('[JsonProperty(Required = Required.Default)] public string stationGeneration;') == 2)
check("native module slots are persistent objects", 'public void DestroyModule()' in src["native"] and 'SetModuleTemplate(text);' in src["native"])
check("generation includes both dates, owner and habitat", all(x in s for x in ['module.hab.ID + "/" + module.ref_faction.ID', 'module.startBuildDate.Ticks', 'module.completionDate.Ticks']))
check("generation is rechecked on operational inventory", 'complement.stationGeneration == Generation(module)' in s)
check("power determines launch permission", 'Matches(module, owner) && module.active' in s)
check("read-only modules enumeration", 'hab.PresentModules().Where' in s)
check("unsettled flight origins survive stale cleanup", 'Any(a => !String.IsNullOrEmpty(a.deployedBattleId))) continue;' in s)
check("stale generation removes paid jobs and inventory", 'state.serviceJobs.RemoveAll(j => j.shipId == owner.shipId)' in s and 'state.carriers.Remove(owner)' in s)
check("stale station blueprints pruned only without owner", 'state.blueprints.RemoveAll' in s and '!state.carriers.Any(c => c.carrierDesignId == b.designId)' in s)
check("no free rebuild on load", 'Stations.StationHangars.PurgeInvalid(copy)' in src["inventory"] and 'RefreshAircraftPhysics(aircraft.installed, stationFaction)' in src["inventory"])
check("station blueprint bypasses ship design resolution", src["inventory"].index('!String.IsNullOrEmpty(blueprint.stationModuleId)') < src["inventory"].index('faction.shipDesigns.FirstOrDefault(item => item.dataName == blueprint.designId)'))
check("station bound to same paid metadata", 'blueprint.stationGeneration == carrier.stationGeneration' in src["inventory"])
check("station requires campaign and player authority", 'CarrierSaveIntegration.IsCampaignReady' in s and 'module.ref_faction != GameControl.control.activePlayer' in s)
check("building without power cannot start work", 'if (!module.active) throw' in s)
check("combat bombardment and assault cannot start work", 'AirportCombatStatus.IsEngaged(module.hab) || module.hab.underBombardment || module.hab.underAssault' in s)
check("initial tier and research validated", 'tier > Tier(module) + 1' in s and 'AircraftDesignLibrary.CanPublish(faction, design)' in s)
check("frozen design captures native prices and work", 'AircraftDesignLibrary.Snapshot(faction, design)' in s and 'constructionHours = snapshot.ConstructionHours' in s and 'spaceResourceConstructionCost(true, null, true, false, true)' in s)
check("full initial material debit", 'p.Value * quote.Count' in s)
check("initial fleet has real work debt", 'repairHours = design.constructionHours, requiresRebuild = true' in src["recovery"] and 'damage = 1' in src["recovery"])
check("no initial gratis fuel/ammo", 'propellantFraction = 0, ammunitionFraction = 0' in src["recovery"])
check("virtual slots are single four-plane groups", 'capacity / HangarState.Capacity' in src["recovery"] and 'slot = slot, mateSlot = -1' in src["recovery"])
check("payment and commit atomic guard reused", 'CarrierInventory.TransactionWithPayment' in s and 'CompensatedPayment.Run' in s)
check("stale quote refused before transaction", s.index('current.Fingerprint != accepted.Fingerprint') < s.index('CarrierInventory.TransactionWithPayment'))
check("duplicate paid job refused", 'candidate.serviceJobs.Any(j => j.shipId == current.ModuleId)' in s)
check("resource balance rechecked at payment", '!current.Cost.CanAfford(faction)' in s)
check("station jobs excluded from carrier yard scheduler", '!Stations.StationHangars.IsStationJob(x)' in src["service"])
check("station work is independent of shipyard queue", 'WorkStations(module) * perAircraft' in s and 'AircraftConstructionRules.AirportHoursPerDay(Tier(module))' in s and 'nShipyardQueues' not in s)
check("paused work advances accounting day without progress", 'job.lastProcessedDay = day;' in src["work"] and 'if (allocatedHours == 0) return false;' in src["work"])
check("same day cannot double work", 'j.lastProcessedDay < day' in s and 'if (day <= job.lastProcessedDay) return false;' in src["work"])
check("completion removes paid job before report", 'candidate.serviceJobs.Remove(job);' in s and s.index('candidate.serviceJobs.Remove(job);') < s.index('foreach (KeyValuePair<TIHabModuleState, int> delivery in delivered) ReportCompleted('))
check("native notification with habitat destination", 'new NotificationQueueItem' in s and 'gotoGameState = module.hab' in s)
check("UI quote is read only", src["ui"].count('StationHangars.Start(') == 1 and 'private void Pay()' in src["ui"])
check("UI has explicit quote and payment controls", '"查看报价"' in src["ui"] and '"支付并开始"' in src["ui"])
check("UI preserves native font and usable size", 'text.font = native.font' in src["ui"] and 'detail = Label(window.transform, "Details", 18, -102, 684, 306, 18);' in src["ui"] and 'detail.enableAutoSizing = false;' in src["ui"])
check("UI selected module and generation rechecked", 'accepted.Generation == StationHangars.Generation(module)' in src["ui"])
check("runtime skips absent station inventories", 'HasStationInventory(faction.ID.ToString())' in s)
check("hot operational and battle checks avoid inventory deep copies", 'CarrierInventory.PeekComplement(' in s and 'CarrierInventory.Complement(' not in s[:s.index('internal static void PurgeInvalid')])
check("lifecycle changes tombstone both owned records", 'owner.stationGeneration = tombstone' in s and '.stationGeneration = tombstone' in s and '"lost-" + Guid.NewGuid()' in s)
check("capture invalidates even before daily update", 'typeof(TISectorState), "SetFaction"' in src["lifecycle"] and '__state == __instance.faction' in src["lifecycle"])
check("same-template reconstruction invalidates", 'typeof(TIHabModuleState), "InitiateConstructModule"' in src["lifecycle"])
check("emptying and finished teardown invalidate", all('typeof(TIHabModuleState), "' + method + '"' in src["lifecycle"] for method in ('InitializeEmpty', 'CompleteDecommissionModule')))
check("normal upgrades preserve paid inventory; replacements invalidate", 'typeof(TIHabModuleState), "SetModuleTemplate"' in src["lifecycle"] and 'if (__state.Preserve) StationHangars.PreserveUpgrade' in src["lifecycle"] and 'else StationHangars.Invalidate' in src["lifecycle"] and 'next.UpgradesFrom == previous' in s)
check("upgrade completion expands only unpaid placeholders", 'StationHangars.FinishUpgrade(__instance)' in src["lifecycle"] and 'AirportRecoveryLedger.Expand' in s)
check("whole facility recovery is separate from paid construction", 'AirportRecoveryLedger.AdvanceDay(owner' in s and 'ServiceWork.AdvanceDay(owner, job' in s)
check("seven-day recovery never rebuilds or refits for free", 'RecoveryDays = 7' in src["recovery"] and 'aircraft.requiresRebuild || aircraft.pending != null || aircraft.refitHours != 0' in src["recovery"])
check("new generation records own habitat and template identity", 'stationHabId = module.hab.ID.ToString()' in s and 'stationTemplateName = module.moduleTemplate.dataName' in s)
check("native load initialization never invalidates inventory", 'if (!Main.Active || !CarrierSaveIntegration.IsCampaignReady || module == null) return' in s)
check("power toggle and cancellable teardown have no destruction hook", '"SetPowerStatus"' not in src["lifecycle"] and '"BeginDecommissionModule"' not in src["lifecycle"])
check("unsettled invalid station resolves original faction", 'Int32.Parse(complement.factionId' in src["inventory"] and 'RefreshAircraftPhysics(aircraft.installed, stationFaction)' in src["inventory"])
check("notification uses habitat-specific selection delegate", 'SpecialNotificationDelegate.SelectHabNoCamera' in s)

def service_days(count, work_each, workers, paused=(), per_aircraft=24):
    remaining = [float(work_each)] * count
    day = 0
    while sum(remaining) > 1e-8:
        day += 1
        if day in paused:
            continue
        budget = per_aircraft * workers
        for i in range(count):
            used = min(per_aircraft, remaining[i], budget)
            remaining[i] -= used
            budget -= used
    return day

for tier, count, workers, max_aircraft in [(1, 8, 1, 2), (2, 16, 2, 3), (3, 32, 4, 4)]:
    per_aircraft = 24 / (1, .6, .36)[tier - 1]
    expected_days = (16, 10, 6)[tier - 1]
    check(f"tier {tier} capacity", 4 << tier == count, "independent_model")
    check(f"tier {tier} workers", 1 << (tier - 1) == workers, "independent_model")
    check(f"tier {tier} technology ceiling", tier + 1 == max_aircraft, "independent_model")
    check(f"tier {tier} full construction 48h per airframe takes {expected_days} days", service_days(count, 48, workers, per_aircraft=per_aircraft) == expected_days, "independent_model")
    check(f"tier {tier} two paused days do not bank work", service_days(count, 48, workers, (3,4), per_aircraft) == expected_days + 2, "independent_model")
    check(f"surface tier {tier} capacity", 8 << tier == 2 * count, "independent_model")
    # Serial iteration may leave the last airframe below its per-airframe cap
    # on a partial day; more workers never remove that individual time limit.
    check(f"surface tier {tier} doubled workers retain individual daily cap", service_days(2 * count, 48, 2 * workers, per_aircraft=per_aircraft) == (16, 11, 6)[tier - 1], "independent_model")

def matches(record, module):
    return module["exists"] and record["owner"] == module["owner"] and record["generation"] == module["generation"]
record = {"owner": "humanity", "generation": "slot123/templateT2/start100/complete200"}
module = dict(record, exists=True, powered=True)
check("powered-off inventory retained", matches(record, dict(module, powered=False)), "independent_model")
check("replacement at same slot loses old inventory", not matches(record, dict(module, generation="slot123/templateT2/start300/complete400")), "independent_model")
check("captured slot does not grant former owner aircraft", not matches(record, dict(module, owner="protectorate")), "independent_model")
check("destroyed station loses stored inventory", not matches(record, dict(module, exists=False)), "independent_model")
tombstoned = dict(record, generation="lost-permanent")
check("same-day capture and recapture cannot revive tombstoned inventory", not matches(tombstoned, module), "independent_model")
check("same-clock same-template rebuild cannot revive tombstoned inventory", not matches(tombstoned, dict(module, generation=record["generation"])), "independent_model")

result = {"passed": sum(c["passed"] for c in checks), "failed": sum(not c["passed"] for c in checks),
          "checks": checks, "limitation": "Source contracts and independent models only. No C# execution, save load, live UI or tactical battle.",
          "inputs": {path: hashlib.sha256((ROOT/path).read_bytes()).hexdigest() for path in FILES.values()}}
out = ROOT / "work/station-20261027/inventory-audit.json"
out.parent.mkdir(parents=True, exist_ok=True)
out.write_text(json.dumps(result, ensure_ascii=False, indent=2), encoding="utf-8")
print(json.dumps({"passed": result["passed"], "failed": result["failed"], "failures": [c["name"] for c in checks if not c["passed"]]}))
raise SystemExit(bool(result["failed"]))
