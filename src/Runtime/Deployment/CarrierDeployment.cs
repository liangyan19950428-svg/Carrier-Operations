using System;
using System.Collections.Generic;
using System.Linq;
using CarrierOperations.Runtime.Stations;
using PavonisInteractive.TerraInvicta;
using PavonisInteractive.TerraInvicta.SpaceCombat;
using UnityEngine;

namespace CarrierOperations.Runtime.Deployment
{
    public static partial class CarrierDeployment
    {
        private sealed class Aircraft
        {
            public CarrierLaunchBatch Batch;
            public int Index;
            public TISpaceShipState Ship;
            public int InitialAmmo;
            public Dictionary<ModuleDataEntry, int> InitialAmmunition;
            public float InitialPropellant;
            public float? PrecombatFuel;
            public bool Initialized;
            public bool Launched;
            // Airport aircraft have already departed into orbit and enter through
            // native formation/reinforcement queues, independently of the base.
            public bool NativeInitialDeployment;
            public bool Failed;
            public float StrengthContribution;
            public bool Disengaged;
            public GameObject StrategyHost;
            public FleetVisController FleetVisual;
        }
        private sealed class Sortie
        {
            public ICarrierDeploymentBackend Owner;
            public readonly Dictionary<TIFactionState, CarrierDeploymentReservation> Reservations =
                new Dictionary<TIFactionState, CarrierDeploymentReservation>();
            public readonly List<Aircraft> Aircraft = new List<Aircraft>();
            public readonly List<TISpaceShipTemplate> Templates = new List<TISpaceShipTemplate>();
            public readonly Dictionary<CarrierLaunchBatch, TISpaceShipTemplate> Designs =
                new Dictionary<CarrierLaunchBatch, TISpaceShipTemplate>();
            public readonly Dictionary<TIFactionState, float> AddedStrength = new Dictionary<TIFactionState, float>();
            public readonly HashSet<TISpaceShipState> DepartedCarriers = new HashSet<TISpaceShipState>();
            public IList<CarrierAircraftOutcome> Outcomes;
            public bool Cancelled;
            public bool Settled;
            public bool Cleaning;
            public bool Tactical;
            public bool PrecombatStaged;
            public bool Launching;
        }

        public static ICarrierDeploymentBackend Backend { get; set; }
        private static readonly Dictionary<TISpaceCombatState, List<CarrierLaunchSelection>> selections =
            new Dictionary<TISpaceCombatState, List<CarrierLaunchSelection>>();
        private static readonly Dictionary<TISpaceCombatState, Sortie> sorties =
            new Dictionary<TISpaceCombatState, Sortie>();
        private static readonly HashSet<TISpaceCombatState> staging = new HashSet<TISpaceCombatState>();
        private static readonly HashSet<TISpaceCombatState> locked = new HashSet<TISpaceCombatState>();
        private static readonly Dictionary<TISpaceCombatState, string> messages =
            new Dictionary<TISpaceCombatState, string>();

        public static string Message(TISpaceCombatState combat)
        {
            string value;
            return combat != null && messages.TryGetValue(combat, out value) ? value : "";
        }
        public static bool HasLiveDeployments { get { return sorties.Count > 0; } }
        internal static bool HasDeployment(TISpaceCombatState combat) { return combat != null && sorties.ContainsKey(combat); }
        public static bool IsLocked(TISpaceCombatState combat) { return locked.Contains(combat); }
        public static bool IsTemporaryAircraft(TISpaceShipState ship)
        {
            return ship != null && sorties.Values.Any(x => x.Aircraft.Any(a => a.Ship == ship));
        }

