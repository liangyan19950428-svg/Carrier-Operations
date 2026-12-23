using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using CarrierOperations.Core;
using CarrierOperations.Runtime.Inventory;

namespace CarrierOperations.Runtime.Maintenance
{
    internal sealed class ServiceWorkQuote
    {
        internal readonly List<string> AircraftIds = new List<string>();
        internal readonly Dictionary<string, double> Resources =
            new Dictionary<string, double>(StringComparer.Ordinal);
        internal double Hours;
        internal string Fingerprint;
        internal int ReserveSorties;
        internal readonly Dictionary<string, double> ReserveResources = new Dictionary<string, double>(StringComparer.Ordinal);
        internal bool HasWork { get { return AircraftIds.Count > 0 || ReserveSorties > 0 || ReserveResources.Count > 0; } }
    }

    // Pure ledger operations. Call only on the detached transaction candidate.
    internal static class ServiceWork
    {
        internal const double HoursPerDay = 24.0;

        internal static ServiceWorkQuote Quote(CarrierComplement carrier)
        {
            if (carrier == null) throw new ArgumentNullException("carrier");
            ServiceWorkQuote result = new ServiceWorkQuote();
            StringBuilder fingerprint = new StringBuilder();
            Part(fingerprint, carrier.shipId);
            Part(fingerprint, carrier.factionId);
            Part(fingerprint, carrier.carrierDesignId);
            Part(fingerprint, carrier.resupplyCapacity.ToString(CultureInfo.InvariantCulture));
            Part(fingerprint, carrier.resupplyRemaining.ToString(CultureInfo.InvariantCulture));
            result.ReserveSorties = carrier.resupplyCapacity - carrier.resupplyRemaining;
            CarrierSupply.AddResources(result.ReserveResources, carrier.resupplyDebtResources);
            CarrierSupply.AddResources(result.Resources, carrier.resupplyDebtResources);
            foreach (StoredAircraft aircraft in carrier.hangars.OrderBy(x => x.slot).SelectMany(x => x.aircraft))
            {
                if (aircraft.pending != null || aircraft.refitHours > 0) continue;
                CheckAircraft(aircraft);
                if (WorkHours(aircraft) == 0) continue;
                result.AircraftIds.Add(aircraft.aircraftId);
                result.Hours += WorkHours(aircraft);
                Part(fingerprint, aircraft.aircraftId);
                Part(fingerprint, aircraft.installed.designId);
                Part(fingerprint, aircraft.installed.revision.ToString(CultureInfo.InvariantCulture));
                Part(fingerprint, aircraft.installed.payload);
                Part(fingerprint, aircraft.repairHours.ToString("R", CultureInfo.InvariantCulture));
                Part(fingerprint, aircraft.damage.ToString("R", CultureInfo.InvariantCulture));
                Part(fingerprint, aircraft.propellantFraction.ToString("R", CultureInfo.InvariantCulture));
                Part(fingerprint, aircraft.ammunitionFraction.ToString("R", CultureInfo.InvariantCulture));
                Part(fingerprint, aircraft.supplyHours.ToString("R", CultureInfo.InvariantCulture));
                Part(fingerprint, aircraft.requiresRebuild ? "rebuild" : "repair");
                foreach (KeyValuePair<string, double> resource in aircraft.installed.resources.OrderBy(x => x.Key, StringComparer.Ordinal))
                {
                    if (Double.IsNaN(resource.Value) || Double.IsInfinity(resource.Value) || resource.Value < 0)
                        throw new InvalidOperationException("Invalid frozen aircraft resource.");
                    double previous;
                    result.Resources.TryGetValue(resource.Key, out previous);
                    result.Resources[resource.Key] = previous + resource.Value * aircraft.damage;
                }
                CarrierSupply.AddResources(result.Resources, aircraft.supplyResources);
            }
            foreach (KeyValuePair<string, double> resource in result.Resources.OrderBy(x => x.Key, StringComparer.Ordinal))
            {
                if (Double.IsNaN(resource.Value) || Double.IsInfinity(resource.Value))
                    throw new InvalidOperationException("Invalid aircraft service price.");
                Part(fingerprint, resource.Key);
                Part(fingerprint, resource.Value.ToString("R", CultureInfo.InvariantCulture));
            }
            result.Fingerprint = fingerprint.ToString();
            return result;
        }

