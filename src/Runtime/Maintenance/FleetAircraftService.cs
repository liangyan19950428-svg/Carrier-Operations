using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using CarrierOperations.Runtime.Inventory;
using CarrierOperations.Runtime.Persistence;
using PavonisInteractive.TerraInvicta;

namespace CarrierOperations.Runtime.Maintenance
{
    internal sealed class FleetServiceQuote
    {
        internal string FleetId;
        internal string Members;
        internal string PaidJobs;
        internal int CarrierCount, ReadyCount, PaidCount;
        internal readonly List<AircraftServiceQuote> Quotes = new List<AircraftServiceQuote>();
        internal TIResourcesCost Cost = new TIResourcesCost();
        internal TIResourcesCost ReserveCost = new TIResourcesCost();
        internal int AircraftCount { get { return Quotes.Sum(x => x.Work.AircraftIds.Count); } }
        internal double Hours { get { return Quotes.Sum(x => x.Work.Hours); } }
        internal int ReserveSorties { get { return Quotes.Sum(x => x.Work.ReserveSorties); } }
    }

    internal static class FleetAircraftService
    {
        internal static List<TISpaceShipState> Carriers(TISpaceFleetState fleet)
        {
            if (!TIGameState.Valid(fleet)) return new List<TISpaceShipState>();
            return fleet.ships.Where(x => TIGameState.Valid(x) && !x.ShipDestroyed() &&
                CarrierInventory.Complement(x.ID.ToString()) != null)
                .OrderBy(x => x.ID.ToString(), StringComparer.Ordinal).ToList();
        }

        private static void Check(TISpaceFleetState fleet, TIFactionState requester)
        {
            if (!Main.Active || !CarrierSaveIntegration.IsCampaignReady || !TIGameState.Valid(fleet) ||
                requester == null || fleet.faction != requester || requester.IsAlienFaction)
                throw new InvalidOperationException(CarrierService.Text("只能整备本派系的舰队。", "Only your own fleet can be serviced."));
        }

        internal static FleetServiceQuote Quote(TISpaceFleetState fleet, TIFactionState requester)
        {
            Check(fleet, requester);
            List<TISpaceShipState> carriers = Carriers(fleet);
            FleetServiceQuote result = new FleetServiceQuote {
                FleetId = fleet.ID.ToString(), CarrierCount = carriers.Count,
                Members = String.Join(",", carriers.Select(x => x.ID.ToString()).ToArray())
            };
            List<AircraftServiceJob> jobs = CarrierInventory.ServiceJobs();
            List<string> paid = new List<string>();
            foreach (TISpaceShipState ship in carriers)
            {
                string id = ship.ID.ToString();
                AircraftServiceJob job = jobs.FirstOrDefault(x => x.shipId == id);
                if (job != null) { result.PaidCount++; paid.Add(job.jobId); continue; }
                ServiceWorkQuote work = ServiceWork.Quote(CarrierInventory.Complement(id));
                if (!work.HasWork) { result.ReadyCount++; continue; }
                // All new work must be eligible: never silently leave an unpaid carrier out.
                result.Quotes.Add(CarrierService.Quote(ship, requester));
            }
            result.PaidJobs = String.Join(",", paid.OrderBy(x => x, StringComparer.Ordinal).ToArray());
            foreach (IGrouping<FactionResource, ResourceValue> resources in result.Quotes
                .SelectMany(x => x.NativeCost.resourceCosts).GroupBy(x => x.resource))
            {
                float amount = resources.Sum(x => x.value);
                if (Single.IsNaN(amount) || Single.IsInfinity(amount) || amount < 0)
                    throw new InvalidOperationException("Invalid total aircraft service price.");
                if (amount > 0) result.Cost.AddCost(resources.Key, amount, false);
            }
            foreach (IGrouping<string, KeyValuePair<string, double>> resources in result.Quotes
                .SelectMany(x => x.Work.ReserveResources).GroupBy(x => x.Key))
            {
                FactionResource resource;
                if (!Enum.TryParse(resources.Key, out resource)) throw new InvalidOperationException("Invalid reserve resource.");
                result.ReserveCost.AddCost(resource, (float)resources.Sum(x => x.Value), false);
            }
            return result;
        }

        internal static bool SameQuote(FleetServiceQuote a, FleetServiceQuote b)
        {
            return a != null && b != null && a.FleetId == b.FleetId && a.Members == b.Members &&
                a.PaidJobs == b.PaidJobs && a.Quotes.Count == b.Quotes.Count &&
                a.Quotes.Zip(b.Quotes, CarrierService.SameQuote).All(x => x);
        }

        internal static void Start(TISpaceFleetState fleet, TIFactionState requester, FleetServiceQuote accepted)
        {
            FleetServiceQuote current = Quote(fleet, requester);
            if (!SameQuote(accepted, current) || current.Quotes.Count == 0)
                throw new InvalidOperationException(CarrierService.Text("整备报价已变化，请重新确认。", "The service quote changed; confirm the new quote."));
            int day = CarrierService.Today();
            CarrierInventory.TransactionWithPayment(delegate(InventoryDocument candidate)
            {
                foreach (AircraftServiceQuote quote in current.Quotes)
                {
                    if (candidate.serviceJobs.Any(x => x.shipId == quote.ShipId))
                        throw new InvalidOperationException("Duplicate paid aircraft service job.");
                    CarrierComplement carrier = candidate.carriers.First(x => x.shipId == quote.ShipId);
                    if (ServiceWork.Quote(carrier).Fingerprint != quote.Work.Fingerprint)
                        throw new InvalidOperationException("Aircraft service inventory changed.");
                    CarrierSupply.RestockPaid(carrier);
                    if (quote.Work.AircraftIds.Count == 0) continue;
                    AircraftServiceJob job = new AircraftServiceJob {
                        jobId = "service-" + Guid.NewGuid().ToString("N"), shipId = quote.ShipId,
                        factionId = quote.FactionId, habId = quote.HabId, lastProcessedDay = day,
                        aircraftIds = new List<string>(quote.Work.AircraftIds)
                    };
                    foreach (ResourceValue resource in quote.NativeCost.resourceCosts)
                        job.paidResources.Add(resource.resource.ToString(), resource.value);
                    candidate.serviceJobs.Add(job);
                }
            }, delegate
            {
                Check(fleet, requester);
                // Inventory is still the committed pre-payment document here.
                if (!SameQuote(current, Quote(fleet, requester)))
                    throw new InvalidOperationException("Fleet or aircraft changed before payment.");
                if (!current.Cost.CanAfford(requester))
                    throw new InvalidOperationException(CarrierService.Text("空间资源不足；没有扣款。", "Insufficient space resources; nothing was charged."));
                const string label = "CarrierOperations.AircraftService";
                CompensatedPayment.Run(requester.resources, current.Cost.resourceCosts.Select(x => x.resource),
                    requester.Transactions, label, delegate { current.Cost.PayCost(requester, label); });
            });
            CarrierServiceStatus.Completed(Carriers(fleet).Where(x => current.Quotes.Any(q =>
                q.ShipId == x.ID.ToString() && q.Work.AircraftIds.Count == 0)));
        }
    }
}