        public static IList<CarrierDeploymentOffer> GetOffers(TISpaceCombatState combat, TIFactionState faction)
        {
            if (!Main.Active || !Persistence.CarrierSaveIntegration.IsCampaignReady ||
                Backend == null || combat == null || faction == null || combat.factions == null || !combat.factions.Contains(faction))
                return new List<CarrierDeploymentOffer>();
            IList<CarrierDeploymentOffer> offered;
            try { offered = Backend.GetOffers(combat, faction); }
            catch (Exception error)
            {
                ClearSelection(combat);
                Report(combat, UI.AviationText.T("无法读取载机库存；本场出动选择已清空：") + error.Message);
                return new List<CarrierDeploymentOffer>();
            }
            if (offered == null)
            {
                ClearSelection(combat);
                return new List<CarrierDeploymentOffer>();
            }
            return offered.Where(x => x != null && x.Faction == faction && x.AvailableCount > 0 &&
                InBattle(combat, x)).ToList();
        }

        public static int SelectedCount(TISpaceCombatState combat, TISpaceShipState carrier, int slot)
        { return SelectedCount(combat, new CarrierPlatformRef { Carrier = carrier }, slot); }

        public static int SelectedCount(TISpaceCombatState combat, CarrierPlatformRef host, int slot)
        {
            List<CarrierLaunchSelection> list;
            if (!selections.TryGetValue(combat, out list)) return 0;
            CarrierLaunchSelection selected = list.FirstOrDefault(x => x.SameHost(host) && x.HangarSlot == slot);
            return selected == null ? 0 : selected.Count;
        }

        public static bool Select(TISpaceCombatState combat, TIFactionState faction,
            TISpaceShipState carrier, int hangarSlot, int count, out string reason)
        { return Select(combat, faction, new CarrierPlatformRef { Carrier = carrier }, hangarSlot, count, out reason); }

        public static bool Select(TISpaceCombatState combat, TIFactionState faction,
            CarrierPlatformRef host, int hangarSlot, int count, out string reason)
        {
            reason = null;
            if (!Main.Active || !Persistence.CarrierSaveIntegration.IsCampaignReady || Backend == null ||
                !TIGameState.Valid(combat) || locked.Contains(combat))
            { reason = UI.AviationText.T("此次出动选择已经关闭。"); return false; }
            if (count < 0 || host == null || !host.Valid || host.Faction != faction ||
                faction != GameControl.control.activePlayer)
            { reason = UI.AviationText.T("无效的舰载机出动选择。"); return false; }
            CarrierDeploymentOffer offer = GetOffers(combat, faction)
                .FirstOrDefault(x => x.SameHost(host) && x.HangarSlot == hangarSlot);
            if (offer == null || count > offer.AvailableCount)
            { reason = UI.AviationText.T("没有足够的已建造且可用的舰载机。"); return false; }
            List<CarrierLaunchSelection> list;
            if (!selections.TryGetValue(combat, out list))
                list = new List<CarrierLaunchSelection>();
            List<CarrierLaunchSelection> next = list.Where(x => !x.SameHost(host) || x.HangarSlot != hangarSlot).ToList();
            if (count > 0) next.Add(new CarrierLaunchSelection { Carrier = host.Carrier,
                StationModule = host.StationModule, OwnerFaction = faction, HangarSlot = hangarSlot, Count = count });
            if (next.Sum(x => x.Count) > WaveBudget(combat, faction))
            { reason = UI.AviationText.T("超过本方可选出击数量；本场双方飞机合计最多 ") + Main.Settings.AircraftCombatLimit + UI.AviationText.T(" 架。"); return false; }
            selections[combat] = next;
            messages[combat] = UI.AviationText.T("已选 ") + next.Sum(x => x.Count) + UI.AviationText.T(" 架。母舰飞机在战斗中放飞；机场飞机随编队入场。");
            return true;
        }

