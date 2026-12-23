"""Create a fresh 0.12.0 test copy from the audited, never-modded source.

No native ship/fleet/module states or inventory ledgers are fabricated here.
A tightly gated one-shot runtime setup creates them through native APIs.
"""
import argparse
import copy
import gzip
import hashlib
import json
import math
from pathlib import Path

from prepare_test_save import (PROJECT, PART_FIELDS, RESOURCE_FLOORS, CARRIER_PARTS,
    read_json, digest, entries, walk, reference_audit, template_index, audit_native_dependencies)

TEST_ID='CO_TEST_FRESH_0120'
AIRCRAFT_NAMES=('Kestrel','Falcon','Osprey','Eagle')
COMPARISON_HULLS=('Battleship','Dreadnought','Titan')
BASELINE_SHA='f140871d7abf108d8168d8b3da36e2a23ad7b0782940c83ce77b7c9829cc1d9b'
GAME=Path(r'C:\Program Files (x86)\Steam\steamapps\common\Terra Invicta')
BASELINE=Path.home()/'Documents/My Games/TerraInvicta/Saves/humanfirst_vanilla.gz'
AI_FACILITIES=(
    {'factionId':4715,'factionName':'AppeaseCouncil','habId':58529,'powerSlot':58554,'airportSlot':58555},
    {'factionId':4717,'factionName':'EscapeCouncil','habId':18093,'powerSlot':18114,'airportSlot':18113},
)
REFIT_PARTS=('CO_FighterPegasusDrivex1','CO_FighterMoltenCoreFissionReactorIII')


def eligible(project, faction):
    restriction=project.get('factionPrereq')
    return not restriction or restriction==faction or (isinstance(restriction,list) and faction in restriction)


def make_aircraft(prototype, recipe, hull):
    d=copy.deepcopy(prototype)
    tier=recipe['tier']
    d.update(factionName='DestroyCouncil',hullName=recipe['hullId'],driveName=recipe['driveId'],
        powerPlantName=recipe['powerPlantId'],radiatorName=recipe['radiatorId'],
        propellantTanks=recipe['propellantTanks'],refitIteration=1,role='SS_Interceptor',
        hasDisplayName=True,_unnormalizedCombatValue=0.0,hullAppearanceIndex=0,
        hideInSkirmish=False,isIncompleteDesign=False,nation=None,dataName=TEST_ID+'_FighterT'+str(tier),
        friendlyName=None,referenceAlias=None,localizationAlias=None,disable=False,scenarioTags=None,
        _displayName=AIRCRAFT_NAMES[tier-1])
    for facing in ('nose','lateral','tail'):
        d[facing+'Armor']={'materialName':recipe['armorId'],'armorValue':recipe['armorPoints'][facing]}
    d['fireModeTemplateEntries']=[]
    for key,typ,field in [('utilities','Utility','moduleTemplateEntries'),
                          ('hullWeapons','HullHardPoint','hullWeaponTemplateEntries'),
                          ('noseWeapons','NoseHardPoint','noseWeaponTemplateEntries')]:
        slots=[i for i,s in enumerate(hull['shipModuleSlots']) if s['moduleSlotType']==typ]
        assert len(slots)>=len(recipe[key])
        d[field]=[{'moduleName':part,'slot':slot} for part,slot in zip(recipe[key],slots)]
        # Native DefaultFireMode is used when no saved override exists.
    return d


