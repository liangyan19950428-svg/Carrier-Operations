using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using CarrierOperations.Runtime.Inventory;
using CarrierOperations.Runtime.Stations;
using HarmonyLib;
using PavonisInteractive.TerraInvicta;
using PavonisInteractive.TerraInvicta.SpaceCombat;
using UnityEngine;

namespace CarrierOperations.Runtime.Deployment
{
    public sealed class CarrierTacticalLaunchStatus
    {
        public int PlannedCount;
        public int PendingCount;
        public int ReadyCount;
        public int LaunchedCount;
        public bool CanLaunch;
        public string Message;
    }

    public static partial class CarrierDeployment
    {
        private static readonly MethodInfo SetPropellant = AccessTools.Method(typeof(TISpaceShipState), "SetPropellant_tons");
        private static readonly MethodInfo AddSingleShip = AccessTools.Method(typeof(TISpaceFleetState),
            "AddShipToFleet", new[] { typeof(TISpaceShipState), typeof(Vector3d), typeof(TISpaceFleetState), typeof(Vector3d) });

        internal static void ValidateTacticalApi()
        {
            if (AddSingleShip == null || SetPropellant == null) throw new MissingMethodException("Native single-ship fleet insertion is unavailable.");
            NativeAircraftLaunch.ValidateApi();
            StationCombatHosting.ValidateApi();
            ValidateCombatRatingApi();
        }

        private static bool OperationalBatch(CarrierLaunchBatch batch)
        {
            if (batch.StationModule != null)
            {
                CarrierComplement station = CarrierInventory.PeekComplement(batch.HostId);
                HangarComplement bay = station == null ? null : station.hangars.FirstOrDefault(item => item.slot == batch.HangarSlot);
                return StationHangars.Matches(batch.StationModule, station) && bay != null &&
                    StationHangars.Operational(batch.StationModule, bay);
            }
            TISpaceShipState carrier = batch.Carrier;
            if (!TIGameState.Valid(carrier) || carrier.ShipDestroyed() || carrier.hasDisengaged)
                return false;
            // Internal immutable ledger view avoids cloning every payload on UI refresh.
            CarrierComplement complement = CarrierInventory.PeekComplement(carrier.ID.ToString());
            HangarComplement hangar = complement == null ? null :
                complement.hangars.FirstOrDefault(item => item.slot == batch.HangarSlot);
            return hangar != null && InventoryDeploymentBackend.Operational(carrier, hangar);
        }

        private static CombatShipController LiveCarrier(SpaceCombatManager manager, Aircraft aircraft)
        {
            if (aircraft.Launched || aircraft.Failed || !OperationalBatch(aircraft.Batch)) return null;
            return manager.activeShips.FirstOrDefault(item => item != null &&
                item.ShipState == aircraft.Batch.Carrier && item.ModelController != null &&
                !item.isDestroyed && !item.destructionTriggered && !item.departed &&
                item.gameObject.activeInHierarchy);
        }

        private static bool CanLaunchPlatform(SpaceCombatManager manager, Aircraft aircraft)
        {
            if (aircraft.Launched || aircraft.Failed || aircraft.NativeInitialDeployment || !OperationalBatch(aircraft.Batch)) return false;
            if (aircraft.Batch.StationModule == null) return LiveCarrier(manager, aircraft) != null;
            TIHabModuleState module = aircraft.Batch.StationModule;
            return AirportSortieScope.CanSupport(manager.combatState, module, aircraft.Batch.Faction) &&
                (module.ref_hab != manager.combatState.hab || (manager.habModelController != null &&
                manager.habModelController.gameObject.activeInHierarchy)) &&
                manager.fleetControllers.Any(fleet => fleet.fleetState == manager.combatState.FleetFor(aircraft.Batch.Faction));
        }

