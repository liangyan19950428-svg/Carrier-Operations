"""Launch NaN regression audit: source contracts + independent geometry model.

Does not execute the C# mod or Unity. It reads a pinned 1,000-line historical
0.5.0 log snapshot, never opens live game logs/saves, and writes reports only
under project work/. Snapshot provenance is stored beside the input.
"""
from __future__ import annotations

from dataclasses import dataclass
from hashlib import sha256
from itertools import islice
import json
import math
from pathlib import Path
import re
import struct

ROOT = Path(__file__).resolve().parents[2]
OUT = ROOT / "work/feedback-20261023"
PATHS = {
    "safety": "src/Runtime/Deployment/AircraftLaunchSafety.cs",
    "launch": "src/Runtime/Deployment/NativeAircraftLaunch.cs",
    "tactical": "src/Runtime/Deployment/TacticalDeployment.cs",
    "native_navigation": "work/design-round4/kinetics/WaypointNavigationController.cs",
    "native_ship": "work/design-round3/launch/CombatShipController.cs",
    "native_manager": "work/design-round3/launch/SpaceCombatManager.cs",
    "hulls": "content/dev/Templates/TIShipHullTemplate.json",
}
DATA = {key: (ROOT / path).read_bytes() for key, path in PATHS.items()}
SOURCE = {key: data.decode("utf-8-sig") for key, data in DATA.items()}
CHECKS = []
SCENARIOS = []


def check(name, passed, kind="source_contract", detail=None):
    CHECKS.append({"name": name, "passed": bool(passed), "kind": kind, "detail": detail})


def body(key, signature):
    source = SOURCE[key]
    start = source.index(signature)
    masked = re.sub(r'//[^\n]*|/\*.*?\*/|@"(?:""|[^"])*"|"(?:\\.|[^"\\])*"',
                    lambda match: " " * len(match.group()), source, flags=re.S)
    opening = masked.index("{", start)
    depth, end = 1, opening + 1
    while depth:
        depth += (masked[end] == "{") - (masked[end] == "}")
        end += 1
    return source[opening + 1:end - 1]


