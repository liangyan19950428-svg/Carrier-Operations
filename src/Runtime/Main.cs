using System;
using System.IO;
using System.Reflection;
using HarmonyLib;
using PavonisInteractive.TerraInvicta;
using UnityModManagerNet;

namespace CarrierOperations.Runtime
{
    public static class Main
    {
        private static UnityModManager.ModEntry entry;
        private static bool loaded;
        public static RuntimeSettings Settings { get; private set; }

        public static bool Active
        {
            get { return loaded && TIPlayerProfileManager.useMods; }
        }

        public static bool Load(UnityModManager.ModEntry modEntry)
        {
            entry = modEntry;
            try
            {
                Settings = RuntimeSettings.Read(Path.Combine(modEntry.Path, "Configuration"));
                Inventory.CarrierEconomics.Initialize(Path.Combine(modEntry.Path, "Configuration", "carrier-content-rules.config"));
                Designer.AircraftBaselineDesigns.Initialize(Path.Combine(modEntry.Path, "Configuration"));
                UI.ModuleIcons.Initialize(Path.Combine(modEntry.Path, "Icons"));
                Persistence.CarrierSaveIntegration.Initialize(
                    Inventory.CarrierInventory.ExportJson, Inventory.CarrierInventory.ImportJson,
                    Inventory.CarrierInventory.Reset, Inventory.CarrierInventory.Reconcile);
                Deployment.CarrierDeployment.Backend = new Inventory.InventoryDeploymentBackend();
                Deployment.CarrierDeployment.ValidateTacticalApi();
                FlightAI.AircraftNavigation.ValidateApi();
                CombatRating.AircraftCombatRating.ValidateApi();
                new Harmony(modEntry.Info.Id).PatchAll(Assembly.GetExecutingAssembly());
                loaded = true;
                Log("Carrier Operations 0.12.3 loaded: native landing checks and aircraft designer compatibility.");
                Log("Dedicated aircraft AI uses the native control switch. Single-wave launch, finite supply and yard service remain enabled; live-game validation is required.");
                return true;
            }
            catch (Exception ex)
            {
                loaded = false;
                new Harmony(modEntry.Info.Id).UnpatchAll(modEntry.Info.Id);
                UI.ModuleIcons.Shutdown();
                Deployment.CarrierDeployment.Backend = null;
                modEntry.Logger.Error("Carrier Operations could not load: " + ex);
                return false;
            }
        }

        public static void Log(string message)
        {
            if (entry != null) entry.Logger.Log(message);
        }
    }
}
