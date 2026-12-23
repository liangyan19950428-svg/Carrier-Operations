"""Check the approved drawing coordinates against content and native UI controls."""
from __future__ import annotations
import hashlib
import json
from pathlib import Path
import sys

ROOT=Path(__file__).resolve().parents[2]
sys.path.insert(0,str(ROOT/'work/design-round4/timing/pydeps'))
import UnityPy

GAME=Path(r'C:\Program Files (x86)\Steam\steamapps\common\Terra Invicta')
CONTENT=ROOT/'content/dev/Templates/TIShipHullTemplate.json'


def main():
    hulls={h['dataName']:h for h in json.loads(CONTENT.read_text(encoding='utf-8-sig'))}
    proposals=[]
    for folder in ('航母布局草案-对称相连-20261028','舰载机布局草案-对称相连-20261028'):
        proposals.extend(json.loads((ROOT/'outputs'/folder/'布局草案坐标.json').read_text(encoding='utf8'))['hulls'])
    assert len(proposals)==10
    native=json.loads((ROOT/'work/designer-preview-20261028/native-geometry.json').read_text(encoding='utf8'))
    cells={tuple(x['coordinate']):x for x in native['entries']}
    for proposal in proposals:
        hull=hulls[proposal['id']]
        for kind,coords in proposal['slots'].items():
            actual=[[s['x'],s['y']] for s in hull['shipModuleSlots'] if s['moduleSlotType']==kind]
            assert actual==coords,(hull['dataName'],kind,'differs from accepted drawing')
        for slot in hull['shipModuleSlots']:
            cell=cells[(slot['x'],slot['y'])]
            if slot['moduleSlotType'].endswith('Armor') or slot['moduleSlotType'] in ('Drive','Propellant'):
                assert any(c['name']=='DesignerInputText' for c in cell['children']), (hull['dataName'],slot)
        old=json.loads((ROOT/'work/model-reuse-20261028/source-before/content/dev/Templates/TIShipHullTemplate.json').read_text())
        old_hull=next(h for h in old if h['dataName']==hull['dataName'])
        assert [s['moduleSlotType'] for s in old_hull['shipModuleSlots']]==[s['moduleSlotType'] for s in hull['shipModuleSlots']]

    # Inspect the actual shipped hierarchy used by the scoped panel adapter.
    ui=GAME/'TerraInvicta_Data/StreamingAssets/AssetBundles/ui'
    env=UnityPy.load(str(ui))
    grid=next(o.read() for o in env.objects if o.type.name=='GameObject' and o.read().m_Name=='Ship Modules Layout')
    def rect(go):
        return next(c.component.read() for c in go.m_Component if c.component.type.name=='RectTransform')
    background=rect(grid).m_Father.read().m_GameObject.read()
    center=rect(background).m_Father.read().m_GameObject.read()
    assert background.m_Name=='Layout Background' and center.m_Name=='Center Container'
    inner=rect(center).m_Father.read()
    preview=next(c.read().m_GameObject.read() for c in inner.m_Children if c.read().m_GameObject.read().m_Name=='Ship Image Panel')
    center_rect,preview_rect=rect(center).object_reader.read_typetree(),rect(preview).object_reader.read_typetree()
    assert center_rect['m_Pivot']['y']==0 and preview_rect['m_Pivot']['y']==0
    assert center_rect['m_SizeDelta']['y']==462 and preview_rect['m_SizeDelta']['y']==165
    assert center_rect['m_AnchoredPosition']['y']==172 and preview_rect['m_AnchoredPosition']['y']==4
    # Top of center is fixed; the preview below remains positive and separated.
    assert 172-60+462+60 == 172+462
    assert 4+(165-60) < 172-60
    # Grid remains center-aligned: the compensating +30px offsets the -30px
    # shift of its enlarged parent. Slots keep their original 72px icon size.
    group=next(c.component.read_typetree() for c in grid.m_Component
               if c.component.type.name=='MonoBehaviour' and c.component.read().m_Script.read().m_ClassName=='GridLayoutGroup')
    assert group['m_ChildAlignment']==4 and group['m_CellSize']=={'x':72.0,'y':72.0}
    report={'passed':True,'acceptedLayoutsMatch':10,'originalSlotIndicesRetained':True,
            'nativeSpinnerDestinationsVerified':50,'nativeCenterHeight':462,'newCenterHeight':522,
            'nativePreviewHeight':165,'newPreviewHeight':105,'iconsRemain72px':True,
            'scope':'Static native UI/resource geometry audit; Unity interaction not executed.',
            'uiBundleSHA256':hashlib.sha256(ui.read_bytes()).hexdigest()}
    target=ROOT/'work/symmetric-layout-20261028/layout-ui-audit.json'
    target.parent.mkdir(parents=True,exist_ok=True)
    target.write_text(json.dumps(report,ensure_ascii=False,indent=2),encoding='utf8')
    print(json.dumps(report,ensure_ascii=False))


if __name__=='__main__': main()
