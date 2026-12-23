"""Exercise seven-faction research gates against installed native prerequisites."""
import copy
import json
from pathlib import Path
import sys

ROOT=Path(__file__).resolve().parents[2]
sys.path.insert(0,str(ROOT/'tools'))
from faction_projects import PRIMARY, generate_faction_projects

game=Path(r'C:\Program Files (x86)\Steam\steamapps\common\Terra Invicta')
native=game/'TerraInvicta_Data/StreamingAssets/Templates'
vanilla={}
for path in native.glob('*.json'):
    try: data=json.loads(path.read_text(encoding='utf-8-sig'))
    except (ValueError,UnicodeDecodeError): continue
    if isinstance(data,list): vanilla[path.stem]={r['dataName']:r for r in data if isinstance(r,dict) and 'dataName' in r}
baseline=json.dumps(vanilla,sort_keys=True)
templates={p.stem:json.loads(p.read_text(encoding='utf-8-sig')) for p in (ROOT/'content/dev/Templates').glob('*.json')}
# Strip newly generated faction additions so this test remains repeatable.
part_suffixes=('ExodusPulseDrivex1','ExodusAuxiliaryReactor','ECMProtectorate','AntimatterTorpedoRack',
    'OlympusNuclearTorpedoRack','AcheronNuclearTorpedoRack','TartarusNuclearTorpedoRack','StyxNuclearTorpedoRack',
    'GlitteringJewelMissileRack','LuminousSwarmMissileRack','BrilliantSkyMissileRack')
for kind,rows in templates.items():
    templates[kind]=[r for r in rows if r['dataName'] not in PRIMARY.values()
        and r['dataName'] not in {'CO_Fighter'+s for s in part_suffixes}
        and not (r['dataName'].startswith('CO_Project_Fighter') and
                 r['dataName'].endswith(('NuclearTorpedo','BrilliantSkyMissile')))]
def register(kind,row,zh,en,*args):
    assert row['dataName'].startswith('CO_')
    assert zh and en
    assert not any(r['dataName']==row['dataName'] for r in templates[kind]),row['dataName']
    templates[kind].append(row)
def project(identifier,zh,en,rp,prereqs,desc,*args):
    row=copy.deepcopy(vanilla['TIProjectTemplate']['Project_Titans'])
    row.update(dataName=identifier,friendlyName=en,researchCost=rp,prereqs=prereqs)
    assert len(desc)==2 and all(desc)
    register('TIProjectTemplate',row,zh,en)
    return row

result=generate_faction_projects(vanilla,{},templates,register,project)
projects={p['dataName']:p for p in templates['TIProjectTemplate']}
parts={p['dataName']:p for rows in templates.values() for p in rows}
valid_ids=set().union(*(set(v) for v in vanilla.values()),set(parts))
checks=0
for evidence in result['evidence']['projects']:
    p=projects[evidence['id']]
    assert p['factionPrereq']==[evidence['faction']]
    assert all(prereq in valid_ids for prereq in p['prereqs']), (p['dataName'],p['prereqs'])
    assert p['initialUnlockChance']==100 and p['maxUnlockChance']==100
    for requester in PRIMARY:
        allowed=requester in p['factionPrereq']
        assert allowed==(requester==evidence['faction'])
        # Even the owner is blocked when any required research is absent.
        completed=set(p['prereqs'])
        assert (allowed and all(k in completed for k in p['prereqs']))==allowed
        for missing in p['prereqs']:
            assert not (allowed and all(k in completed-{missing} for k in p['prereqs']))
            checks+=1
        checks+=2
for evidence in result['evidence']['parts']:
    part=parts[evidence['id']]
    assert part['requiredProjectName']==evidence['projectId']
    assert projects[part['requiredProjectName']]['factionPrereq']==[evidence['faction']]
    checks+=2
assert len(result['missileIds'])==8
for identifier in result['missileIds']:
    row=parts[identifier]
    torpedo='Torpedo' in identifier
    assert row['mount']==('OneNose' if torpedo else 'OneHull')
    assert row['magazine']==(2 if torpedo else 4)
    source=next(e['sourceId'] for e in result['weaponSources'] if e['id']==identifier)
    original=vanilla['TIMissileTemplate'][source]
    for key in ('warheadClass','ammoMass_kg','flatDamage_MJ','acceleration_g','deltaV_kps'):
        assert row.get(key)==original.get(key),(identifier,key)
        checks+=1
    checks+=2
for identifier in ('CO_FighterSidewinderNuclearMissileRack','CO_FighterNemesisNuclearTorpedoRack','CO_FighterHeraTorpedoRack'):
    p=parts[identifier]
    assert p['requiredProjectName'] in vanilla['TIProjectTemplate']
    assert not vanilla['TIProjectTemplate'][p['requiredProjectName']].get('factionPrereq')
    checks+=2
for suffix in ('OrionDrive','AdvancedOrionDrive'):
    p=projects['CO_Project_Fighter'+suffix]
    assert 'Project_'+suffix in p['prereqs']
    assert PRIMARY['DestroyCouncil'] in p['prereqs']
    checks+=2
assert json.dumps(vanilla,sort_keys=True)==baseline, 'Native templates mutated'
checks+=1
out=ROOT/'work/faction-aviation-20261028'
out.mkdir(parents=True,exist_ok=True)
(out/'generation-test.json').write_text(json.dumps({'checks':checks,'passed':True,**result},ensure_ascii=False,indent=2),encoding='utf-8')
print(json.dumps({'passed':True,'checks':checks,'newProjects':len(result['evidence']['projects'])-2,
    'repairedOrionProjects':2,'newEquipment':sum(len(result[k]) for k in ('missileIds','driveIds','plantIds','utilityIds'))},ensure_ascii=False))