def source_contracts():
    safety, launch = SOURCE["safety"], SOURCE["launch"]
    create = body("launch", "private static CombatShipController Create(")
    check("safe exit selected before native creation", create.index("AircraftLaunchSafety.FindExit(") < create.index("CreateShip.Invoke("))
    check("path validated before AI and roster registration", create.index("AircraftLaunchSafety.ValidateCreated(") < create.index("fleet.activeShipControllers.Add("))
    check("nonfinite mother velocity rejected", "if (!AircraftLaunchSafety.Finite(velocity))" in create)
    check("failed creation removes native controller", "DiscardController(manager, partial)" in create and "Discard(manager, ship)" in create)
    commit = body("tactical", "private static bool LaunchReady(")
    check("inventory launch commits after validated native create", commit.index("NativeAircraftLaunch.Create(") < commit.index("CommitLaunch("))
    check("old 350m exit spacing removed", "0.35f" not in create)
    occupied = body("safety", "private static List<OccupiedSpace> Occupied(")
    check("all active ships considered without faction filter", "manager.activeShips" in occupied and "faction" not in occupied)
    check("all station physical colliders included, even unarmed facilities", "manager.habModelController" in occupied and "GetComponentsInChildren<Collider>()" in occupied)
    check("candidate excludes already-occupied volumes", "Clear(candidate, radius, occupied)" in safety and "for (int attempt = 0; attempt < 256; attempt++)" in safety)
    check("bounded candidate search fails closed", "母舰周围没有足够的安全起飞空间" in safety)
    check("candidate scale follows native model setting", "manager.modelScalingFactor * 0.75f" in safety)
    check("actual collider bounds checked after creation", "Clear(ship.position, Radius(ship), Occupied(manager, ship))" in safety)
    check("native frozen avoidance box contributes to radius", '"_collisionBoxSize"' in safety and "CollisionBox.GetValue" in safety)
    valid = body("safety", "internal static void ValidateCreated(")
    check("initial path checks now midpoint and every endpoint", "CheckFrame(navigation, now)" in valid and "TotalSeconds * 0.5" in valid and "CheckFrame(navigation, point.Timing)" in valid)
    check("initial waypoint timing strictly increases", "point.Timing <= previous" in valid)
    check("initial position velocity acceleration rotation and spin checked", all(x in body("safety", "private static void CheckFrame(") for x in ("PositionAtTime", "VelocityAtTime", "AccelerationAtTime", "RotationAtTime", "AngularVelocityAt_Rad")))
    guard = body("safety", "internal static bool ValidAvoidance(")
    check("avoidance guard only affects registered temporary aircraft", "!Main.Active || ship == null || !CarrierDeployment.IsTemporaryAircraft(ship)" in guard)
    check("past present and tiny positive collision time rejected", "(impact - now).TotalSeconds > 0.001" in guard)
    check("avoidance vectors and clearance checked", all(x in guard for x in ("Finite(displacement)", "Finite(relativeVelocity)", "Finite(clearance)", "clearance > 0f")))
    check("future waypoint and finite current path required", all(x in guard for x in ("untilPoint > 0", "Finite(next.Position)", "Finite(navigation.PositionAtTime(now))", "Finite(navigation.VelocityAtTime(now))", "Finite(navigation.RotationAtTime(now))")))
    check("avoidance magnitude bounded below squared-float overflow", "Math.Sqrt(Single.MaxValue) * 0.1" in guard)
    check("native float multiplication checked before division", "float nativeProduct = clearance * (float)untilPoint" in guard and "Finite(nativeProduct)" in guard)
    check("vector norm overflow checked", "Finite(displacement.sqrMagnitude)" in guard and "Finite(relativeVelocity.sqrMagnitude)" in guard and "Finite(next.Position.sqrMagnitude)" in guard)
    check("guard has no transform/velocity mutation", "transform." not in guard and "SetInitialVelocityVector" not in guard and "Propose" not in guard)
    check("rejection diagnostics rate limited and cleared at teardown", "warned.Add(ship)" in guard and 'HarmonyPatch(typeof(SpaceCombatManager), "OnDestroy")' in safety and "warned.Clear()" in safety)

    native_detect = body("native_navigation", "private (TIDateTime time, Vector3 displacement, CombatShipController ship) DetectCollisions(")
    native_check = body("native_navigation", "private void CheckForCollisions(")
    native_avoid = body("native_navigation", "private void AssignAvoidanceReposition(")
    check("native detection omits current-time segment clipping", "currentTime" not in native_detect)
    check("native paused collision check draws warning and returns", "if (_gameTime.Paused || flag || flag2)" in native_check and native_check.index("return;") < native_check.index("AssignAvoidanceReposition("))
    check("native avoidance divides by unguarded time-to-impact", "timeAt.DifferenceInSeconds(currentTime)" in native_avoid and "minDistToAvoidCollision * num / num2" in native_avoid and "float.IsNaN" not in native_avoid)
    check("native avoidance feeds first waypoint trajectory", "_waypoints[0].AdjustPlacement(start, proposedWaypoint, nextWaypoint.Position)" in native_avoid)
    update = body("native_ship", "private void HandleShipStandardUpdate(")
    check("native path update precedes model positioning", update.index("UpdateWaypoints(") < update.index("UpdateShipPositioning("))
    positioning = body("native_ship", "private void UpdateShipPositioning(")
    check("native accepts path velocity and position without finite guard", "velocityVector = _waypointNavigationController.VelocityAtTime(currentTime)" in positioning and "transform.localPosition = _waypointNavigationController.PositionAtTime(currentTime)" in positioning and "IsNaN" not in positioning)
    check("native model scales supported by geometry model", "modelScalingFactor => 0.01f * GetScalingAdjustmentFactor()" in SOURCE["native_manager"] and "_cachedScalingAdjustmentFactor = 0.1f" in SOURCE["native_manager"])


@dataclass
class Occupant:
    position: tuple[float, float, float]
    radius: float
    name: str


def dist(a, b):
    return math.sqrt(sum((x-y)**2 for x, y in zip(a, b)))


def clear(position, radius, occupied):
    return all(dist(position, item.position) + 1e-10 >= radius + item.radius + .025 for item in occupied)


def exit_position(origin, yaw, mother_radius, estimate_radius, index, occupied):
    spacing = estimate_radius * 2 + .05
    first = mother_radius + estimate_radius + .1
    for attempt in range(256):
        lane = index + attempt
        side, column, band = (1 if lane % 2 == 0 else -1), lane // 2 % 8, lane // 16
        vertical = 0 if band == 0 else (band + 1) // 2 * spacing * (-1 if band % 2 == 0 else 1)
        x, y = side * (first + column * spacing), vertical
        candidate = (origin[0] + x * math.cos(yaw), origin[1] + y, origin[2] - x * math.sin(yaw))
        if clear(candidate, estimate_radius, occupied):
            return candidate
    return None


