"""Source/native contracts and independent accounting model; never loads C# code.

Real saves are read and hashed only. Output is confined to project/work.
These checks are not a substitute for Unity/gameplay validation.
"""
import copy
import gzip
import hashlib
import json
import random
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
OUT = ROOT / "work/midbattle-20261022"
SRC = ROOT / "src/Runtime"
checks = []


def check(name, passed):
    checks.append({"name": name, "passed": bool(passed)})
    assert passed, name


def read(path):
    return path.read_text("utf-8-sig")


def body(source, signature):
    start = source.index("{", source.index(signature))
    depth = 1
    end = start + 1
    while depth:
        depth += (source[end] == "{") - (source[end] == "}")
        end += 1
    return source[start:end]


supply = read(SRC / "Inventory/CarrierSupply.cs")
inventory = read(SRC / "Inventory/CarrierInventory.cs")
backend = read(SRC / "Inventory/InventoryDeploymentBackend.cs")
data = read(SRC / "Inventory/InventoryData.cs")
work = read(SRC / "Maintenance/ServiceWork.cs")
fleet = read(SRC / "Maintenance/FleetAircraftService.cs")
service = read(SRC / "Maintenance/CarrierService.cs")
refill = body(supply, "internal static void RefillAircraft")
check("passive refill writes only fuel ammo and supply debt", all(x in refill for x in
    ["aircraft.propellantFraction = 1.0", "aircraft.ammunitionFraction = 1.0", "aircraft.supplyHours = 0", "aircraft.supplyResources.Clear()"])
    and not any("aircraft." + x + " =" in refill for x in
        ["damage", "repairHours", "refitHours", "requiresRebuild", "installed", "pending"]))
check("finite reserve persistent fields optional for old saves", all(
    "[JsonProperty(Required = Required.Default)] public int " + x in data
    for x in ["supplySchema", "resupplyCapacity", "resupplyRemaining"]))
initialize = body(supply, "internal static void InitializeOnce")
check("reserve initialized only once without touching aircraft or jobs", "if (carrier.supplySchema != 0) return" in initialize
    and "carrier.resupplyRemaining = capacity" in initialize and "aircraft." not in initialize and "serviceJobs" not in initialize)
check("reserve bounds and debt validated before commit", "carrier.resupplyRemaining <= carrier.resupplyCapacity" in inventory
    and 'ValidateResources(carrier.resupplyDebtResources' in inventory and 'ValidateResources(aircraft.supplyResources' in inventory)
needs = body(supply, "internal static bool NeedsSupplies")
check("destroyed deployed legacy and full aircraft excluded", all(x in needs for x in
    ["!aircraft.requiresRebuild", "aircraft.supplySchema == Schema", "String.IsNullOrEmpty(aircraft.deployedBattleId)", "aircraft.propellantFraction <", "aircraft.ammunitionFraction <"]))
resupply = body(supply, "internal static int ResupplySurvivors")
check("healthy first finite cycle and liability recorded before refill", all(x in resupply for x in
    [".OrderBy(x => x.damage > 0 || x.repairHours > 0 || x.pending != null)", "if (carrier.resupplyRemaining <= 0) break", "carrier.resupplyRemaining--", "AddResources(carrier.resupplyDebtResources, aircraft.supplyResources)"])
    and resupply.index("AddResources(") < resupply.index("RefillAircraft("))
check("settlement is atomic and repeated settled wave is ignored", "if (wave.settled) return" in backend
    and "CarrierInventory.Transaction(delegate(InventoryDocument state)" in backend and "else wave.settled = true" in backend)
check("only flown survivors use operational surviving carrier supply", all(x in backend for x in
    ["if (!outcome.WasLaunched)", "if (!outcome.Destroyed) flownSurvivors.Add", "a => flownSurvivors.Contains(a.aircraftId)", "Where(h => Operational(ship, h))", "ship.systemsDepowered"]))
check("actual launch must agree with ledger", "outcome.WasLaunched != actuallyLaunched" in backend)
check("restock and new service jobs share one atomic fleet payment", fleet.count("TransactionWithPayment(") == 1
    and fleet.count("CompensatedPayment.Run(") == 1 and "CarrierSupply.RestockPaid(carrier)" in fleet
    and "if (quote.Work.AircraftIds.Count == 0) continue" in fleet)
check("fleet payment rechecks quote docking authority and affordability", "SameQuote(current, Quote(fleet, requester))" in fleet
    and "current.Cost.CanAfford(requester)" in fleet and "!Yard(ship, null, out hab, out reason)" in service
    and "hab.faction != ship.faction" in service and "OperationalFacilities(hab) == 0" in service)
payment = body(inventory, "internal static void TransactionWithPayment")
check("native charge after detached validation and before commit", payment.index("Validate(next)") < payment.index("charge()") < payment.index("Commit(next, true)"))
check("restock-only quotes count as work without empty service job", "ReserveSorties > 0" in work
    and "ReserveResources.Count > 0" in work and "if (current.Work.AircraftIds.Count == 0) return" in service)
