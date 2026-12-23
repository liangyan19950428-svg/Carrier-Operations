"""Independent berth-allocation oracle and C# wiring checks. No game/CLR execution."""
from collections import Counter
from copy import deepcopy
from functools import lru_cache
from pathlib import Path
import json
import random

ROOT = Path(__file__).resolve().parents[2]


def slot(tier, occupied=0, airport=False, limit=4, blocked=False):
    return dict(tier=tier, occupied=occupied, free=4-occupied,
                retype=airport and occupied == 0 and not blocked,
                limit=limit, blocked=blocked)


def allocation_preview(slots, aircraft):
    """Small Python model of the shared C# allocation rule, not runtime coverage."""
    working = deepcopy(slots)
    accepted = set()

    def allocate(tier, only_fixed=False):
        eligible = [i for i, s in enumerate(working) if (not only_fixed or not s['retype'])
                    and not s['blocked'] and s['free'] > 0
                    and (s['tier'] == tier or s['retype'] and tier <= s['limit'])]
        if not eligible:
            return False
        chosen = min(eligible, key=lambda i: (
            0 if working[i]['tier'] == tier and working[i]['occupied'] else
            1 if working[i]['tier'] == tier else 2, i))
        s = working[chosen]
        s.update(tier=tier, occupied=s['occupied']+1, free=s['free']-1, retype=False)
        return True

    for index, tier in enumerate(aircraft):
        if allocate(tier, only_fixed=True):
            accepted.add(index)
    while True:
        remaining = [i for i in range(len(aircraft)) if i not in accepted]
        groups = {}
        for i in remaining:
            tier = aircraft[i]
            if any(not s['blocked'] and s['free'] > 0 and
                   (s['tier'] == tier or s['retype'] and tier <= s['limit']) for s in working):
                groups.setdefault(tier, []).append(i)
        if not groups:
            break
        batch = max(groups.values(), key=lambda indices: min(4, len(indices)))[:4]
        for i in batch:
            if allocate(aircraft[i]):
                accepted.add(i)
    return sorted(accepted)


def maximum_fit_oracle(slots, aircraft):
    """Exhaustively bind each flexible empty flight, then compare per-type demand.

    This formulation does not simulate the greedy selector. It independently
    detects false acceptance and feasible batches rejected by its ordering.
    """
    demand = Counter(aircraft)
    fixed = Counter()
    flexible = []
    for s in slots:
        if s['blocked']:
            continue
        if s['retype']:
            flexible.append((s['free'], s['limit'], s['tier']))
        else:
            fixed[s['tier']] += s['free']
    remaining = tuple(max(0, demand[t]-fixed[t]) for t in range(1, 5))

    @lru_cache(None)
    def possible(index, needs):
        if not any(needs) or index == len(flexible):
            return 0
        capacity, limit, native = flexible[index]
        best = possible(index+1, needs)
        for tier, need in enumerate(needs, 1):
            if not need or tier > limit and tier != native:
                continue
            next_needs = list(needs)
            next_needs[tier-1] = max(0, need-capacity)
            best = max(best, min(need, capacity) + possible(index+1, tuple(next_needs)))
        return best
    return len(aircraft)-sum(remaining) + possible(0, remaining)


def all_fit_oracle(slots, aircraft):
    return maximum_fit_oracle(slots, aircraft) == len(aircraft)


cases = [
    ('carrier_tier_exclusion', [slot(2)], [4, 4], []),
    ('carrier_matching_partial', [slot(2, 3)], [2, 2], [0]),
    ('empty_airport_mixed_tiers_not_double_counted', [slot(1, airport=True)], [2, 3, 2, 3], [0, 2]),
    ('partial_preferred_over_flexible_empty', [slot(1, airport=True), slot(2, 2, True)], [2, 2, 3, 3, 3, 3], list(range(6))),
    ('paid_order_blocks_whole_squadron', [slot(2, 0, True, blocked=True)], [2], []),
    ('airport_level_limit', [slot(1, airport=True, limit=2)], [3, 4, 2], [2]),
    ('physical_occupied_aircraft_remains_reserved', [slot(4, 4, True)], [4], []),
    ('empty_airport_virtual_flights', [slot(0, airport=True), slot(0, airport=True)], [4]*8, list(range(8))),
    ('no_receiver', [], [4], []),
    ('complete_flight_preferred_over_lone_aircraft', [slot(1, airport=True)], [1, 2, 2, 2, 2], [1, 2, 3, 4]),
]
for name, slots, aircraft, expected in cases:
    before = deepcopy(slots)
    actual = allocation_preview(slots, aircraft)
    assert actual == expected, (name, actual, expected)
    assert slots == before, name + ': preview mutated original slots'
    assert all_fit_oracle(slots, [aircraft[i] for i in actual]), name