        public static bool SelectAll(TISpaceCombatState combat, TIFactionState faction, out string reason)
        {
            reason = null;
            if (!Main.Active || !Persistence.CarrierSaveIntegration.IsCampaignReady || Backend == null ||
                !TIGameState.Valid(combat) || locked.Contains(combat))
            { reason = UI.AviationText.T("此次出动选择已经关闭。"); return false; }
            if (faction == null || faction != GameControl.control.activePlayer)
            { reason = UI.AviationText.T("无效的舰载机出动选择。"); return false; }
            IList<CarrierDeploymentOffer> offered = GetOffers(combat, faction);
            if (offered.Count == 0)
            { reason = UI.AviationText.T("没有已建造且可用的舰载机。"); return false; }
            int room = WaveBudget(combat, faction);
            List<CarrierLaunchSelection> next = new List<CarrierLaunchSelection>();
            int available = 0;
            int total = 0;
            foreach (CarrierDeploymentOffer offer in offered)
            {
                available += offer.AvailableCount;
                int count = Math.Min(offer.AvailableCount, room);
                if (count <= 0) continue;
                next.Add(new CarrierLaunchSelection { Carrier = offer.Carrier, StationModule = offer.StationModule, OwnerFaction = faction,
                    HangarSlot = offer.HangarSlot, Count = count });
                total += count;
                room -= count;
            }
            // Aircraft have a separate explicit budget. Ordinary ships retain native limits.
            selections[combat] = next;
            messages[combat] = total == available
                ? UI.AviationText.T("已选择全部 ") + total + UI.AviationText.T(" 架。母舰飞机在战斗中放飞；机场飞机随编队入场。")
                : UI.AviationText.T("受本场出击上限限制，已按机库顺序选择 ") + total + " / " + available +
                    UI.AviationText.T(" 架。可逐个机库调整；未选飞机留在机库。");
            return true;
        }

        public static void ClearSelection(TISpaceCombatState combat)
        {
            if (combat == null || locked.Contains(combat)) return;
            selections[combat] = new List<CarrierLaunchSelection>();
            messages[combat] = UI.AviationText.T("本场不放飞舰载机。");
        }

        private static bool InBattle(TISpaceCombatState combat, TISpaceShipState carrier)
        {
            return TIGameState.Valid(carrier) && !carrier.ShipDestroyed() && carrier.fleet != null &&
                combat.fleets != null && combat.fleets.Contains(carrier.fleet) && carrier.fleet.ships.Contains(carrier);
        }
        internal static bool InBattle(TISpaceCombatState combat, CarrierPlatformRef host)
        {
            if (combat == null || host == null || host.PlatformDestroyed) return false;
            return host.Carrier != null ? InBattle(combat, host.Carrier) :
                AirportSortieScope.CanSupport(combat, host.StationModule, host.Faction) &&
                StationHangars.BattleModules(combat).Contains(host.StationModule);
        }
        internal static bool HasStationPlan(TISpaceCombatState combat, TIFactionState faction)
        {
            List<CarrierLaunchSelection> plan;
            return combat != null && selections.TryGetValue(combat, out plan) &&
                plan.Any(item => item.StationModule != null && item.Faction == faction && item.Count > 0 && InBattle(combat, item));
        }
        private static void Report(TISpaceCombatState combat, string value)
        {
            messages[combat] = value;
            Main.Log("[Deployment] " + value);
        }

        internal static int WaveBudget(TISpaceCombatState combat, TIFactionState faction)
        {
            int limit = Main.Settings.AircraftCombatLimit;
            if (combat == null || combat.factions == null || Backend == null) return limit;
            TIFactionState other = combat.factions.FirstOrDefault(f => f != null && f != faction);
            int otherReady = other == null ? 0 : GetOffers(combat, other).Sum(o => o.AvailableCount);
            return Core.AirportCombatRules.WaveAllowance(limit, otherReady);
        }

