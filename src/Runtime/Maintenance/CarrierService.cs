using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using CarrierOperations.Runtime.Inventory;
using CarrierOperations.Runtime.Persistence;
using HarmonyLib;
using PavonisInteractive.TerraInvicta;

namespace CarrierOperations.Runtime.Maintenance
{
    internal sealed class AircraftServiceQuote
    {
        internal string ShipId;
        internal string FactionId;
        internal string HabId;
        internal ServiceWorkQuote Work;
        internal TIResourcesCost NativeCost;
    }

    internal sealed class AircraftServiceCapacity
    {
        internal int Facilities;
        internal int Carriers;
        internal double DailyHours;
        internal int Days;
    }

    internal static class CarrierService
    {
        private const string PaymentLabel = "CarrierOperations.AircraftService";

        internal static string Text(string chinese, string english)
        {
            return Designer.AircraftDesignerUi.Text(chinese, english);
        }

        internal static int Today()
        {
            TIDateTime now = TITimeState.Now();
            if (now == null) throw new InvalidOperationException("Game time is unavailable.");
            return checked(now.year * 10000 + now.month * 100 + now.day);
        }

        internal static bool Yard(TISpaceShipState ship, string paidHabId, out TIHabState hab, out string reason)
        {
            hab = null;
            if (!TIGameState.Valid(ship) || ship.ShipDestroyed() || ship.faction == null ||
                ship.fleet == null || ship.fleet.inCombatOrWaitingForCombat || ship.fleet.inTransfer)
            {
                reason = Text("舰船不存在、正在航行或等待战斗。", "Ship unavailable, in transit, or committed to combat.");
                return false;
            }
            if (!ship.fleet.dockedAtHab || (hab = ship.fleet.ref_hab) == null ||
                !TIGameState.Valid(hab) || hab.faction != ship.faction ||
                !hab.AllowsShipConstruction(ship.faction) ||
                OperationalFacilities(hab) == 0)
            {
                reason = Text("需要停靠本派系正在运行的造船厂。", "Dock at an operational shipyard owned by your faction.");
                return false;
            }
            if (paidHabId != null && hab.ID.ToString() != paidHabId)
            {
                reason = Text("已暂停：请返回本次付款的原造船厂。", "Paused: return to the shipyard where this service was purchased.");
                return false;
            }
            reason = null;
            return true;
        }

        internal static int OperationalFacilities(TIHabState hab)
        {
            if (!TIGameState.Valid(hab)) return 0;
            return hab.CompletedShipyards().Where(x => TIGameState.Valid(x) && x.hab == hab &&
                x.completed && x.active && x.moduleTemplate != null && x.moduleTemplate.allowsShipConstruction)
                .Select(x => x.ID.ToString()).Distinct(StringComparer.Ordinal).Count();
        }

        // A preview of tomorrow's allocation, including the selected unpaid quote.
        // Service workstations run beside native construction; no native queue is
        // consumed, paused or cancelled. Only actual shipbuilding facilities count.
        internal static AircraftServiceCapacity Capacity(TISpaceShipState selected)
        {
            AircraftServiceCapacity result = new AircraftServiceCapacity { Days = -1 };
            string selectedId = selected.ID.ToString();
            AircraftServiceJob selectedJob = CarrierInventory.ServiceJobs().FirstOrDefault(x => x.shipId == selectedId);
            TIHabState hab;
            string reason;
            if (!Yard(selected, selectedJob == null ? null : selectedJob.habId, out hab, out reason)) return result;
            result.Facilities = OperationalFacilities(hab);
            Dictionary<string, double> demand = new Dictionary<string, double>(StringComparer.Ordinal);
            foreach (AircraftServiceJob job in CarrierInventory.ServiceJobs().Where(x => x.habId == hab.ID.ToString()))
            {
                TISpaceShipState ship;
                TIHabState paidHab;
                if (!new GameStateID(Int32.Parse(job.shipId, CultureInfo.InvariantCulture)).TryGetState(out ship) ||
                    ship.faction != selected.faction || !Yard(ship, job.habId, out paidHab, out reason)) continue;
                demand[job.shipId] = ServiceWork.DailyDemand(ServiceWork.Targets(CarrierInventory.Complement(job.shipId), job));
            }
            CarrierComplement complement = CarrierInventory.Complement(selectedId);
            List<StoredAircraft> targets = selectedJob == null
                ? complement.hangars.OrderBy(x => x.slot).SelectMany(x => x.aircraft).Where(x => ServiceWork.WorkHours(x) > 0).ToList()
                : ServiceWork.Targets(complement, selectedJob);
            demand[selectedId] = ServiceWork.DailyDemand(targets);
            result.Carriers = demand.Count(x => x.Value > 0);
            result.DailyHours = ServiceWork.FairShares(demand, result.Facilities * ServiceWork.HoursPerDay)[selectedId];
            result.Days = ServiceWork.EstimateDays(targets, result.DailyHours);
            return result;
        }

