"""Audit fresh fixture state isolation and current equipment/slot compatibility."""
import json
import sys
from pathlib import Path

ROOT=Path(__file__).resolve().parents[2]
sys.path.insert(0,str(ROOT/'tools'))
from prepare_fresh_test_save import BASELINE,BASELINE_SHA,TEST_ID,GAME,eligible,AIRCRAFT_NAMES,AI_FACILITIES,REFIT_PARTS
from prepare_test_save import read_json,digest,entries,reference_audit,template_index

source=read_json(BASELINE)
path=ROOT/'work/test-setup/CO_TEST_FRESH_0120_2045-07-08.gz'
prepared=read_json(path)
native,_=template_index(GAME/'TerraInvicta_Data/StreamingAssets/Templates',True)
co,_=template_index(ROOT/'content/dev/Templates')
templates={**native,**co}
policy=read_json(ROOT/'content/dev/Configuration/aircraft-equipment.json')['allowedPartIdsByTier']
f=next(x['Value'] for x in entries(prepared,'TIFactionState') if x['Key']['value']==4712)
designs=[x for x in f['shipDesigns'] if x['dataName'].startswith(TEST_ID)]
assert len(designs)==4
checks=0
for d in designs:
    tier=int(d['hullName'][-1]); allowed=set(policy[str(tier)])
    assert d['_displayName']==AIRCRAFT_NAMES[tier-1];checks+=1
    for key in ('driveName','powerPlantName','radiatorName'):
        assert d[key] in allowed and d[key] in templates;checks+=1
    assert d['driveName'].endswith('x1');checks+=1
    hull=templates[d['hullName']]
    used=set()
    for key,typ,mount in [('moduleTemplateEntries','Utility',None),('hullWeaponTemplateEntries','HullHardPoint','OneHull'),('noseWeaponTemplateEntries','NoseHardPoint','OneNose')]:
        for entry in d[key]:
            slot,name=entry['slot'],entry['moduleName'];part=templates[name]
            assert slot not in used and hull['shipModuleSlots'][slot]['moduleSlotType']==typ
            used.add(slot)
            assert name in allowed and (mount is None or part['mount']==mount)
            req=part.get('requiredProjectName')
            assert not req or req in f['finishedProjectNames'];checks+=3
    for armor in ('noseArmor','lateralArmor','tailArmor'):
        assert d[armor]['materialName'] in allowed and d[armor]['armorValue']==0;checks+=1
assert digest(BASELINE)==BASELINE_SHA
assert reference_audit(source)[1]==reference_audit(prepared)[1]
assert 'CarrierOperationsInventory' not in prepared
assert not entries(prepared,'TISpaceCombatState') and not entries(prepared,'TISpaceCombatProjectileState')
for cls in ('TISpaceShipState','TISpaceFleetState','TIHabModuleState','TIHabState'):
    assert entries(source,cls)==entries(prepared,cls);checks+=1
marker=prepared['CarrierOperationsFreshTest']
assert marker['schema']==2 and marker['testId']==TEST_ID and marker['sourceSha256']==BASELINE_SHA
finished=entries(prepared,'TIGlobalResearchState')[0]['Value']['finishedTechsNames']
assert all(n not in finished for n in marker['techsToGrant'])
habitats={r['Key']['value']:r['Value'] for r in entries(source,'TIHabState')}
sectors={r['Key']['value']:r['Value'] for r in entries(source,'TISectorState')}
modules={r['Key']['value']:r['Value'] for r in entries(source,'TIHabModuleState')}
orbits={r['Key']['value']:r['Value'] for r in entries(source,'TIOrbitState')}
facilities={
106475:[(106501,'HeavyFusionReactorFarm'),(106500,'HeavyFusionReactorFarm'),(106499,'HeavyFusionReactorFarm'),
        *[(i,'Spaceworks') for i in (106498,106496,106495,106494,106493,106486)],(106485,'CO_OrbitalAirbaseT3'),(106484,'MediaCenter')],
106502:[(106513,'HeavyFusionReactorFarm'),(106512,'CO_OrbitalAirbaseT1')],
106313:[(106324,'HeavyFusionReactorFarm'),(106323,'CO_OrbitalAirbaseT2'),(106331,'CommunicationsHub')],
9895:[(9913,'HeavyFusionReactorFarm'),(9914,'CO_SurfaceAirbaseT3')],
9951:[(9969,'HeavyFusionReactorFarm'),(9970,'CO_SurfaceAirbaseT1')],
125902:[(125910,'HeavyFusionReactorFarm'),(125911,'CO_SurfaceAirbaseT3')],
125767:[(125775,'HeavyFusionReactorFarm'),(125776,'CO_SurfaceAirbaseT2')],
130950:[(130958,'HeavyFusionReactorFarm'),(130959,'CO_OrbitalAirbaseT2')]}
for habid,assignments in facilities.items():
    hab=habitats[habid]
    assert hab['faction']['value']==4712 and not hab['inCombat'] and hab['tier']==3;checks+=1
    assert sum('Airbase' in t for _,t in assignments)==1;checks+=1
    for slot,template in assignments:
        assert not modules[slot]['templateName'] and sectors[modules[slot]['sector']['value']]['hab']['value']==habid;checks+=1
        assert template in templates and templates[template].get('tier',0)<=3;checks+=1
        kind=templates[template].get('habType','Any')
        assert kind in ('Any',hab['habType']);checks+=1
