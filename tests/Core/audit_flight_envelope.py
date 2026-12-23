"""Independent numerical flight-envelope audit; does not execute the C# planner.

Checks the physical quarter-turn bound used by the planner against sampled circular
trajectories. Real Unity steering, collision avoidance and target behavior require
in-game tests and are deliberately not claimed by this audit.
"""
import json
import math
from pathlib import Path


def guideline_speed(distance, minimum, acceleration, delay):
    low = 0.0
    high = math.sqrt(acceleration * (distance * distance - minimum * minimum)
                     / (2.0 * minimum))
    for _ in range(80):
        speed = (low + high) / 2.0
        at_turn = distance - speed * delay
        radius = speed * speed / acceleration
        separation = math.hypot(at_turn, radius) - radius
        if at_turn >= minimum and separation >= minimum:
            low = speed
        else:
            high = speed
    return low


def sample_arc(distance, speed, acceleration, delay):
    """Sample positions, rather than using the closest-circle-distance formula."""
    radius = speed * speed / acceleration
    turn_distance = distance - speed * delay
    minimum = turn_distance
    for step in range(20001):
        angle = 0.5 * math.pi * step / 20000
        x = radius * (1.0 - math.cos(angle))
        y = turn_distance - radius * math.sin(angle)
        minimum = min(minimum, math.hypot(x, y))
    return minimum


def main():
    rows = []
    for gravities in (1, 3, 5, 20):
        for delay in (9, 37, 67):
            acceleration = gravities * 0.00980665 * 0.8
            speed = guideline_speed(600, 450, acceleration, delay)
            minimum = sample_arc(600, speed, acceleration, delay)
            overspeed_minimum = sample_arc(600, speed * 1.05, acceleration, delay)
            assert abs(minimum - 450) < 0.001
            assert overspeed_minimum < 450
            rows.append({
                "max_acceleration_g": gravities,
                "usable_fraction": 0.8,
                "control_and_discharge_delay_s": delay,
                "approach_speed_guideline_km_s": round(speed, 6),
                "turn_delta_v_km_s": round(speed * math.pi / 2, 6),
                "sampled_minimum_km": round(minimum, 6),
                "five_percent_overspeed_minimum_km": round(overspeed_minimum, 6),
            })
    # Low-g plane already at 3 km/s and 650 km needs to turn before the 600 km gate.
    low_g_limit = guideline_speed(650, 400, 3 * 0.00980665 * 0.8, 2)
    assert low_g_limit < 3
    # A 75 s native turn/control delay cannot be treated as immediate side thrust.
    slow_turn_limit = guideline_speed(650, 400, 20 * 0.00980665 * 0.8, 75)
    assert slow_turn_limit < 3
    result = {
        "status": "independent_numeric_audit_passed",
        "csharp_test_execution": "not_run_windows_appcontrol_restriction",
        "unity_or_gameplay_execution": "not_run",
        "trajectory_cases": len(rows),
        "low_g_early_turn_limit_km_s": low_g_limit,
        "slow_attitude_early_turn_limit_km_s": slow_turn_limit,
        "assumptions": [
            "Relative motion; observed target is locally inertial during turn.",
            "Constant-speed 90-degree arc at 80 percent of actual acceleration.",
            "Aircraft closes radially throughout the conservative control/discharge delay.",
            "This is a speed guideline, not a guarantee against maneuvering enemies.",
            "Runtime must solve native thrust and attitude; no velocity is injected.",
        ],
        "rows": rows,
    }
    output = Path(__file__).resolve().parents[2] / "work" / "aircraft-ai-20261022" / "flight-envelope-audit.json"
    output.parent.mkdir(parents=True, exist_ok=True)
    output.write_text(json.dumps(result, indent=2, ensure_ascii=False), encoding="utf-8")
    print(json.dumps({"status": result["status"], "cases": len(rows), "output": str(output)}, ensure_ascii=False))


if __name__ == "__main__":
    main()