def main():
    p=argparse.ArgumentParser(description=__doc__)
    p.add_argument('--source',type=Path,default=BASELINE)
    p.add_argument('--output',type=Path,default=PROJECT/'work/test-setup/CO_TEST_FRESH_0120_2045-07-08.gz')
    args=p.parse_args()
    source,output=args.source.resolve(),args.output.resolve()
    assert source!=output and output.parent==(PROJECT/'work/test-setup').resolve()
    assert not output.exists() and not output.with_suffix('.report.json').exists(), 'Refusing to overwrite existing generated copy'
    assert digest(source)==BASELINE_SHA,'Only the previously audited pristine source is accepted'
    original=read_json(source)
    assert 'CarrierOperationsInventory' not in original and 'CarrierOperationsFreshTest' not in original
    assert not any(isinstance(v,str) and v.startswith('CO_') for path,v in walk(original))
    assert not entries(original,'TISpaceCombatState') and not entries(original,'TISpaceCombatProjectileState')
    before_refs,before_events=reference_audit(original)
    native,skipped=template_index(GAME/'TerraInvicta_Data/StreamingAssets/Templates',True)
    co,_=template_index(PROJECT/'content/dev/Templates')
    # Native identifiers are scoped by template class. Titan also names a
    # celestial body, so its hull unlock must not use the flat template index.
    native_hulls={x['dataName']:x for x in read_json(GAME/'TerraInvicta_Data/StreamingAssets/Templates/TIShipHullTemplate.json')}
    dependencies=audit_native_dependencies(original,native)
    combined={**native,**co}
    project_templates={x['dataName']:x for folder in [GAME/'TerraInvicta_Data/StreamingAssets/Templates',PROJECT/'content/dev/Templates']
                       for x in read_json(folder/'TIProjectTemplate.json')}
    techs={x['dataName']:x for x in read_json(GAME/'TerraInvicta_Data/StreamingAssets/Templates/TITechTemplate.json')}
    recipes=read_json(PROJECT/'content/dev/Configuration/aircraft-design-examples.json')['designs']
    # Two baseline fighters exercise the newly corrected nose-cannon artwork.
    for recipe in recipes:
        if recipe['tier'] in (1,2): recipe['noseWeapons']=['CO_Fighter40mmNoseAutocannon']
    requested=set(CARRIER_PARTS)|{'CO_AviationCommandBridge','HeavyFusionReactorFarm','Spaceworks',
        'MediaCenter','CommunicationsHub','CO_SurfaceAirbaseT1','CO_SurfaceAirbaseT2','CO_SurfaceAirbaseT3',
        'Battleship','Dreadnought','Titan',
        'CO_OrbitalAirbaseT1','CO_OrbitalAirbaseT2','CO_OrbitalAirbaseT3'}
    requested.update(REFIT_PARTS)
    for r in recipes:
        requested.update(r[k] for k in ('hullId','driveId','powerPlantId','radiatorId','armorId'))
        for key in ('utilities','hullWeapons','noseWeapons'): requested.update(r[key])
    projects={n for n,t in project_templates.items() if n.startswith('CO_') and eligible(t,'DestroyCouncil')}
    requested_templates=[native_hulls[n] if n in COMPARISON_HULLS else combined[n] for n in requested]
    projects.update(t['requiredProjectName'] for t in requested_templates if t.get('requiredProjectName'))
    closure=[]
    visiting=set()
    def require(name):
        if name in closure:return
        assert name not in visiting,('cycle',name)
        visiting.add(name)
        t=project_templates.get(name,techs.get(name))
        assert t is not None,('unknown prereq',name)
        assert eligible(t,'DestroyCouncil'),('foreign faction prerequisite',name)
        for prereq in t.get('prereqs',[]):require(prereq)
        visiting.remove(name);closure.append(name)
    for name in sorted(projects):require(name)
    d=copy.deepcopy(original)
    f=next(r['Value'] for r in entries(d,'TIFactionState') if r['Key']['value']==4712)
    assert f['templateName']=='DestroyCouncil'
    metadata=entries(d,'TIMetadataState')[0]['Value']
    gv=entries(d,'TIGlobalValuesState')[0]['Value']
    assert metadata['playedWithMods'] is False and gv['moddingUsedAnytime'] is False
    assert gv['latestSaveVersion']=='1.0.53b'
    research=entries(d,'TIGlobalResearchState')[0]['Value']
    active={t['techTemplateName']:t for t in research['techProgress']}
    added_projects=[];added_techs=[];deferred=[];effects=[];resource_grants=[]
    for name in closure:
        if name in project_templates:
            if name in f['finishedProjectNames']:continue
            t=project_templates[name]
            assert not any(t.get(k) for k in ('oneTimeGlobally','repeatable','effects','orgGranted')),('project side effects',name)
            assert not any(x['projectTemplateName']==name for x in f['currentProjectProgress']),('active project',name)
            f['finishedProjectNames'].append(name);added_projects.append(name)
            for grant in t.get('resourcesGranted',[]):
                assert grant['resource'] in f['resources'] and math.isfinite(grant['value'])
                f['resources'][grant['resource']]+=grant['value']
                resource_grants.append({'project':name,**grant})
        elif name not in research['finishedTechsNames']:
            if name in active:
                active[name]['accumulatedResearch']=max(active[name]['accumulatedResearch'],float(techs[name]['researchCost']))
                deferred.append(name)
            else:
                # Complete through the native runtime grant, including all effects,
                # project unlock callbacks and resource/stat cache refreshes.
                added_techs.append(name)
                if techs[name].get('effects'):effects.append({'name':name,'effects':techs[name]['effects']})
    for key in ('availableProjectNames','missedProjects','hiddenProjects','favoredProjects'):
        f[key]=[n for n in f[key] if n not in added_projects]
    for resource,floor in RESOURCE_FLOORS.items():
        assert isinstance(f['resources'][resource],(int,float)) and math.isfinite(f['resources'][resource])
        f['resources'][resource]=max(f['resources'][resource],floor)
    new_designs=[make_aircraft(f['shipDesigns'][0],r,combined[r['hullId']]) for r in recipes]
    old_design_ids={x['dataName'] for x in f['shipDesigns']}
    assert all(x['dataName'] not in old_design_ids for x in new_designs)
    f['shipDesigns'].extend(new_designs)
    f['shipDesignCount']+=len(new_designs)
    for design in new_designs:
        for path,value in walk(design):
            if path and path[-1] in PART_FIELDS and value: assert value in combined,(path,value)
        for field in ('moduleTemplateEntries','hullWeaponTemplateEntries','noseWeaponTemplateEntries'):
            for item in design[field]:
                req=combined[item['moduleName']].get('requiredProjectName')
                assert not req or req in f['finishedProjectNames']
    metadata['playedWithMods']=True;gv['moddingUsedAnytime']=True
    # AI fixtures stay entirely inside the gated marker; native AI records are
    # byte-for-byte unchanged offline. Their normal planner designs/procures.
    ai_requested={'HeavyFusionReactorFarm','CO_OrbitalAirbaseT1','CO_LightCarrier','CO_HangarT1'}
    for recipe in recipes[:2]:
        ai_requested.update(recipe[k] for k in ('hullId','driveId','powerPlantId','radiatorId','armorId'))
        for key in ('utilities','hullWeapons','noseWeapons'):ai_requested.update(recipe[key])
    ai_closure=[]
    def require_ai(name):
        if name in ai_closure:return
        spec=project_templates.get(name,techs.get(name));assert spec is not None
        assert not spec.get('factionPrereq'),('AI fixture grants only common research',name)
        for prereq in spec.get('prereqs',[]):require_ai(prereq)
        ai_closure.append(name)
    for name in sorted(ai_requested):
        if combined[name].get('requiredProjectName'):require_ai(combined[name]['requiredProjectName'])
    ai_requests=[]
    for identity in AI_FACILITIES:
        ai=next(r['Value'] for r in entries(original,'TIFactionState') if r['Key']['value']==identity['factionId'])
        assert ai['templateName']==identity['factionName']
        ai_projects=[n for n in ai_closure if n in project_templates and n not in ai['finishedProjectNames']]
        for name in ai_projects:
            spec=project_templates[name]
            assert name in f['finishedProjectNames'] and eligible(spec,ai['templateName'])
            assert not any(spec.get(k) for k in ('oneTimeGlobally','repeatable','orgGranted')),('AI project side effects',name)
            assert not any(p['projectTemplateName']==name for p in ai['currentProjectProgress']),('AI active research collision',name)
        for name in ai_closure:
            if name in techs:assert name in research['finishedTechsNames'] or name in added_techs or name in deferred,('AI global prereq',name)
        ai_requests.append({**identity,'projects':ai_projects,'resourceFloors':{
            'Money':20000,'Water':5000,'Volatiles':5000,'Metals':5000,'NobleMetals':1000,'Fissiles':500}})
    d['CarrierOperationsFreshTest']={'schema':2,'testId':TEST_ID,'sourceSha256':BASELINE_SHA,'factionId':4712,'stationId':106475,
        'techsToGrant':added_techs,'aiFactions':ai_requests}
    # Every existing state object, native identifier, reference and old design stays intact.
    after_refs,after_events=reference_audit(d)
    assert before_events==after_events
    baseline_f=next(r['Value'] for r in entries(original,'TIFactionState') if r['Key']['value']==4712)
    verify=copy.deepcopy(d)
    vf=next(r['Value'] for r in entries(verify,'TIFactionState') if r['Key']['value']==4712)
    for key in ('finishedProjectNames','availableProjectNames','missedProjects','hiddenProjects','favoredProjects','resources','shipDesigns','shipDesignCount'):
        vf[key]=copy.deepcopy(baseline_f[key])
    entries(verify,'TIGlobalResearchState')[0]['Value']=copy.deepcopy(entries(original,'TIGlobalResearchState')[0]['Value'])
    entries(verify,'TIMetadataState')[0]['Value']['playedWithMods']=False
    entries(verify,'TIGlobalValuesState')[0]['Value']['moddingUsedAnytime']=False
    del verify['CarrierOperationsFreshTest']
    assert verify==original,'Unexpected change outside approved test fields'
    encoded=(json.dumps(d,ensure_ascii=False,indent=2,allow_nan=True)+'\n').encode('utf-8-sig')
    assert any('"gameTimeString"' in line for line in encoded.decode('utf-8-sig').splitlines()[:200])
    assert digest(source)==BASELINE_SHA
    output.parent.mkdir(parents=True,exist_ok=True)
    with output.open('xb') as dest:
        with gzip.GzipFile(filename='',mode='wb',fileobj=dest,mtime=0) as z:z.write(encoded)
    assert read_json(output)==d and reference_audit(read_json(output))[1]==before_events
    report={'source':str(source),'sourceSha256':BASELINE_SHA,'sourceUnchanged':digest(source)==BASELINE_SHA,
        'output':str(output),'outputSha256':digest(output),'date':metadata['gameTimeString'],
        'nativeDependencies':dependencies,'unrelatedNativeJsonFilesSkipped':skipped,
        'addedProjects':added_projects,'nativeGrantTechOnLoad':added_techs,'nativeCompletionDeferredTechs':deferred,
        'researchEffectsAppliedByNativeGrantOnLoad':effects,'projectResourceGrants':resource_grants,'seedDesigns':new_designs,
        'excludedForeignProjects':[n for n,t in project_templates.items() if n.startswith('CO_') and not eligible(t,'DestroyCouncil')],
        'beforeReferences':before_refs,'afterReferences':after_refs,'referenceSequenceIdentical':True,
        'nativeStatesAddedOffline':0,'carrierInventoryAddedOffline':False,'existingNativeFieldsPreserved':True,
        'runtimeSetup':'FreshTestSetup uses native facility completion, design publication, quoting and paid shipyard queues; six carrier queues use 0.5-day test construction. Airport inventory is created by StationHangars.Quote/Start with real resource payment, then only this marked fixture finishes paid jobs immediately through ServiceWork.AdvanceDay. Old equipped Osprey snapshots precede publication of a legal changed-reactor standard. Native AI factions remain unchanged offline; runtime grants common projects in prerequisite order and modest resource floors, then their normal AI performs its own design/procurement. The marker is consumed after successful setup; ordinary campaigns are unaffected.',
        'runtimeFacilityGrants':[
            {'habId':106475,'hab':'Rainier空间站','HeavyFusionReactorFarm':3,'Spaceworks':6,'airport':'CO_OrbitalAirbaseT3',
             'MediaCenter':1,'existingFactory':'NanofacturingComplex','existingOrbitDebris':50,'readyAircraft':24,'capacity':32,'freeBerths':8},
            {'habId':106502,'hab':'材料科学空间站','HeavyFusionReactorFarm':1,'airport':'CO_OrbitalAirbaseT1','stocked':False,'purpose':'Empty airport for normal per-aircraft production testing'},
            {'habId':106313,'hab':'社科空间站','HeavyFusionReactorFarm':1,'airport':'CO_OrbitalAirbaseT2',
             'CommunicationsHub':1,'existingFactory':'NanofacturingComplex','existingOrbitDebris':3,'readyAircraft':8,'capacity':16,'freeBerths':8},
            {'habId':9895,'hab':'Fuji基地（月球）','HeavyFusionReactorFarm':1,'airport':'CO_SurfaceAirbaseT3'},
            {'habId':9951,'hab':'Kosciuszko基地（月球）','HeavyFusionReactorFarm':1,'airport':'CO_SurfaceAirbaseT1'},
            {'habId':125902,'hab':'Koyo Zom基地（水星）','HeavyFusionReactorFarm':1,'airport':'CO_SurfaceAirbaseT3'},
            {'habId':125767,'hab':'Kinugasa基地（水星）','HeavyFusionReactorFarm':1,'airport':'CO_SurfaceAirbaseT2'},
            {'habId':130950,'hab':'Olympus空间站','HeavyFusionReactorFarm':1,'airport':'CO_OrbitalAirbaseT2',
             'existingFactory':None,'existingOrbitDebris':0}],
        'runtimeShips':[
            {'name':'Argus','hull':'CO_LightCarrier'}, {'name':'Hermes','hull':'CO_LightAviationWarship'},
            {'name':'Ark Royal','hull':'CO_FleetCarrier'}, {'name':'Furious','hull':'CO_AviationBattleship'},
            {'name':'Audacious','hull':'CO_Supercarrier'}, {'name':'Glorious','hull':'CO_AviationCapitalShip'}],
        'runtimeComparisonBlueprints':[
            {'name':'Vanguard','hull':'Battleship'}, {'name':'Dreadnought','hull':'Dreadnought'}, {'name':'Leviathan','hull':'Titan'}],
        'stockedAirportModules':[106485,106323,9914,9970,125911,125776,130959],
        'airportStockingRule':'Use the highest compatible aircraft standard through paid production; Rainier has 24/32 and Social Science 8/16 ready, leaving receiving berths. Other 5 stocked airports fill capacity; module 106512 stays empty. No free aircraft inventory is fabricated offline. Existing paid jobs are resumed.',
        'runtimeAircraftRefit':{'old':'CO_TEST_FRESH_0120_FighterT3','new':'CO_TEST_FRESH_0120_FighterT3_Refit',
            'name':'Osprey Refit','drive':REFIT_PARTS[0],'powerPlant':REFIT_PARTS[1],
            'changedReactorClass':combined[recipes[2]['powerPlantId']]['powerPlantClass']+' to '+combined[REFIT_PARTS[1]]['powerPlantClass'],'addedFuelTanks':1,'addedNoseArmor':1,
            'oldStockHosts':['Ark Royal','Furious','Audacious','Social Science airport'],
            'nativeCanPublishRequired':True},
        'runtimeCarrierRefits':[
            {'name':'Argus Refit','change':'Same hangars, plus 2 nose armor; existing aircraft retained'},
            {'name':'Argus Expanded','change':'Same hangars plus one hangar; 4 new empty berths, no free aircraft'},
            {'name':'Argus Upgrade','change':'Replace one starter hangar with advanced hangar; transfer out 4 incompatible aircraft before refitting'}],
        'aiFixtureRequests':ai_requests,'nativeAiStatesChangedOffline':False,
        'testOnlyAcceleratedAircraftJobs':True,
        'limitations':['Generated save has not been loaded in the game.','Test facilities are granted; ships, carried aircraft and airport aircraft are charged by native APIs on load. Only this explicitly marked test copy skips waiting for airport production.','Advance to the next native daily construction update to receive six ships. Comparison ships are blueprints only, with minimal matching equipment for construction-time quotes, not combat balance comparisons.']}
    output.with_suffix('.report.json').write_text(json.dumps(report,ensure_ascii=False,indent=2),encoding='utf-8')
    print(json.dumps({k:report[k] for k in ('output','outputSha256','sourceUnchanged','referenceSequenceIdentical','nativeStatesAddedOffline')},ensure_ascii=False))


if __name__=='__main__':main()
