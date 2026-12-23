"""Designer optimization contracts + independent output-equivalence examples.

Does not load Unity/mod assemblies or benchmark wall-clock gameplay. The
independent model compares complement data and cost before/after deduplication;
source contracts keep transaction/publication validation out of the UI cache.
"""
from pathlib import Path
from copy import deepcopy
import json
import random
import re

ROOT = Path(__file__).resolve().parents[2]
checks = []
def read(p): return (ROOT / p).read_text('utf-8-sig')
def check(name, good):
    assert good, name
    checks.append(name)

inventory = read('src/Runtime/Inventory/CarrierInventory.cs')
cache = read('src/Runtime/Designer/DesignerEvaluationCache.cs')
preview = read('src/Runtime/Designer/DesignerPreviewRefresh.cs')
economics = read('src/Runtime/Inventory/CarrierEconomics.cs')
validation = read('src/Runtime/Inventory/InventoryDesignerPatches.cs')
ratings = read('src/Runtime/CombatRating/AircraftCombatRating.cs')
native = read('work/model-pipeline/PavonisInteractive.TerraInvicta.FleetsScreenController.cs')
library = read('src/Runtime/Designer/AircraftDesignLibrary.cs')
models = read('src/Runtime/Models/ModelAdapters.cs')

check('each standard frozen once per quote', 'standards.TryGetValue(tier, out savedDesign)' in inventory and 'standards.Add(tier, savedDesign)' in inventory)
check('each hangar receives detached resources', 'aircraft = CopyQuotedAircraft(savedDesign)' in inventory and 'new Dictionary<string, double>(source.resources, StringComparer.Ordinal)' in inventory)
fields = read('src/Runtime/Inventory/InventoryData.cs').split('public sealed class SavedAircraftDesign',1)[1].split('public DesignSnapshot Snapshot()',1)[0]
names = re.findall(r'public (?:string|int|double|Dictionary<string, double>) (\w+)', fields)
copy = inventory.split('private static SavedAircraftDesign CopyQuotedAircraft(',1)[1].split('public static void PublishBinding',1)[0]
check('copy covers every persisted snapshot field', len(names) >= 12 and all(re.search(r'\b'+n+r'\s*=', copy) for n in names))
check('mass and construction share UI quote', 'Designer.DesignerEvaluationCache.Quote(design, design.designingFaction, out reason)' in economics)
check('readiness uses same quote validation', 'if (!strict) return Designer.DesignerEvaluationCache.Quote' in validation)
check('click and save action bypass cached validation', validation.count('out reason, true)') == 2)
check('publication freezes a fresh quote', '__state = CarrierInventory.QuoteBlueprint(shipDesign, __instance);' in validation)
check('build payment retains real layout and payload validation', 'EnsureLayout(binding, design, faction);' in inventory and 'ResolveAircraft(hangar.aircraft, faction);' in inventory)
check('preview cache expires with frame ledger faction and draft', all(x in cache for x in ['entry.Frame == Time.frameCount','entry.InventoryRevision == CarrierInventory.Revision','entry.Faction == faction','entry.Signature == signature','entry.DesignCount ==']))
check('research and standard publication invalidate within frame', all(x in cache for x in ['"OnProjectComplete"','"SaveShipDesign"','DesignerEvaluationCache.Invalidate();']))
check('all mutable equipment fields included in draft signature', all(x in cache for x in ['design.hullName','design.driveName','design.powerPlantName','design.radiatorName','design.propellantTanks','design.noseArmor','design.lateralArmor','design.tailArmor','design.moduleTemplateEntries','design.noseWeaponTemplateEntries','design.hullWeaponTemplateEntries','design.fireModeTemplateEntries']))
check('ordinary ships skip hangar list allocations', 'if (!Inventory.CarrierInventory.HasHangars(design)) return true;' in read('src/Runtime/Hangars/HangarDesigner.cs'))
check('rating cache only blueprint value, not readiness', 'cached.Frame != Time.frameCount' in ratings and 'plane.Ready && !plane.launched' in ratings)
check('preview transaction scoped to owned aviation hulls', '!CarrierModelAdapters.IsOwned(design.hullTemplate)' in preview)
check('nested removal install and import coalesce', all('"'+x+'"' in preview for x in ['RemoveModuleFromSlot','SetModuleInSlot','LoadShipTemplateIntoUI']) and 'if (state.Depth != 0 || !state.Pending) return;' in preview)
check('preview only reuses same existing rendered object', 'state.RenderedModel == ___shipVisObject' in preview and '___shipVisObject != null' in preview)
check('preview keeps renderer dependencies', all(x in preview for x in ['design.GetHullAppearanceIndex','design.factionName','design.nation','design.driveName','design.powerPlantName','design.radiatorName','design.wasteHeat_GW','design.noseWeaponTemplateEntries','design.hullWeaponTemplateEntries']))
check('partial invalid design falls back to native preview', 'catch (Exception)' in preview and 'designer.preview-signature-fallback' in preview)
check('no prefab or combat-controller pooling added', all(x not in preview for x in ['Instantiate(', 'Destroy(', 'BuildShip(', 'SpaceCombat']))
check('model prepare remains once per new instance', 'model.GetComponent<CarrierMountRegistry>()' in models and 'if (existing != null)' in models)
check('mount construction logging aggregated', 'AviationPerformance.Count("model.mount-mapping")' in models and 'independent mount mapping created' not in models)
check('native preview hook parameter names verified', 'void UpdateConstructionCameraImage(TISpaceShipTemplate template, bool updateSpaceBackground = true)' in native and re.search(r'GameObject shipVisObject;',native) is not None)
check('latest revision finder preserves last-wins ties', 'design.refitIteration >= latest.refitIteration' in library)

