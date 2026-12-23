"""Build an upload kit only; never install, launch the game or publish to Steam."""
from __future__ import annotations

import hashlib
import json
import re
import shutil
import struct
import zipfile
from pathlib import Path

from package_preview import validate_native_json_payloads

ROOT = Path(__file__).resolve().parents[1]
VERSION = '0.12.3'
NAME = 'Carrier Operations - 航母与舰载机'
BUILD = ROOT / 'work/workshop-0123/build'
COPY = ROOT / 'release/workshop'
KIT = ROOT / 'outputs' / f'SteamUpload-CarrierOperations-{VERSION}'
CONTENT = KIT / 'UploadContent'
NOTES = KIT / 'PublisherNotes'


def digest(path: Path) -> str:
    return hashlib.sha256(path.read_bytes()).hexdigest().upper()


def write(path: Path, value: str) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(value.rstrip() + '\n', encoding='utf-8')


def copy(source: Path, target: Path) -> None:
    target.parent.mkdir(parents=True, exist_ok=True)
    shutil.copyfile(source, target)


def player_manuals() -> tuple[str, str]:
    zh = (ROOT / 'README.txt').read_text(encoding='utf-8-sig')
    zh = zh.split('语言与开发测试')[0].replace('版本：0.12.3-dev', '版本：0.12.3 公开测试版')
    zh = zh.replace('对应航天战舰', '对应航空战舰')
    zh = zh.replace('AI 人类派系会根据', 'AI 人类派系的航空采购仍需更多长期战役验证。它们会根据')
    install_zh = '''安装要求

本模组含DLL，需要单独为Terra Invicta安装Unity Mod Manager（本版按0.33.0.0构建）。
Windows安装选择Terra Invicta和DoorstopProxy。下载：https://www.nexusmods.com/site/mods/21
订阅后，在游戏主菜单模组界面安装/启用本模组，勾选“使用模组”并重启。Ctrl+F10可检查UMM加载状态。
不需要ExoFighter Expansion或其他舰船扩展。不要同时启用本版与旧Integration Preview。
不要从已经使用新增船体及航空库存的战役中直接移除本模组。
其他大型模组、多人及非Windows平台的组合兼容性尚未验证。

'''
    zh = zh.replace('从第一架飞机开始', install_zh + '从第一架飞机开始', 1)
    zh += '''语言、测试与反馈

界面随游戏语言使用简体中文或英文，其余语言回退英文。
本版为公开测试版。AI派系自主采购、长期战役行为及航空平衡仍需更多实测；不表示所有功能已通过游戏内验收。
反馈请附游戏与模组版本、其他启用模组、复现步骤、存档及Player.log。
日志可通过游戏报错界面的“打开日志文件夹”找到。
安装参考：https://wiki.hoodedhorse.com/Terra_Invicta/Mods
'''
    en = (ROOT / 'README.en.txt').read_text(encoding='utf-8-sig')
    en = en.split('DEVELOPMENT TESTING')[0].replace('0.12.3 development preview', '0.12.3 public beta')
    en = en.replace('Human AI factions can develop designs',
                    'This logic still needs longer campaign testing. Human AI factions can develop designs')
    install_en = '''INSTALLATION
This DLL mod requires Unity Mod Manager installed separately (built against 0.33.0.0).
On Windows choose Terra Invicta and DoorstopProxy. Download: https://www.nexusmods.com/site/mods/21
Subscribe, install/enable in the main-menu Mods screen, check Use Mods and restart. Ctrl+F10 shows UMM status.
No ExoFighter Expansion or other ship expansion is required. Do not enable the old Integration Preview alongside this version.
Do not remove the mod from a campaign using its new hulls and aviation inventory.
Other overhaul combinations, multiplayer and non-Windows platforms are untested.

'''
    en = en.replace('GETTING STARTED', install_en + 'GETTING STARTED', 1)
    en += '''PUBLIC BETA AND FEEDBACK
Human-faction procurement, long-term campaign behavior and aviation balance need more testing. Inclusion in this beta does not imply full gameplay validation.
Report game/mod versions, other mods, reproduction steps, a relevant save and Player.log. The game's error dialog can open the log folder.
Installation reference: https://wiki.hoodedhorse.com/Terra_Invicta/Mods
'''
    assert 'CO_TEST_' not in zh + en and '标记测试档' not in zh
    return zh, en


