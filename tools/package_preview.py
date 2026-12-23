"""Package the compiled campaign integration slice; does not install or enable it."""
from __future__ import annotations

import hashlib
import json
import zipfile
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
VERSION = "0.12.3"
PREFIX = "Carrier Operations Integration Preview/"


def digest(path: Path) -> str:
    return hashlib.sha256(path.read_bytes()).hexdigest().upper()


def collect_files() -> dict[str, Path]:
    """Map source assets to the native loader's safe installation layout."""
    files = {
        "CarrierOperations.dll": ROOT / "build/CarrierOperations.dll",
        "README.txt": ROOT / "README.txt",
        "tests/IN-GAME-ACCEPTANCE.txt": ROOT / "tests/IN-GAME-ACCEPTANCE.txt",
        "outputs/模型制作与导入说明.txt": ROOT / "outputs/模型制作与导入说明.txt",
        "outputs/0.4.0更新与测试说明.txt": ROOT / "outputs/0.4.0更新与测试说明.txt",
        "outputs/0.5.0更新与测试说明.txt": ROOT / "outputs/0.5.0更新与测试说明.txt",
        "outputs/0.6.0更新与测试说明.txt": ROOT / "outputs/0.6.0更新与测试说明.txt",
        "outputs/0.6.1修复与测试说明.txt": ROOT / "outputs/0.6.1修复与测试说明.txt",
        "outputs/0.6.2职责与测试说明.txt": ROOT / "outputs/0.6.2职责与测试说明.txt",
        "outputs/0.7.0空间站机库与测试说明.txt": ROOT / "outputs/0.7.0空间站机库与测试说明.txt",
        "outputs/0.7.1航空战力与测试说明.txt": ROOT / "outputs/0.7.1航空战力与测试说明.txt",
        "outputs/0.8.0动力系统扩展与测试说明.txt": ROOT / "outputs/0.8.0动力系统扩展与测试说明.txt",
        "outputs/0.8.1空港界面修复与测试说明.txt": ROOT / "outputs/0.8.1空港界面修复与测试说明.txt",
        "outputs/0.8.2同级航母模型与测试说明.txt": ROOT / "outputs/0.8.2同级航母模型与测试说明.txt",
        "outputs/0.9.0布局派系工程与全新测试说明.txt": ROOT / "outputs/0.9.0布局派系工程与全新测试说明.txt",
        "outputs/0.10.0机场出击清理与全新测试说明.txt": ROOT / "outputs/0.10.0机场出击清理与全新测试说明.txt",
        "outputs/0.10.1出击选择与飞机工期修复.txt": ROOT / "outputs/0.10.1出击选择与飞机工期修复.txt",
        "outputs/0.10.2机场战斗入场与界面修复.txt": ROOT / "outputs/0.10.2机场战斗入场与界面修复.txt",
        "outputs/0.10.3玩家说明与航空设施导航.txt": ROOT / "outputs/0.10.3玩家说明与航空设施导航.txt",
        "README.en.txt": ROOT / "README.en.txt",
        "outputs/0.11.0双语与航空平衡更新.txt": ROOT / "outputs/0.11.0双语与航空平衡更新.txt",
        "outputs/0.12.0航空后勤改装与AI测试说明.txt": ROOT / "outputs/0.12.0航空后勤改装与AI测试说明.txt",
        "outputs/0.12.1界面与性能更新.txt": ROOT / "outputs/0.12.1界面与性能更新.txt",
        "outputs/0.12.2航空设施管理图更新.txt": ROOT / "outputs/0.12.2航空设施管理图更新.txt",
        "outputs/0.12.3着陆崩溃修复与验证.txt": ROOT / "outputs/0.12.3着陆崩溃修复与验证.txt",
        "build-manifest.txt": ROOT / "build/build-manifest.json",
        "Configuration/runtime.config": ROOT / "src/Runtime/runtime.example.json",
        "Configuration/carrier-content-rules.config": ROOT / "content/config/carrier-content-rules.json",
    }
    for directory in ("Templates", "Localization", "Configuration", "Icons"):
        for path in (ROOT / "content/dev" / directory).rglob("*"):
            if not path.is_file():
                continue
            destination = path.relative_to(ROOT / "content/dev")
            if directory == "Templates":
                # Native JsonController only reads ModInfo next to each JSON.
                # Keep one root ModInfo: nested copies create duplicate entries
                # in the native mod menu even though UMM itself scans one level.
                if path.suffix != ".json" or path.name == "ModInfo.json":
                    raise RuntimeError("Unexpected native template payload: " + str(path))
                destination = Path(path.name)
            elif directory == "Configuration":
                if path.suffix == ".json":
                    destination = destination.with_suffix(".config")
            elif directory == "Icons" and path.suffix != ".png":
                # Generation prompts and reference notes remain in the source
                # package; the install package only needs the original PNGs.
                continue
            name = destination.as_posix()
            if name in files:
                raise RuntimeError("Duplicate installation destination: " + name)
            files[name] = path
    # Historical test notes are optional on a clean clone.
    files = {name: path for name, path in files.items()
             if not name.startswith("outputs/") or path.is_file()}
    validate_native_json_payloads(files)
    return files