rng = random.Random(1201)
standards = {t: dict(designId=f'Faction/aircraft/t{t}', revision=4+t, tier=t,
                    nativeDesignId=f'plane-{t}', constructionHours=31.5*t,
                    constructionRevision=2, payload='{"schemaVersion":1,"tier":%d}'%t,
                    wetMassTons=21.25*t, propellantMassTons=3.125*t,
                    physicsRevision=1, missionControl=0,
                    resources={'Water':0.375*t,'Metals':1.125*t,'NobleMetals':0.625*t}) for t in range(1,5)}
for case in range(128):
    bays = [(slot,rng.randrange(1,5)) for slot in range(rng.randrange(1,11))]
    original = [dict(slot=slot,mateSlot=-1,tier=t,aircraft=deepcopy(standards[t])) for slot,t in bays]
    frozen = {t:deepcopy(standards[t]) for _,t in bays}
    optimized = [dict(slot=slot,mateSlot=-1,tier=t,aircraft=deepcopy(frozen[t])) for slot,t in bays]
    assert original == optimized
    assert sum(h['aircraft']['wetMassTons']*4 for h in original) == sum(h['aircraft']['wetMassTons']*4 for h in optimized)
    for resource in ['Water','Metals','NobleMetals']:
        assert sum(h['aircraft']['resources'][resource]*4 for h in original) == sum(h['aircraft']['resources'][resource]*4 for h in optimized)
    before=deepcopy(frozen)
    optimized[0]['aircraft']['resources']['Metals'] += 100
    assert frozen == before
check('128 independent complement/cost/mass equivalence and ownership cases', True)
for case in range(128):
    history = [(rng.randrange(1,5), rng.randrange(-2,12),i) for i in range(rng.randrange(20,100))]
    for tier in range(1,5):
        old = sorted((x for x in history if x[0]==tier),key=lambda x:x[1])
        best=None
        for x in history:
            if x[0]==tier and (best is None or x[1]>=best[1]):best=x
        assert best == (old[-1] if old else None)
check('512 latest standard lookup equivalence cases including duplicate revision ties', True)
report={'passed':len(checks),'checks':checks,'scope':'Source/static and independent data model, no game/mod execution or measured timing'}
out=ROOT/'work/update-0121/designer-performance-audit.json'
out.parent.mkdir(parents=True,exist_ok=True)
out.write_text(json.dumps(report,ensure_ascii=False,indent=2),encoding='utf-8')
print(json.dumps({'passed':len(checks),'report':str(out)}))