        private static void Part(StringBuilder target, string value)
        {
            value = value ?? "";
            target.Append(value.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(value);
        }

        private static void CheckAircraft(StoredAircraft aircraft)
        {
            if (aircraft == null || aircraft.installed == null)
                throw new InvalidOperationException("Missing aircraft design.");
            if (!String.IsNullOrEmpty(aircraft.deployedBattleId))
                throw new InvalidOperationException("Aircraft is still deployed.");
            if (aircraft.pending != null || aircraft.refitHours != 0)
                throw new InvalidOperationException("Aircraft refits are not supported by this service queue.");
            AircraftState.Restore(aircraft.aircraftId, aircraft.installed.Snapshot(), null,
                aircraft.damage, aircraft.repairHours, 0, false);
            if (aircraft.requiresRebuild && aircraft.repairHours <= 0)
                throw new InvalidOperationException("Destroyed aircraft has no rebuilding work.");
        }

        internal static List<StoredAircraft> Targets(CarrierComplement carrier, AircraftServiceJob job)
        {
            if (carrier == null || job == null || job.shipId != carrier.shipId || job.factionId != carrier.factionId)
                throw new InvalidOperationException("Service job ownership mismatch.");
            Dictionary<string, StoredAircraft> aircraft = carrier.hangars.SelectMany(x => x.aircraft)
                .ToDictionary(x => x.aircraftId, StringComparer.Ordinal);
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            List<StoredAircraft> targets = new List<StoredAircraft>();
            foreach (string id in job.aircraftIds)
            {
                StoredAircraft item;
                if (!seen.Add(id) || !aircraft.TryGetValue(id, out item))
                    throw new InvalidOperationException("Missing or duplicate aircraft service target.");
                CheckAircraft(item);
                targets.Add(item);
            }
            if (targets.Count == 0) throw new InvalidOperationException("Empty service job.");
            return targets;
        }

        internal static double RemainingHours(CarrierComplement carrier, AircraftServiceJob job)
        {
            return Targets(carrier, job).Sum(x => WorkHours(x));
        }

        internal static double WorkHours(StoredAircraft aircraft) { return aircraft.repairHours + aircraft.supplyHours; }

        // One facility supplies 24 work-hours/day, and an individual aircraft can
        // use at most one facility at a time. A station's budget is never repeated
        // for every carrier. Max-min fair shares release unused small-job capacity.
        internal static Dictionary<string, double> FairShares(IDictionary<string, double> demand, double capacity)
        {
            if (Double.IsNaN(capacity) || Double.IsInfinity(capacity) || capacity < 0)
                throw new ArgumentOutOfRangeException("capacity");
            Dictionary<string, double> result = demand.ToDictionary(x => x.Key, x => 0.0, StringComparer.Ordinal);
            foreach (double amount in demand.Values)
                if (Double.IsNaN(amount) || Double.IsInfinity(amount) || amount < 0)
                    throw new ArgumentException("Invalid service demand.");
            List<string> pending = demand.Keys.OrderBy(x => demand[x]).ThenBy(x => x, StringComparer.Ordinal).ToList();
            for (int index = 0; index < pending.Count; index++)
            {
                string id = pending[index];
                double allocated = Math.Min(demand[id], capacity / (pending.Count - index));
                result[id] = allocated;
                capacity -= allocated;
            }
            return result;
        }

        internal static double DailyDemand(IEnumerable<StoredAircraft> aircraft)
        {
            return aircraft.Sum(x => Math.Min(HoursPerDay, WorkHours(x)));
        }

        // Detached forecast only: recompute station shares as other jobs finish.
        // firstDay is 0 for an unpaid daily tick today, 1 for newly paid/already
        // processed jobs. No calendar or ledger state is changed by this function.
        internal static Dictionary<string, int> ForecastDays(IDictionary<string, List<double>> work,
            IDictionary<string, int> firstDay, double stationHours)
        {
            Dictionary<string, List<double>> left = work.ToDictionary(x => x.Key,
                x => new List<double>(x.Value), StringComparer.Ordinal);
            Dictionary<string, int> done = new Dictionary<string, int>(StringComparer.Ordinal);
            if (stationHours <= 0 || Double.IsNaN(stationHours) || Double.IsInfinity(stationHours)) return done;
            foreach (KeyValuePair<string, List<double>> job in left)
            {
                if (!firstDay.ContainsKey(job.Key) || firstDay[job.Key] < 0 || firstDay[job.Key] > 1 ||
                    job.Value.Any(x => x < 0 || Double.IsNaN(x) || Double.IsInfinity(x)))
                    throw new ArgumentException("Invalid service forecast input.");
            }
            for (int day = 0; left.Count > 0 && day <= 36500; day++)
            {
                Dictionary<string, double> demand = left.Where(x => firstDay[x.Key] <= day)
                    .ToDictionary(x => x.Key, x => x.Value.Sum(h => Math.Min(HoursPerDay, h)), StringComparer.Ordinal);
                Dictionary<string, double> shares = FairShares(demand, stationHours);
                foreach (string id in demand.Keys)
                {
                    double available = shares[id];
                    List<double> aircraft = left[id];
                    for (int i = 0; i < aircraft.Count && available > 0; i++)
                    {
                        double used = Math.Min(available, Math.Min(HoursPerDay, aircraft[i]));
                        aircraft[i] -= used;
                        available -= used;
                    }
                    if (aircraft.All(x => x == 0)) { done[id] = day; left.Remove(id); }
                }
            }
            return done;
        }

        internal static int EstimateDays(IEnumerable<StoredAircraft> aircraft, double dailyBudget, double perAircraftHours = HoursPerDay)
        {
            if (dailyBudget <= 0 || perAircraftHours <= 0 || Double.IsNaN(perAircraftHours) || Double.IsInfinity(perAircraftHours)) return -1;
            List<double> remaining = aircraft.Select(WorkHours).Where(x => x > 0).ToList();
            int days = 0;
            while (remaining.Any(x => x > 0))
            {
                if (++days > 100000) return -1;
                double available = dailyBudget;
                for (int i = 0; i < remaining.Count && available > 0; i++)
                {
                    double used = Math.Min(available, Math.Min(perAircraftHours, remaining[i]));
                    remaining[i] -= used;
                    available -= used;
                }
            }
            return days;
        }

        internal static bool AdvanceDay(CarrierComplement carrier, AircraftServiceJob job, int day, bool atPaidYard)
        {
            return AdvanceDay(carrier, job, day, atPaidYard ? HoursPerDay : 0);
        }

        internal static bool AdvanceDay(CarrierComplement carrier, AircraftServiceJob job, int day, double allocatedHours,
            double perAircraftHours = HoursPerDay)
        {
            if (day <= 0) throw new ArgumentOutOfRangeException("day");
            if (Double.IsNaN(allocatedHours) || Double.IsInfinity(allocatedHours) || allocatedHours < 0)
                throw new ArgumentOutOfRangeException("allocatedHours");
            if (perAircraftHours <= 0 || Double.IsNaN(perAircraftHours) || Double.IsInfinity(perAircraftHours))
                throw new ArgumentOutOfRangeException("perAircraftHours");
            List<StoredAircraft> targets = Targets(carrier, job);
            if (day <= job.lastProcessedDay) return false;
            // A paused day never accumulates work to be spent on returning to port.
            job.lastProcessedDay = day;
            if (allocatedHours == 0) return false;
            double remaining = allocatedHours;
            foreach (StoredAircraft aircraft in targets)
            {
                AircraftState state = AircraftState.Restore(aircraft.aircraftId, aircraft.installed.Snapshot(),
                    null, aircraft.damage, aircraft.repairHours, 0, false);
                double allowance = Math.Min(perAircraftHours, remaining);
                double unused = state.AdvanceWork(allowance);
                double supplyWork = Math.Min(unused, aircraft.supplyHours);
                remaining -= allowance - unused + supplyWork;
                aircraft.supplyHours -= supplyWork;
                aircraft.repairHours = state.RepairHoursRemaining;
                aircraft.damage = state.DamageFraction;
                if (aircraft.repairHours == 0)
                {
                    aircraft.requiresRebuild = false;
                    if (aircraft.supplyHours == 0) CarrierSupply.RefillAircraft(aircraft);
                }
                if (remaining == 0) break;
            }
            bool finished = targets.All(x => WorkHours(x) == 0 && x.damage == 0 && !x.requiresRebuild);
            // An airport may launch delivered aircraft while other airframes are
            // still being built. A completed airframe must first leave the paid
            // job, whose validation deliberately forbids deployed targets.
            if (!String.IsNullOrEmpty(carrier.stationModuleId))
                job.aircraftIds.RemoveAll(id => targets.Any(a => a.aircraftId == id && a.Ready));
            return finished;
        }

        internal static int EstimateNextDelivery(IEnumerable<StoredAircraft> aircraft, double dailyBudget, double perAircraftHours)
        {
            if (dailyBudget <= 0 || perAircraftHours <= 0 || Double.IsNaN(perAircraftHours) || Double.IsInfinity(perAircraftHours)) return -1;
            List<double> remaining = aircraft.Select(WorkHours).Where(x => x > 0).ToList();
            if (remaining.Count == 0) return 0;
            for (int day = 1; day <= 100000; day++)
            {
                double available = dailyBudget;
                for (int i = 0; i < remaining.Count && available > 0; i++)
                {
                    double used = Math.Min(available, Math.Min(perAircraftHours, remaining[i]));
                    remaining[i] -= used; available -= used;
                    if (remaining[i] == 0) return day;
                }
            }
            return -1;
        }
    }

    // Native PayCost is not atomic. Preserve exactly the touched balances and the
    // one transaction-history label; do not refund all costs after a partial debit.
    internal static class CompensatedPayment
    {
        internal static void Run<TKey, TRecord>(IDictionary<TKey, float> balances,
            IEnumerable<TKey> chargedKeys, IDictionary<string, List<TRecord>> history,
            string label, Action charge)
        {
            Dictionary<TKey, float> prior = new Dictionary<TKey, float>();
            HashSet<TKey> missing = new HashSet<TKey>();
            foreach (TKey key in chargedKeys.Distinct())
            {
                float value;
                if (balances.TryGetValue(key, out value)) prior.Add(key, value);
                else missing.Add(key);
            }
            List<TRecord> old;
            bool hadHistory = history.TryGetValue(label, out old);
            List<TRecord> oldCopy = hadHistory ? new List<TRecord>(old) : null;
            try { charge(); }
            catch
            {
                foreach (KeyValuePair<TKey, float> item in prior) balances[item.Key] = item.Value;
                foreach (TKey key in missing) balances.Remove(key);
                if (hadHistory) history[label] = oldCopy;
                else history.Remove(label);
                throw;
            }
        }
    }
}