        // Each faction gets an independent wave/reservation. A player's empty
        // choice remains empty; AI can never draw from the player's inventories.
        internal static void PrepareNonPlayerPlans(TISpaceCombatState combat)
        {
            if (!Main.Active || combat == null || combat.factions == null || locked.Contains(combat)) return;
            AirportSortieSelection.ApplyToCombat(combat);
            List<CarrierLaunchSelection> plan;
            if (!selections.TryGetValue(combat, out plan)) plan = new List<CarrierLaunchSelection>();
            foreach (TIFactionState faction in combat.factions.Where(f => f != null))
            {
                if (faction == GameControl.control.activePlayer) continue;
                int confirmedCount;
                if (combat.attacker != null && combat.attacker.faction == faction &&
                    AirportSortieSelection.TryConfirmedCount(combat, out confirmedCount)) continue;
                plan.RemoveAll(p => p.Faction == faction);
                int room = WaveBudget(combat, faction);
                foreach (CarrierDeploymentOffer offer in GetOffers(combat, faction))
                {
                    int count = Math.Min(room, offer.AvailableCount);
                    if (count <= 0) break;
                    plan.Add(new CarrierLaunchSelection { Carrier = offer.Carrier, StationModule = offer.StationModule,
                        OwnerFaction = faction, HangarSlot = offer.HangarSlot, Count = count });
                    room -= count;
                }
            }
            selections[combat] = plan;
        }

        internal static bool PrecombatReservationAllowed(TISpaceCombatState combat) { return staging.Contains(combat); }
        internal static void StageAirportAttack(TISpaceCombatState combat)
        {
            List<CarrierLaunchSelection> explicitPlan;
            bool selectedAirport = combat != null && selections.TryGetValue(combat, out explicitPlan) &&
                explicitPlan.Any(p => p.StationModule != null && p.Count > 0 && combat.attacker != null && p.Faction == combat.attacker.faction);
            if (!Main.Active || !Persistence.CarrierSaveIntegration.IsCampaignReady || combat == null ||
                sorties.ContainsKey(combat) || locked.Contains(combat) || combat.attacker == null ||
                !combat.attacker.dummyFleet || (combat.attacker.ships.Count != 0 && !selectedAirport) ||
                !AirportSortieScope.InRangeModules(combat.ref_orbit, combat.attacker.faction).Any(AirportSortieScope.Ready)) return;
            PrepareNonPlayerPlans(combat);
            staging.Add(combat);
            try { AfterPrecombat(combat); }
            finally { staging.Remove(combat); }
        }

        internal static void ResolveUnarmedAirportRaid(TISpaceCombatState combat, bool combatHadBeenAccepted)
        {
            Sortie sortie;
            if (!combatHadBeenAccepted || combat == null || combat.hab == null || combat.autoDestroyHab ||
                !sorties.TryGetValue(combat, out sortie) || !sortie.PrecombatStaged ||
                combat.hab.ActiveCombatModules().Count > 0 || HasStationPlan(combat, combat.hab.faction)) return;
            TISpaceFleetState defender = combat.FleetFor(combat.hab.faction);
            if (defender != null && defender.ships.Count > 0) return;
            List<TISpaceShipState> attackers = combat.attacker.ships;
            if (attackers.Count == 0 || !attackers.Any(s => IsTemporaryAircraft(s) && s.AnyOffensiveWeaponCanFire()) ||
                attackers.Any(s => !s.hull.simpleHull && AircraftIdentity.Tier(s.hull) == 0)) return;
            HarmonyLib.AccessTools.PropertySetter(typeof(TISpaceCombatState), "combatOccurs").Invoke(combat, new object[] { true });
            combat.autoDestroyHab = true;
        }

        internal static bool SuccessfulAirportOnlyRaid(TISpaceCombatState combat)
        {
            Sortie sortie;
            if (combat == null || combat.hab == null || !combat.combatOccurs || combat.winner != combat.factions[0] ||
                combat.loser != combat.hab.faction || !sorties.TryGetValue(combat, out sortie) ||
                sortie.Cancelled || combat.combatRecord.singleAssetRecords == null) return false;
            List<CombatRecord.SingleAssetCombatRecord> survivors = combat.combatRecord.singleAssetRecords.Where(r =>
                r.faction == combat.factions[0] && r.asset != null && r.asset.isSpaceShipState &&
                r.outcome != SingleAssetCombatOutcome.Destroyed && !r.fled).ToList();
            return survivors.Any(r => sortie.Aircraft.Any(a => a.Launched && a.Ship == r.asset.ref_ship && a.Batch.StationModule != null)) &&
                survivors.All(r => r.asset.ref_ship.hull.simpleHull || AircraftIdentity.Tier(r.asset.ref_ship.hull) > 0);
        }