        public static CarrierTacticalLaunchStatus GetTacticalStatus(SpaceCombatManager manager)
        {
            if (!Main.Active || manager == null || manager.combatState == null) return null;
            Sortie sortie;
            if (!sorties.TryGetValue(manager.combatState, out sortie) || !sortie.Tactical ||
                sortie.Cancelled || sortie.Settled || sortie.Cleaning) return null;
            CarrierTacticalLaunchStatus status = new CarrierTacticalLaunchStatus {
                PlannedCount = sortie.Aircraft.Count,
                LaunchedCount = sortie.Aircraft.Count(a => a.Launched),
                PendingCount = sortie.Aircraft.Count(a => !a.Launched && !a.NativeInitialDeployment)
            };
            bool active = manager.initialized && !manager.combatEnded && !manager.combatEndTriggered &&
                !manager.IsInFormationSelectionMode && !sortie.Launching;
            if (active)
                status.ReadyCount = sortie.Aircraft.Count(a =>
                    a.Batch.Faction == GameControl.control.activePlayer && CanLaunchPlatform(manager, a));
            int inFlight = manager.activeShips.Count(s => s != null && !s.departed &&
                !s.isDestroyed && IsTemporaryAircraft(s.ShipState));
            status.ReadyCount = Math.Min(status.ReadyCount,
                Math.Max(0, Main.Settings.AircraftCombatLimit - inFlight));
            status.CanLaunch = active && status.ReadyCount > 0;
            if (sortie.Aircraft.Any(a => a.Failed)) status.Message = "部分飞机未能起飞。本场无法再次放飞这些飞机；详情见游戏日志。";
            else if (manager.IsInFormationSelectionMode) status.Message = "完成战斗布阵后可放飞；暂停时也可以操作。";
            else if (status.PendingCount == 0) status.Message = sortie.Aircraft.Any(a => a.NativeInitialDeployment && !a.Launched)
                ? "机场飞机正在等待增援入场，无需再次放飞。" : "所有已选飞机均已出动；本场不能追加新的攻击波。";
            else if (status.ReadyCount == 0) status.Message = "母舰尚未入场或机库不可用，飞机暂留机库。母舰入场且机库可用后即可放飞。";
            else status.Message = "点击放飞在场母舰上的待发飞机。尚未入场的母舰会保留其出击计划。";
            return status;
        }

        public static bool LaunchReady(SpaceCombatManager manager, out string reason)
        { return LaunchReady(manager, false, out reason); }

        internal static void LaunchStationDefenders(SpaceCombatManager manager)
        {
            if (manager == null || !manager.initialized || manager.IsInFormationSelectionMode) return;
            Sortie sortie;
            if (!sorties.TryGetValue(manager.combatState, out sortie) || !sortie.Tactical ||
                !sortie.Aircraft.Any(a => (a.Batch.StationModule != null || a.Batch.Faction != GameControl.control.activePlayer) && !a.Launched && !a.Failed && !a.NativeInitialDeployment)) return;
            string reason;
            LaunchReady(manager, true, out reason);
        }

