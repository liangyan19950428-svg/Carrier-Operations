"""Independent planar motion sanity check, not execution of Unity or C# AI.

Model the planner's sideways-plus-outward direction under bounded acceleration
after its conservative control delay. It checks a possible path to armored coast,
not a guarantee that the native navigation solver can realize the path.
"""
import json
import math
from pathlib import Path
from audit_flight_envelope import guideline_speed, sample_arc


def closest_linear(x, y, vx, vy):
    v2 = vx * vx + vy * vy
    time = max(0, min(180, -(x * vx + y * vy) / v2)) if v2 else 0
    return math.hypot(x + vx * time, y + vy * time)


def simulate(gravities, combined_delay):
    acceleration = gravities * 0.00980665 * 0.8
    speed = guideline_speed(600, 450, acceleration, combined_delay)
    x, y, vx, vy = 0.0, 600 - speed * combined_delay, 0.0, -speed
    minimum = math.hypot(x, y)
    spent_dv = 0.0
    dt = 0.05
    for step in range(1, 40001):
        distance = math.hypot(x, y)
        rx, ry = x / distance, y / distance
        outward = rx * vx + ry * vy
        if outward >= 0.1 and closest_linear(x, y, vx, vy) >= 420:
            return {"g": gravities, "combined_delay_seconds": combined_delay,
                    "approach_speed_km_s": round(speed, 6), "minimum_km": round(minimum, 6),
                    "time_to_coast_seconds": round((step - 1) * dt, 3),
                    "egress_delta_v_km_s": round(spent_dv, 6),
                    "outward_coast_speed_km_s": round(outward, 6)}
        tx, ty = vx - rx * outward, vy - ry * outward
        length = math.hypot(tx, ty)
        if length < 0.01:
            tx, ty = ry, -rx
            length = 1.0
        dx, dy = tx / length + 0.35 * rx, ty / length + 0.35 * ry
        length = math.hypot(dx, dy)
        ax, ay = acceleration * dx / length, acceleration * dy / length
        x += vx * dt + 0.5 * ax * dt * dt
        y += vy * dt + 0.5 * ay * dt * dt
        vx += ax * dt
        vy += ay * dt
        spent_dv += acceleration * dt
        minimum = min(minimum, math.hypot(x, y))
    raise AssertionError("No armored coast state reached")


def main():
    rows = [simulate(g, delay) for g in (1, 3, 5, 20) for delay in (9, 25, 67)]
    # This particular direction policy is not exactly a constant-speed turn;
    # independently ensure the conservative guide still permits a possible path.
    for row in rows:
        assert row["minimum_km"] > 400, row
        assert row["outward_coast_speed_km_s"] >= 0.1, row
    soft_limit_examples = []
    for gravities in (1, 3, 5, 20):
        acceleration = gravities * 0.00980665 * 0.8
        recommended = guideline_speed(600, 450, acceleration, 25)
        speed = recommended * 1.05
        immediate_limit = guideline_speed(650, 400, acceleration, 18)
        release_limit = guideline_speed(600, 400, acceleration, 25)
        sampled_minimum = sample_arc(600, speed, acceleration, 25)
        assert recommended < speed < immediate_limit
        assert speed < release_limit and 400 < sampled_minimum < 450
        soft_limit_examples.append({
            "g": gravities, "range_now_km": 650,
            "recommended_speed_km_s": recommended, "actual_speed_km_s": speed,
            "immediate_400km_turn_limit_km_s": immediate_limit,
            "release_400km_turn_limit_km_s": release_limit,
            "sampled_minimum_after_release_km": sampled_minimum,
            "expected_action": "stop further acceleration; retain Approach until release or actual hard-limit risk",
        })
    # A concrete low-g aircraft inheriting 2 km/s from its mother also demonstrates
    # why exceeding the soft recommendation alone must not abandon the whole pass.
    acceleration = 3 * 0.00980665 * 0.8
    assert guideline_speed(600, 450, acceleration, 25) < 2
    assert 2 < guideline_speed(600, 400, acceleration, 25)
    result = {"status": "independent_numeric_scenarios_passed", "cases": len(rows),
              "csharp_and_unity_execution": "not_run", "rows": rows,
              "soft_speed_limit_examples": soft_limit_examples,
              "three_g_inherited_2km_s_release_minimum_km": sample_arc(600, 2, acceleration, 25),
              "limits": ["Stationary single target; no future enemy maneuver assumed.",
                         "Bounded continuous direction changes after stated initial delay.",
                         "Native 10-second waypoint and attitude solver require in-game verification."]}
    output = Path(__file__).resolve().parents[2] / "work" / "aircraft-ai-20261022" / "lateral-egress-audit.json"
    output.write_text(json.dumps(result, indent=2), encoding="utf-8")
    print(json.dumps({"status": result["status"], "cases": len(rows), "output": str(output)}))


if __name__ == "__main__":
    main()
