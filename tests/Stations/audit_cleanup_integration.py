"""Static cross-check against the installed native event and generated content."""
import json
from pathlib import Path

root=Path(__file__).resolve().parents[2]
game=Path(r'C:\Program Files (x86)\Steam\steamapps\common\Terra Invicta')
native=json.loads((game/'TerraInvicta_Data/StreamingAssets/Templates/TINarrativeEventTemplate.json').read_text(encoding='utf-8-sig'))
debris=next(x for x in native if x['dataName']=='event_DebrisDuty')
assert debris['numOptions']==4 and len(debris['eventOptions'])==4
assert debris['eventOptions'][3]['targetCondition']['$type']=='TIHabCondition_bHasConstructionModule'
assert debris['eventOptions'][3]['outcomes'][0]['costBuilder']['volatiles']==50
assert debris['eventOptions'][3]['outcomes'][0]['costBuilder']['metals']==-150
assert debris['global_cooldown_months']==6 and debris['target_cooldown_months']==24
custom=json.loads((root/'content/dev/Templates/TINarrativeEventTemplate.json').read_text(encoding='utf-8'))
assert all(x['dataName']!='event_DebrisDuty' for x in custom),'Do not replace the native event template'
first=next(x for x in custom if x['dataName']=='CO_StarlightCustodians')
assert first['repeatable']=='OncePerCampaign' and first['reqEventUnlock'] and first['baseWeight']==0
assert first['numOptions']==1 and len(first['eventOptions'])==1
outcomes=first['eventOptions'][0]['outcomes']
assert len(outcomes)==1 and outcomes[0]['weight']==1
assert not any(outcomes[0].get(k) for k in ('effectTemplateNames','delayedEffectTemplateNames','costBuilder','projectGrantedTemplateName','orgGrantedTemplateName'))
source=(root/'src/Runtime/Cleanup/OrbitalCleanup.cs').read_text(encoding='utf-8')
assert 'Object.ReferenceEquals(template.eventOptions[3].targetCondition, __instance)' in source
assert 'orbit.DestroyedAssetsChange(-1)' in source
assert 'orbit.destroyedAssets != before - 1' in source
assert 'TransactionWithPayment' in source and 'Session.Block' in source
assert 'TIPromptQueueState.AddPromptStatic(prompt)' in source
assert 'new Prompt(winner, winner, null, "PromptAddressNarrativeEvent", 0)' in source
result={'passed':True,'originalDebrisDutyOptions':4,'nativeFourthCost':{'Volatiles':50,'Metals':-150},
        'nativeCooldownMonths':[6,24],'customEventRewardsOnlyInCleanupTransaction':True,
        'originalFactoryConditionScopedByObjectIdentity':True,'runtimeGameEventUiTested':False}
(root/'work/cleanup-20261028/event-integration-audit.json').write_text(json.dumps(result,indent=2),encoding='utf-8')
print(json.dumps(result))
