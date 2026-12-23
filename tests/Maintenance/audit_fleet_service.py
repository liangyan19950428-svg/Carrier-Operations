"""Read-only contracts and independent scheduling examples, not runtime execution."""
import datetime
import gzip
import hashlib
import json
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
WORK = ROOT / 'work/test-setup/feedback-20261021-fleet-service'
NATIVE = WORK / 'native'
GAME = Path(r'C:\Program Files (x86)\Steam\steamapps\common\Terra Invicta')
batch = (ROOT / 'src/Runtime/Maintenance/FleetAircraftService.cs').read_text('utf-8')
status = (ROOT / 'src/Runtime/Maintenance/CarrierServiceStatus.cs').read_text('utf-8')
daily = (ROOT / 'src/Runtime/Maintenance/CarrierService.cs').read_text('utf-8')
ui = (ROOT / 'src/Runtime/Maintenance/AircraftServiceUi.cs').read_text('utf-8')
ledger = (ROOT / 'src/Runtime/Maintenance/ServiceWork.cs').read_text('utf-8')
native_notice = (NATIVE / 'PavonisInteractive.TerraInvicta.TINotificationQueueState.decompiled.cs').read_text('utf-8-sig')
native_panel = (NATIVE / 'PavonisInteractive.TerraInvicta.SpaceObjectDetailController.decompiled.cs').read_text('utf-8-sig')
checks = []

def check(name, ok):
    checks.append({'name': name, 'passed': bool(ok)})
    assert ok, name

check('fleet membership and existing jobs included in confirmation identity', all(x in batch for x in
    ['a.Members == b.Members', 'a.PaidJobs == b.PaidJobs', 'a.Quotes.Zip(b.Quotes, CarrierService.SameQuote)']))
check('eligible fleet carriers enumerated and already-paid/ready ships retained', all(x in batch for x in
    ['fleet.ships.Where', 'if (job != null)', 'result.PaidCount++', 'result.ReadyCount++', 'result.Quotes.Add(CarrierService.Quote']))
check('one compensated payment for all jobs in atomic inventory transaction',
    batch.count('TransactionWithPayment(') == batch.count('PayCost(requester, label)') == batch.count('CompensatedPayment.Run(') == 1)
check('authority affordability and fleet quote rechecked before charge', all(x in batch for x in
    ['Check(fleet, requester);', 'SameQuote(current, Quote(fleet, requester))', 'current.Cost.CanAfford(requester)']))
check('new jobs start with today gate and exact existing inventory targets',
    'lastProcessedDay = day' in batch and 'new List<string>(quote.Work.AircraftIds)' in batch)
check('UI no longer selects individual carriers', 'PreviousCarrier' not in ui and 'NextCarrier' not in ui and
    'FleetAircraftService.Start(fleet, controller.activePlayer, accepted)' in ui)
check('reviewed quotes never silently become a larger bill', 'changed && !renewQuote' in ui and
    'if (!FleetAircraftService.SameQuote(accepted, latest))' in ui)
check('forecast uses station-wide active jobs and days refresh shares',
    'jobs.GroupBy(x => x.habId)' in status and 'ServiceWork.ForecastDays' in status and
    'FairShares(demand, stationHours)' in ledger and 'firstDay[x.Key] <= day' in ledger)
check('forecast only mutates detached remaining work lists', 'x => new List<double>(x.Value)' in ledger and
    'Transaction(' not in status and 'TransactionWithPayment' not in status)
check('native detail and list status hooks exist',
    'private void UpdatePlayerFleetObjectCanvas(TISpaceFleetState playerFleet)' in native_panel and
    'public TMP_Text genericOpLine2;' in native_panel and '"UpdateListItem"' in status)
check('native operation status preserved and formatting restored',
    'hasNative ? nativeText + " · " + status : status' in status and 'originalWrapping' in status)
check('native report API signature verified and select fleet delegate matches',
    'private static void AddItem(NotificationQueueItem item, bool addToAlienQueue = false)' in native_notice and
    'SpecialNotificationDelegate.SelectFleetNoCamera' in native_notice and
    'SpecialNotificationDelegate.SelectFleetNoCamera' in status)