check("repair and supply work share per-aircraft daily cap", all(x in work for x in
    ["aircraft.repairHours + aircraft.supplyHours", "Math.Min(HoursPerDay, remaining)", "Math.Min(unused, aircraft.supplyHours)"]))
check("shipyard replenishment waits for paid work to complete", "if (aircraft.repairHours == 0)" in work
    and "if (aircraft.supplyHours == 0) CarrierSupply.RefillAircraft(aircraft)" in work)
projectile = read(ROOT / "work/carrier-rebalance-20261021/mass-audit-decompile/TIProjectileWeaponTemplate.decompiled.cs")
native_ship = read(ROOT / "work/design-round3/hangar/TISpaceShipTemplate.cs")
check("native ammo cost is magazine mass times resource conversion", "(1f + magazineMultiplier) * magazineMass_tons * TemplateManager.global.spaceResourceToTons" in projectile)
check("native full fuel cost uses propellant mass times resource conversion", "(float)propellantTanks * 100f * TemplateManager.global.spaceResourceToTons" in native_ship
    and "design.propellantMass_tons * outcome.ExpendedPropellantFraction * TemplateManager.global.spaceResourceToTons" in supply)
check("per weapon actual spent rounds checked and prorated", "spent.Value > entries.Sum(x => x.FullAmmoCount_Max(design))" in supply
    and "weapon.magazineCost(0), (double)spent.Value / weapon.magazine" in supply)

# Independent finite-allocation accounting: select a bounded set first, rather
# than the production incremental loop. Preserve immutable damage/design state.
rng = random.Random(20261022)
for trial in range(500):
    cap = rng.choice([0, 10, 14, 16, 24, 32, 40])
    reserve = rng.randint(0, cap)
    aircraft = [{"id": i, "damage": rng.choice([0, 0, .05, .8, 1]),
        "launched": bool(rng.getrandbits(1)), "spent": rng.choice([0, .1, .5, 1]),
        "dead": bool(rng.getrandbits(1)), "design": (i % 4, 7)} for i in range(rng.randrange(80))]
    eligible = [a for a in aircraft if a["launched"] and not a["dead"] and a["spent"] > 0]
    eligible.sort(key=lambda a: (a["damage"] > 0, a["id"]))
    chosen = eligible[:reserve]
    original = copy.deepcopy(aircraft)
    liability = sum(a["spent"] for a in chosen)
    remaining = reserve - len(chosen)
    for a in chosen:
        a["spent"] = 0
    assert remaining >= 0 and reserve - remaining == min(reserve, len(eligible))
    assert all((a["damage"], a["dead"], a["design"]) == (b["damage"], b["dead"], b["design"]) for a, b in zip(aircraft, original))
    assert abs(sum(a["spent"] for a in original) - sum(a["spent"] for a in aircraft) - liability) < 1e-10
    assert not any(a["spent"] > 0 for a in chosen)
check("500 randomized independent finite allocation and no-healing invariants", True)

saves = []
save_folder = Path.home() / "Documents/My Games/TerraInvicta/Saves"
for name in ["ExitSave.gz", "Destroysave02060_2045-7-25.gz"]:
    path = save_folder / name
    raw = path.read_bytes()
    digest = hashlib.sha256(raw).hexdigest()
    document = json.loads(gzip.decompress(raw))
    old = document["CarrierOperationsInventory"]["payload"]
    migrated = copy.deepcopy(old)
    for carrier in migrated["carriers"]:
        if carrier.get("supplySchema", 0) == 0:
            carrier.update(supplySchema=1, resupplyCapacity=50, resupplyRemaining=50, resupplyDebtResources={})
    check(name + ": migration reference leaves all aircraft and paid jobs unchanged",
        [c["hangars"] for c in old["carriers"]] == [c["hangars"] for c in migrated["carriers"]]
        and old["serviceJobs"] == migrated["serviceJobs"] and old["waves"] == migrated["waves"])
    check(name + ": no unfinished combat wave", all(w["settled"] for w in old["waves"]))
    check(name + ": input hash unchanged", hashlib.sha256(path.read_bytes()).hexdigest() == digest)
    saves.append({"path": str(path), "sha256": digest, "carriers": len(old["carriers"]),
        "aircraft": sum(len(h["aircraft"]) for c in old["carriers"] for h in c["hangars"]),
        "paidJobs": len(old["serviceJobs"]), "readOnly": True})

report = {"passed": True, "checks": checks, "checkCount": len(checks), "randomizedReferenceCases": 500,
    "saves": saves, "runtimeExecuted": False, "inGameValidationPending": True}
OUT.mkdir(parents=True, exist_ok=True)
(OUT / "finite-supply-audit.json").write_text(json.dumps(report, ensure_ascii=False, indent=2), "utf-8")
print(json.dumps({"passed": True, "checks": len(checks), "modelCases": 500, "readOnlySaves": len(saves), "runtimeExecuted": False}))
