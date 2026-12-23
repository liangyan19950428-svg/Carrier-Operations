"""Mixed carrier/station sortie contracts and independent accounting scenarios.

Does not execute the C# DLL, Unity, or game code. The small Python ledger below
is a separate requirements model for atomic ownership, loss/transfer and supply
accounting. Source checks tie those requirements to the reviewed adapter paths.
"""
from __future__ import annotations

from copy import deepcopy
from dataclasses import dataclass, field
import hashlib
import json
from pathlib import Path
import re

ROOT = Path(__file__).resolve().parents[2]
FILES = {
    "backend": "src/Runtime/Inventory/InventoryDeploymentBackend.cs",
    "interface": "src/Runtime/Deployment/ICarrierDeploymentBackend.cs",
    "transfer": "src/Runtime/Inventory/HangarTransfer.cs",
}
SOURCE = {key: (ROOT / value).read_text(encoding="utf-8-sig") for key, value in FILES.items()}
CHECKS = []


def check(name, result, kind="source_contract"):
    CHECKS.append({"name": name, "passed": bool(result), "kind": kind})
    if not result:
        raise AssertionError(name)


def body(signature):
    source = SOURCE["backend"]
    masked = re.sub(r'//[^\n]*|/\*.*?\*/|"(?:\\.|[^"\\])*"',
                    lambda match: " " * len(match.group()), source, flags=re.S)
    start = masked.index("{", source.index(signature))
    end, depth = start + 1, 1
    while depth:
        depth += (masked[end] == "{") - (masked[end] == "}")
        end += 1
    return source[start:end]


def contracts():
    offers = body("public IList<CarrierDeploymentOffer> GetOffers(")
    reserve = body("public bool TryReserve(")
    launch = body("private static bool SetLaunchState(")
    complete = body("public void Complete(")
    check("offers include both platform types without inventory mutation",
          "BattlePlatforms(combat)" in offers and "CarrierInventory.Transaction" not in offers)
    check("station offer owner frozen", "OwnerFaction = faction" in offers and "StationModule = host.StationModule" in offers)
    check("reserve records station participants", "proposed.StationParticipants = stationParticipants.ToList()" in reserve)
    check("reserve verifies real battle station membership", "stationParticipants.Contains(selection.StationModule)" in reserve)
    check("reserve uses one transaction for mixed wave", reserve.count("CarrierInventory.Transaction(") == 1)
    check("virtual station batches retain four-aircraft cap", "selection.Count > HangarState.Capacity" in reserve)
    check("mixed wave rejects duplicate slots and factions", "seen.Add(carrierId" in reserve and "owner != factionId" in reserve)
    check("batch freezes platform owner", "OwnerFaction = host.Faction" in reserve)
    check("launch keyed by host not ship", "string carrierId = batch.HostId" in launch and "batch.Carrier.ID" not in launch)
    check("launch owner checked against wave", "wave.factionId != batch.Faction.ID.ToString()" in launch)
    check("launch commit rechecks actual surviving platform", "launched && (!HostSurvives" in launch and "!Operational(batch, hangar)" in launch)
    check("complete includes station transfer participants", "reservation.StationParticipants" in complete)
    check("complete rejects mismatched platform outcomes", "!source.SameHost(outcome)" in complete)
    check("complete uses frozen source owner for resource expense", "CarrierSupply.ExpendedCost(flownDesign, source.Faction, outcome)" in complete)
    check("actual ownership/generation loss overrides optimistic outcome", "!HostSurvives(source.Value, wave.factionId) || !Matches" in complete)
    check("station settlement has no unconditional refill", "participants.Where(item => item.Carrier != null)" in complete and complete.count("CarrierSupply.ResupplySurvivors(") == 1)
    check("settlement remains single transaction", complete.count("CarrierInventory.Transaction(") == 1)
    check("cancellation is idempotent and removes wave", "if (wave == null) return" in complete and "if (cancelled) state.waves.Remove(wave)" in complete)
    check("settled wave is idempotent", "if (wave.settled) return" in complete)
    check("transfer retains paid placeholder and vacancy rules", "HangarTransfer.FindSlot(" in complete and "pass < 2" in complete)
    check("cancelled aircraft skip wear", complete.index("if (cancelled) continue") < complete.index("CarrierSupply.RecordSortie("))
    check("ship branch excludes station ledger records", "String.IsNullOrEmpty(complement.stationModuleId)" in SOURCE["backend"])


