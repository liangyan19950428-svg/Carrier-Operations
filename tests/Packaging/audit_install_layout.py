"""Check the native mod scanner's format contract without loading any game DLL."""
from __future__ import annotations

import argparse
import importlib.util
import json
from pathlib import Path
import sys
import zipfile

ROOT = Path(__file__).resolve().parents[2]
sys.dont_write_bytecode = True


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--archive", type=Path)
    args = parser.parse_args()
    spec = importlib.util.spec_from_file_location("carrier_package_preview", ROOT / "tools/package_preview.py")
    package = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(package)
    mapped = package.collect_files()
    expected_templates = {p.name for p in (ROOT / "content/dev/Templates").glob("*.json")}
    payload = {name: path.read_bytes() for name, path in mapped.items()}
    if args.archive:
        with zipfile.ZipFile(args.archive) as archive:
            assert archive.testzip() is None, "Archive CRC failure"
            assert all(n.startswith(package.PREFIX) for n in archive.namelist()), "Unexpected archive root"
            assert len(archive.namelist()) == len(set(archive.namelist())), "Repeated archive entries"
            payload = {n[len(package.PREFIX):]: archive.read(n) for n in archive.namelist()}
        assert [n for n in payload if "ModInfo.json" in n] == ["ModInfo.json"], "Native mod menu would list duplicate metadata"
        info = json.loads(payload["ModInfo.json"])
        assert info["Id"] == "CarrierOperations" and info["Version"] == package.VERSION
        assert info["LoadOrder"] == 110
        assert info["EntryMethod"] == "CarrierOperations.Runtime.Main.Load"
    # These are the exact native scanner predicates, not just suffix checks.
    scanned = {name for name in payload if ".json" in name and "ModInfo.json" not in name}
    assert scanned == expected_templates, "Non-template JSON or missing template in installed tree"
    count = 0
    for name in scanned:
        assert "/" not in name, "Template must share the root ModInfo load order"
        items = json.loads(payload[name].decode("utf-8-sig"))
        assert isinstance(items, list) and all(isinstance(x, dict) and x.get("dataName") for x in items)
        count += len(items)
    required_configs = (
        "runtime.config", "aircraft-equipment.config", "aircraft-design-examples.config",
        "carrier-content-rules.config",
    )
    for name in required_configs:
        assert isinstance(json.loads(payload["Configuration/" + name].decode("utf-8-sig")), dict)
    for bad in ("Configuration/runtime.json", "Configuration/runtime.json.txt",
                "Icons/generation-prompts.json", "Templates/TIShipHullTemplate.json"):
        try:
            package.validate_native_json_payloads({bad: ROOT / "src/Runtime/runtime.example.json"})
        except RuntimeError:
            pass
        else:
            raise AssertionError("Unsafe layout was accepted: " + bad)
    print(json.dumps({"passed": True, "packageVersion": package.VERSION,
                      "templateFiles": len(scanned), "templateEntries": count,
                      "configurationFiles": len(required_configs), "negativeCases": 4,
                      "archiveVerified": args.archive is not None,
                      "gameCodeExecuted": False}, indent=2))


if __name__ == "__main__":
    main()