        private static bool LaunchReady(SpaceCombatManager manager, bool stationsOnly, out string reason)
        {
            reason = null;
            CarrierTacticalLaunchStatus status = GetTacticalStatus(manager);
            if (status == null || (!stationsOnly && !status.CanLaunch) || !manager.initialized || manager.IsInFormationSelectionMode || manager.combatEnded || manager.combatEndTriggered)
            { reason = status == null ? "本场没有舰载机出击计划。" : status.Message; return false; }
            Sortie sortie = sorties[manager.combatState];
            sortie.Launching = true;
            int room = stationsOnly ? Math.Max(0, Main.Settings.AircraftCombatLimit - manager.activeShips.Count(s =>
                s != null && !s.departed && !s.isDestroyed && IsTemporaryAircraft(s.ShipState))) : status.ReadyCount;
            int launched = 0;
            List<CombatShipController> launchedControllers = new List<CombatShipController>();
            try
            {
                foreach (Aircraft aircraft in sortie.Aircraft.ToList())
                {
                    if (launched >= room) break;
                    if ((!stationsOnly && aircraft.Batch.Faction != GameControl.control.activePlayer) ||
                        (stationsOnly && aircraft.Batch.Faction == GameControl.control.activePlayer && aircraft.Batch.StationModule == null) ||
                        !CanLaunchPlatform(manager, aircraft)) continue;
                    CombatShipController carrier = LiveCarrier(manager, aircraft);
                    try
                    {
                        CreateStrategicAircraft(manager.combatState, sortie, aircraft);
                        int launchIndex = sortie.Aircraft.Where(a => a.Batch.SameHost(aircraft.Batch))
                            .ToList().IndexOf(aircraft);
                        CombatShipController fighter = aircraft.Batch.StationModule != null
                            ? NativeAircraftLaunch.CreateFromStation(manager, aircraft.Ship, aircraft.Batch.StationModule, launchIndex)
                            : NativeAircraftLaunch.Create(manager, aircraft.Ship, carrier, launchIndex);
                        CommitLaunch(sortie, aircraft);
                        launchedControllers.Add(fighter);
                        launched++;
                    }
                    catch (Exception error)
                    {
                        aircraft.Failed = true;
                        try { DiscardUnflown(manager.combatState, sortie, aircraft, manager); }
                        catch (Exception cleanup) { Main.Log("[Deployment] Failed launch cleanup pending: " + cleanup); }
                        reason = "已放飞 " + launched + " 架，后续放飞停止：" + error.Message;
                        Report(manager.combatState, reason);
                        return false;
                    }
                }
                reason = "已放飞 " + launched + " 架，仍有 " +
                    sortie.Aircraft.Count(a => !a.Launched) + " 架留舰待发。";
                Report(manager.combatState, reason);
                return launched > 0;
            }
            finally
            {
                sortie.Launching = false;
                // Register the confirmed wave once. A HUD failure must never
                // roll back aircraft that have already entered the battle.
                try { NativeAircraftLaunch.RefreshUi(manager, launchedControllers); }
                catch (Exception error) { Main.Log("[Deployment] Launched aircraft HUD refresh failed: " + error); }
            }
        }

        private static void CommitLaunch(Sortie sortie, Aircraft aircraft)
        {
            string reason;
            if (!sortie.Owner.TryMarkLaunched(sortie.Reservations[aircraft.Batch.Faction], aircraft.Batch, aircraft.Index, out reason))
                throw new InvalidOperationException("Cannot commit aircraft departure: " + reason);
            aircraft.Launched = true;
        }

        // Native camera/HUD initialization requires a real first ship before
        // formation selection. Remote airports have already launched into orbit;
        // only carrier aircraft should wait for a later in-battle launch button.
        private static void PrepareInitialAirportAircraft(TISpaceCombatState combat, Sortie sortie)
        {
            foreach (Aircraft aircraft in sortie.Aircraft.Where(a => a.Batch.StationModule != null && !a.Failed))
            {
                if (aircraft.Ship == null) CreateStrategicAircraft(combat, sortie, aircraft);
                aircraft.NativeInitialDeployment = true;
                // Unlike a carrier's stored wave, airport aircraft are already
                // in orbit. Native battle-width reserves are still a real sortie.
                if (!aircraft.Launched) CommitLaunch(sortie, aircraft);
            }
        }

        internal static void NativeAirportAircraftCreated(SpaceCombatManager manager, TISpaceShipState ship,
            CombatShipController controller)
        {
            Sortie sortie;
            if (manager == null || controller == null || manager.combatState == null ||
                !sorties.TryGetValue(manager.combatState, out sortie) || !sortie.Tactical ||
                sortie.Cancelled || sortie.Settled || sortie.Cleaning) return;
            Aircraft aircraft = sortie.Aircraft.FirstOrDefault(a => a.Ship == ship && a.NativeInitialDeployment);
            if (aircraft == null || aircraft.Failed || !aircraft.Launched) return;
            CombatShipController bound, carrier;
            if (!CombatAircraftRegistry.TryGetDeployment(ship, out bound, out carrier))
                CombatAircraftRegistry.RegisterDepartedStation(controller, aircraft.Batch.StationModule, aircraft.Batch.Faction);
        }

        internal static bool IsDepartedAirportAircraft(CombatShipController controller, TIHabModuleState station,
            TIFactionState owner)
        {
            Sortie sortie;
            return controller != null && controller.ShipState != null && controller.combatMgr != null &&
                station != null && owner != null && controller.ShipState.faction == owner &&
                controller.combatMgr.combatState != null &&
                sorties.TryGetValue(controller.combatMgr.combatState, out sortie) && sortie.Tactical &&
                !sortie.Cancelled && !sortie.Settled && !sortie.Cleaning &&
                sortie.Aircraft.Any(a => a.Ship == controller.ShipState && a.Batch.StationModule == station &&
                    a.Batch.Faction == owner && a.NativeInitialDeployment && a.Launched && !a.Failed);
        }