def validate_native_json_payloads(files: dict[str, Path]) -> None:
    for name, path in files.items():
        # The native scanner uses Contains, not an extension comparison: a
        # suffix such as .json.txt is unsafe too. Check the entire relative path.
        if ".json" not in name:
            continue
        if "/" in name or not name.startswith("TI") or not name.endswith("Template.json"):
            raise RuntimeError("Non-template JSON would enter the native scanner: " + name)
        value = json.loads(path.read_text(encoding="utf-8-sig"))
        if not isinstance(value, list) or not all(
            isinstance(item, dict) and isinstance(item.get("dataName"), str)
            for item in value
        ):
            raise RuntimeError("Native template must be an array of named objects: " + name)


def main() -> None:
    build = json.loads((ROOT / "build/build-manifest.json").read_text(encoding="utf-8-sig"))
    assembly = ROOT / "build/CarrierOperations.dll"
    if build["version"] != VERSION + "-dev":
        raise RuntimeError("Build version differs from the installation package version.")
    if digest(assembly) != build["assemblySHA256"]:
        raise RuntimeError("Compiled DLL does not match the build record.")
    sources = {p.relative_to(ROOT).as_posix(): digest(p) for p in (ROOT / "src").rglob("*.cs")}
    if sources != build["sources"]:
        raise RuntimeError("Sources changed after compilation. Run Build.ps1 before packaging.")
    files = collect_files()
    mod_info = {
        "Id": "CarrierOperations",
        "Title": "Carrier Operations — Integration Preview",
        "DisplayName": "Carrier Operations — Integration Preview",
        "Author": "Carrier Operations contributors",
        "Version": VERSION,
        "GameVersion": "1.0.65",
        "ManagerVersion": "0.33.0.0",
        "AssemblyName": "CarrierOperations.dll",
        "EntryMethod": "CarrierOperations.Runtime.Main.Load",
        "Requirements": [],
        "LoadOrder": 110,
        "Description": "Design four tiers of strike aircraft and operate them from carriers, orbital airbases "
            "and surface airfields. Carriers can launch one attack wave per battle and use limited reserves "
            "to refuel and rearm survivors. Airports can defend nearby space or attack targets in supported orbits; "
            "surviving aircraft recover after seven operational days. Build replacements, clear orbital debris "
            "and choose dedicated aircraft AI or manual control. Transfer aircraft between owned airbases and carriers, "
            "refit aircraft and aviation ships, and face human factions that purchase and maintain their own aviation forces. "
            "Includes English and Simplified Chinese. See README.txt or README.en.txt for instructions. "
            "Named blueprint and transfer dropdowns show compatible capacity; selected aircraft remain highlighted. "
            "Development preview: continue the 0.12.0 test campaign; in-game validation is still required.",
    }
    manifest = {
        "status": "developer-campaign-integration-not-gameplay-release",
        "gameLaunchTested": False,
        "installed": False,
        "files": {name: digest(path) for name, path in files.items()},
    }
    output = ROOT / "outputs" / f"CarrierOperations-{VERSION}-integration-preview.zip"
    output.parent.mkdir(parents=True, exist_ok=True)
    with zipfile.ZipFile(output, "w", zipfile.ZIP_DEFLATED) as archive:
        for name, path in sorted(files.items()):
            archive.write(path, PREFIX + name)
        archive.writestr(PREFIX + "ModInfo.json", json.dumps(mod_info, ensure_ascii=False, indent=2))
        archive.writestr(PREFIX + "preview-manifest.txt", json.dumps(manifest, indent=2))
    with zipfile.ZipFile(output) as archive:
        if archive.testzip() is not None:
            raise RuntimeError("Archive CRC check failed.")
        for name, expected in manifest["files"].items():
            if hashlib.sha256(archive.read(PREFIX + name)).hexdigest().upper() != expected:
                raise RuntimeError("Archived content differs: " + name)
        assemblies = [name for name in archive.namelist() if name.lower().endswith(".dll")]
        if assemblies != [PREFIX + "CarrierOperations.dll"]:
            raise RuntimeError("Unexpected binary dependency in the preview package.")
    print(json.dumps({"output": str(output), "bytes": output.stat().st_size,
                      "sha256": digest(output), "integrityVerified": True}, indent=2))


if __name__ == "__main__":
    main()