        private static void CheckReady(TISpaceShipState ship, TIFactionState requester)
        {
            if (!Main.Active || !CarrierSaveIntegration.IsCampaignReady)
                throw new InvalidOperationException(Text("舰载机库存尚未完成载入。", "Aircraft inventory has not finished loading."));
            if (!TIGameState.Valid(ship) || requester == null || ship.faction != requester ||
                requester.IsAlienFaction)
                throw new InvalidOperationException(Text("只能整备本派系的舰载机。", "You may only service your faction's aircraft."));
        }

        internal static AircraftServiceQuote Quote(TISpaceShipState ship, TIFactionState requester)
        {
            CheckReady(ship, requester);
            TIHabState hab;
            string reason;
            if (!Yard(ship, null, out hab, out reason)) throw new InvalidOperationException(reason);
            string id = ship.ID.ToString();
            if (CarrierInventory.ServiceJobs().Any(x => x.shipId == id))
                throw new InvalidOperationException(Text("此舰已有已付款的整备任务。", "This carrier already has a paid service job."));
            CarrierComplement complement = CarrierInventory.Complement(id);
            if (complement == null || complement.factionId != requester.ID.ToString() ||
                complement.carrierDesignId != ship.template.dataName)
                throw new InvalidOperationException(Text("无法读取此舰的飞机配置，请重新载入存档后重试。", "This carrier's aircraft complement could not be read. Reload your save and try again."));
            ServiceWorkQuote work = ServiceWork.Quote(complement);
            if (!work.HasWork)
                throw new InvalidOperationException(Text("所有飞机均已就绪，母舰补给储备已满。", "All aircraft are ready and carrier supplies are full."));
            TIResourcesCost cost = new TIResourcesCost();
            foreach (KeyValuePair<string, double> resource in work.Resources)
            {
                FactionResource kind;
                float amount = (float)resource.Value;
                if (!Enum.TryParse(resource.Key, false, out kind) || !TIResourcesCost.spaceResources.Contains(kind) ||
                    Single.IsNaN(amount) || Single.IsInfinity(amount) || amount < 0 ||
                    (resource.Value > 0 && amount == 0))
                    throw new InvalidOperationException("Invalid aircraft service resource: " + resource.Key);
                if (amount > 0) cost.AddCost(kind, amount, false);
            }
            cost.SetCompletionTime_Days((float)(work.Hours / ServiceWork.HoursPerDay));
            return new AircraftServiceQuote { ShipId = id, FactionId = requester.ID.ToString(),
                HabId = hab.ID.ToString(), Work = work, NativeCost = cost };
        }

        internal static bool SameQuote(AircraftServiceQuote a, AircraftServiceQuote b)
        {
            return a != null && b != null && a.ShipId == b.ShipId && a.FactionId == b.FactionId &&
                a.HabId == b.HabId && a.Work.Fingerprint == b.Work.Fingerprint;
        }

        internal static void Start(TISpaceShipState ship, TIFactionState requester, AircraftServiceQuote accepted)
        {
            AircraftServiceQuote current = Quote(ship, requester);
            if (!SameQuote(accepted, current))
                throw new InvalidOperationException(Text("整备报价已变化，请重新查看并确认。", "The service quote changed; review and confirm it again."));
            int day = Today();
            CarrierInventory.TransactionWithPayment(delegate(InventoryDocument candidate)
            {
                if (candidate.serviceJobs.Any(x => x.shipId == current.ShipId))
                    throw new InvalidOperationException("A service job already exists.");
                CarrierComplement owner = candidate.carriers.First(x => x.shipId == current.ShipId);
                ServiceWorkQuote rechecked = ServiceWork.Quote(owner);
                if (rechecked.Fingerprint != current.Work.Fingerprint)
                    throw new InvalidOperationException("Aircraft inventory changed before payment.");
                CarrierSupply.RestockPaid(owner);
                if (current.Work.AircraftIds.Count == 0) return;
                AircraftServiceJob job = new AircraftServiceJob {
                    jobId = "service-" + Guid.NewGuid().ToString("N"), shipId = current.ShipId,
                    factionId = current.FactionId, habId = current.HabId, lastProcessedDay = day,
                    aircraftIds = new List<string>(current.Work.AircraftIds)
                };
                // Store the actual native float debit, not a higher precision quote.
                foreach (ResourceValue resource in current.NativeCost.resourceCosts)
                    job.paidResources.Add(resource.resource.ToString(), resource.value);
                candidate.serviceJobs.Add(job);
            }, delegate
            {
                CheckReady(ship, requester);
                TIHabState hab;
                string reason;
                if (!Yard(ship, current.HabId, out hab, out reason)) throw new InvalidOperationException(reason);
                if (!current.NativeCost.CanAfford(requester))
                    throw new InvalidOperationException(Text("空间资源不足；没有扣款。", "Insufficient space resources; no payment was taken."));
                CompensatedPayment.Run(requester.resources,
                    current.NativeCost.resourceCosts.Select(x => x.resource), requester.Transactions, PaymentLabel,
                    delegate { current.NativeCost.PayCost(requester, PaymentLabel); });
            });
            if (current.Work.AircraftIds.Count == 0) CarrierServiceStatus.Completed(new[] { ship });
        }