# All airport flights at one facility have the same supported generation.
rng = random.Random(1201)
for _ in range(3000):
    airport = bool(rng.getrandbits(1))
    limit = rng.randint(2, 4)
    slots = [slot(rng.randint(1, limit), rng.randint(0, 4), airport, limit,
                  blocked=rng.randrange(7) == 0) for _ in range(rng.randint(0, 6))]
    aircraft = [rng.randint(1, 4) for _ in range(rng.randint(0, 12))]
    accepted = allocation_preview(slots, aircraft)
    assert len(accepted) == maximum_fit_oracle(slots, aircraft), (slots, aircraft, accepted)
    assert all_fit_oracle(slots, [aircraft[i] for i in accepted]), (slots, aircraft, accepted)

transfer = (ROOT/'src/Runtime/Logistics/AircraftTransfer.cs').read_text(encoding='utf-8-sig')
queries = (ROOT/'src/Runtime/Inventory/InventoryQueries.cs').read_text(encoding='utf-8-sig')
refit = (ROOT/'src/Runtime/Logistics/CarrierRefit.cs').read_text(encoding='utf-8-sig')
query_section = transfer[transfer.index('private sealed class Berths'):transfer.index('internal static AircraftTransferQuote Quote(')]
checks = {
    'queries_do_not_serialize_or_clone_ledger': 'Snapshot()' not in query_section and 'JsonConvert' not in query_section,
    'hosts_do_not_deep_clone_inventory': 'AllComplements()' not in transfer and 'CarrierInventory.Complement(' not in transfer,
    'resolve_does_not_enumerate_hosts': 'return Hosts(faction).FirstOrDefault' not in transfer,
    'read_view_is_used': 'CarrierInventory.Read(doc =>' in query_section,
    'preview_and_mutation_share_allocator': 'Allocate(working, aircraft.installed.tier)' in transfer and 'Allocate(berths, plane.installed.tier)' in transfer,
    'preview_is_detached_capacity_data': 'berths.Select(b => b.Copy())' in transfer,
    'fixed_aircraft_order_shared_by_commit': 'foreach (string id in orderedIds)' in transfer,
    'paid_service_and_refit_reservations': 'aircraft.UnionWith(job.aircraftIds)' in queries and 'aircraft.Add(line.aircraftId)' in queries,
    'reservation_index_invalidates_on_commit': 'reservationRevision != revision' in queries,
    'mutable_drafts_are_not_cached': 'if (!Object.ReferenceEquals(doc, document)) return new AircraftReservationIndex(doc);' in queries,
    'reservation_index_exposes_no_mutable_set': 'internal bool Contains(string aircraftId)' in queries and 'private readonly HashSet<string> aircraft' in queries,
    'carrier_refit_query_does_not_snapshot': 'CarrierInventory.HasCarrierRefit(shipId)' in refit,
    'best_fit_does_not_requote_per_plane': 'try { Quote(faction, sourceId, destinationId, next);' not in transfer,
    'final_commit_revalidates_quote_and_transaction': 'current.Fingerprint == accepted.Fingerprint' in transfer and 'CarrierInventory.Transaction(delegate(InventoryDocument doc)' in transfer,
    'no_paid_berth_can_change_type': 'receiver.aircraft.All(p => p.requiresRebuild && !reserved.Contains(p.aircraftId))' in transfer,
    'cooldown_remains_additive': 'to.stationRecoveryDays + ReceptionDays' in transfer,
    'deployed_aircraft_still_occupy_berths': 'int occupied = hangar.aircraft.Count(p => !p.requiresRebuild);' in transfer,
    'deployed_aircraft_cannot_be_a_source': 'String.IsNullOrEmpty(p.deployedBattleId) && !p.launched' in transfer,
    'source_inventory_order_preserved': 'foreach (string id in orderedIds)' in transfer and 'return ordered.Where(p => accepted.Contains(p.aircraftId))' in transfer,
}
assert all(checks.values()), [name for name, result in checks.items() if not result]
report = dict(passed=len(checks)+len(cases)+3000, sourceChecks=checks,
              allocationCases=len(cases), randomOracleComparisons=3000,
              gameExecuted=False, managedCodeExecuted=False,
              kind='independent Python packing oracle and C# source integration contracts')
out = ROOT/'work/update-0121/transfer-query-audit.json'
out.parent.mkdir(parents=True, exist_ok=True)
out.write_text(json.dumps(report, indent=2), encoding='utf-8')
print(json.dumps(dict(passed=report['passed'], report=str(out))))
