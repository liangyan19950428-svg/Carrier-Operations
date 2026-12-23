using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace CarrierOperations.Core
{
    internal static class Guard
    {
        internal static string Id(string value, string name)
        {
            if (String.IsNullOrWhiteSpace(value)) throw new ArgumentException("An identifier is required.", name);
            return value;
        }
        internal static double Nonnegative(double value, string name)
        {
            if (Double.IsNaN(value) || Double.IsInfinity(value) || value < 0)
                throw new ArgumentOutOfRangeException(name);
            return value;
        }
        internal static double Fraction(double value, string name)
        {
            Nonnegative(value, name);
            if (value > 1) throw new ArgumentOutOfRangeException(name);
            return value;
        }
        internal static int Tier(int tier)
        {
            if (tier < 1 || tier > 4) throw new ArgumentOutOfRangeException("tier");
            return tier;
        }
    }

    /// <summary>A versioned, immutable copy. SerializedDesign is the adapter's complete design payload.</summary>
    public sealed class DesignSnapshot
    {
        public string DesignId { get; private set; }
        public int Revision { get; private set; }
        public int Tier { get; private set; }
        public string TemplateName { get; private set; }
        public double ConstructionHours { get; private set; }
        public string SerializedDesign { get; private set; }

        public DesignSnapshot(string designId, int revision, int tier, string templateName,
            double constructionHours, string serializedDesign)
        {
            DesignId = Guard.Id(designId, "designId");
            if (revision < 1) throw new ArgumentOutOfRangeException("revision");
            Revision = revision;
            Tier = Guard.Tier(tier);
            TemplateName = Guard.Id(templateName, "templateName");
            ConstructionHours = Guard.Nonnegative(constructionHours, "constructionHours");
            if (constructionHours == 0) throw new ArgumentOutOfRangeException("constructionHours");
            SerializedDesign = serializedDesign ?? "";
        }
    }

    public sealed class AircraftState
    {
        public string AircraftId { get; private set; }
        public DesignSnapshot InstalledDesign { get; private set; }
        public DesignSnapshot PendingDesign { get; private set; }
        public double DamageFraction { get; private set; }
        public double RepairHoursRemaining { get; private set; }
        public double RefitHoursRemaining { get; private set; }
        public bool IsDeployed { get; private set; }
        public bool IsReady
        {
            get { return !IsDeployed && DamageFraction == 0 && RepairHoursRemaining == 0 && RefitHoursRemaining == 0; }
        }
        public double TotalWorkHoursRemaining { get { return RepairHoursRemaining + RefitHoursRemaining; } }
        /// <summary>UI-only normalized damage. Never reconstruct the work debt from this clamped value.</summary>
        public double DisplayModuleDamage
        {
            get { return Math.Min(1, TotalWorkHoursRemaining / InstalledDesign.ConstructionHours); }
        }

        public AircraftState(string aircraftId, DesignSnapshot design)
        {
            AircraftId = Guard.Id(aircraftId, "aircraftId");
            if (design == null) throw new ArgumentNullException("design");
            InstalledDesign = design;
        }

        public static AircraftState Restore(string aircraftId, DesignSnapshot installed, DesignSnapshot pending,
            double damageFraction, double repairHours, double refitHours, bool deployed)
        {
            AircraftState result = new AircraftState(aircraftId, installed);
            result.DamageFraction = Guard.Fraction(damageFraction, "damageFraction");
            result.RepairHoursRemaining = Guard.Nonnegative(repairHours, "repairHours");
            result.RefitHoursRemaining = Guard.Nonnegative(refitHours, "refitHours");
            if (Math.Abs(repairHours - damageFraction * installed.ConstructionHours) > 0.000001)
                throw new ArgumentException("Repair debt must match the remaining physical damage.");
            if ((pending == null) != (refitHours == 0))
                throw new ArgumentException("A pending design and its refit debt must be restored together.");
            if (pending != null && pending.Tier != installed.Tier)
                throw new ArgumentException("Refits must remain within the same aircraft tier.");
            if (deployed && (repairHours > 0 || refitHours > 0))
                throw new ArgumentException("Only a ready aircraft may have been deployed.");
            result.PendingDesign = pending;
            result.IsDeployed = deployed;
            return result;
        }

        /// <summary>The current design remains installed until all repair and refit work has been paid.</summary>
        public void QueueRefit(DesignSnapshot newDesign, double additionalWorkHours)
        {
            if (newDesign == null) throw new ArgumentNullException("newDesign");
            Guard.Nonnegative(additionalWorkHours, "additionalWorkHours");
            if (additionalWorkHours == 0) throw new ArgumentOutOfRangeException("additionalWorkHours");
            if (IsDeployed) throw new InvalidOperationException("Cannot refit an aircraft in an active flight.");
            if (newDesign.Tier != InstalledDesign.Tier) throw new InvalidOperationException("Incompatible tier.");
            DesignSnapshot last = PendingDesign ?? InstalledDesign;
            if (newDesign.DesignId == last.DesignId && newDesign.Revision <= last.Revision)
                throw new InvalidOperationException("A design update must advance its revision.");
            double debt = RefitHoursRemaining + additionalWorkHours;
            Guard.Nonnegative(debt, "accumulatedRefitHours");
            PendingDesign = newDesign;
            RefitHoursRemaining = debt;
        }

        /// <summary>Returns unused work hours. The caller must also charge materials before supplying work.</summary>
        public double AdvanceWork(double hours)
        {
            Guard.Nonnegative(hours, "hours");
            if (IsDeployed) throw new InvalidOperationException("Cannot perform work on a deployed aircraft.");
            double repair = Math.Min(hours, RepairHoursRemaining);
            RepairHoursRemaining -= repair;
            DamageFraction = RepairHoursRemaining / InstalledDesign.ConstructionHours;
            hours -= repair;
            double refit = Math.Min(hours, RefitHoursRemaining);
            RefitHoursRemaining -= refit;
            hours -= refit;
            if (RefitHoursRemaining == 0 && PendingDesign != null)
            {
                InstalledDesign = PendingDesign;
                PendingDesign = null;
            }
            return hours;
        }

        internal void Deploy()
        {
            if (!IsReady) throw new InvalidOperationException("Aircraft is not ready.");
            IsDeployed = true;
        }
        internal void ReturnFromFlight(double damageFraction)
        {
            if (!IsDeployed) throw new InvalidOperationException("Aircraft is not in flight.");
            DamageFraction = Guard.Fraction(damageFraction, "damageFraction");
            RepairHoursRemaining = InstalledDesign.ConstructionHours * DamageFraction;
            IsDeployed = false;
        }
    }

    public sealed class HangarState
    {
        public const int Capacity = 4;
        private readonly List<AircraftState> aircraft = new List<AircraftState>();
        public string HangarId { get; private set; }
        public int Tier { get; private set; }
        public bool IsOperational { get; set; }
        public ReadOnlyCollection<AircraftState> Aircraft { get { return aircraft.AsReadOnly(); } }
        public int EmptySlots { get { return Capacity - aircraft.Count; } }
        public int ReadyCount
        {
            get { int count = 0; foreach (AircraftState item in aircraft) if (item.IsReady) count++; return count; }
        }
        public double WorkHoursRemaining
        {
            get { double hours = 0; foreach (AircraftState item in aircraft) hours += item.TotalWorkHoursRemaining; return hours; }
        }
        public HangarState(string hangarId, int tier)
        {
            HangarId = Guard.Id(hangarId, "hangarId");
            Tier = Guard.Tier(tier);
            IsOperational = true;
        }
        public bool CanAccept(AircraftState item)
        {
            return item != null && IsOperational && item.InstalledDesign.Tier == Tier && EmptySlots > 0;
        }
        public void AddAircraft(AircraftState item)
        {
            if (!CanAccept(item)) throw new InvalidOperationException("No operational compatible empty slot.");
            foreach (AircraftState existing in aircraft)
                if (existing.AircraftId == item.AircraftId) throw new InvalidOperationException("Duplicate aircraft.");
            aircraft.Add(item);
        }
        internal void RemoveAircraft(AircraftState item)
        {
            if (!aircraft.Remove(item)) throw new InvalidOperationException("Aircraft is not in this hangar.");
        }
    }

    public sealed class CarrierState
    {
        private readonly List<HangarState> hangars = new List<HangarState>();
        public string CarrierId { get; private set; }
        public string FactionId { get; private set; }
        public string BattleId { get; private set; }
        public bool IsAlive { get; set; }
        public ReadOnlyCollection<HangarState> Hangars { get { return hangars.AsReadOnly(); } }
        public CarrierState(string carrierId, string factionId, string battleId)
        {
            CarrierId = Guard.Id(carrierId, "carrierId");
            FactionId = Guard.Id(factionId, "factionId");
            BattleId = Guard.Id(battleId, "battleId");
            IsAlive = true;
        }
        public void AddHangar(HangarState hangar)
        {
            if (hangar == null) throw new ArgumentNullException("hangar");
            foreach (HangarState existing in hangars)
                if (existing.HangarId == hangar.HangarId) throw new InvalidOperationException("Duplicate hangar.");
            hangars.Add(hangar);
        }
    }
}
