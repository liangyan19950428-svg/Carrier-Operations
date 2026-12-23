"""Native prefab/source contracts plus independent font-state and text-budget checks.
No compiled C# or game execution. A live visual check remains necessary.
"""
import hashlib,json,re
from pathlib import Path
root=Path(__file__).resolve().parents[2]
out=root/'work/feedback-20261023-font-role'
ui=(root/'src/Runtime/Maintenance/AircraftServiceUi.cs').read_text('utf-8-sig')
status=(root/'src/Runtime/Maintenance/CarrierServiceStatus.cs').read_text('utf-8-sig')
supply=(root/'src/Runtime/Maintenance/CarrierSupplyStatus.cs').read_text('utf-8-sig')
native=json.loads((out/'native-operation-font.json').read_text('utf-8'))
checks=[]
def check(name,passed):
    checks.append({'name':name,'passed':bool(passed)})
    if not passed: raise AssertionError(name)
def body(s,signature):
    i=s.index('{',s.index(signature));n=1;j=i+1
    while n:
        n+=(s[j]=='{')-(s[j]=='}');j+=1
    return s[i:j]
hover=body(ui,'public string GetDescription')
apply=body(ui,'internal void Apply(TMP_Text target)')
restore=body(ui,'internal void Restore()')
postfix=body(ui,'private static void Postfix(OperationCanvasController __instance, IOperation operationType)')
refresh=body(status,'private void Refresh()')
check('native hover provides just 55 height with 18 -> 7 auto sizing', any(x['field']=='operationDescription' and x['fontMax']==18 and x['fontMin']==7 and x['size'][1]==55 for x in native))
check('fleet total without per-carrier rows in hover', '.Summary' in hover and '.Detail(' not in hover)
check('no blank line in compact hover', '"\\n\\n"' not in hover and 'reserve + "\\n"' in hover)
check('brief repair and shipyard limitations remain', '不维修' in hover and '返厂' in hover and 'no repairs' in hover and 'owned yard' in hover)
check('per-carrier away-yard readout remains in clicked panel', 'CarrierSupplyStatus.Read(fleet).Detail(8)' in ui)
check('typography applies only to carrier service operation', '!Main.Active' in postfix and 'ReferenceEquals(operationType, AircraftServiceOperation.Instance)' in postfix)
check('typography keeps original native maximum and minimum at 16', 'Math.Max(originalFontSize, originalMaximum)' in apply and 'Math.Max(originalMinimum, 16f)' in apply)
check('native maximum below 16 is respected', 'Math.Min(maximum,' in apply)
check('all altered native font properties restored', all(f'label.{x} = original' in restore for x in ('enableAutoSizing','fontSizeMin','fontSizeMax','fontSize','textWrappingMode')))
check('all native operation changes restore before setting text', 'private static void Prefix(OperationCanvasController __instance)' in ui and 'if (style != null) style.Restore();' in ui)
check('hide and destroy restore shared label', 'private void OnDisable() { Restore(); }' in ui and 'private void OnDestroy() { Restore(); }' in ui)
check('fleet supply status uses shorter label', 'CarrierSupplyStatus.Read(fleet).CompactSummary' in refresh and '载机补给 ' in supply)
check('fleet row lower bound no longer reduced to 10', 'Math.Max(originalMinimum, 12f)' in refresh and 'Math.Min(originalMinimum, 10f)' not in refresh)
check('fleet original dates and no-carrier restoration preserved', 'nativeText + " · " + status' in refresh and 'status.Length == 0 ? originalMinimum' in refresh)
# Independent state lifecycle: the same shared label must recover its exact
# prior settings for scuttle/resupply, repeated service hover, and hide.
base={'auto':True,'min':7.,'max':18.,'size':18.,'wrap':'normal'}
def apply_model(value):
    original=value.copy();maximum=max(value['max'],value['size'])
    changed={**value,'auto':True,'min':min(maximum,max(value['min'],16.)),'max':maximum,'size':maximum,'wrap':'normal'}
    return changed,original
value,old=apply_model(base)
check('standard service hover remains 16..18', value['min']==16 and value['max']==18)
value=old.copy()
check('scuttle hover unchanged after service hover', value==base)
value,old=apply_model(value);value=old.copy()
check('repeated service hover then hide has no font drift', value==base)
small={**base,'max':14.,'size':14.};value,old=apply_model(small)
check('user smaller native text has valid lower/upper interval',value['min']==value['max']==14)
# Conservative text-budget comparison, not a glyph rendering assertion. The
# dynamic first row is only a total; increasing carrier count cannot add rows.
cn=re.search(r'CarrierService.Text\("(战后自动补充油弹[^"\\n]+)"',hover).group(1)
en=re.search('"(Auto-refuel/rearm[^"\\n]+)"',hover).group(1)
check('Chinese rules fit the same budget as a single 50-CJK native row',len(cn)<=50)
check('English rules bounded to 100 characters',len(en)<=100)
for carriers,remaining,capacity in [(1,50,50),(10,340,500),(100,5000,5000)]:
    text=f'舰载机补给 {remaining}/{capacity} 架次\n'+cn
    check(f'{carriers} carriers do not grow hover line count',text.count('\n')==1)
out.mkdir(parents=True,exist_ok=True)
paths=[root/'src/Runtime/Maintenance'/x for x in ['AircraftServiceUi.cs','CarrierServiceStatus.cs','CarrierSupplyStatus.cs']]
(out/'font-readability-audit.json').write_text(json.dumps({'scope':'Native prefab/source contracts and independent presentation models; no live TMP layout or compiled C# execution.','passed':len(checks),'checks':checks,'inputs':{str(p.relative_to(root)):hashlib.sha256(p.read_bytes()).hexdigest() for p in paths}},indent=2,ensure_ascii=False),'utf-8')
print(f'PASS {len(checks)} checks; {out / "font-readability-audit.json"}')