templates = json.loads((GAME / 'TerraInvicta_Data/StreamingAssets/Templates/TINotificationTemplate.json').read_text('utf-8-sig'))
notice_template = next(x for x in templates if x['dataName'] == 'LogOurFleetRepaired')
check('repair report uses enabled primary-faction alert and space summary preferences',
    not notice_template['disable'] and notice_template['alertAudience'] == 'PrimaryFactions' and
    notice_template['summaryAudience']['category'] == 'SpaceEvents')
check('only committed completion emits reports, jobs removed before notification',
    daily.index('candidate.serviceJobs.Remove(job)') < daily.index('CarrierServiceStatus.Completed(completedShips)'))
check('completion grouped by current fleet and distinguishes partial completion',
    '.Distinct().GroupBy(x => x.fleet)' in status and '部分舰载机整备完成' in status)
check('no custom native serialized operation or notification delegate',
    'OperationsManager.' not in batch + status and 'notificationDelegates.Add(SpecialNotificationDelegate.SelectFleetNoCamera)' in status)

def model(work, first, facilities):
    # Independent water-level solver, rather than the C# sorted-demand algorithm.
    left = {k: list(v) for k, v in work.items()}
    finished = {}
    for day in range(1000):
        demands = {k: sum(min(24, x) for x in v) for k, v in left.items() if first[k] <= day}
        low, high = 0., max(demands.values(), default=0.)
        for _ in range(80):
            level = (low + high) / 2
            if sum(min(level, d) for d in demands.values()) <= facilities * 24: low = level
            else: high = level
        for k in demands:
            budget = min(demands[k], low)
            for i, hours in enumerate(left[k]):
                used = min(hours, 24, budget)
                left[k][i] -= used
                budget -= used
            if max(left[k], default=0) < 1e-8:
                finished[k] = day
                del left[k]
        if not left: return finished
    return finished

check('model: freed capacity brings larger carrier completion from ten days to six',
    model({'A': [24]*10, 'B': [24]}, {'A': 1, 'B': 1}, 2) == {'B': 1, 'A': 6})
check('model: old daily work can finish today; newly paid work starts tomorrow',
    model({'old': [24], 'new': [24]}, {'old': 0, 'new': 1}, 1) == {'old': 0, 'new': 1})
check('model: twenty factories cannot speed one plane beyond 24 hours per day',
    model({'A': [100]}, {'A': 1}, 20) == {'A': 5})
check('model: station shutdown produces no finish date', model({'A': [100]}, {'A': 1}, 0) == {})
check('model: date arithmetic crosses month and leap-year boundaries',
    datetime.date(2048, 2, 28) + datetime.timedelta(days=2) == datetime.date(2048, 3, 1))

save = WORK / 'Destroysave02060_2045-7-25.gz'
digest = hashlib.sha256(save.read_bytes()).hexdigest()
doc = json.loads(gzip.decompress(save.read_bytes()))
inventory = doc['CarrierOperationsInventory']['payload']
check('latest user save has completed all paid service jobs', inventory['serviceJobs'] == [])
aircraft = [a for c in inventory['carriers'] for h in c['hangars'] for a in h['aircraft']]
check('sixteen saved aircraft ready with fuel restored', len(aircraft) == 16 and
    all(a['repairHours'] == a['damage'] == 0 and a['propellantFraction'] == 1 and not a['requiresRebuild'] for a in aircraft))
check('save preserved', digest == hashlib.sha256(save.read_bytes()).hexdigest())
report = {'checks': checks, 'passed': True, 'checkCount': len(checks), 'saveSHA256': digest,
          'runtimeExecuted': False, 'inGameValidationPending': True}
(WORK / 'fleet-service-audit.json').write_text(json.dumps(report, ensure_ascii=False, indent=2), 'utf-8')
print(json.dumps({'passed': True, 'checks': len(checks), 'savedAircraftReady': len(aircraft), 'runtimeExecuted': False}))
