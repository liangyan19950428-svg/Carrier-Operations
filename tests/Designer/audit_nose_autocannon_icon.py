"""Validate the new PNG and narrow native UI hooks; no Unity game execution."""
import hashlib
import json
from pathlib import Path
import sys
ROOT=Path(__file__).resolve().parents[2]
sys.path.insert(0,str(ROOT/'work/design-round4/timing/pydeps'))
from PIL import Image

icon=ROOT/'content/dev/Icons/co_fighter_nose_autocannon.png'
im=Image.open(icon)
assert im.mode=='RGBA'
assert im.width==im.height and 256<=im.width<=2048
alpha=im.getchannel('A')
assert alpha.getextrema()==(0,255)
assert all(alpha.getpixel(p)==0 for p in [(0,0),(0,im.height-1),(im.width-1,0),(im.width-1,im.height-1)])
assert alpha.getbbox() is not None
guns=json.loads((ROOT/'content/dev/Templates/TIGunTemplate.json').read_text(encoding='utf-8-sig'))
gun=next(x for x in guns if x['dataName']=='CO_Fighter40mmNoseAutocannon')
assert gun['mount']=='OneNose'
assert gun['iconResource']=='shipbuildericons/ICO_30mmAutocannon' # valid native fallback
source=(ROOT/'src/Runtime/UI/ModuleIcons.cs').read_text(encoding='utf-8-sig')
assert 'case "CO_Fighter40mmNoseAutocannon":\n                    return "co_fighter_nose_autocannon.png";' in source
for name in ('CarrierModuleListIconPatch','CarrierModuleSlotIconPatch','CarrierShipDetailIconPatch',
             'CarrierModulePanelIconPatch','CarrierCombatWeaponIconPatch','CarrierCombatWeaponStatusIconPatch'):
    assert name in source
assert 'if (____showingBollixed || ___weapon == null) return;' in source
assert '[HarmonyPatch(typeof(ShipWeaponUIController), "UpdateStatus", new Type[] { })]' in source
native=ROOT/'work/icon-reference/native/PavonisInteractive.TerraInvicta.SpaceCombat.UI.ShipWeaponUIController.decompiled.cs'
text=native.read_text(encoding='utf-8-sig')
for contract in ('public void Initialize(Weapon weapon, SpaceCombatCanvasController controller)',
                 'public void UpdateStatus()', 'private Weapon weapon;', 'private bool _showingBollixed;',
                 'public Image weaponIcon;', 'weaponTemplate.combatIconResource, weaponIcon'):
    assert contract in text,contract
report={'passed':True,'pngSize':im.size,'mode':im.mode,'alphaRange':alpha.getextrema(),
        'sha256':hashlib.sha256(icon.read_bytes()).hexdigest(),'nativeContractVerified':True,
        'scope':'CO_Fighter40mmNoseAutocannon only','jammedStatusPreserved':True,'gameCodeExecuted':False}
dest=ROOT/'work/icon-reference/nose-icon-audit.json'
dest.write_text(json.dumps(report,indent=2),encoding='utf-8')
print(json.dumps(report,indent=2))