def main() -> None:
    build = json.loads((BUILD / 'build-manifest.json').read_text(encoding='utf-8-sig'))
    assembly = BUILD / 'CarrierOperations.dll'
    if build.get('buildProfile') != 'workshop-public-beta' or build['version'] != VERSION:
        raise RuntimeError('Run Build.ps1 -Workshop -OutputDirectory work/workshop-0123/build first.')
    source_paths = list((ROOT / 'src').rglob('*.cs'))
    selected = {p.relative_to(ROOT).as_posix(): digest(p) for p in source_paths
                if 'Testing' not in p.relative_to(ROOT / 'src').parts}
    excluded = [p.relative_to(ROOT).as_posix() for p in source_paths
                if p.relative_to(ROOT).as_posix() not in selected]
    assert excluded == ['src/Runtime/Testing/FreshTestSetup.cs'], excluded
    assert selected == build['sources'], 'Public build sources are stale.'
    assert digest(assembly) == build['assemblySHA256']
    assert 0 < len(NAME.encode('utf-8')) < 128
    assert not re.search(r'[<>:"/\\|?*]', NAME)

    files: dict[str, Path] = {'CarrierOperations.dll': assembly,
        'Configuration/runtime.config': ROOT / 'src/Runtime/runtime.example.json',
        'Configuration/carrier-content-rules.config': ROOT / 'content/config/carrier-content-rules.json',
        'CHANGELOG.txt': COPY / 'CHANGELOG.txt', 'CREDITS.txt': COPY / 'CREDITS.txt',
        NAME + '.png': COPY / 'cover.png'}
    dev = ROOT / 'content/dev'
    for directory in ('Templates', 'Localization', 'Configuration', 'Icons'):
        for path in sorted((dev / directory).rglob('*')):
            if not path.is_file():
                continue
            dest = path.relative_to(dev)
            if directory == 'Templates':
                if path.suffix != '.json' or not path.name.startswith('TI'):
                    raise RuntimeError('Unexpected template payload: ' + str(path))
                dest = Path(path.name)
            elif directory == 'Icons' and path.suffix != '.png':
                continue
            elif directory == 'Configuration':
                dest = dest.with_suffix('.config')
            assert dest.as_posix() not in files
            files[dest.as_posix()] = path
    validate_native_json_payloads(files)
    for lang in ('chs', 'en'):
        assert any(k.startswith('Localization/' + lang + '/') for k in files)
    for family in ('orbital', 'surface'):
        for tier in (1, 2, 3):
            assert f'Icons/co_{family}_airbase_layout_{tier}.png' in files
    cover = (COPY / 'cover.png').read_bytes()
    assert cover[:8] == b'\x89PNG\r\n\x1a\n' and len(cover) < 1024 * 1024
    assert struct.unpack('>II', cover[16:24]) == (512, 512)
    assert not json.loads(files['Configuration/runtime.config'].read_text())['EnableAviationPerformanceLogging']

    for name, path in files.items():
        copy(path, CONTENT / name)
    zh, en = player_manuals()
    write(CONTENT / 'README.txt', zh)
    write(CONTENT / 'README.en.txt', en)
    modinfo = {'Id': 'CarrierOperations', 'Title': NAME, 'DisplayName': NAME,
        'Author': 'Carrier Operations contributors', 'Version': VERSION,
        'GameVersion': '1.0.65', 'ManagerVersion': '0.33.0.0',
        'AssemblyName': 'CarrierOperations.dll', 'EntryMethod': 'CarrierOperations.Runtime.Main.Load',
        'Requirements': [], 'LoadOrder': 110,
        'Description': 'Public beta: design and operate strike craft from carriers, orbital airbases and surface airfields. '
                       'Includes tactical launch, aircraft logistics, paid refits and orbital debris cleanup. '
                       'Requires Unity Mod Manager installed separately. English and Simplified Chinese. '
                       '公开测试版：航母、舰载机与航空基地；需要单独安装 Unity Mod Manager。'}
    write(CONTENT / 'ModInfo.json', json.dumps(modinfo, ensure_ascii=False, indent=2))
    expected_content = set(files) | {'README.txt', 'README.en.txt', 'ModInfo.json', 'workshop-manifest.txt'}
    actual_content = {p.relative_to(CONTENT).as_posix() for p in CONTENT.rglob('*') if p.is_file()}
    assert not (actual_content - expected_content), 'Unexpected files in upload folder: ' + str(actual_content-expected_content)
    for name in actual_content:
        assert not name.endswith(('.gz', '.log', '.cache', '.pdb', '.exe', '.bundle'))
        assert 'WorkshopItemInfo.xml' not in name and 'CO_TEST_' not in name
    assert sorted(n for n in actual_content if n.endswith('.dll')) == ['CarrierOperations.dll']
    hashes = {n: digest(CONTENT/n) for n in sorted(expected_content - {'workshop-manifest.txt'})}
    content_manifest = {'version': VERSION, 'channel': 'public-beta',
        'gameBaseline': '1.0.65', 'requiredLoader': 'Unity Mod Manager 0.33.0.0',
        'testFixtureCodeIncluded': False, 'files': hashes}
    write(CONTENT/'workshop-manifest.txt',json.dumps(content_manifest, ensure_ascii=False, indent=2))

    description_sizes = {}
    for name in ('description.chs.txt', 'description.en.txt', 'description.bilingual.txt'):
        value = (COPY/name).read_text(encoding='utf-8-sig')
        assert len(value.encode('utf-8')) < 8000
        description_sizes[name] = len(value.encode('utf-8'))
        copy(COPY/name, NOTES/name)
    for name in ('summary.txt', 'cover-generation.txt'):
        copy(COPY/name, NOTES/name)
    copy(COPY/'START_HERE.txt', KIT/'START_HERE.txt')
    record = {'version': VERSION, 'title': NAME, 'gameVersion': '1.0.65',
        'contentFiles': len(hashes)+1, 'compiledSourceFiles': len(selected),
        'excludedSourceFiles': excluded, 'assemblySHA256': digest(assembly),
        'gameAssemblySHA256': build['gameAssemblySHA256'],
        'previewBytes': len(cover), 'descriptionUtf8Bytes': description_sizes,
        'testSavesIncluded': False, 'gameOrLoaderAssembliesBundled': False,
        'personalLogsIncluded': False, 'privateFilesystemPathsInContentManifest': False,
        'existingInstallationChanged': False, 'gameLaunched': False, 'publishedToSteam': False,
        'validation': 'public build compiled; template layout, asset presence, loader metadata, image size and archive hashes checked'}
    # Only report checks executed against this exact game build and public DLL.
    for name, location in [('binary', 'binary-audit.json'), ('landing', 'landing-tests/landing-contracts.json')]:
        report_path = BUILD.parent / location
        if not report_path.is_file():
            continue
        audit = json.loads(report_path.read_text(encoding='utf-8-sig'))
        if (audit.get('modSHA256', audit.get('modSha256')) != record['assemblySHA256'] or
                audit.get('gameSHA256', audit.get('gameSha256')) != record['gameAssemblySHA256']):
            continue
        if not audit.get('passed'):
            raise RuntimeError(f'{name} compatibility check failed.')
        keys = ('memberRefs','gameMemberRefs','uniqueTargets','patchBindings','transpilerChecks','results','scope')
        record[name + 'Checks'] = {key: audit[key] for key in keys if key in audit}
    write(NOTES/'release-validation.txt',json.dumps(record, ensure_ascii=False, indent=2))

    expected_kit = {'UploadContent/'+p for p in expected_content} | {
        'START_HERE.txt', 'PublisherNotes/release-validation.txt',
        'PublisherNotes/summary.txt', 'PublisherNotes/cover-generation.txt',
        'PublisherNotes/description.chs.txt', 'PublisherNotes/description.en.txt',
        'PublisherNotes/description.bilingual.txt'}
    actual_kit = {p.relative_to(KIT).as_posix() for p in KIT.rglob('*') if p.is_file()}
    assert actual_kit == expected_kit, 'Unexpected files in release kit.'
    archive_path = ROOT/'outputs'/f'CarrierOperations-{VERSION}-SteamUpload.zip'
    with zipfile.ZipFile(archive_path,'w',zipfile.ZIP_DEFLATED) as archive:
        for relative in sorted(expected_kit):
            archive.write(KIT/relative, KIT.name+'/'+relative)
    with zipfile.ZipFile(archive_path) as archive:
        assert archive.testzip() is None
        for relative in expected_kit:
            assert hashlib.sha256(archive.read(KIT.name+'/'+relative)).hexdigest().upper() == digest(KIT/relative)
    report = dict(record, kitPath=str(KIT), zipPath=str(archive_path), zipBytes=archive_path.stat().st_size,
                  zipSHA256=digest(archive_path), archiveVerified=True)
    write(ROOT/'work/workshop-0123/package-report.json',json.dumps(report,ensure_ascii=False,indent=2))
    print(json.dumps(report,ensure_ascii=False,indent=2))


if __name__ == '__main__':
    main()