airport_types={template for assignments in facilities.values() for _,template in assignments if 'Airbase' in template}
assert airport_types=={'CO_'+location+'AirbaseT'+str(tier) for location in ('Orbital','Surface') for tier in (1,2,3)};checks+=1
# Native template names are scoped by class: Titan is both a ship hull and
# Saturn's moon. The broad dependency index can select the celestial template.
native_hulls={x['dataName']:x for x in read_json(GAME/'TerraInvicta_Data/StreamingAssets/Templates/TIShipHullTemplate.json')}
comparison_unlocks={}
for hull in ('Battleship','Dreadnought','Titan'):
    spec=native_hulls[hull]
    project=spec['requiredProjectName']
    assert project in f['finishedProjectNames'];checks+=1
    assert not spec['alien'] and not spec['noShipyardBuild'];checks+=1
    assert sum(s['moduleSlotType']=='Utility' for s in spec['shipModuleSlots'])>=2;checks+=1
    assert sum(s['moduleSlotType']=='HullHardPoint' for s in spec['shipModuleSlots'])>=1;checks+=1
    comparison_unlocks[hull]=project
# FreshTestSetup.BuildFrame/BuildComparison use the same established native
# propulsion and armor as the carrier fixtures, two utilities and one-slot PD.
for name in ('FirestarFissionLanternx6','GasCoreFissionReactorVI','LithiumSpray',
             'AdamantaneArmor','QuantumBattery','LithiumHeatSink','PointDefensePhaserTurret'):
    part=native[name]
    project=part.get('requiredProjectName')
    assert not project or project in f['finishedProjectNames'];checks+=1
assert native['PointDefensePhaserTurret']['mount']=='OneHull';checks+=1
assert orbits[4744]['destroyedAssets']==50 and orbits[4743]['destroyedAssets']==3
assert orbits[5587]['destroyedAssets']==0 and not orbits[5587]['interfaceOrbit'];checks+=1
assert modules[106478]['templateName']=='NanofacturingComplex' and modules[106478]['powered'];checks+=1
for p in co.values():
    restriction=p.get('factionPrereq')
    if p['dataName'].startswith('CO_Project_') and not eligible(p,'DestroyCouncil'):
        assert p['dataName'] not in f['finishedProjectNames'];checks+=1

# The AI fixture must not change any native AI record offline. Grants are an
# allowlisted fresh-marker request; native project completion applies effects.
projects={x['dataName']:x for folder in [GAME/'TerraInvicta_Data/StreamingAssets/Templates',ROOT/'content/dev/Templates']
          for x in read_json(folder/'TIProjectTemplate.json')}
techs={x['dataName']:x for x in read_json(GAME/'TerraInvicta_Data/StreamingAssets/Templates/TITechTemplate.json')}
global_available=set(finished)|set(marker['techsToGrant'])
ai_checks=[]
for identity in AI_FACILITIES:
    ai=next(x for x in marker['aiFactions'] if x['factionId']==identity['factionId'])
    assert all(ai[k]==v for k,v in identity.items());checks+=1
    original_f=next(x['Value'] for x in entries(source,'TIFactionState') if x['Key']['value']==ai['factionId'])
    prepared_f=next(x['Value'] for x in entries(prepared,'TIFactionState') if x['Key']['value']==ai['factionId'])
    assert original_f==prepared_f and original_f['templateName']==ai['factionName'];checks+=1
    hab=habitats[ai['habId']]
    assert hab['faction']['value']==ai['factionId'] and hab['tier']==3 and hab['habType']=='Station' and not hab['inCombat'];checks+=1
    for slot in (ai['powerSlot'],ai['airportSlot']):
        assert not modules[slot]['templateName'] and sectors[modules[slot]['sector']['value']]['hab']['value']==ai['habId'];checks+=1
    done=set(original_f['finishedProjectNames'])
    for name in ai['projects']:
        p=projects[name]
        assert name in f['finishedProjectNames'] and eligible(p,ai['factionName']);checks+=1
        assert not any(p.get(k) for k in ('oneTimeGlobally','repeatable','orgGranted'));checks+=1
        assert not any(p['projectTemplateName']==name for p in original_f['currentProjectProgress']);checks+=1
        assert all(n in done if n in projects else n in global_available for n in p.get('prereqs',[])),name;checks+=1
        done.add(name)
    assert all(0<=v<=20000 for v in ai['resourceFloors'].values());checks+=1
    assert 'MissionControl' not in ai['resourceFloors'] and 'Research' not in ai['resourceFloors'];checks+=1
    assert not any(d['dataName'].startswith('CO_') for d in prepared_f['shipDesigns']);checks+=1
    ai_checks.append({'faction':ai['factionName'],'hab':ai['habId'],'airport':ai['airportSlot'],
                      'nativeStateUnchanged':True,'projectPrereqsInOrder':True,'nativeAIDesignProcurement':True})