        internal static void AfterPrecombat(TISpaceCombatState combat)
        {
            if (!Main.Active || !Persistence.CarrierSaveIntegration.IsCampaignReady || Backend == null || !TIGameState.Valid(combat)) return;
            Sortie staged;
            if (sorties.TryGetValue(combat, out staged) && staged.PrecombatStaged)
            {
                if (!combat.combatOccurs) { Finish(combat, true); return; }
                staged.PrecombatStaged = false;
                // Native CacheCombatValues already included these real preview
                // ships. Retain its starting score without adding a second copy.
                RecordInitialAircraftStrength(combat, staged, true);
                if (!combat.autoresolve && !combat.autoDestroyHab)
                {
                    foreach (Aircraft a in staged.Aircraft) if (a.Ship != null) a.PrecombatFuel = a.Ship.propellant_tons;
                    BeforeAutoresolveRejected(combat);
                }
                return;
            }
            if (locked.Contains(combat)) return;
            locked.Add(combat);
            List<CarrierLaunchSelection> requested;
            if ((!combat.combatOccurs && !staging.Contains(combat)) || combat.autoDestroyHab ||
                !selections.TryGetValue(combat, out requested) || requested.Count == 0) return;
            Sortie sortie = null;
            try
            {
                if (requested.Any(x => !InBattle(combat, x)) || requested.Sum(x => x.Count) > Main.Settings.AircraftCombatLimit)
                    throw new InvalidOperationException(UI.AviationText.T("出动平台不在战区，或双方飞机合计超过战场上限。"));
                sortie = new Sortie { Owner = Backend, Tactical = !combat.autoresolve && !staging.Contains(combat),
                    PrecombatStaged = staging.Contains(combat) };
                sorties.Add(combat, sortie);
                foreach (IGrouping<TIFactionState, CarrierLaunchSelection> group in requested.GroupBy(x => x.Faction))
                {
                    CarrierDeploymentReservation reservation;
                    string reason;
                    List<CarrierLaunchSelection> factionPlan = group.ToList();
                    if (!sortie.Owner.TryReserve(combat, factionPlan, out reservation, out reason))
                        throw new InvalidOperationException(reason);
                    sortie.Reservations.Add(group.Key, reservation);
                    ValidateReservation(combat, factionPlan, reservation);
                    foreach (CarrierLaunchBatch batch in reservation.Batches)
                        for (int i = 0; i < batch.Count; i++) sortie.Aircraft.Add(new Aircraft { Batch = batch, Index = i });
                }
                if (!sortie.PrecombatStaged) RecordInitialAircraftStrength(combat, sortie);
                if (!sortie.Tactical)
                {
                    foreach (Aircraft aircraft in sortie.Aircraft)
                    { CreateStrategicAircraft(combat, sortie, aircraft); CommitLaunch(sortie, aircraft); }
                    Report(combat, (sortie.PrecombatStaged ? UI.AviationText.T("战前机场出击：已提交 ") : UI.AviationText.T("自动结算：已提交 ")) + sortie.Aircraft.Count + UI.AviationText.T(" 架飞机。"));
                }
                else
                {
                    PrepareInitialAirportAircraft(combat, sortie);
                    Report(combat, UI.AviationText.T("本场出击 ") + sortie.Aircraft.Count + UI.AviationText.T(" 架；机场飞机随编队入场，母舰飞机在战斗中放飞。"));
                }
            }
            catch (Exception error)
            {
                Report(combat, UI.AviationText.T("飞机出动失败，撤销此次出动：") + error.Message);
                if (sortie != null) { sortie.Cancelled = true; Finish(combat, true); }
            }
            finally { selections.Remove(combat); }
        }

