using System.Collections.Generic;
using PavonisInteractive.TerraInvicta;

namespace CarrierOperations.Runtime.Deployment
{
    // The inventory owner implements this boundary. Reading offers must never create inventory.
    // Reserve and Complete must be atomic and idempotent by combat ID / reservation Token.
    // A failed Reserve must leave inventory unchanged. Complete(cancelled:true) restores
    // precisely the reservation, with no combat wear and no additional purchase.
    public interface ICarrierDeploymentBackend
    {
        IList<CarrierDeploymentOffer> GetOffers(TISpaceCombatState combat, TIFactionState faction);
        bool TryReserve(TISpaceCombatState combat, IList<CarrierLaunchSelection> selections,
            out CarrierDeploymentReservation reservation, out string reason);
        bool TryMarkLaunched(CarrierDeploymentReservation reservation, CarrierLaunchBatch batch,
            int aircraftIndex, out string reason);
        bool TryUnmarkLaunched(CarrierDeploymentReservation reservation, CarrierLaunchBatch batch,
            int aircraftIndex, out string reason);
        void Complete(CarrierDeploymentReservation reservation,
            IList<CarrierAircraftOutcome> outcomes, bool cancelled);
    }

    // A launch platform can be a real carrier or a real orbital module. A station
    // is never represented as a fabricated strategic ship or nation.
    public class CarrierPlatformRef
    {
        public TISpaceShipState Carrier;
        public TIHabModuleState StationModule;
        public TIFactionState OwnerFaction;
        public string HostId { get { return Carrier != null ? Carrier.ID.ToString() :
            StationModule != null ? StationModule.ID.ToString() : null; } }
        public TIFactionState Faction { get { return OwnerFaction ??
            (Carrier != null ? Carrier.faction : StationModule == null ? null : StationModule.ref_faction); } }
        public string DisplayName { get { return Carrier != null ? Carrier.displayName : StationModule == null ? "" :
            (StationModule.ref_hab == null ? UI.AviationText.T("空间站") : StationModule.ref_hab.displayName) + " / " + StationModule.displayName; } }
        public bool Valid { get { return (Carrier != null) != (StationModule != null) && Faction != null &&
            (Carrier != null ? TIGameState.Valid(Carrier) : TIGameState.Valid(StationModule)); } }
        public bool PlatformDestroyed { get { return !Valid || (Carrier != null ? Carrier.ShipDestroyed() :
            StationModule.destroyed || StationModule.empty || StationModule.ref_hab == null || StationModule.ref_faction != Faction); } }
        public bool SameHost(CarrierPlatformRef other) { return other != null &&
            Carrier == other.Carrier && StationModule == other.StationModule; }
    }

    public sealed class CarrierDeploymentOffer : CarrierPlatformRef
    {
        public int HangarSlot;
        public int Tier;
        public int AvailableCount;
        public string DesignDisplayName;
    }

    public sealed class CarrierLaunchSelection : CarrierPlatformRef
    {
        public int HangarSlot;
        public int Count;
    }

    public sealed class CarrierDeploymentReservation
    {
        public string Token;
        public TISpaceCombatState Combat;
        public IList<CarrierLaunchBatch> Batches;
        // Snapshot real participants before native postcombat splits/merges fleets.
        public IList<TISpaceShipState> Participants;
        public IList<TIHabModuleState> StationParticipants;
    }

    public sealed class CarrierLaunchBatch : CarrierPlatformRef
    {
        public int HangarSlot;
        public int Count;
        // Frozen, paid-for design from inventory, never the player's newly edited standard.
        // Runtime clones it to a unique combat-only template and never removes this source.
        public TISpaceShipTemplate Design;
    }

    public sealed class CarrierAircraftOutcome : CarrierPlatformRef
    {
        public int HangarSlot;
        public int AircraftIndex;
        public string TemporaryShipId;
        // A reservation is not a flight. Pending aircraft never acquire flight wear.
        public bool WasLaunched = true;
        public bool Destroyed;
        public bool BadlyDamaged;
        public bool Disengaged;
        public bool CarrierDestroyed;
        public bool CarrierDisengaged;
        // Worst fractional functional-system damage, [0,1]. Not an invented hull HP stat.
        public float SystemDamageFraction;
        public float ExpendedAmmoFraction;
        public float ExpendedPropellantFraction;
        public Dictionary<string, int> ExpendedRounds = new Dictionary<string, int>();
    }
}
