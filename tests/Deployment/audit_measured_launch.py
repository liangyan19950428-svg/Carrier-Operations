"""Read-only source contracts and independent geometry for measured newborn exits.

Does not execute C#/Unity, launch the game, or read/mutate campaign saves.
"""
from hashlib import sha256
import json
import math
from pathlib import Path
import re

ROOT = Path(__file__).resolve().parents[2]
OUT = ROOT / 'work/feedback-20261023-launch'
PATHS = {
    'launch': 'src/Runtime/Deployment/NativeAircraftLaunch.cs',
    'safety': 'src/Runtime/Deployment/AircraftLaunchSafety.cs',
    'tactical': 'src/Runtime/Deployment/TacticalDeployment.cs',
    'deployment': 'src/Runtime/Deployment/CarrierDeployment.cs',
    'native_ship': 'work/design-round3/launch/CombatShipController.cs',
    'native_manager': 'work/design-round3/launch/SpaceCombatManager.cs',
}
DATA = {key: (ROOT / path).read_bytes() for key, path in PATHS.items()}
SOURCE = {key: data.decode('utf-8-sig') for key, data in DATA.items()}
CHECKS = []


def check(name, value, kind='source_contract'):
    CHECKS.append({'name': name, 'passed': bool(value), 'kind': kind})


def body(key, signature):
    source = SOURCE[key]
    start = source.index(signature)
    masked = re.sub(r'//[^\n]*|/\*.*?\*/|@"(?:""|[^"])*"|"(?:\\.|[^"\\])*"',
                    lambda m: ' ' * len(m.group()), source, flags=re.S)
    opening = masked.index('{', start)
    depth, end = 1, opening + 1
    while depth:
        depth += (masked[end] == '{') - (masked[end] == '}')
        end += 1
    return source[opening + 1:end - 1]


def contracts():
    create = body('launch', 'private static CombatShipController Create(')
    prepare = body('launch', 'internal static void PrepareInitialPosition(')
    measured = body('safety', 'internal static Vector3 FindMeasuredExit(')
    native_init = body('native_ship', 'public void Initialize(')
    native_create = body('native_manager', 'private CombatShipController CreateShip(')
    check('native model available before initial path', native_init.index('ModelController =') < native_init.index('InitializeWaypoints(state.ID)'))
    check('native ship unpublished until initialization finishes', native_create.index('component.Initialize(') < native_create.index('combatantLookup.Add(') < native_create.index('activeShips.Add('))
    check('new prefix targets native initial path method', 'return NativeAircraftLaunch.InitializeWaypoints;' in SOURCE['launch'] and 'NativeAircraftLaunch.PrepareInitialPosition(__instance)' in SOURCE['launch'])
    check('launch scope only applies to exact aircraft state', 'fighter.ShipState != frame.Ship' in prepare)
    check('live and previously planned aircraft cannot move', all(s in prepare for s in ('frame.Measured', 'fighter._waypointNavigationController != null', 'frame.Manager.activeShips.Contains(fighter)', 'frame.Manager.ships.Contains(fighter)')))
    check('measured geometry independently guards publication boundary', all(s in measured for s in ('aircraft._waypointNavigationController != null', 'manager.activeShips.Contains(aircraft)', 'manager.ships.Contains(aircraft)')))
    check('final initial orientation applied before measuring', prepare.index('combatantTransform.rotation = frame.Rotation') < prepare.index('Physics.SyncTransforms()') < prepare.index('FindMeasuredExit('))
    check('actual measured radius selects exit', 'float radius = Radius(aircraft)' in measured and 'launchIndex, radius)' in measured)
    check('newborn position set only after valid measured exit', prepare.index('FindMeasuredExit(') < prepare.index('combatantTransform.position = measured'))
    check('newborn collider update precedes native path creation', prepare.count('Physics.SyncTransforms()') == 2 and prepare.index('combatantTransform.position = measured') < prepare.rindex('Physics.SyncTransforms()'))
    check('measured path is mandatory before external registration', create.index('if (!launchFrame.Measured)') < create.index('AircraftLaunchSafety.ValidateCreated(') < create.index('fleet.activeShipControllers.Add('))
    check('creation scope is always cleared', 'finally { launchRotation = null; launchFrame = null; }' in create)
    check('reentrant creation rejected', 'if (launchFrame != null)' in create)
    check('failed native creation still removes all partial controllers', 'DiscardController(manager, partial)' in create and 'Discard(manager, ship)' in create)
    validate = body('safety', 'internal static void ValidateCreated(')
    check('final collision check remains mandatory', 'Clear(ship.position, Radius(ship), Occupied(manager, ship))' in validate)
    check('initial path finite checks retained', all(s in validate for s in ('CheckFrame(navigation, now)', 'CheckFrame(navigation, point.Timing)', 'TotalSeconds * 0.5')))
    check('degenerate avoidance guard retained', '(impact - now).TotalSeconds > 0.001' in body('safety', 'internal static bool ValidAvoidance('))
    reject = body('tactical', 'internal static void BeforeAutoresolveRejected(')
    check('rejecting auto unmarks launch before discarding simulator entities', reject.index('TryUnmarkLaunched(') < reject.index('DiscardUnflown(') < reject.index('sortie.Tactical = true'))
    check('legacy spawn positioning bypasses tactical path', 'if (sortie.Tactical) return;' in body('deployment', 'internal static void SetSpawnPosition('))
    launch = body('tactical', 'private static bool LaunchReady(')
    check('inventory still committed after native successful creation', launch.index('NativeAircraftLaunch.Create(') < launch.index('CommitLaunch('))