        private static void ValidateReservation(TISpaceCombatState combat,
            IList<CarrierLaunchSelection> requested, CarrierDeploymentReservation reservation)
        {
            if (reservation == null || String.IsNullOrEmpty(reservation.Token) ||
                reservation.Combat != combat || reservation.Batches == null)
                throw new InvalidOperationException(UI.AviationText.T("无法确认可出击飞机，请重新选择出击数量。"));
            HashSet<string> keys = new HashSet<string>();
            foreach (CarrierLaunchBatch batch in reservation.Batches)
            {
                if (batch == null || batch.Design == null || !InBattle(combat, batch) ||
                    AircraftIdentity.Tier(batch.Design.hullTemplate) == 0 || !batch.Design.ValidTemplate ||
                    batch.Design.designingFaction != batch.Faction || batch.Count <= 0)
                    throw new InvalidOperationException(UI.AviationText.T("部分飞机设计或机库已不可用，请重新选择出击飞机。"));
                CarrierLaunchSelection selection = requested.FirstOrDefault(x =>
                    x.SameHost(batch) && x.HangarSlot == batch.HangarSlot);
                if (selection == null || selection.Count != batch.Count ||
                    !keys.Add(batch.HostId + ":" + batch.HangarSlot))
                    throw new InvalidOperationException(UI.AviationText.T("可用飞机数量已变化，请重新选择出击数量。"));
            }
            if (reservation.Batches.Count != requested.Count)
                throw new InvalidOperationException(UI.AviationText.T("部分所选飞机无法出击，请重新选择出击数量。"));
        }

        internal static void RecordDisengagement(TISpaceCombatState combat, TISpaceShipState ship)
        {
            Sortie sortie;
            if (!sorties.TryGetValue(combat, out sortie)) return;
            Aircraft aircraft = sortie.Aircraft.FirstOrDefault(x => x.Ship == ship);
            if (aircraft != null) aircraft.Disengaged = true;
            else sortie.DepartedCarriers.Add(ship);
        }

        internal static void CaptureResults(TISpaceCombatState combat)
        {
            Sortie sortie;
            if (!sorties.TryGetValue(combat, out sortie) || sortie.Outcomes != null) return;
            List<CarrierAircraftOutcome> outcomes = new List<CarrierAircraftOutcome>();
            foreach (Aircraft aircraft in sortie.Aircraft)
            {
                TISpaceShipState ship = aircraft.Ship;
                TISpaceShipState carrier = aircraft.Batch.Carrier;
                bool carrierDestroyed = aircraft.Batch.PlatformDestroyed;
                if (!aircraft.Launched)
                {
                    outcomes.Add(new CarrierAircraftOutcome {
                        Carrier = carrier, StationModule = aircraft.Batch.StationModule, OwnerFaction = aircraft.Batch.Faction,
                        HangarSlot = aircraft.Batch.HangarSlot, AircraftIndex = aircraft.Index,
                        TemporaryShipId = "", WasLaunched = false,
                        CarrierDestroyed = carrierDestroyed,
                        CarrierDisengaged = sortie.DepartedCarriers.Contains(carrier) ||
                            (carrier != null && carrier.hasDisengaged)
                    });
                    continue;
                }
                bool destroyed = !TIGameState.Valid(ship) || ship.ShipDestroyed();
                CarrierAircraftOutcome outcome = new CarrierAircraftOutcome {
                    Carrier = carrier, StationModule = aircraft.Batch.StationModule, OwnerFaction = aircraft.Batch.Faction,
                    HangarSlot = aircraft.Batch.HangarSlot, AircraftIndex = aircraft.Index,
                    TemporaryShipId = ship == null ? "" : ship.ID.ToString(),
                    Destroyed = destroyed, BadlyDamaged = destroyed || ship.badlyDamaged,
                    Disengaged = aircraft.Disengaged || (ship != null && ship.hasDisengaged),
                    CarrierDestroyed = carrierDestroyed,
                    CarrierDisengaged = sortie.DepartedCarriers.Contains(carrier) ||
                        (carrier != null && carrier.hasDisengaged)
                };
                if (!destroyed)
                {
                    float damage = 0f;
                    foreach (ShipSystem system in Enum.GetValues(typeof(ShipSystem)))
                        damage = Mathf.Max(damage, ship.GetSystemDamage(system));
                    foreach (DamagedShipPartData part in ship.damagedParts)
                        damage = Mathf.Max(damage, part.damage);
                    foreach (TISpaceShipState.ArmorData armor in ship.armor.Values)
                        if (armor.maxArmor > 0)
                            damage = Mathf.Max(damage, 1f - armor.GetArmorIntegrity());
                    outcome.SystemDamageFraction = Mathf.Clamp01(damage);
                    outcome.ExpendedAmmoFraction = aircraft.InitialAmmo == 0 ? 0f :
                        Mathf.Clamp01(1f - (float)ship.ammo.Values.Sum() / aircraft.InitialAmmo);
                    outcome.ExpendedPropellantFraction = aircraft.InitialPropellant <= 0f ? 0f :
                        Mathf.Clamp01(1f - ship.propellant_tons / aircraft.InitialPropellant);
                    if (aircraft.InitialAmmunition != null)
                        foreach (KeyValuePair<ModuleDataEntry, int> entry in aircraft.InitialAmmunition)
                        {
                            int remaining;
                            ship.ammo.TryGetValue(entry.Key, out remaining);
                            int expended = Math.Max(0, entry.Value - remaining);
                            if (expended == 0) continue;
                            string weapon = entry.Key.moduleTemplateName;
                            int previous;
                            outcome.ExpendedRounds.TryGetValue(weapon, out previous);
                            outcome.ExpendedRounds[weapon] = previous + expended;
                        }
                }
                else
                {
                    outcome.SystemDamageFraction = 1f;
                    outcome.ExpendedAmmoFraction = 1f;
                    outcome.ExpendedPropellantFraction = 1f;
                }
                outcomes.Add(outcome);
            }
            sortie.Outcomes = outcomes;
        }