        private static void CreateStrategicAircraft(TISpaceCombatState combat, Sortie sortie, Aircraft aircraft)
        {
            if (aircraft.Ship != null || aircraft.Launched || aircraft.Failed)
                throw new InvalidOperationException("Aircraft creation is single-use.");
            CarrierLaunchBatch batch = aircraft.Batch;
            TISpaceShipTemplate design;
            if (!sortie.Designs.TryGetValue(batch, out design))
            {
                string templateName = "CO_Sortie_" + combat.ID + "_" + batch.HostId + "_" + batch.HangarSlot;
                if (TemplateManager.Find<TISpaceShipTemplate>(templateName) != null)
                    throw new InvalidOperationException("飞机设计数据发生冲突，请取消本次出击后重试。");
                design = batch.Design.Clone(templateName, batch.Design.factionName);
                design.SetDisplayName(batch.Design.displayName);
                sortie.Templates.Add(design);
                TemplateManager.Add(design, typeof(TISpaceShipTemplate), false);
                sortie.Designs.Add(batch, design);
            }
            TISpaceFleetState target = batch.Carrier != null ? batch.Carrier.fleet : combat.FleetFor(batch.Faction);
            FleetVisController fleetVisual = target == null || target.gameObjectLink == null ? null :
                target.gameObjectLink.GetComponentInChildren<FleetVisController>(true);
            if (fleetVisual == null || fleetVisual.shipPrefab == null)
                throw new InvalidOperationException("无法载入飞机模型，请取消本次出击后重试。");
            TISpaceShipState ship = (TISpaceShipState)design.CreateGameState();
            aircraft.Ship = ship; // Track before any initialization can throw.
            ship.InitWithTemplate(design);
            aircraft.Initialized = true;
            ship.displayName = CarrierInventory.FlightCallsign(sortie.Reservations[batch.Faction].Token,
                batch.HostId, batch.HangarSlot, aircraft.Index);
            aircraft.InitialAmmunition = new Dictionary<ModuleDataEntry, int>(ship.ammo);
            aircraft.InitialAmmo = ship.ammo.Values.Sum();
            aircraft.InitialPropellant = ship.propellant_tons;
            if (aircraft.PrecombatFuel.HasValue)
                SetPropellant.Invoke(ship, new object[] { aircraft.PrecombatFuel.Value, true });
            // The batch method teleports the entire fleet back to formation and
            // resets rotations. Live combat must use the native single-ship path.
            if (sortie.Tactical)
                AddSingleShip.Invoke(target, new object[] { ship, Vector3d.zero, null, Vector3d.zero });
            else target.AddShipsToFleet(new List<TISpaceShipState> { ship }, null);
            // Vanilla removes empty fighter hosts from assets before bidding.
            // Restore the real host as soon as our paid aircraft populate it.
            if (!combat.assets[batch.Faction].Contains(target)) combat.assets[batch.Faction].Add(target);
            GameObject host = new GameObject(ship.ID + " CO Strategy Controller");
            aircraft.StrategyHost = host;
            aircraft.FleetVisual = fleetVisual;
            host.transform.SetParent(fleetVisual.transform, false);
            host.AddComponent<StrategyShipController>().Initialize(fleetVisual.shipPrefab, ship, fleetVisual);
            fleetVisual.shipStratControllerObjects.Add(host);
            if (!sortie.PrecombatStaged) combat.maxDeltaVAvailableForCombat_kps[ship] = ship.AvailableDeltaVForCombat_kps();
            // The entire selected wave was recorded before the first aircraft
            // existed. Birth changes where current strength is represented,
            // never the historical starting strength used by native learning.
        }

