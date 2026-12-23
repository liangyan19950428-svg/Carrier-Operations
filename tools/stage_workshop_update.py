"""Verify and stage one release. Does not send anything to Steam."""
import argparse
import hashlib
import json
from pathlib import Path
import shutil
import xml.etree.ElementTree as ET
import zipfile
import re
import difflib

ROOT = Path(__file__).resolve().parents[1]
TITLE = 'Carrier Operations - 航母与舰载机'
ITEM = '3832204754'

def need(ok, why):
    if not ok:
        raise SystemExit(why)

def read(p):
    return p.read_text(encoding='utf-8-sig').strip()

def sha(p):
    return hashlib.sha256(p.read_bytes()).hexdigest().upper()

def load(p):
    return json.loads(read(p))

def files(root):
    paths = list(root.rglob('*'))
    need(not any(p.is_symlink() or p.is_junction() for p in paths), 'Unexpected link')
    return {p.relative_to(root).as_posix():sha(p) for p in paths if p.is_file()}

def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('version')
    parser.add_argument('previous')
    parser.add_argument('--snapshot', type=Path)
    parser.add_argument('--original', type=Path, required=True, help='Path to this Steam item’s WorkshopItemInfo.xml')
    args = parser.parse_args()
    version = args.version
    for name in [version,args.previous]:
        need(re.fullmatch(r'\d+\.\d+\.\d+', name), 'Require numeric version')
    need(version != args.previous, 'Version unchanged')
    work = ROOT/'work'/('workshop-' + version.replace('.',''))
    snapshot = args.snapshot or work/'before'
    stage = work/'staged'
    kit = ROOT/'outputs'/('SteamUpload-CarrierOperations-' + version)
    src = kit/'UploadContent'
    new = read(kit/'PublisherNotes/description.bilingual.txt')
    old = read(snapshot/'description.txt')
    need('[b]' + args.previous + ' ' in old and '[b]' + version + ' ' in new, 'Review remote and local versions')
    need(0 < len(new.encode('utf-8')) < 8000 and '\x00' not in new, 'Invalid Workshop text')
    for line in old.splitlines():
        if 'Codex' in line:
            need(line in new, 'Check author attribution')
    manifest = load(src/'workshop-manifest.txt')
    info = load(src/'ModInfo.json')
    report = load(work/'package-report.json')
    need(info['Id']=='CarrierOperations' and info['Title']==TITLE and info['Version']==version==manifest['version']==report['version'], 'Identity mismatch')
    need(manifest['testFixtureCodeIncluded'] is False and manifest['channel']=='public-beta', 'Only public releases')
    inventory = files(src)
    need(inventory == dict(manifest['files'], **{'workshop-manifest.txt':sha(src/'workshop-manifest.txt')}), 'Unlisted or changed payload')
    need([n for n in inventory if n.lower().endswith('.dll')]==['CarrierOperations.dll'], 'Check DLL list')
    need(not any(n.lower().endswith(('.cache','.gz','.xml','.log','.exe','.pdb','.bat','.ps1')) for n in inventory), 'Unexpected payload')
    build = load(work/'build/build-manifest.json')
    need(build['buildProfile']=='workshop-public-beta' and build['version']==version and
         {p.relative_to(ROOT).as_posix():sha(p) for p in (ROOT/'src').rglob('*.cs') if 'Testing' not in p.parts} == build['sources'], 'Rebuild from current sources')
    for test_path in ('binary-audit.json','landing-tests/landing-contracts.json'):
        test = load(work/test_path)
        need(test['passed'] and test.get('modSHA256',test.get('modSha256'))==inventory['CarrierOperations.dll']==report['assemblySHA256']==build['assemblySHA256']
             and test.get('gameSHA256',test.get('gameSha256'))==report['gameAssemblySHA256']==build['gameAssemblySHA256'], 'Mismatched test results')
    archive = ROOT/'outputs'/('CarrierOperations-'+version+'-SteamUpload.zip')
    need(sha(archive)==report['zipSHA256'], 'Archive hash changed')
    with zipfile.ZipFile(archive) as z:
        tree = files(kit)
        need(z.testzip() is None and len(z.namelist())==len(tree), 'Archive layout or CRC error')
        for name, digest in tree.items():
            need(hashlib.sha256(z.read(kit.name+'/'+name)).hexdigest().upper()==digest,'Release differs from archive')
    base = ET.parse(args.original).getroot()
    need(base.findtext('PublishedFileId')==ITEM and base.findtext('Name')==TITLE and base.findtext('IconFileName')==TITLE+'.png', 'Wrong Workshop item')
    tags = read(snapshot/'tags.txt').split(',')
    need([t.text for t in base.findall('Tags/string')]==tags,'Review tags')
    note = read(src/'CHANGELOG.txt').split('\nCarrier Operations '+args.previous+' ',1)[0].strip()
    need(note.startswith('Carrier Operations '+version+' ') and len(note.encode())<4000, 'Review patch notes')
    print('\n'.join(difflib.unified_diff(old.splitlines(),new.splitlines(),n=0)))
    need(not stage.exists(), 'Stage exists. Check receipt and live state before another release.')
    stage.mkdir(parents=True)
    target = stage/'content'
    shutil.copytree(src, target)
    need(files(target)==inventory,'Staging copy changed')
    shutil.copyfile(args.original,stage/'original.xml')
    base.find('Description').text=new+'\n'
    xml = target/'WorkshopItemInfo.xml'
    ET.ElementTree(base).write(xml, encoding='utf-8', xml_declaration=True)
    need(ET.parse(xml).findtext('Description').strip()==new, 'Description did not round trip')
    for name,value in [('changes.txt',note),('new-description.txt',new)]:
        (stage/name).write_text(value,encoding='utf-8',newline='\n')
    verified = files(target)
    need(verified==dict(inventory, **{'WorkshopItemInfo.xml':sha(xml)}), 'Unexpected final file list')
    hashes = files(stage)
    summary = {'item':ITEM, 'version':version, 'files':hashes,'contentCount':len(verified),
               'contentBytes':sum(p.stat().st_size for p in target.rglob('*') if p.is_file()),
               'baseline':read(snapshot/'stamp.txt'),'priorDescription':sha(snapshot/'description.txt'),
               'zip':sha(archive), 'archiveEntries':len(tree)}
    (stage/'verified.json').write_text(json.dumps(summary,indent=2,ensure_ascii=False),encoding='utf-8')
    print('Verified release', version, summary['contentCount'],'files incl. XML', summary['contentBytes'],'bytes')
    print(stage)
if __name__=='__main__':
    main()