        internal static void Finish(TISpaceCombatState combat, bool cancelled)
        {
            Sortie sortie;
            selections.Remove(combat);
            if (!sorties.TryGetValue(combat, out sortie))
            { locked.Remove(combat); messages.Remove(combat); return; }
            if (sortie.Cleaning) return;
            sortie.Cleaning = true;
            sortie.Cancelled |= cancelled || (sortie.PrecombatStaged && !combat.combatOccurs);
            try
            {
                if (!sortie.Cancelled) CaptureResults(combat);
                bool cleared = true;
                foreach (Aircraft aircraft in sortie.Aircraft)
                {
                    TISpaceShipState ship = aircraft.Ship;
                    try
                    {
                        if (TIGameState.Valid(ship))
                        {
                            if (aircraft.Initialized) ship.DestroyShip(false, null);
                            else GameStateManager.RemoveGameState<TISpaceShipState>(ship.ID);
                        }
                        if (ship != null) combat.maxDeltaVAvailableForCombat_kps.Remove(ship);
                        if (aircraft.StrategyHost != null)
                        {
                            if (aircraft.FleetVisual != null)
                                aircraft.FleetVisual.shipStratControllerObjects.Remove(aircraft.StrategyHost);
                            UnityEngine.Object.Destroy(aircraft.StrategyHost);
                            aircraft.StrategyHost = null;
                        }
                    }
                    catch (Exception error)
                    {
                        cleared = false;
                        Main.Log("[Deployment] Temporary ship cleanup failed; reservation retained: " + error);
                    }
                }
                if (!cleared) return;
                if (sortie.Cancelled)
                {
                    foreach (KeyValuePair<TIFactionState, float> entry in sortie.AddedStrength)
                        if (combat.initialFactionFleetStrengths.ContainsKey(entry.Key))
                            combat.initialFactionFleetStrengths[entry.Key] -= entry.Value;
                    sortie.AddedStrength.Clear();
                    RefreshInitialCombatBalance(combat);
                }
                foreach (TISpaceShipTemplate design in sortie.Templates)
                    if (TemplateManager.Find<TISpaceShipTemplate>(design.dataName) == design)
                        TemplateManager.Remove<TISpaceShipTemplate>(design);
                if (!sortie.Settled)
                {
                    foreach (KeyValuePair<TIFactionState, CarrierDeploymentReservation> reserved in sortie.Reservations)
                        sortie.Owner.Complete(reserved.Value,
                            (sortie.Outcomes ?? new List<CarrierAircraftOutcome>()).Where(o => o.Faction == reserved.Key).ToList(),
                            sortie.Cancelled);
                    sortie.Settled = true;
                }
                CombatAircraftRegistry.ClearBattle(combat);
                sorties.Remove(combat);
                locked.Remove(combat);
                messages.Remove(combat);
            }
            catch (Exception error)
            {
                Main.Log("[Deployment] Settlement pending; token retained for retry: " + error);
            }
            finally { sortie.Cleaning = false; }
        }

