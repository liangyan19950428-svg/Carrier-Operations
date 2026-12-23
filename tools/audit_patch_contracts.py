"""Check the installed assembly's disassembled IL against narrow transpiler contracts.

Input is ILSpy's `-il` output; no game code or generated test executable is run.
This validates patch locations, not Harmony application or gameplay.
"""
from __future__ import annotations

import argparse
import json
import re
from pathlib import Path

CONTRACTS = {
    "TISpaceShipTemplate::get_propellantMass_tons": ("literal", 100.0, 1),
    "TISpaceShipTemplate::singlePropellantTankCost": ("literal", 100.0, 1),
    "TISpaceShipTemplate::propellantTanksBuildCost": ("literal", 100.0, 1),
    "TISpaceShipTemplate::GetIdealPropellentTankCount": ("literal", 100.0, 1),
    "TISpaceShipState::ApplyInternalDamage": ("literal", -100.0, 1),
    "TISpaceShipState::ApplyInternalRadiationDamage": ("literal", -100.0, 1),
    "TISpaceShipState::GetPreferredPropellantTankCost":
        ("call", "TISpaceShipTemplate::singlePropellantTankCost(", 1),
    "FleetsScreenController::UpdateConstructionManager":
        ("field", "TIFactionState::shipDesigns", 1),
}


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--il", type=Path, required=True)
    parser.add_argument("--output", type=Path)
    args = parser.parse_args()
    bodies: dict[str, list[str]] = {}
    current: list[str] = []
    with args.il.open(encoding="utf-8-sig") as source:
        for line in source:
            if line.lstrip().startswith(".method "):
                current = []
            current.append(line)
            if "} // end of method " in line:
                name = line.split("} // end of method ", 1)[1].strip()
                if name in CONTRACTS:
                    bodies.setdefault(name, []).append("".join(current))
                current = []
    results = []
    for name, (kind, value, expected) in CONTRACTS.items():
        matches = bodies.get(name, [])
        # This overloaded method has exactly one (faction) body with the constant;
        # the (faction, resource) overload delegates without a mass literal.
        if name in {
            "TISpaceShipTemplate::propellantTanksBuildCost",
            "TISpaceShipTemplate::GetIdealPropellentTankCount",
        }:
            matches = [body for body in matches if "ldc.r4 100" in body]
        body = matches[0] if len(matches) == 1 else ""
        if kind == "literal":
            count = sum(float(v) == value for v in re.findall(r"ldc\.r4\s+([-+0-9.eE]+)", body))
        elif kind == "call":
            count = sum("call" in line and value in line for line in body.splitlines())
        else:
            count = sum("ldfld " in line and value in line for line in body.splitlines())
        results.append({
            "method": name, "uniqueBody": len(matches) == 1,
            "expected": expected, "actual": count,
            "passed": len(matches) == 1 and count == expected,
        })
    report = {
        "validation": "static-native-IL-patch-contracts",
        "passed": all(result["passed"] for result in results),
        "contracts": results,
        "gameCodeExecuted": False,
        "harmonyApplicationTested": False,
    }
    serialized = json.dumps(report, indent=2)
    if args.output:
        args.output.parent.mkdir(parents=True, exist_ok=True)
        args.output.write_text(serialized, encoding="utf-8")
    print(serialized)
    if not report["passed"]:
        raise SystemExit(1)


if __name__ == "__main__":
    main()