@dataclass
class Aircraft:
    id: str
    tier: int = 3
    fuel: float = 1
    ammo: float = 1
    damage: float = 0
    supply_debt: float = 0
    rebuild: bool = False
    wave: str | None = None
    launched: bool = False


@dataclass
class Host:
    id: str
    kind: str
    owner: str = "human"
    inventory_owner: str = "human"
    alive: bool = True
    generation_matches: bool = True
    active: bool = True
    paid_service: bool = False
    reserve: int = 10
    hangars: list[list[Aircraft]] = field(default_factory=lambda: [[]])
    tiers: list[int] = field(default_factory=lambda: [3])

    def can_receive(self, owner):
        return (self.alive and self.generation_matches and self.active and not self.paid_service
                and self.owner == self.inventory_owner == owner)


@dataclass
class Wave:
    flights: list[tuple[str, int, str]]
    owner: str
    participants: list[str]
    settled: bool = False


@dataclass
class Ledger:
    hosts: dict[str, Host]
    wave: Wave | None = None

    def atomic(self, change):
        candidate = deepcopy(self)
        change(candidate)
        self.hosts, self.wave = candidate.hosts, candidate.wave


def reserve(ledger, selections, participants):
    def change(candidate):
        assert candidate.wave is None
        flights, seen, faction = [], set(), None
        for host_id, slot, count in selections:
            host = candidate.hosts[host_id]
            assert host_id in participants and host.can_receive(host.owner)
            assert 1 <= count <= 4 and (host_id, slot) not in seen
            assert faction is None or faction == host.owner
            faction = host.owner
            seen.add((host_id, slot))
            available = [a for a in host.hangars[slot] if not a.rebuild and not a.wave
                         and a.fuel == a.ammo == 1 and a.damage == a.supply_debt == 0]
            assert len(available) >= count
            for a in available[:count]:
                a.wave = "battle"
                flights.append((host_id, slot, a.id))
        candidate.wave = Wave(flights, faction, participants.copy())
    ledger.atomic(change)


def find_aircraft(ledger, host_id, slot, aircraft_id):
    return next(a for a in ledger.hosts[host_id].hangars[slot] if a.id == aircraft_id)


def launch_all(ledger):
    for host_id, slot, aircraft_id in ledger.wave.flights:
        find_aircraft(ledger, host_id, slot, aircraft_id).launched = True


def settle(ledger, outcomes=None, cancel=False):
    def change(candidate):
        wave = candidate.wave
        if wave is None or wave.settled:
            return
        if cancel:
            for host_id, slot, aircraft_id in wave.flights:
                aircraft = find_aircraft(candidate, host_id, slot, aircraft_id)
                aircraft.wave, aircraft.launched = None, False
            candidate.wave = None
            return
        assert outcomes is not None and set(outcomes) == {a for _, _, a in wave.flights}
        displaced, survivors = [], set()
        for host_id, slot, aircraft_id in wave.flights:
            host = candidate.hosts[host_id]
            aircraft = find_aircraft(candidate, host_id, slot, aircraft_id)
            result = outcomes[aircraft_id]
            assert aircraft.launched == result["launched"]
            aircraft.wave, aircraft.launched = None, False
            host_survives = (host.alive and host.generation_matches
                             and host.owner == host.inventory_owner == wave.owner)
            if not result["launched"]:
                if not host_survives:
                    host.hangars[slot].remove(aircraft)
                continue
            aircraft.fuel, aircraft.ammo = 0.6, 0.4
            aircraft.damage = result.get("damage", 0)
            aircraft.rebuild = result.get("dead", False)
            aircraft.supply_debt = 0 if aircraft.rebuild else 3
            if not aircraft.rebuild:
                survivors.add(aircraft_id)
            if not host_survives:
                host.hangars[slot].remove(aircraft)
                if not aircraft.rebuild:
                    displaced.append(aircraft)
        for aircraft in displaced:
            receivers = [candidate.hosts[h] for h in sorted(wave.participants)
                         if candidate.hosts[h].can_receive(wave.owner)]
            destinations = []
            for host in receivers:
                for slot, hangar in enumerate(host.hangars):
                    if host.tiers[slot] != aircraft.tier:
                        continue
                    if len(hangar) < 4:
                        destinations.append((0, host.id, slot, len(hangar)))
                    for index, placeholder in enumerate(hangar):
                        if placeholder.rebuild:
                            destinations.append((1, host.id, slot, index))
            if destinations:
                _, host_id, slot, index = min(destinations)
                hangar = candidate.hosts[host_id].hangars[slot]
                if index == len(hangar):
                    hangar.append(aircraft)
                else:
                    hangar[index] = aircraft
        for host_id in wave.participants:
            host = candidate.hosts[host_id]
            if host.kind != "ship" or not host.can_receive(wave.owner):
                continue
            for aircraft in [a for h in host.hangars for a in h]:
                if aircraft.id in survivors and aircraft.supply_debt and host.reserve:
                    host.reserve -= 1
                    aircraft.fuel = aircraft.ammo = 1
                    aircraft.supply_debt = 0
        wave.settled = True
    ledger.atomic(change)