        internal static void RegisterCombatControllers(SpaceCombatManager manager)
        {
            if (manager == null || !manager.initialized || manager.combatState == null) return;
            Sortie sortie;
            if (!sorties.TryGetValue(manager.combatState, out sortie)) return;
            CombatAircraftRegistry.ClearBattle(manager.combatState);
            foreach (Aircraft aircraft in sortie.Aircraft)
            {
                CombatShipController fighter = manager.ships.FirstOrDefault(x => x.ShipState == aircraft.Ship);
                CombatShipController carrier = manager.ships.FirstOrDefault(x => x.ShipState == aircraft.Batch.Carrier);
                if (fighter == null) continue;
                if (aircraft.Batch.StationModule != null)
                {
                    if (aircraft.NativeInitialDeployment && aircraft.Launched)
                        CombatAircraftRegistry.RegisterDepartedStation(fighter, aircraft.Batch.StationModule, aircraft.Batch.Faction);
                    else CombatAircraftRegistry.RegisterStation(fighter, aircraft.Batch.StationModule);
                }
                else if (carrier != null) CombatAircraftRegistry.Register(fighter, carrier);
            }
        }

        internal static void SetSpawnPosition(SpaceCombatManager manager,
            TISpaceShipState ship, ref Vector3 position)
        {
            Sortie sortie;
            if (manager.combatState == null || !sorties.TryGetValue(manager.combatState, out sortie)) return;
            // Dynamic launch already receives mother-relative position and velocity.
            if (sortie.Tactical) return;
            Aircraft aircraft = sortie.Aircraft.FirstOrDefault(x => x.Ship == ship);
            if (aircraft == null) return;
            if (aircraft.Batch.StationModule != null) return;
            TISpaceShipState carrier = aircraft.Batch.Carrier;
            CombatShipController liveCarrier = manager.ships.FirstOrDefault(x => x.ShipState == carrier);
            Vector3 carrierPosition = liveCarrier != null ? liveCarrier.position :
                position + (Vector3)(carrier.fleetFormationOffset - ship.fleetFormationOffset) * 0.05f;
            int index = sortie.Aircraft.Where(x => x.Batch.Carrier == carrier).ToList().IndexOf(aircraft);
            float side = index % 2 == 0 ? 1f : -1f;
            // Distances in km, then the native 0.05 scene scale. Separate all hangars' aircraft.
            Vector3 offset = new Vector3(side * (1f + 0.25f * ((index / 2) % 8)), 0.3f * (index / 16), 0f);
            position = carrierPosition + offset * 0.05f;
        }

        // Call after replacing the native campaign state, before enabling a newly loaded ledger.
        // This discards old object references; it deliberately does not mutate either campaign.
        public static void DiscardRuntimeForCampaignLoad()
        {
            StationCombatHosting.ClearForCampaignLoad();
            AirportLaunchFrame.Clear();
            selections.Clear();
            sorties.Clear();
            locked.Clear();
            staging.Clear();
            messages.Clear();
            CombatAircraftRegistry.ClearAll();
        }
    }
}