# Native class values, not friendly names, determine the cross-reactor refit.
drive,plant=(templates[n] for n in REFIT_PARTS)
old=next(d for d in designs if d['hullName']=='CO_FighterT3')
assert drive['requiredPowerPlant']==plant['powerPlantClass']=='Liquid_Core_Fission';checks+=1
assert templates[old['powerPlantName']]['powerPlantClass']!=plant['powerPlantClass'];checks+=1
assert all(n in policy['3'] and templates[n]['requiredProjectName'] in f['finishedProjectNames'] for n in REFIT_PARTS);checks+=1
assert drive['thrust_N']*drive['EV_kps']*1000/(2*drive['efficiency'])/1e9 < plant['maxOutput_GW'];checks+=1
runtime=(ROOT/'src/Runtime/Testing/FreshTestSetup.cs').read_text(encoding='utf-8')
assert 'AircraftDesignLibrary.CanPublish(faction, next)' in runtime and 'next.driveTemplate.IsCompatible(next.powerPlantTemplate)' in runtime;checks+=1
assert runtime.index('StockAirport(facility);')<runtime.index('PublishRefitStandards(faction, drafts[0]);');checks+=1
assert 'facility.Slot == 106485 ? 24 : facility.Slot == 106323 ? 8' in runtime;checks+=1
assert 'Argus Expanded' in runtime and 'Logistics.CarrierRefit.PartRules(next, argus)' in runtime;checks+=1
assert runtime.count('RefreshDesign(next);')==2 and 'design.ReCacheUtilityModules();' in runtime and 'design.dryMass_tons(true);' in runtime and 'design.CacheTemplateValues();' in runtime;checks+=1
assert 'faction.OnProjectComplete(project, -1, true, true)' in runtime;checks+=1
assert 'StationHangars.Start' not in runtime[runtime.index('private static void SetupAi'):runtime.index('private static void CheckModule')];checks+=1
out={'passed':True,'seedEquipmentChecks':checks,'nativeStatesAndReferencesUnchanged':True,
     'oldInventoryOrCombatObjectsCopied':False,'techsCompletedThroughNativeAPI':marker['techsToGrant'],
     'sourceSha256':BASELINE_SHA,'preparedSha256':digest(path),
     'runtimeGameLoadTested':False,'oneAirportPerHab':True,'existingStationDebrisPreserved':True,
     'sixAirportFacilityTypes':True,'mercurySurfaceAirports':[125902,125767],
     'emptyProductionAirportModule':106512,'nativeComparisonBlueprintsUnlocked':True,
     'nativeComparisonHullProjects':comparison_unlocks,
     'samePortCarrierDelivery':'Rainier native paid queues, next daily tick',
     'transferReceptionBerths':{'Rainier':8,'SocialScience':8,'MaterialsScience':8},
     'equippedOldOspreyAndChangedReactorRevisionPrepared':True,
     'refitReactorClass':plant['powerPlantClass'],'aircraftRefitPowerCompatibilityPreflight':True,
     'carrierRefitBlueprints':['Argus Refit','Argus Expanded','Argus Upgrade'],
     'aiFixtures':ai_checks,
     'testFacilitiesPreflightedFromNativeBaseline':facilities}
audit_path=ROOT/'work/update-0120/static-save-audit.json'
audit_path.parent.mkdir(parents=True,exist_ok=True)
audit_path.write_text(json.dumps(out,ensure_ascii=False,indent=2),encoding='utf-8')
print(json.dumps(out,ensure_ascii=False))