def prepared(kind="station", count=4):
    return Host("A", kind, hangars=[[Aircraft("a" + str(i)) for i in range(count)]])


def outcomes(ledger, **settings):
    return {aircraft_id: {"launched": True, **settings} for _, _, aircraft_id in ledger.wave.flights}


def rejected_unchanged(name, ledger, action):
    original = deepcopy(ledger)
    try:
        action()
    except AssertionError:
        check(name, ledger == original, "independent_model")
    else:
        check(name, False, "independent_model")


def scenarios():
    station = prepared(count=4)
    station.hangars.append([Aircraft("b" + str(i)) for i in range(4)])
    station.tiers.append(3)
    carrier = Host("S", "ship", hangars=[[Aircraft("s0")]])
    ledger = Ledger({"A": station, "S": carrier})
    original = deepcopy(ledger)
    reserve(ledger, [("A", 0, 4), ("A", 1, 4), ("S", 0, 1)], ["A", "S"])
    check("mixed station8/carrier1 uses one wave with three virtual batches", len(ledger.wave.flights) == 9, "independent_model")
    launch_all(ledger)
    settle(ledger, cancel=True)
    check("cancel restores mixed inventory exactly including launched flags", ledger == original, "independent_model")
    settle(ledger, cancel=True)
    check("repeated cancel preserves inventory", ledger == original, "independent_model")
    rejected_unchanged("later invalid batch rolls back earlier reservation", ledger,
                       lambda: reserve(ledger, [("A", 0, 4), ("S", 0, 2)], ["A", "S"]))
    rejected_unchanged("duplicate virtual hangar selection rejected atomically", ledger,
                       lambda: reserve(ledger, [("A", 0, 1), ("A", 0, 1)], ["A", "S"]))
    rejected_unchanged("five aircraft in one virtual slot rejected", ledger,
                       lambda: reserve(ledger, [("A", 0, 5)], ["A", "S"]))
    rejected_unchanged("station outside battle cannot reserve", ledger,
                       lambda: reserve(ledger, [("A", 0, 1)], ["S"]))
    ledger.hosts["S"].owner = ledger.hosts["S"].inventory_owner = "other"
    rejected_unchanged("mixed faction wave rejected atomically", ledger,
                       lambda: reserve(ledger, [("A", 0, 1), ("S", 0, 1)], ["A", "S"]))

    ledger = Ledger({"A": prepared(count=1)})
    reserve(ledger, [("A", 0, 1)], ["A"])
    launch_all(ledger)
    rejected_unchanged("missing aircraft outcome cannot partially settle", ledger, lambda: settle(ledger, {}))
    rejected_unchanged("inconsistent actual launch state cannot settle", ledger,
                       lambda: settle(ledger, {"a0": {"launched": False}}))
    settle(ledger, outcomes(ledger, damage=0.2))
    a = ledger.hosts["A"].hangars[0][0]
    check("station survivor keeps fuel ammo and physical debt", (a.fuel, a.ammo, a.supply_debt, a.damage) == (0.6, 0.4, 3, 0.2), "independent_model")
    check("station has no carrier reserve consumption", ledger.hosts["A"].reserve == 10, "independent_model")
    final = deepcopy(ledger)
    settle(ledger, {})
    check("settlement replay cannot refill or charge twice", ledger == final, "independent_model")
    rejected_unchanged("same battle second wave forbidden", ledger,
                       lambda: reserve(ledger, [("A", 0, 1)], ["A"]))

    for origin, receiver, expected_debt in [("station", "ship", 0), ("ship", "station", 3)]:
        ledger = Ledger({"A": prepared(origin, 1), "B": Host("B", receiver)})
        reserve(ledger, [("A", 0, 1)], ["A", "B"])
        launch_all(ledger)
        ledger.hosts["A"].alive = False
        settle(ledger, outcomes(ledger, damage=0.25))
        recovered = ledger.hosts["B"].hangars[0][0]
        check(origin + " loss transfers survivor to " + receiver, recovered.id == "a0" and not ledger.hosts["A"].hangars[0], "independent_model")
        check(receiver + " determines resupply without free physical repair",
              recovered.supply_debt == expected_debt and recovered.damage == 0.25, "independent_model")
    for condition in ["captured", "replaced", "destroyed"]:
        ledger = Ledger({"A": prepared(count=1), "B": Host("B", "ship")})
        reserve(ledger, [("A", 0, 1)], ["A", "B"])
        launch_all(ledger)
        if condition == "captured": ledger.hosts["A"].owner = "other"
        if condition == "replaced": ledger.hosts["A"].generation_matches = False
        if condition == "destroyed": ledger.hosts["A"].alive = False
        settle(ledger, outcomes(ledger))
        check(condition + " station cannot reclaim its old aircraft", not ledger.hosts["A"].hangars[0] and len(ledger.hosts["B"].hangars[0]) == 1, "independent_model")
    for exclusion in ["offbattle", "wrongtier", "enemy", "service", "unpowered", "dead"]:
        ledger = Ledger({"A": prepared(count=1), "B": Host("B", "ship")})
        participants = ["A"] if exclusion == "offbattle" else ["A", "B"]
        reserve(ledger, [("A", 0, 1)], participants)
        launch_all(ledger)
        ledger.hosts["A"].alive = False
        destination = ledger.hosts["B"]
        if exclusion == "wrongtier": destination.tiers = [2]
        if exclusion == "enemy": destination.owner = destination.inventory_owner = "other"
        if exclusion == "service": destination.paid_service = True
        if exclusion == "unpowered": destination.active = False
        if exclusion == "dead": destination.alive = False
        settle(ledger, outcomes(ledger))
        check(exclusion + " receiver excluded; no free duplicate aircraft", not any(a.id == "a0" for h in ledger.hosts.values() for hangar in h.hangars for a in hangar), "independent_model")
    ledger = Ledger({"A": prepared(count=1), "B": Host("B", "station", hangars=[[Aircraft("p" + str(i), rebuild=True) for i in range(4)]]), "C": Host("C", "ship")})
    reserve(ledger, [("A", 0, 1)], ["A", "B", "C"])
    launch_all(ledger)
    ledger.hosts["A"].alive = False
    settle(ledger, outcomes(ledger))
    check("real vacancy preferred over earlier station rebuild placeholder", ledger.hosts["C"].hangars[0][0].id == "a0" and len(ledger.hosts["B"].hangars[0]) == 4, "independent_model")
    ledger = Ledger({"A": prepared(count=1), "B": Host("B", "ship")})
    reserve(ledger, [("A", 0, 1)], ["A", "B"])
    ledger.hosts["A"].alive = False
    settle(ledger, {"a0": {"launched": False}})
    check("unlaunched station aircraft do not evacuate a destroyed module", not ledger.hosts["A"].hangars[0] and not ledger.hosts["B"].hangars[0], "independent_model")


if __name__ == "__main__":
    contracts()
    scenarios()
    report = {
        "passed": sum(item["passed"] for item in CHECKS), "failed": sum(not item["passed"] for item in CHECKS),
        "limitation": "Source contracts and independent Python accounting model only; no C# or game execution.",
        "checks": CHECKS,
        "source_sha256": {path: hashlib.sha256((ROOT / path).read_bytes()).hexdigest() for path in FILES.values()},
    }
    destination = ROOT / "work/feedback-20261027/mixed-platform-wave-audit.json"
    destination.parent.mkdir(parents=True, exist_ok=True)
    destination.write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding="utf-8")
    print(json.dumps({"passed": report["passed"], "failed": report["failed"], "report": str(destination)}))
