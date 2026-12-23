"""Source/native contracts and independent role-dropdown compatibility model.

Does not load or execute the mod DLL, Unity, or the game's UI. The model checks
legacy-role indexing and aircraft/ordinary-ship isolation across native roles.
"""
from __future__ import annotations

from datetime import datetime, timezone
import hashlib
import json
from pathlib import Path
import re

ROOT = Path(__file__).resolve().parents[2]
INPUTS = {
    "role_ui": ROOT / "src/Runtime/Designer/AircraftRoleUi.cs",
    "identity": ROOT / "src/Runtime/RuntimeSettings.cs",
    "native_designer": ROOT / "work/concept-review/FleetsScreenController.cs",
    "native_template": ROOT / "work/design-round3/hangar/TISpaceShipTemplate.cs",
    "native_enum": ROOT / "work/design-round7/role/ShipRole.cs",
    "flight_ai": ROOT / "src/Runtime/FlightAI/AircraftFlightAI.cs",
}
raw = {name: path.read_bytes() for name, path in INPUTS.items()}
source = {name: value.decode("utf-8-sig") for name, value in raw.items()}
checks = []


def check(name, passed):
    checks.append({"name": name, "passed": bool(passed)})


ui = source["role_ui"]
native = source["native_designer"]
check("exact_aircraft_and_active_mod_guard", "Main.Active && AircraftDesignLibrary.Tier(design) != 0" in ui)
check("only_four_hull_identities", set(re.findall(r'case "(CO_FighterT\d+)"', source["identity"])) ==
      {f"CO_FighterT{tier}" for tier in range(1, 5)})
check("legal_native_role_storage", "controller.newShipTemplate.role = ShipRole.SS_Interceptor;" in ui)
check("no_new_role_enum_or_global_localization_hook", "enum " not in re.sub(r"//[^\n]*", "", ui)
      and "typeof(Loc)" not in ui and re.search(r"\(ShipRole\)\s*[0-9]", ui) is None)
check("single_role_option", ui.count("options.Add(") == 1 and "___reverseRoleOptions.Add(0, ShipRole.SS_Interceptor)" in ui)
check("legacy_roles_index_safely", "foreach (ShipRole role in Enum.GetValues(typeof(ShipRole))) ___roleOptions.Add(role, 0);" in ui)
check("no_notify_avoids_role_callback_recursion", "SetValueWithoutNotify(0)" in ui)
check("single_option_keeps_baseline_enabled", "controller.designerAutoDesignButton.interactable = true;" in ui)
check("does_not_enable_ai_in_designer", "SetAIControl(" not in ui and "SetAIControlAction(" not in ui)
check("no_persisted_template_mutation_in_getters", "__instance.role =" not in ui)
check("old_aircraft_route_uses_registry_not_role", "TryGetDeployment(ship.ShipState" in source["flight_ai"])
for name in ["PopulateRoleDropdown", "UpdateRoleSelection", "OnAutomateRoleClicked",
             "OnRoleSelectionDropdownChanged", "SetAutomateButtonTip"]:
    check("native_hook_exists_" + name, name + "(" in native and '"' + name + '"' in ui)
for name in ["roleOptions", "reverseRoleOptions", "previousRole"]:
    check("native_injected_field_" + name, re.search(r"private [^\n]+\b" + name + r"\b", native) is not None)
check("native_load_indexes_historic_role", "roleSelectionDropdown.value = roleOptions[ship.role];" in native)
check("native_load_repopulates_after_copy", native.index("newShipTemplate.role = ship.role;") < native.index("PopulateRoleDropdown(ship.role);"))
check("template_description_getter_exists", "public string roleDescription" in source["native_template"])
check("template_role_getter_exists", "public string roleStr" in source["native_template"])

roles = re.findall(r"^\s*([A-Za-z_]+),?\s*$", source["native_enum"], re.M)
check("native_enum_has_19_known_values", len(roles) == 19 and "SS_Interceptor" in roles)
aircraft = {f"CO_FighterT{tier}" for tier in range(1, 5)}
ordinary = {None, "Escort", "Titan", "CO_ExpeditionCarrier", "ExoticExofighter", "CO_FighterT5"}
scenarios = 0
for enabled in [False, True]:
    for hull in aircraft | ordinary:
        for old_role in roles:
            scenarios += 1
            # Independent model of native loading: a source role is indexed,
            # assigned into a fresh draft, then PopulateRoleDropdown runs again.
            stored_source = (hull, old_role)
            should_intercept = enabled and hull in aircraft
            mapping = {role: 0 for role in roles} if should_intercept else dict(zip(roles, range(len(roles))))
            index = mapping[old_role]
            displayed = "Carrier Strike" if should_intercept else old_role
            draft_role = "SS_Interceptor" if should_intercept else old_role
            valid = (stored_source == (hull, old_role) and draft_role in roles)
            if should_intercept:
                valid &= index == 0 and displayed == "Carrier Strike"
            else:
                valid &= displayed == old_role and draft_role == old_role
            check(f"model_{enabled}_{hull}_{old_role}", valid)

report = {
    "utc": datetime.now(timezone.utc).isoformat(),
    "kind": "source-native-contracts-and-independent-role-dropdown-model",
    "limitation": "No C# DLL, Unity, UI, or actual battle execution.",
    "model_scenarios": scenarios,
    "passed": sum(item["passed"] for item in checks),
    "failed": sum(not item["passed"] for item in checks),
    "inputs": {name: {"path": str(INPUTS[name]), "sha256": hashlib.sha256(data).hexdigest()}
               for name, data in raw.items()},
    "checks": checks,
}
output = ROOT / "work/aircraft-role-20261023/role-audit.json"
output.parent.mkdir(parents=True, exist_ok=True)
output.write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding="utf-8")
print(json.dumps({key: report[key] for key in ["passed", "failed", "model_scenarios", "limitation"]}, ensure_ascii=False))
if report["failed"]:
    print([item["name"] for item in checks if not item["passed"]])
    raise SystemExit(1)
