"""Faction aviation specializations; modifies only newly registered CO_ content.

Native factionPrereq blocks research/trading; runtime guards also prevent a
foreign faction from equipping a specialized part from an imported design.
"""
from __future__ import annotations

import copy

PRIMARY = {
    'DestroyCouncil': 'CO_Project_HymnToCourage',
    'ResistCouncil': 'CO_Project_LastLineOfDefense',
    'CooperateCouncil': 'CO_Project_PrecisionDeterrence',
    'EscapeCouncil': 'CO_Project_LongRoadHome',
    'ExploitCouncil': 'CO_Project_AviationEconomiesOfScale',
    'AppeaseCouncil': 'CO_Project_ShieldOfRestraint',
    'SubmitCouncil': 'CO_Project_GiftsOfTheSky',
}


def generate_faction_projects(vanilla, vanilla_zh, templates, register, project):
    projects = {r['dataName']: r for r in templates['TIProjectTemplate']}
    result = {'missileIds': [], 'driveIds': [], 'plantIds': [], 'utilityIds': [],
              'weaponSources': [], 'evidence': {'schemaVersion': 1, 'primaryProjects': PRIMARY,
                  'projects': [], 'parts': [], 'provisionalBalance': True}}

    def engineering(identifier, faction, zh, en, rp, prereqs, text, summary):
        row = project(identifier, zh, en, rp, list(dict.fromkeys(prereqs)), text,
                      'Faction aviation adaptation; provisional RP, requires live balance testing.', summary=summary)
        row.update(factionPrereq=[faction], factionAlways=faction, factionAvailableChance=100,
                   initialUnlockChance=100, deltaUnlockChance=0, maxUnlockChance=100)
        projects[identifier] = row
        result['evidence']['projects'].append({'id':identifier, 'faction':faction,
            'prereqs':row['prereqs'], 'researchCost':rp})
        return row

    specs = [
        ('DestroyCouncil', '勇气的赞歌', 'Hymn to Courage', 1000,
         ['CO_Project_FighterT1', 'Project_OrionDrive'],
         ('人类的赞歌就是勇气的赞歌。我们的祖先曾驾木筏横渡大洋，乘薄壁舱体登陆月球；如今，飞行员将驾驭由身后核爆推动的突击机。本工程开放人类至上派的舰载猎户座与 H 猎户座小型化路线；每种型号仍须完成对应的推进器工程和小型化工程。',
          'Our ancestors crossed oceans on rafts and reached the Moon in thin-walled capsules. Now our pilots will ride the pulses of nuclear explosions. Opens Humanity First aircraft Orion and H-Orion development routes; each model still requires its corresponding propulsion and miniaturization projects.')),
        ('ResistCouncil', '最后防线', 'Last Line of Defense', 2000,
         ['CO_Project_FighterT3', 'Project_AntimatterTorpedoLauncher'],
         ('当常规火力不足以阻止入侵，少量反物质可以将一次抵近攻击变成决定性的打击。将反物质鱼雷的隔离、制导与发射接口适配舰载机，制成抵抗派专用的双发机首挂架。',
          'When conventional fire cannot stop an invasion, a small antimatter payload can make a close attack decisive. Compact containment, guidance and launch interfaces equip Resistance aircraft with a two-round antimatter torpedo nose rack.')),
        ('CooperateCouncil', '精确威慑', 'Precision Deterrence', 1500,
         ['CO_Project_FighterT2', 'Project_OlympusNuclearTorpedoBay'],
         ('威慑需要足够的力量，也需要控制力量的方向。将定向核鱼雷适配学院派舰载机，以集中的毁伤效果打击大型目标。解锁首款舰载定向核鱼雷挂架；后续型号分别需要对应的鱼雷工程与舰载适配工程。通用人类导弹和球形核爆鱼雷仍可供所有人类派系使用。',
          'Deterrence requires both force and control of its direction. Adapts shaped nuclear torpedoes for Academy aircraft, concentrating their destructive effect against large targets. Unlocks the first aircraft shaped-nuclear torpedo rack; later models need their corresponding torpedo and aircraft adaptation projects. Common human missiles and spherical nuclear torpedoes remain available to all human factions.')),
        ('EscapeCouncil', '归途余量', 'Margin for the Journey Home', 2000,
         ['CO_Project_FighterT3', 'CO_Project_FighterMinimagDrive', 'CO_Project_FighterSolidCoreFissionReactorVIII'],
         ('远征中的每一份推进剂都必须兼顾攻击与归途。优化舰载磁约束脉冲推进器的喷流利用，并配备低质量的专用辅助反应堆。相对舰载微型磁约束猎户座，推力不变、排气速度提高10%；配套固芯反应堆单位功率质量降低15%。这套动力系统仅供出走派舰载机使用。',
          'Every unit of propellant on an expedition must support both attack and return. Refines a compact magnetic-pulse drive and its auxiliary reactor. Thrust is unchanged and exhaust velocity is 10% higher than aircraft Minimag Orion; the paired solid-core reactor has 15% lower specific mass. This propulsion system is exclusive to Project Exodus aircraft.')),
        ('ExploitCouncil', '航空规模经济', 'Aviation Economies of Scale', 1500,
         ['CO_Project_FighterT2', 'IndustrializationofSpace'],
         ('统一生产接口、采购合同与可替换部件，减少舰载航空体系的制造浪费。完成后，新采用的舰载机设计制造资源费用降低10%，按该造价计算的维修与补造同样受益。优惠只适用于飞机制造资源，不减少工时、补给费用或航母本体造价；已装备飞机和已付款订单保留原有造价。',
          'Standardized interfaces, purchasing and interchangeable parts reduce aviation manufacturing waste. Newly adopted aircraft designs cost 10% fewer construction resources, and repairs or replacement calculated from that cost receive the same reduction. The discount covers aircraft construction resources only, not work hours, replenishment or carrier hulls. Already equipped aircraft and paid orders retain their previous costs.')),
        ('AppeaseCouncil', '克制之盾', 'Shield of Restraint', 1500,
         ['CO_Project_FighterT2', 'Project_ECM2'],
         ('保护飞行员并保留撤离能力，比无休止的消耗更重要。为求安派舰载机开发强化电子对抗模块：基础对抗值比舰载ECM Mk2高0.10，质量与耗电相同。同类模块只取最高值，仅保护安装它的飞机；干扰外星目标仍需完成相应的电子对抗适配研究。',
          'Preserving crews and an exit route matters more than endless attrition. Develops a Protectorate aircraft ECM module with 0.10 more base ECM than aircraft Mk2 at the same mass and power. Only the strongest installed module applies, protecting its own aircraft. Interference against alien targets still requires the corresponding ECM adaptation research.')),
        ('SubmitCouncil', '天外馈赠', 'Gifts of the Sky', 3000,
         ['CO_Project_FighterT2', 'Project_HydraDiplomacy', 'Project_TheirWarships'],
         ('通过与九头蛇的技术联络，将外星导弹的发射控制适配人类舰载机。为服从派解锁闪耀宝石与辉光蜂群导弹的四发舰载挂架；更先进的型号需要后续工程。这项合作提供专用飞机武器，不包含其他外星装备。',
          'Technical cooperation with the Hydras adapts alien missile launch control to human aircraft. Unlocks four-round Glittering Jewel and Luminous Swarm aircraft racks for the Servants; advanced models require further engineering. This agreement supplies dedicated aircraft weapons, not other alien equipment.')),
    ]
    summaries = {
        'DestroyCouncil': ('开放人类至上派专属的舰载猎户座与 H 猎户座推进器小型化工程。', 'Opens Humanity First aircraft Orion and H-Orion miniaturization projects.'),
        'ResistCouncil': ('解锁抵抗派专属的舰载反物质鱼雷挂架，备弹2发。', 'Unlocks a Resistance aircraft antimatter torpedo rack with two rounds.'),
        'CooperateCouncil': ('解锁学院派的舰载奥林匹斯定向核鱼雷，并开放后续型号的舰载适配工程。', 'Unlocks Academy aircraft Olympus shaped-nuclear torpedoes and further aircraft torpedo adaptation projects.'),
        'EscapeCouncil': ('解锁出走派专属的归途脉冲驱动器与配套辅助反应堆。', 'Unlocks the Project Exodus Return-Margin Pulse Drive and its paired auxiliary reactor.'),
        'ExploitCouncil': ('新采用的舰载机设计制造资源费用降低10%；按该造价维修与补造时同样享受优惠。', 'Newly adopted aircraft designs cost 10% fewer construction resources, including repairs and replacement based on that cost.'),
        'AppeaseCouncil': ('解锁求安派专属的克制之盾电子对抗模块，提高单架飞机的电子防御。', 'Unlocks the Protectorate Shield ECM module for stronger individual aircraft electronic defense.'),
        'SubmitCouncil': ('为服从派解锁两种四发外星导弹舰载挂架。', 'Unlocks two four-round alien missile aircraft racks for the Servants.'),
    }
    for faction, zh, en, rp, prereqs, desc in specs:
        engineering(PRIMARY[faction], faction, zh, en, rp, prereqs, desc, summaries[faction])

    # Preserve the two released drive IDs and their native research prerequisites.
    for suffix in ('OrionDrive', 'AdvancedOrionDrive'):
        project_id = 'CO_Project_Fighter' + suffix
        row = projects[project_id]
        row['factionPrereq'] = ['DestroyCouncil']
        row['factionAlways'] = 'DestroyCouncil'
        row['prereqs'] = list(dict.fromkeys(row['prereqs'] + [PRIMARY['DestroyCouncil']]))
        result['evidence']['projects'].append({'id':project_id,'faction':'DestroyCouncil',
            'prereqs':row['prereqs'],'researchCost':row['researchCost']})
        result['evidence']['parts'].append({'id':'CO_Fighter'+suffix+'x1','faction':'DestroyCouncil',
            'projectId':project_id,'existingIdPreserved':True})

    def missile(source_id, faction, project_id):
        original = vanilla['TIMissileTemplate'][source_id]
        torpedo = 'Torpedo' in source_id
        base = source_id.removesuffix('Bay').removesuffix('Launcher')
        identifier = 'CO_Fighter' + base + 'Rack'
        pod = vanilla['TIMissileTemplate'].get(source_id.removesuffix('Bay')+'Pod')
        row = copy.deepcopy(pod or original)
        zh = '舰载' + vanilla_zh.get('TIMissileTemplate.displayName.'+source_id, original['friendlyName']).replace('舱','挂架').replace('发射器','挂架')
        en = 'Aircraft ' + original['friendlyName'].replace('Bay','Rack').replace('Launcher','Rack')
        row.update(dataName=identifier,friendlyName=en,crew=0,requiredProjectName=project_id,
                   mount='OneNose' if torpedo else 'OneHull',magazine=2 if torpedo else 4,
                   salvo_shots=1,pivotRange_deg=45,baseWeaponMass_tons=4 if torpedo else 3,
                   cooldown_s=7 if torpedo else 1,bombardmentValue=0)
        row.pop('intraSalvoCooldown_s',None)
        owner_zh, owner_en = {'ResistCouncil': ('抵抗派', 'Resistance'), 'CooperateCouncil': ('学院派', 'Academy'),
                             'SubmitCouncil': ('服从派', 'Servants')}[faction]
        register('TIMissileTemplate',row,zh,en,'Faction-exclusive aircraft weapon adaptation',
                 ['equipment-whitelist','faction-aviation-research','safe-mount-mapping'],
                 {'baseWeaponMass_tons':'Provisional 4 t torpedo / 3 t missile rack; original ammunition mass and physics retained.'},
                 (f"{owner_zh}专属舰载{'机首鱼雷' if torpedo else '机身导弹'}挂架，备弹{row['magazine']}发，占用一个{'机首' if torpedo else '机身'}武器槽。完成对应专属工程后可供本派系舰载机安装，不能装在普通舰船上或用弹夹扩充备弹。",
                  f"A {owner_en}-exclusive aircraft {'nose torpedo' if torpedo else 'hull missile'} rack with {row['magazine']} rounds, occupying one {'nose' if torpedo else 'hull'} weapon slot. Requires its faction project. Cannot be fitted to ordinary ships or expanded with magazines."))
        result['missileIds'].append(identifier)
        result['weaponSources'].append({'id':identifier,'sourceId':source_id,
            'podSourceId':pod['dataName'] if pod else None,'scope':faction,
            'mount':row['mount'],'warheadClass':row['warheadClass']})
        result['evidence']['parts'].append({'id':identifier,'faction':faction,'projectId':project_id,'sourceId':source_id})

    missile('AntimatterTorpedoLauncher','ResistCouncil',PRIMARY['ResistCouncil'])
    for source_id in ('OlympusNuclearTorpedoBay','AcheronNuclearTorpedoBay','TartarusNuclearTorpedoBay','StyxNuclearTorpedoBay'):
        project_id = PRIMARY['CooperateCouncil']
        if source_id != 'OlympusNuclearTorpedoBay':
            original = vanilla['TIMissileTemplate'][source_id]
            project_id = 'CO_Project_Fighter' + source_id.removesuffix('Bay')
            zh = vanilla_zh.get('TIMissileTemplate.displayName.'+source_id,original['friendlyName']).replace('舱','')
            engineering(project_id,'CooperateCouncil','舰载'+zh+'适配','Aircraft '+original['friendlyName']+' Adaptation',
                        500,[PRIMARY['CooperateCouncil'],original['requiredProjectName']],
                        (f'将{zh}的制导与发射装置小型化，为学院派舰载机提供新的定向核打击选择。须先完成对应鱼雷工程。',
                         'Miniaturizes guidance and launch equipment for a new shaped-nuclear strike option on Academy aircraft. Requires the corresponding torpedo project.'),
                        (f'解锁学院派专属的舰载{zh}挂架，备弹2发。', 'Unlocks a two-round aircraft shaped-nuclear torpedo rack exclusive to the Academy.'))
        missile(source_id,'CooperateCouncil',project_id)
    for source_id in ('GlitteringJewelMissileBay','LuminousSwarmMissileBay','BrilliantSkyMissileBay'):
        project_id = PRIMARY['SubmitCouncil']
        if source_id == 'BrilliantSkyMissileBay':
            project_id='CO_Project_FighterBrilliantSkyMissile'
            engineering(project_id,'SubmitCouncil','璀璨天穹舰载适配','Aircraft Brilliant Sky Adaptation',3000,
                        [PRIMARY['SubmitCouncil'],'CO_Project_FighterT4','AdvancedMissileWarfareDoctrine'],
                        ('利用更先进的自主机载系统，将外星璀璨天穹导弹的发射控制整合为四发舰载挂架。仅供服从派舰载机使用。',
                         'Advanced autonomous avionics integrate Brilliant Sky missile launch controls into a four-round rack exclusive to Servants aircraft.'),
                        ('解锁服从派专属的璀璨天穹舰载导弹挂架，备弹4发。', 'Unlocks the Servants Brilliant Sky aircraft missile rack with four rounds.'))
        missile(source_id,'SubmitCouncil',project_id)

    # Paired Exodus drive/reactor use existing model resources and native classes.
    existing = {r['dataName']: r for values in templates.values() for r in values}
    drive=copy.deepcopy(existing['CO_FighterMinimagDrivex1'])
    drive.update(dataName='CO_FighterExodusPulseDrivex1',friendlyName='Aircraft Return-Margin Pulse Drive',
                 EV_kps=round(drive['EV_kps']*1.10,6),requiredProjectName=PRIMARY['EscapeCouncil'])
    register('TIDriveTemplate',drive,'舰载归途脉冲驱动器',drive['friendlyName'],'Exodus aircraft pulse drive',
             ['equipment-whitelist','faction-aviation-research'],{'EV_kps':'Provisional +10% over compact Minimag Orion.'},
             ('出走派专属舰载推进器。相对舰载微型磁约束猎户座保持推力，排气速度提高10%，使用相同推进剂。每架飞机安装一台，须搭配舰载归途辅助反应堆。',
              'A Project Exodus aircraft drive with the same thrust and propellant as aircraft Minimag Orion, and 10% higher exhaust velocity. One drive per aircraft; requires the Aircraft Return-Margin Auxiliary Reactor.'))
    result['driveIds'].append(drive['dataName'])
    plant=copy.deepcopy(existing['CO_FighterSolidCoreFissionReactorVIII'])
    plant.update(dataName='CO_FighterExodusAuxiliaryReactor',friendlyName='Aircraft Return-Margin Auxiliary Reactor',
                 specificPower_tGW=round(plant['specificPower_tGW']*0.85,6),requiredProjectName=PRIMARY['EscapeCouncil'])
    register('TIPowerPlantTemplate',plant,'舰载归途辅助反应堆',plant['friendlyName'],'Exodus compact paired reactor',
             ['equipment-whitelist','faction-aviation-research'],{'specificPower_tGW':'Provisional 15% lower specific mass than compact solid-core VIII; output and efficiency unchanged.'},
             ('出走派舰载机专用固芯辅助反应堆。相对小型固芯裂变堆VIII，单位功率质量降低15%；最大输出与效率不变，可为归途脉冲驱动系统及机载设备供电。',
              'Project Exodus aircraft auxiliary solid-core reactor with 15% lower specific mass than compact solid-core VIII and unchanged output capacity and efficiency. Powers the Return-Margin system and aircraft equipment.'))
    result['plantIds'].append(plant['dataName'])
    ecm=copy.deepcopy(existing['CO_FighterECM2'])
    ecm.update(dataName='CO_FighterECMProtectorate',friendlyName='Aircraft Shield ECM',
               specialModuleValue=round(ecm['specialModuleValue']+0.10,6),requiredProjectName=PRIMARY['AppeaseCouncil'])
    register('TIUtilityModuleTemplate',ecm,'舰载克制之盾电子对抗',ecm['friendlyName'],'Protectorate aircraft electronic defense',
             ['equipment-whitelist','faction-aviation-research','acquisition-only-extra-ECM'],
             {'specialModuleValue':'Provisional +0.10 over aircraft ECM2; highest module only.'},
             ('求安派舰载机专用电子对抗模块：基础对抗值比舰载ECM Mk2高0.10，质量和耗电相同；同类只取最高值。额外提高敌方获取本机目标的难度，仍须完成相应电子对抗适配研究才能干扰外星目标。仅保护安装它的飞机。',
              'Protectorate aircraft ECM with 0.10 more base ECM than aircraft Mk2 at the same mass and power; only the strongest module applies. Also makes the aircraft harder to acquire as a target. Alien interference requires the corresponding ECM adaptation research. Protects only the aircraft carrying it.'))
    result['utilityIds'].append(ecm['dataName'])
    for part,faction in ((drive,'EscapeCouncil'),(plant,'EscapeCouncil'),(ecm,'AppeaseCouncil')):
        result['evidence']['parts'].append({'id':part['dataName'],'faction':faction,'projectId':part['requiredProjectName']})
    result['evidence']['initiativeResourcesMultiplier']=0.9
    result['evidence']['initiativeScope']='New aircraft construction quotes and repair/replacement based on them; no ordinary ships, carrier hulls, replenishment, hours, or retroactive refunds.'
    result['evidence']['exodusRequiredPair']={'driveId':drive['dataName'],'plantId':plant['dataName']}
    return result
