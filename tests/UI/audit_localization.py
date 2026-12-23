"""Check runtime translation coverage and aircraft-only display naming isolation."""
from pathlib import Path
import json, re
ROOT = Path(__file__).resolve().parents[2]
text = (ROOT / 'src/Runtime/UI/AviationEnglish.cs').read_text(encoding='utf-8-sig')
lit = r'"(?:[^"\\]|\\.)*"'
keys = {json.loads(m[1]) for m in re.finditer(r'^\s*\{ ('+lit+r'),', text, re.M)}
errors = []
count = 0
for p in (ROOT / 'src/Runtime').rglob('*.cs'):
    source = p.read_text(encoding='utf-8-sig')
    for m in re.finditer(r'AviationText\.T\(('+lit+r')\)', source):
        count += 1
        if json.loads(m[1]) not in keys: errors.append(str(p) + ': missing translation ' + m[1])
namepatch = (ROOT/'src/Runtime/Designer/AircraftClassName.cs').read_text(encoding='utf-8-sig')
assert 'if (tier == 0) return true;' in namepatch
assert 'noShipyardBuild =' not in namepatch
highlight = (ROOT/'src/Runtime/Hangars/HangarDesigner.cs').read_text(encoding='utf-8-sig').split('internal static void HighlightPairs',1)[1].split('internal static void RefreshPairTooltips',1)[0]
assert '.SetImage(' not in highlight, 'Hangars must not override native slot highlighting'
assert not errors, '\n'.join(errors)
print('PASS:', count, 'localized call sites covered;', len(keys), 'keys; aircraft-only naming and native highlighter preserved')