        internal static void Daily(TIFactionState faction)
        {
            if (!Main.Active || !CarrierSaveIntegration.IsCampaignReady || faction == null) return;
            Stations.StationHangars.Daily(faction);
            int day = Today();
            foreach (IGrouping<string, AircraftServiceJob> group in CarrierInventory.ServiceJobs()
                .Where(x => x.factionId == faction.ID.ToString() && x.lastProcessedDay < day &&
                    !Stations.StationHangars.IsStationJob(x)).GroupBy(x => x.habId))
            {
                try
                {
                    Dictionary<string, TISpaceShipState> eligible = new Dictionary<string, TISpaceShipState>(StringComparer.Ordinal);
                    int facilities = 0;
                    foreach (AircraftServiceJob prior in group)
                    {
                        TISpaceShipState ship;
                        TIHabState hab;
                        string reason;
                        if (new GameStateID(Int32.Parse(prior.shipId, CultureInfo.InvariantCulture)).TryGetState(out ship) &&
                            ship.faction == faction && Yard(ship, prior.habId, out hab, out reason))
                        {
                            eligible.Add(prior.jobId, ship);
                            facilities = OperationalFacilities(hab);
                        }
                    }
                    List<string> completedJobs = new List<string>();
                    List<TISpaceShipState> completedShips = new List<TISpaceShipState>();
                    List<TISpaceShipState> workedShips = new List<TISpaceShipState>();
                    HashSet<string> groupIds = new HashSet<string>(group.Select(x => x.jobId), StringComparer.Ordinal);
                    CarrierInventory.Transaction(delegate(InventoryDocument candidate)
                    {
                        List<AircraftServiceJob> jobs = candidate.serviceJobs.Where(x => groupIds.Contains(x.jobId) && x.lastProcessedDay < day).ToList();
                        Dictionary<string, double> demand = new Dictionary<string, double>(StringComparer.Ordinal);
                        foreach (AircraftServiceJob job in jobs)
                        {
                            CarrierComplement owner = candidate.carriers.First(x => x.shipId == job.shipId);
                            TISpaceShipState ship;
                            bool active = eligible.TryGetValue(job.jobId, out ship);
                            if (active && owner.carrierDesignId != ship.template.dataName)
                                throw new InvalidOperationException("Carrier template changed during service.");
                            demand.Add(job.jobId, active ? ServiceWork.DailyDemand(ServiceWork.Targets(owner, job)) : 0);
                        }
                        Dictionary<string, double> allocation = ServiceWork.FairShares(demand, facilities * ServiceWork.HoursPerDay);
                        foreach (AircraftServiceJob job in jobs)
                        {
                            CarrierComplement owner = candidate.carriers.First(x => x.shipId == job.shipId);
                            double beforeHours = ServiceWork.RemainingHours(owner, job);
                            if (ServiceWork.AdvanceDay(owner, job, day, allocation[job.jobId]))
                            {
                                candidate.serviceJobs.Remove(job);
                                completedJobs.Add(job.jobId);
                                completedShips.Add(eligible[job.jobId]);
                            }
                            Logistics.AviationWorkBudget.Record("yard/" + job.habId, beforeHours - owner.hangars.SelectMany(h => h.aircraft).Where(a => job.aircraftIds.Contains(a.aircraftId)).Sum(a => ServiceWork.WorkHours(a)));
                            if (allocation[job.jobId] > 0) workedShips.Add(eligible[job.jobId]);
                        }
                    });
                    foreach (TISpaceShipState ship in workedShips)
                    {
                        try { CarrierEconomics.RefreshShip(ship); }
                        catch (Exception error) { Main.Log("[Aircraft service] Ship refresh failed: " + error); }
                    }
                    CarrierServiceStatus.Completed(completedShips);
                    foreach (string completed in completedJobs) Main.Log("[Aircraft service] Completed paid job " + completed);
                }
                catch (Exception error)
                {
                    // Keep the paid job and remaining debt intact; never recreate,
                    // refund, or grant aircraft as an error recovery shortcut.
                    Main.Log("[Aircraft service] Station " + group.Key + " jobs are paused: " + error);
                }
            }
        }
    }

    [HarmonyPatch(typeof(TIFactionState), "ShipConstructionQueueDailyUpdate")]
    internal static class AircraftServiceDailyPatch
    {
        private static void Postfix(TIFactionState __instance)
        {
            try { CarrierService.Daily(__instance); Logistics.AircraftRefitService.Daily(__instance); }
            catch (Exception error) { Main.Log("[Aircraft service] Daily update failed: " + error); }
        }
    }
}