def geometry_models():
    hulls = {row["dataName"]: row for row in json.loads(SOURCE["hulls"])}
    fighter_names = [f"CO_FighterT{tier}" for tier in range(1, 5)]
    for scale in (.001, .01):
        for number, mothers in ((16, 1), (64, 1), (64, 4)):
            for yaw in (0, math.pi / 2, 1.17):
                radius = 205 * scale
                carriers = [Occupant((i * radius * 2.8, 0, 0), radius, f"carrier-{i}") for i in range(mothers)]
                # Deliberately occupy likely exits with ordinary ship and station spheres.
                occupied = carriers[:] + [Occupant((radius * 2.1, 0, .1), radius*.7, "ordinary-ship"),
                                           Occupant((-radius*2.0, 0, -.1), radius*.8, "station")]
                initial = occupied[:]
                launched = []
                all_clear = True
                for index in range(number):
                    hull = hulls[fighter_names[(index * 3) % 4]]
                    estimate = max(hull["length_m"], hull["width_m"]) * scale * .75
                    # An enclosing ellipsoid/box proxy; final runtime checks actual mesh bounds.
                    actual = math.sqrt(hull["length_m"]**2 + hull["width_m"]**2 + (hull["width_m"]*.5)**2) * scale / 2
                    mother = carriers[index % mothers]
                    position = exit_position(mother.position, yaw, mother.radius, estimate, index // mothers, occupied)
                    if position is None or not clear(position, actual, occupied):
                        all_clear = False
                        break
                    aircraft = Occupant(position, actual, f"aircraft-{index}")
                    occupied.append(aircraft)
                    launched.append(aircraft)
                min_margin = min((dist(a.position, b.position) - a.radius - b.radius for i, a in enumerate(launched)
                                  for b in initial + launched[:i]), default=0)
                name = f"geometry scale={scale} aircraft={number} mothers={mothers} yaw={yaw:.2f}"
                check(name, all_clear and len(launched) == number and min_margin >= .025 - 1e-10, "independent_geometry")
                SCENARIOS.append({"name": name, "spawned": len(launched), "minimum_margin_km": min_margin/.05,
                                  "maximum_distance_from_origin_km": max((dist(a.position, (0,0,0))/.05 for a in launched), default=0)})
        hull = hulls["CO_FighterT1"]
        old_same_side_spacing = .35 * .05
        native_sum_radius = hull["length_m"] * scale
        check(f"old 350m exits overlap even scale={scale}", old_same_side_spacing < native_sum_radius, "regression_counterexample")
    blocked = [Occupant((0,0,0), 1e9, "blocked-volume")]
    check("finite search fails closed when no safe exit exists", exit_position((0,0,0),0,2,.15,0,blocked) is None, "independent_geometry")
    check("actual larger-than-estimated collider rejected before commit", not clear((1,0,0),.6,[Occupant((0,0,0),.5,"mother")]), "independent_geometry")


def f32(value):
    try:
        return struct.unpack('f', struct.pack('f', value))[0]
    except OverflowError:
        return math.copysign(float('inf'), value)


def valid_avoidance(lead, waypoint_lead, clearance=.1, displacement=(.1,0,0), velocity=(0,0,0), aircraft=True):
    if not aircraft:
        return True
    if lead is None or not all(math.isfinite(x) for x in displacement + velocity + (clearance,)) or clearance <= 0 or lead <= .001:
        return False
    if not all(math.isfinite(f32(sum(f32(x*x) for x in vec))) for vec in (displacement, velocity)):
        return False
    offset = clearance * waypoint_lead / lead
    return (waypoint_lead > 0 and math.isfinite(offset) and math.isfinite(f32(lead))
            and math.isfinite(f32(clearance*f32(waypoint_lead)))
            and offset < math.sqrt(3.4028234663852886e38)*.1)


def guard_models():
    cases = [
        ("present impact rejected", dict(lead=0, waypoint_lead=60), False),
        ("past impact rejected", dict(lead=-10, waypoint_lead=60), False),
        ("tiny impact rejected", dict(lead=.0005, waypoint_lead=10), False),
        ("threshold impact rejected", dict(lead=.001, waypoint_lead=10), False),
        ("ordinary ship bypasses impact guard", dict(lead=0, waypoint_lead=60, aircraft=False), True),
        ("normal aircraft future collision preserved", dict(lead=5, waypoint_lead=60), True),
        ("ten-second aircraft future collision preserved", dict(lead=5, waypoint_lead=10), True),
        ("expired next point rejected", dict(lead=5, waypoint_lead=0), False),
        ("missing impact rejected", dict(lead=None, waypoint_lead=60), False),
        ("NaN displacement rejected", dict(lead=5, waypoint_lead=60, displacement=(float('nan'),0,0)), False),
        ("infinite relative velocity rejected", dict(lead=5, waypoint_lead=60, velocity=(float('inf'),0,0)), False),
        ("zero clearance rejected", dict(lead=5, waypoint_lead=60, clearance=0), False),
        ("unsafe squared-float magnitude rejected", dict(lead=1, waypoint_lead=60, clearance=1e20), False),
        ("finite vector with overflowing norm rejected", dict(lead=5, waypoint_lead=60, displacement=(1e30,0,0)), False),
        ("float product overflow rejected despite safe final double result", dict(lead=1e30, waypoint_lead=1e30, clearance=1e10), False),
    ]
    for name, args, expected in cases:
        check(name, valid_avoidance(**args) == expected, "independent_guard_model")
    # IEEE-754 degeneration independent of C#/Unity: 0 * infinity is NaN.
    check("unguarded zero-impact displacement has NaN component", math.isnan(0.0 * float('inf')), "regression_counterexample")


def log_evidence():
    # A historical regression must not depend on whichever game session last
    # overwrote Player.log. This exact 0.5.0 failure was recovered from the
    # previous-session log on 2026-10-23 and copied once into project evidence.
    log = OUT / "launch-nan-0.5.0-first1000.snapshot.txt"
    expected_sha256 = "5ad685023da8aceab5eca61f7aaf1e6a5cc58d5204b767c36a4e2662e61d0d20"
    if not log.is_file():
        check("observed all sixteen native aircraft created before NaN", False,
              "historical_log_evidence", "Pinned 0.5.0 snapshot missing; do not substitute a live log.")
        return {"available": False, "source": str(log), "expected_sha256": expected_sha256}
    actual_sha256 = sha256(log.read_bytes()).hexdigest()
    with log.open(encoding="utf-8-sig", errors="replace") as stream:
        lines = list(islice(stream, 1000))
    extract = "".join(f"{i}: {line}" for i, line in enumerate(lines, 1) if i >= 695)
    evidence = OUT / "launch-nan-first-1000-lines-excerpt.txt"
    evidence.write_text(extract, encoding="utf-8")
    relevant = [(i,line.strip()) for i,line in enumerate(lines,1) if "已放飞 16" in line or "Infinity or NaN" in line]
    ids = list(dict.fromkeys(re.findall(r'Space Combat Container/(\d+)/', "".join(line for _,line in relevant))))
    spawned = [(i,line.strip()) for i,line in enumerate(lines,1) if "Adding ship to CombatManager" in line and "Biter /" in line]
    check("observed all sixteen native aircraft created before NaN",
          actual_sha256 == expected_sha256 and "Version '0.5.0'" in "".join(lines) and
          len(spawned) == 16 and relevant and "已放飞 16" in relevant[0][1], "historical_log_evidence")
    return {"available": True, "source": str(log), "source_size_bytes": log.stat().st_size,
            "source_sha256": actual_sha256, "expected_sha256": expected_sha256,
            "provenance": str(OUT / "launch-nan-0.5.0-snapshot-provenance.json"),
            "read_limit_lines": 1000, "excerpt": str(evidence.relative_to(ROOT)),
            "excerpt_sha256": sha256(evidence.read_bytes()).hexdigest(), "first_affected_ids": ids,
            "launch_and_first_error": relevant[:4]}


def main():
    OUT.mkdir(parents=True, exist_ok=True)
    source_contracts()
    geometry_models()
    guard_models()
    evidence = log_evidence()
    report = {"scope": "Static C# and decompiled native-source contracts plus independent Python geometry/guard models. No Unity or mod C# execution; no game or save mutation.",
              "input_sha256": {PATHS[key]: sha256(value).hexdigest() for key, value in DATA.items()},
              "checks": CHECKS, "geometry_scenarios": SCENARIOS, "log_evidence": evidence,
              "passed": sum(row["passed"] for row in CHECKS), "failed": sum(not row["passed"] for row in CHECKS)}
    path = OUT / "launch-safety-audit.json"
    path.write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding="utf-8")
    print(json.dumps({"passed": report["passed"], "failed": report["failed"], "report": str(path),
                      "failures": [row["name"] for row in CHECKS if not row["passed"]]}, ensure_ascii=False))
    raise SystemExit(bool(report["failed"]))


if __name__ == "__main__":
    main()