def clear(point, radius, occupied):
    return all(math.dist(point, p) + 1e-9 >= radius + r + .025 for p, r in occupied)


def find_exit(radius, occupied, index=0, yaw=0, mother_radius=2):
    for attempt in range(256):
        lane = index + attempt
        side = 1 if lane % 2 == 0 else -1
        spacing = radius * 2 + .05
        band = lane // 16
        y = 0 if band == 0 else (band + 1) // 2 * spacing * (-1 if band % 2 == 0 else 1)
        x = side * (mother_radius + radius + .1 + (lane // 2 % 8) * spacing)
        p = (x * math.cos(yaw), y, -x * math.sin(yaw))
        if clear(p, radius, occupied):
            return p
    return None


def geometry():
    mother = ((0, 0, 0), 2)
    # The old estimate can fit while a protruding/offset physical collider does not.
    estimated = find_exit(.135, [mother])
    check('regression: estimate accepted but actual 0.35 radius overlaps mother',
          clear(estimated, .135, [mother]) and not clear(estimated, .35, [mother]), 'independent_geometry')
    for yaw in (0, .7, math.pi / 2, math.pi):
        for actual in (.12, .35, 1.1):
            for count in (16, 64):
                occupied = [mother, ((0, 0, 3), 1), ((-3, 0, 0), 1.2)]
                okay = True
                for i in range(count):
                    radius = actual * (1 + .1 * (i % 4))
                    exit_point = find_exit(radius, occupied, i, yaw)
                    if exit_point is None or not clear(exit_point, radius, occupied):
                        okay = False
                        break
                    occupied.append((exit_point, radius))
                check(f'{count} actual offset-envelope exits, yaw={yaw:.3f}, radius={actual}', okay,
                      'independent_geometry')
    check('blocked measured geometry still refuses publication',
          find_exit(.35, [mother, ((0, 0, 0), 1e6)]) is None, 'independent_geometry')
    # Bounds are queried after orientation. A rotated AABB can enlarge while the
    # hull dimensions and the unrotated box stay fixed.
    ex, ez, yaw = .025, .09, math.pi / 4
    rotated_x = abs(math.cos(yaw)) * ex + abs(math.sin(yaw)) * ez
    rotated_z = abs(math.sin(yaw)) * ex + abs(math.cos(yaw)) * ez
    unrotated = math.hypot(ex, ez)
    measured = math.hypot(rotated_x, rotated_z)
    check('rotation changes conservative AABB envelope', measured > unrotated, 'independent_geometry')


contracts()
geometry()
report = {'scope': 'Static native/source contracts and independent Python geometry; C#/Unity not executed.',
          'input_sha256': {PATHS[k]: sha256(v).hexdigest() for k, v in DATA.items()},
          'passed': sum(x['passed'] for x in CHECKS), 'failed': sum(not x['passed'] for x in CHECKS),
          'checks': CHECKS}
OUT.mkdir(parents=True, exist_ok=True)
(OUT / 'measured-launch-audit.json').write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding='utf-8')
print(json.dumps({k: report[k] for k in ('passed', 'failed')}, ensure_ascii=False))
for row in CHECKS:
    if not row['passed']:
        print('FAIL:', row['name'])
raise SystemExit(bool(report['failed']))
