using System;
using System.IO;

namespace CarrierOperations.Runtime.Persistence
{
    /// <summary>Single game-thread lifecycle. Failed reads never call reset or import(null).</summary>
    public sealed class InventoryPersistenceSession
    {
        private readonly Func<string> export;
        private readonly Action<string> import;
        private readonly Action reset;
        private readonly Action reconcile;
        private bool captured;
        private bool pendingPresent;
        private string pendingJson;
        private string pendingError;
        private bool currentHasExtension;

        public bool IsInventoryLoaded { get; private set; }
        public bool IsCampaignReady { get; private set; }
        public string Failure { get; private set; }

        public InventoryPersistenceSession(Func<string> exporter, Action<string> importer,
            Action resetter, Action reconciler)
        {
            if (exporter == null || importer == null || resetter == null)
                throw new ArgumentNullException("Inventory persistence callbacks are required.");
            export = exporter;
            import = importer;
            reset = resetter;
            reconcile = reconciler;
        }

        public void BeginTransition()
        {
            IsInventoryLoaded = false;
            IsCampaignReady = false;
            Failure = null;
            captured = false;
            pendingPresent = false;
            pendingJson = null;
            pendingError = null;
        }

        public void Capture(string nativeJson)
        {
            if (captured) { pendingError = "Multiple save roots were read during one load."; return; }
            captured = true;
            try { pendingJson = InventoryEnvelope.ReadFromNativeSave(nativeJson, out pendingPresent); }
            catch (Exception error) { pendingError = error.Message; }
        }

        public void CompleteLoad(bool nativeSucceeded, bool enabled)
        {
            IsCampaignReady = false;
            if (!nativeSucceeded)
            {
                Block("The native save did not load; carrier inventory was not replaced.");
                return;
            }
            if (!captured || pendingError != null)
            {
                Block(pendingError ?? "Carrier inventory deserialization hook was not reached.");
                return;
            }
            if (pendingPresent && !enabled)
            {
                Block("This save contains carrier inventory. Enable Carrier Operations before loading it.");
                return;
            }
            try
            {
                // Import must validate a detached candidate, then commit exactly once.
                import(pendingJson);
                currentHasExtension = pendingPresent;
                IsInventoryLoaded = true;
            }
            catch (Exception error) { Block("Carrier inventory import failed: " + error.Message); }
        }

        public void CompleteInitialization(bool loadingSave, bool enabled)
        {
            if (loadingSave)
            {
                if (!IsInventoryLoaded || Failure != null)
                    throw new InvalidDataException(Failure ?? "Carrier inventory load has not completed.");
            }
            else
            {
                // Only a confirmed new campaign resets inventory; beginning a failed load does not.
                reset();
                currentHasExtension = false;
                IsInventoryLoaded = true;
                Failure = null;
            }
            try
            {
                if (enabled && reconcile != null) reconcile();
                // This campaign can create inventory after initialization, even if it
                // began as a legacy save and has not yet written its first extension.
                if (enabled) currentHasExtension = true;
                IsCampaignReady = true;
            }
            catch (Exception error)
            {
                Block("Carrier inventory reconciliation failed: " + error.Message);
                throw new InvalidDataException(Failure, error);
            }
        }

        public string PrepareSave(bool enabled)
        {
            if (!IsCampaignReady || Failure != null)
                throw new InvalidDataException(Failure ?? "Carrier inventory initialization is incomplete; saving is blocked.");
            if (!enabled)
            {
                if (currentHasExtension)
                    throw new InvalidDataException("Carrier inventory cannot be discarded while the mod is disabled.");
                return null;
            }
            return InventoryEnvelope.Pack(export());
        }

        public void Block(string message)
        {
            Failure = message;
            IsInventoryLoaded = false;
            IsCampaignReady = false;
        }
    }
}