        private static void DiscardUnflown(TISpaceCombatState combat, Sortie sortie,
            Aircraft aircraft, SpaceCombatManager manager, bool keepInitialStrength = false)
        {
            if (aircraft.Launched) return;
            if (!keepInitialStrength) RemoveInitialAircraftStrength(combat, sortie, aircraft);
            TISpaceShipState ship = aircraft.Ship;
            if (ship == null) return;
            if (manager != null) NativeAircraftLaunch.Discard(manager, ship);
            if (TIGameState.Valid(ship))
            {
                if (aircraft.Initialized) ship.DestroyShip(false, null);
                else GameStateManager.RemoveGameState<TISpaceShipState>(ship.ID);
            }
            combat.maxDeltaVAvailableForCombat_kps.Remove(ship);
            if (aircraft.StrategyHost != null)
            {
                if (aircraft.FleetVisual != null)
                    aircraft.FleetVisual.shipStratControllerObjects.Remove(aircraft.StrategyHost);
                UnityEngine.Object.Destroy(aircraft.StrategyHost);
                aircraft.StrategyHost = null;
            }
            aircraft.Ship = null;
            aircraft.Initialized = false;
        }

        // Rejecting the initial simulation does not call HandlePrecombat again.
        // Its results have not been applied: restore the same reserved inventory
        // and remove simulator-only carrier ships before StartCombat counts them.
        // Airport entities stay in the native starting fleet, otherwise the
        // native camera attempts to focus an empty activeShipControllers[0].
        internal static void BeforeAutoresolveRejected(TISpaceCombatState combat)
        {
            Sortie sortie;
            if (combat == null || !sorties.TryGetValue(combat, out sortie) || sortie.Tactical ||
                sortie.Cancelled || sortie.Settled || sortie.Cleaning) return;
            if (sortie.Launching || sortie.Outcomes != null)
                throw new InvalidOperationException("Cannot return a settling carrier wave to tactical combat.");
            foreach (Aircraft aircraft in sortie.Aircraft)
            {
                // These aircraft already departed from their airport before
                // the simulation. Keep their identity, fuel and departure state.
                if (aircraft.Batch.StationModule != null) continue;
                if (aircraft.Launched)
                {
                    string reason;
                    if (!sortie.Owner.TryUnmarkLaunched(sortie.Reservations[aircraft.Batch.Faction], aircraft.Batch, aircraft.Index, out reason))
                        throw new InvalidOperationException("Cannot restore reserved aircraft: " + reason);
                    aircraft.Launched = false;
                }
                DiscardUnflown(combat, sortie, aircraft, null, true);
                aircraft.Failed = false;
            }
            sortie.Tactical = true;
            PrepareInitialAirportAircraft(combat, sortie);
            Report(combat, "准备进入手动战斗：机场飞机随编队入场，母舰飞机可在战斗中放飞。");
        }

        // Initial autoresolve is created in AfterPrecombat. Switching out of a
        // live battle reaches this only after native scene cleanup: create the
        // remaining eligible aircraft as strategic entities for the simulator.
        internal static void BeforeAutoresolve(TISpaceCombatState combat)
        {
            Sortie sortie;
            if (!sorties.TryGetValue(combat, out sortie) || !sortie.Tactical || sortie.Cancelled ||
                sortie.Cleaning || sortie.Settled || sortie.Launching) return;
            sortie.Launching = true;
            try
            {
                foreach (Aircraft aircraft in sortie.Aircraft)
                {
                    if (aircraft.Launched || aircraft.Failed || sortie.DepartedCarriers.Contains(aircraft.Batch.Carrier) ||
                        !InBattle(combat, aircraft.Batch) || !OperationalBatch(aircraft.Batch)) continue;
                    try
                    {
                        // Native reinforcement reserves already own their exact
                        // strategic entity; autoresolve must not manufacture it twice.
                        if (aircraft.Ship == null) CreateStrategicAircraft(combat, sortie, aircraft);
                        CommitLaunch(sortie, aircraft);
                    }
                    catch (Exception error)
                    {
                        aircraft.Failed = true;
                        try { DiscardUnflown(combat, sortie, aircraft, null); }
                        catch (Exception cleanup) { Main.Log("[Deployment] Failed automatic launch cleanup pending: " + cleanup); }
                        Report(combat, "自动结算前有飞机未能起飞：" + error.Message);
                        break;
                    }
                }
            }
            finally { sortie.Launching = false; }
        }
    }
}
